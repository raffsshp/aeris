using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace Aeris;

public sealed class WmiHardware : IThermalHardware, INativeMaximumHardware, ICalibrationHardware, IReconnectableHardware {
    private dynamic? service;
    private dynamic? device;
    private readonly List<int> profiles = new();
    private readonly Dictionary<int,(int Sensor,int Max)> metadata=new();
    private Reading gpu = new(null,DateTimeOffset.MinValue);
    private readonly NvidiaSensor nvidiaSensor = new();
    private readonly HwinfoSensors auxiliary = new();
    private bool disposed,calibrationAuthorized,calibrationAccepted,gameShiftMethod;
    private int[] fanIds=Array.Empty<int>();
    private CalibrationDevice? discovered;
    private CalibrationDevice? inventory;
    public void Reconnect(){ObjectDisposedException.ThrowIf(disposed,this);nvidiaSensor.Dispose();DisposeCom();discovered=inventory;calibrationAuthorized=false;}
    public CalibrationDevice Discover(){try{Initialize();}catch(Exception error){discovered=(discovered??HardwareInventory.Read()) with{ProtocolVerified=false,CalibrationRequired=true,Reason=error.Message};}return discovered!;}
    public IDisposable AuthorizeCalibration(){var device=Discover();if(!device.ProtocolVerified)throw new NotSupportedException(device.Reason);calibrationAuthorized=true;return new CalibrationAuthorization(()=>calibrationAuthorized=false);}
    public void AcceptCalibration(CalibrationReport report){if(discovered is null || !CalibrationStore.Matches(report,discovered.Fingerprint))throw new InvalidOperationException("Calibration does not match this hardware and BIOS.");calibrationAccepted=true;discovered=discovered with{CalibrationRequired=false,Reason=null};}
    private void RequireWriteAccess(){Initialize();if(!calibrationAuthorized && !calibrationAccepted && discovered!.CalibrationRequired)throw new InvalidOperationException("Calibrate this device before enabling custom fan boost.");}
    private void Initialize() {
        if (device is not null) return;
        dynamic locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
        dynamic? cim=null;
        try {
            discovered??=inventory??=HardwareInventory.Read();
            if(!HardwareInventory.IsCandidate(discovered))throw new NotSupportedException("Fan calibration currently supports compatible Dell G15 Alienware WMI interfaces. Other computers remain unsupported for fan writes.");
            service=locator.ConnectServer(".",@"root\wmi"); service.Security_.ImpersonationLevel=3;
            dynamic instances=service.ExecQuery("SELECT * FROM AWCCWmiMethodFunction");
            try { foreach(dynamic item in (IEnumerable)instances) { if(device is not null) { Marshal.FinalReleaseComObject(item); throw new InvalidOperationException("More than one thermal interface was found."); } device=item; } }
            finally { Marshal.FinalReleaseComObject(instances); }
            if(device is null) throw new NotSupportedException("Alienware thermal interface not found.");
            foreach(string method in new[]{"Thermal_Control","Thermal_Information","GetFanSensors"})if(!MethodMatches(method))throw new NotSupportedException("The firmware method signature is not supported: "+method);
            var fans=new List<int>(); var seen=new HashSet<long>();
            for(int index=0;index<64;index++) {
                long value=Call("Thermal_Information",3,index,0,true);
                if(value<=0) break;
                if(!seen.Add(value)) throw new InvalidOperationException("Invalid thermal discovery response.");
                if(value<0xa0 || value==0x132) fans.Add((int)value&255);
                else if(value<0x100) profiles.Add((int)value);
                if(index==63) throw new InvalidOperationException("Thermal discovery exceeded its limit.");
            }
            if(fans.Count!=2 || fans.Distinct().Count()!=2 || fans.Any(f=>f is <1 or >255) || !profiles.Any(p=>p!=171))throw new NotSupportedException("This backend requires two distinct fans and an automatic firmware profile.");
            fanIds=fans.Order().ToArray();
            foreach(int id in fanIds){int sensor=checked((int)Call("GetFanSensors",2,id)),maximum=Get(9,id),rpm=Get(5,id),boost=Get(12,id);if(sensor is <0 or >255 || maximum is <0 or >20000 || rpm is <0 or >20000 || boost is <0 or >100)throw new NotSupportedException("The thermal protocol returned an unsupported fan descriptor.");metadata[id]=(sensor,maximum);}
            int current=Get(11);if(current!=0 && !profiles.Contains(current))throw new NotSupportedException("The active firmware profile does not match the discovered protocol.");
            gameShiftMethod=MethodMatches("GameShiftStatus");
            var descriptors=fanIds.Select(id=>new FanDescriptor(id,metadata[id].Sensor,metadata[id].Max)).ToArray();
            string fingerprint=HardwareInventory.TopologyFingerprint(discovered.Fingerprint,descriptors,profiles.ToArray());
            calibrationAccepted=CalibrationStore.Load(fingerprint) is not null;
            bool known=discovered.Model.Equals("Dell G15 5525",StringComparison.OrdinalIgnoreCase);
            discovered=discovered with{Fingerprint=fingerprint,Fans=descriptors,Profiles=profiles.ToArray(),ProtocolVerified=true,NativeMaximumSupported=gameShiftMethod && profiles.Contains(171),CalibrationRequired=!known && !calibrationAccepted,Reason=null};
        } catch { DisposeCom(); throw; }
        finally { if(cim is not null) Marshal.FinalReleaseComObject(cim); Marshal.FinalReleaseComObject(locator); }
    }
    private bool MethodMatches(string name){
        dynamic? methods=null,method=null,input=null,output=null,inputProperties=null,outputProperties=null,arg=null,result=null;
        try{methods=device!.Methods_;method=methods.Item(name);input=method.InParameters;output=method.OutParameters;inputProperties=input.Properties_;outputProperties=output.Properties_;arg=inputProperties.Item("arg2");result=outputProperties.Item("argr");int a=(int)arg.CIMType,b=(int)result.CIMType;return a is 3 or 19 && b is 3 or 19;}
        catch{return false;}
        finally{foreach(object? value in new object?[]{arg,result,inputProperties,outputProperties,input,output,method,methods})if(value is not null && Marshal.IsComObject(value))Marshal.FinalReleaseComObject(value);}
    }
    private long Call(string method,int operation,int arg1=0,int arg2=0,bool enumeration=false) {
        dynamic? methods=null,definition=null,input=null,parameters=null,output=null,property=null;
        try {
            methods=device!.Methods_; definition=methods.Item(method); parameters=definition.InParameters; input=parameters.SpawnInstance_();
            property=input.Properties_.Item("arg2"); property.Value=(uint)(operation | (arg1<<8) | (arg2<<16)); Marshal.FinalReleaseComObject(property);property=null;
            output=device.ExecMethod_(method,input); property=output.Properties_.Item("argr");
            long result=Convert.ToInt64(property.Value,CultureInfo.InvariantCulture);
            if(enumeration && result is -1 or 4294967295) return -1;
            if(result<0 || result>=2147483648) throw new InvalidOperationException($"The firmware rejected operation {method} ({operation}).");
            return result;
        } finally {
            foreach(object? obj in new object?[]{property,output,input,parameters,definition,methods}) if(obj is not null && Marshal.IsComObject(obj)) Marshal.FinalReleaseComObject(obj);
        }
    }
    private int Get(int operation,int id=0) => checked((int)Call("Thermal_Information",operation,id));
    public Snapshot Read(bool nvidia) {
        ObjectDisposedException.ThrowIf(disposed,this); Initialize();
        Reading principal;
        try { var temperatures=metadata.Values.Select(v=>v.Sensor).Distinct().Select(id=>{try{return Get(4,id);}catch{return -1;}}).Where(t=>t is >=10 and <=125).ToArray();principal=new(temperatures.Length>0?temperatures.Max():null,DateTimeOffset.Now); }
        catch { principal=new(null,DateTimeOffset.Now); }
        var fans=fanIds.Select(id=>{
            if(!metadata.TryGetValue(id,out var info)){info=(checked((int)Call("GetFanSensors",2,id)),Get(9,id));metadata.Add(id,info);}
            return new Fan(id,info.Sensor,Get(5,id),Get(12,id),info.Max);
        }).ToArray();
        if(fans.Any(f=>f.Rpm<0 || f.Rpm>20000)) throw new InvalidOperationException("Invalid fan speed response.");
        string? notice=null;
        if(nvidia) { gpu=nvidiaSensor.Read();if(!gpu.Valid(DateTimeOffset.Now))notice="RTX reading unavailable. Optimus may suspend the GPU."; }
        else nvidiaSensor.Dispose();
        string model=discovered!.Gpu.Split(" / ").FirstOrDefault(name=>name.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase))??"";
        var extra=auxiliary.Read(model);
        return new(principal,nvidia?gpu:new(null,DateTimeOffset.Now),fans,Get(11),DateTimeOffset.Now,notice,extra.Cpu,nvidia?extra.Hotspot:null,nvidia?extra.Memory:null,nvidia?nvidiaSensor.Diagnostics:null,extra.CpuSource);
    }
    public bool NativeMaximumAvailable {get{Initialize();return profiles.Contains(171) && gameShiftMethod;}}
    public void EnterNativeMaximum(){
        RequireWriteAccess();if(!NativeMaximumAvailable)throw new NotSupportedException("Game Shift is not supported by this firmware.");
        Call("Thermal_Control",1,171);Call("GameShiftStatus",1,1);
        if(Get(11)!=171)throw new InvalidOperationException("The firmware did not confirm Game Shift mode.");
    }
    public void LeaveNativeMaximum(int retainedDemand){
        if(retainedDemand is <0 or >100)throw new ArgumentOutOfRangeException(nameof(retainedDemand));
        RequireWriteAccess();Call("GameShiftStatus",1,0);
        foreach(int fan in fanIds)Call("Thermal_Control",2,fan,retainedDemand);
        SetManual();
        foreach(int fan in fanIds)SetBoost(fan,retainedDemand);
    }
    public object DescribeCapabilities(){Initialize();long? gameShift=null;string? error=null;try{gameShift=Call("GameShiftStatus",2);}catch(Exception e){error=e.Message;}return new{Profiles=profiles.ToArray(),Profile=Get(11),NativeMaximumAvailable,GameShiftStatus=gameShift,GameShiftError=error,Sample=Read(false)};}
    public RestorePoint Capture() { Initialize();return new(Get(11),fanIds.ToDictionary(id=>id,id=>Get(12,id))); }
    public void SetManual() { RequireWriteAccess();Call("Thermal_Control",1,0); if(Get(11)!=0) throw new InvalidOperationException("The firmware did not enter manual mode."); }
    public void SetBoost(int fanId,int boost) {
        RequireWriteAccess();
        if(!fanIds.Contains(fanId) || boost is <0 or >100)throw new ArgumentOutOfRangeException();Call("Thermal_Control",2,fanId,boost);
        if(Get(12,fanId)!=boost) throw new InvalidOperationException("Another controller changed the boost, or the firmware did not confirm the command.");
    }
    public void Restore(RestorePoint point) {
        Initialize();
        if(point.Profile==0 || !profiles.Contains(point.Profile) || !point.Boosts.Keys.Order().SequenceEqual(fanIds) || point.Boosts.Values.Any(v=>v is <0 or >100)) throw new InvalidOperationException("Invalid recovery profile.");
        if(gameShiftMethod && profiles.Contains(171) && Get(11)==171 && point.Profile!=171)Call("GameShiftStatus",1,0);
        Call("Thermal_Control",1,point.Profile);
        if(gameShiftMethod && point.Profile==171)Call("GameShiftStatus",1,1);
        if(Get(11)!=point.Profile)throw new InvalidOperationException("The firmware did not confirm the automatic profile; fan boost was preserved.");
        foreach(var entry in point.Boosts) Call("Thermal_Control",2,entry.Key,entry.Value);
        if(Get(11)!=point.Profile) throw new InvalidOperationException("Could not confirm restoration of the original profile.");
    }
    private void DisposeCom() { if(device is not null) {Marshal.FinalReleaseComObject(device);device=null;} if(service is not null){Marshal.FinalReleaseComObject(service);service=null;}profiles.Clear();metadata.Clear();fanIds=Array.Empty<int>(); }
    public void Dispose(){nvidiaSensor.Dispose();auxiliary.Dispose();DisposeCom();disposed=true;}
}

