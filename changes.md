# TarkovMonitor Minimap, Performance, and Reliability Changes

## Purpose of this document

This document explains the major changes made to TarkovMonitor, how they work, and why they were implemented this way. It is intended to be understandable by someone who does not write software while still providing enough code references for a developer to follow the implementation.

The work had three main goals:

1. Add a useful in-game minimap without reading Escape from Tarkov's memory or injecting code into the game.
2. reduce RAM and CPU usage without making updates slower or removing features.
3. improve reliability around startup, API data, screenshots, networking, and cleanup.

TarkovMonitor remains an external Windows application. It watches files that EFT creates, stores a small amount of state, and draws the minimap in its own transparent window. It does not attach to EFT, inspect EFT process memory, or render inside the game process. That describes the implementation, but it should not be interpreted as official BattlEye or Battlestate Games approval.

## .NET 10 and dependency modernization

The application and test projects now target `net10.0-windows` instead of the unsupported .NET 6 target. Both publish profiles and the GitHub build/release workflows use the same target, so local builds and release artifacts no longer depend on different framework generations. Release builds remain self-contained, single-file, ReadyToRun, and `win-x64`; users do not need to install the .NET desktop runtime separately.

Direct packages were updated together so the framework, embedded browser, UI components, HTTP clients, audio code, database provider, and build tooling use mutually compatible releases. The main updates are Blazor WebView 10.0.80, WebView2 SDK 1.0.4078.44, MudBlazor 9.7.0, Refit 13.1.0, NAudio 2.3.0, System.Data.SQLite 2.0.3, Microsoft localization 10.0.10, and Humanizer.Core 3.0.10. Using `Humanizer.Core` instead of the full Humanizer meta-package avoids carrying unused language satellite packages.

`WindowsAPICodePack-Shell` was removed. It targeted the old .NET Framework and introduced compatibility and `WindowsBase` assembly warnings. The one feature that used it—the custom EFT log-folder picker—now uses the folder dialog built into modern WinForms and saves the same setting as before.

MudBlazor changed several public APIs between versions 6 and 9. The main layout now includes the required popover provider, explicitly uses the dark palette, and uses the current palette property names. Dialog components receive `IMudDialogInstance`, and callers use the asynchronous dialog and message-box APIs. Snackbar click handling and renamed component parameters were updated without changing what the controls do.

Refit 13 wraps failures that occur before an HTTP response in `ApiRequestException`. TarkovTracker's TLS fallback now handles that type and still walks its inner exceptions to recognize a TLS negotiation failure. Token passing, user-agent identification, current endpoint selection, and the Windows-compatible fallback endpoint remain unchanged.

WebView2 runtime detection no longer guesses from registry keys. `Splash` asks the WebView2 SDK for the installed Evergreen version and catches its specific not-installed exception. If the runtime is missing, the existing Microsoft bootstrapper flow remains, but the obsolete `WebClient` download was replaced with `HttpClient` and a temporary installer file. The app continues to use the shared Evergreen runtime rather than bundling a fixed browser.

The SQLite file location, connection string, table definitions, migrations, and queries were not changed. Updating the provider therefore does not recreate or convert a user's statistics database. The `SourceGear.sqlite3` native runtime package is included explicitly because the 2.x provider loads `e_sqlite3`; published builds now carry the required Windows SQLite binary.

## How the minimap works

At a high level, the minimap uses information EFT already writes to disk:

1. TarkovMonitor reads EFT logs to learn when a raid starts and which map is loading.
2. The player takes an EFT screenshot, manually or through the optional automatic screenshot feature.
3. EFT includes the player's position and camera rotation in the screenshot filename.
4. TarkovMonitor reads that filename and converts it into map coordinates.
5. A separate, click-through window displays the map and moves a player arrow to the new position.

No continuous location feed is available from the logs. A screenshot is therefore the event that supplies a new position. Between screenshots, the marker remains at the most recently reported position.

### Detecting screenshots and extracting the position

[GameWatcher.cs](TarkovMonitor/GameWatcher.cs) owns the `FileSystemWatcher` that monitors EFT's screenshot directory. `SetupScreenshotWatcher` handles both cases where the screenshot folder already exists and where EFT creates it later.

When a PNG is created, `ScreenshotWatcher_Created` performs the following work:

- `ScreenshotFilePattern` verifies that the filename has EFT's coordinate format.
- `ScreenshotPositionPattern` extracts the X, Y, and Z coordinates and the four quaternion rotation values.
- `QuarternionsToYaw` converts the quaternion into a compass-like yaw angle that the minimap arrow can use.
- A `PlayerPositionEventArgs` event is raised with the map, coordinates, rotation, and filename.
- The filename is added to the active raid's `RaidInfo.Screenshots` collection. This is important for optional cleanup after the raid.

