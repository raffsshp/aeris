using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Aeris;

public record Fan(int Id, int SensorId, int Rpm, int Boost, int MaxRpm);
public record Reading(double? Value, DateTimeOffset At) {
    public bool Valid(DateTimeOffset now) => Value is >= 10 and <= 125 && now - At < TimeSpan.FromSeconds(15) && At <= now.AddSeconds(3);
}
public record Snapshot(Reading Principal, Reading Gpu, Fan[] Fans, int Profile, DateTimeOffset At, string? Notice = null);
public record RestorePoint(int Profile, Dictionary<int,int> Boosts);
public record Journal(int ParentId, RestorePoint Original, DateTimeOffset Heartbeat, bool Restored = false);
public enum ThermalMode { Firmware=0, Auto=1, Max=2, Turbo=3, Curve=Auto, Boost=Max }
public record ResponseSettings(int RiseDelayMs=0, int FallDelayMs=2000, int PollIntervalMs=500) {
    public ResponseSettings Checked()=>new(Math.Clamp(RiseDelayMs,0,3000),Math.Clamp(FallDelayMs,0,30000),Math.Clamp(PollIntervalMs,250,2000));
    public static ResponseSettings Load() {
        try{return (JsonSerializer.Deserialize<ResponseSettings>(File.ReadAllText(Path.Combine(Storage.DirectoryPath,"response.json")))??new()).Checked();}catch{return new();}
    }
    public void Save()=>Storage.Write(Path.Combine(Storage.DirectoryPath,"response.json"),Checked());
}
public interface INativeMaximumHardware {
    bool NativeMaximumAvailable {get;}
    void EnterNativeMaximum();
    void LeaveNativeMaximum(int retainedDemand);
}
public interface IThermalHardware : IDisposable {
    Snapshot Read(bool nvidia);
    RestorePoint Capture();
    void SetManual();
    void SetBoost(int fanId, int boost);
    void Restore(RestorePoint point);
}
public static class Storage {
    public static string DirectoryPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aeris");
    public static JsonSerializerOptions Json { get; } = new() { WriteIndented = true };
    public static void Write<T>(string path, T value) {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
        File.Move(temp, path, true);
    }
    public static void Log(string message) {
        try {
            Directory.CreateDirectory(DirectoryPath);
            var path = Path.Combine(DirectoryPath, "aeris.log");
            if (File.Exists(path) && new FileInfo(path).Length > 2_000_000) File.Move(path, path + ".previous", true);
            File.AppendAllText(path, $"{DateTimeOffset.Now:o} {message}{Environment.NewLine}");
        } catch { }
    }
}

public sealed class FanPolicy {
    private int last,direction;
    private DateTimeOffset pendingSince;
    private ResponseSettings settings;
    private CurveDefinition curve;
    public FanPolicy(ResponseSettings? settings=null,int initial=0,CurveDefinition? curve=null){this.settings=(settings??new()).Checked();last=initial;this.curve=curve??ThermalSettings.Default.Auto;}
    public void Configure(ResponseSettings value){settings=value.Checked();direction=0;}
    public static int Demand(double temperature)=>ThermalSettings.Default.Auto.Demand(temperature);
    public int Next(double temperature,DateTimeOffset now,bool forceMaximum=false){
        var target=forceMaximum?100:curve.Demand(temperature);
        if(forceMaximum || last==0){last=target;direction=0;return last;}
        int requested=Math.Sign(target-last);if(requested==0){direction=0;return last;}
        if(direction!=requested){direction=requested;pendingSince=now;}
        int delay=requested>0?settings.RiseDelayMs:settings.FallDelayMs;
        if((now-pendingSince).TotalMilliseconds>=delay){last=target;direction=0;}
        return last;
    }
    public static double Hottest(Snapshot sample,bool includeGpu){
        var now=DateTimeOffset.Now;
        if(!sample.Principal.Valid(now))throw new InvalidOperationException("Primary sensor unavailable. Control returned to the firmware.");
        if(includeGpu && !sample.Gpu.Valid(now))throw new InvalidOperationException("RTX reading unavailable. Control returned to the firmware.");
        return Math.Max(sample.Principal.Value!.Value,includeGpu?sample.Gpu.Value!.Value:0);
    }
}

