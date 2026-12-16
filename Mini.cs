using Wpf = System.Windows;
using Controls = System.Windows.Controls;
using Input = System.Windows.Input;
using Media = System.Windows.Media;
using Effects = System.Windows.Media.Effects;

partial class Shell {
  MiniWindow mini;

  void UpdateMini(bool connected,string status){
    var ui=pref.Ui;
    if(!ui.Mini||ui.HideFull&&Fullscreen()){
      mini?.Hide();
      return;
    }

    if(mini==null){
      mini=new MiniWindow(Open);
      mini.Closing+=(_,e)=>{
        if(quitting)return;
        e.Cancel=true;
        pref.Ui.Mini=false;
        mini.Hide();
      };
    }

    var active=!ui.Private&&live is {Dead:false} ? live.Routes.FirstOrDefault()?.Active : null;
    mini.Refresh(ui,connected,status,active,dRate,uRate);
    if(!mini.IsVisible)mini.Show();
  }

  sealed class MiniWindow : Wpf.Window {
    readonly Controls.Border capsule,shadowLayer,traffic,indicator,delayBadge;
    readonly Controls.TextBlock statusText,nodeText,delayText,downLabel,upLabel,downText,upText;
    readonly Effects.DropShadowEffect shadow=new(){BlurRadius=12,ShadowDepth=3,Direction=270};
    MiniPalette palette;
    Wpf.Point? dragStart;

