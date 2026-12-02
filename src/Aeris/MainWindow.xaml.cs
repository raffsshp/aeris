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
    private readonly List<double?> history=new();
    private readonly bool demo;
    private bool quitting,initialized;
    private DateTimeOffset lastPoll=DateTimeOffset.MinValue;
    private Snapshot? latest;
    private ResponseSettings response=new();
    private ThermalSettings curves=ThermalSettings.Default;
    public MainWindow(bool demo,EventWaitHandle signal,EventWaitHandle quitSignal) {
        this.demo=demo;showSignal=signal;this.quitSignal=quitSignal;
        InitializeComponent();
        ScreenPanel.Demo=demo;LightingPanel.Demo=demo;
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
        menu.Items.Add("Reset software dimming",null,(_,_)=>Dispatcher.Invoke(ScreenPanel.ResetSoftwareDimming));
        menu.Items.Add("Exit and restore profile",null,async(_,_)=>await ExitAsync());
        tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(ShowWindow);
        StartupToggle.IsChecked=!demo && Startup.Enabled;StartupToggle.IsEnabled=!demo;
        initialized=true;
        if(demo)for(int i=0;i<60;i++)history.Add(49+Math.Sin(i/7.0)*3+i/12.0);
        timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(100)};
        timer.Tick+=async(_,_)=>{
            if(quitSignal.WaitOne(0)){await ExitAsync();return;}
            if(showSignal.WaitOne(0))ShowWindow();
            if(latest is not null && DateTimeOffset.Now-latest.At>TimeSpan.FromSeconds(10))Unavailable("Stale readings · waiting for an update");
            if((DateTimeOffset.Now-lastPoll).TotalMilliseconds>=response.PollIntervalMs)await Poll();
        };
        timer.Start();
        Microsoft.Win32.SystemEvents.PowerModeChanged+=OnPowerMode;
        Closing+=OnClosing;
        StateChanged+=(_,_)=>MaximizeButton.Content=WindowState==WindowState.Maximized?"❐":"□";
        Loaded+=async(_,_)=>await Poll();
        RefreshMode();
    }
    private async Task Poll() {
        if(quitting)return;await io.WaitAsync();if(quitting){io.Release();return;}
        lastPoll=DateTimeOffset.Now;
        bool gpu=GpuToggle.IsChecked==true;
        try {
            var sample=await Task.Run(()=>{
                if(recovery.WasRestored || (controller.Mode==ThermalMode.Firmware && controller.Active))controller.Emergency();
                var value=hardware.Read(gpu);
                controller.Tick(value,gpu);
                return value;
            });
            if(quitting)return;
            latest=sample;Render(sample,gpu);RefreshMode();
        } catch(Exception e) {
            Storage.Log(e.ToString());
            try{await Task.Run(()=>controller.Emergency());}catch(Exception restore){Storage.Log(restore.ToString());}
            Unavailable(e.Message);RefreshMode();
        } finally{io.Release();}
    }
    private void Render(Snapshot value,bool gpu) {
        var now=DateTimeOffset.Now;
        PrincipalValue.Text=value.Principal.Valid(now)?$"{value.Principal.Value:0}°":"—";
        GpuValue.Text=gpu && value.Gpu.Valid(now)?$"{value.Gpu.Value:0}°":"—";
        GpuCaption.Text=!gpu?"Reading paused · Optimus":value.Gpu.Valid(now)?"NVIDIA driver reading":"No reading available";
        var one=value.Fans.FirstOrDefault(f=>f.Id==50);var two=value.Fans.FirstOrDefault(f=>f.Id==51);
        Fan1Value.Text=one is null?"— RPM":$"{one.Rpm:N0} RPM";Fan2Value.Text=two is null?"— RPM":$"{two.Rpm:N0} RPM";
        Fan1Bar.Value=one?.Rpm??0;Fan2Bar.Value=two?.Rpm??0;
        Fan1Bar.Maximum=one?.MaxRpm is >0?one.MaxRpm:5000;Fan2Bar.Maximum=two?.MaxRpm is >0?two.MaxRpm:5000;
        ProfileText.Text=controller.Active?$"{(controller.NativeMaximum?"Game Shift":"Demand")} {controller.AppliedBoost}%":$"Profile {value.Profile}";
        double? hottest=null;
        if(value.Principal.Valid(now))hottest=value.Principal.Value;
        if(gpu && value.Gpu.Valid(now))hottest=Math.Max(hottest??0,value.Gpu.Value!.Value);
        HottestValue.Text=hottest.HasValue?$"{hottest:0} °C":"—";
        history.Add(hottest);if(history.Count>60)history.RemoveAt(0);
        var points=new PointCollection();double width=Math.Max(100,HistoryCanvas.ActualWidth);
        for(int i=0;i<history.Count;i++)if(history[i].HasValue)points.Add(new Point(width*i/59,Math.Clamp(80-(history[i]!.Value-25)*80/75,0,80)));
        HistoryLine.Points=points;
        StatusText.Text=demo?"PREVIEW · simulated data":$"Updated at {now:HH:mm:ss} · interval {response.PollIntervalMs} ms";
        NoticeText.Text=value.Notice??"Aeris 1.4.1 · thermal, displays and lighting";
        ConnectionText.Text=demo?"Demo":"System connected";ConnectionDot.Fill=new SolidColorBrush(Color.FromRgb(133,227,187));
        tray.Text=$"Aeris · {(hottest.HasValue?$"{hottest:0} °C":"no reading")} · {ModeName()}";
    }
    private void Unavailable(string reason) {
        PrincipalValue.Text="—";GpuValue.Text="—";Fan1Value.Text="— RPM";Fan2Value.Text="— RPM";HottestValue.Text="—";
        Fan1Bar.Value=Fan2Bar.Value=0;
        StatusText.Text=reason;StatusText.ToolTip=reason;ConnectionText.Text="Verificar sensores";ConnectionDot.Fill=Brushes.Goldenrod;
    }
    private string ModeName()=>!controller.Active && latest?.Profile==171?"Max · G key":controller.Mode switch{ThermalMode.Max=>"Max",ThermalMode.Auto=>"Auto",ThermalMode.Turbo=>"Turbo",_=>latest?.Profile==171?"Max · G key":"Off · BIOS"};
    private void RefreshMode(){
        bool externalG=!controller.Active && latest?.Profile==171;
        foreach(var pair in new[]{(FirmwareButton,ThermalMode.Firmware),(CurveButton,ThermalMode.Auto),(TurboButton,ThermalMode.Turbo),(BoostButton,ThermalMode.Max)}){
            bool selected=pair.Item2==(externalG?ThermalMode.Max:controller.Mode);
            pair.Item1.Background=new SolidColorBrush(selected?Color.FromRgb(133,227,187):Color.FromRgb(27,39,44));pair.Item1.Foreground=selected?new SolidColorBrush(Color.FromRgb(13,32,25)):Brushes.WhiteSmoke;
        }
        CurveSummary.Text=$"Auto: 100% at {curves.Auto.Points[^1].Temperature} °C · Turbo: 100% at {curves.TurboMaximumAt} °C";
        ModeDescription.Text=controller.Mode==ThermalMode.Firmware && controller.Active?"Restore pending. The original profile has not been confirmed yet.":externalG?"Game Shift is active through G/F9. The firmware controls maximum cooling.":controller.Mode switch{
            ThermalMode.Auto=>$"Balanced curve based on the highest temperature. Below {curves.FirmwareBelow} °C, BIOS control resumes after the ramp-down delay.",
            ThermalMode.Turbo=>$"Performance curve. Maximum at {curves.TurboMaximumAt} °C; releases at {curves.TurboMaximumAt-curves.TurboHysteresis} °C after the ramp-down delay.",
            ThermalMode.Max=>controller.NativeMaximum?"Game Shift maintains maximum cooling continuously through the G/F9 control path.":"Continuous maximum demand for both fans. Physical acceleration depends on the firmware.",
            _=>"Aeris fan control is off. The BIOS manages cooling; the fans remain available."
        };
    }
    private async Task SelectMode(ThermalMode mode) {
        if(quitting || !await io.WaitAsync(0))return;
        try {
            bool gpu=GpuToggle.IsChecked==true;
            await Task.Run(()=>{controller.Select(mode);if(mode!=ThermalMode.Firmware){var sample=mode==ThermalMode.Max && latest is not null && DateTimeOffset.Now-latest.At<TimeSpan.FromSeconds(1)?latest:hardware.Read(mode==ThermalMode.Max?false:gpu);controller.Tick(sample,gpu);}});
            Storage.Log($"Requested mode: {mode}");RefreshMode();lastPoll=DateTimeOffset.MinValue;
        } catch(Exception e){Storage.Log(e.ToString());try{await Task.Run(()=>controller.Emergency());}catch(Exception restore){Storage.Log(restore.ToString());}StatusText.Text=e.Message;System.Windows.MessageBox.Show(this,e.Message,"Aeris",MessageBoxButton.OK,MessageBoxImage.Information);RefreshMode();}
        finally{io.Release();}
    }
    private async void FirmwareClick(object sender,RoutedEventArgs e)=>await SelectMode(ThermalMode.Firmware);
    private async void CurveClick(object sender,RoutedEventArgs e)=>await SelectMode(ThermalMode.Curve);
    private async void TurboClick(object sender,RoutedEventArgs e)=>await SelectMode(ThermalMode.Turbo);
    private async void EditCurvesClick(object sender,RoutedEventArgs e){
        var editor=new CurveEditorWindow(this,curves);if(editor.ShowDialog()!=true || editor.Result is null)return;
        await io.WaitAsync();try{if(quitting)return;var value=editor.Result.Validated();if(!demo)value.Save();controller.ConfigureCurves(value);curves=value;RefreshMode();lastPoll=DateTimeOffset.MinValue;}catch(Exception error){StatusText.Text=error.Message;Storage.Log(error.ToString());}finally{io.Release();}
    }
    private async void BoostClick(object sender,RoutedEventArgs e)=>await SelectMode(ThermalMode.Boost);
    private void GpuChanged(object sender,RoutedEventArgs e){if(initialized)lastPoll=DateTimeOffset.MinValue;}
    private async void ResponseChanged(object sender,System.Windows.Controls.SelectionChangedEventArgs e) {
        if(!initialized)return;
        var value=new ResponseSettings(int.Parse((string)RiseSetting.SelectedValue),int.Parse((string)FallSetting.SelectedValue),int.Parse((string)PollSetting.SelectedValue)).Checked();
        await io.WaitAsync();
        try{if(quitting)return;controller.Configure(value);response=value;if(!demo)value.Save();lastPoll=DateTimeOffset.MinValue;}
        catch(Exception error){Storage.Log(error.ToString());StatusText.Text="Could not save settings: "+error.Message;}
        finally{io.Release();}
    }
    private void StartupChanged(object sender,RoutedEventArgs e){if(!initialized)return;try{Startup.Set(StartupToggle.IsChecked==true);}catch(Exception error){StartupToggle.IsChecked=Startup.Enabled;System.Windows.MessageBox.Show(this,error.Message,"Aeris startup");}}
    private void MaximizeClick(object sender,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    private void HideClick(object sender,RoutedEventArgs e)=>Hide();
    private void MinimizeClick(object sender,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    private void ShowWindow(){Show();WindowState=WindowState.Normal;Activate();}
    private void OnClosing(object? sender,CancelEventArgs e){if(!quitting){e.Cancel=true;Hide();}}
    private async void OnPowerMode(object sender,Microsoft.Win32.PowerModeChangedEventArgs e){if(e.Mode==Microsoft.Win32.PowerModes.Suspend)await Dispatcher.InvokeAsync(async()=>await SelectMode(ThermalMode.Firmware));}
    private async void ExitClick(object sender,RoutedEventArgs e)=>await ExitAsync();
    public async void Exit()=>await ExitAsync();
    private async Task ExitAsync() {
        if(quitting)return;quitting=true;timer.Stop();ScreenPanel.StopTimers();LightingPanel.StopTimers();
        try {
            if(!await io.WaitAsync(5000)){Storage.Log("Collector blocked during shutdown; independent recovery remains armed.");}
            else{try{await Task.Run(()=>controller.Emergency());hardware.Dispose();}finally{io.Release();}}
        }catch(Exception e){Storage.Log(e.ToString());}
        finally{Microsoft.Win32.SystemEvents.PowerModeChanged-=OnPowerMode;tray.Visible=false;tray.Dispose();System.Windows.Application.Current.Shutdown();}
    }
    public void SavePreview(string path,Window? target=null) {
        var root=target??this;root.UpdateLayout();var bitmap=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(root);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var output=File.Create(Path.GetFullPath(path));encoder.Save(output);
    }
}
