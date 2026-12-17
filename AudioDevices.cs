// AudioDevices.cs - part of Setup Switcher.
// Lists playback and recording devices and changes the Windows default device (used by presets).
//
// Changing the default device uses IPolicyConfig, the interface the Windows Sound control panel
// uses. It is not documented, but it has been stable since Windows 7 and is used by many tools.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace SetupSwitcher
{
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    class PolicyConfigClient { }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        // Only SetDefaultEndpoint is used; the others keep the method order of the interface.
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int visible);
    }

    static class AudioDevices
    {
        public const int Output = 0;  // eRender
        public const int Input = 1;   // eCapture
        const int DEVICE_STATE_ACTIVE = 1;

        // Names of the connected devices of one direction, sorted, and the name of the default one.
        public static List<string> List(int flow, out string defaultName)
        {
            var names = new List<string>();
            defaultName = null;
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            try
            {
                IMMDeviceCollection col;
                en.EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE, out col);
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
                            string name = AudioKeepAlive.FriendlyName(d);
                            if (!string.IsNullOrEmpty(name)) names.Add(name);
                        }
                        finally { Marshal.ReleaseComObject(d); }
                    }
                }
                finally { Marshal.ReleaseComObject(col); }

                try
                {
                    IMMDevice def;
                    en.GetDefaultAudioEndpoint(flow, 0, out def);
                    try { defaultName = AudioKeepAlive.FriendlyName(def); }
                    finally { Marshal.ReleaseComObject(def); }
                }
                catch (COMException) { }
            }
            finally { Marshal.ReleaseComObject(en); }
            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            return names;
        }

        public static string DefaultName(int flow)
        {
            string name;
            List(flow, out name);
            return name;
        }

        // Make the connected device with this name the default for every role (console,
        // multimedia, communications). Returns false if no such device is connected.
        public static bool SetDefault(int flow, string name)
        {
            string id = FindId(flow, name);
            if (id == null) return false;
            var policy = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                for (int role = 0; role < 3; role++)
                {
                    int hr = policy.SetDefaultEndpoint(id, role);
                    if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                }
            }
            finally { Marshal.ReleaseComObject(policy); }
            return true;
        }

        // Like SetDefault, but waits up to timeoutMs for the device to appear (an HDMI audio
        // device appears a few seconds after its display is turned on).
        public static bool SetDefaultWhenConnected(int flow, string name, int timeoutMs)
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                if (SetDefault(flow, name)) return true;
                if (DateTime.UtcNow >= until) return false;
                Thread.Sleep(500);
            }
        }

        static string FindId(int flow, string name)
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            try
            {
                IMMDeviceCollection col;
                en.EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE, out col);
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
                            if (string.Equals(AudioKeepAlive.FriendlyName(d), name, StringComparison.OrdinalIgnoreCase))
                            {
                                string id;
                                d.GetId(out id);
                                return id;
                            }
                        }
                        finally { Marshal.ReleaseComObject(d); }
                    }
                }
                finally { Marshal.ReleaseComObject(col); }
            }
            finally { Marshal.ReleaseComObject(en); }
            return null;
        }
    }
}
