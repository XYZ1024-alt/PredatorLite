using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PredatorLite.App.Services;
using PredatorLite.App.ViewModels;
using PredatorLite.App.Views;
using Windows.Graphics;

namespace PredatorLite.App;

public sealed partial class OsdWindow : Window, IDisposable
{
    private const int WidthInDips = 356;
    private const int HeightInDips = 116;
    private const int WorkAreaMarginInDips = 18;
    private readonly IntPtr _windowHandle;
    private readonly AppWindow _appWindow;
    private readonly NativeWindowSubclass _windowSubclass;
    private readonly UiMotionService _motion;
    private readonly OsdContent _content;
    private bool _closed;
    private bool _visible;
    private int _visibilityGeneration;

    public OsdWindow(MainViewModel viewModel, UiMotionService motion)
    {
        ViewModel = viewModel;
        _motion = motion;
        InitializeComponent();
        _content = new OsdContent(viewModel);
        OsdRoot.Children.Add(_content);
        OsdRoot.ActualThemeChanged += OnActualThemeChanged;
        Closed += OnClosed;

        _windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _windowSubclass = new NativeWindowSubclass(_windowHandle);
        _windowSubclass.MessageReceived += OnWindowMessage;
        WindowId windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_windowHandle);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        ConfigureWindow(_windowHandle, windowId);
    }

    public MainViewModel ViewModel { get; }

    public void ShowOverlay()
    {
        if (_closed)
        {
            return;
        }

        int generation = ++_visibilityGeneration;
        _ = ShowOverlayAsync(generation);
    }

    public void HideOverlay()
    {
        if (_closed)
        {
            return;
        }

        int generation = ++_visibilityGeneration;
        _ = HideOverlayAsync(generation);
    }

    public void CloseOverlay()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _visibilityGeneration++;
        CleanupNativeHooks();
        Close();
    }

    public void Dispose()
    {
        CloseOverlay();
        GC.SuppressFinalize(this);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        CleanupNativeHooks();
    }

    private void CleanupNativeHooks()
    {
        Closed -= OnClosed;
        OsdRoot.ActualThemeChanged -= OnActualThemeChanged;
        _windowSubclass.MessageReceived -= OnWindowMessage;
        _windowSubclass.Dispose();
    }

    private void ConfigureWindow(IntPtr windowHandle, WindowId windowId)
    {
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = false;
            presenter.SetBorderAndTitleBar(false, false);
        }

        _appWindow.IsShownInSwitchers = false;
        SystemBackdrop = DesktopAcrylicController.IsSupported()
            ? new DesktopAcrylicBackdrop()
            : new MicaBackdrop { Kind = MicaKind.BaseAlt };

        ApplyBorderlessWindowStyles(windowHandle);
        ApplyDwmWindowAttributes(windowHandle);
        PositionInWorkArea(windowId, windowHandle);
    }

    private static void ApplyBorderlessWindowStyles(IntPtr windowHandle)
    {
        const long borderStyles =
            NativeMethods.WsCaption |
            NativeMethods.WsThickFrame |
            NativeMethods.WsBorder |
            NativeMethods.WsDlgFrame |
            NativeMethods.WsSysMenu;
        long style = NativeMethods.GetWindowLongPtr(windowHandle, NativeMethods.GwlStyle).ToInt64();
        long updatedStyle = style & ~borderStyles;
        if (updatedStyle != style)
        {
            NativeMethods.SetWindowLongPtr(windowHandle, NativeMethods.GwlStyle, new IntPtr(updatedStyle));
        }

        const long extendedBorderStyles =
            NativeMethods.WsExDlgModalFrame |
            NativeMethods.WsExWindowEdge |
            NativeMethods.WsExClientEdge |
            NativeMethods.WsExStaticEdge;
        const long overlayExtendedStyles =
            NativeMethods.WsExTransparent |
            NativeMethods.WsExToolWindow |
            NativeMethods.WsExNoActivate;
        long extendedStyle = NativeMethods.GetWindowLongPtr(windowHandle, NativeMethods.GwlExStyle).ToInt64();
        long updatedExtendedStyle = (extendedStyle & ~extendedBorderStyles) | overlayExtendedStyles;
        if (updatedExtendedStyle != extendedStyle)
        {
            NativeMethods.SetWindowLongPtr(
                windowHandle,
                NativeMethods.GwlExStyle,
                new IntPtr(updatedExtendedStyle));
        }

        NativeMethods.SetWindowPos(
            windowHandle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            NativeMethods.SwpNoMove |
            NativeMethods.SwpNoSize |
            NativeMethods.SwpNoZOrder |
            NativeMethods.SwpNoActivate |
            NativeMethods.SwpFrameChanged);
    }

    private void ApplyDwmWindowAttributes(IntPtr windowHandle)
    {
        const int useImmersiveDarkMode = 20;
        int darkMode = OsdRoot.ActualTheme == ElementTheme.Light ? 0 : 1;
        NativeMethods.DwmSetWindowAttribute(windowHandle, useImmersiveDarkMode, ref darkMode, sizeof(int));

        const int windowCornerPreference = 33;
        const int roundCorner = 2;
        int preference = roundCorner;
        NativeMethods.DwmSetWindowAttribute(windowHandle, windowCornerPreference, ref preference, sizeof(int));

        const int windowBorderColor = 34;
        const int windowCaptionColor = 35;
        int noColor = unchecked((int)0xFFFFFFFE);
        NativeMethods.DwmSetWindowAttribute(windowHandle, windowBorderColor, ref noColor, sizeof(int));
        NativeMethods.DwmSetWindowAttribute(windowHandle, windowCaptionColor, ref noColor, sizeof(int));
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (!_closed)
        {
            ApplyDwmWindowAttributes(_windowHandle);
        }
    }

    private static void OnWindowMessage(object? sender, NativeWindowMessageEventArgs e)
    {
        if (e.Message == NativeMethods.WmNcCalcSize && e.WParam != IntPtr.Zero)
        {
            e.Handled = true;
            e.Result = IntPtr.Zero;
        }
    }

    private async Task ShowOverlayAsync(int generation)
    {
        PositionInWorkArea();
        _appWindow.Show(activateWindow: false);
        ApplyBorderlessWindowStyles(_windowHandle);
        ApplyDwmWindowAttributes(_windowHandle);
        _visible = true;
        await _motion.AnimateOsdInAsync(OsdRoot);
        if (_closed || generation != _visibilityGeneration)
        {
            return;
        }

        _visible = true;
    }

    private async Task HideOverlayAsync(int generation)
    {
        if (!_visible)
        {
            _appWindow.Hide();
            return;
        }

        await _motion.AnimateOsdOutAsync(OsdRoot);
        if (_closed || generation != _visibilityGeneration)
        {
            return;
        }

        _appWindow.Hide();
        _visible = false;
    }

    private void PositionInWorkArea()
    {
        WindowId windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_windowHandle);
        PositionInWorkArea(windowId, _windowHandle);
    }

    private void PositionInWorkArea(WindowId windowId, IntPtr windowHandle)
    {
        double scale = Math.Max(1, NativeMethods.GetDpiForWindow(windowHandle)) / 96d;
        int width = (int)Math.Ceiling(WidthInDips * scale);
        int height = (int)Math.Ceiling(HeightInDips * scale);
        int margin = (int)Math.Ceiling(WorkAreaMarginInDips * scale);
        DisplayArea displayArea = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary);
        RectInt32 workArea = displayArea.WorkArea;
        _appWindow.MoveAndResize(new RectInt32(
            workArea.X + Math.Max(0, workArea.Width - width - margin),
            workArea.Y + margin,
            width,
            height));
    }
}
