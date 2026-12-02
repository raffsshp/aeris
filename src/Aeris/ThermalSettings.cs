using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Aeris;
public record CurvePoint(int Temperature,int Demand);
public record CurveDefinition(CurvePoint[] Points){
    public CurveDefinition Validated(){
        if(Points is null || Points.Length is <2 or >12)throw new ArgumentException("Each curve requires 2 to 12 points.");
        int previousT=0,previousDemand=0;
        foreach(var p in Points){if(p is null || p.Temperature is <30 or >90 || p.Demand is <30 or >100 || p.Temperature<=previousT || p.Demand<previousDemand)throw new ArgumentException("Temperatures must increase between 30 and 90 °C; demand must be 30 to 100% and must not decrease.");previousT=p.Temperature;previousDemand=p.Demand;}
        if(Points[^1].Demand!=100)throw new ArgumentException("The final point must reach 100% by 90 °C.");
        return new(Points.Select(p=>p with{}).ToArray());
    }
    public int Demand(double temperature){
        if(!double.IsFinite(temperature))throw new ArgumentOutOfRangeException(nameof(temperature));
        if(temperature<=Points[0].Temperature)return Points[0].Demand;
        for(int i=1;i<Points.Length;i++)if(temperature<=Points[i].Temperature){var a=Points[i-1];var b=Points[i];return (int)Math.Ceiling(a.Demand+(temperature-a.Temperature)/(b.Temperature-a.Temperature)*(b.Demand-a.Demand));}
        return 100;
    }
}
public record ThermalSettings(CurveDefinition Auto,CurveDefinition Turbo,int TurboMaximumAt=75,int TurboHysteresis=3,int FirmwareBelow=45){
    public static ThermalSettings Default=>new(new(new[]{new CurvePoint(40,30),new(50,40),new(60,55),new(70,70),new(80,90),new(85,100)}),new(new[]{new CurvePoint(40,40),new(50,50),new(60,65),new(65,75),new(70,85),new(75,100)}));
    public ThermalSettings Validated(){if(TurboMaximumAt is <60 or >85 || TurboHysteresis is <2 or >10 || FirmwareBelow is <30 or >50)throw new ArgumentException("Turbo maximum: 60–85 °C; hysteresis: 2–10 °C; BIOS idle threshold: 30–50 °C.");var turbo=Turbo.Validated();if(turbo.Points[^1].Temperature!=TurboMaximumAt)throw new ArgumentException("The final Turbo point must match its maximum temperature threshold.");return this with{Auto=Auto.Validated(),Turbo=turbo};}
    public static ThermalSettings Load(){try{return (JsonSerializer.Deserialize<ThermalSettings>(File.ReadAllText(Path.Combine(Storage.DirectoryPath,"thermal-curves.json")))??Default).Validated();}catch{return Default;}}
    public void Save()=>Storage.Write(Path.Combine(Storage.DirectoryPath,"thermal-curves.json"),Validated());
}