The regular expressions are compiled once and reused. They also have timeouts so malformed input cannot leave a regular-expression operation running indefinitely.

### Holding the latest position safely

[PlayerPositionStore.cs](TarkovMonitor/PlayerPositionStore.cs) is the small shared state container between the game watcher and the overlay. `PlayerPositionSnapshot` contains:

- The raid session identifier.
- The normalized map key.
- X, Y, and Z coordinates.
- Player rotation.
- The screenshot filename.

Access is protected by a lock because file notifications, UI work, and overlay updates can occur on different threads. `BeginRaid`, `UpdateMap`, `Update`, and `EndRaid` change the state and then raise one `Changed` event.

Each new raid gets a monotonically increasing `RaidSessionId`. The identifier is also used to update one position message for that raid instead of appending a new message after every screenshot. Ending a raid clears the active map and position so an old position cannot leak into the next raid.

### Connecting game events to the overlay

[MainBlazorUI.cs](TarkovMonitor/MainBlazorUI.cs) creates one `PlayerPositionStore` and registers it with dependency injection so both the main UI and minimap use the same instance.

`Eft_PlayerPosition`:

1. Resolves EFT's map name through `TarkovDev.FindMapByNameId`.
2. Updates the local `PlayerPositionStore`.
3. Calls `MessageLog.UpsertMessage` with a raid-specific key, replacing the prior position message for the same raid.
4. Calls `SocketClient.QueuePlayerPosition` for users who also enabled the tarkov.dev website remote.

The local minimap does not depend on the website remote. The two features consume the same position event but have separate display paths.

## The overlay window

The minimap is not drawn over EFT by modifying the game. It is a separate topmost Windows form containing a Blazor WebView.

### Creating the window only when needed

[MapOverlayController.cs](TarkovMonitor/MapOverlayController.cs) controls the overlay's lifetime. The controller listens for:

- Raid-state changes from `PlayerPositionStore`.
- Changes to the `mapOverlayEnabled` setting.
- The global `Ctrl+Shift+M` hotkey.

`UpdateLifecycle` creates `MapOverlayForm` only when the minimap is enabled and a raid is active. After the raid, the form and its WebView are destroyed when the overlay is locked. Pressing the hotkey can temporarily create the form outside a raid so placement can still be edited.

This lifetime is intentional. A WebView is effectively a small browser and can use considerably more memory than a normal label or button. Avoiding a permanent second WebView is one of the largest minimap-specific RAM savings.

The hotkey is registered by a small message-only `NativeWindow`, `HotkeyWindow`, rather than by keeping the full overlay form alive. `MOD_NOREPEAT` prevents a held key from toggling edit mode repeatedly. If Windows cannot register the shortcut, TarkovMonitor adds a warning to the message log.

### Click-through and edit modes

[MapOverlayForm.cs](TarkovMonitor/MapOverlayForm.cs) uses standard Windows extended window styles:

- `WS_EX_TRANSPARENT` lets mouse input pass through the locked minimap to EFT.
- `WS_EX_NOACTIVATE` prevents the overlay from taking keyboard focus.
- `WS_EX_TOOLWINDOW` keeps it out of the normal taskbar and Alt+Tab application list.

While locked, the form is borderless, click-through, and shown without activation. Pressing `Ctrl+Shift+M` enters interaction mode, removes the transparent/no-activate styles, and changes the border to a resizable tool window. The user can then drag or resize it. Pressing the hotkey again:

- Clamps the size to 240–700 pixels.
- Captures the position relative to the current monitor's working area.
- Saves the monitor, position, and size.
- Restores the click-through styles.
- Returns to normal visibility rules.

`SetWindowPos` is called with `SWP_FRAMECHANGED` so Windows applies the style change immediately rather than waiting for the handle to be recreated.

### Placement and multiple monitors

[MapOverlayPlacement.cs](TarkovMonitor/MapOverlayPlacement.cs) contains the placement calculations:

- `Default` places the minimap near the top-right corner when no saved location exists.
- `CaptureOffset` converts an absolute screen location into a monitor-relative offset.
- `Restore` converts the saved offset back into a location on the selected monitor.
- `Clamp` ensures the entire minimap remains within the monitor's working area.

Saving monitor-relative offsets is what allows negative desktop coordinates and monitors positioned to the left or above the primary display. If the saved monitor is disconnected, the overlay falls back to the EFT monitor and then the primary monitor. A display-settings event triggers another placement check when monitor arrangements change.

The `savingPlacement` flag prevents property-change notifications raised during saving from recursively restoring the old position. This is the fix for the behavior where locking a moved minimap could snap it back to the top-right corner.

### Foreground visibility and WebView suspension

