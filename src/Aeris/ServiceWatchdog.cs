using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace Aeris;
internal sealed class ProgressWatch {
    private TimeSpan last;
    internal ProgressWatch(TimeSpan now){last=now;}
    internal bool Expired(TimeSpan now,bool progress,bool paused){if(progress || paused || now<last)last=now;return now-last>=TimeSpan.FromSeconds(55);}
}
internal sealed class ServiceWatchdog : IDisposable {
    private readonly int parentId=Environment.ProcessId;
    private readonly string token=Guid.NewGuid().ToString("N");
    private readonly EventWaitHandle progress,stop,pause;
    private Process? child;
    private DateTime lastLaunch;
    private bool stopping;
    private static string Name(int pid,string token,string kind)=>$"Global\\Aeris.ServiceWatchdog.{pid}.{token}.{kind}";
    internal ServiceWatchdog(){
        progress=new(false,EventResetMode.AutoReset,Name(parentId,token,"Progress"));stop=new(false,EventResetMode.ManualReset,Name(parentId,token,"Stop"));pause=new(false,EventResetMode.ManualReset,Name(parentId,token,"Pause"));
        try{Launch();}catch{progress.Dispose();stop.Dispose();pause.Dispose();throw;}
    }
    private void Launch(){
        using var parent=Process.GetCurrentProcess();var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
        foreach(string argument in new[]{"--service-watchdog",parentId.ToString(CultureInfo.InvariantCulture),parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),token})start.ArgumentList.Add(argument);
        child?.Dispose();child=Process.Start(start)??throw new InvalidOperationException("Could not start the service watchdog.");lastLaunch=DateTime.UtcNow;
    }
    internal void Pulse(){if(stopping)return;progress.Set();if(child?.HasExited==true && DateTime.UtcNow-lastLaunch>TimeSpan.FromSeconds(10))try{Launch();}catch(Exception error){Storage.Log("Watchdog launch: "+error.Message);}}
    internal void Pause(bool value){if(value)pause.Set();else{progress.Set();pause.Reset();}}
    internal void Stop(){stopping=true;stop.Set();}
    public void Dispose(){Stop();try{child?.WaitForExit(2000);}catch{}child?.Dispose();progress.Dispose();stop.Dispose();pause.Dispose();}
    internal static int Run(int parentId,long started,string token){
        if(!Guid.TryParseExact(token,"N",out _) || !Program.IsAdministrator())return 2;
        bool Expected(Process parent)=>parent.StartTime.ToUniversalTime().Ticks==started && parent.SessionId==0 && string.Equals(parent.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase) && ServiceProcessId()==parentId;
        using var parent=Process.GetProcessById(parentId);if(!Expected(parent))return 2;
        using var progress=EventWaitHandle.OpenExisting(Name(parentId,token,"Progress"));using var stop=EventWaitHandle.OpenExisting(Name(parentId,token,"Stop"));using var pause=EventWaitHandle.OpenExisting(Name(parentId,token,"Pause"));
        var elapsed=Stopwatch.StartNew();var watch=new ProgressWatch(elapsed.Elapsed);
        while(!parent.HasExited){
            int signal=WaitHandle.WaitAny(new WaitHandle[]{stop,progress},500);if(signal==0)return 0;
            if(watch.Expired(elapsed.Elapsed,signal==1,pause.WaitOne(0))){
                if(stop.WaitOne(0) || pause.WaitOne(0))continue;
                if(!Expected(parent))return 2;
                Storage.Log("Service watchdog: no worker progress for 55 seconds; terminating the verified Aeris service so Windows recovery can restart it.");
                parent.Kill();return 0;
            }
        }
        return 0;
    }
    [StructLayout(LayoutKind.Sequential)]private struct Status {internal uint Type,State,Accepted,Win32Exit,ServiceExit,Checkpoint,WaitHint,Pid,Flags;}
    private static int ServiceProcessId(){
        IntPtr manager=OpenSCManager(null,null,1);if(manager==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
        try{IntPtr service=OpenService(manager,ThermalService.Name,4);if(service==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());try{if(!QueryServiceStatusEx(service,0,out var status,Marshal.SizeOf<Status>(),out _))throw new Win32Exception(Marshal.GetLastWin32Error());return checked((int)status.Pid);}finally{CloseServiceHandle(service);}}
        finally{CloseServiceHandle(manager);}
    }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr OpenSCManager(string? machine,string? database,uint access);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr OpenService(IntPtr manager,string name,uint access);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool QueryServiceStatusEx(IntPtr service,int level,out Status status,int length,out int needed);
    [DllImport("advapi32.dll")]private static extern bool CloseServiceHandle(IntPtr handle);
}
