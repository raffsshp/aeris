using System;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Text;

namespace Aeris;
internal static class HardwareInventory {
    internal static string Query(string kind,string property){
        try{using var search=new ManagementObjectSearcher("SELECT "+property+" FROM "+kind);using var result=search.Get();return string.Join(" / ",result.Cast<ManagementObject>().Select(item=>{using(item)return Convert.ToString(item[property])?.Trim()??"";}).Where(s=>s.Length>0).Distinct());}catch{return "Unknown";}
    }
    internal static CalibrationDevice Read(){
        string manufacturer=Query("Win32_ComputerSystem","Manufacturer"),model=Query("Win32_ComputerSystem","Model"),bios=Query("Win32_BIOS","SMBIOSBIOSVersion");
        string cpu=Query("Win32_Processor","Name"),gpu=Query("Win32_VideoController","Name");
        string identity=Query("Win32_ComputerSystemProduct","UUID");
        string fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manufacturer+"|"+model+"|"+bios+"|"+cpu+"|"+gpu+"|"+identity))).ToLowerInvariant();
        return new(manufacturer,model,bios,cpu,gpu,fingerprint,Array.Empty<FanDescriptor>(),Array.Empty<int>(),false,false,true,"Thermal interface has not been verified.");
    }
    internal static bool IsCandidate(CalibrationDevice device)=>device.Manufacturer.Contains("Dell",StringComparison.OrdinalIgnoreCase) && System.Text.RegularExpressions.Regex.IsMatch(device.Model,@"^(Dell\s+)?G15(?:\s|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    internal static string TopologyFingerprint(string machine,FanDescriptor[] fans,int[] profiles)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(machine+"|AWCC-WMI-v2|"+string.Join(";",fans.Select(f=>$"{f.Id},{f.SensorId},{f.NominalMaxRpm}"))+"|"+string.Join(",",profiles)))).ToLowerInvariant();
}
