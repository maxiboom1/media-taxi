# Media Taxi

<img src="assets/branding/media-taxi-logo.png" alt="Media Taxi" width="300">

**1.1.2 · Windows x64 broadcast ingest · 2026-12-06**

Media Taxi watches incoming media, creates Ross Tria/Abekas `.clip` files, attempts delivery to one to four servers, moves processed originals to Finished, and creates MP4 newsroom proxies. Its Windows service runs before login; the separate native administration window has Status and Settings tabs. Configuration uses a commented INI, and web dashboards remain read-only. AMP Controller, Python and Ross DLLs are not runtime dependencies.

The original writer and the C# implementation passed offline production-fixture parity and Ross reader checks. The operator reported successful real production tests with one and two Tria servers, including a 51-clip batch. This is operator-reported acceptance of the tested native AVC-Intra100/1080p50 workflow, not an agent playout test or qualification of every normalization profile. Optional normalization still requires its own operator-controlled Tria acceptance.

## Quick start

1. Use the stable development deployment at `artifacts/media-taxi-current/`, or extract the Windows ZIP into a stable local folder on the RAID/10 GbE host.
2. Review `media-taxi.ini` beside `MediaTaxi.exe`, or edit it through Settings after launch: source/output folders, destination shares, Tria addresses and dashboard bind address. Relative paths resolve against the INI directory.
3. Create the configured folders. Give the Windows account read/write/delete access to sources and local work/output folders, and create/write access to destination shares. Keep SQLite state local. If FFmpeg is absent from your package, put qualified `ffmpeg.exe` and `ffprobe.exe` at the configured paths.
4. In an **administrator PowerShell** window, install the service once. The installer prompts locally for the selected Windows account password (not a PIN), grants service-logon rights and service query/start/stop permission to that operator, and starts the automatic service:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\service\Install-Service.ps1
```

5. Double-click `MediaTaxi.exe`, or launch the administration client with the configuration registered for the service:

```powershell
.\MediaTaxi.exe
# Alternative configuration location:
.\MediaTaxi.exe --config 'D:\MediaTaxi\media-taxi.ini'
```

Open the configured dashboard, for example `http://localhost:8080/`, and inspect `/admin` before dropping a test MXF into Watch. X hides the administration window to the tray; Exit closes the client. **The Windows service, ingest and dashboard continue when the GUI closes or the user signs out.** Configuration changes apply on an explicit service restart. Repeated launch restores the existing window; state/cache locks still prevent overlapping engines.

The example INI uses local demonstration folders and documentation-only server addresses. Replace these before deployment. The dashboard has no authentication or operational commands; bind it to the intended broadcast LAN or localhost and restrict inbound access accordingly. Installation is explicit; merely opening the GUI does not install or start another engine.

## Windows administration window

The native .NET 10 Windows Forms window uses standard Windows controls, PerMonitorV2 DPI scaling, and two tabs. It connects through a local-only access-controlled named pipe to `MediaTaxi.Service.exe`; the pipe provides status/activity only. No writable HTTP endpoint is added. Opening the window retrieves earlier service activity from its bounded journal and follows new events. Reconnection handles service-instance changes and reports expired live-log gaps. The GUI defaults to the INI registered for the service, reports configuration mismatch and checks registration again before Restart, including when the service is stopped.

**Status** shows chronological operational events, newest at the bottom. Timestamps use the configured time zone and `dd-MM-yy HH:mm:ss`; measured operation durations use decimal seconds, for example:

```text
29-11-26 19:38:14 ==> [Probe] "BIBI-COVER-VO.MXF" matches native Tria format.
29-11-26 19:38:27 ==> [Native Wrapper] "BIBI-COVER-VO.MXF" ready in cache. Completed in 13.02 seconds.
29-11-26 19:38:35 ==> [TLV1] "BIBI-COVER-VO.MXF" copied. Completed in 8.06 seconds.
```

The startup brief describes the version/INI, native format, worker limits, normalization policy, destinations/OGP addresses, folders, cache, proxy and dashboard settings. Events cover discovery, probing, wrapping/normalization, archival, copying, independent OGP confirmation, proxies, cleanup, recovery, availability, errors, saves, restarts and shutdown. Red errors expose bounded full details in the selectable detail pane; warnings are amber. The normal GUI feed always includes operational transitions and errors, independent of diagnostic file verbosity. No per-frame progress spam or repeated unchanged reconnect error is added.

Status offers All/Warnings/Errors filters, Auto-scroll, Copy selected, Clear view, Open log folder, Open Dashboard and **Open config file**. The configuration button sits immediately after Open Dashboard and opens the same INI selected for Settings using its Windows file association. Normal launch resolves the installed service's ProgramData INI; explicit `--config` paths are respected. Opening the file does not save settings or restart the service. After external edits, Reload Settings and restart explicitly to apply. Scrolling upward suspends following. Clear view only hides existing session entries; it does not delete files or job records. A virtual list and 250 ms batched updates retain at most 10,000 events or approximately 16 MiB of conservatively estimated event memory. The GUI log survives an in-window runtime restart, but starts a new session after exiting the application. Enabled rotating files retain operational events and diagnostics according to the configured log level and file limits.

**Settings** exposes everyday controls in Folders, Workers, Proxy, Web, UI, Logging and Destinations, using readable capitalized captions and compact right-aligned labels. Folders shows Watch, Finished, Failed and Proxy. Work/State, cache limits, media-tool paths/timeouts, timing, display time zone and log directory remain INI-only and survive GUI saves. Folder fields include browse buttons.

Workers explains native processing, incoming transcoding, proxy and total/per-destination copy concurrency. **Allow incoming media transcode** enables the existing normalization policy. **Video threads per transcode** requests CPU parallelism within each FFmpeg video transcode, including proxies; worker counts control simultaneous files. Four threads is the default, not a total CPU cap, and this setting does not control native rewrap concurrency. **Start proxy only after all Hi-Res finished** defers new proxy starts while Hi-Res processing/delivery is pending; running proxies continue.

Logging presents **Create log files**, **Level**, **Max files** and **Max megabytes per file**, in that order. File sizes retain their MiB semantics and the count includes the current file. Turning off file logs leaves the live Status feed available.

Destinations uses one horizontal tab per configured destination, including disabled entries, with a maximum of four and at least one enabled. Tab titles follow Display name, falling back to Destination N when empty. Internal IDs are hidden, stable and automatically generated for new tabs; renaming does not change identity. **Add Destination** sits below the tabs, selects a new disabled entry, and is disabled at four. The tab-header **×**, or **Ctrl+Delete**, confirms removal of its draft configuration only, never media. Save and Restart apply changes. Workers has compact help spacing; destination tabs own their scrolling, avoiding a redundant outer scrollbar. Actual overflow at small window sizes or high DPI remains accessible.

The shared bottom bar is visible under both Status and Settings. It shows application state and runtime uptime, followed by **Restart required to apply** when saved configuration differs from the running configuration. The orange message gently alternates shades every 1.5 seconds, remaining solid when Windows menu animation is disabled or high contrast is enabled. Buttons are grouped on the right: **Save, Reload, Restart, Exit**. Unsaved edits and validation errors remain in Settings; a malformed INI exposes an Open INI recovery action there.

Save validates the draft using the runtime configuration parser, preserves comments/unknown entries/relative path expressions, checks for external edits and replaces the INI atomically. Saving does **not** change running settings: the banner says **Saved — restart required**. Validation, external-edit conflicts and write failures leave the current file and runtime untouched. Reload asks before discarding a draft. Malformed INIs leave the window available with Open INI and Reload for correction; missing INIs can be created from the bundled template.

Restart resolves unsaved edits, validates the saved INI and asks for confirmation. It stops/starts **the Windows service** through Service Control Manager, leaving the GUI open to reconnect. The installer grants the selected operator query/start/stop rights without permission to change the service executable/account; routine Restart needs no UAC prompt. Stop cancels owned work, flushes state and releases locks. The client waits for service/process termination before starting replacement. Interrupted stages follow existing source-generation/recovery rules; completed successful/failed destination attempts are never repeated. A stop that cannot finish blocks replacement. Changing folders/state does not migrate media or a ledger automatically. Failed configuration/runtime startup leaves the service management channel and GUI available for correction.

X hides the window and retains its unsaved draft. The tray menu provides Open Media Taxi, Open Dashboard and Exit; double-click or repeated launch restores the existing window. Exit resolves the draft and closes only the administration client. Stop background processing explicitly through Windows Services or administrator `Stop-Service MediaTaxi`. The approved branding appears in the footer, title bar and tray.

`--config PATH`, `--version` and `--validate-config` remain available. Version/validation checks exit without opening a window or starting ingest; automation should launch them with captured stdout/stderr and wait for the exit code, as the publish script does for the GUI executable.

## Approved branding

The curated user-approved raster artwork lives in `assets/branding/`. PNG and ICO bytes are preserved from the approved delivery: no redraw, recoloring, stretching or generated replacements. The original brand ZIP, conversation instructions and placement mockups remain local and excluded from Git/distribution.

Activity and System use the approved **full horizontal wordmark** at **23 CSS pixels high**, automatic proportional width (approximately 124 px), and **6 px left padding** in the existing 48 px header. The additional Media Taxi Ingest heading is removed; the logo has an accessible Media Taxi name. Both pages use the supplied **16/32/48 px favicon** with a branding-revision query. The high-resolution PNG is unchanged.

The approved browser-only star animation follows an invisible path traced from the logo's actual outer silhouette. Defaults are a **4-second lap**, **48 px tapered tail**, glow intensity **1 → 25** interpolated across the lap, and a **20-second start-to-start interval**. The enlarged white core, coral halo, four-point shimmer and half-second final tail fade match the accepted preview. The first lap starts after 700 ms. The operator-requested animation runs even when the host disables Windows visual effects and Chrome reports reduced motion; no operating-system or browser preference is changed. Hidden tabs suspend animation, and page restoration resumes it. Idle periods hold no animation-frame loop. The effect has no relationship to ingest or OGP status.

**Settings → UI** exposes the animation controls below, also available in INI section `[ui]`. Save and Restart to apply to both Activity and System dashboards. Browsers read the running presentation values through read-only `/api/ui` on load and SSE reconnection; they retain existing values during temporary connection failures. Disabling animation leaves the static logo. Logo dimensions, border geometry and core/star size remain as approved.

| UI control / INI key | Default | Valid values |
|---|---:|---|
| Animate dashboard logo / `animation_enabled` | `true` | `true` / `false` |
| Lap duration (seconds) / `duration_seconds` | 4 | 1–60; larger values move more slowly |
| Repeat interval (seconds) / `interval_seconds` | 20 | 2–3600, at least lap duration + 0.5 seconds |
| Tail length (pixels) / `tail_length_px` | 48 | 0–80; zero hides the tail |
| Start intensity / `start_intensity` | 1 | 0–25 |
| End intensity / `end_intensity` | 25 | 0–25 |

Numeric animation values accept decimal points. No preview editing controls or traced outline appear on the read-only web dashboards.

