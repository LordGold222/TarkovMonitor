using System.Text;

namespace TarkovMonitor
{
    internal sealed class LogMonitor : IDisposable
    {
        public string Path { get; set; }
        public GameLogType Type { get; set; }
        public event EventHandler? InitialReadComplete;
        public event EventHandler<NewLogDataEventArgs>? NewLogData;
        public event EventHandler<ExceptionEventArgs>? Exception;

        private const int MaxBufferLength = 16 * 1024;
        private readonly CancellationTokenSource cancellation = new();
        private readonly SemaphoreSlim changed = new(0, 1);
        private readonly byte[] buffer = new byte[MaxBufferLength];
        private readonly char[] characters = new char[Encoding.UTF8.GetMaxCharCount(MaxBufferLength)];
        private bool started;

        public LogMonitor(string path, GameLogType logType)
        {
            Path = path;
            Type = logType;
        }

        public async Task Start()
        {
            if (started) return;
            started = true;

            long fileBytesRead = 0;
            if (Type != GameLogType.Application)
            {
                while (!cancellation.IsCancellationRequested)
                {
                    try
                    {
                        fileBytesRead = new FileInfo(Path).Length;
                        InitialReadComplete?.Invoke(this, EventArgs.Empty);
                        break;
                    }
                    catch (Exception ex)
                    {
                        Exception?.Invoke(this, new(ex, $"getting initial {Type} log data size"));
                        if (!await WaitForChange()) return;
                    }
                }
            }

            while (!cancellation.IsCancellationRequested)
            {
                try
                {
                    var fileSize = new FileInfo(Path).Length;
                    if (fileSize > fileBytesRead)
                    {
                        using var fs = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                            MaxBufferLength, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        fs.Seek(fileBytesRead, SeekOrigin.Begin);
                        var decoder = Encoding.UTF8.GetDecoder();
                        var text = new StringBuilder(Math.Min(
                            (int)Math.Min(fileSize - fileBytesRead, MaxBufferLength),
                            MaxBufferLength));
                        var newBytesRead = 0;
                        int bytesRead;
                        while ((bytesRead = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellation.Token)) > 0)
                        {
                            newBytesRead += bytesRead;
                            var charCount = decoder.GetChars(buffer, 0, bytesRead, characters, 0, flush: false);
                            text.Append(characters, 0, charCount);
                            EmitCompleteRecords(text, fileBytesRead == 0, flush: false);
                        }
                        var remaining = decoder.GetChars(
                            Array.Empty<byte>(), 0, 0, characters, 0, flush: true);
                        text.Append(characters, 0, remaining);
                        EmitCompleteRecords(text, fileBytesRead == 0, flush: true);
                        if (fileBytesRead == 0) InitialReadComplete?.Invoke(this, EventArgs.Empty);
                        fileBytesRead += newBytesRead;
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    Exception?.Invoke(this, new(ex, $"reading {Type} log data"));
                }

                if (!await WaitForChange()) break;
            }
        }

        private void EmitCompleteRecords(StringBuilder text, bool initialRead, bool flush)
        {
            var first = FindRecordStart(text, 0);
            if (first > 0) text.Remove(0, first);

            var current = 0;
            while (current < text.Length)
            {
                var next = FindRecordStart(text, current + 1);
                if (next < 0) break;
                Emit(text.ToString(current, next - current), initialRead);
                current = next;
            }

            if (flush && current < text.Length)
            {
                Emit(text.ToString(current, text.Length - current), initialRead);
                text.Clear();
            }
            else if (current > 0)
            {
                text.Remove(0, current);
            }
        }

        private void Emit(string data, bool initialRead)
        {
            if (string.IsNullOrWhiteSpace(data)) return;
            NewLogData?.Invoke(this, new NewLogDataEventArgs
            {
                Type = Type,
                Data = data,
                InitialRead = initialRead
            });
        }

        internal static int FindRecordStart(StringBuilder text, int start)
        {
            for (var i = Math.Max(0, start); i + 23 < text.Length; i++)
            {
                if (i > 0 && text[i - 1] != '\n') continue;
                if (!char.IsDigit(text[i]) || !char.IsDigit(text[i + 1]) ||
                    !char.IsDigit(text[i + 2]) || !char.IsDigit(text[i + 3]) ||
                    text[i + 4] != '-' || text[i + 7] != '-' || text[i + 10] != ' ' ||
                    text[i + 13] != ':' || text[i + 16] != ':' || text[i + 19] != '.')
                    continue;
                if (text[i + 23] == '|') return i;
                if (i + 30 < text.Length && text[i + 23] == ' ' &&
                    (text[i + 24] == '+' || text[i + 24] == '-') &&
                    text[i + 27] == ':' && text[i + 30] == '|')
                    return i;
            }
            return -1;
        }

        public void SignalChanged()
        {
            if (changed.CurrentCount == 0)
            {
                try { changed.Release(); } catch (SemaphoreFullException) { }
            }
        }

        private async Task<bool> WaitForChange()
        {
            try
            {
                await changed.WaitAsync(Type == GameLogType.Output
                    ? TimeSpan.FromMilliseconds(250)
                    : TimeSpan.FromSeconds(5), cancellation.Token);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        public void Stop() => cancellation.Cancel();
        public void Dispose()
        {
            cancellation.Cancel();
            changed.Dispose();
            cancellation.Dispose();
        }
    }

    public class NewLogDataEventArgs : EventArgs
    {
        public GameLogType Type { get; set; }
        public string Data { get; set; } = "";
        public bool InitialRead { get; set; }
    }
}
