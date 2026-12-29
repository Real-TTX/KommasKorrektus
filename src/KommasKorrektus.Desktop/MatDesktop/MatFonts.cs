// MatDesktop 0.4.3 – a copy from MatDesign, do not edit here
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media;

namespace MatDesktop;

/// <summary>
/// The fonts of a program on Linux. Windows and macOS have one font for their interface; on Linux every desktop has its own, and the system says what "sans-serif" and "monospace" are
/// (fontconfig, what <c>fc-match sans-serif</c> prints). Avalonia does not always find it: its drawing library compares the first 16 names of the system's list only, on an Ubuntu desktop the
/// right one can stand behind them, and Avalonia then takes the first font of the alphabet – one with serifs. It does not know the general names either that a list of fonts ends with
/// (<c>"Cascadia Mono, Consolas, Menlo, monospace"</c>): code stood in a font without a fixed width.
/// <list type="bullet">
/// <item><see cref="UseMatFonts"/> on the <see cref="AppBuilder"/> (in <c>Program.BuildAvaloniaApp</c>) gives Avalonia the default font and the general names.</item>
/// <item><see cref="MatTheme.UiFont"/> and <see cref="MatTheme.MonoFont"/>, the fonts of this toolkit, are <see cref="Sans"/> and <see cref="Mono"/>.</item>
/// <item>A program that draws text without Avalonia (a page for the printer) takes the names from here too.</item>
/// </list>
/// </summary>
public static class MatFonts
{
    // Noto Sans and Ubuntu are fonts of an interface, narrower than the usual answer to "sans-serif", DejaVu Sans; the names behind the general one are for a system whose answer is of no use here
    private static readonly Lazy<string> SansName = new(() => Choose("sans-serif", "Noto Sans", "Ubuntu", "sans-serif", "DejaVu Sans", "Liberation Sans", "Adwaita Sans", "Cantarell", "Ubuntu Sans"));
    private static readonly Lazy<string> SerifName = new(() => Choose("serif", "serif", "DejaVu Serif", "Liberation Serif", "Noto Serif"));
    private static readonly Lazy<string> MonoName = new(() => Choose("monospace", "monospace", "DejaVu Sans Mono", "Liberation Mono", "Noto Sans Mono", "Adwaita Mono", "Ubuntu Sans Mono"));

    /// <summary>The font of the interface on Linux.</summary>
    public static string Sans => SansName.Value;

    /// <summary>What the system takes for "serif" on Linux.</summary>
    public static string Serif => SerifName.Value;

    /// <summary>What the system takes for "monospace" on Linux.</summary>
    public static string Mono => MonoName.Value;

    /// <summary>
    /// Gives Avalonia the fonts of the system on Linux: <c>AppBuilder.Configure&lt;App&gt;().UsePlatformDetect().UseMatFonts()</c>. Elsewhere it changes nothing. It sets the program's
    /// <c>FontManagerOptions</c>: a program that has its own (the last <c>With</c> of a type wins) takes the names above for them.
    /// </summary>
    public static AppBuilder UseMatFonts(this AppBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return OperatingSystem.IsLinux() ? builder.With(Options()) : builder;
    }

    internal static FontManagerOptions Options() => new()
    {
        DefaultFamilyName = Sans,
        FontFamilyMappings = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase)
        {
            ["sans-serif"] = new(Sans),
            ["serif"] = new(Serif),
            ["monospace"] = new(Mono),
        },
    };

    /// <summary>
    /// The first of the names with a bold face of its own, else the first that is installed. A variable font (Ubuntu Sans, Adwaita Sans, Cantarell) has all its weights in one file: the drawing
    /// library shows only its first one, too thin and never bold.
    /// </summary>
    private static string Choose(string general, params string[] names)
    {
        var usual = Match(general)?.Family;
        string[] families = [.. names.Select(name => name == general ? usual : name).OfType<string>()];
        return families.FirstOrDefault(family => Find(family, ":bold") is { Weight: >= SemiBold, IsVariable: false }) ?? families.FirstOrDefault(family => Find(family) is not null) ?? usual ?? families[0];
    }

    /// <summary>A font of this family, null when it is not installed or an old one (Type 1, a bitmap) that Avalonia cannot draw: every text would be missing.</summary>
    private static Font? Find(string family, string style = "") => Match(Regex.Replace(family, @"[-:,\\]", @"\$0") + style) is { IsOutline: true } font &&
        string.Equals(font.Family, family, StringComparison.OrdinalIgnoreCase) ? font : null;

    /// <summary>What the system shows for a name ("Noto Sans:bold"); for one that is not installed that is another font. Null without fontconfig.</summary>
    private static Font? Match(string name)
    {
        try
        {
            var pattern = FcNameParse(name);
            if (pattern == IntPtr.Zero)
            {
                return null;
            }

            var font = IntPtr.Zero;
            try
            {
                FcConfigSubstitute(IntPtr.Zero, pattern, 0);
                FcDefaultSubstitute(pattern);
                font = FcFontMatch(IntPtr.Zero, pattern, out _);
                return font != IntPtr.Zero && TextOf(font, "family") is { Length: > 0 } family
                    ? new Font(family, NumberOf(font, "weight"), NumberOf(font, "index") >> 16 != 0, TextOf(font, "fontformat") is "TrueType" or "CFF") // the upper half of the index: which weight of a variable font
                    : null;
            }
            finally
            {
                if (font != IntPtr.Zero)
                {
                    FcPatternDestroy(font);
                }

                FcPatternDestroy(pattern);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static string? TextOf(IntPtr font, string property) => FcPatternGetString(font, property, 0, out var value) == 0 ? Marshal.PtrToStringUTF8(value) : null;

    private static int NumberOf(IntPtr font, string property) => FcPatternGetInteger(font, property, 0, out var value) == 0 ? value : 0;

    private sealed record Font(string Family, int Weight, bool IsVariable, bool IsOutline);

    private const string Fontconfig = "libfontconfig.so.1";
    private const int SemiBold = 180; // FC_WEIGHT_DEMIBOLD

    [DllImport(Fontconfig)]
    private static extern IntPtr FcNameParse([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(Fontconfig)]
    private static extern int FcConfigSubstitute(IntPtr config, IntPtr pattern, int kind);

    [DllImport(Fontconfig)]
    private static extern void FcDefaultSubstitute(IntPtr pattern);

    [DllImport(Fontconfig)]
    private static extern IntPtr FcFontMatch(IntPtr config, IntPtr pattern, out int result);

    [DllImport(Fontconfig)]
    private static extern int FcPatternGetString(IntPtr pattern, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int index, out IntPtr value);

    [DllImport(Fontconfig)]
    private static extern int FcPatternGetInteger(IntPtr pattern, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int index, out int value);

    [DllImport(Fontconfig)]
    private static extern void FcPatternDestroy(IntPtr pattern);
}
