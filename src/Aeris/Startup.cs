using System;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;

namespace Aeris;
public static class Startup {
    private static string TaskName=>"Aeris-"+WindowsIdentity.GetCurrent().User!.Value;
    public static string Xml(string exe,string sid)=>$"""
    <?xml version="1.0" encoding="UTF-16"?>
    <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
      <RegistrationInfo><Description>Aeris • personal thermal control</Description></RegistrationInfo>
      <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(sid)}</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>
      <Principals><Principal id="User"><UserId>{SecurityElement.Escape(sid)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
      <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Enabled>true</Enabled></Settings>
      <Actions Context="User"><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--tray</Arguments><WorkingDirectory>{SecurityElement.Escape(System.IO.Path.GetDirectoryName(exe))}</WorkingDirectory></Exec></Actions>
    </Task>
    """;
    public static bool Enabled {
        get {dynamic? scheduler=null,folder=null,task=null;try{scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;scheduler.Connect();folder=scheduler.GetFolder(@"\");task=folder.GetTask(TaskName);return (bool)task.Enabled;}catch{return false;}finally{Release(task);Release(folder);Release(scheduler);}}
    }
    public static void Set(bool enabled) {
        dynamic? scheduler=null,folder=null,task=null;
        try {
            scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;scheduler.Connect();folder=scheduler.GetFolder(@"\");
            if(enabled) task=folder.RegisterTask(TaskName,Xml(Environment.ProcessPath!,WindowsIdentity.GetCurrent().User!.Value),6,null,null,3,null);
            else {try{folder.DeleteTask(TaskName,0);}catch(COMException e) when((uint)e.HResult==0x80070002){} }
        } finally{Release(task);Release(folder);Release(scheduler);}
    }
    private static void Release(object? value){if(value is not null && Marshal.IsComObject(value))Marshal.FinalReleaseComObject(value);}
}
