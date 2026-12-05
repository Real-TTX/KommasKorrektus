// MatDesktop 0.4.0 – a copy from MatDesign, do not edit here
// Plain C#, only System: the rule of where a window starts, testable without a screen.
namespace MatDesktop;

/// <summary>How a window is shown: in its normal bounds, maximised or in full screen.</summary>
public enum MatWindowMode
{
    /// <summary>In its normal bounds.</summary>
    Normal,

    /// <summary>Maximised on its screen.</summary>
    Maximized,

    /// <summary>In full screen on its screen.</summary>
    FullScreen,
}

/// <summary>
/// The work area of one screen (without the task bar or the menu bar and the Dock) in the units of the desktop – the units of a window's position –, how many of
/// them make one device-independent pixel on that screen, and whether it is the primary screen.
/// </summary>
public readonly record struct MatScreenArea(int X, int Y, int Width, int Height, double Scaling, bool IsPrimary)
{
    /// <summary>The right edge (exclusive).</summary>
    public int Right => X + Width;

    /// <summary>The bottom edge (exclusive).</summary>
    public int Bottom => Y + Height;
}

/// <summary>
/// Where a window is and how it is shown, to remember it between two starts (DESK-02): <see cref="X"/> and <see cref="Y"/> are its top left corner in the units of the
/// desktop (null when it was never placed: it starts centred), <see cref="Width"/> and <see cref="Height"/> its normal size in device-independent pixels, also while it
/// is maximised or in full screen (the size it goes back to), and <see cref="Mode"/> how it was shown.
/// </summary>
public sealed record MatWindowPlacement(int? X, int? Y, double Width, double Height, MatWindowMode Mode = MatWindowMode.Normal)
{
    /// <summary>
    /// How far a window may reach past the work area, in device-independent pixels, and still count as visible: the invisible frame of Windows around a window that is
    /// snapped to an edge lies 7 px outside the screen.
    /// </summary>
    public const double Tolerance = 8;

    /// <summary>The mode of a remembered word (<see cref="MatWindowMode"/>'s name, any case); anything else is <see cref="MatWindowMode.Normal"/>.</summary>
    public static MatWindowMode ParseMode(string? text) =>
        Enum.TryParse<MatWindowMode>(text, ignoreCase: true, out var mode) && Enum.IsDefined(mode) ? mode : MatWindowMode.Normal;

    /// <summary>
    /// Where a window starts, from where it was (<paramref name="saved"/>), the size it has the first time (<paramref name="defaultWidth"/> × <paramref name="defaultHeight"/>,
    /// device-independent pixels) and the screens connected now:
    /// <list type="bullet">
    /// <item>Normal: when the window lies wholly in the work areas of the screens it starts where it was; when it lies wholly or partly outside of them (a screen was
    /// unplugged, the resolution became smaller), or was never placed and its size does not fit, it gets the default size and is centred on the primary screen.</item>
    /// <item>Maximised or full screen: it starts so again, on the screen where it was visible (the one with the most of it), else on the primary screen; its normal
    /// bounds – the ones it goes back to – are kept when they lie wholly on the screens, else it gets the default size centred on that screen.</item>
    /// </list>
    /// The default size never exceeds the work area of the screen it is centred on. Without any screen the window keeps its size and mode and the system places it.
    /// </summary>
    public static MatWindowPlacement Restore(MatWindowPlacement saved, double defaultWidth, double defaultHeight, IReadOnlyList<MatScreenArea> screens)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(screens);
        var usable = screens.Where(screen => screen.Width > 0 && screen.Height > 0).ToList();
        if (usable.Count == 0)
        {
            return saved with { X = null, Y = null };
        }

        var primary = usable.FirstOrDefault(screen => screen.IsPrimary);
        if (primary == default)
        {
            primary = usable[0];
        }

        var width = Valid(saved.Width) ? saved.Width : defaultWidth;
        var height = Valid(saved.Height) ? saved.Height : defaultHeight;
        if (saved.Mode == MatWindowMode.Normal)
        {
            if (saved.X is { } x && saved.Y is { } y)
            {
                return IsVisible(x, y, width, height, usable) ? saved with { Width = width, Height = height } : Centred(primary, defaultWidth, defaultHeight, MatWindowMode.Normal);
            }

            // never placed: centred on the primary screen, in its size when that fits
            return Fits(primary, width, height) ? Centred(primary, width, height, MatWindowMode.Normal) : Centred(primary, defaultWidth, defaultHeight, MatWindowMode.Normal);
        }

