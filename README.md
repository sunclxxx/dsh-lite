# DSH Desk

[English](./README.en.md) · [内存实测与设计说明](./docs/desktop-review.md) · [MIT](./LICENSE)

**给 DeepSeek Harness 的 dsh-web 加一个 Windows 桌面窗口。** 从开始菜单启动时，Desk 会在后台运行 dsh，平时只显示窗口和托盘图标。点击右上角的 × 可以释放网页占用的内存，后台任务和审批通知继续工作。

## 安装与升级

需要 Windows 10 或 11 x64、WebView2 Runtime、系统 64 位 .NET Framework 编译器、Node.js 20 或更高版本，以及全局安装的 `@deepseek-ai/dsh`。首次构建会校验本机的 WebView2 SDK 文件，缺失或不匹配时从 NuGet 下载指定版本。

安装地址沿用原来的 GitHub 仓库。新包名和命令是 `dsh-desk`。

```powershell
dsh plugin --profile web add github:sunclxxx/dsh-lite
```

**从 1.x 升级** 时，请等任务完成，退出旧托盘和旧版 Web 服务，再依次运行下列命令。同一 profile 只需要一份插件。

```powershell
dsh plugin --profile web remove dsh-lite
dsh plugin --profile web add github:sunclxxx/dsh-lite
```

旧设置和自定义图标会在首次构建时沿用，已有新版设置优先。默认 web 配置可沿用原 WebView2 数据目录。旧版的多个 profile 可能共用浏览器数据，升级前请保存自定义 profile 的重要草稿。

## 日常使用

1. 运行一次 `dsh web`，打开 **设置 → 托盘与提醒**，开启 **开始菜单快捷方式**。如需登录 Windows 后自动驻留，再开启 **开机自启**。
2. 需要完全隐藏终端时，在当前工作结束后退出这次手动启动的 dsh，然后从开始菜单打开 **DSH Desk**。启动失败时可从托盘查看日志。只有手动选择 **运行日志** 时才打开日志终端。
3. 正在使用本机 `dsh web` 时，可以点 **用 DSH Desk 打开**。窗口复用当前服务，不会为这个操作另开后端。原终端负责服务的生命周期，请保持它运行。可以关闭原浏览器标签页，切换前请先保存尚未提交的输入。

| 使用场景 | 推荐操作 | 后台行为 |
| --- | --- | --- |
| 打开窗口 | 双击托盘图标，或再次点击开始菜单入口 | 唤醒现有实例 |
| 尽量少占内存 | 保持 **关窗时释放前端** 开启，使用完点 × | 释放 WebView2，保留服务和通知 |
| 频繁切回 | 关闭 **关窗时释放前端** | 隐藏窗口并尝试暂停网页，恢复更快，浏览器进程仍可能驻留 |
| 临时回收内存 | 托盘 → **休眠界面** | 即使平时选择了保留窗口，也可以立即释放 |
| 网页卡住 | 托盘 → **重新加载界面** | 仅重建窗口，保留后台任务 |
| 发现审批或提问 | 在支持操作的通知中选择允许或拒绝，或打开窗口查看 | 收到匹配回执才确认，结果不明时提示回到会话核对 |
| 停止使用 | 托盘 → **退出** 或 **断开并退出托盘** | 只停止 Desk 启动的后端，终端启动的服务继续运行 |

静默启动支持仅开机时、任何时候、关闭三种模式。选择 **任何时候** 后，首次启动只出现托盘图标。原生菜单使用中文，设置页与部分通知跟随 DSH 的语言和主题。外部网页链接由默认浏览器打开。

### 复用服务的范围

Desk 通过本机命名管道接入已加载本插件的回环地址服务。从开始菜单启动时匹配同一个 `DSH_HOME`、profile 和设定端口。端口不同请在对应网页点 **用 DSH Desk 打开**。同一个 profile 已有托盘实例时会唤醒该实例，无法确认连接时设置页会提示核对端口。其他程序占用端口时，独立启动可改用可用端口。

网页存储由 dsh-web 和浏览器管理。外部浏览器和 WebView2 各有独立的本地存储。换端口、切换 profile 或清理站点数据可能改变草稿的可见范围。

## 命令行

可在源码目录直接运行，也可以在安装后的 web profile 目录使用 `.\node_modules\.bin\dsh-desk.cmd`。以下命令从源码目录执行。

```powershell
node bin/dsh-desk.js build
node bin/dsh-desk.js install-shortcuts
node bin/dsh-desk.js --no-open
node bin/dsh-desk.js status
node bin/dsh-desk.js release
node bin/dsh-desk.js stop
```

- `install-shortcuts` 创建开始菜单和登录自启入口，加 `--desktop` 同时创建桌面图标。升级时只替换指向本插件新旧程序的快捷方式。`remove-shortcuts` 移除这些入口。
- `--profile <名称>` 仅指定本次启动或信号的目标，例如 `node bin/dsh-desk.js release --profile web`。
- 从托盘重启或退出时，Desk 检测到正在运行的会话或待处理请求会先提示。`stop` 是直接停止指令，运行前请确认后台任务已经结束。

## 数据与验证

- 程序、设置和日志位于 `%USERPROFILE%\.dsh\dsh-desk\`，设置了 `DSH_HOME` 时使用该目录下的 `dsh-desk`。
- 默认浏览器数据位于 `%LOCALAPPDATA%\DshDesk\WebView2\`。旧安装也可能沿用 `%LOCALAPPDATA%\DshLite\WebView2\`。该目录包含登录信息和本地存储，清理缓存时应保留这些数据。
- 运行 `npm test` 验证配置、审批、快捷方式、原生编译和窗口生命周期。真实服务测试及内存口径见[测试记录](./docs/desktop-review.md)。避免公开含认证参数的启动地址、连接文件或未检查的日志。
