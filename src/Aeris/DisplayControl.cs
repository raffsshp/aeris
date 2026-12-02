using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using Forms=System.Windows.Forms;

namespace Aeris;
public record DisplayEntry(string Name,string Model,string Instance,string DeviceName,int Width,int Height,int Hertz,bool Internal,int? Brightness,string Status) {
    public bool SoftwareDimming=>!Internal && DisplayControl.NeedsSoftwareDimming(Model,Name);
    public string Title=>$"{Name} · {Width} × {Height}";
    public override string ToString()=>Title;
}
public static class DisplayControl {
    public static bool NeedsSoftwareDimming(string model,string name)=>string.Equals(model,"SAM7489",StringComparison.OrdinalIgnoreCase) || name.Contains("Odyssey G5",StringComparison.OrdinalIgnoreCase);
    public static void EnsureDdcAllowed(DisplayEntry display){if(display.SoftwareDimming)throw new NotSupportedException("DDC/CI is disabled for Odyssey G5 to prevent monitor restarts. Use software dimming or the monitor buttons.");}
    private static DisplayEntry ResolveDdc(string device){var target=Discover().SingleOrDefault(d=>d.DeviceName==device)??throw new InvalidOperationException("Monitor disconnected.");EnsureDdcAllowed(target);return target;}

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct DisplayDevice {
        public int Size;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string DeviceName;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string DeviceString;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string DeviceId;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Key;
    }
    [StructLayout(LayoutKind.Explicit,CharSet=CharSet.Unicode,Size=220)]private struct Mode {
        [FieldOffset(68)]public ushort Size;[FieldOffset(172)]public int Width;[FieldOffset(176)]public int Height;[FieldOffset(184)]public int Hertz;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct PhysicalMonitor {public IntPtr Handle;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Description;}
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern bool EnumDisplayDevices(string device,uint index,ref DisplayDevice output,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern bool EnumDisplaySettings(string device,int number,ref Mode mode);
    [DllImport("user32.dll")]private static extern IntPtr MonitorFromPoint(System.Drawing.Point point,uint flags);
    [DllImport("dxva2.dll",SetLastError=true)]private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr handle,out uint count);
    [DllImport("dxva2.dll",SetLastError=true)]private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr handle,uint count,[Out]PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")]private static extern bool DestroyPhysicalMonitors(uint count,PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")]private static extern bool GetMonitorBrightness(IntPtr handle,out uint min,out uint current,out uint max);
    [DllImport("dxva2.dll")]private static extern bool SetMonitorBrightness(IntPtr handle,uint value);
    private static string Decode(object? value)=>value is Array array?new string(array.Cast<object>().Select(Convert.ToUInt16).Where(v=>v>0).Select(v=>(char)v).ToArray()):"";
    private static object? Value(object row,string name) {
        dynamic? properties=null,property=null;
        try{properties=((dynamic)row).Properties_;property=properties.Item(name);return property.Value;}
        catch(COMException){return null;}
        finally{if(property is not null)Marshal.FinalReleaseComObject(property);if(properties is not null)Marshal.FinalReleaseComObject(properties);}
    }
    private static dynamic Connect() {
        dynamic locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
        try{return locator.ConnectServer(".",@"root\wmi");}finally{Marshal.FinalReleaseComObject(locator);}
    }
    public static DisplayEntry[] Discover() {
        var identities=new List<(string Instance,string Model,string Name)>();var levels=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        dynamic service=Connect();
        try {
            dynamic ids=service.ExecQuery("SELECT * FROM WmiMonitorID WHERE Active=TRUE");
            try{foreach(object row in (IEnumerable)ids){try{string instance=(string?)Value(row,"InstanceName")??"";if(!instance.Contains('\\'))continue;string model=instance.Split('\\')[1];string name=Decode(Value(row,"UserFriendlyName"));identities.Add((instance,model,string.IsNullOrWhiteSpace(name)?$"Built-in panel · {model}":name));}finally{Marshal.FinalReleaseComObject(row);}}}finally{Marshal.FinalReleaseComObject(ids);}
            dynamic brightness=service.ExecQuery("SELECT * FROM WmiMonitorBrightness WHERE Active=TRUE");
            try{foreach(object row in (IEnumerable)brightness){try{string? instance=(string?)Value(row,"InstanceName");if(instance is not null)levels[instance]=Convert.ToInt32(Value(row,"CurrentBrightness"));}finally{Marshal.FinalReleaseComObject(row);}}}finally{Marshal.FinalReleaseComObject(brightness);}
        }finally{Marshal.FinalReleaseComObject(service);}
        var result=new List<DisplayEntry>();
        foreach(var screen in Forms.Screen.AllScreens) {
            var device=new DisplayDevice{Size=Marshal.SizeOf<DisplayDevice>()};EnumDisplayDevices(screen.DeviceName,0,ref device,1);
            var matches=identities.Where(i=>(device.DeviceId??"").Contains(i.Model,StringComparison.OrdinalIgnoreCase)).ToArray();
            var identity=matches.Length==1?matches[0]:(Instance:"",Model:"",Name:screen.DeviceName);
            bool internalPanel=levels.ContainsKey(identity.Instance);int? value=null;string status;
            if(internalPanel){value=levels[identity.Instance];status="Windows brightness control · WMI";}
            else if(NeedsSoftwareDimming(identity.Model,identity.Name)){value=100;status="Software dimming · hardware DDC/CI disabled to prevent monitor restarts.";}
            else status="External monitor · check brightness to verify DDC/CI support.";
            var mode=new Mode{Size=220};bool current=EnumDisplaySettings(screen.DeviceName,-1,ref mode);
            result.Add(new(identity.Name,identity.Model,identity.Instance,screen.DeviceName,current?mode.Width:screen.Bounds.Width,current?mode.Height:screen.Bounds.Height,current?mode.Hertz:0,internalPanel,value,status));
        }
        return result.ToArray();
    }
    private static int Ddc(Forms.Screen screen,int? percent) {
        var point=new System.Drawing.Point(screen.Bounds.Left+screen.Bounds.Width/2,screen.Bounds.Top+screen.Bounds.Height/2);
        IntPtr monitor=MonitorFromPoint(point,0);
        if(!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor,out uint count) || count!=1)throw new NotSupportedException("The DDC/CI monitor could not be identified uniquely.");
        var physical=new PhysicalMonitor[count];if(!GetPhysicalMonitorsFromHMONITOR(monitor,count,physical))throw new NotSupportedException("DDC/CI access is unavailable.");
        try {
            if(!GetMonitorBrightness(physical[0].Handle,out uint min,out uint current,out uint max) || max<=min)throw new NotSupportedException("The monitor does not expose DDC/CI brightness control.");
            if(percent.HasValue) {uint value=min+(uint)Math.Round((max-min)*percent.Value/100.0);if(!SetMonitorBrightness(physical[0].Handle,value))throw new InvalidOperationException("The monitor rejected the brightness setting.");return percent.Value;}
            return (int)Math.Round(100.0*(current-min)/(max-min));
        }finally{DestroyPhysicalMonitors(count,physical);}
    }
    public static int ExternalDirect(string device,int? percent) {
        if(percent.HasValue && percent.Value is <0 or >100)throw new ArgumentOutOfRangeException(nameof(percent));
        ResolveDdc(device);
        var screen=Forms.Screen.AllScreens.SingleOrDefault(s=>s.DeviceName==device)??throw new InvalidOperationException("Monitor disconnected.");
        return Ddc(screen,percent);
    }
    public static int ExternalBounded(string device,int? percent) {
        ResolveDdc(device);
        string path=Path.Combine(Storage.DirectoryPath,"display-probe-"+Guid.NewGuid().ToString("N")+".json");
        var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add("--display-ddc");start.ArgumentList.Add(device);start.ArgumentList.Add(percent?.ToString()??"read");start.ArgumentList.Add(path);
        using var child=Process.Start(start)!;
        if(!child.WaitForExit(3500)){child.Kill(true);throw new TimeoutException("DDC/CI did not respond within 3.5 seconds. Check this option in the monitor menu.");}
        var report=JsonSerializer.Deserialize<DisplayProbe>(File.ReadAllText(path))!;
        if(report.Error is not null)throw new InvalidOperationException(report.Error);
        return report.Value??throw new InvalidOperationException("No brightness value was returned.");
    }
    public record DisplayProbe(int? Value,string? Error);
    public static void SetBrightness(DisplayEntry display,int percent) {
        if(percent is <0 or >100)throw new ArgumentOutOfRangeException(nameof(percent));
        EnsureDdcAllowed(display);
        if(display.Internal) {
            using var search=new ManagementObjectSearcher(@"root\wmi","SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE");
            using var rows=search.Get();bool found=false;
            foreach(ManagementObject row in rows)using(row) {
                if(!string.Equals((string)row["InstanceName"],display.Instance,StringComparison.OrdinalIgnoreCase))continue;
                using var input=row.GetMethodParameters("WmiSetBrightness");
                input["Timeout"]=(uint)0;input["Brightness"]=(byte)percent;
                using var output=row.InvokeMethod("WmiSetBrightness",input,null);
                if(output?["ReturnValue"] is object result && Convert.ToUInt32(result)!=0)throw new InvalidOperationException("Windows rejected the brightness adjustment.");
                found=true;
            }
            if(!found)throw new InvalidOperationException("The panel was disconnected or its identity changed.");
        } else {
            ExternalBounded(display.DeviceName,percent);
        }
    }
}
