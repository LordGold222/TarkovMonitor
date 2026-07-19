using System.Net.Http.Json;
using System.Net;
using Refit;

namespace TarkovMonitor
{
    public class TarkovDev
    {
        private static readonly HttpClient dataClient = new(new HttpClientHandler
        {
            AutomaticDecompression =
                DecompressionMethods.GZip |
                DecompressionMethods.Deflate |
                DecompressionMethods.Brotli,
        })
        {
            BaseAddress = new Uri("https://json.tarkov.dev/"),
            Timeout = TimeSpan.FromSeconds(60),
            DefaultRequestHeaders = {
                { "User-Agent", $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}/{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}" },
            }
        };
        private static readonly TarkovJsonDataLoader dataLoader = new(
            dataClient,
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TarkovMonitor",
                "DataCache",
                "v1"));

        private static readonly HttpClient managerClient = new HttpClient {
            BaseAddress = new Uri("https://manager.tarkov.dev/api"),
            DefaultRequestHeaders = { 
                { "User-Agent", $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}/{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}" },
            }
        };

        private static readonly HttpClient playersClient = new HttpClient
        {
            BaseAddress = new Uri("https://players.tarkov.dev"),
            DefaultRequestHeaders = {
                { "User-Agent", $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}/{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}" },
            }
        };

        internal interface ITarkovDevAPI
        {
            [Post("/queue")]
            Task<DataSubmissionResponse> SubmitQueueTime([Body] QueueTimeBody body);
            [Post("/goons")]
            Task<DataSubmissionResponse> SubmitGoonsSighting([Body] GoonsBody body);
        }
        private static ITarkovDevAPI api = RestService.For<ITarkovDevAPI>(managerClient);

        /*internal interface ITarkovDevPlayersAPI
        {
            [Get("/name/{name}")]
            Task<List<PlayerSearchResult>> SearchName(string name);
            [Get("/account/{accountId}")]
            Task<PlayerProfileResult> GetProfile(int accountId);
        }
        private static ITarkovDevPlayersAPI playersApi = RestService.For<ITarkovDevPlayersAPI>("https://player.tarkov.dev");*/

        private static readonly SemaphoreSlim updateLock = new(1, 1);

        public static List<Task> Tasks { get; private set; } = new();
        private static IReadOnlyDictionary<string, Task> TasksById { get; set; } =
            new Dictionary<string, Task>();
        public static List<Map> Maps { get; private set; } = new();
        private static IReadOnlyDictionary<string, Map> MapsByNameId { get; set; } =
            new Dictionary<string, Map>(StringComparer.OrdinalIgnoreCase);
        private static IReadOnlyDictionary<string, Map> MapsByNormalizedName { get; set; } =
            new Dictionary<string, Map>(StringComparer.OrdinalIgnoreCase);
        public static event EventHandler? MapsUpdated;
        public static List<Item> Items { get; private set; } = new();
        private static IReadOnlyDictionary<string, Item> ItemsById { get; set; } = new Dictionary<string, Item>();
        public static List<Trader> Traders { get; private set; } = new();
        public static List<HideoutStation> Stations { get; private set; } = new();
        public static List<PlayerLevel> PlayerLevels { get; private set; } = new();
        public static DateTime ScavAvailableTime { get; set; } = DateTime.Now;
        private static string? currentPlayerAccountId;
        private static string? currentPlayerName;
        private static TarkovDataSnapshot? publishedSnapshot;

        private static Dictionary<ProfileType, int> ScavCooldownBaseValues = new() {
            { ProfileType.Regular, 1500 },
            { ProfileType.PVE, 1500 },
        };

