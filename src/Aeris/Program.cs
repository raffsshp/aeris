using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Markup;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Aeris;

public static class Program {
    internal static string Version=>typeof(Program).Assembly.GetName().Version!.ToString(3);
    [STAThread]
    public static int Main(string[] args) {
        try{if(TestDesktop.Required(args) && !args.Contains(TestDesktop.ChildFlag))return TestDesktop.Run(args);return Run(args.Where(a=>a!=TestDesktop.ChildFlag).ToArray());}catch(Exception error){Storage.Log(error.ToString());return 1;}
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int Run(string[] args) {
        try {
            CultureInfo.DefaultThreadCurrentCulture=CultureInfo.GetCultureInfo("en-US");
            CultureInfo.DefaultThreadCurrentUICulture=CultureInfo.GetCultureInfo("en-US");
            FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("en-US")));
            if(args.Contains("--service")){System.ServiceProcess.ServiceBase.Run(new ThermalService());return 0;}
            if(args.Length==4 && args[0]=="--service-watchdog")return ServiceWatchdog.Run(int.Parse(args[1]),long.Parse(args[2]),args[3]);
            if(args.Contains("--service-install")){ThermalService.Install();return 0;}
            if(args.Contains("--service-remove")){ThermalService.Remove();return 0;}
            if(args.Contains("--service-stop")){ThermalService.StopInstalled();return 0;}
            if(args.Contains("--self-test")) return SelfTests.Run(args.LastOrDefault()!);
            if(args.Length==2 && args[0]=="--display-roundtrip-probe") {
                var panel=DisplayControl.Discover().Single(d=>d.Internal);int original=panel.Brightness!.Value;
                var readings=new System.Collections.Generic.List<object>();
                try{foreach(int level in new[]{25,70}){DisplayControl.SetBrightness(panel,level);Thread.Sleep(250);int? actual=DisplayControl.Discover().Single(d=>d.Instance==panel.Instance).Brightness;readings.Add(new{Requested=level,Actual=actual});if(actual!=level)throw new InvalidOperationException("Readback did not confirm the requested brightness.");}}
                finally{DisplayControl.SetBrightness(panel,original);Storage.Write(Path.GetFullPath(args[1]),new{Original=original,Restored=DisplayControl.Discover().Single(d=>d.Instance==panel.Instance).Brightness,Readings=readings});}return 0;
            }
            if(args.Length==2 && args[0]=="--display-software-probe")return DisplaySoftwareProbe.Run(Path.GetFullPath(args[1]));
            if(args.Length==2 && args[0]=="--display-probe") {Storage.Write(Path.GetFullPath(args[1]),DisplayControl.Discover());return 0;}
            if(args.Length==4 && args[0]=="--display-ddc") {
                DisplayControl.DisplayProbe result;
                try{result=new(DisplayControl.ExternalDirect(args[1],args[2]=="read"?null:int.Parse(args[2])),null);}catch(Exception e){result=new(null,e.Message);}
                Storage.Write(Path.GetFullPath(args[3]),result);return result.Error is null?0:1;
            }
            if(args.Length==2 && (args[0]=="--keyboard-timeout-probe" || args[0]=="--keyboard-activity-probe"))return KeyboardTimeoutProbe.Run(Path.GetFullPath(args[1]),args[0]=="--keyboard-timeout-probe");
            if(args.Length==2 && (args[0]=="--keyboard-apply-probe" || args[0]=="--keyboard-write-probe" || args[0]=="--keyboard-cycle-probe")) {
                var trace=new System.Collections.Generic.List<string>();KeyboardLighting.Trace=trace.Add;
                string? error=null;try{var device=KeyboardLighting.Discover().Single();KeyboardLighting.Identify(device);
                    var colors=new System.Collections.Generic.Dictionary<int,(byte R,byte G,byte B)>{{0,(133,227,187)},{1,(133,227,187)},{2,(133,227,187)},{3,(133,227,187)}};
                    foreach(int level in args[0]=="--keyboard-cycle-probe"?new[]{0,100,0,100}:new[]{100}){KeyboardLighting.ApplyState(device,colors,level);if(args[0]=="--keyboard-cycle-probe")Thread.Sleep(2000);}
                }catch(Exception e){error=e.Message;}
                Storage.Write(Path.GetFullPath(args[1]),new{Error=error,Trace=trace});return error is null?0:1;
            }
            if(args.Length==2 && args[0]=="--keyboard-probe") {
                var devices=KeyboardLighting.Discover();
                var reports=devices.Select(d=>{string status;try{status=KeyboardLighting.Identify(d);}catch(Exception e){status=e.Message;}return new{d.Manufacturer,d.Product,d.Vendor,d.ProductId,d.UsagePage,d.InputLength,d.OutputLength,Status=status};}).ToArray();
                Storage.Write(Path.GetFullPath(args[1]),reports);return 0;
            }
            if(args.Length==2 && args[0]=="--gpu-probe") {
                using var sensor=new NvidiaSensor();var clock=Stopwatch.StartNew();var reading=sensor.Read();clock.Stop();double initial=clock.Elapsed.TotalMilliseconds;
                clock.Restart();var next=sensor.Read();clock.Stop();
                Storage.Write(Path.GetFullPath(args[1]),new{reading.Value,reading.At,ElapsedMs=initial,NextReadMs=clock.Elapsed.TotalMilliseconds});return reading.Valid(DateTimeOffset.Now)&&next.Valid(DateTimeOffset.Now)?0:1;
            }
            if(args.Length==3 && args[0]=="--watchdog") return Recovery.Watch(args[1],int.Parse(args[2]));
            if(args.Length==3 && args[0]=="--watchdog-demo") return Recovery.Watch(args[1],int.Parse(args[2]),true);
            if(args.Contains("--startup-enable")){Startup.Set(true);return 0;}
            if(args.Contains("--startup-disable")){Startup.Set(false);return 0;}
            if(args.Contains("--quit") || args.Contains("--quit-wait")) {
                string quitSuffix=WindowsIdentity.GetCurrent().User!.Value+(args.Contains("--demo")?".Demo":"");
                var eventNames=args.Contains("--demo")?new[]{@"Local\Aeris.Quit."+quitSuffix}:new[]{UiInstanceGuard.QuitName,@"Local\Aeris.Quit."+quitSuffix};
                foreach(string name in eventNames)try{using var signal=EventWaitHandle.OpenExisting(name);signal.Set();}catch(WaitHandleCannotBeOpenedException){}
                if(args.Contains("--quit-wait")){
                    var mutexNames=args.Contains("--demo")?new[]{@"Local\Aeris.App."+quitSuffix}:new[]{UiInstanceGuard.MutexName,@"Local\Aeris.App."+quitSuffix};
                    foreach(string name in mutexNames)try{using var running=Mutex.OpenExisting(name);try{if(!running.WaitOne(TimeSpan.FromSeconds(15)))return 1;running.ReleaseMutex();}catch(AbandonedMutexException){running.ReleaseMutex();}}catch(WaitHandleCannotBeOpenedException){}
                }
                return 0;
            }
            if(args.Length==2 && args[0]=="--hardware-discovery"){using var hardware=new WmiHardware();Storage.Write(Path.GetFullPath(args[1]),hardware.Discover());return 0;}
            bool demo=args.Contains("--demo") || args.Contains("--preview") || args.Contains("--ui-self-test") || args.Contains("--startup-self-test") || args.Contains("--service-ui-self-test");
            if(!demo && !IsAdministrator()) {
                var start=new ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=true,Verb="runas"};
                foreach(string arg in args) start.ArgumentList.Add(arg);
                Process.Start(start);return 0;
            }
            if(args.Length==2 && args[0]=="--fan-capabilities-probe"){using var hardware=new WmiHardware();Storage.Write(Path.GetFullPath(args[1]),hardware.DescribeCapabilities());return 0;}
            if(args.Length==2 && args[0]=="--thermal-capture")return ThermalCapture.Run(Path.GetFullPath(args[1]));
            if(args.Length==2 && args[0]=="--service-integration-test")return ServiceIntegrationTests.Run(args[1]);
            if(args.Length==2 && args[0]=="--service-native-probe")return NativeSustainProbe.Run(args[1]);
            if(args.Length==2 && args[0]=="--service-state"){Storage.Write(Path.GetFullPath(args[1]),new{ClientVersion=Version,State=ServiceClient.Send(),TrayStartupEnabled=Startup.Enabled});return 0;}
            if(demo && args.Length==3 && args[1]=="--ui-state"){Storage.Write(Path.GetFullPath(args[2]),TestDesktop.State());return 0;}
            string suffix=WindowsIdentity.GetCurrent().User!.Value+(demo?".Demo":"");
            if((args.Contains("--replace-running") || args.Contains("--fan-hardware-probe")) && !demo) {
                var close=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};close.ArgumentList.Add("--quit-wait");
                using var old=Process.Start(close)!;
                if(!old.WaitForExit(18000) || old.ExitCode!=0)throw new InvalidOperationException("Exit the running Aeris instance from the system tray before opening this version.");
            }
            using var instance=demo?null:new UiInstanceGuard();
            using var globalShow=demo?null:new EventWaitHandle(false,EventResetMode.AutoReset,UiInstanceGuard.ShowName);
            using var globalQuit=demo?null:new EventWaitHandle(false,EventResetMode.AutoReset,UiInstanceGuard.QuitName);
            if(instance is not null && !instance.First){if(!args.Contains("--tray"))globalShow!.Set();return 0;}
            using var mutex=new Mutex(true,@"Local\Aeris.App."+suffix,out bool first);
            using var show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\Aeris.Show."+suffix);
            using var quit=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\Aeris.Quit."+suffix);
            if(!first){show.Set();return 0;}
            if(args.Length==2 && args[0]=="--fan-hardware-probe"){using var owner=ThermalOwnership.Acquire();try{return FanHardwareProbe.Run(Path.GetFullPath(args[1]));}finally{owner.ReleaseMutex();}}
            if(!demo)Storage.Log($"Aeris 1.8.0 started: {Environment.ProcessPath}");
            var app=new System.Windows.Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.DispatcherUnhandledException+=(_,e)=>{Storage.Log(e.Exception.ToString());System.Windows.MessageBox.Show(e.Exception.Message,"Aeris");e.Handled=true;};
            using var testService=args.Contains("--service-ui-self-test")?new ServiceEngine(new DemoHardware(),new(ThermalMode.Auto,true,new(),ThermalSettings.Default),_=>{},true,()=>true,_=>{}):null;
            Func<ServiceConfiguration?,System.Threading.Tasks.Task<ServiceState>>? testTransport=testService is null?null:configuration=>System.Threading.Tasks.Task.Run(()=>{lock(testService){if(configuration is not null)testService.Configure(configuration);testService.Step();return testService.State;}});
            var window=new MainWindow(demo,show,quit,args.Contains("--startup-self-test")?new AppPreferences(ThermalMode.Max):null,testTransport,globalShow,globalQuit,testService is null?null:action=>System.Threading.Tasks.Task.Run(()=>{lock(testService){if(action=="calibration-start")testService.StartCalibration();else if(action=="calibration-cancel")testService.CancelCalibration();else if(action=="reset-peaks")testService.ResetPeaks();return testService.State;}}));
            if(args.Contains("--keyboard"))window.MainTabs.SelectedIndex=1;
            if(args.Contains("--calibration"))window.MainTabs.SelectedIndex=2;
            app.MainWindow=window;
            if(args.Contains("--light"))ThemePalette.Apply(window,AppTheme.Light);
            if(args.Contains("--dark"))ThemePalette.Apply(window,AppTheme.Dark);
            int testExit=0;
            if(args.Contains("--service-ui-self-test")){
                window.Loaded+=async(_,_)=>{testExit=await UiTests.RunService(window,args[Array.IndexOf(args,"--service-ui-self-test")+1]);window.Exit();};window.Show();
            } else if(args.Contains("--startup-self-test")) {
                var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
                timer.Tick+=(_,_)=>{timer.Stop();testExit=UiTests.RunHiddenStartup(window,args[Array.IndexOf(args,"--startup-self-test")+1]);window.Exit();};timer.Start();
            } else if(args.Contains("--ui-self-test")) {
                window.Loaded+=async(_,_)=>{int i=Array.IndexOf(args,"--ui-self-test");testExit=await UiTests.Run(window,args[i+1]);window.Exit();};
                window.Show();
            } else if(args.Contains("--preview")) {
                window.Show();
                Window? previewWindow=null;
                if(args.Contains("--picker")){previewWindow=new ColorPickerWindow(window,System.Windows.Media.Color.FromRgb(133,227,187));previewWindow.Show();}
                var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(800)};
                timer.Tick+=(_,_)=>{
                    timer.Stop();
                    int i=Array.IndexOf(args,"--preview");
                    window.SavePreview(args.Length>i+1?args[i+1]:"aeris-preview.png",previewWindow);
                    window.Exit();
                };timer.Start();
            } else if(!args.Contains("--tray")) window.Show();
            app.Run();return testExit;
        } catch(Exception e) {
            Storage.Log(e.ToString());
            if(args.Length==2 && args[0].EndsWith("-probe",StringComparison.Ordinal)){Storage.Write(Path.GetFullPath(args[1]),new{Error=e.Message});return 1;}
            if(!args.Any(a=>a.StartsWith("--service",StringComparison.Ordinal)) && !args.Contains("--watchdog") && !args.Contains("--self-test")) System.Windows.MessageBox.Show(e.Message,"Aeris",MessageBoxButton.OK,MessageBoxImage.Warning);
            return 1;
        }
    }
    public static bool IsAdministrator()=>new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
}