The overlay is visible when:

- It is enabled.
- A raid is active.
- EFT is the foreground application, or the overlay is currently unlocked for editing.

`MapOverlayForm` checks this every 500 milliseconds. The check reuses `GameWatcher.GameProcessId` and `GameWindowHandle`; it does not enumerate all processes each time. `GameWatcher.IsGameForeground` compares the known EFT process ID with the owner of Windows' foreground window.

When the form hides, `SuspendWebViewAsync` calls WebView2's `TrySuspendAsync`. When it becomes visible, `ResumeWebView` resumes it. Suspension lets the browser process reduce background CPU work while retaining enough state to return quickly. At raid end, `MapOverlayController` disposes the form entirely, releasing the WebView.

The main TarkovMonitor WebView uses the same suspend/resume idea when the main application window is hidden. This is implemented by `SuspendMainWebViewAsync` and `ResumeMainWebView` in [MainBlazorUI.cs](TarkovMonitor/MainBlazorUI.cs).

## Rendering maps, floors, and the player marker

### Map definitions and projection

[MapOverlayCatalog.cs](TarkovMonitor/MapOverlayCatalog.cs) describes supported maps. Each definition includes the map asset, coordinate bounds, map-specific rotation, calibration status, and optional floor layers.

[MapOverlayProjection.cs](TarkovMonitor/MapOverlayProjection.cs) converts EFT world coordinates into normalized horizontal and vertical positions. This is necessary because EFT coordinates are measured in the game world, while the HTML overlay positions elements as percentages within an image. The projection also applies each map's coordinate rotation and marker-rotation correction.

[map-overlay.js](TarkovMonitor/wwwroot/js/map-overlay.js) performs the browser-side updates:

- `setMap` loads the cached image or SVG.
- `setLayer` shows the correct SVG group or tiled layer.
- `updatePosition` moves and rotates the player arrow.
- `setMarkers` replaces the visible navigation markers.
- `clear` and `hideMarker` remove state that is no longer valid.

The browser updates existing DOM elements instead of rebuilding the entire Blazor component tree for every coordinate change.

### Map asset cache

[MapAssetCache.cs](TarkovMonitor/MapAssetCache.cs) downloads map assets from an allowlist of tarkov.dev hosts. It accepts only HTTPS URLs and known image extensions.

Assets are stored under:

`%LocalAppData%\TarkovMonitor\MapCache`

The URL is hashed with SHA-256 to create a safe local filename. Downloads use `ResponseHeadersRead` and stream directly to a temporary file before moving it into place. A per-asset `SemaphoreSlim` prevents duplicate simultaneous downloads. Cached files remain usable during a temporary network failure.

The cache has a 512 MB maximum. When it exceeds that size, the least recently accessed assets are removed first. WebView2 maps `https://map-cache.local/` to this local folder, allowing normal browser image loading without exposing arbitrary filesystem paths.

### Height-aware floor selection

[MapOverlayLayerSelector.cs](TarkovMonitor/MapOverlayLayerSelector.cs) compares the player's Y coordinate with configured half-open height ranges. Optional X/Z bounds restrict a floor to a building footprint, preventing a high outdoor position from incorrectly selecting an indoor second-floor image.

The raw Y value is still retained because it is required for floor selection. It is no longer displayed. The heading shows only:

`Map Name · Active Layer`

This preserves automatic floor changes while removing the unwanted height number.

### Extracts and other marker layers

[MapNavigationMarkers.cs](TarkovMonitor/MapNavigationMarkers.cs) turns the selected map's static data into overlay markers. Settings independently control:

- PMC extracts.
- Scav extracts.
- Shared extracts.
- Transits.
- Hazards.
- BTR stops.
- Extract and transit names.

`IsOnLayer` runs a marker's coordinates through the same `MapOverlayLayerSelector` used for the player. A second-floor extract therefore does not appear on the ground-floor view.

### Avoiding repeated rendering work

[MapOverlay.razor](TarkovMonitor/Blazor/MapOverlay.razor) tracks what has already been sent to JavaScript:

- `_loadedMapKey` prevents the map asset from being reloaded for every position.
- `_renderedLayer` prevents `setLayer` calls while the floor remains unchanged.
- `_markerRevision` changes only when map data, marker settings, or the active floor changes.
- `_renderedMarkerRevision` prevents the same marker collection from being rebuilt and sent repeatedly.

Map loads are cancellable. If the map changes while an asset is loading, the previous `CancellationTokenSource` is cancelled and disposed.

The earlier screenshot-age timer, `AgeText`, stale-position calculation, stale warning, initial screenshot prompt, and raw-height heading were removed. This eliminates a timer and UI redraws that did not change the actual position.

## Automatic screenshots and post-raid cleanup

