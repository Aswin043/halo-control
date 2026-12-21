using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Xml;

namespace Halo
{
    sealed class WifiNetwork
    {
        public Guid Adapter;
        public byte[] Ssid;
        public string Name, Profile;
        public uint Signal, Authentication, Cipher;
        public bool Connected, Connectable, Secured;

        public bool NeedsPassword
        {
            get { return String.IsNullOrEmpty(Profile) && Secured && PersonalAuthentication != null; }
        }

        public bool CanJoin
        {
            get { return Connectable && (!String.IsNullOrEmpty(Profile) || !Secured || NeedsPassword); }
        }

        public WifiNetwork WithoutSavedProfile()
        {
            var copy = (WifiNetwork)MemberwiseClone();
            copy.Profile = null;
            return copy;
        }

        internal string PersonalAuthentication
        {
            get
            {
                if (Cipher != 4 && Cipher != 2) return null;
                switch (Authentication)
                {
                    case 4: return "WPAPSK";
                    case 7: return "WPA2PSK";
                    case 9: return Cipher == 4 ? "WPA3SAE" : null;
                    default: return null;
                }
            }
        }
    }

    sealed class WifiNetworks : IDisposable
    {
        const uint ConnectedFlag = 1;
        const uint Infrastructure = 1;
        const int AutoConfigNotification = 8;
        const int ScanComplete = 7;
        const int ScanFailed = 8;
        const uint RadioPoweredOff = 0x80342002;
        IntPtr handle;

        WifiNetworks()
        {
            uint version;
            Check(WlanOpenHandle(2, IntPtr.Zero, out version, out handle));
        }

