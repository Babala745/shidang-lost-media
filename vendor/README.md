# vendor/yt-dlp.exe

- 来源：https://github.com/yt-dlp/yt-dlp/releases（官方 release，Unlicense 许可，允许再分发）
- 固定版本：**2026.12.12**
- SHA-256：`4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6`
- 与官方 `SHA2-256SUMS` 核对一致（本目录留有该校验文件）
- 用途：构建时由 build.ps1 以 `ytdlp.bin` 资源嵌入安装器，安装时写入 `<安装目录>\yt-dlp.exe`，供视频考古的「下载媒体」功能调用

## 更新步骤

1. 下载新版 `yt-dlp.exe` 与 `SHA2-256SUMS` 覆盖本目录
2. 核对：`sha256sum yt-dlp.exe` 与 `SHA2-256SUMS` 中 `yt-dlp.exe` 一行一致
3. `vendor/yt-dlp.exe --version` 确认版本号，更新本文件的版本与哈希
4. 重新构建（build.ps1 会自动重新捆绑）

缺失本文件时构建不失败（告警 + 安装器不含 yt-dlp，下载按钮自动隐藏）。
