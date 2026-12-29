using Avalonia.Controls;
using KommasKorrektus.Desktop;

namespace KommasKorrektus.Desktop.Tests;

/// <summary>Closing the window hides KommasKorrektus; what ends the program or the computer goes through, else the whole computer could not log off or restart.</summary>
public sealed class WindowCloseTests
{
    [Theory]
    [InlineData(WindowCloseReason.WindowClosing, false, true)]
    [InlineData(WindowCloseReason.Undefined, false, true)]
    [InlineData(WindowCloseReason.WindowClosing, true, false)]
    [InlineData(WindowCloseReason.ApplicationShutdown, false, false)]
    [InlineData(WindowCloseReason.OSShutdown, false, false)]
    public void Logging_off_or_restarting_the_computer_is_never_refused(WindowCloseReason reason, bool isExiting, bool hides) =>
        Assert.Equal(hides, MainWindow.HidesInsteadOfClosing(reason, isExiting));
}
