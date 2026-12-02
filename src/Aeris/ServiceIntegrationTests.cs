using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.ServiceProcess;
using System.Threading;

namespace Aeris;
internal static class ServiceIntegrationTests {
    internal static int Run(string output){
        var checks=new List<object>();int failed=0;ServiceConfiguration? original=null;
        void Check(string name,bool passed){checks.Add(new{name,passed});if(!passed)failed++;}
        try{
            using var service=new ServiceController(ThermalService.Name);Check("Service is running automatically",service.Status==ServiceControllerStatus.Running && service.StartType==ServiceStartMode.Automatic);
            var state=ServiceClient.Send();original=state.Configuration;
            Check("Service reads the hardware in session zero",state.Sample is not null && state.Sample.Principal.Valid(DateTimeOffset.Now) && state.Sample.Fans.Length==2 && state.Error is null);
            state=ServiceClient.Send(original with{Mode=ThermalMode.Max});Thread.Sleep(3000);state=ServiceClient.Send();
            Check("Native Max is applied through service IPC",state.Mode==ThermalMode.Max && state.NativeMaximum && state.AppliedBoost==100 && state.Sample?.Profile==171);
            Check("Both physical fans respond to the service",state.Sample is not null && Array.TrueForAll(state.Sample.Fans,f=>f.Rpm>0));
            service.Stop();service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(20));service.Start();service.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(20));
            for(int i=0;i<20;i++){try{state=ServiceClient.Send();if(state.Mode==ThermalMode.Max && state.Sample is not null)break;}catch{}Thread.Sleep(500);}
            Check("Service restart restores the saved mode without a window",state.Mode==ThermalMode.Max && state.NativeMaximum && state.Configuration.Mode==ThermalMode.Max);
            var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("--tray");using var ui=Process.Start(start)!;Thread.Sleep(2000);
            Check("Tray interface connects without taking fan ownership",!ui.HasExited && ServiceClient.Send().Mode==ThermalMode.Max);
            var quit=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};quit.ArgumentList.Add("--quit-wait");using var close=Process.Start(quit)!;close.WaitForExit(18000);
            Check("Closing the interface leaves cooling active",close.ExitCode==0 && ui.WaitForExit(2000) && ServiceClient.Send().Mode==ThermalMode.Max);
        }catch(Exception e){failed++;checks.Add(new{name="Service integration",passed=false,error=e.ToString()});}
        finally{if(original is not null){try{var restored=ServiceClient.Send(original);Check("Original service preference is restored",restored.Configuration==original || restored.Configuration.Mode==original.Mode && restored.Error is null);}catch(Exception e){failed++;checks.Add(new{name="Restore service preference",passed=false,error=e.ToString()});}}}
        Storage.Write(System.IO.Path.GetFullPath(output),new{passed=checks.Count-failed,failed,tests=checks,at=DateTimeOffset.Now,rebootTested=false});return failed==0?0:1;
    }
}