        public static Item? FindItem(string id) => ItemsById.TryGetValue(id, out var item) ? item : null;
        public static Task? FindTask(string id) => TasksById.TryGetValue(id, out var task) ? task : null;
        public static Map? FindMapByNameId(string? nameId) =>
            nameId != null && MapsByNameId.TryGetValue(nameId, out var map) ? map : null;
        public static Map? FindMap(string? normalizedName) =>
            normalizedName != null && MapsByNormalizedName.TryGetValue(normalizedName, out var map) ? map : null;
        public async static System.Threading.Tasks.Task<TarkovDataLoadResult> UpdateApiData()
        {
            await updateLock.WaitAsync();
            try
            {
                var profileType = GameWatcher.CurrentProfile.Type;
                var mode = profileType == ProfileType.PVE ? "pve" : "regular";
                var result = await dataLoader.LoadAsync(
                    mode,
                    Properties.Settings.Default.language);
                var snapshot = result.Snapshot;
                if (ReferenceEquals(snapshot, publishedSnapshot))
                    return result;

                var itemsById = snapshot.Items.ToDictionary(item => item.id);
                var tasksById = snapshot.Tasks.ToDictionary(task => task.id);
                var mapsByNameId = snapshot.Maps
                    .Where(map => !string.IsNullOrEmpty(map.nameId))
                    .ToDictionary(map => map.nameId, StringComparer.OrdinalIgnoreCase);
                var mapsByNormalizedName = snapshot.Maps
                    .Where(map => !string.IsNullOrEmpty(map.normalizedName))
                    .ToDictionary(map => map.normalizedName, StringComparer.OrdinalIgnoreCase);

                Items = snapshot.Items;
                ItemsById = itemsById;
                Maps = snapshot.Maps;
                MapsByNameId = mapsByNameId;
                MapsByNormalizedName = mapsByNormalizedName;
                Tasks = snapshot.Tasks;
                TasksById = tasksById;
                QuestWaypointIndex.Rebuild(Tasks);
                Traders = snapshot.Traders;
                Stations = snapshot.Stations;
                PlayerLevels = snapshot.PlayerLevels;
                publishedSnapshot = snapshot;
                if (snapshot.ScavCooldownSeconds > 0)
                {
                    lock (ScavCooldownBaseValues)
                        ScavCooldownBaseValues[profileType] = snapshot.ScavCooldownSeconds;
                }
                MapsUpdated?.Invoke(null, EventArgs.Empty);
                return result;
            }
            finally
            {
                updateLock.Release();
            }
        }

        public async static Task<DataSubmissionResponse> PostQueueTime(string mapNameId, int queueTime, string type, ProfileType gameMode)
        {
            try
            {
                return await api.SubmitQueueTime(new QueueTimeBody() { map = mapNameId, time = queueTime, type = type, gameMode = gameMode.ToString().ToLower() });
            }
            catch (ApiException ex)
            {
                if (ex.StatusCode != System.Net.HttpStatusCode.OK)
                {
                    throw new Exception($"Invalid Queue API response code ({ex.StatusCode}): {ex.Message}");
                }
                throw new Exception($"Queue API exception: {ex.Message}");
            }
            catch (Exception ex)
            {
                throw new Exception($"Queue API error: {ex.Message}");
            }
        }

        public async static Task<DataSubmissionResponse> PostGoonsSighting(string mapNameId, DateTime date, int accountId, ProfileType profileType)
        {
            try
            {
                return await api.SubmitGoonsSighting(new GoonsBody() { map = mapNameId, gameMode = profileType.ToString().ToLower(), timestamp = ((DateTimeOffset)date).ToUnixTimeMilliseconds(), accountId = accountId });
            }
            catch (ApiException ex)
            {
                if (ex.StatusCode != System.Net.HttpStatusCode.OK)
                {
                    throw new Exception($"Invalid Goons API response code ({ex.StatusCode}): {ex.Content}");
                }
                throw new Exception($"Goons API exception: {ex.Message}");
            }
            catch (Exception ex)
            {
                throw new Exception($"Goons API error: {ex.Message}");
            }
        }

        public async static System.Threading.Tasks.Task UpdatePlayerName()
        {
            var profile = GameWatcher.CurrentProfile;
            if (string.IsNullOrWhiteSpace(profile.AccountId)) return;
            try
            {
                var mode = profile.Type == ProfileType.PVE ? "pve" : "regular";
                using var response = await playersClient.GetAsync(
                    $"https://player.tarkov.dev/account/{Uri.EscapeDataString(profile.AccountId)}?gameMode={mode}");
                response.EnsureSuccessStatusCode();
                var json = System.Text.Json.Nodes.JsonNode.Parse(
                    await response.Content.ReadAsStringAsync());
                currentPlayerName = json?["info"]?["nickname"]?.GetValue<string>();
                currentPlayerAccountId = profile.AccountId;
            }
            catch
            {
                currentPlayerAccountId = null;
                currentPlayerName = null;
            }
        }


