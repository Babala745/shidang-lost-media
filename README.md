# ShiDang — Lost Media Research Workbench

A **Windows desktop app for hunting lost media** on the Internet Archive and the Wayback Machine.

![ShiDang screenshot: three-pane search workbench showing 76 results for a query, with faceted filters on the left and an item detail panel on the right](docs/screenshot.png)

*Archive search: full text + metadata in one query, faceted filters, cross-language recall, item detail with downloadable files.*

ShiDang (拾档, *shí dàng*, "to pick up files") — you have a fragment: a half-remembered 1998 TV ad, a magazine page someone posted, a dead forum thread, a game demo that vanished. ShiDang searches archive.org full text and metadata in one query, walks Wayback snapshot timelines, lists every archived file on a site (filter by `mp3`, `pdf`…), downloads what survives, and watches a page so you learn when a new snapshot appears.

Built for Chinese-language material — Chinese queries are automatically expanded to English terms, with simplified/traditional variants and cross-language recall — but it works for any language.

单 EXE、无 Electron、无 Node、无数据库；本机 `localhost:8787` 提供界面与 API，数据源全部为 archive.org 公开接口。

## 功能

- **档案检索**：全文（OCR）+ 元数据目录双通道混合检索；中文自动转英文检索词、简繁变体、跨语言召回；标题/作者/精确短语字段预设；"排除受限"过滤
- **AI 辅助**：可配置 OpenAI 兼容接口；推理模型支持（reasoning_effort）；检索词规划 → 原词优先 → AI 重排 → 带引用摘要；密钥 DPAPI 加密存本机
- **网页回溯**：CDX 快照时间线、按内容去重、快照文本对比、CSV 导出
- **站点文件清单**：按域名前缀列出被归档的页面与文件，按扩展名过滤（如 mp3/pdf），CDX 游标分页，查询失败自动降级 + 重试退避
- **下载队列**：勾选归档文件批量下载（仅限 web.archive.org），Content-Length 校验，保存到 `Downloads\ShiDang`
- **快照哨兵**：监视站点最新快照，每 15 分钟自动检查，有新快照标记提醒
- **工作台**：三栏布局、详情面板（封面/文件/可用性/外链/同合集）、线索板（Markdown 导出）、收藏/历史、批量操作、保存检索、快捷键

## 系统要求

- Windows 10/11（.NET Framework 4.8，系统自带）

## 下载安装

不想自己编译的话，直接到 [Releases](https://github.com/Babala745/shidang-lost-media/releases) 下载 `ShiDangSetup.exe` 运行即可（无需 .NET SDK，无需管理员权限）。

## 从源码构建

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

产物：`dist\ShiDang.exe`（主程序）、`dist\ShiDangSetup.exe`（自包含安装程序，支持 `--silent --no-launch`）。

安装后数据目录：`%LocalAppData%\ShiDang`（配置、线索板、日志）；卸载不影响 `Downloads\ShiDang` 中已下载文件。

## 运行

直接运行 `ShiDang.exe` 即可，浏览器自动打开 `http://localhost:8787`。也可带参数：

```text
ShiDang.exe --no-browser          # 不自动打开浏览器
ShiDang.exe --data D:\sd-data     # 自定义数据目录
ShiDangSetup.exe --silent --no-launch   # 静默安装
```

## 技术栈

- C# 7.3 / .NET Framework 4.8，Roslyn csc 命令行编译（build.ps1，无 MSBuild/VS 依赖）
- 前端：单文件原生 HTML/CSS/JS（内嵌进 EXE），宋体 + 纯白/纯黑 + 方角，无任何框架
- 网络：HttpListener + HttpClient，走系统代理设置

## 目录结构

```text
src/IASearch.cs   服务端 + 检索 + Wayback + AI 客户端 + 入口
src/ui.html       单文件前端（布局、检索、详情、线索板）
src/Setup.cs      自包含安装程序
build.ps1         一键构建脚本
```

## 隐私与安全

- API Key 使用 Windows DPAPI（CurrentUser）加密存储，不进日志、不明文落盘
- 本地 API 有同源/跨站校验与写接口令牌校验；更新安装仅允许 HTTPS + sha256 校验 + 主机白名单
- 不采集任何数据；检索请求直连 archive.org / web.archive.org。主题找站默认会把中文关键词发给 MyMemory 做英译（失败时才用你配置的 AI），可在设置里关闭在线翻译，关闭后只用本地词典

## 许可

[MIT License](LICENSE) © 2026 Babala745

可自由使用、修改、分发，包括商业用途；保留版权与许可声明即可。