### Automatic screenshot service

[AutomaticScreenshotService.cs](TarkovMonitor/AutomaticScreenshotService.cs) implements optional automatic screenshots. It listens to control settings, raid start/end events, and application setting changes.

`ScreenshotKeyBinding.TryParse` finds EFT's `MakeScreenshot` binding and converts supported key names into Windows virtual keys. It accepts one ordinary key plus optional Control, Shift, or Alt modifiers. Mouse bindings, Print Screen variants, axis inputs, unknown keys, or ambiguous multi-key bindings are rejected.

`ScreenshotKeyBinding.Send` uses the Windows `SendInput` function to press the configured keys and release them in reverse order. TarkovMonitor does not call a hidden EFT screenshot API; it simulates the same configured key combination the user would press.

The service uses:

- One one-shot `System.Threading.Timer`, not a continuously firing periodic timer.
- A monotonic `Stopwatch`, which is unaffected by system clock changes.
- A user interval clamped to 5–300 seconds.
- A foreground check so input is sent only while EFT is active.

If EFT is not foreground, the service checks again after 500 milliseconds. If the binding or setting is unavailable, it sleeps for one second. After a successful input, it schedules exactly one callback for the next interval. Raid end stops the timer.

### Delete screenshots after raid

The optional delete setting calls `Delete_Screenshots` in [MainBlazorUI.cs](TarkovMonitor/MainBlazorUI.cs). It iterates only the filenames recorded in the completed raid's `RaidInfo.Screenshots` collection.

This means the cleanup does not scan the screenshot folder and does not delete unrelated historical screenshots. After successful deletion, the raid's collection is cleared and TarkovMonitor reports how many files were removed. Failures are caught and reported without crashing the application.

## RAM and CPU improvements

The resource work focuses on preventing unnecessary work and releasing references. It does not use forced garbage collection or working-set tricks.

| Area | Previous cost | Implementation change | Practical result |
| --- | --- | --- | --- |
| Log monitoring | Repeated polling and larger temporary strings | Event-assisted streaming with reusable buffers | Less idle CPU and lower allocation pressure |
| Message/history storage | Collections could retain session data indefinitely | Fixed count and character budgets | Predictable long-session memory use |
| Position updates | Every update could create messages and socket work | In-place message update and latest-position queue | No growing position backlog |
| Timers | Several independent repeating timers | One one-shot timer using absolute deadlines | Fewer callbacks and less drift |
| Overlay rendering | Layers and markers resent on each position | Map/layer/revision caches | Less JavaScript and Blazor work |
| WebViews | Browser processes remained active while hidden | Suspend while hidden and dispose after use | Lower background CPU and RAM |
| Static API data | Large GraphQL response and periodic refresh | Streamed static JSON with disk/ETag cache | Lower network, parsing, and retained-data cost |

### Incremental, event-assisted log reading

[LogMonitor.cs](TarkovMonitor/LogMonitor.cs) reads only bytes added since the last position. It uses:

- A reusable 16 KB byte buffer.
- A reusable character buffer sized for worst-case UTF-8 decoding.
- An incremental UTF-8 `Decoder` so a multi-byte character split between reads is handled correctly.
- `EmitCompleteRecords` to emit complete log records instead of holding an entire growing read in one string.
- `FindRecordStart` to find timestamps without another regular expression.

`GameWatcher` subscribes to the log `FileSystemWatcher.Changed` event and calls `LogMonitor.SignalChanged`. A `SemaphoreSlim` wakes the reader immediately. A five-second timeout remains as a safety fallback for filesystems that fail to deliver a notification. This keeps responsiveness while reducing needless wakeups.

Historical log processing streams records rather than loading every full file into RAM. Startup handlers are attached before monitors start because an asynchronous method can execute synchronously until its first incomplete `await`; this prevents a fast monitor from raising its completion event before the application is listening.

### Cheaper parsing and process tracking

[GameWatcher.cs](TarkovMonitor/GameWatcher.cs) stores commonly used regular expressions as compiled static instances with timeouts. JSON is parsed lazily only for event types that need it rather than for every log line.

Exception context is limited to the newest 4,096 characters so one malformed oversized record does not become a permanently retained error message.

The EFT `Process` object is reused for foreground and window-handle checks. When a process exits or duplicate process objects are returned, those objects are disposed. This avoids repeated process enumeration in the overlay and prevents native process handles from accumulating.

### Bounded in-memory history

[BoundedHistory.cs](TarkovMonitor/BoundedHistory.cs) is a lock-protected circular buffer. Adding a new entry overwrites or evicts the oldest entry when the count or weight budget is reached. Its read-only snapshot is cached until the collection changes, avoiding a new list allocation each time Blazor reads it.

