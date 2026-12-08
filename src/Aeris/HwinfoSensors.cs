using System;
using System.Linq;
using Hwinfo.SharedMemory;

namespace Aeris;
internal record AuxiliaryTemperatures(Reading? Cpu=null,Reading? Hotspot=null,Reading? Memory=null,string? CpuSource=null);
internal sealed class HwinfoSensors : IDisposable {
    private readonly SharedMemoryReader reader=new(new SharedMemoryReaderOptions{MutexTimeout=TimeSpan.FromMilliseconds(10),StalenessTimeout=TimeSpan.FromSeconds(10),ReuseUnchangedPolls=true});
    internal AuxiliaryTemperatures Read(string gpuModel){
        try{return reader.TryReadLocal(out var values)?Select(values,gpuModel,DateTimeOffset.Now):new();}catch{return new();}
    }
    internal static AuxiliaryTemperatures Select(SensorReadings values,string gpuModel,DateTimeOffset now){
        if(now-values.PollTime>TimeSpan.FromSeconds(10) || values.PollTime>now.AddSeconds(3))return new();
        var temperatures=values.Readings.Where(r=>r.ReadingType==SensorType.Temp && double.IsFinite(r.Value) && r.Value is >=10 and <=125).ToArray();
        var cpus=temperatures.Where(r=>r.Sensor.NameOrig.StartsWith("CPU",StringComparison.OrdinalIgnoreCase) && r.LabelOrig is "CPU (Tctl/Tdie)" or "CPU Package").OrderByDescending(r=>r.Value).ToArray();
        string model=gpuModel.EndsWith(" GPU",StringComparison.OrdinalIgnoreCase)?gpuModel[..^4]:gpuModel;
        var gpuSensors=values.Sensors.Where(s=>model.Length>0 && s.NameOrig.Contains(model,StringComparison.OrdinalIgnoreCase)).ToArray();
        SensorReading? Gpu(string label)=>gpuSensors.Length!=1?null:temperatures.Where(r=>r.Sensor==gpuSensors[0] && r.LabelOrig==label).Cast<SensorReading?>().FirstOrDefault();
        Reading? Convert(SensorReading? value)=>value is {} item?new(item.Value,values.PollTime):null;
        return new(cpus.Length>0?Convert(cpus[0]):null,Convert(Gpu("GPU Hot Spot Temperature")),Convert(Gpu("GPU Memory Junction Temperature")),cpus.Length>0?"HWiNFO · "+cpus[0].LabelOrig:null);
    }
    public void Dispose()=>reader.Dispose();
}