public sealed class Recovery {
    private string? path;
    private Journal? journal;
    private readonly bool demo;
    public Recovery(bool demo){this.demo=demo;}
    public void Arm(RestorePoint point) {
        if(demo)return;
        path=Path.Combine(Storage.DirectoryPath,$"recovery-{Environment.ProcessId}-{Guid.NewGuid():N}.json");
        journal=new(Environment.ProcessId,point,DateTimeOffset.Now);
        Storage.Write(path,journal);
        var start=new ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add("--watchdog");start.ArgumentList.Add(path);start.ArgumentList.Add(Environment.ProcessId.ToString());
        using var child=Process.Start(start) ?? throw new InvalidOperationException("Could not start independent recovery.");
        Thread.Sleep(150);
        if(child.HasExited) throw new InvalidOperationException("Independent recovery did not start.");
    }
    public bool WasRestored {
        get {
            if(path is null)return false;
            try { return Storage.Read<Journal>(path).Restored; }
            catch {return false;}
        }
    }
    public void Pulse(bool restored) {
        if(demo || path is null || journal is null)return;
        if(!restored && WasRestored) throw new InvalidOperationException("Independent recovery returned control to the firmware.");
        journal=journal with {Heartbeat=DateTimeOffset.Now,Restored=restored};
        Storage.Write(path,journal);
    }
    public static int Watch(string path,int parentId,bool simulated=false) {
        string expected=Path.GetFullPath(Storage.DirectoryPath)+Path.DirectorySeparatorChar;
        if(!Path.GetFullPath(path).StartsWith(expected,StringComparison.OrdinalIgnoreCase))return 2;
        for(;;) {
            Journal? state;
            try{state=Storage.Read<Journal>(path);}
            catch{Thread.Sleep(500);continue;}
            if(state is null || state.ParentId!=parentId)return 2;
            if(state.Restored)return 0;
            bool alive;
            try{using var parent=Process.GetProcessById(parentId);alive=!parent.HasExited;}catch{alive=false;}
            if(!alive || DateTimeOffset.Now-state.Heartbeat>TimeSpan.FromSeconds(12)) {
                for(int attempt=0;attempt<3;attempt++) {
                    try {
                        using IThermalHardware hardware=simulated?new DemoHardware():new WmiHardware();hardware.Restore(state.Original);
                        Storage.Write(path,state with {Restored=true,Heartbeat=DateTimeOffset.Now});
                        Storage.Log("Profile restored by the recovery process.");return 0;
                    } catch(Exception e){Storage.Log("Recovery failed: "+e.Message);Thread.Sleep(1000);}
                }
                return 1;
            }
            Thread.Sleep(1000);
        }
    }
}
