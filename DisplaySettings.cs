// DisplaySettings.cs - part of Setup Switcher.
// Resolution, refresh rate, scale and HDR of each display: what can be chosen, what is set now,
// and changing it. Used by the Displays tab, presets and "SetupSwitcher.exe set".
//
// Resolution and refresh rate are changed with ChangeDisplaySettingsEx and chosen from the modes
// Windows lists for the display (EnumDisplaySettings), the same list as in Windows Settings.
// Scale uses the DisplayConfig scale packets that Windows Settings itself uses (not documented,
// but stable since Windows 10).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SetupSwitcher
{
    static class ModeNative
    {
        public const int ENUM_CURRENT_SETTINGS = -1;
        public const int DM_PELSWIDTH = 0x80000;
        public const int DM_PELSHEIGHT = 0x100000;
        public const int DM_DISPLAYFREQUENCY = 0x400000;
        public const int DM_INTERLACED = 2;
        public const uint CDS_UPDATEREGISTRY = 1;
        public const uint CDS_TEST = 2;
        public const int DEVICE_INFO_GET_SOURCE_NAME = 1;
        public const int DEVICE_INFO_GET_DPI_SCALE = -3;
        public const int DEVICE_INFO_SET_DPI_SCALE = -4;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SOURCE_DEVICE_NAME
        {
            public Native.DEVICE_INFO_HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
        }

        // Scale steps relative to the recommended scale: 0 = recommended, -1 = one step smaller, ...
        [StructLayout(LayoutKind.Sequential)]
        public struct DPI_SCALE_GET
        {
            public Native.DEVICE_INFO_HEADER header;
            public int minScaleRel;
            public int curScaleRel;
            public int maxScaleRel;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DPI_SCALE_SET
        {
            public Native.DEVICE_INFO_HEADER header;
            public int scaleRel;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool EnumDisplaySettingsW(string deviceName, int modeNum, ref DEVMODE devMode);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int ChangeDisplaySettingsExW(string deviceName, ref DEVMODE devMode, IntPtr hwnd, uint flags, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern int DisplayConfigGetDeviceInfo(ref SOURCE_DEVICE_NAME requestPacket);

        [DllImport("user32.dll")]
        public static extern int DisplayConfigGetDeviceInfo(ref DPI_SCALE_GET requestPacket);

        [DllImport("user32.dll")]
        public static extern int DisplayConfigSetDeviceInfo(ref DPI_SCALE_SET setPacket);
    }

    // What can be chosen for one display. Saved to state\<ID>.modes so that presets can offer the
    // choices while the display is off.
    class DisplayOptions
    {
        public readonly List<string> Resolutions = new List<string>();      // "3840x2160", largest first
        public readonly Dictionary<string, List<int>> Rates =
            new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase); // per resolution, highest first
        public readonly List<int> Scales = new List<int>();                  // percent
        public int RecommendedScale;
        public bool HdrSupported;

        // Refresh rates for a resolution; all refresh rates if it is unknown or empty
        public List<int> RatesFor(string resolution)
        {
            List<int> r;
            if (!string.IsNullOrEmpty(resolution) && Rates.TryGetValue(resolution, out r)) return r;
            var all = new List<int>();
            foreach (List<int> list in Rates.Values)
                foreach (int hz in list)
                    if (!all.Contains(hz)) all.Add(hz);
            all.Sort((a, b) => b.CompareTo(a));
            return all;
        }

        public void Save(string path, string name)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var sb = new StringBuilder();
            sb.AppendLine("# Display modes of " + name + ", saved by Setup Switcher (used by presets while it is off).");
            var modes = new List<string>();
            foreach (string res in Resolutions)
            {
                var rates = new List<string>();
                foreach (int hz in Rates[res]) rates.Add(hz.ToString(CultureInfo.InvariantCulture));
                modes.Add(res + "@" + string.Join(",", rates.ToArray()));
            }
            sb.AppendLine("modes=" + string.Join(";", modes.ToArray()));
            var scales = new List<string>();
            foreach (int s in Scales) scales.Add(s.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("scales=" + string.Join(",", scales.ToArray()));
            sb.AppendLine("recommendedScale=" + RecommendedScale);
            sb.AppendLine("hdr=" + (HdrSupported ? "supported" : "no"));
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        public static DisplayOptions Load(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                var o = new DisplayOptions();
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string t = line.Trim();
                    int eq = t.IndexOf('=');
                    if (t.StartsWith("#") || eq <= 0) continue;
                    string k = t.Substring(0, eq).Trim().ToLowerInvariant(), v = t.Substring(eq + 1).Trim();
                    if (k == "modes")
                    {
                        foreach (string m in v.Split(';'))
                        {
                            int at = m.IndexOf('@');
                            if (at <= 0) continue;
                            string res = m.Substring(0, at);
                            var rates = new List<int>();
                            foreach (string hz in m.Substring(at + 1).Split(','))
                            {
                                int n;
                                if (int.TryParse(hz, out n) && n > 0) rates.Add(n);
                            }
                            if (rates.Count == 0 || o.Rates.ContainsKey(res)) continue;
                            o.Resolutions.Add(res);
                            o.Rates[res] = rates;
                        }
                    }
                    else if (k == "scales")
                    {
                        foreach (string s in v.Split(','))
                        {
                            int n;
                            if (int.TryParse(s, out n) && n > 0) o.Scales.Add(n);
                        }
                    }
                    else if (k == "recommendedscale") int.TryParse(v, out o.RecommendedScale);
                    else if (k == "hdr") o.HdrSupported = v == "supported";
                }
                return o;
            }
            catch
            {
                return null;
            }
        }
    }

    // The current settings of a display that is on ("" / 0 / -1 = unknown)
    class DisplayNow
    {
        public string Resolution = "";
        public int Hz, Scale;
        public int Hdr = -1;

        public override string ToString()
        {
            var parts = new List<string>();
            if (Resolution.Length > 0) parts.Add(Resolution.Replace("x", " x "));
            if (Hz > 0) parts.Add(Hz + " Hz");
            if (Scale > 0) parts.Add(Scale + "%");
            if (Hdr >= 0) parts.Add("HDR " + (Hdr == 1 ? "on" : "off"));
            return string.Join(", ", parts.ToArray());
        }
    }

    static partial class Displays
    {
        // The scale steps Windows offers
        public static readonly int[] ScaleSteps = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };

        static string OptionsFile(string key)
        {
            return Path.ChangeExtension(StateFile(key), ".modes");
        }

        public static bool ParseResolution(string s, out int width, out int height)
        {
            width = height = 0;
            if (string.IsNullOrEmpty(s)) return false;
            string[] p = s.ToLowerInvariant().Replace(" ", "").Split('x');
            return p.Length == 2 && int.TryParse(p[0], out width) && int.TryParse(p[1], out height) && width > 0 && height > 0;
        }

        // The choices for a display: read from Windows if it is on (and remembered), otherwise the
        // remembered ones. null if it has never been seen on.
        public static DisplayOptions GetOptions(string key)
        {
            Begin();
            Native.PATH_INFO p;
            if (!FindActive(key, out p)) return DisplayOptions.Load(OptionsFile(key));

            var o = new DisplayOptions();
            string gdi = GdiName(p);
            if (gdi != null)
            {
                var sizes = new List<int[]>();
                for (int i = 0; ; i++)
                {
                    ModeNative.DEVMODE dm = NewDevMode();
                    if (!ModeNative.EnumDisplaySettingsW(gdi, i, ref dm)) break;
                    if (dm.dmBitsPerPel != 32 || (dm.dmDisplayFlags & ModeNative.DM_INTERLACED) != 0 || dm.dmDisplayFrequency <= 1) continue;
                    string res = dm.dmPelsWidth + "x" + dm.dmPelsHeight;
                    List<int> rates;
                    if (!o.Rates.TryGetValue(res, out rates))
                    {
                        rates = new List<int>();
                        o.Rates[res] = rates;
                        sizes.Add(new[] { dm.dmPelsWidth, dm.dmPelsHeight });
                    }
                    if (!rates.Contains(dm.dmDisplayFrequency)) rates.Add(dm.dmDisplayFrequency);
                }
                sizes.Sort((a, b) => a[0] != b[0] ? b[0].CompareTo(a[0]) : b[1].CompareTo(a[1]));
                foreach (int[] s in sizes) o.Resolutions.Add(s[0] + "x" + s[1]);
                foreach (List<int> rates in o.Rates.Values) rates.Sort((a, b) => b.CompareTo(a));
            }

            int cur, rec, max;
            if (GetScale(p, out cur, out rec, out max))
            {
                foreach (int s in ScaleSteps) if (s <= max) o.Scales.Add(s);
                o.RecommendedScale = rec;
            }
            o.HdrSupported = HdrSupported(p.targetInfo.adapterId, p.targetInfo.id);
            try { o.Save(OptionsFile(key), DisplayName(TargetName(p))); } catch { }
            return o;
        }

        // The current settings of a display, or null if it is off
        public static DisplayNow GetCurrent(string key)
        {
            Begin();
            Native.PATH_INFO p;
            if (!FindActive(key, out p)) return null;
            var n = new DisplayNow();
            string gdi = GdiName(p);
            ModeNative.DEVMODE dm = NewDevMode();
            if (gdi != null && ModeNative.EnumDisplaySettingsW(gdi, ModeNative.ENUM_CURRENT_SETTINGS, ref dm))
            {
                n.Resolution = dm.dmPelsWidth + "x" + dm.dmPelsHeight;
                n.Hz = dm.dmDisplayFrequency;
            }
            int cur, rec, max;
            if (GetScale(p, out cur, out rec, out max)) n.Scale = cur;
            n.Hdr = GetHdr(p.targetInfo.adapterId, p.targetInfo.id);
            return n;
        }

        // Change the settings of a display that is on. "" / 0 / -1 = don't change that setting.
        // Returns the problems, or an empty list. With DryRun, Windows only checks the resolution
        // and refresh rate.
        public static List<string> ChangeSettings(string key, string resolution, int hz, int scale, int hdr)
        {
            Begin();
            var problems = new List<string>();
            Native.PATH_INFO p;
            if (!FindActive(key, out p))
            {
                problems.Add(key + " is off, so its settings were not changed.");
                return problems;
            }
            string name = DisplayName(TargetName(p));

            if (!string.IsNullOrEmpty(resolution) || hz > 0)
            {
                string error = ChangeMode(p, name, resolution, hz);
                if (error != null) problems.Add(error);
            }

            if (scale > 0 && FindActive(key, out p))
            {
                try { SetScale(p, scale, name); }
                catch (Exception ex) { problems.Add(name + ": " + ex.Message); }
            }

            if (hdr >= 0 && FindActive(key, out p))
            {
                int now = GetHdr(p.targetInfo.adapterId, p.targetInfo.id);
                if (now != hdr)
                {
                    if (hdr == 1 && !HdrSupported(p.targetInfo.adapterId, p.targetInfo.id))
                        problems.Add(name + " does not support HDR.");
                    else if (DryRun)
                        Out.Log("[validate] would turn HDR " + OnOff(hdr) + " on " + name);
                    else if (SetHdr(p.targetInfo.adapterId, p.targetInfo.id, hdr == 1))
                        Out.Log(name + ": turned HDR " + OnOff(hdr));
                    else
                        problems.Add(name + ": could not turn HDR " + OnOff(hdr) + ".");
                }
            }
            return problems;
        }

        // Returns an error message, or null
        static string ChangeMode(Native.PATH_INFO p, string name, string resolution, int hz)
        {
            string gdi = GdiName(p);
            ModeNative.DEVMODE now = NewDevMode();
            if (gdi == null || !ModeNative.EnumDisplaySettingsW(gdi, ModeNative.ENUM_CURRENT_SETTINGS, ref now))
                return name + ": could not read the current resolution.";

            int w = now.dmPelsWidth, h = now.dmPelsHeight;
            if (!string.IsNullOrEmpty(resolution) && !ParseResolution(resolution, out w, out h))
                return name + ": \"" + resolution + "\" is not a resolution.";
            int f = hz > 0 ? hz : now.dmDisplayFrequency;
            if (hz <= 0 && (w != now.dmPelsWidth || h != now.dmPelsHeight)) f = BestRate(gdi, w, h, f);
            if (w == now.dmPelsWidth && h == now.dmPelsHeight && f == now.dmDisplayFrequency) return null;

            ModeNative.DEVMODE dm = NewDevMode();
            dm.dmPelsWidth = w;
            dm.dmPelsHeight = h;
            dm.dmDisplayFrequency = f;
            dm.dmFields = ModeNative.DM_PELSWIDTH | ModeNative.DM_PELSHEIGHT | ModeNative.DM_DISPLAYFREQUENCY;
            int r = ModeNative.ChangeDisplaySettingsExW(gdi, ref dm, IntPtr.Zero,
                DryRun ? ModeNative.CDS_TEST : ModeNative.CDS_UPDATEREGISTRY, IntPtr.Zero);
            string what = w + " x " + h + " " + f + " Hz";
            Out.Log((DryRun ? "[validate] " : "") + name + ": " + what + " -> " + (r == 0 ? "OK" : "error " + r));
            if (r == 0) return null;
            if (r == 1) return name + ": " + what + " needs a restart of Windows.";
            return name + ": Windows refused " + what + " (" + CdsError(r) + ").";
        }

        // The refresh rate to use for a resolution when none was chosen: the current one if the
        // resolution has it, otherwise the highest.
        static int BestRate(string gdi, int w, int h, int current)
        {
            int best = 0;
            for (int i = 0; ; i++)
            {
                ModeNative.DEVMODE dm = NewDevMode();
                if (!ModeNative.EnumDisplaySettingsW(gdi, i, ref dm)) break;
                if (dm.dmPelsWidth != w || dm.dmPelsHeight != h || dm.dmBitsPerPel != 32 ||
                    (dm.dmDisplayFlags & ModeNative.DM_INTERLACED) != 0) continue;
                if (dm.dmDisplayFrequency == current) return current;
                best = Math.Max(best, dm.dmDisplayFrequency);
            }
            return best > 1 ? best : current;
        }

        static string CdsError(int r)
        {
            switch (r)
            {
                case -1: return "the display driver failed";
                case -2: return "the display does not support this mode";
                case -3: return "the setting could not be saved";
                case -5: return "invalid setting";
                default: return "error " + r;
            }
        }

        // ---- scale ----

        // Current, recommended and largest scale in percent. false if Windows does not tell.
        static bool GetScale(Native.PATH_INFO p, out int current, out int recommended, out int maximum)
        {
            current = recommended = maximum = 0;
            var g = new ModeNative.DPI_SCALE_GET();
            g.header.type = ModeNative.DEVICE_INFO_GET_DPI_SCALE;
            g.header.size = Marshal.SizeOf(typeof(ModeNative.DPI_SCALE_GET));
            g.header.adapterId = p.sourceInfo.adapterId;
            g.header.id = p.sourceInfo.id;
            if (ModeNative.DisplayConfigGetDeviceInfo(ref g) != 0) return false;
            int baseIdx = -g.minScaleRel;   // the smallest step is 100%
            if (baseIdx < 0 || g.maxScaleRel < 0 || baseIdx + g.maxScaleRel >= ScaleSteps.Length) return false;
            int cur = Math.Max(g.minScaleRel, Math.Min(g.maxScaleRel, g.curScaleRel));
            recommended = ScaleSteps[baseIdx];
            current = ScaleSteps[baseIdx + cur];
            maximum = ScaleSteps[baseIdx + g.maxScaleRel];
            return true;
        }

        static void SetScale(Native.PATH_INFO p, int percent, string name)
        {
            int cur, rec, max;
            if (!GetScale(p, out cur, out rec, out max)) throw new InvalidOperationException("could not read the scale.");
            int want = Array.IndexOf(ScaleSteps, percent);
            if (want < 0 || percent > max)
                throw new InvalidOperationException("scale " + percent + "% is not available (up to " + max + "%).");
            if (percent == cur) return;
            if (DryRun) { Out.Log("[validate] would set the scale of " + name + " to " + percent + "%"); return; }
            var s = new ModeNative.DPI_SCALE_SET();
            s.header.type = ModeNative.DEVICE_INFO_SET_DPI_SCALE;
            s.header.size = Marshal.SizeOf(typeof(ModeNative.DPI_SCALE_SET));
            s.header.adapterId = p.sourceInfo.adapterId;
            s.header.id = p.sourceInfo.id;
            s.scaleRel = want - Array.IndexOf(ScaleSteps, rec);
            int r = ModeNative.DisplayConfigSetDeviceInfo(ref s);
            if (r != 0) throw new Win32Exception(r, "could not set the scale to " + percent + "% (error " + r + ").");
            Out.Log(name + ": scale " + percent + "%");
        }

        // ---- layouts (used to remember window positions) ----

        // The displays that are on, e.g. "DELA1E7+DELD0D9"
        public static string LayoutKey()
        {
            var keys = new List<string>();
            Native.MODE_INFO[] modes;
            foreach (var p in Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes))
            {
                string k = HardwareKey(p);
                if (!keys.Contains(k)) keys.Add(k);
            }
            keys.Sort(StringComparer.OrdinalIgnoreCase);
            return string.Join("+", keys.ToArray());
        }

        // Windows' desktop name (\\.\DISPLAY1) -> display ID, for the displays that are on
        public static Dictionary<string, string> ActiveGdiNames()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Native.MODE_INFO[] modes;
            foreach (var p in Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes))
            {
                string g = GdiName(p);
                if (g != null) map[g] = HardwareKey(p);
            }
            return map;
        }

        // ---- helpers ----

        static bool FindActive(string key, out Native.PATH_INFO path)
        {
            Native.MODE_INFO[] modes;
            foreach (var p in Query(Native.QDC_ONLY_ACTIVE_PATHS, out modes))
            {
                if (!IsDisplay(p, key)) continue;
                path = p;
                return true;
            }
            path = new Native.PATH_INFO();
            return false;
        }

        // Windows' name of the desktop of an active display, e.g. \\.\DISPLAY1
        static string GdiName(Native.PATH_INFO p)
        {
            var s = new ModeNative.SOURCE_DEVICE_NAME();
            s.header.type = ModeNative.DEVICE_INFO_GET_SOURCE_NAME;
            s.header.size = Marshal.SizeOf(typeof(ModeNative.SOURCE_DEVICE_NAME));
            s.header.adapterId = p.sourceInfo.adapterId;
            s.header.id = p.sourceInfo.id;
            return ModeNative.DisplayConfigGetDeviceInfo(ref s) == 0 && !string.IsNullOrEmpty(s.viewGdiDeviceName)
                ? s.viewGdiDeviceName : null;
        }

        static ModeNative.DEVMODE NewDevMode()
        {
            var dm = new ModeNative.DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(ModeNative.DEVMODE));
            return dm;
        }

        static bool HdrSupported(Native.LUID adapter, uint targetId)
        {
            var i2 = new Native.ADVANCED_COLOR_INFO_2();
            i2.header.type = Native.DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2;
            i2.header.size = Marshal.SizeOf(typeof(Native.ADVANCED_COLOR_INFO_2));
            i2.header.adapterId = adapter;
            i2.header.id = targetId;
            if (Native.DisplayConfigGetDeviceInfo(ref i2) == 0) return ((i2.value >> 4) & 1) != 0;

            var i1 = new Native.ADVANCED_COLOR_INFO();
            i1.header.type = Native.DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
            i1.header.size = Marshal.SizeOf(typeof(Native.ADVANCED_COLOR_INFO));
            i1.header.adapterId = adapter;
            i1.header.id = targetId;
            return Native.DisplayConfigGetDeviceInfo(ref i1) == 0 && (i1.value & 1) != 0;
        }

        // Text for "SetupSwitcher.exe modes"
        public static string ModesReport(string key)
        {
            DisplayOptions o = GetOptions(key);
            if (o == null) return key + ": not on, and its modes are not known yet.";
            var sb = new StringBuilder();
            DisplayNow now = GetCurrent(key);
            if (now != null) sb.AppendLine("Now: " + now);
            foreach (string res in o.Resolutions)
            {
                var rates = new List<string>();
                foreach (int hz in o.Rates[res]) rates.Add(hz + " Hz");
                sb.AppendLine("  " + res.Replace("x", " x ") + ":  " + string.Join(", ", rates.ToArray()));
            }
            var scales = new List<string>();
            foreach (int s in o.Scales) scales.Add(s + "%" + (s == o.RecommendedScale ? " (recommended)" : ""));
            sb.AppendLine("Scale: " + (scales.Count > 0 ? string.Join(", ", scales.ToArray()) : "unknown"));
            sb.AppendLine("HDR: " + (o.HdrSupported ? "supported" : "not supported"));
            return sb.ToString();
        }
    }
}
