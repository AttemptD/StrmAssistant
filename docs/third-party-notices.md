# Third-party notices and source

The AttemptD public preview is based on the historical public community source of [sjtuross/StrmAssistant](https://github.com/sjtuross/StrmAssistant/tree/2b569ae879e1f7933bdc5ef1fea3b9e9faa66392), under the repository's GPLv3 license. The corresponding plugin source and build project are included in the release tag. No PRO or Emby host binaries are included. Original project notices and donation are available in the linked historical README.

| Bundled component | Source / license |
| --- | --- |
| DiscUtils Core, Streams, ISO9660, UDF 0.16.13 | [Source at package revision](https://github.com/DiscUtils/DiscUtils/tree/59d7cadab839c6d8dfcf52f8be5efe6d2ced190f), [MIT](licenses/DiscUtils-LICENSE.txt) |
| Harmony 2.3.6 | [Source at package revision](https://github.com/pardeike/Harmony/tree/f41da7608c5c3e9c7bf16551462b14c0b5392db3), [MIT](licenses/Harmony-LICENSE.txt) |
| TinyPinyin 1.1.0 | [Source project](https://github.com/hstarorg/TinyPinyin.Net), [MIT](licenses/TinyPinyin-LICENSE.txt) |
| OpenCC 1.1.9 TSPhrases and TSCharacters | Unmodified dictionary data from [OpenCC ver.1.1.9, revision 556ed224](https://github.com/BYVoid/OpenCC/tree/556ed22496d650bd0b13b6c163be9814637970ae/data/dictionary), [Apache 2.0](licenses/OpenCC-LICENSE.txt). The local managed longest-match converter is not the complete OpenCC segmentation engine. |

The former CHTCHSConv package references a Microsoft Windows distribution license; it is not bundled in this public preview. The historical native `libsimple.so` files are also omitted from the public build because the exact legacy build and Emby 4.10 FTS compatibility are not validated. The prior compatibility branches are retained for historical review. Chinese FTS configuration and restoration remain disabled; existing settings are not deleted.

Build tooling: Fody and Costura.Fody, declared in the project file. Emby assemblies and SQLite host dependencies are used solely from the installed host, not shipped in this release. See the project files for exact pinned package versions.
