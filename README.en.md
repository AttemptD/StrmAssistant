# Strm Assistant · AttemptD Community Compatibility Edition

![logo](StrmAssistant/Properties/thumb.png "logo")

[![Download](https://img.shields.io/badge/Release-v1.0.0--beta.4-blue)](https://github.com/AttemptD/StrmAssistant/releases/tag/v1.0.0-beta.4)  [![GPLv3](https://img.shields.io/badge/License-GPLv3-green)](LICENSE)  [简体中文](README.md)

An unofficial, free and open-source compatibility fork for **Emby Server 4.10.3.0**, based on the [historical public community edition](https://github.com/sjtuross/StrmAssistant) (`2b569ae`). It retains the original five-tab settings layout and community functionality, with added DVD/Blu-ray ISO metadata extraction. This is not the upstream PRO edition or an official Emby product.

## Installation

1. [Download v1.0.0-beta.4](https://github.com/AttemptD/StrmAssistant/releases/tag/v1.0.0-beta.4), stop Emby Server, and back up your old DLL, configurations and database. Keep the backup DLL outside `plugins`.
2. Extract and copy only `StrmAssistant.dll` to the Emby `plugins` directory. A common Linux package location is `/var/lib/emby/plugins/`.
3. Restart Emby, open Strm Assistant Community · AttemptD, and configure it. Enable ISO extraction under Media Info Extract and run Extract MediaInfo on a small test library first.

The plugin ID is retained: install only one edition. Existing settings are preserved. This is a public preview, not a production-certified release.

## Public preview v1.0.0-beta.4 (includes beta.2 and beta.3)

- Identity-checked native ISO metadata recovery after Emby refreshes, independently of exclusive extraction.
- Durable extraction queue, prioritizing unfinished and failed items; resume incomplete optical titles only.
- Read-only extraction statistics in the MediaInfo tab and an authenticated administrator endpoint. See [queue and statistics](docs/mediainfo-task-queue.md).

- Independent offline intro/credits detection, with cross-episode audio fingerprints, preview, missing-marker writes, local cache and task statistics. See [offline markers](docs/offline-markers.md).

- Fine-grained offline detection progress at each audio window, comparison and marker stage, three-decimal estimated progress, inspected-episode count, wait and timeout logs. Start with a small test library.

This is a public prerelease, not certified for production.

## Highlights

- Community media info extraction, external subtitle scanning, JSON persistence, image capture, metadata enhancements, multi-version grouping, and network settings.
- DVD/Blu-ray ISO metadata and authored title catalogs, including readable local and HTTP(S) STRM sources with byte-range support.
- Independent title/playlist metadata and a read-only authenticated OpticalTitles API; the normal Emby item represents the main title only.
- Compatibility fixes and bounded concurrent HTTP probe relay.

## Limits

- Verified on isolated official Emby 4.10.3.0 macOS ARM64/x64 instances; production Linux/Windows and 4.11 beta are unverified. Not all historical advanced hooks are fully validated. Chinese FTS modification and restoration are intentionally disabled; no legacy native tokenizer is bundled. Traditional-to-simplified conversion now uses OpenCC 1.1.9 data with a managed longest-match converter; exact conversion output can differ from the former Microsoft component.
- Readable unencrypted ISO only; no decryption, interactive menus or full-image download. Remote probe budget: 128 MiB and 120 seconds. The AfuseKt client has not integrated the catalog API.

[Compatibility notes](docs/emby-4.10-community.md) · [ISO documentation and API](docs/iso-media-info.md) · [Third-party notices](docs/third-party-notices.md)

[Report bugs](https://github.com/AttemptD/StrmAssistant/issues) with server version, OS, plugin build and sanitized logs. Do not post access tokens, credentials or signed media URLs. For historical settings, see the [upstream wiki](https://github.com/sjtuross/StrmAssistant/wiki); version requirements may differ.

## Credits and license

Thanks to [sjtuross](https://github.com/sjtuross) and the open-source dependency authors. This fork retains the GPLv3 [LICENSE](LICENSE) and upstream attribution; see the [historical upstream README](https://github.com/sjtuross/StrmAssistant/blob/2b569ae879e1f7933bdc5ef1fea3b9e9faa66392/README.md) for original notices and donation information. Not affiliated with or endorsed by Emby LLC; no proprietary Emby components are distributed, nor does this plugin bypass its paid features, authorization or DRM. Back up your data and use legally.
