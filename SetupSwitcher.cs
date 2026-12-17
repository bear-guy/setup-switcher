// Setup Switcher - turn displays on and off and switch between presets (displays, their resolution,
// refresh rate, scale and HDR, the main display and the default audio devices) from the
// notification area. Each time a display is turned off, its resolution, refresh rate, HDR state
// and position are saved, and they are restored when it is turned back on. Windows are put back
// where they were for each set of displays and after Windows starts (see WindowLayouts.cs).
// While the TV is the default playback device, Setup Switcher also keeps its HDMI audio output active
// (see AudioKeepAlive.cs), so Dolby Atmos / DTS:X do not cut off the start of sounds.
//
// Build:  build.ps1   (uses the csc.exe that ships with the .NET Framework; nothing to install)
// Usage:  SetupSwitcher.exe                 stay in the notification area (left-click: chosen in Settings,
//                                      right-click: menu)
//         SetupSwitcher.exe toggle|on|off [<ID>]   turn a display on/off (without ID: the one chosen for
//                                      the toggle in Settings; IDs are shown by "status")
//         SetupSwitcher.exe next            apply the next preset (as a left-click on the tray icon would)
//         SetupSwitcher.exe set <ID> [3840x2160] [120Hz] [150%] [hdr=on|off]
//                                      change the resolution, refresh rate, scale or HDR of a display
//         SetupSwitcher.exe modes [<ID>]    list the resolutions, refresh rates and scales of the displays
//         SetupSwitcher.exe preset <NAME>   apply a preset (displays, main display, audio devices)
//         SetupSwitcher.exe presets         list the presets
//         SetupSwitcher.exe status          list displays and saved settings
//         SetupSwitcher.exe save            save the current settings of the displays that are on
//         add --dry-run to have Windows validate a display change without applying it
//
// Files next to the exe:
//   settings.ini     what a left-click does, the display to toggle, TV audio keep-alive settings,
//                    and the desk displays used to make the first presets
//   presets.ini      presets: displays to turn on/off, main display, default audio devices
//   state\<ID>.txt   settings of each display, saved when Setup Switcher turns it off
//   state\<ID>.modes resolutions, refresh rates and scales of each display, remembered for presets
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

namespace SetupSwitcher
{
    static class App
    {
        public const string Name = "Setup Switcher";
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
            bool haveCmd = false;
            var rest = new List<string>();
            foreach (string a in args)
            {
                string s = a.TrimStart('-', '/').ToLowerInvariant();
                if (s == "dry-run" || s == "dryrun" || s == "validate") Displays.DryRun = true;
                else if (!haveCmd) { cmd = s; haveCmd = true; }
                else rest.Add(a);
            }
            string arg = string.Join(" ", rest.ToArray()).Trim();

            try
            {
                switch (cmd)
                {
                    case "tray": return TrayApp.Run();
                    case "toggle":
                    case "on":
                    case "off":
                    {
                        // without an ID: the display chosen for the toggle in Settings > General
                        string key = arg;
                        if (key.Length == 0)
                        {
                            DisplayInfo d = Displays.ToggleTarget(Displays.Enumerate(), Settings.Load().ToggleDisplay);
                            if (d == null) throw new InvalidOperationException("No display is connected.");
                            key = d.Key;
                        }
                        if (cmd == "toggle") Displays.ToggleDisplay(key);
                        else if (cmd == "on") Displays.TurnOnDisplay(key);
                        else Displays.TurnOffDisplay(key);
                        return 0;
                    }
                    case "next":
                    {
                        Settings s = Settings.Load();
                        Preset p = Presets.Next(Presets.Load(), s.Click == Settings.ClickTwo, s.ClickPresetA, s.ClickPresetB, s.LastPreset);
                        if (p == null) throw new InvalidOperationException("There are not enough presets.");
                        List<string> problems = Presets.Apply(p);
                        if (!Displays.DryRun) Settings.Update(x => x.LastPreset = p.Name);
                        if (problems.Count > 0) throw new InvalidOperationException(string.Join("\n", problems.ToArray()));
                        Out.Log("Preset applied: " + p.Name);
                        return 0;
                    }
                    case "preset":
                    {
                        Preset p = Presets.Find(arg);
                        if (p == null) throw new InvalidOperationException("There is no preset named \"" + arg + "\".");
                        List<string> problems = Presets.Apply(p);
                        if (!Displays.DryRun) Settings.Update(x => x.LastPreset = p.Name);
                        if (problems.Count > 0) throw new InvalidOperationException(string.Join("\n", problems.ToArray()));
                        Out.Log("Preset applied: " + p.Name);
                        return 0;
                    }
                    case "modes":
                    {
                        var sb = new StringBuilder();
                        foreach (DisplayInfo d in Displays.Enumerate())
                        {
                            if (arg.Length > 0 && !string.Equals(arg, d.Key, StringComparison.OrdinalIgnoreCase)) continue;
                            sb.AppendLine(d.Name + "  (ID " + d.Key + ", " + d.StatusText + ")");
                            sb.AppendLine(Displays.ModesReport(d.Key));
                        }
                        Out.Show(sb.Length > 0 ? sb.ToString() : "No display with the ID " + arg + ".");
                        return 0;
                    }
                    case "set":
                    {
                        // set <ID> [WIDTHxHEIGHT] [HZ hz] [SCALE%] [hdr=on|off]
                        if (rest.Count == 0) throw new InvalidOperationException("Usage: SetupSwitcher.exe set <ID> [3840x2160] [120Hz] [150%] [hdr=on|off]");
                        string key = rest[0], res = "";
                        int hz = 0, scale = 0, hdr = -1;
                        for (int i = 1; i < rest.Count; i++)
                        {
                            string t = rest[i].Trim().ToLowerInvariant();
                            int w, h, n;
                            if (Displays.ParseResolution(t, out w, out h)) res = w + "x" + h;
                            else if (t.EndsWith("hz") && int.TryParse(t.Substring(0, t.Length - 2), out n)) hz = n;
                            else if (t.EndsWith("%") && int.TryParse(t.Substring(0, t.Length - 1), out n)) scale = n;
                            else if (t == "hdr=on" || t == "hdr=off") hdr = t == "hdr=on" ? 1 : 0;
                            else throw new InvalidOperationException("Not understood: " + rest[i]);
                        }
                        List<string> problems = Displays.ChangeSettings(key, res, hz, scale, hdr);
                        if (problems.Count > 0) throw new InvalidOperationException(string.Join("\n", problems.ToArray()));
                        Out.Log((Displays.DryRun ? "[validate only] " : "") + "Display settings changed.");
                        return 0;
                    }
                    case "presets":
                    {
                        var names = new List<string>();
                        foreach (Preset p in Presets.Load()) names.Add(p.Name);
                        Out.Show(names.Count > 0 ? string.Join("\n", names.ToArray()) : "No presets yet.");
                        return 0;
                    }
                    case "list":
                    case "status": Out.Show(Displays.Report()); return 0;
                    case "save": Out.Show(Displays.SaveActive()); return 0;
                    default:
                        Out.Show("Usage: SetupSwitcher.exe [tray | toggle [ID] | on [ID] | off [ID] | set ID [WxH] [HZhz] [SCALE%] [hdr=on|off] | " +
                                 "modes [ID] | preset NAME | next | presets | status | save] [--dry-run]");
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

        // What a left-click on the tray icon does
        public const string ClickSettings = "settings", ClickMenu = "menu", ClickToggle = "toggle",
                            ClickNext = "next", ClickTwo = "two";
        public string Click = ClickSettings;
        public string ClickPresetA = "", ClickPresetB = "";        // the two presets of ClickTwo
        public string ToggleDisplay = "";                          // display ID the toggle switches ("" = automatic)
        public bool RememberWindows = true;                        // put windows back where they were in each layout
        public string LastPreset = "";                             // the preset applied last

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
                else if (k.Equals("click", StringComparison.OrdinalIgnoreCase))
                {
                    string c = v.ToLowerInvariant();
                    if (c == ClickSettings || c == ClickMenu || c == ClickToggle || c == ClickNext || c == ClickTwo) s.Click = c;
                }
                else if (k.Equals("clickPresetA", StringComparison.OrdinalIgnoreCase)) s.ClickPresetA = v;
                else if (k.Equals("clickPresetB", StringComparison.OrdinalIgnoreCase)) s.ClickPresetB = v;
                else if (k.Equals("lastPreset", StringComparison.OrdinalIgnoreCase)) s.LastPreset = v;
                else if (k.Equals("toggleDisplay", StringComparison.OrdinalIgnoreCase)) s.ToggleDisplay = v;
                else if (k.Equals("rememberWindows", StringComparison.OrdinalIgnoreCase))
                {
                    string b = v.ToLowerInvariant();
                    s.RememberWindows = !(b == "off" || b == "0" || b == "false" || b == "no");
                }
            }
            return s;
        }

        // Change settings: load, change and save them.
        public static void Update(Action<Settings> change)
        {
            Settings s = Load();
            change(s);
            s.Save();
        }

