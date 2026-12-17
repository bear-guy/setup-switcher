// Presets.cs - part of TV Toggle.
// A preset says which displays to turn on and off, which display becomes the main display, and
// which playback and recording devices become the Windows defaults. Stored in presets.ini.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TvToggle
{
    class Preset
    {
        public string Name = "";
        public readonly List<string> On = new List<string>();    // display IDs to turn on
        public readonly List<string> Off = new List<string>();   // display IDs to turn off
        public string Primary = "";   // display ID that becomes the main display ("" = don't change)
        public string AudioOut = "";  // default playback device ("" = don't change)
        public string AudioIn = "";   // default recording device ("" = don't change)

        public override string ToString() { return Name; }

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
            sb.AppendLine("# TV Toggle presets. Edit them in TV Toggle > Settings > Presets.");
            sb.AppendLine("#   on / off   displays (IDs) to turn on / off; displays not listed stay as they are");
            sb.AppendLine("#   primary    display that becomes the Windows main display");
            sb.AppendLine("#   audioOut   default playback device;  audioIn  default recording device");
            sb.AppendLine("# An empty value means \"don't change\".");
            foreach (Preset p in list)
            {
                sb.AppendLine();
                sb.AppendLine("[" + CleanName(p.Name) + "]");
                sb.AppendLine("on=" + string.Join(",", p.On.ToArray()));
                sb.AppendLine("off=" + string.Join(",", p.Off.ToArray()));
                sb.AppendLine("primary=" + p.Primary);
                sb.AppendLine("audioOut=" + p.AudioOut);
                sb.AppendLine("audioIn=" + p.AudioIn);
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
            try { p.AudioOut = AudioDevices.DefaultName(AudioDevices.Output) ?? ""; } catch { }
            try { p.AudioIn = AudioDevices.DefaultName(AudioDevices.Input) ?? ""; } catch { }
            return p;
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

        // Displays first, then audio. Returns the problems, or an empty list.
        public static List<string> Apply(Preset p)
        {
            var problems = new List<string>();
            bool turnedOn = false;
            try { turnedOn = ApplyDisplays(p); }
            catch (Exception ex) { problems.Add(ex.Message); }
            problems.AddRange(ApplyAudio(p, turnedOn));
            return problems;
        }

        // ---- first run ----

        // Two presets made from settings.ini: "Desk" (main displays only) and "TV" (3rd displays
        // only, the TV is the main display and plays the sound).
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
