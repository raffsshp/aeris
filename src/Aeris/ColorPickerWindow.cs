using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Aeris;

internal sealed class ColorPickerWindow : Window {
    private readonly Slider[] channels=new Slider[3];
    private readonly TextBlock[] values=new TextBlock[3];
    private readonly Border preview=new(){Height=72,CornerRadius=new CornerRadius(10)};
    internal TextBox HexInput {get;}=new(){MaxLength=7,FontSize=17,Padding=new Thickness(10),Background=new SolidColorBrush(Color.FromRgb(35,50,56)),Foreground=Brushes.WhiteSmoke,CaretBrush=Brushes.White,BorderThickness=new Thickness(0)};
    private readonly TextBlock validation=new(){Foreground=new SolidColorBrush(Color.FromRgb(255,177,129)),MinHeight=22,FontSize=11};
    internal Button ApplyButton {get;}=new(){Content="Use color",IsDefault=true};
    public Color? Result {get;private set;}
    public Color SelectedColor=>Color.FromRgb((byte)channels[0].Value,(byte)channels[1].Value,(byte)channels[2].Value);
    private bool updating;

    public ColorPickerWindow(Window owner,Color initial){
        Owner=owner;Title="Aeris · Choose a color";Width=450;Height=520;ResizeMode=ResizeMode.NoResize;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Background=new SolidColorBrush(Color.FromRgb(12,18,22));Foreground=Brushes.WhiteSmoke;FontFamily=new FontFamily("Segoe UI");Resources.MergedDictionaries.Add(owner.Resources);ThemePalette.BindWindow(this);
        ThemePalette.Bind(HexInput,Control.BackgroundProperty,"InputBrush");ThemePalette.Bind(HexInput,Control.ForegroundProperty,"TextBrush");ThemePalette.Bind(HexInput,TextBox.CaretBrushProperty,"TextBrush");
        var body=new StackPanel{Margin=new Thickness(24)};Content=body;
        body.Children.Add(new TextBlock{Text="Choose a color",FontSize=24,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,14)});body.Children.Add(preview);
        var palette=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,12,0,12)};body.Children.Add(palette);
        foreach(var color in new[]{Colors.White,Color.FromRgb(133,227,187),Colors.Cyan,Colors.DeepSkyBlue,Colors.Blue,Colors.Magenta,Colors.Red,Colors.Orange}){
            var swatch=new Button{Width=36,Height=30,Background=new SolidColorBrush(color),Margin=new Thickness(0,0,10,0),ToolTip=$"#{color.R:X2}{color.G:X2}{color.B:X2}"};swatch.Click+=(_,_)=>SetColor(color);palette.Children.Add(swatch);
        }
        var initialValues=new[]{initial.R,initial.G,initial.B};var names=new[]{"Red","Green","Blue"};
        for(int i=0;i<3;i++){
            int channel=i;var row=new Grid{Margin=new Thickness(0,7,0,7)};row.ColumnDefinitions.Add(new(){Width=new GridLength(55)});row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=new GridLength(35)});
            row.Children.Add(new TextBlock{Text=names[i],VerticalAlignment=VerticalAlignment.Center});
            channels[i]=new Slider{Minimum=0,Maximum=255,TickFrequency=1,IsSnapToTickEnabled=true,Value=initialValues[i],VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(channels[i],1);row.Children.Add(channels[i]);
            values[i]=new TextBlock{Text=initialValues[i].ToString(),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(values[i],2);row.Children.Add(values[i]);
            channels[i].ValueChanged+=(_,_)=>{values[channel].Text=$"{channels[channel].Value:0}";if(!updating)UpdatePreview();};body.Children.Add(row);
        }
        HexInput.Margin=new Thickness(0,12,0,5);body.Children.Add(HexInput);body.Children.Add(validation);
        HexInput.TextChanged+=(_,_)=>{if(updating)return;try{var c=KeyboardPanel.ParseColor(HexInput.Text);SetColor(Color.FromRgb(c.R,c.G,c.B));}catch(FormatException){validation.Text="Enter six hexadecimal digits, for example #85E3BB.";ApplyButton.IsEnabled=false;}};
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};body.Children.Add(buttons);
        var cancel=new Button{Content="Cancel",Margin=new Thickness(0,0,10,0),IsCancel=true};buttons.Children.Add(cancel);ApplyButton.Click+=(_,_)=>{Result=SelectedColor;DialogResult=true;};buttons.Children.Add(ApplyButton);UpdatePreview();
    }
    private void SetColor(Color color){updating=true;try{channels[0].Value=color.R;channels[1].Value=color.G;channels[2].Value=color.B;}finally{updating=false;}UpdatePreview();}
    private void UpdatePreview(){var c=SelectedColor;preview.Background=new SolidColorBrush(c);updating=true;try{HexInput.Text=$"#{c.R:X2}{c.G:X2}{c.B:X2}";}finally{updating=false;}validation.Text="";ApplyButton.IsEnabled=true;}
}
