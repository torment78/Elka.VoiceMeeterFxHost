using System.Runtime.InteropServices;

namespace Elka.VoiceMeeterFxHost.App;

// Never take an HWND, Windows message, or keyboard scan code from a client.
// Every target must belong to this particular JUCE editor and its process.
internal sealed class RemoteEditorTarget
{
    [StructLayout(LayoutKind.Sequential)] private struct ClientRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Pixel { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint h, out ClientRect r);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint h, string key);
    [DllImport("user32.dll")] private static extern nint ChildWindowFromPointEx(nint parent, Pixel point, uint flags);
    [DllImport("user32.dll")] private static extern int MapWindowPoints(nint from, nint to, ref Pixel point, int count);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint h, uint message, nint wp, nint lp);

    internal readonly nint Window;
    internal readonly int Pid;
    internal readonly nint Identity;
    private readonly bool _parked;
    private readonly Action<nint>? _guardDrag;
    private long _sequence;
    internal long LastSequence => _sequence;
    private nint _mouse, _keyboard;
    private nint _postedReceipt;
    private const string DragReceipt = "ElkaFxHost.DragReceipt";
    private int _button;
    private Pixel _last;
    private readonly HashSet<int> _keys = [];

    internal RemoteEditorTarget(nint window, int pid, Action<nint>? guardDrag = null, bool parked = false)
    {
        Window = window;
        Pid = pid;
        _parked = parked;
        _guardDrag = guardDrag;
        Identity = GetProp(window, "ElkaFxHost.PluginEditor");
        if (window == 0 || Identity == 0 || !Valid(window)) throw new RemoteFault("EDITOR_CLOSED", "Editor unavailable.");
    }

    private bool Valid(nint target) => target != 0 && (target == Window || IsChild(Window, target)) &&
        GetWindowThreadProcessId(target, out var owner) != 0 && owner == Pid &&
        GetProp(Window, "ElkaFxHost.PluginEditor") == Identity && IsWindowVisible(Window) &&
        (!_parked || GetProp(Window, "ElkaFxHost.ParkedEditor") != 0);

    internal bool IsCurrent => Valid(Window);
    internal bool MoveQueued => _postedReceipt != 0 && Valid(_mouse) && GetProp(_mouse, DragReceipt) == _postedReceipt;

    internal (int Width, int Height) Size()
    {
        if (!Valid(Window) || IsIconic(Window) || !GetClientRect(Window, out var r) || r.Right <= 0 || r.Bottom <= 0)
            throw new RemoteFault("EDITOR_CLOSED", "Open or restore the local editor.");
        return (r.Right, r.Bottom);
    }

    private void Send(nint target, uint message, int wp, int lp)
    {
        if (!Valid(target) || !PostMessageW(target, message, wp, lp))
            throw new RemoteFault("INPUT_UNAVAILABLE", "This editor cannot receive background input.");
    }

    private static int Pack(Pixel p) => (p.X & 65535) | (p.Y << 16);
    private int Modifiers => (_keys.Contains(16) ? 4 : 0) | (_keys.Contains(17) ? 8 : 0);
    private static int Key(string key) => key switch
    {
        "Shift" => 16, "Control" => 17, "Enter" => 13, "Escape" => 27, "Backspace" => 8,
        "Space" => 32, "Left" => 37, "Up" => 38, "Right" => 39, "Down" => 40, "Delete" => 46,
        [>= '0' and <= '9'] or [>= 'A' and <= 'Z'] => key[0],
        _ => throw RemoteRequest.Invalid("key")
    };

    internal void Input(RemoteRequest request)
    {
        int seq = request.Int("sequence", 1, int.MaxValue);
        if (seq <= _sequence) throw new RemoteFault("STALE_INPUT", "Use an increasing sequence.");
        _sequence = seq;
        var (width, height) = Size();
        var action = request.Required("action");
        if (action is "keyDown" or "keyUp")
        {
            if (!Valid(_keyboard)) throw new RemoteFault("INPUT_UNAVAILABLE", "Select an editor control first.");
            int key = Key(request.Required("key"));
            bool down = action == "keyDown";
            if (down == _keys.Contains(key)) throw RemoteRequest.Invalid("key state");
            Send(_keyboard, down ? 0x100u : 0x101u, key, down ? 1 : unchecked((int)0xc0000001));
            if (down) _keys.Add(key); else _keys.Remove(key);
            return;
        }
        var p = new Pixel { X = (int)Math.Round(request.Normalized("x") * (width - 1)),
            Y = (int)Math.Round(request.Normalized("y") * (height - 1)) };
        var target = _mouse;
        if (target == 0)
        {
            target = Window;
            for (int i = 0; i < 16; ++i)
            {
                var local = p;
                MapWindowPoints(Window, target, ref local, 1);
                var child = ChildWindowFromPointEx(target, local, 7);
                if (child == 0 || child == target || !Valid(child)) break;
                target = child;
            }
        }
        if (action == "wheel")
        {
            int delta = request.Int("delta", -1200, 1200);
            MapWindowPoints(Window, 0, ref p, 1);
            Send(target, 0x20A, (delta << 16) | _button | Modifiers, Pack(p));
            return;
        }
        MapWindowPoints(Window, target, ref p, 1);
        _last = p;
        if (action == "pointerMove")
        {
            var receipt = _mouse == 0 ? 0 : GetProp(target, DragReceipt);
            Send(target, 0x200, _button | Modifiers, Pack(p));
            _postedReceipt = receipt;
            return;
        }
        int button = request.Required("button") switch { "left" => 1, "right" => 2, _ => throw RemoteRequest.Invalid("button") };
        uint downMessage = button == 1 ? 0x201u : 0x204u;
        if (action == "pointerUp")
        {
            if (_button != button) throw RemoteRequest.Invalid("button state");
            Send(target, downMessage + 1, Modifiers, Pack(p));
            _postedReceipt = 0;
            _mouse = 0; _button = 0;
            return;
        }
        if (action is not ("pointerDown" or "click" or "doubleClick") || _button != 0 ||
            (_keys.Count != 0 && target != _keyboard)) throw RemoteRequest.Invalid("action");
        if (action == "pointerDown") _guardDrag?.Invoke(target);
        Send(target, downMessage, button | Modifiers, Pack(p));
        _keyboard = _mouse = target;
        _button = button;
        if (action == "pointerDown") return;
        Send(target, downMessage + 1, Modifiers, Pack(p));
        if (action == "doubleClick")
        {
            Send(target, downMessage + 2, button | Modifiers, Pack(p));
            Send(target, downMessage + 1, Modifiers, Pack(p));
        }
        _mouse = 0; _button = 0;
    }

    internal void Release()
    {
        if (_mouse != 0 && Valid(_mouse)) PostMessageW(_mouse, _button == 1 ? 0x202u : 0x205u, 0, Pack(_last));
        if (Valid(_keyboard))
            foreach (int key in _keys) PostMessageW(_keyboard, 0x101, key, unchecked((int)0xc0000001));
        _keys.Clear();
        _postedReceipt = 0;
        _mouse = _keyboard = 0; _button = 0;
    }
}