The Windows footer places the compact symbol at **24 × 24 logical pixels**, vertically centered **8 px** before status/uptime. Embedded resources select the nearest supplied resolution at or above the rendered DPI size, refresh on DPI changes and release old images/icons. The existing footer height, restart message and Save/Reload/Restart/Exit layout remain intact. The supplied nine-frame ICO brands both executables, the title bar/taskbar and the tray; normal executable-based shortcuts inherit the application icon. The coral tray mark is static branding, with existing tooltip/menu behavior. There is no new Windows header band, About screen or logo animation. The full horizontal wordmark is used in this README with its aspect ratio preserved.

Branding is independent of the current working directory and INI location. Web assets are served only from the application web root, with the existing cache headers; API responses, file processing, authentication and service behavior are unchanged. The clean ZIP includes the images used by its README and both interfaces, but no reference ZIP, mockups or private runtime files.

## Destination share credentials

Each destination tab has **Username** and a masked **Password**. Tria UNC shares always use destination credentials: enter the Tria account/password, then **Save** and **Restart**. Local demonstration/test folders use local filesystem access. There is no credential checkbox or Clear button. The service keeps its own Windows identity while establishing a deviceless SMB connection with the destination account. OGP is independent and unchanged. `abekas` is accepted unchanged; `TRIA-COMPUTER-NAME\abekas` explicitly selects that Tria's local account. Use its actual Windows computer name, not the dashboard display name. Existing Windows connections to that server must use consistent credentials; all configured destinations on the same server must agree.

Username is a normal INI setting. The former `use_custom_credentials` key is unused; UNC share authentication is automatic. Passwords exist only in the local draft and the service user's **Windows Credential Manager**, under a Media Taxi target scoped to the absolute INI path and stable destination ID. Generic credentials use local-machine persistence for that same Windows user across logon sessions. Save through the GUI under the service's Windows account; copying an INI/ZIP to another machine/account does not copy its passwords. Passwords are absent from INI, SQLite, API snapshots, logs, command-line arguments and release ZIPs. No reveal button or stored-password prefill is provided. Destination explanations remain available as tooltips to keep the compact tab layout.

Blank password fields preserve the saved value. To replace it, type a new password and Save. Reload discards unsaved password edits. Removing a destination tab stages the change; clicking Save deletes only that destination's owned Windows Credential Manager entry. Cancelling the removal or reloading without saving retains it. Secret writes roll back if INI publication fails. A nonsecret revision marker makes a password-only Save show **Restart required**. The running service snapshots its credentials at startup, so saved changes take effect on Restart. A restart uses the existing durable job outcomes and never resends completed attempts.

Authentication is established before folder health checks and initial delivery. A missing password or mismatched username is an actionable destination error, with no silent fallback to the service identity. Wrong-password/access-denied/account-restriction/session-conflict results are retained until Restart to avoid repeatedly submitting rejected credentials. Network availability checks continue normally. Shared, bounded connection tasks allow copy cancellation even if Windows authentication is still blocked. Media Taxi never disconnects another application's SMB connections or changes Tria permissions. Enabling credentials adds no automatic resend, re-sync, media readback or test publication.

## Service installation and updates

The service is named **MediaTaxi**, uses **Automatic** startup (not delayed), and runs as the selected operator account. The installer requires elevation and that account's Windows password; it passes a credential object to Windows, never a password in process arguments, logs or the INI. Service and operator use the same selected identity. Account password changes must also be applied to the service's Log On credentials in Windows Services. Local pipe access is limited to that identity, administrators and SYSTEM; network logons are denied.

Installation and each successful update set the Windows service description to the following text, substituting the installed package version. Service identity, startup type and permissions remain intact. Rollback before replacement startup restores the previous description with the program files.

```text
I/O Systems Media Taxi Ingest Service. Ver 1.1.2
```

EditShare mount/authentication management is external. Storage must be accessible **in the service's separate logon session**, even before interactive login. An interactive `P:` mapping is not proof of service access, even under the same username. Use an externally provided service-visible mount or configure its accessible UNC paths. Media Taxi neither maps drives nor supplies share credentials. It starts independently of EditShare, reports unavailable folders and automatically rechecks access; this never schedules a resend.

Install once from the stable deployment directory. Updates replace files at that same location and retain service registration, account and permissions. In elevated PowerShell:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\service\Update-Service.ps1 -Package 'C:\Downloads\media-taxi-current.zip'
# Optional explicit target when launched elsewhere:
# -InstallDirectory 'C:\Program Files\Media Taxi Ingest' -ConfigPath 'C:\ProgramData\Media Taxi Ingest\media-taxi.ini'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\service\Uninstall-Service.ps1
```

The updater copies itself outside the installation, validates the selected ZIP's owned-file manifest/hashes, version and current INI before stopping anything, and asks connected GUI clients to close. Unsaved edits block the update. It stops the service, waits for process exit and obtains state/cache locks; then backs up owned binaries, INI and stopped SQLite state under `UpdateBackups/MediaTaxi` beside the active INI. Temporary updater files use `UpdateStaging` beside that INI. Only the latest successful rollback backup is retained. Only owned program files are replaced/removed; runtime, private INI, media and unrelated files remain intact. Updates restore the previous running/stopped state and verify version, management status and dashboard **liveness**, not storage readiness. External storage/server outages are reported without rejecting a working update. Failure before replacement startup restores old program files; the live ledger is never rolled back. Once replacement startup is attempted, retain the new program files and ledger and suppress automatic rollback/restart, because new persisted states may be incompatible with the old parser. Correct the reported fault and restart this version or apply a forward fix. There is no network updater, automatic download, version-comparison framework or older-version migration layer. Uninstall confirms and removes registration only, retaining all files/media.

### Program Files production deployment

The installed layout is **`C:\Program Files\Media Taxi Ingest`** for executables, embedded branding, dashboard assets, service scripts and bundled FFmpeg/ffprobe, and **`C:\ProgramData\Media Taxi Ingest`** for `media-taxi.ini`, `runtime/state`, `runtime/work`, `runtime/logs`, installation backup and future update backups/staging. Program Files retains normal Windows protection. The writable data directory grants the existing service/operator account Modify and administrators/SYSTEM Full control. EditShare sources/destinations/proxies remain at their configured external locations. The running installation has no Desktop/project-folder dependency.

After publishing the current build, run the one-time relocation in **administrator Windows PowerShell under the existing service/operator account**:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File '.\service\Move-ToProgramFiles.ps1'
```

The source defaults to the folder containing that script's parent; custom source/program/data folders are available through `-SourceDirectory`, `-InstallDirectory` and `-DataDirectory`. Both targets must be new, separate directories. The script verifies owned program hashes, prepares a comment-preserving INI, copies protected credentials directly between their old/new Windows Credential Manager scopes without printing/exporting passwords, closes the GUI cooperatively, stops the service and locks the old state/cache. Temporary media must have drained before moving; a nonempty cache is retained and blocks relocation. SQLite and existing log files are copied while stopped. The service command is changed to the Program Files executable and ProgramData INI without reinstalling or changing its account/startup policy. A Start-menu **Media Taxi Ingest** shortcut opens the installed client; it discovers the active ProgramData INI from service registration.

The original files are retained as a precaution, and are no longer required after successful relocation. Existing Desktop shortcuts targeting the source MediaTaxi.exe are retargeted to Program Files, including their icon/working directory and any explicit configuration path; unrelated shortcuts remain intact. The script removes the old credential copies only after new-runtime startup is confirmed (or registration is updated for a previously stopped service). Failures before replacement startup preserve the old configuration/credentials and restore the original service when necessary. Once new startup is attempted, the new ledger/location remains authoritative; there is no automatic switch to an older Desktop ledger. Inspect the reported error/new installation rather than restarting an obsolete source copy. Administrative relocation and before-login operation still require operator acceptance on the actual machine.

Subsequent updates require no reinstall and use the registered ProgramData INI automatically:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File 'C:\Program Files\Media Taxi Ingest\service\Update-Service.ps1' -Package 'C:\ProgramData\Media Taxi Ingest\Updates\media-taxi-current.zip'
```

For a later **1.1.1 → 1.1.2 maintenance-window upgrade**, use the updater from the **new candidate's** `service` folder so its state/rollback guard governs the update. From that extracted candidate directory, pass the installed target explicitly:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\service\Update-Service.ps1 -InstallDirectory "$env:ProgramFiles\Media Taxi Ingest" -ConfigPath "$env:ProgramData\Media Taxi Ingest\media-taxi.ini" -Package 'C:\Downloads\media-taxi-current.zip'
```

Retain the production Duplicates setting (omitted/blank defaults beneath the active Watch folder). Take a consistent stopped program/configuration/SQLite backup before replacement startup. Development builds and sandbox tests do not execute this update or modify the installed service. A normal GUI launch targets the registered service; use an isolated GUI harness for development, not the production Restart controls.

The service executable also supports `--status` (local management JSON), `--version`, `--validate-config`, `--config PATH` and `--service-name NAME` (default MediaTaxi; isolated tests use a separate name). Normal production operation is through SCM. Running the host directly is reserved for isolated development tests, not a second production engine. Service/GUI binaries are self-contained. Windows Event Viewer supplies host-level startup/crash diagnostics; normal activity retains the existing bounded live feed and configured file logs.

### Storage recovery timing

Healthy write/access checks remain every **60 seconds**, with normal source reconciliation every **10 seconds**. Previously failed checks also waited 60 seconds, so a restored source scan could remain paused behind cached failed write checks. Failed required folders now use INI-only **recovery_check_seconds = 2** (integer 1–60). Check completion wakes reconciliation; a source access failure invalidates stale successful access results. Resume requires a complete source scan and fresh required access checks. Failed watchers are recreated after recovery. One scan and one health probe per path may remain outstanding; hung Windows I/O is never multiplied. Controlled recovery targets at most 5 seconds after operations become responsive, excluding blocked OS calls and incoming-file stabilization. Source retirement still requires two complete absence scans separated by the normal reconciliation interval. Outage/recovery transitions are logged without repeating identical errors each poll.

## Processing contract

1. Discovery immediately creates a dashboard row. Watcher events prompt reconciliation; periodic complete scans remain authoritative.
2. Wait for stable size/mtime for the configured interval and acquire a readable, deny-write source handle. Recheck source identity before using prepared media and moving the source. A file still open for writing waits.
3. Probe actual video, audio, duration and start timecode. An H.264 label or filename extension alone is insufficient.
4. Copy compatible native compressed video without re-encoding. If enabled, normalize a supported incompatible source to the qualified target first; otherwise route it to Failed with Format mismatch.
5. Reserve bounded temporary cache capacity on C: and write one job-owned delivery `.clip`. Native compressed video streams directly into validated records; only PCM is spooled to WAV. No native intermediate H.264 file is created.
6. Move the successfully wrapped source to Finished. A failed source move must be resolved before either output branch starts.
7. Queue independent destination deliveries. Attempt each destination once, with global and per-destination limits. A fresh complete OGP match or an existing destination name records the distinct terminal **Existing** outcome; no file is overwritten. Otherwise overlap local reads and the required SHA-256 checks with ordered network writes through three 1 MiB buffers; hash each payload byte once, flush, compare the remote byte length through filesystem metadata and publish the final name atomically. Never read remote video/audio or headers back for verification. A persisted interrupted publication can reconcile an existing final of the expected byte length.
8. Delete each delivery clip after its own destination attempts finish, including partial/all-copy failure. OGP confirmation and other jobs do not hold its cache. Generate `<clip-name>.mp4` from its Finished source through a separate queue. A running proxy finishes normally; by default no additional proxies start while high-resolution jobs wait for stability, cache, processing, archival or delivery. Source-absent jobs, terminal failures and OGP waits do not block proxy admission.

