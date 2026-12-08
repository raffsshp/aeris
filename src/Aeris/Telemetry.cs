using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Aeris;
public record TemperaturePeak(double Value,DateTimeOffset At);
public record HistoryPoint(DateTimeOffset At,double? CpuC,double? FirmwareC,double? GpuC,double? FanRpm);
public record ThermalHistory(DateTimeOffset StartedAt,HistoryPoint[] Points,TemperaturePeak? CpuPeak,TemperaturePeak? FirmwarePeak,TemperaturePeak? GpuPeak);
internal record DiagnosticFrame(DateTimeOffset At,ThermalMode SelectedMode,bool Active,int? AppliedBoost,string? Error,Snapshot? Sample);
internal sealed class TelemetryBuffer {
    private readonly List<HistoryPoint> points=new();
    internal ThermalHistory State {get;private set;}
    internal TelemetryBuffer(ThermalHistory? saved=null,DateTimeOffset? at=null){
        var now=at??DateTimeOffset.Now;State=new(now,Array.Empty<HistoryPoint>(),null,null,null);
        bool ValidPeak(TemperaturePeak? peak)=>peak is null || double.IsFinite(peak.Value) && peak.Value is >=10 and <=125 && peak.At<=now.AddSeconds(3);
        bool ValidTemp(double? value)=>value is null || double.IsFinite(value.Value) && value is >=10 and <=125;
        if(saved is not null && saved.StartedAt<=now && saved.Points is{Length:<=300} && ValidPeak(saved.CpuPeak) && ValidPeak(saved.FirmwarePeak) && ValidPeak(saved.GpuPeak) && saved.Points.All(p=>p is not null && p.At<=now.AddSeconds(3) && ValidTemp(p.CpuC) && ValidTemp(p.FirmwareC) && ValidTemp(p.GpuC) && (p.FanRpm is null || double.IsFinite(p.FanRpm.Value) && p.FanRpm is >=0 and <=20000)) && saved.Points.LastOrDefault()?.At>=now.AddMinutes(-5)){
            points.AddRange(saved.Points.Where(p=>p.At>=now.AddMinutes(-5)).OrderBy(p=>p.At));
            State=saved with{Points=points.ToArray()};
        }
    }
    internal static double? Temperature(Reading? value,DateTimeOffset now)=>value?.Valid(now)==true?value.Value:null;
    private static TemperaturePeak? Peak(TemperaturePeak? before,double? value,DateTimeOffset at)=>value.HasValue && (before is null || value>before.Value)?new(value.Value,at):before;
    internal bool Add(Snapshot? sample,DateTimeOffset now){
        if(points.Count>0 && now-points[^1].At<TimeSpan.FromSeconds(1))return false;
        double? cpu=Temperature(sample?.Cpu,now),firmware=Temperature(sample?.Principal,now),gpu=Temperature(sample?.Gpu,now);
        var fans=sample?.Fans.Where(f=>f.Rpm is >=0 and <=20000).ToArray();
        points.Add(new(now,cpu,firmware,gpu,fans?.Length>0?fans.Average(f=>(double)f.Rpm):null));
        points.RemoveAll(p=>p.At<now.AddMinutes(-5));while(points.Count>300)points.RemoveAt(0);
        State=new(State.StartedAt,points.ToArray(),Peak(State.CpuPeak,cpu,now),Peak(State.FirmwarePeak,firmware,now),Peak(State.GpuPeak,gpu,now));return true;
    }
    internal void ResetPeaks(DateTimeOffset now)=>State=State with{StartedAt=now,CpuPeak=null,FirmwarePeak=null,GpuPeak=null};
}
internal sealed class TelemetryRecorder : IDisposable {
    private readonly TelemetryBuffer buffer;
    private readonly string? directory;
    private readonly Channel<(DiagnosticFrame Frame,ThermalHistory History)>? queue;
    private readonly Task? writer;
    private string? error;
    internal string? Error=>System.Threading.Volatile.Read(ref error);
    internal ThermalHistory History=>buffer.State;
    internal TelemetryRecorder(string? directory){
        this.directory=directory;ThermalHistory? saved=null;
        try{string path=Path.Combine(directory??"","history.json");if(directory is not null && new FileInfo(path) is{Exists:true,Length:<1_000_000})saved=Storage.Read<ThermalHistory>(path);}catch{}
        buffer=new(saved);
        if(directory is not null){queue=Channel.CreateBounded<(DiagnosticFrame,ThermalHistory)>(new BoundedChannelOptions(8){FullMode=BoundedChannelFullMode.DropOldest,SingleReader=true,SingleWriter=true});writer=Task.Run(WriteLoop);}
    }
    internal ThermalHistory Record(ServiceState state,Snapshot? sample=null,DateTimeOffset? at=null){
        var now=at??DateTimeOffset.Now;
        if(buffer.Add(sample??state.Sample,now))queue?.Writer.TryWrite((new(now,state.Configuration.Mode,state.Active,state.AppliedBoost,state.Error,sample??state.Sample),buffer.State));
        return buffer.State;
    }
    internal void ResetPeaks()=>buffer.ResetPeaks(DateTimeOffset.Now);
    private async Task WriteLoop(){
        DateTimeOffset savedAt=DateTimeOffset.MinValue;ThermalHistory? latest=null;
        await foreach(var item in queue!.Reader.ReadAllAsync()){
            latest=item.History;
            try{
                Directory.CreateDirectory(directory!);string path=Path.Combine(directory!,"diagnostics.jsonl");
                if(new FileInfo(path) is{Exists:true,Length:>=4_194_304})File.Move(path,Path.Combine(directory!,"diagnostics.previous.jsonl"),true);
                File.AppendAllText(path,JsonSerializer.Serialize(item.Frame)+Environment.NewLine);
                if(item.Frame.At-savedAt>=TimeSpan.FromSeconds(15)){SaveHistory(latest);savedAt=item.Frame.At;}
                System.Threading.Volatile.Write(ref error,null);
            }catch(Exception failure){System.Threading.Volatile.Write(ref error,"Diagnostic recording unavailable: "+failure.Message);}
        }
        if(latest is not null)try{SaveHistory(buffer.State);}catch{}
    }
    private void SaveHistory(ThermalHistory history){
        string path=Path.Combine(directory!,"history.json"),temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temp,JsonSerializer.Serialize(history));if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public void Dispose(){queue?.Writer.TryComplete();writer?.Wait(2000);}
}