        if (saved.X is { } left && saved.Y is { } top)
        {
            if (IsVisible(left, top, width, height, usable))
            {
                return saved with { Width = width, Height = height };
            }

            var target = MostOf(left, top, width, height, usable) ?? primary;
            return Centred(target, defaultWidth, defaultHeight, saved.Mode);
        }

        return Fits(primary, width, height) ? Centred(primary, width, height, saved.Mode) : Centred(primary, defaultWidth, defaultHeight, saved.Mode);
    }

    /// <summary>
    /// Whether a window at (<paramref name="x"/>, <paramref name="y"/>) of <paramref name="width"/> × <paramref name="height"/> device-independent pixels lies wholly in
    /// the work areas of <paramref name="screens"/> (up to <see cref="Tolerance"/> past them). Its size counts in the scaling of the screen of its top left corner;
    /// a corner on no screen is outside.
    /// </summary>
    public static bool IsVisible(int x, int y, double width, double height, IReadOnlyList<MatScreenArea> screens)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (!Valid(width) || !Valid(height))
        {
            return false;
        }

        var corner = screens.Where(screen => screen.Width > 0 && screen.Height > 0)
            .FirstOrDefault(screen => Contains(screen, x + Inset(screen), y + Inset(screen)));
        if (corner == default)
        {
            return false;
        }

        var inset = Inset(corner);
        var left = (long)x + inset;
        var top = (long)y + inset;
        var right = (long)x + (long)Math.Round(width * Scaling(corner)) - inset;
        var bottom = (long)y + (long)Math.Round(height * Scaling(corner)) - inset;
        if (right <= left || bottom <= top)
        {
            return true;
        }

        // the work areas of two screens never overlap: the window is covered when the parts on each screen add up to all of it
        var covered = screens.Where(screen => screen.Width > 0 && screen.Height > 0).Sum(screen => Overlap(screen, left, top, right, bottom));
        return covered >= (right - left) * (bottom - top);
    }

    private static MatScreenArea? MostOf(int x, int y, double width, double height, List<MatScreenArea> screens)
    {
        MatScreenArea? best = null;
        long most = 0;
        foreach (var screen in screens)
        {
            var scaling = Scaling(screen);
            var overlap = Overlap(screen, x, y, x + (long)Math.Round(width * scaling), y + (long)Math.Round(height * scaling));
            if (overlap > most)
            {
                most = overlap;
                best = screen;
            }
        }

        return best;
    }

    private static MatWindowPlacement Centred(MatScreenArea screen, double width, double height, MatWindowMode mode)
    {
        var scaling = Scaling(screen);
        var fittingWidth = Math.Min(width, screen.Width / scaling);
        var fittingHeight = Math.Min(height, screen.Height / scaling);
        var pixelWidth = (long)Math.Round(fittingWidth * scaling);
        var pixelHeight = (long)Math.Round(fittingHeight * scaling);
        return new MatWindowPlacement(
            (int)(screen.X + ((screen.Width - pixelWidth) / 2)),
            (int)(screen.Y + ((screen.Height - pixelHeight) / 2)),
            fittingWidth,
            fittingHeight,
            mode);
    }

    private static bool Fits(MatScreenArea screen, double width, double height) =>
        width * Scaling(screen) <= screen.Width && height * Scaling(screen) <= screen.Height;

    private static long Overlap(MatScreenArea screen, long left, long top, long right, long bottom)
    {
        var width = Math.Min(right, screen.Right) - Math.Max(left, screen.X);
        var height = Math.Min(bottom, screen.Bottom) - Math.Max(top, screen.Y);
        return width > 0 && height > 0 ? width * height : 0;
    }

    private static bool Contains(MatScreenArea screen, long x, long y) => x >= screen.X && x < screen.Right && y >= screen.Y && y < screen.Bottom;

    private static long Inset(MatScreenArea screen) => (long)Math.Round(Tolerance * Scaling(screen));

    private static double Scaling(MatScreenArea screen) => screen.Scaling > 0 && double.IsFinite(screen.Scaling) ? screen.Scaling : 1;

    private static bool Valid(double size) => size > 0 && double.IsFinite(size);
}
