using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Aeris;
internal sealed class FanCalibration {
    private readonly IThermalHardware hardware;
    private readonly ICalibrationHardware calibrationHardware;
    private readonly Recovery recovery;
    private readonly Func<bool> onAc;
    private readonly Action<CalibrationReport> save;
    private readonly IDisposable authorization;
    private readonly RestorePoint baseline;
    private readonly List<CalibrationPoint> points=new();
    private readonly List<Snapshot> samples=new();
    private readonly (string Kind,int? Boost,int Seconds)[] phases;
    private readonly DateTimeOffset started;
    private DateTimeOffset phaseStarted;
    private int index;
    private bool phaseApplied,finished,armed;
    internal CalibrationState State {get;private set;}
    internal static string? BlockReason(CalibrationDevice device,Snapshot sample,bool ac,DateTimeOffset now){
        if(!device.ProtocolVerified)return device.Reason??"This thermal protocol is not supported for calibration.";
        if(!ac)return "Connect AC power before calibrating.";
        if(!sample.Principal.Valid(now))return "A valid firmware temperature is required before calibration.";
        if(sample.Principal.Value>65 || sample.Cpu?.Valid(now)==true && sample.Cpu.Value>65 || sample.Gpu.Valid(now) && sample.Gpu.Value>60)return "Close games and let the notebook cool below 65 C (CPU/firmware) and 60 C (GPU) before calibrating.";
        if(sample.Fans.Length!=2 || !sample.Fans.Select(f=>f.Id).Order().SequenceEqual(device.Fans.Select(f=>f.Id).Order()))return "Fan discovery changed. Identify the hardware again.";
        return null;
    }
    internal FanCalibration(IThermalHardware hardware,CalibrationDevice device,Snapshot sample,Func<bool> onAc,Action<CalibrationReport> save,bool demo,DateTimeOffset now){
        string? blocked=BlockReason(device,sample,onAc(),now);if(blocked is not null)throw new InvalidOperationException(blocked);
        this.hardware=hardware;calibrationHardware=(ICalibrationHardware)hardware;this.onAc=onAc;this.save=save;recovery=new(demo);started=now;
        baseline=hardware.Capture();
        if(baseline.Profile==0 || baseline.Profile==171 || !device.Profiles.Contains(baseline.Profile))throw new InvalidOperationException("Return to an automatic BIOS profile and turn off external Game Shift before calibrating.");
        if(!baseline.Boosts.Keys.Order().SequenceEqual(device.Fans.Select(f=>f.Id).Order()))throw new InvalidOperationException("The recovery baseline does not match the discovered fans.");
        authorization=calibrationHardware.AuthorizeCalibration();
        phases=new[]{("Baseline",(int?)0,8)}.Concat(Enumerable.Range(1,10).Select(i=>("Boost",(int?)(i*10),12))).Concat(device.NativeMaximumSupported?new[]{("Game Shift",(int?)null,30)}:Array.Empty<(string,int?,int)>()).ToArray();
        State=new("Ready","Preparing baseline measurement.",0,true,device);
        try{recovery.Arm(baseline);armed=true;}catch{authorization.Dispose();throw;}
    }
    internal void Tick(Snapshot sample,DateTimeOffset now){
        if(finished)return;
        try{
            if(recovery.WasRestored)throw new InvalidOperationException("Independent recovery interrupted calibration.");
            if(!onAc())throw new InvalidOperationException("AC power was disconnected. Calibration stopped.");
            if(!sample.Principal.Valid(now) || sample.Principal.Value>75 || sample.Cpu?.Valid(now)==true && sample.Cpu.Value>75 || sample.Gpu.Valid(now) && sample.Gpu.Value>72 || sample.GpuHotspot?.Valid(now)==true && sample.GpuHotspot.Value>85 || sample.GpuMemory?.Valid(now)==true && sample.GpuMemory.Value>90)throw new InvalidOperationException("Temperature safety limit reached or telemetry is unavailable. Calibration stopped.");
            if(now-started>TimeSpan.FromMinutes(7))throw new InvalidOperationException("Calibration exceeded its time limit.");
            if(!sample.Fans.Select(f=>f.Id).Order().SequenceEqual(State.Device.Fans.Select(f=>f.Id).Order()) || sample.Fans.Any(f=>f.Rpm is <0 or >20000))throw new InvalidOperationException("Fan telemetry no longer matches the discovered hardware.");
            var phase=phases[index];
            if(!phaseApplied){
                if(phase.Kind=="Boost"){
                    foreach(var fan in State.Device.Fans)hardware.SetBoost(fan.Id,phase.Boost!.Value);
                    if(sample.Profile!=0)hardware.SetManual();
                    foreach(var fan in State.Device.Fans)hardware.SetBoost(fan.Id,phase.Boost!.Value);
                }else if(phase.Kind=="Game Shift")((INativeMaximumHardware)hardware).EnterNativeMaximum();
                phaseStarted=now;phaseApplied=true;samples.Clear();
                State=State with{Phase=phase.Kind,Message=phase.Kind=="Baseline"?"Measuring the captured BIOS baseline (no added boost).":phase.Kind=="Game Shift"?"Measuring native Game Shift peak and sustained RPM.":$"Measuring boost {phase.Boost} of 100.",Progress=index*100/phases.Length};
            }else{
                int expected=phase.Kind=="Baseline"?baseline.Profile:phase.Kind=="Game Shift"?171:0;
                if(sample.Profile!=expected)throw new InvalidOperationException("Another controller changed the firmware profile during calibration.");
                if(phase.Kind=="Boost" && sample.Fans.Any(f=>f.Boost!=phase.Boost) || phase.Kind=="Baseline" && sample.Fans.Any(f=>!baseline.Boosts.TryGetValue(f.Id,out int boost) || boost!=f.Boost))throw new InvalidOperationException("Another controller changed fan boost during calibration.");
                samples.Add(sample);
                double seconds=(now-phaseStarted).TotalSeconds;
                if(seconds>=phase.Seconds && samples.Count>=5){
                    var measurement=Measure(phase.Kind,phase.Boost,samples);
                    bool stable=measurement.Fans.All(f=>f.Stable);
                    if(stable || seconds>=phase.Seconds+12){
                        points.Add(measurement);index++;phaseApplied=false;
                        if(index==phases.Length){Finish(null);return;}
                    }
                }
            }
            recovery.Pulse(false);
        }catch(Exception error){Finish(error.Message);}
    }
    internal void Cancel(string reason="Calibration cancelled."){
        if(!finished){Finish(reason,true);return;}
        if(State.Report?.BaselineRestored==false){
            try{hardware.Restore(baseline);var check=hardware.Read(false);if(check.Profile!=baseline.Profile || !check.Fans.Select(f=>f.Id).Order().SequenceEqual(baseline.Boosts.Keys.Order()) || check.Fans.Any(f=>!baseline.Boosts.TryGetValue(f.Id,out int boost) || boost!=f.Boost))throw new InvalidOperationException("Baseline restoration is still pending.");if(armed)recovery.Pulse(true);State=State with{Message="Baseline restored. The selected mode can resume.",Report=State.Report with{BaselineRestored=true}};}
            catch(Exception error){State=State with{Message="Recovery pending: "+error.Message};Storage.Log(error.ToString());}
        }
    }
    private void Finish(string? error,bool cancelled=false){
        if(finished)return;finished=true;bool restored=false;
        try{
            hardware.Restore(baseline);
            var check=hardware.Read(false);
            bool confirmed=check.Profile==baseline.Profile && check.Fans.Select(f=>f.Id).Order().SequenceEqual(baseline.Boosts.Keys.Order()) && check.Fans.All(f=>baseline.Boosts.TryGetValue(f.Id,out int boost) && boost==f.Boost);
            if(!confirmed)throw new InvalidOperationException("The firmware did not confirm restoration of the calibration baseline.");
            if(armed)recovery.Pulse(true);
            restored=true;
        }catch(Exception restore){error=(error is null?"":error+" ")+"Recovery: "+restore.Message;Storage.Log(restore.ToString());}
        try{
            bool completed=error is null && restored;
            var report=new CalibrationReport(1,State.Device.Fingerprint,State.Device,DateTimeOffset.Now,points.ToArray(),completed,restored,error);
            if(completed){if(!CalibrationStore.Matches(report,State.Device.Fingerprint))throw new InvalidOperationException("Both fans must establish a stable nonzero RPM at boost 100. The previous calibration was retained.");save(report);calibrationHardware.AcceptCalibration(report);}
            State=State with{Phase=completed?"Completed":cancelled?"Cancelled":"Stopped",Message=completed?"Calibration saved. Restored the baseline; the selected fan mode will resume.":error??"Calibration stopped.",Progress=completed?100:State.Progress,Running=false,Report=report};
        }catch(Exception failure){State=State with{Phase="Stopped",Message=failure.Message,Running=false,Report=new(1,State.Device.Fingerprint,State.Device,DateTimeOffset.Now,points.ToArray(),false,restored,failure.Message)};Storage.Log(failure.ToString());}
        finally{authorization.Dispose();}
    }
    internal static CalibrationPoint Measure(string kind,int? boost,IReadOnlyList<Snapshot> samples){
        var tail=samples.Skip(Math.Max(0,samples.Count-8)).ToArray();
        var fans=samples[0].Fans.Select(f=>{
            int[] values=tail.Select(s=>s.Fans.Single(v=>v.Id==f.Id).Rpm).Order().ToArray();int median=values[values.Length/2],spread=values[^1]-values[0];
            return new FanMeasurement(f.Id,median,samples.Max(s=>s.Fans.Single(v=>v.Id==f.Id).Rpm),spread,spread<=Math.Max(200,median/20));
        }).ToArray();
        return new(kind,boost,fans,samples.Max(s=>Math.Max(s.Principal.Value??0,s.Gpu.Value??0)),samples.Count);
    }
    [StructLayout(LayoutKind.Sequential)]private struct PowerStatus {internal byte AC,Battery,Percent,Reserved;internal uint Life,FullLife;}
    [DllImport("kernel32.dll")]private static extern bool GetSystemPowerStatus(out PowerStatus status);
    internal static bool OnAc()=>GetSystemPowerStatus(out var status) && status.AC==1;
}
