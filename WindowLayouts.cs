// WindowLayouts.cs - part of Setup Switcher.
// Remembers where the windows are for each display layout (the set of displays that are on) and
// puts them back when that layout comes back, e.g. Discord on the right monitor at the desk.
//
// Windows are matched by their handle, so a window keeps its place as long as it stays open, and
// windows opened or closed in between are left alone. A program that was closed and opened again
// is matched by its exe and window class, but only when that is unambiguous (one window of it on
// each side). Positions are stored per display (relative to its work area), in
// state\<layout>.windows, for example state\DELA1E7+DELD0D9.windows.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SetupSwitcher
{
    static class WinNative
    {
        public const uint GW_OWNER = 4;
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x80;
        public const int WS_EX_APPWINDOW = 0x40000;
        public const int DWMWA_CLOAKED = 14;
        public const int SW_MAXIMIZE = 3;
        public const int SW_SHOWMINIMIZED = 2;
        public const int SW_SHOWNOACTIVATE = 4;
        public const int SW_SHOWMINNOACTIVE = 7;
        public const int WPF_RESTORETOMAXIMIZED = 2;
        public const uint MONITOR_DEFAULTTOPRIMARY = 1;
        public const uint MONITOR_DEFAULTTONEAREST = 2;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPLACEMENT
        {
            public int length;
            public int flags;
            public int showCmd;
            public POINT ptMinPosition;
            public POINT ptMaxPosition;
            public RECT rcNormalPosition;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] public static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")] public static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);
        [DllImport("user32.dll")] public static extern bool SetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
        [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
        [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
    }

    // Where a window was in a layout
    class SavedWindow
    {
        public long Handle;
        public string Exe = "", Class = "", State = "normal", Monitor = "", Title = "";
        public WinNative.RECT Rect;   // normal position, relative to the top-left of the display's work area
    }

    // A window that is open now
    class OpenWindow
    {
        public IntPtr Handle;
        public string Exe = "", Class = "", Title = "";
        public int ExStyle;
    }

    static class WindowLayouts
    {
        // Not windows of their own: the desktop, the taskbars and parts of the shell
        static readonly HashSet<string> SkipClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
            "NotifyIconOverflowWindow", "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland"
        };

        static string FilePath(string layout)
        {
            return Path.Combine(Displays.StateDir, layout + ".windows");
        }

        // Save where the open windows are, for this layout. Programs that are closed now keep the
        // place they had (one window each), so they go back there when they are opened again.
        public static void Save(string layout)
        {
            if (string.IsNullOrEmpty(layout)) return;
            IntPtr dpi = EnterPerMonitorDpi();
            try
            {
                Dictionary<string, WinNative.MONITORINFOEX> monitors = Monitors();
                var entries = new List<SavedWindow>();
                var programs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (OpenWindow w in OpenWindows())
                {
                    SavedWindow s = Capture(w, monitors);
                    if (s == null) continue;
                    entries.Add(s);
                    programs.Add(s.Exe + "|" + s.Class);
                }
                foreach (SavedWindow s in Load(layout))
                {
                    if (entries.Count >= 200) break;
                    if (programs.Add(s.Exe + "|" + s.Class)) entries.Add(s);
                }
                Write(layout, entries);
            }
            finally
            {
                LeaveDpi(dpi);
            }
        }

        // Put the windows back where they were in this layout. only: just this window (for tests).
        // Returns how many windows were moved.
        public static int Restore(string layout, IntPtr only)
        {
            List<SavedWindow> saved = Load(layout);
            if (saved.Count == 0) return 0;
            IntPtr dpi = EnterPerMonitorDpi();
            try
            {
                Dictionary<string, WinNative.MONITORINFOEX> monitors = Monitors();
                List<OpenWindow> open = OpenWindows();
                var match = new Dictionary<IntPtr, SavedWindow>();
                var used = new HashSet<SavedWindow>();

                // 1) the same window, still open
                foreach (OpenWindow w in open)
                {
                    SavedWindow s = saved.Find(x => !used.Contains(x) && x.Handle == w.Handle.ToInt64() && SameProgram(x, w));
                    if (s == null) continue;
                    match[w.Handle] = s;
                    used.Add(s);
                }
                // 2) a program that was closed and opened again: if there is one window of it on each side
                foreach (OpenWindow w in open)
                {
                    if (match.ContainsKey(w.Handle)) continue;
                    List<SavedWindow> candidates = saved.FindAll(x => !used.Contains(x) && SameProgram(x, w) && !StillOpen(x));
                    int unmatched = open.FindAll(o => !match.ContainsKey(o.Handle) && o.Exe.Equals(w.Exe, StringComparison.OrdinalIgnoreCase) &&
                                                      o.Class == w.Class).Count;
                    if (candidates.Count != 1 || unmatched != 1) continue;
                    match[w.Handle] = candidates[0];
                    used.Add(candidates[0]);
                }

                // bottom of the z-order first, so the windows stay in the same order
                int moved = 0;
                for (int i = open.Count - 1; i >= 0; i--)
                {
                    SavedWindow s;
                    if (only != IntPtr.Zero && open[i].Handle != only) continue;
                    if (!match.TryGetValue(open[i].Handle, out s)) continue;
                    try { if (Put(open[i], s, monitors)) moved++; } catch { }
                }
                return moved;
            }
            finally
            {
                LeaveDpi(dpi);
            }
        }

        // ---- after Windows starts ----

        // The windows of the last session, to put back while Windows starts and the programs open
        // their windows. null if there is nothing to do: no saved positions for this layout, or a
        // saved window is still open (Setup Switcher was only restarted, not Windows).
        public static StartupRestore BeginStartup(string layout)
        {
            if (string.IsNullOrEmpty(layout)) return null;
            List<SavedWindow> saved = Load(layout);
            if (saved.Count == 0 || saved.Exists(StillOpen)) return null;
            return new StartupRestore(layout, saved);
        }

        public class StartupRestore
        {
            public readonly string Layout;
            readonly List<SavedWindow> saved;
            // windows already put in place: the saved window used, when, and how many times
            readonly Dictionary<IntPtr, Placed> placed = new Dictionary<IntPtr, Placed>();

            class Placed
            {
                public SavedWindow Saved;
                public DateTime At;
                public int Times;
            }

            public StartupRestore(string layout, List<SavedWindow> saved)
            {
                Layout = layout;
                this.saved = saved;
            }

            // Put the windows that appeared since the last call where they were in the last session.
            // Each window is placed when it first appears and once more 4 seconds later (programs
            // often move their window themselves while they start); after that it is left alone.
            // Windows are matched by program and window class, a window with the same title first.
            public int Step()
            {
                IntPtr dpi = EnterPerMonitorDpi();
                try
                {
                    Dictionary<string, WinNative.MONITORINFOEX> monitors = Monitors();
                    List<OpenWindow> open = OpenWindows();

                    // a window that closed again (a splash screen, for example) frees its saved place
                    foreach (IntPtr h in new List<IntPtr>(placed.Keys))
                        if (!WinNative.IsWindow(h)) placed.Remove(h);
                    var used = new HashSet<SavedWindow>();
                    foreach (Placed p in placed.Values) used.Add(p.Saved);

                    // new windows: first the ones with the same title as a saved window, then the rest
                    var fresh = new Dictionary<IntPtr, SavedWindow>();
                    for (int pass = 0; pass < 2; pass++)
                    {
                        foreach (OpenWindow w in open)
                        {
                            if (placed.ContainsKey(w.Handle) || fresh.ContainsKey(w.Handle)) continue;
                            SavedWindow s = saved.Find(x => !used.Contains(x) && SameProgram(x, w) && (pass == 1 || x.Title == w.Title));
                            if (s == null) continue;
                            fresh[w.Handle] = s;
                            used.Add(s);
                        }
                    }

                    int moved = 0;
                    for (int i = open.Count - 1; i >= 0; i--)   // bottom of the z-order first
                    {
                        OpenWindow w = open[i];
                        Placed p;
                        SavedWindow s;
                        if (fresh.TryGetValue(w.Handle, out s))
                        {
                            p = new Placed();
                            p.Saved = s;
                            p.At = DateTime.Now;
                            p.Times = 1;
                            placed[w.Handle] = p;
                            try { if (Put(w, s, monitors)) moved++; } catch { }
                        }
                        else if (placed.TryGetValue(w.Handle, out p) && p.Times < 2 && (DateTime.Now - p.At).TotalSeconds >= 4)
                        {
                            p.Times++;
                            try { if (Put(w, p.Saved, monitors)) moved++; } catch { }
                        }
                    }
                    return moved;
                }
                finally
                {
                    LeaveDpi(dpi);
                }
            }
        }

        public static void Forget()
        {
            if (!Directory.Exists(Displays.StateDir)) return;
            foreach (string f in Directory.GetFiles(Displays.StateDir, "*.windows"))
                try { File.Delete(f); } catch { }
        }

        // ---- reading and moving windows ----

        static SavedWindow Capture(OpenWindow w, Dictionary<string, WinNative.MONITORINFOEX> monitors)
        {
            var wp = new WinNative.WINDOWPLACEMENT();
            wp.length = Marshal.SizeOf(typeof(WinNative.WINDOWPLACEMENT));
            if (!WinNative.GetWindowPlacement(w.Handle, ref wp)) return null;

            var s = new SavedWindow();
            s.Handle = w.Handle.ToInt64();
            s.Exe = w.Exe;
            s.Class = w.Class;
            s.Title = w.Title;
            WinNative.RECT rect;
            IntPtr monitor;
            if (wp.showCmd == WinNative.SW_SHOWMINIMIZED)
            {
                s.State = "min";
                rect = FromWorkspace(wp.rcNormalPosition, w.ExStyle);
                monitor = WinNative.MonitorFromRect(ref rect, WinNative.MONITOR_DEFAULTTONEAREST);
            }
            else if (WinNative.IsZoomed(w.Handle))
            {
                s.State = "max";
                rect = FromWorkspace(wp.rcNormalPosition, w.ExStyle);
                monitor = WinNative.MonitorFromWindow(w.Handle, WinNative.MONITOR_DEFAULTTONEAREST);
            }
            else
            {
                // where it is now (a snapped window's "normal" position is where it was before snapping)
                if (!WinNative.GetWindowRect(w.Handle, out rect)) return null;
                monitor = WinNative.MonitorFromRect(ref rect, WinNative.MONITOR_DEFAULTTONEAREST);
            }
            string key = KeyOf(monitor, monitors);
            if (key == null) return null;
            WinNative.RECT work = monitors[key].rcWork;
            s.Monitor = key;
            s.Rect = Offset(rect, -work.Left, -work.Top);
            return s;
        }

        // Returns true if the window was moved
        static bool Put(OpenWindow w, SavedWindow s, Dictionary<string, WinNative.MONITORINFOEX> monitors)
        {
            WinNative.MONITORINFOEX mi;
            if (!monitors.TryGetValue(s.Monitor, out mi)) return false;     // that display is off now
            if (WinNative.IsHungAppWindow(w.Handle)) return false;
            WinNative.RECT target = Offset(s.Rect, mi.rcWork.Left, mi.rcWork.Top);

            var wp = new WinNative.WINDOWPLACEMENT();
            wp.length = Marshal.SizeOf(typeof(WinNative.WINDOWPLACEMENT));
            if (!WinNative.GetWindowPlacement(w.Handle, ref wp)) return false;
            bool min = wp.showCmd == WinNative.SW_SHOWMINIMIZED;
            bool max = !min && WinNative.IsZoomed(w.Handle);
            WinNative.RECT normal = FromWorkspace(wp.rcNormalPosition, w.ExStyle);
            WinNative.RECT now;
            WinNative.GetWindowRect(w.Handle, out now);

            // already there?
            if (s.State == "max" && max && KeyOf(WinNative.MonitorFromWindow(w.Handle, WinNative.MONITOR_DEFAULTTONEAREST), monitors) == s.Monitor)
                return false;
            if (s.State != "max" && !min && !max && Near(now, target)) return false;
            if (min && Near(normal, target)) return false;
            if (s.State == "min" && max) return false;   // it was minimized there: leave a maximized window alone

            wp.flags = min && s.State == "max" ? WinNative.WPF_RESTORETOMAXIMIZED : 0;
            wp.rcNormalPosition = ToWorkspace(target, w.ExStyle);
            wp.showCmd = min ? WinNative.SW_SHOWMINNOACTIVE : WinNative.SW_SHOWNOACTIVATE;
            if (!WinNative.SetWindowPlacement(w.Handle, ref wp)) return false;
            if (s.State == "max" && !min) WinNative.ShowWindowAsync(w.Handle, WinNative.SW_MAXIMIZE);
            return true;
        }

        // Top-level windows as in Alt+Tab, top of the z-order first
        static List<OpenWindow> OpenWindows()
        {
            var list = new List<OpenWindow>();
            WinNative.EnumWindows((h, l) =>
            {
                if (!WinNative.IsWindowVisible(h)) return true;
                if (WinNative.GetWindow(h, WinNative.GW_OWNER) != IntPtr.Zero) return true;
                int ex = WinNative.GetWindowLong(h, WinNative.GWL_EXSTYLE);
                if ((ex & WinNative.WS_EX_TOOLWINDOW) != 0 && (ex & WinNative.WS_EX_APPWINDOW) == 0) return true;
                int cloaked;
                if (WinNative.DwmGetWindowAttribute(h, WinNative.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return true;
                string title = Text(h);
                if (title.Length == 0) return true;
                string cls = ClassName(h);
                if (SkipClasses.Contains(cls)) return true;
                var w = new OpenWindow();
                w.Handle = h;
                w.Exe = ExeName(h);
                w.Class = cls;
                w.Title = title;
                w.ExStyle = ex;
                list.Add(w);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        static bool SameProgram(SavedWindow s, OpenWindow w)
        {
            return s.Exe.Equals(w.Exe, StringComparison.OrdinalIgnoreCase) && s.Class == w.Class;
        }

        // The saved window's handle still belongs to the same program (open but hidden, for example)
        static bool StillOpen(SavedWindow s)
        {
            var h = new IntPtr(s.Handle);
            return WinNative.IsWindow(h) && ExeName(h).Equals(s.Exe, StringComparison.OrdinalIgnoreCase) && ClassName(h) == s.Class;
        }

        static string Text(IntPtr h)
        {
            var sb = new StringBuilder(512);
            WinNative.GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        static string ClassName(IntPtr h)
        {
            var sb = new StringBuilder(256);
            WinNative.GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        static string ExeName(IntPtr h)
        {
            uint pid;
            WinNative.GetWindowThreadProcessId(h, out pid);
            IntPtr p = WinNative.OpenProcess(WinNative.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (p == IntPtr.Zero) return "pid" + pid;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return WinNative.QueryFullProcessImageName(p, 0, sb, ref size) ? Path.GetFileName(sb.ToString()) : "pid" + pid;
            }
            finally
            {
                WinNative.CloseHandle(p);
            }
        }

        // ---- displays ----

        // Display ID -> monitor (its area and work area), for the displays that are on
        static Dictionary<string, WinNative.MONITORINFOEX> Monitors()
        {
            Dictionary<string, string> gdi = Displays.ActiveGdiNames();
            var result = new Dictionary<string, WinNative.MONITORINFOEX>(StringComparer.OrdinalIgnoreCase);
            WinNative.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr dc, ref WinNative.RECT r, IntPtr data) =>
            {
                WinNative.MONITORINFOEX mi = Info(h);
                string key;
                if (mi.szDevice != null && gdi.TryGetValue(mi.szDevice, out key)) result[key] = mi;
                return true;
            }, IntPtr.Zero);
            return result;
        }

        static string KeyOf(IntPtr monitor, Dictionary<string, WinNative.MONITORINFOEX> monitors)
        {
            string device = Info(monitor).szDevice;
            foreach (var kv in monitors)
                if (string.Equals(kv.Value.szDevice, device, StringComparison.OrdinalIgnoreCase)) return kv.Key;
            return null;
        }

        static WinNative.MONITORINFOEX Info(IntPtr monitor)
        {
            var mi = new WinNative.MONITORINFOEX();
            mi.cbSize = Marshal.SizeOf(typeof(WinNative.MONITORINFOEX));
            WinNative.GetMonitorInfo(monitor, ref mi);
            return mi;
        }

        // GetWindowPlacement / SetWindowPlacement use "workspace" coordinates: relative to the work
        // area of the main display (they differ from screen coordinates when the taskbar is at the
        // top or left), except for tool windows.
        static WinNative.RECT FromWorkspace(WinNative.RECT r, int exStyle)
        {
            WinNative.POINT o = WorkspaceOrigin(exStyle);
            return Offset(r, o.X, o.Y);
        }

        static WinNative.RECT ToWorkspace(WinNative.RECT r, int exStyle)
        {
            WinNative.POINT o = WorkspaceOrigin(exStyle);
            return Offset(r, -o.X, -o.Y);
        }

        static WinNative.POINT WorkspaceOrigin(int exStyle)
        {
            var o = new WinNative.POINT();
            if ((exStyle & WinNative.WS_EX_TOOLWINDOW) != 0) return o;
            WinNative.MONITORINFOEX mi = Info(WinNative.MonitorFromPoint(new WinNative.POINT(), WinNative.MONITOR_DEFAULTTOPRIMARY));
            o.X = mi.rcWork.Left - mi.rcMonitor.Left;
            o.Y = mi.rcWork.Top - mi.rcMonitor.Top;
            return o;
        }

        static WinNative.RECT Offset(WinNative.RECT r, int dx, int dy)
        {
            r.Left += dx;
            r.Right += dx;
            r.Top += dy;
            r.Bottom += dy;
            return r;
        }

        static bool Near(WinNative.RECT a, WinNative.RECT b)
        {
            return Math.Abs(a.Left - b.Left) <= 2 && Math.Abs(a.Top - b.Top) <= 2 &&
                   Math.Abs(a.Right - b.Right) <= 2 && Math.Abs(a.Bottom - b.Bottom) <= 2;
        }

        // Real pixels on every display, whatever their scale (Setup Switcher itself is only "system DPI aware")
        static IntPtr EnterPerMonitorDpi()
        {
            try { return WinNative.SetThreadDpiAwarenessContext(new IntPtr(-4)); }   // PER_MONITOR_AWARE_V2
            catch { return IntPtr.Zero; }
        }

        static void LeaveDpi(IntPtr previous)
        {
            if (previous == IntPtr.Zero) return;
            try { WinNative.SetThreadDpiAwarenessContext(previous); } catch { }
        }

        // ---- file ----

        static List<SavedWindow> Load(string layout)
        {
            var list = new List<SavedWindow>();
            string path = FilePath(layout);
            if (!File.Exists(path)) return list;
            try
            {
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    if (line.StartsWith("#")) continue;
                    string[] f = line.Split('\t');
                    if (f.Length < 10) continue;
                    var s = new SavedWindow();
                    long h;
                    int l, t, r, b;
                    if (!long.TryParse(f[0], out h) || !int.TryParse(f[5], out l) || !int.TryParse(f[6], out t) ||
                        !int.TryParse(f[7], out r) || !int.TryParse(f[8], out b)) continue;
                    s.Handle = h;
                    s.Exe = f[1];
                    s.Class = f[2];
                    s.State = f[3];
                    s.Monitor = f[4];
                    s.Rect.Left = l;
                    s.Rect.Top = t;
                    s.Rect.Right = r;
                    s.Rect.Bottom = b;
                    s.Title = f[9];
                    list.Add(s);
                }
            }
            catch { }
            return list;
        }

        static void Write(string layout, List<SavedWindow> entries)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Window positions for the displays " + layout + ", saved by Setup Switcher.");
            sb.AppendLine("# handle, program, window class, state, display, left, top, right, bottom (relative to the display's work area), title");
            foreach (SavedWindow s in entries)
            {
                sb.Append(s.Handle).Append('\t').Append(s.Exe).Append('\t').Append(s.Class).Append('\t')
                  .Append(s.State).Append('\t').Append(s.Monitor).Append('\t')
                  .Append(s.Rect.Left).Append('\t').Append(s.Rect.Top).Append('\t')
                  .Append(s.Rect.Right).Append('\t').Append(s.Rect.Bottom).Append('\t')
                  .Append(s.Title.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')).AppendLine();
            }
            string path = FilePath(layout);
            string text = sb.ToString();
            if (File.Exists(path) && File.ReadAllText(path, Encoding.UTF8) == text) return;   // nothing moved
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
    }
}
