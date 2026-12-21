using System;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using Windows.Networking.Connectivity;

namespace Halo
{
    static partial class SystemControls
    {
        public static void Open(string page)
        {
            Process.Start(new ProcessStartInfo("ms-settings:" + page) { UseShellExecute = true });
        }

        public static string Wifi()
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile == null || !profile.IsWlanConnectionProfile)
                profile = NetworkInformation.GetConnectionProfiles()
                    .FirstOrDefault(p => p.IsWlanConnectionProfile && p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None);
            if (profile == null) return null;
            var details = profile.WlanConnectionProfileDetails;
            var ssid = details == null ? null : details.GetConnectedSsid();
            return String.IsNullOrEmpty(ssid) ? profile.ProfileName : ssid;
        }

        public static int? Brightness()
        {
            using (var query = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE"))
            using (var results = query.Get())
            {
                foreach (ManagementObject item in results)
                    using (item) { return Convert.ToInt32(item["CurrentBrightness"]); }
            }
            return null;
        }

        public static void SetBrightness(int level)
        {
            using (var query = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE"))
            using (var results = query.Get())
            {
                bool found = false;
                foreach (ManagementObject item in results)
                {
                    using (item)
                    {
                        var result = item.InvokeMethod("WmiSetBrightness", new object[] { (uint)0, (byte)level });
                        if (Convert.ToUInt32(result) != 0) throw new InvalidOperationException("Brightness rejected");
                        found = true;
                    }
                }
                if (!found) throw new InvalidOperationException("Brightness unavailable");
            }
        }

        static void WithAudio(Action<IAudioEndpointVolume> action)
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice device = null;
            object endpoint = null;
            try
            {
                Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0, 1, out device));
                Guid id = typeof(IAudioEndpointVolume).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref id, 23, IntPtr.Zero, out endpoint));
                action((IAudioEndpointVolume)endpoint);
            }
            finally
            {
                if (endpoint != null) Marshal.ReleaseComObject(endpoint);
                if (device != null) Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
            }
        }

        public static int Volume(out bool muted)
        {
            float volume = 0;
            bool isMuted = false;
            WithAudio(e =>
            {
                Marshal.ThrowExceptionForHR(e.GetMasterVolumeLevelScalar(out volume));
                Marshal.ThrowExceptionForHR(e.GetMute(out isMuted));
            });
            muted = isMuted;
            return (int)Math.Round(volume * 100);
        }

        public static void SetVolume(double level)
        {
            WithAudio(e => Marshal.ThrowExceptionForHR(e.SetMasterVolumeLevelScalar((float)(level / 100), IntPtr.Zero)));
        }

        public static void ToggleMute()
        {
            WithAudio(e =>
            {
                bool muted;
                Marshal.ThrowExceptionForHR(e.GetMute(out muted));
                Marshal.ThrowExceptionForHR(e.SetMute(!muted, IntPtr.Zero));
            });
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object endpoint);
            [PreserveSig] int OpenPropertyStore(int mode, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out uint state);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr callback);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr callback);
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetMasterVolumeLevel(float level, IntPtr context);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, IntPtr context);
            [PreserveSig] int GetMasterVolumeLevel(out float level);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint channel, float level, IntPtr context);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, IntPtr context);
            [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, IntPtr context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
        }
    }
}
