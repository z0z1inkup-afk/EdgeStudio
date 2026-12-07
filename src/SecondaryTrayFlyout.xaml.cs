using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace SteamEdgeHide;

public sealed partial class SecondaryTrayFlyout : Window
{
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _outsideClickTimer;

    private bool _allowRealClose;
    private bool _firstActivatedDone;
    private bool _hasAcquiredFocus;
    private bool _contextMenuOpen;
    private long _shownAtTick;
    private long _lastDeactivatedTick;
    private NativeMethods.POINT _lastAnchorPt;
    private NativeMethods.RECT? _lastAnchorRect;
    private int _currentDipWidth = 220;

    private static readonly SolidColorBrush s_amberDot = new(Color.FromArgb(255, 245, 158, 11));
    private static readonly SolidColorBrush s_transparentBrush = new(Color.FromArgb(0, 0, 0, 0));

    public bool IsVisible => _appWindow.IsVisible;

    public SecondaryTrayFlyout()
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        WindowId wndId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(wndId);
        _appWindow.Hide();

        int style = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_STYLE);
        style &= ~(NativeMethods.WS_CAPTION |
                   NativeMethods.WS_THICKFRAME |
                   NativeMethods.WS_SYSMENU |
                   NativeMethods.WS_MINIMIZEBOX |
                   NativeMethods.WS_MAXIMIZEBOX);
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_STYLE, style);

        int exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

        ApplyCurrentTheme();

        _outsideClickTimer = DispatcherQueue.CreateTimer();
        _outsideClickTimer.Interval = TimeSpan.FromMilliseconds(40);
        _outsideClickTimer.Tick += OnOutsideClickWatchTick;

        _appWindow.Closing += OnAppWindowClosing;
        Activated += OnWindowActivated;
        RootBorder.Loaded += (_, _) =>
        {
            if (_appWindow.IsVisible)
            {
                PositionNearAnchor(_lastAnchorPt, _lastAnchorRect);
            }
        };

        SystemTrayManager.HiddenStateChanged += OnTrayStateChanged;
        App.Current.UiStateChanged += OnTrayStateChanged;
    }

    public void ApplyCurrentTheme(PersonalizationSettings? overrideSettings = null)
    {
        ThemeManager.ApplyToWindow(
            this,
            _hwnd,
            _appWindow,
            overrideSettings ?? App.Current.Config.Personalization,
            customizeTitleBar: false);
    }

    internal void ShowAnchored(int fallbackScreenX, int fallbackScreenY, NativeMethods.RECT? trayIconRect)
    {
        if (App.Current.IsExiting) return;
        if (Environment.TickCount64 - _lastDeactivatedTick < 150) return;

        _lastAnchorPt = new NativeMethods.POINT { X = fallbackScreenX, Y = fallbackScreenY };
        _lastAnchorRect = trayIconRect;
        _hasAcquiredFocus = false;
        _shownAtTick = Environment.TickCount64;

        RefreshView();

        if (!_firstActivatedDone)
        {
            _firstActivatedDone = true;
            Activate();
        }

        PositionNearAnchor(_lastAnchorPt, _lastAnchorRect);
        _appWindow.Show();
        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW);
        NativeMethods.SetForegroundWindow(_hwnd);
        _outsideClickTimer.Start();

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_appWindow.IsVisible)
            {
                PositionNearAnchor(_lastAnchorPt, _lastAnchorRect);
            }
        });
    }

    public void HideFlyout()
    {
        _outsideClickTimer.Stop();
        if (_appWindow.IsVisible)
        {
            _appWindow.Hide();
        }
    }

    public void CloseForReal()
    {
        _outsideClickTimer.Stop();
        _allowRealClose = true;
        SystemTrayManager.HiddenStateChanged -= OnTrayStateChanged;
        App.Current.UiStateChanged -= OnTrayStateChanged;
        Close();
    }

    private void OnTrayStateChanged()
    {
        if (!_appWindow.IsVisible) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_appWindow.IsVisible)
            {
                RefreshView();
                PositionNearAnchor(_lastAnchorPt, _lastAnchorRect);
            }
        });
    }

    private void OnOutsideClickWatchTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_appWindow.IsVisible)
        {
            _outsideClickTimer.Stop();
            return;
        }
        if (_contextMenuOpen || Environment.TickCount64 - _shownAtTick < 200)
            return;

        bool mousePressed = NativeMethods.IsKeyDown(NativeMethods.VK_LBUTTON) ||
                            NativeMethods.IsKeyDown(NativeMethods.VK_RBUTTON);
        if (!mousePressed) return;

        NativeMethods.GetCursorPos(out var pt);
        if (NativeMethods.GetWindowRect(_hwnd, out var rect) && !rect.Contains(pt, inflate: 2))
        {
            _lastDeactivatedTick = Environment.TickCount64;
            HideFlyout();
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_allowRealClose && !App.Current.IsExiting)
        {
            args.Cancel = true;
            HideFlyout();
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            if (NativeMethods.GetForegroundWindow() == _hwnd)
            {
                _hasAcquiredFocus = true;
            }
            return;
        }

        if (_contextMenuOpen || !_hasAcquiredFocus || Environment.TickCount64 - _shownAtTick < 260)
            return;

        _lastDeactivatedTick = Environment.TickCount64;
        HideFlyout();
    }

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            HideFlyout();
        }
    }

    private void RefreshView()
    {
        var items = SystemTrayManager.GetSecondaryTrayItemsStatic(App.Current.Config.TrayDeepHide);
        TxtTitle.Text = $"已收纳托盘 ({items.Count})";

        bool released = SystemTrayManager.IsTemporaryReleaseAllActive;
        TxtReleaseAll.Text = released ? "一键收回" : "临时全放";
        BtnReleaseAll.IsEnabled = items.Any(i => i.IsRunning);

        int cols = items.Count > 12 ? 5 : 4;
        _currentDipWidth = cols * 44 + (cols - 1) * 4 + 26;
        RootBorder.Width = _currentDipWidth;

        IconGrid.Children.Clear();
        IconGrid.ColumnDefinitions.Clear();
        IconGrid.RowDefinitions.Clear();

        for (int c = 0; c < cols; c++)
        {
            IconGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        }

        int rows = Math.Max(1, (int)Math.Ceiling(items.Count / (double)cols));
        for (int r = 0; r < rows; r++)
        {
            IconGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        }

        if (items.Count == 0)
        {
            var emptyTb = new TextBlock
            {
                Text = "暂无已收纳图标",
                FontFamily = new FontFamily("Microsoft YaHei"),
                Language = "zh-CN",
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeManager.GetBrush("InkMutedBrush", Color.FromArgb(255, 90, 99, 112))
            };
            Grid.SetColumnSpan(emptyTb, cols);
            IconGrid.Children.Add(emptyTb);
            return;
        }

        for (int i = 0; i < items.Count; i++)
        {
            var slot = BuildIconSlot(items[i]);
            Grid.SetRow(slot, i / cols);
            Grid.SetColumn(slot, i % cols);
            IconGrid.Children.Add(slot);
        }
    }

    private Border BuildIconSlot(SecondaryTrayItem item)
    {
        var hoverBg = ThemeManager.GetBrush("SubtleSurfaceBrush", Color.FromArgb(255, 235, 240, 245));
        var card = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(8),
            Background = s_transparentBrush,
            Opacity = item.IsRunning ? 1.0 : 0.42
        };

        var root = new Grid { Width = 44, Height = 44 };
        if (item.IconBgra != null && item.IconWidth > 0 && item.IconHeight > 0)
        {
            var img = new Image
            {
                Width = 24,
                Height = 24,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _ = AssignIconAsync(img, item);
            root.Children.Add(img);
        }
        else
        {
            string letter = string.IsNullOrWhiteSpace(item.DisplayName) ? "?" : item.DisplayName[..1].ToUpperInvariant();
            root.Children.Add(new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(6),
                Background = ThemeManager.GetBrush("AccentBrush", Color.FromArgb(255, 37, 99, 235)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = letter,
                    FontFamily = new FontFamily("Microsoft YaHei"),
                    Language = "zh-CN",
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ThemeManager.GetBrush("OnAccentBrush", Color.FromArgb(255, 255, 255, 255))
                }
            });
        }

        if (!item.IsRunning || item.IsTemporarilyReleased)
        {
            root.Children.Add(new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(4),
                Background = s_amberDot,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 5, 5)
            });
        }

        card.Child = root;

        string tip = item.IsRunning
            ? (string.IsNullOrWhiteSpace(item.Tooltip) || string.Equals(item.Tooltip, item.DisplayName, StringComparison.OrdinalIgnoreCase)
                ? $"{item.DisplayName}\n左键打开 · 右键原版菜单 · 中键管理"
                : $"{item.DisplayName}\n{item.Tooltip}\n左键打开 · 右键原版菜单 · 中键管理")
            : $"{item.DisplayName}\n未运行 · 左键点击启动";
        ToolTipService.SetToolTip(card, tip);

        card.PointerEntered += (_, _) => card.Background = hoverBg;
        card.PointerExited += (_, _) => card.Background = s_transparentBrush;
        card.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            var props = e.GetCurrentPoint(card).Properties;
            if (props.IsMiddleButtonPressed ||
                (props.IsRightButtonPressed && NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT)))
            {
                App.Current.TrayActionService.ShowMiddleClickMenu(
                    item,
                    card,
                    open => _contextMenuOpen = open,
                    HideFlyout);
                return;
            }

            if (props.IsRightButtonPressed)
            {
                NativeMethods.GetCursorPos(out var curPt);
                _ = App.Current.TrayActionService.ExecuteRightClickAsync(item, curPt, HideFlyout);
                return;
            }

            if (props.IsLeftButtonPressed)
            {
                App.Current.TrayActionService.ExecuteLeftClick(item, HideFlyout);
            }
        };

        return card;
    }

    private static async Task AssignIconAsync(Image img, SecondaryTrayItem item)
    {
        try
        {
            if (item.IconBgra == null || item.IconWidth <= 0 || item.IconHeight <= 0) return;
            var buffer = CryptographicBuffer.CreateFromByteArray(item.IconBgra);
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                buffer,
                BitmapPixelFormat.Bgra8,
                item.IconWidth,
                item.IconHeight,
                BitmapAlphaMode.Premultiplied);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            img.Source = source;
        }
        catch { }
    }

    private void PositionNearAnchor(NativeMethods.POINT pt, NativeMethods.RECT? anchorRect)
    {
        uint dpi = NativeMethods.GetDpiForWindow(_hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;

        double measuredDipH = 0;
        try
        {
            RootBorder.Measure(new Windows.Foundation.Size(_currentDipWidth, 600));
            measuredDipH = RootBorder.DesiredSize.Height;
        }
        catch { }
        if (measuredDipH < 100) measuredDipH = 160;

        int physW = (int)Math.Round(_currentDipWidth * scale);
        int physH = (int)Math.Round((measuredDipH + 2) * scale);
        int gap = (int)Math.Round(8 * scale);

        NativeMethods.POINT refPt = anchorRect.HasValue
            ? new NativeMethods.POINT
            {
                X = (anchorRect.Value.Left + anchorRect.Value.Right) / 2,
                Y = (anchorRect.Value.Top + anchorRect.Value.Bottom) / 2
            }
            : pt;

        var areaInfo = NativeMethods.GetWorkAreaFromPoint(refPt);
        if (areaInfo == null)
        {
            _appWindow.Resize(new SizeInt32(physW, physH));
            return;
        }

        var (work, mon) = areaInfo.Value;
        physH = Math.Min(physH, Math.Max(140, work.Height - gap * 2));

        int x = refPt.X - physW / 2;
        x = Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - physW - gap));

        int y = refPt.Y >= mon.Top + mon.Height / 2
            ? work.Bottom - physH - gap
            : work.Top + gap;
        y = Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - physH - gap));

        _appWindow.MoveAndResize(new RectInt32(x, y, physW, physH));
    }

    private void OnReleaseAllClick(object sender, RoutedEventArgs e)
    {
        App.Current.TrayManager.ToggleTemporaryReleaseAll();
        RefreshView();
    }

    private async void OnOpenManageClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        await App.Current.OpenTrayManagerAsync();
    }

    private void OnOpenMainClick(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        App.Current.ShowMainWindow();
    }
}
