#nullable enable

using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

internal sealed class SetupWindow : Window
{
    private static readonly Brush Ivory = Paint(0xFAF7F0);
    private static readonly Brush Paper = Paint(0xFFFDF8);
    private static readonly Brush Ink = Paint(0x24342B);
    private static readonly Brush Muted = Paint(0x56655A);
    private static readonly Brush Edge = Paint(0xDCDDD0);
    private static readonly Brush Pine = Paint(0x205441);
    private static readonly Brush SoftGreen = Paint(0xEAF1E8);
    private static readonly Brush ErrorInk = Paint(0x8F372E);
    private static readonly Brush ErrorPaper = Paint(0xFBEDE8);

    private readonly bool _upgrading;
    private readonly string _operation;
    private readonly Func<string, string> _validate;
    private readonly Func<string, bool, bool, bool, bool, IProgress<string>, CancellationToken, Task> _install;
    private readonly TextBlock _heading;
    private readonly TextBlock _description;
    private readonly StackPanel _form;
    private readonly TextBox _directory;
    private readonly CheckBox _desktop = Option("创建桌面快捷方式", true);
    private readonly CheckBox _startMenu = Option("创建开始菜单快捷方式", true);
    private readonly CheckBox _autostart = Option("登录 Windows 时自动启动", false);
    private readonly CheckBox _launch = Option("安装完成后启动 HiProx", true);
    private readonly Border _status;
    private readonly TextBlock _statusTitle;
    private readonly TextBlock _statusMessage;
    private readonly ProgressBar _progressBar;
    private readonly Button _primary;
    private CancellationTokenSource? _installCancellation;
    private Task? _cancelRequest;
    private bool _completed;

    public SetupWindow(string initialDir, bool upgrading, Func<string, string> validate,
        Func<string, bool, bool, bool, bool, IProgress<string>, CancellationToken, Task> install, bool repair = false)
    {
        _upgrading = upgrading;
        _operation = repair ? "修复" : upgrading ? "升级" : "安装";
        _validate = validate;
        _install = install;

        var label = "HiProx " + typeof(SetupWindow).Assembly.GetName().Version!.ToString(3) + (Setup.Legacy ? " · 兼容版" : " · 标准版");
        Title = label + " 安装向导";
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(580, workArea.Width);
        MaxHeight = workArea.Height;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanMinimize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        FontSize = 13;
        UseLayoutRounding = true;

        var frame = new Border
        {
            Margin = new Thickness(12),
            Background = Ivory,
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Effect = new DropShadowEffect
            {
                Color = Color.FromRgb(31, 48, 35),
                Opacity = 0.23,
                BlurRadius = 18,
                ShadowDepth = 3
            }
        };
        Content = frame;
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        frame.Child = layout;

        var titleBar = new DockPanel { Margin = new Thickness(18, 9, 12, 2) };
        layout.Children.Add(titleBar);
        var close = MakeButton("×", "关闭");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        titleBar.Children.Add(close);
        var minimize = MakeButton("−", "最小化");
        minimize.Margin = new Thickness(0, 0, 4, 0);
        minimize.Click += (_, _) => WindowState = WindowState.Minimized;
        DockPanel.SetDock(minimize, Dock.Right);
        titleBar.Children.Add(minimize);
        var dragArea = new Border
        {
            Background = Brushes.Transparent,
            Child = new TextBlock
            {
                Text = Title, Foreground = Muted, FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            }
        };
        dragArea.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        };
        titleBar.Children.Add(dragArea);

