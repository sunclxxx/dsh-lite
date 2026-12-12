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
                var items = WebDeskTrayPopup.CreateMenu(true, true, false, null, null, null, null, null, null);
                using (var popup = new WebDeskTrayPopup(items, dark, 1.0f))
                {
                    popup.SetPlugins(new[] {
                        new TrayPluginRow("example-a", "示例插件 A", true) { Enabled = false },
                        new TrayPluginRow("example-b", "示例插件 B", true) { Enabled = true }
                    }, row => {}, id => {});
                    // A bottom-right tray normally opens the plugin menu on the left.
                    popup.Location = new Point(500, 0);
                    var work = new Rectangle(0, 0, popup.Right, popup.Height);
                    popup.PositionPlugins(work);
                    popup.UpdateMetrics("运行中 · 3080", "窗口已隐藏", Color.FromArgb(34, 197, 94), "0", 0,
                        new MemorySample { Shell = 25L << 20, Service = 345L << 20, Helpers = 64L << 20 }, false, 0, 0);
                    using (var idle = new Bitmap(popup.ClientSize.Width, popup.ClientSize.Height, PixelFormat.Format32bppArgb))
                    {
                        popup.RenderToBitmap(idle, -1);
                        idle.Save(Path.Combine(outDir, "preview_idle_" + suffix + ".png"), ImageFormat.Png);
                    }
                    popup.OpenPlugins(false);
                    popup.PositionPlugins(work);
                    var flyout = popup.PluginMenu;
                    using (var preview = new Bitmap(popup.Right - flyout.Left, popup.Height, PixelFormat.Format32bppArgb))
                    using (var main = new Bitmap(popup.Width, popup.Height))
                    using (var plugins = new Bitmap(flyout.Width, flyout.Height))
                    using (var g = Graphics.FromImage(preview))
                    {
                        popup.RenderToBitmap(main, -1);
                        flyout.RenderToBitmap(plugins, -1);
                        g.DrawImageUnscaled(main, popup.Left - flyout.Left, 0);
                        g.DrawImageUnscaled(plugins, 0, flyout.Top - popup.Top);
                        preview.Save(Path.Combine(outDir, "preview_plugins_" + suffix + ".png"), ImageFormat.Png);
                    }
                    popup.ClosePlugins();
                    popup.SetTasks(new List<TrayTaskRow> {
                        new TrayTaskRow { Title = "整理项目文档 · Edit", Category = "待审批", Waiting = true, SessionId = "1" },
                        new TrayTaskRow { Title = "数据分析方案", Category = "待回复", Waiting = true, SessionId = "2" },
                        new TrayTaskRow { Title = "运行测试 · npm", Category = "后台作业", SessionId = "3" }
                    }, row => {});
                    using (var bmp = new Bitmap(popup.ClientSize.Width, popup.ClientSize.Height, PixelFormat.Format32bppArgb))
                    {
                        popup.UpdateMetrics("运行中 · 3080", "窗口已隐藏", Color.FromArgb(34, 197, 94), "3", 2,
                            new MemorySample { Shell = 25L << 20, Service = 345L << 20, Helpers = 143L << 20 }, false, 2, 1);
                        popup.RenderToBitmap(bmp, 3);
                        bmp.Save(Path.Combine(outDir, "preview_menu_" + suffix + ".png"), ImageFormat.Png);
                    }
                }

                var rtDir = ResolveRuntimeDir();
                var appIcoPath = Path.Combine(rtDir, "app.ico");
                var appPngPath = Path.Combine(rtDir, "app-256.png");
                Image appPng = File.Exists(appPngPath) ? Image.FromFile(appPngPath) : null;
                try
                {
                    using (var ico = NativeUi.LoadManagedIcon(appIcoPath, 32))
                    using (var titleBar = new WebDeskTitleBar(dark, null, null, null, 1.0f, lockDpi: true, icon: ico))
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
