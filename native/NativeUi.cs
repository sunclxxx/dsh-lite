using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DshWebDesk
{
    internal static class NativeUi
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadImage(IntPtr hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);

        [DllImport("user32.dll")]
        private static extern uint TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);

        [DllImport("user32.dll")]
        private static extern bool EnableMenuItem(IntPtr hMenu, uint uIDEnableItem, uint uEnable);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const int MDT_EFFECTIVE_DPI = 0;

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_TEXT_COLOR = 36;
        private const int DWMWCP_DEFAULT = 0;
        private const int DWMWCP_ROUND = 2;
        private const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);
        private const uint IMAGE_ICON = 1;
        private const uint LR_LOADFROMFILE = 0x0010;
        private const uint WM_SETICON = 0x0080;

        private static string _uiFontName;

        public const int SM_CXFRAME = 32;
        public const int SM_CYFRAME = 33;
        public const int SM_CXPADDEDBORDER = 92;
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_FRAMECHANGED = 0x0020;

        public static void ShowSystemMenuAtCursor(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                IntPtr hMenu = GetSystemMenu(hwnd, false);
                if (hMenu == IntPtr.Zero) return;
                bool zoomed = IsZoomed(hwnd);
                const uint MF_BYCOMMAND = 0x0000;
                const uint MF_ENABLED = 0x0000;
                const uint MF_GRAYED = 0x0001;
                const uint SC_RESTORE = 0xF120;
                const uint SC_MOVE = 0xF010;
                const uint SC_SIZE = 0xF000;
                const uint SC_MINIMIZE = 0xF020;
                const uint SC_MAXIMIZE = 0xF030;
                const uint SC_CLOSE = 0xF060;
                const uint WM_SYSCOMMAND = 0x0112;
                const uint TPM_RIGHTBUTTON = 0x0002;
                const uint TPM_RETURNCMD = 0x0100;

                EnableMenuItem(hMenu, SC_RESTORE, MF_BYCOMMAND | (zoomed ? MF_ENABLED : MF_GRAYED));
                EnableMenuItem(hMenu, SC_MOVE, MF_BYCOMMAND | (zoomed ? MF_GRAYED : MF_ENABLED));
                EnableMenuItem(hMenu, SC_SIZE, MF_BYCOMMAND | (zoomed ? MF_GRAYED : MF_ENABLED));
                EnableMenuItem(hMenu, SC_MINIMIZE, MF_BYCOMMAND | MF_ENABLED);
                EnableMenuItem(hMenu, SC_MAXIMIZE, MF_BYCOMMAND | (zoomed ? MF_GRAYED : MF_ENABLED));
                EnableMenuItem(hMenu, SC_CLOSE, MF_BYCOMMAND | MF_ENABLED);

                var pt = Cursor.Position;
                SetForegroundWindow(hwnd);
                uint cmd = TrackPopupMenu(hMenu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, 0, hwnd, IntPtr.Zero);
                if (cmd != 0)
                {
                    SendMessage(hwnd, WM_SYSCOMMAND, (IntPtr)cmd, IntPtr.Zero);
                }
            }
            catch { }
        }

        public static void EnableDpiAwareness()
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
                if (SetProcessDpiAwarenessContext((IntPtr)(-4))) return;
            }
            catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        public static int GetSystemMetricForWindow(IntPtr hwnd, int index)
        {
            try
            {
                uint dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : GetDpiForSystem();
                if (dpi >= 96 && dpi <= 480) return GetSystemMetricsForDpi(index, dpi);
            }
            catch { }
            return GetSystemMetrics(index);
        }

        public static float GetDpiScale(IntPtr hwnd)
        {
            try
            {
                uint dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : GetDpiForSystem();
                if (dpi >= 96 && dpi <= 480) return dpi / 96.0f;
            }
            catch { }
            return 1.0f;
        }

        public static float GetDpiScaleForPoint(Point pt)
        {
            try
            {
                IntPtr hmon = MonitorFromPoint(new POINT { X = pt.X, Y = pt.Y }, MONITOR_DEFAULTTONEAREST);
                if (hmon != IntPtr.Zero)
                {
                    uint dpiX, dpiY;
                    if (GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, out dpiX, out dpiY) == 0 &&
                        dpiX >= 96 && dpiX <= 480)
                    {
                        return dpiX / 96.0f;
                    }
                }
            }
            catch { }
            return GetDpiScale(IntPtr.Zero);
        }

        public static int Scale(int px, float dpiScale)
        {
            return (int)Math.Round(px * dpiScale);
        }

        public static string UiFontName
        {
            get
            {
                if (_uiFontName == null) _uiFontName = ResolveInstalledFont("Microsoft YaHei UI", "Segoe UI Variable Text", "Segoe UI");
                return _uiFontName;
            }
        }

        private static string ResolveInstalledFont(params string[] preferred)
        {
            try
            {
                using (var installed = new InstalledFontCollection())
                {
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var fam in installed.Families) names.Add(fam.Name);
                    foreach (var p in preferred) if (names.Contains(p)) return p;
                }
            }
            catch { }
            return preferred[preferred.Length - 1];
        }

        public static int ToColorRef(Color c)
        {
            return c.R | (c.G << 8) | (c.B << 16);
        }

        public static void DestroyIconSafe(ref IntPtr hIcon)
        {
            if (hIcon != IntPtr.Zero)
            {
                try { DestroyIcon(hIcon); } catch { }
                hIcon = IntPtr.Zero;
            }
        }

        public static void ApplyWindowIconFromFile(IntPtr hwnd, string icoPath, out IntPtr hSmallIcon, out IntPtr hBigIcon)
        {
            hSmallIcon = IntPtr.Zero;
            hBigIcon = IntPtr.Zero;
            if (hwnd == IntPtr.Zero || string.IsNullOrEmpty(icoPath) || !File.Exists(icoPath)) return;
            try
            {
                float scale = GetDpiScale(hwnd);
                int smallSz = Scale(16, scale);
                int bigSz = Scale(32, scale);
                IntPtr hSmall = LoadImage(IntPtr.Zero, icoPath, IMAGE_ICON, smallSz, smallSz, LR_LOADFROMFILE);
                IntPtr hBig = LoadImage(IntPtr.Zero, icoPath, IMAGE_ICON, bigSz, bigSz, LR_LOADFROMFILE);
                if (hSmall != IntPtr.Zero)
                {
                    SendMessage(hwnd, WM_SETICON, IntPtr.Zero, hSmall);
                    hSmallIcon = hSmall;
                }
                if (hBig != IntPtr.Zero)
                {
                    SendMessage(hwnd, WM_SETICON, (IntPtr)1, hBig);
                    hBigIcon = hBig;
                }
            }
            catch { }
        }

        public static Icon LoadManagedIcon(string icoPath, int sizePx)
        {
            if (string.IsNullOrEmpty(icoPath) || !File.Exists(icoPath)) return null;
            try
            {
                IntPtr hIcon = LoadImage(IntPtr.Zero, icoPath, IMAGE_ICON, sizePx, sizePx, LR_LOADFROMFILE);
                if (hIcon != IntPtr.Zero)
                {
                    using (var temp = Icon.FromHandle(hIcon))
                    {
                        var clone = (Icon)temp.Clone();
                        DestroyIcon(hIcon);
                        return clone;
                    }
                }
            }
            catch { }
            try { return new Icon(icoPath, sizePx, sizePx); } catch { }
            return null;
        }

        public static bool IsWindowForeground(Form form)
        {
            if (form == null || form.IsDisposed || !form.Visible || form.WindowState == FormWindowState.Minimized)
                return false;
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            return fg == form.Handle || IsChild(form.Handle, fg);
        }

        public static bool IsSystemDarkMode()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        var val = key.GetValue("AppsUseLightTheme");
                        if (val is int) return ((int)val) == 0;
                    }
                }
            }
            catch { }
            return true;
        }

        // Standard resizable window chrome: let Win11 natively manage corner rounding & crisp 1px border
        // so windowed <-> maximized transitions have ZERO border width jump!
        public static void ApplyStandardWindowChrome(IntPtr hwnd, bool dark)
        {
            if (hwnd == IntPtr.Zero) return;
            var pal = new NeutralPalette(dark);
            try
            {
                int useDark = dark ? 1 : 0;
                if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref useDark, sizeof(int));
                }

                int cornerDefault = DWMWCP_DEFAULT;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerDefault, sizeof(int));

                int borderDefault = DWMWA_COLOR_DEFAULT;
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderDefault, sizeof(int));

                int caption = ToColorRef(pal.Canvas);
                int text = ToColorRef(pal.TextPrimary);
                DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
                DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, sizeof(int));
            }
            catch { }
        }

        // Frameless Win11 popup chrome (tray menu & floating toast): native smooth rounded corners + subtle border + shadow
        public static void ApplyPopupChrome(IntPtr hwnd, bool dark, Color borderColor)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int useDark = dark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
                int corner = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
                int border = ToColorRef(borderColor);
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
            }
            catch { }
        }

        public static GraphicsPath CreateRoundedRectPath(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2f;
            if (d <= 0.5f) { path.AddRectangle(bounds); return path; }
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void DrawTextClean(
            Graphics g,
            string text,
            Font font,
            RectangleF bounds,
            Color color,
            StringAlignment hAlign,
            StringAlignment vAlign,
            bool singleLine)
        {
            if (string.IsNullOrEmpty(text)) return;
            using (var brush = new SolidBrush(color))
            using (var sf = CreateStringFormat(hAlign, vAlign, singleLine))
            {
                g.DrawString(text, font, brush, bounds, sf);
            }
        }

        private static StringFormat CreateStringFormat(StringAlignment hAlign, StringAlignment vAlign, bool singleLine)
        {
            var sf = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = hAlign,
                LineAlignment = vAlign,
                HotkeyPrefix = HotkeyPrefix.None,
                Trimming = StringTrimming.EllipsisCharacter
            };
            sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
            if (singleLine)
            {
                sf.FormatFlags |= StringFormatFlags.NoWrap;
            }
            return sf;
        }

    }

    internal sealed class ProcessJob : IDisposable
    {
        private IntPtr _handle;

        public ProcessJob()
        {
            _handle = CreateJobObject(IntPtr.Zero, null);
            if (_handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());

            var extended = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                }
            };

            int length = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr ptr = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.StructureToPtr(extended, ptr, false);
                if (!SetInformationJobObject(_handle, JobObjectInfoType.ExtendedLimitInformation, ptr, (uint)length))
                {
                    var error = new Win32Exception(Marshal.GetLastWin32Error());
                    Dispose();
                    throw error;
                }
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        public bool AddProcess(Process process)
        {
            if (_handle == IntPtr.Zero || process == null || process.HasExited) return false;
            return AssignProcessToJobObject(_handle, process.Handle);
        }

        // Two DWORD counts followed by an array of pointer-sized process IDs.
        // Query just our Job, including plug-in helpers and nested children.
        public int[] GetProcessIds()
        {
            for (int capacity = 32; capacity <= 4096; capacity *= 2)
            {
                var data = new byte[8 + IntPtr.Size * capacity];
                if (!QueryInformationJobObject(_handle, 3, data, (uint)data.Length, IntPtr.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 234) continue; // ERROR_MORE_DATA
                    throw new Win32Exception(error);
                }
                int count = BitConverter.ToInt32(data, 4);
                if (count < BitConverter.ToInt32(data, 0) || count > capacity) continue;
                var ids = new int[count];
                for (int i = 0; i < count; i++)
                    ids[i] = BitConverter.ToInt32(data, 8 + i * IntPtr.Size);
                return ids;
            }
            throw new InvalidOperationException("Job process list too large.");
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryInformationJobObject(IntPtr job, int type, [Out] byte[] data, uint length, IntPtr returned);

        public void Dispose()
        {
            if (_handle != IntPtr.Zero) { CloseHandle(_handle); _handle = IntPtr.Zero; }
        }

        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
        private enum JobObjectInfoType { ExtendedLimitInformation = 9 }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr hJob, JobObjectInfoType infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
