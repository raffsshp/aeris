using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Aeris;
public partial class KeyboardPanel : System.Windows.Controls.UserControl {
    public bool Demo {get;set;}
    internal bool PersistPreferences {get;set;}=true;
    internal uint? ObservedIdle=>activity?.IdleMilliseconds;
    internal bool TimedOut=>timedOut;
    internal bool NativePending=>nativePending;
    private bool loaded,busy,syncColor,timedOut,stopped,enabled=true,managed,nativePending;
    private string appliedHex="#85E3BB";
    private int desiredBrightness=100,appliedTimeoutSeconds;
    private long armedAt=Environment.TickCount64;
    private KeyboardActivity? activity;
    private readonly DispatcherTimer idleTimer=new(){Interval=TimeSpan.FromMilliseconds(500)};
    private static string SettingsPath=>Path.Combine(Storage.DirectoryPath,"keyboard-settings.json");
    internal record ZoneSetting(int Zone,byte R,byte G,byte B);
    internal record LightingSettings(int Timeout,string Hex,int Brightness=100,bool Enabled=true,ZoneSetting[]? Zones=null);
    public static bool ShouldTimeout(int seconds,uint idleMilliseconds)=>seconds>0 && idleMilliseconds>=(ulong)seconds*1000;
    private int TimeoutSeconds=>int.TryParse(KeyboardTimeout.SelectedValue as string,out int seconds)?seconds:0;
    public void StopTimers(){stopped=true;idleTimer.Stop();activity?.Dispose();activity=null;}
    private KeyboardDevice? device;
    private readonly Dictionary<int,(byte R,byte G,byte B)> appliedColors=new();
    public KeyboardPanel(){InitializeComponent();idleTimer.Tick+=async(_,_)=>{if(activity is not null)await TickIdle(activity.IdleMilliseconds);};Loaded+=async(_,_)=>await InitializeAsync();}
    public async Task InitializeAsync(){
        if(loaded)return;loaded=true;
        if(!Demo)try{if(File.Exists(SettingsPath)){
            var settings=JsonSerializer.Deserialize<LightingSettings>(File.ReadAllText(SettingsPath));
            if(settings is not null){
                ParseColor(settings.Hex);appliedHex=settings.Hex;KeyboardTimeout.SelectedValue=settings.Timeout.ToString();ColorHex.Text=settings.Hex;KeyboardBrightness.Value=Math.Clamp(settings.Brightness,0,100);
                if(settings.Zones is {Length:4} && settings.Zones.Select(z=>z.Zone).OrderBy(z=>z).SequenceEqual(new[]{0,1,2,3})){
                    foreach(var z in settings.Zones)appliedColors[z.Zone]=(z.R,z.G,z.B);desiredBrightness=(int)KeyboardBrightness.Value;enabled=settings.Enabled;appliedTimeoutSeconds=TimeoutSeconds;managed=true;
                }
            }
        }}catch(Exception e){Storage.Log("Lighting preferences: "+e.Message);}
        await Identify();
        if(stopped)return;
        if(!Demo)try{activity=new KeyboardActivity();}catch(Exception e){Storage.Log("Keyboard activity: "+e);KeyboardStatus.Text=e.Message;}
        if(managed && device is not null)await SendState(enabled?desiredBrightness:0,"Lighting configuration restored.");
        idleTimer.Start();
    }
    private void SavePreferences(){if(Demo || !PersistPreferences || !managed)return;try{Storage.Write(SettingsPath,new LightingSettings(appliedTimeoutSeconds,appliedHex,desiredBrightness,enabled,appliedColors.OrderBy(c=>c.Key).Select(c=>new ZoneSetting(c.Key,c.Value.R,c.Value.G,c.Value.B)).ToArray()));}catch(Exception e){Storage.Log(e.Message);}}
    private void TimeoutChanged(object sender,SelectionChangedEventArgs e){if(loaded && KeyboardStatus is not null)KeyboardStatus.Text="Pending changes. Click Apply to confirm color, brightness and timeout.";}
    internal async Task TickIdle(uint idle){
        if(busy || stopped || device is null || !managed)return;
        uint effective=(uint)Math.Min(idle,Math.Max(0,Environment.TickCount64-armedAt));bool off=enabled && desiredBrightness>0 && ShouldTimeout(appliedTimeoutSeconds,effective);
        if(off==timedOut && !nativePending)return;
        if(nativePending && idle>1500 && off==timedOut)return;
        busy=true;
        try{var state=new Dictionary<int,(byte R,byte G,byte B)>(appliedColors);int level=enabled && !off?desiredBrightness:0;
            if(!Demo)await Task.Run(()=>KeyboardLighting.ApplyState(device,state,level));
            if(off!=timedOut || nativePending)KeyboardStatus.Text=off?"Lighting paused after inactivity. Activity restores the applied colors and brightness.":$"Lighting restored · {desiredBrightness}%.";
            timedOut=off;nativePending=false;
        }catch(KeyboardNotReadyException){nativePending=true;timedOut=off;KeyboardStatus.Text="Settings saved. Waiting for keyboard or touchpad activity to activate the controller.";}catch(Exception e){KeyboardStatus.Text="Lighting control failed: "+e.Message;Storage.Log("Keyboard timeout: "+e.Message);}
        finally{busy=false;}
    }
    private void EnsureColors(){if(appliedColors.Count==4)return;var color=ParseColor(ColorHex.Text);for(int i=0;i<4;i++)if(!appliedColors.ContainsKey(i))appliedColors[i]=color;}
    private async Task<bool> SendState(int brightness,string message){
        if(device is null){await Identify();if(device is null)return false;}
        var state=new Dictionary<int,(byte R,byte G,byte B)>(appliedColors);
        busy=true;EnableCommands(false);
        try{if(!Demo)await Task.Run(()=>{KeyboardLighting.Trace=Storage.Log;KeyboardLighting.ApplyState(device,state,brightness);});
            nativePending=false;KeyboardStatus.Text=Demo?"Simulation: "+message:message;return true;
        }catch(KeyboardNotReadyException){nativePending=true;KeyboardStatus.Text="Settings saved. Waiting for keyboard or touchpad activity to activate the controller.";return true;}catch(Exception error){Storage.Log("Lighting: "+error);KeyboardStatus.Text=error.Message;return false;}
        finally{busy=false;EnableCommands(true);}
    }
    private void RgbChanged(object sender,TextChangedEventArgs e){
        if(syncColor || RgbRed is null || RgbGreen is null || RgbBlue is null || ColorHex is null || RgbValidation is null)return;
        if(!byte.TryParse(RgbRed.Text,out byte r) || !byte.TryParse(RgbGreen.Text,out byte g) || !byte.TryParse(RgbBlue.Text,out byte b)){RgbValidation.Text="Use whole numbers from 0 to 255 for all three channels.";return;}
        RgbValidation.Text="";syncColor=true;try{ColorHex.Text=$"#{r:X2}{g:X2}{b:X2}";}finally{syncColor=false;}PreviewSelection();
    }
    private void PickColor(object sender,RoutedEventArgs e){
        Color color=Color.FromRgb(133,227,187);try{var c=ParseColor(ColorHex.Text);color=Color.FromRgb(c.R,c.G,c.B);}catch(FormatException){}
        var picker=new ColorPickerWindow(Window.GetWindow(this),color);if(picker.ShowDialog()==true && picker.Result is Color selected)ColorHex.Text=$"#{selected.R:X2}{selected.G:X2}{selected.B:X2}";
    }
    public static (byte R,byte G,byte B) ParseColor(string text) {
        string value=text.Trim();if(value.StartsWith('#'))value=value[1..];if(value.Length!=6)throw new FormatException("Enter a six-digit color: #85E3BB.");
        return (byte.Parse(value[..2],NumberStyles.HexNumber,CultureInfo.InvariantCulture),byte.Parse(value.Substring(2,2),NumberStyles.HexNumber,CultureInfo.InvariantCulture),byte.Parse(value.Substring(4,2),NumberStyles.HexNumber,CultureInfo.InvariantCulture));
    }
    private async Task Identify() {
        if(busy)return;busy=true;EnableCommands(false);
        try {
            var result=Demo?new KeyboardDevice("demo","Alienware","AW-ELC",0x187c,0x0550,0xff00,34,34):await Task.Run(()=>KeyboardLighting.Discover().SingleOrDefault())??throw new InvalidOperationException("No AW-ELC 187C:0550 controller was found.");
            string details=Demo?"Firmware 1.1.12 · 4 zones · demo":await Task.Run(()=>KeyboardLighting.Identify(result));
            details=details.Split(" · responses",StringSplitOptions.None)[0];
            device=result;KeyboardName.Text=$"{result.Manufacturer} {result.Product}";KeyboardDetails.Text=$"USB {result.Vendor:X4}:{result.ProductId:X4} · HID {result.InputLength}/{result.OutputLength} bytes\n{details}";
            KeyboardStatus.Text="Controller identified. Choose a color and apply it to check the physical zones.";EnableCommands(true);
        }catch(Exception error){device=null;KeyboardStatus.Text=error.Message;KeyboardName.Text="Lighting control unavailable";}
        finally{busy=false;EnableCommands(true);}
    }
    private void EnableCommands(bool enabled){ApplyKeyboardButton.IsEnabled=KeyboardOffButton.IsEnabled=KeyboardOnButton.IsEnabled=enabled;}
    public static Color PreviewForeground(Color background) {
        static double Linear(byte channel){double s=channel/255.0;return s<=0.04045?s/12.92:Math.Pow((s+0.055)/1.055,2.4);}
        double luminance=0.2126*Linear(background.R)+0.7152*Linear(background.G)+0.0722*Linear(background.B);
        return 1.05/(luminance+0.05)>(luminance+0.05)/0.05?Colors.White:Colors.Black;
    }
    private void PreviewSelection() {
        if(Zone0 is null || Zone3 is null || ColorHex is null || KeyboardZone is null)return;
        try{var c=ParseColor(ColorHex.Text);int selected=KeyboardZone.SelectedIndex-1;var zones=new[]{Zone0,Zone1,Zone2,Zone3};for(int i=0;i<zones.Length;i++){
            bool target=selected<0 || selected==i;
            zones[i].Background=target?new SolidColorBrush(Color.FromRgb(c.R,c.G,c.B)):new SolidColorBrush(Color.FromRgb(35,50,56));
            zones[i].BorderBrush=target?new SolidColorBrush(Color.FromRgb(133,227,187)):Brushes.Transparent;zones[i].BorderThickness=new Thickness(target?2:0);
            if(zones[i].Child is TextBlock label)label.Foreground=target?new SolidColorBrush(PreviewForeground(Color.FromRgb(c.R,c.G,c.B))):new SolidColorBrush(Color.FromRgb(134,151,150));
        }}catch(FormatException){}
    }
    private void ColorChanged(object sender,TextChangedEventArgs e){PreviewSelection();if(syncColor || RgbRed is null || RgbGreen is null || RgbBlue is null)return;try{var c=ParseColor(ColorHex.Text);syncColor=true;try{RgbRed.Text=c.R.ToString();RgbGreen.Text=c.G.ToString();RgbBlue.Text=c.B.ToString();RgbValidation.Text="";}finally{syncColor=false;}}catch(FormatException){}}
    private void ZoneChanged(object sender,SelectionChangedEventArgs e)=>PreviewSelection();
    private void ZonePreviewClick(object sender,System.Windows.Input.MouseButtonEventArgs e){KeyboardZone.SelectedIndex=int.Parse((string)((Border)sender).Tag)+1;e.Handled=true;}
    private void PaletteClick(object sender,RoutedEventArgs e)=>ColorHex.Text=(string)((Button)sender).Tag;
    private void KeyboardBrightnessChanged(object sender,RoutedPropertyChangedEventArgs<double> e){if(KeyboardBrightnessLabel is not null)KeyboardBrightnessLabel.Text=$"BRIGHTNESS TO APPLY · {e.NewValue:0}%";}
    private async void ApplyKeyboard(object sender,RoutedEventArgs e) {
        while(busy && !stopped)await Task.Delay(25);if(stopped)return;
        try{
            if(!byte.TryParse(RgbRed.Text,out _) || !byte.TryParse(RgbGreen.Text,out _) || !byte.TryParse(RgbBlue.Text,out _))throw new FormatException("RGB: use values from 0 to 255.");
            string hex=ColorHex.Text;var color=ParseColor(hex);int timeout=TimeoutSeconds,level=(int)KeyboardBrightness.Value,zone=KeyboardZone.SelectedIndex-1;
            var old=new Dictionary<int,(byte R,byte G,byte B)>(appliedColors);EnsureColors();
            if(zone<0)for(int i=0;i<4;i++)appliedColors[i]=color;else appliedColors[zone]=color;
            if(!await SendState(level,$"Color, brightness {level}% and timeout applied.")){appliedColors.Clear();foreach(var c in old)appliedColors[c.Key]=c.Value;return;}
            appliedHex=hex;desiredBrightness=level;enabled=level>0;appliedTimeoutSeconds=timeout;managed=true;timedOut=false;armedAt=Environment.TickCount64;
            SavePreferences();idleTimer.Start();
        }catch(Exception error){KeyboardStatus.Text=error.Message;Storage.Log(error.Message);}
    }
    private async void KeyboardOff(object sender,RoutedEventArgs e)=>await SetEnabled(false);
    private async void KeyboardOn(object sender,RoutedEventArgs e)=>await SetEnabled(true);
    private async Task SetEnabled(bool on){
        while(busy && !stopped)await Task.Delay(25);if(stopped)return;
        try{if(!managed)appliedHex=ColorHex.Text;EnsureColors();int level=on?(desiredBrightness>0?desiredBrightness:100):0;
            if(!await SendState(level,on?$"Lighting enabled · {level}%.":"Lighting disabled."))return;
            enabled=on;managed=true;timedOut=false;armedAt=Environment.TickCount64;
            if(on){desiredBrightness=level;KeyboardBrightness.Value=level;}
            SavePreferences();idleTimer.Start();
        }catch(Exception error){KeyboardStatus.Text=error.Message;}
    }
}