        var body = new StackPanel { Margin = new Thickness(22, 13, 22, 14) };
        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);

        var identity = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
        var badge = new Border
        {
            Width = 60, Height = 60, Background = SoftGreen, CornerRadius = new CornerRadius(15),
            Margin = new Thickness(0, 0, 13, 0), VerticalAlignment = VerticalAlignment.Top,
            Child = BrandMark()
        };
        identity.Children.Add(badge);
        _heading = Label((repair ? "修复 " : upgrading ? "升级到 " : "安装 ") + label, Ink, 26, true);
        _description = Label(!Setup.WebReady() ? "安装时会联网补齐微软 WebView2 运行组件。" : upgrading ? "自动退出并重启 HiProx，保留设置。连接会短暂中断。" : "已检测到 WebView2，可直接安装。",
            Muted, top: 4);
        var introduction = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        introduction.Children.Add(_heading);
        introduction.Children.Add(_description);
        identity.Children.Add(introduction);
        body.Children.Add(identity);

        _form = new StackPanel();
        body.Children.Add(_form);
        var directoryLabel = Label("安装位置", Ink, 14, true);
        _form.Children.Add(directoryLabel);
        var directoryRow = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
        _form.Children.Add(directoryRow);
        _directory = new TextBox
        {
            Text = initialDir,
            IsReadOnly = upgrading,
            MinHeight = 36,
            Padding = new Thickness(10, 4, 10, 4),
            Background = upgrading ? Ivory : Paper,
            Foreground = Ink,
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        System.Windows.Automation.AutomationProperties.SetLabeledBy(_directory, directoryLabel);
        if (!upgrading)
        {
            var browse = MakeButton("浏览…");
            browse.Margin = new Thickness(8, 0, 0, 0);
            browse.Click += Browse;
            DockPanel.SetDock(browse, Dock.Right);
            directoryRow.Children.Add(browse);
        }
        directoryRow.Children.Add(_directory);

        if (upgrading)
        {
            _form.Children.Add(new Border
            {
                Margin = new Thickness(0, 13, 0, 0),
                Padding = new Thickness(12, 9, 12, 9),
                Background = SoftGreen,
                CornerRadius = new CornerRadius(10),
                Child = Label("使用现有安装目录，保留原有快捷方式和自启动设置。", Pine, 12)
            });
        }
        else
        {
            _form.Children.Add(Label("安装选项", Ink, 14, true, 15));
            var options = new WrapPanel();
            options.Children.Add(_desktop);
            options.Children.Add(_startMenu);
            options.Children.Add(_autostart);
            options.Children.Add(_launch);
            _form.Children.Add(new Border
            {
                Margin = new Thickness(0, 7, 0, 0),
                Padding = new Thickness(11, 6, 8, 6),
                Background = Paper,
                BorderBrush = Edge,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Child = options
            });
        }

        _statusTitle = Label("", Pine, 13, true);
        _statusMessage = Label("", Ink, 12, top: 4);
        _progressBar = new ProgressBar
        {
            Height = 5, Margin = new Thickness(0, 9, 0, 0),
            Foreground = Pine, Background = Paper, Visibility = Visibility.Collapsed
        };
        var statusContent = new StackPanel();
        statusContent.Children.Add(_statusTitle);
        statusContent.Children.Add(_statusMessage);
        statusContent.Children.Add(_progressBar);
        _status = new Border
        {
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(12, 9, 12, 9),
            CornerRadius = new CornerRadius(10), Child = statusContent, Visibility = Visibility.Collapsed
        };
        body.Children.Add(_status);

        _primary = MakeButton("开始" + _operation, primary: true);
        _primary.IsDefault = true;
        _primary.HorizontalAlignment = HorizontalAlignment.Right;
        _primary.Click += InstallOrClose;
        var footer = new Border
        {
            BorderBrush = Edge,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(22, 11, 22, 13),
            Child = _primary
        };
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);
    }

    internal void ActivateWizard()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_installCancellation is not { } cancellation)
            return;

        e.Cancel = true;
        if (_cancelRequest != null)
            return;

        // Cancel 会同步执行注册的回调，放到后台以保持窗口响应。
        _cancelRequest = Task.Run(() => cancellation.Cancel());
        ShowStatus("正在安全取消…", "请等待安装程序结束，窗口随后会自动关闭。", running: true);
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog { Description = "选择 HiProx 安装文件夹", UseDescriptionForTitle = true };
        var current = _directory.Text.Trim();
        if (Directory.Exists(current))
            dialog.SelectedPath = current;
        if (dialog.ShowDialog(new DialogOwner(new WindowInteropHelper(this).Handle)) != Forms.DialogResult.OK)
            return;

        var selected = dialog.SelectedPath;
        var folderName = Path.GetFileName(selected.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        _directory.Text = string.Equals(folderName, "HiProx", StringComparison.OrdinalIgnoreCase)
            ? selected
            : Path.Combine(selected, "HiProx");
    }

    private sealed class DialogOwner : Forms.IWin32Window
    {
        public DialogOwner(IntPtr handle) => Handle = handle;
        public IntPtr Handle { get; }
    }

    private async void InstallOrClose(object sender, RoutedEventArgs e)
    {
        if (_installCancellation != null)
            return;
        if (_completed)
        {
            Close();
            return;
        }

        var path = _upgrading ? _directory.Text : _directory.Text.Trim();
        using var cancellation = new CancellationTokenSource();
        _installCancellation = cancellation;
        _primary.IsEnabled = false;
        _form.IsEnabled = false;
        bool keepOpen = false;
        try
        {
            var error = _validate(path);
            if (_cancelRequest != null)
                return;

            if (!string.IsNullOrEmpty(error))
            {
                ShowStatus("请检查安装位置", error, error: true);
                return;
            }

            ShowStatus("正在" + _operation + "…", "正在准备，请稍候。", running: true);
            IProgress<string> progress = new Progress<string>(message =>
            {
                if (_installCancellation == cancellation && _cancelRequest == null &&
                    !string.IsNullOrWhiteSpace(message))
                    _statusMessage.Text = message;
            });

            // 升级时这些布尔值仅作占位；后台根据升级状态沿用现有设置。
            await _install(path,
                !_upgrading && _desktop.IsChecked == true,
                !_upgrading && _startMenu.IsChecked == true,
                !_upgrading && _autostart.IsChecked == true,
                !_upgrading && _launch.IsChecked == true,
                progress, cancellation.Token);

            if (_cancelRequest != null)
                return;

            _completed = true;
            _form.Visibility = Visibility.Collapsed;
            _heading.Text = _operation + "完成";
            _description.Text = "HiProx 已就绪，点击「完成」关闭向导。";
            ShowStatus("安装位置", Setup.NormalizeDirectory(path));
        }
        catch (Exception ex)
        {
            keepOpen = ex is not OperationCanceledException;
            if (_cancelRequest == null || keepOpen)
                ShowStatus(_operation + "未完成", ex switch
                {
                    UnauthorizedAccessException => "无法写入安装目录，请检查访问权限后重试。",
                    System.IO.PathTooLongException => "安装路径过长，请选择更短的目录。",
                    OperationCanceledException => "已取消操作，可重新开始。",
                    _ => ex.Message
                }, error: true);
        }
        finally
        {
            var cancelRequest = _cancelRequest;
            if (cancelRequest != null)
            {
                try
                {
                    await cancelRequest;
                }
                catch (AggregateException)
                {
                    // 安装任务已结束；取消注册回调的异常不阻止关闭。
                }
            }

            _installCancellation = null;
            _cancelRequest = null;
            _form.IsEnabled = true;
            _primary.Content = _completed ? "完成" : "开始" + _operation;
            _primary.IsEnabled = true;
            if (cancelRequest != null && !keepOpen)
                Close();
            else if (_completed && IsActive)
                _primary.Focus();
        }
    }

    private void ShowStatus(string title, string message, bool error = false, bool running = false)
    {
        _status.Background = error ? ErrorPaper : SoftGreen;
        _statusTitle.Foreground = error ? ErrorInk : Pine;
        _statusTitle.Text = title;
        _statusMessage.Text = message;
        _progressBar.IsIndeterminate = running;
        _progressBar.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _status.Visibility = Visibility.Visible;
        Dispatcher.InvokeAsync(() => _status.BringIntoView(), DispatcherPriority.Loaded);
    }

    private static CheckBox Option(string text, bool selected)
    {
        return new CheckBox
        {
            Content = text, IsChecked = selected, Foreground = Ink,
            MinWidth = 195, MinHeight = 27, Margin = new Thickness(0, 0, 6, 0),
            VerticalContentAlignment = VerticalAlignment.Center
        };
    }

    private static TextBlock Label(string text, Brush foreground, double size = 13,
        bool strong = false, double top = 0)
    {
        return new TextBlock
        {
            Text = text, Foreground = foreground, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(0, top, 0, 0)
        };
    }

    private static FrameworkElement BrandMark()
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri("/brand/128.png", UriKind.Relative));
            if (resource != null)
            {
                using var stream = resource.Stream;
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return new Image { Source = bitmap, Stretch = Stretch.Uniform, Margin = new Thickness(5) };
            }
        }
        catch (IOException)
        {
            // 资源未打包时仍显示品牌字母。
        }
        catch (NotSupportedException)
        {
            // 图像无法解码时使用同一占位。
        }

        var fallback = Label("H", Pine, 28, true);
        fallback.HorizontalAlignment = HorizontalAlignment.Center;
        fallback.VerticalAlignment = VerticalAlignment.Center;
        return fallback;
    }

    private static Button MakeButton(string text, string? windowAction = null, bool primary = false)
    {
        var compact = windowAction != null;
        var button = new Button
        {
            Content = text,
            MinWidth = primary ? 126 : compact ? 34 : 74,
            MinHeight = primary ? 40 : compact ? 30 : 36,
            Padding = new Thickness(compact ? 0 : 12, 0, compact ? 0 : 12, 0),
            Background = primary ? Pine : compact ? Brushes.Transparent : Paper,
            BorderBrush = primary ? Paint(0x174634) : compact ? Brushes.Transparent : Edge,
            Foreground = primary ? Brushes.White : Ink,
            FontSize = compact ? 17 : 13,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            Cursor = Cursors.Hand
        };
        if (windowAction != null)
        {
            button.ToolTip = windowAction;
            System.Windows.Automation.AutomationProperties.SetName(button, windowAction);
        }

        var surface = new FrameworkElementFactory(typeof(Border), "Surface");
        surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(compact ? 7 : 10));
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        surface.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        surface.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        surface.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        surface.AppendChild(content);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = surface };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, primary ? Paint(0x2B6650) : SoftGreen, "Surface"));
        template.Triggers.Add(hover);
        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Border.BackgroundProperty, primary ? Paint(0x174433) : Paint(0xD9E5D9), "Surface"));
        template.Triggers.Add(pressed);
        var focused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter(Border.BorderBrushProperty, primary ? Paint(0x8AB9A0) : Pine, "Surface"));
        template.Triggers.Add(focused);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.48, "Surface"));
        template.Triggers.Add(disabled);
        button.Template = template;
        return button;
    }

    private static Brush Paint(uint rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb(
            (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF)));
        brush.Freeze();
        return brush;
    }
}
