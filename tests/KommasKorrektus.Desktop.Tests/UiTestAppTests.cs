using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using static KommasKorrektus.Desktop.Tests.UiLoop;

namespace KommasKorrektus.Desktop.Tests;

/// <summary>
/// What the UI tests stand on: the pump that lets the app go on (<see cref="UiLoop"/>) and the end of a test's app (<see cref="UiTestApp"/>), after
/// which the next test finds a sound one.
/// </summary>
public sealed class UiTestAppTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [AvaloniaFact]
    public void A_timer_fires_while_nothing_else_happens_on_the_UI_thread()
    {
        using var data = new TestData();
        var window = new Window { Width = 300, Height = 200, Content = new TextBlock { Text = "KommasKorrektus" } };
        window.Show();
        Settle(window, waitLonger: true); // drawn; nothing is left to do
        var ticks = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) => ticks++;
        timer.Start();

        WaitUntil(window, () => ticks >= 2);

        timer.Stop();
        Assert.True(ticks >= 2, $"{ticks} ticks");
    }

    [Fact]
    public async Task Work_that_fails_after_a_UI_test_leaves_the_next_one_a_sound_app()
    {
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(UiTestApp).Assembly);
        await session.Dispatch(() =>
        {
            new Window { Content = new TextBlock { Text = "first" } }.Show();
            Dispatcher.UIThread.Post(() => throw new InvalidOperationException("late"), DispatcherPriority.Background);
        }, CancellationToken.None);

        // its fonts are there ("The given key 'fonts:SystemFonts' was not present") …
        await session.Dispatch(() => new Window { Content = new TextBlock { Text = "second" } }.Show(), CancellationToken.None);

        // … and an await comes back to its dispatcher (it waited forever for the one of the first)
        var isBack = session.Dispatch(async () =>
        {
            await Task.Delay(1);
            return Dispatcher.UIThread.CheckAccess();
        }, CancellationToken.None);
        Assert.True(await isBack.WaitAsync(Patience));
    }

    [Fact]
    public async Task A_test_begins_only_when_the_app_of_the_UI_test_before_is_down()
    {
        using (new TestData())
        {
            // the first one of a run takes longer than the late work below
        }

        using var late = new ManualResetEventSlim();
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(UiTestApp).Assembly);
        await session.Dispatch(() => Dispatcher.UIThread.Post(() =>
        {
            Thread.Sleep(300);
            late.Set();
        }, DispatcherPriority.Background), CancellationToken.None);

        using var data = new TestData();
        Assert.True(late.IsSet);
        Assert.Null(Application.Current);
    }

    [AvaloniaFact]
    public void The_end_of_a_test_closes_its_windows()
    {
        var closed = 0;
        using (new TestData())
        {
            var window = new MainWindow();
            window.Closed += (_, _) => closed++;
            window.ShowFromTray();
            Settle(window);
            window.Close(); // the main window stays: closing it hides it or asks the app to end
            Assert.Equal(0, closed);
        }

        Assert.Equal(1, closed);
    }
}
