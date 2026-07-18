using System.Net;
using System.Security.Authentication;
using System.Text.Json;
using System.Transactions;
using Refit;

// TO DO: Implement rate limit policy of 15 requests per minute

namespace TarkovMonitor
{
    internal class TarkovTracker
    {
        internal interface ITarkovTrackerAPI
        {
            HttpClient Client { get; }

            [Get("/token")]
            Task<TokenResponse> TestToken([Authorize("Bearer")] string token);

            [Get("/progress")]
            Task<ProgressResponse> GetProgress([Authorize("Bearer")] string token);

            [Post("/progress/task/{id}")]
            Task<string> SetTaskStatus(string id, [Body] TaskStatusBody body, [Authorize("Bearer")] string token);

            [Post("/progress/tasks")]
            Task<string> SetTaskStatuses([Body] List<TaskStatusBody> body, [Authorize("Bearer")] string token);
        }

        public static ProgressResponse Progress { get; private set; } = new();
        public static bool ValidToken { get; private set; } = false;
        private static Dictionary<string, string> tokens = new();
        private static string currentProfile = "";
        private static int clientGeneration;
        private static int validatedClientGeneration = -1;
        private static string validatedProfile = "";
        private static string validatedToken = "";
        private static string currentApiBaseUrl = "";
        private static bool usingLegacyOrgApi;
        private static readonly object apiSync = new();
        private static ITarkovTrackerAPI api = InitAPI();
        public static string CurrentProfileId { get { return currentProfile; } }

        public static event EventHandler<EventArgs>? TokenValidated;
        public static event EventHandler<EventArgs>? TokenInvalid;
        public static event EventHandler<EventArgs>? ProgressRetrieved;
        public static event EventHandler<EventArgs>? ProgressChanged;
        public static Dictionary<string, string> Domains = new() {
            { "tarkovtracker.io", "TarkovTracker.io" },
            { "tarkovtracker.org", "TarkovTracker.org" },
        };

        static TarkovTracker() {
            tokens = JsonSerializer.Deserialize<Dictionary<string, string>>(Properties.Settings.Default.tarkovTrackerTokens) ?? tokens;
        }

        internal static string GetApiBaseUrl(string domain)
        {
            domain = domain.Trim().ToLowerInvariant();
            return domain == "tarkovtracker.org"
                ? "https://api.tarkovtracker.org"
                : $"https://{domain}/api/v2";
        }

        private static ITarkovTrackerAPI CreateAPI(string baseUrl)
        {
            var client = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false,
            })
            {
                BaseAddress = new Uri(baseUrl),
            };
            client.DefaultRequestHeaders.UserAgent.TryParseAdd($"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name} {System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}");

