using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace Aeris;
// Only device headers and timestamps are inspected; key codes and text are never read.
public sealed class KeyboardActivityClock {
    private long lastActivity;
    public KeyboardActivityClock(long now){lastActivity=now;}
    public static bool Relevant(uint kind,string path)=>kind==1 || ((kind==0 || kind==2) && (path.Contains("#DELL",StringComparison.OrdinalIgnoreCase) || path.Contains("#DLL",StringComparison.OrdinalIgnoreCase) || path.Contains("ACPI#",StringComparison.OrdinalIgnoreCase) || path.Contains("PNP0F",StringComparison.OrdinalIgnoreCase)));
    public void Observe(uint kind,string path,long now){if(Relevant(kind,path))lastActivity=now;}
    public uint IdleAt(long now)=>(uint)Math.Min(uint.MaxValue,Math.Max(0,now-lastActivity));
}
public sealed class KeyboardActivity : IDisposable {
    [StructLayout(LayoutKind.Sequential)]private struct Device {public ushort Page,Usage;public uint Flags;public IntPtr Target;}
    [StructLayout(LayoutKind.Sequential)]private struct Header {public uint Kind,Size;public IntPtr Device,WParam;}
    [DllImport("user32.dll",SetLastError=true)]private static extern bool RegisterRawInputDevices(Device[] devices,uint count,uint size);
    [DllImport("user32.dll",SetLastError=true)]private static extern uint GetRawInputData(IntPtr input,uint command,out Header header,ref uint size,uint headerSize);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern uint GetRawInputDeviceInfo(IntPtr device,uint command,StringBuilder? data,ref uint size);
    [DllImport("user32.dll",EntryPoint="GetRawInputData",SetLastError=true)]private static extern uint ReadInput(IntPtr input,uint command,IntPtr data,ref uint size,uint headerSize);
    [DllImport("user32.dll",EntryPoint="GetRawInputDeviceInfoW",SetLastError=true)]private static extern uint ReadDeviceInfo(IntPtr device,uint command,IntPtr data,ref uint size);
    [DllImport("hid.dll")]private static extern int HidP_GetUsageValue(int reportType,ushort page,ushort collection,ushort usage,out uint value,IntPtr parsed,byte[] report,uint length);
    private readonly Dictionary<IntPtr,IntPtr> descriptors=new();
    private readonly HwndSource source;
    private readonly Dictionary<IntPtr,string> paths=new();
    private readonly List<Device> registrations=new();
    private readonly KeyboardActivityClock clock=new(Environment.TickCount64);
    private bool disposed;
    public uint IdleMilliseconds=>clock.IdleAt(Environment.TickCount64);
    public KeyboardActivity(){
        source=new HwndSource(new HwndSourceParameters("Aeris keyboard activity"){ParentWindow=new IntPtr(-3),WindowStyle=0,Width=0,Height=0});source.AddHook(Message);
        try{
            Register(1,6,true);Register(1,2,true);Register(13,5,false);
        }catch{Dispose();throw;}
    }
    private void Register(ushort page,ushort usage,bool required){
        var d=new Device{Page=page,Usage=usage,Flags=0x2100,Target=source.Handle};
        if(RegisterRawInputDevices(new[]{d},1,(uint)Marshal.SizeOf<Device>()))registrations.Add(d);
        else if(required)throw new Win32Exception(Marshal.GetLastWin32Error(),"Could not monitor keyboard and touchpad activity.");
    }
    private IntPtr Message(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled){
        if(disposed)return IntPtr.Zero;
        if(message==0xfe){paths.Remove(lParam);if(descriptors.Remove(lParam,out var old))Marshal.FreeHGlobal(old);return IntPtr.Zero;}
        if(message!=0xff)return IntPtr.Zero;
        uint size=(uint)Marshal.SizeOf<Header>();
        if(GetRawInputData(lParam,0x10000005,out var header,ref size,size)==uint.MaxValue || header.Device==IntPtr.Zero)return IntPtr.Zero;
        if(header.Kind==1){clock.Observe(1,"",Environment.TickCount64);return IntPtr.Zero;}
        if(!paths.TryGetValue(header.Device,out string? path)){
            uint length=0;GetRawInputDeviceInfo(header.Device,0x20000007,null,ref length);
            if(length==0 || length>4096)return IntPtr.Zero;
            var text=new StringBuilder((int)length+1);if(GetRawInputDeviceInfo(header.Device,0x20000007,text,ref length)==uint.MaxValue)return IntPtr.Zero;
            path=text.ToString();paths[header.Device]=path;
        }
        if(KeyboardActivityClock.Relevant(header.Kind,path) && ActivePointer(lParam,header))clock.Observe(header.Kind,path,Environment.TickCount64);return IntPtr.Zero;
    }
    private bool ActivePointer(IntPtr input,Header header){
        uint length=0,headerSize=(uint)Marshal.SizeOf<Header>();ReadInput(input,0x10000003,IntPtr.Zero,ref length,headerSize);
        if(length<headerSize+8 || length>65536)return false;
        IntPtr data=Marshal.AllocHGlobal((int)length);
        try{
            if(ReadInput(input,0x10000003,data,ref length,headerSize)==uint.MaxValue)return false;
            int offset=(int)headerSize;
            if(header.Kind==0)return length>=headerSize+24 && (Marshal.ReadInt16(data,offset+4)!=0 || Marshal.ReadInt32(data,offset+12)!=0 || Marshal.ReadInt32(data,offset+16)!=0);
            if(header.Kind!=2)return false;
            int reportSize=Marshal.ReadInt32(data,offset),count=Marshal.ReadInt32(data,offset+4);
            if(reportSize<1 || count<1 || reportSize>8192 || (long)reportSize*count+offset+8>length)return false;
            if(!descriptors.TryGetValue(header.Device,out IntPtr parsed)){
                uint size=0;ReadDeviceInfo(header.Device,0x20000005,IntPtr.Zero,ref size);
                if(size==0 || size>65536)return false;parsed=Marshal.AllocHGlobal((int)size);
                if(ReadDeviceInfo(header.Device,0x20000005,parsed,ref size)==uint.MaxValue){Marshal.FreeHGlobal(parsed);return false;}descriptors[header.Device]=parsed;
            }
            for(int i=0;i<count;i++){
                var report=new byte[reportSize];Marshal.Copy(data+offset+8+i*reportSize,report,0,reportSize);
                // Digitizer Contact Count: ignore empty reports continuously emitted by precision touchpads.
                if(HidP_GetUsageValue(0,13,0,0x54,out uint contacts,parsed,report,(uint)report.Length)==0x110000 && contacts>0)return true;
            }
            return false;
        }finally{Marshal.FreeHGlobal(data);}
    }
    public void Dispose(){
        if(disposed)return;disposed=true;
        foreach(var old in registrations){var d=old;d.Flags=1;d.Target=IntPtr.Zero;RegisterRawInputDevices(new[]{d},1,(uint)Marshal.SizeOf<Device>());}
        foreach(var parsed in descriptors.Values)Marshal.FreeHGlobal(parsed);descriptors.Clear();
        source.RemoveHook(Message);source.Dispose();
    }
}