`ItemChanged` recalculates weight after an existing message is updated. Oversized individual entries are capped to the full budget so weight accounting remains valid.

Current limits are:

- [LogRepository.cs](TarkovMonitor/LogRepository.cs): 500 raw-log chunks and 2,097,152 retained characters, about 4 MB for .NET UTF-16 characters.
- [MessageLog.cs](TarkovMonitor/MessageLog.cs): 250 user-visible messages and 250,000 characters.
- `GameWatcher`: 25 completed raids. Active raids are not evicted.

These limits affect only TarkovMonitor's in-memory UI history. They do not delete EFT logs or SQLite statistics.

When a message is evicted, it is disposed so its buttons and expiration timers are also released. Very large messages keep their newest portion with an explicit truncation prefix.

### Updating position messages in place

`MessageLog.UpsertMessage` stores keyed messages in a dictionary. The player's position uses a key containing `RaidSessionId`. The first screenshot creates the message; later screenshots update its text and timestamp and call `BoundedHistory.ItemChanged`.

This prevents automatic screenshots from producing hundreds of retained messages and UI notifications during a long raid.

### Latest-position-wins WebSocket queue

[SocketClient.cs](TarkovMonitor/SocketClient.cs) continues to support the tarkov.dev website remote, but position updates use `QueuePlayerPosition`.

There is only one `pendingPosition` slot. If screenshots arrive while a send is active, the newest position replaces the unsent older one. `DrainPositionQueue` sends until no pending value remains. This is appropriate for location data because the newest coordinate is useful and an old backlog is not.

Socket lifecycle and sends are protected by semaphores. Fragmented WebSocket messages are assembled before parsing. If the receive `MemoryStream` grows beyond 64 KB, it is disposed and replaced after the message instead of retaining the large backing array forever.

Map navigation is sent only when the selected map changes, using `lastNavigatedMap`. Shutdown clears the pending position, navigation state, socket, cancellation token, and receive task.

### Consolidated timers

[TimersManager.cs](TarkovMonitor/TimersManager.cs) previously used separate repeating timers for raid time, run-through time, and scav cooldown. It now uses one one-shot timer.

The manager stores absolute timestamps:

- `raidStartedAt`.
- `runThroughEndsAt`.
- `scavCooldownEndsAt`.

Each callback calculates the displayed values from the current UTC time, raises only the relevant events, and schedules the next callback if at least one timer remains active. Absolute deadlines avoid accumulated drift when the computer is busy.

The automatic screenshot service also uses a one-shot timer. Neither implementation adds a periodic cleanup timer.

### WebView and Blazor rendering reductions

Both the main UI and minimap suspend their WebViews while hidden. The minimap WebView is disposed after the raid rather than kept for the entire TarkovMonitor process lifetime.

Blazor lists in [MessageBoard.razor](TarkovMonitor/Blazor/Components/MessageBoard.razor), [LogBoard.razor](TarkovMonitor/Blazor/Components/LogBoard.razor), and [LoadoutRecursor.razor](TarkovMonitor/Blazor/Components/LoadoutRecursor.razor) use stable `@key` values. This helps Blazor reuse existing elements.

Loadout rendering uses:

- `TarkovDev.ItemsById` and `FindItem` for constant-time item lookup instead of scanning the full item list.
- A `ConditionalWeakTable` child index keyed by the source loadout array.

The weak-table index is released automatically when the source loadout is no longer referenced, so the speed improvement does not create a permanent cache.

Message timestamps refresh once per minute because the UI displays minute-level age. Refreshing every second performed 60 times as many renders without showing more useful information.

### Sound and statistics

[Sound.cs](TarkovMonitor/Sound.cs) streams custom MP3 files with sequential file access instead of keeping every custom sound as a byte array in a static cache. Embedded resources continue to use their resource bytes. Playback completion is event-driven rather than checked every 100 milliseconds.

[Stats.cs](TarkovMonitor/Stats.cs) adds `GetSnapshot`, which performs grouped SQL queries for sales and raid totals. The Stats page reads one snapshot per refresh instead of making repeated database calls while rendering individual values.

SQLite commands and readers are disposed promptly. Table clearing uses one transaction and `ExecuteNonQuery`, improving both cleanup and consistency.

### Deterministic cleanup

Long-lived objects now have explicit shutdown paths. Disposal covers:

- Log and screenshot file watchers.
- Timers and timer event handlers.
- WebSockets, receive buffers, and cancellation sources.
- `Process` wrappers and native handles.
- WebViews and dependency-injection services.
- Blazor event subscriptions.
- Message buttons and their expiration timers.
- Streams, database commands, and readers.

Removing references is what allows .NET's garbage collector to reclaim memory.

### Why forced garbage collection was rejected

