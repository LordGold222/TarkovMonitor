using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace TarkovMonitor
{
    internal static class SocketClient
    {
        public static event EventHandler<ExceptionEventArgs>? ExceptionThrown;
        private static readonly string wsUrl = "wss://socket.tarkov.dev";
        //private static readonly string wsUrl = "ws://localhost:8080";
        private static ClientWebSocket? socket;
        private static CancellationTokenSource? cancellationToken;
        private static Task? receiveTask;
        private static readonly SemaphoreSlim lifecycleLock = new(1, 1);
        private static readonly SemaphoreSlim sendLock = new(1, 1);
        private static System.Timers.Timer idleTimer = new()
        {
            AutoReset = false,
            Interval = TimeSpan.FromMinutes(30).TotalMilliseconds,
        };

        static SocketClient()
        {
            idleTimer.Elapsed += (sender, e) => {
                if (socket == null)
                {
                    return;
                }
                if (socket.State != WebSocketState.Open)
                {
                    return;
                }
                socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Idle", CancellationToken.None).ContinueWith(t => {
                    socket.Dispose();
                    socket = null;
                });
            };
        }

        private static async Task SendSocketMessage(JsonNode payload)
        {
            byte[] byteBuffer = Encoding.UTF8.GetBytes(payload.ToJsonString());
            await sendLock.WaitAsync();
            try
            {
                await (socket ?? throw new InvalidOperationException("WebSocket is not connected"))
                    .SendAsync(new ArraySegment<byte>(byteBuffer), WebSocketMessageType.Text, true,
                        cancellationToken?.Token ?? CancellationToken.None);
            }
            finally
            {
                sendLock.Release();
            }
        }

        public static async Task StartClient()
        {
            await lifecycleLock.WaitAsync();
            try { await StartClientCore(); }
            finally { lifecycleLock.Release(); }
        }

        private static async Task StartClientCore()
        {
            if (cancellationToken != null && !cancellationToken.IsCancellationRequested)
            {
                cancellationToken.Cancel();
            }
            if (receiveTask != null)
            {
                try
                {
                    await receiveTask;
                }
                catch { }
            }
            cancellationToken?.Dispose();
            cancellationToken = new CancellationTokenSource();
            var remoteid = Properties.Settings.Default.remoteId;
            socket = new();
            socket.Options.SetRequestHeader("User-Agent", $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}/{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}");
            await socket.ConnectAsync(new Uri(wsUrl + $"?sessionid={remoteid}-tm"), new());
            idleTimer.Stop();
            idleTimer.Start();

            receiveTask = ReceiveLoop(socket, cancellationToken.Token);
        }

        private static async Task ReceiveLoop(ClientWebSocket activeSocket, CancellationToken cancellation)
        {
            byte[] buffer = new byte[1024];
            using var messageBuffer = new MemoryStream();
            while (activeSocket.State == WebSocketState.Open && !cancellation.IsCancellationRequested)
            {
                WebSocketReceiveResult result;
                do
                {
                    result = await activeSocket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellation);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    messageBuffer.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (activeSocket.State == WebSocketState.Open)
                        await activeSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None);
                    break;
                }

                var message = JsonNode.Parse(messageBuffer.GetBuffer().AsSpan(0, (int)messageBuffer.Length));
                messageBuffer.SetLength(0);
                if (message?["type"]?.ToString() == "ping")
                    await SendSocketMessage(new JsonObject { ["type"] = "pong" });
            }
        }

        public static async Task VerifyClient()
        {
            await lifecycleLock.WaitAsync();
            try
            {
                if (socket?.State == WebSocketState.Open) return;
                socket?.Dispose();
                socket = null;
                await StartClientCore();
            }
            finally
            {
                lifecycleLock.Release();
            }
        }

        public static async Task Send(List<JsonObject> messages)
        {
            var remoteid = Properties.Settings.Default.remoteId;
            if (remoteid == null || remoteid == "")
            {
                return;
            }
            await VerifyClient();
            foreach (var message in messages)
            {
                message["sessionID"] = remoteid;
                await SendSocketMessage(message);
            }
            idleTimer.Stop();
            idleTimer.Start();
        }
        public static Task Send(JsonObject message)
        {
            return Send(new List<JsonObject> { message });
        }

        public static async Task UpdatePlayerPosition(PlayerPositionEventArgs e)
        {
            if (e.RaidInfo.Map == null)
            {
                return;
            }
            var payload = GetPlayerPositionMessage(e);
            try
            {
                await Send(payload);
            }
            catch (Exception ex)
            {
                ExceptionThrown?.Invoke(payload, new(ex, "updating player position"));
            }
        }

        public static async Task NavigateToMap(TarkovDev.Map map)
        {
            var payload = GetNavigateToMapMessage(map);
            try
            {
                await Send(payload);
            }
            catch (Exception ex)
            {
                ExceptionThrown?.Invoke(payload, new(ex, $"navigating to map {map.name}"));
            }
        }

        public static JsonObject GetPlayerPositionMessage(PlayerPositionEventArgs e)
        {
            if (e.RaidInfo.Map == null)
            {
                throw new Exception("Map not found");
            }
            return new JsonObject
            {
                ["type"] = "command",
                ["data"] = new JsonObject
                {
                    ["type"] = "playerPosition",
                    ["map"] = e.RaidInfo.Map.normalizedName,
                    ["position"] = new JsonObject
                    {
                        ["x"] = e.Position.X,
                        ["y"] = e.Position.Y,
                        ["z"] = e.Position.Z,
                    },
                    ["rotation"] = e.Rotation,
                }
            };
        }

        public static JsonObject GetNavigateToMapMessage(TarkovDev.Map map)
        {
            return new JsonObject
            {
                ["type"] = "command",
                ["data"] = new JsonObject
                {
                    ["type"] = "map",
                    ["value"] = map.normalizedName
                }
            };
        }

        public static void Shutdown()
        {
            idleTimer.Stop();
            cancellationToken?.Cancel();
            socket?.Abort();
            socket?.Dispose();
            socket = null;
            cancellationToken?.Dispose();
            cancellationToken = null;
            receiveTask = null;
        }
    }
}
