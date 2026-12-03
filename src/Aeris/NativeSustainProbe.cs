using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Aeris;
internal static class NativeSustainProbe {
    internal static int Run(string output){
        ServiceConfiguration? original=null,requested=null;bool restored=false,interrupted=false;string? error=null;
        var samples=new List<object>();int maximum50=0,maximum51=0;var clock=Stopwatch.StartNew();
        void Save(bool complete)=>Storage.Write(Path.GetFullPath(output),new{Version=Program.Version,Complete=complete,ElapsedSeconds=clock.Elapsed.TotalSeconds,MaximumRpm50=maximum50,MaximumRpm51=maximum51,Original=original,Restored=restored,Interrupted=interrupted,Error=error,Samples=samples,At=DateTimeOffset.Now});
        try{
            var state=ServiceClient.Send();original=state.Configuration;requested=original with{Mode=ThermalMode.Max};
            state=ServiceClient.Send(requested);Save(false);
            for(int i=0;i<=120;i++){
                state=ServiceClient.Send();
                if(JsonSerializer.Serialize(state.Configuration)!=JsonSerializer.Serialize(requested)){interrupted=true;break;}
                samples.Add(new{Seconds=clock.Elapsed.TotalSeconds,state.Mode,state.Active,state.NativeMaximum,state.ExternalOverride,state.Error,state.Sample});
                if(state.Sample is not null){maximum50=Math.Max(maximum50,state.Sample.Fans.First(f=>f.Id==50).Rpm);maximum51=Math.Max(maximum51,state.Sample.Fans.First(f=>f.Id==51).Rpm);}
                Save(false);
                if(state.Error is not null || clock.Elapsed>TimeSpan.FromSeconds(6) && (!state.NativeMaximum || state.Sample?.Profile!=171))throw new InvalidOperationException(state.Error??"Native Game Shift is no longer active.");
                if(i<120)Thread.Sleep(1000);
            }
        }catch(Exception e){error=e.ToString();}
        finally{
            if(original is not null && requested is not null){try{
                var current=ServiceClient.Send();
                if(JsonSerializer.Serialize(current.Configuration)==JsonSerializer.Serialize(requested)){var result=ServiceClient.Send(original);restored=result.Configuration.Mode==original.Mode && result.Error is null;}
                else interrupted=true;
            }catch(Exception e){error=(error??"")+" Restore: "+e;}}
            Save(true);
        }
        return error is null && (restored || interrupted)?0:1;
    }
}
