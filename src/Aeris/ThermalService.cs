using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Aeris;
public record ServiceConfiguration(ThermalMode Mode,bool DetectRtx,ResponseSettings Response,ThermalSettings Curves) {
    public static ServiceConfiguration Default=>new(ThermalMode.Firmware,true,new(),ThermalSettings.Default);
    public ServiceConfiguration Validated(){if(!Enum.IsDefined(Mode))throw new ArgumentException("Unknown fan mode.");return this with{Response=Response.Checked(),Curves=Curves.Validated()};}
}
public record ServiceState(Snapshot? Sample,ThermalMode Mode,bool Active,bool NativeMaximum,int? AppliedBoost,ServiceConfiguration Configuration,string? Error,bool ExternalOverride=false,CalibrationState? Calibration=null,CalibrationDevice? Device=null,string? RequestError=null,ThermalHistory? History=null,string? DiagnosticError=null,ControlRecovery? Recovery=null);
internal record ServiceRequest(string Operation,ServiceConfiguration? Configuration=null);
internal static class ThermalOwnership {
    internal static Mutex Acquire(){var mutex=new Mutex(false,@"Global\Aeris.ThermalOwner");try{try{if(!mutex.WaitOne(0))throw new InvalidOperationException("Another Aeris fan controller is running. Close it before starting this controller.");}catch(AbandonedMutexException){}return mutex;}catch{mutex.Dispose();throw;}}
}
internal sealed class ServiceEngine : IDisposable {
    private readonly IThermalHardware hardware;
    private readonly ThermalController controller;
    private readonly Recovery recovery;
    private readonly Action<ServiceConfiguration> save;
    private bool pending=true,started,suspended;
    private ServiceState state=null!;
    internal ServiceState State {get=>Volatile.Read(ref state);private set=>Volatile.Write(ref state,value);}
    private FanCalibration? calibration;
    private readonly bool demo;
    private readonly Func<bool> ac;
    private readonly Action<CalibrationReport> saveCalibration;
    private readonly TelemetryRecorder telemetry;
    private readonly AutomaticRecovery automatic=new();
    private readonly Func<DateTimeOffset> clock;
    internal ServiceEngine(IThermalHardware hardware,ServiceConfiguration config,Action<ServiceConfiguration> save,bool demo=false,Func<bool>? ac=null,Action<CalibrationReport>? saveCalibration=null,Func<DateTimeOffset>? clock=null){this.demo=demo;this.clock=clock??(()=>DateTimeOffset.Now);this.ac=ac??(demo?()=>true:FanCalibration.OnAc);this.saveCalibration=saveCalibration??(demo?_=>{}:CalibrationStore.Save);this.hardware=hardware;this.save=save;recovery=new(demo);controller=new(hardware,recovery.Arm,recovery.Pulse);telemetry=new(demo?null:ThermalService.DataDirectory);State=new(null,config.Mode,false,false,null,config.Validated(),null,History:telemetry.History);}
    internal void ResetPeaks(){telemetry.ResetPeaks();State=State with{History=telemetry.History};}
    internal void Configure(ServiceConfiguration config){config=config.Validated();save(config);if(calibration?.State.Running==true)calibration.Cancel("Calibration cancelled by an explicit settings or mode change.");State=State with{Configuration=config,Mode=config.Mode};automatic.Reset();pending=true;}
    internal void Suspend(){if(calibration?.State.Running==true)calibration.Cancel("Calibration stopped for system suspend.");controller.Emergency();suspended=true;State=State with{Mode=State.Configuration.Mode,Active=controller.Active,NativeMaximum=false,AppliedBoost=null,ExternalOverride=false};}
    internal void Resume(){suspended=false;automatic.Reset();pending=true;}
    internal void StartCalibration(){
        if(calibration?.State.Running==true)throw new InvalidOperationException("A calibration is already running.");
        if(calibration?.State.Report?.BaselineRestored==false)throw new InvalidOperationException("Recovery of the previous calibration is still pending.");
        if(hardware is not ICalibrationHardware probe)throw new NotSupportedException("Hardware discovery is not available for this backend.");
        var device=probe.Discover();var sample=hardware.Read(true);var blocked=FanCalibration.BlockReason(device,sample,ac(),DateTimeOffset.Now);if(blocked is not null)throw new InvalidOperationException(blocked);
        try{controller.Emergency();sample=hardware.Read(true);calibration=new(hardware,device,sample,ac,saveCalibration,demo,DateTimeOffset.Now);State=State with{Calibration=calibration.State,Device=device,Error=null};}
        catch{pending=true;throw;}
    }
    internal void CancelCalibration(){if(calibration is not null){calibration.Cancel();pending=calibration.State.Report?.BaselineRestored==true;State=State with{Calibration=calibration.State};}}
    private CalibrationDevice? Device=>(hardware as ICalibrationHardware)?.Discover();
    private string? loadedFingerprint;
    private CalibrationState? savedState;
    private CalibrationState? Calibration(CalibrationDevice? device){
        if(calibration is not null)return calibration.State;
        if(!demo && device is not null && loadedFingerprint!=device.Fingerprint){loadedFingerprint=device.Fingerprint;var report=CalibrationStore.Load(device.Fingerprint);savedState=report is null?null:new("Saved","A matching calibration is available for this hardware and BIOS.",100,false,device,report);}
        return savedState;
    }
    internal void Step(){
        if(suspended)return;
        Snapshot? sample=null;
        var now=clock();bool attemptDue=automatic.Pending && now>=automatic.NextAttempt;
        try{
            var config=State.Configuration;
            if(!automatic.Pending && controller.Active && recovery.WasRestored)throw new InvalidOperationException("Independent watchdog restored BIOS control. Automatic recovery is checking the saved mode.");
            if(automatic.RefreshDue(now) && hardware is IReconnectableHardware connection)connection.Reconnect();
            sample=hardware.Read(calibration?.State.Running==true || config.DetectRtx);
            if(calibration?.State.Running==true){calibration.Tick(sample,DateTimeOffset.Now);if(!calibration.State.Running)pending=calibration.State.Report?.BaselineRestored==true;State=new(sample,config.Mode,calibration.State.Running,false,null,config,calibration.State.Report?.Error,false,calibration.State,Device);return;}
            var device=Device;
            if(calibration?.State.Report?.BaselineRestored==false){State=new(sample,config.Mode,false,false,null,config,"Calibration recovery is pending. Retry restoration before resuming custom boost.",false,calibration.State,device);return;}
            if(config.Mode!=ThermalMode.Firmware && device?.CalibrationRequired==true){State=new(sample,config.Mode,false,false,null,config,"Calibrate this hardware before enabling custom fan boost.",false,Calibration(device),device);return;}
            if(automatic.Pending){
                if(!automatic.Ready(sample,config,now)){State=new(sample,config.Mode,controller.Active,false,null,config,automatic.State.LastFault,false,Calibration(device),device);return;}
                // A failed restoration must finish before any positive boost is reapplied.
                controller.Emergency();pending=true;
            }
            if(pending || !started){controller.Configure(config.Response);controller.ConfigureCurves(config.Curves);controller.Select(config.Mode);pending=false;started=true;}
            controller.Tick(sample,config.DetectRtx,now);
            if(automatic.Healthy(now))Storage.Log($"Automatic fan recovery succeeded; selected mode {config.Mode} was retained.");
            State=new(sample,controller.Mode,controller.Active,controller.NativeMaximum,controller.AppliedBoost,config,controller.FaultReason,controller.ExternalOverride,Calibration(device),device);
        }catch(Exception e){
            bool schedule=!automatic.Pending || attemptDue;
            if(calibration?.State.Running==true){calibration.Cancel(e.Message);pending=true;}
            if(schedule){try{controller.Pause(e.Message);}catch(Exception restore){Storage.Log(restore.ToString());}automatic.Failed(e,now);Storage.Log("Thermal service: "+e+"\nThermal snapshot: "+JsonSerializer.Serialize(sample??State.Sample));}
            State=State with{Sample=sample,Mode=State.Configuration.Mode,Active=controller.Active,NativeMaximum=false,AppliedBoost=null,Error=e.Message,ExternalOverride=false,Calibration=calibration?.State,Device=Device};
        }
        finally{try{State=State with{History=telemetry.Record(State,sample),DiagnosticError=telemetry.Error,Recovery=automatic.State};}catch(Exception error){State=State with{DiagnosticError="Diagnostic history unavailable: "+error.Message,Recovery=automatic.State};}}
    }
    public void Dispose(){try{if(calibration is not null)calibration.Cancel("Calibration stopped with the fan service.");controller.Emergency();}finally{hardware.Dispose();telemetry.Dispose();}}
}
internal sealed class ThermalService : ServiceBase {
    internal const string Name="AerisThermal";
    internal const string PipeName="Aeris.Thermal.v1";
    internal static string DataDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Aeris");
    private static string ConfigPath=>Path.Combine(DataDirectory,"service.json");
    private readonly CancellationTokenSource stop=new();
    private readonly object gate=new();
    private volatile ServiceEngine? engine;
    private Task? worker,server;
    private ServiceWatchdog? watchdog;
    internal ThermalService(){ServiceName=Name;CanStop=true;CanShutdown=true;CanHandlePowerEvent=true;AutoLog=false;}
    internal static void SecureDirectory(){
        var directory=Directory.CreateDirectory(DataDirectory);var security=new DirectorySecurity();security.SetAccessRuleProtection(true,false);
        if((directory.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("The service data directory cannot be a link.");
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null));
        foreach(var sid in new[]{WellKnownSidType.LocalSystemSid,WellKnownSidType.BuiltinAdministratorsSid})security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid,null),FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        directory.SetAccessControl(security);
        foreach(var name in new[]{"service.json","service.json.tmp","service.backup.json"}){
            var file=new FileInfo(Path.Combine(DataDirectory,name));if(!file.Exists)continue;
            if((file.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Service configuration files cannot be links.");
            var fileSecurity=new FileSecurity();fileSecurity.SetAccessRuleProtection(true,false);fileSecurity.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null));
            foreach(var sid in new[]{WellKnownSidType.LocalSystemSid,WellKnownSidType.BuiltinAdministratorsSid})fileSecurity.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid,null),FileSystemRights.FullControl,AccessControlType.Allow));
            file.SetAccessControl(fileSecurity);
        }
    }
    internal static ServiceConfiguration LoadConfiguration()=>ThermalConfigurationStore.Load(DataDirectory);
    protected override void OnStart(string[] args){
        SecureDirectory();
        watchdog=new ServiceWatchdog();
        worker=Task.Factory.StartNew(()=>{
            try{using var owner=ThermalOwnership.Acquire();try{
                lock(gate){var saved=LoadConfiguration();ThermalConfigurationStore.Backup(DataDirectory,saved);engine=new(new WmiHardware(),saved,c=>ThermalConfigurationStore.Save(DataDirectory,c));}
                while(!stop.IsCancellationRequested){int interval;lock(gate){engine.Step();interval=engine.State.Configuration.Response.PollIntervalMs;}watchdog?.Pulse();stop.Token.WaitHandle.WaitOne(interval);}
            }finally{lock(gate){engine?.Dispose();engine=null;}owner.ReleaseMutex();}}
            catch(Exception e){Storage.Log(e.ToString());Environment.Exit(1);}
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        server=Task.Run(Serve);
    }
    private async Task Serve(){
        while(!stop.IsCancellationRequested){
            try{
                var security=new PipeSecurity();security.SetAccessRuleProtection(true,false);
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),PipeAccessRights.FullControl,AccessControlType.Allow));
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),PipeAccessRights.ReadWrite|PipeAccessRights.Synchronize,AccessControlType.Allow));
                using var pipe=NamedPipeServerStreamAcl.Create(PipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.FirstPipeInstance,4096,4096,security);
                await pipe.WaitForConnectionAsync(stop.Token);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);timeout.CancelAfter(4000);
                using var reader=new StreamReader(pipe,Encoding.UTF8,false,4096,true);using var writer=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true};
                string request=await ReadBounded(reader,timeout.Token);ServiceState state;
                var command=JsonSerializer.Deserialize<ServiceRequest>(request)??throw new InvalidDataException("Empty request.");
                var current=engine??throw new InvalidOperationException("Fan service is starting.");
                if(command.Operation=="get")state=current.State;
                else{
                    lock(gate){
                        current=engine??throw new InvalidOperationException("Fan service is stopping.");
                        try{
                            switch(command.Operation){
                                case "configure":current.Configure(command.Configuration??throw new InvalidDataException("Missing configuration."));current.Step();break;
                                case "calibration-start":current.StartCalibration();break;
                                case "calibration-cancel":current.CancelCalibration();break;
                                case "reset-peaks":current.ResetPeaks();break;
                                default:throw new InvalidDataException("Unknown service operation.");
                            }
                            state=current.State;
                        }catch(Exception error){state=current.State with{RequestError=error.Message};Storage.Log("Service request: "+error);}
                    }
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(state).AsMemory(),timeout.Token);
            }catch(OperationCanceledException){}catch(Exception e){Storage.Log("Service IPC: "+e.Message);await Task.Delay(200);}
        }
    }
    internal static async Task<string> ReadBounded(StreamReader reader,CancellationToken token){var text=new StringBuilder();var buffer=new char[1];while(text.Length<1_048_576){int count=await reader.ReadAsync(buffer.AsMemory(),token);if(count==0 || buffer[0]=='\n')return text.ToString();text.Append(buffer[0]);}throw new InvalidDataException("Service message is too large.");}
    protected override void OnStop(){watchdog?.Stop();stop.Cancel();if(worker is not null && !worker.Wait(15000))throw new System.TimeoutException("Fan control is still stopping; recovery remains armed.");server?.Wait(5000);watchdog?.Dispose();watchdog=null;}
    protected override void OnShutdown()=>OnStop();
    protected override bool OnPowerEvent(PowerBroadcastStatus status){if(status==PowerBroadcastStatus.Suspend)watchdog?.Pause(true);else if(status is PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeSuspend or PowerBroadcastStatus.ResumeCritical)watchdog?.Pause(false);lock(gate){if(status==PowerBroadcastStatus.Suspend)engine?.Suspend();else if(status is PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeSuspend or PowerBroadcastStatus.ResumeCritical)engine?.Resume();}return true;}
    internal static bool Installed{get{using var service=new ServiceController(Name);try{_ = service.Status;return true;}catch(InvalidOperationException){return false;}}}
    internal static void Install(){
        if(!Program.IsAdministrator())throw new InvalidOperationException("Administrator access is required.");
        SecureDirectory();
        if(!File.Exists(ConfigPath) && !File.Exists(Path.Combine(DataDirectory,"service.backup.json"))){var prefs=AppPreferences.Load();ThermalConfigurationStore.Save(DataDirectory,new ServiceConfiguration(prefs.LastMode,prefs.DetectRtx,ResponseSettings.Load(),ThermalSettings.Load()));}
        if(Installed){using var old=new ServiceController(Name);if(old.Status!=ServiceControllerStatus.Stopped){old.Stop();old.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(20));}}
        RunSc(Installed?"config":"create",Name,"binPath=","\""+Environment.ProcessPath+"\" --service","start=","auto","obj=","LocalSystem","depend=","Winmgmt","DisplayName=","Aeris Thermal Control");
        RunSc("description",Name,"Controls cooling before sign-in. The Aeris tray interface connects after sign-in.");
        RunSc("failure",Name,"reset=","86400","actions=","restart/15000/restart/30000/restart/60000");
        using var service=new ServiceController(Name);service.Start();service.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(20));
    }
    internal static void Remove(){if(!Installed)return;using var service=new ServiceController(Name);if(service.Status!=ServiceControllerStatus.Stopped){service.Stop();service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(20));}RunSc("delete",Name);}
    internal static void StopInstalled(){if(!Installed)return;using var service=new ServiceController(Name);if(service.Status!=ServiceControllerStatus.Stopped){service.Stop();service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(20));}}
    private static void RunSc(params string[] args){var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"sc.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var arg in args)start.ArgumentList.Add(arg);using var process=Process.Start(start)!;string output=process.StandardOutput.ReadToEnd();process.WaitForExit();if(process.ExitCode!=0)throw new InvalidOperationException("Service registration failed: "+output);}
}
internal static class ServiceClient {
    internal static ServiceState Send(ServiceConfiguration? configuration=null,string pipeName=ThermalService.PipeName)=>Request(new(configuration is null?"get":"configure",configuration),pipeName);
    internal static ServiceState Action(string operation)=>Request(new(operation),ThermalService.PipeName);
    private static ServiceState Request(ServiceRequest request,string pipeName){
        using var timeout=new CancellationTokenSource(6000);
        // Request individual rights: GENERIC_WRITE also requests CreateNewInstance on Windows.
        using var pipe=new NamedPipeClientStream(".",pipeName,PipeAccessRights.ReadWrite|PipeAccessRights.Synchronize,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification,HandleInheritability.None);
        pipe.Connect(1500);
        using var writer=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true};using var reader=new StreamReader(pipe,Encoding.UTF8,false,4096,true);
        writer.WriteLine(JsonSerializer.Serialize(request));
        var state=JsonSerializer.Deserialize<ServiceState>(ThermalService.ReadBounded(reader,timeout.Token).GetAwaiter().GetResult())??throw new InvalidDataException("No response from fan service.");if(state.RequestError is not null)throw new InvalidOperationException(state.RequestError);return state;
    }
}
