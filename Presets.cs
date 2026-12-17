// Presets.cs - part of Setup Switcher.
// A preset says which displays to turn on and off, which display becomes the main display, and
// which playback and recording devices become the Windows defaults. Stored in presets.ini.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SetupSwitcher
{
    // Resolution, refresh rate, scale and HDR a preset sets for one display ("" / 0 / -1 = don't change)
    class DisplaySetup
    {
        public string Resolution = "";
        public int Hz, Scale;
        public int Hdr = -1;

        public bool IsEmpty
        {
            get { return Resolution.Length == 0 && Hz <= 0 && Scale <= 0 && Hdr < 0; }
        }

        public DisplaySetup Clone() { return (DisplaySetup)MemberwiseClone(); }
    }

    class Preset
    {
        public string Name = "";
        public readonly List<string> On = new List<string>();    // display IDs to turn on
        public readonly List<string> Off = new List<string>();   // display IDs to turn off
        public string Primary = "";   // display ID that becomes the main display ("" = don't change)
        public string AudioOut = "";  // default playback device ("" = don't change)
        public string AudioIn = "";   // default recording device ("" = don't change)
        public readonly Dictionary<string, DisplaySetup> Setups =
            new Dictionary<string, DisplaySetup>(StringComparer.OrdinalIgnoreCase);   // per display ID

        public override string ToString() { return Name; }

        public DisplaySetup SetupFor(string key)
        {
            DisplaySetup s;
            if (!Setups.TryGetValue(key, out s)) { s = new DisplaySetup(); Setups[key] = s; }
            return s;
        }

        // "on", "off" or "" (don't change) for one display
        public string ActionFor(string key)
        {
            if (Contains(On, key)) return "on";
            if (Contains(Off, key)) return "off";
            return "";
        }

        public void SetAction(string key, string action)
        {
            Remove(On, key);
            Remove(Off, key);
            if (action == "on") On.Add(key);
            else if (action == "off") Off.Add(key);
            if (action != "on" && string.Equals(Primary, key, StringComparison.OrdinalIgnoreCase)) Primary = "";
        }

        public Preset Clone(string newName)
        {
            var p = new Preset();
            p.Name = newName;
            p.On.AddRange(On);
            p.Off.AddRange(Off);
            p.Primary = Primary;
            p.AudioOut = AudioOut;
            p.AudioIn = AudioIn;
            foreach (var kv in Setups) p.Setups[kv.Key] = kv.Value.Clone();
            return p;
        }

        static bool Contains(List<string> list, string key)
        {
            return list.Exists(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        }

        static void Remove(List<string> list, string key)
        {
            list.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        }
    }

    static class Presets
    {
        public static string FilePath { get { return Path.Combine(App.Dir, "presets.ini"); } }

        public static List<Preset> Load()
        {
            if (!File.Exists(FilePath))
            {
                List<Preset> first = Starter();
                if (first.Count > 0) { try { Save(first); } catch { } }
                return first;
            }
            var list = new List<Preset>();
            Preset cur = null;
            foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
            {
                string t = line.Trim();
                if (t.Length == 0 || t.StartsWith("#") || t.StartsWith(";")) continue;
                if (t.StartsWith("[") && t.EndsWith("]"))
                {
                    cur = new Preset();
                    cur.Name = t.Substring(1, t.Length - 2).Trim();
                    list.Add(cur);
                    continue;
                }
                int eq = t.IndexOf('=');
                if (cur == null || eq <= 0) continue;
                string k = t.Substring(0, eq).Trim().ToLowerInvariant();
                string v = t.Substring(eq + 1).Trim();
                int dot = k.IndexOf('.');
                if (dot > 0)
                {
                    // per display: res.<ID>, hz.<ID>, scale.<ID>, hdr.<ID>
                    string id = t.Substring(dot + 1, eq - dot - 1).Trim();
                    if (id.Length == 0 || v.Length == 0) continue;
                    DisplaySetup s = cur.SetupFor(id);
                    int n, w, h;
                    switch (k.Substring(0, dot))
                    {
                        case "res": if (Displays.ParseResolution(v, out w, out h)) s.Resolution = w + "x" + h; break;
                        case "hz": if (int.TryParse(v, out n) && n > 0) s.Hz = n; break;
                        case "scale": if (int.TryParse(v.TrimEnd('%'), out n) && n > 0) s.Scale = n; break;
                        case "hdr": if (v == "on" || v == "off") s.Hdr = v == "on" ? 1 : 0; break;
                    }
                    continue;
                }
                switch (k)
                {
                    case "on": cur.On.AddRange(Ids(v)); break;
                    case "off": cur.Off.AddRange(Ids(v)); break;
                    case "primary": cur.Primary = v; break;
                    case "audioout": cur.AudioOut = v; break;
                    case "audioin": cur.AudioIn = v; break;
                }
            }
            return list;
        }

        public static void Save(List<Preset> list)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Setup Switcher presets. Edit them in Setup Switcher > Settings > Presets.");
            sb.AppendLine("#   on / off   displays (IDs) to turn on / off; displays not listed stay as they are");
            sb.AppendLine("#   primary    display that becomes the Windows main display");
            sb.AppendLine("#   audioOut   default playback device;  audioIn  default recording device");
            sb.AppendLine("#   res.<ID> / hz.<ID> / scale.<ID> / hdr.<ID>   resolution, refresh rate, scale (%) and HDR (on/off)");
            sb.AppendLine("#              of a display, set when it is on");
            sb.AppendLine("# An empty or missing value means \"don't change\".");
            foreach (Preset p in list)
            {
                sb.AppendLine();
                sb.AppendLine("[" + CleanName(p.Name) + "]");
                sb.AppendLine("on=" + string.Join(",", p.On.ToArray()));
                sb.AppendLine("off=" + string.Join(",", p.Off.ToArray()));
                sb.AppendLine("primary=" + p.Primary);
                sb.AppendLine("audioOut=" + p.AudioOut);
                sb.AppendLine("audioIn=" + p.AudioIn);
                var ids = new List<string>(p.Setups.Keys);
                ids.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string id in ids)
                {
                    DisplaySetup s = p.Setups[id];
                    if (s.Resolution.Length > 0) sb.AppendLine("res." + id + "=" + s.Resolution);
                    if (s.Hz > 0) sb.AppendLine("hz." + id + "=" + s.Hz);
                    if (s.Scale > 0) sb.AppendLine("scale." + id + "=" + s.Scale);
                    if (s.Hdr >= 0) sb.AppendLine("hdr." + id + "=" + (s.Hdr == 1 ? "on" : "off"));
                }
            }
            File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(true));
        }

        public static Preset Find(string name)
        {
            foreach (Preset p in Load())
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        public static string CleanName(string name)
        {
            name = (name ?? "").Replace("[", "(").Replace("]", ")").Replace("\r", " ").Replace("\n", " ").Trim();
            return name.Length == 0 ? "Preset" : name;
        }

        // A preset with the current displays, main display and default audio devices.
        public static Preset FromCurrent(string name)
        {
            var p = new Preset();
            p.Name = name;
            foreach (DisplayInfo d in Displays.Enumerate())
            {
                if (d.Active) p.On.Add(d.Key);
                else if (d.Connected) p.Off.Add(d.Key);
            }
            p.Primary = Displays.PrimaryKey() ?? "";
            foreach (string key in p.On)
            {
                DisplayNow now;
                try { now = Displays.GetCurrent(key); } catch { now = null; }
                if (now == null) continue;
                DisplaySetup s = p.SetupFor(key);
                s.Resolution = now.Resolution;
                s.Hz = now.Hz;
                s.Scale = now.Scale;
                s.Hdr = now.Hdr;
            }
            try { p.AudioOut = AudioDevices.DefaultName(AudioDevices.Output) ?? ""; } catch { }
            try { p.AudioIn = AudioDevices.DefaultName(AudioDevices.Input) ?? ""; } catch { }
            return p;
        }

        // ---- which preset is in use, which comes next ----

        // The preset that matches the current state: the last applied one if it still matches,
        // otherwise the first one that matches. null if none does. A preset matches if its displays
        // are on / off as it says, its main display is the main display and its playback device is
        // the default one.
        public static Preset Current(List<Preset> list, string last)
        {
            if (list.Count == 0) return null;
            List<DisplayInfo> displays = Displays.Enumerate();
            string primary = Displays.PrimaryKey();
            string output = null;
            try { output = AudioDevices.DefaultName(AudioDevices.Output); } catch { }
            Preset lastPreset = list.Find(x => string.Equals(x.Name, last, StringComparison.OrdinalIgnoreCase));
            if (lastPreset != null && Matches(lastPreset, displays, primary, output)) return lastPreset;
            return list.Find(x => Matches(x, displays, primary, output));
        }

        static bool Matches(Preset p, List<DisplayInfo> displays, string primary, string output)
        {
            if (p.On.Count == 0 && p.Off.Count == 0 && p.Primary.Length == 0 && p.AudioOut.Length == 0) return false;
            foreach (string key in p.On)
            {
                DisplayInfo d = displays.Find(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
                if (d == null || !d.Active) return false;
            }
            foreach (string key in p.Off)
            {
                DisplayInfo d = displays.Find(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
                if (d != null && d.Active) return false;
            }
            if (p.Primary.Length > 0 && !string.Equals(p.Primary, primary, StringComparison.OrdinalIgnoreCase)) return false;
            if (p.AudioOut.Length > 0 && output != null && !string.Equals(p.AudioOut, output, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        // The preset a click applies. two = switch between presetA and presetB (if they are not set or
        // no longer exist: the first two presets), otherwise the next preset in the list. null if
        // there are not enough presets.
        public static Preset Next(List<Preset> list, bool two, string presetA, string presetB, string last)
        {
            if (two)
            {
                Preset a = list.Find(x => string.Equals(x.Name, presetA, StringComparison.OrdinalIgnoreCase));
                Preset b = list.Find(x => string.Equals(x.Name, presetB, StringComparison.OrdinalIgnoreCase));
                if (a == null) a = list.Find(x => x != b);
                if (b == null) b = list.Find(x => x != a);
                if (a == null || b == null) return null;
                Preset now = Current(new List<Preset> { a, b }, last);
                return now == a ? b : a;
            }
            if (list.Count == 0) return null;
            Preset cur = Current(list, last);
            int i = cur != null ? list.IndexOf(cur)
                : list.FindIndex(x => string.Equals(x.Name, last, StringComparison.OrdinalIgnoreCase));
            return list[(i + 1) % list.Count];
        }

        // ---- applying ----

        // Turn displays on and off. Returns true if a display was turned on (its HDMI audio device
        // may take a few seconds to appear). Throws if Windows refused the change.
        public static bool ApplyDisplays(Preset p)
        {
            bool turnsOn = false;
            foreach (DisplayInfo d in Displays.Enumerate())
                if (!d.Active && p.On.Exists(k => string.Equals(k, d.Key, StringComparison.OrdinalIgnoreCase))) turnsOn = true;
            if (p.On.Count > 0 || p.Off.Count > 0 || p.Primary.Length > 0)
                Displays.SetDisplays(p.On, p.Off, p.Primary.Length > 0 ? p.Primary : null);
            return turnsOn;
        }

        // Set the default audio devices. Returns the problems, or an empty list.
        public static List<string> ApplyAudio(Preset p, bool waitForDevices)
        {
            var problems = new List<string>();
            if (Displays.DryRun)
            {
                // validate only: check that the devices exist, change nothing
                string unused;
                if (p.AudioOut.Length > 0)
                    Out.Log("[validate] playback device " + p.AudioOut + ": " +
                        (AudioDevices.List(AudioDevices.Output, out unused).Contains(p.AudioOut) ? "connected" : "not connected"));
                if (p.AudioIn.Length > 0)
                    Out.Log("[validate] recording device " + p.AudioIn + ": " +
                        (AudioDevices.List(AudioDevices.Input, out unused).Contains(p.AudioIn) ? "connected" : "not connected"));
                return problems;
            }
            int wait = waitForDevices ? 15000 : 3000;
            if (p.AudioOut.Length > 0)
            {
                try
                {
                    if (!AudioDevices.SetDefaultWhenConnected(AudioDevices.Output, p.AudioOut, wait))
                        problems.Add("Playback device not found: " + p.AudioOut);
                }
                catch (Exception ex) { problems.Add("Could not set the playback device: " + ex.Message); }
            }
            if (p.AudioIn.Length > 0)
            {
                try
                {
                    if (!AudioDevices.SetDefaultWhenConnected(AudioDevices.Input, p.AudioIn, 3000))
                        problems.Add("Recording device not found: " + p.AudioIn);
                }
                catch (Exception ex) { problems.Add("Could not set the recording device: " + ex.Message); }
            }
            return problems;
        }

        // Resolution, refresh rate, scale and HDR of the displays that are on. Returns the problems.
        public static List<string> ApplySettings(Preset p)
        {
            var problems = new List<string>();
            foreach (var kv in p.Setups)
            {
                DisplaySetup s = kv.Value;
                if (s.IsEmpty || p.ActionFor(kv.Key) == "off") continue;
                try
                {
                    if (Displays.GetCurrent(kv.Key) == null)
                    {
                        if (Displays.DryRun) Out.Log("[validate] " + kv.Key + " is off now; its settings would be set after turning it on");
                        else if (p.ActionFor(kv.Key) == "on") problems.Add(kv.Key + " is not on, so its settings were not changed.");
                        continue;
                    }
                    problems.AddRange(Displays.ChangeSettings(kv.Key, s.Resolution, s.Hz, s.Scale, s.Hdr));
                }
                catch (Exception ex) { problems.Add(ex.Message); }
            }
            return problems;
        }

        // Displays first, then their settings, then audio. Returns the problems, or an empty list.
        public static List<string> Apply(Preset p)
        {
            var problems = new List<string>();
            bool turnedOn = false;
            try { turnedOn = ApplyDisplays(p); }
            catch (Exception ex) { problems.Add(ex.Message); }
            problems.AddRange(ApplySettings(p));
            problems.AddRange(ApplyAudio(p, turnedOn));
            return problems;
        }

        // ---- first run ----

        // Two presets made from settings.ini: "Desk" (the desk displays only) and "TV" (the other
        // displays only; the TV is the main display and plays the sound).
        static List<Preset> Starter()
        {
            var list = new List<Preset>();
            try
            {
                var desk = new Preset();
                desk.Name = "Desk";
                var tv = new Preset();
                tv.Name = "TV";
                foreach (DisplayInfo d in Displays.Enumerate())
                {
                    if (d.IsMain) { desk.On.Add(d.Key); tv.Off.Add(d.Key); }
                    else { desk.Off.Add(d.Key); tv.On.Add(d.Key); }
                }
                // main display at the desk: the current one if it is a desk display, else the first
                // display of the "main" list in settings.ini
                desk.Primary = Displays.PrimaryKey() ?? "";
                if (!desk.On.Contains(desk.Primary))
                {
                    desk.Primary = "";
                    foreach (string k in Settings.Load().Main)
                        if (desk.On.Contains(k)) { desk.Primary = k; break; }
                }
                tv.Primary = tv.On.Count > 0 ? tv.On[0] : "";
                tv.AudioOut = Settings.Load().AudioDevice;
                if (desk.On.Count > 0 && tv.On.Count > 0)
                {
                    list.Add(desk);
                    list.Add(tv);
                }
            }
            catch { }
            return list;
        }

        static IEnumerable<string> Ids(string v)
        {
            foreach (string id in v.Split(',', ';', ' '))
                if (id.Trim().Length > 0) yield return id.Trim();
        }
    }
}
