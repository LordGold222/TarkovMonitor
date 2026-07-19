using System.Net.WebSockets;
using System.Text.Json;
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
        private static readonly object positionSync = new();
        private static PendingPosition? pendingPosition;
        private static bool positionSenderRunning;
        private static string? lastNavigatedMap;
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
            byte[] byteBuffer = JsonSerializer.SerializeToUtf8Bytes(payload);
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
            var messageBuffer = new MemoryStream();
            try
            {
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

                    var isPing = IsPing(messageBuffer.GetBuffer().AsSpan(0, (int)messageBuffer.Length));
                    if (messageBuffer.Capacity > 64 * 1024)
                    {
                        messageBuffer.Dispose();
                        messageBuffer = new MemoryStream();
                    }
                    else
                    {
                        messageBuffer.SetLength(0);
                    }
                    if (isPing)
                        await SendSocketMessage(new JsonObject { ["type"] = "pong" });
                }
            }
            finally
            {
                messageBuffer.Dispose();
            }
        }

        internal static bool IsPing(ReadOnlySpan<byte> message)
        {
            var reader = new Utf8JsonReader(message);
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName ||
                    !reader.ValueTextEquals("type") || !reader.Read())
                    continue;
                return reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("ping");
            }
            return false;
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

        public static void QueuePlayerPosition(PlayerPositionEventArgs position, TarkovDev.Map map, bool navigate)
        {
            if (string.IsNullOrEmpty(Properties.Settings.Default.remoteId)) return;
            lock (positionSync)
            {
                pendingPosition = new PendingPosition(
                    map.normalizedName, position.Position.X, position.Position.Y,
                    position.Position.Z, position.Rotation, navigate);
                if (positionSenderRunning) return;
                positionSenderRunning = true;
            }
            _ = DrainPositionQueue();
        }

        private static async Task DrainPositionQueue()
        {
            while (true)
            {
                PendingPosition pending;
                lock (positionSync)
                {
                    if (pendingPosition is not { } next)
                    {
                        positionSenderRunning = false;
                        return;
                    }
                    pending = next;
                    pendingPosition = null;
                }

                try
                {
                    var messages = new List<JsonObject>(2) { GetPlayerPositionMessage(pending) };
                    if (pending.Navigate && !string.Equals(lastNavigatedMap, pending.Map, StringComparison.Ordinal))
                    {
                        messages.Add(GetNavigateToMapMessage(pending.Map));
                        lastNavigatedMap = pending.Map;
                    }
                    await Send(messages);
                }
                catch (Exception ex)
                {
                    ExceptionThrown?.Invoke(null, new(ex, "updating player position"));
                }
            }
        }

        private static JsonObject GetPlayerPositionMessage(PendingPosition position) => new()
        {
            ["type"] = "command",
            ["data"] = new JsonObject
            {
                ["type"] = "playerPosition",
                ["map"] = position.Map,
                ["position"] = new JsonObject
                {
                    ["x"] = position.X, ["y"] = position.Y, ["z"] = position.Z,
                },
                ["rotation"] = position.Rotation,
            }
        };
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
            => GetNavigateToMapMessage(map.normalizedName);

        private static JsonObject GetNavigateToMapMessage(string map)
        {
            return new JsonObject
            {
                ["type"] = "command",
                ["data"] = new JsonObject
                {
                    ["type"] = "map",
                    ["value"] = map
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
            lock (positionSync)
            {
                pendingPosition = null;
                lastNavigatedMap = null;
            }
        }

        private readonly record struct PendingPosition(
            string Map, float X, float Y, float Z, float Rotation, bool Navigate);
    }
}