        public static WifiNetwork[] List(bool scan, CancellationToken cancellation)
        {
            using (var wlan = new WifiNetworks())
            {
                var adapters = wlan.Adapters();
                if (scan && adapters.Length != 0) wlan.Scan(adapters, cancellation);
                return adapters.SelectMany(wlan.Available)
                    .GroupBy(network => new { Ssid = BitConverter.ToString(network.Ssid), network.Authentication, network.Cipher, network.Secured })
                    .Select(group => group.OrderByDescending(n => n.Connected).ThenByDescending(n => n.CanJoin)
                        .ThenByDescending(n => !String.IsNullOrEmpty(n.Profile)).ThenByDescending(n => n.Signal).First())
                    .OrderByDescending(n => n.Connected).ThenByDescending(n => n.Signal)
                    .ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
        }

        public static bool Join(WifiNetwork network, string password)
        {
            using (var wlan = new WifiNetworks())
            {
                bool saved = !String.IsNullOrEmpty(network.Profile);
                var adapter = network.Adapter;
                var request = new Connection
                {
                    Mode = saved ? 0 : 1,
                    Profile = saved ? network.Profile : ProfileXml(network, password),
                    BssType = Infrastructure
                };
                Check(WlanConnect(wlan.handle, ref adapter, ref request, IntPtr.Zero));
                request.Profile = null;
                var clock = Stopwatch.StartNew();
                do
                {
                    Thread.Sleep(450);
                    if (wlan.Available(adapter).Any(n => n.Connected && n.Ssid.SequenceEqual(network.Ssid)
                        && (saved ? String.Equals(n.Profile, network.Profile, StringComparison.Ordinal)
                            : n.Authentication == network.Authentication && n.Secured == network.Secured))) return true;
                } while (clock.ElapsedMilliseconds < 14000);
                return false;
            }
        }

        internal static string ProfileXml(WifiNetwork network, string password)
        {
            if (!network.CanJoin || !String.IsNullOrEmpty(network.Profile))
                throw new InvalidOperationException("This network requires an existing Windows profile.");
            string hex = BitConverter.ToString(network.Ssid).Replace("-", "");
            bool hexKey = network.Authentication != 9 && password != null && password.Length == 64 && password.All(Uri.IsHexDigit);
            if (network.NeedsPassword && !hexKey && (String.IsNullOrEmpty(password) || password.Length < 8 || password.Length > 63))
                throw new ArgumentException("Enter a Wi-Fi password between 8 and 63 characters.");
            var output = new StringBuilder();
            using (var xml = XmlWriter.Create(output, new XmlWriterSettings { OmitXmlDeclaration = true }))
            {
                xml.WriteStartElement("WLANProfile", "http://www.microsoft.com/networking/WLAN/profile/v1");
                xml.WriteElementString("name", "Halo " + hex);
                xml.WriteStartElement("SSIDConfig");
                xml.WriteStartElement("SSID");
                xml.WriteElementString("hex", hex);
                xml.WriteEndElement();
                xml.WriteEndElement();
                xml.WriteElementString("connectionType", "ESS");
                xml.WriteElementString("connectionMode", "manual");
                xml.WriteStartElement("MSM");
                xml.WriteStartElement("security");
                xml.WriteStartElement("authEncryption");
                xml.WriteElementString("authentication", network.PersonalAuthentication ?? "open");
                xml.WriteElementString("encryption", !network.Secured ? "none" : network.Cipher == 2 ? "TKIP" : "AES");
                xml.WriteElementString("useOneX", "false");
                xml.WriteEndElement();
                if (network.NeedsPassword)
                {
                    xml.WriteStartElement("sharedKey");
                    xml.WriteElementString("keyType", hexKey ? "networkKey" : "passPhrase");
                    xml.WriteElementString("protected", "false");
                    xml.WriteElementString("keyMaterial", password);
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
                xml.WriteEndElement();
                xml.WriteEndElement();
            }
            return output.ToString();
        }

        Guid[] Adapters()
        {
            IntPtr items;
            Check(WlanEnumInterfaces(handle, IntPtr.Zero, out items));
            try { return ReadList<AdapterInfo>(items).Select(item => item.Id).ToArray(); }
            finally { WlanFreeMemory(items); }
        }

        WifiNetwork[] Available(Guid adapter)
        {
            IntPtr items;
            uint result = WlanGetAvailableNetworkList(handle, ref adapter, 0, IntPtr.Zero, out items);
            if (result == RadioPoweredOff) return new WifiNetwork[0];
            Check(result);
            try
            {
                return ReadList<AvailableNetwork>(items)
                    .Where(item => item.BssType == Infrastructure && item.Ssid.Length > 0 && item.Ssid.Length <= 32)
                    .Select(item =>
                    {
                        byte[] ssid = item.Ssid.Bytes.Take((int)item.Ssid.Length).ToArray();
                        string name = new string(Encoding.UTF8.GetString(ssid).Select(ch => Char.IsControl(ch) ? '�' : ch).ToArray());
                        return new WifiNetwork
                        {
                            Adapter = adapter, Ssid = ssid, Name = name, Profile = item.Profile,
                            Signal = item.Signal, Authentication = item.Authentication, Cipher = item.Cipher,
                            Connected = (item.Flags & ConnectedFlag) != 0, Connectable = item.Connectable != 0,
                            Secured = item.Secured != 0
                        };
                    }).ToArray();
            }
            finally { WlanFreeMemory(items); }
        }

        void Scan(Guid[] adapters, CancellationToken cancellation)
        {
            using (var done = new ManualResetEvent(false))
            {
                var pending = new HashSet<Guid>(adapters);
                NotificationCallback callback = (ref Notification data, IntPtr context) =>
                {
                    if (data.Source != AutoConfigNotification || (data.Code != ScanComplete && data.Code != ScanFailed)) return;
                    lock (pending)
                        if (pending.Remove(data.Adapter) && pending.Count == 0) done.Set();
                };
                uint old;
                Check(WlanRegisterNotification(handle, AutoConfigNotification, false, callback, IntPtr.Zero, IntPtr.Zero, out old));
                try
                {
                    foreach (Guid id in adapters)
                    {
                        Guid adapter = id;
                        uint result = WlanScan(handle, ref adapter, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                        if (result == 5) Check(result);
                        if (result != 0)
                            lock (pending)
                                if (pending.Remove(id) && pending.Count == 0) done.Set();
                    }
                    WaitHandle.WaitAny(new[] { done, cancellation.WaitHandle }, 4200);
                    cancellation.ThrowIfCancellationRequested();
                }
                finally
                {
                    WlanRegisterNotification(handle, 0, false, null, IntPtr.Zero, IntPtr.Zero, out old);
                    GC.KeepAlive(callback);
                }
            }
        }

        static IEnumerable<T> ReadList<T>(IntPtr list) where T : struct
        {
            int size = Marshal.SizeOf(typeof(T));
            int count = Marshal.ReadInt32(list);
            for (int index = 0; index < count; index++)
                yield return (T)Marshal.PtrToStructure(IntPtr.Add(list, 8 + index * size), typeof(T));
        }

        static void Check(uint result)
        {
            if (result != 0) throw new Win32Exception((int)result);
        }

        public void Dispose()
        {
            if (handle == IntPtr.Zero) return;
            WlanCloseHandle(handle, IntPtr.Zero);
            handle = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct AdapterInfo
        {
            public Guid Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
            public uint State;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SsidData
        {
            public uint Length;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Bytes;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct AvailableNetwork
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
            public SsidData Ssid;
            public uint BssType, BssCount, Connectable, Reason, PhyCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] PhyTypes;
            public uint MorePhy, Signal, Secured, Authentication, Cipher, Flags, Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Connection
        {
            public int Mode;
            [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
            public IntPtr Ssid, DesiredBssids;
            public uint BssType, Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Notification
        {
            public int Source, Code;
            public Guid Adapter;
            public uint Size;
            public IntPtr Data;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate void NotificationCallback(ref Notification data, IntPtr context);

        [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern uint WlanGetAvailableNetworkList(IntPtr handle, ref Guid adapter, uint flags, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern uint WlanScan(IntPtr handle, ref Guid adapter, IntPtr ssid, IntPtr information, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern uint WlanRegisterNotification(IntPtr handle, int source, bool ignoreDuplicate,
            NotificationCallback callback, IntPtr context, IntPtr reserved, out uint previousSource);
        [DllImport("wlanapi.dll")] static extern uint WlanConnect(IntPtr handle, ref Guid adapter, ref Connection request, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);
    }
}
