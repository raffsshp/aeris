using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using Hwinfo.SharedMemory;

namespace Aeris;
internal static class TelemetryTests {
    internal static void Run(Action<string,Action> test,Action<bool,string> assert){
        Snapshot Sample(DateTimeOffset at,double? cpu=90,double? gpu=65)=>new(new(54,at),new(gpu,at),new[]{new Fan(50,1,5000,100,5000),new(51,6,4800,100,5000)},171,at,Cpu:new(cpu,at));
        test("NVML event decoding preserves simultaneous unknown and unavailable flags",()=>{
            assert(NvidiaSensor.DecodeReasons(4|128).SequenceEqual(new[]{"Software power cap","Hardware power brake"}),"Combined power reasons were lost.");
            assert(NvidiaSensor.DecodeReasons(null)[0]=="Unavailable" && NvidiaSensor.DecodeReasons(0)[0]=="None reported","Unsupported and zero were conflated.");
            assert(NvidiaSensor.DecodeReasons(0x8000)[0].Contains("8000"),"Unknown event bits were discarded.");
        });
        var cpuSensor=new Sensor(1,0,"CPU [#0]: AMD Ryzen: Enhanced","Localized CPU");var gpuSensor=new Sensor(2,0,"dGPU [#0]: NVIDIA GeForce RTX 3060 Laptop","Localized GPU");
        SensorReading Reading(Sensor sensor,string label,double value)=>new(1,SensorType.Temp,label,"Localized label","°C",value,0,100,50,sensor);
        SensorReadings Sensors(DateTimeOffset at)=>new(at,ImmutableArray.Create(Reading(cpuSensor,"CPU (Tctl/Tdie)",91.5),Reading(gpuSensor,"GPU Hot Spot Temperature",74),Reading(gpuSensor,"GPU Thermal Limit",87)),ImmutableArray.Create(cpuSensor,gpuSensor));
        test("HWiNFO maps original CPU and GPU labels without assuming NVML model suffixes",()=>{
            var now=DateTimeOffset.Now;var result=HwinfoSensors.Select(Sensors(now),"NVIDIA GeForce RTX 3060 Laptop GPU",now);
            assert(result.Cpu?.Value==91.5 && result.Hotspot?.Value==74 && result.Memory is null && result.CpuSource!.Contains("Tctl/Tdie"),"Temperature identity or GPU matching was incorrect.");
        });
        test("Stale and future shared-memory polls are rejected",()=>{
            var now=DateTimeOffset.Now;
            assert(HwinfoSensors.Select(Sensors(now.AddSeconds(-20)),"NVIDIA GeForce RTX 3060 Laptop GPU",now).Cpu is null,"Stale CPU data remained valid.");
            assert(HwinfoSensors.Select(Sensors(now.AddMinutes(1)),"NVIDIA GeForce RTX 3060 Laptop GPU",now).Hotspot is null,"Future data remained valid.");
        });
        test("Ambiguous GPU shared-memory identity is never guessed",()=>{
            var now=DateTimeOffset.Now;var values=Sensors(now);values=values with{Sensors=values.Sensors.Add(gpuSensor with{Instance=1})};
            assert(HwinfoSensors.Select(values,"NVIDIA GeForce RTX 3060 Laptop GPU",now).Hotspot is null,"Another GPU could be mistaken for NVML index zero.");
        });
        test("Fan policy includes valid CPU and GPU auxiliary temperatures",()=>{
            var now=DateTimeOffset.Now;var sample=Sample(now) with{GpuHotspot=new(101,now),GpuMemory=new(110,now.AddMinutes(-1))};
            assert(FanPolicy.Hottest(sample,true)==101 && FanPolicy.Hottest(sample,false)==90,"The policy lost CPU or ignored GPU selection.");
            using var h=new DemoHardware();assert(FanCalibration.BlockReason(h.Discover(),sample,true,now) is not null,"A hot measured CPU was allowed to calibrate.");
        });
        test("Thermal history stays bounded with source-specific persistent peaks",()=>{
            var now=DateTimeOffset.Now;var buffer=new TelemetryBuffer(at:now);
            for(int i=0;i<400;i++)buffer.Add(Sample(now.AddSeconds(i),i==50?99:80,60),now.AddSeconds(i));
            assert(buffer.State.Points.Length==300 && buffer.State.CpuPeak?.Value==99 && buffer.State.FirmwarePeak?.Value==54 && buffer.State.GpuPeak?.Value==60,"History bounds or peak identity failed.");
            var loaded=new TelemetryBuffer(buffer.State,now.AddSeconds(400));assert(loaded.State.Points.Length==300 && loaded.State.CpuPeak?.Value==99,"Reopening erased history or an older peak.");
        });
        test("History deduplicates polls and missing sensors leave gaps without resetting peaks",()=>{
            var now=DateTimeOffset.Now;var buffer=new TelemetryBuffer(at:now);buffer.Add(Sample(now),now);buffer.Add(Sample(now),now.AddMilliseconds(500));buffer.Add(Sample(now.AddSeconds(1),null,null),now.AddSeconds(1));
            assert(buffer.State.Points.Length==2 && buffer.State.Points[^1].CpuC is null && buffer.State.Points[^1].GpuC is null && buffer.State.CpuPeak?.Value==90,"Repeated or missing readings fabricated history.");
        });
        test("Invalid cached history cannot manufacture temperatures",()=>{
            var now=DateTimeOffset.Now;var bad=new ThermalHistory(now,new[]{new HistoryPoint(now,999,50,50,5000)},new(999,now),null,null);
            assert(new TelemetryBuffer(bad,now).State.Points.Length==0 && new TelemetryBuffer(bad with{Points=null!},now).State.CpuPeak is null,"Corrupt cache was accepted.");
            var old=bad with{Points=new[]{new HistoryPoint(now.AddHours(-1),80,50,50,5000)},CpuPeak=new(99,now.AddHours(-1))};assert(new TelemetryBuffer(old,now).State.Points.Length==0,"Old-session samples were restored as recent history.");
        });
        test("Resetting peaks retains the rolling graph and starts new maxima",()=>{
            var now=DateTimeOffset.Now;var buffer=new TelemetryBuffer(at:now);buffer.Add(Sample(now,99),now);buffer.ResetPeaks(now.AddSeconds(1));buffer.Add(Sample(now.AddSeconds(2),70),now.AddSeconds(2));
            assert(buffer.State.Points.Length==2 && buffer.State.CpuPeak?.Value==70 && buffer.State.StartedAt==now.AddSeconds(1),"Peak reset discarded the graph or retained old maxima.");
        });
        test("Chart gaps stay discontinuous and share a true time axis",()=>{
            var now=DateTimeOffset.Now;var points=new[]{new HistoryPoint(now.AddSeconds(-4),90,54,60,5000),new HistoryPoint(now.AddSeconds(-3),91,54,60,5000),new HistoryPoint(now.AddSeconds(-2),null,54,60,5000),new HistoryPoint(now.AddSeconds(-1),95,54,60,5000),new HistoryPoint(now,96,54,60,5000)};
            var lines=HistoryChart.Segments(points,p=>p.CpuC,now,600,100,125);
            assert(lines.Length==2 && lines.All(l=>l.Length==2) && lines.SelectMany(l=>l).All(p=>p.X is >=0 and <=600 && p.Y is >=0 and <=100),"A missing reading was joined or the time axis overflowed.");
        });
        test("Diagnostic persistence survives reopen and disk failures stay outside control",()=>{
            var root=Path.Combine(Path.GetTempPath(),"aeris-telemetry-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            try{
                var now=DateTimeOffset.Now;using(var recorder=new TelemetryRecorder(root)){var sample=Sample(now);recorder.Record(new(sample,ThermalMode.Turbo,true,true,100,ServiceConfiguration.Default,null),sample);}
                using(var reopened=new TelemetryRecorder(root))assert(reopened.History.CpuPeak?.Value==90 && reopened.History.Points.Length==1,"Recorded history was lost on reopening.");
                string blocker=Path.Combine(root,"file");File.WriteAllText(blocker,"x");using var failed=new TelemetryRecorder(blocker);var state=new ServiceState(Sample(now),ThermalMode.Turbo,true,true,100,ServiceConfiguration.Default,null);failed.Record(state);
                assert(SpinWait.SpinUntil(()=>failed.Error is not null,2000) && failed.History.CpuPeak?.Value==90,"A storage fault escaped or discarded memory telemetry.");
            }finally{Directory.Delete(root,true);}
        });
        test("Conflict warnings distinguish disabled stopped services from active controllers",()=>{
            assert(new ConflictService("AWCCService","AWCC","Running","Disabled").PotentialConflict,"A running disabled service was ignored.");
            assert(new ConflictService("OCControlService","OC","Stopped","Auto").PotentialConflict,"An automatic competing service was ignored.");
            assert(!new ConflictService("AWCCService","AWCC","Stopped","Disabled").PotentialConflict,"An inactive disabled service was reported as active.");
        });
    }
}
