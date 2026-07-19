using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Xunit;

namespace TarkovMonitor.Tests;

public sealed class TarkovJsonDataLoaderTests
{
    [Fact]
    public async Task LoadsAndNormalizesStaticJsonData()
    {
        using var cache = new TemporaryDirectory();
        var handler = new StaticJsonHandler();
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://json.tarkov.dev/"),
        };
        var loader = new TarkovJsonDataLoader(client, cache.Path);

        var result = await loader.LoadAsync("regular", "en");
        var snapshot = result.Snapshot;

        Assert.True(result.RefreshedFromNetwork);
        Assert.False(result.UsedCache);
        Assert.Equal("Weapon", snapshot.Items.Single(item => item.id == "weapon").name);
        Assert.Equal(2, snapshot.Items.Single(item => item.id == "weapon").width);
        Assert.Equal("preset.webp", snapshot.Items.Single(item => item.id == "weapon").gridImageLink);
        Assert.Equal("Customs", snapshot.Maps.Single().name);
        Assert.Equal("maps/bigmap.bundle", snapshot.Maps.Single().scenePath);
        Assert.Equal("Crossroads", snapshot.Maps.Single().extracts.Single().name);
        Assert.True(snapshot.Maps.Single().HasGoons());
        Assert.Equal("Debut", snapshot.Tasks.Single().name);
        Assert.Equal(2, snapshot.SchemaVersion);
        var objective = snapshot.Tasks.Single().objectives.Single();
        Assert.Equal("Find the convoy", objective.description);
        Assert.Equal("map-id", objective.zones.Single().mapId);
        Assert.Equal(20, objective.zones.Single().position.Y);
        Assert.Equal("prerequisite", snapshot.Tasks.Single().failConditions.Single().task?.id);
        Assert.Equal(600, snapshot.ScavCooldownSeconds);
        Assert.Equal(0.9m, snapshot.Traders.Single().reputationLevels.Single().scavCooldownModifier);
        Assert.Equal("ScavCooldownTimer",
            snapshot.Stations.Single().levels.Single().bonuses.Single().type);
        Assert.DoesNotContain(handler.Paths, path => path.Contains("graphql", StringComparison.OrdinalIgnoreCase));
        Assert.All(
            handler.Requests,
            request => Assert.Equal(TarkovMonitorClientIdentity.UserAgent, request.UserAgent));
        Assert.True(File.Exists(System.IO.Path.Combine(cache.Path, "regular_en.json")));
    }

    [Fact]
    public async Task ReusesPersistedSnapshotWhenEtagsAreUnchanged()
    {
        using var cache = new TemporaryDirectory();
        using (var firstClient = new HttpClient(new StaticJsonHandler())
        {
            BaseAddress = new Uri("https://json.tarkov.dev/"),
        })
        {
            var firstLoader = new TarkovJsonDataLoader(firstClient, cache.Path);
            await firstLoader.LoadAsync("regular", "en");
        }

        var notModifiedHandler = new StaticJsonHandler { ReturnNotModified = true };
        using var secondClient = new HttpClient(notModifiedHandler)
        {
            BaseAddress = new Uri("https://json.tarkov.dev/"),
        };
        var secondLoader = new TarkovJsonDataLoader(secondClient, cache.Path);

        var result = await secondLoader.LoadAsync("regular", "en");

        Assert.True(result.UsedCache);
        Assert.False(result.RefreshedFromNetwork);
        Assert.Null(result.Warning);
        Assert.Equal("Weapon", result.Snapshot.Items.Single(item => item.id == "weapon").name);
        Assert.All(notModifiedHandler.Requests, request => Assert.True(request.HasValidator));
    }

    [Fact]
    public async Task FallsBackToPersistedSnapshotWhenValidationFails()
    {
        using var cache = new TemporaryDirectory();
        using (var firstClient = new HttpClient(new StaticJsonHandler())
        {
            BaseAddress = new Uri("https://json.tarkov.dev/"),
        })
        {
            var firstLoader = new TarkovJsonDataLoader(firstClient, cache.Path);
            await firstLoader.LoadAsync("regular", "en");
        }

        using var failedClient = new HttpClient(new FailingHandler())
        {
            BaseAddress = new Uri("https://json.tarkov.dev/"),
        };
        var failedLoader = new TarkovJsonDataLoader(failedClient, cache.Path);

        var result = await failedLoader.LoadAsync("regular", "en");

        Assert.True(result.UsedCache);
        Assert.False(result.RefreshedFromNetwork);
        Assert.NotNull(result.Warning);
        Assert.Equal("Customs", result.Snapshot.Maps.Single().name);
    }

    [Fact]
    public async Task MissingSelectedLanguageFallsBackToEnglish()
    {
        using var cache = new TemporaryDirectory();
        var handler = new StaticJsonHandler { MissingLanguage = "de" };
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://json.tarkov.dev/"),
        };
        var loader = new TarkovJsonDataLoader(client, cache.Path);

        var result = await loader.LoadAsync("regular", "de");

        Assert.Equal("Weapon", result.Snapshot.Items.Single(item => item.id == "weapon").name);
        Assert.Equal("Customs", result.Snapshot.Maps.Single().name);
        Assert.Equal("Debut", result.Snapshot.Tasks.Single().name);
    }

    [Fact]
    public async Task StoresPvpAndPveSnapshotsSeparately()
    {
        using var cache = new TemporaryDirectory();
        var handler = new StaticJsonHandler();
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://json.tarkov.dev/"),
        };
        var loader = new TarkovJsonDataLoader(client, cache.Path);

        await loader.LoadAsync("regular", "en");
        await loader.LoadAsync("pve", "en");

        Assert.True(File.Exists(System.IO.Path.Combine(cache.Path, "regular_en.json")));
        Assert.True(File.Exists(System.IO.Path.Combine(cache.Path, "pve_en.json")));
        Assert.Contains(handler.Paths, path => path.StartsWith("pve/", StringComparison.Ordinal));
    }

    private sealed class StaticJsonHandler : HttpMessageHandler
    {
        private static readonly IReadOnlyDictionary<string, string> Responses =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["regular/items"] = "{\"data\":{\"items\":{\"weapon\":{\"id\":\"weapon\",\"name\":\"item.weapon\",\"width\":1,\"height\":1,\"link\":\"https://tarkov.dev/item/weapon\",\"gridImageLink\":\"weapon.webp\",\"properties\":{\"defaultPreset\":\"preset\"},\"unusedLargeProperty\":[{\"ignored\":true}]},\"preset\":{\"id\":\"preset\",\"name\":\"item.preset\",\"width\":2,\"height\":3,\"gridImageLink\":\"preset.webp\"}},\"playerLevels\":[{\"level\":1,\"exp\":0}],\"settings\":{\"scavCooldownSeconds\":600}},\"translations\":[\"$.data.items.*.name\"]}",
                ["regular/items_en"] = "{\"data\":{\"item.weapon\":\"Weapon\",\"item.preset\":\"Preset\"}}",
                ["regular/maps"] = "{\"data\":{\"maps\":{\"customs\":{\"id\":\"map-id\",\"name\":\"map.customs\",\"nameId\":\"bigmap\",\"normalizedName\":\"customs\",\"scenePath\":\"maps/bigmap.bundle\",\"bosses\":[{\"mob\":\"bossKnight\",\"escorts\":[{\"mob\":\"followerBigPipe\"}]}],\"extracts\":[{\"id\":\"extract\",\"name\":\"extract.crossroads\",\"faction\":\"pmc\",\"position\":{\"x\":1,\"y\":2,\"z\":3}}],\"transits\":[],\"hazards\":[],\"btrStops\":[]}}},\"translations\":[\"$.data.maps.*.name\"]}",
                ["regular/maps_en"] = "{\"data\":{\"map.customs\":\"Customs\",\"extract.crossroads\":\"Crossroads\"}}",
                ["regular/tasks"] = "{\"data\":{\"tasks\":{\"task\":{\"id\":\"task\",\"name\":\"task.debut\",\"normalizedName\":\"debut\",\"wikiLink\":\"https://example.test/task\",\"restartable\":false,\"objectives\":[{\"id\":\"objective\",\"description\":\"objective.convoy\",\"type\":\"visit\",\"optional\":false,\"zones\":[{\"id\":\"zone\",\"map\":\"map-id\",\"position\":{\"x\":10,\"y\":20,\"z\":30}}]}],\"failConditions\":[{\"type\":\"taskStatus\",\"task\":\"prerequisite\",\"status\":[\"complete\"]},{\"type\":\"extract\",\"status\":[\"failed\"]}]}}},\"translations\":[\"$.data.tasks.*.name\",\"$.data.tasks.*.objectives[*].description\"]}",
                ["regular/tasks_en"] = "{\"data\":{\"task.debut\":\"Debut\",\"objective.convoy\":\"Find the convoy\"}}",
                ["regular/traders"] = "{\"data\":{\"fence\":{\"id\":\"fence\",\"name\":\"Fence\",\"normalizedName\":\"fence\",\"reputationLevels\":[{\"minimumReputation\":1,\"scavCooldownModifier\":0.9}]}}}",
                ["regular/hideout"] = "{\"data\":{\"intel\":{\"id\":\"intel\",\"name\":\"Intelligence Center\",\"normalizedName\":\"intelligence-center\",\"levels\":[{\"id\":\"intel-1\",\"level\":1,\"bonuses\":[{\"type\":\"ScavCooldownTimer\",\"name\":\"Cooldown\",\"value\":-0.1}]}]}}}",
            };

        public bool ReturnNotModified { get; init; }
        public string? MissingLanguage { get; init; }
        public List<string> Paths { get; } = new();
        public List<RequestRecord> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.Trim('/');
            var hasValidator = request.Headers.IfNoneMatch.Count > 0;
            Paths.Add(path);
            Requests.Add(new RequestRecord(
                path,
                hasValidator,
                request.Headers.UserAgent.ToString()));

            if (MissingLanguage is not null &&
                path.EndsWith($"_{MissingLanguage}", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            if (ReturnNotModified && hasValidator)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            var lookupPath = path.StartsWith("pve/", StringComparison.OrdinalIgnoreCase)
                ? $"regular/{path["pve/".Length..]}"
                : path;
            if (!Responses.TryGetValue(lookupPath, out var body))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            response.Headers.ETag = new EntityTagHeaderValue(
                $"\"{path.Replace('/', '-')}-v1\"");
            return Task.FromResult(response);
        }
    }

    private sealed record RequestRecord(string Path, bool HasValidator, string UserAgent);

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "TarkovMonitor.Tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, true);
        }
    }
}
