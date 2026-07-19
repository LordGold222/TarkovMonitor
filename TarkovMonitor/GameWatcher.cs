using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;
using System.Globalization;
using Microsoft.Win32;

namespace TarkovMonitor
{
    internal sealed class GameWatcher : IDisposable
    {
        private Process? process;
        private const string GameStoppingMarker = "EFT.NetworkGame`1:GameStopping()";
        private string outputLogTail = "";
        private readonly System.Timers.Timer processTimer;
        private readonly FileSystemWatcher logRootWatcher;
        private readonly FileSystemWatcher activeLogWatcher;
        private readonly FileSystemWatcher screenshotWatcher;
        private string _logsPath = "";
        public static Profile CurrentProfile { get; set; } = new();
        public static bool ReadingPastLogs = false;
        public bool InitialLogsRead { get; private set; } = false;
        public string LogsPath { 
            get
            {
                if (_logsPath != "")
                {
                    return _logsPath;
                }
                if (Properties.Settings.Default.customLogsPath != null && Properties.Settings.Default.customLogsPath != "")
                {
                    _logsPath = Properties.Settings.Default.customLogsPath;
                    return _logsPath;
                }
                try
                {
                    _logsPath = GetDefaultLogsFolder();
                }
                catch (Exception ex)
                {
                    ExceptionThrown?.Invoke(this, new ExceptionEventArgs(ex, "getting logs path"));
                }
                return _logsPath;
            }
            set
            {
                _logsPath = value;
                if (logRootWatcher.EnableRaisingEvents)
                {
                    logRootWatcher.EnableRaisingEvents = false;
                    logRootWatcher.Path = LogsPath;
                    logRootWatcher.EnableRaisingEvents = true;
                    WatchLogsFolder(GetLatestLogFolder());
                }

            }
        }
        public string CurrentLogsFolder {
            get
            {
                if (Monitors.Count == 0)
                {
                    return "";
                }
                try
                {
                    var logInfo = new FileInfo(Monitors[0].Path);
                    return logInfo.DirectoryName ?? "";
                }
                catch { }
                return "";
                
            }
        }
        private readonly Dictionary<string, RaidInfo> Raids = new();
        private const int MaximumCompletedRaids = 25;
        public string ScreenshotsPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Escape From Tarkov", "Screenshots");
            }
        }

        //private event EventHandler<NewLogEventArgs> NewLog;
        internal readonly Dictionary<GameLogType, LogMonitor> Monitors;
        private RaidInfo raidInfo;
        public event EventHandler<NewLogDataEventArgs>? NewLogData;
        public event EventHandler<ExceptionEventArgs>? ExceptionThrown;
        public event EventHandler<DebugEventArgs>? DebugMessage;
        public event EventHandler? GameStarted;
        public event EventHandler<LogContentEventArgs<GroupLogContent>>? GroupInviteAccept;
        public event EventHandler<LogContentEventArgs<GroupRaidSettingsLogContent>>? GroupRaidSettings;
        public event EventHandler<LogContentEventArgs<GroupMatchRaidReadyLogContent>>? GroupMemberReady;
        public event EventHandler? GroupDisbanded;
        public event EventHandler<LogContentEventArgs<GroupMatchUserLeaveLogContent>>? GroupUserLeave;
        public event EventHandler<RaidInfoEventArgs>? MapLoading;
        //public event EventHandler<RaidInfoEventArgs>? MatchingStarted;
        public event EventHandler<RaidInfoEventArgs>? MatchFound; // only fires on initial load into a raid
        public event EventHandler<RaidInfoEventArgs>? MapLoaded; // fires on initial and subsequent loads into a raid
        public event EventHandler<RaidInfoEventArgs>? MatchingAborted;
        public event EventHandler<RaidInfoEventArgs>? RaidStarting;
        public event EventHandler<RaidInfoEventArgs>? RaidStarted;
        public event EventHandler? RaidStopping;
        public event EventHandler<RaidExitedEventArgs>? RaidExited;
        public event EventHandler<RaidInfoEventArgs>? RaidEnded;
        public event EventHandler<RaidInfoEventArgs>? ExitedPostRaidMenus;
        public event EventHandler<LogContentEventArgs<TaskStatusMessageLogContent>>? TaskModified;
        public event EventHandler<LogContentEventArgs<TaskStatusMessageLogContent>>? TaskStarted;
        public event EventHandler<LogContentEventArgs<TaskStatusMessageLogContent>>? TaskFailed;
        public event EventHandler<LogContentEventArgs<TaskStatusMessageLogContent>>? TaskFinished;
        public event EventHandler<LogContentEventArgs<FleaSoldMessageLogContent>>? FleaSold;
        public event EventHandler<LogContentEventArgs<FleaExpiredMessageLogContent>>? FleaOfferExpired;
        public event EventHandler<PlayerPositionEventArgs>? PlayerPosition;
        public event EventHandler<ProfileEventArgs> ProfileChanged;
        public event EventHandler<ProfileEventArgs> InitialReadComplete;
        public event EventHandler<ControlSettingsEventArgs> ControlSettings;

        public int? GameProcessId
        {
            get
            {
                try { return process is { HasExited: false } ? process.Id : null; }
                catch { return null; }
            }
        }

        public IntPtr GameWindowHandle
        {
            get
            {
                try { return process is { HasExited: false } ? process.MainWindowHandle : IntPtr.Zero; }
                catch { return IntPtr.Zero; }
            }
        }

        public bool IsGameForeground()
        {
            var gameProcessId = GameProcessId;
            if (gameProcessId is null) return false;
            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            GetWindowThreadProcessId(foreground, out var foregroundProcessId);
            return foregroundProcessId == (uint)gameProcessId.Value;
        }

        private const string LogPatternPrefix = @"(?<date>^\d{4}-\d{2}-\d{2}) (?<time>\d{2}:\d{2}:\d{2}\.\d{3})(?<tzoffset> [+-]\d{2}:\d{2})?\|";
        private static readonly Regex LogPattern = new(
            @$"{LogPatternPrefix}(?<message>.+$)\s*(?<json>^{{[\s\S]+?^}})?",
            RegexOptions.Multiline | RegexOptions.Compiled,
            TimeSpan.FromSeconds(2));
        private static readonly Regex ScreenshotFilePattern = CreateRegex(@"\d{4}-\d{2}-\d{2}\[\d{2}-\d{2}\]_?(?<position>.+) \(\d\)\.png");
        private static readonly Regex ScreenshotPositionPattern = CreateRegex(@"(?<x>-?[\d]+\.[\d]{2}), (?<y>-?[\d]+\.[\d]{2}), (?<z>-?[\d]+\.[\d]{2})_?(?<rx>-?[\d.]{1}\.[\d]{1,5}), (?<ry>-?[\d.]{1}\.[\d]{1,5}), (?<rz>-?[\d.]{1}\.[\d]{1,5}), (?<rw>-?[\d.]{1}\.[\d]{1,5})");
        private static readonly Regex SessionModePattern = CreateRegex(@"Session mode: (?<mode>\w+)");
        private static readonly Regex ProfilePattern = CreateRegex(@"(?:Select(?:ed)?Profile|PrepareSelectedProfileLocally) ProfileId:(?<profileId>\w+) AccountId:(?<accountId>\d+)");
        private static readonly Regex MapBundlePattern = CreateRegex(@"scene preset path:maps\/(?<mapBundleName>[a-zA-Z0-9_]+)\.bundle");
        private static readonly Regex LocationLoadPattern = CreateRegex(@"LocationLoaded:[0-9.,]+ real:(?<loadTime>[0-9.,]+)");
        private static readonly Regex MatchingCompletedPattern = CreateRegex(@"MatchingCompleted:[0-9.,]+ real:(?<queueTime>[0-9.,]+)");
        private static readonly Regex LocationPattern = CreateRegex(@"Location: (?<map>[^,]+)");
        private static readonly Regex RaidIdPattern = CreateRegex(@"shortId: (?<raidId>[A-Z0-9]{6})");
        private static readonly Regex LogFolderPattern = CreateRegex(@"log_(?<timestamp>\d+\.\d+\.\d+_\d+-\d+-\d+)");
        private static readonly Regex ProfileDetailsPattern = CreateRegex(
            @$"{LogPatternPrefix}(?<version>\d+\.\d+\.\d+\.\d+)\.\d+\|(?<logLevel>[^|]+)\|(?<logType>[^|]+)\|(?:SelectProfile|CompleteSelectedProfile) ProfileId:(?<profileId>[a-f0-9]+) AccountId:(?<accountId>\d+)");
        private static readonly Regex ProfileTypeDetailsPattern = CreateRegex(
            @$"{LogPatternPrefix}(?<version>\d+\.\d+\.\d+\.\d+)\.\d+\|(?<logLevel>[^|]+)\|(?<logType>[^|]+)\|Session mode: (?<profileType>\w+)");
        private static readonly Regex LogRecordStartPattern = CreateRegex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}(?: [+-]\d{2}:\d{2})?\|");

        private static Regex CreateRegex(string pattern) => new(
            pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        public static string GetDefaultLogsFolder()
        {
            string[] paths = {
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\EscapeFromTarkov",
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 3932890"
            };
            foreach (var path in paths)
            {
                using RegistryKey? regKey = Registry.LocalMachine.OpenSubKey(path);
                if (regKey == null)
                {
                    continue;
                }
                var installPath = regKey.GetValue("InstallLocation")?.ToString();
                if (installPath == null)
                {
                    continue;
                }
                var logsPath = Path.Combine(installPath, "Logs");
                if (!Directory.Exists(logsPath))
                {
                    logsPath = Path.Combine(installPath, "build", "Logs");
                }
                if (Directory.Exists(logsPath))
                {
                    return logsPath;
                }
            }
		    throw new Exception("No Tarkov install path found");
		}

        public GameWatcher()
		{
			Monitors = new();
			raidInfo = new RaidInfo();
            logRootWatcher = new FileSystemWatcher
            {
                Filter = "log_*",
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.DirectoryName,
            };
            activeLogWatcher = new FileSystemWatcher
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            activeLogWatcher.Filters.Add("*application.log");
            activeLogWatcher.Filters.Add("*application_000.log");
            activeLogWatcher.Filters.Add("*notifications.log");
            activeLogWatcher.Filters.Add("*notifications_000.log");
			processTimer = new System.Timers.Timer(TimeSpan.FromSeconds(30).TotalMilliseconds)
			{
				AutoReset = true,
				Enabled = false
			};
			screenshotWatcher = new FileSystemWatcher();
        }

        public void SetupScreenshotWatcher()
        {
            try
            {
                bool screensPathExists = Directory.Exists(ScreenshotsPath);
                if (!screensPathExists)
                {
                    //DebugMessage?.Invoke(this, new($"EFT screenshots folder not found; {ScreenshotsPath}"));
                }
                else
                {
                    //DebugMessage?.Invoke(this, new($"Watching EFT screenshots folder: {ScreenshotsPath}"));
                }
                string watchPath = screensPathExists ? ScreenshotsPath : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                screenshotWatcher.Path = watchPath;
                screenshotWatcher.IncludeSubdirectories = !screensPathExists;
                screenshotWatcher.Created -= ScreenshotWatcher_Created;
                screenshotWatcher.Created -= ScreenshotWatcher_FolderCreated;
                screenshotWatcher.Renamed -= ScreenshotWatcher_FolderCreated;
                if (screensPathExists)
                {
                    screenshotWatcher.Filter = "*.png";
                    screenshotWatcher.Created += ScreenshotWatcher_Created;
                }
                else
                {
                    screenshotWatcher.Created += ScreenshotWatcher_FolderCreated;
                    screenshotWatcher.Renamed += ScreenshotWatcher_FolderCreated;
                }
                screenshotWatcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                ExceptionThrown?.Invoke(this, new ExceptionEventArgs(ex, "initializing screenshot watcher"));
            }
            //DebugMessage?.Invoke(this, new($"Watching screenshot folder {screenshotWatcher.Path}"));
        }

        private void ScreenshotWatcher_FolderCreated(object sender, FileSystemEventArgs e)
        {
            if (e.FullPath.ToLower() == ScreenshotsPath.ToLower())
            {
                SetupScreenshotWatcher();
            }
        }
        private void ScreenshotWatcher_Created(object sender, FileSystemEventArgs e)
        {
            try
            {
                string filename = e.Name ?? "";
                var match = ScreenshotFilePattern.Match(filename);
                if (!match.Success)
                {
                    return;
                }
                var position = ScreenshotPositionPattern.Match(match.Groups["position"].Value);
                if (!position.Success)
                {
                    return;
                }
                var raid = raidInfo;
                if ((raid.Map == null) && Properties.Settings.Default.customMap != "")
                {
                    raid = new()
                    {
                        Map = TarkovDev.Maps.Find(m => m.nameId == Properties.Settings.Default.customMap),
                    };
                }
                if (raid.Map == null)
                {
                    return;
                }

                var rotation = QuarternionsToYaw(float.Parse(position.Groups["rx"].Value, CultureInfo.InvariantCulture), float.Parse(position.Groups["ry"].Value, CultureInfo.InvariantCulture), float.Parse(position.Groups["rz"].Value, CultureInfo.InvariantCulture), float.Parse(position.Groups["rw"].Value, CultureInfo.InvariantCulture));
                PlayerPosition?.Invoke(this, new(raid, CurrentProfile, new Position(position.Groups["x"].Value, position.Groups["y"].Value, position.Groups["z"].Value), rotation, filename));
                raid.Screenshots.Add(filename);
            } catch (Exception ex)
            {
                ExceptionThrown?.Invoke(this, new ExceptionEventArgs(ex, $"parsing screenshot {e.Name}"));
            }
        }

        private float QuarternionsToYaw(float x, float z, float y, float w)
        {
            // Calculate singularity test
            // Roll (x-axis rotation)
            /*float sinr_cosp = 2.0f * (w * x + y * z);
            float cosr_cosp = 1.0f - 2.0f * (x * x + y * y);
            float roll = (float)Math.Atan2(sinr_cosp, cosr_cosp);

            // Pitch (y-axis rotation)
            float sinp = 2.0f * (w * y - z * x);
            float pitch;
            if (Math.Abs(sinp) >= 1)
                pitch = Math.Sign(sinp) * (float)Math.PI / 2;  // Pitch is 90 degrees if out of range
            else
                pitch = (float)Math.Asin(sinp);*/

            // Yaw (z-axis rotation)
            float siny_cosp = 2.0f * (w * z + x * y);
            float cosy_cosp = 1.0f - 2.0f * (y * y + z * z);
            float yaw = (float)Math.Atan2(siny_cosp, cosy_cosp);

            // Convert radians to degrees
            //roll *= (180f / (float)Math.PI);
            //pitch *= (180f / (float)Math.PI);
            yaw *= (180f / (float)Math.PI);

            //System.Diagnostics.Debug.WriteLine($"roll: {roll}, pitch: {pitch}, yaw: {yaw}");

            return yaw;
        }

        public void Start()
        {
			try
			{
                logRootWatcher.Path = LogsPath;
                logRootWatcher.Created += LogRootWatcher_FolderCreated;
                logRootWatcher.Renamed += LogRootWatcher_FolderRenamed;
                logRootWatcher.EnableRaisingEvents = true;
                activeLogWatcher.Created += LogFileCreateWatcher_Created;
                activeLogWatcher.Renamed += LogFileCreateWatcher_Created;
                activeLogWatcher.Changed += LogFileCreateWatcher_Changed;
				processTimer.Elapsed += ProcessTimer_Elapsed;
				UpdateProcess();
				SetupScreenshotWatcher();
				processTimer.Enabled = true;
				if (Monitors.Count == 0)
				{
					WatchLogsFolder(GetLatestLogFolder());
				}
			}
			catch (Exception ex)
			{
                ExceptionThrown?.Invoke(this, new(ex, "starting game watcher"));
			}
        }

        private void LogFileCreateWatcher_Created(object sender, FileSystemEventArgs e)
        {
            string filename = e.Name ?? "";
            if (filename.Contains("application.log") || filename.Contains("application_000.log"))
            {
                StartNewMonitor(e.FullPath);
            }
            if (filename.Contains("notifications.log") || filename.Contains("notifications_000.log"))
            {
                StartNewMonitor(e.FullPath);
            }
            if (filename.Contains("output.log") || filename.Contains("output_000.log"))
            {
                StartNewMonitor(e.FullPath);
            }
        }

        private void LogRootWatcher_FolderCreated(object sender, FileSystemEventArgs e)
        {
            if (Directory.Exists(e.FullPath))
            {
                WatchLogsFolder(e.FullPath);
            }
        }

        private void LogRootWatcher_FolderRenamed(object sender, RenamedEventArgs e) =>
            LogRootWatcher_FolderCreated(sender, e);

        private void LogFileCreateWatcher_Changed(object sender, FileSystemEventArgs e)
        {
            foreach (var monitor in Monitors.Values)
            {
                if (string.Equals(monitor.Path, e.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    monitor.SignalChanged();
                    break;
                }
            }
        }

        internal void GameWatcher_NewLogData(object? sender, NewLogDataEventArgs e)
        {
            try
            {
                //DebugMessage?.Invoke(this, new DebugEventArgs(e.NewMessage));
                NewLogData?.Invoke(this, e);
                if (e.Type == GameLogType.Output)
                {
                    string outputData = outputLogTail + e.Data;
                    if (outputData.Contains(GameStoppingMarker))
                    {
                        RaidStopping?.Invoke(this, EventArgs.Empty);
                    }

                    int tailLength = Math.Min(outputData.Length, GameStoppingMarker.Length - 1);
                    outputLogTail = outputData[^tailLength..];

                    // output.log repeats messages that are already handled by the
                    // dedicated application and notification log monitors. It is
                    // watched only for the earlier GameStopping marker.
                    return;
                }
                //var logPattern = @"(?<message>^\d{4}-\d{2}-\d{2}.+$)\s*(?<json>^{[\s\S]+?^})?";
                //var logPattern = @"(?<date>^\d{4}-\d{2}-\d{2}) (?<time>\d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2})\|(?<logLevel>[^|]+)\|(?<logType>[^|]+)\|(?<message>.+$)\s*(?<json>^{[\s\S]+?^})?";
                var logMessages = LogPattern.Matches(e.Data);

#if DEBUG                
                //Debug.WriteLine("===log chunk start===");
                //Debug.WriteLine(e.Data);
                //Debug.WriteLine("===log chunk end===");
#endif

                foreach (Match logMessage in logMessages)
                {
                    DateTime? eventDate = null;
                    DateTime GetEventDate()
                    {
                        if (eventDate.HasValue) return eventDate.Value;
                        DateTime.TryParseExact(
                            logMessage.Groups["date"].Value + " " + logMessage.Groups["time"].Value,
                            "yyyy-MM-dd HH:mm:ss.fff",
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeLocal,
                            out var parsed);
                        eventDate = parsed;
                        return parsed;
                    }
                    var eventLine = logMessage.Groups["message"].Value;
                    //System.Diagnostics.Debug.WriteLine(eventLine);
                    if (eventLine.Contains("Session mode: "))
                    {
                        var modeMatch = SessionModePattern.Match(eventLine);
                        if (!modeMatch.Success)
                        {
                            continue;
                        }
                        CurrentProfile.Type = Enum.Parse<ProfileType>(modeMatch.Groups["mode"].Value, true);
                        raidInfo.Profile = CurrentProfile;
                        continue;
                    }
                    // Profile selection messages have changed names across EFT versions.
                    if (eventLine.Contains("SelectProfile ProfileId:")
                        || eventLine.Contains("SelectedProfile ProfileId:")
                        || eventLine.Contains("PrepareSelectedProfileLocally ProfileId:"))
                    {
                        var profileIdMatch = ProfilePattern.Match(eventLine);
                        if (!profileIdMatch.Success)
                        {
                            continue;
                        }
                        CurrentProfile.Id = profileIdMatch.Groups["profileId"].Value;
                        CurrentProfile.AccountId = profileIdMatch.Groups["accountId"].Value;
                        if (!e.InitialRead)
                        {
                            if (raidInfo.StartedTime != null && raidInfo.EndedTime == null)
                            {
                                raidInfo.EndedTime = GetEventDate();
                                RaidEnded?.Invoke(this, new(raidInfo, CurrentProfile));
                                TrimCompletedRaids();
                            }
                            else
                            {
                                System.Diagnostics.Debug.WriteLine("PROFILE CHANGED");
                                ProfileChanged?.Invoke(this, new(CurrentProfile));
                            }
                        }
                        continue;
                    }
                    if (eventLine.Contains("Control settings:"))
                    {
                        if (!logMessage.Groups["json"].Success)
                        {
                            continue;                            
                        }
                        var node = JsonNode.Parse(logMessage.Groups["json"].Value);
                        if (node == null)
                        {
                            continue;
                        }
                        ControlSettings?.Invoke(this, new ControlSettingsEventArgs() { ControlSettings = node });
                    }
                    if (e.InitialRead)
                    {
                        continue;
                    }
                    /*Debug.WriteLine("logged message");
                    Debug.WriteLine(eventLine);
                    Debug.WriteLine("logged json");
                    Debug.WriteLine(jsonString);*/
                    JsonNode? jsonNode = null;
                    JsonNode? GetJsonNode()
                    {
                        if (jsonNode != null || !logMessage.Groups["json"].Success) return jsonNode;
                        jsonNode = JsonNode.Parse(logMessage.Groups["json"].Value);
                        return jsonNode;
                    }
                    if (!eventLine.Contains("application|", StringComparison.Ordinal) &&
                        !eventLine.Contains("Got notification |", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (eventLine.Contains("Got notification | GroupMatchInviteAccept"))
                    {
                        // GroupMatchInviteAccept occurs when someone you send an invite accepts
                        // GroupMatchInviteSend occurs when you receive an invite and either accept or decline
                        GroupInviteAccept?.Invoke(this, new LogContentEventArgs<GroupLogContent>() { LogContent = GetJsonNode()?.AsObject().Deserialize<GroupLogContent>() ?? throw new Exception("Error parsing GroupEventArgs"), Profile = CurrentProfile });
                    }
                    if (eventLine.Contains("Got notification | GroupMatchUserLeave"))
                    {
                        // User left the group
                        GroupUserLeave?.Invoke(this, new LogContentEventArgs<GroupMatchUserLeaveLogContent>() { LogContent = GetJsonNode()?.AsObject().Deserialize<GroupMatchUserLeaveLogContent>() ?? throw new Exception("Error parsing GroupMatchUserLeaveEventArgs"), Profile = CurrentProfile });
                    }
					if (eventLine.Contains("Got notification | GroupMatchWasRemoved"))
                    {
                        // When the group is disbanded
                        GroupDisbanded?.Invoke(this, new());
                    }
                    if (eventLine.Contains("Got notification | GroupMatchRaidSettings"))
                    {
                        // Occurs when group leader invites members to be ready
                        GroupRaidSettings?.Invoke(this, new LogContentEventArgs<GroupRaidSettingsLogContent>() { LogContent = GetJsonNode()?.AsObject().Deserialize<GroupRaidSettingsLogContent>() ?? throw new Exception("Error parsing GroupRaidSettingsEventArgs"), Profile = CurrentProfile });
                    }
                    if (eventLine.Contains("Got notification | GroupMatchRaidReady"))
                    {
                        // Occurs for each other member of the group when ready
                        GroupMemberReady?.Invoke(this, new LogContentEventArgs<GroupMatchRaidReadyLogContent>() { LogContent = GetJsonNode()?.AsObject().Deserialize<GroupMatchRaidReadyLogContent>() ?? throw new Exception("Error parsing GroupMatchRaidReadyEventArgs"), Profile = CurrentProfile });
                    }
                    /*if (eventLine.Contains("application|Matching with group id"))
                    {
                        MapLoading?.Invoke(this, new());
                    }*/
                    if (eventLine.Contains("application|scene preset path:"))
                    {
                        // When a map starts loading
                        raidInfo = new()
                        {
                            Profile = CurrentProfile,
                        };
                        var bundleMatch = MapBundlePattern.Match(eventLine);
                        if (bundleMatch.Success)
                        {
                            var scenePath = $"maps/{bundleMatch.Groups["mapBundleName"].Value}.bundle";
                            var map = TarkovDev.Maps.Find((map) => map.scenePath == scenePath);
                            if (map != null)
                            {
                                raidInfo.Map = map;
                                MapLoading?.Invoke(this, new(raidInfo, CurrentProfile));
                            }
                        }
                    }
                    if (eventLine.Contains("application|LocationLoaded"))
                    {
                        // The map has been loaded and the game is searching for a match
                        raidInfo.MapLoadTime = float.Parse(LocationLoadPattern.Match(eventLine).Groups["loadTime"].Value.Replace(",", "."), CultureInfo.InvariantCulture);
						//MatchingStarted?.Invoke(this, new(raidInfo, CurrentProfile));
					}
					if (eventLine.Contains("application|MatchingCompleted"))
					{
						// Matching is complete and we are locked to a server with other players
						// Just the queue time is available so far
						// Occurs on initial raid load and when the user cancels matching
                        // Does not occur when the user re-connects to a raid in progress
						var queueTimeMatch = MatchingCompletedPattern.Match(eventLine);
						raidInfo.QueueTime = float.Parse(queueTimeMatch.Groups["queueTime"].Value.Replace(",", "."), CultureInfo.InvariantCulture);
					}
                    if (eventLine.Contains("application|TRACE-NetworkGameCreate profileStatus"))
                    {
                        // Immediately after matching is complete
                        // Sufficient information is available to raise the MatchFound event
                        var mapUnknown = raidInfo.Map == null;
                        var mapNameId = LocationPattern.Match(eventLine).Groups["map"].Value;
                        raidInfo.Map = TarkovDev.Maps.Find(map => map.nameId == mapNameId);
                        raidInfo.Online = eventLine.Contains("RaidMode: Online");
                        raidInfo.RaidId = RaidIdPattern.Match(eventLine).Groups["raidId"].Value;
                        if (Raids.ContainsKey(raidInfo.RaidId)) {
                            raidInfo = Raids[raidInfo.RaidId];
                            raidInfo.Reconnected = true;
                        }
                        else
                        {
                            Raids.Add(raidInfo.RaidId, raidInfo);
                            TrimCompletedRaids();
                        }
                        if (!raidInfo.Reconnected && raidInfo.Online && raidInfo.QueueTime > 0)
                        {
                            // Raise the MatchFound event only if we queued; not if we are re-loading back into a raid
                            MatchFound?.Invoke(this, new(raidInfo, CurrentProfile));
                        }
                        if (mapUnknown)
                        {
                            MapLoading?.Invoke(this, new(raidInfo, CurrentProfile));
                        }
                        MapLoaded?.Invoke(this, new(raidInfo, CurrentProfile));
                    }
                    if (eventLine.Contains("application|GameStarting"))
                    {
                        // GameStarting always happens for PMCs and sometimes happens for scavs.
                        // For PMCs, it corresponds with the start of the countdown timer.
                        if (!raidInfo.Reconnected)
                        {
                            raidInfo.StartingTime = GetEventDate();
                        }
                        RaidStarting?.Invoke(this, new(raidInfo, CurrentProfile));
                    }
                    if (eventLine.Contains("application|GameStarted"))
                    {
                        // Raid begins, either at the end of the countdown for PMC, or immediately as a scav
                        if (!raidInfo.Reconnected)
                        {
                            raidInfo.StartedTime = GetEventDate();
                        }
                        RaidStarted?.Invoke(this, new(raidInfo, CurrentProfile));
                        //raidInfo = new();
                    }
                    if (eventLine.Contains("application|Network game matching aborted") || eventLine.Contains("application|Network game matching cancelled"))
                    {
                        // User cancelled matching
                        MatchingAborted?.Invoke(this, new(raidInfo, CurrentProfile));
                        raidInfo = new()
                        {
                            Profile = CurrentProfile,
                        };
                    }
                    if (eventLine.Contains("Got notification | UserMatchOver"))
                    {
                        var raidExitJson = GetJsonNode();
                        RaidExited?.Invoke(this, new RaidExitedEventArgs { Map = raidExitJson?["location"]?.ToString() ?? throw new Exception("Error parsing raid location"), RaidId = raidExitJson?["shortId"]?.ToString() });
                        raidInfo = new()
                        {
                            Profile = CurrentProfile,
                        };
                    }
                    if (eventLine.Contains("application|Init: pstrGameVersion: "))
                    {
                        if (raidInfo.EndedTime != null)
                        {
                            ExitedPostRaidMenus?.Invoke(this, new(raidInfo, CurrentProfile));
                            raidInfo = new()
                            {
                                Profile = CurrentProfile,
                            };
                        }
                    }
                    if (eventLine.Contains("Got notification | ChatMessageReceived"))
                    {
                        var chatJson = GetJsonNode();
                        var messageEvent = chatJson?.AsObject().Deserialize<ChatMessageLogContent>() ?? throw new Exception("Error parsing ChatMessageLogContent");
                        if (messageEvent.message.type == MessageType.PlayerMessage)
                        {
                            continue;
                        }
                        var systemMessageEvent = chatJson?.AsObject().Deserialize<SystemChatMessageLogContent>() ?? throw new Exception ("Error parsing SystemChatMessageLogContent");
                        if (messageEvent.message.type == MessageType.FleaMarket)
						{
							if (systemMessageEvent.message.templateId == "5bdabfb886f7743e152e867e 0")
							{
								FleaSold?.Invoke(this, new LogContentEventArgs<FleaSoldMessageLogContent>() { LogContent = chatJson?.AsObject().Deserialize<FleaSoldMessageLogContent>() ?? throw new Exception("Error parsing FleaSoldMessageLogContent"), Profile = CurrentProfile });
								continue;
							}
							if (systemMessageEvent.message.templateId == "5bdabfe486f7743e1665df6e 0")
							{
								FleaOfferExpired?.Invoke(this, new LogContentEventArgs<FleaExpiredMessageLogContent>() { LogContent = chatJson?.AsObject().Deserialize<FleaExpiredMessageLogContent>() ?? throw new Exception("Error parsing FleaExpiredMessageLogContent"), Profile = CurrentProfile });
								continue;
							}
						}
                        if (systemMessageEvent.message.type >= MessageType.TaskStarted && systemMessageEvent.message.type <= MessageType.TaskFinished)
                        {
                            var args = chatJson?.AsObject().Deserialize<TaskStatusMessageLogContent>() ?? throw new Exception("Error parsing TaskStatusMessageLogContent");
                            TaskModified?.Invoke(this, new LogContentEventArgs<TaskStatusMessageLogContent>() { LogContent = args, Profile = CurrentProfile });
                            if (args.Status == TaskStatus.Started)
                            {
                                TaskStarted?.Invoke(this, new LogContentEventArgs<TaskStatusMessageLogContent>() { LogContent = args, Profile = CurrentProfile });
                            }
                            if (args.Status == TaskStatus.Failed)
                            {
                                TaskFailed?.Invoke(this, new LogContentEventArgs<TaskStatusMessageLogContent>() { LogContent = args, Profile = CurrentProfile });
                            }
                            if (args.Status == TaskStatus.Finished)
                            {
                                TaskFinished?.Invoke(this, new LogContentEventArgs<TaskStatusMessageLogContent>() { LogContent = args, Profile = CurrentProfile });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                var context = e.Data.Length <= 4096 ? e.Data : e.Data[^4096..];
                ExceptionThrown?.Invoke(this, new ExceptionEventArgs(
                    ex,
                    $"parsing {e.Type} log data (last {context.Length} characters) {context}"));
            }
        }

        private void ProcessTimer_Elapsed(object? sender, System.Timers.ElapsedEventArgs e)
        {
            UpdateProcess();
        }

        public Dictionary<DateTime, string> GetLogFolders(CancellationToken cancellationToken = default)
        {
			Dictionary<DateTime, string> folderDictionary = new();
            if (LogsPath == "")
            {
                return folderDictionary;
			}

			// Find all of the log folders in the Logs directory
            // For each log folder, get the timestamp from the folder name
            foreach (string folderName in Directory.EnumerateDirectories(LogsPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var match = LogFolderPattern.Match(folderName);
                if (!match.Success ||
                    !DateTime.TryParseExact(
                        match.Groups["timestamp"].Value,
                        "yyyy.MM.dd_H-mm-ss",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var folderDate))
                {
                    continue;
                }
                folderDictionary.Add(folderDate, folderName);
            }
            // Return the dictionary sorted by the timestamp
            var sortedFolders = new Dictionary<DateTime, string>(folderDictionary.Count);
            foreach (var folder in folderDictionary.OrderByDescending(key => key.Key))
                sortedFolders.Add(folder.Key, folder.Value);
            return sortedFolders;
        }

        // Process the log files in the specified folder
        public void ProcessLogs(LogDetails target, List<LogDetails> profiles)
        {
            for (var i = 0; i < profiles.Count; i++)
            {
                var logProfile = profiles[i];
                if (logProfile.Profile.Id != target.Profile.Id)
                {
                    continue;
                }
                var endDate = DateTime.Now.AddYears(1);
                if (profiles.Count > 1 && i + 1 < profiles.Count)
                {
                    endDate = profiles[i + 1].Date;
                }
                var logFiles = Directory.GetFiles(logProfile.Folder);
                // TODO: This could be improved by processing lines in the order they were created
                // rather than a full file at a time, this could be valuable for future features
                foreach (string logFile in logFiles)
                {
                    GameLogType logType;
                    // Check which type of log file this is by the filename
                    if (logFile.Contains("application.log") || logFile.Contains("application_000.log"))
                    {
                        logType = GameLogType.Application;
                    }
                    else if (logFile.Contains("notifications.log") || logFile.Contains("notifications_000.log"))
                    {
                        logType = GameLogType.Notifications;
                    }
                    else if (logFile.Contains("traces.log") || logFile.Contains("traces_000.log"))
                    {
                        // logType = GameLogType.Traces;
                        // Traces are not currently used, so skip them
                        continue;
                    }
                    else
                    {
                        // We're not a known log type, so skip this file
                        continue;
                    }

                    using var fileStream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var textReader = new StreamReader(fileStream, Encoding.UTF8);
                    foreach (var record in EnumerateLogRecords(textReader))
                    {
                        var match = LogPattern.Match(record);
                        if (!match.Success) continue;
                        var dateTimeString = match.Groups["date"].Value + " " + match.Groups["time"].Value;
                        DateTime logMessageDate = DateTime.ParseExact(dateTimeString, "yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);

                        if (logMessageDate < logProfile.Date || logMessageDate >= endDate)
                        {
                            continue;
                        }

                        GameWatcher_NewLogData(this, new NewLogDataEventArgs { Type = logType, Data = match.Value });
                    }
                }
            }
        }

        private void TrimCompletedRaids()
        {
            var completedRaidIds = Raids
                .Where(raid => raid.Value.EndedTime != null)
                .OrderBy(raid => raid.Value.EndedTime)
                .Select(raid => raid.Key)
                .ToList();

            var removeCount = completedRaidIds.Count - MaximumCompletedRaids;
            for (var i = 0; i < removeCount; i++)
            {
                Raids.Remove(completedRaidIds[i]);
            }
        }

        private static IEnumerable<string> EnumerateLogRecords(StreamReader reader)
        {
            StringBuilder? record = null;
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (LogRecordStartPattern.IsMatch(line))
                {
                    if (record != null) yield return record.ToString();
                    record = new StringBuilder(line);
                }
                else if (record != null)
                {
                    record.AppendLine();
                    record.Append(line);
                }
            }
            if (record != null) yield return record.ToString();
        }

        public List<LogDetails> GetLogDetails(
            string folderPath,
            CancellationToken cancellationToken = default)
        {
            List<LogDetails> logDetails = new();
            if (!Directory.Exists(folderPath))
            {
                return logDetails;
            }
            var appLogPath = "";
            foreach (var file in Directory.GetFiles(folderPath))
            {
                if (file.EndsWith("application.log") || file.EndsWith("application_000.log"))
                {
                    appLogPath = file;
                    break;
                }
            }
            if (appLogPath == "")
            {
                return logDetails;
            }
            using var fileStream = new FileStream(appLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var textReader = new StreamReader(fileStream, Encoding.UTF8);
            var matches = new List<Match>();
            var profileTypeMatches = new List<Match>();
            string? line;
            while ((line = textReader.ReadLine()) != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var profileMatch = ProfileDetailsPattern.Match(line);
                if (profileMatch.Success) matches.Add(profileMatch);
                var profileTypeMatch = ProfileTypeDetailsPattern.Match(line);
                if (profileTypeMatch.Success) profileTypeMatches.Add(profileTypeMatch);
            }
            if (matches.Count == 0)
            {
                return logDetails;
            }
            for (var i = 0; i < matches.Count; i++)
            {
                Match match = matches[i];
                var dateTimeString = match.Groups["date"].Value + " " + match.Groups["time"].Value;
                DateTime profileDate = DateTime.ParseExact(dateTimeString, "yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
                ProfileType profileType = ProfileType.Regular;
                if (matches.Count == profileTypeMatches.Count)
                {
                    profileType = Enum.Parse<ProfileType>(profileTypeMatches[i].Groups["profileType"].Value, true);
                }
                logDetails.Add(new LogDetails()
                {
                    Profile = new() { Id = match.Groups["profileId"].Value, Type = profileType },
                    AccountId = Int32.Parse(match.Groups["accountId"].Value),
                    Date = profileDate,
                    Version = new Version(match.Groups["version"].Value),
                    Folder = folderPath,
                });
            }
            return logDetails;
        }

        public List<LogDetails> GetLogBreakpoints(
            string profileId,
            CancellationToken cancellationToken = default)
        {
            List<LogDetails> breakpoints = new();
            var seen = new HashSet<(Version Version, string ProfileId)>();
            if (profileId == "")
            {
                return breakpoints;
            }
            foreach (var kvp in GetLogFolders(cancellationToken).OrderBy(key => key.Key))
            {
                cancellationToken.ThrowIfCancellationRequested();
                List<LogDetails> folderBreakpoints = GetLogDetails(kvp.Value, cancellationToken);
                foreach(var breakpoint in folderBreakpoints)
                {
                    if (breakpoint.Profile.Id != profileId)
                    {
                        continue;
                    }
                    if (seen.Add((breakpoint.Version, breakpoint.Profile.Id)))
                    {
                        breakpoints.Add(breakpoint);
                    }
                }
            }
            return breakpoints;
        }

        public void ProcessLogsFromBreakpoint(LogDetails breakpoint)
        {
            List<List<LogDetails>> logDetails = new();
            var logFolders = Directory.GetDirectories(LogsPath);
            // For each log folder, get the details
            foreach (string folderName in logFolders)
            {
                var details = GetLogDetails(folderName);
                if (details.Count == 0)
                {
                    continue;
                }
                if (!details.Any(d => d.Profile.Id == breakpoint.Profile.Id))
                {
                    continue;
                }
                if (!details.Any(d => d.Date >= breakpoint.Date))
                {
                    continue;
                }
                logDetails.Add(details);
            }
            logDetails = logDetails.OrderBy(det => det[0].Date).ToList();
            foreach (var details in logDetails)
            {
                ProcessLogs(breakpoint, details);
            }
        }

        private void UpdateProcess()
        {
            try
            {
                if (process != null)
                {
                    if (!process.HasExited)
                    {
                        return;
                    }
                    //DebugMessage?.Invoke(this, new DebugEventArgs("EFT exited."));
                    process.Dispose();
                    process = null;
                }
                raidInfo = new();
                var processes = Process.GetProcessesByName("EscapeFromTarkov");
                if (processes.Length == 0)
                {
                    //DebugMessage?.Invoke(this, new DebugEventArgs("EFT not running."));
                    process = null;
                    return;
                }
                process = processes.First();
                foreach (var candidate in processes.Skip(1)) candidate.Dispose();
                GameStarted?.Invoke(this, new EventArgs());

            } catch (Exception ex)
            {
                ExceptionThrown?.Invoke(this, new(ex, "watching for EFT process"));
            }
        }

        private string GetLatestLogFolder()
        {
            var logFolders = System.IO.Directory.GetDirectories(LogsPath);
            var latestDate = new DateTime(0);
            var latestLogFolder = logFolders.Last();
            foreach (var logFolder in logFolders)
            {
                var dateTimeMatch = LogFolderPattern.Match(logFolder).Groups["timestamp"];
                if (!dateTimeMatch.Success)
                {
                    continue;
                }
                var dateTimeString = dateTimeMatch.Value;

                var logDate = DateTime.ParseExact(dateTimeString, "yyyy.MM.dd_H-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
                if (logDate > latestDate)
                {
                    latestDate = logDate;
                    latestLogFolder = logFolder;
                }
            }
            return latestLogFolder ?? "";
        }

        private void WatchLogsFolder(string folderPath)
        {
            activeLogWatcher.EnableRaisingEvents = false;
            activeLogWatcher.Path = folderPath;
            var files = System.IO.Directory.GetFiles(folderPath);
            List<string> monitoringLogs = new() { "notifications.log", "application.log", "output.log", "notifications_000.log", "application_000.log", "output_000.log" };
            var startupMonitors = new Dictionary<GameLogType, LogMonitor>();

            foreach (var file in files)
            {
                foreach (var logType in monitoringLogs)
                {
                    if (!file.Contains(logType))
                    {
                        continue;
                    }

                    var monitor = CreateNewMonitor(file);
                    if (monitor != null)
                    {
                        startupMonitors[monitor.Type] = monitor;
                    }
                    break;
                }
            }
            activeLogWatcher.EnableRaisingEvents = true;

            if (InitialLogsRead)
            {
                foreach (var monitor in startupMonitors.Values)
                {
                    _ = monitor.Start();
                }
                return;
            }

            var monitorsRemaining = startupMonitors.Count;
            if (monitorsRemaining == 0)
            {
                return;
            }

            var initializationRaised = 0;
            foreach (var monitor in startupMonitors.Values)
            {
                EventHandler? initialReadHandler = null;
                initialReadHandler = (sender, e) =>
                {
                    monitor.InitialReadComplete -= initialReadHandler;
                    if (Interlocked.Decrement(ref monitorsRemaining) == 0 &&
                        Interlocked.Exchange(ref initializationRaised, 1) == 0)
                    {
                        InitialLogsRead = true;
                        InitialReadComplete?.Invoke(this, new(CurrentProfile));
                    }
                };
                monitor.InitialReadComplete += initialReadHandler;
            }

            // A non-application monitor can complete synchronously. Start only after
            // every completion handler is attached so initialization cannot miss it.
            foreach (var monitor in startupMonitors.Values)
            {
                _ = monitor.Start();
            }
        }

        private void StartNewMonitor(string path)
        {
            var monitor = CreateNewMonitor(path);
            if (monitor != null)
            {
                _ = monitor.Start();
            }
        }

        private LogMonitor? CreateNewMonitor(string path)
        {
            GameLogType? newType = null;
            if (path.Contains("application.log") || path.Contains("application_000.log"))
            {
                newType = GameLogType.Application;
                CurrentProfile = new();
            }
            if (path.Contains("notifications.log") || path.Contains("notifications_000.log"))
            {
                newType = GameLogType.Notifications;
            }
            if (path.Contains("output.log") || path.Contains("output_000.log"))
            {
                newType = GameLogType.Output;
                outputLogTail = "";
            }
            if (path.Contains("traces.log") || path.Contains("traces_000.log"))
            {
                newType = GameLogType.Traces;
            }
            if (newType == null)
            {
                return null;
            }
            //Debug.WriteLine($"Starting new {newType} monitor at {path}");
            if (Monitors.ContainsKey((GameLogType)newType))
            {
                Monitors[(GameLogType)newType].Dispose();
            }
            var newMon = new LogMonitor(path, (GameLogType)newType);
            newMon.NewLogData += GameWatcher_NewLogData;
            newMon.Exception += (sender, e) => {
                ExceptionThrown?.Invoke(sender, e);
            };
            Monitors[(GameLogType)newType] = newMon;
            return newMon;
        }

        public void Dispose()
        {
            processTimer.Stop();
            processTimer.Elapsed -= ProcessTimer_Elapsed;
            processTimer.Dispose();
            logRootWatcher.EnableRaisingEvents = false;
            logRootWatcher.Created -= LogRootWatcher_FolderCreated;
            logRootWatcher.Renamed -= LogRootWatcher_FolderRenamed;
            logRootWatcher.Dispose();
            activeLogWatcher.EnableRaisingEvents = false;
            activeLogWatcher.Created -= LogFileCreateWatcher_Created;
            activeLogWatcher.Renamed -= LogFileCreateWatcher_Created;
            activeLogWatcher.Changed -= LogFileCreateWatcher_Changed;
            activeLogWatcher.Dispose();
            screenshotWatcher.EnableRaisingEvents = false;
            screenshotWatcher.Created -= ScreenshotWatcher_Created;
            screenshotWatcher.Created -= ScreenshotWatcher_FolderCreated;
            screenshotWatcher.Renamed -= ScreenshotWatcher_FolderCreated;
            screenshotWatcher.Dispose();
            foreach (var monitor in Monitors.Values) monitor.Dispose();
            Monitors.Clear();
            process?.Dispose();
            process = null;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
	}
	public enum GameLogType
	{
		Application,
		Notifications,
		Output,
		Traces
	}
    public enum MessageType
	{
		PlayerMessage = 1,
        Insurance = 2,
        FleaMarket = 4,
        InsuranceReturn = 8,
		TaskStarted = 10,
		TaskFailed = 11,
		TaskFinished = 12,
        TwitchDrop = 13,
	}
	public enum TaskStatus
	{
        None = 0,
		Started = 10,
		Failed = 11,
		Finished = 12
	}
	public enum RaidType
	{
		Unknown,
		PMC,
		Scav,
        PVE,
	}
	public enum GroupInviteType
	{
		Accepted,
		Sent
    }
    public class RaidInfo
    {
        public TarkovDev.Map Map { get; set; }
        public string RaidId { get; set; }
        public bool Online { get; set; }
        public float MapLoadTime { get; set; }
        public float QueueTime { get; set; }
        public bool Reconnected { get; set; }
        public Profile Profile { get; set; }
        public RaidType RaidType { 
            get
            {
                if (this.Profile.Type == ProfileType.PVE)
                {
                    return RaidType.PVE;
                }
                // if raid hasn't started, we don't have enough info to know what type it is
                if (StartedTime == null)
                {
                    return RaidType.Unknown;
                }

                // if GameStarting appeared, could be PMC or scav
                // check time elapsed between the two to account for the PMC countdown
                if (StartingTime != null && (StartedTime - StartingTime)?.TotalSeconds > 3)
                {
                    return RaidType.PMC;
                }

                // not PMC, so must be scav
                return RaidType.Scav;
            }
        }
        public DateTime? StartingTime { get; set; }
        public DateTime? StartedTime { get; set; }
        public DateTime? EndedTime { get; set; }
        public List<string> Screenshots { get; set; } = new();
        public RaidInfo()
        {
            Map = null;
            Online = false;
            RaidId = "";
            MapLoadTime = 0;
            QueueTime = 0;
            Reconnected = false;
            Profile = new();
        }
    }
    public class Position
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public Position() { }
        public Position(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }
        public Position(string x, string y, string z)
        {
            X = float.Parse(x, CultureInfo.InvariantCulture);
            Y = float.Parse(y, CultureInfo.InvariantCulture);
            Z = float.Parse(z, CultureInfo.InvariantCulture);
        }
    }
    public class RaidExitedEventArgs : EventArgs
	{
		public string Map { get; set; }
		public string? RaidId { get; set; }
	}
    public class RaidInfoEventArgs : EventArgs
    {
        public RaidInfo RaidInfo { get; set; }
        public Profile Profile { get; set; }
        public RaidInfoEventArgs(RaidInfo raidInfo, Profile profile)
        {
            RaidInfo = raidInfo;
            Profile = profile;
        }
    }
	public class ExceptionEventArgs : EventArgs
	{
		public Exception Exception { get; set; }
        public string Context { get; set; }
		public ExceptionEventArgs(Exception ex, string context)
		{
			this.Exception = ex;
            Context = context;
		}
	}
	public class DebugEventArgs : EventArgs
	{
		public string Message { get; set; }
		public DebugEventArgs(string message)
		{
			this.Message = message;
		}
	}
    public class PlayerPositionEventArgs : RaidInfoEventArgs
    {
        public Position Position { get; set; }
        public float Rotation { get; set; }
        public string Filename { get; set; }
        public PlayerPositionEventArgs(RaidInfo raidInfo, Profile profile, Position position, float rotation, string filename) : base(raidInfo, profile)
        {
            this.Position = position;
            this.Rotation = rotation;
            this.Filename = filename;
        }
    }

    public class LogDetails
    {
        public Profile Profile { get; set; }
        public int AccountId { get; set; }
        public DateTime Date { get; set; }
        public Version Version { get; set; }
        public string Folder { get; set; }
    }

    public enum ProfileType
    {
        PVE,
        Regular,
    }

    public class Profile
    {
        public string Id { get; set; } = "";
        public ProfileType Type { get; set; } = ProfileType.Regular;
        public string AccountId { get; set; } = "";
    }

    public class ProfileEventArgs : EventArgs
    {
        public Profile Profile { get; set; }
        public ProfileEventArgs(Profile profile)
        {
            Profile = profile;
        }
    }

    public class LogContentEventArgs<T> : EventArgs where T : JsonLogContent
    {
        public T LogContent { get; set; }
        public Profile Profile { get; set; }

    }

    public class ControlSettingsEventArgs : EventArgs
    {
        public JsonNode ControlSettings { get; set; }
    }
}
