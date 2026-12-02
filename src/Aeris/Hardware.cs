using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace Aeris;

public sealed class WmiHardware : IThermalHardware, INativeMaximumHardware {
    private dynamic? service;
    private dynamic? device;
    private readonly List<int> profiles = new();
    private readonly Dictionary<int,(int Sensor,int Max)> metadata=new();
    private Reading gpu = new(null,DateTimeOffset.MinValue);
    private readonly NvidiaSensor nvidiaSensor = new();
    private bool disposed;
    private void Initialize() {
        if (device is not null) return;
        dynamic locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
        dynamic? cim=null;
        try {
            cim=locator.ConnectServer(".",@"root\cimv2");
            dynamic models=cim.ExecQuery("SELECT Model FROM Win32_ComputerSystem");
            try {
                string model="";
                foreach(dynamic item in (IEnumerable)models) { try { model=(string)item.Model; } finally { Marshal.FinalReleaseComObject(item); } }
                if (model!="Dell G15 5525") throw new NotSupportedException("This version supports the Dell G15 5525.");
            } finally { Marshal.FinalReleaseComObject(models); }
            service=locator.ConnectServer(".",@"root\wmi"); service.Security_.ImpersonationLevel=3;
            dynamic instances=service.ExecQuery("SELECT * FROM AWCCWmiMethodFunction");
            try { foreach(dynamic item in (IEnumerable)instances) { if(device is not null) { Marshal.FinalReleaseComObject(item); throw new InvalidOperationException("More than one thermal interface was found."); } device=item; } }
            finally { Marshal.FinalReleaseComObject(instances); }
            if(device is null) throw new NotSupportedException("Alienware thermal interface not found.");
            var fans=new List<int>(); var seen=new HashSet<long>();
            for(int index=0;index<64;index++) {
                long value=Call("Thermal_Information",3,index,0,true);
                if(value<=0) break;
                if(!seen.Add(value)) throw new InvalidOperationException("Invalid thermal discovery response.");
                if(value<0xa0 || value==0x132) fans.Add((int)value&255);
                else if(value<0x100) profiles.Add((int)value);
                if(index==63) throw new InvalidOperationException("Thermal discovery exceeded its limit.");
            }
            if(!fans.Order().SequenceEqual(new[]{50,51}) || profiles.Count==0) throw new NotSupportedException("Unsupported fan mapping.");
        } catch { DisposeCom(); throw; }
        finally { if(cim is not null) Marshal.FinalReleaseComObject(cim); Marshal.FinalReleaseComObject(locator); }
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
        try { var temp=Get(4,1);principal=new(temp is >=10 and <=125 ? temp : null,DateTimeOffset.Now); }
        catch { principal=new(null,DateTimeOffset.Now); }
        var fans=new[]{50,51}.Select(id=>{
            if(!metadata.TryGetValue(id,out var info)){info=(checked((int)Call("GetFanSensors",2,id)),Get(9,id));metadata.Add(id,info);}
            return new Fan(id,info.Sensor,Get(5,id),Get(12,id),info.Max);
        }).ToArray();
        if(fans.Any(f=>f.Rpm<0 || f.Rpm>20000)) throw new InvalidOperationException("Invalid fan speed response.");
        string? notice=null;
        if(nvidia) { gpu=nvidiaSensor.Read();if(!gpu.Valid(DateTimeOffset.Now))notice="RTX reading unavailable. Optimus may suspend the GPU."; }
        else nvidiaSensor.Dispose();
        return new(principal,nvidia?gpu:new(null,DateTimeOffset.Now),fans,Get(11),DateTimeOffset.Now,notice);
    }
    public bool NativeMaximumAvailable {get{Initialize();return profiles.Contains(171);}}
    public void EnterNativeMaximum(){
        Initialize();if(!NativeMaximumAvailable)throw new NotSupportedException("Game Shift is not supported by this firmware.");
        Call("Thermal_Control",1,171);Call("GameShiftStatus",1,1);
        if(Get(11)!=171)throw new InvalidOperationException("The firmware did not confirm Game Shift mode.");
    }
    public void LeaveNativeMaximum(int retainedDemand){
        if(retainedDemand is <30 or >100)throw new ArgumentOutOfRangeException(nameof(retainedDemand));
        Initialize();Call("GameShiftStatus",1,0);
        foreach(int fan in new[]{50,51})Call("Thermal_Control",2,fan,retainedDemand);
        SetManual();
        foreach(int fan in new[]{50,51})SetBoost(fan,retainedDemand);
    }
    public object DescribeCapabilities(){Initialize();long? gameShift=null;string? error=null;try{gameShift=Call("GameShiftStatus",2);}catch(Exception e){error=e.Message;}return new{Profiles=profiles.ToArray(),Profile=Get(11),NativeMaximumAvailable,GameShiftStatus=gameShift,GameShiftError=error,Sample=Read(false)};}
    public RestorePoint Capture() { Initialize();return new(Get(11),new[]{50,51}.ToDictionary(id=>id,id=>Get(12,id))); }
    public void SetManual() { Initialize();Call("Thermal_Control",1,0); if(Get(11)!=0) throw new InvalidOperationException("The firmware did not enter manual mode."); }
    public void SetBoost(int fanId,int boost) {
        if(fanId is not (50 or 51) || boost is <0 or >100) throw new ArgumentOutOfRangeException();
        Initialize();Call("Thermal_Control",2,fanId,boost);
        if(Get(12,fanId)!=boost) throw new InvalidOperationException("Another controller changed the boost, or the firmware did not confirm the command.");
    }
    public void Restore(RestorePoint point) {
        Initialize();
        if(point.Profile==0 || !profiles.Contains(point.Profile) || !point.Boosts.Keys.Order().SequenceEqual(new[]{50,51}) || point.Boosts.Values.Any(v=>v is <0 or >100)) throw new InvalidOperationException("Invalid recovery profile.");
        if(profiles.Contains(171) && Get(11)==171 && point.Profile!=171)Call("GameShiftStatus",1,0);
        Call("Thermal_Control",1,point.Profile);
        if(point.Profile==171)Call("GameShiftStatus",1,1);
        if(Get(11)!=point.Profile)throw new InvalidOperationException("The firmware did not confirm the automatic profile; fan boost was preserved.");
        foreach(var entry in point.Boosts) Call("Thermal_Control",2,entry.Key,entry.Value);
        if(Get(11)!=point.Profile) throw new InvalidOperationException("Could not confirm restoration of the original profile.");
    }
    private void DisposeCom() { if(device is not null) {Marshal.FinalReleaseComObject(device);device=null;} if(service is not null){Marshal.FinalReleaseComObject(service);service=null;}profiles.Clear();metadata.Clear(); }
    public void Dispose(){nvidiaSensor.Dispose();DisposeCom();disposed=true;}
}

public sealed class DemoHardware : IThermalHardware {
    public int Profile=160; public Dictionary<int,int> Boosts=new(){{50,0},{51,0}};
    public Snapshot Read(bool nvidia)=>new(new(54,DateTimeOffset.Now),new(nvidia?44:null,DateTimeOffset.Now),new[]{new Fan(50,1,2200,Boosts[50],5000),new Fan(51,6,2500,Boosts[51],5000)},Profile,DateTimeOffset.Now);
    public RestorePoint Capture()=>new(Profile,new(Boosts));
    public void SetManual()=>Profile=0;
    public void SetBoost(int id,int boost)=>Boosts[id]=boost;
    public void Restore(RestorePoint point){Profile=point.Profile;Boosts=new(point.Boosts);}
    public void Dispose(){}
}
