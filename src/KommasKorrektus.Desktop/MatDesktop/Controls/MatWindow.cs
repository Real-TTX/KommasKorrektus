// MatDesktop 0.4.4 – a copy from MatDesign, do not edit here
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MatDesktop;

/// <summary>
/// The base of every window of a program (DESK-02): the page background and the text colour of the tokens, the font and the body size of MatUi (14 px with a mouse), and on Windows a
/// title bar of the system that follows light and dark. <see cref="UseOwnTitleBar"/> prepares the window for <see cref="MatTitleBar"/> (DESK-03).
/// </summary>
public class MatWindow : Window
{
    private MatWindowPlacement? _placement;
    private DispatcherTimer? _placementTimer;

    /// <summary>A window in the colours of the theme, with <see cref="DefaultIcon"/> as its icon.</summary>
    public MatWindow()
    {
        if (DefaultIcon is { } icon)
        {
            Icon = icon;
        }

        this.Use(BackgroundProperty, "Mat.Bg");
        this.Use(ForegroundProperty, "Mat.Text");
        this.Use(FontFamilyProperty, "Mat.Font");
        FontSize = MatTokens.Type.FsMd;
        UseLayoutRounding = true;
        Opened += (_, _) => ApplyTitleBarTheme();
        ActualThemeVariantChanged += (_, _) => ApplyTitleBarTheme();
        MatFileDrop.Take(this);
    }

    /// <summary>
    /// The icon of every window of the program (the task bar, Alt+Tab): set it once at the start (<c>MatWindow.DefaultIcon = new WindowIcon(...)</c>, or <see cref="MatThemeOptions.Icon"/>)
    /// and each <see cref="MatWindow"/> made after that has it, the setup and the Info window included. A window may still set its own.
    /// </summary>
    public static WindowIcon? DefaultIcon { get; set; }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(Window);

    /// <summary>
    /// Lets the content reach into the title bar so that <see cref="MatTitleBar"/> draws it (DESK-03): on Windows without the system's chrome (the bar draws the caption buttons), on macOS
    /// with the traffic lights of the system, which the bar leaves room for. <paramref name="height"/> is the height of the bar.
    /// </summary>
    public void UseOwnTitleBar(double height = MatTitleBar.DefaultHeight)
    {
        ExtendClientAreaToDecorationsHint = true;
        if (OperatingSystem.IsMacOS())
        {
            ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.PreferSystemChrome;
            ExtendClientAreaTitleBarHeightHint = height;
        }
        else
        {
            ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
            ExtendClientAreaTitleBarHeightHint = 0;
            if (OperatingSystem.IsLinux())
            {
                UseLinuxFrame();
            }
        }
    }

    // ---- Linux

    /// <summary>
    /// Linux: this window never takes the keyboard. X11 knows no "show without activating" and Avalonia passes over <see cref="Window.ShowActivated"/>: a new window would take the keyboard from the
    /// program the user types in, and the desktop would hand it over again when another window goes. So the window says that it takes no input (clicks reach it all the same) and that it only tells
    /// something. A <see cref="MatWindow"/> without ShowActivated does it by itself; for another window call it before it shows. Does nothing on Windows and macOS.
    /// </summary>
    public static void TakeNoFocus(Window window)
    {
        const nuint atom = 4, hints = 35; // XA_ATOM, XA_WM_HINTS
        if (!OperatingSystem.IsLinux() || window.TryGetPlatformHandle() is not { HandleDescriptor: "XID", Handle: var id } || XOpenDisplay(0) is not (not 0 and var display))
        {
            return;
        }

        XChangeProperty(display, (nuint)id, hints, hints, 32, 0, [1, 0, 0, 0, 0, 0, 0, 0, 0], 9); // flags: only "input" counts, input: no
        XChangeProperty(display, (nuint)id, XInternAtom(display, "_NET_WM_WINDOW_TYPE", 0), atom, 32, 0, [XInternAtom(display, "_NET_WM_WINDOW_TYPE_NOTIFICATION", 0)], 1);
        XCloseDisplay(display);
    }

    [DllImport("libX11.so.6")]
    private static extern nint XOpenDisplay(nint name);

    [DllImport("libX11.so.6")]
    private static extern nuint XInternAtom(nint display, [MarshalAs(UnmanagedType.LPStr)] string name, int onlyIfExists);

    [DllImport("libX11.so.6")]
    private static extern int XChangeProperty(nint display, nuint window, nuint property, nuint type, int format, int mode, nuint[] data, int count);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(nint display);

