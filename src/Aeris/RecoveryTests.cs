using System;
using System.Collections.Generic;
using System.Linq;

namespace Aeris;
internal static class RecoveryTests {
    internal static void Run(Action<string,Action> test,Action<bool,string> assert){
        ServiceConfiguration Config(ThermalMode mode=ThermalMode.Turbo)=>new(mode,true,new(),ThermalSettings.Default);
        ServiceEngine Engine(Hardware h)=>new(h,Config(),_=>{},true,clock:()=>h.Now);
        void Advance(Hardware h,ServiceEngine engine,int seconds){for(int i=0;i<seconds*2;i++){h.Now=h.Now.AddMilliseconds(500);engine.Step();}}
        test("Service automatically reclaims a lost firmware profile without changing the selection",()=>{
            using var h=new Hardware();using var engine=Engine(h);engine.Step();assert(engine.State.NativeMaximum,"Initial native boost failed.");
            h.Profile=160;engine.Step();assert(engine.State.Recovery?.Waiting==true && engine.State.Configuration.Mode==ThermalMode.Turbo,"Loss of ownership changed the mode or failed to schedule recovery.");
            Advance(h,engine,3);assert(engine.State.Active && engine.State.NativeMaximum && engine.State.Error is null && engine.State.Recovery?.SuccessfulRecoveries==1 && h.Reconnects>0,"The saved mode did not recover automatically.");
        });
        test("Transient WMI failure resumes boost after fresh stable samples",()=>{
            using var h=new Hardware();using var engine=Engine(h);engine.Step();h.ReadFails=true;h.Now=h.Now.AddSeconds(1);engine.Step();h.ReadFails=false;Advance(h,engine,3);
            assert(engine.State.Active && engine.State.Configuration.Mode==ThermalMode.Turbo && engine.State.Recovery?.Waiting==false,"A transient read failure permanently latched BIOS control.");
        });
        test("Automatic recovery waits for GPU telemetry rather than applying a blind curve",()=>{
            using var h=new Hardware();using var engine=Engine(h);engine.Step();h.GpuMissing=true;h.Now=h.Now.AddSeconds(1);engine.Step();Advance(h,engine,10);
            assert(!engine.State.Active && engine.State.Recovery?.Waiting==true,"Missing GPU telemetry bypassed protection.");h.GpuMissing=false;Advance(h,engine,2);
            assert(engine.State.NativeMaximum && engine.State.Error is null,"Valid GPU telemetry did not release recovery.");
        });
        test("A persistent fan response fault cannot cause repeated blind boost attempts",()=>{
            using var h=new Hardware();using var engine=Engine(h);engine.Step();h.Stopped=true;Advance(h,engine,7);int entries=h.NativeEntries;Advance(h,engine,70);
            assert(engine.State.Recovery?.Waiting==true && !engine.State.Active && h.NativeEntries==entries,"Nonresponding fans were repeatedly forced back into custom control.");h.Stopped=false;Advance(h,engine,2);
            assert(engine.State.Active && engine.State.NativeMaximum,"Healthy spinning fans did not permit recovery.");
        });
        test("Pending baseline restoration completes before recovery issues another boost",()=>{
            using var h=new Hardware();using var engine=Engine(h);engine.Step();h.Profile=160;h.RestoreFails=true;engine.Step();int entries=h.NativeEntries;Advance(h,engine,4);
            assert(engine.State.Recovery?.Waiting==true && h.NativeEntries==entries,"Recovery bypassed a failed baseline restoration.");h.RestoreFails=false;Advance(h,engine,8);
            assert(engine.State.NativeMaximum && engine.State.Recovery?.Waiting==false,"Restoration retry did not permit the saved mode to resume.");
        });
        test("Explicit Off cancels automatic boost recovery",()=>{
            using var h=new Hardware();using var engine=Engine(h);engine.Step();h.Profile=160;engine.Step();engine.Configure(Config(ThermalMode.Firmware));engine.Step();int entries=h.NativeEntries;Advance(h,engine,70);
            assert(engine.State.Configuration.Mode==ThermalMode.Firmware && !engine.State.Active && h.NativeEntries==entries,"An old retry re-enabled boost after explicit Off.");
        });
        test("External Game Shift remains an override rather than a recovery fight",()=>{
            using var h=new Hardware{Temperature=54};using var engine=new ServiceEngine(h,Config(ThermalMode.Auto),_=>{},true,clock:()=>h.Now);engine.Step();h.Profile=171;Advance(h,engine,3);
            assert(engine.State.ExternalOverride && engine.State.Recovery?.Waiting==false,"Normal external Game Shift was treated as a fault.");
        });
        test("Recovery backoff is bounded and resets only after sustained health",()=>{
            var policy=new AutomaticRecovery();var now=DateTimeOffset.Now;foreach(int delay in new[]{2,5,15,30,60,60}){policy.Failed(new Exception("Transient"),now);assert(policy.NextAttempt==now.AddSeconds(delay),"Unexpected retry cadence.");now=policy.NextAttempt;}
            policy.Healthy(now);assert(!policy.Pending && policy.State.Attempts==6,"Attempts were erased before stable operation.");policy.Healthy(now.AddSeconds(31));assert(policy.State.Attempts==0,"Healthy operation never reset backoff.");
        });
        test("Supervisor deadlines follow actual progress and pause during suspend",()=>{
            var watch=new ProgressWatch(TimeSpan.Zero);assert(!watch.Expired(TimeSpan.FromSeconds(54),false,false),"Supervisor fired too early.");assert(watch.Expired(TimeSpan.FromSeconds(55),false,false),"A hung worker was ignored.");
            assert(!watch.Expired(TimeSpan.FromHours(1),false,true),"Suspend was treated as a hung service.");assert(!watch.Expired(TimeSpan.FromHours(1)+TimeSpan.FromSeconds(54),false,false),"Resume had no grace period.");assert(!watch.Expired(TimeSpan.FromHours(2),true,false),"A progress signal did not renew the deadline.");
        });
        test("Saved thermal mode survives restart and a corrupt primary configuration",()=>{
            string directory=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"aeris-mode-"+Guid.NewGuid().ToString("N"));
            try{ThermalConfigurationStore.Save(directory,Config());assert(ThermalConfigurationStore.Load(directory).Mode==ThermalMode.Turbo,"Restart lost the saved mode.");System.IO.File.WriteAllText(System.IO.Path.Combine(directory,"service.json"),"{broken}");assert(ThermalConfigurationStore.Load(directory).Mode==ThermalMode.Turbo,"A damaged primary file ignored the last-good copy.");ThermalConfigurationStore.Save(directory,Config(ThermalMode.Firmware));assert(ThermalConfigurationStore.Load(directory).Mode==ThermalMode.Firmware,"Explicit Off was not persisted.");}
            finally{if(System.IO.Directory.Exists(directory))System.IO.Directory.Delete(directory,true);}
        });
    }
    private sealed class Hardware : IThermalHardware,INativeMaximumHardware,IReconnectableHardware {
        internal DateTimeOffset Now=DateTimeOffset.Now;
        internal int Profile=160,NativeEntries,Reconnects;
        internal bool ReadFails,RestoreFails,GpuMissing,Stopped;
        internal double Temperature=90;
        private Dictionary<int,int> boosts=new(){{50,0},{51,0}};
        public bool NativeMaximumAvailable=>true;
        public Snapshot Read(bool nvidia){if(ReadFails)throw new InvalidOperationException("Simulated temporary WMI failure");return new(new(Temperature,Now),new(GpuMissing?null:55,Now),boosts.Select(p=>new Fan(p.Key,p.Key==50?1:6,Stopped?0:Profile==171?5000:2500,p.Value,5000)).ToArray(),Profile,Now);}
        public RestorePoint Capture()=>new(Profile,new(boosts));
        public void Restore(RestorePoint value){if(RestoreFails)throw new InvalidOperationException("Simulated restore failure");Profile=value.Profile;boosts=new(value.Boosts);}
        public void SetManual()=>Profile=0;
        public void SetBoost(int id,int value)=>boosts[id]=value;
        public void EnterNativeMaximum(){Profile=171;NativeEntries++;}
        public void LeaveNativeMaximum(int retained){Profile=0;foreach(var id in boosts.Keys.ToArray())boosts[id]=retained;}
        public void Reconnect()=>Reconnects++;
        public void Dispose(){}
    }
}
