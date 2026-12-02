using System;
using System.IO;
using System.Text.Json;

namespace Aeris;
public enum AppTheme { System, Light, Dark }
public record AppPreferences(ThermalMode LastMode=ThermalMode.Firmware,AppTheme Theme=AppTheme.System,bool DetectRtx=true) {
    private static string DefaultPath=>Path.Combine(Storage.DirectoryPath,"preferences.json");
    public AppPreferences Validated()=>Enum.IsDefined(LastMode) && Enum.IsDefined(Theme)?this:throw new ArgumentException("Unknown saved mode or theme.");
    public static AppPreferences Load(string? path=null){try{return (JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(path??DefaultPath))??new()).Validated();}catch{return new();}}
    public void Save(string? path=null)=>Storage.Write(path??DefaultPath,Validated());
}
