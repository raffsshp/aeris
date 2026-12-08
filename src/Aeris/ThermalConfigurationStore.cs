using System;
using System.IO;

namespace Aeris;
internal static class ThermalConfigurationStore {
    internal static ServiceConfiguration Load(string directory){
        foreach(string name in new[]{"service.json","service.backup.json"})try{return Storage.Read<ServiceConfiguration>(Path.Combine(directory,name)).Validated();}catch{}
        return ServiceConfiguration.Default;
    }
    internal static void Save(string directory,ServiceConfiguration configuration){
        configuration=configuration.Validated();Storage.Write(Path.Combine(directory,"service.json"),configuration);
        Backup(directory,configuration);
    }
    internal static void Backup(string directory,ServiceConfiguration configuration){try{Storage.Write(Path.Combine(directory,"service.backup.json"),configuration);}catch(Exception error){Storage.Log("Thermal configuration backup: "+error.Message);}}
}
