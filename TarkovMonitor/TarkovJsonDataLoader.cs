using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TarkovMonitor;

internal sealed class TarkovJsonDataLoader
{
    private const int CacheSchemaVersion = 2;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient client;
    private readonly string cacheRoot;
    private readonly SemaphoreSlim loadLock = new(1, 1);
    private readonly HashSet<string> validatedKeys = new(StringComparer.OrdinalIgnoreCase);
    private string? activeKey;
    private TarkovDataSnapshot? activeSnapshot;

    public TarkovJsonDataLoader(HttpClient client, string cacheRoot)
    {
        TarkovMonitorClientIdentity.Apply(client);
        this.client = client;
        this.cacheRoot = cacheRoot;
    }

    public async Task<TarkovDataLoadResult> LoadAsync(
        string mode,
        string language,
        CancellationToken cancellationToken = default)
    {
        mode = mode.Equals("pve", StringComparison.OrdinalIgnoreCase) ? "pve" : "regular";
        language = NormalizeLanguage(language);
        var key = $"{mode}_{language}";

        await loadLock.WaitAsync(cancellationToken);
        try
        {
            if (validatedKeys.Contains(key) &&
                activeSnapshot is not null &&
                key.Equals(activeKey, StringComparison.OrdinalIgnoreCase))
            {
                return new TarkovDataLoadResult(activeSnapshot, true, false, null);
            }

            var cached = await ReadCacheAsync(mode, language, cancellationToken);
            if (validatedKeys.Contains(key) && cached is not null)
            {
                activeKey = key;
                activeSnapshot = cached;
                return new TarkovDataLoadResult(cached, true, false, null);
            }

            try
            {
                var snapshot = await RefreshAsync(mode, language, cached, cancellationToken);
                validatedKeys.Add(key);
                activeKey = key;
                activeSnapshot = snapshot;
                return new TarkovDataLoadResult(
                    snapshot,
                    cached is not null,
                    !ReferenceEquals(snapshot, cached),
                    null);
            }
            catch (Exception ex) when (cached is not null && ex is not OperationCanceledException)
            {
                validatedKeys.Add(key);
                activeKey = key;
                activeSnapshot = cached;
                return new TarkovDataLoadResult(
                    cached,
                    true,
                    false,
                    $"Unable to validate the cached tarkov.dev data: {ex.Message}");
            }
        }
        finally
        {
            loadLock.Release();
        }
    }

    private async Task<TarkovDataSnapshot> RefreshAsync(
        string mode,
        string language,
        TarkovDataSnapshot? cached,
        CancellationToken cancellationToken)
    {
        var validators = cached?.Validators ?? new Dictionary<string, TarkovEndpointValidators>();
        var changed = cached is null;

        var itemsResult = await LoadLocalizedEndpointAsync(
            mode, "items", language, GetValidators(validators, "items"),
            ParseItemsAsync, cancellationToken);
        var items = itemsResult.Value ??
            (cached is null
                ? null
                : new ItemsSegment(
                    cached.Items,
                    cached.PlayerLevels,
                    cached.ScavCooldownSeconds))
            ?? throw new InvalidDataException("The items endpoint returned no usable data.");
        changed |= itemsResult.Changed;

        var mapsResult = await LoadLocalizedEndpointAsync(
            mode, "maps", language, GetValidators(validators, "maps"),
            ParseMapsAsync, cancellationToken);
        var maps = mapsResult.Value ?? cached?.Maps
            ?? throw new InvalidDataException("The maps endpoint returned no usable data.");
        changed |= mapsResult.Changed;

        var tasksResult = await LoadLocalizedEndpointAsync(
            mode, "tasks", language, GetValidators(validators, "tasks"),
            ParseTasksAsync, cancellationToken);
        var tasks = tasksResult.Value ?? cached?.Tasks
            ?? throw new InvalidDataException("The tasks endpoint returned no usable data.");
        changed |= tasksResult.Changed;

        var tradersResult = await LoadEndpointAsync(
            mode, "traders", GetValidators(validators, "traders"),
            ParseTradersAsync, cancellationToken);
        var traders = tradersResult.Value ?? cached?.Traders
            ?? throw new InvalidDataException("The traders endpoint returned no usable data.");
        changed |= tradersResult.Changed;

        var hideoutResult = await LoadEndpointAsync(
            mode, "hideout", GetValidators(validators, "hideout"),
            ParseHideoutAsync, cancellationToken);
        var stations = hideoutResult.Value ?? cached?.Stations
            ?? throw new InvalidDataException("The hideout endpoint returned no usable data.");
        changed |= hideoutResult.Changed;

        if (!changed && cached is not null)
            return cached;

        var snapshot = new TarkovDataSnapshot
        {
            SchemaVersion = CacheSchemaVersion,
            Mode = mode,
            Language = language,
            Items = items.Items,
            Maps = maps,
            Tasks = tasks,
            Traders = traders,
            Stations = stations,
            PlayerLevels = items.PlayerLevels,
            ScavCooldownSeconds = items.ScavCooldownSeconds,
            Validators = new Dictionary<string, TarkovEndpointValidators>(StringComparer.OrdinalIgnoreCase)
            {
                ["items"] = itemsResult.Validators,
                ["maps"] = mapsResult.Validators,
                ["tasks"] = tasksResult.Validators,
                ["traders"] = tradersResult.Validators,
                ["hideout"] = hideoutResult.Validators,
            },
        };

        ValidateSnapshot(snapshot);
        await WriteCacheAsync(snapshot, cancellationToken);
        return snapshot;
    }