Calling `GC.Collect()` periodically would pause the application and use CPU. It also cannot reclaim an object still referenced by an unbounded list, event subscription, timer, or static cache.

Forcing Windows to trim the process working set would mainly make Task Manager show a temporarily smaller number. Pages still needed by the app would be read back into memory later, causing additional work.

Bounded histories, streaming, suspension, latest-value queues, and deterministic disposal address the underlying causes instead.

## Tarkov.dev static JSON migration

### Replacing GraphQL

[TarkovDev.cs](TarkovMonitor/TarkovDev.cs) now loads game reference data from `https://json.tarkov.dev/` through [TarkovJsonDataLoader.cs](TarkovMonitor/TarkovJsonDataLoader.cs).

The loader requests the static:

- `items`
- `maps`
- `tasks`
- `traders`
- `hideout`

datasets for either `regular` PvP or `pve`. Items, maps, and tasks also load translation dictionaries. The old GraphQL query and periodic GraphQL refresh timer were removed.

`TarkovDev.UpdateApiData` waits on `updateLock`, loads one complete snapshot, builds item and map indexes, and then publishes all new lists. Consumers therefore do not see a half-updated mixture of old maps and new tasks.

### Tarkov.dev request identification

All application-owned Tarkov.dev connections now use the same descriptive User-Agent:

`TarkovMonitor/<version> (+https://github.com/the-hideout/TarkovMonitor)`

[TarkovMonitorClientIdentity.cs](TarkovMonitor/TarkovMonitorClientIdentity.cs) builds this value from the running assembly version and applies it consistently. Static JSON downloads, manager submissions, player-profile requests, map asset downloads, and the Tarkov.dev WebSocket connection all identify the project. The static JSON loader also applies the header to injected clients, so future callers and tests cannot accidentally omit it.

This changes only request identification. It does not add requests, change refresh timing, bypass the existing ETag cache, or restore the removed GraphQL data path. Browser-originated map tile requests retain the WebView's browser User-Agent, and TarkovTracker continues to use its independent API identity.

### Streaming and narrow models

HTTP requests use automatic gzip, deflate, or Brotli decompression and `HttpCompletionOption.ResponseHeadersRead`. Processing can begin from the response stream without first copying the entire response body into another large byte array.

The loader's wire models contain only fields TarkovMonitor uses. Large unknown properties are skipped by `System.Text.Json`.

The static JSON represents collections as objects keyed by ID. `ObjectValuesListConverter<T>` reads each property value directly into a list instead of retaining both a large dictionary of keys and a second normalized list.

After parsing, the loader normalizes API-specific shapes into the existing `TarkovDev` models. This preserves the rest of the application's interfaces while discarding transport-only data.

### ETags and once-per-launch validation

The server's ETag is stored for each base and translation endpoint. On a later launch, `SendAsync` places it in `If-None-Match`. An HTTP 304 response means the data is unchanged, so the cached normalized segment is reused without downloading and parsing it again.

`validatedKeys` tracks each mode/language combination checked during the current process. A combination is validated at most once per launch. Switching between PvP and PvE loads the correct separate snapshot.

Transient network, timeout, rate-limit, and server failures receive one delayed retry. If validation still fails and a complete cache exists, TarkovMonitor continues with the cached snapshot and logs a warning.

### Language fallback

Language codes are normalized before use. English is always the fallback translation. If a selected translation is missing or invalid, the base data is rebuilt with English names and the selected-language validator is cleared so it can be retried on a future launch.

### Normalized disk cache

Data snapshots are stored under:

`%LocalAppData%\TarkovMonitor\DataCache\v1`

PvP/PvE and language combinations have separate files, such as `regular_en.json` and `pve_en.json`.

`ValidateSnapshot` rejects the wrong schema version, mode, language, or an incomplete cache. `WriteCacheAsync` serializes to a uniquely named temporary file and then atomically replaces the final file with `File.Move`. A crash during writing therefore does not normally destroy the last valid snapshot.

The data cache is different from `MapCache`: `DataCache` holds normalized items, maps, tasks, traders, hideout data, and validators; `MapCache` holds image/SVG assets used by the minimap.

## TarkovTracker and startup reliability

### TarkovTracker authentication

[TarkovTracker.cs](TarkovMonitor/TarkovTracker.cs) passes the Bearer token explicitly to token inspection, progress retrieval, and task updates. Validation state is tied to the selected profile, token, API domain, and client generation.

Tokens are trimmed and validated in one place. Redirects are disabled because an authenticated redirect can lose its `Authorization` header. A token is accepted only after both token inspection and progress retrieval succeed.

The preferred `api.tarkovtracker.org` endpoint can fall back to the legacy site endpoint for TLS negotiation failures. Authorization, permission, rate-limit, redirect, and general HTTP errors remain distinct so a real authentication failure is not hidden by an unrelated fallback.

