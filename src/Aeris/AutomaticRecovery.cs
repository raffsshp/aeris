using System;
using System.Linq;

namespace Aeris;
public record ControlRecovery(bool Waiting,int Attempts,DateTimeOffset? NextAttempt,string? LastFault,int SuccessfulRecoveries);
internal sealed class FanResponseException : InvalidOperationException {internal FanResponseException(string message):base(message){}}
internal sealed class AutomaticRecovery {
    private static readonly int[] Delays={2,5,15,30,60};
    internal bool Pending {get;private set;}
    internal DateTimeOffset NextAttempt {get;private set;}
    private DateTimeOffset refreshAt,goodSince,lastSample,healthySince;
    private int goodSamples,attempts,successes;
    private bool requireSpinning;
    private string? lastFault;
    internal ControlRecovery State=>new(Pending,attempts,Pending?NextAttempt:null,lastFault,successes);
    internal void Failed(Exception error,DateTimeOffset now){
        Pending=true;attempts=Math.Min(attempts+1,1_000_000);NextAttempt=now.AddSeconds(Delays[Math.Min(attempts-1,Delays.Length-1)]);
        refreshAt=NextAttempt;goodSamples=0;goodSince=lastSample=healthySince=DateTimeOffset.MinValue;requireSpinning=requireSpinning || error is FanResponseException;lastFault=error.Message;
    }
    internal bool RefreshDue(DateTimeOffset now){if(!Pending || now<refreshAt)return false;refreshAt=now.AddSeconds(15);return true;}
    internal bool Ready(Snapshot sample,ServiceConfiguration config,DateTimeOffset now){
        bool telemetry=config.Mode is ThermalMode.Max or ThermalMode.Firmware || sample.Principal.Valid(now) && (!config.DetectRtx || sample.Gpu.Valid(now));
        bool fans=sample.Fans.Length==2 && sample.Fans.Select(f=>f.Id).Distinct().Count()==2 && sample.Fans.All(f=>f.Id is >0 and <=255 && f.Rpm is >=0 and <=20000 && (!requireSpinning || f.Rpm>0));
        if(!telemetry || !fans || now-sample.At>TimeSpan.FromSeconds(5) || sample.At>now.AddSeconds(3)){goodSamples=0;goodSince=DateTimeOffset.MinValue;return false;}
        if(sample.At>lastSample){lastSample=sample.At;if(goodSamples++==0)goodSince=now;}
        return Pending && now>=NextAttempt && goodSamples>=3 && now-goodSince>=TimeSpan.FromSeconds(1);
    }
    internal bool Healthy(DateTimeOffset now){
        bool recovered=Pending;if(recovered){Pending=false;successes++;healthySince=now;requireSpinning=false;}
        if(healthySince==DateTimeOffset.MinValue)healthySince=now;
        if(now-healthySince>=TimeSpan.FromSeconds(30))attempts=0;
        return recovered;
    }
    internal void Reset(){Pending=false;attempts=0;goodSamples=0;requireSpinning=false;goodSince=lastSample=healthySince=DateTimeOffset.MinValue;}
}
