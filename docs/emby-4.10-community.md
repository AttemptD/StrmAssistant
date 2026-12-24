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

The single DLL embeds original converter, localization, Harmony, TinyPinyin and original tokenizer resources; Emby host DLLs and SQLite host dependencies are excluded. Native tokenizer is original x64 Win/Linux only, not validated for 4.10.

## Verification so far (2026-12-24)
- Release build zero errors and warnings; 17 standalone checks passed.
- Actual server 707 linked member refs, 8 reflection contracts resolve.
- Official isolated ARM64 Emby 4.10.3.0: community DLL loaded, all five tabs returned successfully, each tab saved/returned a test value. STRM information extraction, external STRM subtitle and JSON persistence succeeded.
- Simulated read-only sidecar reproduces JSON Access denied; explicit diagnostic distinguishes actual JSON operation vs file monitor notification. Existing subtitle update succeeded, no silent permission escalation.
- Live Lite migration seeded absent media-info split file and retained existing intro split and original root.
- x64 runtime/Harmony extension testing still in progress. Unverified patches and online services must not be claimed to work; do not replace production plugin with this development candidate until validating required features.

Never use a bulk media scan as the first test; validate one synthetic/local sample, back up the old DLL outside plugins and configurations before installation. Keep the current licensed host behavior and do not bypass Emby entitlement controls.
