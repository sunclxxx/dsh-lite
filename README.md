# dsh-lite

[![License: MIT](https://img.shields.io/badge/License-MIT-black.svg)](./LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Platform-Windows%2010%2F11-111114.svg)](#环境要求)
[![DSH Plugin](https://img.shields.io/badge/DeepSeek%20Harness-Plugin-111114.svg)](#安装方式)

[English](./README.en.md)

**面向 DeepSeek Harness (`dsh`) 的超轻量 Windows WebView2 托盘外壳 + 原生通知快捷审批插件。**

用系统原生 WebView2 外壳替代重型 Electron 桌面端，支持**关闭窗口立即释放全部前端内存（省约 320–370 MB）**，后台任务持续运行；并在**需要权限审批、计划评审、Agent 提问或任务完成**时调用 **Windows 10/11 原生系统通知**，**直接在系统通知中预览待执行命令/文件内容并点击「允许 / 拒绝」**，全程无需唤醒窗口。

---

## 核心特性

- **极简原生外框 + 原汁原味 `dsh web`**：逐像素定制「瘦身版」像素风小鲸鱼多尺寸图标（带像素风圆角边框，呼应 Lite 轻量化定位）；仅在外层包裹 Win11 原生细外框与 32px 纯原生无缝顶栏（无横向分界线、左上角同步保留自适应深浅色的瘦身像素风透明 Logo、无标题文字、右上角原生 `─ □/❐ ×`），支持整栏拖拽、双击最大化、顶边缩放与右键系统菜单，窗口化/最大化零跳变且还原零漂移。**WebView2 内部零 CSS/DOM 注入，100% 保持原始 `dsh web` 界面**（并关闭 `IsWebMessageEnabled` 进一步精简开销）；紧凑圆角托盘弹窗与设置页**自动跟随 DSH 通用外观（深色 / 浅色 / 跟随系统）与界面语言实时切换**，运行日志直连 Windows 自带终端（`wt.exe` / `powershell.exe`）。
- **Windows 原生通知 + 快捷审批（允许 / 拒绝）**：
  - 使用 Windows 原生 `ToastNotification` + COM `INotificationActivationCallback` 接入系统通知中心与专注助手，自动提取并脱敏待执行命令、文件路径或计划摘要；
  - 可直接在系统通知上点击 **「允许」** 或 **「拒绝」**，通过本地一次性随机密钥通道毫秒级回传给 `dsh` 内核继续执行，**完全不需要拉起 WebView2**；
  - 双向同步：在系统通知审批后自动消掉 Web 端挂起卡片；切到主窗口处理后系统通知也会自动撤回。
- **灵活的启动策略与 16:9 窗口化默认比例**：将 **「开机自启」** 与 **「静默启动」** 独立配置；静默启动支持按场景选择 **「仅开机时（默认）/ 任何时候 / 关闭」**（开机自启快捷方式通过 `--startup` 动态读取当前配置，无需重建快捷方式）。首次启动默认以居中的 **16:9 窗口化长方形**（100% DPI 下可见区域 `1280×720`，小屏与高 DPI 下按比例自适应并保留留白）呈现。
- **关窗立即释放前端内存**：点击右上角 `×` 自动保存窗口位置、当前会话 URL 与未发送草稿，并立即销毁 WebView2 进程（后台挂机占用基本等同纯终端版）；双击托盘图标恢复现场。
- **所有设置收归 DSH 原生设置页**：在 DSH 的 **「设置 → 托盘与提醒」** 中统一管理内存释放、各类提醒开关、提示音、前台免打扰、开机自启、分场景静默启动、开始菜单/桌面快捷方式及一键预览交互审批弹窗。
- **极简托盘菜单**：右键托盘仅保留高频项（状态圆点、打开窗口、休眠界面、运行日志、重启服务、退出），并通过 Win32 Job Object 确保退出无残留进程。
- **零外部构建依赖**：仓库不含大型二进制文件；首次启动或创建快捷方式时自动调用 Windows 自带 64 位 `.NET csc.exe` 以 `/warn:4 /warnaserror` 编译原生托盘程序到 `~/.dsh/dsh-lite/DshLite.exe`。

---

## 环境要求

- **Windows 10 / 11 (x64)**（内置或自动获取 WebView2 Runtime，系统自带 .NET Framework 4.x）
- **Node.js** `>= 20`
- 已全局安装官方 CLI：`npm install -g @deepseek-ai/dsh@latest`

---

## 安装方式

与 `dsh-tui` 一致，一行命令安装并自动挂载：

```bash
dsh plugin --profile web add github:sunclxxx/dsh-lite
```

### 启用托盘版与快捷方式

**方式 A（图形化）：**
1. 运行一次 `dsh web`，打开 **设置 → 托盘与提醒**；
2. 开启 **「开始菜单快捷方式」** 与 **「开机自启」**，并按需选择 **「静默启动」** 场景（`仅开机时` / `任何时候` / `关闭`）；
3. 之后直接从开始菜单打开 **DeepSeek Harness**，无需再敲命令。

**方式 B（命令行）：**
```bash
npx dsh-lite install-shortcuts
npx dsh-lite
```

---

## CLI 命令

```bash
dsh-lite [start] [options]   # 按需编译并启动托盘外壳
dsh-lite build               # 编译或重建 ~/.dsh/dsh-lite/DshLite.exe
dsh-lite install-shortcuts   # 创建开始菜单与 Windows 开机自启快捷方式
dsh-lite remove-shortcuts    # 移除开始菜单、开机自启与桌面快捷方式
dsh-lite status              # 以 JSON 输出运行时、快捷方式与配置状态
dsh-lite stop                # 优雅停止正在运行的托盘外壳
```

常用参数：
- `--no-open`, `--silent`：强制静默驻留系统托盘（不打开 WebView2 窗口）
- `--startup`：标记为 Windows 开机自启启动（按 `silentStart` 场景策略决定是否静默）
- `--profile <name>`：指定并保存 DSH profile（仅允许字母、数字、`.`、`_`、`-`）
- `--desktop`：配合 `install-shortcuts` 一并创建桌面快捷方式
- `-h`, `--help`：查看帮助

---

## 架构概览

```text
dsh-lite/
├── bin/
│   └── dsh-lite.js               # CLI 入口（start / build / shortcuts / status / stop）
├── lib/
│   ├── defaults.js               # 配置 schema、严格参数校验与原子化 JSON 持久化
│   ├── index.js                  # DSH 宿主 Cordis 插件（事件拦截、脱敏预览、双语通知、CSRF 防护 HTTP API）
│   ├── client.js                 # DSH 前端设置页插件（设计 Token、主题与语言实时同步）
│   └── runtime-builder.js        # 像素风图标生成、WebView2 DLL 准备、64 位 csc.exe 编译与快捷方式管理
└── native/                       # 模块化 C# 原生托盘外壳源码（namespace DshLite）
    ├── Models.cs                 # 配置模型、通知/指令载荷与色板定义
    ├── NativeUi.cs               # Win32/DWM P/Invoke、Per-Monitor V2 DPI、图标句柄与 ProcessJob
    ├── LiteTrayPopup.cs          # 自绘紧凑托盘弹窗菜单
    ├── NativeToastManager.cs     # Windows 10/11 原生 Toast 与 COM INotificationActivationCallback
    ├── LiteTitleBar.cs           # 纯原生 32px 无缝顶栏（无底部分界线、自适应像素风 Logo、右上角三键）
    ├── LiteSplashPanel.cs        # 轻量启动闪屏面板（局部刷新进度条，页面就绪后即销毁）
    ├── MainWebWindow.cs          # 原生边框 WebView2 主窗口（零页面注入、草稿保存与内存释放管理）
    ├── TrayAppContext.cs         # 托盘图标、dsh 子进程管理、stdout IPC 与本地状态协调
    └── Program.cs                # 单实例互斥控制、CLI 启动分发与 --render-preview 预览模式
```

---

## 常用开发命令

```bash
npm test                                    # 运行自动化测试套件
node bin/dsh-lite.js build                  # 编译 ~/.dsh/dsh-lite/DshLite.exe（/warn:4 /warnaserror）
node bin/dsh-lite.js status                 # 查看运行状态、快捷方式与配置
```

## 许可证

[MIT](./LICENSE)
