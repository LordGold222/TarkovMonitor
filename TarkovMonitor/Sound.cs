using NAudio.Wave;

namespace TarkovMonitor
{
    /// <summary>
    /// To add new text to speech voices, leverage the site "https://ttsmp3.com/" and use "British English / Brian" for results that match existing voices.
    /// </summary>
    internal class Sound
    {
        public static string AppDataFolder => Application.UserAppDataPath;

		public static string CustomSoundsPath => Path.Join(AppDataFolder, "..", "sounds");
		private static Dictionary<string, bool> customSounds = new();
		private static readonly Dictionary<string, byte[]> soundCache = new();
		private static readonly object cacheLock = new();
        public static string SoundPath(string key)
        {
            return Path.Join(CustomSoundsPath, $"{key}.mp3");
        }
        public static void SetCustomSound(string key, string path)
        {
            if (!Directory.Exists(CustomSoundsPath))
            {
                Directory.CreateDirectory(CustomSoundsPath);
            }
            string customPath = SoundPath(key);
            File.Copy(path, customPath);
            customSounds[key] = true;
            lock (cacheLock) soundCache.Remove(key);
        }
        public static void RemoveCustomSound(string key)
        {
            if (!customSounds.ContainsKey(key))
            {
                return;
            }
            if (!customSounds[key])
            {
                return;
            }
            File.Delete(SoundPath(key));
            customSounds[key] = false;
            lock (cacheLock) soundCache.Remove(key);
        }
        public static bool IsCustom(string key)
        {
            if (!customSounds.ContainsKey(key))
            {
                customSounds[key] = File.Exists(SoundPath(key));
            }
            return customSounds[key];
        }
        public static async Task Play(string key)
        {
            byte[]? resource;
            lock (cacheLock) soundCache.TryGetValue(key, out resource);
            if (resource == null)
            {
                resource = IsCustom(key) ? await File.ReadAllBytesAsync(SoundPath(key)) : null;
                resource ??= Properties.Resources.ResourceManager.GetObject(key) as byte[];
                if (resource != null)
                {
                    lock (cacheLock) soundCache[key] = resource;
                }
            }
            if (resource == null) throw new Exception($"Could not load resource for {key}");

            using Stream stream = new MemoryStream(resource, writable: false);
            using var reader = new Mp3FileReader(stream);
            using var waveOut = new WaveOut { DeviceNumber = Properties.Settings.Default.notificationsDevice };
            var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            waveOut.PlaybackStopped += (_, e) =>
            {
                if (e.Exception != null) completion.TrySetException(e.Exception);
                else completion.TrySetResult(null);
            };
            waveOut.Init(reader);
            waveOut.Play();
            await completion.Task;
        }
        public static Dictionary<int, string> GetPlaybackDevices()
        {
            Dictionary<int, string> devices = new()
            {
                { -1, "Default Device" }
            };
            for (var deviceNum = 0; deviceNum < WaveOut.DeviceCount; deviceNum++)
            {
                WaveOutCapabilities deviceInfo = WaveOut.GetCapabilities(deviceNum);
                devices.Add(deviceNum, deviceInfo.ProductName);
            }
            return devices;
        }
        public enum SoundType
        {
            air_filter_off,
            air_filter_on,
            match_found,
            raid_starting,
            restart_failed_tasks,
            runthrough_over,
            scav_available,
            quest_items,
        }
    }
}