New files join the native/normalization pipeline without waiting for earlier proxies or server copies. FIFO admission follows readiness for each stage, allowing a later native file to overtake a slow normalization. Proxy admission and worker assignment use the same lock as incoming registration. Native workers default to **1**, normalization to **1**, proxies to **1**, global copies to **4**, and copies per destination to **1**. A burst may finish all high-resolution deliveries while proxies remain queued. Proxy progress is separate from high-resolution progress; Probing means a worker is actually inspecting the source, while sources waiting for that worker show Pending.

Each job API includes persisted `timings`: `probe`, `wrap` (combined native streaming/audio packing or normalization/wrapping), `archive`, `delivery:ID`, `copy-write:ID`, `copy-publish:ID` and `proxy`, with UTC start/end and measured seconds. Queue/readiness waiting is separate from active phase time. Delivery time includes the remote write, flush and publication, with no media readback. Timing metadata follows the job's source-owned lifetime.

After publication, request a fresh read-only OGP inventory without holding the copy slot. A completed copy remains yellow Copying until fresh OGP presence is confirmed, then green **OK**. OGP presence is the operator's acceptance criterion; no duration warning/status is shown. No SMB header read, full-file checksum readback or AMP fallback is performed. Availability remains separate from historical processing outcome.

There is one automatic copy attempt per destination. A completed unsuccessful attempt is not retried after restart. There is no delayed delivery queue, automatic restoration or re-sync. Delivery clips are temporary and are not an operator archive. Original MXFs remain in Finished; another import requires a new managed arrival and an available output/destination name.

Terminal ingest errors and unsupported formats move the source to Failed. An incoming clip name already present in Done/Failed follows the strict duplicate route below. Failed-name collisions receive a unique suffix; the dashboard retains the original clip name. A source that physically cannot be moved stays visibly unresolved in the activity list and raises a system error. Rediscovery does not repeat conversion. A proxy failure after archival is reported separately and makes completion a warning; it never cancels high-resolution delivery or retries the proxy on restart. The original stays in Finished. A foreign/unowned proxy is preserved and reported as a proxy conflict without preventing Hi-Res delivery.

Existing archived sources and different local artifacts are never overwritten. To explicitly reprocess, cut the original out of Done/Failed back into Watch, allow two successful absence scans and owned local cleanup to finish, then normal ingest proceeds. Existing Tria clips are accepted through fresh OGP presence and remain untouched. Alternatively use a new basename. There is no resend control in this release.

## Strict duplicate handling (1.0.8)

A physical incoming file whose **clip stem** (filename without extension, case-insensitive) is already present in Done or Failed is quarantined. This is a name rule, not a content comparison: `NEWS.mov` and an archived `NEWS.mxf` share the output identity `NEWS`.

The incoming row immediately shows yellow **Duplicate**. After normal stability/producer-lock checks, move only that incoming source to **Duplicates**. There is no five-second delay, Rebuild stage, media probe, conversion, proxy generation, delivery, inventory request or output repair for duplicates. The existing archived source and outputs remain untouched. Proxy/server boxes are neutral **—**. The tooltip identifies the matching Done/Failed path, quarantine path and instruction to cut the original from Done/Failed back into Watch to reprocess. Moving a quarantined copy back while an archived match remains produces another duplicate.

The first quarantined file retains its incoming filename; further arrivals use `NEWS (1).mxf`, `NEWS (2).mxf`, etc. Allocation never overwrites an existing file. Persist the chosen target before moving so restart resumes that same move. Growing/locked inputs wait visibly; actual movement failures are red with actionable details. Duplicate routing consumes no conversion/copy slots, does not defer proxies and increments none of the media-processing/import counters.

`folders.duplicates` is exposed in **Settings → Folders**. If omitted, both service and GUI derive **Watch/`Duplicates`** from the active Watch path. Relative explicit values resolve against the INI directory. Create this folder during deployment. It may be beneath Watch, but must not overlap Done, Failed, Proxy, state, cache or destinations. Quarantined sources are kept until operators/external automation remove them; Media Taxi has no duplicate purge timer. Their rows retire after confirmed removal and never own/delete the original clip's media. A Duplicates outage defers quarantine and duplicate retirement without stopping unrelated ingest when the normal source roots remain available.

## Native format and investigation

The native target is **AVC-Intra 100, 1920×1080 progressive, 50 fps, 10-bit 4:2:2**, with supported 48 kHz integer PCM audio. Native compressed video, PCM values, channel order, duration and source start timecode are preserved. Stereo occupies channels 1/2 and unused channels are silent. Multiple mono/stereo/multichannel audio streams map in container stream order, preserving decoded channel order within each stream, up to eight total channels; excess or unknown channel counts fail explicitly.

An Abekas `.clip` is not an MXF with a different extension. The qualified flat layout is:

| Part | Layout |
|---|---|
| Header | 32,768 bytes containing `AbekasClipMeta1` XML, UUID, track extents, video standard and striped start timecode |
| Video | 568,832-byte AVC-Intra access unit plus 512 zero bytes; 569,344-byte record stride |
| Audio | Eight 4,096-byte AUK channel records per video frame; each has a 32-byte header, 960 PCM32 samples and padding |
| Storage | Flat video extent followed by audio extent; 24-bit precision carried in PCM32 |

The writer validates the qualified access-unit structure and fixed frame size throughout wrapping. Native video streams directly from FFmpeg into a seekable cached clip in one source pass, while PCM is spooled to a temporary WAV and then packed into AUK records. The writer finalizes XML using the actual frame count and computes separate header/payload SHA-256 digests. Copying validates those digests from the local read stream. Managed binary buffers stay below 8 MiB per native worker. Inspection is reused. Normalization retains the qualified elementary-video/WAV path on C: and deletes essence immediately after wrapping. Native wrapping avoids video encoding, but extraction, wrapping and delivery still consume storage bandwidth. Proxy decoder and encoder thread limits are both applied. Throughput equivalence to Tria Importer requires measurement on the target RAID/network.

The independent reader supports this flat layout for validation and recovery. Sparse, externally referenced, virtual and unsupported edited/trimmed layouts are rejected. This is a qualified format implementation rather than a decoder for every Abekas variant.

Optional normalization uses FFmpeg `libx264` AVC-Intra class 100 and verifies fixed access units before publication. Defaults are 1080p50, aspect-preserving scaling with padding, square pixels and 48 kHz audio. Preserve ordered channels without automatic downmixing. HDR/wide-gamut conversions and unknown/excess audio channel counts fail explicitly; supported interlaced SDR inputs are deinterlaced. Normalization is disabled by default.

## Broader SDR ingest (0.8.0)

Inspection persists a preparation plan containing the video stream/action, ordered audio streams, conversion requirements, timecode resolution and warnings. Native compatibility is separate from conversion eligibility: unusual codecs, dimensions, interlacing, sample rates or audio-stream counts do not by themselves prevent supported conversion. FFmpeg decoder failures remain explicit per-file errors. The target stays AVC-Intra 100/1080p50 with eight-channel 48 kHz AUK audio; every generated access unit and final audio/video extent is still validated.

With **Allow incoming media transcode** enabled, decodable SDR inputs such as XDCAM HD422 MPEG-2 are deinterlaced at field rate, converted to 50 fps, scaled to square pixels while preserving display aspect with padding, and encoded to the qualified target. SDR matrix/primaries/transfer/range conversion produces BT.709 limited-range video; untagged HD assumes BT.709 and untagged SD assumes BT.601, with a warning. HDR/wide-gamut and ambiguous multiple-video inputs remain unsupported. Missing frame-rate metadata can use decoded timestamps for conversion when duration is bounded; a reliable duration up to 24 hours is required for cache capacity accounting.

Audio streams are ordered by container index, with decoded channels within each stream kept in order. Eight mono tracks become channels 1–8; stereo/multichannel combinations use the same rule, never speaker-layout guesses, mixing, downmixing or dropping excess channels. Unused channels and absent audio are silent. Compatible 48 kHz PCM16/24 repacking stays native. Audio requiring decoding/resampling or timeline repair needs incoming transcoding enabled; qualified video can still be copied without re-encoding, using the transcode worker and Transcoded outcome. Audio conversion aligns each stream to the video origin, fills its own gaps and trims to the actual output frame count before joining. Proxy channel selection addresses the same eight logical channels and continues to read the Finished source independently of the temporary clip.

Reliable timecode, including valid zero, is preserved using its actual base. Standard 29.97/59.94 drop-frame values convert to the nearest 50 fps frame. Missing metadata uses zero and appends **/ Missing TC!** after duration. Invalid, ambiguous or uninterpretable metadata uses zero and appends **/ Corrupted TC!**. Details appear in the format tooltip, job detail and once in the Status log as warnings. They do not create an import failure or alter OGP acceptance. The read-only job detail adds `preparation`; existing HTTP fields and INI keys remain. Preparation and warning data survive restart. Completed Failed jobs and successful/failed destination attempts are not automatically retried.

## Source-owned retention

There is **no 72-hour expiry or 02:00 purge timer**. EditShare owns the nightly archive action; Media Taxi follows actual folder membership.

| Source location | Behavior |
|---|---|
| Watch | Waiting, processing or visibly unresolved |
| Finished | Retain proxy and current destination availability; delivery clip already released |
| Failed | Retain failed entry while source exists |
| Duplicates | Retain yellow duplicate receipt while its quarantined source exists; no media ownership |
| Absent from tracked source locations | Retire after two successful relevant complete scans separated by the reconciliation interval |

Source roots are scanned at the top level. Finished/Failed may be separate children of Watch and are excluded from incoming discovery. Temporary names and reparse points are excluded. A disconnected root, failed enumeration or unknown storage state pauses absence confirmation and cleanup; it never means an empty folder.

Confirmed removal cancels active conversion/proxy work, closes owned handles, removes owned local `.clip`, MP4 and temporary artifacts, and drops the detail row. It never deletes completed Tria files or archived sources. Ownership and source generations protect today's same-named output from yesterday's delayed cleanup. Locked artifacts appear as Cleanup pending in `/admin` and are revisited during housekeeping. Startup observations do not confer ownership of unknown local artifacts.

Moving a processed or rejected MXF back from Finished/Failed into Watch is an intentional **new arrival**, even when its size and timestamps are unchanged. The previous source generation must first be confirmed absent; its successfully deleted local outputs then release their name reservations. Normal filename-conflict protection still applies to existing Finished sources, proxies and Tria clips. Moving a file back does not authorize overwriting an existing server clip.

