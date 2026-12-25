# 独立离线片头片尾识别（v1.0.0-beta.4 实验功能）

## 使用

1. 停止 Emby，备份数据库与原插件、配置，把原 DLL 放在插件目录外。安装 beta.4 的 DLL 后重启。
2. 控制台 → 插件 → 神医助手 → 片头片尾识别：打开「独立离线片头片尾识别（实验性）」，选择一个测试剧集库。「仅预览」默认开启，初次请保留。仅分析同一季至少三个不同集数的普通视频；资源库留空为全部剧集/混合库，不代表电影参与识别。
3. 控制台 → 计划任务 → 神医助手 → **Detect Intro and Credits (Offline)**，手动运行。它是独立任务，不是旧的 Extract Intro Fingerprint。无需播放历史。不建议和原生片头扫描、行为识别或元数据刷新同时运行。
4. 回到片头片尾识别页点击刷新统计，查看已处理/总数、片头/片尾结果、不确定/跳过/失败、本地指纹复用。日志搜索 `OfflineMarkers - candidate` 和 `OfflineMarkers - summary`，候选项只显示内部 ID、时间及总体计数（不公开源地址）。核对实际播放后关闭「仅预览」再运行，写入缺失的 `IntroStart`、`IntroEnd`、`CreditsStart`。没有证据的内容不写入。
5. 旧的手工/原生/行为标记和一般章节不主动覆盖。若已存在错误标记，先自行在测试库中确认并移除错误标记，再单独扫描。切换此开关或卸载不会删除已有标记。任何 Emby 客户端能否展示跳过按钮仍由其功能/授权决定；此功能不绕过 Emby 授权，也未改 AfuseKt 客户端。

## 原理与限额

- 通过 Emby 配置的 FFmpeg 对每集开头最多 8 分钟、末尾最多 6 分钟提取单声道音频，短片各限制为时长的 40%；每个窗口最多 120 秒处理时间。无音乐原始文件保存，仅计算频带相对能量、匹配稳定序列、跨集独立一致性。
- 至少两位不同集数的参考集支持同一段落，20 秒起，片头最长 180 秒。对边界作保守偏移；两个独立重复区段（例如重复前情+片头）存在冲突时不写。片尾必须接近真正结束，若末尾有明显不同声音/彩蛋则跳过；不能识别与片尾音乐重叠的所有彩蛋，也不保证每种剪辑版本、片尾格式都能识别。找不到不等于没有片头/片尾。
- 同季每组 12 集，最后 1–2 集并入上组（最多 14 集），防止大季计算开销无界；同集多版本不计为独立证据、同源内容不互作证据。多种不同音轨、超短片头/片尾、无共享素材、边界截断、音视频时长不一致或不支持的协议保守跳过。
- 支持普通可读本地文件和单目标 STRM（本地或 HTTP(S) 普通媒体），不扫描 ISO、HLS 清单或交互式多标题光盘。不提取原盘流信息，不更改媒体文件，不更改 AfuseKt。远端可能产生网络流量，建议先一个小库。
- 本地有效指纹按媒体/STRM 内容与源文件时间大小标识验证后复用，缓存校验和失败或源变化则重提，缓存总预算 256 MiB（按时间修剪）。远端未获得可信内容校验，不跨任务复用。保存前重新检查源标识、锁定状态及现有标记。任务与旧手动指纹任务互斥；不会冻结 Emby 自身的后台刷新或原生标记操作，请避免同时运行。
- 用户可在计划任务取消；FFmpeg 子进程结束后汇报取消。上次状态写入 `<programdata>/data/strmassistant-offline-markers-status.json`，本机指纹缓存 `<programdata>/data/strmassistant-offline-fingerprints/`。无源码/媒体 URL/凭据写入这些统计文件。

## English quick start

Enable **Independent offline intro and credits detection (experimental)** in the Intro/Credits tab, choose a test TV library and keep **Preview only** enabled. Run **Detect Intro and Credits (Offline)** under Scheduled Tasks, review the status and `OfflineMarkers - candidate` log entries, then disable preview and rerun only if the candidates are accurate. It fills missing standard markers, not existing ones. At least three distinct episodes must agree; ambiguous, short, truncated, silent, nonterminal or unsupported sources are skipped. Local fingerprint caches are bounded and identity-checked; remote STRM is re-read. No ISO scan, client changes, proprietary component redistribution, or entitlement bypass. Audio-only matching cannot guarantee removal of every credit sequence or preservation of every post-credit scene; production accuracy requires a representative library test.

统计说明：「不确定」统计仍有至少一种缺失标记未获得共识的集数；同一集可以已经识别出片头、但片尾仍不确定，所以它和识别结果不是互斥总和。

## beta.4 进度说明
- 计划任务页的整数进度可能在超大库中仍四舍五入为 0%；在插件的片头片尾识别页面点击刷新，查看三位小数的估算进度、已检查／总集数／指纹完成集数、当前阶段、条目编号、子进度和服务端最后更新时间。
- 估算进度按探测 70%、跨集匹配 20%、结果检查/写入 10% 分配，非时间预测；读取时的子进度为解码音频秒数而非网络百分比。遇到慢源每约 15 秒记录已解码时间和实际耗时，即使暂未收到数据，状态仍更新。每个音频窗口最多 120 秒，超时/失败记录并进入下一集，取消任务终止子进程。
- 千万不要把全库预览当作快速任务。首次扫描远端资源需要读取真实音频，若有上万集可能耗费较长时间与流量。先选择小型测试库；旧有标记不会主动覆盖。本地指纹重复运行可复用；远端不具备可靠内容验证时仍需重新读取。
