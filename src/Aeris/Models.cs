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
public record Snapshot(Reading Principal, Reading Gpu, Fan[] Fans, int Profile, DateTimeOffset At, string? Notice = null, Reading? Cpu=null, Reading? GpuHotspot=null, Reading? GpuMemory=null, GpuDiagnostics? Diagnostics=null, string? CpuSource=null);
public record RestorePoint(int Profile, Dictionary<int,int> Boosts);
public record Journal(int ParentId, RestorePoint Original, DateTimeOffset Heartbeat, bool Restored = false);
public enum ThermalMode { Firmware=0, Auto=1, Max=2, Turbo=3, Curve=Auto, Boost=Max }
public record ResponseSettings(int RiseDelayMs=0, int FallDelayMs=2000, int PollIntervalMs=500) {
    public ResponseSettings Checked()=>new(Math.Clamp(RiseDelayMs,0,3000),Math.Clamp(FallDelayMs,0,30000),Math.Clamp(PollIntervalMs,250,2000));
    public static ResponseSettings Load() {
        try{return (Storage.Read<ResponseSettings>(Path.Combine(Storage.DirectoryPath,"response.json"))??new()).Checked();}catch{return new();}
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
internal interface IReconnectableHardware {void Reconnect();}
public static class Storage {
    private static readonly object writeGate=new();
    public static string DirectoryPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aeris");
    public static JsonSerializerOptions Json { get; } = new() { WriteIndented = true };
    internal static FileStream OpenRead(string path){
        for(int attempt=0;;attempt++){
            try{return new(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);}
            catch(Exception error) when(attempt<6 && (error is IOException || error is UnauthorizedAccessException) && (error.HResult&0xffff) is 2 or 5 or 32 or 33){System.Threading.Thread.Sleep(Math.Min(10<<attempt,80));}
        }
    }
    public static string ReadText(string path){
        lock(writeGate)return ReadSnapshot(path);
    }
    private static string ReadSnapshot(string path){
        using var stream=OpenRead(path);
        using var reader=new StreamReader(stream,System.Text.Encoding.UTF8,true);
        return reader.ReadToEnd();
    }
    public static T Read<T>(string path)=>JsonSerializer.Deserialize<T>(ReadText(path))??throw new InvalidDataException("Empty JSON state.");
    public static void Write<T>(string path, T value) {
        lock(writeGate)WriteAtomic(path,value);
    }
    private static void WriteAtomic<T>(string path,T value){
        path=Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))JsonSerializer.Serialize(stream,value,Json);
            for(int attempt=0;;attempt++){
                try{if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);break;}
                catch(Exception error) when(attempt<6 && (error is IOException || error is UnauthorizedAccessException) && (error.HResult&0xffff) is 5 or 32 or 33 or 80 or 183 or 1175){System.Threading.Thread.Sleep(Math.Min(20<<attempt,160));}
            }
        }catch(Exception error) when(error is IOException || error is UnauthorizedAccessException){throw new IOException($"Could not save state file '{path}'.",error);}
        finally{try{if(File.Exists(temp))File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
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
    private bool hasSample;
    private DateTimeOffset pendingSince;
    private ResponseSettings settings;
    private CurveDefinition curve;
    public FanPolicy(ResponseSettings? settings=null,int initial=0,CurveDefinition? curve=null){this.settings=(settings??new()).Checked();last=initial;hasSample=initial>0;this.curve=curve??ThermalSettings.Default.Auto;}
    public void Configure(ResponseSettings value){settings=value.Checked();direction=0;}
    public static int Demand(double temperature)=>ThermalSettings.Default.Auto.Demand(temperature);
    public int Next(double temperature,DateTimeOffset now,bool forceMaximum=false){
        var target=forceMaximum?100:curve.Demand(temperature);
        if(forceMaximum || !hasSample){hasSample=true;last=target;direction=0;return last;}
        int requested=Math.Sign(target-last);if(requested==0){direction=0;return last;}
        if(direction!=requested){direction=requested;pendingSince=now;}
        int delay=requested>0?settings.RiseDelayMs:settings.FallDelayMs;
        if((now-pendingSince).TotalMilliseconds>=delay){last=target;direction=0;}
        return last;
    }
    public static double Hottest(Snapshot sample,bool includeGpu,DateTimeOffset? at=null){
        var now=at??DateTimeOffset.Now;
        if(!sample.Principal.Valid(now))throw new InvalidOperationException("Primary sensor unavailable. Control returned to the firmware.");
        if(includeGpu && !sample.Gpu.Valid(now))throw new InvalidOperationException("RTX reading unavailable. Control returned to the firmware.");
        double hottest=Math.Max(sample.Principal.Value!.Value,sample.Cpu?.Valid(now)==true?sample.Cpu.Value!.Value:0);
        if(includeGpu)foreach(var reading in new[]{sample.Gpu,sample.GpuHotspot,sample.GpuMemory})if(reading?.Valid(now)==true)hottest=Math.Max(hottest,reading.Value!.Value);
        return hottest;
    }
}

public sealed class ThermalController {
    private readonly IThermalHardware hardware;
    private readonly Action<RestorePoint> arm;
    private readonly Action<bool> pulse;
    private RestorePoint? original;
    private FanPolicy policy=new();
    private int applied=-1,stoppedSamples;
    private DateTimeOffset? stoppedSince;
    private DateTimeOffset rpmGraceUntil=DateTimeOffset.MinValue;
    private ResponseSettings response=new();
    private ThermalSettings curves=ThermalSettings.Default;
    private bool nativeMaximum,turboLatched,takeoverRequested;
    public ThermalMode Mode {get;private set;}
    public string? FaultReason {get;private set;}
    public bool ExternalOverride {get;private set;}
    public int? AppliedBoost=>original is null?null:applied;
    public bool Active=>original is not null;
    public bool NativeMaximum=>nativeMaximum;
    public ThermalController(IThermalHardware hardware,Action<RestorePoint> arm,Action<bool> pulse){this.hardware=hardware;this.arm=arm;this.pulse=pulse;}
    public void Configure(ResponseSettings value){response=value.Checked();policy.Configure(response);}
    public void ConfigureCurves(ThermalSettings value){curves=value.Validated();ResetPolicy();}
    private void ResetPolicy(){policy=new(response,original is not null?Math.Max(0,applied):0,Mode==ThermalMode.Turbo?curves.Turbo:curves.Auto);}
    public void Select(ThermalMode mode){
        if(!Enum.IsDefined(mode))throw new ArgumentOutOfRangeException(nameof(mode));
        if(ExternalOverride || FaultReason is not null && original is not null)Restore();
        if(mode==ThermalMode.Firmware)Restore();
        Mode=mode;FaultReason=null;ExternalOverride=false;takeoverRequested=true;
        ResetPolicy();turboLatched=false;stoppedSamples=0;stoppedSince=null;
    }
    public void Tick(Snapshot sample,bool gpu,DateTimeOffset? at=null){
        if(Mode==ThermalMode.Firmware || FaultReason is not null)return;
        try{
            var now=at??DateTimeOffset.Now;
            if(ExternalOverride){
                if(sample.Profile==171){if(original is not null)pulse(false);return;}
                Restore();ResetPolicy();
            }
            if(!takeoverRequested && !nativeMaximum && sample.Profile==171){
                ExternalOverride=true;nativeMaximum=true;applied=100;if(original is not null)pulse(false);return;
            }
            takeoverRequested=false;
            double hottest=Mode==ThermalMode.Max?0:FanPolicy.Hottest(sample,gpu,now);
            if(sample.Fans.Length!=2 || sample.Fans.Select(f=>f.Id).Distinct().Count()!=2 || sample.Fans.Any(f=>f.Id is <1 or >255))throw new InvalidOperationException("Both fans must be available.");
            if(Mode==ThermalMode.Turbo){if(hottest>=curves.TurboMaximumAt)turboLatched=true;else if(hottest<=curves.TurboMaximumAt-curves.TurboHysteresis)turboLatched=false;}
            var selectedCurve=Mode==ThermalMode.Turbo?curves.Turbo:curves.Auto;
            bool immediate=Mode==ThermalMode.Max || Mode==ThermalMode.Turbo && turboLatched || selectedCurve.Demand(hottest)==100;
            int target=Mode==ThermalMode.Max?100:policy.Next(hottest,now,immediate);
            // Zero is no additional boost. Restore the captured automatic profile, not manual zero.
            if(target==0){Restore();return;}
            bool wantNative=(Mode==ThermalMode.Max || Mode==ThermalMode.Turbo && target==100 && (turboLatched || nativeMaximum)) && hardware is INativeMaximumHardware fast && fast.NativeMaximumAvailable;
            if(original is null){
                var point=hardware.Capture();if(point.Profile==0 || point.Boosts.Count!=2 || !point.Boosts.Keys.Order().SequenceEqual(sample.Fans.Select(f=>f.Id).Order()) || point.Boosts.Values.Any(v=>v is <0 or >100))throw new InvalidOperationException("Select an automatic firmware profile before applying boost.");
                arm(point);original=point;rpmGraceUntil=now.AddSeconds(4);
                if(wantNative){if(point.Profile!=171)((INativeMaximumHardware)hardware).EnterNativeMaximum();nativeMaximum=true;}
                else if(point.Profile==171 && hardware is INativeMaximumHardware maximum)maximum.LeaveNativeMaximum(target);
                else{foreach(var fan in sample.Fans)hardware.SetBoost(fan.Id,target);hardware.SetManual();}
                applied=-1;
            }else{
                int expected=nativeMaximum?171:0;
                if(sample.Profile!=expected)throw new InvalidOperationException("The firmware profile changed externally. Custom boost is paused; your selected mode is preserved.");
                if(wantNative && !nativeMaximum){((INativeMaximumHardware)hardware).EnterNativeMaximum();nativeMaximum=true;rpmGraceUntil=now.AddSeconds(4);}
                else if(!wantNative && nativeMaximum){((INativeMaximumHardware)hardware).LeaveNativeMaximum(target);nativeMaximum=false;rpmGraceUntil=now.AddSeconds(4);stoppedSamples=0;stoppedSince=null;applied=-1;}
            }
            if(nativeMaximum)applied=100;
            else if(applied!=target || sample.Fans.Any(f=>f.Boost!=target)){foreach(var fan in sample.Fans)hardware.SetBoost(fan.Id,target);applied=target;}
            stoppedSamples=sample.Fans.Any(f=>f.Rpm==0)?stoppedSamples+1:0;
            if(stoppedSamples==0)stoppedSince=null;else stoppedSince??=now;
            if(stoppedSamples>=2 && now>=rpmGraceUntil && now-stoppedSince!.Value>=TimeSpan.FromSeconds(2))throw new FanResponseException("A fan did not respond. Custom boost is paused; your selected mode is preserved.");
            pulse(false);
        }catch(Exception e){Pause(e.Message);throw;}
    }
    public void Restore(){
        if(original is not null){hardware.Restore(original);pulse(true);original=null;}
        applied=-1;nativeMaximum=false;ExternalOverride=false;turboLatched=false;rpmGraceUntil=DateTimeOffset.MinValue;
    }
    public void Pause(string reason){FaultReason=reason;Restore();}
    public void Emergency()=>Restore();
}
