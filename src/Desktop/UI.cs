using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shape=System.Windows.Shapes.Path;
using static Watcher.Desktop.Tone;

namespace Watcher.Desktop;

internal enum Tone { Normal, Bad, Warn, Muted, Blue, Purple }

internal static class UI
{
    internal const string Templates="""
    <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
      <Style TargetType="Button">
        <Setter Property="Background" Value="Transparent"/>
        <Setter Property="BorderBrush" Value="Transparent"/>
        <Setter Property="Cursor" Value="Hand"/>
        <Setter Property="Template">
          <Setter.Value><ControlTemplate TargetType="Button">
            <Border x:Name="frame" BorderThickness="1" CornerRadius="8" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" Padding="{TemplateBinding Padding}">
              <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="frame" Property="BorderBrush" Value="#85B7B4"/></Trigger>
              <Trigger Property="IsPressed" Value="True"><Setter TargetName="frame" Property="Opacity" Value="0.68"/></Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="frame" Property="BorderBrush" Value="#119A8F"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value>
        </Setter>
      </Style>
    </ResourceDictionary>
    """;
    internal const string Ink="#172739", Slate="#55677C", Hint="#68798E", LineColor="#E0E7EF", Accent="#007E73",
        Soft="#E3F6F0", Pale="#F4F7FA", White="#FFFFFF";
    internal static string ColorOf(Tone tone)=>tone switch { Normal=>Accent, Bad=>"#BD444C", Warn=>"#9F5D0A",
        Blue=>"#336BC4", Purple=>"#7452BD", _=>Slate };
    internal static string Tint(Tone tone)=>tone switch {Normal=>Soft,Bad=>"#FDECEE",Warn=>"#FFF3DE",
        Blue=>"#EAF1FE",Purple=>"#F2EDFD",_=>"#EDF1F6"};
    static readonly Dictionary<string,Brush> brushes=new();
    internal static Brush B(string color) {
        if(!brushes.TryGetValue(color,out Brush? brush)) {
            brush=(Brush)new BrushConverter().ConvertFromString(color)!; brush.Freeze(); brushes.Add(color,brush);
        }
        return brush;
    }
    internal static Thickness M(double a=0,double b=0,double c=0,double d=0)=>new(a,b,c,d);
    internal static TextBlock Txt(string value,double size=14,string color=Ink,bool bold=false,Thickness margin=default) =>
        new(){Text=value,FontSize=size,Foreground=B(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
              VerticalAlignment=VerticalAlignment.Center,Margin=margin,TextTrimming=TextTrimming.CharacterEllipsis};
    internal static StackPanel Row(params UIElement[] kids) {
        var p=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        foreach(var k in kids)p.Children.Add(k);return p;
    }
    internal static StackPanel Col(params UIElement[] kids) {
        var p=new StackPanel{VerticalAlignment=VerticalAlignment.Center};foreach(var k in kids)p.Children.Add(k);return p;
    }
    internal static Border Box(UIElement? kid,string fill=White,double radius=13,Thickness pad=default,string? stroke=null,Thickness margin=default)=>
        new(){Child=kid,Background=B(fill),CornerRadius=new(radius),Padding=pad,BorderBrush=B(stroke??"Transparent"),
              BorderThickness=new(stroke==null?0:1),Margin=margin};
    internal static Grid GridOf(string rows,string cols) {
        static GridLength Size(string token)=>token switch {"a"=>GridLength.Auto, _ when token.EndsWith("*")=>
            new GridLength(token=="*"?1:double.Parse(token[..^1],CultureInfo.InvariantCulture),GridUnitType.Star),
            _=>new GridLength(double.Parse(token,CultureInfo.InvariantCulture))};
        var g=new Grid();foreach(var x in rows.Split(' '))g.RowDefinitions.Add(new RowDefinition{Height=Size(x)});
        foreach(var x in cols.Split(' '))g.ColumnDefinitions.Add(new ColumnDefinition{Width=Size(x)});return g;
    }
    internal static void Put(this Grid parent,UIElement child,int row=0,int col=0,int span=1) {
        Grid.SetRow(child,row); Grid.SetColumn(child,col);Grid.SetColumnSpan(child,span);parent.Children.Add(child);
    }
    internal static Border Dot(Tone t,double size=7) {
        var b=Box(null,ColorOf(t),99); b.Width=b.Height=size;b.VerticalAlignment=VerticalAlignment.Center;return b;
    }
    internal static Border Tag(string name,Tone tone) {
        var b=Box(Row(Dot(tone,6),Txt(name,12,ColorOf(tone),true,M(6))),Tint(tone),15,M(10,4,10,4));
        b.HorizontalAlignment=HorizontalAlignment.Right;b.VerticalAlignment=VerticalAlignment.Center;return b;
    }
    internal static Button Btn(UIElement child,Action action,string? tip=null,string fill="Transparent",string? stroke=null,Thickness? padding=null) {
        var b=new Button{Content=child,Padding=padding??M(11,7,11,7),VerticalAlignment=VerticalAlignment.Center,
            HorizontalContentAlignment=HorizontalAlignment.Center,Background=B(fill),BorderBrush=B(stroke??"Transparent")};
        b.Click+=(_,_)=>action();
        if (tip!=null) { b.ToolTip=tip;System.Windows.Automation.AutomationProperties.SetName(b,tip); }
        return b;
    }
    internal static Button Cmd(string icon,string caption,Action action,bool primary=false,string? tip=null) {
        var color=primary?White:Slate;
        return Btn(Row(Icon(icon,16,color),Txt(caption,13,color,true,M(7))),action,tip??caption,
            primary?Accent:White,primary?Accent:LineColor,M(13,8,13,8));
    }
    internal static FrameworkElement Icon(string key,double size=20,string color=Slate,double weight=1.75) {
        string d=key switch {
            "dashboard"=>"M3,3H10V10H3Z M14,3H21V10H14Z M3,14H10V21H3Z M14,14H21V21H14Z",
            "events"=>"M8,4H20V20H4V4H8 M8,8H16 M8,12H16 M8,16H13",
            "report"=>"M9,3H4V21H20V8L15,3H9 M14,3V9H20 M8,13H16 M8,17H14",
            "refresh"=>"M20,11A8,8 0 0 0 6,6L3,9 M3,4V9H8 M4,13A8,8 0 0 0 18,18L21,15 M21,20V15H16",
            "folder"=>"M2.5,6Q2.5,4 4.5,4H9L12,7H20Q22,7 22,9V18Q22,20 20,20H4Q2,20 2,18Z M3,10H21",
            "check"=>"M5,12L10,17L19,7",
            "alert"=>"M12,5V13 M12,18V18.3",
            "pulse"=>"M2,12H7L10,4L14,20L17,12H22",
            "db"=>"M4,6A8,3 0 1 1 20,6A8,3 0 1 1 4,6 M4,6V18A8,3 0 0 0 20,18V6 M4,12A8,3 0 0 0 20,12",
            "docker"=>"M12,2L21,7V17L12,22L3,17V7Z M3,7L12,12L21,7 M12,12V22 M7.5,4.5L16.5,9.5",
            "clock"=>"M21,12A9,9 0 1 1 3,12A9,9 0 1 1 21,12 M12,7V12L15.5,14",

            "globe"=>"M21,12A9,9 0 1 1 3,12A9,9 0 1 1 21,12 M3,12H21 M12,3C6,8 6,16 12,21C18,16 18,8 12,3",
            "monitor"=>"M4,4H20Q22,4 22,6V15Q22,17 20,17H4Q2,17 2,15V6Q2,4 4,4 M8,21H16 M12,17V21",
            "network"=>"M9,3H15V9H9Z M2,16H8V21H2Z M16,16H22V21H16Z M12,9V12.5 M5,16V12.5H19V16",
            "queue"=>"M8,5H21 M8,12H21 M8,19H21 M3,5H3.4 M3,12H3.4 M3,19H3.4",
            "terminal"=>"M4,5L11,12L4,19 M12,19H21",
            "next"=>"M5,12H19 M13,6L19,12L13,18",
            "external"=>"M13,3H21V11 M21,3L11,13 M10,5H4V20H19V14",
            "copy"=>"M8,8H20V21H8Z M4,16V3H16",
            "save"=>"M12,2V15 M7,10L12,15L17,10 M3,16V21H21V16",
            "logo"=>"M2,17L6,7L11,16L16,5L22,17",
            _=>"M5,12H19"
        };
        var path=new Shape{Data=Geometry.Parse(d),Stroke=B(color),StrokeThickness=weight,StrokeLineJoin=PenLineJoin.Round,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
        var canvas=new Canvas{Width=24,Height=24};canvas.Children.Add(path);
        return new Viewbox{Width=size,Height=size,Child=canvas,VerticalAlignment=VerticalAlignment.Center};
    }
    internal static Border Logo(double size) {
        var box=Box(Icon("logo",size*.78,White,2.7),Accent,size*.28);
        box.Width=box.Height=size;
        box.Background=new LinearGradientBrush(Color.FromRgb(19,178,154),Color.FromRgb(0,106,106),45);
        return box;
    }
    internal static BitmapSource LogoImage() {
        var logo=Logo(128);logo.Measure(new Size(128,128));logo.Arrange(new Rect(0,0,128,128));
        var b=new RenderTargetBitmap(128,128,96,96,PixelFormats.Pbgra32);b.Render(logo);b.Freeze();return b;
    }
    internal static void CreateIcon() {
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(LogoImage()));
        using var data=new MemoryStream();enc.Save(data);
        using var output=new BinaryWriter(File.Create("Watcher.ico"));
        output.Write(new byte[]{0,0,1,0,1,0,128,128,0,0,1,0,32,0});
        output.Write((int)data.Length);output.Write(22);output.Write(data.ToArray());
    }
}
