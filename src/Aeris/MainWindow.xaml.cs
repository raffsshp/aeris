using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace Aeris;
public partial class MainWindow : Window {
    private readonly IThermalHardware hardware;
    private readonly ThermalController controller;
    private readonly Recovery recovery;
    private readonly SemaphoreSlim io = new(1);
    private readonly DispatcherTimer timer;
    private readonly Forms.NotifyIcon tray;
    private readonly EventWaitHandle showSignal;
    private readonly EventWaitHandle quitSignal;
    private readonly EventWaitHandle? globalShowSignal,globalQuitSignal;
    private readonly TelemetryRecorder localTelemetry;
    private readonly AutomaticRecovery localRecovery=new();
    private ThermalHistory? chartHistory;
    private ConflictService[] conflicts=Array.Empty<ConflictService>();
    private string? conflictError;
    private DateTimeOffset lastConflictCheck=DateTimeOffset.MinValue;
    private readonly bool demo;
    private bool quitting,initialized,startupModePending=true;
    private DateTimeOffset lastPoll=DateTimeOffset.MinValue;
    private Snapshot? latest;
    private ResponseSettings response=new();
    private ThermalSettings curves=ThermalSettings.Default;
    private AppPreferences preferences;
    private readonly bool serviceManaged;
    private ServiceState? serviceState;
    private readonly Func<ServiceConfiguration?,Task<ServiceState>> serviceTransport;
    private readonly Func<string,Task<ServiceState>> serviceActions;
    private Mutex? thermalOwner;
    private ThermalMode CurrentMode=>serviceManaged?serviceState?.Configuration.Mode??preferences.LastMode:controller.Mode;
    private bool ControlActive=>serviceManaged?serviceState?.Active==true:controller.Active;
    private bool ExternalOverride=>serviceManaged?serviceState?.ExternalOverride==true:controller.ExternalOverride;
    private bool NativeMaximum=>serviceManaged?serviceState?.NativeMaximum==true:controller.NativeMaximum;
    private int? CurrentBoost=>serviceManaged?serviceState?.AppliedBoost:controller.AppliedBoost;
    public MainWindow(bool demo,EventWaitHandle signal,EventWaitHandle quitSignal,AppPreferences? initialPreferences=null,Func<ServiceConfiguration?,Task<ServiceState>>? serviceTransport=null,EventWaitHandle? globalShow=null,EventWaitHandle? globalQuit=null,Func<string,Task<ServiceState>>? serviceActions=null) {
        this.demo=demo;showSignal=signal;this.quitSignal=quitSignal;globalShowSignal=globalShow;globalQuitSignal=globalQuit;
        InitializeComponent();
        preferences=initialPreferences??(demo?new():AppPreferences.Load());
        this.serviceActions=serviceActions??(action=>Task.Run(()=>ServiceClient.Action(action)));
        CalibrationView.CommandRequested+=CalibrationCommand;
        this.serviceTransport=serviceTransport??(configuration=>Task.Run(()=>ServiceClient.Send(configuration)));
        serviceManaged=serviceTransport is not null || !demo && ThermalService.Installed;
        localTelemetry=new(demo || serviceManaged?null:Storage.DirectoryPath);chartHistory=localTelemetry.History;
        DiagnosticsView.ResetRequested+=ResetPeaks;
        if(!demo && !serviceManaged)thermalOwner=ThermalOwnership.Acquire();
        ApplyTheme();GpuToggle.IsChecked=preferences.DetectRtx;
        LightingPanel.Demo=demo;
        Dispatcher.BeginInvoke(new Action(async()=>await LightingPanel.InitializeAsync()));
        hardware=demo?new DemoHardware():new WmiHardware();recovery=new(demo);
        controller=new(hardware,recovery.Arm,recovery.Pulse);
        response=demo?new():ResponseSettings.Load();controller.Configure(response);
        curves=demo?ThermalSettings.Default:ThermalSettings.Load();controller.ConfigureCurves(curves);
        RiseSetting.SelectedValue=response.RiseDelayMs.ToString();FallSetting.SelectedValue=response.FallDelayMs.ToString();PollSetting.SelectedValue=response.PollIntervalMs.ToString();
        using var resource=System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/aeris.ico")).Stream;
        using var originalIcon=new System.Drawing.Icon(resource);
        tray=new Forms.NotifyIcon {Icon=(System.Drawing.Icon)originalIcon.Clone(),Text="Aeris · thermal control",Visible=true};
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("Open Aeris",null,(_,_)=>Dispatcher.Invoke(ShowWindow));
        menu.Items.Add("Off · BIOS",null,async(_,_)=>await SelectMode(ThermalMode.Firmware));
        menu.Items.Add("Auto · balanced",null,async(_,_)=>await SelectMode(ThermalMode.Auto));
        menu.Items.Add("Turbo · performance",null,async(_,_)=>await SelectMode(ThermalMode.Turbo));
        menu.Items.Add("Max · 100%",null,async(_,_)=>await SelectMode(ThermalMode.Boost));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(serviceManaged?"Exit interface (fans continue)":"Exit and restore profile",null,async(_,_)=>await ExitAsync());
        tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(ShowWindow);
        StartupToggle.IsChecked=!demo && Startup.Enabled;StartupToggle.IsEnabled=!demo;
        initialized=true;
        if(demo){var at=DateTimeOffset.Now;for(int i=0;i<60;i++){var time=at.AddSeconds(i-60);var sample=new DemoHardware().Read(true) with{At=time,Principal=new(49+Math.Sin(i/7.0)*3+i/12.0,time),Cpu=new(50+Math.Sin(i/7.0)*3+i/12.0,time),Gpu=new(43+Math.Sin(i/9.0)*2,time)};chartHistory=localTelemetry.Record(new(sample,ThermalMode.Firmware,false,false,null,ServiceConfiguration.Default,null),sample,time);}}
        timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(100)};
        timer.Tick+=async(_,_)=>{
            if(quitSignal.WaitOne(0) || globalQuitSignal?.WaitOne(0)==true){await ExitAsync();return;}
            if(showSignal.WaitOne(0) || globalShowSignal?.WaitOne(0)==true)ShowWindow();
            if(!demo && DateTimeOffset.Now-lastConflictCheck>TimeSpan.FromSeconds(30)){lastConflictCheck=DateTimeOffset.Now;_ = RefreshConflicts();}
            if(latest is not null && DateTimeOffset.Now-latest.At>TimeSpan.FromSeconds(10))Unavailable("Stale readings · waiting for an update");
            if((DateTimeOffset.Now-lastPoll).TotalMilliseconds>=response.PollIntervalMs)await Poll();
        };
        timer.Start();
        Microsoft.Win32.SystemEvents.PowerModeChanged+=OnPowerMode;
        Closing+=OnClosing;
        StateChanged+=(_,_)=>MaximizeButton.Content=WindowState==WindowState.Maximized?"❐":"□";
        Microsoft.Win32.SystemEvents.UserPreferenceChanged+=OnUserPreference;
        Loaded+=async(_,_)=>await Poll();
        RefreshMode();
    }
    private async Task Poll() {
        if(quitting || !await io.WaitAsync(0))return;if(quitting){io.Release();return;}
        lastPoll=DateTimeOffset.Now;
        bool gpu=GpuToggle.IsChecked==true;
        try {
            if(serviceManaged){
                serviceState=await serviceTransport(null);
                if(quitting)return;
                var config=serviceState.Configuration;
                response=config.Response;curves=config.Curves;
                initialized=false;GpuToggle.IsChecked=config.DetectRtx;RiseSetting.SelectedValue=response.RiseDelayMs.ToString();FallSetting.SelectedValue=response.FallDelayMs.ToString();PollSetting.SelectedValue=response.PollIntervalMs.ToString();initialized=true;
                if(serviceState.Sample is not null){latest=serviceState.Sample;Render(latest,config.DetectRtx);}else Unavailable(serviceState.Error??"Waiting for the boot fan service");
                if(serviceState.Error is not null)StatusText.Text=serviceState.Error;
                RefreshMode();CalibrationView.Render(serviceState.Device,serviceState.Calibration,latest,true,demo?true:null);return;
            }
            var sample=await Task.Run(()=>{
                var now=DateTimeOffset.Now;
                if(!localRecovery.Pending && controller.Active && recovery.WasRestored)throw new InvalidOperationException("Independent watchdog restored BIOS control. Automatic recovery is checking the saved mode.");
                if(localRecovery.RefreshDue(now) && hardware is IReconnectableHardware connection)connection.Reconnect();
                var value=hardware.Read(gpu);
                if(localRecovery.Pending){if(!localRecovery.Ready(value,new(preferences.LastMode,gpu,response,curves),now))return value;controller.Emergency();controller.Select(preferences.LastMode);}
                if(startupModePending){controller.Select(preferences.LastMode);startupModePending=false;}
                controller.Tick(value,gpu);localRecovery.Healthy(now);
                return value;
            });
            if(quitting)return;
            latest=sample;Render(sample,gpu);RefreshMode();CalibrationView.Render((hardware as ICalibrationHardware)?.Discover(),null,latest,false,demo?true:null);
        } catch(Exception e) {
            if(!serviceManaged && (!localRecovery.Pending || DateTimeOffset.Now>=localRecovery.NextAttempt)){Storage.Log(e.ToString());try{await Task.Run(()=>controller.Pause(e.Message));}catch(Exception restore){Storage.Log(restore.ToString());}localRecovery.Failed(e,DateTimeOffset.Now);}
            Unavailable(e.Message);RefreshMode();
        } finally{io.Release();}
    }
    private void Render(Snapshot value,bool gpu) {
        var now=DateTimeOffset.Now;
        chartHistory=serviceState?.History??localTelemetry.Record(new(value,CurrentMode,ControlActive,NativeMaximum,CurrentBoost,new(CurrentMode,gpu,response,curves),null),value);
        bool cpu=value.Cpu?.Valid(now)==true;var primary=cpu?value.Cpu!:value.Principal;
        PrincipalName.Text=cpu?"CPU TEMPERATURE":"FIRMWARE SENSOR";
        PrincipalValue.Text=primary.Valid(now)?$"{primary.Value:0}°":"—";
        PrincipalCaption.Text=cpu?value.CpuSource??"CPU package":"WMI · identity unconfirmed";PrincipalCaption.ToolTip=PrincipalCaption.Text;
        PrincipalPeak.Text=PeakText(cpu?chartHistory.CpuPeak:chartHistory.FirmwarePeak);GpuPeak.Text=PeakText(chartHistory.GpuPeak);
        GpuValue.Text=gpu && value.Gpu.Valid(now)?$"{value.Gpu.Value:0}°":"—";
        GpuCaption.Text=!gpu?"Reading paused · Optimus":value.Gpu.Valid(now)?"NVIDIA driver reading":"No reading available";
        var one=value.Fans.FirstOrDefault();var two=value.Fans.Skip(1).FirstOrDefault();
        Fan1Sensor.Text=one is null?"Sensor —":$"ID {one.Id} · sensor {one.SensorId}";Fan2Sensor.Text=two is null?"Sensor —":$"ID {two.Id} · sensor {two.SensorId}";
        Fan1Value.Text=one is null?"— RPM":$"{one.Rpm:N0} RPM";Fan2Value.Text=two is null?"— RPM":$"{two.Rpm:N0} RPM";
        Fan1Bar.Value=one?.Rpm??0;Fan2Bar.Value=two?.Rpm??0;
        Fan1Bar.Maximum=one?.MaxRpm is >0?one.MaxRpm:5000;Fan2Bar.Maximum=two?.MaxRpm is >0?two.MaxRpm:5000;
        ProfileText.Text=ExternalOverride?"Game Shift · external":ControlActive?$"{(NativeMaximum?"Game Shift":"Boost")} {CurrentBoost}":$"BIOS baseline · profile {value.Profile}";
        double? hottest=null;
        if(value.Principal.Valid(now))hottest=value.Principal.Value;
        if(value.Cpu?.Valid(now)==true)hottest=Math.Max(hottest??0,value.Cpu.Value!.Value);
        if(gpu && value.Gpu.Valid(now))hottest=Math.Max(hottest??0,value.Gpu.Value!.Value);
        if(gpu)foreach(var reading in new[]{value.GpuHotspot,value.GpuMemory})if(reading?.Valid(now)==true)hottest=Math.Max(hottest??0,reading.Value!.Value);
        HottestValue.Text=hottest.HasValue?$"{hottest:0} °C":"—";
        DrawHistory();
        StatusText.Text=demo?"PREVIEW · simulated data":$"Updated at {now:HH:mm:ss} · interval {response.PollIntervalMs} ms";
        NoticeText.Text=conflictError??(conflicts.Any(s=>s.PotentialConflict)?ConflictServices.Message(conflicts):value.Notice??$"Aeris {Program.Version} · thermal and lighting");NoticeText.ToolTip=NoticeText.Text;
        DiagnosticsView.Render(value,chartHistory,serviceState,conflicts,conflictError,serviceManaged);
        ConnectionText.Text=demo?"Demo":serviceManaged?"Boot service connected":"System connected";ConnectionDot.Fill=new SolidColorBrush(Color.FromRgb(133,227,187));
        tray.Text=$"Aeris · {(hottest.HasValue?$"{hottest:0} °C":"no reading")} · {ModeName()}";
    }
    private static string PeakText(TemperaturePeak? peak)=>peak is null?"Peak —":$"Peak {peak.Value:0.#} °C · {peak.At.ToLocalTime():HH:mm:ss}";
    private void DrawHistory(){
        if(chartHistory is null)return;var points=chartHistory.Points;var now=DateTimeOffset.Now;double width=HistoryCanvas.ActualWidth,height=HistoryCanvas.ActualHeight;
        HistoryLine.Data=HistoryChart.Draw(points,p=>p.FirmwareC,now,width,height,125);CpuHistoryLine.Data=HistoryChart.Draw(points,p=>p.CpuC,now,width,height,125);GpuHistoryLine.Data=HistoryChart.Draw(points,p=>p.GpuC,now,width,height,125);FanHistoryLine.Data=HistoryChart.Draw(points,p=>p.FanRpm,now,width,height,7000);
    }
    private void HistorySizeChanged(object sender,SizeChangedEventArgs e)=>DrawHistory();
    private async Task RefreshConflicts(){try{var found=await Task.Run(ConflictServices.Discover);if(quitting)return;conflicts=found;conflictError=null;}catch(Exception error){conflictError="AWCC service check unavailable: "+error.Message;}}
    private async Task ResetPeaks(){
        await io.WaitAsync();try{if(serviceManaged){serviceState=await serviceActions("reset-peaks");chartHistory=serviceState.History;}else{localTelemetry.ResetPeaks();chartHistory=localTelemetry.History;}if(latest is not null)Render(latest,GpuToggle.IsChecked==true);}finally{io.Release();}
    }
    private void Unavailable(string reason) {
        PrincipalValue.Text="—";GpuValue.Text="—";Fan1Value.Text="— RPM";Fan2Value.Text="— RPM";HottestValue.Text="—";
        Fan1Bar.Value=Fan2Bar.Value=0;
        StatusText.Text=reason;StatusText.ToolTip=reason;ConnectionText.Text="Check sensors";ConnectionDot.Fill=Brushes.Goldenrod;
    }
    private string ModeName()=>CurrentMode switch{ThermalMode.Max=>"Max",ThermalMode.Auto=>"Auto",ThermalMode.Turbo=>"Turbo",_=>"Off · BIOS"};
    private void RefreshMode(){
        var device=serviceState?.Device;
        if(device is not null){GpuName.Text=device.Gpu.Split(" / ").FirstOrDefault(name=>name.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase))??device.Gpu;GpuName.ToolTip=device.Gpu;}
        bool externalG=ExternalOverride || !ControlActive && latest?.Profile==171;
        foreach(var pair in new[]{(FirmwareButton,ThermalMode.Firmware),(CurveButton,ThermalMode.Auto),(TurboButton,ThermalMode.Turbo),(BoostButton,ThermalMode.Max)}){
            bool selected=pair.Item2==CurrentMode;
            pair.Item1.IsEnabled=pair.Item2==ThermalMode.Firmware || device?.CalibrationRequired!=true;
            pair.Item1.Background=ThemePalette.Get(this,selected?"Mint":"ButtonBrush");pair.Item1.Foreground=ThemePalette.Get(this,selected?"SelectedTextBrush":"TextBrush");
        }
        CurveSummary.Text=$"Auto: boost {curves.Auto.Points[^1].Demand} at {curves.Auto.Points[^1].Temperature} °C · Turbo maximum at {curves.TurboMaximumAt} °C";
        string? fault=serviceManaged?serviceState?.Error:controller.FaultReason;
        var retry=serviceManaged?serviceState?.Recovery:localRecovery.State;
        ModeDescription.Text=serviceState?.Calibration?.Running==true?$"Calibration is running. {ModeName()} remains selected and resumes when measurements finish.":fault is not null?$"{ModeName()} is selected. Boost paused; {(ControlActive?"recovery pending":"BIOS fallback active")}. Select the mode again to retry.":externalG?$"{ModeName()} remains selected. External Game Shift (G/F9) is active; the selected curve resumes when it is released.":CurrentMode switch{
            ThermalMode.Auto=>"Balanced temperature-to-boost curve. Boost 0 uses the BIOS baseline; the selected mode stays Auto.",
            ThermalMode.Turbo=>$"Performance boost curve. Native maximum at {curves.TurboMaximumAt} °C; release below {curves.TurboMaximumAt-curves.TurboHysteresis} °C after the ramp-down delay.",
            ThermalMode.Max=>NativeMaximum?"Native Game Shift maintains maximum cooling. Max stays selected until you choose another mode.":"Maximum boost for both fans. Actual RPM is determined by the firmware.",
            _=>"No additional Aeris boost. The BIOS manages cooling."
        };
        if(device?.CalibrationRequired==true && serviceState?.Calibration?.Running!=true)ModeDescription.Text="Open Calibration to identify and measure this device before enabling custom boost. The saved mode remains selected.";
        else if(retry?.Waiting==true)ModeDescription.Text=$"{ModeName()} remains selected. Automatic recovery: checking sensors and fans; retry in {Math.Max(0,Math.Ceiling((retry.NextAttempt!.Value-DateTimeOffset.Now).TotalSeconds)):0} s. Attempt {retry.Attempts}.";
        if(fault is not null){StatusText.Text=fault;StatusText.ToolTip=fault;}
    }
    private async Task CalibrationCommand(string action){
        if(!serviceManaged){CalibrationView.ShowError("Install the fan service to calibrate hardware.");return;}
        await io.WaitAsync();try{serviceState=action=="get"?await serviceTransport(null):await serviceActions(action);if(serviceState.Sample is not null){latest=serviceState.Sample;Render(latest,serviceState.Configuration.DetectRtx);}CalibrationView.Render(serviceState.Device,serviceState.Calibration,latest,true,demo?true:null);RefreshMode();lastPoll=DateTimeOffset.MinValue;}finally{io.Release();}
    }
    private Task<ServiceState> ConfigureService(ThermalMode mode,bool gpu,ResponseSettings timing,ThermalSettings settings){
        var configuration=new ServiceConfiguration(mode,gpu,timing,settings);
        return serviceTransport(configuration);
    }
    private async Task SelectMode(ThermalMode mode,bool remember=true) {
        if(quitting)return;await io.WaitAsync();
        try {
            if(quitting)return;bool gpu=GpuToggle.IsChecked==true;
            if(serviceManaged)serviceState=await ConfigureService(mode,gpu,response,curves);
            else await Task.Run(()=>{localRecovery.Reset();controller.Select(mode);if(mode!=ThermalMode.Firmware){var sample=mode==ThermalMode.Max && latest is not null && DateTimeOffset.Now-latest.At<TimeSpan.FromSeconds(1)?latest:hardware.Read(mode==ThermalMode.Max?false:gpu);controller.Tick(sample,gpu);}});
            startupModePending=false;
            if(remember){preferences=preferences with{LastMode=mode};SavePreferences();}
            Storage.Log($"Requested mode: {mode}");RefreshMode();lastPoll=DateTimeOffset.MinValue;
        } catch(Exception e){Storage.Log(e.ToString());try{await Task.Run(()=>controller.Pause(e.Message));}catch(Exception restore){Storage.Log(restore.ToString());}StatusText.Text=e.Message;System.Windows.MessageBox.Show(this,e.Message,"Aeris",MessageBoxButton.OK,MessageBoxImage.Information);RefreshMode();}
        finally{io.Release();}
    }
    private async void FirmwareClick(object sender,RoutedEventArgs e)=>await SelectMode(ThermalMode.Firmware);
    private async void CurveClick(object sender,RoutedEventArgs e)=>await SelectMode(ThermalMode.Curve);
    private async void TurboClick(object sender,RoutedEventArgs e)=>await SelectMode(ThermalMode.Turbo);
    private async void EditCurvesClick(object sender,RoutedEventArgs e){
        var editor=new CurveEditorWindow(this,curves);if(editor.ShowDialog()!=true || editor.Result is null)return;
        await io.WaitAsync();try{if(quitting)return;var value=editor.Result.Validated();if(serviceManaged)serviceState=await ConfigureService(CurrentMode,GpuToggle.IsChecked==true,response,value);else controller.ConfigureCurves(value);if(!demo)value.Save();curves=value;RefreshMode();lastPoll=DateTimeOffset.MinValue;}catch(Exception error){StatusText.Text=error.Message;Storage.Log(error.ToString());}finally{io.Release();}
    }
    private async void BoostClick(object sender,RoutedEventArgs e)=>await SelectMode(ThermalMode.Boost);
    private async void GpuChanged(object sender,RoutedEventArgs e){if(!initialized)return;preferences=preferences with{DetectRtx=GpuToggle.IsChecked==true};SavePreferences();await UpdateServiceSettings();lastPoll=DateTimeOffset.MinValue;}
    private async void ResponseChanged(object sender,System.Windows.Controls.SelectionChangedEventArgs e) {
        if(!initialized)return;
        var value=new ResponseSettings(int.Parse((string)RiseSetting.SelectedValue),int.Parse((string)FallSetting.SelectedValue),int.Parse((string)PollSetting.SelectedValue)).Checked();
        await io.WaitAsync();
        try{if(quitting)return;response=value;if(serviceManaged)serviceState=await ConfigureService(CurrentMode,GpuToggle.IsChecked==true,response,curves);else controller.Configure(value);if(!demo)value.Save();lastPoll=DateTimeOffset.MinValue;}
        catch(Exception error){Storage.Log(error.ToString());StatusText.Text="Could not save settings: "+error.Message;}
        finally{io.Release();}
    }
    private void SavePreferences(){if(!demo)try{preferences.Save();}catch(Exception error){Storage.Log(error.ToString());StatusText.Text="Could not save preferences: "+error.Message;}}
    private void ApplyTheme(){ThemePalette.Apply(this,preferences.Theme);ThemeButton.Content=preferences.Theme switch{AppTheme.Light=>"\uE706",AppTheme.Dark=>"\uE708",_=>"\uE7F4"};ThemeButton.ToolTip=$"Theme: {preferences.Theme} · click to switch";System.Windows.Automation.AutomationProperties.SetName(ThemeButton,$"Theme: {preferences.Theme}");if(initialized)RefreshMode();}
    private void ThemeClick(object sender,RoutedEventArgs e){preferences=preferences with{Theme=(AppTheme)(((int)preferences.Theme+1)%3)};ApplyTheme();SavePreferences();}
    private void OnUserPreference(object sender,Microsoft.Win32.UserPreferenceChangedEventArgs e){if(preferences.Theme==AppTheme.System)Dispatcher.BeginInvoke(new Action(ApplyTheme));}
    private async Task UpdateServiceSettings(){if(!serviceManaged)return;await io.WaitAsync();try{serviceState=await ConfigureService(CurrentMode,preferences.DetectRtx,response,curves);}catch(Exception error){StatusText.Text=error.Message;Storage.Log(error.ToString());}finally{io.Release();}}
    private void StartupChanged(object sender,RoutedEventArgs e){if(!initialized)return;try{Startup.Set(StartupToggle.IsChecked==true);}catch(Exception error){StartupToggle.IsChecked=Startup.Enabled;System.Windows.MessageBox.Show(this,error.Message,"Aeris startup");}}
    private void MaximizeClick(object sender,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    private void HideClick(object sender,RoutedEventArgs e)=>Hide();
    private void MinimizeClick(object sender,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    private void ShowWindow(){Show();WindowState=WindowState.Normal;Activate();}
    private void OnClosing(object? sender,CancelEventArgs e){if(!quitting){e.Cancel=true;Hide();}}
    private async void OnPowerMode(object sender,Microsoft.Win32.PowerModeChangedEventArgs e){if(serviceManaged)return;if(e.Mode==Microsoft.Win32.PowerModes.Suspend)await Dispatcher.InvokeAsync(async()=>{await io.WaitAsync();try{await Task.Run(()=>controller.Pause("Suspended: BIOS baseline cooling until resume."));}finally{io.Release();}});else if(e.Mode==Microsoft.Win32.PowerModes.Resume)await Dispatcher.InvokeAsync(async()=>await SelectMode(preferences.LastMode,false));}
    private async void ExitClick(object sender,RoutedEventArgs e)=>await ExitAsync();
    public async void Exit()=>await ExitAsync();
    private async Task ExitAsync() {
        if(quitting)return;quitting=true;timer.Stop();LightingPanel.StopTimers();
        try {
            if(!await io.WaitAsync(5000)){Storage.Log("Collector blocked during shutdown; independent recovery remains armed.");}
            else{try{await Task.Run(()=>controller.Emergency());hardware.Dispose();}finally{io.Release();}}
        }catch(Exception e){Storage.Log(e.ToString());}
        finally{localTelemetry.Dispose();Microsoft.Win32.SystemEvents.PowerModeChanged-=OnPowerMode;Microsoft.Win32.SystemEvents.UserPreferenceChanged-=OnUserPreference;if(thermalOwner is not null){thermalOwner.ReleaseMutex();thermalOwner.Dispose();thermalOwner=null;}tray.Visible=false;tray.Dispose();System.Windows.Application.Current.Shutdown();}
    }
    public void SavePreview(string path,Window? target=null) {
        var root=target??this;root.UpdateLayout();var bitmap=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(root);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var output=File.Create(Path.GetFullPath(path));encoder.Save(output);
    }
}
