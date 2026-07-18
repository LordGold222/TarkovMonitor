using Microsoft.AspNetCore.Components.WebView.WindowsForms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace TarkovMonitor;

internal sealed class MapOverlayForm : Form
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;

    private readonly BlazorWebView webView;
    private readonly PlayerPositionStore positionStore;
    private readonly GameWatcher gameWatcher;
    private readonly System.Windows.Forms.Timer foregroundTimer;
    private bool interactionMode;
    private bool savingPlacement;
    private bool webViewSuspended;
    private bool largeMapMode;
    private Rectangle minimapBounds;
    private bool disposed;

    public MapOverlayForm(IServiceProvider services)
    {
        positionStore = services.GetRequiredService<PlayerPositionStore>();
        gameWatcher = services.GetRequiredService<GameWatcher>();
        var assetCache = services.GetRequiredService<MapAssetCache>();

        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.Black;
        FormBorderStyle = FormBorderStyle.None;
        ShowIcon = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "TarkovMonitor Map Overlay";
        TopMost = true;

        webView = new BlazorWebView
        {
            Dock = DockStyle.Fill,
            HostPage = "wwwroot\\map-overlay.html",
            Services = services,
        };
        webView.RootComponents.Add<TarkovMonitor.Blazor.MapOverlay>("#app");
        webView.WebView.CoreWebView2InitializationCompleted += (_, e) =>
        {
            if (!e.IsSuccess || webView.WebView.CoreWebView2 is null)
            {
                return;
            }
            webView.WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "map-cache.local",
                assetCache.CachePath,
                CoreWebView2HostResourceAccessKind.Allow);
            webView.WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            webView.WebView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
        };
        Controls.Add(webView);

        positionStore.Changed += PositionStore_Changed;
        Properties.Settings.Default.PropertyChanged += Settings_PropertyChanged;
        SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;

        foregroundTimer = new System.Windows.Forms.Timer { Interval = 500 };
        foregroundTimer.Tick += ForegroundTimer_Tick;
        foregroundTimer.Start();

        ApplySettings();
    }

    protected override bool ShowWithoutActivation => !interactionMode;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= (int)WsExToolWindow;
            if (!interactionMode)
            {
                parameters.ExStyle |= (int)(WsExNoActivate | WsExTransparent);
            }
            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyInteractionMode();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        base.OnHandleDestroyed(e);
    }

    private void PositionStore_Changed(object? sender, EventArgs e)
    {
        if (disposed || IsDisposed)
        {
            return;
        }
        if (InvokeRequired)
        {
            BeginInvoke(UpdateVisibility);
        }
        else
        {
            UpdateVisibility();
        }
    }

    private void Settings_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (savingPlacement)
        {
            return;
        }
        if (e.PropertyName is not ("mapOverlayEnabled" or "mapOverlaySize" or "mapOverlayOpacity"))
        {
            return;
        }
        if (InvokeRequired)
        {
            BeginInvoke(() =>
            {
                ApplySettings();
                UpdateVisibility();
            });
        }
        else
        {
            ApplySettings();
            UpdateVisibility();
        }
    }

    private void ForegroundTimer_Tick(object? sender, EventArgs e)
    {
        UpdateVisibility();
    }

    private void SystemEvents_DisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (disposed || IsDisposed)
        {
            return;
        }
        if (IsHandleCreated && InvokeRequired)
        {
            BeginInvoke(RestorePlacement);
        }
        else
        {
            RestorePlacement();
        }
    }

    private void UpdateVisibility()
    {
        if (disposed)
        {
            return;
        }

        var shouldShow = Properties.Settings.Default.mapOverlayEnabled &&
                         positionStore.RaidActive &&
                         (interactionMode || gameWatcher.IsGameForeground());
        if (shouldShow)
        {
            if (!Visible)
            {
                ResumeWebView();
                RestorePlacement();
                Show();
            }
        }
        else if (Visible && !interactionMode)
        {
            Hide();
            _ = SuspendWebViewAsync();
        }
    }

    internal bool InteractionMode => interactionMode;

    internal bool EnterLargeMap()
    {
        if (interactionMode || largeMapMode) return false;
        var screen = GetGameScreen() ?? Screen.FromRectangle(Bounds);
        var workingArea = screen.WorkingArea;
        var largeSize = Math.Min(
            (int)Math.Round(Math.Min(Width, Height) * 2.5d),
            (int)Math.Floor(Math.Min(workingArea.Width, workingArea.Height) * .9d));
        minimapBounds = Bounds;
        largeMapMode = true;
        Bounds = new Rectangle(
            workingArea.Left + (workingArea.Width - largeSize) / 2,
            workingArea.Top + (workingArea.Height - largeSize) / 2,
            largeSize,
            largeSize);
        ResumeWebView();
        Show();
        BringToFront();
        return true;
    }

    internal void ExitLargeMap()
    {
        if (!largeMapMode) return;
        largeMapMode = false;
        if (minimapBounds.Width > 0 && minimapBounds.Height > 0)
            Bounds = minimapBounds;
        UpdateVisibility();
    }

    internal void ToggleInteractionMode()
    {
        if (!interactionMode)
        {
            interactionMode = true;
            foregroundTimer.Stop();
            ApplyInteractionMode();
            Show();
            Activate();
            BringToFront();
            return;
        }

        var savedSize = Math.Clamp(Width, 240, 700);
        var overlaySize = new Size(savedSize, savedSize);
        var screen = Screen.FromRectangle(Bounds);
        var offset = MapOverlayPlacement.CaptureOffset(
            screen.WorkingArea,
            overlaySize,
            Location);

        interactionMode = false;
        savingPlacement = true;
        try
        {
            Properties.Settings.Default.mapOverlaySize = savedSize;
            Properties.Settings.Default.mapOverlayPositionSet = true;
            Properties.Settings.Default.mapOverlayMonitor = screen.DeviceName;
            Properties.Settings.Default.mapOverlayLeft = offset.X;
            Properties.Settings.Default.mapOverlayTop = offset.Y;
            Properties.Settings.Default.Save();
        }
        finally
        {
            savingPlacement = false;
        }

        ApplyInteractionMode();
        ApplySettings();
        foregroundTimer.Start();
        UpdateVisibility();
    }

    private void ApplyInteractionMode()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        if (interactionMode)
        {
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.None;
        }

        var style = GetWindowLongPtr(Handle, GwlExStyle).ToInt64();
        style |= WsExToolWindow;
        if (interactionMode)
        {
            style &= ~WsExTransparent;
            style &= ~WsExNoActivate;
        }
        else
        {
            style |= WsExTransparent | WsExNoActivate;
        }
        SetWindowLongPtr(Handle, GwlExStyle, new IntPtr(style));
        SetWindowPos(
            Handle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        TopMost = true;
    }

    private void ApplySettings()
    {
        if (largeMapMode) return;
        var size = Math.Clamp(Properties.Settings.Default.mapOverlaySize, 240, 700);
        Size = new Size(size, size);
        Opacity = Math.Clamp(Properties.Settings.Default.mapOverlayOpacity / 100d, .35, 1);
        RestorePlacement();
    }

    private void RestorePlacement()
    {
        if (interactionMode || largeMapMode)
        {
            return;
        }

        var screen = FindSavedScreen() ?? GetGameScreen() ?? Screen.PrimaryScreen;
        if (screen is null)
        {
            return;
        }

        Location = Properties.Settings.Default.mapOverlayPositionSet
            ? MapOverlayPlacement.Restore(
                screen.WorkingArea,
                Size,
                Properties.Settings.Default.mapOverlayLeft,
                Properties.Settings.Default.mapOverlayTop)
            : MapOverlayPlacement.Default(screen.WorkingArea, Size);
    }

    private static Screen? FindSavedScreen()
    {
        if (!Properties.Settings.Default.mapOverlayPositionSet)
        {
            return null;
        }
        return Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName.Equals(
            Properties.Settings.Default.mapOverlayMonitor,
            StringComparison.OrdinalIgnoreCase));
    }

    private Screen? GetGameScreen()
    {
        var handle = gameWatcher.GameWindowHandle;
        return handle == IntPtr.Zero ? null : Screen.FromHandle(handle);
    }

    private async Task SuspendWebViewAsync()
    {
        try
        {
            var core = webView.WebView.CoreWebView2;
            if (core is null || webViewSuspended || Visible) return;
            webViewSuspended = await core.TrySuspendAsync();
        }
        catch
        {
        }
    }

    private void ResumeWebView()
    {
        if (!webViewSuspended) return;
        try
        {
            webView.WebView.CoreWebView2?.Resume();
            webViewSuspended = false;
        }
        catch
        {
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            foregroundTimer.Stop();
            foregroundTimer.Tick -= ForegroundTimer_Tick;
            foregroundTimer.Dispose();
            positionStore.Changed -= PositionStore_Changed;
            Properties.Settings.Default.PropertyChanged -= Settings_PropertyChanged;
            SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
            webView.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr newLong);

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

}
