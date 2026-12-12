# DSH WebDesk

[English](./README.en.md) · [内存实测与设计说明](./docs/desktop-review.md) · [MIT](./LICENSE)

**DSH WebDesk 将 DeepSeek Harness 的 Web UI 放进独立的 Windows 桌面窗口。** 从开始菜单启动时，WebDesk 会在后台运行 dsh，平时只显示窗口和托盘图标。点击右上角的 × 可以释放网页占用的内存，后台任务和审批通知继续工作。

## 安装与升级

需要 Windows 10 或 11 x64、WebView2 Runtime、系统 64 位 .NET Framework 编译器、Node.js 20 或更高版本，以及全局安装的 `@deepseek-ai/dsh`。首次构建会校验本机的 WebView2 SDK 文件，缺失或不匹配时从 NuGet 下载指定版本。

[GitHub 仓库](https://github.com/sunclxxx/dsh-webdesk)、插件包和命令统一使用 `dsh-webdesk`。首次安装请运行以下命令。

```powershell
dsh plugin --profile web add github:sunclxxx/dsh-webdesk
```

### 从旧版升级

等任务完成后退出旧托盘和 Web 服务，按下表移除当前安装的旧包，再运行上方的安装命令。同一 profile 只需一份插件。

| 已安装的版本 | 移除旧包 |
| --- | --- |
| DSH Desk 2.0.0 | `dsh plugin --profile web remove dsh-desk` |
| DSH Lite 1.x | `dsh plugin --profile web remove dsh-lite` |

开始菜单、桌面和登录自启的快捷方式均显示为 **DeepSeek Harness**。快捷方式、任务栏、窗口、托盘、系统通知和 WebDesk 设置入口统一使用像素鲸图标。插件名称仍为 **DSH WebDesk**。如果其他程序已占用同名快捷方式，安装会保留它并提示冲突。

如果已有旧快捷方式，在 web profile 目录运行 `.\node_modules\.bin\dsh-webdesk.cmd install-shortcuts` 可更新开始菜单和登录自启入口。若也要创建或更新桌面入口，追加 `--desktop`。只需某一个入口时，请在设置页单独切换对应选项。

首次构建会沿用旧设置，已有新版设置优先。旧的自定义图标文件会保留，界面统一使用内置图标。默认 web 配置可沿用原 WebView2 数据目录。旧版的多个 profile 可能共用浏览器数据，升级前请保存自定义 profile 的重要草稿。

## 日常使用

1. 运行一次 `dsh web`，打开 **设置 → 托盘与提醒**，开启 **开始菜单快捷方式**。如需登录 Windows 后自动驻留，再开启 **开机自启**。
2. 需要完全隐藏终端时，在当前工作结束后退出这次手动启动的 dsh，然后从开始菜单打开 **DeepSeek Harness**。启动失败时可从托盘查看日志。只有手动选择 **运行日志** 时才打开日志终端。
3. 正在使用本机 `dsh web` 时，可以点 **用 DSH WebDesk 打开**。窗口复用当前服务，不会为这个操作另开后端。原终端负责服务的生命周期，请保持它运行。可以关闭原浏览器标签页，切换前请先保存尚未提交的输入。

| 使用场景 | 推荐操作 | 后台行为 |
| --- | --- | --- |
| 打开窗口 | 双击托盘图标，或再次点击开始菜单入口 | 唤醒现有实例 |
| 尽量少占内存 | 保持 **关窗时释放前端** 开启，使用完点 × | 释放 WebView2，保留服务和通知 |
| 频繁切回 | 关闭 **关窗时释放前端** | 隐藏窗口并尝试暂停网页，恢复更快，浏览器进程仍可能驻留 |
| 临时回收内存 | 托盘 → **休眠界面** | 即使平时选择了保留窗口，也可以立即释放 |
| 网页卡住 | 托盘 → **重新加载界面** | 仅重建窗口，保留后台任务 |
| 发现审批或提问 | 在支持操作的通知中选择允许或拒绝，或打开窗口查看 | 收到匹配回执才确认，结果不明时提示回到会话核对 |
| 停止使用 | 托盘 → **退出** 或 **断开并退出托盘** | 只停止 WebDesk 启动的后端，终端启动的服务继续运行 |

### 查看任务与内存

悬停托盘图标可看任务总数、待处理请求和私有内存。右键点击查看运行会话、后台作业，以及后端、子进程、前端、托盘的分项读数。任务总数按运行会话加未结束的作业计算，审批和提问单列。没有任务时后端仍保持运行。

任务状态随事件更新，每 3 秒校对一次。内存通常每 6 秒采样，打开菜单时立即刷新并改为每 2 秒采样。私有内存表示私有提交量。连接终端已有的服务时，无法完整归属它的子进程，数值前的 ≥ 表示已确认的下限。详情见[实测和验收记录](./docs/desktop-review.md)。

静默启动支持仅开机时、任何时候、关闭三种模式。选择 **任何时候** 后，首次启动只出现托盘图标。原生菜单使用中文，设置页与部分通知跟随 DSH 的语言和主题。外部网页链接由默认浏览器打开。

### 从任务回到会话

右键托盘图标，待审批、计划确认和用户提问会排在运行任务前面。每页 4 项，最多展示 100 项，关闭通知时仍会更新。单击带会话的条目或 Windows 通知正文可打开对应会话。没有所属会话的作业只显示状态。跳转不会批准请求，允许和拒绝仍需单独操作。

### 按需启动与故障恢复

2.2.0 在 **设置 → 托盘与提醒** 增加两个默认开启的选项。

- **Windows MCP 按需启动** 适用于 WebDesk 启动的服务和标准安装器生成的本机 stdio 配置。首次同步工具目录时短暂启动 Windows MCP，读取完即退出。后续由轻量进程提供工具目录，第一次执行工具时再启动 Windows MCP，之后保留到本次服务退出。原有的工具排除列表继续生效。切换设置后重启托盘管理的服务即可生效。
- **服务异常退出后自动恢复** 仅针对已经就绪的受管后端。异常退出后依次等待 2、5、15 秒再尝试，5 分钟内最多 3 次。超限后从托盘手动重启。请回到会话核对中断的任务，WebDesk 不会重放工具调用或审批决定。

终端启动的服务由原终端管理。手动退出、初次启动失败和正常结束都不会触发自动重启。后台没有空闲休眠计时器。

### 复用服务的范围

WebDesk 通过本机命名管道接入已加载本插件的回环地址服务。从开始菜单启动时匹配同一个 `DSH_HOME`、profile 和设定端口。端口不同请在对应网页点 **用 DSH WebDesk 打开**。同一个 profile 已有托盘实例时会唤醒该实例，无法确认连接时设置页会提示核对端口。其他程序占用端口时，独立启动可改用可用端口。

网页存储由 dsh-web 和浏览器管理。外部浏览器和 WebView2 各有独立的本地存储。换端口、切换 profile 或清理站点数据可能改变草稿的可见范围。

## 命令行

可在源码目录直接运行，也可以在安装后的 web profile 目录使用 `.\node_modules\.bin\dsh-webdesk.cmd`。以下命令从源码目录执行。

```powershell
node bin/dsh-webdesk.js build
node bin/dsh-webdesk.js install-shortcuts
node bin/dsh-webdesk.js --no-open
node bin/dsh-webdesk.js status
node bin/dsh-webdesk.js release
node bin/dsh-webdesk.js stop
```

- `install-shortcuts` 创建开始菜单和登录自启入口，加 `--desktop` 同时创建桌面图标。升级时只替换指向本插件新旧程序的快捷方式。`remove-shortcuts` 移除这些入口。
- `--profile <名称>` 仅指定本次启动或信号的目标，例如 `node bin/dsh-webdesk.js release --profile web`。
- 从托盘重启或退出时，WebDesk 检测到正在运行的会话或待处理请求会先提示。`stop` 是直接停止指令，运行前请确认后台任务已经结束。

## 数据与验证

- 程序、设置和日志位于 `%USERPROFILE%\.dsh\dsh-webdesk\`，设置了 `DSH_HOME` 时使用该目录下的 `dsh-webdesk`。
- 默认浏览器数据位于 `%LOCALAPPDATA%\DshWebDesk\WebView2\`。旧安装也可能沿用 `DshDesk\WebView2` 或 `DshLite\WebView2` 目录。该目录包含登录信息和本地存储，清理缓存时应保留这些数据。
- 运行 `npm test` 验证配置、审批、快捷方式、原生编译和窗口生命周期。真实服务测试及内存口径见[测试记录](./docs/desktop-review.md)。避免公开含认证参数的启动地址、连接文件或未检查的日志。
