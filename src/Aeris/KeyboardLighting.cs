using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Aeris;
public record KeyboardDevice(string Path,string Manufacturer,string Product,int Vendor,int ProductId,int UsagePage,int InputLength,int OutputLength);
public sealed class KeyboardNotReadyException : InvalidOperationException {public KeyboardNotReadyException():base("The controller has not confirmed command execution yet."){} }
public static class KeyboardLighting {
    public static Action<string>? Trace {get;set;}
    [StructLayout(LayoutKind.Sequential)]private struct InterfaceData {public int Size;public Guid ClassGuid;public int Flags;public IntPtr Reserved;}
    [StructLayout(LayoutKind.Sequential)]private struct Attributes {public int Size;public ushort Vendor,Product,Version;}
    [DllImport("hid.dll")]private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr SetupDiGetClassDevs(ref Guid guid,IntPtr enumerator,IntPtr parent,uint flags);
    [DllImport("setupapi.dll",SetLastError=true)]private static extern bool SetupDiEnumDeviceInterfaces(IntPtr list,IntPtr info,ref Guid guid,uint index,ref InterfaceData data);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr list,ref InterfaceData data,IntPtr detail,uint size,out uint needed,IntPtr info);
    [DllImport("setupapi.dll")]private static extern bool SetupDiDestroyDeviceInfoList(IntPtr list);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("hid.dll")]private static extern bool HidD_GetAttributes(SafeFileHandle handle,ref Attributes attributes);
    [DllImport("hid.dll",CharSet=CharSet.Unicode)]private static extern bool HidD_GetProductString(SafeFileHandle handle,StringBuilder text,int length);
    [DllImport("hid.dll",CharSet=CharSet.Unicode)]private static extern bool HidD_GetManufacturerString(SafeFileHandle handle,StringBuilder text,int length);
    [DllImport("hid.dll")]private static extern bool HidD_GetPreparsedData(SafeFileHandle handle,out IntPtr data);
    [DllImport("hid.dll")]private static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")]private static extern int HidP_GetCaps(IntPtr data,IntPtr caps);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool WriteFile(SafeFileHandle handle,byte[] report,int length,out int written,IntPtr overlapped);
    [DllImport("hid.dll",SetLastError=true)]private static extern bool HidD_GetInputReport(SafeFileHandle handle,byte[] report,int length);
    public static KeyboardDevice[] Discover() {
        var result=new List<KeyboardDevice>();HidD_GetHidGuid(out var guid);
        var list=SetupDiGetClassDevs(ref guid,IntPtr.Zero,IntPtr.Zero,18);
        if(list==new IntPtr(-1))throw new Win32Exception();
        try {
            for(uint i=0;;i++) {
                var data=new InterfaceData{Size=Marshal.SizeOf<InterfaceData>()};
                if(!SetupDiEnumDeviceInterfaces(list,IntPtr.Zero,ref guid,i,ref data))break;
                SetupDiGetDeviceInterfaceDetail(list,ref data,IntPtr.Zero,0,out uint needed,IntPtr.Zero);
                if(needed==0)continue;var buffer=Marshal.AllocHGlobal((int)needed);
                try {
                    Marshal.WriteInt32(buffer,IntPtr.Size==8?8:6);
                    if(!SetupDiGetDeviceInterfaceDetail(list,ref data,buffer,needed,out _,IntPtr.Zero))continue;
                    string path=Marshal.PtrToStringUni(buffer+4)!;
                    if(!path.Contains("vid_187c&pid_0550",StringComparison.OrdinalIgnoreCase))continue;
                    using var handle=CreateFile(path,0,3,IntPtr.Zero,3,0,IntPtr.Zero);if(handle.IsInvalid)continue;
                    var attr=new Attributes{Size=Marshal.SizeOf<Attributes>()};if(!HidD_GetAttributes(handle,ref attr))continue;
                    var product=new StringBuilder(128);var manufacturer=new StringBuilder(128);HidD_GetProductString(handle,product,256);HidD_GetManufacturerString(handle,manufacturer,256);
                    if(!HidD_GetPreparsedData(handle,out var parsed))continue;
                    int input=0,output=0,usage=0;var caps=Marshal.AllocHGlobal(64);
                    try{if(HidP_GetCaps(parsed,caps)!=0x110000)continue;usage=(ushort)Marshal.ReadInt16(caps,2);input=(ushort)Marshal.ReadInt16(caps,4);output=(ushort)Marshal.ReadInt16(caps,6);}
                    finally{Marshal.FreeHGlobal(caps);HidD_FreePreparsedData(parsed);}
                    result.Add(new(path,manufacturer.ToString(),product.ToString(),attr.Vendor,attr.Product,usage,input,output));
                }finally{Marshal.FreeHGlobal(buffer);}
            }
        }finally{SetupDiDestroyDeviceInfoList(list);}
        return result.ToArray();
    }
    public static byte[] Packet(byte command,params byte[] payload) {
        if(command is not (0x20 or 0x21 or 0x23 or 0x24 or 0x26 or 0x27))throw new ArgumentOutOfRangeException(nameof(command));
        if(command==0x21 && (payload.Length!=4 || payload[0]!=0 || payload[1] is not (1 or 3 or 4) || payload[2]!=(payload[1]==3?0:255) || payload[3]!=255))throw new ArgumentException("Only temporary lighting transactions are allowed.");
        if(payload.Length>31)throw new ArgumentOutOfRangeException(nameof(payload));
        var report=new byte[34];report[1]=3;report[2]=command;Array.Copy(payload,0,report,3,payload.Length);return report;
    }
    public static byte[] ColorPacket(byte red,byte green,byte blue,int zone=-1) {
        if(zone is < -1 or >3)throw new ArgumentOutOfRangeException(nameof(zone));
        byte[] zones=zone<0?new byte[]{0,1,2,3}:new[]{(byte)zone};
        return Packet(0x27,new[]{red,green,blue,(byte)0,(byte)zones.Length}.Concat(zones).ToArray());
    }
    public static byte[] BrightnessPacket(int brightness) {
        if(brightness is <0 or >100)throw new ArgumentOutOfRangeException(nameof(brightness));
        return Packet(0x26,(byte)(100-brightness),0,4,0,1,2,3);
    }
    public static byte[] SeriesPacket(params byte[] zones) {
        if(zones.Length is <1 or >4 || zones.Any(z=>z>3) || zones.Distinct().Count()!=zones.Length)throw new ArgumentException("Invalid lighting zone series.");
        return Packet(0x23,new byte[]{1,0,(byte)zones.Length}.Concat(zones).ToArray());
    }
    public static byte[] ActionPacket(byte red,byte green,byte blue)=>Packet(0x24,0,7,208,0,250,red,green,blue);
    public static byte[][] ColorTransaction(byte red,byte green,byte blue,int brightness,int zone) {
        if(zone is <-1 or >3)throw new ArgumentOutOfRangeException(nameof(zone));
        var colors=new Dictionary<int,(byte R,byte G,byte B)>();foreach(int id in zone<0?new[]{0,1,2,3}:new[]{zone})colors[id]=(red,green,blue);
        return StateTransaction(colors,brightness);
    }
    public static byte[][] StateTransaction(IReadOnlyDictionary<int,(byte R,byte G,byte B)> colors,int brightness) {
        if(colors.Count==0 || colors.Keys.Any(z=>z is <0 or >3))throw new ArgumentException("Invalid lighting zones.");
        var frames=new List<byte[]>{BrightnessPacket(brightness),Packet(0x21,0,4,255,255),Packet(0x21,0,1,255,255)};
        if(brightness==0){frames.Add(SeriesPacket(0,1,2,3));frames.Add(ActionPacket(0,0,0));}
        else foreach(var item in colors.OrderBy(c=>c.Key)){frames.Add(SeriesPacket((byte)item.Key));frames.Add(ActionPacket(item.Value.R,item.Value.G,item.Value.B));}
        frames.Add(Packet(0x21,0,3,0,255));frames.Add(BrightnessPacket(brightness));return frames.ToArray();
    }
    private static SafeFileHandle Open(KeyboardDevice device) {
        if(device.Vendor!=0x187c || device.ProductId!=0x0550 || device.UsagePage!=0xff00 || device.InputLength!=34 || device.OutputLength!=34)throw new NotSupportedException("HID descriptors do not match the expected protocol. No command was sent.");
        var handle=CreateFile(device.Path,0xc0000000,3,IntPtr.Zero,3,0,IntPtr.Zero);
        if(handle.IsInvalid){handle.Dispose();throw new Win32Exception(Marshal.GetLastWin32Error(),"Could not access the LEDs. Another application may be using the controller.");}return handle;
    }
    private static byte[] Exchange(SafeFileHandle handle,byte[] report) {
        bool sent=WriteFile(handle,report,report.Length,out int written,IntPtr.Zero) && written==report.Length;
        if(!sent)throw new Win32Exception(Marshal.GetLastWin32Error(),"The controller rejected the lighting command.");
        byte[] reply=new byte[34];
        for(int attempt=0;attempt<12;attempt++){
            Thread.Sleep(10);reply[0]=1;
            if(!HidD_GetInputReport(handle,reply,reply.Length))throw new Win32Exception(Marshal.GetLastWin32Error(),"Could not read the controller response.");
            bool echo=report[2] is 0x23 or 0x24 or 0x26 && report.AsSpan(1).SequenceEqual(reply.AsSpan(1));
            if(!echo)break;
        }
        Trace?.Invoke($"LED TX={Convert.ToHexString(report)} RX={Convert.ToHexString(reply)}");
        ValidateReply(report,reply);
        return reply;
    }
    public static void ValidateReply(byte[] command,byte[] reply) {
        if(reply.Length!=34 || reply[1]!=3 || reply[2]!=command[2])throw new InvalidOperationException("The USB response does not match the lighting command; another controller may be active.");
        // This firmware echoes some requests rather than returning a separate status structure.
        if(command[2] is 0x23 or 0x24 or 0x26 && command.AsSpan(1).SequenceEqual(reply.AsSpan(1)))throw new KeyboardNotReadyException();
        int status=command[2] switch{0x21=>reply[7],0x23 or 0x24 or 0x26=>reply[3],_=>0};
        if(status!=0)throw new InvalidOperationException($"The keyboard rejected command {command[2]:X2} (status {status:X2}).");
    }
    public static string Identify(KeyboardDevice device) {
        using var handle=Open(device);
        var version=Exchange(handle,Packet(0x20,0));var platform=Exchange(handle,Packet(0x20,2));
        return $"Firmware {version[4]}.{version[5]}.{version[6]} · platform {platform[4]:X2}{platform[5]:X2} · responses {Convert.ToHexString(version.AsSpan(0,8))} / {Convert.ToHexString(platform.AsSpan(0,8))}";
    }
    public static void Apply(KeyboardDevice device,byte red,byte green,byte blue,int brightness,int zone) {
        var transaction=ColorTransaction(red,green,blue,brightness,zone);
        using var handle=Open(device);foreach(var command in transaction)Exchange(handle,command);
    }
    public static void SetBrightness(KeyboardDevice device,int brightness){var packet=BrightnessPacket(brightness);using var handle=Open(device);Exchange(handle,packet);}
    public static void ApplyState(KeyboardDevice device,IReadOnlyDictionary<int,(byte R,byte G,byte B)> colors,int brightness){var frames=StateTransaction(colors,brightness);using var handle=Open(device);foreach(var frame in frames)Exchange(handle,frame);}
}
