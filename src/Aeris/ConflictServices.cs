using System;
using System.Linq;
using System.Management;

namespace Aeris;
public record ConflictService(string Name,string DisplayName,string State,string StartMode){
    public bool PotentialConflict=>State.Equals("Running",StringComparison.OrdinalIgnoreCase) || StartMode.Equals("Auto",StringComparison.OrdinalIgnoreCase);
}
internal static class ConflictServices {
    // Explicit application controllers only. Never disable Dell drivers or unrelated services.
    internal static readonly string[] Names={"AWCCService","OCControlService"};
    internal static ConflictService[] Discover(){
        using var search=new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"),new ObjectQuery("SELECT Name,DisplayName,State,StartMode FROM Win32_Service WHERE Name='AWCCService' OR Name='OCControlService'"),new EnumerationOptions{Timeout=TimeSpan.FromSeconds(2)});
        using var values=search.Get();return values.Cast<ManagementObject>().Select(item=>{using(item)return new ConflictService((string)item["Name"],(string)item["DisplayName"],(string)item["State"],(string)item["StartMode"]);}).ToArray();
    }
    internal static string Message(ConflictService[] values)=>values.Any(v=>v.PotentialConflict)?"Potential fan-controller conflict: "+string.Join(", ",values.Where(v=>v.PotentialConflict).Select(v=>v.Name))+". Disable its automatic startup and stop it, or uninstall the competing AWCC application before using custom boost.":"No running or automatic AWCC/OC Controls service detected. Other controllers may still conflict.";
}
