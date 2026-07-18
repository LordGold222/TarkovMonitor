using MudBlazor;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Timers;

namespace TarkovMonitor
{
    public class MonitorMessage : IDisposable
    {
        private bool disposed;
        public string Message { get; set; }
        public DateTime Time { get; set; } = DateTime.Now;
        public string Type { get; set; } = "";
        public string Url { get; set; } = "";
        public Action? OnClick { get; set; } = null;
        public ObservableCollection<MonitorMessageButton> Buttons { get; set; } = new();
        public ObservableCollection<MonitorMessageSelect> Selects { get; set; } = new();
        public MonitorMessage(string message)
        {
            Message = message;
            Buttons.CollectionChanged += Buttons_CollectionChanged;
        }

        private void Buttons_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Add)
            {
                if (e.NewItems == null)
                {
                    return;
                }
                foreach (MonitorMessageButton button in e.NewItems.Cast<MonitorMessageButton>())
                {
                    button.Expired += ButtonExpired;
                }
            }
            if (e.Action == NotifyCollectionChangedAction.Remove)
            {
                if (e.OldItems == null)
                {
                    return;
                }
                foreach (MonitorMessageButton button in e.OldItems.Cast<MonitorMessageButton>())
                {
                    button.Expired -= ButtonExpired;
                    button.Dispose();
                }
            }
        }
        public MonitorMessage(string message, string? type = "", string? url = "") : this(message)
        {
            Type = type ?? "";
            Url = url ?? "";
            if (Type == "exception")
            {
                Buttons.Add(new("Copy", () => {
                    Clipboard.SetText(Message);
                }, Icons.Material.Filled.CopyAll));
                Buttons.Add(new("Report", () => {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "https://github.com/the-hideout/TarkovMonitor/issues",
                        UseShellExecute = true,
                    };
                    using var process = Process.Start(psi);
                }, Icons.Material.Filled.BugReport));
            }
        }

        private void ButtonExpired(object? sender, EventArgs e)
        {
            if (sender == null)
            {
                return;
            }
            Buttons.Remove((MonitorMessageButton)sender);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            Buttons.CollectionChanged -= Buttons_CollectionChanged;
            foreach (var button in Buttons)
            {
                button.Expired -= ButtonExpired;
                button.Dispose();
            }
            Buttons.Clear();
            Selects.Clear();
            OnClick = null;
        }
    }

    public class MonitorMessageButton : IDisposable
    {
        public string Text { get; set; }
        public string Icon { get; set; } = "";
        public MudBlazor.Color Color { get; set; } = MudBlazor.Color.Default;
        public Action? OnClick { get; set; }
        public bool Disabled { get; set; } = false;
        public MonitorMessageButtonConfirm? Confirm { get; set; }
        private System.Timers.Timer? buttonTimer;
        private double? timeout = null;
        public double? Timeout {
            get
            {
                return timeout;
            }
            set
            {
                timeout = value;
                DisposeTimer();
                if (value == null || value == 0)
                {
                    buttonTimer = null;
                }
                else
                {
                    buttonTimer = new(timeout ?? 0) {
                        AutoReset = false,
                        Enabled = true,
                    };
                    buttonTimer.Elapsed += ButtonTimer_Elapsed;

                }
            }
        }
        public event EventHandler? Expired;
        public MonitorMessageButton(string text, Action? onClick = null, string icon = "")
        {
            Text = text;
            Icon = icon;
            OnClick = onClick;
        }
        public MonitorMessageButton(string text, string icon = "") : this(text, null, icon) { }
        public void Expire()
        {
            DisposeTimer();
            Expired?.Invoke(this, new());
        }

        private void ButtonTimer_Elapsed(object? sender, ElapsedEventArgs e)
        {
            DisposeTimer();
            Expired?.Invoke(this, e);
        }

        private void DisposeTimer()
        {
            var timer = buttonTimer;
            buttonTimer = null;
            if (timer == null) return;

            timer.Elapsed -= ButtonTimer_Elapsed;
            timer.Stop();
            timer.Dispose();
        }

        public void Dispose()
        {
            DisposeTimer();
            Expired = null;
            OnClick = null;
        }
    }

    public class MonitorMessageButtonConfirm
    {
        public string Title { get; set; } = "Confirm";
        public string Message { get; set; }
        public string YesText { get; set; }
        public string CancelText { get; set; } = "Cancel";
        public MonitorMessageButtonConfirm(string title, string message, string yesText, string cancelText)
        {
            Title = title;
            Message = message;
            YesText = yesText;
            CancelText = cancelText;
        }
    }

    public class MonitorMessageSelect
    {
        public List<MonitorMessageSelectOption> Options { get; set; } = new();
        public event EventHandler<MonitorMessageSelectChangedEventArgs>? SelectionChanged;
        public MonitorMessageSelectOption? Selected { get; private set; }
        public string Placeholder { get; set; } = "";
        public void ChangeSelection(MonitorMessageSelectOption selected)
        {
            Selected = selected;
            SelectionChanged?.Invoke(this, new MonitorMessageSelectChangedEventArgs() { Selected = selected });
        }
    }
    
    public class MonitorMessageSelectOption
    {
        public string Text { get; set; }
        public string Value { get; set; }
        override public string ToString()
        {
            return Text;
        }
        public MonitorMessageSelectOption(string text, string value)
        {
            Text = text;
            Value = value;
        }
    }

    public class MonitorMessageSelectChangedEventArgs : EventArgs
    {
        public MonitorMessageSelectOption Selected { get; set; }
    }
}
