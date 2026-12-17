using Wpf = System.Windows;
using Controls = System.Windows.Controls;
using Input = System.Windows.Input;
using Media = System.Windows.Media;
using Effects = System.Windows.Media.Effects;

partial class Shell {
  MiniWindow mini;
  static string CurrentDelayLabel(Line line){
    if(line.Q.Failures>0)return "复核中";
    if(line.Q.DisplayMs<=0)return "延迟待测";
    return line.Q.Ready(DateTime.UtcNow)?$"{line.Q.DisplayMs} ms":"待复测";
  }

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
    mini.Refresh(ui,connected,status+(live is {Dead:false}?(pref.Global?" · 全局":" · 规则")+(live.TunOn?" · TUN":""):""),active,dRate,uRate);
    if(!mini.IsVisible)mini.Show();
  }

  sealed class MiniWindow : Wpf.Window {
    readonly Controls.Border capsule,shadowLayer,traffic,indicator;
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
      delayText=Label(11,Wpf.FontWeights.SemiBold);
      delayText.Margin=new Wpf.Thickness(8,0,0,0);
      downLabel=Label(11,Wpf.FontWeights.SemiBold,"↓ 实时");
      upLabel=Label(11,Wpf.FontWeights.SemiBold,"↑ 实时");
      downText=Label(12,Wpf.FontWeights.SemiBold);
      upText=Label(12,Wpf.FontWeights.SemiBold);
      downText.TextAlignment=upText.TextAlignment=Wpf.TextAlignment.Right;
      downText.TextTrimming=upText.TextTrimming=Wpf.TextTrimming.CharacterEllipsis;

      indicator=new Controls.Border{
        Width=7,Height=7,CornerRadius=new Wpf.CornerRadius(4),
        Margin=new Wpf.Thickness(0,0,6,0),VerticalAlignment=Wpf.VerticalAlignment.Center
      };
      var statusRow=new Controls.StackPanel{
        Orientation=Controls.Orientation.Horizontal,Children={indicator,statusText,delayText}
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
        BorderThickness=new Wpf.Thickness(1,0,0,0),
        Padding=new Wpf.Thickness(10,3,10,3),Margin=new Wpf.Thickness(10,0,0,0),Child=rates
      };
      var body=new Controls.Grid{Children={identity,traffic}};
      body.ColumnDefinitions.Add(new Controls.ColumnDefinition());
      body.ColumnDefinitions.Add(new Controls.ColumnDefinition{Width=new Wpf.GridLength(152)});
      Controls.Grid.SetColumn(traffic,1);

      capsule=new Controls.Border{
        Width=394,Height=64,CornerRadius=new Wpf.CornerRadius(17),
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
        traffic.BorderBrush=palette.Rim;
        nodeText.Foreground=downText.Foreground=upText.Foreground=palette.Text;
        downLabel.Foreground=palette.Down;
        upLabel.Foreground=palette.Up;
      }

      var connection=connected?palette.Fast:palette.Neutral;
      indicator.Background=connection;
      statusText.Foreground=connection;
      SetText(statusText,status);

      string name=active?.Name;
      bool hasName=!string.IsNullOrWhiteSpace(name);
      string node=hasName?name.Replace('\r',' ').Replace('\n',' '):ui.Private?"隐私模式":"暂无节点";
      SetText(nodeText,node);
      nodeText.ToolTip=hasName?node:null;

      int ms=active?.Q.DisplayMs??0;
      var delay=ms<=0||!active.Q.Ready(DateTime.UtcNow)?palette.Neutral:
        ms<=ui.Fast?palette.Fast:ms<=ui.Good?palette.Good:ms<=ui.Slow?palette.Slow:palette.High;
      delayText.Visibility=active==null?Wpf.Visibility.Collapsed:Wpf.Visibility.Visible;
      delayText.Foreground=delay;
      SetText(delayText,active==null?"":CurrentDelayLabel(active));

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
      public readonly Media.Brush Surface,Rim,Text,Down,Up;
      public readonly Media.Color Shadow;
      public readonly double ShadowOpacity;
      public readonly Media.Brush Neutral,Fast,Good,Slow,High;

      MiniPalette(bool dark){
        Surface=Solid(dark?0x292d29:0xfffdfa);
        Rim=Solid(dark?0x454e46:0xe5e1d8);
        Text=Solid(dark?0xf3f1e9:0x292d29);
        Down=Solid(dark?0xafd2bd:0x395b4e);
        Up=Neutral=Solid(dark?0xbac3ba:0x5c635c);
        Shadow=Rgb(dark?0x080908:0x51463b);
        ShadowOpacity=dark ? .55 : .24;
        Fast=Solid(dark?0xa7d4b6:0x36664e);
        Good=Solid(dark?0xb5cbd2:0x436472);
        Slow=Solid(dark?0xebc48d:0x79512e);
        High=Solid(dark?0xf3a7a4:0x92383f);
      }

      static Media.Brush Solid(int rgb){
        var brush=new Media.SolidColorBrush(Rgb(rgb));
        brush.Freeze();
        return brush;
      }

      static Media.Color Rgb(int rgb)=>Media.Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
    }
  }
}