public sealed class ThermalController {
    private readonly IThermalHardware hardware;
    private readonly Action<RestorePoint> arm;
    private readonly Action<bool> pulse;
    private RestorePoint? original;
    private FanPolicy policy=new();
    private int applied=-1,stoppedSamples;
    private DateTimeOffset? stoppedSince,idleSince;
    private DateTimeOffset rpmGraceUntil=DateTimeOffset.MinValue;
    private ResponseSettings response=new();
    private ThermalSettings curves=ThermalSettings.Default;
    private bool nativeMaximum,turboLatched;
    public ThermalMode Mode {get;private set;}
    public int? AppliedBoost=>original is null?null:applied;
    public bool Active=>original is not null;
    public bool NativeMaximum=>nativeMaximum;
    public ThermalController(IThermalHardware hardware,Action<RestorePoint> arm,Action<bool> pulse){this.hardware=hardware;this.arm=arm;this.pulse=pulse;}
    public void Configure(ResponseSettings value){response=value.Checked();policy.Configure(response);idleSince=null;}
    public void ConfigureCurves(ThermalSettings value){curves=value.Validated();ResetPolicy();idleSince=null;}
    private void ResetPolicy(){policy=new(response,original is not null?Math.Max(0,applied):0,Mode==ThermalMode.Turbo?curves.Turbo:curves.Auto);}
    public void Select(ThermalMode mode){
        if(!Enum.IsDefined(mode))throw new ArgumentOutOfRangeException(nameof(mode));
        if(Mode==mode){if(mode==ThermalMode.Firmware)Restore();return;}
        if(mode==ThermalMode.Firmware)Restore();
        Mode=mode;ResetPolicy();turboLatched=false;stoppedSamples=0;stoppedSince=null;idleSince=null;
    }
    public void Tick(Snapshot sample,bool gpu,DateTimeOffset? at=null){
        if(Mode==ThermalMode.Firmware)return;
        try{
            var now=at??DateTimeOffset.Now;
            double hottest=Mode==ThermalMode.Max?0:FanPolicy.Hottest(sample,gpu);
            if(sample.Fans.Length!=2 || !sample.Fans.Select(f=>f.Id).Order().SequenceEqual(new[]{50,51}))throw new InvalidOperationException("Both fans must be available.");
            if(Mode==ThermalMode.Auto && hottest<curves.FirmwareBelow){
                idleSince??=now;if(original is null || (now-idleSince.Value).TotalMilliseconds>=response.FallDelayMs){Restore();return;}
            }else idleSince=null;
            if(Mode==ThermalMode.Turbo){if(hottest>=curves.TurboMaximumAt)turboLatched=true;else if(hottest<=curves.TurboMaximumAt-curves.TurboHysteresis)turboLatched=false;}
            bool immediate=Mode==ThermalMode.Max || (Mode==ThermalMode.Turbo && turboLatched) || (Mode==ThermalMode.Auto && hottest>=curves.Auto.Points[^1].Temperature);
            int target=Mode==ThermalMode.Max?100:policy.Next(hottest,now,immediate);
            bool wantNative=(Mode==ThermalMode.Max || (Mode==ThermalMode.Turbo && target==100 && (turboLatched || nativeMaximum))) && hardware is INativeMaximumHardware fast && fast.NativeMaximumAvailable;
            if(original is null){
                var point=hardware.Capture();if(point.Profile==0 || point.Boosts.Count!=2 || !point.Boosts.Keys.Order().SequenceEqual(new[]{50,51}) || point.Boosts.Values.Any(v=>v is <0 or >100))throw new InvalidOperationException("Select an automatic profile before starting fan control.");
                arm(point);original=point;
                if(wantNative){if(point.Profile!=171)((INativeMaximumHardware)hardware).EnterNativeMaximum();nativeMaximum=true;rpmGraceUntil=now.AddSeconds(4);}
                else if(point.Profile==171 && hardware is INativeMaximumHardware maximum){maximum.LeaveNativeMaximum(target);rpmGraceUntil=now.AddSeconds(4);}
                else{foreach(var fan in sample.Fans)hardware.SetBoost(fan.Id,target);hardware.SetManual();}
                applied=-1;
            }else{
                int expected=nativeMaximum?171:0;
                if(sample.Profile!=expected){
                    // A physical G/F9 activation takes priority over the custom curve.
                    if(nativeMaximum && sample.Profile!=171){Restore();Mode=ThermalMode.Firmware;return;}
                    if(!nativeMaximum && sample.Profile==171 && hardware is INativeMaximumHardware{NativeMaximumAvailable:true}){Mode=ThermalMode.Max;nativeMaximum=true;rpmGraceUntil=now.AddSeconds(4);target=100;wantNative=true;ResetPolicy();}
                    else throw new InvalidOperationException("Another controller changed the profile. Control returned to the firmware.");
                }
                if(wantNative && !nativeMaximum){((INativeMaximumHardware)hardware).EnterNativeMaximum();nativeMaximum=true;rpmGraceUntil=now.AddSeconds(4);}
                else if(!wantNative && nativeMaximum){((INativeMaximumHardware)hardware).LeaveNativeMaximum(target);nativeMaximum=false;rpmGraceUntil=now.AddSeconds(4);stoppedSamples=0;stoppedSince=null;applied=-1;}
            }
            if(nativeMaximum)applied=100;
            else if(applied!=target || sample.Fans.Any(f=>f.Boost!=target)){foreach(var fan in sample.Fans)hardware.SetBoost(fan.Id,target);applied=target;}
            stoppedSamples=sample.Fans.Any(f=>f.Rpm==0)?stoppedSamples+1:0;
            if(stoppedSamples==0)stoppedSince=null;else stoppedSince??=now;
            if(stoppedSamples>=2 && now>=rpmGraceUntil && now-stoppedSince!.Value>=TimeSpan.FromSeconds(2))throw new InvalidOperationException("A fan did not respond. Control returned to the firmware.");
            pulse(false);
        }catch{try{Restore();}finally{Mode=ThermalMode.Firmware;}throw;}
    }
    public void Restore(){if(original is null)return;hardware.Restore(original);pulse(true);original=null;applied=-1;nativeMaximum=false;turboLatched=false;rpmGraceUntil=DateTimeOffset.MinValue;}
    public void Emergency(){try{Restore();}finally{Mode=ThermalMode.Firmware;}}
}
