using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;

namespace TarkovMonitor;

internal sealed class MapOverlayController : IDisposable
{
    private readonly IServiceProvider services;
    private readonly PlayerPositionStore positionStore;
    private readonly MapOverlayViewState viewState;
    private readonly MessageLog messageLog;
    private readonly Control dispatcher;
    private readonly HotkeyWindow hotkeyWindow;
    private readonly System.Windows.Forms.Timer largeMapReleaseTimer;
    private MapOverlayHotkeyBinding? heldLargeMapBinding;
    private MapOverlayForm? form;
    private bool disposed;

    public MapOverlayController(IServiceProvider services, PlayerPositionStore positionStore, Control dispatcher)
    {
        this.services = services;
        this.positionStore = positionStore;
        this.dispatcher = dispatcher;
        viewState = services.GetRequiredService<MapOverlayViewState>();
        messageLog = services.GetRequiredService<MessageLog>();

        positionStore.Changed += StateChanged;
        Properties.Settings.Default.PropertyChanged += SettingsChanged;
        MapOverlayHotkeyCoordinator.Subscribe(ApplyHotkeysAsync);

        hotkeyWindow = new HotkeyWindow(new Dictionary<MapOverlayHotkeyAction, Action>
        {
            [MapOverlayHotkeyAction.Move] = ToggleInteractionMode,
            [MapOverlayHotkeyAction.Zoom] = CycleZoom,
            [MapOverlayHotkeyAction.LargeMap] = BeginLargeMap,
        });
        largeMapReleaseTimer = new System.Windows.Forms.Timer { Interval = 33 };
        largeMapReleaseTimer.Tick += LargeMapReleaseTimer_Tick;

        var configuration = ReadConfiguredHotkeys();
        foreach (var failure in hotkeyWindow.Initialize(configuration))
            WarnRegistrationFailure(failure.Action, failure.Binding);
        UpdateLifecycle();
    }

    private MapOverlayHotkeyConfiguration ReadConfiguredHotkeys()
    {
        if (MapOverlayHotkeyConfiguration.TryCreate(
                Properties.Settings.Default.mapOverlayMoveHotkey,
                Properties.Settings.Default.mapOverlayZoomHotkey,
                Properties.Settings.Default.mapOverlayLargeHotkey,
                out var configuration,
                out _))
        {
            return configuration;
        }

        configuration = MapOverlayHotkeyConfiguration.Defaults;
        Properties.Settings.Default.mapOverlayMoveHotkey = configuration.Move.ToString();
        Properties.Settings.Default.mapOverlayZoomHotkey = configuration.Zoom.ToString();
        Properties.Settings.Default.mapOverlayLargeHotkey = configuration.LargeMap.ToString();
        Properties.Settings.Default.Save();
        messageLog.AddMessage("Invalid map-overlay shortcuts were reset to their defaults.", "warning");
        return configuration;
    }

    private Task<MapOverlayHotkeyApplyResult> ApplyHotkeysAsync(MapOverlayHotkeyConfiguration configuration)
    {
        if (disposed)
            return Task.FromResult(new MapOverlayHotkeyApplyResult(false, "The map overlay is shutting down."));
        var completion = new TaskCompletionSource<MapOverlayHotkeyApplyResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatch(() =>
        {
            var result = hotkeyWindow.TryApply(configuration);
            completion.TrySetResult(result);
        });
        return completion.Task;
    }

    private void StateChanged(object? sender, EventArgs e) => Dispatch(UpdateLifecycle);

