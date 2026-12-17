// AudioKeepAlive.cs - part of TV Toggle (merged from the former TvAudioKeepAlive app).
//
// While the TV is the default playback device, plays an inaudible stream to it so its HDMI audio
// output never goes idle. Without this, Windows stops the HDMI audio when nothing is playing, and
// Dolby Atmos / DTS:X need a moment to start again: the beginning of sounds is cut off and the
// soundbar shows its format banner again. Dolby Atmos treats pure digital silence as "nothing
// playing", so by default a faint signal (about -96 dBFS, inaudible) is played instead.
//
// Runs on its own background thread; the tray reads Status and calls Configure().

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace TvToggle
{
    // ------------------------------------------------------------------------------------------
    // Windows Core Audio (MMDevice / WASAPI) interop
    // ------------------------------------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)]
    struct PROPERTYKEY
    {
        public Guid fmtid;
        public int pid;
        public PROPERTYKEY(Guid g, int p) { fmtid = g; pid = p; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROPVARIANT
    {
        public ushort vt;
        public ushort r1;
        public ushort r2;
        public ushort r3;
        public IntPtr p1;
        public IntPtr p2;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        void RegisterEndpointNotificationCallback(IntPtr client);
        void UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        void OpenPropertyStore(int access, out IPropertyStore props);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out int state);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PROPERTYKEY key);
        void GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        void SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        void Commit();
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        void Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr handle);
        void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioRenderClient
    {
        void GetBuffer(uint frames, out IntPtr data);
        void ReleaseBuffer(uint frames, int flags);
    }

    // ------------------------------------------------------------------------------------------
    // Keep-alive
    // ------------------------------------------------------------------------------------------
    static class AudioKeepAlive
    {
        public const string DefaultDevice = "TV (NVIDIA High Definition Audio)";

        const int eRender = 0;
        const int eConsole = 0;
        const int DEVICE_STATE_ACTIVE = 1;
        const int CLSCTX_ALL = 0x17;
        const int AUDCLNT_SHAREMODE_SHARED = 0;
        const int AUDCLNT_STREAMFLAGS_NOPERSIST = 0x00080000;
        const int AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
        const ushort VT_LPWSTR = 31;
        const long BUFFER_100NS = 10000000; // 1 second

        static readonly PROPERTYKEY PKEY_Device_FriendlyName =
            new PROPERTYKEY(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
        static readonly Guid SUBTYPE_IEEE_FLOAT = new Guid("00000003-0000-0010-8000-00AA00389B71");

        [DllImport("ole32.dll")]
        static extern int PropVariantClear(ref PROPVARIANT pv);

        // Settings (written by the tray thread, read by the audio thread)
        static volatile bool enabled = true;
        static volatile string target = DefaultDevice;
        static volatile bool faint = true;
        static volatile bool always;          // keep active while connected, even when not the default output
        static volatile bool forceCheck = true;
        static volatile bool stopping;
        static volatile string status = "TV audio: starting...";

        // Audio thread state
        static Thread thread;
        static IAudioClient client;
        static IAudioRenderClient render;
        static string activeId;
        static uint bufferFrames;
        static int channels;
        static int bitsPerSample;
        static bool isFloat;
        static long phase;
        static float[] scratch = new float[0];
        static DateTime retryAfter = DateTime.MinValue;
        static string logPath;
        static string lastLog;

        public static bool Enabled { get { return enabled; } }
        public static string TargetName { get { return target; } }
        public static string Status { get { return status; } }
        public static string LogPath { get { return Path.Combine(App.Dir, "audio-keepalive.log"); } }

        public static void Configure(bool on, string deviceName, bool faintSignal, bool alwaysWhileConnected)
        {
            enabled = on;
            target = string.IsNullOrEmpty(deviceName) ? DefaultDevice : deviceName;
            faint = faintSignal;
            always = alwaysWhileConnected;
            forceCheck = true;
        }

        public static void Start()
        {
            if (thread != null) return;
            stopping = false;
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Name = "AudioKeepAlive";
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        public static void Stop()
        {
            stopping = true;
            if (thread != null) { thread.Join(2000); thread = null; }
        }

        // Names of the playback devices that are connected now, and of the current default one.
        public static List<string> ActiveDevices(out string defaultName)
        {
            var names = new List<string>();
            defaultName = null;
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            try
            {
                IMMDeviceCollection col;
                en.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out col);
                try
                {
                    uint n;
                    col.GetCount(out n);
                    for (uint i = 0; i < n; i++)
                    {
                        IMMDevice d;
                        col.Item(i, out d);
                        try
                        {
                            string name = FriendlyName(d);
                            if (!string.IsNullOrEmpty(name)) names.Add(name);
                        }
                        finally { Marshal.ReleaseComObject(d); }
                    }
                }
                finally { Marshal.ReleaseComObject(col); }

                try
                {
                    IMMDevice def;
                    en.GetDefaultAudioEndpoint(eRender, eConsole, out def);
                    try { defaultName = FriendlyName(def); }
                    finally { Marshal.ReleaseComObject(def); }
                }
                catch (COMException) { }
            }
            finally { Marshal.ReleaseComObject(en); }
            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            return names;
        }

        // ---- audio thread ----

        static void Loop()
        {
            logPath = LogPath;
            try
            {
                var fi = new FileInfo(logPath);
                if (fi.Exists && fi.Length > 512 * 1024) File.WriteAllText(logPath, "");
            }
            catch { }
            Log("started");

            IMMDeviceEnumerator en;
            try { en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom(); }
            catch (Exception ex)
            {
                status = "TV audio: unavailable";
                Log("cannot use Windows audio: " + ex.Message);
                return;
            }

            int tick = 0;
            while (!stopping)
            {
                try
                {
                    if (forceCheck || tick % 10 == 0) // about once a second
                    {
                        forceCheck = false;
                        Check(en);
                    }
                    if (client != null) Fill();
                }
                catch (Exception ex)
                {
                    Log("error: " + ex.Message.Trim() + " (retrying in 5 s)");
                    Close();
                    retryAfter = DateTime.UtcNow.AddSeconds(5);
                    status = "TV audio: reconnecting...";
                }
                tick++;
                Thread.Sleep(100);
            }
            Close();
            Log("stopped");
        }

        static void Check(IMMDeviceEnumerator en)
        {
            if (!enabled)
            {
                if (client != null) { Log("turned off"); Close(); }
                status = "TV audio: keep-alive is off";
                return;
            }

            // Find the device to keep active, or the reason there is none right now.
            IMMDevice dev = null;
            string why = null;
            try
            {
                if (always)
                {
                    dev = FindByName(en, target);
                    if (dev == null) why = ShortName(target) + " is not connected";
                }
                else
                {
                    IMMDevice def = null;
                    try { en.GetDefaultAudioEndpoint(eRender, eConsole, out def); }
                    catch (COMException) { }
                    if (def == null) why = "no playback device";
                    else
                    {
                        string name = FriendlyName(def);
                        if (name != null && string.Equals(name, target, StringComparison.OrdinalIgnoreCase)) dev = def;
                        else
                        {
                            why = "output is " + ShortName(name);
                            Marshal.ReleaseComObject(def);
                        }
                    }
                }

                if (dev == null)
                {
                    if (client != null) { Log("stopped: " + why); Close(); }
                    status = "TV audio: waiting - " + why;
                    return;
                }

                string id;
                dev.GetId(out id);
                if (id != activeId && DateTime.UtcNow >= retryAfter)
                {
                    Close();
                    Open(dev, id, target);
                }
            }
            finally
            {
                if (dev != null) Marshal.ReleaseComObject(dev);
            }
        }

        // The connected playback device with this name, or null.
        static IMMDevice FindByName(IMMDeviceEnumerator en, string name)
        {
            IMMDeviceCollection col;
            en.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out col);
            try
            {
                uint n;
                col.GetCount(out n);
                for (uint i = 0; i < n; i++)
                {
                    IMMDevice d;
                    col.Item(i, out d);
                    if (string.Equals(FriendlyName(d), name, StringComparison.OrdinalIgnoreCase)) return d;
                    Marshal.ReleaseComObject(d);
                }
                return null;
            }
            finally { Marshal.ReleaseComObject(col); }
        }

        static void Open(IMMDevice dev, string id, string name)
        {
            Guid iidClient = typeof(IAudioClient).GUID;
            object o;
            dev.Activate(ref iidClient, CLSCTX_ALL, IntPtr.Zero, out o);
            IAudioClient c = (IAudioClient)o;

            IntPtr fmt;
            c.GetMixFormat(out fmt);
            try
            {
                ushort tag = (ushort)Marshal.ReadInt16(fmt, 0);
                channels = Marshal.ReadInt16(fmt, 2);
                bitsPerSample = Marshal.ReadInt16(fmt, 14);
                isFloat = tag == 3;
                if (tag == 0xFFFE)
                {
                    byte[] g = new byte[16];
                    Marshal.Copy(new IntPtr(fmt.ToInt64() + 24), g, 0, 16);
                    isFloat = new Guid(g) == SUBTYPE_IEEE_FLOAT;
                }
                c.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_NOPERSIST, BUFFER_100NS, 0, fmt, IntPtr.Zero);
            }
            finally
            {
                Marshal.FreeCoTaskMem(fmt);
            }

            Guid iidRender = typeof(IAudioRenderClient).GUID;
            object r;
            c.GetService(ref iidRender, out r);

            client = c;
            render = (IAudioRenderClient)r;
            client.GetBufferSize(out bufferFrames);
            activeId = id;

            Fill();
            client.Start();
            string signal = faint && isFloat && bitsPerSample == 32 ? "faint signal" : "silence";
            status = "TV audio: kept active (" + channels + " ch, " + signal + ")";
            Log("keeping \"" + name + "\" active (" + channels + " ch, " + bitsPerSample + "-bit" + (isFloat ? " float" : "") + ", " + signal + ")");
        }

        static void Fill()
        {
            uint padding;
            client.GetCurrentPadding(out padding);
            uint avail = bufferFrames - padding;
            if (avail == 0) return;

            IntPtr buf;
            render.GetBuffer(avail, out buf);

            if (faint && isFloat && bitsPerSample == 32)
            {
                // square wave of about -96 dBFS at 50 Hz: inaudible, but not digital silence
                int n = (int)avail * channels;
                if (scratch.Length < n) scratch = new float[n];
                const float amp = 1.0f / 65536.0f;
                for (int f = 0; f < (int)avail; f++)
                {
                    float v = ((phase++ / 480) % 2 == 0) ? amp : -amp;
                    for (int ch = 0; ch < channels; ch++) scratch[f * channels + ch] = v;
                }
                Marshal.Copy(scratch, 0, buf, n);
                render.ReleaseBuffer(avail, 0);
            }
            else
            {
                render.ReleaseBuffer(avail, AUDCLNT_BUFFERFLAGS_SILENT);
            }
        }

        static void Close()
        {
            if (client != null) { try { client.Stop(); } catch { } }
            if (render != null) { try { Marshal.ReleaseComObject(render); } catch { } }
            if (client != null) { try { Marshal.ReleaseComObject(client); } catch { } }
            client = null;
            render = null;
            activeId = null;
        }

        static string FriendlyName(IMMDevice dev)
        {
            IPropertyStore store;
            dev.OpenPropertyStore(0 /* STGM_READ */, out store);
            try
            {
                PROPERTYKEY key = PKEY_Device_FriendlyName;
                PROPVARIANT pv;
                store.GetValue(ref key, out pv);
                try { return pv.vt == VT_LPWSTR ? Marshal.PtrToStringUni(pv.p1) : null; }
                finally { PropVariantClear(ref pv); }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        // "Speaker (NVIDIA High Definition Audio)" -> "Speaker"
        static string ShortName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "unknown";
            int p = name.IndexOf(" (", StringComparison.Ordinal);
            return p > 0 ? name.Substring(0, p) : name;
        }

        static void Log(string msg)
        {
            if (msg == lastLog) return; // skip repeats
            lastLog = msg;
            try
            {
                File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
            }
            catch { }
        }
    }
}
