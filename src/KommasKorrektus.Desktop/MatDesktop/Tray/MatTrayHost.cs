// MatDesktop 0.4.4 – a copy from MatDesign, do not edit here
using Avalonia.Threading;
using DBus = Tmds.DBus.Protocol;

namespace MatDesktop;

/// <summary>
/// What shows the icons of a Linux desktop, its panel or GNOME's extension, can go and come back while a program runs: a panel that starts anew, a GNOME that unlocks the screen. The new one
/// knows no icon, and Avalonia 11 announces its own only to the first: it waits for "no owner" as null, and D-Bus says it with an empty name. This says when there is another one, so that
/// <see cref="MatTray"/> announces its icon again.
/// </summary>
internal static class MatTrayHost
{
    private const string Name = "org.kde.StatusNotifierWatcher";

    /// <summary>Calls <paramref name="another"/> on the UI thread each time something else shows the icons than before; not for the first one, which Avalonia finds itself. Until the result is disposed.</summary>
    public static IDisposable Watch(Action another)
    {
        var stop = new CancellationTokenSource();
        _ = WatchAsync(another, stop.Token);
        return new Stop(stop);
    }

    private static async Task WatchAsync(Action another, CancellationToken stop)
    {
        try
        {
            if (DBus.Address.Session is not { Length: > 0 } session)
            {
                return;
            }

            var bus = new DBus.Connection(session);
            stop.Register(bus.Dispose);
            await bus.ConnectAsync().ConfigureAwait(false);
            var went = false;
            await bus.AddMatchAsync(
                new DBus.MatchRule { Type = DBus.MessageType.Signal, Sender = "org.freedesktop.DBus", Path = "/org/freedesktop/DBus", Interface = "org.freedesktop.DBus", Member = "NameOwnerChanged", Arg0 = Name },
                static (message, _) =>
                {
                    var reader = message.GetBodyReader();
                    reader.ReadString();
                    return (Old: reader.ReadString(), New: reader.ReadString());
                },
                (exception, owner, _, _) =>
                {
                    if (exception is not null)
                    {
                        return;
                    }

                    if (owner.New.Length == 0)
                    {
                        went = true;
                    }
                    else if (went || owner.Old.Length > 0)
                    {
                        went = false;
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!stop.IsCancellationRequested)
                            {
                                another();
                            }
                        });
                    }
                },
                DBus.ObserverFlags.None,
                emitOnCapturedContext: false).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // no bus, or it went: then nothing shows an icon either; whatever it was, it must never end the program
        }
    }

    private sealed class Stop(CancellationTokenSource source) : IDisposable
    {
        public void Dispose() => source.Cancel();
    }
}
