# Emby 4.10 compatibility candidate

Fork version: **1.0** (assembly version 1.0.0.0; original plugin ID and configuration filename retained).

Target: official Emby Server **4.10.3.0** (macOS ARM64 server runtime .NET 6.0.36).
This branch is based on the upstream public **Lite** source. It is not the closed-source PRO or full community build.
It does not change Emby authorization, subscription or DRM rules.

## Compatibility changes

- Use the official MediaBrowser.Server.Core 4.10.0.24-beta2 NuGet SDK, then check the built plugin against the actual 4.10.3.0 server assemblies.
- Chapter lookups now supply the required cancellation token.
- Static media source lookup uses the new collection-folder argument; STRM mounting uses a string path and the returned MountedPathInfo.
- External subtitle scanning uses the server's renamed GetExternalTracks method and current library/naming options. Only file-based external subtitle streams are replaced, not embedded streams or external audio.
- Use the public ILibraryManager thumbnail refresh API and preserve existing images; restore mode does not request new extraction.
- Update the fingerprint method signatures and await the actual generic Task before using its result; pass cancellation into sequence updates.
- Use public library-monitor file-change notifications for the plugin's own JSON sidecars, rather than patching the removed global ignore-extension field.
- Refresh library scope before media-info tasks so new libraries do not require a restart.
- Portable .NET 8 SDK build, single DLL containing the existing converter and all three locale resources. No server assemblies are embedded or distributed.
- Update endpoint points to the AttemptD fork, with no automatic default update schedule.

## Build and repeatable checks

```sh
dotnet build StrmAssistant/StrmAssistant.csproj -c Release
dotnet run --project tests/ArtifactSmoke/ArtifactSmoke.csproj -- artifacts/StrmAssistantLite.dll
dotnet run --project tests/HostContracts/HostContracts.csproj -- "<path to official server managed DLLs>" artifacts/StrmAssistantLite.dll
```

The last check requires an authorized official Emby distribution; do not check its proprietary binaries into this repository.
The GitHub Actions job builds and runs the artifact smoke checks on Windows, Linux and macOS; its execution is not evidence of a real server runtime test.

## Isolated server verification (2026-12-24)

Official ARM64 server ZIP SHA-256: `6a56916b331869a3e51f282cd06655ae87883079c0befd1edeb70c9b9001a4c0` (matched GitHub release asset digest).
The test used a separate program-data directory, a local test account, port 18996, remote access and UPnP disabled, and only synthetic silent test videos/STRM/NFO/SRT files.

| Check | Result |
| --- | --- |
| Release build | 0 errors, 0 warnings |
| Single-DLL artifact, converter, English/Simplified/Traditional resources | 13 checks passed |
| Actual server linked host members | 546 references resolve, 0 missing |
| Actual provider reflection contracts | 8 signatures passed |
| Plugin loads; scheduled tasks registered | 4.10.3.0, 11 plugin tasks, no plugin initialization failure |
| Generic UI settings endpoint | Loaded successfully for zh-cn, zh-tw, en-us; test option saves and reads back |
| External subtitles | Local MP4 add/remove, STRM external subtitle add passed |
| STRM media info | Unprobed local STRM received video/audio streams and 12-second duration |
| JSON persistence and restore | Saved local/STRM sidecars; a distinct 11-second cached fixture value was restored rather than the 12-second original media duration |
| New library scope | Library added without server restart; media info sidecar persisted |
| Chapter thumbnails | Two real chapter image tags produced for synthetic 120-second video |
| Movie merge task | Completed, but duplicate fixture was already grouped by server; actual plugin merge not proven |
| Fingerprint / intro detection | Method contracts passed; actual episode detection not verified |
| Online metadata, persons, cross-library merge, web shortcut behavior | Not end-to-end verified |
| 4.8, 4.9, 4.11 beta; Linux/Windows real Emby instances | Not verified |

The fork starts its own version sequence at 1.0. Remove the old DLL before installation so a higher upstream version cannot be selected.

Install only as a test candidate on a backed-up server. Stop Emby, back up the previous plugin DLL and existing configuration, ensure only one plugin DLL with this plugin ID remains, place `StrmAssistantLite.dll` in the plugin directory, then restart and verify logs. Do not replace a production plugin without validating the required features. No upstream PRO capabilities are claimed.
