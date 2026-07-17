using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace TarkovMonitor
{
    // An Event Delegate and Arguments for when a new event is added to the LogRepository
    public delegate void NewLogLine(object source, NewLogLineArgs e);

    public class NewLogLineArgs : EventArgs
    {
        private string type;
        public NewLogLineArgs(string Type)
        {
            type = Type;
        }
    }

    internal class LogRepository
    {
        private const int MaximumLogEntries = 500;
        private const int MaximumRetainedCharacters = 2 * 1024 * 1024;
        private readonly BoundedHistory<LogLine> logs = new(
            MaximumLogEntries,
            MaximumRetainedCharacters,
            log => log.Message.Length);

        public event NewLogLine newLog = delegate { };
        public IReadOnlyList<LogLine> Logs => logs.Snapshot;

        public void AddLog(LogLine message)
        {
            if (message.Message.Length > MaximumRetainedCharacters)
            {
                message = new LogLine(message.Message[^MaximumRetainedCharacters..], message.Type)
                {
                    Time = message.Time
                };
            }
            logs.Add(message);

            // Throw event to let watchers know something has changed
            newLog(this, new NewLogLineArgs(message.Type));
        }

        public void AddLog(string message, string? type = null)
        {
            if (message.Length > MaximumRetainedCharacters)
            {
                message = message[^MaximumRetainedCharacters..];
            }
            logs.Add(new LogLine(message, type));

            // Throw event to let watchers know something has changed
            if (type == null) type = "";
            newLog(this, new NewLogLineArgs(type));
        }
    }
}
