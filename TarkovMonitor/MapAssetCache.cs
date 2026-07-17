using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace TarkovMonitor;

internal sealed class MapAssetCache : IDisposable
{
    private const long MaximumCacheBytes = 512L * 1024 * 1024;
    private static readonly TimeSpan Freshness = TimeSpan.FromDays(7);
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "assets.tarkov.dev",
        "tarkov.dev",
        "www.tarkov.dev",
    };

    private readonly HttpClient httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30),
    };
    private readonly ConcurrentDictionary<string, SemaphoreSlim> downloadLocks = new();

    public MapAssetCache()
    {
        CachePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TarkovMonitor",
            "MapCache");
        Directory.CreateDirectory(CachePath);
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"TarkovMonitor/{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}");
    }

    public string CachePath { get; }

    public async Task<string?> GetAssetUrlAsync(MapOverlayDefinition definition, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(definition.AssetUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !AllowedHosts.Contains(uri.Host))
        {
            return null;
        }

        var extension = Path.GetExtension(uri.AbsolutePath);
        if (extension is not (".svg" or ".png" or ".jpg" or ".jpeg" or ".webp"))
        {
            return null;
        }

        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri))).ToLowerInvariant();
        var filename = $"{key}{extension}";
        var path = Path.Combine(CachePath, filename);
        var gate = downloadLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));

        await gate.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) <= Freshness)
            {
                File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
                return $"https://map-cache.local/{filename}";
            }

            try
            {
                using var response = await httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.StatusCode == HttpStatusCode.NotModified && File.Exists(path))
                {
                    File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                    return $"https://map-cache.local/{filename}";
                }
                response.EnsureSuccessStatusCode();

                var temporaryPath = path + ".tmp";
                await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var destination = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await source.CopyToAsync(destination, cancellationToken);
                }
                File.Move(temporaryPath, path, true);
                TrimCache(path);
                return $"https://map-cache.local/{filename}";
            }
            catch when (File.Exists(path))
            {
                File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
                return $"https://map-cache.local/{filename}";
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private void TrimCache(string protectedPath)
    {
        var files = new DirectoryInfo(CachePath)
            .EnumerateFiles()
            .Where(file => !file.FullName.Equals(protectedPath, StringComparison.OrdinalIgnoreCase) &&
                           !file.Extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.LastAccessTimeUtc)
            .ToList();
        var totalBytes = files.Sum(file => file.Length) + new FileInfo(protectedPath).Length;
        foreach (var file in files)
        {
            if (totalBytes <= MaximumCacheBytes)
            {
                break;
            }
            totalBytes -= file.Length;
            file.Delete();
        }
    }

    public void Dispose()
    {
        httpClient.Dispose();
        foreach (var gate in downloadLocks.Values)
        {
            gate.Dispose();
        }
        downloadLocks.Clear();
    }
}
