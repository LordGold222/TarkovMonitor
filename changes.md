# TarkovMonitor Changes

## Goals and constraints

These changes improve TarkovMonitor's reliability, CPU efficiency, memory usage, and resource cleanup while preserving its existing monitoring behavior. The main constraints were:

- Profile, task, map, trader, hideout, player-name, and TarkovTracker data must still load during initialization.
- Log monitoring after initialization must remain incremental and responsive.
- Memory reductions must come from eliminating unnecessary retention and allocations, not from repeatedly forcing garbage collection.
- TarkovTracker must work with the current `tarkovtracker.org` API behavior and with supported Windows versions.

## TarkovTracker API reliability

### What changed

- Refit API methods now receive the Bearer token explicitly for token inspection, progress retrieval, and individual or batch task updates.
- The selected profile, validated token, and API client generation are tracked together. A cached validation is reused only when all three still match.
- Tokens are trimmed before storage and use one shared format validator. Legacy 22-character tokens and the current `PVP_`, `PVE_`, and `tt_` formats are accepted.
- `tarkovtracker.org` uses `https://api.tarkovtracker.org` as its preferred API base. A TLS-negotiation failure can switch to the legacy `https://tarkovtracker.org/api/v2` endpoint.
- Automatic redirects are disabled. Redirecting an authenticated request can remove its `Authorization` header and turn a valid token into an apparent `401 Unauthorized` response.
- A token is considered valid only after both `/token` and `/progress` succeed with the same token. Progress is loaded before validation events are raised.
- Validation and progress state are cleared when the token, profile, domain, or API client changes.
- API errors now distinguish unauthorized tokens, insufficient permissions, rate limits, redirects, TLS failures, and other HTTP responses. Server-provided error details are included when available.

### Why this approach

The earlier authorization-header getter depended on mutable global profile state. That allowed token inspection to succeed while a later progress request used a different or empty token. Passing the token explicitly makes every request deterministic.

Testing also showed that the preferred `.org` API host and the website's legacy endpoint have different TLS behavior on Windows 10. A fallback is therefore attempted only for TLS negotiation failures, rather than treating every network or authorization failure as a reason to change hosts. This prevents valid authentication errors from being hidden by unrelated fallback behavior.

## Initialization and log monitoring

### What changed

- Startup log monitors are now created and subscribed to before any monitor starts.
- TarkovMonitor waits for all startup monitors and raises the aggregate initialization event exactly once.
- The initial application log is still read so the active profile and session mode are discovered before application data is initialized.
- After initialization, log files continue to be read incrementally from the last byte offset.
- `LogMonitor` now uses cancellable asynchronous file reads, a reusable byte buffer, an incremental UTF-8 decoder, and cancellable polling delays.
- Historical log processing streams records instead of loading each complete file into memory.
- Repeated regular expressions are compiled once, use match timeouts, and are reused.
- JSON is parsed only for event types that actually consume JSON content.
- Log monitors, timers, and file-system watchers now implement deterministic disposal.

### Why this approach

The optimized `LogMonitor.Start()` can execute synchronously until its first incomplete `await`. The notifications monitor could therefore report its initial-read completion before `GameWatcher` attached the handler. The missed event prevented the application-wide initialization event, which in turn prevented profile-dependent API data from loading.

Attaching every handler before starting any monitor removes that race while retaining the asynchronous incremental reader. Streaming historical files and reusing parsing objects reduce peak memory and repeated CPU work without changing which events are recognized.

## CPU and allocation improvements

- Tarkov.dev items are indexed by ID, replacing repeated linear searches in recursive loadout rendering.
- Loadout child relationships are indexed once per loadout and held through a `ConditionalWeakTable`, so the index is released with its source loadout.
- Blazor lists use stable render keys and avoid unnecessary `ToList()`/`ToArray()` copies.
- The message timestamp refresh interval changed from one second to one minute, matching the displayed timestamp granularity.
- Sound bytes are cached, custom-sound changes invalidate the affected cache entry, file reads are asynchronous, and playback completion is event-driven instead of polling every 100 ms.
- WebSocket connection lifecycle and sends are serialized to prevent concurrent reconnect/send races. Fragmented messages are assembled before JSON parsing, and shutdown cancels and disposes connection state.
- SQLite commands and readers are disposed promptly. Writes use `ExecuteNonQuery`, and clearing tables uses one transaction rather than issuing unmanaged reader-based deletes.
- Auto-update handlers are de-duplicated, and update, socket, and timer services have explicit shutdown paths.
- Raid/run-through/scav countdown ownership was consolidated in `TimersManager`, avoiding duplicate timers in the main form.

These changes target work that was repeated per render, log event, sound, database operation, or network message. Indexes, cached immutable data, and event-driven completion were selected where they reduce both CPU time and temporary allocations.

## Memory retention and cleanup

### Bounded histories

An internal circular history buffer now provides fixed-capacity storage with cached read-only snapshots:

- Raw logs retain at most 500 chunks and approximately 4 MB of UTF-16 text. If one chunk exceeds the budget, its newest portion is retained.
- User-visible messages retain the newest 250 entries.
- `GameWatcher` retains at most 25 completed raids. Active raids are never removed.

Only the in-memory UI history is rotated. Original Escape from Tarkov log files and statistics stored in SQLite are unaffected.

### Resource lifetime

- Evicted messages dispose their buttons and timers.
- Button-expiration timers are one-shot and are stopped and disposed when expired, removed, or shut down.
- Blazor components unsubscribe from repositories, localization, settings, and group events when disposed.
- Background breakpoint scans are cancellable, and obsolete scans cannot update a disposed dialog.
- The main form stops update checks and auto-updates, shuts down the WebSocket, disposes retained messages and dependency-injection services, and detaches its timer handlers.

### Why forced garbage collection was rejected

A periodic `GC.Collect()` would consume CPU, introduce application pauses, and could not reclaim objects still referenced by unbounded collections or timers. Trimming the Windows working set would mainly change the number shown in Task Manager and could cause the same pages to be faulted back into memory later.

The implemented approach removes references when data is no longer needed and performs bounded cleanup only when new data arrives. It adds no periodic cleanup wakeup and should also reduce UI rendering work as sessions become longer.

## Validation

- The bounded-history retention and weighted-eviction behavior passed a reflection smoke test.
- `dotnet build TarkovMonitor.sln --no-restore` completes with zero errors.
- The build still reports 213 existing warnings, primarily nullable-reference, unawaited-call, target-framework support, and legacy-package compatibility warnings.