            return RestService.For<ITarkovTrackerAPI>(client);
        }

        public static ITarkovTrackerAPI InitAPI()
        {
            currentApiBaseUrl = GetApiBaseUrl(Properties.Settings.Default.tarkovTrackerDomain);
            usingLegacyOrgApi = false;
            var previousClient = api?.Client;
            api = CreateAPI(currentApiBaseUrl);
            previousClient?.Dispose();
            clientGeneration++;
            ResetValidationState();
            return api;
        }

        private static bool TryUseLegacyOrgAPI()
        {
            if (!Properties.Settings.Default.tarkovTrackerDomain.Equals("tarkovtracker.org", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            lock (apiSync)
            {
                if (usingLegacyOrgApi)
                {
                    return true;
                }

                currentApiBaseUrl = "https://tarkovtracker.org/api/v2";
                usingLegacyOrgApi = true;
                var previousClient = api.Client;
                api = CreateAPI(currentApiBaseUrl);
                previousClient.Dispose();
                clientGeneration++;
                ResetValidationState();
                return true;
            }
        }

        private static bool IsTlsNegotiationFailure(Exception exception)
        {
            for (Exception? current = exception; current != null; current = current.InnerException)
            {
                if (current is AuthenticationException)
                {
                    return true;
                }
            }
            return false;
        }

        private static async Task<TokenResponse> RequestTokenWithTlsFallback(string token)
        {
            try
            {
                return await api.TestToken(token);
            }
            catch (HttpRequestException ex) when (IsTlsNegotiationFailure(ex) && TryUseLegacyOrgAPI())
            {
                try
                {
                    return await api.TestToken(token);
                }
                catch (HttpRequestException fallbackException) when (IsTlsNegotiationFailure(fallbackException))
                {
                    throw new Exception("TarkovTracker.org could not establish a secure connection using either its TLS 1.3 API host or its Windows 10-compatible legacy endpoint.", fallbackException);
                }
            }
        }

        private static void ResetValidationState()
        {
            ValidToken = false;
            Progress = new();
            validatedClientGeneration = -1;
            validatedProfile = "";
            validatedToken = "";
            ProgressChanged?.Invoke(null, EventArgs.Empty);
        }

        public static string GetToken(string profileId)
        {
            return tokens.TryGetValue(profileId, out var token) ? NormalizeToken(token) : "";
        }

        public static void SetToken(string profileId, string token)
        {
            if (profileId == "")
            {
                throw new Exception("No PVP or PVE profile initialized, please launch Escape from Tarkov first");
            }
            token = NormalizeToken(token);
            tokens[profileId] = token;
            Properties.Settings.Default.tarkovTrackerTokens = JsonSerializer.Serialize(tokens);
            Properties.Settings.Default.Save();
            if (profileId == currentProfile && token != validatedToken)
            {
                ResetValidationState();
            }
        }

        public static async Task<ProgressResponse> SetProfile(string profileId)
        {
            if (profileId == "") {
                throw new Exception("Can't set PVP or PVE profile, please launch Escape from Tarkov and then restart this application");
            }

            var newToken = GetToken(profileId);
            currentProfile = profileId;
            if (!IsTokenFormatValid(newToken))
            {
                ResetValidationState();
                return Progress;
            }
            if (ValidToken && validatedClientGeneration == clientGeneration && validatedProfile == profileId && validatedToken == newToken)
            {
                validatedProfile = profileId;
                return Progress;
            }
            await TestToken(newToken);
            return Progress;
        }

        internal static bool IsTokenFormatValid(string token)
        {
            token = NormalizeToken(token);
            if (token.Length == 22 && !token.Any(char.IsWhiteSpace)) return true;

            string[] prefixes = { "PVP_", "PVE_", "tt_" };
            return prefixes.Any(prefix =>
                token.StartsWith(prefix, StringComparison.Ordinal)
                && token.Length > prefix.Length
                && !token.Any(char.IsWhiteSpace));
        }

        private static string NormalizeToken(string? token)
        {
            return token?.Trim() ?? "";
        }

        private static string GetApiError(ApiException exception)
        {
            if (string.IsNullOrWhiteSpace(exception.Content))
            {
                return "";
            }

            try
            {
                return JsonSerializer.Deserialize<ApiErrorResponse>(exception.Content)?.error ?? "";
            }
            catch (JsonException)
            {
                return "";
            }
        }

        private static Exception CreateApiException(ApiException exception, string operation)
        {
            var apiError = GetApiError(exception);
            var detail = apiError == "" ? "" : $" The API reported: {apiError}.";
            var apiHost = currentApiBaseUrl;

            if (usingLegacyOrgApi
                && (exception.StatusCode == HttpStatusCode.MovedPermanently
                    || exception.StatusCode == HttpStatusCode.Redirect
                    || exception.StatusCode == HttpStatusCode.TemporaryRedirect
                    || exception.StatusCode == HttpStatusCode.PermanentRedirect))
            {
                return new Exception("TarkovTracker.org redirected its Windows 10-compatible API endpoint. Redirects are not followed because they remove the Authorization header; the API host must enable TLS 1.2 or TarkovMonitor must run on Windows 11.");
            }

            if (exception.StatusCode == HttpStatusCode.Unauthorized)
            {
                ResetValidationState();
                TokenInvalid?.Invoke(null, EventArgs.Empty);
                return new Exception($"TarkovTracker authorization failed while attempting to {operation} at {apiHost}.{detail}");
            }
            if (exception.StatusCode == HttpStatusCode.Forbidden)
            {
                ResetValidationState();
                TokenInvalid?.Invoke(null, EventArgs.Empty);
                return new Exception($"The TarkovTracker token does not have permission to {operation}.{detail}");
            }
            if (exception.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new Exception($"Rate limited by the TarkovTracker API while attempting to {operation}.{detail}");
            }
            return new Exception($"TarkovTracker API returned HTTP {(int)exception.StatusCode} while attempting to {operation}.{detail}");
        }

        private static void SyncStoredStatus(string questId, TaskStatus status)
        {
            var storedStatus = Progress.data.tasksProgress.Find(ts => ts.id == questId);
            if (storedStatus == null)
            {
                storedStatus = new()
                {
                    id = questId,
                };
                Progress.data.tasksProgress.Add(storedStatus);
            }
            if (status == TaskStatus.Finished && !storedStatus.complete)
            {
                storedStatus.complete = true;
                storedStatus.failed = false;
                storedStatus.invalid = false;
            }
            if (status == TaskStatus.Failed && !storedStatus.failed)
            {
                storedStatus.complete = false;
                storedStatus.failed = true;
                storedStatus.invalid = false;
            }
            if (status == TaskStatus.Started && (storedStatus.failed || storedStatus.invalid || storedStatus.complete))
            {
                storedStatus.complete = false;
                storedStatus.failed = false;
                storedStatus.invalid = false;
            }
        }

        public static async Task<string> SetTaskStatus(string questId, TaskStatus status)
        {
            if (!ValidToken)
            {
                throw new Exception("Invalid token");
            }
            try
            {
                await api.SetTaskStatus(questId, TaskStatusBody.From(status), validatedToken);
                SyncStoredStatus(questId, status);
                ProgressChanged?.Invoke(null, EventArgs.Empty);
            }
            catch (ApiException ex)
            {
                throw CreateApiException(ex, "update task progress");
            }
            catch (Exception ex)
            {
                throw new Exception($"TarkovTracker API error: {ex.Message}");
            }
            return "success";
        }

        public static async Task<string> SetTaskComplete(string questId)
        {
            await SetTaskStatus(questId, TaskStatus.Finished);
            try
            {
                TarkovDev.Tasks.ForEach(task => {
                    foreach (var failCondition in task.failConditions)
                    {
                        if (failCondition.task == null)
                        {
                            continue;
                        }
                        if (failCondition.task.id == questId && failCondition.status.Contains("complete"))
                        {
                            foreach (var taskStatus in Progress.data.tasksProgress)
                            {
                                if (taskStatus.id == failCondition.task.id)
                                {
                                    taskStatus.failed = true;
                                    break;
                                }
                            }
                            break;
                        }
                    }
                });
            } 
            catch (Exception)
            {
                // do something?
            }
            return "success";
        }

        public static async Task<string> SetTaskFailed(string questId)
        {
            return await SetTaskStatus(questId, TaskStatus.Failed);
        }

        public static async Task<string> SetTaskStarted(string questId)
        {
            foreach (var taskStatus in Progress.data.tasksProgress)
            {
                if (taskStatus.id != questId)
                {
                    continue;
                }
                if (taskStatus.failed)
                {
                    return await SetTaskStatus(questId, TaskStatus.Started);
                }
                break;
            }
            return "task not marked as failed";
        }

        public static async Task<string> SetTaskStatuses(Dictionary<string, TaskStatus> statuses)
        {
            if (!ValidToken)
            {
                throw new Exception("Invalid token");
            }
            List<TaskStatusBody> body = new();
            foreach (var kvp in statuses)
            {
                TaskStatusBody status = TaskStatusBody.From(kvp.Value);
                status.id = kvp.Key;
                body.Add(status);
            }
            try
            {
                await api.SetTaskStatuses(body, validatedToken);
                foreach( var kvp in statuses)
                {
                    SyncStoredStatus(kvp.Key, kvp.Value);
                }
                ProgressChanged?.Invoke(null, EventArgs.Empty);
            }
            catch (ApiException ex)
            {
                throw CreateApiException(ex, "update task progress in a batch");
            }
            catch (Exception ex)
            {
                throw new Exception($"TarkovTracker API error: {ex.Message}");
            }
            return "success";
        }

        public static async Task<ProgressResponse> GetProgress()
        {
            if (!ValidToken)
            {
                throw new Exception("Invalid token");
            }
            try
            {
                Progress = await api.GetProgress(validatedToken);
                ProgressRetrieved?.Invoke(null, new EventArgs());
                ProgressChanged?.Invoke(null, EventArgs.Empty);
                return Progress;
            }
            catch (ApiException ex)
            {
                throw CreateApiException(ex, "retrieve progress");
            }
            catch (Exception ex)
            {
                throw new Exception($"TarkovTracker API error: {ex.Message}");
            }
        }

        public static async Task<TokenResponse> TestToken(string apiToken)
        {
            apiToken = NormalizeToken(apiToken);
            TokenResponse response;
            try
            {
                response = await RequestTokenWithTlsFallback(apiToken);
            }
            catch (ApiException ex)
            {
                ResetValidationState();
                throw CreateApiException(ex, "inspect the token");
            }
            catch (Exception ex)
            {
                ResetValidationState();
                throw new Exception($"TarkovTracker API error: {ex.Message}");
            }

            if (!response.permissions.Contains("WP"))
            {
                ResetValidationState();
                TokenInvalid?.Invoke(null, new EventArgs());
                return response;
            }

            try
            {
                Progress = await api.GetProgress(apiToken);
            }
            catch (ApiException ex)
            {
                ResetValidationState();
                throw CreateApiException(ex, "retrieve progress");
            }
            catch (Exception ex)
            {
                ResetValidationState();
                throw new Exception($"TarkovTracker progress API error: {ex.Message}");
            }

            ValidToken = true;
            validatedClientGeneration = clientGeneration;
            validatedProfile = currentProfile;
            validatedToken = apiToken;
            ProgressRetrieved?.Invoke(null, new EventArgs());
            ProgressChanged?.Invoke(null, EventArgs.Empty);
            TokenValidated?.Invoke(null, new EventArgs());
            return response;
        }

        public static bool HasAirFilter()
        {
            if (Progress == null)
            {
                return false;
            }
            var airFilterStation = TarkovDev.Stations.Find(s => s.normalizedName == "air-filtering-unit");
            if (airFilterStation == null)
            {
                return false;
            }
            var stationLevel = airFilterStation.levels.FirstOrDefault();
            if (stationLevel == null)
            {
                return false;
            }
            var built = Progress.data.hideoutModulesProgress.Find(m => m.id == stationLevel.id && m.complete);
            return built != null;
        }

        public class TokenResponse
        {
            public List<string> permissions { get; set; }
            public string token { get; set; }
        }

        private class ApiErrorResponse
        {
            public string error { get; set; } = "";
        }

        public class ProgressResponse
        {
            public ProgressResponseData data { get; set; } = new();
        }

        public class ProgressResponseData
        {
            public List<ProgressResponseTask> tasksProgress { get; set; } = new();
            public List<ProgressResponseHideoutModules> hideoutModulesProgress { get; set; } = new();
            public string? displayName { get; set; }
            public int playerLevel { get; set; }
            public string pmcFaction { get; set; }
        }

        public class ProgressResponseTask
        {
            public string id { get; set; }
            public bool complete { get; set; }
            public bool invalid { get; set; }
            public bool failed { get; set; }
        }
        public class ProgressResponseHideoutModules    
        {
            public string id { get; set; }
            public bool complete { get; set; }
        }
        public class TaskStatusBody
        {
            public string? id { get; set; }
            public string state { get; private set; }
            private TaskStatusBody(string newState)
            {
                state = newState;
            }
            public static TaskStatusBody Completed => new("completed");
            public static TaskStatusBody Uncompleted => new("uncompleted");
            public static TaskStatusBody Failed => new("failed");
            public static TaskStatusBody From(TaskStatus code)
            {
                if (code == TaskStatus.Finished)
                {
                    return TaskStatusBody.Completed;
                }
                if (code == TaskStatus.Failed)
                {
                    return TaskStatusBody.Failed;
                }
                return TaskStatusBody.Uncompleted;
            }
            public static TaskStatusBody From(MessageType messageType)
            {
                return TaskStatusBody.From((TaskStatus)messageType);
            }
        }
    }
}
