using System;
using System.Collections.Generic;
using System.Linq;

namespace Aeris;
internal static class CalibrationTests {
    internal static void Run(Action<string,Action> test,Action<bool,string> assert){
        test("Dell G15 discovery is independent of Intel AMD and NVIDIA model",()=>{
            using var h=new Hardware();var device=h.Discover();
            assert(HardwareInventory.IsCandidate(device with{Model="Dell G15 5520",Cpu="Intel Core i5",Gpu="NVIDIA RTX 3050"}),"Intel G15 was filtered by CPU or GPU.");
            assert(HardwareInventory.IsCandidate(device with{Model="G15 5515",Cpu="AMD Ryzen 7",Gpu="NVIDIA RTX 3050"}),"Ryzen G15 was filtered by CPU or GPU.");
            assert(!HardwareInventory.IsCandidate(device with{Manufacturer="Lenovo",Model="ThinkPad"}),"Unrelated hardware was offered Dell fan writes.");
        });
        test("Calibration refuses unsupported hot stale and battery operation before writing",()=>{
            using var h=new Hardware();var device=h.Discover();var now=h.Now;var sample=h.Read(true);
            assert(FanCalibration.BlockReason(device,sample,false,now) is not null,"Battery calibration was allowed.");
            assert(FanCalibration.BlockReason(device with{ProtocolVerified=false},sample,true,now) is not null,"Unknown protocol was allowed.");
            assert(FanCalibration.BlockReason(device,sample with{Principal=new(91,now)},true,now) is not null,"Hot CPU calibration was allowed.");
            assert(FanCalibration.BlockReason(device,sample with{Gpu=new(75,now)},true,now) is not null,"Hot GPU calibration was allowed.");
            assert(FanCalibration.BlockReason(device,sample with{Principal=new(54,now.AddMinutes(-1))},true,now) is not null,"Stale telemetry was allowed.");
            assert(h.Writes==0,"A preflight check wrote to the fans.");
        });
        test("Calibration discovers dynamic fan IDs and records boost and sustained Game Shift",()=>{
            using var h=new Hardware();CalibrationReport? saved=null;var session=New(h,r=>saved=r);RunToEnd(h,session);
            assert(session.State.Phase=="Completed" && saved is not null && saved.Completed && saved.BaselineRestored,"Calibration did not finish safely.");
            assert(saved!.Points.Length==12 && saved.Points.Count(p=>p.Kind=="Boost")==10,"The boost map is incomplete.");
            assert(saved.Points.All(p=>p.Fans.Select(f=>f.Id).SequenceEqual(new[]{60,61})),"Fan IDs were hard-coded.");
            var native=saved.Points.Single(p=>p.Kind=="Game Shift");assert(native.Fans[0].PeakRpm==5800 && native.Fans[0].SteadyRpm==5000,"Transient peak was confused with sustained RPM.");
            assert(h.Profile==160 && h.Boosts.Values.All(v=>v==0) && !h.Authorized && h.Accepted,"The baseline or authorization was not restored.");
        });
        test("Calibration cancellation restores the captured baseline and retains prior results",()=>{
            using var h=new Hardware();bool saved=false;var session=New(h,_=>saved=true);
            for(int i=0;i<15;i++){h.Now=h.Now.AddSeconds(1);session.Tick(h.Read(true),h.Now);}session.Cancel();
            assert(!session.State.Running && session.State.Report?.Completed==false && session.State.Report.BaselineRestored,"Cancellation did not restore the baseline.");
            assert(!saved && h.Profile==160 && !h.Authorized,"Cancellation replaced calibration or retained authorization.");
        });
        test("Calibration aborts and restores on heat AC loss and profile interference",()=>{
            foreach(string failure in new[]{"heat","power","profile","boost"}){
                using var h=new Hardware();bool ac=true,saved=false;var session=new FanCalibration(h,h.Discover(),h.Read(true),()=>ac,_=>saved=true,true,h.Now);
                session.Tick(h.Read(true),h.Now);h.Now=h.Now.AddSeconds(1);var sample=h.Read(true);
                if(failure=="heat")sample=sample with{Principal=new(76,h.Now)};else if(failure=="power")ac=false;else if(failure=="profile")sample=sample with{Profile=164};else sample=sample with{Fans=sample.Fans.Select(f=>f with{Boost=42}).ToArray()};
                session.Tick(sample,h.Now);assert(!session.State.Running && session.State.Report?.BaselineRestored==true && !saved && h.Profile==160,"Unsafe calibration continued: "+failure);
            }
        });
        test("Calibration write failure restores before leaving authorization scope",()=>{
            using var h=new Hardware();var session=New(h,_=>{});h.FailWrite=true;
            for(int i=0;i<14 && session.State.Running;i++){h.Now=h.Now.AddSeconds(1);session.Tick(h.Read(true),h.Now);}
            assert(!session.State.Running && session.State.Report?.Completed==false && session.State.Report.BaselineRestored && !h.Authorized,"Write failure bypassed cleanup.");
        });
        test("Failed baseline restoration stays pending and supports an explicit retry",()=>{
            using var h=new Hardware();var session=New(h,_=>{});session.Tick(h.Read(true),h.Now);h.FailRestore=true;session.Cancel();
            assert(session.State.Report?.BaselineRestored==false,"Failed restoration was marked successful.");h.FailRestore=false;session.Cancel();
            assert(session.State.Report?.BaselineRestored==true && h.Profile==160,"Restoration retry failed.");
        });
        test("A failed calibration save does not activate a new hardware profile",()=>{
            using var h=new Hardware();var session=New(h,_=>throw new System.IO.IOException("Simulated storage failure"));RunToEnd(h,session);
            assert(session.State.Report?.Completed==false && session.State.Report.BaselineRestored && !h.Accepted && !h.Authorized,"Failed save activated an uncommitted profile.");
        });
        test("Calibration profiles bind to hardware BIOS and stable fan measurements",()=>{
            using var h=new Hardware();CalibrationReport? saved=null;var session=New(h,r=>saved=r);RunToEnd(h,session);
            assert(CalibrationStore.Matches(saved!,h.Discover().Fingerprint),"Valid profile was rejected.");
            assert(!CalibrationStore.Matches(saved!,"another-bios-or-machine"),"A mismatched profile was accepted.");
            assert(!CalibrationStore.Matches(saved! with{BaselineRestored=false},saved!.Fingerprint),"Unrestored calibration was accepted.");
            assert(!CalibrationStore.Matches(saved with{Completed=false},saved.Fingerprint),"Partial calibration was accepted.");
            string a=HardwareInventory.TopologyFingerprint("machine-bios-A",h.Discover().Fans,h.Discover().Profiles),b=HardwareInventory.TopologyFingerprint("machine-bios-B",h.Discover().Fans,h.Discover().Profiles);
            assert(a!=b,"BIOS identity did not invalidate the fingerprint.");
        });
        test("Calibration service preserves the selected mode and accepts cancellation",()=>{
            using var h=new Hardware();using var engine=new ServiceEngine(h,new(ThermalMode.Auto,true,new(),ThermalSettings.Default),_=>{},true,()=>true,_=>{});
            engine.Step();assert(engine.State.Device?.CalibrationRequired==true && !engine.State.Active,"Uncalibrated hardware accepted normal boost.");
            engine.StartCalibration();assert(engine.State.Calibration?.Running==true && engine.State.Configuration.Mode==ThermalMode.Auto,"Calibration changed the saved mode.");
            engine.CancelCalibration();engine.Step();assert(engine.State.Configuration.Mode==ThermalMode.Auto && engine.State.Calibration?.Report?.BaselineRestored==true,"Cancellation changed the selected mode or baseline.");
        });
    }
    private static FanCalibration New(Hardware h,Action<CalibrationReport> save)=>new(h,h.Discover(),h.Read(true),()=>true,save,true,h.Now);
    private static void RunToEnd(Hardware h,FanCalibration session){for(int i=0;i<400 && session.State.Running;i++){session.Tick(h.Read(true),h.Now);h.Now=h.Now.AddSeconds(1);}if(session.State.Running)throw new Exception("Calibration did not finish within its virtual time budget.");}
    private sealed class Hardware : IThermalHardware,INativeMaximumHardware,ICalibrationHardware {
        internal DateTimeOffset Now=DateTimeOffset.Now;
        internal int Profile=160,Writes;
        internal bool Authorized,Accepted,FailWrite,FailRestore;
        internal Dictionary<int,int> Boosts=new(){{60,0},{61,0}};
        private DateTimeOffset nativeAt;
        public bool NativeMaximumAvailable=>true;
        public CalibrationDevice Discover()=>new("Dell Inc.","Dell G15 5520","Test BIOS","Intel Core test","NVIDIA RTX 3050","test-device-bios",new[]{new FanDescriptor(60,11,5000),new(61,12,4800)},new[]{160,164,171},true,true,!Accepted);
        public IDisposable AuthorizeCalibration(){Authorized=true;return new CalibrationAuthorization(()=>Authorized=false);}
        public void AcceptCalibration(CalibrationReport report){Accepted=true;}
        public Snapshot Read(bool gpu)=>new(new(54,Now),new(gpu?44:null,Now),Boosts.Select(p=>new Fan(p.Key,p.Key==60?11:12,Profile==171?(Now-nativeAt<TimeSpan.FromSeconds(5)?p.Key==60?5800:5700:p.Key==60?5000:4800):Profile==0?p.Value*(p.Key==60?50:48):1800,p.Value,p.Key==60?5000:4800)).ToArray(),Profile,Now);
        public RestorePoint Capture()=>new(Profile,new(Boosts));
        private void Write(){if(!Authorized && !Accepted)throw new InvalidOperationException("Uncalibrated hardware write.");if(FailWrite)throw new InvalidOperationException("Simulated hardware failure");Writes++;}
        public void SetManual(){Write();Profile=0;}
        public void SetBoost(int fanId,int boost){Write();Boosts[fanId]=boost;}
        public void EnterNativeMaximum(){Write();Profile=171;nativeAt=Now;}
        public void LeaveNativeMaximum(int boost){Write();Profile=0;foreach(int id in Boosts.Keys.ToArray())Boosts[id]=boost;}
        public void Restore(RestorePoint value){if(FailRestore)throw new InvalidOperationException("Simulated restore failure");Profile=value.Profile;Boosts=new(value.Boosts);}
        public void Dispose(){}
    }
}
