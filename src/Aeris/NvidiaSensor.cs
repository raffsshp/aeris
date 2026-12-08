using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Aeris;
public record GpuDiagnostics(DateTimeOffset At,double? PowerW,double? PowerLimitW,double? EnforcedLimitW,uint? UtilizationPercent,uint? GraphicsClockMhz,uint? MemoryClockMhz,uint? PState,ulong? ClockEventMask,string[] Reasons);
public sealed class NvidiaSensor : IDisposable {
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Init();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetDevice(uint index,out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetUInt(IntPtr device,out uint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetTypedUInt(IntPtr device,uint type,out uint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetMask(IntPtr device,out ulong value);
    [StructLayout(LayoutKind.Sequential)]private struct Utilization {internal uint Gpu,Memory;}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetUtilization(IntPtr device,out Utilization value);
    private IntPtr library,device;
    private Init? shutdown;
    private GetTypedUInt? temperature,clock;
    private GetUInt? power,limit,enforced,pstate;
    private GetMask? events;
    private GetUtilization? utilization;
    private DateTimeOffset retry=DateTimeOffset.MinValue;
    public GpuDiagnostics? Diagnostics {get;private set;}
    private T? Optional<T>(string name) where T:Delegate=>NativeLibrary.TryGetExport(library,name,out var address)?Marshal.GetDelegateForFunctionPointer<T>(address):null;
    private uint? Query(GetUInt? read)=>read is not null && read(device,out uint value)==0?value:null;
    private uint? Clock(uint kind)=>clock is not null && clock(device,kind,out uint value)==0?value:null;
    public Reading Read() {
        try {
            if(library==IntPtr.Zero) {
                if(DateTimeOffset.Now<retry)return new(null,DateTimeOffset.Now);
                retry=DateTimeOffset.Now.AddSeconds(5);
                string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"nvml.dll");
                if(!File.Exists(path))path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"NVIDIA Corporation","NVSMI","nvml.dll");
                library=NativeLibrary.Load(path);
                var init=Marshal.GetDelegateForFunctionPointer<Init>(NativeLibrary.GetExport(library,"nvmlInit_v2"));
                if(init()!=0)throw new InvalidOperationException("NVML unavailable");
                shutdown=Optional<Init>("nvmlShutdown");
                var get=Optional<GetDevice>("nvmlDeviceGetHandleByIndex_v2");
                if(get is null || get(0,out device)!=0)throw new InvalidOperationException("GPU unavailable");
                temperature=Optional<GetTypedUInt>("nvmlDeviceGetTemperature");clock=Optional<GetTypedUInt>("nvmlDeviceGetClockInfo");
                power=Optional<GetUInt>("nvmlDeviceGetPowerUsage");limit=Optional<GetUInt>("nvmlDeviceGetPowerManagementLimit");enforced=Optional<GetUInt>("nvmlDeviceGetEnforcedPowerLimit");pstate=Optional<GetUInt>("nvmlDeviceGetPerformanceState");
                events=Optional<GetMask>("nvmlDeviceGetCurrentClocksEventReasons")??Optional<GetMask>("nvmlDeviceGetCurrentClocksThrottleReasons");utilization=Optional<GetUtilization>("nvmlDeviceGetUtilizationRates");
            }
            ulong? mask=events is not null && events(device,out ulong bits)==0?bits:null;
            uint? load=utilization is not null && utilization(device,out var use)==0?use.Gpu:null;
            Diagnostics=new(DateTimeOffset.Now,Query(power)/1000.0,Query(limit)/1000.0,Query(enforced)/1000.0,load,Clock(0),Clock(2),Query(pstate),mask,DecodeReasons(mask));
            return new(temperature is not null && temperature(device,0,out uint value)==0 && value is >=10 and <=125?value:null,DateTimeOffset.Now);
        }catch{Dispose();return new(null,DateTimeOffset.Now);}
    }
    internal static string[] DecodeReasons(ulong? mask){
        if(mask is null)return new[]{"Unavailable"};if(mask==0)return new[]{"None reported"};
        var names=new List<string>();ulong remaining=mask.Value;
        foreach(var pair in new (ulong Bit,string Label)[]{(1,"GPU idle"),(2,"Application clocks"),(4,"Software power cap"),(8,"Hardware slowdown"),(16,"Sync boost"),(32,"Software thermal slowdown"),(64,"Hardware thermal slowdown"),(128,"Hardware power brake"),(256,"Display clock setting")})if((remaining&pair.Bit)!=0){names.Add(pair.Label);remaining&=~pair.Bit;}
        if(remaining!=0)names.Add("Other flags 0x"+remaining.ToString("X"));return names.ToArray();
    }
    public void Dispose(){if(library!=IntPtr.Zero){shutdown?.Invoke();NativeLibrary.Free(library);}library=device=IntPtr.Zero;shutdown=null;temperature=clock=null;power=limit=enforced=pstate=null;events=null;utilization=null;Diagnostics=null;}
}
