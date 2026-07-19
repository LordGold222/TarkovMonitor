using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace TarkovMonitor
{
    // An Event Delegate and Arguments for when a new event is added to the MessageLog
    public delegate void NewLogMessage(object source, NewLogMessageArgs e);

    public class NewLogMessageArgs : EventArgs
    {
        public MonitorMessage Message { get; set; }
        public bool ShowNotification { get; }
        private string type
        {
            get
            {
                return Message.Type;
            }
        }
        public NewLogMessageArgs(MonitorMessage message, bool showNotification = true)
        {
            Message = message;
            ShowNotification = showNotification;
        }
    }

    internal class MessageLog : IDisposable
    {
        private const int MaximumMessages = 250;
        private const int MaximumCharacters = 250_000;
        private readonly object sync = new();
        private readonly Dictionary<string, MonitorMessage> keyedMessages = new();
        public event NewLogMessage newMessage = delegate { };
        private readonly BoundedHistory<MonitorMessage> messages;

        public MessageLog()
        {
            messages = new(
                MaximumMessages,
                MaximumCharacters,
                message => message.Message.Length,
                itemEvicted: message =>
                {
                    lock (sync)
                    {
                        var key = keyedMessages.FirstOrDefault(pair =>
                            ReferenceEquals(pair.Value, message)).Key;
                        if (key != null) keyedMessages.Remove(key);
                    }
                    message.Dispose();
                });
        }

        public IReadOnlyList<MonitorMessage> Messages => messages.Snapshot;
        
        public void AddMessage(MonitorMessage message)
        {
            message.Message = Limit(message.Message);
            messages.Add(message);

            // Throw event to let watchers know something has changed
            newMessage(this, new NewLogMessageArgs(message));
        }

        public void AddMessage(string message, string? type = "", string? url = null)
        {
            var monMessage = new MonitorMessage(Limit(message), type, url);
            messages.Add(monMessage);

            // Throw event to let watchers know something has changed
            newMessage(this, new NewLogMessageArgs(monMessage));
        }

        public void UpsertMessage(string key, string message, string? type = "", bool notifyOnCreate = true)
        {
            message = Limit(message);
            MonitorMessage monitorMessage;
            bool created;
            lock (sync)
            {
                created = !keyedMessages.TryGetValue(key, out monitorMessage!);
                if (created)
                {
                    monitorMessage = new MonitorMessage(message, type);
                    keyedMessages[key] = monitorMessage;
                    messages.Add(monitorMessage);
                }
                else
                {
                    var lengthChanged = monitorMessage.Message.Length != message.Length;
                    monitorMessage.Message = message;
                    monitorMessage.Time = DateTime.Now;
                    if (lengthChanged) messages.ItemChanged();
                }
            }
            newMessage(this, new NewLogMessageArgs(monitorMessage, created && notifyOnCreate));
        }

        private static string Limit(string message)
        {
            if (message.Length <= MaximumCharacters) return message;
            const string prefix = "[Earlier content truncated]\n";
            return prefix + message[^(MaximumCharacters - prefix.Length)..];
        }

        public void Dispose()
        {
            lock (sync)
            {
                keyedMessages.Clear();
                messages.Clear();
            }
        }
    }
}
