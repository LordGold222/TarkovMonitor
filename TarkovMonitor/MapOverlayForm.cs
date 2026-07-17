using Microsoft.AspNetCore.Components.WebView.WindowsForms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TarkovMonitor;

internal sealed class MapOverlayForm : Form
{
    private const int HotkeyId = 0x544D;
    private const int WmHotkey = 0x0312;
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint VkM = 0x4D;

    private readonly BlazorWebView webView;
    private readonly PlayerPositionStore positionStore;
    private readonly System.Windows.Forms.Timer foregroundTimer;
    private bool interactionMode;
    private bool disposed;

    public MapOverlayForm(IServiceProvider services)
    {
        positionStore = services.GetRequiredService<PlayerPositionStore>();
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

        foregroundTimer = new System.Windows.Forms.Timer { Interval = 250 };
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
            parameters.ExStyle |= (int)(WsExToolWindow | WsExNoActivate | WsExTransparent);
            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RegisterHotKey(Handle, HotkeyId, ModControl | ModShift, VkM);
        ApplyInteractionMode();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterHotKey(Handle, HotkeyId);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmHotkey && message.WParam.ToInt32() == HotkeyId)
        {
            ToggleInteractionMode();
            return;
        }
        base.WndProc(ref message);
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
                         (interactionMode || IsEscapeFromTarkovForeground());
        if (shouldShow)
        {
            if (!Visible)
            {
                RestorePlacement();
                Show();
            }
        }
        else if (Visible && !interactionMode)
        {
            Hide();
        }
    }

    private void ToggleInteractionMode()
    {
        interactionMode = !interactionMode;
        ApplyInteractionMode();
        if (interactionMode)
        {
            Show();
            Activate();
        }
        else
        {
            Properties.Settings.Default.mapOverlaySize = Width;
            SavePlacement();
            Properties.Settings.Default.Save();
            UpdateVisibility();
        }
    }

    private void ApplyInteractionMode()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        var style = GetWindowLongPtr(Handle, GwlExStyle).ToInt64();
        style |= WsExToolWindow;
        if (interactionMode)
        {
            style &= ~WsExTransparent;
            style &= ~WsExNoActivate;
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
        }
        else
        {
            style |= WsExTransparent | WsExNoActivate;
            FormBorderStyle = FormBorderStyle.None;
        }
        SetWindowLongPtr(Handle, GwlExStyle, new IntPtr(style));
        TopMost = true;
    }

    private void ApplySettings()
    {
        var size = Math.Clamp(Properties.Settings.Default.mapOverlaySize, 240, 700);
        Size = new Size(size, size);
        Opacity = Math.Clamp(Properties.Settings.Default.mapOverlayOpacity / 100d, .35, 1);
        RestorePlacement();
    }

    private void RestorePlacement()
    {
        if (interactionMode)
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

    private void SavePlacement()
    {
        var screen = Screen.FromRectangle(Bounds);
        var location = MapOverlayPlacement.Clamp(screen.WorkingArea, Size, Location);
        Location = location;

        Properties.Settings.Default.mapOverlayPositionSet = true;
        Properties.Settings.Default.mapOverlayMonitor = screen.DeviceName;
        Properties.Settings.Default.mapOverlayLeft = location.X - screen.WorkingArea.Left;
        Properties.Settings.Default.mapOverlayTop = location.Y - screen.WorkingArea.Top;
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

    private static Screen? GetGameScreen()
    {
        try
        {
            var process = Process.GetProcessesByName("EscapeFromTarkov")
                .FirstOrDefault(candidate => candidate.MainWindowHandle != IntPtr.Zero);
            return process is null ? null : Screen.FromHandle(process.MainWindowHandle);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsEscapeFromTarkovForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }
        GetWindowThreadProcessId(foreground, out var processId);
        try
        {
            return Process.GetProcessById((int)processId).ProcessName.Equals(
                "EscapeFromTarkov",
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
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

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr newLong);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