        public static string GetPlayerName(Profile profile)
        {
            return profile.AccountId == currentPlayerAccountId && !string.IsNullOrWhiteSpace(currentPlayerName)
                ? currentPlayerName
                : profile.AccountId;
        }

        /*public async static Task<int> GetExperience(int accountId)
        {
            try
            {
                var profile = await playersApi.GetProfile(accountId);
                if (profile.err != null)
                {
                    throw new Exception(profile.errmsg);
                }
                if (profile?.Info == null)
                {
                    return 0;
                }
                return profile.Info.experience;
            }
            catch (ApiException ex)
            {
                if (ex.StatusCode != System.Net.HttpStatusCode.OK)
                {
                    throw new Exception($"Invalid Players API response code ({ex.StatusCode}): {ex.Message}");
                }
                throw new Exception($"Players API exception: {ex.Message}");
            }
            catch (Exception ex)
            {
                throw new Exception($"Players API error: {ex.Message}");
            }
        }*/

        public static int GetLevel(int experience)
        {
            if (experience == 0 || PlayerLevels.Count == 0)
            {
                return 0;
            }
            var totalExp = 0;
            for (var i = 0; i < PlayerLevels.Count; i++)
            {
                var levelData = PlayerLevels[i];
                totalExp += levelData.exp;
                if (totalExp == experience)
                {
                    return levelData.level;
                }
                if (totalExp > experience)
                {
                    return i == 0 ? levelData.level : PlayerLevels[i - 1].level;
                }
            }
            return PlayerLevels[PlayerLevels.Count - 1].level;
        }

        public class Task
        {
            public string id { get; set; } = "";
            public string name { get; set; } = "";
            public string normalizedName { get; set; } = "";
            public string? wikiLink { get; set; }
            public bool restartable { get; set; }
            public List<TaskFailCondition> failConditions { get; set; } = new();
            public List<TaskObjective> objectives { get; set; } = new();
        }

        public class TaskObjective
        {
            public string id { get; set; } = "";
            public string description { get; set; } = "";
            public string type { get; set; } = "";
            public bool optional { get; set; }
            public List<TaskObjectiveZone> zones { get; set; } = new();
        }

        public class TaskObjectiveZone
        {
            public string id { get; set; } = "";
            public string mapId { get; set; } = "";
            public Position position { get; set; } = new();
        }

        public class TaskFailCondition
        {
            public TaskReference? task { get; set; }
            public List<string> status { get; set; } = new();
        }

        public class TaskReference
        {
            public string id { get; set; } = "";
        }

        public class Map
        {
            private static readonly HashSet<string> Goons = new(StringComparer.Ordinal)
            {
                "bossKnight", "followerBigPipe", "followerBirdEye",
                "knight", "big-pipe", "birdeye"
            };
            public string id { get; set; } = "";
            public string name { get; set; } = "";
            public string nameId { get; set; } = "";
            public string normalizedName { get; set; } = "";
            public string scenePath { get; set; } = "";
            public List<BossSpawn> bosses { get; set; } = new();
            public List<MapExtract> extracts { get; set; } = new();
            public List<MapTransit> transits { get; set; } = new();
            public List<MapHazard> hazards { get; set; } = new();
            public List<MapBtrStop> btrStops { get; set; } = new();
            public bool HasGoons()
            {
                return bosses.Any(spawn => Goons.Contains(spawn.boss?.normalizedName ?? "") ||
                    spawn.escorts.Any(e => Goons.Contains(e.boss?.normalizedName ?? "")));
            }
        }
        public class MapMarker
        {
            public string id { get; set; } = "";
            public string name { get; set; } = "";
            public Position position { get; set; } = new();
        }
        public class MapExtract : MapMarker { public string faction { get; set; } = "shared"; }
        public class MapTransit : MapMarker { public string description { get; set; } = ""; }
        public class MapHazard : MapMarker { }
        public class MapBtrStop
        {
            public string name { get; set; } = "";
            public float x { get; set; }
            public float y { get; set; }
            public float z { get; set; }
        }
        public class BossEscort
        {
            public Boss? boss { get; set; }
        }
        public class BossSpawn
        {
            public Boss? boss { get; set; }
            public List<BossEscort> escorts { get; set; } = new();
        }
        public class Boss
        {
            public string normalizedName { get; set; } = "";
        }
        public class Item
        {
            public string id { get; set; } = "";
            public string name { get; set; } = "";
            public int width { get; set; }
            public int height { get; set; }
			public string link { get; set; } = "";
            public string gridImageLink { get; set; } = "";
            public List<string>? types { get; set; }
            public ItemProperties? properties { get; set; }
        }
        public class ItemProperties
        {
            public Item? defaultPreset { get; set; }
        }

