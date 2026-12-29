// MatDesktop 0.4.4 – a copy from MatDesign, do not edit here
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

#pragma warning disable CS0618 // DataObject: the constructor of DragEventArgs for the newer form of the data is Avalonia's own; the pages see both forms

namespace MatDesktop;

/// <summary>
/// Linux: files dragged from another program, the file manager above all, into a window. Avalonia 11 knows no drag and drop between programs there: what a page did with files that somebody dropped never
/// happened. This speaks the protocol of X11 for it (XDND; a Wayland desktop translates for the programs that run through Xwayland, as these do) and raises the events of <see cref="DragDrop"/> the way
/// Avalonia does on Windows and macOS, so that a program needs no line of its own. Every <see cref="MatWindow"/> does it; for another window call <see cref="Take"/>. Only files: a text or a picture out of
/// another program is refused. Dragging files out of a window stays what it is there: it reaches only the own program.
/// </summary>
public sealed class MatFileDrop
{
    private const string X11 = "libX11.so.6";
    private const int SelectionNotify = 31, PropertyNotify = 28, ClientMessage = 33;

    private static readonly Dictionary<nuint, MatFileDrop> Windows = [];
    private static readonly Filter OnMessage = Message; // a field: the system keeps a pointer to it

    private readonly Window _window;
    private readonly nint _display;
    private readonly nuint _id;

    private nuint _source;
    private bool _offersFiles, _isWelcome;
    private Task? _reading;
    private IDataObject? _files;
    private Interactive? _target;
    private Point _at;

    private MatFileDrop(Window window, nint display, nuint id) => (_window, _display, _id) = (window, display, id);

    /// <summary>Lets files be dropped on <paramref name="window"/>; its controls say where, with <see cref="DragDrop.AllowDropProperty"/>. Does nothing on Windows and macOS, and nothing the second time.</summary>
    public static void Take(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!OperatingSystem.IsLinux() || nint.Size != 8 || window.TryGetPlatformHandle() is not { HandleDescriptor: "XID", Handle: var handle } || Windows.ContainsKey((nuint)handle)
            || DisplayOf(window) is not (not 0 and var display))
        {
            return;
        }

