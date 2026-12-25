# 神医助手 · AttemptD 社区兼容版

![logo](StrmAssistant/Properties/thumb.png "logo")

[![Download](https://img.shields.io/badge/Release-v1.0.0--beta.4-blue)](https://github.com/AttemptD/StrmAssistant/releases/tag/v1.0.0-beta.4)  [![GPLv3](https://img.shields.io/badge/License-GPLv3-green)](LICENSE)  [English](README.en.md)

**面向 Emby Server 4.10.3.0 的非官方社区兼容版，免费开源。** 基于 [sjtuross/StrmAssistant](https://github.com/sjtuross/StrmAssistant) 的公开历史社区版（`2b569ae`），保留原作者署名、五个配置标签页和社区功能，新增 DVD / 蓝光 ISO 媒体信息提取。不是官方 Emby 插件或原作者 PRO 版本。

## 下载与安装

👉 [下载 v1.0.0-beta.4 测试版](https://github.com/AttemptD/StrmAssistant/releases/tag/v1.0.0-beta.4)

1. 停止 Emby Server，备份原插件 DLL、插件配置和数据库；备份 DLL 应放在 `plugins` 目录之外。
2. 解压下载包，只将 `StrmAssistant.dll` 复制/替换到 Emby 的 `plugins` 目录。Linux 包安装的常见位置：`/var/lib/emby/plugins/`。
3. 启动 Emby，进入「神医助手社区版 · AttemptD」，按需设置。
4. 在「媒体信息提取」页启用 ISO 原盘提取，先用小型测试库运行「Extract MediaInfo」任务。不要先对整个正式库执行批量任务。

本版本沿用历史插件 ID；不要同时安装原版与此版本。已有配置无需删除。请先备份并验证关键功能后再用于正式库。

## v1.0.0-beta.4（公开实验版，包含 beta.2/3）

- ISO 主标题媒体信息独立缓存，原生刷新后自动恢复（不依赖独占提取）；老版缓存按可用的媒体信息升级。
- 提取任务持久化断点，先未完成、再失败、最后新项；多标题只续提未完成部分。
- 媒体信息提取页新增任务统计、刷新按钮和管理员只读统计接口。详见 [提取队列与统计](docs/mediainfo-task-queue.md)。

- 独立离线片头片尾识别：跨集音频指纹、预览、缺失标记写入、缓存与任务统计。详见 [独立离线识别](docs/offline-markers.md)。

- 离线识别新增分阶段进度（准备、逐集片头/片尾、跨集匹配、写入）、三位小数百分比、已检查集数和耗时／超时日志。大型剧集库建议先按库小范围预览。

这是公开预发布版，生产环境仍需验证。

## 功能

| 模块 | 内容 |
| --- | --- |
| 媒体信息 | STRM/普通视频探测、独占提取、JSON 持久化、外部字幕扫描 |
| ISO 原盘（新增） | DVD、蓝光、支持 Range 的 HTTP(S) STRM；枚举多个独立标题及播放列表，提取主标题流信息、章节、语言和独立目录 |
| 元数据 | 替代刮削语言、TMDB 配置、演职人员增强、原语言海报、拼音排序、剧集组 |
| 体验 | 多版本合并、片头片尾、截图与缩略图、网络代理等历史社区入口 |
| 开放接口 | 获取缓存的原盘播放内容目录，供客户端进一步集成 |

部分依赖 Emby 内部接口的历史功能仅完成兼容性检查，不代表生产环境全部验证通过。中文全文搜索（FTS）及其恢复操作在此版本禁用，不会更改 SQLite FTS。繁简转换使用 OpenCC 1.1.9 开源词典，非原微软实现；结果可能略有不同。

## 兼容性与限制

- 目标 Emby **4.10.3.0**。实际验证为独立 macOS ARM64 / x64 服务器；Linux/Windows 正式环境仍需验证，4.11 beta 未验证。
- ISO 支持未加密、可读的 DVD/蓝光镜像；不解密受保护光盘、不支持交互菜单。HTTP 源必须支持正确的 206 Range。单次远程读取有 128 MiB / 120 秒预算。
- 标准 Emby 详情只显示主标题；其他标题存入独立目录/API。AfuseKt 客户端尚未接入该接口。
- [适配记录](docs/emby-4.10-community.md) · [ISO 说明、测试记录和接口](docs/iso-media-info.md) · [第三方许可与来源](docs/third-party-notices.md)

## 反馈

请在 [Issues](https://github.com/AttemptD/StrmAssistant/issues) 反馈 Emby 版本、系统平台、插件版本及相关错误日志；不要发布 Token、账号密码或带签名的资源地址。上游一般使用说明请参考 [原项目 Wiki](https://github.com/sjtuross/StrmAssistant/wiki)，旧文档的版本限制可能不同。

## 致谢与许可

感谢原作者 [sjtuross](https://github.com/sjtuross) 的公开社区版，以及各第三方开源项目。本 fork 遵循仓库 [GPLv3 许可证](LICENSE)，保留上游署名与声明；[历史原版 README](https://github.com/sjtuross/StrmAssistant/blob/2b569ae879e1f7933bdc5ef1fea3b9e9faa66392/README.md) 可查阅原作者说明和赞赏入口。本项目与 Emby LLC 无关联，无其授权或认可，不分发 Emby 专有组件，不绕过授权、DRM 或付费机制。请合法使用并自行备份数据。