        public class GameSettings
        {
            public int scavCooldownSeconds { get; set; }
        }

        public class Trader
        {
            public string id { get; set; } = "";
            public string name { get; set; } = "";
            public string normalizedName { get; set; } = "";
            public List<TraderReputationLevel> reputationLevels { get; set; } = new();
        }
        public class TraderReputationLevel
        {
            public int minimumReputation { get; set; }
            public decimal scavCooldownModifier { get; set; }
        }

        public class HideoutStation
        {
            public string id { get; set; } = "";
            public string name { get; set; } = "";
            public string normalizedName { get; set; } = "";
            public List<StationLevel> levels { get; set; } = new();
        }
        public class StationLevel
        {
            public string id { get; set; } = "";
            public int level { get; set; }
            public List<StationBonus> bonuses { get; set; } = new();
        }
        public class StationBonus
        {
            public string type { get; set; } = "";
            public string name { get; set; } = "";
            public decimal value { get; set; }
        }
        public class PlayerLevel
        {
            public int level { get; set; }
            public int exp { get; set; }
        }

        public class QueueTimeBody
        {
            public string map { get; set; }
            public int time { get; set; }
            public string type { get; set; }
            public string gameMode { get; set; }
        }

        public class DataSubmissionResponse
        {
            public string status { get; set; }
        }

        public class GoonsBody
        {
            public string map { get; set; }
            public string gameMode { get; set; }
            public long timestamp { get; set; }
            public int accountId { get; set; }
        }

        public class PlayerApiResponse
        {
            public int? err { get; set; }
            public string? errmsg { get; set; }
        }

        public class PlayerSearchResult
        {
            public int aid { get; set; }
            public string name { get; set; }
        }

        public class PlayerProfileResult
        {
            public int? err { get; set; }
            public string? errmsg { get; set; }
            public PlayerProfileInfo? Info { get; set; }
        }
        public class PlayerProfileInfo
        {
            public int experience { get; set; }
        }

        public static int ScavCooldownSeconds()
        {
            decimal baseTimer;
            lock (ScavCooldownBaseValues)
                baseTimer = Convert.ToDecimal(ScavCooldownBaseValues[GameWatcher.CurrentProfile.Type]);

            decimal hideoutBonus = 0;
            foreach (var station in Stations)
            {
                foreach (var level in station.levels)
                {
                    var cooldownBonus = level.bonuses.Find(b => b.type == "ScavCooldownTimer");
                    if (cooldownBonus == null)
                    {
                        continue;
                    }
                    if (TarkovTracker.Progress == null)
                    {
                        continue;
                    }
                    var built = TarkovTracker.Progress.data.hideoutModulesProgress.Find(m => m.id == level.id && m.complete);
                    if (built == null)
                    {
                        continue;
                    }
                    hideoutBonus += Math.Abs(cooldownBonus.value);
                }
            }

            decimal karmaBonus = 1;
            foreach (var trader in Traders)
            {
                foreach (var repLevel in trader.reputationLevels)
                {
                    if (Properties.Settings.Default.scavKarma >= repLevel.minimumReputation)
                    {
                        karmaBonus = repLevel.scavCooldownModifier;
                    }
                }
            }

            decimal coolDown = baseTimer * karmaBonus;

            //System.Diagnostics.Debug.WriteLine($"{hideoutBonus} {karmaBonus} {coolDown}");
            return (int)Math.Round(coolDown - (coolDown * hideoutBonus));
        }

        public static int ResetScavCoolDown()
        {
            var cooldownSeconds = ScavCooldownSeconds();
            ScavAvailableTime = DateTime.Now.AddSeconds(cooldownSeconds);
            return cooldownSeconds;
        }
    }
}