    public MiniWindow(Action open){
      Title="HiProx · 迷你窗";
      WindowStyle=Wpf.WindowStyle.None;
      AllowsTransparency=true;
      Background=Media.Brushes.Transparent;
      ShowActivated=false;
      ShowInTaskbar=false;
      ResizeMode=Wpf.ResizeMode.NoResize;
      Topmost=true;
      SizeToContent=Wpf.SizeToContent.WidthAndHeight;
      UseLayoutRounding=true;
      SnapsToDevicePixels=true;
      FontFamily=new Media.FontFamily("Segoe UI");

      statusText=Label(11,Wpf.FontWeights.SemiBold);
      nodeText=Label(14,Wpf.FontWeights.SemiBold);
      nodeText.Margin=new Wpf.Thickness(0,3,0,0);
      nodeText.TextTrimming=Wpf.TextTrimming.CharacterEllipsis;
      delayText=Label(10,Wpf.FontWeights.SemiBold);
      downLabel=Label(11,Wpf.FontWeights.SemiBold,"↓ 下行");
      upLabel=Label(11,Wpf.FontWeights.SemiBold,"↑ 上行");
      downText=Label(12,Wpf.FontWeights.SemiBold);
      upText=Label(12,Wpf.FontWeights.SemiBold);
      downText.TextAlignment=upText.TextAlignment=Wpf.TextAlignment.Right;
      downText.TextTrimming=upText.TextTrimming=Wpf.TextTrimming.CharacterEllipsis;

      indicator=new Controls.Border{
        Width=12,Height=12,CornerRadius=new Wpf.CornerRadius(6),
        Margin=new Wpf.Thickness(0,0,6,0),VerticalAlignment=Wpf.VerticalAlignment.Center,
        BorderThickness=new Wpf.Thickness(3)
      };
      delayBadge=new Controls.Border{
        CornerRadius=new Wpf.CornerRadius(9),MinHeight=18,Padding=new Wpf.Thickness(7,0,7,0),
        Margin=new Wpf.Thickness(9,0,0,0),Child=delayText
      };
      var statusRow=new Controls.StackPanel{
        Orientation=Controls.Orientation.Horizontal,Children={indicator,statusText,delayBadge}
      };
      var identity=new Controls.StackPanel{
        VerticalAlignment=Wpf.VerticalAlignment.Center,Children={statusRow,nodeText}
      };

      var rates=new Controls.Grid{VerticalAlignment=Wpf.VerticalAlignment.Center};
      rates.ColumnDefinitions.Add(new Controls.ColumnDefinition{Width=Wpf.GridLength.Auto});
      rates.ColumnDefinitions.Add(new Controls.ColumnDefinition());
      rates.RowDefinitions.Add(new Controls.RowDefinition{Height=new Wpf.GridLength(18)});
      rates.RowDefinitions.Add(new Controls.RowDefinition{Height=new Wpf.GridLength(18)});
      Controls.Grid.SetRow(upLabel,1);
      Controls.Grid.SetRow(upText,1);
      Controls.Grid.SetColumn(downText,1);
      Controls.Grid.SetColumn(upText,1);
      rates.Children.Add(downLabel);
      rates.Children.Add(upLabel);
      rates.Children.Add(downText);
      rates.Children.Add(upText);
      traffic=new Controls.Border{
        CornerRadius=new Wpf.CornerRadius(22),BorderThickness=new Wpf.Thickness(1),
        Padding=new Wpf.Thickness(10,3,10,3),Margin=new Wpf.Thickness(10,0,0,0),Child=rates
      };
      var body=new Controls.Grid{Children={identity,traffic}};
      body.ColumnDefinitions.Add(new Controls.ColumnDefinition());
      body.ColumnDefinitions.Add(new Controls.ColumnDefinition{Width=new Wpf.GridLength(152)});
      Controls.Grid.SetColumn(traffic,1);

      capsule=new Controls.Border{
        Width=394,Height=64,CornerRadius=new Wpf.CornerRadius(32),
        Padding=new Wpf.Thickness(17,8,9,8),BorderThickness=new Wpf.Thickness(1),Child=body
      };
      // Shadow only the silhouette so the text is drawn independently.
      shadowLayer=new Controls.Border{
        CornerRadius=capsule.CornerRadius,IsHitTestVisible=false,Effect=shadow
      };
      Content=new Controls.Grid{
        Margin=new Wpf.Thickness(10,8,10,12),Children={shadowLayer,capsule}
      };

      capsule.MouseLeftButtonDown+=(_,e)=>{
        if(e.ClickCount==2){
          open();
        }else if(capsule.CaptureMouse()){
          dragStart=e.GetPosition(capsule);
        }
        e.Handled=true;
      };
      capsule.MouseMove+=(_,e)=>{
        if(dragStart is not { } start||e.LeftButton!=Input.MouseButtonState.Pressed)return;
        var delta=e.GetPosition(capsule)-start;
        if(Math.Abs(delta.X)<Wpf.SystemParameters.MinimumHorizontalDragDistance&&
           Math.Abs(delta.Y)<Wpf.SystemParameters.MinimumVerticalDragDistance)return;
        capsule.ReleaseMouseCapture();
        DragMove();
      };
      capsule.MouseLeftButtonUp+=(_,_)=>capsule.ReleaseMouseCapture();
      capsule.LostMouseCapture+=(_,_)=>dragStart=null;
    }

    public void Refresh(DesktopPrefs ui,bool connected,string status,Line active,string down,string up){
      var nextPalette=UseDark(ui.Theme)?MiniPalette.Dark:MiniPalette.Light;
      if(palette!=nextPalette){
        palette=nextPalette;
        capsule.Background=shadowLayer.Background=palette.Surface;
        capsule.BorderBrush=palette.Rim;
        shadow.Color=palette.Shadow;
        shadow.Opacity=palette.ShadowOpacity;
        traffic.Background=palette.Inset;
        traffic.BorderBrush=palette.InsetRim;
        nodeText.Foreground=downText.Foreground=upText.Foreground=palette.Text;
        downLabel.Foreground=palette.Down;
        upLabel.Foreground=palette.Up;
      }

      var connection=connected?palette.Fast:palette.Neutral;
      indicator.BorderBrush=connection.Fill;
      indicator.Background=connection.Ink;
      statusText.Foreground=connection.Ink;
      SetText(statusText,status);

      string name=active?.Name;
      bool hasName=!string.IsNullOrWhiteSpace(name);
      string node=hasName?name.Replace('\r',' ').Replace('\n',' '):ui.Private?"隐私模式":"暂无节点";
      SetText(nodeText,node);
      nodeText.ToolTip=hasName?node:null;

      int ms=active?.Q.DisplayMs??0;
      var delay=ms<=0?palette.Neutral:
        ms<=ui.Fast?palette.Fast:ms<=ui.Good?palette.Good:ms<=ui.Slow?palette.Slow:palette.High;
      delayBadge.Visibility=active==null?Wpf.Visibility.Collapsed:Wpf.Visibility.Visible;
      delayBadge.Background=delay.Fill;
      delayText.Foreground=delay.Ink;
      SetText(delayText,active==null?"":ms>0?$"{ms} ms":"待测");

      SetText(downText,down);
      SetText(upText,up);
    }