Destination partial cleanup uses the **persisted original temporary path** and its exact `<clip>.clip.<job-id>.partial` name. Changing a destination folder does not redirect cleanup to the new folder. A deleted parent folder is confirmed through an accessible ancestor; an unavailable drive/share remains Unknown. Completed server files, foreign scratch names and links are retained. One outstanding background metadata/deletion task handles remote retirement work, so blocked SMB calls cannot multiply or hold the ingest scheduler. After verified local cleanup, remote cleanup warnings retain their diagnostic record without reserving local output names or cache capacity. Restart resumes this state without resetting SQLite.

**Do not rebuild the database on every restart.** Watch/Finished/Failed scans and OGP describe current presence; they cannot reconstruct source generations, ownership of proxies/partials, interrupted publication, completed one-time delivery attempts, or rolling counters. SQLite retains those facts while scans reconcile them. Unknown pre-existing proxies are not adopted or deleted merely because their names match.

## Dashboard and OGP availability

The Activity page uses AMP Controller's charcoal/Segoe UI language, approved animated wordmark and pinned header/footer. One unpaginated list includes tracked sources, sorted newest arrival first; inventory/progress updates do not change arrival ordering. Active/Older tabs, search, refresh controls, statistics cards and the clip-details dialog have been removed.

The bottom-right triangle on **Activity** opens **OK / Errors / Warnings** checkbox filters; the main Activity link retains normal navigation and does not reset filters. All are checked by default. Selections combine with OR; rows have one derived category with precedence Errors > Warnings > OK. Errors are actual red failures; Warnings include Duplicate, Transcoding/Transcoded, Existed, meaningful media warnings and unavailable/removed inventory. Ordinary waiting, probing, copying and proxy progress are OK activity, including yellow Copying boxes. Filtering uses semantic outcomes rather than colors, so green **OK / Existed** is a Warning.

Browser-local selections survive reload/navigation, with a safe all-visible fallback if storage is unavailable/corrupt. Filtering renders the cached snapshot immediately; SSE keeps hidden jobs current. All unchecked shows **No categories selected**; an empty selection result shows **No matching activity**. Footer statistics/errors remain global. Any active filter gently pulses the whole Activity control between green and dark over three seconds, including on hosts with disabled visual effects. The menu supports keyboard operation, Escape and outside-click dismissal; fixed header/table geometry and scrolling remain stable.

The table fills the available horizontal width. Rows are fixed at **42 px** and status boxes at **128 x 30 px**. Date stays 176 px; Processing, Proxy and each enabled destination stay 144 px. Clip Name and Clip Format share the remaining width equally, with a minimum of 360 px each. Column geometry depends on viewport width and configured destinations, never content. Up to four destinations use their configured names. Long content is ellipsized, with full text available on hover. Table headings stay visible while rows scroll; viewports narrower than the combined minimum widths scroll horizontally. Updates preserve row identity, focus and the current scroll anchor.

Clip Format presents stored original-source metadata compactly, for example **MXF/ Intra 1920x1080 50fps / 2ch / Dur: 1:31**. Duration is whole minutes:seconds, truncated to whole seconds, with two second digits and minutes continuing beyond 59. The full probe summary remains available on hover; no additional media probing is launched for display. Source format labels do not determine native compatibility.

Each box contains one visible text line with left-to-right background progress:

| Box | Status and color |
|---|---|
| Processing | Detected during the copy-stability wait; Pending while queued; Probing during inspection. These are neutral without growing fill. Native grows green and stays Native/full green after wrapping. Transcoding grows yellow and finishes as Transcoded/full yellow. Failed/Blocked is solid red. |
| Proxy | Pending/Queued/Untracked neutral; Working grows green; Ready full green; Failed red. Terminal input rejection makes work that cannot start neutral Skipped. |
| Destination | Pending neutral; Copying grows yellow from bytes written. It stays full yellow/Copying after publication until fresh OGP confirms green OK. Existing-name outcomes show green OK / Existed after fresh OGP. Genuine copy failures remain red. Unattempted stages after terminal input rejection show neutral Skipped; duplicate receipts show neutral —. |

Processing, proxy and destination outcomes are independent. A failed proxy or destination does not repaint a completed native wrap as a processing failure. Later Removed/Missing/Unknown states retain their meaning below. No resend or retry is added.

Skipped is a read-only presentation of a stage that cannot run after terminal input failure, with the processing explanation available on hover/focus. It does not change persisted copy/proxy outcomes, queue admission or failure counters. Genuine stability/cache/worker waits and recoverable archive-move waits remain pending; already completed, failed or running stages retain their real status. The job API exposes `downstreamSkipReason` and destination `skipReason` alongside existing fields.

Full clip errors appear in custom hover/focus tooltips, fetched from the read-only detail endpoint on demand. Long diagnostics are scrollable/selectable within the viewport; Escape dismisses them. Detailed errors retain the existing 64 KiB cap and never expand a row. The footer shows system/update problems with full messages on hover and compact 24-hour Imported, Native, Transcoded and Proxies counters. The former Live indicator only described the browser's SSE connection; connection problems now appear in the footer. System uses the shared shell and palette with the simplified health view described below.

Availability is separate from historical copy outcomes:

| Availability | Meaning |
|---|---|
| OK | Name present in fresh complete inventory |
| Missing | Absent and never observed online for this job |
| Removed | Previously online, now absent from fresh complete inventory |
| Unknown | Inventory unavailable, incomplete or stale |

Removed is expected after operators clear Tria. Manual copying can make the status OK again; Media Taxi sends no media in response. Protected banners/openers and unrelated server files are never modified or deleted.

The independent OGP client ports the existing tested AMP Controller handshake, netstring framing, compressed JSON, complete `explorer.raw_clip_list` parsing, reconnect and stale-data rules. Requests are read-only inventory operations. Configure the logical inventory folder to match the destination. Existing Finished files discovered at startup are compared by name only: no rewrap, resend, overwrite or historical import statistics.

`/admin` shows version/uptime, Workers, 7-day Statistics, Tria connections, Folder access, Cleanup pending and Current errors. Internal Work/State folder rows and the former readiness badge, Diagnostics, Temporary cache, Media tools and Source blockers panels are hidden. The footer retains notifications and 24-hour counters. Backend readiness, tool checks, cache accounting and diagnostics remain available through `/api/system`, health endpoints and logs. An offline destination or OGP connection does not stop attempts to other destinations. Missing required source/local-output folders or media tools pause new processing.

Workers shows four fixed-height segmented meters: **Native, Transcode, Proxy, Copy**. Each cell represents one configured worker; occupied cells fill from the left, all using the meter's load color: **up to 50% green, above 50% through 80% yellow, above 80% red**. Idle cells stay dark. For four workers, two occupied cells are green, three yellow and four red. Red represents slot saturation. Tooltips/focus expose active/configured counts; a single configured active worker is 100% occupied. Copy uses the global worker limit; per-destination limits continue to apply independently. Meters support 1–64 cells and preserve keyboard focus during live updates.

**Waiting: N** beneath each meter counts queued operations separately from occupied slots. Native includes admitted probe/native waiters; Transcode includes incoming normalization waiters; Proxy includes eligible queued work deferred by Hi-Res priority; Copy includes each destination transfer awaiting either destination/global capacity, counted once across both limits. Stabilization, storage/cache waits, completed/failed/Skipped work, duplicates and dormant cleanup do not become worker-capacity waiters. Existing Activity/health explanations cover those waits. The aggregate queued caption and Current stages rendering are removed; their API fields remain available.

The statistics table has an operation-label column and seven equal date columns, **today first**, in the configured application time zone. Native/Transcoded count successful wrapping, Proxies successful proxy completion, and Copies successful transfers **per destination**. Existing-name outcomes, manual copies and inventory refreshes do not create copy counts. Errors count terminal ingest failures, terminal proxy failures and each failed destination attempt once. Aggregate all-destinations-failed reporting does not count those errors twice. Repeated health checks/logs, temporary waits, Duplicate/Existing warnings and expected Removed availability do not add errors. The bold **Total** row sums all five operation rows; one native wrap + one proxy + two server copies totals four operations.

Daily tracking starts when this version first opens the state directory. Previously pruned seven-day/per-destination history is not reconstructed. Dates before tracking began show **—**; fully tracked empty days show **0**, and the initial partial day is identified by the **Statistics since ...** note. That start survives restart/update. Source retirement and nightly folder cleanup do not erase these anonymous statistics. Calendar/DST boundaries use the application's time zone; the existing footer remains a separate rolling 24-hour view.

System refreshes use coalesced SSE-triggered snapshots, at most once per second with one snapshot in flight, a ten-second request deadline, and a ten-second fallback for idle midnight rollover. Daily fetch failures retain the last table and appear in the existing footer while other health data can still update. Leaving the page cancels outstanding refresh work. Only System requests daily statistics. Disabled/removed cleanup notices are hidden from routine display while exact internal receipts and API diagnostics remain; actionable enabled-destination cleanup errors remain visible.

## Read-only HTTP interfaces

| Path | Response |
|---|---|
| `/` | Activity dashboard |
| `/admin` | System dashboard |
| `/api/jobs?view=all` | All tracked sources, ordered by original arrival; active/older filter views also remain available |
| `/api/jobs/{id}` | Read-only source/stage/wait/timing/diagnostic details, including destination diagnostics for tooltips; 404 after retirement |
| `/api/events` | SSE revision notifications and heartbeat; reconnect reloads a snapshot |
| `/api/system` | Folders, workers, media tools, servers, errors and readiness |
| `/api/statistics` | Rolling 24-hour counters |
| `/api/statistics/daily` | Seven calendar days, tracking start/coverage and per-operation totals in the application time zone |
| `/api/ui` | Running public animation settings only; no paths, credentials or editing commands |
| `/health/live` | Process is serving HTTP |
| `/health/ready` | 200 when processing prerequisites are healthy, otherwise 503 |

Proxies are **folder-only**. MP4 serving, Octopus registration, MOS messages, configuration editing and operational command endpoints are outside this release.

## Configuration reference

`media-taxi.example.ini` is the complete commented template. Copy to `media-taxi.ini`; use `--config PATH` for another location. All relative paths resolve against the INI directory. Save through Settings or edit the INI, then explicitly restart to apply. Booleans are `true`/`false`. Local output roots must not overlap one another, destinations or source roots.

