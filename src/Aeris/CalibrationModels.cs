using System;
using System.IO;
using System.Linq;

namespace Aeris;
public record FanDescriptor(int Id,int SensorId,int NominalMaxRpm);
public record CalibrationDevice(string Manufacturer,string Model,string Bios,string Cpu,string Gpu,string Fingerprint,FanDescriptor[] Fans,int[] Profiles,bool ProtocolVerified,bool NativeMaximumSupported,bool CalibrationRequired,string? Reason=null);
public record FanMeasurement(int Id,int SteadyRpm,int PeakRpm,int SpreadRpm,bool Stable);
public record CalibrationPoint(string Kind,int? Boost,FanMeasurement[] Fans,double HighestTemperature,int Samples);
public record CalibrationReport(int Schema,string Fingerprint,CalibrationDevice Device,DateTimeOffset At,CalibrationPoint[] Points,bool Completed,bool BaselineRestored,string? Error);
public record CalibrationState(string Phase,string Message,int Progress,bool Running,CalibrationDevice Device,CalibrationReport? Report=null);
public interface ICalibrationHardware {
    CalibrationDevice Discover();
    IDisposable AuthorizeCalibration();
    void AcceptCalibration(CalibrationReport report);
}
internal static class CalibrationStore {
    internal static string Path=>System.IO.Path.Combine(ThermalService.DataDirectory,"calibration.json");
    internal static CalibrationReport? Load(string fingerprint){try{var report=Storage.Read<CalibrationReport>(Path);return Matches(report,fingerprint)?report:null;}catch{return null;}}
    internal static bool Matches(CalibrationReport report,string fingerprint)=>report.Schema==1 && report.Completed && report.BaselineRestored && report.Fingerprint==fingerprint && report.Device.Fingerprint==fingerprint && report.Device.ProtocolVerified && report.Device.Fans.Select(f=>f.Id).Distinct().Count()==2 && report.Points.All(p=>p.Fans.Select(f=>f.Id).Order().SequenceEqual(report.Device.Fans.Select(f=>f.Id).Order()) && p.Fans.All(f=>f.SteadyRpm is >=0 and <=20000 && f.PeakRpm is >=0 and <=20000)) && report.Points.Any(p=>p.Kind=="Boost" && p.Boost==100 && p.Fans.All(f=>f.SteadyRpm>0 && f.Stable)) && (!report.Device.NativeMaximumSupported || report.Points.Any(p=>p.Kind=="Game Shift" && p.Fans.All(f=>f.SteadyRpm>0 && f.Stable)));
    internal static void Save(CalibrationReport report){if(!Matches(report,report.Fingerprint))throw new InvalidDataException("Calibration did not establish a stable manual maximum for both fans.");Storage.Write(Path,report);}
}
internal sealed class CalibrationAuthorization : IDisposable {
    private readonly Action release;
    internal CalibrationAuthorization(Action release){this.release=release;}
    public void Dispose()=>release();
}
