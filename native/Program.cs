using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace DshWebDesk
{
    internal static class Program
    {
        private static string ResolveRuntimeDir()
        {
            var dshHome = Environment.GetEnvironmentVariable("DSH_HOME");
            if (!string.IsNullOrWhiteSpace(dshHome)) return Path.Combine(dshHome.Trim(), "dsh-webdesk");
            var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(userHome, ".dsh", "dsh-webdesk");
        }

        private static void RenderVisualPreviews(string outDir)
        {
            Directory.CreateDirectory(outDir);
            foreach (bool dark in new[] { false, true })
            {
                string suffix = dark ? "dark" : "light";
                var items = new List<TrayPopupItem>
                {
                    new TrayPopupItem { Kind = "header", Label = "运行中 · 3080", Secondary = "前端已休眠", DotColor = Color.FromArgb(34, 197, 94) },
                    new TrayPopupItem { Kind = "metrics" },
                    new TrayPopupItem { Kind = "separator" },
                    new TrayPopupItem { Kind = "action", IconKind = "window", Label = "打开窗口", Secondary = "双击托盘", Enabled = true },
                    new TrayPopupItem { Kind = "action", IconKind = "hibernate", Label = "休眠界面", Secondary = "释放内存", Enabled = true },
                    new TrayPopupItem { Kind = "action", IconKind = "log", Label = "运行日志", ShowChevron = true, Enabled = true },
                    new TrayPopupItem { Kind = "separator" },
                    new TrayPopupItem { Kind = "action", IconKind = "window", Label = "重新加载界面", Secondary = "保留任务", Enabled = true },
                    new TrayPopupItem { Kind = "action", IconKind = "restart", Label = "重启服务", Enabled = true },
                    new TrayPopupItem { Kind = "separator" },
                    new TrayPopupItem { Kind = "action", IconKind = "exit", Label = "退出", IsDanger = true, Enabled = true }
                };

                using (var popup = new WebDeskTrayPopup(items, dark, 1.0f))
                {
                    popup.SetTasks(new List<TrayTaskRow> {
                        new TrayTaskRow { Title = "整理项目文档 · Edit", Category = "待审批", Waiting = true, SessionId = "1" },
                        new TrayTaskRow { Title = "数据分析方案", Category = "待回复", Waiting = true, SessionId = "2" },
                        new TrayTaskRow { Title = "运行测试 · npm", Category = "后台作业", SessionId = "3" }
                    }, row => {});
                    using (var bmp = new Bitmap(popup.ClientSize.Width, popup.ClientSize.Height, PixelFormat.Format32bppArgb))
                    {
                        popup.UpdateMetrics("运行中 · 3080", "前端已休眠", Color.FromArgb(34, 197, 94), "3", 2,
                            new MemorySample { Shell = 25L << 20, Service = 345L << 20, Helpers = 143L << 20 }, false, 2, 1);
                        popup.RenderToBitmap(bmp, 3);
                        bmp.Save(Path.Combine(outDir, "preview_menu_" + suffix + ".png"), ImageFormat.Png);
                    }
                }

                var rtDir = ResolveRuntimeDir();
                var appIcoPath = Path.Combine(rtDir, "app.ico");
                var appPngPath = Path.Combine(rtDir, "app-256.png");
                var logoLightPath = Path.Combine(rtDir, "logo-light.png");
                var logoDarkPath = Path.Combine(rtDir, "logo-dark.png");
                Image appPng = File.Exists(appPngPath) ? Image.FromFile(appPngPath) : null;
                Image logoL = File.Exists(logoLightPath) ? Image.FromFile(logoLightPath) : null;
                Image logoD = File.Exists(logoDarkPath) ? Image.FromFile(logoDarkPath) : null;
                try
                {
                    using (var ico = NativeUi.LoadManagedIcon(appIcoPath, 32))
                    using (var titleBar = new WebDeskTitleBar(dark, null, null, null, 1.0f, lockDpi: true, logoLight: logoL, logoDark: logoD, ownsLogos: false))
                    using (var splash = new WebDeskSplashPanel(ico, appPng, dark, 1.0f, lockDpi: true, ownsPixelPng: false))
                    using (var bmp = new Bitmap(520, 300, PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        int barH = WebDeskTitleBar.BaseHeight;
                        var pal = new NeutralPalette(dark);
                        g.Clear(pal.Canvas);
                        titleBar.RenderToGraphics(g, bmp.Width, 3);
                        var state = g.Save();
                        g.TranslateTransform(0, barH);
                        splash.RenderToGraphics(g, bmp.Width, bmp.Height - barH, 0.45f);
                        g.Restore(state);
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
                        using (var pen = new Pen(pal.Border, 1f))
                        {
                            g.DrawRectangle(pen, 0, 0, bmp.Width - 1, bmp.Height - 1);
                        }
                        bmp.Save(Path.Combine(outDir, "preview_splash_" + suffix + ".png"), ImageFormat.Png);
                    }
                }
                finally
                {
                    if (appPng != null) appPng.Dispose();
                    if (logoL != null) logoL.Dispose();
                    if (logoD != null) logoD.Dispose();
                }
            }
        }

        [STAThread]
        private static void Main(string[] args)
        {
            NativeUi.EnableDpiAwareness();

            bool forceSilent = false;
            bool isStartupLaunch = false;
            bool toastActivated = false;
            bool stopExisting = false;
            bool releaseExisting = false;
            string profileOverride = null;
            string renderPreviewDir = null;
            int attachPort = 0;

            var list = args ?? new string[0];
            for (int i = 0; i < list.Length; i++)
            {
                var arg = list[i];
                if (arg.Equals("--no-open", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("--silent", StringComparison.OrdinalIgnoreCase)) forceSilent = true;
                else if (arg.Equals("--startup", StringComparison.OrdinalIgnoreCase)) isStartupLaunch = true;
                else if (arg.Equals("--toast-activated", StringComparison.OrdinalIgnoreCase) ||
                         arg.Equals("-Embedding", StringComparison.OrdinalIgnoreCase)) toastActivated = true;
                else if (arg.Equals("--stop", StringComparison.OrdinalIgnoreCase) ||
                         arg.Equals("--exit", StringComparison.OrdinalIgnoreCase)) stopExisting = true;
                else if (arg.Equals("--release", StringComparison.OrdinalIgnoreCase) ||
                         arg.Equals("--hibernate", StringComparison.OrdinalIgnoreCase)) releaseExisting = true;
                else if (arg.Equals("--profile", StringComparison.OrdinalIgnoreCase) && i + 1 < list.Length) profileOverride = list[++i];
                else if (arg.Equals("--attach-port", StringComparison.OrdinalIgnoreCase))
                {
                    if (++i >= list.Length || !int.TryParse(list[i], out attachPort) || attachPort < 1 || attachPort > 65535) return;
                }
                else if (arg.Equals("--render-preview", StringComparison.OrdinalIgnoreCase) && i + 1 < list.Length) renderPreviewDir = list[++i];
            }

            if (!string.IsNullOrEmpty(renderPreviewDir))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                RenderVisualPreviews(renderPreviewDir);
                return;
            }

            var runtimeDir = ResolveRuntimeDir();
            Directory.CreateDirectory(runtimeDir);

            var settingsPath = Path.Combine(runtimeDir, "settings.json");
            foreach (var previous in new[] { "dsh-desk", "dsh-lite" })
            {
                if (File.Exists(settingsPath)) break;
                settingsPath = Path.Combine(Path.GetDirectoryName(runtimeDir), previous, "settings.json");
            }
            var settings = TraySettings.Load(settingsPath);
            if (TraySettings.IsValidProfile(profileOverride)) settings.profile = profileOverride.Trim();

            var instanceKey = TraySettings.GetInstanceKey(runtimeDir, settings.profile);
            var mutexName = @"Local\DshWebDesk_Mutex_" + instanceKey;
            var openEventName = @"Local\DshWebDesk_Open_" + instanceKey;
            var stopEventName = @"Local\DshWebDesk_Stop_" + instanceKey;
            var releaseEventName = @"Local\DshWebDesk_Release_" + instanceKey;

            bool createdNew;
            using (var mutex = new Mutex(true, mutexName, out createdNew))
            using (var openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, openEventName))
            using (var stopSignal = new EventWaitHandle(false, EventResetMode.AutoReset, stopEventName))
            using (var releaseSignal = new EventWaitHandle(false, EventResetMode.AutoReset, releaseEventName))
            {
                if (stopExisting) { if (!createdNew) stopSignal.Set(); return; }
                if (releaseExisting) { if (!createdNew) releaseSignal.Set(); return; }
                if (!createdNew)
                {
                    if (attachPort != 0 || settings.ShouldOpenExistingInstance(isStartupLaunch, forceSilent, toastActivated))
                    {
                        openSignal.Set();
                    }
                    return;
                }

                bool startSilent = attachPort == 0 && settings.ShouldStartSilent(isStartupLaunch, forceSilent, toastActivated);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayAppContext(settings, runtimeDir, startSilent, openSignal, stopSignal, releaseSignal, attachPort));
            }
        }
    }
}
