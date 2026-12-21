using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Halo
{
    sealed class AudioRoute
    {
        public string Name, Id, Filter;
        public Guid Container;
        public uint State;
        public bool Input, IsDefault;
        public bool CanConnect, CanDisconnect;
        public bool Active { get { return State == 1; } }
        public bool Bluetooth { get { return Filter != null &&
            (Filter.IndexOf("bthenum#", StringComparison.OrdinalIgnoreCase) >= 0 ||
             Filter.IndexOf("bthhfenum#", StringComparison.OrdinalIgnoreCase) >= 0 || IntelBluetooth); } }
        public bool IntelBluetooth { get { return Filter != null &&
            Filter.IndexOf("intelaudio#", StringComparison.OrdinalIgnoreCase) >= 0 &&
            (Filter.IndexOf("\\intcbttoporender_", StringComparison.OrdinalIgnoreCase) >= 0 ||
             Filter.IndexOf("\\intcbttopocapture_", StringComparison.OrdinalIgnoreCase) >= 0); } }
        public string Status
        {
            get
            {
                if (IsDefault) return "Default";
                if (Active) return "Ready";
                if (State == 2) return "Disabled";
                return "Unavailable";
            }
        }
    }

    static partial class SystemControls
    {
        public static AudioRoute[] Routes(bool inspectTopology)
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            var routes = new List<AudioRoute>();
            try
            {
                for (int flow = 0; flow < 2; flow++)
                {
                    string defaultId = null;
                    IMMDevice current;
                    if (enumerator.GetDefaultAudioEndpoint(flow, 1, out current) >= 0)
                    {
                        try { current.GetId(out defaultId); }
                        finally { Release(current); }
                    }
                    IMMDeviceCollection devices;
                    Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(flow, 15, out devices));
                    try
                    {
                        uint count;
                        Marshal.ThrowExceptionForHR(devices.GetCount(out count));
                        for (uint i = 0; i < count; i++)
                        {
                            IMMDevice endpoint;
                            if (devices.Item(i, out endpoint) < 0) continue;
                            try
                            {
                                var route = new AudioRoute { Input = flow == 1 };
                                if (endpoint.GetId(out route.Id) < 0 || endpoint.GetState(out route.State) < 0) continue;
                                route.IsDefault = route.Id == defaultId;
                                ReadProperties(endpoint, route);
                                if (inspectTopology) route.Filter = GetFilter(endpoint);
                                routes.Add(route);
                            }
                            finally { Release(endpoint); }
                        }
                    }
                    finally { Release(devices); }
                }
                return routes.ToArray();
            }
            finally { Release(enumerator); }
        }

        static void ReadProperties(IMMDevice endpoint, AudioRoute route)
        {
            route.Name = route.Input ? "Microphone" : "Audio output";
            IPropertyStore store;
            if (endpoint.OpenPropertyStore(0, out store) < 0) return;
            try
            {
                var friendlyName = new PropertyKey("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);
                var container = new PropertyKey("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C", 2);
                PropVariant value;
                if (store.GetValue(ref friendlyName, out value) >= 0)
                {
                    try { if (value.Type == 31 && value.Pointer != IntPtr.Zero) route.Name = Marshal.PtrToStringUni(value.Pointer); }
                    finally { PropVariantClear(ref value); }
                }
                if (store.GetValue(ref container, out value) >= 0)
                {
                    try { if (value.Type == 72 && value.Pointer != IntPtr.Zero) route.Container = (Guid)Marshal.PtrToStructure(value.Pointer, typeof(Guid)); }
                    finally { PropVariantClear(ref value); }
                }
            }
            finally { Release(store); }
        }

        static string GetFilter(IMMDevice endpoint)
        {
            object topology = null;
            IConnector connector = null;
            try
            {
                var id = typeof(IDeviceTopology).GUID;
                if (endpoint.Activate(ref id, 23, IntPtr.Zero, out topology) < 0 ||
                    ((IDeviceTopology)topology).GetConnector(0, out connector) < 0) return null;
                string filter;
                return connector.GetDeviceIdConnectedTo(out filter) >= 0 ? filter : null;
            }
            finally { Release(connector); Release(topology); }
        }

        public static AudioRoute[] ForHeadset(IEnumerable<AudioRoute> routes, Guid container)
        {
            if (container == Guid.Empty) return new AudioRoute[0];
            return routes.Where(route => route.Container == container).ToArray();
        }

        public static AudioRoute[] AvailableAudioControls()
        {
            var routes = Routes(true);
            foreach (var headset in routes.Where(route => route.Bluetooth && route.Container != Guid.Empty).GroupBy(route => route.Container))
            {
                try
                {
                    bool connect = !headset.Any(r => !r.Input && r.Active) && RequestHeadset(headset, true, true);
                    bool disconnect = headset.Any(r => r.Active) && RequestHeadset(headset, false, true);
                    foreach (var route in headset)
                    {
                        route.CanConnect = connect;
                        route.CanDisconnect = disconnect;
                    }
                }
                catch (COMException) { }
            }
            return routes;
        }

        public static bool RequestHeadset(IEnumerable<AudioRoute> routes, bool connect, bool supportOnly)
        {
            var filters = routes.Where(r => r.Bluetooth)
                .GroupBy(r => r.Filter, StringComparer.OrdinalIgnoreCase).Select(g => g.First());
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            bool accepted = false;
            try
            {
                foreach (AudioRoute route in filters)
                {
                    IMMDevice adapter;
                    if (enumerator.GetDevice(route.Filter, out adapter) < 0) continue;
                    object control = null;
                    try
                    {
                        Guid iid = typeof(IKsControl).GUID;
                        if (adapter.Activate(ref iid, 23, IntPtr.Zero, out control) < 0) continue;
                        var request = new KsProperty
                        {
                            Set = new Guid("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D"),
                            Id = connect ? 0u : 1u,
                            Flags = 1
                        };
                        var ks = (IKsControl)control;
                        if ((supportOnly || route.IntelBluetooth) && !SupportsRequest(ks, request)) continue;
                        uint written;
                        accepted |= supportOnly || ks.KsProperty(ref request, 24, IntPtr.Zero, 0, out written) >= 0;
                    }
                    finally { Release(control); Release(adapter); }
                }
                return accepted;
            }
            finally { Release(enumerator); }
        }

        static bool SupportsRequest(IKsControl control, KsProperty request)
        {
            request.Flags = 0x200;
            IntPtr data = Marshal.AllocHGlobal(4);
            try
            {
                uint written;
                return control.KsProperty(ref request, 24, data, 4, out written) >= 0 &&
                    written >= 4 && (Marshal.ReadInt32(data) & 1) != 0;
            }
            finally { Marshal.FreeHGlobal(data); }
        }

        public static void UseRoute(AudioRoute route)
        {
            if (route == null || !route.Active) throw new InvalidOperationException("Endpoint unavailable.");
            var policy = (IPolicyConfig)new PolicyConfig();
            try
            {
                for (int role = 0; role < 3; role++)
                    Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(route.Id, role));
            }
            finally { Release(policy); }
        }

        static void Release(object value) { if (value != null) Marshal.ReleaseComObject(value); }

        [DllImport("ole32.dll")]
        static extern int PropVariantClear(ref PropVariant value);

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        struct PropVariant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Pointer;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PropertyKey
        {
            public Guid Format;
            public uint Id;
            public PropertyKey(string format, uint id) { Format = new Guid(format); Id = id; }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct KsProperty { public Guid Set; public uint Id, Flags; }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDeviceTopology
        {
            [PreserveSig] int GetConnectorCount(out uint count);
            [PreserveSig] int GetConnector(uint index, out IConnector connector);
        }

        [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IConnector
        {
            [PreserveSig] int GetConnectorType(out int type);
            [PreserveSig] int GetDataFlow(out int flow);
            [PreserveSig] int ConnectTo(IntPtr other);
            [PreserveSig] int Disconnect();
            [PreserveSig] int IsConnected(out int connected);
            [PreserveSig] int GetConnectedTo(out IntPtr connector);
            [PreserveSig] int GetConnectorIdConnectedTo(out IntPtr id);
            [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IKsControl
        {
            [PreserveSig] int KsProperty(ref KsProperty property, uint length, IntPtr data, uint dataLength, out uint bytes);
        }

        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
        class PolicyConfig { }

        // The Windows desktop audio policy COM service is intentionally isolated here.
        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat(IntPtr id, IntPtr format);
            [PreserveSig] int GetDeviceFormat(IntPtr id, int useDefault, IntPtr format);
            [PreserveSig] int ResetDeviceFormat(IntPtr id);
            [PreserveSig] int SetDeviceFormat(IntPtr id, IntPtr endpoint, IntPtr mix);
            [PreserveSig] int GetProcessingPeriod(IntPtr id, int useDefault, IntPtr value, IntPtr min);
            [PreserveSig] int SetProcessingPeriod(IntPtr id, IntPtr value);
            [PreserveSig] int GetShareMode(IntPtr id, IntPtr mode);
            [PreserveSig] int SetShareMode(IntPtr id, IntPtr mode);
            [PreserveSig] int GetPropertyValue(IntPtr id, IntPtr key, IntPtr value);
            [PreserveSig] int SetPropertyValue(IntPtr id, IntPtr key, IntPtr value);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        }
    }
}
