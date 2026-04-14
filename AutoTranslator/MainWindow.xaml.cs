using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows;

namespace AutoTranslator;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private enum ResizeEdge
    {
        None,
        Left,
        Right,
        Top,
        Bottom,
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight
    }

    private ResizeEdge _resizeEdge = ResizeEdge.None;
    private POINT _resizeStartCursorPx;
    private double _resizeStartWidth;
    private double _resizeStartHeight;
    private double _resizeStartLeft;
    private double _resizeStartTop;

    private System.Drawing.Icon? _taskbarIcon;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyTaskbarIcon();
        Closed += (_, _) =>
        {
            _taskbarIcon?.Dispose();
            _taskbarIcon = null;
        };
        var vm = new MainViewModel();
        DataContext = vm;
        SyncPasswordBoxes(vm);
        vm.PropertyChanged += ViewModelOnPropertyChanged;
        ApplyTheme(vm.IsDarkTheme);
    }

    private void MainWindow_OnClosing(object? sender, CancelEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.PropertyChanged -= ViewModelOnPropertyChanged;
            vm.SaveUserSettingsQuiet();
        }
    }

    private void ApplyTaskbarIcon()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        try
        {
            if (_taskbarIcon is null)
            {
                var uri = new Uri("pack://application:,,,/AutoTranslator;component/Assets/app.ico");
                var info = Application.GetResourceStream(uri);
                if (info?.Stream is null)
                    return;
                using var copy = new MemoryStream();
                info.Stream.CopyTo(copy);
                copy.Position = 0;
                _taskbarIcon = new System.Drawing.Icon(copy);
            }

            const int wmSetIcon = 0x0080;
            const int iconSmall = 0;
            const int iconBig = 1;
            SendMessage(hwnd, wmSetIcon, (IntPtr)iconSmall, _taskbarIcon.Handle);
            SendMessage(hwnd, wmSetIcon, (IntPtr)iconBig, _taskbarIcon.Handle);
        }
        catch
        {
            // keep default chrome / embedded exe icon if pack URI fails
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    private void AccessKeyIdPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && AccessKeyIdPasswordBox.Password != vm.AccessKeyId)
            vm.AccessKeyId = AccessKeyIdPasswordBox.Password;
    }

    private void AccessKeySecretPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && AccessKeySecretPasswordBox.Password != vm.AccessKeySecret)
            vm.AccessKeySecret = AccessKeySecretPasswordBox.Password;
    }

    private void ViewModelOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm)
            return;

        if (e.PropertyName == nameof(MainViewModel.AccessKeyId) &&
            AccessKeyIdPasswordBox.Password != vm.AccessKeyId)
        {
            AccessKeyIdPasswordBox.Password = vm.AccessKeyId ?? "";
        }

        if (e.PropertyName == nameof(MainViewModel.AccessKeySecret) &&
            AccessKeySecretPasswordBox.Password != vm.AccessKeySecret)
        {
            AccessKeySecretPasswordBox.Password = vm.AccessKeySecret ?? "";
        }

        if (e.PropertyName == nameof(MainViewModel.IsDarkTheme))
        {
            ApplyTheme(vm.IsDarkTheme);
        }
    }

    private void SyncPasswordBoxes(MainViewModel vm)
    {
        AccessKeyIdPasswordBox.Password = vm.AccessKeyId ?? "";
        AccessKeySecretPasswordBox.Password = vm.AccessKeySecret ?? "";
    }

    private void WindowBorder_OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.LeftButton != MouseButtonState.Pressed)
            return;

        try
        {
            DragMove();
        }
        catch
        {
            // Ignore: drag can fail during state transitions.
        }
    }

    private void ResizeGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        if (WindowState != WindowState.Normal || ResizeMode == ResizeMode.NoResize)
            return;

        if (sender is not FrameworkElement fe || fe.Tag is not string tag)
            return;

        _resizeEdge = ParseResizeEdge(tag);
        if (_resizeEdge == ResizeEdge.None)
            return;

        GetCursorPos(out _resizeStartCursorPx);
        _resizeStartWidth = ActualWidth;
        _resizeStartHeight = ActualHeight;
        _resizeStartLeft = Left;
        _resizeStartTop = Top;
        fe.CaptureMouse();
        e.Handled = true;
    }

    private void ResizeGrip_MouseMove(object sender, MouseEventArgs e)
    {
        if (_resizeEdge == ResizeEdge.None)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            StopResize(sender as FrameworkElement);
            return;
        }

        GetCursorPos(out var pt);
        var dxPx = pt.X - _resizeStartCursorPx.X;
        var dyPx = pt.Y - _resizeStartCursorPx.Y;
        var (dipDx, dipDy) = PixelsToDipDelta(dxPx, dyPx);
        ApplyResize(dipDx, dipDy);
    }

    private void ResizeGrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        StopResize(sender as FrameworkElement);
    }

    private void ResizeGrip_LostMouseCapture(object sender, MouseEventArgs e) =>
        StopResize(sender as FrameworkElement);

    private void StopResize(FrameworkElement? fe)
    {
        if (fe is { IsMouseCaptured: true })
            fe.ReleaseMouseCapture();

        _resizeEdge = ResizeEdge.None;
    }

    private (double DipDx, double DipDy) PixelsToDipDelta(int dxPx, int dyPx)
    {
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        var sx = Math.Abs(m.M11) > double.Epsilon ? m.M11 : 1;
        var sy = Math.Abs(m.M22) > double.Epsilon ? m.M22 : 1;
        return (dxPx / sx, dyPx / sy);
    }

    private void ApplyResize(double dx, double dy)
    {
        switch (_resizeEdge)
        {
            case ResizeEdge.Right:
                Width = Math.Max(MinWidth, _resizeStartWidth + dx);
                break;
            case ResizeEdge.Bottom:
                Height = Math.Max(MinHeight, _resizeStartHeight + dy);
                break;
            case ResizeEdge.BottomRight:
                Width = Math.Max(MinWidth, _resizeStartWidth + dx);
                Height = Math.Max(MinHeight, _resizeStartHeight + dy);
                break;
            case ResizeEdge.Left:
                var wLeft = _resizeStartWidth - dx;
                if (wLeft >= MinWidth)
                {
                    Left = _resizeStartLeft + dx;
                    Width = wLeft;
                }

                break;
            case ResizeEdge.Top:
                var hTop = _resizeStartHeight - dy;
                if (hTop >= MinHeight)
                {
                    Top = _resizeStartTop + dy;
                    Height = hTop;
                }

                break;
            case ResizeEdge.TopLeft:
                var wTl = _resizeStartWidth - dx;
                if (wTl >= MinWidth)
                {
                    Left = _resizeStartLeft + dx;
                    Width = wTl;
                }

                var hTl = _resizeStartHeight - dy;
                if (hTl >= MinHeight)
                {
                    Top = _resizeStartTop + dy;
                    Height = hTl;
                }

                break;
            case ResizeEdge.TopRight:
                Width = Math.Max(MinWidth, _resizeStartWidth + dx);
                var hTr = _resizeStartHeight - dy;
                if (hTr >= MinHeight)
                {
                    Top = _resizeStartTop + dy;
                    Height = hTr;
                }

                break;
            case ResizeEdge.BottomLeft:
                var wBl = _resizeStartWidth - dx;
                if (wBl >= MinWidth)
                {
                    Left = _resizeStartLeft + dx;
                    Width = wBl;
                }

                Height = Math.Max(MinHeight, _resizeStartHeight + dy);
                break;
            case ResizeEdge.None:
                break;
        }
    }

    private static ResizeEdge ParseResizeEdge(string tag) => tag switch
    {
        "Left" => ResizeEdge.Left,
        "Right" => ResizeEdge.Right,
        "Top" => ResizeEdge.Top,
        "Bottom" => ResizeEdge.Bottom,
        "TopLeft" => ResizeEdge.TopLeft,
        "TopRight" => ResizeEdge.TopRight,
        "BottomLeft" => ResizeEdge.BottomLeft,
        "BottomRight" => ResizeEdge.BottomRight,
        _ => ResizeEdge.None
    };

    private static void SetBrushColor(string key, Color color)
    {
        if (Application.Current.Resources[key] is not SolidColorBrush brush)
            return;

        if (brush.IsFrozen)
        {
            Application.Current.Resources[key] = new SolidColorBrush(color);
            return;
        }

        brush.Color = color;
    }

    private static void SetGradientColors(string key, Color start, Color end)
    {
        if (Application.Current.Resources[key] is not LinearGradientBrush brush || brush.GradientStops.Count < 2)
            return;

        if (brush.IsFrozen)
        {
            var clone = brush.Clone();
            clone.GradientStops[0].Color = start;
            clone.GradientStops[^1].Color = end;
            Application.Current.Resources[key] = clone;
            return;
        }

        brush.GradientStops[0].Color = start;
        brush.GradientStops[^1].Color = end;
    }

    private void ApplyTheme(bool isDarkTheme)
    {
        if (isDarkTheme)
        {
            SetBrushColor("TextPrimaryBrush", (Color)ColorConverter.ConvertFromString("#F0F0F0"));
            SetBrushColor("TextSecondaryBrush", (Color)ColorConverter.ConvertFromString("#D6D6E7"));
            SetBrushColor("WindowChromeButtonBrush", (Color)ColorConverter.ConvertFromString("#F0F0F0"));
            SetBrushColor("PanelBrush", (Color)ColorConverter.ConvertFromString("#2A2748"));
            SetBrushColor("InputBrush", (Color)ColorConverter.ConvertFromString("#23213D"));
            SetBrushColor("BorderBrushSoft", (Color)ColorConverter.ConvertFromString("#3F3B61"));
            SetBrushColor("MenuHoverBrush", (Color)ColorConverter.ConvertFromString("#21203B"));
            SetBrushColor("MenuPressedBrush", (Color)ColorConverter.ConvertFromString("#1A192E"));
            SetBrushColor("ProgressTrackBrush", (Color)ColorConverter.ConvertFromString("#282443"));
            SetBrushColor("ProgressValueBrush", (Color)ColorConverter.ConvertFromString("#6AD8FD"));
            SetGradientColors("SidebarBackgroundBrush",
                (Color)ColorConverter.ConvertFromString("#343155"),
                (Color)ColorConverter.ConvertFromString("#3B2E58"));
            SetGradientColors("ContentBackgroundBrush",
                (Color)ColorConverter.ConvertFromString("#3E3A65"),
                (Color)ColorConverter.ConvertFromString("#473765"));
        }
        else
        {
            SetBrushColor("TextPrimaryBrush", (Color)ColorConverter.ConvertFromString("#333333"));
            SetBrushColor("TextSecondaryBrush", (Color)ColorConverter.ConvertFromString("#999999"));
            SetBrushColor("WindowChromeButtonBrush", (Color)ColorConverter.ConvertFromString("#333333"));
            SetBrushColor("PanelBrush", (Color)ColorConverter.ConvertFromString("#FFFFFF"));
            SetBrushColor("InputBrush", (Color)ColorConverter.ConvertFromString("#FFFFFF"));
            SetBrushColor("BorderBrushSoft", (Color)ColorConverter.ConvertFromString("#E5E5E5"));
            SetBrushColor("MenuHoverBrush", (Color)ColorConverter.ConvertFromString("#F5F5F5"));
            SetBrushColor("MenuPressedBrush", (Color)ColorConverter.ConvertFromString("#EBEBEB"));
            SetBrushColor("ProgressTrackBrush", (Color)ColorConverter.ConvertFromString("#F5F5F5"));
            SetBrushColor("ProgressValueBrush", (Color)ColorConverter.ConvertFromString("#5B8DEF"));
            SetGradientColors("SidebarBackgroundBrush",
                (Color)ColorConverter.ConvertFromString("#F6F6F8"),
                (Color)ColorConverter.ConvertFromString("#EEEDF0"));
            SetGradientColors("ContentBackgroundBrush",
                (Color)ColorConverter.ConvertFromString("#FAF9F6"),
                (Color)ColorConverter.ConvertFromString("#F5F4F0"));
        }
    }

    private void MinimizeButton_OnClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_OnClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
