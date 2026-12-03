using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace Aeris;
internal sealed class UiInstanceGuard : IDisposable {
    internal const string MutexName=@"Global\Aeris.UI";
    internal const string ShowName=@"Global\Aeris.UI.Show";
    internal const string QuitName=@"Global\Aeris.UI.Quit";
    private readonly Mutex mutex;
    internal bool First {get;}
    internal UiInstanceGuard(string name=MutexName){mutex=new(false,name);try{First=mutex.WaitOne(0);}catch(AbandonedMutexException){First=true;}}
    public void Dispose(){if(First)mutex.ReleaseMutex();mutex.Dispose();}
}
internal static class TestDesktop {
    internal const string ChildFlag="--private-desktop-child";
    internal static bool Required(string[] args)=>Array.Exists(args,a=>a is "--demo" or "--preview" or "--ui-self-test" or "--startup-self-test" or "--service-ui-self-test");
    internal static int Run(string[] args){
        string name="Aeris.Test."+WindowsIdentity.GetCurrent().User!.Value;
        IntPtr desktop=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x1ff,IntPtr.Zero);
        if(desktop==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
        try{
            var command=new System.Text.StringBuilder(Quote(Environment.ProcessPath!));foreach(var arg in args)command.Append(' ').Append(Quote(arg));command.Append(' ').Append(ChildFlag);
            var startup=new StartupInfo{Size=Marshal.SizeOf<StartupInfo>(),Desktop=@"WinSta0\"+name};
            if(!CreateProcess(null,command,IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,Environment.CurrentDirectory,ref startup,out var process))throw new Win32Exception(Marshal.GetLastWin32Error());
            CloseHandle(process.Thread);
            try{WaitForSingleObject(process.Process,0xffffffff);if(!GetExitCodeProcess(process.Process,out uint code))throw new Win32Exception(Marshal.GetLastWin32Error());return unchecked((int)code);}finally{CloseHandle(process.Process);}
        }finally{CloseDesktop(desktop);}
    }
    private static string Quote(string argument){
        var result=new System.Text.StringBuilder("\"");int slashes=0;
        foreach(char c in argument){if(c=='\\'){slashes++;continue;}if(c=='"'){result.Append('\\',slashes*2+1).Append(c);slashes=0;continue;}result.Append('\\',slashes).Append(c);slashes=0;}
        return result.Append('\\',slashes*2).Append('"').ToString();
    }
    internal static object State(){var handle=FindWindow(null,"Aeris");return new{Exists=handle!=IntPtr.Zero,Visible=handle!=IntPtr.Zero && IsWindowVisible(handle)};}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct StartupInfo {internal int Size;internal string? Reserved,Desktop,Title;internal uint X,Y,Width,Height,CharsX,CharsY,Fill,Flags;internal ushort Show,ReservedSize;internal IntPtr ReservedPointer,Input,Output,Error;}
    [StructLayout(LayoutKind.Sequential)]private struct ProcessInfo {internal IntPtr Process,Thread;internal uint ProcessId,ThreadId;}
    [DllImport("user32.dll",EntryPoint="CreateDesktopW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr security);
    [DllImport("user32.dll")]private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll",EntryPoint="FindWindowW",CharSet=CharSet.Unicode)]private static extern IntPtr FindWindow(string? kind,string title);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("kernel32.dll",EntryPoint="CreateProcessW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool CreateProcess(string? application,System.Text.StringBuilder command,IntPtr processAttributes,IntPtr threadAttributes,bool inherit,uint flags,IntPtr environment,string directory,ref StartupInfo startup,out ProcessInfo process);
    [DllImport("kernel32.dll")]private static extern uint WaitForSingleObject(IntPtr handle,uint milliseconds);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetExitCodeProcess(IntPtr process,out uint code);
    [DllImport("kernel32.dll")]private static extern bool CloseHandle(IntPtr handle);
}