    private async Task<EndpointResult<T>> LoadEndpointAsync<T>(
        string mode,
        string endpoint,
        TarkovEndpointValidators validators,
        Func<Stream, CancellationToken, Task<T>> parser,
        CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            $"{mode}/{endpoint}", validators.BaseEtag, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotModified)
            return new EndpointResult<T>(default, validators, false);

        EnsureSuccess(response, endpoint);
        await using var stream = await response.Content.ReadAsStreamAsync();
        var value = await parser(stream, cancellationToken);
        return new EndpointResult<T>(
            value,
            new TarkovEndpointValidators { BaseEtag = GetEtag(response) },
            true);
    }

    private async Task<EndpointResult<T>> LoadLocalizedEndpointAsync<T>(
        string mode,
        string endpoint,
        string language,
        TarkovEndpointValidators validators,
        Func<Stream, IReadOnlyDictionary<string, string>, CancellationToken, Task<T>> parser,
        CancellationToken cancellationToken)
    {
        var englishProbe = await ProbeTranslationAsync(
            mode, endpoint, "en", validators.EnglishEtag, cancellationToken);
        TranslationProbe selectedProbe;
        if (language == "en")
        {
            selectedProbe = englishProbe;
        }
        else
        {
            selectedProbe = await ProbeTranslationAsync(
                mode, endpoint, language, validators.LanguageEtag, cancellationToken);
        }

        using var baseResponse = await SendAsync(
            $"{mode}/{endpoint}", validators.BaseEtag, cancellationToken);
        var baseChanged = baseResponse.StatusCode != HttpStatusCode.NotModified;
        var translationChanged = englishProbe.Changed ||
            (language != "en" && selectedProbe.Changed);

        if (!baseChanged && !translationChanged)
        {
            return new EndpointResult<T>(default, validators, false);
        }

        HttpResponseMessage? replacementBaseResponse = null;
        try
        {
            var responseToParse = baseResponse;
            if (!baseChanged)
            {
                replacementBaseResponse = await SendAsync(
                    $"{mode}/{endpoint}", null, cancellationToken);
                EnsureSuccess(replacementBaseResponse, endpoint);
                responseToParse = replacementBaseResponse;
            }
            else
            {
                EnsureSuccess(baseResponse, endpoint);
            }

            var translations = await BuildTranslationsAsync(
                mode, endpoint, language, englishProbe, selectedProbe, cancellationToken);
            await using var stream = await responseToParse.Content.ReadAsStreamAsync();
            var value = await parser(stream, translations, cancellationToken);

            return new EndpointResult<T>(
                value,
                new TarkovEndpointValidators
                {
                    BaseEtag = GetEtag(responseToParse),
                    EnglishEtag = englishProbe.Etag,
                    LanguageEtag = language == "en" ? englishProbe.Etag : selectedProbe.Etag,
                },
                true);
        }
        finally
        {
            replacementBaseResponse?.Dispose();
        }
    }

    private async Task<Dictionary<string, string>> BuildTranslationsAsync(
        string mode,
        string endpoint,
        string language,
        TranslationProbe englishProbe,
        TranslationProbe selectedProbe,
        CancellationToken cancellationToken)
    {
        var english = englishProbe.Values ?? await FetchTranslationsAsync(
            mode, endpoint, "en", cancellationToken);
        if (language == "en")
            return english;

        var selected = selectedProbe.Values;
        if (selected is null)
        {
            try
            {
                selected = await FetchTranslationsAsync(
                    mode, endpoint, language, cancellationToken);
            }
            catch
            {
                selected = new Dictionary<string, string>();
            }
        }

        foreach (var entry in selected)
            english[entry.Key] = entry.Value;
        return english;
    }

    private async Task<TranslationProbe> ProbeTranslationAsync(
        string mode,
        string endpoint,
        string language,
        string? etag,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(
                $"{mode}/{endpoint}_{Uri.EscapeDataString(language)}", etag, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotModified)
                return new TranslationProbe(false, etag, null);

            EnsureSuccess(response, $"{endpoint}_{language}");
            await using var stream = await response.Content.ReadAsStreamAsync();
            var envelope = await JsonSerializer.DeserializeAsync<TranslationEnvelope>(
                stream, JsonOptions, cancellationToken);
            return new TranslationProbe(
                true,
                GetEtag(response),
                envelope?.Data ?? new Dictionary<string, string>());
        }
        catch when (language != "en")
        {
            // Rebuild with English for this launch, but do not persist the old validator.
            // A later launch will retry the selected language instead of treating the
            // English fallback as permanently current.
            return new TranslationProbe(true, null, new Dictionary<string, string>());
        }
    }

    private async Task<Dictionary<string, string>> FetchTranslationsAsync(
        string mode,
        string endpoint,
        string language,
        CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            $"{mode}/{endpoint}_{Uri.EscapeDataString(language)}", null, cancellationToken);
        EnsureSuccess(response, $"{endpoint}_{language}");
        await using var stream = await response.Content.ReadAsStreamAsync();
        var envelope = await JsonSerializer.DeserializeAsync<TranslationEnvelope>(
            stream, JsonOptions, cancellationToken);
        return envelope?.Data ?? new Dictionary<string, string>();
    }

    private async Task<HttpResponseMessage> SendAsync(
        string path,
        string? etag,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (!string.IsNullOrWhiteSpace(etag) &&
                EntityTagHeaderValue.TryParse(etag, out var parsedEtag))
            {
                request.Headers.IfNoneMatch.Add(parsedEtag);
            }

            try
            {
                var response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (attempt == 0 && IsTransient(response.StatusCode))
                {
                    response.Dispose();
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                    continue;
                }
                return response;
            }
            catch (HttpRequestException) when (attempt == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
        }
    }

    private static bool IsTransient(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
        (int)statusCode >= 500;

    private static void EnsureSuccess(HttpResponseMessage response, string endpoint)
    {
        if (response.IsSuccessStatusCode)
            return;
        throw new HttpRequestException(
            $"json.tarkov.dev {endpoint} returned HTTP {(int)response.StatusCode}.");
    }

    private static string? GetEtag(HttpResponseMessage response) =>
        response.Headers.ETag?.ToString();

    private async Task<TarkovDataSnapshot?> ReadCacheAsync(
        string mode,
        string language,
        CancellationToken cancellationToken)
    {
        var path = GetCachePath(mode, language);
        if (!File.Exists(path))
            return null;

        try
        {
            await using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var snapshot = await JsonSerializer.DeserializeAsync<TarkovDataSnapshot>(
                stream, JsonOptions, cancellationToken);
            if (snapshot is null ||
                snapshot.SchemaVersion != CacheSchemaVersion ||
                !snapshot.Mode.Equals(mode, StringComparison.OrdinalIgnoreCase) ||
                !snapshot.Language.Equals(language, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            ValidateSnapshot(snapshot);
            return snapshot;
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException)
        {
            return null;
        }
    }

    private async Task WriteCacheAsync(
        TarkovDataSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(cacheRoot);
        var path = GetCachePath(snapshot.Mode, snapshot.Language);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await JsonSerializer.SerializeAsync(
                    stream, snapshot, JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private string GetCachePath(string mode, string language) =>
        Path.Combine(cacheRoot, $"{mode}_{SafeFilename(language)}.json");

    private static string NormalizeLanguage(string? language)
    {
        var value = string.IsNullOrWhiteSpace(language) ? "en" : language.Trim().ToLowerInvariant();
        return value.Length <= 12 && value.All(character =>
            char.IsLetterOrDigit(character) || character is '-' or '_')
            ? value
            : "en";
    }

    private static string SafeFilename(string value) =>
        string.Concat(value.Select(character =>
            Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));

    private static TarkovEndpointValidators GetValidators(
        IReadOnlyDictionary<string, TarkovEndpointValidators> validators,
        string endpoint) =>
        validators.TryGetValue(endpoint, out var value)
            ? value
            : new TarkovEndpointValidators();

    private static void ValidateSnapshot(TarkovDataSnapshot snapshot)
    {
        if (snapshot.Items.Count == 0 ||
            snapshot.Maps.Count == 0 ||
            snapshot.Tasks.Count == 0 ||
            snapshot.Traders.Count == 0 ||
            snapshot.Stations.Count == 0 ||
            snapshot.PlayerLevels.Count == 0)
        {
            throw new InvalidDataException("The tarkov.dev snapshot is incomplete.");
        }
    }

    private static async Task<ItemsSegment> ParseItemsAsync(
        Stream stream,
        IReadOnlyDictionary<string, string> translations,
        CancellationToken cancellationToken)
    {
        var envelope = await JsonSerializer.DeserializeAsync<ItemsEnvelope>(
            stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The items response was empty.");
        var items = envelope.Data.Items.Select(item => new TarkovDev.Item
        {
            id = item.Id,
            name = Translate(item.Name, translations),
            width = item.Width,
            height = item.Height,
            link = item.Link,
            gridImageLink = item.GridImageLink,
        }).ToList();
        var itemsById = items.ToDictionary(item => item.id);
        for (var index = 0; index < envelope.Data.Items.Count; index++)
        {
            var presetId = envelope.Data.Items[index].Properties?.DefaultPreset;
            if (presetId is null || !itemsById.TryGetValue(presetId, out var preset))
                continue;
            items[index].width = preset.width;
            items[index].height = preset.height;
            items[index].gridImageLink = preset.gridImageLink;
        }
        return new ItemsSegment(
            items,
            envelope.Data.PlayerLevels,
            envelope.Data.Settings.scavCooldownSeconds);
    }

    private static async Task<List<TarkovDev.Map>> ParseMapsAsync(
        Stream stream,
        IReadOnlyDictionary<string, string> translations,
        CancellationToken cancellationToken)
    {
        var envelope = await JsonSerializer.DeserializeAsync<MapsEnvelope>(
            stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The maps response was empty.");
        return envelope.Data.Maps.Select(map => new TarkovDev.Map
        {
            id = map.Id,
            name = Translate(map.Name, translations),
            nameId = map.NameId,
            normalizedName = map.NormalizedName,
            scenePath = map.ScenePath,
            bosses = map.Bosses.Select(boss => new TarkovDev.BossSpawn
            {
                boss = new TarkovDev.Boss { normalizedName = boss.Mob },
                escorts = boss.Escorts.Select(escort => new TarkovDev.BossEscort
                {
                    boss = new TarkovDev.Boss { normalizedName = escort.Mob },
                }).ToList(),
            }).ToList(),
            extracts = map.Extracts.Select(marker =>
            {
                marker.name = Translate(marker.name, translations);
                return marker;
            }).ToList(),
            transits = map.Transits.Select(marker =>
            {
                marker.name = Translate(marker.name, translations);
                marker.description = Translate(marker.description, translations);
                return marker;
            }).ToList(),
            hazards = map.Hazards.Select(marker =>
            {
                marker.name = Translate(marker.name, translations);
                return marker;
            }).ToList(),
            btrStops = map.BtrStops.Select(marker =>
            {
                marker.name = Translate(marker.name, translations);
                return marker;
            }).ToList(),
        }).ToList();
    }

    private static async Task<List<TarkovDev.Task>> ParseTasksAsync(
        Stream stream,
        IReadOnlyDictionary<string, string> translations,
        CancellationToken cancellationToken)
    {
        var envelope = await JsonSerializer.DeserializeAsync<TasksEnvelope>(
            stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The tasks response was empty.");
        return envelope.Data.Tasks.Select(task => new TarkovDev.Task
        {
            id = task.Id,
            name = Translate(task.Name, translations),
            normalizedName = task.NormalizedName,
            wikiLink = task.WikiLink,
            restartable = task.Restartable,
            objectives = task.Objectives.Select(objective => new TarkovDev.TaskObjective
            {
                id = objective.Id,
                description = Translate(objective.Description, translations),
                type = objective.Type,
                optional = objective.Optional,
                zones = objective.Zones
                    .Where(zone => !string.IsNullOrWhiteSpace(zone.Map) && zone.Position is not null)
                    .Select(zone => new TarkovDev.TaskObjectiveZone
                    {
                        id = zone.Id,
                        mapId = zone.Map!,
                        position = zone.Position!,
                    }).ToList(),
            }).ToList(),
            failConditions = task.FailConditions
                .Where(condition =>
                    condition.Type == "taskStatus" &&
                    !string.IsNullOrWhiteSpace(condition.Task))
                .Select(condition => new TarkovDev.TaskFailCondition
                {
                    task = new TarkovDev.TaskReference { id = condition.Task! },
                    status = condition.Status,
                }).ToList(),
        }).ToList();
    }

    private static async Task<List<TarkovDev.Trader>> ParseTradersAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        var envelope = await JsonSerializer.DeserializeAsync<TradersEnvelope>(
            stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The traders response was empty.");
        return envelope.Data;
    }

    private static async Task<List<TarkovDev.HideoutStation>> ParseHideoutAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        var envelope = await JsonSerializer.DeserializeAsync<HideoutEnvelope>(
            stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The hideout response was empty.");
        return envelope.Data;
    }

    private static string Translate(
        string value,
        IReadOnlyDictionary<string, string> translations) =>
        !string.IsNullOrEmpty(value) && translations.TryGetValue(value, out var translated)
            ? translated
            : value;

    private sealed record EndpointResult<T>(
        T? Value,
        TarkovEndpointValidators Validators,
        bool Changed);

    private sealed record TranslationProbe(
        bool Changed,
        string? Etag,
        Dictionary<string, string>? Values);

    private sealed record ItemsSegment(
        List<TarkovDev.Item> Items,
        List<TarkovDev.PlayerLevel> PlayerLevels,
        int ScavCooldownSeconds);

    private sealed class TranslationEnvelope
    {
        public Dictionary<string, string> Data { get; set; } = new();
    }

    private sealed class ItemsEnvelope
    {
        public ItemsData Data { get; set; } = new();
    }

    private sealed class ItemsData
    {
        [JsonConverter(typeof(ObjectValuesListConverter<WireItem>))]
        public List<WireItem> Items { get; set; } = new();
        public List<TarkovDev.PlayerLevel> PlayerLevels { get; set; } = new();
        public TarkovDev.GameSettings Settings { get; set; } = new();
    }

    private sealed class WireItem
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public string Link { get; set; } = "";
        public string GridImageLink { get; set; } = "";
        public WireItemProperties? Properties { get; set; }
    }

    private sealed class WireItemProperties
    {
        public string? DefaultPreset { get; set; }
    }

    private sealed class MapsEnvelope
    {
        public MapsData Data { get; set; } = new();
    }

    private sealed class MapsData
    {
        [JsonConverter(typeof(ObjectValuesListConverter<WireMap>))]
        public List<WireMap> Maps { get; set; } = new();
    }

    private sealed class WireMap
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string NameId { get; set; } = "";
        public string NormalizedName { get; set; } = "";
        public string ScenePath { get; set; } = "";
        public List<WireBossSpawn> Bosses { get; set; } = new();
        public List<TarkovDev.MapExtract> Extracts { get; set; } = new();
        public List<TarkovDev.MapTransit> Transits { get; set; } = new();
        public List<TarkovDev.MapHazard> Hazards { get; set; } = new();
        public List<TarkovDev.MapBtrStop> BtrStops { get; set; } = new();
    }

    private sealed class WireBossSpawn
    {
        public string Mob { get; set; } = "";
        public List<WireBossEscort> Escorts { get; set; } = new();
    }

    private sealed class WireBossEscort
    {
        public string Mob { get; set; } = "";
    }

    private sealed class TasksEnvelope
    {
        public TasksData Data { get; set; } = new();
    }

    private sealed class TasksData
    {
        [JsonConverter(typeof(ObjectValuesListConverter<WireTask>))]
        public List<WireTask> Tasks { get; set; } = new();
    }

    private sealed class WireTask
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string NormalizedName { get; set; } = "";
        public string? WikiLink { get; set; }
        public bool Restartable { get; set; }
        public List<WireTaskObjective> Objectives { get; set; } = new();
        public List<WireTaskFailCondition> FailConditions { get; set; } = new();
    }

    private sealed class WireTaskObjective
    {
        public string Id { get; set; } = "";
        public string Description { get; set; } = "";
        public string Type { get; set; } = "";
        public bool Optional { get; set; }
        public List<WireTaskZone> Zones { get; set; } = new();
    }

    private sealed class WireTaskZone
    {
        public string Id { get; set; } = "";
        public string? Map { get; set; }
        public Position? Position { get; set; }
    }

    private sealed class WireTaskFailCondition
    {
        public string Type { get; set; } = "";
        public string? Task { get; set; }
        public List<string> Status { get; set; } = new();
    }

    private sealed class TradersEnvelope
    {
        [JsonConverter(typeof(ObjectValuesListConverter<TarkovDev.Trader>))]
        public List<TarkovDev.Trader> Data { get; set; } = new();
    }

    private sealed class HideoutEnvelope
    {
        [JsonConverter(typeof(ObjectValuesListConverter<TarkovDev.HideoutStation>))]
        public List<TarkovDev.HideoutStation> Data { get; set; } = new();
    }
}

internal sealed class ObjectValuesListConverter<T> : JsonConverter<List<T>>
{
    public override List<T> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        var values = new List<T>();
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                var value = JsonSerializer.Deserialize<T>(ref reader, options);
                if (value is not null)
                    values.Add(value);
            }
            return values;
        }
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("Expected a JSON object or array.");

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName || !reader.Read())
                throw new JsonException("Invalid keyed JSON object.");
            var value = JsonSerializer.Deserialize<T>(ref reader, options);
            if (value is not null)
                values.Add(value);
        }
        return values;
    }

    public override void Write(
        Utf8JsonWriter writer,
        List<T> value,
        JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, options);
}

internal sealed class TarkovDataSnapshot
{
    public int SchemaVersion { get; set; }
    public string Mode { get; set; } = "";
    public string Language { get; set; } = "";
    public List<TarkovDev.Item> Items { get; set; } = new();
    public List<TarkovDev.Map> Maps { get; set; } = new();
    public List<TarkovDev.Task> Tasks { get; set; } = new();
    public List<TarkovDev.Trader> Traders { get; set; } = new();
    public List<TarkovDev.HideoutStation> Stations { get; set; } = new();
    public List<TarkovDev.PlayerLevel> PlayerLevels { get; set; } = new();
    public int ScavCooldownSeconds { get; set; }
    public Dictionary<string, TarkovEndpointValidators> Validators { get; set; } = new();
}

internal sealed class TarkovEndpointValidators
{
    public string? BaseEtag { get; set; }
    public string? EnglishEtag { get; set; }
    public string? LanguageEtag { get; set; }
}

internal sealed record TarkovDataLoadResult(
    TarkovDataSnapshot Snapshot,
    bool UsedCache,
    bool RefreshedFromNetwork,
    string? Warning);
