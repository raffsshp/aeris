using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Aeris;
internal sealed class CurveEditorWindow : Window {
    private readonly List<(TextBox Temperature,TextBox Demand)> autoRows=new(),turboRows=new();
    private readonly TextBox turboAt=new(),hysteresis=new();
    private readonly TextBlock error=new(){Foreground=new SolidColorBrush(Color.FromRgb(255,177,129)),TextWrapping=TextWrapping.Wrap,MinHeight=28};
    internal Button ApplyButton {get;}
    public ThermalSettings? Result {get;private set;}
    public CurveEditorWindow(Window owner,ThermalSettings settings){
        Owner=owner;Title="Aeris · Fan curves";Width=760;Height=700;MinWidth=700;MinHeight=680;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=new SolidColorBrush(Color.FromRgb(12,18,22));Foreground=Brushes.WhiteSmoke;FontFamily=new FontFamily("Segoe UI");Resources.MergedDictionaries.Add(owner.Resources);ThemePalette.BindWindow(this);
        var body=new StackPanel{Margin=new Thickness(26)};Content=body;
        body.Children.Add(new TextBlock{Text="Fan curves",FontSize=24,FontWeight=FontWeights.SemiBold});
        body.Children.Add(new TextBlock{Text="The highest selected temperature controls both fans. Boost 0–100 is additional firmware boost, not RPM.",TextWrapping=TextWrapping.Wrap,Foreground=Muted,Margin=new Thickness(0,8,0,18)});
        var columns=new Grid();columns.ColumnDefinitions.Add(new());columns.ColumnDefinitions.Add(new(){Width=new GridLength(24)});columns.ColumnDefinitions.Add(new());body.Children.Add(columns);
        var left=MakeCurve("Auto · balanced",settings.Auto,autoRows,ThermalSettings.Default.Auto.Points.Length);var right=MakeCurve("Turbo · performance",settings.Turbo,turboRows,ThermalSettings.Default.Turbo.Points.Length);columns.Children.Add(left);Grid.SetColumn(right,2);columns.Children.Add(right);
        var tuning=new UniformGrid{Columns=2,Margin=new Thickness(0,18,0,10)};body.Children.Add(tuning);
        tuning.Children.Add(Setting("Turbo maximum threshold · °C",turboAt,settings.TurboMaximumAt));tuning.Children.Add(Setting("Turbo hysteresis · °C",hysteresis,settings.TurboHysteresis));
        body.Children.Add(new TextBlock{Text="Boost 0 restores BIOS baseline cooling. Positive values request extra boost; 30 does not mean 30% RPM. Reductions use the main-window delay. Turbo maximum is a separate threshold.",Foreground=Muted,TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new Thickness(0,3,0,12)});body.Children.Add(error);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};body.Children.Add(buttons);
        var defaults=new Button{Content="Restore defaults",Margin=new Thickness(0,0,10,0)};defaults.Click+=(_,_)=>{Fill(autoRows,ThermalSettings.Default.Auto);Fill(turboRows,ThermalSettings.Default.Turbo);turboAt.Text="75";hysteresis.Text="3";};buttons.Children.Add(defaults);
        var cancel=new Button{Content="Cancel",Margin=new Thickness(0,0,10,0)};cancel.Click+=(_,_)=>Close();buttons.Children.Add(cancel);
        var apply=ApplyButton=new Button{Content="Apply curves",Background=new SolidColorBrush(Color.FromRgb(133,227,187)),Foreground=new SolidColorBrush(Color.FromRgb(13,32,25))};apply.Click+=(_,_)=>{try{Result=ReadSettings();DialogResult=true;}catch(Exception e){error.Text=e.Message;}};buttons.Children.Add(apply);
    }
    private static Brush Muted=>ThemePalette.Get(System.Windows.Application.Current.MainWindow,"Muted");
    private static void StyleInput(TextBox box){ThemePalette.Bind(box,Control.BackgroundProperty,"InputBrush");ThemePalette.Bind(box,Control.ForegroundProperty,"TextBrush");ThemePalette.Bind(box,TextBox.CaretBrushProperty,"TextBrush");box.BorderThickness=new Thickness(0);box.Padding=new Thickness(8,5,8,5);box.FontSize=14;}
    private static FrameworkElement Setting(string label,TextBox box,int value){var panel=new StackPanel{Margin=new Thickness(0,0,10,0)};panel.Children.Add(new TextBlock{Text=label,Foreground=Muted,FontSize=10,Margin=new Thickness(0,0,0,7)});StyleInput(box);box.Text=value.ToString();panel.Children.Add(box);return panel;}
    private static StackPanel MakeCurve(string label,CurveDefinition curve,List<(TextBox Temperature,TextBox Demand)> rows,int minimumRows){
        var panel=new StackPanel();panel.Children.Add(new TextBlock{Text=label,FontSize=17,Margin=new Thickness(0,0,0,10)});
        panel.Children.Add(new TextBlock{Text="TEMPERATURE · °C                    BOOST · 0–100",Foreground=Muted,FontSize=10,Margin=new Thickness(0,0,0,8)});
        foreach(int index in Enumerable.Range(0,Math.Max(curve.Points.Length,minimumRows))){var p=index<curve.Points.Length?curve.Points[index]:null;var row=new Grid{Margin=new Thickness(0,0,0,7)};row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=new GridLength(12)});row.ColumnDefinitions.Add(new());var t=new TextBox{Text=p?.Temperature.ToString()??""};var d=new TextBox{Text=p?.Demand.ToString()??""};StyleInput(t);StyleInput(d);row.Children.Add(t);Grid.SetColumn(d,2);row.Children.Add(d);rows.Add((t,d));panel.Children.Add(row);}return panel;
    }
    private static void Fill(List<(TextBox Temperature,TextBox Demand)> rows,CurveDefinition curve){for(int i=0;i<rows.Count;i++){var p=curve.Points[Math.Min(i,curve.Points.Length-1)];if(i<curve.Points.Length){rows[i].Temperature.Text=p?.Temperature.ToString()??"";rows[i].Demand.Text=p?.Demand.ToString()??"";}else{rows[i].Temperature.Text="";rows[i].Demand.Text="";}}}
    internal ThermalSettings ReadSettings()=>new ThermalSettings(new(autoRows.Where(r=>!string.IsNullOrWhiteSpace(r.Temperature.Text) || !string.IsNullOrWhiteSpace(r.Demand.Text)).Select(r=>new CurvePoint(int.Parse(r.Temperature.Text),int.Parse(r.Demand.Text))).ToArray()),new(turboRows.Where(r=>!string.IsNullOrWhiteSpace(r.Temperature.Text) || !string.IsNullOrWhiteSpace(r.Demand.Text)).Select(r=>new CurvePoint(int.Parse(r.Temperature.Text),int.Parse(r.Demand.Text))).ToArray()),int.Parse(turboAt.Text),int.Parse(hysteresis.Text),BoostSchemaVersion:2).Validated();
}
