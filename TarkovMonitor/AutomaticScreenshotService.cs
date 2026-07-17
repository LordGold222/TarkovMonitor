using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace TarkovMonitor;

internal sealed class AutomaticScreenshotService : IDisposable
{
    private readonly GameWatcher gameWatcher;
    private readonly System.Threading.Timer timer;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private ScreenshotKeyBinding? binding;
    private bool raidActive;
    private long nextCapture;
    private bool disposed;

    public AutomaticScreenshotService(GameWatcher gameWatcher)
    {
        this.gameWatcher = gameWatcher;
        gameWatcher.ControlSettings += ControlSettingsChanged;
        gameWatcher.RaidStarted += RaidStarted;
        gameWatcher.RaidEnded += RaidEnded;
        gameWatcher.RaidExited += RaidExited;
        Properties.Settings.Default.PropertyChanged += SettingsChanged;
        timer = new(_ => Tick(), null, 500, 500);
    }

    internal void Tick()
    {
        if (disposed || !raidActive || !Properties.Settings.Default.automaticScreenshotsEnabled ||
            binding is null || !IsEscapeFromTarkovForeground())
        {
            return;
        }
        var now = clock.ElapsedMilliseconds;
        if (now < Interlocked.Read(ref nextCapture))
        {
            return;
        }
        binding.Send();
        ScheduleNext(now);
    }

    private void RaidStarted(object? sender, RaidInfoEventArgs e)
    {
        raidActive = true;
        Interlocked.Exchange(ref nextCapture, 0);
    }

    private void RaidEnded(object? sender, RaidInfoEventArgs e) => raidActive = false;
    private void RaidExited(object? sender, RaidExitedEventArgs e) => raidActive = false;

    private void SettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "automaticScreenshotsEnabled" or "automaticScreenshotIntervalSeconds")
        {
            Interlocked.Exchange(ref nextCapture, 0);
        }
    }

    private void ControlSettingsChanged(object? sender, ControlSettingsEventArgs e)
    {
        binding = ScreenshotKeyBinding.TryParse(e.ControlSettings);
    }

    private void ScheduleNext(long now)
    {
        var seconds = Math.Clamp(Properties.Settings.Default.automaticScreenshotIntervalSeconds, 5, 300);
        Interlocked.Exchange(ref nextCapture, now + seconds * 1000L);
    }

    private static bool IsEscapeFromTarkovForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        GetWindowThreadProcessId(foreground, out var processId);
        try
        {
            return Process.GetProcessById((int)processId).ProcessName.Equals(
                "EscapeFromTarkov", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Dispose();
        gameWatcher.ControlSettings -= ControlSettingsChanged;
        gameWatcher.RaidStarted -= RaidStarted;
        gameWatcher.RaidEnded -= RaidEnded;
        gameWatcher.RaidExited -= RaidExited;
        Properties.Settings.Default.PropertyChanged -= SettingsChanged;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}

internal sealed class ScreenshotKeyBinding
{
    private readonly ushort[] keys;
    private ScreenshotKeyBinding(ushort[] keys) => this.keys = keys;

    public static ScreenshotKeyBinding? TryParse(JsonNode settings)
    {
        try
        {
            var binding = settings["keyBindings"]?.AsArray()
                .FirstOrDefault(node => node?["keyName"]?.GetValue<string>() == "MakeScreenshot");
            var variant = binding?["variants"]?.AsArray().FirstOrDefault(node =>
                node?["isAxis"]?.GetValue<bool>() != true && node?["keyCode"]?.AsArray().Count > 0);
            var names = variant?["keyCode"]?.AsArray().Select(node => node!.GetValue<string>()).ToArray();
            if (names is null || names.Length == 0 || names.Any(name => name is "SysReq" or "Print" || name.StartsWith("Mouse")))
                return null;

            var parsed = names.Select(ParseKey).ToArray();
            if (parsed.Any(key => key == Keys.None)) return null;
            var ordinary = parsed.Count(key => key is not (Keys.ControlKey or Keys.LControlKey or Keys.RControlKey
                or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey or Keys.Menu or Keys.LMenu or Keys.RMenu));
            return ordinary == 1 ? new(parsed.Select(key => (ushort)key).ToArray()) : null;
        }
        catch
        {
            return null;
        }
    }

    private static Keys ParseKey(string name)
    {
        var aliases = new Dictionary<string, Keys>(StringComparer.OrdinalIgnoreCase)
        {
            ["LeftControl"] = Keys.LControlKey, ["RightControl"] = Keys.RControlKey,
            ["LeftShift"] = Keys.LShiftKey, ["RightShift"] = Keys.RShiftKey,
            ["LeftAlt"] = Keys.LMenu, ["RightAlt"] = Keys.RMenu,
            ["BackQuote"] = Keys.Oemtilde, ["Minus"] = Keys.OemMinus, ["Equals"] = Keys.Oemplus,
        };
        if (aliases.TryGetValue(name, out var alias)) return alias;
        if (name.StartsWith("Alpha") && name.Length == 6 && char.IsDigit(name[5]))
            return Keys.D0 + (name[5] - '0');
        return Enum.TryParse<Keys>(name, true, out var key) ? key : Keys.None;
    }

    public void Send()
    {
        var inputs = new List<INPUT>();
        inputs.AddRange(keys.Select(KeyDown));
        inputs.AddRange(keys.Reverse().Select(KeyUp));
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    private static INPUT KeyDown(ushort key) => KeyboardInput(key, 0);
    private static INPUT KeyUp(ushort key) => KeyboardInput(key, 0x0002);
    private static INPUT KeyboardInput(ushort key, uint flags) => new()
    {
        type = 1,
        union = new INPUTUNION { keyboard = new KEYBDINPUT { virtualKey = key, flags = flags } }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public INPUTUNION union; }
    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mouse;
        [FieldOffset(0)] public KEYBDINPUT keyboard;
        [FieldOffset(0)] public HARDWAREINPUT hardware;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint flags;
        public uint time;
        public UIntPtr extraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort virtualKey;
        public ushort scanCode;
        public uint flags;
        public uint time;
        public UIntPtr extraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint message;
        public ushort parameterLow;
        public ushort parameterHigh;
    }
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
