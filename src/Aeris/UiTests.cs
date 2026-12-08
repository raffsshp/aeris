using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms=System.Windows.Forms;

namespace Aeris;
public static class UiTests {
    internal static int RunHiddenStartup(MainWindow window,string output){
        var controller=(ThermalController)typeof(MainWindow).GetField("controller",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)!;
        var checks=new[]{new{name="Tray startup does not require a loaded window",passed=!window.IsVisible},new{name="Saved Max mode is applied while the window is hidden",passed=controller.Mode==ThermalMode.Max && controller.Active && controller.AppliedBoost==100}};
        int failed=checks.Count(c=>!c.passed);Storage.Write(System.IO.Path.GetFullPath(output),new{passed=checks.Length-failed,failed,tests=checks});return failed==0?0:1;
    }
    internal static async Task<int> RunService(MainWindow window,string output){
        var checks=new List<object>();int failures=0;
        T Field<T>(string name)=>(T)typeof(MainWindow).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!.GetValue(window)!;
        void Check(string name,bool ok){checks.Add(new{name,passed=ok});if(!ok)failures++;}
        ServiceState State()=>Field<ServiceState>("serviceState");
        try{
            await Task.Delay(700);Check("Service-backed window selects the shared saved mode",State().Configuration.Mode==ThermalMode.Auto && State().AppliedBoost==4);
            Field<ComboBox>("RiseSetting").SelectedValue="500";await Task.Delay(500);
            Check("Response settings cross the service boundary without UI thread access",State().Configuration.Response.RiseDelayMs==500);
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(120)};
            timer.Tick+=(_,_)=>{var dialog=System.Windows.Application.Current.Windows.OfType<CurveEditorWindow>().SingleOrDefault();if(dialog is null)return;timer.Stop();var rows=(List<(TextBox Temperature,TextBox Demand)>)typeof(CurveEditorWindow).GetField("autoRows",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(dialog)!;rows[5].Demand.Text="35";dialog.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
            timer.Start();Field<Button>("EditCurvesButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(500);
            Check("Settings applies and persists the edited boost through the service",State().Configuration.Curves.Auto.Points[5].Demand==35 && State().Configuration.Mode==ThermalMode.Auto);
            var toggle=Field<CheckBox>("GpuToggle");toggle.IsChecked=false;toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));await Task.Delay(500);
            Check("RTX preference updates the service without changing mode",!State().Configuration.DetectRtx && State().Configuration.Mode==ThermalMode.Auto);
            var prior=State();typeof(MainWindow).GetField("serviceState",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(window,prior with{Mode=ThermalMode.Firmware,Active=false,Error="Simulated BIOS fallback"});typeof(MainWindow).GetMethod("RefreshMode",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,null);
            Check("BIOS fallback keeps the user's mode highlighted",Field<TextBlock>("ModeDescription").Text.Contains("Auto is selected") && ((SolidColorBrush)Field<Button>("CurveButton").Background).Color==((SolidColorBrush)window.FindResource("Mint")).Color);
            Field<Button>("TurboButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(500);
            Check("Explicit service mode selection is remembered",State().Configuration.Mode==ThermalMode.Turbo && Field<AppPreferences>("preferences").LastMode==ThermalMode.Turbo);
            var calibration=Field<CalibrationPanel>("CalibrationView");
            calibration.StartButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(700);
            Check("Calibration starts through the service without changing the selected mode",State().Calibration?.Running==true && State().Configuration.Mode==ThermalMode.Turbo && calibration.CancelButton.IsEnabled);
            calibration.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(700);
            Check("Calibration cancellation restores baseline and resumes the saved selection",State().Calibration?.Running==false && State().Calibration?.Report?.BaselineRestored==true && State().Configuration.Mode==ThermalMode.Turbo);
        }catch(Exception error){failures++;checks.Add(new{name="Service-backed UI",passed=false,error=error.ToString()});}
        Storage.Write(System.IO.Path.GetFullPath(output),new{passed=checks.Count-failures,failed=failures,tests=checks,hardware="simulated service"});return failures==0?0:1;
    }
    [DllImport("user32.dll",EntryPoint="SendMessageW")] private static extern IntPtr SendMessage(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
    private static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject root){for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);yield return child;foreach(var nested in Descendants(child))yield return nested;}}
    private static int HitTest(Window window,Point screen) {
        int packed=unchecked(((int)screen.Y<<16)|((int)screen.X&65535));
        return (int)SendMessage(new System.Windows.Interop.WindowInteropHelper(window).Handle,0x84,IntPtr.Zero,new IntPtr(packed));
    }
    public static async Task<int> Run(MainWindow window,string output) {
        var results=new List<object>();int failures=0;
        T Field<T>(string name)=>(T)typeof(MainWindow).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!.GetValue(window)!;
        void Check(string name,bool condition){if(!condition)failures++;results.Add(new{name,passed=condition});}
        async Task Click(string name){Field<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(300);}
        try {
            await Task.Delay(400);
            Check("Window opens with simulated readings",Field<TextBlock>("PrincipalValue").Text=="54°" && Field<TextBlock>("GpuValue").Text=="44°");
            Check("Temperature and RPM labels inherit readable tab colors",new[]{Field<TextBlock>("PrincipalValue"),Field<TextBlock>("GpuValue"),Field<TextBlock>("Fan1Value"),Field<TextBlock>("Fan2Value")}.All(t=>((SolidColorBrush)t.Foreground).Color==((SolidColorBrush)window.FindResource("TextBrush")).Color));
            Check("System tray icon is active",Field<Forms.NotifyIcon>("tray").Visible);
            Check("Branding and restored temperature history render",window.Title=="Aeris" && !Field<System.Windows.Shapes.Path>("HistoryLine").Data.IsEmpty());
            Check("Startup changes are disabled in demo mode",!Field<CheckBox>("StartupToggle").IsEnabled);
            Check("Window borders support native resizing",window.ResizeMode==ResizeMode.CanResize && System.Windows.Shell.WindowChrome.GetWindowChrome(window).ResizeBorderThickness.Left>=6);
            Check("Empty header area behaves as a native caption",HitTest(window,window.PointToScreen(new Point(450,40)))==2);
            Check("Right border returns the native resize hit test",HitTest(window,window.PointToScreen(new Point(window.ActualWidth-2,window.ActualHeight/2)))==11);
            var max=Field<Button>("MaximizeButton");
            Check("Caption buttons remain clickable",HitTest(window,max.PointToScreen(new Point(max.ActualWidth/2,max.ActualHeight/2)))==1);
            double originalWidth=window.Width,originalHeight=window.Height;
            window.Width=1100;window.Height=820;window.UpdateLayout();await Task.Delay(100);
            Check("Layout follows window size changes",Math.Abs(window.ActualWidth-1100)<2 && Math.Abs(window.ActualHeight-820)<2);
            window.Width=originalWidth;window.Height=originalHeight;
            await Click("MaximizeButton");bool maximized=window.WindowState==WindowState.Maximized;
            await Click("MaximizeButton");
            Check("Maximize and restore work",maximized && window.WindowState==WindowState.Normal);
            window.Close();Check("Closing the window keeps the tray process active",!window.IsVisible && Field<Forms.NotifyIcon>("tray").Visible);
            window.Show();
            await Click("BoostButton");
            Check("Max drives both simulated fans",Field<ThermalController>("controller").Mode==ThermalMode.Boost && Field<DemoHardware>("hardware").Boosts[50]==100 && Field<DemoHardware>("hardware").Boosts[51]==100);
            await Click("CurveButton");
            await Task.Delay(2300);
            Check("Auto applies linked fan demand",Field<ThermalController>("controller").Mode==ThermalMode.Curve && Field<DemoHardware>("hardware").Boosts[50]==4);
            await Click("TurboButton");await Task.Delay(2300);
            Check("Proportional Turbo mode is available",Field<ThermalController>("controller").Mode==ThermalMode.Turbo && Field<DemoHardware>("hardware").Boosts[50]==8);
            var editor=new CurveEditorWindow(window,ThermalSettings.Default);editor.Show();await Task.Delay(100);editor.UpdateLayout();
            Check("Curve editor opens valid drafts without applying them",editor.ReadSettings().Auto.Points.Length==8 && editor.ReadSettings().TurboMaximumAt==75 && Field<ThermalController>("controller").Mode==ThermalMode.Turbo);
            var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)editor.ActualWidth,(int)editor.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(editor);var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));using(var stream=System.IO.File.Create(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(output)!,"aeris-curves-preview.png")))encoder.Save(stream);editor.Close();
            var editTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(120)};
            editTimer.Tick+=(_,_)=>{var dialog=System.Windows.Application.Current.Windows.OfType<CurveEditorWindow>().SingleOrDefault();if(dialog is null)return;editTimer.Stop();var rows=(List<(TextBox Temperature,TextBox Demand)>)typeof(CurveEditorWindow).GetField("autoRows",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(dialog)!;rows[5].Demand.Text="35";dialog.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
            editTimer.Start();await Click("EditCurvesButton");
            Check("Applying curves updates settings without changing the active mode",Field<ThermalSettings>("curves").Auto.Points[5].Demand==35 && Field<ThermalController>("controller").Mode==ThermalMode.Turbo);
            await Click("FirmwareButton");
            Check("BIOS mode restores profile and boosts",Field<DemoHardware>("hardware").Profile==160 && Field<DemoHardware>("hardware").Boosts[50]==0 && !Field<ThermalController>("controller").Active);
            Field<DemoHardware>("hardware").Profile=171;await Task.Delay(650);
            Check("External Game Shift does not replace the selected BIOS mode",Field<TextBlock>("ModeDescription").Text.Contains("G/F9") && ((SolidColorBrush)Field<Button>("FirmwareButton").Background).Color==((SolidColorBrush)window.FindResource("Mint")).Color);
            Field<DemoHardware>("hardware").Profile=160;await Task.Delay(650);
            var toggle=Field<CheckBox>("GpuToggle");toggle.IsChecked=false;toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await Task.Delay(2300);
            Check("Pausing RTX readings updates the interface",Field<TextBlock>("GpuValue").Text=="—" && Field<TextBlock>("GpuCaption").Text.Contains("paused"));
            Check("BIOS mode is initially highlighted",((SolidColorBrush)Field<Button>("FirmwareButton").Background).Color==((SolidColorBrush)window.FindResource("Mint")).Color);
            Check("Fast response defaults are available",(string)Field<ComboBox>("RiseSetting").SelectedValue=="0" && (string)Field<ComboBox>("FallSetting").SelectedValue=="2000" && (string)Field<ComboBox>("PollSetting").SelectedValue=="500");
            Field<ComboBox>("RiseSetting").SelectedValue="500";Field<ComboBox>("FallSetting").SelectedValue="5000";Field<ComboBox>("PollSetting").SelectedValue="250";
            await Task.Delay(200);
            Check("Response controls apply new timing values",Field<ResponseSettings>("response")==new ResponseSettings(500,5000,250));
            var picker=new ColorPickerWindow(window,((SolidColorBrush)window.FindResource("Mint")).Color);picker.HexInput.Text="#0C22FF";
            Check("English color picker synchronizes HEX and RGB",picker.SelectedColor==Color.FromRgb(12,34,255) && picker.ApplyButton.IsEnabled);
            picker.HexInput.Text="#GG0000";Check("English color picker rejects invalid HEX",!picker.ApplyButton.IsEnabled);picker.Close();
            var tabs=Field<TabControl>("MainTabs");Check("Thermal Keyboard Calibration and Diagnostics tabs are exposed without Displays",tabs.Items.Count==4 && tabs.Items.Cast<TabItem>().All(t=>!((string)t.Header).Contains("Display")));
            Check("CPU and GPU peaks and separate temperature series are visible",Field<TextBlock>("PrincipalPeak").Text.Contains("Peak") && Field<TextBlock>("GpuPeak").Text.Contains("°C") && !Field<System.Windows.Shapes.Path>("GpuHistoryLine").Data.IsEmpty() && !Field<System.Windows.Shapes.Path>("CpuHistoryLine").Data.IsEmpty());
            var diagnostics=Field<DiagnosticsPanel>("DiagnosticsView");diagnostics.Render(new DemoHardware().Read(true),null,null,Array.Empty<ConflictService>(),null,false);Check("Diagnostics distinguishes effective power limits and optional sensors",diagnostics.PowerText.Text.Contains("Effective limit") && diagnostics.SensorsText.Text.Contains("Hot spot") && diagnostics.ReasonsText.Text.Contains("Software power cap"));
            diagnostics.Render(new DemoHardware().Read(false),null,null,Array.Empty<ConflictService>(),null,false);Check("Paused GPU diagnostics are unavailable rather than zero",diagnostics.ReasonsText.Text=="Unavailable");
            var calibration=Field<CalibrationPanel>("CalibrationView");
            var device=new DemoHardware().Discover();var sample=new DemoHardware().Read(true);
            calibration.Render(device,null,sample,true,true);
            Check("Calibration shows discovered hardware and permits a cool AC session",calibration.StartButton.IsEnabled && calibration.DeviceName.Text.Contains("Dell G15"));
            calibration.Render(device,new("Completed","Saved calibration",100,false,device),sample with{Principal=new(91,DateTimeOffset.Now)},true,true);
            Check("A saved report cannot hide a hot calibration preflight",!calibration.StartButton.IsEnabled && calibration.CalibrationStatus.Text.Contains("cool"));
            calibration.Render(device,null,sample,true,false);
            Check("Calibration is disabled on battery",!calibration.StartButton.IsEnabled && calibration.CalibrationStatus.Text.Contains("AC"));
            calibration.Render(device with{ProtocolVerified=false,Reason="Unsupported firmware"},null,sample,true,true);
            Check("Unsupported protocols remain read only",!calibration.StartButton.IsEnabled && calibration.CalibrationStatus.Text.Contains("Unsupported"));
            calibration.Render(device,new("Boost","Measuring",30,true,device),sample,true,true);
            Check("Calibration exposes cancellation while measuring",calibration.CancelButton.IsEnabled && !calibration.StartButton.IsEnabled && !calibration.DetectButton.IsEnabled);
            Check("No display controller or reset action is instantiated",window.FindName("ScreenPanel")==null && Field<Forms.NotifyIcon>("tray").ContextMenuStrip!.Items.Cast<Forms.ToolStripItem>().All(i=>!(i.Text??"").Contains("dimming")));
            Check("Thermal settings use the concise label",(string)Field<Button>("EditCurvesButton").Content=="Settings");
            Check("System is the default theme",Field<AppPreferences>("preferences").Theme==AppTheme.System);
            var savedTheme=Field<AppPreferences>("preferences").Theme;
            for(int i=0;i<3;i++){
                await Click("ThemeButton");
                var theme=Field<AppPreferences>("preferences").Theme;
                Check($"Theme click {i+1} cycles immediately",theme==(AppTheme)(((int)savedTheme+i+1)%3) && Field<Button>("ThemeButton").ToolTip.ToString()!.Contains(theme.ToString()));
                Check($"Theme click {i+1} updates readable labels",((SolidColorBrush)Field<TextBlock>("PrincipalValue").Foreground).Color==((SolidColorBrush)window.FindResource("TextBrush")).Color);
            }
            Check("System theme follows either Windows app preference",ThemePalette.IsLight(AppTheme.System,true) && !ThemePalette.IsLight(AppTheme.System,false) && ThemePalette.IsLight(AppTheme.Light,false) && !ThemePalette.IsLight(AppTheme.Dark,true));
            window.Width=window.MinWidth;window.Height=window.MinHeight;window.UpdateLayout();
            foreach(string modeButton in new[]{"CurveButton","TurboButton","BoostButton","FirmwareButton"}){
                await Click(modeButton);window.UpdateLayout();var content=Field<Grid>("AirflowContent");var last=Field<ComboBox>("PollSetting");
                Check($"{modeButton} fits without scrollbars at minimum size",last.TransformToAncestor(content).Transform(new Point(0,last.ActualHeight)).Y<=content.ActualHeight+1 && !Descendants(content).OfType<ScrollViewer>().Any());
            }
            window.Width=originalWidth;window.Height=originalHeight;
            await Click("CurveButton");Check("Explicit fan selection updates the saved preference",Field<AppPreferences>("preferences").LastMode==ThermalMode.Auto);
            var select=typeof(MainWindow).GetMethod("SelectMode",BindingFlags.NonPublic|BindingFlags.Instance)!;
            typeof(MainWindow).GetMethod("OnPowerMode",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,new object[]{window,new Microsoft.Win32.PowerModeChangedEventArgs(Microsoft.Win32.PowerModes.Suspend)});await Task.Delay(150);typeof(MainWindow).GetMethod("RefreshMode",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,null);
            Check("Temporary BIOS fallback preserves the selected mode",Field<AppPreferences>("preferences").LastMode==ThermalMode.Auto && Field<ThermalController>("controller").Mode==ThermalMode.Auto && !Field<ThermalController>("controller").Active);
            await Click("FirmwareButton");Check("Explicit BIOS selection is remembered",Field<AppPreferences>("preferences").LastMode==ThermalMode.Firmware);
            tabs.SelectedIndex=1;await Task.Delay(300);
            var lighting=Field<KeyboardPanel>("LightingPanel");
            Check("Keyboard tab identifies AW-ELC",lighting.KeyboardName.Text.Contains("AW-ELC") && lighting.ApplyKeyboardButton.IsEnabled);
            Check("Keyboard exposes Apply On and Off without redundant action buttons",(string)lighting.ApplyKeyboardButton.Content=="Apply" && lighting.FindName("ApplyKeyboardBrightnessButton")==null && lighting.FindName("DetectKeyboardButton")==null);
            lighting.ColorHex.Text="#FF8800";lighting.KeyboardZone.SelectedIndex=2;lighting.ApplyKeyboardButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);
            Check("Color and brightness are sent only after Apply",lighting.KeyboardStatus.Text.Contains("Simulation: Color"));
            lighting.KeyboardOffButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);
            Check("Lighting can be turned off in demo mode",lighting.KeyboardBrightness.Value==100 && lighting.KeyboardStatus.Text.Contains("disabled"));
            lighting.KeyboardOnButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);
            Check("Lighting can be turned on in demo mode",lighting.KeyboardBrightness.Value==100 && lighting.KeyboardStatus.Text.Contains("100%"));
            lighting.KeyboardZone.SelectedIndex=2;lighting.ColorHex.Text="#FF8800";
            var zones=new[]{lighting.Zone0,lighting.Zone1,lighting.Zone2,lighting.Zone3};
            Check("Zone selection highlights only its target",zones.Count(z=>z.BorderThickness.Left==2)==1 && lighting.Zone1.BorderThickness.Left==2 && ((SolidColorBrush)lighting.Zone0.Background).Color!=((SolidColorBrush)lighting.Zone1.Background).Color);
            lighting.KeyboardZone.SelectedIndex=0;
            Check("Selecting all highlights all four zones",zones.All(z=>z.BorderThickness.Left==2));
            lighting.Zone2.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,System.Windows.Input.MouseButton.Left){RoutedEvent=System.Windows.UIElement.MouseLeftButtonDownEvent});
            Check("Clicking the preview selects one zone",lighting.KeyboardZone.SelectedIndex==3 && zones.Count(z=>z.BorderThickness.Left==2)==1);
            lighting.KeyboardZone.SelectedIndex=0;
            lighting.ApplyKeyboardButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);
            lighting.KeyboardZone.SelectedIndex=1;lighting.ColorHex.Text="#0000FF";lighting.ApplyKeyboardButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);
            var colorState=(Dictionary<int,(byte R,byte G,byte B)>)typeof(KeyboardPanel).GetField("appliedColors",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(lighting)!;
            Check("Editing one zone preserves the other applied colors",colorState.Count==4 && colorState[0]==((byte)0,(byte)0,(byte)255) && colorState[1]==((byte)255,(byte)136,(byte)0));
            lighting.KeyboardBrightness.Value=35;lighting.ApplyKeyboardButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);
            Check("Apply confirms brightness and color together",lighting.KeyboardStatus.Text.Contains("35%") && colorState[1]==((byte)255,(byte)136,(byte)0));
            lighting.ColorHex.Text="#0000FF";lighting.KeyboardZone.SelectedIndex=1;
            Check("Dark blue zones use white text",((SolidColorBrush)((TextBlock)lighting.Zone0.Child).Foreground).Color==Colors.White);
            lighting.ColorHex.Text="#FFFFFF";
            Check("White zones use readable black text",((SolidColorBrush)((TextBlock)lighting.Zone0.Child).Foreground).Color==Colors.Black);
            window.Width=window.MinWidth;window.Height=window.MinHeight;window.UpdateLayout();
            Check("RGB and timeout controls fit the minimum window size",lighting.KeyboardTimeout.TransformToAncestor(lighting).Transform(new Point(0,lighting.KeyboardTimeout.ActualHeight)).Y<lighting.ActualHeight-10 && lighting.TimeoutNote.TransformToAncestor(lighting).Transform(new Point(0,lighting.TimeoutNote.ActualHeight)).Y<lighting.ActualHeight-10);
            window.Width=originalWidth;window.Height=originalHeight;window.UpdateLayout();
            lighting.RgbRed.Text="12";lighting.RgbGreen.Text="34";lighting.RgbBlue.Text="255";
            Check("RGB channels synchronize HEX and preview",lighting.ColorHex.Text=="#0C22FF" && ((SolidColorBrush)lighting.Zone0.Background).Color==Color.FromRgb(12,34,255));
            lighting.RgbRed.Text="256";
            Check("Out-of-range RGB channels show validation",lighting.RgbValidation.Text.Contains("0 to 255") && lighting.ColorHex.Text=="#0C22FF");
            lighting.ColorHex.Text="#FF0000";
            Check("HEX synchronizes all three RGB channels",lighting.RgbRed.Text=="255" && lighting.RgbGreen.Text=="0" && lighting.RgbBlue.Text=="0");
            Check("All nine idle timeout choices are available",lighting.KeyboardTimeout.Items.Cast<ComboBoxItem>().Select(i=>(string)i.Tag).SequenceEqual(new[]{"0","30","60","120","300","600","1800","3600","7200"}));
            lighting.KeyboardTimeout.SelectedValue="30";
            Check("Editing timeout does not change it before Apply",(int)typeof(KeyboardPanel).GetField("appliedTimeoutSeconds",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(lighting)! == 0);
            lighting.ApplyKeyboardButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);
            typeof(KeyboardPanel).GetField("armedAt",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(lighting,Environment.TickCount64-31000);
            await lighting.TickIdle(31000);
            Check("Idle timeout preserves the applied color and brightness",lighting.KeyboardStatus.Text.Contains("inactivity") && lighting.KeyboardBrightness.Value==35 && colorState[0]==((byte)255,(byte)0,(byte)0));
            await lighting.TickIdle(0);
            Check("Activity restores the previous lighting",lighting.KeyboardStatus.Text.Contains("restored") && lighting.KeyboardBrightness.Value==35);
            lighting.KeyboardOffButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);await lighting.TickIdle(0);
            Check("Activity does not override manual off",lighting.KeyboardBrightness.Value==35 && lighting.KeyboardStatus.Text.Contains("disabled"));
            lighting.KeyboardOnButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);
            Check("On preserves the applied brightness and timeout",lighting.KeyboardBrightness.Value==35 && (int)typeof(KeyboardPanel).GetField("appliedTimeoutSeconds",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(lighting)! == 30);
            lighting.KeyboardTimeout.SelectedValue="0";lighting.ApplyKeyboardButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(100);
            typeof(KeyboardPanel).GetField("armedAt",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(lighting,Environment.TickCount64-9000000);
            await lighting.TickIdle(9000000);
            Check("Never does not turn lighting off in Aeris",lighting.KeyboardStatus.Text.Contains("35%"));
            tabs.SelectedIndex=0;
            Check("Tab navigation preserves the thermal controller",Field<ThermalController>("controller").Mode==ThermalMode.Firmware && Field<DemoHardware>("hardware").Profile==160);
        }catch(Exception e){failures++;results.Add(new{name="Interface execution",passed=false,error=e.ToString()});}
        Storage.Write(System.IO.Path.GetFullPath(output),new{passed=results.Count-failures,failed=failures,tests=results,hardware="simulated",at=DateTimeOffset.Now});
        return failures==0?0:1;
    }
}
