using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Aeris;
internal static class FanHardwareProbe {
    public static int Run(string output){
        using var hardware=new WmiHardware();var recovery=new Recovery(false);var controller=new ThermalController(hardware,recovery.Arm,recovery.Pulse);
        var measurements=new List<object>();Snapshot? before=null,after=null;bool native=false,restored=false,leftMaximum=false;int maxRpm50=0,maxRpm51=0;string? error=null;double commandMs=0;
        try{
            before=hardware.Read(false);var clock=Stopwatch.StartNew();controller.Select(ThermalMode.Max);controller.Tick(before,false);commandMs=clock.Elapsed.TotalMilliseconds;native=controller.NativeMaximum;
            foreach(int at in new[]{0,500,1000,1500,2000,2500,3000,4000,5000,6000}){
                int remaining=at-(int)clock.ElapsedMilliseconds;if(remaining>0)Thread.Sleep(remaining);
                var sample=hardware.Read(false);controller.Tick(sample,false);maxRpm50=Math.Max(maxRpm50,sample.Fans.Single(f=>f.Id==50).Rpm);maxRpm51=Math.Max(maxRpm51,sample.Fans.Single(f=>f.Id==51).Rpm);measurements.Add(new{ElapsedMs=clock.ElapsedMilliseconds,sample.Profile,sample.Principal,sample.Fans,Native=controller.NativeMaximum});
            }
            controller.Select(ThermalMode.Auto);controller.Tick(hardware.Read(false),false);leftMaximum=!controller.NativeMaximum;
        }catch(Exception e){error=e.ToString();}
        finally{
            try{controller.Emergency();after=hardware.Read(false);restored=before is not null && after.Profile==before.Profile && after.Fans.All(f=>before.Fans.Single(b=>b.Id==f.Id).Boost==f.Boost);}catch(Exception e){error=(error??"")+" Restore: "+e;}
            Storage.Write(output,new{Passed=error is null && native && restored && leftMaximum && maxRpm50>=4500 && maxRpm51>=4500,Error=error,NativeMaximum=native,CommandMs=commandMs,MaxRpm50=maxRpm50,MaxRpm51=maxRpm51,LeftMaximum=leftMaximum,Restored=restored,Before=before,Measurements=measurements,After=after,At=DateTimeOffset.Now});
        }
        return error is null && native && restored && leftMaximum && maxRpm50>=4500 && maxRpm51>=4500?0:1;
    }
}