| Section / keys | Valid values, units and defaults |
|---|---|
| `folders`: `watch`, `finished`, `failed` | Required existing distinct source roots. Finished/Failed may be children of Watch, not ancestors of it or each other. |
| `folders`: `proxy`, `work`, `duplicates` | Proxy may be a strict child of Watch. Duplicates defaults to Watch/`Duplicates` and may also be a strict child. Neither may equal Watch or overlap other source/output roots. INI-only temporary work defaults to **runtime/work**, beside the INI. The obsolete `abekas` setting is ignored with a warning. |
| `cache`: `max_gib`, `min_free_gib` | Peak reservations **64 GiB** (0.1..86400); free disk reserve **32 GiB** (integer 0..65536). No spill to D:. |
| `proxy`: `defer_while_hires_busy` | **true** (default) or false. Defer only new proxy starts; never suspend a running encoder. |
| `folders`: `state` | INI-only local SQLite and single-instance lock directory; defaults to **runtime/state**, beside the INI, never a network share. |
| `destinations:ID`: `enabled`, `name`, `path`, `host`, `port`, `inventory_folder` | At most four configured destinations including disabled entries; one to four enabled. IDs are stable internal keys, automatically generated by the GUI. Display name, share and Tria OGP host. Port 1..65535, default 5254; folder default `IMPORTS`. |
| `workers`: `native`, `normalize`, `proxy`, `copy` | Independent limits 1..64; defaults **1, 1, 1, 4**. Proxies and destination copies do not hold native/normalization slots. |
| `workers`: `copies_per_destination` | 1..64, default **1**; keep 1 for initial qualification. |
| `media`: `ffmpeg`, `ffprobe` | Defaults `tools/ffmpeg.exe`, `tools/ffprobe.exe`; qualified executable paths. |
| `media`: `allow_normalization` | Default **false**. True permits supported incompatible inputs. Target fixed to qualified native format. |
| `media`: `threads`, `timeout_seconds` | Video threads per transcode 1..256, default **4**, exposed under Workers; applies to incoming video encodes and proxy decoding/encoding, not a total CPU cap. INI-only process timeout 10..86400 seconds, default **3600**. |
| `timing`: `stability_seconds`, `reconcile_seconds` | 0.1..86400 seconds; defaults **10**, **10**. Deny-write protection supplements size/mtime checks. |
| `timing`: `recovery_check_seconds` | INI-only integer **1–60** seconds, default **2**. Faster reconciliation/access retries while required folders are unavailable; healthy checks retain their normal cadence. |
| `timing`: `inventory_poll_seconds`, `inventory_timeout_seconds`, `reconnect_seconds` | 0.1..86400 seconds; defaults **30**, **5**, **5**. |
| `proxy`: `codec` | **h264** or `h265`; qualify H.265 in the external preview player. |
| `proxy`: `width`, `height`, `fps` | Even width 2..3840 and height 2..2160; fps 1..50. Defaults **640×360, 50**. |
| `proxy`: `rate_control`, `video_bitrate`, `crf` | `bitrate` (default) or `crf`. Default **1200k** bits/sec or CRF **26** (0..51). Positive bitrates allow `k`/`M` suffixes. |
| `proxy`: `preset` | ultrafast, superfast, veryfast, faster, **fast**, medium, slow, slower, veryslow. |
| `proxy`: `audio_bitrate`, `channels` | AAC **128k**. One or two distinct one-based indexes 1..8, default **1,2**; no automatic downmix. |
| `web`: `listen`, `time_zone` | HTTP address/port, no subpath; default **http://0.0.0.0:8080**. Time zone **Asia/Jerusalem**. |
| `timing`: `source_scan_timeout_seconds`, `health_check_timeout_seconds` | Integer 1..300 seconds; defaults **30**, **10**. Results are judged by actual completion time, not when polled. One outstanding OS operation per component. |
| `timing`: `health_check_interval_seconds` | Integer 5..3600 seconds; default **60**. Write/delete probes run at startup and this interval, separate from read-only source enumeration. |
| `timing`: `stalled_source_warning_seconds` | Integer 1..86400 seconds; default **300**. Warning only: no quarantine deadline, timed proxy override or resend. |
| `logging`: `level` | Trace, Debug, **Information**, Warning, Error, Critical or None; controls diagnostic file output; the GUI operational feed always includes transitions and errors. |
| `logging`: `file_enabled`, `directory`, `max_files`, `max_mib` | **true**, **runtime/logs**, **5** files (1..20), **10 MiB** per file (1..100). Relative to INI. Bounded asynchronous local logs; no external alerts. |

`--validate-config` checks syntax, ranges and folder relationships, not credentials or live access. `/admin` provides live checks. UNC shares use the Windows account's credentials; mapped drives depend on its session.

## Source waits, diagnostics and durability

Sharing violations remain Waiting for copy with a producer-lock reason. Permission, storage and network access failures show Source blocked and the time waiting began. Ordinary reconciliation rechecks readiness; it does not repeat a completed conversion. After the configured stalled-source interval, the dashboard and /admin flag the wait. Native PCM matching remains exact: a mismatch reports expected samples, actual samples and the sample delta without padding/trimming native audio.

Strict high-resolution priority remains enabled by default. A nonterminal Watch job waiting for stability, an unlock or cache space can defer new proxies indefinitely; the source blocker and wait age are visible. A finished destination failure (including an existing target name) is terminal, releases its delivery cache and does **not** block proxies. All-copy failure still leaves the source in Finished and generates its proxy. Rejected ingest sources get no proxy and do not block proxies for other jobs. No automatic resend, completed-copy retry, proxy retry or re-sync is added.

Source enumeration is read-only. Separate write/delete probes expose their last check time; a not-yet-performed check is Unknown. A slow scan completed inside its deadline is accepted even when observed on a later poll. A timed-out or inaccessible scan cannot authorize cleanup, and a hung OS call is never replaced by more simultaneous calls. Retirement still requires two distinct successful absent scans separated by reconciliation timing.

The engine lock protects memory only. Database checkpoints are immutable batches admitted to a bounded FIFO writer and committed on a dedicated thread outside that lock; processing awaits durable acknowledgment before the next external stage. Job/statistic events remain atomic and idempotent. Persistence failure pauses new processing/publication and appears in /admin/readiness. Views read cached disk/statistics snapshots, keeping HTTP/SSE responsive during storage delays. OGP names are normalized/indexed once per inventory list, not for every job. Statistics retention writes occur in housekeeping, never in HTTP GETs.

FFmpeg progress records are excluded from diagnostic tails, including native binary streaming on stderr. Actual error records and other key=value messages remain. Summaries are limited to 1,024 characters, diagnostic tails to 64 KiB, with phase and exit code when available. Windows inherited-input children start suspended until the managed process handle is attached, preserving immediate-exit diagnostics. The handle allowlist, seeking and delete-sharing behavior are retained.

File logging uses a bounded queue and rotation alongside the GUI operational journal; encoder progress is not logged per frame. A full queue or unavailable log directory does not stop ingest. The system API and logs retain log errors/dropped messages, checkpoint health, scan freshness and source blockers. Keep logs local on C:, away from source/output media folders. Configuration rejects log directories overlapping source, proxy, cache or destination roots. Unknown files inside a cache job directory are retained as Cleanup pending; there is no legacy-directory sweep.

## Recovery and statistics

SQLite stores cache lifecycle/ownership/reservations, independent high-resolution phase, expected frame count, header/payload integrity, source generations, immutable arrivals, stages, artifact ownership/hashes, copy outcomes, inventory observations and anonymous events. It is restart state, not a long-term catalogue. Keep it with its corresponding configured folders.

Startup reconciles sources before resuming interrupted work. Reuse owned cached artifacts for unfinished initial deliveries and successful stages only when their media/source-generation association is verified. A released delivery cache is normal; proxies resume from Finished independently. An unexpectedly lost cache is regenerated only if an unfinished initial delivery needs it. Previously completed successful and failed attempts are never repeated. Reconcile interrupted publication through the persisted attempt, expected byte length and independent fresh OGP presence; never repeat a completed failed destination attempt. Tria may rewrite XML when indexing, so no remote media or header readback is used. Removed sources do not resume publication. A source moved during a multi-folder scan does not create a phantom incoming job.

Media generation combines Windows volume/file identity with size and creation/write timestamps. Probe/wrap readers deny conflicting writes/deletes. After those readers close, archival reopens and verifies the same file, holding a short move lease through durable intent, handle-based rename, verification and durable completion. The same contract protects Failed and Duplicates routing. Same-volume moves add no media-copy/hash pass. Cross-volume movement copies from the verified handle into an exact job-owned partial, verifies its hash, records target identity, publishes without overwrite and deletes only the verified source handle. Interrupted moves cannot adopt an unrelated same-sized target.

A replacement present before the move lease stops the old generation and its cache publication, while normal discovery handles the new arrival. Mutation during the short commit interval receives a sharing violation. Destination publication requires the verified archive/media association; proxies validate their actual inherited input handle before using saved inspection metadata. These checks do not hold a delete-blocking archive lease throughout delivery or proxy encoding.

SQLite is retained on upgrade; it is never rebuilt from folders. An interrupted cache without a proven media/source identity is stopped explicitly for operator reimport, preserving its source and completed destination outcomes. Do not automatically repair old mixed-generation results or replay deliveries. Windows storage must support reliable file identity, sharing and handle-based movement; unsupported capabilities fail safely. Local NTFS is covered by sandbox regressions. During the authorized 2026-12-04 production maintenance, an isolated scratch probe on the configured EditShare provider passed file identity, read protection, protected rename, payload and delete-sharing/seek checks using the published 1.0.9 library. Other providers and before-login service access still require their own acceptance.

Slow destination-health probes do not block new source discovery, and unavailable shares do not spawn endless overlapping probes. Housekeeping revisits pending artifact deletion and unresolved source movement; it does not repeat encoding/delivery for terminal failures.

Remote partial cleanup checks the currently enabled destination ID before authentication, metadata or deletion. Disabled/removed destinations and changed server/share endpoints retain dormant receipts with their exact historical path. They make no network calls, hold no worker slots/local output-name claims, and do not appear as active Cleanup pending errors. `/api/system.cleanupDeferred` retains all informational reasons; `cleanupDeferredVisible` restricts routine display to currently enabled destinations. Transitions are logged once. Saving settings applies this policy after Restart.

Enabled cleanup authenticates with current destination credentials before checking the exact owned partial. A same-share folder change permits cleanup of that old exact path; a server/share change defers it. Success acknowledges only that receipt/path, preserving other failed or disabled receipts across restart. Re-enabling a matching endpoint resumes bounded partial housekeeping, never delivery. Completed destination clips and foreign files remain protected. Enabled access failures stay visible as genuine Cleanup pending errors.

Rolling 24-hour events contain no filenames and survive detail cleanup:

- **Processed / native / transcoded:** first successful local wrapping per job.
- **Imported / native / transcoded:** first successful Media Taxi destination delivery. Four successful destinations still count as one import.
- **Processing failures:** terminal processing errors, including proxy failure after archive.
- **Delivery failures:** all initial destination attempts failed.
- **Proxy completions:** first successful proxy per job.

Events are retained for today and the preceding six calendar days independently of folder cleanup; the established endpoint/footer still query only the last 24 hours. Daily operation events have separate stable generation/stage/destination identities and are saved atomically with their job checkpoint. This prevents duplicate counts after restart or repeated observation without changing the unique Imported counter. Startup observations and manual copies do not invent events. Per-destination dashboard outcomes still show partial failures. `/api/system.workerLoad` adds active/configured/waiting per worker, preserving existing worker/stage/queue fields.

## Temporary cache and proxy recovery

