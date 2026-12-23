// MatDesktop 0.6.3 – a copy from MatDesign, do not edit here
// Plain C#, only System: a tray or an agent without Avalonia can take it too.
using System.Runtime.InteropServices;

namespace MatDesktop;

/// <summary>
/// Whether a window can start now. While the display of a Mac sleeps none can: Avalonia takes its clock from a display link, macOS gives none without an active display, and the program ends with
/// "Avalonia.Native was not able to start the RenderTimer. Native error code is: -6661". A program that already runs is not disturbed. It hits a start nobody watches: the automatic update of the night.
/// <code>
/// // Main, right before the start of Avalonia (after what needs no window):     MatDisplay.WaitUntilOn(args);
/// // the check that installs updates on its own, first line, on the UI thread:  if (MatDisplay.PostponeUntilOn(CheckInBackgroundAsync)) return;
/// </code>
/// On Windows and Linux the display is always on here.
/// </summary>
public static class MatDisplay
{
    /// <summary>The starts that do a job without a person and end, with somebody waiting for the exit code (SETUP-05, the self test of a published program): they never wait.</summary>
    private static readonly string[] Jobs = ["--configure", "--self-test"];

    private static bool _isPostponed;

    /// <summary>Whether a window can start now: on macOS whether the system gives a display link, the very question Avalonia asks, so that nothing waits that could start.</summary>
    public static bool IsOn => Probe();

    /// <summary>How it is asked; a test puts its own display here.</summary>
    internal static Func<bool> Probe { get; set; } = Ask;

    /// <summary>How often a sleeping display is asked again.</summary>
    internal static TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long the display has to be on before postponed work begins: somebody has just come back.</summary>
    internal static TimeSpan Settling { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Returns when a window can start: at once, or when somebody wakes the display. A start that does a job and ends (<c>--configure</c>, <c>--self-test</c>) is not held back.</summary>
    public static void WaitUntilOn(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Any(Jobs.Contains))
        {
            return;
        }

        while (!IsOn)
        {
            Thread.Sleep(Interval);
        }
    }

    /// <summary>
    /// For work that starts the program again, like an automatic update: while the display sleeps the new version could not start, and what the program does at night would be missing until the
    /// morning. True: not now, <paramref name="work"/> is called once, on this thread's context, after the display is on again (however often it was postponed). False: go on.
    /// </summary>
    public static bool PostponeUntilOn(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (IsOn)
        {
            return false;
        }

        if (!_isPostponed)
        {
            _isPostponed = true;
            _ = RunWhenOnAsync(work);
        }

        return true;
    }

    private static async Task RunWhenOnAsync(Func<Task> work)
    {
        while (!IsOn)
        {
            await Task.Delay(Interval);
        }

        await Task.Delay(Settling);
        _isPostponed = false; // before the work: it asks again, the display may sleep again by now
        await work();
    }

    private static bool Ask()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return true;
        }

        try
        {
            var error = CVDisplayLinkCreateWithActiveCGDisplays(out var link);
            if (link != IntPtr.Zero)
            {
                CVDisplayLinkRelease(link);
            }

            return error == 0;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return true; // a macOS without display links: windows have another clock there, and nothing may wait here for ever
        }
    }

    private const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";

    [DllImport(CoreVideo)]
    private static extern int CVDisplayLinkCreateWithActiveCGDisplays(out IntPtr link);

    [DllImport(CoreVideo)]
    private static extern void CVDisplayLinkRelease(IntPtr link);
}
