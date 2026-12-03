using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Aeris;
public partial class CalibrationPanel : UserControl {
    public event Func<string,Task>? CommandRequested;
    private CalibrationDevice? device;
    private CalibrationReport? report;
    private bool busy;
    public CalibrationPanel(){InitializeComponent();}
    internal void Render(CalibrationDevice? value,CalibrationState? state,Snapshot? sample,bool serviceAvailable,bool? ac=null){
        device=value;report=state?.Report;
        bool running=state?.Running==true;
        if(value is not null){
            DeviceName.Text=value.Model+" · BIOS "+value.Bios;
            DeviceDetails.Text=value.Cpu+"\n"+value.Gpu+"\n"+string.Join(" · ",value.Fans.Select(f=>$"Fan {f.Id} / sensor {f.SensorId}"));
            Compatibility.Text=!value.ProtocolVerified?value.Reason:value.CalibrationRequired?"Compatible protocol detected · calibration required before custom boost.":"Verified fan protocol · "+(value.NativeMaximumSupported?"Game Shift is available.":"Native Game Shift is unavailable.");
        }
        bool recoveryPending=state?.Report?.BaselineRestored==false;
        string? blocked=value is null?"Waiting for hardware discovery.":!serviceAvailable?"Install the fan service to calibrate hardware.":recoveryPending?"Restore the previous calibration baseline before starting again.":sample is null?"Waiting for valid thermal readings.":FanCalibration.BlockReason(value,sample,ac??FanCalibration.OnAc(),DateTimeOffset.Now);
        StartButton.IsEnabled=!busy && !running && blocked is null;CancelButton.IsEnabled=!busy && (running || recoveryPending);CancelButton.Content=recoveryPending?"Retry restoration":"Cancel calibration";DetectButton.IsEnabled=!busy && !running;
        Progress.Value=state?.Progress??0;CalibrationStatus.Text=running || recoveryPending?state!.Message:blocked??state?.Message??"Ready to measure boost and RPM.";
        CopyButton.IsEnabled=device is not null;
        if(report is not null){
            ReportSummary.Text=(report.Completed?"Saved ":"Partial report ")+report.At.ToLocalTime().ToString("g")+" · "+(report.BaselineRestored?"baseline restored":"recovery pending");
            Measurements.ItemsSource=report.Points.Select(point=>(point.Kind=="Game Shift"?"Game Shift":point.Kind=="Baseline"?"Boost 0 · BIOS":$"Boost {point.Boost}")+"  |  "+string.Join("  ·  ",point.Fans.Select(f=>$"Fan {f.Id}: {f.SteadyRpm:N0} RPM (peak {f.PeakRpm:N0}{(f.Stable?"":", unstable")})"))).ToArray();
        }
    }
    internal void ShowError(string message){CalibrationStatus.Text=message;}
    private async Task Send(string action){if(busy || CommandRequested is null)return;busy=true;try{await CommandRequested(action);}catch(Exception error){ShowError(error.Message);Storage.Log(error.ToString());}finally{busy=false;}}
    private async void DetectClick(object sender,RoutedEventArgs e)=>await Send("get");
    private async void StartClick(object sender,RoutedEventArgs e)=>await Send("calibration-start");
    private async void CancelClick(object sender,RoutedEventArgs e)=>await Send("calibration-cancel");
    private void CopyClick(object sender,RoutedEventArgs e){try{Clipboard.SetText(report is null?JsonSerializer.Serialize(device,Storage.Json):JsonSerializer.Serialize(report,Storage.Json));CalibrationStatus.Text="Report copied.";}catch(Exception error){ShowError(error.Message);}}
}
