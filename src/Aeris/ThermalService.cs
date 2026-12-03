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
public record ServiceState(Snapshot? Sample,ThermalMode Mode,bool Active,bool NativeMaximum,int? AppliedBoost,ServiceConfiguration Configuration,string? Error,bool ExternalOverride=false);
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
    internal ServiceState State {get;private set;}
    internal ServiceEngine(IThermalHardware hardware,ServiceConfiguration config,Action<ServiceConfiguration> save,bool demo=false){this.hardware=hardware;this.save=save;recovery=new(demo);controller=new(hardware,recovery.Arm,recovery.Pulse);State=new(null,config.Mode,false,false,null,config.Validated(),null);}
    internal void Configure(ServiceConfiguration config){config=config.Validated();save(config);State=State with{Configuration=config,Mode=config.Mode};pending=true;}
    internal void Suspend(){controller.Emergency();suspended=true;State=State with{Mode=State.Configuration.Mode,Active=controller.Active,NativeMaximum=false,AppliedBoost=null,ExternalOverride=false};}
    internal void Resume(){suspended=false;pending=true;}
    internal void Step(){
        if(suspended)return;
        Snapshot? sample=null;
        try{
            var config=State.Configuration;
            if(controller.Active && recovery.WasRestored){controller.Pause("Independent recovery restored BIOS control. Select your mode again to resume boost.");pending=false;started=true;throw new InvalidOperationException("Recovery restored BIOS control. Select a mode to resume.");}
            sample=hardware.Read(config.DetectRtx);
            if(pending || !started){controller.Configure(config.Response);controller.ConfigureCurves(config.Curves);controller.Select(config.Mode);pending=false;started=true;}
            controller.Tick(sample,config.DetectRtx);
            State=new(sample,controller.Mode,controller.Active,controller.NativeMaximum,controller.AppliedBoost,config,controller.FaultReason,controller.ExternalOverride);
        }catch(Exception e){try{controller.Pause(e.Message);}catch(Exception restore){Storage.Log(restore.ToString());}State=State with{Sample=null,Mode=State.Configuration.Mode,Active=controller.Active,NativeMaximum=false,AppliedBoost=null,Error=e.Message,ExternalOverride=false};Storage.Log("Thermal service: "+e+"\nThermal snapshot: "+JsonSerializer.Serialize(sample??State.Sample));}
    }
    public void Dispose(){try{controller.Emergency();}finally{hardware.Dispose();}}
}
internal sealed class ThermalService : ServiceBase {
    internal const string Name="AerisThermal";
    internal const string PipeName="Aeris.Thermal.v1";
    internal static string DataDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Aeris");
    private static string ConfigPath=>Path.Combine(DataDirectory,"service.json");
    private readonly CancellationTokenSource stop=new();
    private readonly object gate=new();
    private ServiceEngine? engine;
    private Task? worker,server;
    internal ThermalService(){ServiceName=Name;CanStop=true;CanShutdown=true;CanHandlePowerEvent=true;AutoLog=false;}
    internal static void SecureDirectory(){
        var directory=Directory.CreateDirectory(DataDirectory);var security=new DirectorySecurity();security.SetAccessRuleProtection(true,false);
        if((directory.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("The service data directory cannot be a link.");
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null));
        foreach(var sid in new[]{WellKnownSidType.LocalSystemSid,WellKnownSidType.BuiltinAdministratorsSid})security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid,null),FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        directory.SetAccessControl(security);
        foreach(var name in new[]{"service.json","service.json.tmp"}){
            var file=new FileInfo(Path.Combine(DataDirectory,name));if(!file.Exists)continue;
            if((file.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Service configuration files cannot be links.");
            var fileSecurity=new FileSecurity();fileSecurity.SetAccessRuleProtection(true,false);fileSecurity.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null));
            foreach(var sid in new[]{WellKnownSidType.LocalSystemSid,WellKnownSidType.BuiltinAdministratorsSid})fileSecurity.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid,null),FileSystemRights.FullControl,AccessControlType.Allow));
            file.SetAccessControl(fileSecurity);
        }
    }
    internal static ServiceConfiguration LoadConfiguration(){try{return Storage.Read<ServiceConfiguration>(ConfigPath)!.Validated();}catch{return ServiceConfiguration.Default;}}
    protected override void OnStart(string[] args){
        SecureDirectory();
        worker=Task.Factory.StartNew(()=>{
            try{using var owner=ThermalOwnership.Acquire();try{
                lock(gate)engine=new(new WmiHardware(),LoadConfiguration(),c=>Storage.Write(ConfigPath,c));
                while(!stop.IsCancellationRequested){int interval;lock(gate){engine.Step();interval=engine.State.Configuration.Response.PollIntervalMs;}stop.Token.WaitHandle.WaitOne(interval);}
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
                lock(gate){if(engine is null)throw new InvalidOperationException("Fan service is starting.");var command=JsonSerializer.Deserialize<ServiceRequest>(request)??throw new InvalidDataException("Empty request.");
                    if(command.Operation=="configure")engine.Configure(command.Configuration??throw new InvalidDataException("Missing configuration."));
                    else if(command.Operation!="get")throw new InvalidDataException("Unknown service operation.");
                    if(command.Operation=="configure")engine.Step();state=engine.State;
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(state).AsMemory(),timeout.Token);
            }catch(OperationCanceledException){}catch(Exception e){Storage.Log("Service IPC: "+e.Message);await Task.Delay(200);}
        }
    }
    internal static async Task<string> ReadBounded(StreamReader reader,CancellationToken token){var text=new StringBuilder();var buffer=new char[1];while(text.Length<65536){int count=await reader.ReadAsync(buffer.AsMemory(),token);if(count==0 || buffer[0]=='\n')return text.ToString();text.Append(buffer[0]);}throw new InvalidDataException("Service message is too large.");}
    protected override void OnStop(){stop.Cancel();if(worker is not null && !worker.Wait(15000))throw new System.TimeoutException("Fan control is still stopping; recovery remains armed.");server?.Wait(5000);}
    protected override void OnShutdown()=>OnStop();
    protected override bool OnPowerEvent(PowerBroadcastStatus status){lock(gate){if(status==PowerBroadcastStatus.Suspend)engine?.Suspend();else if(status is PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeSuspend or PowerBroadcastStatus.ResumeCritical)engine?.Resume();}return true;}
    internal static bool Installed{get{using var service=new ServiceController(Name);try{_ = service.Status;return true;}catch(InvalidOperationException){return false;}}}
    internal static void Install(){
        if(!Program.IsAdministrator())throw new InvalidOperationException("Administrator access is required.");
        SecureDirectory();
        if(!File.Exists(ConfigPath)){var prefs=AppPreferences.Load();Storage.Write(ConfigPath,new ServiceConfiguration(prefs.LastMode,prefs.DetectRtx,ResponseSettings.Load(),ThermalSettings.Load()));}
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
    internal static ServiceState Send(ServiceConfiguration? configuration=null,string pipeName=ThermalService.PipeName){
        using var timeout=new CancellationTokenSource(6000);
        // Request individual rights: GENERIC_WRITE also requests CreateNewInstance on Windows.
        using var pipe=new NamedPipeClientStream(".",pipeName,PipeAccessRights.ReadWrite|PipeAccessRights.Synchronize,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification,HandleInheritability.None);
        pipe.Connect(1500);
        using var writer=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true};using var reader=new StreamReader(pipe,Encoding.UTF8,false,4096,true);
        writer.WriteLine(JsonSerializer.Serialize(new ServiceRequest(configuration is null?"get":"configure",configuration)));
        return JsonSerializer.Deserialize<ServiceState>(ThermalService.ReadBounded(reader,timeout.Token).GetAwaiter().GetResult())??throw new InvalidDataException("No response from fan service.");
    }
}
