using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace Aeris;
public static class SelfTests {
    public static int Run(string output) {
        var results=new List<object>();int failed=0;
        void Assert(bool condition,string detail="Assertion failed"){if(!condition)throw new Exception(detail);}
        void Test(string name,Action action){try{action();results.Add(new{name,passed=true,error=(string?)null});}catch(Exception e){failed++;results.Add(new{name,passed=false,error=e.Message});}}
        void Reject(Action action){bool rejected=false;try{action();}catch{rejected=true;}Assert(rejected,"The invalid operation was accepted");}
        StorageTests.Run(Test,Assert);
        CalibrationTests.Run(Test,Assert);
        TelemetryTests.Run(Test,Assert);
        RecoveryTests.Run(Test,Assert);
        Test("UI instance guard admits one owner and activates followers",()=>{
            string name=@"Global\Aeris.Test.Instance."+Guid.NewGuid().ToString("N");
            using(var owner=new UiInstanceGuard(name)){Assert(owner.First);System.Threading.Tasks.Task.Run(()=>{using var follower=new UiInstanceGuard(name);Assert(!follower.First);}).GetAwaiter().GetResult();}
            System.Threading.Tasks.Task.Run(()=>{using var next=new UiInstanceGuard(name);Assert(next.First);}).GetAwaiter().GetResult();
        });
        Test("Preferences survive a restart for every fan and theme mode",()=>{
            var path=Path.Combine(Path.GetTempPath(),"aeris-preferences-"+Guid.NewGuid().ToString("N"),"preferences.json");
            try{foreach(var mode in new[]{ThermalMode.Firmware,ThermalMode.Auto,ThermalMode.Turbo,ThermalMode.Max})foreach(var theme in new[]{AppTheme.System,AppTheme.Light,AppTheme.Dark}){var expected=new AppPreferences(mode,theme,false);expected.Save(path);Assert(AppPreferences.Load(path)==expected);}}
            finally{if(File.Exists(path))File.Delete(path);Directory.Delete(Path.GetDirectoryName(path)!);}
        });
        Test("Missing and corrupt preferences default to System and BIOS",()=>{
            var path=Path.Combine(Path.GetTempPath(),"aeris-invalid-"+Guid.NewGuid().ToString("N")+".json");try{Assert(AppPreferences.Load(path)==new AppPreferences());File.WriteAllText(path,"{broken}");Assert(AppPreferences.Load(path)==new AppPreferences());File.WriteAllText(path,"{\"LastMode\":999,\"Theme\":999}");Assert(AppPreferences.Load(path)==new AppPreferences());}finally{File.Delete(path);}
        });
        Test("Service starts the saved mode without an interactive window",()=>{
            using var hardware=new DemoHardware();ServiceConfiguration? saved=null;
            using(var engine=new ServiceEngine(hardware,new(ThermalMode.Max,false,new(),ThermalSettings.Default),c=>saved=c,true)){
                engine.Step();Assert(engine.State.Mode==ThermalMode.Max && engine.State.Active && hardware.Boosts.Values.All(v=>v==100));
                engine.Configure(engine.State.Configuration with{Mode=ThermalMode.Auto});engine.Step();Assert(saved?.Mode==ThermalMode.Auto && engine.State.Mode==ThermalMode.Auto);
            }Assert(hardware.Profile==160 && hardware.Boosts.Values.All(v=>v==0));
        });
        Test("Service suspension preserves the boot preference and resumes it",()=>{
            using var hardware=new DemoHardware();using var engine=new ServiceEngine(hardware,new(ThermalMode.Max,true,new(),ThermalSettings.Default),_=>{},true);
            engine.Step();engine.Suspend();engine.Step();Assert(hardware.Profile==160 && engine.State.Configuration.Mode==ThermalMode.Max && engine.State.Mode==ThermalMode.Max);
            engine.Resume();engine.Step();Assert(engine.State.Mode==ThermalMode.Max && engine.State.Active);
        });
        Test("Service hardware failure preserves preference and latches BIOS fallback",()=>{
            using var hardware=new TestHardware{FailBoost=true};using var engine=new ServiceEngine(hardware,new(ThermalMode.Auto,true,new(),ThermalSettings.Default),_=>{},true);
            engine.Step();Assert(engine.State.Mode==ThermalMode.Auto && engine.State.Configuration.Mode==ThermalMode.Auto && engine.State.Error is not null && hardware.Profile==160);
            hardware.FailBoost=false;engine.Step();Assert(engine.State.Mode==ThermalMode.Auto && !engine.State.Active && engine.State.Error is not null);
            engine.Configure(engine.State.Configuration);engine.Step();Assert(engine.State.Mode==ThermalMode.Auto && engine.State.Active);
        });
        Test("Service save failure leaves the prior configuration intact",()=>{
            using var hardware=new DemoHardware();using var engine=new ServiceEngine(hardware,ServiceConfiguration.Default,_=>throw new IOException("Simulated disk failure"),true);
            Reject(()=>engine.Configure(ServiceConfiguration.Default with{Mode=ThermalMode.Max}));Assert(engine.State.Configuration.Mode==ThermalMode.Firmware && hardware.Profile==160);
        });
        Test("Service wire format preserves snapshots and saved configuration",()=>{
            using var hardware=new DemoHardware();using var engine=new ServiceEngine(hardware,new(ThermalMode.Turbo,false,new(500,5000,250),ThermalSettings.Default),_=>{},true);engine.Step();
            var copy=JsonSerializer.Deserialize<ServiceState>(JsonSerializer.Serialize(engine.State))!;
            Assert(copy.Mode==ThermalMode.Turbo && !copy.Configuration.DetectRtx && copy.Configuration.Response.FallDelayMs==5000 && copy.Configuration.Curves.Auto.Points.Length==8 && copy.Sample!.Fans.Length==2);
        });
        Test("Service client exchanges typed configuration over a real local pipe",()=>{
            string name="Aeris.Test."+Guid.NewGuid().ToString("N");
            using var pipe=new System.IO.Pipes.NamedPipeServerStream(name,System.IO.Pipes.PipeDirection.InOut,1,System.IO.Pipes.PipeTransmissionMode.Byte,System.IO.Pipes.PipeOptions.Asynchronous|System.IO.Pipes.PipeOptions.CurrentUserOnly);
            using var timeout=new System.Threading.CancellationTokenSource(5000);
            var server=System.Threading.Tasks.Task.Run(async()=>{
                await pipe.WaitForConnectionAsync(timeout.Token);using var reader=new StreamReader(pipe,System.Text.Encoding.UTF8,false,4096,true);using var writer=new StreamWriter(pipe,new System.Text.UTF8Encoding(false),4096,true){AutoFlush=true};
                var request=JsonSerializer.Deserialize<ServiceRequest>(await ThermalService.ReadBounded(reader,timeout.Token))!;
                Assert(request.Operation=="configure" && request.Configuration?.Mode==ThermalMode.Turbo);
                await writer.WriteLineAsync(JsonSerializer.Serialize(new ServiceState(null,ThermalMode.Turbo,false,false,null,request.Configuration!,null)));
            });
            var reply=ServiceClient.Send(ServiceConfiguration.Default with{Mode=ThermalMode.Turbo},name);server.GetAwaiter().GetResult();Assert(reply.Mode==ThermalMode.Turbo && reply.Configuration.Mode==ThermalMode.Turbo);
        });
        Test("Service pipe messages are bounded",()=>{
            using var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(new string('x',1_048_577)));using var reader=new StreamReader(stream);
            Reject(()=>ThermalService.ReadBounded(reader,System.Threading.CancellationToken.None).GetAwaiter().GetResult());
        });
        Test("Service rejects invalid configuration before saving or writing",()=>{
            using var hardware=new DemoHardware();bool saved=false;using var engine=new ServiceEngine(hardware,ServiceConfiguration.Default,_=>saved=true,true);
            Reject(()=>engine.Configure(ServiceConfiguration.Default with{Mode=(ThermalMode)999}));Assert(!saved && hardware.Profile==160);
        });
        Test("Zero boost leaves BIOS cooling and a stopped idle fan untouched",()=>{
            using var hardware=new TestHardware{Rpm=0};var controller=new ThermalController(hardware,_=>throw new Exception("Recovery must not be armed for baseline cooling"),_=>{});controller.Select(ThermalMode.Auto);
            foreach(int temperature in new[]{30,40,50})controller.Tick(hardware.Read(false) with{Principal=new(temperature,DateTimeOffset.Now)},false);
            Assert(controller.Mode==ThermalMode.Auto && !controller.Active && hardware.Writes.Count==0 && hardware.Profile==160 && controller.FaultReason is null);
        });
        Test("Auto releases zero boost after its fall delay and resumes positive boost",()=>{
            using var hardware=new TestHardware();var controller=new ThermalController(hardware,_=>{},_=>{});controller.Select(ThermalMode.Auto);var t=DateTimeOffset.Now;
            Snapshot Sample(int temperature)=>hardware.Read(false) with{Principal=new(temperature,DateTimeOffset.Now)};
            controller.Tick(Sample(80),false,t);Assert(controller.AppliedBoost==30);
            controller.Tick(Sample(50),false,t.AddSeconds(1));Assert(controller.Active);
            controller.Tick(Sample(50),false,t.AddSeconds(3.1));Assert(!controller.Active && hardware.Profile==160 && controller.Mode==ThermalMode.Auto && hardware.Boosts.Values.All(b=>b==0));
            controller.Tick(Sample(80),false,t.AddSeconds(4));Assert(controller.Mode==ThermalMode.Auto && controller.AppliedBoost==30 && hardware.Profile==0);
        });
        Test("A user curve can end at boost 30 and keeps that ceiling",()=>{
            var curve=new CurveDefinition(new[]{new CurvePoint(30,0),new(50,0),new(80,30)}).Validated();Assert(curve.Demand(30)==0 && curve.Demand(65)==15 && curve.Demand(100)==30);
            using var hardware=new TestHardware();var controller=new ThermalController(hardware,_=>{},_=>{});controller.ConfigureCurves(ThermalSettings.Default with{Auto=curve});controller.Select(ThermalMode.Auto);controller.Tick(hardware.Read(false) with{Principal=new(90,DateTimeOffset.Now)},false);Assert(controller.AppliedBoost==30 && controller.Mode==ThermalMode.Auto);
        });
        Test("Rise delay also applies when leaving a zero-boost baseline",()=>{
            var policy=new FanPolicy(new(500,2000,500));var t=DateTimeOffset.Now;Assert(policy.Next(40,t)==0);Assert(policy.Next(80,t.AddSeconds(1))==0);Assert(policy.Next(80,t.AddSeconds(1.49))==0);Assert(policy.Next(80,t.AddSeconds(1.5))==30);
        });
        Test("Factory boost curves migrate while custom points are preserved",()=>{
            var oldAuto=new CurveDefinition(new[]{new CurvePoint(40,30),new(50,40),new(60,55),new(70,70),new(80,90),new(85,100)});
            var oldTurbo=new CurveDefinition(new[]{new CurvePoint(40,40),new(50,50),new(60,65),new(65,75),new(70,85),new(75,100)});
            var old=new ThermalSettings(oldAuto,oldTurbo).Validated();Assert(old.Auto.Demand(50)==0 && old.Auto.Demand(80)==30 && old.BoostSchemaVersion==2);
            var custom=new ThermalSettings(new(new[]{new CurvePoint(40,10),new(80,30)}),oldTurbo).Validated();Assert(custom.Auto.Points[0].Demand==10 && custom.Auto.Points[^1].Demand==30);
        });
        Test("Selected mode survives protection, repeated samples and explicit retry",()=>{
            foreach(var mode in new[]{ThermalMode.Auto,ThermalMode.Turbo,ThermalMode.Max}){
                using var hardware=new TestHardware();var controller=new ThermalController(hardware,_=>{},_=>{});controller.Select(mode);controller.Tick(hardware.Read(false),false);hardware.Profile=164;Reject(()=>controller.Tick(hardware.Read(false),false));
                Assert(controller.Mode==mode && controller.FaultReason is not null && !controller.Active);controller.Tick(hardware.Read(false),false);Assert(controller.Mode==mode && !controller.Active);
                controller.Select(mode);controller.Tick(hardware.Read(false),false);Assert(controller.Mode==mode && controller.Active && controller.FaultReason is null);
            }
        });
        Test("External Game Shift stays active without rewriting the selected mode",()=>{
            using var hardware=new NativeHardware();var controller=new ThermalController(hardware,_=>{},_=>{});controller.Select(ThermalMode.Auto);controller.Tick(hardware.Read(false),false);hardware.Profile=171;controller.Tick(hardware.Read(false),false);int writes=hardware.Writes.Count;
            controller.Tick(hardware.Read(false),false);controller.Tick(hardware.Read(false),false);Assert(controller.Mode==ThermalMode.Auto && controller.ExternalOverride && hardware.Profile==171 && hardware.Writes.Count==writes);
            hardware.Profile=160;controller.Tick(hardware.Read(false),false);Assert(controller.Mode==ThermalMode.Auto && !controller.ExternalOverride && controller.AppliedBoost==4);
        });
        Test("Tray startup has no artificial ten-second delay",()=>{XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";var xml=XDocument.Parse(Startup.Xml(@"C:\Aeris\Aeris.exe","S-1-5-21-123"));Assert(xml.Descendants(ns+"Delay").Single().Value=="PT0S");});
        Test("Idle timeout boundaries and Never",()=>{Assert(!KeyboardPanel.ShouldTimeout(0,uint.MaxValue));foreach(int seconds in new[]{30,60,120,300,600,1800,3600,7200}){Assert(!KeyboardPanel.ShouldTimeout(seconds,(uint)(seconds*1000-1)));Assert(KeyboardPanel.ShouldTimeout(seconds,(uint)(seconds*1000)));Assert(KeyboardPanel.ShouldTimeout(seconds,uint.MaxValue));}});
        Test("Curve control points and interpolation",()=>{Assert(FanPolicy.Demand(50)==0);Assert(FanPolicy.Demand(55)==5);Assert(FanPolicy.Demand(85)==50);Assert(FanPolicy.Demand(100)==100);});
        Test("Curve boost stays between 0 and 100",()=>{for(int i=0;i<=125;i++)Assert(FanPolicy.Demand(i) is >=0 and <=100);});
        Test("Immediate rise and two-second sustained fall",()=>{var p=new FanPolicy();var now=DateTimeOffset.Now;Assert(p.Next(80,now)==30);Assert(p.Next(50,now.AddSeconds(1))==30);Assert(p.Next(50,now.AddSeconds(2.9))==30);Assert(p.Next(50,now.AddSeconds(3))==0);Assert(p.Next(90,now.AddSeconds(3.1))==100);});
        Test("Configurable ramp-up delay",()=>{var p=new FanPolicy(new(500,2000,250));var t=DateTimeOffset.Now;Assert(p.Next(50,t)==0);Assert(p.Next(80,t.AddSeconds(1))==0);Assert(p.Next(80,t.AddSeconds(1.4))==0);Assert(p.Next(80,t.AddSeconds(1.5))==30);});
        Test("Transient temperature drops reset the fall timer",()=>{var p=new FanPolicy();var t=DateTimeOffset.Now;p.Next(80,t);p.Next(50,t.AddSeconds(1));p.Next(80,t.AddSeconds(2));Assert(p.Next(50,t.AddSeconds(3))==30);Assert(p.Next(50,t.AddSeconds(4))==30);Assert(p.Next(50,t.AddSeconds(5))==0);});
        Test("Response settings are bounded and survive JSON round-trip",()=>{var c=new ResponseSettings(-1,999999,1).Checked();Assert(c.RiseDelayMs==0 && c.FallDelayMs==30000 && c.PollIntervalMs==250);Assert(JsonSerializer.Deserialize<ResponseSettings>(JsonSerializer.Serialize(new ResponseSettings(500,5000,250)))==new ResponseSettings(500,5000,250));});
        Test("Response changes preserve current demand",()=>{var p=new FanPolicy();var t=DateTimeOffset.Now;p.Next(80,t);p.Configure(new(0,0,500));Assert(p.Next(50,t.AddSeconds(1))==0);});
        Test("Linked fan demand uses the highest temperature",()=>{using var h=new TestHardware();var s=h.Read(true) with{Gpu=new(90,DateTimeOffset.Now)};Assert(FanPolicy.Hottest(s,true)==90);Assert(FanPolicy.Hottest(s,false)==54);});
        Test("Missing stale future and two-degree sensors are rejected",()=>{using var h=new TestHardware();var s=h.Read(true);foreach(var r in new[]{new Reading(null,DateTimeOffset.Now),new Reading(2,DateTimeOffset.Now),new Reading(60,DateTimeOffset.Now.AddSeconds(-20)),new Reading(60,DateTimeOffset.Now.AddMinutes(1))})Reject(()=>FanPolicy.Hottest(s with{Principal=r},true));});
        Test("Missing RTX is allowed only when excluded",()=>{using var h=new TestHardware();var s=h.Read(false);Reject(()=>FanPolicy.Hottest(s,true));Assert(FanPolicy.Hottest(s,false)==54);});
        Test("BIOS mode does not write to hardware",()=>{using var h=new TestHardware();var c=new ThermalController(h,_=>{},_=>{});c.Tick(h.Read(true),true);Assert(h.Writes.Count==0);});
        Test("Max arms recovery before the first hardware write",()=>{using var h=new TestHardware();bool armed=false;h.OnWrite=()=>Assert(armed);var c=new ThermalController(h,_=>armed=true,_=>{});c.Select(ThermalMode.Boost);c.Tick(h.Read(true),true);Assert(h.Boosts.Values.All(v=>v==100));});
        Test("Auto applies equal demand to both fans",()=>{using var h=new TestHardware();var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Curve);c.Tick(h.Read(true),true);Assert(h.Boosts[50]==h.Boosts[51] && h.Boosts[50]==4);});
        Test("BIOS mode restores the original profile and boosts",()=>{using var h=new TestHardware();h.Boosts[50]=10;var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Boost);c.Tick(h.Read(true),true);c.Select(ThermalMode.Firmware);Assert(h.Profile==160 && h.Boosts[50]==10 && h.Boosts[51]==0 && !c.Active);});
        Test("Curve sensor failure restores the profile",()=>{using var h=new TestHardware();var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Auto);c.Tick(h.Read(true),true);Reject(()=>c.Tick(h.Read(true) with{Principal=new(null,DateTimeOffset.Now)},true));Assert(h.Profile==160 && c.Mode==ThermalMode.Auto);});
        Test("Write failure attempts restoration",()=>{using var h=new TestHardware();h.FailBoost=true;var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Boost);Reject(()=>c.Tick(h.Read(true),true));Assert(h.Restores==1 && c.Mode==ThermalMode.Max);});
        Test("Restore failure leaves independent recovery armed",()=>{using var h=new TestHardware();bool disarmed=false;var c=new ThermalController(h,_=>{},done=>disarmed=done);c.Select(ThermalMode.Boost);c.Tick(h.Read(true),true);h.FailRestore=true;Reject(()=>c.Emergency());Assert(c.Active && !disarmed);});
        Test("BIOS restoration can be retried after failure",()=>{using var h=new TestHardware();var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Boost);c.Tick(h.Read(true),true);h.FailRestore=true;Reject(()=>c.Emergency());h.FailRestore=false;c.Select(ThermalMode.Firmware);Assert(!c.Active && h.Profile==160);});
        Test("Stopped-fan timeout is independent of polling frequency",()=>{using var h=new TestHardware();var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Boost);c.Tick(h.Read(true),true);h.Rpm=0;var t=DateTimeOffset.Now;c.Tick(h.Read(true),true,t);c.Tick(h.Read(true),true,t.AddMilliseconds(500));Reject(()=>c.Tick(h.Read(true),true,t.AddSeconds(4.1)));Assert(h.Profile==160);});
        Test("Switching Max and Auto avoids zero boost and profile resets",()=>{using var h=new TestHardware();int armed=0;var c=new ThermalController(h,_=>armed++,_=>{});c.Select(ThermalMode.Boost);c.Tick(h.Read(true),true);int count=h.Writes.Count;c.Select(ThermalMode.Curve);var t=DateTimeOffset.Now;c.Tick(h.Read(true),true,t);Assert(h.Boosts[50]==100 && h.Restores==0 && h.Writes.Count==count);c.Tick(h.Read(true),true,t.AddSeconds(2.1));Assert(h.Boosts[50]==4 && h.Profile==0 && armed==1);c.Select(ThermalMode.Boost);c.Tick(h.Read(true),true);Assert(h.Boosts[50]==100 && h.Restores==0 && !h.Writes.Any(w=>w.EndsWith("/0")));});
        Test("Nonzero demand is preloaded before manual mode",()=>{using var h=new TestHardware();var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Boost);c.Tick(h.Read(true),true);Assert(h.Writes.Take(3).SequenceEqual(new[]{"Boost 50/100","Boost 51/100","Manual"}));});
        Test("Idle BIOS handoff respects the fall delay",()=>{using var h=new TestHardware();var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Curve);c.Tick(h.Read(true),true);var cold=h.Read(false) with{Principal=new(40,DateTimeOffset.Now)};var t=DateTimeOffset.Now;c.Tick(cold,false,t);Assert(c.Active);c.Tick(cold,false,t.AddSeconds(2.1));Assert(!c.Active && h.Profile==160);});
        Test("Profile conflicts interrupt custom control",()=>{using var h=new TestHardware();var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Boost);c.Tick(h.Read(true),true);h.Profile=164;Reject(()=>c.Tick(h.Read(true),true));Assert(h.Profile==160 && c.Mode==ThermalMode.Max);});
        Test("An existing manual profile cannot be a recovery baseline",()=>{using var h=new TestHardware();h.Profile=0;var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Boost);Reject(()=>c.Tick(h.Read(true),true));Assert(h.Writes.Count==0);});
        Test("Cold Auto mode keeps BIOS control",()=>{using var h=new TestHardware();var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Curve);var s=h.Read(false) with{Principal=new(40,DateTimeOffset.Now)};c.Tick(s,false);Assert(!c.Active && h.Writes.Count==0 && c.Mode==ThermalMode.Curve);});
        Test("Startup task uses an elevated interactive tray session",()=>{var text=Startup.Xml(@"C:\A & B\Aeris.exe","S-1-5-21-123");var xml=XDocument.Parse(text);XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";Assert(xml.Descendants(ns+"Command").Single().Value==@"C:\A & B\Aeris.exe");Assert(xml.Descendants(ns+"LogonType").Single().Value=="InteractiveToken");Assert(xml.Descendants(ns+"RunLevel").Single().Value=="HighestAvailable");Assert(xml.Descendants(ns+"Arguments").Single().Value=="--tray");});
        Test("Recovery journal preserves profile and timestamps in JSON",()=>{var j=new Journal(123,new(160,new(){{50,0},{51,10}}),DateTimeOffset.Now);var copy=JsonSerializer.Deserialize<Journal>(JsonSerializer.Serialize(j))!;Assert(copy.Original.Boosts[51]==10 && copy.Heartbeat==j.Heartbeat && !copy.Restored);});
        Test("Hex colors are normalized",()=>{Assert(KeyboardPanel.ParseColor(" #85e3BB ")==(0x85,0xe3,0xbb));Assert(KeyboardPanel.ParseColor("FF8800")==((byte)255,(byte)136,(byte)0));});
        Test("Invalid hex colors are rejected",()=>{foreach(var value in new[]{"#123","#GG0000","##123456","12345678",""})Reject(()=>KeyboardPanel.ParseColor(value));});
        Test("RGB HID packet contains the report ID and four zones",()=>{var p=KeyboardLighting.ColorPacket(255,128,1);Assert(p.Length==34 && p.Take(12).SequenceEqual(new byte[]{0,3,0x27,255,128,1,0,4,0,1,2,3}));Assert(p.Skip(12).All(v=>v==0));});
        Test("Single-zone RGB packets preserve other zones",()=>{var p=KeyboardLighting.ColorPacket(1,2,3,3);Assert(p[7]==1 && p[8]==3);Reject(()=>KeyboardLighting.ColorPacket(1,2,3,4));Reject(()=>KeyboardLighting.ColorPacket(1,2,3,-2));});
        Test("RGB brightness correctly inverts dimming",()=>{Assert(KeyboardLighting.BrightnessPacket(100)[3]==0);Assert(KeyboardLighting.BrightnessPacket(0)[3]==100);Reject(()=>KeyboardLighting.BrightnessPacket(-1));Reject(()=>KeyboardLighting.BrightnessPacket(101));});
        Test("Controller reset and flash commands are prohibited",()=>{Reject(()=>KeyboardLighting.Packet(0x28));Reject(()=>KeyboardLighting.Packet(0xff));Reject(()=>KeyboardLighting.Packet(0x27,new byte[32]));});
        Test("Incompatible HID descriptors prevent writes",()=>{var wrong=new KeyboardDevice("fake","","",0x187c,0x0550,0xff00,33,33);Reject(()=>KeyboardLighting.Apply(wrong,1,2,3,100,0));});
        Test("Out-of-range display brightness fails before hardware access",()=>{var d=new DisplayEntry("test","test","test","test",1920,1080,165,true,50,"");Reject(()=>DisplayControl.SetBrightness(d,-1));Reject(()=>DisplayControl.SetBrightness(d,101));});
        Test("Display names omit internal identifiers",()=>{var d=new DisplayEntry("Odyssey G5","SAM7489","private-id","display1",2560,1440,165,false,null,"");Assert(d.ToString()=="Odyssey G5 · 2560 × 1440" && !d.ToString().Contains("private-id"));});
        Test("RGB scenes start define series and finish temporary playback",()=>{var frames=KeyboardLighting.ColorTransaction(255,0,0,100,0);Assert(frames.Length==7);Assert(frames[0][2]==0x26);Assert(frames[1].Take(7).SequenceEqual(new byte[]{0,3,0x21,0,4,255,255}));Assert(frames[2][4]==1 && frames[3][2]==0x23 && frames[4][2]==0x24 && frames[5].Take(7).SequenceEqual(new byte[]{0,3,0x21,0,3,0,255}) && frames[6][2]==0x26);});
        Test("RGB series use Dell-confirmed zone IDs zero through three",()=>{var frames=KeyboardLighting.StateTransaction(new Dictionary<int,(byte,byte,byte)>{{0,(255,0,0)},{3,(0,0,255)}},100);Assert(frames.Length==9 && frames[3][6]==0 && frames[5][6]==3);Assert(frames[4][8]==255 && frames[4][10]==0 && frames[6][8]==0 && frames[6][10]==255);});
        Test("Turning lighting off generates black for all four zones",()=>{var frames=KeyboardLighting.StateTransaction(new Dictionary<int,(byte,byte,byte)>{{1,(255,0,0)}},0);Assert(frames[3].Skip(5).Take(5).SequenceEqual(new byte[]{4,0,1,2,3}));Assert(frames[4].Skip(8).Take(3).All(b=>b==0) && frames[^1][3]==100);});
        Test("Temporary scenes never save persistent profiles",()=>{Reject(()=>KeyboardLighting.Packet(0x21,0,2,255,255));Reject(()=>KeyboardLighting.Packet(0x21,0,6,255,255));Reject(()=>KeyboardLighting.Packet(0x21,0,3,0,0x61));});
        Test("Duplicate invalid and empty zone series are rejected",()=>{Reject(()=>KeyboardLighting.SeriesPacket());Reject(()=>KeyboardLighting.SeriesPacket(0,0));Reject(()=>KeyboardLighting.SeriesPacket(4));Reject(()=>KeyboardLighting.StateTransaction(new Dictionary<int,(byte,byte,byte)>(),100));});
        Test("Preview contrast selects white on dark and black on light",()=>{Assert(KeyboardPanel.PreviewForeground(System.Windows.Media.Colors.Blue)==System.Windows.Media.Colors.White);Assert(KeyboardPanel.PreviewForeground(System.Windows.Media.Colors.Black)==System.Windows.Media.Colors.White);Assert(KeyboardPanel.PreviewForeground(System.Windows.Media.Colors.White)==System.Windows.Media.Colors.Black);});
        Test("External mouse activity does not reset keyboard inactivity",()=>{var c=new KeyboardActivityClock(1000);for(int i=1;i<=40;i++)c.Observe(0,@"\\?\HID#VID_25A7&PID_FA07#mouse",1000+i*1000);Assert(c.IdleAt(41000)==40000);Assert(KeyboardPanel.ShouldTimeout(30,c.IdleAt(41000)));});
        Test("Keyboard and Dell touchpad activity reset the clock without reading keys",()=>{var c=new KeyboardActivityClock(0);c.Observe(1,"",40000);Assert(c.IdleAt(41000)==1000);c.Observe(0,@"\\?\HID#DELL0B5E&COL01#device",50000);Assert(c.IdleAt(51000)==1000);c.Observe(2,@"\\?\HID#DELL0B5E&COL02#device",60000);Assert(c.IdleAt(61000)==1000);});
        Test("Idle clock crosses the 32-bit boundary",()=>{long t=(long)uint.MaxValue-500;var c=new KeyboardActivityClock(t);Assert(c.IdleAt(t+30000)==30000);});
        Test("USB echoes do not confirm color and brightness execution",()=>{foreach(var packet in new[]{KeyboardLighting.SeriesPacket(0),KeyboardLighting.ActionPacket(1,2,3),KeyboardLighting.BrightnessPacket(100)}){var echo=(byte[])packet.Clone();echo[0]=1;Reject(()=>KeyboardLighting.ValidateReply(packet,echo));}});
        Test("Real controller acknowledgments and errors are distinguished",()=>{var p=KeyboardLighting.SeriesPacket(0);var ack=new byte[34];ack[0]=1;ack[1]=3;ack[2]=0x23;KeyboardLighting.ValidateReply(p,ack);ack[3]=1;Reject(()=>KeyboardLighting.ValidateReply(p,ack));});
        Test("Lighting JSON preserves zones timeout brightness and manual off",()=>{var value=new KeyboardPanel.LightingSettings(120,"#010203",35,false,Enumerable.Range(0,4).Select(i=>new KeyboardPanel.ZoneSetting(i,1,2,3)).ToArray());var restored=JsonSerializer.Deserialize<KeyboardPanel.LightingSettings>(JsonSerializer.Serialize(value))!;Assert(restored.Timeout==120 && restored.Brightness==35 && !restored.Enabled && restored.Zones!.Length==4 && restored.Zones[3].B==3);});
        Test("Odyssey G5 hardware writes are blocked",()=>{var g5=new DisplayEntry("Odyssey G5","SAM7489","fake","fake",2560,1440,165,false,100,"");Assert(g5.SoftwareDimming);Reject(()=>DisplayControl.SetBrightness(g5,70));Reject(()=>DisplayControl.EnsureDdcAllowed(g5));});
        Test("G5 protection preserves Acer and internal-panel hardware control",()=>{var acer=new DisplayEntry("KG273","ACR0AB2","fake","fake",1920,1080,100,false,60,"");var panel=acer with{Internal=true,Name="AUO",Model="AUO5C9C"};Assert(!acer.SoftwareDimming && !panel.SoftwareDimming);DisplayControl.EnsureDdcAllowed(acer);DisplayControl.EnsureDdcAllowed(panel);});
        Test("Software dimming is reversible and retains a visible minimum",()=>{Assert(SoftwareDimmer.OpacityFor(100)==0);Assert(Math.Abs(SoftwareDimmer.OpacityFor(70)-0.3)<0.0001);Assert(SoftwareDimmer.OpacityFor(10)==0.9);Reject(()=>SoftwareDimmer.OpacityFor(0));Reject(()=>SoftwareDimmer.OpacityFor(101));});
        Test("Max does not depend on temperature availability",()=>{using var h=new TestHardware();var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Max);c.Tick(h.Read(false) with{Principal=new(null,DateTimeOffset.Now)},true);Assert(c.Active && c.AppliedBoost==100);});
        Test("Native Max arms recovery before enabling Game Shift",()=>{using var h=new NativeHardware();bool armed=false;h.OnWrite=()=>Assert(armed);var c=new ThermalController(h,_=>armed=true,_=>{});c.Select(ThermalMode.Max);c.Tick(h.Read(false),false);Assert(c.NativeMaximum && h.Profile==171 && h.Writes.SequenceEqual(new[]{"GameShift on"}));c.Select(ThermalMode.Firmware);Assert(h.Profile==160 && !c.Active);});
        Test("Turbo crosses its threshold immediately and falls with hysteresis",()=>{using var h=new NativeHardware();var c=new ThermalController(h,_=>{},_=>{});c.Configure(new(2000,2000,500));c.Select(ThermalMode.Turbo);var t=DateTimeOffset.Now;Snapshot Sample(int temp)=>h.Read(false) with{Principal=new(temp,DateTimeOffset.Now)};c.Tick(Sample(65),false,t);Assert(c.AppliedBoost==30 && h.Profile==0);c.Tick(Sample(75),false,t.AddMilliseconds(100));Assert(c.NativeMaximum && h.Profile==171);c.Tick(Sample(74),false,t.AddSeconds(1));Assert(c.NativeMaximum);c.Tick(Sample(71),false,t.AddSeconds(2));Assert(c.NativeMaximum);c.Tick(Sample(71),false,t.AddSeconds(4.1));Assert(!c.NativeMaximum && h.Profile==0 && c.AppliedBoost==52 && h.Boosts.Values.All(v=>v==52));});
        Test("Auto uses a balanced curve and an immediate emergency maximum",()=>{using var h=new TestHardware();var c=new ThermalController(h,_=>{},_=>{});c.Configure(new(2000,2000,500));c.Select(ThermalMode.Auto);c.Tick(h.Read(false),false);Assert(c.AppliedBoost==4);c.Tick(h.Read(false) with{Principal=new(90,DateTimeOffset.Now)},false);Assert(c.AppliedBoost==100);});
        Test("Custom curves change demand without disarming recovery",()=>{using var h=new TestHardware();int arms=0;var c=new ThermalController(h,_=>arms++,_=>{});c.Select(ThermalMode.Auto);c.Tick(h.Read(false),false);var defaults=ThermalSettings.Default;var custom=defaults with{Auto=new(new[]{new CurvePoint(40,50),new(90,100)})};c.ConfigureCurves(custom);c.Configure(new(0,0,500));c.Tick(h.Read(false),false);Assert(c.AppliedBoost==64 && arms==1 && c.Active);});
        Test("Unsafe fan curves are rejected",()=>{Reject(()=>new CurveDefinition(new[]{new CurvePoint(50,-1),new(80,100)}).Validated());Reject(()=>new CurveDefinition(new[]{new CurvePoint(50,50),new(40,100)}).Validated());Reject(()=>new CurveDefinition(new[]{new CurvePoint(50,60),new(80,50)}).Validated());Reject(()=>new CurveDefinition(new[]{new CurvePoint(50,40),new(95,100)}).Validated());Reject(()=>new CurveDefinition(new[]{new CurvePoint(50,40),new(80,101)}).Validated());Reject(()=>(ThermalSettings.Default with{TurboMaximumAt=90}).Validated());});
        Test("Validated configuration isolates drafts and survives JSON round-trip",()=>{var value=ThermalSettings.Default;var checkedValue=value.Validated();value.Auto.Points[0]=new(40,99);Assert(checkedValue.Auto.Points[0].Demand==0);var copy=JsonSerializer.Deserialize<ThermalSettings>(JsonSerializer.Serialize(checkedValue))!.Validated();Assert(copy.TurboMaximumAt==75 && copy.Turbo.Points[^1].Demand==100);});
        Test("Game Shift activation failure restores the previous state",()=>{using var h=new NativeHardware{FailNative=true};var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Max);Reject(()=>c.Tick(h.Read(false),false));Assert(h.Profile==160 && h.Restores==1 && !c.Active);});
        Test("External Game Shift preserves Auto and releases back to its curve",()=>{using var h=new NativeHardware();var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Auto);c.Tick(h.Read(false),false);h.Profile=171;c.Tick(h.Read(false),false);Assert(c.Mode==ThermalMode.Auto && c.NativeMaximum && c.ExternalOverride);h.Profile=160;c.Tick(h.Read(false),false);Assert(c.Mode==ThermalMode.Auto && !c.ExternalOverride && c.Active && c.AppliedBoost==4);});
        Test("Game Shift RPM-zero transition grace is bounded",()=>{using var h=new NativeHardware{Rpm=0};var c=new ThermalController(h,_=>{},_=>{});var t=DateTimeOffset.Now;c.Select(ThermalMode.Max);c.Tick(h.Read(false),false,t);c.Tick(h.Read(false),false,t.AddSeconds(2.1));Assert(c.Active);c.Tick(h.Read(false),false,t.AddSeconds(3.8));Assert(c.Active);Reject(()=>c.Tick(h.Read(false),false,t.AddSeconds(4.1)));Assert(h.Profile==160 && !c.Active);});
        Test("Starting Auto with Game Shift already active preserves recovery",()=>{using var h=new NativeHardware{Profile=171};var c=new ThermalController(h,_=>{},_=>{});c.Select(ThermalMode.Auto);c.Tick(h.Read(false),false);Assert(h.Profile==0 && c.AppliedBoost==4);c.Select(ThermalMode.Firmware);Assert(h.Profile==171);});
        var report=new{passed=results.Count-failed,failed,tests=results,hardware="simulated",at=DateTimeOffset.Now};
        if(output=="--self-test")output=Path.Combine(Storage.DirectoryPath,"self-tests.json");
        Storage.Write(Path.GetFullPath(output),report);
        return failed==0?0:1;
    }
    private sealed class NativeHardware : TestHardware,INativeMaximumHardware {
        public bool NativeMaximumAvailable=>true;public bool FailNative;
        public void EnterNativeMaximum(){OnWrite?.Invoke();Profile=171;Writes.Add("GameShift on");if(FailNative)throw new Exception("Game Shift rejected");}
        public void LeaveNativeMaximum(int target){OnWrite?.Invoke();Writes.Add("GameShift off");SetBoost(50,target);SetBoost(51,target);SetManual();}
    }
    private class TestHardware : IThermalHardware {
        public int Profile=160,Rpm=2200,Restores;public bool FailBoost,FailRestore;public Action? OnWrite;
        public Dictionary<int,int> Boosts=new(){{50,0},{51,0}};public List<string> Writes=new();
        public Snapshot Read(bool gpu)=>new(new(54,DateTimeOffset.Now),new(gpu?44:null,DateTimeOffset.Now),Boosts.Select(p=>new Fan(p.Key,p.Key==50?1:6,Rpm,p.Value,5000)).ToArray(),Profile,DateTimeOffset.Now);
        public RestorePoint Capture()=>new(Profile,new(Boosts));
        public void SetManual(){OnWrite?.Invoke();Writes.Add("Manual");Profile=0;}
        public void SetBoost(int id,int boost){OnWrite?.Invoke();if(FailBoost)throw new Exception("Simulated failure");Writes.Add($"Boost {id}/{boost}");Boosts[id]=boost;}
        public virtual void Restore(RestorePoint point){Restores++;if(FailRestore)throw new Exception("Restore rejected");Profile=point.Profile;Boosts=new(point.Boosts);Writes.Add("Restore");}
        public void Dispose(){}
    }
}
