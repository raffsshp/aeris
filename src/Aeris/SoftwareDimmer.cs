using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace Aeris;
// A temporary compositor overlay. No DDC, gamma ramp, monitor configuration or persistent display writes.
internal sealed class SoftwareDimmer : IDisposable {
    private sealed record Active(DisplayEntry Display,DimWindow Window,int Level);
    private readonly Dictionary<string,Active> active=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
    private bool disposed;
    public SoftwareDimmer(){Microsoft.Win32.SystemEvents.DisplaySettingsChanged+=DisplayChanged;}
    public static double OpacityFor(int level){if(level is <10 or >100)throw new ArgumentOutOfRangeException(nameof(level));return 1-level/100.0;}
    public int Level(string device)=>active.TryGetValue(device,out var value)?value.Level:100;
    public void Apply(DisplayEntry display,int level){
        if(disposed)throw new ObjectDisposedException(nameof(SoftwareDimmer));double opacity=OpacityFor(level);
        if(!display.SoftwareDimming)throw new InvalidOperationException("This monitor uses hardware brightness control.");
        if(level==100){Remove(display.DeviceName);return;}
        var current=DisplayControl.Discover().SingleOrDefault(d=>d.DeviceName==display.DeviceName && d.Instance==display.Instance && d.SoftwareDimming)??throw new InvalidOperationException("The display connection changed. Identify displays again.");
        var screen=Forms.Screen.AllScreens.Single(s=>s.DeviceName==current.DeviceName);
        if(!active.TryGetValue(display.DeviceName,out var value)){
            var window=new DimWindow{Opacity=opacity};value=new(current,window,level);active[display.DeviceName]=value;
            try{window.ShowOn(screen.Bounds);}catch{Remove(display.DeviceName);throw;}
        }else {value.Window.Opacity=opacity;value.Window.Place(screen.Bounds);active[display.DeviceName]=value with{Level=level};}
    }
    internal OverlayInfo[] Inspect()=>active.Select(item=>item.Value.Window.Inspect(item.Key,item.Value.Level)).ToArray();
    public void Reset(){foreach(var device in active.Keys.ToArray())Remove(device);}
    private void Remove(string device){if(active.Remove(device,out var value))value.Window.Close();}
    private void DisplayChanged(object? sender,EventArgs e){if(!disposed && !dispatcher.HasShutdownStarted)dispatcher.BeginInvoke(new Action(Reconcile));}
    private void Reconcile(){
        if(disposed || active.Count==0)return;
        try{var displays=DisplayControl.Discover();foreach(var item in active.ToArray()){
            var target=displays.SingleOrDefault(d=>d.DeviceName==item.Key && d.Instance==item.Value.Display.Instance && d.SoftwareDimming);
            var screen=Forms.Screen.AllScreens.SingleOrDefault(s=>s.DeviceName==item.Key);
            if(target is null || screen is null)Remove(item.Key);else item.Value.Window.Place(screen.Bounds);
        }}catch(Exception e){Storage.Log("Software dimming: "+e.Message);Reset();}
    }
    public void Dispose(){if(disposed)return;disposed=true;Microsoft.Win32.SystemEvents.DisplaySettingsChanged-=DisplayChanged;Reset();}
}
internal record OverlayInfo(string Device,int Left,int Top,int Width,int Height,int Level,double Opacity,bool ClickThrough,bool NoActivate);
internal sealed class DimWindow : Window {
    [StructLayout(LayoutKind.Sequential)]private struct NativeRect {public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll",SetLastError=true)]private static extern bool GetWindowRect(IntPtr window,out NativeRect rect);
    private const int ExStyle=-20;
    internal const long Passthrough=0x08000020L;
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW",SetLastError=true)]internal static extern IntPtr GetStyle(IntPtr window,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW",SetLastError=true)]private static extern IntPtr SetStyle(IntPtr window,int index,IntPtr value);
    [DllImport("user32.dll",SetLastError=true)]private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    public DimWindow(){
        WindowStartupLocation=WindowStartupLocation.Manual;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Black;
        ShowInTaskbar=false;ShowActivated=false;Focusable=false;IsHitTestVisible=false;Topmost=true;Width=1;Height=1;
        SourceInitialized+=(_,_)=>{var handle=new WindowInteropHelper(this).Handle;SetStyle(handle,ExStyle,new IntPtr(GetStyle(handle,ExStyle).ToInt64()|Passthrough|0x80));HwndSource.FromHwnd(handle)!.AddHook(Hook);};
    }
    private static IntPtr Hook(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled){
        if(message==0x84){handled=true;return new IntPtr(-1);} // HTTRANSPARENT
        if(message==0x21){handled=true;return new IntPtr(3);} // MA_NOACTIVATE
        return IntPtr.Zero;
    }
    public void ShowOn(System.Drawing.Rectangle area){var handle=new WindowInteropHelper(this).EnsureHandle();if(!SetWindowPos(handle,new IntPtr(-1),area.Left,area.Top,area.Width,area.Height,0x10))throw new Win32Exception(Marshal.GetLastWin32Error());Show();Place(area);}
    internal OverlayInfo Inspect(string device,int level){var handle=new WindowInteropHelper(this).Handle;if(!GetWindowRect(handle,out var rect))throw new Win32Exception();long style=GetStyle(handle,ExStyle).ToInt64();return new(device,rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top,level,Opacity,(style&0x20)!=0,(style&0x08000000)!=0);}
    public void Place(System.Drawing.Rectangle area){if(!SetWindowPos(new WindowInteropHelper(this).Handle,new IntPtr(-1),area.Left,area.Top,area.Width,area.Height,0x10|0x40))throw new Win32Exception(Marshal.GetLastWin32Error());}
}
