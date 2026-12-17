using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;
using Button=System.Windows.Controls.Button;
using Color=System.Windows.Media.Color;

// Startup notices also need a surface when WebView2 is unavailable.
static class AppNotice{
 public static bool Show(string title,string message,Window owner=null,string theme="system",bool allowRetry=false){
  bool dark=theme=="dark";
  if(theme=="system"){
   try{
    dark=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;
   }catch(System.Security.SecurityException){}catch(UnauthorizedAccessException){}
  }

  var surface=Brush(dark?0x302a3d:0xffffff);
  var text=Brush(dark?0xfaf6ff:0x292d29);
  var muted=Brush(dark?0xcec5db:0x5c635c);
  var accent=Brush(dark?0xc4a3ff:0x395b4e);
  var dialog=new Window{
   Title="HiProx · "+title,Width=460,SizeToContent=SizeToContent.Height,
   WindowStyle=WindowStyle.None,AllowsTransparency=true,ResizeMode=ResizeMode.NoResize,
   Background=Brushes.Transparent,ShowInTaskbar=owner==null,
   WindowStartupLocation=owner==null?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner
  };
  if(owner!=null)dialog.Owner=owner;

  var brand=new TextBlock{Text="HiProx",Foreground=accent,FontSize=13,FontWeight=FontWeights.SemiBold};
  var heading=new TextBlock{Text=title,Foreground=text,FontSize=22,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,0),TextWrapping=TextWrapping.Wrap};
  var body=new TextBlock{Text=message,Foreground=muted,FontSize=14,LineHeight=22,Margin=new Thickness(0,10,0,22),TextWrapping=TextWrapping.Wrap};
  var ok=new Button{
   Content="知道了",Padding=new Thickness(20,8,20,8),MinWidth=84,IsDefault=true,IsCancel=true,
   HorizontalAlignment=System.Windows.HorizontalAlignment.Right,Background=accent,
   Foreground=dark?surface:Brushes.White,BorderThickness=new Thickness(0),
   Template=RoundedButton()
  };
  ok.Click+=(_,_)=>dialog.Close();
  bool retry=false;
  var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Children={ok}};
  if(allowRetry){
   ok.Content="关闭";
   var again=new Button{Content="重新启动",Margin=new Thickness(10,0,0,0),Padding=ok.Padding,
    Background=accent,Foreground=ok.Foreground,Template=RoundedButton()};
   again.Click+=(_,_)=>{retry=true;dialog.Close();};
   actions.Children.Add(again);
  }
  var content=new StackPanel{Children={brand,heading,body,actions}};
  KeyboardNavigation.SetTabNavigation(content,KeyboardNavigationMode.Cycle);
  dialog.Content=new Border{
   CornerRadius=new CornerRadius(24),Padding=new Thickness(24),Margin=new Thickness(20),
   Background=surface,BorderBrush=Brush(dark?0x514961:0xe5e4db),BorderThickness=new Thickness(1),
   Effect=new DropShadowEffect{BlurRadius=24,ShadowDepth=4,Opacity=.22},Child=content
  };
  dialog.Loaded+=(_,_)=>ok.Focus();
  dialog.ShowDialog();return retry;
 }

 static SolidColorBrush Brush(int rgb)=>new(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));

 static ControlTemplate RoundedButton(){
  var border=new FrameworkElementFactory(typeof(Border));
  border.SetValue(Border.CornerRadiusProperty,new CornerRadius(14));
  border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
  border.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
  var label=new FrameworkElementFactory(typeof(ContentPresenter));
  label.SetValue(FrameworkElement.HorizontalAlignmentProperty,System.Windows.HorizontalAlignment.Center);
  border.AppendChild(label);
  var template=new ControlTemplate(typeof(Button)){VisualTree=border};
  var pressed=new Trigger{Property=Button.IsPressedProperty,Value=true};
  pressed.Setters.Add(new Setter(UIElement.OpacityProperty,.78));
  template.Triggers.Add(pressed);
  return template;
 }
}