Cache files live in state-specific, per-job directories with generation ownership markers. An exclusive root lock prevents two applications with different state directories from sharing a cache concurrently. Reserve estimated peak clip + PCM bytes before processing, plus elementary video for normalization. Free-space calculations include other jobs' unwritten reservations. A job larger than the quota fails clearly; temporary pressure leaves it Pending with a cache-wait reason. A processing guard cancels malformed inputs that exceed the reservation or disk reserve. Locked cleanup retains its reservation and appears in /admin until ordinary housekeeping succeeds. Output-name claims survive cache deletion until source retirement.

Each job releases essence after wrapping and its delivery clip after all its destination attempts terminate. Deferred proxies hold neither. Failed sources keep their failed entry while present; completed originals remain in Finished even after total delivery failure. Actual source disappearance still requires two complete healthy scans before retirement and MP4 cleanup.

Proxies use the Finished source and saved probing/normalization decisions, explicit ordered channel selection and silent padding. On Windows FFmpeg receives a synchronous, seekable source handle with read/delete sharing through an explicit child handle allowlist; another MXF copy is unnecessary. EditShare can rename/delete the source while encoding. Confirmed source retirement cancels the process and removes owned output. FFmpeg must support the [handle: input protocol](https://ffmpeg.org/ffmpeg-protocols.html#handle); /admin reports a missing capability as a processing prerequisite error.

API additions retain existing fields: jobs include hiresPhase, cacheWaitReason, proxyDeferralReason and cacheState; /api/system includes cache path, usageBytes, reservedBytes, quotaBytes, freeBytes and minimumFreeBytes. Done outcomes and destination availability remain independent of proxy deferral. Cache release does not reset immutable arrivals or rolling anonymous statistics.

C: and D: are separate virtual disks on the PERC controller; their physical drive groups are not established. Performance benefit must be measured on this host. Moving temporary writes off D: and deferring new proxies reduce contention without assuming a guaranteed speed multiplier.

## Delivery investigation — 2026-11-27

A current-format 59.1-second clip is **1,779,273,728 bytes**. A 335 MB/s full-file transfer would take about 5.3 seconds, before additional work. The original delivery loop did a local read, redundant whole-file plus payload hashing, and one awaited network write in sequence for every MiB.

Scratch-file transfers used the same source and Tria share, without wrapping/proxy activity during timing or historical-version binaries:

| Copy method | Total time | Average throughput |
|---|---:|---:|
| Original serialized loop with duplicate digest work | 18.13 s | 98 MB/s |
| Serialized loop calculating only the required digests | 12.32 s | 144 MB/s |
| Bounded overlapping pipeline, required digests retained | **6.70 s** | **266 MB/s** |
| Shipping pipeline verification repeat | **6.80 s** | **262 MB/s** |

An instrumented serialized copy spent 1.12 s reading, 9.65 s hashing, 6.73 s awaiting writes and 0.004 s flushing. Single-digest hashing took 4.86 s. The pipeline overlaps those stages and holds at most 3 MiB per active destination copy. Full-file hashing is used for a current restart checkpoint without split digests; it is never also calculated alongside the split payload digest. Cancellation/read/write/hash failure stops both pipeline workers, retains no final filename and follows the existing single-attempt policy. No destination media/header is read back.

Removing write-through and keeping a final flush measured 6.78 s versus 6.80 s with write-through, so the shipping path retains write-through. An isolated Windows CopyFileEx copy completed in 2.38 s from C: and 3.96 s from D:, including its final flush, without application payload hashing. That is a transfer-engine reference with different verification, not equivalent verified-delivery timing. Later trials had warm OS/controller caches. Local C:/D: reads measured 505/426 MB/s without hashes; two SHA-256 passes reduced throughput to about 172/173 MB/s. These measurements identify redundant CPU work and serialized I/O as the practical bottleneck; they do not establish a fixed cold-disk speed or guaranteed sustained network rate.

Only uniquely owned remote `.partial` scratch files were created and removed. No completed Tria clips were modified, no playback command was sent and no older Taxi executable was used. Investigation source/cache files were removed afterward. Wrapping/proxy/inventory behavior remains independently tested.

## Build, tests and packaging

The 1.0.9 generation/cleanup suites use isolated temporary roots. Set `TEMP` and `TMP` to a dedicated local sandbox before running tests on a production host. `MEDIATAXI_EVIDENCE` optionally retains generation hashes/UUID/audio assertions. The opt-in twenty-file test additionally requires `MEDIATAXI_EXAMPLES` and qualified FFmpeg variables; it copies exactly twenty top-level MXFs into a new run, targets local storage and loopback simulated OGP, and preserves original fixtures. No service-control or EditShare/Tria access is part of that test. It requires enough free capacity for sources, local target clips and proxies; it is a correctness regression, not a network throughput benchmark.

Stack: .NET 10 Windows Forms desktop entry point and reusable runtime library, Generic Host, ASP.NET Core/Kestrel, Microsoft.Data.Sqlite, external FFmpeg/ffprobe, plain HTML/CSS/JavaScript and SSE. Responsibilities are isolated:

| Source directory | Responsibility |
|---|---|
| `src/MediaTaxi.Desktop` | Native window, settings controls, tray/activation and local administration |
| `Hosting`, `Diagnostics` | Shared runtime lifecycle, bounded operational journal and file logging |
| `Configuration`, `Domain` | INI validation, job state and read-only view contracts |
| `Storage` | SQLite, complete source snapshots and verified file operations |
| `Media` | Bounded child processes, probing, normalization, writer/reader and proxies |
| `Engine` | Stage orchestration, workers, recovery and lifecycle ownership |
| `Inventory` | OGP protocol and complete inventory state |
| `Web`, `wwwroot` | Read-only endpoints, SSE and dashboards |
| `tests/MediaTaxi.Tests` | xUnit unit, filesystem, process, HTTP and media integration tests |

Use the SDK pinned in `global.json`:

```powershell
dotnet restore MediaTaxi.sln
dotnet build MediaTaxi.sln -c Release --no-restore
$env:MEDIATAXI_FFMPEG = 'C:\Tools\ffmpeg.exe'
$env:MEDIATAXI_FFPROBE = 'C:\Tools\ffprobe.exe'
dotnet test MediaTaxi.sln -c Release --no-restore
```

For release verification use `./scripts/Test.ps1`: it discovers `.tools/media` or accepts `-MediaToolsDirectory`, requires both tools, runs real codec tests, and executes `node --experimental-vm-modules scripts/TestDashboard.mjs`. Node is a development-test dependency only, never a runtime dependency. Windows service/GUI tests exercise pipe access rules, degraded startup, bounded-client recovery, lock release and layout. The stock Windows PowerShell Pester 3.4 suite tests real update ZIPs/files/rollback with only elevation, SCM, process coordination and HTTP mocked; run it with scripts/TestServiceDeployment.ps1. Elevated installation, service-account access, SCM Restart and an operator-controlled before-login reboot still require on-machine acceptance. Direct `dotnet test` skips codec cases without the environment variables. Production media is absent from Git; `MEDIATAXI_PRODUCTION_MEDIA` optionally points to local fixtures for parity qualification. Synthetic tests verify native wrapping/extraction, exact PCM/channel packing, timecode, duration/final frame, normalization, H.264/H.265 MP4s and ownership tags. Filesystem/protocol tests cover growing copies, duplicates, conflicts, source moves, all/partial/no delivery, storage outages, cancellation, locked cleanup, safe name reuse, restart, OGP framing/staleness and HTTP/SSE. A 50-file burst and simulated 500-clip day exercise the real engine, SQLite and filesystem with fake media processing; these prove orchestration correctness, not encoder/network throughput.

```powershell
.\scripts\Publish.ps1 -MediaToolsDirectory 'C:\Tools\QualifiedFFmpeg'
```

Publish uses `.tools/dotnet` when present, otherwise `dotnet` from PATH. It stages a clean self-contained `win-x64` build under `.tools/publish-stage/`, then updates **`artifacts/media-taxi-current/`** in place. Its private INI and `runtime/state` remain at the same paths across iterations. Use **`state = runtime/state`**; qualified FFmpeg/ffprobe live in `tools/` beside the executable. Watch/Finished/Failed/proxy retain their configured real locations. Internal cache and state use work = runtime/work and state = runtime/state, on C: beside the stable deployment. Drain active work and cache cleanup before changing the work root; released cache paths are no longer owned and are never swept. Paths must never depend on another version's artifact folder.

The ZIP is always **`artifacts/media-taxi-current.zip`**, created from the clean staging tree with generic settings before private settings/runtime data are involved. It contains native SQLite, assets, README, VERSION, commented INI and the FFmpeg pair/licenses when supplied. The Windows GUI package includes the .NET/Windows Desktop/ASP.NET runtimes and requires no installed .NET runtime or Python. A program-file manifest allows removal of superseded owned binaries while preserving configuration/state. Publishing requires the GUI, service process and state/cache locks to be released. It validates the active INI, replaces the current ZIP, then removes all other generated children of this application's artifacts directory after absolute path/link checks. Current data/settings must be independent of those old directories first.

Media Taxi entered **production on 2026-12-01**. Source/build work occurs independently of the installed Program Files/ProgramData runtime. Use separate development INI, SQLite, cache, logs, input/output folders and localhost ports; never run a test GUI's service controls against production. Heavy tests share host CPU/disk, so schedule them appropriately. `MEDIATAXI_SANDBOX` plus the FFmpeg/ffprobe test variables enable the opt-in four-MXF acceptance fixture: it copies top-level fixtures into a unique sandbox run, uses a local target and dynamic localhost HTTP/OGP ports, and exercises real native wrapping/proxies, numbered duplicates, explicit reimport/Existed and restart without SCM operations. Original fixtures remain untouched; outputs/report remain in the sandbox for inspection.

Production updates occur only in the maintenance window. Back up stopped state/configuration and retain the authoritative ledger; never rebuild it or replay completed attempts. Rollback before replacement startup can restore old binaries. Once replacement startup is attempted, retain the new binaries/ledger on failure and apply a forward correction, rather than launching an older parser against new duplicate/Existing states. No historical runtime performance comparisons are needed.

AMP Controller remains a separate read-only reference project. Media Taxi has no sibling-source runtime dependency. Agent/rule files, prompt archives, vendor research, production media, local configuration, runtime state and artifacts stay excluded from Git. Synchronize version metadata and this README for each delivered version; keep the changelog here.

## Changelog

### 1.1.2 — 2026-12-06

- Add Open config file immediately beside Open Dashboard in the Windows Status toolbar. Reuse the selected Settings INI path and Windows file association, including service-disconnected/configuration-recovery use. Opening the file does not save or restart anything. Build and publish this version without installing it; production remains 1.1.1.

### 1.1.1 — 2026-12-04

- Remove the current-day column background from seven-day statistics. All date columns use the same background; the Total row remains bold. Validate existing frontend checks and package/configuration metadata before the authorized maintenance installation.

### 1.1.0 — 2026-12-04

- Replace worker counts/Current stages with segmented Native, Transcode, Proxy and Copy load meters using configured capacity, green/yellow/red occupancy thresholds and separate Waiting counts. Track copy waiting across destination/global limits once; include Hi-Res-deferred proxies without changing scheduler limits or priority.
- Add live seven-day calendar statistics for Native, Transcoded, Proxies, Copies, Errors and a bold arithmetic Total. Persist anonymous, idempotent per-operation events with outcome checkpoints; count each destination transfer independently while keeping rolling 24-hour Imported semantics. Preserve counts after source retirement, respect midnight/DST, and explicitly mark unavailable/partial initial history.
- Coalesce live System refreshes with one snapshot in flight, one-second throttling and periodic fallback. Retain stale values on request failure, preserve meter keyboard focus, and keep disabled-destination cleanup receipts internal/API-visible without routine dashboard notices.
- Validate daily persistence/rollback/retention, two-destination success/partial/all-failure, Existing/Duplicate/mismatch/proxy failure, semaphore cancellation/backlogs, deferred proxies, HTTP and frontend refresh/layout behavior in the isolated sandbox. Production 1.0.9 is not deployed/restarted by this release.
- Validation passed 269 core checks (four opt-in media suites skipped), 19 Windows checks, 21 mocked deployment checks and dashboard/refresh/branding suites. Browser verification covered desktop/narrow layouts, 64-cell meters, keyboard navigation, totals and clean console output on isolated loopback fixtures. No EditShare/Tria operations or large media batch were needed.

### 1.0.9 — 2026-12-02

- Protect source generation through probing, wrapping, durable archive intent, handle-based movement and commit; verify archive/cache association before publication and the inherited source handle before proxy encoding. Apply the movement contract to Failed and Duplicates, preserve replacements, and stop ambiguous interrupted caches for explicit operator reimport without resetting SQLite or replaying completed attempts.
- Show neutral Skipped with the terminal input reason for downstream stages that cannot run. Preserve real Pending, running, completed and failed outcomes, duplicate dashes, filtering and independent queues.
- Defer disabled/removed or changed-endpoint partial cleanup before any authentication/metadata access. Authenticate eligible cleanup, acknowledge each exact receipt independently, release local claims and expose dormant reasons separately from active errors. No resend/re-sync is added.
- Correct nested archive path normalization and late archive conflicts; drain cancellable local health probes on shutdown and map external build-symbol paths to the stable source prefix.
- Validation passed 251 core checks (four opt-in cases skipped), 19 Windows/GUI/symbol checks, 21 mocked deployment-script checks and the dashboard/brand suites. A separate twenty-MXF regression delivered all 18 valid native clips with fresh simulated OGP and proxies, rejected both empty inputs with Skipped, and preserved fixtures. Real shortcut/text/ZIP rejection and valid-control/restart tests passed. Production 1.0.8 remains unchanged; EditShare provider and interactive UI acceptance remain separate checks.

### 1.0.8 — 2026-12-01

- Add strict visible Duplicate quarantine by archived clip stem, stable numbered filenames and restart-safe movement, with configurable Duplicates folder and source-owned retention. Fix persistent Watch copies suppressed by archive-race safeguards. Duplicates perform no repair/conversion/delivery and do not reserve media outputs or inflate counters.
- Accept already-present destination names as a distinct Existing outcome; fresh OGP shows green OK / Existed, without overwrite or imported-count inflation. Preserve genuine failures and independent proxy handling.
- Add persistent Activity checkbox filters with semantic Errors/Warnings/OK categories, cached live rendering, accessible split navigation and a muted active-filter pulse. Support nested Proxy folders safely.
- Publish stable source-symbol paths without developer Desktop directories. Reduce expected startup/cleanup/duplicate logging noise while retaining genuine diagnostics. Protect new state from unsafe older-binary rollback after replacement startup.
- Validation passed 217 core checks (12 optional codec/vendor cases skipped), 19 Windows/GUI/symbol checks, 21 deployment-script checks and the browser logic suites. The opt-in four-MXF sandbox test passed real native/proxy delivery, numbered quarantine, explicit reimport/Existed and restart on separate localhost ports, preserving input fixtures. Production 1.0.7 remains installed and running for the later maintenance-window installation; interactive browser smoke testing remains an operator check.

### 1.0.7 — 2026-11-30

- Fix stuck retirement after a failed copy to a deleted destination and a subsequent destination-path change. Validate and clean the persisted job-specific temporary path, confirming missing folders through accessible ancestors without reading remote media or touching final clips.
- Recognize MXFs cut back from Finished/Failed into Watch as new arrivals once the previous source is absent/retiring; retain protection against stale scan entries produced by the application's own archive move.
- Persist verified local cleanup and release only that generation's name/cache ownership before remote housekeeping. Bound remote cleanup to one outstanding background task so unreachable shares cannot stall new jobs or multiply blocked calls. Preserve the ledger, statistics, one attempt per destination and no automatic resend policy.
- Add regression coverage for the four-file stuck/restart scenario, returned unchanged fingerprints, changed destinations, foreign/final file retention, and blocked remote cleanup alongside existing recovery, outage, queue and generation checks. Production database/media were not reset for verification.

### 1.0.6 — 2026-11-30

- Shorten the Windows service description to exactly `I/O Systems Media Taxi Ingest Service. Ver 1.0.6`, retaining the installed version substitution for installation and updates. No other behavior changes.
- Tests were not run, as requested by the operator.

### 1.0.5 — 2026-11-30

- Fix the invisible dashboard animation on hosts with Windows visual effects disabled: Chrome reported reduced motion, which suppressed the entire effect in 1.0.4. Run the explicitly approved occasional logo animation on visible pages without changing system preferences; retain its exact geometry, 4-second lap, 48 px tail, intensity 1 → 25 and 20-second interval.
- Add Settings → UI for animation on/off, lap duration, repeat interval, tail length and start/end intensity. Keep approved defaults, validate ranges/timing, retain INI comments and apply saved settings on Restart; read-only dashboard settings reload on reconnection.
- Set the requested two-paragraph, versioned Windows service description during installation and updates. Restore the previous description if an update rolls back, preserving the service account, permissions, startup policy, settings and job ledger.
- Verify animation with reduced motion enabled, configurable timing/intensity/on-off, settings persistence/validation, hidden-tab/page lifecycle handling, dashboard live updates, HTTP assets, Windows UI and deployment/update rollback checks. No media processing or delivery behavior changes.

### 1.0.4 — 2026-11-30

- Apply the accepted logo-only dashboard header: 23 px proportional wordmark, 6 px left padding and no additional service-name text on Activity/System.
- Add the traced-border white star/coral halo, 48 px fading tail and four-second lap. Interpolate intensity from 1 to the operator-confirmed end value 25; repeat every 20 seconds. Preserve the preview's remaining appearance and geometry without its editing controls/outline.
- Suspend browser motion for hidden tabs and reduced-motion preferences; resume correctly after page restoration. Retain static branding when scripts are unavailable. Keep all media/service/configuration behavior unchanged.
- Verify animation timing, endpoint intensity, tapered/fading tail, idle scheduling and cancellation alongside existing dashboard/live-update and HTTP checks. Package the self-contained 1.0.4 build for the existing Program Files/ProgramData deployment; retain private settings, state and credentials.

### 1.0.3 — 2026-11-30

- Apply the approved full wordmark to both web headers and README, with matching favicon, Windows footer symbol, title bar/taskbar, executable resources and notification-area tray.
- Preserve artwork bytes and transparency, fixed header/footer geometry and existing navigation/status behavior. Support high-density web images and Windows DPI changes with embedded resource ownership/disposal.
- Extend package checks and branding tests for static image responses, executable ICO frames, 100/125/150/200% footer layout and existing dashboard updates. Preserve settings, state and protected credentials; no media workflow changes or test publications.
- Add one-time Program Files/ProgramData relocation with protected credential scope transfer, preserved SQLite/logs/service account, independent bundled tools and a Start-menu shortcut. Resolve future update configuration from service registration and keep update staging/backups beside the ProgramData INI. Accept empty paths on disabled destination drafts during development publication.
- Validation covers Windows UI/resources and protected configuration relocation, HTTP image responses, dashboard rendering/live updates, and deployment/update failure safety. DPI geometry is exercised at 100/125/150/200%; it does not change the machine's Windows display settings.

### 1.0.2 — 2026-11-30

- Simplify destination credentials to Username and masked Password. Remove the Clear button and credential checkbox; all Tria UNC destinations require their saved credentials automatically.
- Preserve saved passwords when the field is blank; replace them by entering a new value and saving. Confirm that destination removal deletes its own credential only on successful Save, with rollback on save conflicts and no changes to other destinations.
- Use the operator-requested version label 1.0.2 for this release, retaining the protected-storage and service features delivered in 1.1.0.
- Validation: 178 core/configuration tests, nine Windows host/UI/credential-store tests and 11 deployment checks passed. Twelve optional codec/production-fixture cases were skipped in this UI-focused iteration; media conversion code was unchanged.
### Destination credentials — 2026-11-30 (originally labelled 1.1.0)

- Add destination-level custom SMB username and masked password controls, protected same-user Windows Credential Manager storage, explicit replacement/clear, and Save/Restart semantics. Keep passwords out of all configuration/API/log/package output.
- Authenticate service-side folder checks and first delivery through bounded deviceless SMB connections. Preserve one delivery attempt, independent OGP, and existing Windows connections. Keep credential rejection sticky until Restart to prevent account-lockout retry loops.
- Keep destination tabs compact with field help in tooltips; retain genuine overflow scrolling. Add credential-store, transaction rollback, username, cancellation, conflict and masking tests.
- Verify service-process exit by process enumeration rather than opening a synchronization handle that can be denied to the delegated operator; keep the no-overlapping-workers guard for app restarts and updates.
- Validation: 186 core/media tests, eight Windows credential/host/UI tests, 11 deployment checks and both dashboard checks passed. Two optional production-fixture tests skipped. No test credentials or media were sent to Tria; the operator enters the actual password locally after deployment.

### 1.0.1 — 2026-11-30

- Fix Windows PowerShell 5.1 `-File` startup: resolve the default installation folder in the script body, after `$PSScriptRoot` is initialized, for installation and updates. Explicit target folders are preserved.
- Document process-only execution-policy launch commands. Add subprocess checks launched from System32 without an explicit installation folder, alongside the update safety suite. Service registration/credentials remain operator-controlled; ingest behavior is unchanged.
- Validation: all 11 deployment/entrypoint checks and six Windows host/UI tests passed; the Release solution build completed without warnings. Full elevated installation still requires the operator's local credentials.

### 1.0.0 — 2026-11-29

- Separate the automatic Windows service from its local Status/Settings client; ingest/dashboard continue before login and after GUI exit. Local management uses an access-controlled bounded pipe; service Restart stays in the app.
- Add explicit installation, manifest-verified update/rollback and registration-only uninstall scripts. Preserve private INI, runtime state, existing delivery outcomes and media. Updates retain service registration and account.
- Retry required-folder recovery every two seconds while retaining normal healthy polling, fresh access verification, bounded outstanding OS calls and safe source retention. Recreate failed watchers after access returns.
- Replace destination removal buttons with confirmed tab-header × / Ctrl+Delete; remove redundant destination scrolling and compact Workers layout while preserving overflow access.
- Before-login/reboot and elevated SCM/account-permission acceptance require a local operator; do not infer them from isolated host tests. No automatic resend/re-sync or EditShare connection management was added.
- Validation: 181 core/media tests and six Windows host/client/layout tests passed, plus seven update safety tests and dashboard checks. Two optional production-fixture tests were skipped. The packaged isolated host completed synthetic conversion, local delivery, proxy and cache release; GUI exit/update coordination left the host running. Deployment tests simulate SCM/elevation; real installation and before-login acceptance remain pending operator credentials/elevation.

### 0.8.0 — 2026-11-29

- Separate native compatibility from conversion eligibility; support XDCAM and other decodable SDR sources with explicit persisted preparation decisions.
- Share ordered audio mapping across wrapping, conversion and proxies; support up to eight total channels across mono/stereo/multichannel streams, with independent timeline alignment.
- Preserve qualified compressed video during audio-only conversion; reserve encoded-video cache space only when needed.
- Add nonfatal Missing TC!/Corrupted TC! labels, structured warnings and standard drop-frame conversion; retain valid-zero and production MXF timecode handling.
- Correct anamorphic framing and SDR color conversion; retain strict output validation, single destination attempts and OGP-only acceptance.
- Qualification: the actual 31.04-second XDCAM produced 1,552 fully decodable frames, eight sample-exact PCM channels and a proxy, with the source hash unchanged. The final regression suite passed 172 cases (the already-qualified XDCAM case and an optional legacy-fixture case skipped); the actual XDCAM qualification also passed separately. No live Tria publications or playback were used.

### 0.7.0 — 2026-11-29

- Simplify desktop Settings into six operator categories with capitalized captions, compact labels, worker explanations, incoming-transcode enablement and video threads under Workers. Preserve hidden INI settings and comments.
- Replace destination ID entry and stacked groups with up to four horizontal named tabs, automatic stable IDs and Add Destination below the tabs.
- Group Save, Reload, Restart and Exit in the shared bottom bar; show runtime uptime and a gently pulsing saved-settings restart notice.
- Put Workers/Current stages first on System, hide internal folder rows and remove technical panels/readiness badge while retaining diagnostic APIs and health checks.
- Default internal work/state to runtime/work and runtime/state. Release obsolete cache path ownership durably so completed jobs can retire safely after a work-root change without revisiting old files or repeating delivery.
- Validation: 157 automated tests passed; one optional production-fixture case skipped. The 500-entry Activity and simplified System dashboard checks passed. Isolated Windows GUI checks cover compact fields, automatic destination tabs/limit, saved restart notice and draft Reload. No live Tria publications or playback.

### 0.6.0 — 2026-11-29

- Replace the console entry point with an independent native Windows Forms window, Status/Settings tabs, tray hiding/restoration, explicit Exit and same-INI activation without a second engine. Keep the web dashboards read-only and retain the existing ingest architecture.
- Add bounded structured operational events with filenames, destination names, real phase durations, error details and startup configuration summaries. Batch virtual-list updates and coalesce repeated reconnect diagnostics; keep diagnostic log rotation/levels.
- Add grouped INI editing, disabled destinations, contextual help and path browsing. Validate before atomic save, retain comments/relative paths and unknown keys, reject external edits and clearly distinguish saved settings from active runtime settings.
- Serialize explicit runtime restart/shutdown, require worker termination before replacement and retain completed delivery outcomes. No automatic resend, resync or hot reload is introduced.
- Validate 152 automated cases (one optional production-fixture case skipped), the 500-entry dashboard and native GUI operation with an isolated synthetic native MXF and invalid input. Verify save/restart, tray/repeated launch, readable stage timings, errors, resizing and unchanged completed destination content. No live Tria publications or playback were used.

### 0.5.1 — 2026-11-28

- Fill the activity table's available width by expanding Clip Name and Clip Format evenly; retain fixed status boxes, row heights and minimum widths with horizontal scrolling on narrower screens.
- Remove the logo and unused SVG asset from both page headers, leaving Media Taxi Ingest and the Activity/System navigation.
- Show Detected in the processing box during the initial copy-stability window, then Probing when inspection starts; readiness timing is unchanged.
- Validation: the 500-entry dashboard check passed; browser checks verified full-width rows with one and four destinations at 1920 px, fixed status boxes and horizontal scrolling at 1366 px, text-only Activity/System headers, and the Detected stability-wait label. Deployment preserves current INI/state and leaves the console stopped.

### 0.5.0 — 2026-11-28

- Replace activity tabs, cards, search, paging and the details dialog with one fixed-row list using AMP Controller's palette and typography, an independent Media Taxi logo, pinned bars and compact footer counters.
- Add single-line status boxes with background progress, persistent Native/Transcoded colors, independent proxy/destination outcomes, and yellow Copying until fresh OGP reports green OK.
- Report per-destination progress from completed writes without additional hashing, media reads, SQLite progress writes or changed copy limits; preserve the bounded copy pipeline and publication checks.
- Show full bounded diagnostics only in hover/focus tooltips; add the all-jobs API view, wrap-completion metadata and compact source format/duration labels generated without extra probing.
- Preserve configuration, storage/retention behavior and no-resend policy. Apply the shared shell to System while retaining its health information.
- Validation: **137 automated cases passed**, including copy progress, API/format checks and the real codec/engine regression suite; one optional production-fixture test was skipped. The separate 500-row/four-destination dashboard check passed. Browser checks verified fixed geometry at 1920×1080 and 1366×768, long hover diagnostics, scrolling and System. No live Tria test files or playback commands were issued.


### 0.4.0 — 2026-11-27

- Separate read-only scans from periodic write/delete probes; accept slow scans within configurable deadlines, retain one outstanding OS call, and expose source blockers/wait ages without weakening strict hires priority.
- Move SQLite writes and cache/filesystem inspection outside the dashboard lock; add ordered bounded durable checkpoints, cached health/statistics, indexed OGP matching and read-only statistics GETs.
- Filter FFmpeg progress out of bounded diagnostics, retain immediate Windows child-exit errors, preserve exact native PCM matching, and remove obsolete media-service fallbacks, extraction paths and legacy cleanup branches.
- Use typed operational states and VERSION-derived assembly/runtime version. Add bounded local logs, read-only job details, 50-row search/pagination and keyed dashboard updates.
- Preserve independent worker limits, single destination attempts, OGP-only green OK, no remote content readback, and normal proxy admission after terminal delivery failures.
- Validation: **131 automated cases passed**, including real-media engine/codec processing, 500-clip orchestration, delayed/failed checkpoints, slow/hung scans, log rotation, error filtering, source delete-sharing and shared-host shutdown. The separate 500-entry dashboard check passed. One opt-in production-fixture test was skipped; the release smoke used real production MXF media as described below.
- Live smoke: two uniquely named copies of a 5.92 s production MXF published successfully to the currently enabled Tria, with OGP OK and both proxies Ready. Discovery-to-publication was 12.70/12.72 s, including the unchanged 10 s stability wait; probe 0.39/0.40 s, wrap 1.20/1.23 s, copy 0.76/0.75 s. Both copies completed before new proxies started. Source removal retired the local test jobs/proxies and released all cache reservations while retaining anonymous counters and final server clips. No playback commands or remote media/header reads were used.
- Correct duplicate disposal of the shared engine so console shutdown releases its locks without an exception.


### 0.3.1 — 2026-11-27

- Remove redundant whole-file hashing when split header/payload verification is used; overlap local reads/integrity work with ordered writes using a bounded 3 MiB pipeline. Preserve final flush, no-overwrite publication, cancellation and one attempt per destination.
- Investigate current delivery methods directly: the 1.78 GB production clip copied in 6.80 s through the shipping pipeline versus 18.13 s through the original serialized loop, without remote media reads.
- Deploy to stable `artifacts/media-taxi-current/` with `state = runtime/state`; keep only this active build and `media-taxi-current.zip`, preserving private INI/current state while replacing program files.
- Remove automatic version-specific backups; document development-only current-version work and add corruption, cancellation, bounded-buffer and destination-failure tests.
- Validation: 111 unit/integration cases passed; the optional production-fixture test was skipped because this change does not alter wrapping. The shipping copy passed a real native-media/live-share check. Repeated in-place publication preserved INI/SQLite bytes and removed an obsolete manifest-owned program file.


### 0.3.0 — 2026-11-27

- Stream native AVC-Intra directly into the flat writer, reuse inspection, and validate separate header/payload digests during local delivery reads. No remote media/header readback.
- Prioritize high-resolution queues over new proxy starts; running proxies continue. Proxies read Finished sources through inherited seekable delete-sharing Windows handles.
- Replace retained Abekas outputs with bounded C: cache reservations, per-job cleanup after all copy outcomes, quota backpressure, exclusive cache ownership and restart-safe independent proxy state.
- Add cache and deferral health/API/dashboard fields, migration backups, source-based recovery and regression coverage.
- Six live publications succeeded with OGP confirmation; the matched 59.1-second input reached publication in 39.19 s versus 53.23 s on 0.2.1, including readiness and excluding proxy completion.


### 0.2.1 — 2026-11-27

- Archive wrapped sources before starting independent delivery and proxy branches. Slow/failed proxies never block subsequent native imports, and proxy failures do not cancel high-resolution deliveries.
- Default to one native worker; report actual probing and queued proxies separately, with independent proxy progress.
- Extract native video and PCM in one FFmpeg pass and limit proxy decoder threads as well as encoder threads.
- Persist phase timings, separate write/publication from OGP confirmation, and derive packaging paths from VERSION.
- Remove all remote media/header checksum readbacks. Green OK is established by an immediate read-only OGP inventory response confirming presence; no duration warning/status is shown. Reconcile persisted interrupted publications without overwriting existing final names.
- Ignore stale Watch entries captured during an archive move.
- Default heavy media/work folders to D:. Record successful six-file live OGP test and measured per-phase timings; pause interrupted jobs whose source is already absent while retirement confirmation is pending.
- Added regression coverage for ten native deliveries while a proxy is blocked, per-target copy serialization, archive ordering and independent proxy failures/restart.

### 0.2.0 — 2026-11-25

- Implemented the Windows console, commented INI, self-contained packaging, activity/system dashboards, SSE and read-only health APIs.
- Ported the flat Abekas AVC-Intra100/1080p50 writer/reader to C#, with strict access-unit checks, AUK packing, timecode, optional normalization and configurable MP4 proxies.
- Added stable-file discovery, independent verified no-overwrite delivery, Finished/Failed routing, SQLite recovery and source-owned retention/cancellation/cleanup.
- Added OGP inventory with OK/Missing/Removed/Unknown, startup archive observations and anonymous rolling statistics.
- Added format, filesystem, process, HTTP, inventory, recovery and simulated broadcast-load tests. Six production fixtures passed C# parity and Ross reader checks; operator Tria acceptance remains required for the new writer and normalization.

### 0.1.0 — 2026-11-25

- Created the independent public project and preserved ingest, normalization, delivery, archive, proxy, dashboard, configuration and recovery requirements.
- Recorded the native-format investigation, six production conversions and successful operator Tria playback of the original writer's output.
- Kept AMP Controller separate and research/prompt archives local. This was a documentation baseline; runtime implementation began in 0.2.0.