    static Controls.TextBlock Label(double size,Wpf.FontWeight weight,string text="")=>new(){
      Text=text,FontSize=size,FontWeight=weight,VerticalAlignment=Wpf.VerticalAlignment.Center,
      TextWrapping=Wpf.TextWrapping.NoWrap
    };

    static void SetText(Controls.TextBlock label,string value){
      if(label.Text!=value)label.Text=value;
    }

    static bool UseDark(string theme){
      if(theme=="light")return false;
      if(theme=="dark")return true;
      try{
        return Microsoft.Win32.Registry.GetValue(
          @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
          "AppsUseLightTheme",1) is 0;
      }catch(System.Security.SecurityException){
        return false;
      }catch(UnauthorizedAccessException){
        return false;
      }
    }

    sealed class MiniPalette {
      public static readonly MiniPalette Light=new(false),Dark=new(true);
      public readonly Media.Brush Surface,Rim,Inset,InsetRim,Text,Down,Up;
      public readonly Media.Color Shadow;
      public readonly double ShadowOpacity;
      public readonly (Media.Brush Ink,Media.Brush Fill) Neutral,Fast,Good,Slow,High;

      MiniPalette(bool dark){
        Surface=Gradient(dark?0x302f2c:0xfffdf7,dark?0x232522:0xefe9dd);
        Rim=Gradient(dark?0x54534d:0xffffff,dark?0x171916:0xdad1c0);
        Inset=Gradient(dark?0x252623:0xeee7da,dark?0x2d2f2a:0xfbf7ee);
        InsetRim=Gradient(dark?0x1c1e1a:0xe1d8ca,dark?0x42443b:0xfffdf7);
        Text=Solid(dark?0xf4efe4:0x282b25);
        Down=Solid(dark?0xa5d8c7:0x376858);
        Up=Solid(dark?0xcac5ec:0x5c527b);
        Shadow=Rgb(dark?0x080908:0x51463b);
        ShadowOpacity=dark ? .55 : .24;
        Neutral=Tone(dark,0x5e5c53,0xe5e0d5,0xd2ccc0,0x40413a);
        Fast=Tone(dark,0x25634a,0xdcebdc,0xa7dfbe,0x284436);
        Good=Tone(dark,0x285e77,0xddebf2,0xb3d9f2,0x263e4d);
        Slow=Tone(dark,0x795117,0xf4e6c9,0xffd497,0x483824);
        High=Tone(dark,0x883f3c,0xf3ddda,0xffbcb4,0x512f2e);
      }

      static (Media.Brush Ink,Media.Brush Fill) Tone(bool dark,int ink,int fill,int darkInk,int darkFill)=>
        (Solid(dark?darkInk:ink),Solid(dark?darkFill:fill));

      static Media.Brush Solid(int rgb){
        var brush=new Media.SolidColorBrush(Rgb(rgb));
        brush.Freeze();
        return brush;
      }

      static Media.Brush Gradient(int top,int bottom){
        var brush=new Media.LinearGradientBrush(Rgb(top),Rgb(bottom),90);
        brush.Freeze();
        return brush;
      }

      static Media.Color Rgb(int rgb)=>Media.Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
    }
  }
}
