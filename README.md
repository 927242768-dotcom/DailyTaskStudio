# 每日任务助手（DailyTaskStudio）

一套包含 Windows 桌面端、Android 客户端、手机网页、同步服务器、聊天与安装器的多端每日任务管理项目。

## 主要功能

- 每日任务、优先级、备注、完成状态与番茄数
- 按 10 分钟粒度安排一日计划
- 备忘录、历史回顾、每日重点、心情与摘要
- 番茄钟、短休息和长休息
- 账号注册、登录及多设备数据同步
- 好友、群聊、文字、图片、视频和表情消息
- 基于 WebRTC 的语音与视频通话
- Windows 客户端内嵌抖音、Bilibili 和多个 AI 网站
- Android WebView 客户端与 PWA 手机网页
- Windows 安装器、自动更新和同步服务器开机自启工具

## 项目结构

```text
DailyTaskStudio/               Windows WPF 客户端
DailyTaskStudioServer/         ASP.NET Core 同步与聊天服务器
DailyTaskStudioAndroid/        Android WebView 外壳与 APK 构建脚本
DailyTaskStudioInstaller/      Windows 安装器
DailyTaskStudioServerManager/  同步服务器开机自启管理工具
tools/IconGenerator/           应用图标生成工具
使用说明.md                    用户使用说明
```

## 技术栈

- .NET 10
- WPF / Windows Forms
- ASP.NET Core Minimal API
- WebView2
- Android Java WebView
- HTML、CSS、原生 JavaScript
- JSON 文件存储
- WebRTC 与 WebSocket 通话信令

## 数据说明

本项目使用 JSON 文件保存任务和服务器数据。

- Windows 本机任务数据默认位于 `%APPDATA%\DailyTaskStudio\records.json`
- Windows 设置默认位于 `%LOCALAPPDATA%\DailyTaskStudio\settings.json`
- 服务器运行数据位于服务器程序旁的 `server-data` 目录

出于隐私与安全考虑，真实用户数据、聊天记录、登录设置、Android 签名密钥、编译缓存和大型发布包不会提交到公开仓库。

## 构建

### Windows 客户端

```powershell
dotnet build .\DailyTaskStudio\DailyTaskStudio.csproj
```

### 同步服务器

```powershell
dotnet build .\DailyTaskStudioServer\DailyTaskStudioServer.csproj
```

服务器默认监听：

```text
http://0.0.0.0:5088
```

可通过环境变量 `DAILY_TASK_STUDIO_URL` 修改监听地址。

### Android APK

需要 JDK 和 Android SDK，也可以使用项目本地 `tools\android-sdk` 目录：

```powershell
.\DailyTaskStudioAndroid\build-apk.ps1
```

生成位置：

```text
dist\Android\DailyTaskStudio-Android.apk
```

Android 签名文件不会提交。构建脚本在找不到本地调试签名文件时会生成调试密钥；正式发布应使用独立且妥善保管的生产签名证书。

## 使用说明

更完整的安装、账号和同步服务器使用方法见 [使用说明.md](使用说明.md)。

## 当前版本

`1.1.27`
