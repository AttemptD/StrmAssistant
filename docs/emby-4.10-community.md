# AttemptD Community v1.0 (development)

The compatibility fork is based on the upstream publicly reachable tab-ui commit
`2b569ae879e1f7933bdc5ef1fea3b9e9faa66392`, not private PRO code. It retains the historical community edition's source and configuration layout. The GPLv3 LICENSE, upstream author credit and usage statements remain intact.

Target is official Emby Server 4.10.3.0, net6.0 server runtime.
The previous public Lite compatibility branch `emby-4.10-compat` is preserved.
Both editions intentionally retain the original plugin ID/name. Install only one DLL at a time.

## Restored UI
Five actual Emby Generic UI pages:
- Settings (general, mods, network, about)
- Media info extraction
- Metadata enhancement
- Intro/credits detection
- Experience enhancement

The historical community edition contains additional controls and Harmony extensions. A visible switch does not prove its target hook is available. Chinese search/FTS modification is deliberately disabled on unverified 4.10.3.0 (including previously saved enable/restore preferences); this branch does not rewrite the user's database schema. For an existing library that uses a custom SQLite tokenizer, keep a database backup and do not assume downgrade/upgrade safety.

Existing full community split option files are untouched by migration. When only Lite's combined settings exist, missing split sections are seeded once while retaining the combined file and any existing original split file.

## Build

```sh
dotnet build StrmAssistant/StrmAssistant.csproj -c Release
dotnet run --project tests/ArtifactSmoke/ArtifactSmoke.csproj -- artifacts/StrmAssistant.dll
dotnet run --project tests/HostContracts/HostContracts.csproj -- "<official Emby 4.10.3.0 assembly directory>" artifacts/StrmAssistant.dll
```

Historical compatibility builds embedded the original converter and native tokenizer; the public preview replaces the converter with OpenCC dictionary data and omits the unvalidated native binaries. Emby host DLLs and SQLite host dependencies remain excluded. See [third-party notices](third-party-notices.md).

## Verification (2026-12-24)
- Release build zero errors and warnings; 17 standalone checks passed.
- Actual server 707 linked member refs, 8 reflection contracts resolve.
- Official isolated ARM64 Emby 4.10.3.0: community DLL loaded, all five tabs returned successfully, each tab saved/returned a test value. STRM information extraction, external STRM subtitle and JSON persistence succeeded.
- Simulated read-only sidecar reproduces JSON Access denied; explicit diagnostic distinguishes actual JSON operation vs file monitor notification. Existing subtitle update succeeded, no silent permission escalation.
- Live Lite migration seeded absent media-info split file and retained existing intro split and original root.
- Official macOS x64 Emby 4.10.3.0 archive SHA-256 matched `f2a424aff6e4206566a7af6e7711ced3b16d4b584d597ae09d409bd52c948b0a`. The x64/x64 .NET 6 server ran under Rosetta in a separate program-data directory. All five UI tabs loaded. Fixed overload/signature changes affecting MovieDb language/person patches, original posters, plugin update filters and library view hooks.
- On x64, **exclusive extraction** blocked ordinary fixture probing; the explicit plugin extraction task then populated local/STRM video/audio streams and persisted JSON. External STRM subtitle scan succeeded; two chapter images generated. With image capture enabled and the Image Capture provider selected, a synthetic STRM obtained a real Primary image. Two synthetic movies with the same fixture provider ID were grouped by the plugin task and exposed two distinct media sources in PlaybackInfo.
- x64 option enable/disable and Harmony-hook binding exercised for capture/exclusive mode, Chinese MovieDb/Tvdb, actor enhancement, prefer original poster, pinyin sort, NFO enhancement, episode grouping, intro support, multi-version, notifications, deep-delete (no delete), library ordering, boxset suppression, missing metadata/episodes, person visibility, update filter and empty-address proxy. After fixes, the explicitly unsupported FTS Chinese search is the remaining reported unavailable hook. This is **not** end-to-end proof of all advanced functionality: real online scraping, proxy traffic, licensed intro/fingerprint detection, deletion, actual Chinese FTS rebuild, provider cache bypass behavior and full production library upgrade have not been verified.
- The obsolete MovieDb episode/person CacheTime transpilers are bypassed specifically for 4.10: host caching stays in effect.
- macOS ARM64 and x64 are verified isolated server environments; real Linux/Windows servers and 4.11 beta are not verified. Do not replace a production library without checking desired features, and do not assume a previous custom SQLite tokenizer works.

Never use a bulk media scan as the first test; validate one synthetic/local sample, back up the old DLL outside plugins and configurations before installation. Keep the current licensed host behavior and do not bypass Emby entitlement controls.
