using System;
using System.Collections.Generic;
using System.Threading;

namespace Aeris;
internal static class ThermalCapture {
    internal static int Run(string path){
        using var hardware=new WmiHardware();var device=hardware.Discover();
        var frames=new List<object>();
        for(int i=0;i<120;i++){
            try{var sample=hardware.Read(true);ServiceState? state=null;try{state=ServiceClient.Send();}catch{}frames.Add(new{Sample=sample,SelectedMode=state?.Configuration.Mode,AppliedBoost=state?.AppliedBoost,ControlError=state?.Error});}
            catch(Exception error){frames.Add(new{At=DateTimeOffset.Now,Error=error.Message});}
            Storage.Write(path,new{ReadOnly=true,Device=device,Frames=frames.ToArray(),Completed=i==119});
            if(i<119)Thread.Sleep(1000);
        }
        return 0;
    }
}
