using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Aeris;
internal static class KeyboardTimeoutProbe {
    public static int Run(string output,bool hardware){
        var app=new System.Windows.Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};var trace=new List<string>();var readings=new List<object>();
        KeyboardLighting.Trace=trace.Add;var panel=new KeyboardPanel{PersistPreferences=false,Demo=!hardware};KeyboardActivity? observer=null;bool passed=false;string? error=null;long started=Environment.TickCount64;
        app.Dispatcher.BeginInvoke(new Action(async()=>{
            try{
                await panel.InitializeAsync();if(!hardware)observer=new KeyboardActivity();if(hardware && panel.ObservedIdle is null)throw new InvalidOperationException("Raw Input monitoring is unavailable.");
                panel.KeyboardTimeout.SelectedValue="30";panel.KeyboardBrightness.Value=100;panel.ApplyKeyboardButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(1500);KeyboardLighting.Trace=trace.Add;

                while(Environment.TickCount64-started<65000){
                    if(observer is not null)await panel.TickIdle(observer.IdleMilliseconds);
                    readings.Add(new{ElapsedMs=Environment.TickCount64-started,IdleMs=observer?.IdleMilliseconds??panel.ObservedIdle,TimedOut=panel.TimedOut,Pending=panel.NativePending,Status=panel.KeyboardStatus.Text});
                    if(panel.TimedOut && !panel.NativePending){passed=true;await Task.Delay(3000);break;}await Task.Delay(500);
                }
                if(!passed)error="The timeout did not expire during the test; keyboard or touchpad activity may have reset the timer.";
            }catch(Exception e){error=e.ToString();}
            finally{
                observer?.Dispose();panel.StopTimers();Storage.Write(output,new{Hardware=hardware?"native":"simulated; real Raw Input",Passed=passed,Error=error,TimeoutSeconds=30,Readings=readings,Trace=trace,At=DateTimeOffset.Now});app.Shutdown();
            }
        }));app.Run();return passed?0:1;
    }
}
