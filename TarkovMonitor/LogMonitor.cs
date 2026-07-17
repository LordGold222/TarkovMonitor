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

        private const int MaxBufferLength = 1024;
        private readonly CancellationTokenSource cancellation = new();
        private readonly byte[] buffer = new byte[MaxBufferLength];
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
                        if (!await DelayUntilNextPoll()) return;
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
                        var text = new StringBuilder((int)Math.Min(fileSize - fileBytesRead, 1024 * 1024));
                        var chars = new char[Encoding.UTF8.GetMaxCharCount(MaxBufferLength)];
                        var newBytesRead = 0;
                        int bytesRead;
                        while ((bytesRead = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellation.Token)) > 0)
                        {
                            newBytesRead += bytesRead;
                            var charCount = decoder.GetChars(buffer, 0, bytesRead, chars, 0, flush: false);
                            text.Append(chars, 0, charCount);
                        }
                        var remaining = decoder.GetChars(Array.Empty<byte>(), 0, 0, chars, 0, flush: true);
                        text.Append(chars, 0, remaining);

                        NewLogData?.Invoke(this, new NewLogDataEventArgs
                        {
                            Type = Type,
                            Data = text.ToString(),
                            InitialRead = fileBytesRead == 0
                        });
                        if (fileBytesRead == 0) InitialReadComplete?.Invoke(this, EventArgs.Empty);
                        fileBytesRead += newBytesRead;
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    Exception?.Invoke(this, new(ex, $"reading {Type} log data"));
                }

                if (!await DelayUntilNextPoll()) break;
            }
        }

        private async Task<bool> DelayUntilNextPoll()
        {
            try
            {
                await Task.Delay(Type == GameLogType.Output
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