### Startup monitor ordering

Startup log monitors are created and subscribed before any are started. TarkovMonitor waits for all initial reads and raises the aggregate initialization event once.

This ordering fixes a race caused by `LogMonitor.Start` sometimes progressing synchronously far enough to finish before its completion handler had been attached. Missing that event prevented profile-dependent API data from loading.

### Configuration structure

User settings, including `skipSplash`, minimap options, screenshot settings, and marker switches, remain inside the generated `<userSettings><TarkovMonitor.Properties.Settings>` section of [App.config](TarkovMonitor/App.config).

Keeping each `<setting>` inside the named settings section prevents .NET from interpreting it as an unknown top-level configuration element. This addresses the startup error:

`Unrecognized element 'setting'`

Settings are defined consistently in `App.config`, `Properties/Settings.settings`, and the generated `Properties/Settings.Designer.cs`.

## Tests and validation

The solution now includes focused tests for the new behavior:

- [MapOverlayCatalogTests.cs](TarkovMonitor.Tests/MapOverlayCatalogTests.cs): supported map definitions, calibrated bounds, and marker rotation.
- [MapOverlayLayerSelectorTests.cs](TarkovMonitor.Tests/MapOverlayLayerSelectorTests.cs): height ranges and building-bound floor selection.
- [MapOverlayPlacementTests.cs](TarkovMonitor.Tests/MapOverlayPlacementTests.cs): default placement, monitor-relative restoration, clamping, and captured offsets.
- [PlayerPositionStoreTests.cs](TarkovMonitor.Tests/PlayerPositionStoreTests.cs): raid lifecycle, position publication, clearing, and session identifiers.
- [ScreenshotKeyBindingTests.cs](TarkovMonitor.Tests/ScreenshotKeyBindingTests.cs): valid and invalid automatic screenshot bindings.
- [ApplicationConfigurationTests.cs](TarkovMonitor.Tests/ApplicationConfigurationTests.cs): application configuration structure and generated settings.
- [LogMonitorTests.cs](TarkovMonitor.Tests/LogMonitorTests.cs): log record-boundary detection.
- [MessageLogTests.cs](TarkovMonitor.Tests/MessageLogTests.cs): keyed message replacement and bounded behavior.
- [TarkovJsonDataLoaderTests.cs](TarkovMonitor.Tests/TarkovJsonDataLoaderTests.cs): static JSON normalization, ETag reuse, cached outage fallback, English fallback, and separate PvP/PvE caches.
- [TarkovMonitorClientIdentityTests.cs](TarkovMonitor.Tests/TarkovMonitorClientIdentityTests.cs): exact project identification and replacement of incomplete legacy User-Agent values.
- [MapOverlayHotkeyTests.cs](TarkovMonitor.Tests/MapOverlayHotkeyTests.cs): shortcut parsing, normalization, validation, duplicate rejection, and defaults.
- [MapOverlayViewportTests.cs](TarkovMonitor.Tests/MapOverlayViewportTests.cs): zoom centering, edge clamping, full-map mode, and no-position fallback.
- [QuestWaypointIndexTests.cs](TarkovMonitor.Tests/QuestWaypointIndexTests.cs): map indexing, active-task filtering, and duplicate-zone removal.
- [SocketClientTests.cs](TarkovMonitor.Tests/SocketClientTests.cs): allocation-light ping recognition and rejection of unrelated messages.

Current validation:

- .NET 10 Debug and Release solution builds succeed.
- Framework-dependent and self-contained single-file publish layouts are checked.
- NuGet vulnerability, deprecation, and outdated-package audits are checked.
- The automated test suite was deliberately not rerun during the framework upgrade.
- `git diff --check` reports no whitespace errors in the implementation.

Existing compiler warnings primarily concern nullable annotations and older asynchronous call patterns. The .NET 6 lifecycle warning, legacy Windows API Code Pack warnings, and MudBlazor migration errors were removed by the framework upgrade.

## User-visible result

The final implementation provides:

- A separate click-through minimap that follows the current raid and latest screenshot position.
- Automatic floor selection without displaying raw height.
- Optional extracts, transits, hazards, BTR stops, and labels.
- Saved size, opacity, and multi-monitor placement that can be changed mid-raid.
- Optional automatic screenshots and optional cleanup of screenshots recorded for that raid.
- No screenshot-age timer, stale warning, initial screenshot prompt, or raw-height display.
- Lower retained memory during long sessions.
- Less idle polling, repeated parsing, WebView activity, rendering, and socket backlog.
- Static, cached tarkov.dev data with PvP/PvE separation and offline fallback.
- More deterministic startup, authentication, and shutdown behavior.

