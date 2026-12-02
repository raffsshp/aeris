using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Aeris;
public partial class DisplayPanel : UserControl {
    public bool Demo {get;set;}
    private bool loaded,busy,rendering,writing,stopped;
    private (DisplayEntry Display,int Value)? pending;
    private DisplayEntry? current;
    private readonly SoftwareDimmer dimmer=new();
    private readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromMilliseconds(90)};
    public DisplayPanel(){InitializeComponent();debounce.Tick+=async(_,_)=>{debounce.Stop();await Drain();};Loaded+=async(_,_)=>{if(!loaded){loaded=true;await Refresh();}};}
    public void StopTimers(){stopped=true;debounce.Stop();pending=null;dimmer.Dispose();}
    private async Task Refresh() {
        if(busy || writing)return;busy=true;RefreshDisplaysButton.IsEnabled=false;DisplayList.IsEnabled=false;BrightnessSlider.IsEnabled=false;pending=null;debounce.Stop();DisplayStatus.Text="Checking which displays support brightness control…";
        try {
            var all=Demo?new[]{new DisplayEntry("Built-in panel · AUO5C9C","AUO5C9C","demo-panel","demo1",1920,1080,165,true,100,"Windows brightness control"),new DisplayEntry("Odyssey G5","SAM7489","demo-g5","demo2",2560,1440,165,false,70,"DDC/CI brightness control available."),new DisplayEntry("KG273","ACR0AB2","demo-acer","demo3",1920,1080,165,false,60,"DDC/CI brightness control available."),new DisplayEntry("No brightness control","unknown","demo-no","demo4",1920,1080,60,false,null,"Unsupported")}:await Task.Run(DisplayControl.Discover);
            var checkedEntries=Demo?all:await Task.WhenAll(all.Select(d=>Task.Run(()=>{if(d.Brightness.HasValue)return d;try{return d with{Brightness=DisplayControl.ExternalBounded(d.DeviceName,null),Status="DDC/CI brightness control available."};}catch(Exception e){Storage.Log($"Brightness {d.Name}: {e.Message}");return d;}})));
            var entries=checkedEntries.Where(d=>d.Brightness.HasValue).Select(d=>d.SoftwareDimming?d with{Brightness=Demo?100:dimmer.Level(d.DeviceName),Status="Software dimming · DDC/CI disabled to prevent monitor restarts."}:d).OrderByDescending(d=>d.Internal).ToArray();
            DisplayList.ItemsSource=entries;DisplayList.SelectedIndex=entries.Length>0?0:-1;
            DisplayInventory.Text=$"{entries.Length} display(s) with brightness control"+(all.Length>entries.Length?$" · {all.Length-entries.Length} without available control":"");
            if(entries.Length==0){current=null;DisplayName.Text="No compatible displays";DisplaySpecs.Text=DisplayId.Text="";DisplayStatus.Text="Enable DDC/CI in the external monitor menu, then identify displays again.";}
        }catch(Exception e){DisplayStatus.Text=e.Message;Storage.Log(e.ToString());}
        finally{busy=false;RefreshDisplaysButton.IsEnabled=DisplayList.IsEnabled=true;}
    }
    private void DisplaySelected(object sender,SelectionChangedEventArgs e){current=DisplayList.SelectedItem as DisplayEntry;if(current is not null)RenderCurrent();}
    private void RenderCurrent() {
        var d=current!;DisplayName.Text=d.Name;DisplaySpecs.Text=$"{d.Width} × {d.Height}  /  {d.Hertz} Hz";
        DisplayId.Text=$"{(d.Internal?"Laptop display":"External monitor")} · {d.Model}";DisplayStatus.Text=d.Status;
        BrightnessSlider.IsEnabled=ApplyDisplayButton.IsEnabled=d.Brightness.HasValue;ReadDdcButton.IsEnabled=!d.Internal && !d.SoftwareDimming;
        BrightnessTitle.Text=d.SoftwareDimming?"Software dimming":"Brightness";
        DisplayNotice.Text=d.SoftwareDimming?"Dims the G5 image without sending commands to the monitor. The backlight remains at the level set using the monitor buttons.":"Applied live when dragging or scrolling over the slider. Only displays with available brightness control are listed.";
        rendering=true;try{BrightnessSlider.Minimum=d.SoftwareDimming?10:0;if(d.Brightness.HasValue)BrightnessSlider.Value=d.Brightness.Value;BrightnessLabel.Text=$"{d.Brightness}%";}finally{rendering=false;}
    }
    private void BrightnessChanged(object sender,RoutedPropertyChangedEventArgs<double> e){
        if(BrightnessLabel is null)return;BrightnessLabel.Text=$"{e.NewValue:0}%";
        if(!rendering && current?.Brightness.HasValue==true && !busy && !stopped){pending=(current,(int)Math.Round(e.NewValue));debounce.Stop();debounce.Start();}
    }
    private void BrightnessWheel(object sender,MouseWheelEventArgs e){if(BrightnessSlider.IsEnabled){BrightnessSlider.Value=Math.Clamp(BrightnessSlider.Value+(e.Delta>0?1:-1),0,100);e.Handled=true;}}
    private async Task Drain(){
        if(writing || stopped)return;writing=true;
        try{while(pending is {} next && !stopped){
            pending=null;
            try{if(Demo)await Task.Delay(45);else if(next.Display.SoftwareDimming)dimmer.Apply(next.Display,next.Value);else await Task.Run(()=>DisplayControl.SetBrightness(next.Display,next.Value));
                var entries=(DisplayEntry[])DisplayList.ItemsSource;int index=Array.FindIndex(entries,d=>d.DeviceName==next.Display.DeviceName);
                var updated=next.Display with{Brightness=next.Value,Status=next.Display.SoftwareDimming?$"Software dimming: {next.Value}% · no monitor commands.":$"Brightness applied: {next.Value}%."};if(index>=0)entries[index]=updated;
                if(current?.DeviceName==next.Display.DeviceName){current=updated;DisplayStatus.Text=updated.Status;}
                // Never render an older completion over the thumb or a newer pending value.
            }catch(Exception error){if(current?.DeviceName==next.Display.DeviceName)DisplayStatus.Text="Unable to apply: "+error.Message;Storage.Log("Brightness: "+error.Message);}
        }}finally{writing=false;}
    }
    private async void RefreshDisplays(object sender,RoutedEventArgs e)=>await Refresh();
    private async void ReadDdc(object sender,RoutedEventArgs e){if(!writing)await Refresh();}
    private async void ApplyDisplay(object sender,RoutedEventArgs e){if(current?.Brightness.HasValue!=true || busy)return;pending=(current,(int)BrightnessSlider.Value);debounce.Stop();await Drain();}
    public void ResetSoftwareDimming(){
        dimmer.Reset();if(pending?.Display.SoftwareDimming==true){pending=null;debounce.Stop();}
        if(DisplayList.ItemsSource is DisplayEntry[] entries)for(int i=0;i<entries.Length;i++)if(entries[i].SoftwareDimming)entries[i]=entries[i] with{Brightness=100};
        if(current?.SoftwareDimming==true){current=current with{Brightness=100,Status="Software dimming reset · 100%."};RenderCurrent();}
    }
    private void OpenDisplaySettings(object sender,RoutedEventArgs e){if(!Demo)Process.Start(new ProcessStartInfo("ms-settings:display"){UseShellExecute=true});}
}