    private const double LinuxEdge = 6;
    private Border? _linuxFrame;

    /// <summary>
    /// The window managers of Linux know no content that reaches into their title bar: theirs would stand above the own one. So the window has no frame of theirs, and what comes with
    /// that frame is done here: a line around the window and edges to drag. A dialog without <see cref="UseOwnTitleBar"/> keeps the title bar of the system.
    /// </summary>
    private void UseLinuxFrame()
    {
        SystemDecorations = SystemDecorations.None;
        if (_linuxFrame is not null)
        {
            return;
        }

        _linuxFrame = new Border { BorderThickness = new Thickness(1), IsHitTestVisible = false }.Use(Border.BorderBrushProperty, "Mat.Border");
        TemplateApplied += (_, _) =>
        {
            if (this.GetVisualChildren().FirstOrDefault() is Panel root && _linuxFrame.Parent is null)
            {
                root.Children.Add(_linuxFrame);
            }
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                _linuxFrame.IsVisible = WindowState == WindowState.Normal;
            }
        };
        StandardCursorType? shown = null;
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            var next = EdgeAt(e) switch
            {
                WindowEdge.North or WindowEdge.South => StandardCursorType.SizeNorthSouth,
                WindowEdge.West or WindowEdge.East => StandardCursorType.SizeWestEast,
                WindowEdge.NorthWest => StandardCursorType.TopLeftCorner,
                WindowEdge.NorthEast => StandardCursorType.TopRightCorner,
                WindowEdge.SouthWest => StandardCursorType.BottomLeftCorner,
                WindowEdge.SouthEast => StandardCursorType.BottomRightCorner,
                _ => (StandardCursorType?)null,
            };
            if (next != shown)
            {
                shown = next;
                Cursor = next is { } type ? new Cursor(type) : null;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (EdgeAt(e) is { } edge && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                BeginResizeDrag(edge, e);
            }
        }, RoutingStrategies.Tunnel);
    }

    private WindowEdge? EdgeAt(PointerEventArgs e) =>
        CanResize && WindowState == WindowState.Normal ? EdgeAt(e.GetPosition(this), Bounds.Size) : null;

    /// <summary>The edge or corner of a window of this size that a point lies on.</summary>
    internal static WindowEdge? EdgeAt(Point at, Size size)
    {
        var (left, right) = (at.X < LinuxEdge, at.X >= size.Width - LinuxEdge);
        var (top, bottom) = (at.Y < LinuxEdge, at.Y >= size.Height - LinuxEdge);
        return top && left ? WindowEdge.NorthWest
            : top && right ? WindowEdge.NorthEast
            : bottom && left ? WindowEdge.SouthWest
            : bottom && right ? WindowEdge.SouthEast
            : top ? WindowEdge.North
            : bottom ? WindowEdge.South
            : left ? WindowEdge.West
            : right ? WindowEdge.East
            : null;
    }

    /// <summary>The usable area of the screen the window is on (or the primary screen) in device-independent pixels.</summary>
    public Rect WorkArea()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null)
        {
            return new Rect(0, 0, 1280, 800);
        }

        var area = screen.WorkingArea;
        return new Rect(area.X / screen.Scaling, area.Y / screen.Scaling, area.Width / screen.Scaling, area.Height / screen.Scaling);
    }

    /// <summary>
    /// The work areas of the screens connected now, for <see cref="MatWindowPlacement.Restore"/>: in the units of <see cref="Window.Position"/>, with the scaling from
    /// device-independent pixels to them (on macOS the desktop counts in points, so a screen of scaling 2 has 1 there).
    /// </summary>
    public IReadOnlyList<MatScreenArea> ScreenAreas()
    {
        // DesktopScaling is the scaling of positions, RenderScaling the one of pixels: equal on Windows, 1 and 2 on a Retina Mac
        var desktop = RenderScaling > 0 && DesktopScaling > 0 ? DesktopScaling / RenderScaling : 1;
        return Screens.All
            .Select(screen => new MatScreenArea(
                screen.WorkingArea.X, screen.WorkingArea.Y, screen.WorkingArea.Width, screen.WorkingArea.Height, screen.Scaling * desktop, screen.IsPrimary))
            .ToList();
    }

    /// <summary>
    /// Places the window where it was the last time (call it in the constructor, before it is shown), by the rule of <see cref="MatWindowPlacement.Restore"/>: a window that
    /// lies wholly or partly outside the screens connected now gets <paramref name="defaultSize"/> centred on the primary screen, a maximised or full screen window starts
    /// so again on the screen where it was. From then on <see cref="PlacementChanged"/> tells where the window is, to remember it.
    /// </summary>
    public void RestorePlacement(MatWindowPlacement saved, Size defaultSize)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var start = MatWindowPlacement.Restore(saved, defaultSize.Width, defaultSize.Height, ScreenAreas());
        Width = start.Width;
        Height = start.Height;
        if (start.X is { } x && start.Y is { } y)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(x, y);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        WindowState = start.Mode switch
        {
            MatWindowMode.Maximized => WindowState.Maximized,
            MatWindowMode.FullScreen => WindowState.FullScreen,
            _ => WindowState.Normal,
        };
        _placement = start;
        TrackPlacement();
    }

    /// <summary>
    /// Where the window is now: its position and size while it is normal; while it is maximised or in full screen the normal bounds it goes back to and the mode. Null
    /// until <see cref="RestorePlacement"/> was called.
    /// </summary>
    public MatWindowPlacement? Placement => _placement;

    /// <summary>
    /// The window was moved, resized, maximised, put in full screen or back to normal (after <see cref="RestorePlacement"/>; once it has stood still for
    /// <see cref="PlacementDelay"/>, never while it is minimised or hidden): remember <see cref="Placement"/> for the next start.
    /// </summary>
    public event EventHandler<MatWindowPlacement>? PlacementChanged;

    /// <summary>How long the window stands still before <see cref="PlacementChanged"/> tells where it is.</summary>
    public static TimeSpan PlacementDelay { get; } = TimeSpan.FromMilliseconds(600);

    /// <summary>Takes the place of the window now and raises <see cref="PlacementChanged"/> when it differs (the timer of <see cref="PlacementDelay"/> does it; tests call it).</summary>
    public void CapturePlacement()
    {
        _placementTimer?.Stop();
        if (_placement is null || !IsVisible || WindowState == WindowState.Minimized)
        {
            return;
        }

        var next = WindowState switch
        {
            WindowState.Maximized => _placement with { Mode = MatWindowMode.Maximized },
            WindowState.FullScreen => _placement with { Mode = MatWindowMode.FullScreen },
            _ when ClientSize.Width > 0 && ClientSize.Height > 0 => new MatWindowPlacement(Position.X, Position.Y, ClientSize.Width, ClientSize.Height),
            _ => _placement with { Mode = MatWindowMode.Normal },
        };
        if (next == _placement)
        {
            return;
        }

        _placement = next;
        PlacementChanged?.Invoke(this, next);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty)
        {
            PlacementMoved();
        }

        if (change.Property == ShowActivatedProperty && !ShowActivated && OperatingSystem.IsLinux())
        {
            TakeNoFocus(this);
        }
    }

    private void TrackPlacement()
    {
        if (_placementTimer is not null)
        {
            return;
        }

        _placementTimer = new DispatcherTimer { Interval = PlacementDelay };
        _placementTimer.Tick += (_, _) => CapturePlacement();
        Resized += (_, _) => PlacementMoved();
        PositionChanged += (_, _) => PlacementMoved();
    }

    private void PlacementMoved()
    {
        if (_placementTimer is null)
        {
            return;
        }

        _placementTimer.Stop();
        _placementTimer.Start();
    }

    /// <summary>Shows the window and brings it to the front, also when it was minimised or hidden (a second start, DESK-05; Open in the tray, TRAY-01).</summary>
    public void BringToFront()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    private void ApplyTitleBarTheme()
    {
        // only a real window of Windows (a headless window of the tests has no HWND)
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) && TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: var handle } && handle != IntPtr.Zero)
        {
            SetDarkTitleBar(handle, ActualThemeVariant == ThemeVariant.Dark);
        }
    }

    [SupportedOSPlatform("windows10.0.17763")]
    private static void SetDarkTitleBar(IntPtr handle, bool dark)
    {
        var value = dark ? 1 : 0;
        _ = NativeMethods.DwmSetWindowAttribute(handle, NativeMethods.UseImmersiveDarkMode, ref value, sizeof(int));
    }

    private static class NativeMethods
    {
        /// <summary>DWMWA_USE_IMMERSIVE_DARK_MODE (Windows 10 2004 and later, Windows 11).</summary>
        public const int UseImmersiveDarkMode = 20;

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }
}