### Configurable map views and quest waypoints

The overlay now has three configurable global shortcuts:

- Move or resize the minimap, defaulting to `Ctrl+Shift+M`.
- Cycle the minimap through 1x, 1.5x, 2x, and 3x zoom, defaulting to `Ctrl+Shift+Z`.
- Hold a temporary large map, defaulting to `Ctrl+Shift+Alt+L`.

The shortcut parser normalizes combinations and rejects modifier-only, malformed, or duplicate shortcuts. TarkovMonitor asks Windows to register all requested shortcuts before saving them. If another program owns one of the requested combinations, the prior working shortcut set remains active and Settings explains which registration failed.

The large map reuses the existing overlay form and Blazor WebView. Holding its shortcut saves the minimap's exact bounds in memory, centers a 2.5-times-larger view on the game monitor, and shows the whole map. Releasing any part of the shortcut restores the exact minimap bounds and remembered zoom. Release polling runs every 33 milliseconds only while the large map is held; there is no new idle polling loop or low-level keyboard hook.

Zooming groups the map image, navigation markers, quest pins, and player arrow into one transformed map-world element. [MapOverlayViewState.cs](TarkovMonitor/MapOverlayViewState.cs) calculates the scale and offset needed to center the latest player position while clamping the map at its edges. JavaScript applies that transform without downloading the map again. Marker icons are inversely scaled so they remain readable instead of growing with the map.

The minimap and large map can optionally display active quest waypoints. The static task loader retains objective descriptions and coordinate zones, and the normalized cache schema is now version 2 so older task caches without coordinates are refreshed. [QuestWaypointIndex.cs](TarkovMonitor/QuestWaypointIndex.cs) builds a map-ID index once when Tarkov.dev data is published rather than scanning every task after each screenshot.

Quest pins are shown only when the setting is enabled, TarkovTracker has valid data for the current profile, the task has a stored progress entry, and that task is not complete, failed, or invalid. Pins use the same map projection and height-aware floor selector as existing navigation markers. Objectives without coordinates cannot be displayed. TarkovMonitor's current TarkovTracker model exposes task-level status, so all coordinate-bearing objectives for an active task are displayed.

Marker refreshes remain event-driven. TarkovTracker progress retrieval, local task-state changes, static-data refreshes, marker setting changes, and floor changes can rebuild the marker list. Ordinary player-position updates only move the player and viewport unless the selected floor changes.

The guiding principle was to remove redundant work and unnecessary retention rather than slowing the application down or taking features away.

### Second-stage in-raid resource pass

The active raid log path now watches only the current log folder and the application and notification files TarkovMonitor actually consumes. A separate, non-recursive watcher notices new `log_*` session folders. This prevents unrelated EFT output logs and old session folders from creating filesystem notifications. Log records are framed by advancing through the buffer and compacting it once per read instead of shifting the remaining text after every record. Timestamp parsing is deferred until an event needs its timestamp, and lines that cannot contain a supported application or notification event leave the parser early.

Manual historical scans stream folder enumeration, support cancellation through folder and file parsing, and use a hash set to remove duplicate breakpoints. Closing the force-read dialog therefore stops expensive history work promptly instead of continuing in the background.

Automatic screenshots no longer wake once per second when the feature is disabled or EFT has no usable screenshot binding. Settings and control-binding events restart the one-shot timer immediately when all prerequisites become valid. The screenshot key alias table is shared rather than allocated for every control-settings update.

The main WebView is suspended whenever the window is minimized, including ordinary taskbar minimization. Restoring the window resumes it. Raid and scav timers now schedule only their next real deadline; the Timers page owns its one-second display refresh while that page exists. This preserves live timer text and alerts without keeping the application-wide timer and every subscriber active once per second.

For normal minimap position updates, [MapOverlay.razor](TarkovMonitor/Blazor/MapOverlay.razor) directly updates the existing browser elements when the map and selected floor have not changed. It avoids a full Blazor component render, combines player and viewport updates into one JavaScript call, and caches rotation trigonometry and projected map bounds until the map changes. Layer and marker refreshes remain event-driven.

WebSocket payloads are serialized directly to UTF-8. Incoming ping messages are recognized with a forward-only UTF-8 reader instead of constructing a JSON object tree. Static tarkov.dev data publishes lookup dictionaries for items, tasks, map IDs, and normalized map names, and an already-published snapshot no longer rebuilds indexes or raises another map refresh event. Keyed status messages also avoid rescanning their bounded-history weight when only content of the same length changes.

These changes keep the same event recognition, screenshot cadence, alert deadlines, minimap information, position responsiveness, and bounded history limits. They reduce work performed per log record, screenshot, position update, socket ping, minimized second, and repeated cached-data load.
