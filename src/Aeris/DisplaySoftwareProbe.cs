using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Forms=System.Windows.Forms;

namespace Aeris;
internal static class DisplaySoftwareProbe {
    public static int Run(string output){
        var app=new System.Windows.Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};bool passed=false;string? error=null;OverlayInfo[]? overlays=null;bool restored=false;
        app.Dispatcher.BeginInvoke(new Action(async()=>{
            using var dimmer=new SoftwareDimmer();
            try{
                var target=DisplayControl.Discover().Single(d=>d.SoftwareDimming);var bounds=Forms.Screen.AllScreens.Single(s=>s.DeviceName==target.DeviceName).Bounds;
                dimmer.Apply(target,70);await Task.Delay(2500);overlays=dimmer.Inspect();var overlay=overlays.Single();
                if(overlay.Device!=target.DeviceName || overlay.Left!=bounds.Left || overlay.Top!=bounds.Top || overlay.Width!=bounds.Width || overlay.Height!=bounds.Height || !overlay.ClickThrough || !overlay.NoActivate || Math.Abs(overlay.Opacity-0.3)>0.001)throw new InvalidOperationException("The dimming overlay has incorrect bounds or interaction styles.");
                dimmer.Reset();restored=dimmer.Inspect().Length==0 && dimmer.Level(target.DeviceName)==100;passed=restored;
            }catch(Exception e){error=e.ToString();}
            finally{dimmer.Reset();Storage.Write(output,new{Passed=passed,Error=error,HardwareWrites=false,Overlays=overlays,Restored=restored,At=DateTimeOffset.Now});app.Shutdown();}
        }));app.Run();return passed?0:1;
    }
}
