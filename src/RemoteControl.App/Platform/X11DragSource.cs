using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace RemoteControl.App.Platform;

/// <summary>The source side of XDND: offers local files to other programs while the left button is held, on its own display connection.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe class X11DragSource
{
    private const int SelectionRequest = 30;
    private const uint Button1Mask = 256;

    public static Task DragAsync(IReadOnlyList<string> paths) => Task.Factory.StartNew(() => Run(paths), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    public static string UriList(IReadOnlyList<string> paths) => string.Concat(paths.Select(path => "file://" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString)) + "\r\n"));

    private static void Run(IReadOnlyList<string> paths)
    {
        IntPtr display = X11.Open();
        if (display == IntPtr.Zero) return;
        IntPtr window = IntPtr.Zero;
        byte* incoming = stackalloc byte[192];
        try
        {
            IntPtr root = X11.XDefaultRootWindow(display);
            window = X11.XCreateSimpleWindow(display, root, 0, 0, 1, 1, 0, 0, 0);
            IntPtr Atom(string name) => X11.XInternAtom(display, name, 0);
            IntPtr selection = Atom("XdndSelection"), uriList = Atom("text/uri-list"), aware = Atom("XdndAware"), copy = Atom("XdndActionCopy");
            IntPtr enter = Atom("XdndEnter"), position = Atom("XdndPosition"), status = Atom("XdndStatus"), leave = Atom("XdndLeave"), drop = Atom("XdndDrop"), finished = Atom("XdndFinished");
            byte[] data = Encoding.UTF8.GetBytes(UriList(paths));
            X11.XSetSelectionOwner(display, selection, window, 0);
            IntPtr target = IntPtr.Zero;
            bool accepted = false, waiting = false, dropped = false, done = false;
            (int X, int Y) last = (-1, -1);
            var sinceDrop = new Stopwatch();
            while (!done && sinceDrop.Elapsed < TimeSpan.FromSeconds(10))
            {
                while (X11.XPending(display) > 0)
                {
                    X11.XNextEvent(display, (IntPtr)incoming);
                    int type = *(int*)incoming;
                    if (type == SelectionRequest) Answer(display, incoming, uriList, data);
                    else if (type == X11.ClientMessage && *(IntPtr*)(incoming + 40) == status && *(IntPtr*)(incoming + 56) == target)
                    {
                        accepted = (*(long*)(incoming + 64) & 1) != 0;
                        waiting = false;
                    }
                    else if (type == X11.ClientMessage && *(IntPtr*)(incoming + 40) == finished) done = true;
                }
                if (!dropped)
                {
                    if (X11.XQueryPointer(display, root, out _, out _, out int x, out int y, out _, out _, out uint mask) == 0) break;
                    IntPtr found = TargetAt(display, root, aware, x, y);
                    if (found != target)
                    {
                        if (target != IntPtr.Zero) Send(display, target, leave, window, 0, 0, 0, 0);
                        target = found;
                        accepted = waiting = false;
                        last = (-1, -1);
                        if (target != IntPtr.Zero) Send(display, target, enter, window, 5L << 24, uriList, 0, 0);
                    }
                    if (target != IntPtr.Zero && !waiting && last != (x, y))
                    {
                        Send(display, target, position, window, 0, ((long)x << 16) | (uint)y, 0, copy);
                        last = (x, y);
                        waiting = true;
                    }
                    if ((mask & Button1Mask) == 0)
                    {
                        if (target == IntPtr.Zero) break;
                        if (waiting && !sinceDrop.IsRunning) sinceDrop.Start();
                        if (!waiting || sinceDrop.Elapsed > TimeSpan.FromSeconds(1))
                        {
                            Send(display, target, accepted ? drop : leave, window, 0, 0, 0, 0);
                            if (!accepted) done = true;
                            dropped = true;
                            sinceDrop.Restart();
                        }
                    }
                }
                X11.XFlush(display);
                Thread.Sleep(10);
            }
        }
        finally
        {
            if (window != IntPtr.Zero) X11.XDestroyWindow(display, window);
            X11.Close(display);
        }
    }

    private static IntPtr TargetAt(IntPtr display, IntPtr root, IntPtr aware, int x, int y)
    {
        IntPtr current = root;
        for (int depth = 0; depth < 32; depth++)
        {
            if (X11.XTranslateCoordinates(display, root, current, x, y, out _, out _, out IntPtr child) == 0 || child == IntPtr.Zero) break;
            current = child;
            if (X11.XGetWindowProperty(display, current, aware, 0, 1, 0, IntPtr.Zero, out IntPtr type, out _, out _, out _, out IntPtr value) != 0) continue;
            if (value != IntPtr.Zero) X11.XFree(value);
            if (type != IntPtr.Zero) return current;
        }
        return IntPtr.Zero;
    }

    private static void Answer(IntPtr display, byte* request, IntPtr uriList, byte[] data)
    {
        IntPtr requestor = *(IntPtr*)(request + 40), selection = *(IntPtr*)(request + 48), wanted = *(IntPtr*)(request + 56), property = *(IntPtr*)(request + 64);
        if (wanted == uriList && property != IntPtr.Zero)
            fixed (byte* bytes = data) X11.XChangeProperty(display, requestor, property, uriList, 8, 0, (IntPtr)bytes, data.Length);
        else property = IntPtr.Zero;
        byte* reply = stackalloc byte[192];
        new Span<byte>(reply, 192).Clear();
        *(int*)reply = X11.SelectionNotify;
        *(IntPtr*)(reply + 32) = requestor;
        *(IntPtr*)(reply + 40) = selection;
        *(IntPtr*)(reply + 48) = wanted;
        *(IntPtr*)(reply + 56) = property;
        *(IntPtr*)(reply + 64) = *(IntPtr*)(request + 72);
        X11.XSendEvent(display, requestor, 0, IntPtr.Zero, (IntPtr)reply);
    }

    private static void Send(IntPtr display, IntPtr destination, IntPtr messageType, long l0, long l1, long l2, long l3, long l4)
    {
        byte* message = stackalloc byte[192];
        new Span<byte>(message, 192).Clear();
        *(int*)message = X11.ClientMessage;
        *(IntPtr*)(message + 32) = destination;
        *(IntPtr*)(message + 40) = messageType;
        *(int*)(message + 48) = 32;
        long* data = (long*)(message + 56);
        data[0] = l0;
        data[1] = l1;
        data[2] = l2;
        data[3] = l3;
        data[4] = l4;
        X11.XSendEvent(display, destination, 0, IntPtr.Zero, (IntPtr)message);
    }
}

internal static partial class X11
{
    [LibraryImport(Library)]
    internal static partial IntPtr XCreateSimpleWindow(IntPtr display, IntPtr parent, int x, int y, uint width, uint height, uint borderWidth, nuint border, nuint background);

    [LibraryImport(Library)]
    internal static partial int XDestroyWindow(IntPtr display, IntPtr window);

    [LibraryImport(Library)]
    internal static partial int XSetSelectionOwner(IntPtr display, IntPtr selection, IntPtr owner, nint time);

    [LibraryImport(Library)]
    internal static partial int XQueryPointer(IntPtr display, IntPtr window, out IntPtr root, out IntPtr child, out int rootX, out int rootY, out int x, out int y, out uint mask);
}
