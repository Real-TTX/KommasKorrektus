using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;

[assembly: AvaloniaTestApplication(typeof(KommasKorrektus.Desktop.Tests.UiTestApp))]

namespace KommasKorrektus.Desktop.Tests;

/// <summary>
/// The real app (App.axaml, themes, pages) rendered headless with Skia: real pixels, no screen needed. Avalonia.Headless makes an app per test and takes it
/// down after it: the fonts first, then what still waits on the dispatcher. An error of that late work ended the take-down halfway, and Avalonia tells nobody:
/// every UI test after it got the disposed fonts ("The given key 'fonts:SystemFonts' was not present"), and one that awaited something waited forever for a
/// dispatcher that runs nothing any more – the whole run hung. So a test closes its windows (<see cref="CloseWindows"/>, by <see cref="TestData"/>), and an
/// error after a test no longer reaches the take-down.
/// </summary>
public static class UiTestApp
{
    private static readonly List<Window> Windows = [];
    private static Thread? _appThread;

    static UiTestApp()
    {
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Windows.Add(window));
        Window.WindowClosedEvent.AddClassHandler<Window>((window, _) => Windows.RemoveAll(open => open == window));
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithLoop()
            .AfterPlatformServicesSetup(_ => SynchronizationContext.SetSynchronizationContext(null)) // never the one of a test before
            .AfterSetup(_ =>
            {
                _appThread = Thread.CurrentThread;
                Windows.Clear();
                Dispatcher.UIThread.UnhandledException += OnUnhandledException;
            });

    /// <summary>
    /// What a test before left running in the background may ask for the UI thread just while Avalonia sets up the next app. Until that one has a platform, the
    /// answer is a dispatcher without a loop, and the whole test has it: no timer fires, and what waits fails (PlatformNotSupportedException). So a platform on
    /// such a dispatcher is thrown away, with all that already held on to it, and set up anew.
    /// </summary>
    private static AppBuilder WithLoop(this AppBuilder builder)
    {
        var setUp = builder.WindowingSubsystemInitializer!;
        return builder.UseWindowingSubsystem(() =>
        {
            for (var attempt = 0; attempt < 100; attempt++) // the second one does it, unless something asks without a break
            {
                var scope = EnterScope(null);
                setUp();
                if (Dispatcher.UIThread.SupportsRunLoops)
                {
                    return;
                }

                scope.Dispose();
                ResetBeforeUnitTests(null);
            }

            throw new InvalidOperationException("Something asks for the UI thread without a break while the app of a test is set up");
        }, builder.WindowingSubsystemName!);
    }

    // Avalonia.Headless does the same before every test; there is no public way to it.
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod)]
    private static extern IDisposable EnterScope(AvaloniaLocator? locator);

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod)]
    private static extern void ResetBeforeUnitTests(Dispatcher? dispatcher);

    /// <summary>
    /// While the test runs an error comes out of the pump and fails it, as ever. A dispatcher that is taken down has no loop any more: what fails then had no
    /// fonts and no data either and is no error of the app.
    /// </summary>
    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        if (!args.Dispatcher.SupportsRunLoops)
        {
            args.Handled = true;
        }
    }

    /// <summary>
    /// Closes what a UI test left open – the main window too, which only hides when a person closes it – and runs what that leaves on the dispatcher. Nothing
    /// to do in the other tests.
    /// </summary>
    internal static void CloseWindows()
    {
        if (Thread.CurrentThread != _appThread || Application.Current is null)
        {
            return;
        }

        foreach (var window in Windows.Distinct().ToList())
        {
            window.Close();
            if (window is MainWindow main)
            {
                main.IsExiting = true;
                main.Close();
            }
        }

        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// A test begins. Avalonia reports a UI test as done before it takes its app down, and meanwhile every thread counts as the UI thread: a test without a
    /// window ran at the same time as the late work of the one before. So it waits until that app is gone. A UI test runs on the thread of the app and has its own.
    /// </summary>
    internal static void BeginTest()
    {
        if (Thread.CurrentThread != _appThread && !SpinWait.SpinUntil(() => Application.Current is null, TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("The app of the UI test before is still there");
        }
    }
}

/// <summary>
/// Lets the app go on inside a UI test (<c>using static KommasKorrektus.Desktop.Tests.UiLoop;</c>). The test runs on the UI thread, so nothing happens there unless the test lets
/// it. <c>Dispatcher.RunJobs</c> alone does not do that: it looks at the timers only after a job it ran, so in a window at rest no timer ever fired, however long
/// a test waited. The app has a loop that wakes up for its timers, and so has this.
/// </summary>
internal static class UiLoop
{
    /// <summary>How long <see cref="WaitUntil"/> waits at most (a runner of GitHub can be slow).</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    /// <summary>Lets the app go on until the condition holds (background work, timers); a test asserts it afterwards, for this gives up without a word.</summary>
    public static void WaitUntil(TopLevel topLevel, Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < Patience)
        {
            Settle(topLevel);
        }
    }

    /// <summary>Runs what waits, draws and gives background work and timers a moment (about 120 ms; longer: 900 ms).</summary>
    public static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 30 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            RunFor(TimeSpan.FromMilliseconds(waitLonger ? 30 : 15));
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    /// <summary>The loop of the dispatcher for a moment, where the app has it all the time: jobs run as they come, timers fire when they are due.</summary>
    public static void RunFor(TimeSpan time)
    {
        using var end = new CancellationTokenSource(time);
        Dispatcher.UIThread.MainLoop(end.Token);
    }
}
