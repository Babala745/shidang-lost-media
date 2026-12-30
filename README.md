# ShiDang — Lost Media Research Workbench

A **Windows desktop app for hunting lost media** on the Internet Archive and the Wayback Machine.

![ShiDang screenshot: three-pane search workbench showing periodical results for a Chinese query, with faceted filters on the left, cross-language candidates in the list and an item detail panel with downloadable files on the right](docs/screenshot.png)

*Archive search: full text + metadata in one query, faceted filters, cross-language candidates, item detail with downloadable files.*

ShiDang (拾档, *shí dàng*, "to pick up files") — you have a fragment: a half-remembered 1998 TV ad, a magazine page someone posted, a dead forum thread, a game demo that vanished. ShiDang opens straight into the Wayback Machine, searches archive.org full text and metadata in one query, lists every archived file on a site (filter by `mp3`, `pdf`…), downloads what survives, and watches a page so you learn when a new snapshot appears.

Built for Chinese-language material — Chinese queries are automatically expanded to English terms, with simplified/traditional variants and cross-language recall — but it works for any language.

单 EXE、无 Electron、无 Node、无数据库；本机 `localhost:8787` 提供界面与 API，数据源全部为 archive.org 公开接口。

## 功能

### 档案检索（archive.org）
- 全文（OCR）+ 元数据目录双通道混合检索，单次检索 12 秒预算封顶，双通道谁先完成先用谁
- 中文自动转英文检索词（本地词典 + 可选在线翻译）、简繁变体、跨语言召回；跨语言候选单独列出、可点击查看详情
- 标题 / 作者 / 精确短语字段预设；年份、类型、语言、合集筛选；「排除受限」
- 详情面板：封面、文件列表（非受限文件可点击直接下载）、合集徽章可点击筛选、同合集 / 同作者、站外对照链接

### 网页回溯（Wayback Machine，默认首屏）
- CDX 快照时间线：首屏 10 条、下滑自动续取（游标分页）；按内容去重、只看有变化的快照
- 筛选齐全且默认展开：状态（2xx / 200 / 404…）、类型（html / 图片 / 音视频 / 文档…）、常见扩展名下拉 + 自定义输入、按天 / 月 / 年合并、排除静态资源、匹配方式（前缀 / 主机 / 整个域名 / 精确）、URL 包含 / 排除关键词
- **文件下载标识**：URL 是 mp3 / pdf / zip 等文件时显示「⤓ 后缀」徽标，点击直接下载原始归档文件
- 站点文件清单：按域名前缀列出该站被归档的页面与文件，批量勾选下载
- 左侧站点缩略图（Wayback 站点截图），点图直接查该站快照
- 立即存档（Save Page Now）、区间首尾快照直达、快照文本对比、CSV 导出
- 快照哨兵：监视站点最新快照，每 15 分钟自动检查，有新快照标记提醒

### AI 辅助（可选，OpenAI 兼容接口）
- 档案检索：检索词规划 → 原词兜底 → AI 重排 → 带引用摘要
- 网页回溯：**AI 解析**（一句话如「2005 年左右的网易首页」自动拆成网址 / 年份 / 筛选条件并发起查询）+ **AI 分析**（概括快照时间跨度、内容变化与异常状态）
- 推理模型支持（reasoning_effort）；密钥 DPAPI 加密存本机

### 主题找站
- 从归档条目的 `originalurl` 元数据反查与主题相关的站点
- 排序偏向**个人站、疑似停运（DNS 存活探测）、古早站**，现代大平台降权；直接搜平台名（B站、bilibili、youtube…）时该平台正常排序
- 排序与范围可筛选（按条目数 / 仅疑似停运 / 仅古早 / 排除大平台）；结果可导出 CSV

### 下载
- 单文件：快照行「存HTML」、文件行「保存」与「⤓ 后缀」徽标都走浏览器直接下载
- 批量：站点文件清单勾选后批量下载（仅限 web.archive.org），Content-Length 校验，保存到 `Downloads\ShiDang`

### 工作台
- 三栏布局、线索板（状态跟踪 + Markdown 导出）、收藏 / 历史、批量操作（加入线索板 / 检查可用性 / 导出 CSV）、保存检索、快捷键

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
- 不采集任何数据；检索请求直连 archive.org / web.archive.org
- 配置 AI 后，AI 辅助相关的请求（检索规划、重排、摘要、Wayback AI 解析 / 分析）会把对应关键词或快照统计发送给你自己配置的 AI 服务商
- 主题找站默认会把中文关键词发给 MyMemory 做英译（失败时才用你配置的 AI），可在设置里关闭在线翻译，关闭后只用本地词典

## 许可

[MIT License](LICENSE) © 2026 Babala745

可自由使用、修改、分发，包括商业用途；保留版权与许可声明即可。