public sealed class DemoHardware : IThermalHardware, ICalibrationHardware {
    public CalibrationDevice Discover()=>new("Dell","Simulated Dell G15","Demo BIOS","Simulated CPU","NVIDIA GeForce RTX 3060 Laptop GPU","demo-device",new[]{new FanDescriptor(50,1,5000),new(51,6,5000)},new[]{160,164},true,false,false);
    public IDisposable AuthorizeCalibration()=>new CalibrationAuthorization(()=>{});
    public void AcceptCalibration(CalibrationReport report){}
    public int Profile=160; public Dictionary<int,int> Boosts=new(){{50,0},{51,0}};
    public Snapshot Read(bool nvidia)=>new(new(54,DateTimeOffset.Now),new(nvidia?44:null,DateTimeOffset.Now),new[]{new Fan(50,1,2200,Boosts[50],5000),new Fan(51,6,2500,Boosts[51],5000)},Profile,DateTimeOffset.Now,Cpu:new(54,DateTimeOffset.Now),CpuSource:"Demo · CPU package",Diagnostics:nvidia?new(DateTimeOffset.Now,86,115,130,88,1800,7000,0,4,NvidiaSensor.DecodeReasons(4)):null,GpuHotspot:nvidia?new(51,DateTimeOffset.Now):null);
    public RestorePoint Capture()=>new(Profile,new(Boosts));
    public void SetManual()=>Profile=0;
    public void SetBoost(int id,int boost)=>Boosts[id]=boost;
    public void Restore(RestorePoint point){Profile=point.Profile;Boosts=new(point.Boosts);}
    public void Dispose(){}
}