        var drop = new MatFileDrop(window, display, (nuint)handle);
        Windows.Add(drop._id, drop);
        _XRegisterFilterByType(display, drop._id, ClientMessage, ClientMessage, OnMessage, 0);
        XChangeProperty(display, drop._id, drop.Atom("XdndAware"), 4, 32, 0, [5], 1); // 4: an atom, 5: the version of the protocol
        window.Closed += (_, _) =>
        {
            Windows.Remove(drop._id);
            _XUnregisterFilter(display, drop._id, OnMessage, 0);
        };
    }

    /// <summary>
    /// The connection on which Avalonia hears the messages for its windows: the other program sends them to whoever made the window, so a connection of its own would hear none. Avalonia tells it to nobody;
    /// should a later one keep it elsewhere, no window takes files and everything else is as it was.
    /// </summary>
    [DynamicDependency("_x11", "Avalonia.X11.X11Window", "Avalonia.X11")]
    [DynamicDependency("Display", "Avalonia.X11.X11Info", "Avalonia.X11")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Both members are kept by the attributes above.")]
    private static nint DisplayOf(Window window)
    {
        var implementation = window.PlatformImpl;
        var x11 = implementation?.GetType().GetField("_x11", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(implementation);
        return x11?.GetType().GetProperty("Display")?.GetValue(x11) is nint display ? display : 0;
    }

    // ---- what the other program says

    /// <summary>Every message for one of the windows, on the thread of the user interface; 1: it is dealt with, Avalonia does not see it.</summary>
    private static int Message(nint display, nuint window, nint message, nint data)
    {
        try
        {
            return Windows.TryGetValue(window, out var drop) && drop.Hear(message) ? 1 : 0;
        }
        catch (Exception)
        {
            return 0; // nothing may pass through the code of the system that called this
        }
    }

    private bool Hear(nint message)
    {
        // XClientMessageEvent: the type of the message at 40, five numbers from 56 on; the first one is always the window of the other program
        var type = (nuint)Marshal.ReadIntPtr(message, 40);
        nint Number(int index) => Marshal.ReadIntPtr(message, 56 + (index * 8));
        var from = (nuint)Number(0);
        if (type == Atom("XdndEnter"))
        {
            Leave();
            _source = from;
            var forms = (Number(1) & 1) != 0 ? Atoms(from, Atom("XdndTypeList")) : [(nuint)Number(2), (nuint)Number(3), (nuint)Number(4)];
            _offersFiles = forms.Contains(Atom("text/uri-list"));
        }
        else if (type == Atom("XdndPosition"))
        {
            if (from == _source)
            {
                var place = Number(2);
                XTranslateCoordinates(_display, XDefaultRootWindow(_display), _id, (int)((place >> 16) & 0xffff), (int)(place & 0xffff), out var x, out var y, out _);
                _at = new Point(x / _window.RenderScaling, y / _window.RenderScaling);
                Answer(from, (nuint)Number(3));
            }
        }
        else if (type == Atom("XdndLeave"))
        {
            Leave();
        }
        else if (type == Atom("XdndDrop"))
        {
            Drop(from, (nuint)Number(2));
        }
        else
        {
            return false;
        }

        return true;
    }

    private void Leave()
    {
        if (_target is not null)
        {
            Raise(DragDrop.DragLeaveEvent, DragDropEffects.None);
        }

        (_source, _offersFiles, _isWelcome, _reading, _files, _target) = (0, false, false, null, null, null);
    }

    /// <summary>Says whether the files are welcome at this place. The first time they are read before: a page looks at them while they are still held over it.</summary>
    private async void Answer(nuint source, nuint time)
    {
        try
        {
            await ReadAsync(time);
            if (_source != source)
            {
                return;
            }

            // as Avalonia does it: the control under the pointer, and a move from one to the next is a leave and an enter
            var target = _files is null || _window.OwnedWindows.Any(owned => owned is { IsDialog: true, IsVisible: true })
                ? null
                : (_window.InputHitTest(_at) as Visual)?.GetSelfAndVisualAncestors().OfType<Interactive>().FirstOrDefault();
            target = target is not null && DragDrop.GetAllowDrop(target) ? target : null;
            var isNew = target != _target;
            if (isNew && _target is not null)
            {
                Raise(DragDrop.DragLeaveEvent, DragDropEffects.None);
            }

            _target = target;
            var effect = Raise(isNew ? DragDrop.DragEnterEvent : DragDrop.DragOverEvent, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
            _isWelcome = effect != DragDropEffects.None;
            Send(source, "XdndStatus", _isWelcome ? 3 : 2, _isWelcome ? Action(effect) : 0); // 2: tell every move
        }
        catch (Exception)
        {
            // a page that fails while something is held over it must not end the program; the other one takes no answer for a no
        }
    }

    private async void Drop(nuint source, nuint time)
    {
        var effect = DragDropEffects.None;
        try
        {
            await ReadAsync(time);
            if (_source == source && _isWelcome)
            {
                effect = Raise(DragDrop.DropEvent, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
                _target = null;
            }
        }
        catch (Exception)
        {
            effect = DragDropEffects.None;
        }

        Send(source, "XdndFinished", effect != DragDropEffects.None ? 1 : 0, effect != DragDropEffects.None ? Action(effect) : 0);
        if (_source == source)
        {
            Leave();
        }
    }

    private DragDropEffects Raise(RoutedEvent<DragEventArgs> what, DragDropEffects offered)
    {
        if (_target is null || _files is null || _window.TranslatePoint(_at, _target) is not { } at)
        {
            return DragDropEffects.None;
        }

        var e = new DragEventArgs(what, _files, _target, at, KeyModifiers.None) { DragEffects = offered };
        _target.RaiseEvent(e);
        return e.DragEffects;
    }

    // ---- what the other program gets

    private nuint Action(DragDropEffects effect) =>
        Atom((effect & DragDropEffects.Copy) != 0 ? "XdndActionCopy" : (effect & DragDropEffects.Move) != 0 ? "XdndActionMove" : "XdndActionLink");

    private void Send(nuint to, string what, nint flags, nuint action)
    {
        var message = Marshal.AllocHGlobal(192);
        try
        {
            for (var at = 0; at < 192; at += 8)
            {
                Marshal.WriteInt64(message, at, 0);
            }

            Marshal.WriteInt32(message, 0, ClientMessage);
            Marshal.WriteIntPtr(message, 24, _display);
            Marshal.WriteIntPtr(message, 32, (nint)to);
            Marshal.WriteIntPtr(message, 40, (nint)Atom(what));
            Marshal.WriteInt32(message, 48, 32);
            Marshal.WriteIntPtr(message, 56, (nint)_id);
            Marshal.WriteIntPtr(message, 64, flags);
            Marshal.WriteIntPtr(message, what == "XdndFinished" ? 72 : 88, (nint)action);
            XSendEvent(_display, to, 0, 0, message);
            XFlush(_display);
        }
        finally
        {
            Marshal.FreeHGlobal(message);
        }
    }

    private nuint Atom(string name) => XInternAtom(_display, name, 0);

    private nuint[] Atoms(nuint window, nuint property)
    {
        if (XGetWindowProperty(_display, window, property, 0, 1024, 0, 4, out _, out _, out var count, out _, out var data) != 0 || data == 0)
        {
            return [];
        }

        var atoms = new nint[(int)count];
        Marshal.Copy(data, atoms, 0, atoms.Length);
        XFree(data);
        return [.. atoms.Select(atom => (nuint)atom)];
    }

    // ---- the files

    private Task ReadAsync(nuint time) => _reading ??= _offersFiles ? FetchAsync(_source, time) : Task.CompletedTask;

    private async Task FetchAsync(nuint source, nuint time)
    {
        var items = new List<IStorageItem>();
        foreach (var path in await Task.Run(() => Paths(Ask(time))))
        {
            // as an address: from a path Avalonia makes a folder whose path ends with a slash, and its name would be empty
            var address = new Uri("file://" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString)));
            IStorageItem? item = Directory.Exists(path) ? await _window.StorageProvider.TryGetFolderFromPathAsync(address) : null;
            item ??= await _window.StorageProvider.TryGetFileFromPathAsync(address);
            if (item is not null)
            {
                items.Add(item);
            }
        }

        if (_source == source && items.Count > 0)
        {
            var files = new DataObject();
            files.Set(DataFormats.Files, items);
            _files = files;
        }
    }

    /// <summary>The paths in a list of addresses, one in each line; what is no file of this computer is left out.</summary>
    internal static IReadOnlyList<string> Paths(string list) =>
        [.. list.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Uri.TryCreate(line.Trim(), UriKind.Absolute, out var address) && address.IsFile ? Uri.UnescapeDataString(address.AbsolutePath).TrimEnd('/') : string.Empty)
            .Where(path => File.Exists(path) || Directory.Exists(path))];

    /// <summary>Asks the other program for the list, on a connection of its own: the answer may take a moment, and the user interface does not wait for it. Empty when none came within two seconds.</summary>
    private static string Ask(nuint time)
    {
        var display = XOpenDisplay(0);
        if (display == 0)
        {
            return string.Empty;
        }

        var answer = Marshal.AllocHGlobal(192);
        try
        {
            var until = Environment.TickCount64 + 2000;
            var window = XCreateSimpleWindow(display, XDefaultRootWindow(display), 0, 0, 1, 1, 0, 0, 0);
            XSelectInput(display, window, 0x400000); // changes of a property: a long list comes in parts
            var place = XInternAtom(display, "MAT_DROP", 0);
            XConvertSelection(display, XInternAtom(display, "XdndSelection", 0), XInternAtom(display, "text/uri-list", 0), place, window, time);
            if (!Await(display, answer, SelectionNotify, until) || Marshal.ReadIntPtr(answer, 56) == 0)
            {
                return string.Empty;
            }

            var first = Part(display, window, place, out var form);
            if (form != XInternAtom(display, "INCR", 0))
            {
                return Encoding.UTF8.GetString(first);
            }

            using var all = new MemoryStream();
            while (Await(display, answer, PropertyNotify, until + 10000))
            {
                if ((nuint)Marshal.ReadIntPtr(answer, 40) != place || Marshal.ReadInt32(answer, 56) != 0)
                {
                    continue; // another property, or this one was taken away
                }

                var part = Part(display, window, place, out _);
                if (part.Length == 0)
                {
                    return Encoding.UTF8.GetString(all.ToArray());
                }

                all.Write(part);
            }

            return string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(answer);
            XCloseDisplay(display);
        }
    }

    private static bool Await(nint display, nint answer, int type, long until)
    {
        while (true)
        {
            while (XPending(display) > 0)
            {
                XNextEvent(display, answer);
                if (Marshal.ReadInt32(answer) == type)
                {
                    return true;
                }
            }

            var left = until - Environment.TickCount64;
            if (left <= 0)
            {
                return false;
            }

            var wait = new PollItem { File = XConnectionNumber(display), Events = 1 };
            _ = poll(ref wait, 1, (int)left);
        }
    }

    private static byte[] Part(nint display, nuint window, nuint place, out nuint form)
    {
        if (XGetWindowProperty(display, window, place, 0, int.MaxValue / 4, 1, 0, out form, out var bits, out var count, out _, out var data) != 0 || data == 0)
        {
            return [];
        }

        var part = new byte[bits == 8 ? (int)count : 0];
        Marshal.Copy(data, part, 0, part.Length);
        XFree(data);
        return part;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Filter(nint display, nuint window, nint message, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct PollItem
    {
        public int File;
        public short Events;
        public short Result;
    }

    [DllImport("libc")] private static extern int poll(ref PollItem items, nuint count, int timeout);
    [DllImport(X11)] private static extern nint XOpenDisplay(nint name);
    [DllImport(X11)] private static extern int XCloseDisplay(nint display);
    [DllImport(X11)] private static extern int XConnectionNumber(nint display);
    [DllImport(X11)] private static extern nuint XDefaultRootWindow(nint display);
    [DllImport(X11)] private static extern nuint XCreateSimpleWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint border, nuint borderColor, nuint background);
    [DllImport(X11)] private static extern int XSelectInput(nint display, nuint window, nint mask);
    [DllImport(X11)] private static extern nuint XInternAtom(nint display, [MarshalAs(UnmanagedType.LPStr)] string name, int onlyIfExists);
    [DllImport(X11)] private static extern int XChangeProperty(nint display, nuint window, nuint property, nuint type, int format, int mode, nuint[] data, int count);
    [DllImport(X11)] private static extern int XGetWindowProperty(nint display, nuint window, nuint property, nint offset, nint length, int delete, nuint wanted, out nuint type, out int format, out nuint count, out nuint left, out nint data);
    [DllImport(X11)] private static extern int XConvertSelection(nint display, nuint selection, nuint target, nuint property, nuint requestor, nuint time);
    [DllImport(X11)] private static extern int XTranslateCoordinates(nint display, nuint from, nuint to, int x, int y, out int newX, out int newY, out nuint child);
    [DllImport(X11)] private static extern int XSendEvent(nint display, nuint window, int propagate, nint mask, nint message);
    [DllImport(X11)] private static extern int XPending(nint display);
    [DllImport(X11)] private static extern int XNextEvent(nint display, nint message);
    [DllImport(X11)] private static extern int XFlush(nint display);
    [DllImport(X11)] private static extern int XFree(nint data);
    [DllImport(X11)] private static extern void _XRegisterFilterByType(nint display, nuint window, int first, int last, Filter filter, nint data);
    [DllImport(X11)] private static extern void _XUnregisterFilter(nint display, nuint window, Filter filter, nint data);
}
