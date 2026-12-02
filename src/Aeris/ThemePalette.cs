using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Aeris;
internal static class ThemePalette {
    internal static bool SystemIsLight(){try{using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");return key?.GetValue("AppsUseLightTheme") is not int value || value!=0;}catch{return true;}}
    internal static bool IsLight(AppTheme theme,bool? systemLight=null)=>theme==AppTheme.Light || theme==AppTheme.System && (systemLight??SystemIsLight());
    internal static void Apply(Window window,AppTheme theme,bool? systemLight=null){
        bool light=IsLight(theme,systemLight);
        foreach(var (key,dark,bright) in new[]{
            ("BackgroundBrush","#0C1216","#F1F5F3"),("TextBrush","#EEF4F3","#172B25"),
            ("SurfaceBrush","#152025","#FFFFFF"),("SurfaceAltBrush","#111B20","#E6EEEA"),
            ("InputBrush","#233238","#E2ECE6"),("ButtonBrush","#1B272C","#E2ECE6"),
            ("BorderBrush","#263337","#C3D4CB"),("Muted","#869796","#526B60"),
            ("Mint","#85E3BB","#126548"),("SelectedTextBrush","#0D2019","#FFFFFF"),
            ("SelectedBrush","#203D32","#D5EBDF"),("ErrorBrush","#FFB181","#9E3E0D")
        })window.Resources[key]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(light?bright:dark));
    }
    internal static Brush Get(FrameworkElement element,string key)=>(Brush)element.FindResource(key);
    internal static void Bind(FrameworkElement element,DependencyProperty property,string key)=>element.SetResourceReference(property,key);
    internal static void BindWindow(Window window){Bind(window,Window.BackgroundProperty,"BackgroundBrush");Bind(window,Window.ForegroundProperty,"TextBrush");}
}
