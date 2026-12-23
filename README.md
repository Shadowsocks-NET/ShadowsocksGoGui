# shadowsocks-go GUI

**English** | [简体中文](README.zh-CN.md)

A cross-platform desktop GUI for [shadowsocks-go](https://github.com/database64128/shadowsocks-go), built with **.NET 11 + Avalonia**.

The GUI targets shadowsocks-go v1.15.x. It is a GUI-first project: it does not build the core, and it does not read ss-go source code at runtime. Every ss-go configuration field, drop-down option, and bilingual help text is embedded at development time. Each profile is still a native ss-go JSON file, and unknown fields are preserved.

## What's new in v1.7.0-rc.6 (Pre-release)

- **Festive window, taskbar & tray icons**: extracted shared `SeasonalPixelArt` grids/colors and added a pure-managed 64×64 RGBA PNG encoder (`SeasonalIconFactory`) so active seasonal themes and the 5-click diamond Easter egg also update the window/taskbar icon, system tray icon, and tray tooltip — reverting cleanly to `Assets/app.png` when off.

## What's new in v1.7.0-rc.5 (Pre-release)

- **Native AOT across all 6 release platforms**: switched `release.yml` to native OS runners (`windows-latest`, `windows-11-arm`, `ubuntu-latest`, `ubuntu-24.04-arm`, `macos-15-intel` for both `osx-x64` and `osx-arm64`) so all 6 platforms ship as `.NET 11` Native AOT self-contained portable builds, and clean up macOS `.dSYM` bundles during packaging.

## What's new in v1.7.0-rc.4 (Pre-release)

- **Stable & Beta/Pre-release update channels**: added an **Update channel** selector (`Stable` / `Beta / Pre-release (incl. RC)`) in Settings → GUI update. Stable continues to query `/releases/latest`; Beta queries `/releases?per_page=20` (skipping drafts, picking the highest SemVer release including pre-releases) with a `releases.atom` fallback when `api.github.com` is unreachable.
- **SemVer 2.0 pre-release comparison & full version display**: upgraded `AppUpdateService.IsNewer` to compare pre-release identifiers properly (e.g., `1.7.0 > 1.7.0-rc.10 > 1.7.0-rc.2 > 1.6.7`, ignoring `+commit` build metadata) and added `CurrentVersionFull` so pre-release versions display accurately in Settings.

## What's new in v1.7.0-rc.3 (Pre-release)

- **Minecraft-style seasonal Easter eggs**: added date-based pixel-art header themes (`Christmas` Dec 24–26, `Halloween` Oct 31, `Spring Festival` Lunar New Year's Eve through Lantern Festival, `Mid-Autumn`, `Dragon Boat`, `April Fools`, and `New Year's Day`) with `ChineseLunisolarCalendar` support, aliased 12×12 vector pixel icons, lightweight ambient particles, clickable tilted splash badges, and a 5-click-on-title secret diamond Easter egg.
- **Settings preview & toggle**: added **Seasonal Easter eggs (MC style)** under Settings → Appearance (`auto` / `off` / force preview any festival) with instant header updates and source-generated JSON persistence.

## What's new in v1.7.0-rc.2 (Pre-release)

- **Native AOT for `win-x64` & `linux-x64`**: switched `win-x64` and `linux-x64` CI/release builds to `.NET 11` Native AOT (`PublishAot=true`, `OptimizationPreference=Speed`, `IlcFoldIdenticalMethodBodies=true`, `StripSymbols=true`). Other platforms (`win-arm64`, `linux-arm64`, `osx-x64`, `osx-arm64`) stay on full-trimmed single-file builds (`ReadyToRun` enabled except cross-built `osx-x64`).
- **Zero-reflection architecture & trimming**: disabled reflection-based JSON serialization (`JsonSerializerIsReflectionEnabledByDefault=false`), enabled `IsTrimmable=true`, `TrimMode=full`, compiled bindings, and trim/runtime feature switches, and removed `CommunityToolkit.Mvvm`.
- **Source-generated JSON, typed metadata & span helpers**: added `CfgMetadata`, `AppJsonContext`, and `HostPort` to eliminate runtime reflection across config serialization, validation, and `FormBuilder` binding, and adopted `GeneratedRegex` and `SearchValues` across log filtering and update parsing.
- **Performance, security & UI improvements**: single-pass SHA-256 copy hashing in `AtomicFile`, immediate startup crash detection in `CoreService`, HTTPS-to-HTTP redirect downgrade abort and bounded route pool in `SafeHttp`, ECH key redaction and O(1) ancestor lookup in `ConfigDiff`, bounded burst handling in `HomePage` logs, and shared list-item styles.
- **Dependency upgrades**: updated Avalonia to `12.2.2`, `System.Security.Cryptography.ProtectedData` to `11.0.1`, `Microsoft.NET.Test.Sdk` to `18.13.0`, and `xunit.runner.visualstudio` to `4.0.2`.

## What's new in v1.6.7

- **Single-pass streaming `.tar.zst` extraction & zero-copy in-place self-update**: kept `*-portable.tar.zst` uniformly across all platforms (compatible with v1.6.6 self-updates and directly extractable in one step on Windows 11 File Explorer), while upgrading both `AppUpdateService` and `CoreService` to stream `DecompressionStream` directly into `TarReader` via `BoundedReadStream` with zero intermediate `.tar` file written to disk. GUI self-updates also extract directly into `ShadowsocksGoGui.new` next to the app so the updater performs an in-place same-volume rename without copying extracted files a second time.

## What's new in v1.6.6

- **Faster startup, lower memory usage, and zero `%TEMP%\.net` extraction**: disabled `EnableCompressionInSingleFile` and `IncludeNativeLibrariesForSelfExtract` in release/CI builds. Managed assemblies stay in an uncompressed single-file host and are memory-mapped directly from disk (no runtime decompression into private memory), while Avalonia/SkiaSharp native libraries (`av_libglesv2.dll`, `libHarfBuzzSharp.dll`, `libSkiaSharp.dll` on Windows; `.so`/`.dylib` on Linux/macOS) sit side-by-side next to the executable instead of extracting to `%TEMP%\.net`.
- **Multi-file portable self-updater & safe transition from v1.6.5**: renamed release archives to `*-portable.tar.zst` so existing <=v1.6.5 self-updaters do not overwrite only `ShadowsocksGoGui.exe` without its companion DLLs (users upgrading from <=v1.6.5 should download and extract the new portable package once). Upgraded `AppUpdateService` to extract, validate, atomically swap, back up (`ShadowsocksGoGui.old`), roll back, and clean up all files in the portable archive.

## What's new in v1.6.5

- **Proxy route fallback & retry for all GUI downloads**: updated `SafeHttp` (used by rule sets, GeoIP `Country.mmdb`, subscriptions, and core downloads) to retry transient proxy tunnel/transport failures and automatically fall back across `core` → `system` → `direct` via `CoreWebProxy.GetRoutes`, fixing downloads aborting immediately when a local proxy returns HTTP 500 on `CONNECT`.
- **Automatic mirror fallback for GitHub rule & GeoIP downloads**: `raw.githubusercontent.com` rule sets and `Country.mmdb` now fall back to GitHub Releases and `cdn.jsdelivr.net` mirrors when the primary host fails, while preserving strict `gob`/MMDB/non-HTML validation.

## What's new in v1.6.4

- **Native `gob` binary domain sets (`database64128/shadowsocks-go-domain-sets`)**:
  - Full support for downloading, batch-importing, validating (`BuilderGob` header), storing, and previewing official `shadowsocks-go` `gob` binary domain sets alongside text lists (preserving `# shadowsocks-go domain set capacity hint` headers).
  - Multi-file import automatically detects `gob` vs text and strips `ss-go-gob-` / `ss-go-` filename prefixes; declaring or syncing a domain set in Profiles automatically sets `type: "gob"` or `"text"`.
  - Grouped online catalog featuring all 13 official `ss-go-gob-*` sets, IP prefix sets (`private`, `cn-ip`, etc.), live **Added**/**Recommended** badges, and a collapsible classic v2ray text section.
- **GeoIP database (`Country.mmdb`) management**:
  - Added a dedicated GeoIP card on the Rule sets page storing `rules/geoip/Country.mmdb`, with online downloads (`Country.mmdb`, compact `Country-only-cn-private.mmdb`, or `GeoLite2-Country.mmdb`), local `.mmdb` import with MaxMind marker validation, and one-click apply to the active profile.
- **One-click recommended routing framework & update all**:
  - Added **Download recommended pack** (`category-ads-all`, `private`, `cn`, `geolocation-!cn@cn`, `private` IP CIDR, and `Country.mmdb`), **Apply framework to active profile** (`ads` → `reject`, `direct` → `private`/`cn`/`CN` GeoIP, `cn-verify-ip` → `geolocation-!cn@cn` verified against `CN` GeoIP via `system` DNS without touching existing servers, clients, secrets, or custom routes), and **Update all rules**.

## What's new in v1.6.3

- **Fixed New Profile & modal dialog UX**:
  - Pre-filled the New Profile name field with a unique default (`my-profile`) and auto-focused/selected input fields across dialogs, with inline red error feedback when required fields are empty so clicking **Create** never silently fails.
  - Centered button labels across the app, aligned dialog action button heights, auto-sized non-resizable modal dialogs to fit content without dead bottom space, and hid unnecessary minimize/maximize chrome.
  - Fixed the missing localization key on the Raw JSON **Apply JSON** button and added inline JSON validation inside the dialog so syntax errors never discard edits.
- **Profiles page & form editor fixes**:
  - Broken/unreadable profile files can now be inspected/repaired via Raw JSON, renamed, or deleted directly in the GUI; long profile names truncate with ellipsis so status badges remain visible.
  - Renaming the currently running profile now preserves pending-change diff tracking and the restart banner.
  - Adding, removing, or reordering server/client/route cards preserves expanded state and auto-expands newly added items; route prefix-set pickers now list and auto-declare global library prefix sets; CA certificate path lists gained a file browser button.
- **Default MTU 1492 & MTU preset picker**:
  - Changed the default MTU across models, profile templates, form defaults, and subscriptions from `1500` to `1492`.
  - Replaced plain numeric MTU inputs with a bilingual preset dropdown covering common Chinese and international network MTUs (`1500`, `1492`, `1480`, `1452`, `1440`, `1420`, `1400`, `1280`, plus `0` omit and a **Custom value…** option for any integer).

## What's new in v1.6.2

- **Fixed `shadowsocks-go` log level classification**: updated `CoreLogFilter` to match `shadowsocks-go` v1.15.x `-zapConf console-nocolor` space-separated `WARN`/`ERROR`/`FATAL`/`INFO`/`DEBUG` output (as well as `console-notime` and upcoming `tslog`/`slog` formats), fixing missing warning/error coloring and level filtering without changing the core's output format.
- **Built-in diagnostic hints for core logs**:
  - Added bilingual (`zh-Hans` / `en`) troubleshooting hints based on real `shadowsocks-go` log output covering DNS timeouts/failures, SS-2022 clock skew (>30 s), PSK/uPSK/replay errors, route rejections, outbound/inbound connection errors, UDP/MTU limits, and startup port/config/rule-set errors.
  - Home now displays a dismissible recent-issue summary banner with occurrence counts above the log list, subtle inline hints & tooltips per matched log line (preserving raw redacted log copy), and keyword search across hint text.
  - Immediate core startup exits now surface the matched failure hint directly in the status message.

## What's new in v1.6.1

- **Fixed false-positive "modified" banner on opening Profiles**: guarded `FormBuilder` rule-set row dropdowns and text editors against initial Avalonia attach events, and added JSON snapshot comparison against the running core so opening a profile, running a no-op rule-set sync, or reverting an edit back to its original value never triggers a false save or restart prompt.
- **Visual diff & field highlighting for pending changes**:
  - Modified fields, rule-set rows, collapsed advanced groups, and item cards (servers, clients, DNS, routes) are highlighted with an amber indicator and a **Modified** badge while they differ from the running core.
  - The restart banner on Home and Profiles now displays a live summary of the exact changed fields and adds a **View changes** button that opens a color-coded before/after diff dialog (with secrets redacted).

## What's new in v1.6.0

- **Core crash auto-restart watchdog**: optional automatic restart with exponential backoff when the `ss-go` core exits unexpectedly, with a reset window for stable runs, a retry cap to avoid crash loops, and an in-app unexpected-exit alert banner.
- **Pending-restart banner for active profile edits**: editing and saving the currently running active profile now displays a clear "Restart core to apply changes" banner on both Home and Profiles pages with a one-click restart action.
- **Custom Windows system proxy bypass & one-click reset**: configure a custom `ProxyOverride` bypass list in Settings (with sensible defaults for loopback and private subnets) and use the new **Reset system proxy now** button to clear stale proxy settings at any time.
- **Enhanced Home log viewer**: filter core logs by keyword and severity level (`debug` / `info` / `warn` / `error`), pause/resume auto-scroll with a paused-line counter, and browse logs in a virtualized color-coded selectable list.
- **Bug fixes, security & performance hardening**: fixed core lifecycle, process-tree cleanup, single-instance IPC race, atomic file writes, Windows reserved-name path validation, strict IP/CIDR/PSK validation, DPAPI subscription fail-closed error handling, HTTP timeout/retry and TLS handling, and UI disposal/re-entrancy issues; reduced allocations and UI thread overhead across log redaction, stats polling, and form rendering.

## What's new in v1.5.2

- Fixed "Check for updates" failing with `GitHub API request failed` since v1.5.0: when the core is stopped (or the profile has no usable HTTP listener), GUI requests now fall back to the Windows system proxy instead of ignoring it and connecting directly. Updates work again on networks where GitHub is reachable only through a system proxy (corporate/LAN proxy or another local proxy client).
- Update checks and downloads try each route in turn and fall back automatically: core HTTP listener → system proxy → direct. A transport failure moves on to the next route and is written to `logs/gui.log`.
- When `api.github.com` is blocked or rate-limited, the latest tag is read from the `github.com/.../releases/latest` redirect, the Windows asset URL is built from the deterministic asset name, and the download is verified against the release's `SHA256SUMS.txt`.
- A failed check now shows the real reason (timeout, DNS failure, HTTP status, or a per-route failure summary) instead of a blanket `GitHub API request failed`.
- Fixed a null-reference when parsing a release whose assets have not been uploaded yet.

## What's new in v1.5.1

- Fixed the GUI reporting its own version as `0.0.0` in Settings → GUI update. The version regex was declared after `CurrentVersion`, so it was still null during static initialization and the failed read fell back to `0.0.0`. Every build since v1.4.2 was affected.
- Self-update no longer misjudges releases: it used to treat every release, including the installed one, as newer and kept offering "Download and install"; versions are now compared for real.
- The startup User-Agent is back to `ShadowsocksGoGui/<real version>`, and an unexpected failure while reading the version is written to `logs/gui.log` instead of being swallowed.

## What's new in v1.5.0

- **Subscription secrets are encrypted**: on Windows, node passwords and PSKs (including `iPSKs`) in `subscriptions.json` are written with DPAPI under the current account. Copying the file to another machine or account fails with a clear error instead of looking like an empty list.
- **Storage fails closed**: when the subscription file cannot be decrypted or is corrupt, the UI stops writing subscriptions and never overwrites the file with an empty list; restoring the file is enough to continue.
- **Log redaction**: the log view and "Copy log" replace `targetAddress` and `username` with placeholders, so screenshots and pasted logs do not leak destinations.
- **Core logs on disk**: `logs/core/ssgo_YYYYMMDD.out.log` and `.err.log`, named exactly like the old WinSW service. 30 days are kept by default; Settings offers 7/14/90 days or forever, and the overview has a button that opens the folder.
- **Startup subscription checks wait for the proxy**: checks run only after the core's proxy is ready, so the app does not connect directly at launch or retry endlessly while offline.
- **GUI requests go through the core proxy**: update checks no longer depend on the cached system proxy.
- **Stricter core updates**: the per-asset digest is preferred, `SHA256SUMS.txt` is the fallback, and installation is refused when neither is available; archives and executables are size-capped.
- **More complete config round-trips**: unknown fields are preserved, `unixListeners` accepts numeric `owner`/`group`, and deleting a running profile no longer leaves stale state or leaks the core process handle.
- CI now runs the test suite on Windows as well.

## What's new in v1.4.4

- Windows system proxy sync now mirrors only the active profile's local HTTP listener and writes a plain `host:port` proxy. It no longer writes the advanced `http=...;https=...;socks=...` form or falls back to SOCKS5, so Windows Settings can display and edit the proxy correctly.
- Profiles without a usable HTTP listener do not enable a system proxy; the previous settings are restored.

## What's new in v1.4.3

- Clicking a profile in the editor list now only opens it for editing. It no longer makes that profile active, restarts the core, or changes the system proxy.
- The active profile is marked with a green **Active** badge. Inactive profiles show a **Use this profile** button; only that button switches the active profile and core.
- Saving an inactive profile writes only its JSON file. New, imported, and duplicated profiles open in the editor without being activated.
- Drop-down choices and default values in the editor now come from the profile being edited instead of the active profile.

## What's new in v1.4.2

- Profile, settings, rule-set, and subscription writes are atomic with a `.bak` recovery copy. Deleting or renaming a profile also removes its backup, and a failed deletion is reported instead of silently leaving the file behind.
- Core updates are staged and checked with `-version` before replacing the working core. GUI self-updates refuse to install when no SHA-256 digest or checksum is available.
- Subscriptions accept SIP008 JSON and Shadowsocks Go client config URLs, including `iPSKs`, padding, TCP/UDP, MTU, and dialer settings. SIP002 `ss://` links and Base64 node lists are no longer imported.
- Corrected configuration validation error keys and the core-directory base used for relative profile paths.

## What's new in v1.4.1

- Added optional Windows system proxy sync: when the core starts, the GUI points the per-user system proxy at the active profile's HTTP listener (or SOCKS5 when no HTTP listener is available). Stopping the core or exiting the app restores the previous proxy; profile switches keep it enabled.
- The Home traffic selector now defaults to the profile's HTTP server instead of the first server in the list. A manual selection is preserved across refreshes.
- Includes the v1.4.0 startup working-directory fix and the `build` workflow.

## What's new in v1.4.0

- Fixed startup from the Windows `Run` entry: the core now runs with its working directory set to the folder containing `shadowsocks-go.exe`, so relative paths such as `maxmind-geoip/Country.mmdb` resolve correctly.
- Profile validation now uses the same core-directory base for relative paths; a missing GeoLite2 database is reported as an error when a route needs GeoIP matching.
- Added a `build` GitHub Actions workflow that publishes a self-contained win-x64 executable and uploads it as an artifact on pushes to `master` and pull requests.

## Download

The Windows x64 self-contained portable build is available from
[GitHub Releases](https://github.com/Shadowsocks-NET/ShadowsocksGoGui/releases/latest):
`ShadowsocksGoGui-v1.6.7-windows-x64-portable.tar.zst`. Extract all files (`ShadowsocksGoGui.exe` and its companion native `.dll`s) into a folder (Windows 11 File Explorer extracts `.tar.zst` directly in one step; on older systems use `tar --zstd -xf` or 7-Zip 24.09+) and run `ShadowsocksGoGui.exe`; no .NET runtime is required. Native libraries stay next to the executable instead of self-extracting to `%TEMP%\.net`, and single-file compression is disabled so assemblies are memory-mapped directly without decompression overhead.

Releases provide Windows x64/arm64, Linux x64/arm64, and macOS x64/arm64 portable archives:

- Windows / Linux / macOS: `*-portable.tar.zst`
- Checksums: `SHA256SUMS.txt`

macOS assets are unsigned and not notarized; on first launch you may need to right-click and choose **Open**. Linux requires the usual desktop GUI libraries.

## Features

- **Home**: select, start, and stop the current profile; see an overview of servers, clients, routes, and API listeners. When the REST API is enabled, the GUI periodically requests `/api/ssm/v1/servers` and each server's `stats` endpoint to show up/down traffic, packets, TCP/UDP sessions, and per-user statistics. It can clear counters and copy or clear the core log.
- **Profiles**: create, delete, edit, copy, rename, import, and export any number of profiles; edit every section of the ss-go configuration (`servers`, `clients`, `clientGroups`, `dns`, `router`, `api`, `certs`, and more). Server, client, and rule entries are collapsed by default and built on demand when expanded. Route-rule clients are selected from the clients and client groups already defined in the profile.
- **Reliability**: profile, rule-set, settings, and subscription writes use an atomic replace with a `.bak` copy for recovery; deleting or renaming a profile also removes its backup. GUI self-updates refuse to install when neither a per-asset digest nor a checksum is available.
- **Domain & Prefix Sets**: maintain global domain sets and IP prefix sets; download common rule sources online, import local files, create empty sets, edit sources, and preview rules. On download, v2ray `domain:` / `full:` / `regex:` entries are normalized to ss-go `suffix:` / `domain:` / `regexp:`.
- **Subscriptions**: supports SIP008 JSON subscriptions and Shadowsocks Go client configs (including the `clients` format produced by `shadowsocks-uri-generator`); update one or all subscriptions online, mark node availability, and add nodes as clients, merge them into a client group, or create a new profile directly. ss-go v1.15 only implements Shadowsocks 2022; classic AEAD nodes are marked unavailable.
- **Settings**: core path (when left blank, the GUI searches the data-directory `core/`, the application directory, and `PATH`), version detection, GitHub Releases update checks and automatic downloads, GUI self-update (download `*-portable.tar.zst`, verify SHA-256, stream-extract directly to the swap folder without an intermediate `.tar`, replace the current app files, and restart), UI language (Simplified Chinese / English), theme, log level, traffic refresh interval, delete confirmation, subscription update checks on startup, and more.
- **Tray & startup**: optional tray icon with background operation after the window is closed; automatic startup after Windows login (current-user `Run` registry entry, portable exe only); start minimized to tray; use a fixed profile or the last-used profile at startup; auto-connect after startup; optional Windows system proxy sync (uses the active profile's HTTP listener; SOCKS5 is not written to the Windows system proxy; restores the previous proxy when the core stops or the app exits; profile switches keep it enabled); switch profiles directly from the tray menu. If the core is running, it is stopped and restarted with the new profile. A second launch wakes the existing window instead of starting another core. After a successful update and normal start, the previous version backup (`ShadowsocksGoGui.old` / legacy `ShadowsocksGoGui.exe.old`) is removed automatically.

## Build and run

Requires the **.NET 11 SDK** (the runtime alone is not sufficient).

```powershell
dotnet restore
dotnet build src/ShadowsocksGoGui/ShadowsocksGoGui.csproj
dotnet run --project src/ShadowsocksGoGui/ShadowsocksGoGui.csproj
```

Unit tests (configuration I/O and atomic replacement, subscription parsing, rule mapping, and version comparison):

```powershell
dotnet test tests/ShadowsocksGoGui.Tests/ShadowsocksGoGui.Tests.csproj
```

Publish as framework-dependent (Windows x64 example):

```powershell
dotnet publish src/ShadowsocksGoGui/ShadowsocksGoGui.csproj `
  -c Release -r win-x64 --self-contained false -o publish/win-x64
```

For a self-contained portable build (trimmed, ReadyToRun-precompiled, uncompressed single-file managed bundle + side-by-side native libraries, no runtime temp extraction), set `--self-contained true` and add `-p:PublishSingleFile=true -p:PublishTrimmed=true -p:PublishReadyToRun=true -p:IncludeNativeLibrariesForSelfExtract=false -p:EnableCompressionInSingleFile=false`. Use the corresponding RID for macOS/Linux, such as `osx-arm64` or `linux-x64` (omit `-p:PublishReadyToRun=true` when cross-compiling across operating systems).

## Automated releases

Starting with v1.3.0, `.github/workflows/release.yml` builds the following self-contained portable variants after a GitHub Release is published, and uploads them to that release:

- Windows x64 / arm64
- Linux x64 / arm64
- macOS x64 / arm64

Build targets only distinguish operating system and CPU architecture (x64/arm64); `x86-64-v2/v3/v4` are not .NET RIDs and are not packaged separately.

The workflow produces `*-portable.tar.zst` for every platform (uncompressed managed single-file host plus side-by-side native libraries, so startup does not decompress managed assemblies into memory or extract native libraries into `%TEMP%\.net`): Windows `*-portable.tar.zst` serves the single-pass streaming GUI self-updater, and Linux/macOS also use `*-portable.tar.zst`. It also generates a combined `SHA256SUMS.txt`. macOS assets are unsigned and not notarized; on first launch you may need to right-click and choose **Open**. Linux requires the usual desktop GUI libraries.

The release tag must point to a commit that contains this workflow. The workflow strips the leading `v` from the tag and uses the result to override the exe version.

## Core binary

On first use, set the `ss-go` executable in **Settings → Core**, or click **Download latest** to fetch it from GitHub Releases. You can also place the executable under `core/` in the data directory and the GUI will find it automatically.

The ss-go core exposes switches such as `-confPath`, `-testConf`, `-fmtConf`, and `-version`. The GUI uses `-confPath`, `-testConf`, and `-version`; when starting the core it passes `-confPath`, `-logLevel`, and `-zapConf console-nocolor`, and streams stdout/stderr to the Home page in real time.

## Data directory

By default, data lives under `ShadowsocksGoGui` in the system application-data directory:

- Windows: `%APPDATA%\ShadowsocksGoGui`
- macOS/Linux: usually `~/.config/ShadowsocksGoGui`

Layout:

```text
profiles/                 # one native ss-go JSON file per profile
rules/domains/            # domain rule sets
rules/prefixes/           # IP prefix rule sets
rules/library.json        # rule-set metadata
subscriptions/            # subscriptions and parsed nodes
core/                     # downloaded ss-go executable
logs/gui.log              # GUI log
logs/core/                # core stdout/stderr, rolled daily (see below)
settings.json             # GUI settings (never written into ss-go configs)
```

### Core logs

Enabled by default and written per day, using the same names the core had under WinSW:

```text
logs/core/ssgo_20260804.out.log   # core stdout plus GUI lifecycle lines ([gui] started/stopping…)
logs/core/ssgo_20260804.err.log   # core stderr
```

- Append-only, UTF-8 without BOM, LF newlines. Files switch at midnight and continue across core restarts.
- 30 days are kept by default; Settings → Runtime → "Keep core logs" offers 7/14/90 days or forever. Expired files are pruned at startup and on rollover.
- **The files contain the core's raw output**, including the destination and username of every connection. The log view and clipboard stay redacted. The folder is owner-only (Unix `0700`, Windows inherited ACEs removed), but do not paste these files in public.
- Volume follows the log level: the default `warn` only records warnings and errors; set it to `info` to keep per-connection detail.
- Turning the switch off stops new files from being created; existing ones are left alone. Logs from the old WinSW service are not migrated.

## Rule-set format

- Domain rules: `domain:example.com` (exact), `suffix:example.com` (suffix), `keyword:foo`, `regexp:^ads\.`.
- IP prefix rules: standard CIDR, for example `1.2.3.0/24`, `2001:db8::/32`.
- Comments start with `#`; downloaded files are normalized to UTF-8 (no BOM) with LF line endings.

## Project layout

```text
src/ShadowsocksGoGui/
  Models/          # ss-go config models and protocol constants
  Services/        # config I/O, core process, REST API, rule sets, subscriptions, validation
  Localization/    # Chinese/English strings and field help
  Ui/
    Schema.cs      # field and group schema
    ChoiceHub.cs   # drop-down data sources
    FormBuilder.cs # generic form builder
    Pages/         # the five feature pages
    MainWindow.cs  # tabs and global state
```

## Notes

- This is not an official ss-go project; it only provides graphical configuration and run management.
- Windows builds are not Authenticode-signed yet, so SmartScreen may appear on first launch. Download only from the official release and verify `SHA256SUMS.txt`.
- Delete confirmations for profiles, rule sets, and subscriptions can be enabled in Settings.
- Autosave: config files are saved after a short debounce following a valid edit, and the current profile is also saved when the window closes.