        public void Save()
        {
            var ids = new List<string>(Main);
            ids.Sort(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            sb.AppendLine("# Setup Switcher settings");
            sb.AppendLine("# Desk displays: used to make the first presets (Desk and TV). The IDs are shown in");
            sb.AppendLine("# Setup Switcher > Settings > Displays.");
            sb.AppendLine("main=" + string.Join(",", ids.ToArray()));
            sb.AppendLine();
            sb.AppendLine("# Left-click on the tray icon: settings = open Settings, menu = show the menu,");
            sb.AppendLine("# toggle = turn toggleDisplay on/off, next = apply the next preset,");
            sb.AppendLine("# two = switch between clickPresetA and clickPresetB.");
            sb.AppendLine("click=" + Click);
            sb.AppendLine("toggleDisplay=" + ToggleDisplay);
            sb.AppendLine("clickPresetA=" + ClickPresetA);
            sb.AppendLine("clickPresetB=" + ClickPresetB);
            sb.AppendLine("# The preset applied last (used to find the next one).");
            sb.AppendLine("lastPreset=" + LastPreset);
            sb.AppendLine();
            sb.AppendLine("# Remember where the windows are for each set of displays that are on, and put them");
            sb.AppendLine("# back when that set comes back (on/off). Saved in state\\*.windows.");
            sb.AppendLine("rememberWindows=" + (RememberWindows ? "on" : "off"));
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
            sb.AppendLine("# Saved by Setup Switcher when this display was turned off. Used to restore it.");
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
    // Turning displays on and off
    // ------------------------------------------------------------------------------------------
    static partial class Displays
    {
        public static bool DryRun;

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

        // ---- Turning one display on or off (left-click on the tray icon, "toggle") ----

        // The display the toggle switches: the chosen one, otherwise the first display that is not
        // one of the desk displays in settings.ini, otherwise the first display. null if there is none.
        public static DisplayInfo ToggleTarget(List<DisplayInfo> list, string key)
        {
            DisplayInfo d = null;
            if (!string.IsNullOrEmpty(key)) d = list.Find(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
            if (d == null) d = list.Find(x => x.Connected && !x.IsMain);
            if (d == null) d = list.Find(x => x.Connected);
            return d;
        }

        // Turn a display off if it is on, on if it is off. If it is the only display that is on, the
        // other connected displays are turned on in its place, so the screen never goes dark.
        public static void ToggleDisplay(string key)
        {
            List<DisplayInfo> list = Enumerate();
            DisplayInfo d = list.Find(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
            if (d == null || !d.Connected) throw new InvalidOperationException((d != null ? d.Name : key) + " is not connected.");
            if (!d.Active)
            {
                SetDisplays(new[] { key }, null, null);
                return;
            }
            if (list.Exists(x => x.Active && x != d))
            {
                SetDisplays(null, new[] { key }, null);
                return;
            }
            var others = new List<string>();
            foreach (DisplayInfo x in list) if (x.Connected && x != d) others.Add(x.Key);
            if (others.Count == 0) throw new InvalidOperationException(d.Name + " is the only display, so it stays on.");
            SetDisplays(others, new[] { key }, null);
        }

        // ---- Turning any display on or off (presets, single displays) ----

        public static void TurnOnDisplay(string key) { SetDisplays(new[] { key }, null, null); }
        public static void TurnOffDisplay(string key) { SetDisplays(null, new[] { key }, null); }

        // Turns on the displays in turnOn and turns off the displays in turnOff (display IDs); every
        // other display stays as it is. primary: the display that becomes the Windows main display
        // (null = keep the current one if it stays on). Settings of displays that are turned off are
        // saved and restored when they are turned on again.
        public static void SetDisplays(ICollection<string> turnOn, ICollection<string> turnOff, string primary)
        {
            Begin();
            var on = new HashSet<string>(turnOn ?? new string[0], StringComparer.OrdinalIgnoreCase);
            var off = new HashSet<string>(turnOff ?? new string[0], StringComparer.OrdinalIgnoreCase);
            foreach (string k in on) off.Remove(k);
            if (string.IsNullOrEmpty(primary)) primary = null;

            Native.MODE_INFO[] modes;
            Native.PATH_INFO[] active = Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes);
            var keep = new List<Native.PATH_INFO>();
            var leaving = new List<Native.PATH_INFO>();
            var activeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in active)
            {
                string key = HardwareKey(p);
                activeKeys.Add(key);
                if (off.Contains(key)) leaving.Add(p); else keep.Add(p);
            }

            // Displays to turn on that are off now: pick a free video output (source) for each.
            Native.MODE_INFO[] allModes;
            Native.PATH_INFO[] all = Query(Native.QDC_ALL_PATHS, out allModes);
            var chosen = new List<Native.PATH_INFO>();
            var used = new List<Native.PATH_INFO>(keep);
            var problems = new List<string>();
            foreach (string key in on)
            {
                if (activeKeys.Contains(key)) continue;
                bool connected = false, found = false;
                foreach (var p in all)
                {
                    if (p.targetInfo.targetAvailable == 0 || !IsDisplay(p, key)) continue;
                    connected = true;
                    if (SourceInUse(used, p)) continue;
                    var c = p;
                    c.flags = Native.DISPLAYCONFIG_PATH_ACTIVE;
                    c.sourceInfo.modeInfoIdx = Native.MODE_IDX_INVALID;
                    c.targetInfo.modeInfoIdx = Native.MODE_IDX_INVALID;
                    chosen.Add(c);
                    used.Add(c);
                    found = true;
                    break;
                }
                if (!found) problems.Add(key + (connected ? " has no free output on the graphics card" : " is not connected"));
            }

            if (leaving.Count == 0 && chosen.Count == 0)
            {
                if (primary != null) MakePrimary(primary);
                if (problems.Count > 0) throw new InvalidOperationException("Could not turn on: " + string.Join("; ", problems.ToArray()) + ".");
                Out.Log("The displays are already set.");
                return;
            }
            if (keep.Count == 0 && chosen.Count == 0)
                throw new InvalidOperationException("That would turn off every display, so nothing was changed.");

            // Remember where the windows are in the layout being left (the tray app puts them back
            // when this layout comes back).
            if (!DryRun && settings.RememberWindows)
            {
                try { WindowLayouts.Save(LayoutKey()); } catch { }
            }

            // Save the settings of each display being turned off so they can be restored later.
            foreach (var p in leaving)
            {
                DisplayState st = CaptureState(p, modes);
                if (st == null) continue;
                if (DryRun) Out.Log("[validate] would save " + st.Name + ": " + st.Summary());
                else st.Save(StateFile(st.Key));
            }

            // New layout: remaining displays exactly as they are, new ones with their saved settings.
            Native.MODE_INFO[] baseModes;
            var paths = new List<Native.PATH_INFO>(Remap(keep, modes, out baseModes));
            var modeList = new List<Native.MODE_INFO>(baseModes);
            var states = new List<DisplayState>();
            bool allSaved = true;
            foreach (var c in chosen)
            {
                DisplayState st = DisplayState.Load(StateFile(HardwareKey(c)));
                states.Add(st);
                var p = c;
                if (st != null) ApplyState(ref p, st, modeList); else allSaved = false;
                paths.Add(p);
            }
            Native.PATH_INFO[] pathArr = paths.ToArray();
            Native.MODE_INFO[] modeArr = modeList.ToArray();
            MoveOrigin(pathArr, modeArr, primary);

            int r0 = -1, r1 = -1, r2 = -1, r3 = -1;
            if (allSaved)
                r0 = Apply("set/exact", pathArr, modeArr,
                    Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_SAVE_TO_DATABASE);
            if (r0 != 0)
                r1 = Apply("set/adjusted", pathArr, modeArr,
                    Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_ALLOW_CHANGES | Native.SDC_SAVE_TO_DATABASE);
            if (r0 != 0 && r1 != 0)
            {
                var topo = new List<Native.PATH_INFO>(keep);
                topo.AddRange(chosen);
                r2 = Apply("set/saved-layout", StripModes(topo), null,
                    Native.SDC_TOPOLOGY_SUPPLIED | Native.SDC_ALLOW_PATH_ORDER_CHANGES);
                if (r2 != 0)
                    r3 = Apply("set/auto-modes", StripModes(topo), null,
                        Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_ALLOW_CHANGES | Native.SDC_SAVE_TO_DATABASE);
                if (r2 != 0 && r3 != 0)
                    throw new Win32Exception(r1, "Windows refused the display change (error " + r1 + " / " + r2 + " / " + r3 + ").");
            }

            for (int i = 0; i < chosen.Count && !DryRun; i++)
                if (states[i] != null && states[i].Hdr >= 0) RestoreHdr(HardwareKey(chosen[i]), states[i].Hdr, states[i].Name);
            if (primary != null) MakePrimary(primary);
            if (problems.Count > 0)
                throw new InvalidOperationException("Done, but could not turn on: " + string.Join("; ", problems.ToArray()) + ".");
            Out.Log((DryRun ? "[validate only] " : "") + "Displays changed.");
        }

        // Make this display the Windows main display, i.e. move it to desktop position (0,0).
        public static void MakePrimary(string key)
        {
            if (DryRun) return;
            Native.MODE_INFO[] modes;
            Native.PATH_INFO[] active = Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes);
            Native.MODE_INFO[] m;
            Native.PATH_INFO[] paths = Remap(new List<Native.PATH_INFO>(active), modes, out m);
            bool found = false;
            foreach (var p in paths)
            {
                if (!IsDisplay(p, key) || p.sourceInfo.modeInfoIdx >= m.Length) continue;
                found = true;
                if (m[p.sourceInfo.modeInfoIdx].srcX == 0 && m[p.sourceInfo.modeInfoIdx].srcY == 0) return; // already main
            }
            if (!found) return;
            MoveOrigin(paths, m, key);
            int r = Apply("primary/exact", paths, m, Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_SAVE_TO_DATABASE);
            if (r != 0)
                Apply("primary/adjusted", paths, m,
                    Native.SDC_USE_SUPPLIED_DISPLAY_CONFIG | Native.SDC_ALLOW_CHANGES | Native.SDC_SAVE_TO_DATABASE);
        }

        // Windows makes the display at desktop position (0,0) the main display. Shift every display so
        // that one is there: the given display if it is on, otherwise the current main display if it
        // stays on, otherwise the first display.
        static void MoveOrigin(Native.PATH_INFO[] paths, Native.MODE_INFO[] modes, string primary)
        {
            int pick = -1;
            if (primary != null)
                for (int i = 0; i < paths.Length && pick < 0; i++)
                    if (IsDisplay(paths[i], primary) && paths[i].sourceInfo.modeInfoIdx < modes.Length) pick = i;
            if (pick < 0)
            {
                foreach (var p in paths)
                {
                    uint si = p.sourceInfo.modeInfoIdx;
                    if (si < modes.Length && modes[si].srcX == 0 && modes[si].srcY == 0) return; // main display stays
                }
                for (int i = 0; i < paths.Length && pick < 0; i++)
                    if (paths[i].sourceInfo.modeInfoIdx < modes.Length) pick = i;
            }
            if (pick < 0) return;
            uint s = paths[pick].sourceInfo.modeInfoIdx;
            int dx = modes[s].srcX, dy = modes[s].srcY;
            if (dx == 0 && dy == 0) return;
            for (int i = 0; i < modes.Length; i++)
            {
                if (modes[i].infoType != Native.MODE_INFO_TYPE_SOURCE) continue;
                modes[i].srcX -= dx;
                modes[i].srcY -= dy;
            }
        }

        static bool IsDisplay(Native.PATH_INFO p, string key)
        {
            return string.Equals(HardwareKey(p), key, StringComparison.OrdinalIgnoreCase);
        }

        // ID of the current Windows main display, or null.
        public static string PrimaryKey()
        {
            Begin();
            Native.MODE_INFO[] modes;
            foreach (var p in Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes))
            {
                uint si = p.sourceInfo.modeInfoIdx;
                if (si < modes.Length && modes[si].srcX == 0 && modes[si].srcY == 0) return HardwareKey(p);
            }
            return null;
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

        public static string Report()
        {
            var sb = new StringBuilder();
            List<DisplayInfo> list = Enumerate();
            string primary = PrimaryKey();
            foreach (var d in list)
            {
                sb.Append(string.Equals(d.Key, primary, StringComparison.OrdinalIgnoreCase) ? "* " : "  ");
                sb.Append(d.Name + "  [" + d.StatusText + "]");
                if (d.Connected) sb.Append("  " + OutputName(d.OutputTech));
                if (d.Current != null) sb.Append("  now: " + d.Current.Short());
                if (d.Saved != null) sb.Append("  saved: " + d.Saved.Summary());
                sb.AppendLine("   (ID " + d.Key + ")");
            }
            sb.AppendLine("(* = Windows main display)");
            return sb.ToString();
        }

        // Save the current settings of every display that is on (they are restored when Setup Switcher
        // turns the display on again).
        public static string SaveActive()
        {
            Begin();
            Native.MODE_INFO[] modes;
            var sb = new StringBuilder();
            foreach (var p in Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes))
            {
                DisplayState st = CaptureState(p, modes);
                if (st == null) continue;
                st.Save(StateFile(st.Key));
                sb.AppendLine("Saved " + st.Name + ": " + st.Summary());
            }
            return sb.Length > 0 ? sb.ToString() : "No display is on.";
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
        const string RunName = "SetupSwitcher";
        const string OldRunName = "TvToggle";   // the name of the "start with Windows" entry before the rename

        readonly NotifyIcon icon;
        readonly ToolStripMenuItem toggleItem;
        readonly ToolStripMenuItem autoStartItem;
        readonly ToolStripMenuItem audioStatusItem;
        readonly ToolStripMenuItem keepAudioItem;
        readonly ToolStripMenuItem audioDeviceItem;
        readonly ToolStripMenuItem displaysItem;
        readonly ToolStripMenuItem presetHeader;
        readonly List<ToolStripItem> presetItems = new List<ToolStripItem>();
        readonly ToolStripMenuItem settingsItem;

        // the preset applied last (kept in settings.ini, also across restarts and renames)
        static string LastPreset
        {
            get { try { return Settings.Load().LastPreset; } catch { return ""; } }
        }
        readonly Icon iconOn, iconOff;
        readonly System.Threading.SynchronizationContext ui;
        readonly System.Windows.Forms.Timer debounce;
        PropertiesForm props;
        bool busy;

        // window positions per display layout (WindowLayouts.cs)
        readonly System.Windows.Forms.Timer windowTimer;
        string layoutKey;                  // the displays that are on, as last seen
        DateTime snapshotPausedUntil;      // no saving right after a change, before the windows are put back
        WindowLayouts.StartupRestore startup;   // after Windows starts: putting the windows of the last session back
        DateTime startupUntil;
        System.Windows.Forms.Timer startupTimer;

        public static int Run()
        {
            bool created;
            using (var mutex = new System.Threading.Mutex(true, @"Local\SetupSwitcherTray", out created))
            {
                if (!created) return 0; // already running
                try { File.Delete(Path.Combine(App.Dir, "SetupSwitcher.old.exe")); } catch { } // left over from an update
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
            toggleItem = new ToolStripMenuItem("Toggle display", null, delegate { Toggle(); });
            settingsItem = new ToolStripMenuItem("Settings...", null, delegate { ShowProperties(); });
            autoStartItem = new ToolStripMenuItem("Start with Windows", null, delegate { SetAutoStart(!autoStartItem.Checked); });
            audioStatusItem = new ToolStripMenuItem("TV audio");
            audioStatusItem.Enabled = false;
            keepAudioItem = new ToolStripMenuItem("Keep TV audio active", null, delegate { SetKeepAudio(!keepAudioItem.Checked); });
            audioDeviceItem = new ToolStripMenuItem("TV audio device");
            audioDeviceItem.DropDownItems.Add("(loading)");
            audioDeviceItem.DropDownOpening += delegate { FillAudioDevices(); };
            displaysItem = new ToolStripMenuItem("Displays");
            displaysItem.DropDownItems.Add("(loading)");
            displaysItem.DropDownOpening += delegate { FillDisplays(); };
            presetHeader = new ToolStripMenuItem("Presets");
            presetHeader.Enabled = false;
            menu.Items.Add(toggleItem);
            menu.Items.Add(displaysItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(presetHeader);      // the presets are inserted below it when the menu opens
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(audioStatusItem);
            menu.Items.Add(keepAudioItem);
            menu.Items.Add(audioDeviceItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(settingsItem);
            menu.Items.Add(autoStartItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { ExitThread(); });
            menu.Opening += delegate { UpdateState(); UpdateAudioItems(); FillPresets(); };
            ui = System.Threading.SynchronizationContext.Current;

            icon = new NotifyIcon();
            icon.ContextMenuStrip = menu;
            icon.Icon = iconOff;
            icon.Text = App.Name;
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) OnLeftClick(); };
            icon.Visible = true;

            debounce = new System.Windows.Forms.Timer();
            debounce.Interval = 700;
            debounce.Tick += delegate
            {
                debounce.Stop();
                UpdateState();
                CheckLayoutChange();
                if (props != null && !props.IsDisposed) props.Reload();
            };
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

            // Keep the window positions of the current layout up to date, so they are known even
            // when the displays are changed outside Setup Switcher (Setup Switcher also saves them right before
            // it changes the displays).
            layoutKey = CurrentLayout();
            windowTimer = new System.Windows.Forms.Timer();
            windowTimer.Interval = 30000;
            windowTimer.Tick += delegate { SaveWindows(); };
            windowTimer.Start();
            SystemEvents.SessionEnding += OnSessionEnding;
            StartStartupRestore();

            InitAutoStart();
            UpdateState();
            StartAudio();
        }

        // ---- Presets ----

        void FillPresets()
        {
            ContextMenuStrip menu = icon.ContextMenuStrip;
            foreach (ToolStripItem it in presetItems) menu.Items.Remove(it);
            presetItems.Clear();

            List<Preset> list;
            try { list = Presets.Load(); }
            catch (Exception ex)
            {
                list = new List<Preset>();
                var err = new ToolStripMenuItem("Error: " + ex.Message);
                err.Enabled = false;
                presetItems.Add(err);
            }
            if (list.Count == 0 && presetItems.Count == 0)
            {
                var none = new ToolStripMenuItem("No presets yet - add them in Settings");
                none.Enabled = false;
                presetItems.Add(none);
            }
            Preset current = null;
            try { current = Presets.Current(list, LastPreset); } catch { }
            foreach (Preset p in list)
            {
                Preset preset = p;
                var item = new ToolStripMenuItem(p.Name.Replace("&", "&&"), null, delegate { ApplyPreset(preset); });
                item.Checked = p == current;
                item.Enabled = !busy;
                presetItems.Add(item);
            }

            int at = menu.Items.IndexOf(presetHeader) + 1;
            foreach (ToolStripItem it in presetItems) menu.Items.Insert(at++, it);
        }

        void ApplyPreset(Preset p)
        {
            if (busy) return;
            busy = true;
            var problems = new List<string>();
            bool turnedOn = false;
            try { turnedOn = Presets.ApplyDisplays(p); }
            catch (Exception ex) { problems.Add(ex.Message); }
            problems.AddRange(Presets.ApplySettings(p));
            try { Settings.Update(s => s.LastPreset = p.Name); } catch { }
            UpdateState();

            // The audio devices may have to wait for the TV's HDMI audio to appear: do that in the background.
            var t = new System.Threading.Thread(delegate ()
            {
                try { problems.AddRange(Presets.ApplyAudio(p, turnedOn)); }
                catch (Exception ex) { problems.Add(ex.Message); }
                ui.Post(delegate
                {
                    busy = false;
                    if (problems.Count > 0)
                        icon.ShowBalloonTip(6000, App.Name + " - " + p.Name, string.Join("\n", problems.ToArray()), ToolTipIcon.Warning);
                    UpdateState();
                }, null);
            });
            t.IsBackground = true;
            t.SetApartmentState(System.Threading.ApartmentState.MTA);
            t.Start();
        }

        // ---- Single displays ----

        void FillDisplays()
        {
            displaysItem.DropDownItems.Clear();
            List<DisplayInfo> list;
            try { list = Displays.Enumerate(); }
            catch (Exception ex)
            {
                var err = new ToolStripMenuItem("Error: " + ex.Message);
                err.Enabled = false;
                displaysItem.DropDownItems.Add(err);
                return;
            }

            var counts = new Dictionary<string, int>();
            foreach (DisplayInfo d in list)
                if (d.Connected) counts[d.Name] = (counts.ContainsKey(d.Name) ? counts[d.Name] : 0) + 1;
            foreach (DisplayInfo d in list)
            {
                if (!d.Connected) continue;
                DisplayInfo display = d;
                string label = d.Name + (counts[d.Name] > 1 ? " (" + d.Key + ")" : "") +
                               (d.Active ? "  -  on, click to turn off" : "  -  off, click to turn on");
                var item = new ToolStripMenuItem(label.Replace("&", "&&"), null, delegate { SwitchDisplay(display); });
                item.Checked = d.Active;
                item.Enabled = !busy;
                displaysItem.DropDownItems.Add(item);
            }
            if (displaysItem.DropDownItems.Count == 0)
            {
                var none = new ToolStripMenuItem("No displays connected");
                none.Enabled = false;
                displaysItem.DropDownItems.Add(none);
            }
        }

        void SwitchDisplay(DisplayInfo d)
        {
            if (busy) return;
            busy = true;
            try
            {
                if (d.Active) Displays.TurnOffDisplay(d.Key);
                else Displays.TurnOnDisplay(d.Key);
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

        // ---- Window positions per display layout ----

        static string CurrentLayout()
        {
            try { return Displays.LayoutKey(); } catch { return null; }
        }

        static bool RememberWindows()
        {
            try { return Settings.Load().RememberWindows; } catch { return false; }
        }

        void SaveWindows()
        {
            if (busy || startup != null || DateTime.Now < snapshotPausedUntil || !RememberWindows()) return;
            string key = CurrentLayout();
            if (key == null || key != layoutKey) return;   // changed, and not handled yet
            try { WindowLayouts.Save(key); } catch { }
        }

        // After the set of displays changed (by Setup Switcher or otherwise): put the windows back where
        // they were the last time these displays were on. Twice, because Windows and the programs
        // move windows around for a few seconds after a change.
        void CheckLayoutChange()
        {
            string key = CurrentLayout();
            if (key == null || key == layoutKey) return;
            layoutKey = key;
            snapshotPausedUntil = DateTime.Now.AddSeconds(15);
            if (!RememberWindows()) return;
            if (startup != null)
            {
                // still starting up (Windows may turn the displays on one by one): continue with the
                // last session's windows of this layout
                startup = WindowLayouts.BeginStartup(key);
                startupUntil = DateTime.Now.AddMinutes(5);
                if (startup == null) EndStartupRestore();
                return;
            }
            After(1500, delegate { RestoreWindows(key); });
            After(4500, delegate { RestoreWindows(key); });
        }

        // After Windows starts (or after signing in again), the programs open their windows where
        // they like. For 5 minutes, put each window that appears back where it was in the last
        // session. Not when only Setup Switcher was restarted.
        void StartStartupRestore()
        {
            if (!RememberWindows() || !JustSignedIn()) return;
            try { startup = WindowLayouts.BeginStartup(layoutKey); } catch { startup = null; }
            if (startup == null) return;
            startupUntil = DateTime.Now.AddMinutes(5);
            startupTimer = new System.Windows.Forms.Timer();
            startupTimer.Interval = 2000;
            startupTimer.Tick += delegate
            {
                if (startup == null || DateTime.Now > startupUntil || CurrentLayout() != startup.Layout)
                {
                    EndStartupRestore();
                    return;
                }
                try { startup.Step(); } catch { }
            };
            startupTimer.Start();
            try { startup.Step(); } catch { }
        }

        void EndStartupRestore()
        {
            startup = null;
            if (startupTimer != null) startupTimer.Stop();
        }

        // Windows started or the user signed in within the last 15 minutes: the shell (explorer)
        // of this session is that new.
        static bool JustSignedIn()
        {
            try
            {
                int session = Process.GetCurrentProcess().SessionId;
                DateTime first = DateTime.MaxValue;
                foreach (Process p in Process.GetProcessesByName("explorer"))
                {
                    try { if (p.SessionId == session && p.StartTime < first) first = p.StartTime; }
                    catch { }
                    finally { p.Dispose(); }
                }
                return first != DateTime.MaxValue && (DateTime.Now - first).TotalMinutes < 15;
            }
            catch
            {
                return false;
            }
        }

        // Signing out or shutting down: save where the windows are now
        void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            if (ui != null) ui.Send(delegate { SaveWindows(); }, null);
        }

        void RestoreWindows(string key)
        {
            if (CurrentLayout() != key) return;
            try { WindowLayouts.Restore(key, IntPtr.Zero); } catch { }
        }

        static void After(int ms, Action action)
        {
            var t = new System.Windows.Forms.Timer();
            t.Interval = ms;
            t.Tick += delegate
            {
                t.Stop();
                t.Dispose();
                action();
            };
            t.Start();
        }

        void OnDisplayChanged(object sender, EventArgs e)
        {
            // may arrive on another thread: update on the UI thread after things settle
            if (ui != null) ui.Post(delegate { debounce.Stop(); debounce.Start(); }, null);
        }

        // ---- Left-click on the tray icon (chosen in Settings > General) ----

        void OnLeftClick()
        {
            Settings s;
            try { s = Settings.Load(); } catch { s = new Settings(); }
            switch (s.Click)
            {
                case Settings.ClickMenu: ShowMenu(); break;
                case Settings.ClickToggle: Toggle(); break;
                case Settings.ClickNext:
                case Settings.ClickTwo: ApplyNextPreset(s); break;
                default: ShowProperties(); break;
            }
        }

        void ApplyNextPreset(Settings s)
        {
            if (busy) return;
            Preset next = null;
            try
            {
                next = Presets.Next(Presets.Load(), s.Click == Settings.ClickTwo, s.ClickPresetA, s.ClickPresetB, s.LastPreset);
            }
            catch (Exception ex)
            {
                icon.ShowBalloonTip(5000, App.Name, ex.Message, ToolTipIcon.Warning);
                return;
            }
            if (next == null)
            {
                icon.ShowBalloonTip(5000, App.Name, s.Click == Settings.ClickTwo
                    ? "Make two presets to switch between them." : "Make a preset first.", ToolTipIcon.Info);
                ShowProperties();
                return;
            }
            ApplyPreset(next);
        }

        // NotifyIcon has no public way to open its menu at the icon; this is what a right-click does.
        void ShowMenu()
        {
            try
            {
                typeof(NotifyIcon).GetMethod("ShowContextMenu",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(icon, null);
            }
            catch
            {
                icon.ContextMenuStrip.Show(Cursor.Position);
            }
        }

        void Toggle()
        {
            if (busy) return;
            busy = true;
            try
            {
                DisplayInfo d = Displays.ToggleTarget(Displays.Enumerate(), Settings.Load().ToggleDisplay);
                if (d == null) throw new InvalidOperationException("No display is connected.");
                Displays.ToggleDisplay(d.Key);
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
                props = new PropertiesForm(() => IsAutoStart(), on => SetAutoStart(on), p => ApplyPreset(p));
                props.SettingsChanged = delegate { UpdateState(); };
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
            // the display the toggle switches (Settings > General): its state in the icon and tooltip
            string text;
            try
            {
                List<DisplayInfo> list = Displays.Enumerate();
                DisplayInfo t = Displays.ToggleTarget(list, Settings.Load().ToggleDisplay);
                if (t == null)
                {
                    icon.Icon = iconOff;
                    text = App.Name;
                    toggleItem.Text = "No display connected";
                    toggleItem.Enabled = false;
                }
                else
                {
                    string label = t.Name.Replace("&", "&&");
                    if (!t.Connected)
                    {
                        icon.Icon = iconOff;
                        text = t.Name + ": not connected";
                        toggleItem.Text = t.Name.Replace("&", "&&") + " is not connected";
                        toggleItem.Enabled = false;
                    }
                    else if (t.Active)
                    {
                        icon.Icon = iconOn;
                        text = t.Name + ": On" + (t.Current != null ? " " + t.Current.Short() : "");
                        bool othersOn = list.Exists(d => d.Active && d != t);
                        toggleItem.Text = othersOn ? "Turn off " + label : "Turn off " + label + ", turn the others on";
                        toggleItem.Enabled = true;
                    }
                    else
                    {
                        icon.Icon = iconOff;
                        text = t.Name + ": Off";
                        toggleItem.Text = "Turn on " + label;
                        toggleItem.Enabled = true;
                    }
                }
            }
            catch (Exception ex)
            {
                text = App.Name + ": " + ex.Message;
            }

            // what a left-click does: in the tooltip and as the bold menu item
            string click = Settings.ClickSettings;
            try { click = Settings.Load().Click; } catch { }
            string hint;
            switch (click)
            {
                case Settings.ClickMenu: hint = ""; break;
                case Settings.ClickToggle:
                    hint = !toggleItem.Enabled ? "" : "Click: " + (toggleItem.Text.StartsWith("Turn on") ? "turn on" : "turn off");
                    break;
                case Settings.ClickNext: hint = "Click: next preset"; break;
                case Settings.ClickTwo: hint = "Click: switch preset"; break;
                default: hint = "Click: settings"; break;
            }
            SetBold(toggleItem, click == Settings.ClickToggle);
            SetBold(settingsItem, click == Settings.ClickSettings);

            string preset = null;
            try
            {
                Preset cur = Presets.Current(Presets.Load(), LastPreset);
                if (cur != null) preset = "Preset: " + cur.Name;
            }
            catch { }
            var lines = new List<string>();
            if (preset != null) lines.Add(preset);
            lines.Add(text);
            if (hint.Length > 0) lines.Add(hint);
            string tip = string.Join("\n", lines.ToArray());
            icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        static void SetBold(ToolStripMenuItem item, bool bold)
        {
            if (item.Font.Bold != bold) item.Font = new Font(item.Font, bold ? FontStyle.Bold : FontStyle.Regular);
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
            // The app was called TV Toggle before: move its "start with Windows" entry to the new name.
            bool wasOn = false;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k != null && k.GetValue(OldRunName) != null)
                    {
                        k.DeleteValue(OldRunName, false);
                        wasOn = true;
                    }
                }
            }
            catch { }

            // Registered automatically on first start; the autostart-off file remembers if the user turned it off.
            if (wasOn || IsAutoStart() || !File.Exists(OptOutPath())) SetAutoStart(true);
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
                else File.WriteAllText(OptOutPath(), "Setup Switcher does not start with Windows (delete this file to undo)\r\n");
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
            SystemEvents.SessionEnding -= OnSessionEnding;
            debounce.Stop();
            windowTimer.Stop();
            EndStartupRestore();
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
    // "Keep these display settings?" - goes back by itself after 15 seconds, like Windows does,
    // in case the new resolution or refresh rate leaves the screen black.
    // ------------------------------------------------------------------------------------------
    class KeepChangesForm : Form
    {
        int left = 15;
        readonly Label countdown;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

        KeepChangesForm()
        {
            Text = App.Name;
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.None;
            float k;
            using (Graphics g = CreateGraphics()) k = g.DpiX / 96f;
            Func<int, int> S = v => (int)Math.Round(v * k);

            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(440), S(130));

            var title = new Label();
            title.Text = "Keep these display settings?";
            title.Font = new Font(Font.FontFamily, Font.Size * 1.25f, FontStyle.Bold);
            title.AutoSize = true;
            title.Location = new Point(S(16), S(14));

            countdown = new Label();
            countdown.AutoSize = true;
            countdown.Location = new Point(S(16), S(48));

            var keep = new Button();
            keep.Text = "Keep changes";
            keep.DialogResult = DialogResult.OK;
            keep.Size = new Size(S(120), S(30));
            keep.Location = new Point(ClientSize.Width - S(16 + 120 + 8 + 100), ClientSize.Height - S(44));

            var revert = new Button();
            revert.Text = "Revert";
            revert.DialogResult = DialogResult.Cancel;
            revert.Size = new Size(S(100), S(30));
            revert.Location = new Point(ClientSize.Width - S(16 + 100), ClientSize.Height - S(44));

            Controls.AddRange(new Control[] { title, countdown, keep, revert });
            CancelButton = revert;
            ActiveControl = revert;   // Enter on a black screen goes back

            ShowCountdown();
            timer.Interval = 1000;
            timer.Tick += delegate
            {
                left--;
                ShowCountdown();
                if (left <= 0) { timer.Stop(); DialogResult = DialogResult.Cancel; }
            };
            Shown += delegate { timer.Start(); };
            FormClosed += delegate { timer.Stop(); timer.Dispose(); };
        }

        void ShowCountdown()
        {
            countdown.Text = "Going back to the previous settings in " + left + " second" + (left == 1 ? "" : "s") + ".";
        }

        // true = keep the new settings
        public static bool Ask(IWin32Window owner)
        {
            using (var f = new KeepChangesForm()) return f.ShowDialog(owner) == DialogResult.OK;
        }
    }

    // ------------------------------------------------------------------------------------------
    // Properties window
    // ------------------------------------------------------------------------------------------
    class PropertiesForm : Form
    {
        readonly ListView list;
        readonly TextBox details;
        readonly Button forgetButton, turnOnButton, turnOffButton;

        // Presets tab
        List<Preset> presets = new List<Preset>();
        readonly ListBox presetList;
        readonly Control presetEditor;
        readonly TextBox presetName;
        readonly DataGridView presetGrid;
        readonly DataGridViewComboBoxColumn colAction, colRes, colHz, colScale, colHdr;
        readonly DataGridViewCheckBoxColumn colMain;
        readonly ComboBox presetOut, presetIn;
        readonly Action<Preset> applyPreset;
        Preset shownPreset;   // the preset shown in the editor
        bool presetLoading;
        const string ActOn = "Turn on", ActOff = "Turn off", ActKeep = "Don't change";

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
        readonly RadioButton clickSettings, clickMenu, clickToggle, clickNext, clickTwo;
        readonly ComboBox clickA, clickB, clickDisplay;
        readonly CheckBox autoStartCheck, rememberWindowsCheck;
        public Action SettingsChanged;   // the tray icon updates its tooltip and menu
        readonly Func<bool> isAutoStart;
        readonly Action<bool> setAutoStart;
        bool generalLoading;

        // An entry of the playback device list
        class DeviceItem
        {
            public string Name, Label;
            public override string ToString() { return Label; }
        }

        // An entry of a resolution / refresh rate / scale / HDR list. Value: "WxH" string or an
        // int; null, 0 or -1 = "Don't change".
        class Choice
        {
            public readonly string Text;
            public readonly object Value;
            public Choice(string text, object value) { Text = text; Value = value; }
            public override string ToString() { return Text; }
        }

        const string KeepText = "Don't change";

        // Displays tab: settings of the selected display
        readonly FlowLayoutPanel modePanel;
        readonly ComboBox modeRes, modeHz, modeScale, modeHdr;
        string modeKey;
        DisplayOptions modeOptions;
        DisplayNow modeNow;
        bool modeLoading;

        public PropertiesForm(Func<bool> isAutoStart, Action<bool> setAutoStart, Action<Preset> applyPreset)
        {
            this.isAutoStart = isAutoStart;
            this.setAutoStart = setAutoStart;
            this.applyPreset = applyPreset;
            Text = App.Name + " - Settings";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.None;
            float k;
            using (Graphics g = CreateGraphics()) k = g.DpiX / 96f;
            Func<int, int> S = v => (int)Math.Round(v * k);

            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(1120), S(640));
            MinimumSize = new Size(S(680), S(500));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            tabs.Padding = new Point(S(14), S(5));

            // ================= Presets tab =================
            var presetsPage = new TabPage("Presets");
            presetsPage.Padding = new Padding(S(14));
            presetsPage.UseVisualStyleBackColor = true;

            presetList = new ListBox();
            presetList.Dock = DockStyle.Fill;
            presetList.IntegralHeight = false;
            presetList.SelectedIndexChanged += delegate
            {
                if (presetLoading) return;
                CommitName();   // keep a name that was typed but not confirmed yet
                ShowPreset(SelectedPreset());
            };

            var listButtons = new FlowLayoutPanel();
            listButtons.Dock = DockStyle.Fill;
            listButtons.AutoSize = true;
            listButtons.Margin = new Padding(0, S(6), 0, 0);
            Button newButton = MakeButton("New from current setup", S, delegate { NewPreset(); });
            new ToolTip().SetToolTip(newButton, "Makes a preset of what is set now: displays on/off, main display, " +
                "resolution, refresh rate, scale, HDR, playback and recording device.");
            listButtons.Controls.Add(newButton);
            listButtons.Controls.Add(MakeButton("Copy", S, delegate { CopyPreset(); }));
            listButtons.Controls.Add(MakeButton("Delete", S, delegate { DeletePreset(); }));
            listButtons.Controls.Add(MakeButton("Up", S, delegate { MovePreset(-1); }));
            listButtons.Controls.Add(MakeButton("Down", S, delegate { MovePreset(1); }));

            var left = new TableLayoutPanel();
            left.Dock = DockStyle.Fill;
            left.ColumnCount = 1;
            left.RowCount = 2;
            left.Margin = new Padding(0, 0, S(12), 0);
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.Controls.Add(presetList, 0, 0);
            left.Controls.Add(listButtons, 0, 1);

            var presetIntro = new Label();
            presetIntro.AutoSize = true;
            presetIntro.Dock = DockStyle.Fill;
            presetIntro.Margin = new Padding(0, 0, 0, S(8));
            presetIntro.Text = "A preset turns displays on or off, picks the main display, sets the resolution, refresh rate, " +
                               "scale and HDR of each display, and the default playback and recording devices. Choose it from " +
                               "the tray menu, or run:  SetupSwitcher.exe preset \"NAME\"";

            var nameLabel = new Label();
            nameLabel.Text = "Name:";
            nameLabel.AutoSize = true;
            nameLabel.Margin = new Padding(0, S(6), S(8), 0);
            presetName = new TextBox();
            presetName.Width = S(320);
            presetName.Leave += delegate { CommitName(); };
            presetName.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { CommitName(); e.SuppressKeyPress = true; } };
            var nameRow = Row(S, nameLabel, presetName);

            presetGrid = new DataGridView();
            presetGrid.Dock = DockStyle.Fill;
            presetGrid.AllowUserToAddRows = false;
            presetGrid.AllowUserToDeleteRows = false;
            presetGrid.AllowUserToResizeRows = false;
            presetGrid.RowHeadersVisible = false;
            presetGrid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            presetGrid.EditMode = DataGridViewEditMode.EditOnEnter;
            presetGrid.BackgroundColor = SystemColors.Window;
            presetGrid.BorderStyle = BorderStyle.FixedSingle;
            presetGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            presetGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            presetGrid.RowTemplate.Height = S(26);
            var colName = new DataGridViewTextBoxColumn();
            colName.HeaderText = "Display";
            colName.ReadOnly = true;
            colName.FillWeight = 22;
            var colNow = new DataGridViewTextBoxColumn();
            colNow.HeaderText = "Now";
            colNow.ReadOnly = true;
            colNow.FillWeight = 6;
            colAction = new DataGridViewComboBoxColumn();
            colAction.HeaderText = "On / off";
            colAction.Items.AddRange(ActOn, ActOff, ActKeep);
            colAction.FlatStyle = FlatStyle.Flat;
            colAction.FillWeight = 13;
            colMain = new DataGridViewCheckBoxColumn();
            colMain.HeaderText = "Main";
            colMain.FillWeight = 6;
            colRes = SettingColumn("Resolution", 15);
            colHz = SettingColumn("Refresh rate", 13);
            colScale = SettingColumn("Scale", 17);
            colHdr = SettingColumn("HDR", 13);
            presetGrid.Columns.AddRange(colName, colNow, colAction, colMain, colRes, colHz, colScale, colHdr);
            presetGrid.CurrentCellDirtyStateChanged += delegate
            {
                if (presetGrid.IsCurrentCellDirty) presetGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            presetGrid.CellValueChanged += (s, e) => OnPresetCellChanged(e);
            presetGrid.DataError += (s, e) => { e.ThrowException = false; };

            var outLabel = new Label();
            outLabel.Text = "Playback device:";
            outLabel.AutoSize = true;
            outLabel.Margin = new Padding(0, S(6), S(8), 0);
            presetOut = new ComboBox();
            presetOut.DropDownStyle = ComboBoxStyle.DropDownList;
            presetOut.Width = S(420);
            presetOut.SelectionChangeCommitted += delegate { OnPresetAudioChanged(); };
            var inLabel = new Label();
            inLabel.Text = "Recording device:";
            inLabel.AutoSize = true;
            inLabel.Margin = new Padding(0, S(6), S(8), 0);
            presetIn = new ComboBox();
            presetIn.DropDownStyle = ComboBoxStyle.DropDownList;
            presetIn.Width = S(420);
            presetIn.SelectionChangeCommitted += delegate { OnPresetAudioChanged(); };
            outLabel.MinimumSize = inLabel.MinimumSize = new Size(S(120), 0);
            var outRow = Row(S, outLabel, presetOut);
            var inRow = Row(S, inLabel, presetIn);

            var editorButtons = Row(S,
                MakeButton("Use current setup", S, delegate { UseCurrentSetup(); }),
                MakeButton("Apply now", S, delegate { CommitName(); if (shownPreset != null) applyPreset(shownPreset); }));
            editorButtons.Margin = new Padding(0, S(6), 0, 0);

            var editor = new TableLayoutPanel();
            editor.Dock = DockStyle.Fill;
            editor.ColumnCount = 1;
            editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Control[] editorRows = { nameRow, presetGrid, outRow, inRow, editorButtons };
            editor.RowCount = editorRows.Length;
            for (int i = 0; i < editorRows.Length; i++)
            {
                editor.RowStyles.Add(editorRows[i] == presetGrid ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
                editor.Controls.Add(editorRows[i], 0, i);
            }
            presetEditor = editor;

            var pl = new TableLayoutPanel();
            pl.Dock = DockStyle.Fill;
            pl.ColumnCount = 2;
            pl.RowCount = 2;
            pl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(190)));
            pl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pl.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pl.Controls.Add(presetIntro, 0, 0);
            pl.SetColumnSpan(presetIntro, 2);
            pl.Controls.Add(left, 0, 1);
            pl.Controls.Add(editor, 1, 1);
            presetsPage.Controls.Add(pl);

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
            audioIntro.Text = "While the TV is the default playback device, Setup Switcher plays an inaudible stream to it so its " +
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

            // what a left-click on the tray icon does
            clickSettings = new RadioButton();
            clickSettings.Text = "Open Settings";
            clickMenu = new RadioButton();
            clickMenu.Text = "Show the menu";
            clickToggle = new RadioButton();
            clickToggle.Text = "Turn a display on or off (if it is the only one on, the others are turned on instead):";
            clickNext = new RadioButton();
            clickNext.Text = "Apply the next preset (in the order of the Presets tab, then back to the first)";
            clickTwo = new RadioButton();
            clickTwo.Text = "Switch between two presets:";
            GroupBox clickBox = MakeGroup("When the tray icon is clicked", S, clickSettings, clickMenu, clickToggle, clickNext, clickTwo);
            FlowLayoutPanel clickFlow = (FlowLayoutPanel)clickBox.Controls[0];

            clickDisplay = ModeCombo(S, 300);
            FlowLayoutPanel displayRow = Row(S, clickDisplay);
            displayRow.Dock = DockStyle.None;
            displayRow.Margin = new Padding(S(18), 0, 0, S(4));
            clickFlow.Controls.Add(displayRow);
            clickFlow.Controls.SetChildIndex(displayRow, clickFlow.Controls.IndexOf(clickToggle) + 1);

            clickA = ModeCombo(S, 220);
            clickB = ModeCombo(S, 220);
            FlowLayoutPanel twoRow = Row(S, clickA, ModeLabel("and", S), clickB);
            twoRow.Dock = DockStyle.None;
            twoRow.Margin = new Padding(S(18), 0, 0, S(4));
            clickFlow.Controls.Add(twoRow);
            clickBox.Dock = DockStyle.None;
            foreach (RadioButton rb in new[] { clickSettings, clickMenu, clickToggle, clickNext, clickTwo })
                rb.CheckedChanged += (s, e) => { if (((RadioButton)s).Checked) SaveClick(); };
            clickA.SelectionChangeCommitted += delegate { SaveClick(); };
            clickB.SelectionChangeCommitted += delegate { SaveClick(); };
            clickDisplay.SelectionChangeCommitted += delegate { SaveClick(); };

            autoStartCheck = new CheckBox();
            autoStartCheck.Text = "Start Setup Switcher with Windows";
            autoStartCheck.AutoSize = true;
            autoStartCheck.Margin = new Padding(0, 0, 0, S(14));
            autoStartCheck.CheckedChanged += delegate { if (!generalLoading) this.setAutoStart(autoStartCheck.Checked); };

            // window positions per display layout
            rememberWindowsCheck = new CheckBox();
            rememberWindowsCheck.Text = "Put windows back where they were when the displays change (remembered for each " +
                                        "set of displays that are on; windows opened or closed in between are left as they are)";
            rememberWindowsCheck.AutoSize = true;
            rememberWindowsCheck.MaximumSize = new Size(S(820), 0);
            rememberWindowsCheck.Margin = new Padding(0, 0, 0, S(4));
            rememberWindowsCheck.CheckedChanged += delegate
            {
                if (generalLoading) return;
                bool on = rememberWindowsCheck.Checked;
                try { Settings.Update(s => s.RememberWindows = on); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            var forgetWindows = MakeButton("Forget window positions", S, delegate
            {
                if (MessageBox.Show(this, "Forget the window positions remembered for every set of displays?", App.Name,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                WindowLayouts.Forget();
            });
            forgetWindows.Margin = new Padding(S(18), 0, 0, S(14));

            var usage = new Label();
            usage.AutoSize = true;
            usage.MaximumSize = new Size(S(820), 0);
            usage.Margin = new Padding(0, 0, 0, S(14));
            usage.Text = "Right-click on the tray icon opens the menu: presets, turning single displays on or off, " +
                         "the TV audio keep-alive and these settings.";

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

            gen.Controls.Add(clickBox);
            gen.Controls.Add(rememberWindowsCheck);
            gen.Controls.Add(forgetWindows);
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
            layout.RowCount = 5;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, S(170)));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // resolution / refresh rate / scale / HDR of the selected display
            modeRes = ModeCombo(S, 150);
            modeHz = ModeCombo(S, 90);
            modeScale = ModeCombo(S, 150);
            modeHdr = ModeCombo(S, 100);
            modeRes.SelectedIndexChanged += delegate
            {
                if (modeLoading) return;
                var hz = modeHz.SelectedItem as Choice;
                FillRates(modeHz, modeOptions, ChoiceText(modeRes), hz != null ? hz.Value : null, false);
            };
            modePanel = new FlowLayoutPanel();
            modePanel.Dock = DockStyle.Fill;
            modePanel.AutoSize = true;
            modePanel.WrapContents = true;
            modePanel.Margin = new Padding(0, S(8), 0, 0);
            modePanel.Controls.Add(ModeLabel("Resolution:", S));
            modePanel.Controls.Add(modeRes);
            modePanel.Controls.Add(ModeLabel("Refresh rate:", S));
            modePanel.Controls.Add(modeHz);
            modePanel.Controls.Add(ModeLabel("Scale:", S));
            modePanel.Controls.Add(modeScale);
            modePanel.Controls.Add(ModeLabel("HDR:", S));
            modePanel.Controls.Add(modeHdr);
            modePanel.Controls.Add(MakeButton("Apply", S, delegate { ApplyModeChanges(); }));

            var intro = new Label();
            intro.AutoSize = true;
            intro.Dock = DockStyle.Fill;
            intro.Margin = new Padding(0, 0, 0, S(8));
            intro.Text = "Turn any display on or off, and change its resolution, refresh rate, scale and HDR. When Setup Switcher " +
                         "turns a display off, its settings and position are saved and come back when it is turned on again.";

            list = new ListView();
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = false;
            list.Columns.Add("Display");
            list.Columns.Add("Connection");
            list.Columns.Add("Status");
            list.Columns.Add("Current");
            list.Columns.Add("Saved settings");
            list.Columns.Add("Saved at");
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

            turnOnButton = MakeButton("Turn on", S, delegate { SwitchSelected(true); });
            turnOffButton = MakeButton("Turn off", S, delegate { SwitchSelected(false); });
            turnOnButton.Enabled = turnOffButton.Enabled = false;

            buttons.Controls.Add(forgetButton);
            buttons.Controls.Add(refresh);
            buttons.Controls.Add(turnOffButton);
            buttons.Controls.Add(turnOnButton);

            layout.Controls.Add(intro, 0, 0);
            layout.Controls.Add(list, 0, 1);
            layout.Controls.Add(modePanel, 0, 2);
            layout.Controls.Add(details, 0, 3);
            layout.Controls.Add(buttons, 0, 4);
            displaysPage.Controls.Add(layout);

            tabs.TabPages.Add(presetsPage);
            tabs.TabPages.Add(displaysPage);
            tabs.TabPages.Add(audioPage);
            tabs.TabPages.Add(generalPage);
            tabs.SelectedIndexChanged += delegate { if (tabs.SelectedTab == generalPage) ReloadGeneral(); };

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

            Load += delegate { Reload(); ReloadPresets(null); ReloadAudio(); ReloadGeneral(); statusTimer.Start(); };
            Activated += delegate { ReloadGeneral(); };
            FormClosed += delegate { statusTimer.Stop(); statusTimer.Dispose(); };
        }

        static Button MakeButton(string text, Func<int, int> S, EventHandler click)
        {
            var b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.Margin = new Padding(0, 0, S(6), S(4));
            b.Click += click;
            return b;
        }

        // A row of controls that keeps its natural height
        static FlowLayoutPanel Row(Func<int, int> S, params Control[] controls)
        {
            var f = new FlowLayoutPanel();
            f.AutoSize = true;
            f.WrapContents = false;
            f.Dock = DockStyle.Fill;
            f.Margin = new Padding(0, 0, 0, S(8));
            f.Controls.AddRange(controls);
            return f;
        }

        // ---- Resolution / refresh rate / scale / HDR lists ----

        static ComboBox ModeCombo(Func<int, int> S, int width)
        {
            var c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Width = S(width);
            c.Margin = new Padding(0, 0, S(14), S(4));
            return c;
        }

        static Label ModeLabel(string text, Func<int, int> S)
        {
            var l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Margin = new Padding(0, S(6), S(6), 0);
            return l;
        }

        static string ResText(string res) { return res.Replace("x", " x "); }

        static string ScaleText(int scale, DisplayOptions o)
        {
            return scale + "%" + (o != null && scale == o.RecommendedScale ? " (recommended)" : "");
        }

        // keep: start with "Don't change". The current value is added if the list doesn't have it.
        static List<Choice> ResChoices(DisplayOptions o, string current, bool keep)
        {
            var l = new List<Choice>();
            if (keep) l.Add(new Choice(KeepText, null));
            if (o != null) foreach (string r in o.Resolutions) l.Add(new Choice(ResText(r), r));
            if (!string.IsNullOrEmpty(current) && !l.Exists(c => SameValue(c.Value, current)))
                l.Add(new Choice(ResText(current), current));
            return l;
        }

        static List<Choice> RateChoices(DisplayOptions o, string res, int current, bool keep, bool addCurrent)
        {
            var l = new List<Choice>();
            if (keep) l.Add(new Choice(KeepText, 0));
            if (o != null) foreach (int hz in o.RatesFor(res)) l.Add(new Choice(hz + " Hz", hz));
            if (addCurrent && current > 0 && !l.Exists(c => SameValue(c.Value, current)))
                l.Add(new Choice(current + " Hz", current));
            return l;
        }

        static List<Choice> ScaleChoices(DisplayOptions o, int current, bool keep)
        {
            var l = new List<Choice>();
            if (keep) l.Add(new Choice(KeepText, 0));
            if (o != null && o.Scales.Count > 0)
                foreach (int s in o.Scales) l.Add(new Choice(ScaleText(s, o), s));
            else
                foreach (int s in Displays.ScaleSteps) if (s <= 300) l.Add(new Choice(s + "%", s));
            if (current > 0 && !l.Exists(c => SameValue(c.Value, current))) l.Add(new Choice(current + "%", current));
            return l;
        }

        static List<Choice> HdrChoices(DisplayOptions o, int current, bool keep)
        {
            var l = new List<Choice>();
            if (keep) l.Add(new Choice(KeepText, -1));
            if (o == null || o.HdrSupported || current == 1) l.Add(new Choice("On", 1));
            l.Add(new Choice("Off", 0));
            return l;
        }

        static bool SameValue(object a, object b)
        {
            if (a is int || b is int) return Equals(a, b);
            return string.Equals(a as string ?? "", b as string ?? "", StringComparison.OrdinalIgnoreCase);
        }

        static void SetChoices(ComboBox combo, List<Choice> items, object select)
        {
            combo.BeginUpdate();
            combo.Items.Clear();
            foreach (Choice c in items) combo.Items.Add(c);
            combo.EndUpdate();
            int i = items.FindIndex(c => SameValue(c.Value, select));
            combo.SelectedIndex = i >= 0 ? i : (items.Count > 0 ? 0 : -1);
        }

        static string ChoiceText(ComboBox combo)
        {
            var c = combo.SelectedItem as Choice;
            return c != null ? c.Value as string : null;
        }

        static int ChoiceInt(ComboBox combo, int none)
        {
            var c = combo.SelectedItem as Choice;
            return c != null && c.Value is int ? (int)c.Value : none;
        }

        // the number at the start of "120 Hz" or "150% (recommended)"
        static int LeadingInt(string s)
        {
            int i = 0;
            while (i < s.Length && char.IsDigit(s[i])) i++;
            int n;
            return i > 0 && int.TryParse(s.Substring(0, i), out n) ? n : 0;
        }

        // ---- Displays tab: resolution / refresh rate / scale / HDR of the selected display ----

        void FillRates(ComboBox combo, DisplayOptions o, string res, object current, bool keep)
        {
            int hz = current is int ? (int)current : 0;
            List<Choice> items = RateChoices(o, res, hz, keep, false);
            SetChoices(combo, items, items.Exists(c => SameValue(c.Value, hz)) ? (object)hz : (items.Count > 0 ? items[0].Value : 0));
        }

        void FillModeControls(DisplayInfo d)
        {
            modeLoading = true;
            try
            {
                modeKey = null;
                modeOptions = null;
                modeNow = null;
                if (d != null && d.Active)
                {
                    try
                    {
                        modeOptions = Displays.GetOptions(d.Key);
                        modeNow = Displays.GetCurrent(d.Key);
                    }
                    catch
                    {
                        modeOptions = null;
                        modeNow = null;
                    }
                }
                bool ok = modeOptions != null && modeNow != null;
                if (ok) modeKey = d.Key;
                modePanel.Enabled = ok;
                var none = new List<Choice>();
                SetChoices(modeRes, ok ? ResChoices(modeOptions, modeNow.Resolution, false) : none, ok ? modeNow.Resolution : null);
                SetChoices(modeHz, ok ? RateChoices(modeOptions, modeNow.Resolution, modeNow.Hz, false, true) : none, ok ? modeNow.Hz : 0);
                SetChoices(modeScale, ok ? ScaleChoices(modeOptions, modeNow.Scale, false) : none, ok ? modeNow.Scale : 0);
                SetChoices(modeHdr, ok ? HdrChoices(modeOptions, modeNow.Hdr, false) : none, ok ? modeNow.Hdr : -1);
            }
            finally
            {
                modeLoading = false;
            }
        }

        void ApplyModeChanges()
        {
            if (modeKey == null || modeNow == null) return;
            string key = modeKey;
            DisplayNow before = modeNow;
            string res = ChoiceText(modeRes) ?? "";
            int hz = ChoiceInt(modeHz, 0), scale = ChoiceInt(modeScale, 0), hdr = ChoiceInt(modeHdr, -1);
            if (res == before.Resolution && hz == before.Hz && scale == before.Scale && hdr == before.Hdr) return;

            List<string> problems;
            Cursor = Cursors.WaitCursor;
            try { problems = Displays.ChangeSettings(key, res, hz, scale, hdr); }
            catch (Exception ex) { problems = new List<string> { ex.Message }; }
            finally { Cursor = Cursors.Default; }

            // A new resolution or refresh rate may leave the display black: like Windows, go back
            // unless it is confirmed.
            DisplayNow after = null;
            try { after = Displays.GetCurrent(key); } catch { }
            if (after != null && (after.Resolution != before.Resolution || after.Hz != before.Hz) && !KeepChangesForm.Ask(this))
            {
                try { problems = Displays.ChangeSettings(key, before.Resolution, before.Hz, before.Scale, before.Hdr); }
                catch (Exception ex) { problems = new List<string> { ex.Message }; }
            }
            if (problems.Count > 0)
                MessageBox.Show(this, string.Join("\n", problems.ToArray()), App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Reload();
        }

        // ---- Presets tab ----

        Preset SelectedPreset()
        {
            return presetList.SelectedItem as Preset;
        }

        void ReloadPresets(string select)
        {
            shownPreset = null;
            try { presets = Presets.Load(); }
            catch (Exception ex)
            {
                presets = new List<Preset>();
                MessageBox.Show(this, ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            presetLoading = true;
            try
            {
                presetList.BeginUpdate();
                presetList.Items.Clear();
                foreach (Preset p in presets) presetList.Items.Add(p);
                presetList.EndUpdate();
                int index = 0;
                if (select != null)
                    index = Math.Max(0, presets.FindIndex(x => string.Equals(x.Name, select, StringComparison.OrdinalIgnoreCase)));
                if (presetList.Items.Count > 0) presetList.SelectedIndex = Math.Min(index, presetList.Items.Count - 1);
            }
            finally
            {
                presetLoading = false;
            }
            ShowPreset(SelectedPreset());
        }

        void SavePresets()
        {
            try { Presets.Save(presets); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void ShowPreset(Preset p)
        {
            shownPreset = p;
            presetLoading = true;
            try
            {
                presetEditor.Enabled = p != null;
                presetName.Text = p != null ? p.Name : "";
                presetGrid.Rows.Clear();
                if (p != null)
                {
                    List<DisplayInfo> displays;
                    try { displays = Displays.Enumerate(); }
                    catch { displays = new List<DisplayInfo>(); }
                    var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (DisplayInfo d in displays)
                    {
                        if (!shown.Add(d.Key)) continue;
                        AddPresetRow(p, d.Key, d.Name + "  (" + d.Key + ")", d.StatusText);
                    }
                    var extra = new List<string>(p.On);
                    extra.AddRange(p.Off);
                    foreach (string key in extra)
                        if (shown.Add(key)) AddPresetRow(p, key, key, "Unknown");
                }
                FillAudioCombo(presetOut, AudioDevices.Output, p != null ? p.AudioOut : "");
                FillAudioCombo(presetIn, AudioDevices.Input, p != null ? p.AudioIn : "");
                presetGrid.CurrentCell = null;
                presetGrid.ClearSelection();
            }
            finally
            {
                presetLoading = false;
            }
        }

        void AddPresetRow(Preset p, string key, string name, string now)
        {
            string act = p.ActionFor(key);
            int i = presetGrid.Rows.Add(name, now, act == "on" ? ActOn : act == "off" ? ActOff : ActKeep,
                string.Equals(p.Primary, key, StringComparison.OrdinalIgnoreCase));
            DataGridViewRow row = presetGrid.Rows[i];
            row.Tag = key;

            // resolution / refresh rate / scale / HDR: choices of this display (remembered while it is off)
            DisplaySetup s;
            if (!p.Setups.TryGetValue(key, out s)) s = new DisplaySetup();
            DisplayOptions o = null;
            try { o = Displays.GetOptions(key); } catch { }
            SetCell(row.Cells[colRes.Index], ResChoices(o, s.Resolution, true), s.Resolution);
            SetCell(row.Cells[colHz.Index], RateChoices(o, s.Resolution, s.Hz, true, true), s.Hz);
            SetCell(row.Cells[colScale.Index], ScaleChoices(o, s.Scale, true), s.Scale);
            SetCell(row.Cells[colHdr.Index], HdrChoices(o, s.Hdr, true), s.Hdr);

            // a display the preset turns off keeps its settings
            bool off = act == "off";
            foreach (var col in new DataGridViewColumn[] { colRes, colHz, colScale, colHdr })
            {
                DataGridViewCell cell = row.Cells[col.Index];
                cell.ReadOnly = off;
                cell.Style.ForeColor = off ? SystemColors.GrayText : SystemColors.ControlText;
            }
        }

        static DataGridViewComboBoxColumn SettingColumn(string header, int weight)
        {
            var c = new DataGridViewComboBoxColumn();
            c.HeaderText = header;
            c.FlatStyle = FlatStyle.Flat;
            c.FillWeight = weight;
            return c;
        }

        static void SetCell(DataGridViewCell cell, List<Choice> items, object value)
        {
            var combo = (DataGridViewComboBoxCell)cell;
            combo.Items.Clear();
            foreach (Choice c in items) combo.Items.Add(c.Text);
            int i = items.FindIndex(c => SameValue(c.Value, value));
            combo.Value = items[i >= 0 ? i : 0].Text;
        }

        void FillAudioCombo(ComboBox combo, int flow, string selected)
        {
            combo.Items.Clear();
            var keep = new DeviceItem();
            keep.Name = "";
            keep.Label = "(Don't change)";
            combo.Items.Add(keep);
            combo.SelectedItem = keep;

            List<string> names;
            string current;
            try { names = AudioDevices.List(flow, out current); }
            catch { names = new List<string>(); }
            var connected = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            if (selected.Length > 0 && !connected.Contains(selected)) names.Add(selected);
            foreach (string n in names)
            {
                var item = new DeviceItem();
                item.Name = n;
                item.Label = connected.Contains(n) ? n : n + "   (not connected)";
                combo.Items.Add(item);
                if (string.Equals(n, selected, StringComparison.OrdinalIgnoreCase)) combo.SelectedItem = item;
            }
        }

        void OnPresetCellChanged(DataGridViewCellEventArgs e)
        {
            if (presetLoading || e.RowIndex < 0) return;
            Preset p = shownPreset;
            if (p == null) return;
            DataGridViewRow row = presetGrid.Rows[e.RowIndex];
            string key = row.Tag as string;
            if (key == null) return;

            if (e.ColumnIndex == colAction.Index)
            {
                string v = row.Cells[colAction.Index].Value as string;
                p.SetAction(key, v == ActOn ? "on" : v == ActOff ? "off" : "");
            }
            else if (e.ColumnIndex == colMain.Index)
            {
                bool main = row.Cells[colMain.Index].Value is bool && (bool)row.Cells[colMain.Index].Value;
                if (main)
                {
                    p.SetAction(key, "on");   // the main display has to be on
                    p.Primary = key;
                }
                else if (string.Equals(p.Primary, key, StringComparison.OrdinalIgnoreCase))
                {
                    p.Primary = "";
                }
            }
            else if (e.ColumnIndex == colRes.Index || e.ColumnIndex == colHz.Index ||
                     e.ColumnIndex == colScale.Index || e.ColumnIndex == colHdr.Index)
            {
                string v = row.Cells[e.ColumnIndex].Value as string ?? KeepText;
                bool keep = v == KeepText;
                DisplaySetup s = p.SetupFor(key);
                if (e.ColumnIndex == colRes.Index)
                {
                    int w, h;
                    s.Resolution = !keep && Displays.ParseResolution(v, out w, out h) ? w + "x" + h : "";
                    // a refresh rate the new resolution doesn't have: let Setup Switcher pick one
                    DisplayOptions o = null;
                    try { o = Displays.GetOptions(key); } catch { }
                    if (s.Hz > 0 && o != null && !o.RatesFor(s.Resolution).Contains(s.Hz)) s.Hz = 0;
                }
                else if (e.ColumnIndex == colHz.Index) s.Hz = keep ? 0 : LeadingInt(v);
                else if (e.ColumnIndex == colScale.Index) s.Scale = keep ? 0 : LeadingInt(v);
                else s.Hdr = v == "On" ? 1 : v == "Off" ? 0 : -1;
                if (s.IsEmpty) p.Setups.Remove(key);
            }
            else return;

            SavePresets();
            // redraw after the grid has finished handling this edit
            BeginInvoke((MethodInvoker)delegate { if (p == shownPreset) ShowPreset(p); });
        }

        void OnPresetAudioChanged()
        {
            if (presetLoading) return;
            Preset p = shownPreset;
            if (p == null) return;
            var o = presetOut.SelectedItem as DeviceItem;
            var i = presetIn.SelectedItem as DeviceItem;
            p.AudioOut = o != null ? o.Name : "";
            p.AudioIn = i != null ? i.Name : "";
            SavePresets();
        }

        // Save the name typed in the editor (when leaving the box, pressing Enter, or before another
        // preset is shown).
        void CommitName()
        {
            Preset p = shownPreset;
            if (p == null || presetLoading) return;
            string name = Presets.CleanName(presetName.Text);
            if (name == p.Name) return;
            if (presets.Exists(x => x != p && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "There is already a preset named \"" + name + "\".", App.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                presetName.Text = p.Name;
                return;
            }
            string oldName = p.Name;
            p.Name = name;
            SavePresets();
            // keep the tray click settings pointing at the renamed preset
            try
            {
                Settings.Update(s =>
                {
                    if (string.Equals(s.ClickPresetA, oldName, StringComparison.OrdinalIgnoreCase)) s.ClickPresetA = name;
                    if (string.Equals(s.ClickPresetB, oldName, StringComparison.OrdinalIgnoreCase)) s.ClickPresetB = name;
                    if (string.Equals(s.LastPreset, oldName, StringComparison.OrdinalIgnoreCase)) s.LastPreset = name;
                });
            }
            catch { }
            int index = presets.IndexOf(p);
            if (index >= 0 && index < presetList.Items.Count)
            {
                presetLoading = true;
                try { presetList.Items[index] = p; }   // refresh the shown name
                finally { presetLoading = false; }
            }
        }

        string UniqueName(string baseName)
        {
            string name = baseName;
            for (int n = 2; presets.Exists(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)); n++)
                name = baseName + " " + n;
            return name;
        }

        void NewPreset()
        {
            CommitName();
            Preset p;
            try { p = Presets.FromCurrent(UniqueName("New preset")); }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            presets.Add(p);
            SavePresets();
            ReloadPresets(p.Name);
            presetName.Focus();
            presetName.SelectAll();
        }

        void CopyPreset()
        {
            CommitName();
            Preset p = SelectedPreset();
            if (p == null) return;
            Preset c = p.Clone(UniqueName(p.Name + " copy"));
            presets.Insert(presets.IndexOf(p) + 1, c);
            SavePresets();
            ReloadPresets(c.Name);
        }

        void DeletePreset()
        {
            Preset p = SelectedPreset();
            if (p == null) return;
            if (MessageBox.Show(this, "Delete the preset \"" + p.Name + "\"?", App.Name,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            int index = presets.IndexOf(p);
            presets.Remove(p);
            SavePresets();
            ReloadPresets(presets.Count > 0 ? presets[Math.Min(index, presets.Count - 1)].Name : null);
        }

        void MovePreset(int delta)
        {
            Preset p = SelectedPreset();
            if (p == null) return;
            int index = presets.IndexOf(p), to = index + delta;
            if (to < 0 || to >= presets.Count) return;
            presets.RemoveAt(index);
            presets.Insert(to, p);
            SavePresets();
            ReloadPresets(p.Name);
        }

        void UseCurrentSetup()
        {
            CommitName();
            Preset p = shownPreset;
            if (p == null) return;
            Preset now;
            try { now = Presets.FromCurrent(p.Name); }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            p.On.Clear(); p.On.AddRange(now.On);
            p.Off.Clear(); p.Off.AddRange(now.Off);
            p.Primary = now.Primary;
            p.AudioOut = now.AudioOut;
            p.AudioIn = now.AudioIn;
            SavePresets();
            ShowPreset(p);
        }

        // ---- Displays tab: turn the selected display on or off ----

        void SwitchSelected(bool on)
        {
            if (list.SelectedItems.Count == 0) return;
            var d = list.SelectedItems[0].Tag as DisplayInfo;
            if (d == null) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                if (on) Displays.TurnOnDisplay(d.Key);
                else Displays.TurnOffDisplay(d.Key);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
            Reload();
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
            try
            {
                try { autoStartCheck.Checked = isAutoStart(); } catch { }

                Settings s = Settings.Load();
                rememberWindowsCheck.Checked = s.RememberWindows;
                clickMenu.Checked = s.Click == Settings.ClickMenu;
                clickToggle.Checked = s.Click == Settings.ClickToggle;
                clickNext.Checked = s.Click == Settings.ClickNext;
                clickTwo.Checked = s.Click == Settings.ClickTwo;
                clickSettings.Checked = !clickMenu.Checked && !clickToggle.Checked && !clickNext.Checked && !clickTwo.Checked;

                var names = new List<string>();
                try { foreach (Preset p in Presets.Load()) names.Add(p.Name); } catch { }
                FillPresetCombo(clickA, names, s.ClickPresetA, 0);
                FillPresetCombo(clickB, names, s.ClickPresetB, 1);

                // every display Setup Switcher knows; the chosen one, or the automatic choice
                var displays = new List<DisplayInfo>();
                try { displays = Displays.Enumerate(); } catch { }
                DisplayInfo target = Displays.ToggleTarget(displays, s.ToggleDisplay);
                var choices = new List<Choice>();
                foreach (DisplayInfo d in displays)
                    choices.Add(new Choice(d.Name + "  (" + d.Key + (d.Connected ? "" : ", not connected") + ")", d.Key));
                SetChoices(clickDisplay, choices, target != null ? target.Key : null);
                UpdateClickControls();
            }
            catch { }
            finally { generalLoading = false; }
        }

        // the named preset, or the preset at fallbackIndex if it doesn't exist
        static void FillPresetCombo(ComboBox combo, List<string> names, string name, int fallbackIndex)
        {
            combo.BeginUpdate();
            combo.Items.Clear();
            foreach (string n in names) combo.Items.Add(n);
            combo.EndUpdate();
            int i = names.FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            if (i < 0 && names.Count > 0) i = Math.Min(fallbackIndex, names.Count - 1);
            combo.SelectedIndex = i;
        }

        void SaveClick()
        {
            if (generalLoading) return;
            string mode = clickMenu.Checked ? Settings.ClickMenu
                        : clickToggle.Checked ? Settings.ClickToggle
                        : clickNext.Checked ? Settings.ClickNext
                        : clickTwo.Checked ? Settings.ClickTwo
                        : Settings.ClickSettings;
            string a = clickA.SelectedItem as string ?? "", b = clickB.SelectedItem as string ?? "";
            string display = ChoiceText(clickDisplay) ?? "";
            try
            {
                Settings.Update(s =>
                {
                    s.Click = mode;
                    s.ClickPresetA = a;
                    s.ClickPresetB = b;
                    s.ToggleDisplay = display;
                });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            UpdateClickControls();
            if (SettingsChanged != null) SettingsChanged();
        }

        void UpdateClickControls()
        {
            clickA.Enabled = clickB.Enabled = clickTwo.Checked;
            clickDisplay.Enabled = clickToggle.Checked;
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

            list.BeginUpdate();
            list.Items.Clear();
            ListViewItem select = null;
            foreach (var d in infos)
            {
                var it = new ListViewItem(d.Name);
                it.SubItems.Add(d.Connected ? Displays.OutputName(d.OutputTech) : "-");
                it.SubItems.Add(d.StatusText);
                it.SubItems.Add(d.Current != null ? d.Current.Short() : "-");
                it.SubItems.Add(d.Saved != null ? d.Saved.Short() : "-");
                it.SubItems.Add(d.Saved != null ? d.Saved.SavedAt.ToString("yyyy-MM-dd HH:mm") : "-");
                it.Tag = d;
                list.Items.Add(it);
                if (selectedKey != null && d.Key == selectedKey) select = it;
            }
            foreach (ColumnHeader c in list.Columns) c.Width = -2;
            list.EndUpdate();

            if (select == null && list.Items.Count > 0) select = list.Items[0];
            if (select != null) select.Selected = true;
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
            turnOnButton.Enabled = turnOffButton.Enabled = false;
            if (list.SelectedItems.Count == 0)
            {
                FillModeControls(null);
                details.Text = "Select a display to see its details.";
                return;
            }
            var d = list.SelectedItems[0].Tag as DisplayInfo;
            if (d == null) return;
            turnOnButton.Enabled = d.Connected && !d.Active;
            turnOffButton.Enabled = d.Active;
            FillModeControls(d);

            var sb = new StringBuilder();
            sb.AppendLine(d.Name + "   (ID " + d.Key + ")");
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
                sb.AppendLine("Saved settings (restored the next time Setup Switcher turns it on)");
                AppendState(sb, d.Saved, true);
                forgetButton.Enabled = true;
            }
            else
            {
                sb.AppendLine("Saved settings: none yet - they are saved when Setup Switcher turns this display off.");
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
