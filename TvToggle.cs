// TV Toggle - turn your "3rd display" (every display that is not one of your main displays)
// on and off from the notification area. Each time it is turned off, its resolution, refresh rate,
// HDR state and position are saved, and they are restored when it is turned back on.
// While the TV is the default playback device, TV Toggle also keeps its HDMI audio output active
// (see AudioKeepAlive.cs), so Dolby Atmos / DTS:X do not cut off the start of sounds.
//
// Build:  build.ps1   (uses the csc.exe that ships with the .NET Framework; nothing to install)
// Usage:  TvToggle.exe                 stay in the notification area (left-click = toggle, right-click = menu)
//         TvToggle.exe toggle|on|off   switch once and exit
//         TvToggle.exe status          list displays and saved settings
//         TvToggle.exe save            save the current settings of the 3rd display(s)
//         add --dry-run to have Windows validate a change without applying it
//
// Files next to the exe:
//   settings.ini     which displays are "main" (always on); every other display is a 3rd display;
//                    TV audio keep-alive settings (keepAudio, audioDevice, audioSignal)
//   state\<ID>.txt   settings of each 3rd display, saved when TV Toggle turns it off
//   audio-keepalive.log   what the TV audio keep-alive did

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TvToggle
{
    static class App
    {
        public const string Name = "TV Toggle";
        public static string Dir { get { return AppDomain.CurrentDomain.BaseDirectory; } }
    }

    // ------------------------------------------------------------------------------------------
    // Win32 display configuration API
    // ------------------------------------------------------------------------------------------
    static class Native
    {
        public const uint QDC_ALL_PATHS = 0x1;
        public const uint QDC_ONLY_ACTIVE_PATHS = 0x2;

        public const uint SDC_TOPOLOGY_SUPPLIED = 0x10;
        public const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x20;
        public const uint SDC_VALIDATE = 0x40;
        public const uint SDC_APPLY = 0x80;
        public const uint SDC_SAVE_TO_DATABASE = 0x200;
        public const uint SDC_ALLOW_CHANGES = 0x400;
        public const uint SDC_ALLOW_PATH_ORDER_CHANGES = 0x2000;

        public const uint DISPLAYCONFIG_PATH_ACTIVE = 0x1;
        public const uint DISPLAYCONFIG_PATH_SUPPORT_VIRTUAL_MODE = 0x8;
        public const uint MODE_IDX_INVALID = 0xFFFFFFFF;
        public const uint MODE_INFO_TYPE_SOURCE = 1;
        public const uint MODE_INFO_TYPE_TARGET = 2;
        public const int ERROR_INSUFFICIENT_BUFFER = 122;

        public const int DEVICE_INFO_GET_TARGET_NAME = 2;
        public const int DEVICE_INFO_GET_ADVANCED_COLOR_INFO = 9;
        public const int DEVICE_INFO_SET_ADVANCED_COLOR_STATE = 10;
        public const int DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2 = 15;
        public const int DEVICE_INFO_SET_HDR_STATE = 16;

        [StructLayout(LayoutKind.Sequential)]
        public struct LUID { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RATIONAL { public uint Numerator; public uint Denominator; }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_SOURCE_INFO
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_TARGET_INFO
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;
            public uint outputTechnology;
            public uint rotation;
            public uint scaling;
            public RATIONAL refreshRate;
            public uint scanLineOrdering;
            public int targetAvailable;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_INFO
        {
            public PATH_SOURCE_INFO sourceInfo;
            public PATH_TARGET_INFO targetInfo;
            public uint flags;
        }

        // DISPLAYCONFIG_MODE_INFO (64 bytes). The union is kept as raw data so it round-trips intact;
        // a few fields are overlaid for display purposes.
        [StructLayout(LayoutKind.Explicit, Size = 64)]
        public struct MODE_INFO
        {
            [FieldOffset(0)] public uint infoType;
            [FieldOffset(4)] public uint id;
            [FieldOffset(8)] public LUID adapterId;
            [FieldOffset(16)] public ulong raw0;
            [FieldOffset(24)] public ulong raw1;
            [FieldOffset(32)] public ulong raw2;
            [FieldOffset(40)] public ulong raw3;
            [FieldOffset(48)] public ulong raw4;
            [FieldOffset(56)] public ulong raw5;
            // source mode (infoType == 1)
            [FieldOffset(16)] public uint srcWidth;
            [FieldOffset(20)] public uint srcHeight;
            [FieldOffset(28)] public int srcX;
            [FieldOffset(32)] public int srcY;
            // target mode (infoType == 2): DISPLAYCONFIG_VIDEO_SIGNAL_INFO
            [FieldOffset(32)] public uint tgtVSyncNum;
            [FieldOffset(36)] public uint tgtVSyncDen;
            [FieldOffset(40)] public uint tgtActiveCx;
            [FieldOffset(44)] public uint tgtActiveCy;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DEVICE_INFO_HEADER
        {
            public int type;
            public int size;
            public LUID adapterId;
            public uint id;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct TARGET_DEVICE_NAME
        {
            public DEVICE_INFO_HEADER header;
            public uint flags;
            public uint outputTechnology;
            public ushort edidManufactureId;
            public ushort edidProductCodeId;
            public uint connectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ADVANCED_COLOR_INFO
        {
            public DEVICE_INFO_HEADER header;
            public uint value; // bit0 supported, bit1 enabled
            public uint colorEncoding;
            public uint bitsPerColorChannel;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ADVANCED_COLOR_INFO_2
        {
            public DEVICE_INFO_HEADER header;
            public uint value; // bit4 HDR supported, bit5 HDR enabled by the user
            public uint colorEncoding;
            public uint bitsPerColorChannel;
            public uint activeColorMode;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SET_STATE
        {
            public DEVICE_INFO_HEADER header;
            public uint value;
        }

        [DllImport("user32.dll")]
        public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

        [DllImport("user32.dll")]
        public static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] PATH_INFO[] pathArray,
            ref uint numModeInfoArrayElements, [Out] MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

        [DllImport("user32.dll")]
        public static extern int SetDisplayConfig(uint numPathArrayElements, [In] PATH_INFO[] pathArray,
            uint numModeInfoArrayElements, [In] MODE_INFO[] modeInfoArray, uint flags);

        [DllImport("user32.dll")]
        public static extern int DisplayConfigGetDeviceInfo(ref TARGET_DEVICE_NAME requestPacket);

        [DllImport("user32.dll")]
        public static extern int DisplayConfigGetDeviceInfo(ref ADVANCED_COLOR_INFO requestPacket);

        [DllImport("user32.dll")]
        public static extern int DisplayConfigGetDeviceInfo(ref ADVANCED_COLOR_INFO_2 requestPacket);

        [DllImport("user32.dll")]
        public static extern int DisplayConfigSetDeviceInfo(ref SET_STATE setPacket);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll")]
        public static extern uint GetFileType(IntPtr hFile);
    }

    // ------------------------------------------------------------------------------------------
    // Entry point / command line
    // ------------------------------------------------------------------------------------------
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Out.Init();
            string cmd = "tray";
            foreach (string a in args)
            {
                string s = a.TrimStart('-', '/').ToLowerInvariant();
                if (s == "dry-run" || s == "dryrun" || s == "validate") Displays.DryRun = true;
                else cmd = s;
            }

            try
            {
                switch (cmd)
                {
                    case "tray": return TrayApp.Run();
                    case "toggle": Displays.Toggle(); return 0;
                    case "on": Displays.TurnOn(); return 0;
                    case "off": Displays.TurnOff(); return 0;
                    case "list":
                    case "status": Out.Show(Displays.Report()); return 0;
                    case "save": Out.Show(Displays.SaveActiveExtras()); return 0;
                    default:
                        Out.Show("Usage: TvToggle.exe [tray|toggle|on|off|status|save] [--dry-run]");
                        return 2;
                }
            }
            catch (Exception ex)
            {
                Out.Fail(ex.Message);
                return 1;
            }
            finally
            {
                Out.Flush();
            }
        }
    }

    // Writes to stdout only when it is redirected (pipe/file); otherwise uses message boxes or nothing.
    static class Out
    {
        static TextWriter stdout;

        public static void Init()
        {
            IntPtr h = Native.GetStdHandle(-11);
            if (h == IntPtr.Zero || h == new IntPtr(-1)) return;
            uint type = Native.GetFileType(h);
            if (type != 1 && type != 2 && type != 3) return;
            try { stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)); }
            catch { stdout = null; }
        }

        public static void Log(string text)
        {
            if (stdout != null) stdout.WriteLine(text);
        }

        public static void Show(string text)
        {
            if (stdout != null) stdout.WriteLine(text);
            else MessageBox.Show(text, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static void Fail(string text)
        {
            if (stdout != null) stdout.WriteLine("Error: " + text);
            else MessageBox.Show(text, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        public static void Flush()
        {
            if (stdout != null) stdout.Flush();
        }
    }

    // ------------------------------------------------------------------------------------------
    // Settings: which displays are main displays
    // ------------------------------------------------------------------------------------------
    class Settings
    {
        public readonly HashSet<string> Main = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool Exists;
        public bool KeepAudio = true;                              // keep the TV's audio output active
        public string AudioDevice = AudioKeepAlive.DefaultDevice;  // playback device to keep active
        public bool AudioFaint = true;                             // faint signal (true) or digital silence
        public bool AudioAlways;                                   // also when it is not the default output

        public static string FilePath { get { return Path.Combine(App.Dir, "settings.ini"); } }

        public static Settings Load()
        {
            var s = new Settings();
            if (!File.Exists(FilePath)) return s;
            s.Exists = true;
            foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
            {
                string t = line.Trim();
                if (t.Length == 0 || t.StartsWith("#") || t.StartsWith(";")) continue;
                int eq = t.IndexOf('=');
                if (eq <= 0) continue;
                string k = t.Substring(0, eq).Trim();
                string v = t.Substring(eq + 1).Trim();
                if (k.Equals("main", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string id in v.Split(',', ';', ' '))
                        if (id.Trim().Length > 0) s.Main.Add(id.Trim());
                }
                else if (k.Equals("keepAudio", StringComparison.OrdinalIgnoreCase))
                {
                    string b = v.ToLowerInvariant();
                    s.KeepAudio = !(b == "off" || b == "0" || b == "false" || b == "no");
                }
                else if (k.Equals("audioDevice", StringComparison.OrdinalIgnoreCase))
                {
                    if (v.Length > 0) s.AudioDevice = v;
                }
                else if (k.Equals("audioSignal", StringComparison.OrdinalIgnoreCase))
                {
                    s.AudioFaint = !v.Equals("silent", StringComparison.OrdinalIgnoreCase);
                }
                else if (k.Equals("audioWhen", StringComparison.OrdinalIgnoreCase))
                {
                    s.AudioAlways = v.Equals("connected", StringComparison.OrdinalIgnoreCase);
                }
            }
            return s;
        }

        public void Save()
        {
            var ids = new List<string>(Main);
            ids.Sort(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            sb.AppendLine("# TV Toggle settings");
            sb.AppendLine("# Main displays always stay on. Every other display is a \"3rd display\" that");
            sb.AppendLine("# TV Toggle turns on and off. The IDs are shown in TV Toggle > Settings > Displays.");
            sb.AppendLine("main=" + string.Join(",", ids.ToArray()));
            sb.AppendLine();
            sb.AppendLine("# Keep the TV's audio output active while it is the default playback device, so");
            sb.AppendLine("# Dolby Atmos / DTS:X do not cut off the start of sounds (on/off).");
            sb.AppendLine("keepAudio=" + (KeepAudio ? "on" : "off"));
            sb.AppendLine("# Playback device to keep active, as named in Windows sound settings.");
            sb.AppendLine("audioDevice=" + AudioDevice);
            sb.AppendLine("# faint = inaudible -96 dBFS signal (needed for Dolby Atmos), silent = digital silence.");
            sb.AppendLine("audioSignal=" + (AudioFaint ? "faint" : "silent"));
            sb.AppendLine("# default = only while it is the default playback device, connected = whenever it is connected.");
            sb.AppendLine("audioWhen=" + (AudioAlways ? "connected" : "default"));
            File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(true));
            Exists = true;
        }

        // Send the TV audio settings to the keep-alive.
        public void ApplyAudio()
        {
            AudioKeepAlive.Configure(KeepAudio, AudioDevice, AudioFaint, AudioAlways);
        }

        // Change TV audio settings: load, change, save and apply them.
        public static void UpdateAudio(Action<Settings> change)
        {
            Settings s = Load();
            change(s);
            s.Save();
            s.ApplyAudio();
        }
    }

    // ------------------------------------------------------------------------------------------
    // Saved settings of one display (resolution, refresh rate, HDR, position)
    // ------------------------------------------------------------------------------------------
    class DisplayState
    {
        public string Key = "", Name = "", DevicePath = "";
        public DateTime SavedAt = DateTime.MinValue;
        public Native.MODE_INFO SourceMode;   // resolution and desktop position
        public Native.MODE_INFO TargetMode;   // output signal (refresh rate, timing)
        public uint Rotation, Scaling, RefreshNum, RefreshDen, ScanLine, PathFlags;
        public int Hdr = -1;                  // 1 on, 0 off, -1 unknown

        public double Hz
        {
            get { return TargetMode.tgtVSyncDen != 0 ? TargetMode.tgtVSyncNum / (double)TargetMode.tgtVSyncDen : 0; }
        }

        public string Short()
        {
            string hz = Hz > 0 ? Math.Round(Hz).ToString(CultureInfo.InvariantCulture) : "?";
            return SourceMode.srcWidth + "x" + SourceMode.srcHeight + " " + hz + "Hz" + (Hdr == 1 ? " HDR" : "");
        }

        public string Summary()
        {
            return Short() + (Hdr == 0 ? " (HDR off)" : "") + ", position (" + SourceMode.srcX + ", " + SourceMode.srcY + ")";
        }

        public string RotationText()
        {
            switch (Rotation)
            {
                case 2: return "90°";
                case 3: return "180°";
                case 4: return "270°";
                default: return "0° (landscape)";
            }
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var sb = new StringBuilder();
            sb.AppendLine("# Saved by TV Toggle when this display was turned off. Used to restore it.");
            sb.AppendLine("# " + Name + ": " + Summary());
            sb.AppendLine("key=" + Key);
            sb.AppendLine("name=" + Name);
            sb.AppendLine("path=" + DevicePath);
            sb.AppendLine("savedAt=" + SavedAt.ToString("s", CultureInfo.InvariantCulture));
            sb.AppendLine("source=" + ToHex(SourceMode));
            sb.AppendLine("target=" + ToHex(TargetMode));
            sb.AppendLine("rotation=" + Rotation);
            sb.AppendLine("scaling=" + Scaling);
            sb.AppendLine("refreshNum=" + RefreshNum);
            sb.AppendLine("refreshDen=" + RefreshDen);
            sb.AppendLine("scanLine=" + ScanLine);
            sb.AppendLine("pathFlags=" + PathFlags);
            sb.AppendLine("hdr=" + Hdr);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        public static DisplayState Load(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string s = line.Trim();
                    if (s.Length == 0 || s.StartsWith("#")) continue;
                    int eq = s.IndexOf('=');
                    if (eq > 0) d[s.Substring(0, eq).Trim()] = s.Substring(eq + 1).Trim();
                }
                var st = new DisplayState();
                st.SourceMode = FromHex(d["source"]);
                st.TargetMode = FromHex(d["target"]);
                if (st.SourceMode.infoType != Native.MODE_INFO_TYPE_SOURCE || st.TargetMode.infoType != Native.MODE_INFO_TYPE_TARGET)
                    return null;
                st.Rotation = uint.Parse(d["rotation"]);
                st.Scaling = uint.Parse(d["scaling"]);
                st.RefreshNum = uint.Parse(d["refreshNum"]);
                st.RefreshDen = uint.Parse(d["refreshDen"]);
                st.ScanLine = uint.Parse(d["scanLine"]);
                st.PathFlags = uint.Parse(d["pathFlags"]);
                string v;
                st.Hdr = d.TryGetValue("hdr", out v) ? int.Parse(v) : -1;
                st.Key = d.TryGetValue("key", out v) ? v : Path.GetFileNameWithoutExtension(path);
                st.Name = d.TryGetValue("name", out v) ? v : st.Key;
                st.DevicePath = d.TryGetValue("path", out v) ? v : "";
                DateTime at;
                if (d.TryGetValue("savedAt", out v) && DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out at))
                    st.SavedAt = at;
                else
                    st.SavedAt = File.GetLastWriteTime(path);
                return st;
            }
            catch
            {
                return null; // unreadable: ignore it and let Windows pick the settings
            }
        }

        static string ToHex(Native.MODE_INFO m)
        {
            int size = Marshal.SizeOf(typeof(Native.MODE_INFO));
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(m, buf, false);
                var b = new byte[size];
                Marshal.Copy(buf, b, 0, size);
                return BitConverter.ToString(b).Replace("-", "");
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        static Native.MODE_INFO FromHex(string hex)
        {
            int size = Marshal.SizeOf(typeof(Native.MODE_INFO));
            if (hex.Length != size * 2) throw new FormatException();
            var b = new byte[size];
            for (int i = 0; i < size; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.Copy(b, 0, buf, size);
                return (Native.MODE_INFO)Marshal.PtrToStructure(buf, typeof(Native.MODE_INFO));
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }

    // A display as shown in the tray and in Properties
    class DisplayInfo
    {
        public string Key = "", Name = "", DevicePath = "";
        public uint OutputTech;
        public bool Connected, Active, IsMain;
        public DisplayState Current, Saved;

        public string StatusText
        {
            get { return Active ? "On" : Connected ? "Off" : "Not connected"; }
        }
    }

    // ------------------------------------------------------------------------------------------
    // Turning 3rd displays on and off
    // ------------------------------------------------------------------------------------------
    static class Displays
    {
        public static bool DryRun;

        const string NotConnected = "No 3rd display is connected. Turn the TV on and check the cable.";

        static Settings settings = new Settings();
        static readonly Dictionary<string, Native.TARGET_DEVICE_NAME> nameCache =
            new Dictionary<string, Native.TARGET_DEVICE_NAME>();

        public static string StateDir { get { return Path.Combine(App.Dir, "state"); } }

        public static string StateFile(string key)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) key = key.Replace(c, '_');
            return Path.Combine(StateDir, key + ".txt");
        }

        // Start of every operation: re-read settings and forget cached display names.
        static void Begin()
        {
            nameCache.Clear();
            settings = Settings.Load();
            if (!settings.Exists)
            {
                // First run without settings.ini: treat the primary display as the only main display.
                Native.MODE_INFO[] modes;
                foreach (var p in Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes))
                {
                    uint si = p.sourceInfo.modeInfoIdx;
                    if (si < modes.Length && modes[si].srcX == 0 && modes[si].srcY == 0) settings.Main.Add(HardwareKey(p));
                }
                settings.Save();
            }
        }

        static bool IsExtra(Native.PATH_INFO p)
        {
            return !settings.Main.Contains(HardwareKey(p));
        }

        public static void Toggle()
        {
            Begin();
            Native.MODE_INFO[] modes;
            bool anyOn = false;
            foreach (var p in Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes))
                if (IsExtra(p)) { anyOn = true; break; }
            if (anyOn) TurnOffCore(); else TurnOnCore();
        }

        public static void TurnOn() { Begin(); TurnOnCore(); }
        public static void TurnOff() { Begin(); TurnOffCore(); }

        static void TurnOffCore()
        {
            Native.MODE_INFO[] modes;
            Native.PATH_INFO[] active = Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes);

            var keep = new List<Native.PATH_INFO>();
            var off = new List<Native.PATH_INFO>();
            foreach (var p in active) { if (IsExtra(p)) off.Add(p); else keep.Add(p); }

            if (off.Count == 0) { Out.Log("The 3rd display is already off."); return; }
            if (keep.Count == 0)
                throw new InvalidOperationException("That would turn off every display, so nothing was changed. Check which displays are main displays in Properties.");

            // Save each display's current settings so they can be restored when it is turned back on.
            foreach (var p in off)
            {
                DisplayState st = CaptureState(p, modes);
                if (st == null) continue;
                if (DryRun) Out.Log("[validate] would save " + st.Name + ": " + st.Summary());
                else st.Save(StateFile(st.Key));
            }

            // 1) keep the remaining displays exactly as they are
            Native.MODE_INFO[] newModes;
            Native.PATH_INFO[] paths = Remap(keep, modes, out newModes);
            int r1 = Apply("off/current-layout", paths, newModes,
                Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_ALLOW_CHANGES | Native.SDC_SAVE_TO_DATABASE);
            if (r1 == 0) { Done("off"); return; }

            // 2) use the layout Windows remembers for this set of displays
            int r2 = Apply("off/saved-layout", StripModes(keep), null,
                Native.SDC_TOPOLOGY_SUPPLIED | Native.SDC_ALLOW_PATH_ORDER_CHANGES);
            if (r2 == 0) { Done("off"); return; }

            throw new Win32Exception(r1, "Windows refused the display change (error " + r1 + " / " + r2 + ").");
        }

        static void TurnOnCore()
        {
            Native.MODE_INFO[] modes;
            Native.PATH_INFO[] active = Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes);

            var basePaths = new List<Native.PATH_INFO>();
            var activeTargets = new HashSet<string>();
            foreach (var p in active)
            {
                activeTargets.Add(TargetKey(p));
                if (DryRun && IsExtra(p)) continue; // validate as if it were off
                basePaths.Add(p);
            }

            // Pick a free video output (source) for every 3rd display that is connected but off.
            Native.MODE_INFO[] allModes;
            Native.PATH_INFO[] all = Query(Native.QDC_ALL_PATHS, out allModes);
            var chosen = new List<Native.PATH_INFO>();
            var used = new List<Native.PATH_INFO>(basePaths);
            var done = new HashSet<string>();
            var waiting = new HashSet<string>();
            foreach (var p in all)
            {
                if (p.targetInfo.targetAvailable == 0 || !IsExtra(p)) continue;
                string tk = TargetKey(p);
                if (done.Contains(tk)) continue;
                if (!DryRun && activeTargets.Contains(tk)) { done.Add(tk); continue; }
                waiting.Add(tk);
                if (SourceInUse(used, p)) continue;
                var c = p;
                c.flags = Native.DISPLAYCONFIG_PATH_ACTIVE;
                c.sourceInfo.modeInfoIdx = Native.MODE_IDX_INVALID;
                c.targetInfo.modeInfoIdx = Native.MODE_IDX_INVALID;
                chosen.Add(c);
                used.Add(c);
                done.Add(tk);
                waiting.Remove(tk);
            }

            if (done.Count == 0 && waiting.Count == 0) throw new InvalidOperationException(NotConnected);
            if (chosen.Count == 0)
            {
                if (waiting.Count > 0) throw new InvalidOperationException("The graphics card has no free output for the 3rd display.");
                Out.Log("The 3rd display is already on.");
                return;
            }

            // 0) restore the settings saved when each display was turned off
            var states = new List<DisplayState>();
            Native.MODE_INFO[] baseModes;
            var exact = new List<Native.PATH_INFO>(Remap(basePaths, modes, out baseModes));
            var modeList = new List<Native.MODE_INFO>(baseModes);
            int savedCount = 0;
            foreach (var c in chosen)
            {
                DisplayState st = DisplayState.Load(StateFile(HardwareKey(c)));
                if (st == null && DryRun) st = FindActiveState(active, modes, TargetKey(c));
                states.Add(st);
                var p = c;
                if (st != null) { savedCount++; ApplyState(ref p, st, modeList); }
                exact.Add(p);
            }
            if (savedCount > 0)
            {
                int r0 = savedCount == chosen.Count
                    ? Apply("on/restore-exact", exact.ToArray(), modeList.ToArray(),
                        Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_SAVE_TO_DATABASE)
                    : -1;
                if (r0 != 0)
                    r0 = Apply("on/restore-adjusted", exact.ToArray(), modeList.ToArray(),
                        Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_ALLOW_CHANGES | Native.SDC_SAVE_TO_DATABASE);
                if (r0 == 0) { AfterOn(chosen, states); return; }
            }

            // 1) the layout Windows remembers from the last time these displays were used together
            var topo = new List<Native.PATH_INFO>(basePaths);
            topo.AddRange(chosen);
            int r1 = Apply("on/saved-layout", StripModes(topo), null,
                Native.SDC_TOPOLOGY_SUPPLIED | Native.SDC_ALLOW_PATH_ORDER_CHANGES);
            if (r1 == 0) { AfterOn(chosen, states); return; }

            // 2) keep the current displays as they are and let Windows pick the new display's mode
            Native.MODE_INFO[] curModes;
            var withNew = new List<Native.PATH_INFO>(Remap(basePaths, modes, out curModes));
            withNew.AddRange(chosen);
            int r2 = Apply("on/current-layout", withNew.ToArray(), curModes,
                Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_ALLOW_CHANGES | Native.SDC_SAVE_TO_DATABASE);
            if (r2 == 0) { AfterOn(chosen, states); return; }

            // 3) let Windows pick every mode
            int r3 = Apply("on/auto-modes", StripModes(topo), null,
                Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_ALLOW_CHANGES | Native.SDC_SAVE_TO_DATABASE);
            if (r3 == 0) { AfterOn(chosen, states); return; }

            throw new Win32Exception(r1, "Windows refused the display change (error " + r1 + " / " + r2 + " / " + r3 + ").");
        }

        static void ApplyState(ref Native.PATH_INFO p, DisplayState st, List<Native.MODE_INFO> modeList)
        {
            Native.MODE_INFO sm = st.SourceMode;
            sm.id = p.sourceInfo.id;
            sm.adapterId = p.sourceInfo.adapterId;
            Native.MODE_INFO tm = st.TargetMode;
            tm.id = p.targetInfo.id;
            tm.adapterId = p.targetInfo.adapterId;
            p.sourceInfo.modeInfoIdx = (uint)modeList.Count; modeList.Add(sm);
            p.targetInfo.modeInfoIdx = (uint)modeList.Count; modeList.Add(tm);
            p.targetInfo.rotation = st.Rotation;
            p.targetInfo.scaling = st.Scaling;
            p.targetInfo.refreshRate.Numerator = st.RefreshNum;
            p.targetInfo.refreshRate.Denominator = st.RefreshDen;
            p.targetInfo.scanLineOrdering = st.ScanLine;
            p.flags = (st.PathFlags & ~Native.DISPLAYCONFIG_PATH_SUPPORT_VIRTUAL_MODE) | Native.DISPLAYCONFIG_PATH_ACTIVE;
        }

        static void AfterOn(List<Native.PATH_INFO> chosen, List<DisplayState> states)
        {
            for (int i = 0; i < chosen.Count; i++)
            {
                DisplayState st = states[i];
                if (st != null && st.Hdr >= 0) RestoreHdr(HardwareKey(chosen[i]), st.Hdr, st.Name);
            }
            if (!DryRun)
            {
                Native.MODE_INFO[] modes;
                foreach (var p in Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes))
                {
                    if (!IsExtra(p)) continue;
                    DisplayState now = CaptureState(p, modes);
                    if (now != null) Out.Log("Now: " + now.Name + " " + now.Summary());
                }
            }
            Done("on");
        }

        static void Done(string state)
        {
            Out.Log((DryRun ? "[validate only] " : "") + "3rd display turned " + state + ".");
        }

        // ---- HDR ----

        static void RestoreHdr(string key, int want, string name)
        {
            for (int i = 0; i < 20; i++)
            {
                Native.MODE_INFO[] modes;
                foreach (var p in Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes))
                {
                    if (!string.Equals(HardwareKey(p), key, StringComparison.OrdinalIgnoreCase)) continue;
                    int now = GetHdr(p.targetInfo.adapterId, p.targetInfo.id);
                    if (now < 0) break;
                    if (now == want) { Out.Log(name + ": HDR " + OnOff(now) + " (kept by Windows)"); return; }
                    if (DryRun) { Out.Log("[validate] would turn HDR " + OnOff(want) + " on " + name); return; }
                    bool ok = SetHdr(p.targetInfo.adapterId, p.targetInfo.id, want == 1);
                    Out.Log(name + ": turned HDR " + OnOff(want) + (ok ? "" : " - FAILED"));
                    return;
                }
                System.Threading.Thread.Sleep(250);
            }
            Out.Log(name + ": could not read the HDR state.");
        }

        // 1 = HDR on, 0 = off, -1 = unknown
        static int GetHdr(Native.LUID adapter, uint targetId)
        {
            var i2 = new Native.ADVANCED_COLOR_INFO_2();
            i2.header.type = Native.DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2;
            i2.header.size = Marshal.SizeOf(typeof(Native.ADVANCED_COLOR_INFO_2));
            i2.header.adapterId = adapter;
            i2.header.id = targetId;
            if (Native.DisplayConfigGetDeviceInfo(ref i2) == 0) return ((i2.value >> 5) & 1) != 0 ? 1 : 0;

            var i1 = new Native.ADVANCED_COLOR_INFO();
            i1.header.type = Native.DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
            i1.header.size = Marshal.SizeOf(typeof(Native.ADVANCED_COLOR_INFO));
            i1.header.adapterId = adapter;
            i1.header.id = targetId;
            if (Native.DisplayConfigGetDeviceInfo(ref i1) == 0) return ((i1.value >> 1) & 1) != 0 ? 1 : 0;
            return -1;
        }

        static bool SetHdr(Native.LUID adapter, uint targetId, bool on)
        {
            var s = new Native.SET_STATE();
            s.header.type = Native.DEVICE_INFO_SET_HDR_STATE;
            s.header.size = Marshal.SizeOf(typeof(Native.SET_STATE));
            s.header.adapterId = adapter;
            s.header.id = targetId;
            s.value = on ? 1u : 0u;
            if (Native.DisplayConfigSetDeviceInfo(ref s) == 0) return true;
            s.header.type = Native.DEVICE_INFO_SET_ADVANCED_COLOR_STATE; // older Windows
            return Native.DisplayConfigSetDeviceInfo(ref s) == 0;
        }

        static string OnOff(int v) { return v == 1 ? "on" : "off"; }

        // ---- Information for the tray, Properties and the command line ----

        public static List<DisplayInfo> Enumerate()
        {
            Begin();
            Native.MODE_INFO[] amodes, allModes;
            Native.PATH_INFO[] active = Query(Native.QDC_ONLY_ACTIVE_PATHS, out amodes);
            Native.PATH_INFO[] all = Query(Native.QDC_ALL_PATHS, out allModes);

            var result = new List<DisplayInfo>();
            var seenTargets = new HashSet<string>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in all)
            {
                if (p.targetInfo.targetAvailable == 0) continue;
                string tk = TargetKey(p);
                if (!seenTargets.Add(tk)) continue;
                Native.TARGET_DEVICE_NAME t = TargetName(p);
                var d = new DisplayInfo();
                d.Key = HardwareKey(p);
                d.Name = DisplayName(t);
                d.DevicePath = t.monitorDevicePath;
                d.OutputTech = t.outputTechnology;
                d.Connected = true;
                d.IsMain = settings.Main.Contains(d.Key);
                foreach (var a in active)
                {
                    if (TargetKey(a) != tk) continue;
                    d.Active = true;
                    d.Current = CaptureState(a, amodes);
                    break;
                }
                d.Saved = DisplayState.Load(StateFile(d.Key));
                seenKeys.Add(d.Key);
                result.Add(d);
            }

            // Displays that are not connected right now but have saved settings
            if (Directory.Exists(StateDir))
            {
                foreach (string f in Directory.GetFiles(StateDir, "*.txt"))
                {
                    DisplayState st = DisplayState.Load(f);
                    if (st == null || seenKeys.Contains(st.Key)) continue;
                    var d = new DisplayInfo();
                    d.Key = st.Key;
                    d.Name = st.Name;
                    d.DevicePath = st.DevicePath;
                    d.Saved = st;
                    d.IsMain = settings.Main.Contains(st.Key);
                    seenKeys.Add(st.Key);
                    result.Add(d);
                }
            }
            return result;
        }

        public static List<DisplayInfo> ConnectedExtras()
        {
            var r = new List<DisplayInfo>();
            foreach (var d in Enumerate()) if (d.Connected && !d.IsMain) r.Add(d);
            return r;
        }

        public static string Report()
        {
            var sb = new StringBuilder();
            List<DisplayInfo> list = Enumerate();
            sb.AppendLine("Main displays: " + string.Join(", ", new List<string>(settings.Main).ToArray()));
            sb.AppendLine("(* = 3rd display, turned on/off by TV Toggle)");
            foreach (var d in list)
            {
                sb.Append(d.IsMain ? "  " : "* ");
                sb.Append(d.Name + "  [" + d.StatusText + "]");
                if (d.Connected) sb.Append("  " + OutputName(d.OutputTech));
                if (d.Current != null) sb.Append("  now: " + d.Current.Short());
                if (d.Saved != null) sb.Append("  saved: " + d.Saved.Summary());
                sb.AppendLine("   (ID " + d.Key + ")");
            }
            return sb.ToString();
        }

        public static string SaveActiveExtras()
        {
            Begin();
            Native.MODE_INFO[] modes;
            var sb = new StringBuilder();
            foreach (var p in Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes))
            {
                if (!IsExtra(p)) continue;
                DisplayState st = CaptureState(p, modes);
                if (st == null) continue;
                st.Save(StateFile(st.Key));
                sb.AppendLine("Saved " + st.Name + ": " + st.Summary());
            }
            if (sb.Length == 0) throw new InvalidOperationException("No 3rd display is on, so there is nothing to save.");
            return sb.ToString();
        }

        public static string OutputName(uint tech)
        {
            switch (tech)
            {
                case 0: return "VGA";
                case 4: return "DVI";
                case 5: return "HDMI";
                case 10: return "DisplayPort";
                case 11: return "DisplayPort (built-in)";
                case 15: return "Wireless (Miracast)";
                case 16: return "USB / indirect";
                case 0x80000000: return "Built-in";
                default: return "Other (" + tech + ")";
            }
        }

        // ---- Display Config helpers ----

        static DisplayState CaptureState(Native.PATH_INFO p, Native.MODE_INFO[] modes)
        {
            uint si = p.sourceInfo.modeInfoIdx, ti = p.targetInfo.modeInfoIdx;
            if (si >= modes.Length || ti >= modes.Length) return null;
            Native.TARGET_DEVICE_NAME t = TargetName(p);
            var st = new DisplayState();
            st.Key = HardwareKey(p);
            st.Name = DisplayName(t);
            st.DevicePath = t.monitorDevicePath;
            st.SavedAt = DateTime.Now;
            st.SourceMode = modes[si];
            st.TargetMode = modes[ti];
            st.Rotation = p.targetInfo.rotation;
            st.Scaling = p.targetInfo.scaling;
            st.RefreshNum = p.targetInfo.refreshRate.Numerator;
            st.RefreshDen = p.targetInfo.refreshRate.Denominator;
            st.ScanLine = p.targetInfo.scanLineOrdering;
            st.PathFlags = p.flags;
            st.Hdr = GetHdr(p.targetInfo.adapterId, p.targetInfo.id);
            return st;
        }

        static DisplayState FindActiveState(Native.PATH_INFO[] active, Native.MODE_INFO[] modes, string targetKey)
        {
            foreach (var p in active) if (TargetKey(p) == targetKey) return CaptureState(p, modes);
            return null;
        }

        static Native.PATH_INFO[] Query(uint flags, out Native.MODE_INFO[] modes)
        {
            for (int attempt = 0; ; attempt++)
            {
                uint np, nm;
                int r = Native.GetDisplayConfigBufferSizes(flags, out np, out nm);
                if (r != 0) throw new Win32Exception(r);
                var paths = new Native.PATH_INFO[np];
                modes = new Native.MODE_INFO[nm];
                r = Native.QueryDisplayConfig(flags, ref np, paths, ref nm, modes, IntPtr.Zero);
                if (r == Native.ERROR_INSUFFICIENT_BUFFER && attempt < 5) continue; // configuration changed meanwhile
                if (r != 0) throw new Win32Exception(r);
                Array.Resize(ref paths, (int)np);
                Array.Resize(ref modes, (int)nm);
                return paths;
            }
        }

        static int Apply(string label, Native.PATH_INFO[] paths, Native.MODE_INFO[] modes, uint flags)
        {
            if (DryRun) flags = (flags & ~Native.SDC_SAVE_TO_DATABASE) | Native.SDC_VALIDATE;
            else flags |= Native.SDC_APPLY;
            uint nm = modes == null ? 0u : (uint)modes.Length;
            int r = Native.SetDisplayConfig((uint)paths.Length, paths, nm, nm == 0 ? null : modes, flags);
            Out.Log((DryRun ? "[validate] " : "") + label + ": paths=" + paths.Length + " modes=" + nm +
                " flags=0x" + flags.ToString("X") + " -> " + (r == 0 ? "OK" : "error " + r));
            return r;
        }

        // Copy only the modes the given paths use into a new array, fixing up the indexes.
        static Native.PATH_INFO[] Remap(List<Native.PATH_INFO> src, Native.MODE_INFO[] modes, out Native.MODE_INFO[] newModes)
        {
            var list = new List<Native.MODE_INFO>();
            var map = new Dictionary<uint, uint>();
            Native.PATH_INFO[] result = src.ToArray();
            for (int i = 0; i < result.Length; i++)
            {
                result[i].sourceInfo.modeInfoIdx = MapIdx(result[i].sourceInfo.modeInfoIdx, modes, list, map);
                result[i].targetInfo.modeInfoIdx = MapIdx(result[i].targetInfo.modeInfoIdx, modes, list, map);
            }
            newModes = list.ToArray();
            return result;
        }

        static uint MapIdx(uint idx, Native.MODE_INFO[] modes, List<Native.MODE_INFO> list, Dictionary<uint, uint> map)
        {
            if (idx == Native.MODE_IDX_INVALID || idx >= modes.Length) return Native.MODE_IDX_INVALID;
            uint n;
            if (!map.TryGetValue(idx, out n))
            {
                n = (uint)list.Count;
                list.Add(modes[idx]);
                map[idx] = n;
            }
            return n;
        }

        static Native.PATH_INFO[] StripModes(List<Native.PATH_INFO> src)
        {
            Native.PATH_INFO[] result = src.ToArray();
            for (int i = 0; i < result.Length; i++)
            {
                result[i].flags = Native.DISPLAYCONFIG_PATH_ACTIVE;
                result[i].sourceInfo.modeInfoIdx = Native.MODE_IDX_INVALID;
                result[i].targetInfo.modeInfoIdx = Native.MODE_IDX_INVALID;
            }
            return result;
        }

        static bool SourceInUse(List<Native.PATH_INFO> paths, Native.PATH_INFO candidate)
        {
            foreach (var p in paths)
            {
                if (p.sourceInfo.adapterId.LowPart == candidate.sourceInfo.adapterId.LowPart &&
                    p.sourceInfo.adapterId.HighPart == candidate.sourceInfo.adapterId.HighPart &&
                    p.sourceInfo.id == candidate.sourceInfo.id)
                    return true;
            }
            return false;
        }

        // Identifies one connection (changes when the graphics driver restarts)
        static string TargetKey(Native.PATH_INFO p)
        {
            return p.targetInfo.adapterId.HighPart.ToString("X") + ":" + p.targetInfo.adapterId.LowPart.ToString("X") + ":" + p.targetInfo.id;
        }

        // Identifies the display model, e.g. "TOL9653" (stable across reboots and ports)
        static string HardwareKey(Native.PATH_INFO p)
        {
            string path = TargetName(p).monitorDevicePath;
            if (!string.IsNullOrEmpty(path))
            {
                string[] parts = path.Split('#');
                if (parts.Length >= 2 && parts[1].Length > 0) return parts[1].ToUpperInvariant();
            }
            return "TARGET-" + p.targetInfo.id;
        }

        static string DisplayName(Native.TARGET_DEVICE_NAME t)
        {
            return string.IsNullOrEmpty(t.monitorFriendlyDeviceName) ? "Unknown display" : t.monitorFriendlyDeviceName;
        }

        static Native.TARGET_DEVICE_NAME TargetName(Native.PATH_INFO p)
        {
            string key = TargetKey(p);
            Native.TARGET_DEVICE_NAME t;
            if (nameCache.TryGetValue(key, out t)) return t;

            t = new Native.TARGET_DEVICE_NAME();
            t.header.type = Native.DEVICE_INFO_GET_TARGET_NAME;
            t.header.size = Marshal.SizeOf(typeof(Native.TARGET_DEVICE_NAME));
            t.header.adapterId = p.targetInfo.adapterId;
            t.header.id = p.targetInfo.id;
            if (Native.DisplayConfigGetDeviceInfo(ref t) != 0)
            {
                t.monitorFriendlyDeviceName = "";
                t.monitorDevicePath = "";
            }
            if (t.monitorFriendlyDeviceName == null) t.monitorFriendlyDeviceName = "";
            if (t.monitorDevicePath == null) t.monitorDevicePath = "";
            nameCache[key] = t;
            return t;
        }
    }

    // ------------------------------------------------------------------------------------------
    // Notification area icon
    // ------------------------------------------------------------------------------------------
    class TrayApp : ApplicationContext
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "TvToggle";

        readonly NotifyIcon icon;
        readonly ToolStripMenuItem toggleItem;
        readonly ToolStripMenuItem autoStartItem;
        readonly ToolStripMenuItem audioStatusItem;
        readonly ToolStripMenuItem keepAudioItem;
        readonly ToolStripMenuItem audioDeviceItem;
        readonly Icon iconOn, iconOff;
        readonly System.Threading.SynchronizationContext ui;
        readonly System.Windows.Forms.Timer debounce;
        PropertiesForm props;
        bool busy;

        public static int Run()
        {
            bool created;
            using (var mutex = new System.Threading.Mutex(true, @"Local\TvToggleTray", out created))
            {
                if (!created) return 0; // already running
                try { File.Delete(Path.Combine(App.Dir, "TvToggle.old.exe")); } catch { } // left over from an update
                try { Native.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.Run(new TrayApp());
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        TrayApp()
        {
            iconOn = MakeIcon(true);
            iconOff = MakeIcon(false);

            var menu = new ContextMenuStrip();
            toggleItem = new ToolStripMenuItem("Toggle 3rd display", null, delegate { Toggle(); });
            toggleItem.Font = new Font(toggleItem.Font, FontStyle.Bold);
            autoStartItem = new ToolStripMenuItem("Start with Windows", null, delegate { SetAutoStart(!autoStartItem.Checked); });
            audioStatusItem = new ToolStripMenuItem("TV audio");
            audioStatusItem.Enabled = false;
            keepAudioItem = new ToolStripMenuItem("Keep TV audio active", null, delegate { SetKeepAudio(!keepAudioItem.Checked); });
            audioDeviceItem = new ToolStripMenuItem("TV audio device");
            audioDeviceItem.DropDownItems.Add("(loading)");
            audioDeviceItem.DropDownOpening += delegate { FillAudioDevices(); };
            menu.Items.Add(toggleItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(audioStatusItem);
            menu.Items.Add(keepAudioItem);
            menu.Items.Add(audioDeviceItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Settings...", null, delegate { ShowProperties(); });
            menu.Items.Add(autoStartItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { ExitThread(); });
            menu.Opening += delegate { UpdateState(); UpdateAudioItems(); };
            ui = System.Threading.SynchronizationContext.Current;

            icon = new NotifyIcon();
            icon.ContextMenuStrip = menu;
            icon.Icon = iconOff;
            icon.Text = App.Name;
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Toggle(); };
            icon.Visible = true;

            debounce = new System.Windows.Forms.Timer();
            debounce.Interval = 700;
            debounce.Tick += delegate
            {
                debounce.Stop();
                UpdateState();
                if (props != null && !props.IsDisposed) props.Reload();
            };
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

            InitAutoStart();
            UpdateState();
            StartAudio();
        }

        // ---- TV audio keep-alive ----

        void StartAudio()
        {
            try
            {
                Settings.Load().ApplyAudio();
                AudioKeepAlive.Start();
            }
            catch (Exception ex)
            {
                icon.ShowBalloonTip(5000, App.Name, "TV audio keep-alive could not start: " + ex.Message, ToolTipIcon.Warning);
            }
        }

        void UpdateAudioItems()
        {
            keepAudioItem.Checked = AudioKeepAlive.Enabled;
            audioStatusItem.Text = AudioKeepAlive.Status.Replace("&", "&&");
        }

        void SaveAudioSettings(bool keep, string device)
        {
            try
            {
                Settings.UpdateAudio(s => { s.KeepAudio = keep; s.AudioDevice = device; });
            }
            catch (Exception ex)
            {
                icon.ShowBalloonTip(5000, App.Name, ex.Message, ToolTipIcon.Warning);
            }
            UpdateAudioItems();
            if (props != null && !props.IsDisposed) props.ReloadAudio();
        }

        void SetKeepAudio(bool on)
        {
            SaveAudioSettings(on, AudioKeepAlive.TargetName);
        }

        void FillAudioDevices()
        {
            audioDeviceItem.DropDownItems.Clear();
            string target = AudioKeepAlive.TargetName;
            List<string> names;
            string current;
            try { names = AudioKeepAlive.ActiveDevices(out current); }
            catch (Exception ex)
            {
                var err = new ToolStripMenuItem("Error: " + ex.Message);
                err.Enabled = false;
                audioDeviceItem.DropDownItems.Add(err);
                return;
            }

            bool found = false;
            foreach (string name in names)
            {
                string n = name;
                bool isTarget = string.Equals(n, target, StringComparison.OrdinalIgnoreCase);
                found |= isTarget;
                string label = n + (string.Equals(n, current, StringComparison.OrdinalIgnoreCase) ? "   (current output)" : "");
                var item = new ToolStripMenuItem(label.Replace("&", "&&"), null, delegate { SaveAudioSettings(AudioKeepAlive.Enabled, n); });
                item.Checked = isTarget;
                audioDeviceItem.DropDownItems.Add(item);
            }
            if (!found)
            {
                var missing = new ToolStripMenuItem((target + "   (not connected)").Replace("&", "&&"));
                missing.Checked = true;
                missing.Enabled = false;
                audioDeviceItem.DropDownItems.Insert(0, missing);
            }
        }

        void OnDisplayChanged(object sender, EventArgs e)
        {
            // may arrive on another thread: update on the UI thread after things settle
            if (ui != null) ui.Post(delegate { debounce.Stop(); debounce.Start(); }, null);
        }

        void Toggle()
        {
            if (busy) return;
            busy = true;
            try
            {
                Displays.Toggle();
            }
            catch (Exception ex)
            {
                icon.ShowBalloonTip(5000, App.Name, ex.Message, ToolTipIcon.Warning);
            }
            finally
            {
                busy = false;
                UpdateState();
            }
        }

        void ShowProperties()
        {
            if (props == null || props.IsDisposed)
            {
                props = new PropertiesForm(() => IsAutoStart(), on => SetAutoStart(on));
                props.FormClosed += delegate { props = null; UpdateState(); };
                props.Show();
            }
            else
            {
                if (props.WindowState == FormWindowState.Minimized) props.WindowState = FormWindowState.Normal;
                props.Activate();
            }
        }

        void UpdateState()
        {
            string text;
            try
            {
                List<DisplayInfo> extras = Displays.ConnectedExtras();
                if (extras.Count == 0)
                {
                    icon.Icon = iconOff;
                    text = App.Name + "\nNo 3rd display connected";
                    toggleItem.Text = "No 3rd display connected";
                    toggleItem.Enabled = false;
                }
                else
                {
                    DisplayInfo first = extras[0];
                    string label = extras.Count == 1 ? first.Name : "3rd displays";
                    DisplayInfo on = extras.Find(d => d.Active);
                    if (on != null)
                    {
                        icon.Icon = iconOn;
                        text = label + ": On" + (on.Current != null ? "\n" + on.Current.Short() : "") + "\nClick to turn off";
                        toggleItem.Text = "Turn off " + label.Replace("&", "&&");
                    }
                    else
                    {
                        icon.Icon = iconOff;
                        text = label + ": Off\nClick to turn on";
                        toggleItem.Text = "Turn on " + label.Replace("&", "&&");
                    }
                    toggleItem.Enabled = true;
                }
            }
            catch (Exception ex)
            {
                text = App.Name + ": " + ex.Message;
            }
            icon.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }

        // ---- Start with Windows (HKCU Run) ----

        static string OptOutPath()
        {
            return Path.Combine(App.Dir, "autostart-off");
        }

        static bool IsAutoStart()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(RunName) != null;
        }

        void InitAutoStart()
        {
            // Registered automatically on first start; the autostart-off file remembers if the user turned it off.
            if (IsAutoStart() || !File.Exists(OptOutPath())) SetAutoStart(true);
            else autoStartItem.Checked = false;
        }

        void SetAutoStart(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue(RunName, false);
                }
                if (on) { if (File.Exists(OptOutPath())) File.Delete(OptOutPath()); }
                else File.WriteAllText(OptOutPath(), "TV Toggle does not start with Windows (delete this file to undo)\r\n");
            }
            catch (Exception ex)
            {
                if (icon != null) icon.ShowBalloonTip(5000, App.Name, ex.Message, ToolTipIcon.Warning);
            }
            autoStartItem.Checked = IsAutoStart();
        }

        protected override void ExitThreadCore()
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            debounce.Stop();
            AudioKeepAlive.Stop();
            if (props != null && !props.IsDisposed) props.Close();
            icon.Visible = false;
            icon.Dispose();
            base.ExitThreadCore();
        }

        // ---- Icon (on = blue screen, off = grey screen) ----

        static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            float d = 2 * r;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static Icon MakeIcon(bool on)
        {
            int s = Math.Max(16, SystemInformation.SmallIconSize.Width);
            using (var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    float u = s / 32f;

                    using (var stand = new SolidBrush(Color.FromArgb(255, 170, 174, 186)))
                    {
                        g.FillRectangle(stand, 13.5f * u, 22.5f * u, 5 * u, 5 * u);
                        using (var foot = RoundRect(8 * u, 26 * u, 16 * u, 3.5f * u, 1.4f * u)) g.FillPath(stand, foot);
                    }

                    using (var bezel = RoundRect(1 * u, 3 * u, 30 * u, 21 * u, 2.6f * u))
                    {
                        using (var b = new SolidBrush(Color.FromArgb(255, 36, 38, 46))) g.FillPath(b, bezel);
                        using (var pen = new Pen(Color.FromArgb(255, 170, 174, 186), Math.Max(1f, 1.2f * u))) g.DrawPath(pen, bezel);
                    }

                    float sx = 3.5f * u, sy = 5.5f * u, sw = 25 * u, sh = 16 * u;
                    using (var screen = RoundRect(sx, sy, sw, sh, 1 * u))
                    {
                        Brush fill = on
                            ? (Brush)new LinearGradientBrush(new PointF(sx, sy), new PointF(sx + sw, sy + sh),
                                Color.FromArgb(255, 92, 180, 255), Color.FromArgb(255, 34, 96, 210))
                            : new SolidBrush(Color.FromArgb(255, 58, 60, 68));
                        using (fill) g.FillPath(fill, screen);
                    }

                    using (var pen = new Pen(on ? Color.White : Color.FromArgb(255, 150, 152, 160), Math.Max(1.2f, 2.4f * u)))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        float cx = 16 * u, cy = 13.8f * u, r = 4.8f * u;
                        g.DrawArc(pen, cx - r, cy - r, 2 * r, 2 * r, -60, 300);
                        g.DrawLine(pen, cx, cy - r - 0.8f * u, cx, cy - 0.6f * u);
                    }
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }

    // ------------------------------------------------------------------------------------------
    // Properties window
    // ------------------------------------------------------------------------------------------
    class PropertiesForm : Form
    {
        readonly ListView list;
        readonly TextBox details;
        readonly Button forgetButton;
        bool loading;

        // TV Audio tab
        readonly CheckBox keepAudioCheck;
        readonly ComboBox deviceCombo;
        readonly Panel deviceRow;
        readonly GroupBox whenBox, signalBox;
        readonly RadioButton whenDefault, whenConnected, signalFaint, signalSilent;
        readonly Label audioStatus;
        readonly System.Windows.Forms.Timer statusTimer;
        bool audioLoading;

        // General tab
        readonly CheckBox autoStartCheck;
        readonly Func<bool> isAutoStart;
        readonly Action<bool> setAutoStart;
        bool generalLoading;

        // An entry of the playback device list
        class DeviceItem
        {
            public string Name, Label;
            public override string ToString() { return Label; }
        }

        public PropertiesForm(Func<bool> isAutoStart, Action<bool> setAutoStart)
        {
            this.isAutoStart = isAutoStart;
            this.setAutoStart = setAutoStart;
            Text = App.Name + " - Settings";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.None;
            float k;
            using (Graphics g = CreateGraphics()) k = g.DpiX / 96f;
            Func<int, int> S = v => (int)Math.Round(v * k);

            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(900), S(620));
            MinimumSize = new Size(S(680), S(500));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            tabs.Padding = new Point(S(14), S(5));

            // ================= TV Audio tab =================
            var audioPage = new TabPage("TV Audio");
            audioPage.Padding = new Padding(S(14));
            audioPage.UseVisualStyleBackColor = true;
            var a = new TableLayoutPanel();
            a.Dock = DockStyle.Fill;
            a.ColumnCount = 1;
            a.AutoScroll = true;
            a.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var audioIntro = new Label();
            audioIntro.AutoSize = true;
            audioIntro.Dock = DockStyle.Fill;
            audioIntro.Margin = new Padding(0, 0, 0, S(10));
            audioIntro.Text = "While the TV is the default playback device, TV Toggle plays an inaudible stream to it so its " +
                              "HDMI audio output never goes idle. This stops Dolby Atmos and DTS:X from cutting off the start " +
                              "of sounds, and the soundbar from showing its format banner again every time something plays.";

            keepAudioCheck = new CheckBox();
            keepAudioCheck.Text = "Keep TV audio active";
            keepAudioCheck.AutoSize = true;
            keepAudioCheck.Font = new Font(Font, FontStyle.Bold);
            keepAudioCheck.Margin = new Padding(0, 0, 0, S(10));
            keepAudioCheck.CheckedChanged += delegate { UpdateAudioEnabled(); SaveAudio(); };

            var deviceLabel = new Label();
            deviceLabel.Text = "Playback device:";
            deviceLabel.AutoSize = true;
            deviceLabel.Margin = new Padding(0, S(6), S(8), 0);
            deviceCombo = new ComboBox();
            deviceCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            deviceCombo.Width = S(440);
            deviceCombo.SelectionChangeCommitted += delegate { SaveAudio(); };
            var refreshDevices = new Button();
            refreshDevices.Text = "Refresh list";
            refreshDevices.AutoSize = true;
            refreshDevices.Margin = new Padding(S(8), 0, 0, 0);
            refreshDevices.Click += delegate { ReloadAudio(); };
            var deviceFlow = new FlowLayoutPanel();
            deviceFlow.AutoSize = true;
            deviceFlow.WrapContents = false;
            deviceFlow.Dock = DockStyle.Fill;
            deviceFlow.Margin = new Padding(0, 0, 0, S(10));
            deviceFlow.Controls.Add(deviceLabel);
            deviceFlow.Controls.Add(deviceCombo);
            deviceFlow.Controls.Add(refreshDevices);
            deviceRow = deviceFlow;

            whenDefault = new RadioButton();
            whenDefault.Text = "Only while it is the default playback device (recommended)";
            whenConnected = new RadioButton();
            whenConnected.Text = "Whenever it is connected, even while another device is the default";
            whenBox = MakeGroup("When to keep it active", S, whenDefault, whenConnected);

            signalFaint = new RadioButton();
            signalFaint.Text = "Faint signal, about -96 dB: inaudible, and needed for Dolby Atmos (recommended)";
            signalSilent = new RadioButton();
            signalSilent.Text = "Digital silence: enough for DTS:X and most other formats";
            signalBox = MakeGroup("Signal to play", S, signalFaint, signalSilent);

            foreach (RadioButton rb in new[] { whenDefault, whenConnected, signalFaint, signalSilent })
                rb.CheckedChanged += (s, e) => { if (((RadioButton)s).Checked) SaveAudio(); };

            var statusCaption = new Label();
            statusCaption.Text = "Status:";
            statusCaption.AutoSize = true;
            statusCaption.Font = new Font(Font, FontStyle.Bold);
            statusCaption.Margin = new Padding(0, S(6), S(6), 0);
            audioStatus = new Label();
            audioStatus.AutoSize = true;
            audioStatus.Margin = new Padding(0, S(6), S(16), 0);
            var openLog = new Button();
            openLog.Text = "Open log";
            openLog.AutoSize = true;
            openLog.Click += delegate { OpenLog(); };
            var statusFlow = new FlowLayoutPanel();
            statusFlow.AutoSize = true;
            statusFlow.WrapContents = false;
            statusFlow.Dock = DockStyle.Fill;
            statusFlow.Margin = new Padding(0, S(4), 0, 0);
            statusFlow.Controls.Add(statusCaption);
            statusFlow.Controls.Add(audioStatus);
            statusFlow.Controls.Add(openLog);

            Control[] rows = { audioIntro, keepAudioCheck, deviceFlow, whenBox, signalBox, statusFlow };
            a.RowCount = rows.Length + 1;
            for (int i = 0; i < rows.Length; i++)
            {
                a.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                a.Controls.Add(rows[i], 0, i);
            }
            a.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            audioPage.Controls.Add(a);

            statusTimer = new System.Windows.Forms.Timer();
            statusTimer.Interval = 1000;
            statusTimer.Tick += delegate { audioStatus.Text = AudioStatusText(); };

            // ================= General tab =================
            var generalPage = new TabPage("General");
            generalPage.Padding = new Padding(S(14));
            generalPage.UseVisualStyleBackColor = true;
            var gen = new FlowLayoutPanel();
            gen.Dock = DockStyle.Fill;
            gen.FlowDirection = FlowDirection.TopDown;
            gen.WrapContents = false;

            autoStartCheck = new CheckBox();
            autoStartCheck.Text = "Start TV Toggle with Windows";
            autoStartCheck.AutoSize = true;
            autoStartCheck.Margin = new Padding(0, 0, 0, S(14));
            autoStartCheck.CheckedChanged += delegate { if (!generalLoading) this.setAutoStart(autoStartCheck.Checked); };

            var usage = new Label();
            usage.AutoSize = true;
            usage.MaximumSize = new Size(S(820), 0);
            usage.Margin = new Padding(0, 0, 0, S(14));
            usage.Text = "Tray icon: left-click turns the 3rd display on or off. Right-click opens the menu, " +
                         "where you can also turn the TV audio keep-alive on or off and open these settings.";

            var where = new Label();
            where.AutoSize = true;
            where.MaximumSize = new Size(S(820), 0);
            where.Margin = new Padding(0, 0, 0, S(8));
            where.Text = "Settings are saved in " + Settings.FilePath;

            var openFolder = new Button();
            openFolder.Text = "Open folder";
            openFolder.AutoSize = true;
            openFolder.Click += delegate
            {
                try { Process.Start("explorer.exe", "\"" + App.Dir.TrimEnd('\\') + "\""); } catch { }
            };

            gen.Controls.Add(autoStartCheck);
            gen.Controls.Add(usage);
            gen.Controls.Add(where);
            gen.Controls.Add(openFolder);
            generalPage.Controls.Add(gen);

            // ================= Displays tab =================
            var displaysPage = new TabPage("Displays");
            displaysPage.Padding = new Padding(S(14));
            displaysPage.UseVisualStyleBackColor = true;

            var layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 4;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, S(190)));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var intro = new Label();
            intro.AutoSize = true;
            intro.Dock = DockStyle.Fill;
            intro.Margin = new Padding(0, 0, 0, S(8));
            intro.Text = "Checked displays are 3rd displays: TV Toggle turns them on and off, and restores their " +
                         "resolution, refresh rate, HDR and position each time they come back on. " +
                         "Unchecked displays are main displays and always stay on.";

            list = new ListView();
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.CheckBoxes = true;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = false;
            list.Columns.Add("Display");
            list.Columns.Add("Connection");
            list.Columns.Add("Status");
            list.Columns.Add("Current");
            list.Columns.Add("Saved settings");
            list.Columns.Add("Saved at");
            list.ItemChecked += OnItemChecked;
            list.SelectedIndexChanged += delegate { ShowDetails(); };

            details = new TextBox();
            details.Dock = DockStyle.Fill;
            details.Multiline = true;
            details.ReadOnly = true;
            details.ScrollBars = ScrollBars.Vertical;
            details.BackColor = SystemColors.Window;
            details.Font = new Font("Consolas", 9.5f);
            details.Margin = new Padding(0, S(8), 0, 0);

            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Fill;
            buttons.AutoSize = true;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Margin = new Padding(0, S(8), 0, 0);

            forgetButton = new Button();
            forgetButton.Text = "Forget saved settings";
            forgetButton.AutoSize = true;
            forgetButton.Enabled = false;
            forgetButton.Click += delegate { ForgetSelected(); };

            var refresh = new Button();
            refresh.Text = "Refresh";
            refresh.AutoSize = true;
            refresh.Click += delegate { Reload(); };

            buttons.Controls.Add(forgetButton);
            buttons.Controls.Add(refresh);

            layout.Controls.Add(intro, 0, 0);
            layout.Controls.Add(list, 0, 1);
            layout.Controls.Add(details, 0, 2);
            layout.Controls.Add(buttons, 0, 3);
            displaysPage.Controls.Add(layout);

            tabs.TabPages.Add(displaysPage);
            tabs.TabPages.Add(audioPage);
            tabs.TabPages.Add(generalPage);

            // ================= window =================
            var close = new Button();
            close.Text = "Close";
            close.AutoSize = true;
            close.Click += delegate { Close(); };
            var bottom = new FlowLayoutPanel();
            bottom.Dock = DockStyle.Fill;
            bottom.AutoSize = true;
            bottom.FlowDirection = FlowDirection.RightToLeft;
            bottom.Margin = new Padding(0, S(8), 0, 0);
            bottom.Controls.Add(close);
            CancelButton = close;

            var outer = new TableLayoutPanel();
            outer.Dock = DockStyle.Fill;
            outer.ColumnCount = 1;
            outer.RowCount = 2;
            outer.Padding = new Padding(S(10));
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            outer.Controls.Add(tabs, 0, 0);
            outer.Controls.Add(bottom, 0, 1);
            Controls.Add(outer);

            Load += delegate { Reload(); ReloadAudio(); ReloadGeneral(); statusTimer.Start(); };
            Activated += delegate { ReloadGeneral(); };
            FormClosed += delegate { statusTimer.Stop(); statusTimer.Dispose(); };
        }

        static GroupBox MakeGroup(string title, Func<int, int> S, params RadioButton[] options)
        {
            var box = new GroupBox();
            box.Text = title;
            box.AutoSize = true;
            box.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            box.Dock = DockStyle.Fill;
            box.Padding = new Padding(S(10), S(6), S(10), S(6));
            box.Margin = new Padding(0, 0, 0, S(10));
            var flow = new FlowLayoutPanel();
            flow.FlowDirection = FlowDirection.TopDown;
            flow.WrapContents = false;
            flow.AutoSize = true;
            flow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            flow.Dock = DockStyle.Fill;
            foreach (RadioButton rb in options)
            {
                rb.AutoSize = true;
                rb.Margin = new Padding(0, S(3), 0, S(3));
                flow.Controls.Add(rb);
            }
            box.Controls.Add(flow);
            return box;
        }

        // ---- TV Audio tab ----

        public void ReloadAudio()
        {
            audioLoading = true;
            try
            {
                Settings s = Settings.Load();
                keepAudioCheck.Checked = s.KeepAudio;
                FillDeviceCombo(s.AudioDevice);
                whenConnected.Checked = s.AudioAlways;
                whenDefault.Checked = !s.AudioAlways;
                signalFaint.Checked = s.AudioFaint;
                signalSilent.Checked = !s.AudioFaint;
            }
            catch (Exception ex)
            {
                audioStatus.Text = "Error: " + ex.Message;
            }
            finally
            {
                audioLoading = false;
            }
            UpdateAudioEnabled();
            audioStatus.Text = AudioStatusText();
        }

        void FillDeviceCombo(string target)
        {
            deviceCombo.Items.Clear();
            string current = null;
            List<string> names;
            try { names = AudioKeepAlive.ActiveDevices(out current); }
            catch { names = new List<string>(); }

            bool found = names.Exists(n => string.Equals(n, target, StringComparison.OrdinalIgnoreCase));
            if (!found) names.Insert(0, target);
            foreach (string n in names)
            {
                var item = new DeviceItem();
                item.Name = n;
                item.Label = n;
                if (string.Equals(n, current, StringComparison.OrdinalIgnoreCase)) item.Label += "   (current output)";
                else if (!found && n == target) item.Label += "   (not connected)";
                deviceCombo.Items.Add(item);
                if (string.Equals(n, target, StringComparison.OrdinalIgnoreCase)) deviceCombo.SelectedItem = item;
            }
        }

        void UpdateAudioEnabled()
        {
            bool on = keepAudioCheck.Checked;
            deviceRow.Enabled = on;
            whenBox.Enabled = on;
            signalBox.Enabled = on;
        }

        void SaveAudio()
        {
            if (audioLoading) return;
            var sel = deviceCombo.SelectedItem as DeviceItem;
            bool keep = keepAudioCheck.Checked;
            string device = sel != null ? sel.Name : AudioKeepAlive.TargetName;
            bool always = whenConnected.Checked;
            bool faint = signalFaint.Checked;
            try
            {
                Settings.UpdateAudio(s =>
                {
                    s.KeepAudio = keep;
                    s.AudioDevice = device;
                    s.AudioAlways = always;
                    s.AudioFaint = faint;
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            audioStatus.Text = AudioStatusText();
        }

        static string AudioStatusText()
        {
            string s = AudioKeepAlive.Status;
            if (s.StartsWith("TV audio: ")) s = s.Substring(10);
            return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s.Substring(1) : s;
        }

        void OpenLog()
        {
            string path = AudioKeepAlive.LogPath;
            if (!File.Exists(path))
            {
                MessageBox.Show(this, "There is no log yet.", App.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { Process.Start("notepad.exe", "\"" + path + "\""); } catch { }
        }

        // ---- General tab ----

        void ReloadGeneral()
        {
            generalLoading = true;
            try { autoStartCheck.Checked = isAutoStart(); }
            catch { }
            finally { generalLoading = false; }
        }

        string SelectedKey()
        {
            if (list.SelectedItems.Count == 0) return null;
            var d = list.SelectedItems[0].Tag as DisplayInfo;
            return d == null ? null : d.Key;
        }

        public void Reload()
        {
            string selectedKey = SelectedKey();
            List<DisplayInfo> infos;
            try { infos = Displays.Enumerate(); }
            catch (Exception ex) { details.Text = "Error: " + ex.Message; return; }

            loading = true;
            list.BeginUpdate();
            list.Items.Clear();
            ListViewItem select = null;
            foreach (var d in infos)
            {
                var it = new ListViewItem(d.Name);
                it.Checked = !d.IsMain;
                it.SubItems.Add(d.Connected ? Displays.OutputName(d.OutputTech) : "-");
                it.SubItems.Add(d.StatusText);
                it.SubItems.Add(d.Current != null ? d.Current.Short() : "-");
                it.SubItems.Add(d.Saved != null ? d.Saved.Short() : "-");
                it.SubItems.Add(d.Saved != null ? d.Saved.SavedAt.ToString("yyyy-MM-dd HH:mm") : "-");
                it.Tag = d;
                list.Items.Add(it);
                if (selectedKey != null ? d.Key == selectedKey : (select == null && !d.IsMain)) select = it;
            }
            foreach (ColumnHeader c in list.Columns) c.Width = -2;
            list.EndUpdate();
            loading = false;

            if (select == null && list.Items.Count > 0) select = list.Items[0];
            if (select != null) select.Selected = true;
            ShowDetails();
        }

        void OnItemChecked(object sender, ItemCheckedEventArgs e)
        {
            if (loading) return;
            var d = e.Item.Tag as DisplayInfo;
            if (d == null) return;
            bool makeMain = !e.Item.Checked;
            try
            {
                Settings s = Settings.Load();
                if (s.Main.Contains(d.Key) == makeMain) return;
                if (makeMain) s.Main.Add(d.Key); else s.Main.Remove(d.Key);
                s.Save();
                d.IsMain = makeMain;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            ShowDetails();
        }

        void ForgetSelected()
        {
            if (list.SelectedItems.Count == 0) return;
            var d = list.SelectedItems[0].Tag as DisplayInfo;
            if (d == null || d.Saved == null) return;
            var answer = MessageBox.Show(this,
                "Forget the saved settings for " + d.Name + "?\n\nNext time it is turned on, Windows will choose its resolution and refresh rate.",
                App.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            try { File.Delete(Displays.StateFile(d.Key)); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            Reload();
        }

        void ShowDetails()
        {
            forgetButton.Enabled = false;
            if (list.SelectedItems.Count == 0) { details.Text = "Select a display to see its details."; return; }
            var d = list.SelectedItems[0].Tag as DisplayInfo;
            if (d == null) return;

            var sb = new StringBuilder();
            sb.AppendLine(d.Name + "   (ID " + d.Key + ")");
            sb.AppendLine("Role:          " + (d.IsMain ? "Main display - always stays on" : "3rd display - turned on/off by TV Toggle"));
            sb.AppendLine("Status:        " + d.StatusText + (d.Connected ? "  via " + Displays.OutputName(d.OutputTech) : ""));
            if (d.DevicePath.Length > 0) sb.AppendLine("Device path:   " + d.DevicePath);
            sb.AppendLine();
            if (d.Current != null)
            {
                sb.AppendLine("Current settings");
                AppendState(sb, d.Current, false);
                sb.AppendLine();
            }
            if (d.Saved != null)
            {
                sb.AppendLine("Saved settings (restored the next time TV Toggle turns it on)");
                AppendState(sb, d.Saved, true);
                forgetButton.Enabled = true;
            }
            else if (!d.IsMain)
            {
                sb.AppendLine("Saved settings: none yet - they are saved when TV Toggle turns this display off.");
            }
            details.Text = sb.ToString();
        }

        static void AppendState(StringBuilder sb, DisplayState st, bool saved)
        {
            sb.AppendLine("  Resolution:    " + st.SourceMode.srcWidth + " x " + st.SourceMode.srcHeight);
            sb.AppendLine("  Refresh rate:  " + (st.Hz > 0 ? st.Hz.ToString("0.###", CultureInfo.InvariantCulture) + " Hz" : "unknown"));
            sb.AppendLine("  HDR:           " + (st.Hdr == 1 ? "On" : st.Hdr == 0 ? "Off" : "Unknown"));
            sb.AppendLine("  Position:      (" + st.SourceMode.srcX + ", " + st.SourceMode.srcY + ")");
            sb.AppendLine("  Rotation:      " + st.RotationText());
            if (saved)
            {
                sb.AppendLine("  Saved at:      " + st.SavedAt.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("  File:          " + Displays.StateFile(st.Key));
            }
        }
    }
}
