using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Aeris;
public sealed class NvidiaSensor : IDisposable {
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Init();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetDevice(uint index,out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetTemperature(IntPtr device,uint sensor,out uint value);
    private IntPtr library,device;
    private Init? shutdown;
    private GetTemperature? temperature;
    private DateTimeOffset retry=DateTimeOffset.MinValue;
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
                shutdown=Marshal.GetDelegateForFunctionPointer<Init>(NativeLibrary.GetExport(library,"nvmlShutdown"));
                var get=Marshal.GetDelegateForFunctionPointer<GetDevice>(NativeLibrary.GetExport(library,"nvmlDeviceGetHandleByIndex_v2"));
                if(get(0,out device)!=0)throw new InvalidOperationException("GPU unavailable");
                temperature=Marshal.GetDelegateForFunctionPointer<GetTemperature>(NativeLibrary.GetExport(library,"nvmlDeviceGetTemperature"));
            }
            if(temperature!(device,0,out uint value)!=0 || value is <10 or >125)throw new InvalidOperationException("Temperature unavailable");
            return new(value,DateTimeOffset.Now);
        }catch{Dispose();return new(null,DateTimeOffset.Now);}
    }
    public void Dispose(){if(library!=IntPtr.Zero){shutdown?.Invoke();NativeLibrary.Free(library);}library=device=IntPtr.Zero;shutdown=null;temperature=null;}
}