    private void SettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "mapOverlayEnabled") Dispatch(UpdateLifecycle);
    }

    private void UpdateLifecycle()
    {
        if (disposed) return;
        if (Properties.Settings.Default.mapOverlayEnabled && positionStore.RaidActive)
        {
            EnsureForm();
        }
        else
        {
            EndLargeMap();
            if (form is { InteractionMode: false })
                DestroyForm();
        }
    }

    private void ToggleInteractionMode()
    {
        Dispatch(() =>
        {
            if (viewState.LargeMap) return;
            var overlay = EnsureForm();
            overlay.ToggleInteractionMode();
            if (!overlay.InteractionMode && (!positionStore.RaidActive ||
                !Properties.Settings.Default.mapOverlayEnabled))
                DestroyForm();
        });
    }

    private void CycleZoom()
    {
        Dispatch(() =>
        {
            if (!CanUseRaidMap() || form?.InteractionMode == true) return;
            viewState.CycleZoom();
        });
    }

    private void BeginLargeMap()
    {
        Dispatch(() =>
        {
            if (viewState.LargeMap || !CanUseRaidMap()) return;
            var overlay = EnsureForm();
            if (overlay.InteractionMode || !overlay.EnterLargeMap()) return;
            if (!hotkeyWindow.TryGetBinding(MapOverlayHotkeyAction.LargeMap, out var binding))
            {
                overlay.ExitLargeMap();
                return;
            }
            heldLargeMapBinding = binding;
            viewState.SetLargeMap(true);
            largeMapReleaseTimer.Start();
        });
    }

    private void LargeMapReleaseTimer_Tick(object? sender, EventArgs e)
    {
        if (heldLargeMapBinding is not { } binding || !binding.IsPressed())
            EndLargeMap();
    }

    private void EndLargeMap()
    {
        largeMapReleaseTimer.Stop();
        heldLargeMapBinding = null;
        if (viewState.LargeMap) viewState.SetLargeMap(false);
        form?.ExitLargeMap();
    }

    private bool CanUseRaidMap() =>
        Properties.Settings.Default.mapOverlayEnabled &&
        positionStore.RaidActive &&
        MapOverlayCatalog.Find(positionStore.Current?.MapKey ?? positionStore.ActiveMapKey) is not null;

    private MapOverlayForm EnsureForm() => form ??= new MapOverlayForm(services);

    private void DestroyForm()
    {
        form?.Dispose();
        form = null;
    }

    private void WarnRegistrationFailure(MapOverlayHotkeyAction action, MapOverlayHotkeyBinding binding) =>
        messageLog.AddMessage(
            $"Could not register {binding} for {ActionName(action)}. Another application may already be using that shortcut.",
            "warning");

    private static string ActionName(MapOverlayHotkeyAction action) => action switch
    {
        MapOverlayHotkeyAction.Move => "mini-map repositioning",
        MapOverlayHotkeyAction.Zoom => "mini-map zoom",
        _ => "the large map",
    };

    private void Dispatch(Action action)
    {
        if (disposed || dispatcher.IsDisposed) return;
        if (dispatcher.InvokeRequired) dispatcher.BeginInvoke(action);
        else action();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        positionStore.Changed -= StateChanged;
        Properties.Settings.Default.PropertyChanged -= SettingsChanged;
        MapOverlayHotkeyCoordinator.Unsubscribe(ApplyHotkeysAsync);
        largeMapReleaseTimer.Stop();
        largeMapReleaseTimer.Tick -= LargeMapReleaseTimer_Tick;
        largeMapReleaseTimer.Dispose();
        heldLargeMapBinding = null;
        viewState.SetLargeMap(false);
        hotkeyWindow.Dispose();
        DestroyForm();
    }

    private sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private const int WmHotkey = 0x0312;
        private const int FirstHotkeyId = 0x544D;
        private readonly IReadOnlyDictionary<MapOverlayHotkeyAction, Action> actions;
        private readonly Dictionary<MapOverlayHotkeyAction, MapOverlayHotkeyBinding> active = new();
        private readonly Dictionary<int, MapOverlayHotkeyAction> ids = new();

        internal HotkeyWindow(IReadOnlyDictionary<MapOverlayHotkeyAction, Action> actions)
        {
            this.actions = actions;
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
        }

        internal IReadOnlyList<(MapOverlayHotkeyAction Action, MapOverlayHotkeyBinding Binding)> Initialize(
            MapOverlayHotkeyConfiguration configuration)
        {
            var failures = new List<(MapOverlayHotkeyAction, MapOverlayHotkeyBinding)>();
            foreach (var pair in configuration.Bindings)
            {
                if (!Register(pair.Key, pair.Value))
                    failures.Add((pair.Key, pair.Value));
            }
            return failures;
        }

        internal MapOverlayHotkeyApplyResult TryApply(MapOverlayHotkeyConfiguration configuration)
        {
            var previous = active.ToArray();
            UnregisterAll();
            foreach (var pair in configuration.Bindings)
            {
                if (Register(pair.Key, pair.Value)) continue;

                UnregisterAll();
                foreach (var oldPair in previous)
                    Register(oldPair.Key, oldPair.Value);
                return new MapOverlayHotkeyApplyResult(
                    false,
                    $"Windows could not register {pair.Value} for {ActionName(pair.Key)}. The previous shortcuts are still active.");
            }
            return MapOverlayHotkeyApplyResult.Succeeded;
        }

        internal bool TryGetBinding(MapOverlayHotkeyAction action, out MapOverlayHotkeyBinding binding) =>
            active.TryGetValue(action, out binding);

        private bool Register(MapOverlayHotkeyAction action, MapOverlayHotkeyBinding binding)
        {
            var id = FirstHotkeyId + (int)action;
            if (!RegisterHotKey(
                    Handle,
                    id,
                    binding.Modifiers | MapOverlayHotkeyBinding.ModNoRepeat,
                    (uint)binding.Key))
            {
                return false;
            }
            active[action] = binding;
            ids[id] = action;
            return true;
        }

        private void UnregisterAll()
        {
            foreach (var id in ids.Keys.ToArray())
                UnregisterHotKey(Handle, id);
            ids.Clear();
            active.Clear();
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WmHotkey &&
                ids.TryGetValue(message.WParam.ToInt32(), out var action) &&
                actions.TryGetValue(action, out var callback))
            {
                callback();
                return;
            }
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            if (Handle == IntPtr.Zero) return;
            UnregisterAll();
            DestroyHandle();
        }

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint virtualKey);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr window, int id);
    }
}
