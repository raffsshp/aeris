using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Aeris;
public partial class DiagnosticsPanel : UserControl {
    public event Func<Task>? ResetRequested;
    private object? report;
    public DiagnosticsPanel(){InitializeComponent();}
    private static string Number(double? value,string unit)=>value.HasValue?$"{value:0.#} {unit}":"Unavailable";
    private static string Temp(Reading? value,DateTimeOffset now)=>Number(TelemetryBuffer.Temperature(value,now),"°C");
    internal void Render(Snapshot? sample,ThermalHistory? history,ServiceState? service,ConflictService[] conflicts,string? conflictError,bool serviceManaged){
        var now=DateTimeOffset.Now;var gpu=sample?.Diagnostics;
        if(gpu is not null && (now-gpu.At>TimeSpan.FromSeconds(15) || gpu.At>now.AddSeconds(3)))gpu=null;
        PowerText.Text=$"GPU power: {Number(gpu?.PowerW,"W")}   ·   Effective limit: {Number(gpu?.EnforcedLimitW,"W")}   ·   Requested limit: {Number(gpu?.PowerLimitW,"W")}";
        ClockText.Text=$"GPU load: {Number(gpu?.UtilizationPercent,"%")}   ·   Graphics: {Number(gpu?.GraphicsClockMhz,"MHz")}   ·   Memory: {Number(gpu?.MemoryClockMhz,"MHz")}   ·   P-state: {(gpu?.PState is {} state?$"P{state}":"Unavailable")}";
        ReasonsText.Text=gpu is null?"Unavailable":string.Join(" · ",gpu.Reasons);
        SensorsText.Text=$"CPU: {Temp(sample?.Cpu,now)} ({sample?.CpuSource??"optional HWiNFO shared memory unavailable"})\nFirmware: {Temp(sample?.Principal,now)} (highest valid linked WMI sensor; identity unconfirmed)\nGPU core: {Temp(sample?.Gpu,now)} (NVML) · Hot spot: {Temp(sample?.GpuHotspot,now)} · Memory junction: {Temp(sample?.GpuMemory,now)} (HWiNFO when available)";
        PeaksText.Text=history is null?"Waiting for history.":$"Recorded since {history.StartedAt.ToLocalTime():g} · CPU peak {Number(history.CpuPeak?.Value,"°C")} · GPU peak {Number(history.GpuPeak?.Value,"°C")} · Firmware peak {Number(history.FirmwarePeak?.Value,"°C")}";
        ConflictText.Text=conflictError??ConflictServices.Message(conflicts);
        RecordingText.Text=service?.DiagnosticError??(serviceManaged?"The service keeps a 5-minute history and bounded local diagnostic logs in ProgramData\\Aeris, even while the interface is closed.":"The local interface keeps a 5-minute history. Install the fan service to record while the interface is closed.");
        if(service?.Recovery is {} recovery)RecordingText.Text+=$"\nAutomatic recoveries: {recovery.SuccessfulRecoveries} · {(recovery.Waiting?"Recovery pending":"Monitoring")} · Last fault: {recovery.LastFault??"None"}";
        report=new{At=now,Sample=sample,History=history,Service=service is null?null:service with{History=null},Conflicts=conflicts,ConflictCheckError=conflictError};
    }
    private void ExportClick(object sender,RoutedEventArgs e){
        var dialog=new Microsoft.Win32.SaveFileDialog{Title="Export Aeris diagnostics",Filter="JSON report (*.json)|*.json",FileName="Aeris-diagnostics-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".json"};
        if(dialog.ShowDialog()==true)try{File.WriteAllText(dialog.FileName,JsonSerializer.Serialize(report,Storage.Json));RecordingText.Text="Diagnostics exported.";}catch(Exception error){RecordingText.Text=error.Message;}
    }
    private async void ResetClick(object sender,RoutedEventArgs e){try{if(ResetRequested is not null)await ResetRequested();}catch(Exception error){RecordingText.Text=error.Message;}}
}
