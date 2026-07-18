using System.Runtime.InteropServices;

namespace TarkovMonitor;

internal enum MapOverlayHotkeyAction
{
    Move,
    Zoom,
    LargeMap,
}

internal readonly record struct MapOverlayHotkeyBinding(uint Modifiers, Keys Key)
{
    internal const uint ModAlt = 0x0001;
    internal const uint ModControl = 0x0002;
    internal const uint ModShift = 0x0004;
    internal const uint ModWin = 0x0008;
    internal const uint ModNoRepeat = 0x4000;

    public override string ToString()
    {
        var parts = new List<string>(5);
        if ((Modifiers & ModControl) != 0) parts.Add("Ctrl");
        if ((Modifiers & ModShift) != 0) parts.Add("Shift");
        if ((Modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((Modifiers & ModWin) != 0) parts.Add("Win");
        parts.Add(Key is >= Keys.D0 and <= Keys.D9
            ? ((char)('0' + Key - Keys.D0)).ToString()
            : Key.ToString());
        return string.Join("+", parts);
    }

    internal bool IsPressed()
    {
        if (!IsKeyDown((int)Key)) return false;
        if ((Modifiers & ModControl) != 0 && !IsEitherDown(Keys.LControlKey, Keys.RControlKey)) return false;
        if ((Modifiers & ModShift) != 0 && !IsEitherDown(Keys.LShiftKey, Keys.RShiftKey)) return false;
        if ((Modifiers & ModAlt) != 0 && !IsEitherDown(Keys.LMenu, Keys.RMenu)) return false;
        if ((Modifiers & ModWin) != 0 && !IsEitherDown(Keys.LWin, Keys.RWin)) return false;
        return true;
    }

    internal static bool TryParse(string? value, out MapOverlayHotkeyBinding binding, out string error)
    {
        binding = default;
        error = "";
        if (string.IsNullOrWhiteSpace(value))
        {
            error = "A shortcut cannot be empty.";
            return false;
        }

        uint modifiers = 0;
        Keys? key = null;
        foreach (var rawPart in value.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var part = rawPart.Trim();
            if (part.Equals("ctrl", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("control", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= ModControl;
            }
            else if (part.Equals("shift", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= ModShift;
            }
            else if (part.Equals("alt", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= ModAlt;
            }
            else if (part.Equals("win", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("windows", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= ModWin;
            }
            else
            {
                if (key is not null)
                {
                    error = "A shortcut must contain exactly one non-modifier key.";
                    return false;
                }
                if (!TryParseKey(part, out var parsedKey) || IsModifierKey(parsedKey))
                {
                    error = $"'{part}' is not a supported shortcut key.";
                    return false;
                }
                key = parsedKey;
            }
        }

        if (modifiers == 0)
        {
            error = "A shortcut must include Ctrl, Shift, Alt, or Win.";
            return false;
        }
        if (key is null)
        {
            error = "A shortcut must include one non-modifier key.";
            return false;
        }

        binding = new MapOverlayHotkeyBinding(modifiers, key.Value);
        return true;
    }

    private static bool TryParseKey(string value, out Keys key)
    {
        if (value.Length == 1)
        {
            var character = char.ToUpperInvariant(value[0]);
            if (character is >= 'A' and <= 'Z')
            {
                key = Keys.A + (character - 'A');
                return true;
            }
            if (character is >= '0' and <= '9')
            {
                key = Keys.D0 + (character - '0');
                return true;
            }
        }
        return Enum.TryParse(value, true, out key) && key != Keys.None;
    }

    private static bool IsModifierKey(Keys key) =>
        key is Keys.Control or Keys.ControlKey or Keys.LControlKey or Keys.RControlKey or
            Keys.Shift or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey or
            Keys.Alt or Keys.Menu or Keys.LMenu or Keys.RMenu or
            Keys.LWin or Keys.RWin;

    private static bool IsEitherDown(Keys left, Keys right) =>
        IsKeyDown((int)left) || IsKeyDown((int)right);

    private static bool IsKeyDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}

internal sealed record MapOverlayHotkeyConfiguration(
    MapOverlayHotkeyBinding Move,
    MapOverlayHotkeyBinding Zoom,
    MapOverlayHotkeyBinding LargeMap)
{
    internal const string DefaultMove = "Ctrl+Shift+M";
    internal const string DefaultZoom = "Ctrl+Shift+Z";
    internal const string DefaultLargeMap = "Ctrl+Shift+Alt+L";

    internal static MapOverlayHotkeyConfiguration Defaults =>
        Parse(DefaultMove, DefaultZoom, DefaultLargeMap);

    internal IReadOnlyDictionary<MapOverlayHotkeyAction, MapOverlayHotkeyBinding> Bindings =>
        new Dictionary<MapOverlayHotkeyAction, MapOverlayHotkeyBinding>
        {
            [MapOverlayHotkeyAction.Move] = Move,
            [MapOverlayHotkeyAction.Zoom] = Zoom,
            [MapOverlayHotkeyAction.LargeMap] = LargeMap,
        };

    internal static bool TryCreate(
        string? move,
        string? zoom,
        string? largeMap,
        out MapOverlayHotkeyConfiguration configuration,
        out string error)
    {
        configuration = Defaults;
        if (!MapOverlayHotkeyBinding.TryParse(move, out var moveBinding, out error))
        {
            error = $"Move/resize shortcut: {error}";
            return false;
        }
        if (!MapOverlayHotkeyBinding.TryParse(zoom, out var zoomBinding, out error))
        {
            error = $"Zoom shortcut: {error}";
            return false;
        }
        if (!MapOverlayHotkeyBinding.TryParse(largeMap, out var largeMapBinding, out error))
        {
            error = $"Large-map shortcut: {error}";
            return false;
        }

        var bindings = new[] { moveBinding, zoomBinding, largeMapBinding };
        if (bindings.Distinct().Count() != bindings.Length)
        {
            error = "Each map-overlay action must use a different shortcut.";
            return false;
        }

        configuration = new MapOverlayHotkeyConfiguration(moveBinding, zoomBinding, largeMapBinding);
        error = "";
        return true;
    }

    private static MapOverlayHotkeyConfiguration Parse(string move, string zoom, string largeMap)
    {
        MapOverlayHotkeyBinding.TryParse(move, out var moveBinding, out _);
        MapOverlayHotkeyBinding.TryParse(zoom, out var zoomBinding, out _);
        MapOverlayHotkeyBinding.TryParse(largeMap, out var largeMapBinding, out _);
        return new MapOverlayHotkeyConfiguration(moveBinding, zoomBinding, largeMapBinding);
    }
}

internal sealed record MapOverlayHotkeyApplyResult(bool Success, string Error)
{
    internal static MapOverlayHotkeyApplyResult Succeeded { get; } = new(true, "");
}

internal static class MapOverlayHotkeyCoordinator
{
    internal static event Func<MapOverlayHotkeyConfiguration, Task<MapOverlayHotkeyApplyResult>>? ApplyRequested;

    internal static Task<MapOverlayHotkeyApplyResult> ApplyAsync(MapOverlayHotkeyConfiguration configuration)
    {
        var handler = ApplyRequested;
        return handler is null
            ? Task.FromResult(new MapOverlayHotkeyApplyResult(false, "The map overlay is not available."))
            : handler(configuration);
    }

    internal static void Subscribe(Func<MapOverlayHotkeyConfiguration, Task<MapOverlayHotkeyApplyResult>> handler) =>
        ApplyRequested += handler;

    internal static void Unsubscribe(Func<MapOverlayHotkeyConfiguration, Task<MapOverlayHotkeyApplyResult>> handler) =>
        ApplyRequested -= handler;
}
