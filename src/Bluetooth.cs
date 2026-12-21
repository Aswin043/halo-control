using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace Halo
{
    sealed class Bluetooth : IDisposable
    {
        const string ConnectedProperty = "System.Devices.Aep.IsConnected";
        const string AddressProperty = "System.Devices.Aep.DeviceAddress";
        readonly Dispatcher ui;
        readonly List<DeviceWatcher> watchers = new List<DeviceWatcher>();
        readonly Dictionary<string, Device> entries = new Dictionary<string, Device>();
        Radio radio;
        bool disposed;
        public event Action Changed;
        public string Message { get; private set; }
        public string StartupError { get; private set; }
        public bool Ready { get; private set; }
        public bool Busy { get; private set; }
        public bool Discovering { get; private set; }
        public RadioState State { get { return radio == null ? RadioState.Unknown : radio.State; } }
        public bool HasRadio { get { return radio != null; } }

        public Bluetooth(Dispatcher dispatcher) { ui = dispatcher; }

        public IEnumerable<Device> Devices
        {
            get
            {
                return entries.Values
                    .Where(d => d.Paired || (Discovering && !String.IsNullOrWhiteSpace(d.Info.Name)))
                    .GroupBy(d => d.Address.Length == 0 ? d.Info.Id : d.Address, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(d => d.Connected).ThenByDescending(d => d.Paired).ThenBy(d => d.Le).First())
                    .OrderByDescending(d => d.Connected).ThenByDescending(d => d.Paired).ThenBy(d => d.Name);
            }
        }

        public async Task Start()
        {
            try
            {
                var adapter = await BluetoothAdapter.GetDefaultAsync();
                if (adapter != null)
                    radio = await adapter.GetRadioAsync();
                if (radio == null)
                    radio = (await Radio.GetRadiosAsync()).FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
                if (disposed) return;
                if (radio != null) radio.StateChanged += RadioChanged;
                StartWatchers();
            }
            catch (Exception error)
            {
                StartupError = error.ToString();
                Message = "Device list is unavailable. Open Bluetooth settings.";
            }
            finally { Ready = true; Notify(); }
        }

        void RadioChanged(Radio sender, object args)
        {
            Post(() =>
            {
                if (State != RadioState.On && Discovering)
                {
                    Find(false);
                }
                Notify();
            });
        }

        public async Task Toggle()
        {
            if (Busy || radio == null) return;
            Busy = true;
            Message = null;
            Notify();
            try
            {
                if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed ||
                    await radio.SetStateAsync(State == RadioState.On ? RadioState.Off : RadioState.On) != RadioAccessStatus.Allowed)
                    Message = "Windows blocked the switch. Open Bluetooth settings.";
            }
            catch (Exception) { Message = "Couldn't change Bluetooth. Open Bluetooth settings."; }
            finally { Busy = false; Notify(); }
        }

        public void Find(bool enabled)
        {
            if (Discovering == enabled || (enabled && radio != null && State != RadioState.On)) return;
            Discovering = enabled;
            Message = null;
            try { StartWatchers(); }
            catch (Exception)
            {
                Discovering = false;
                Message = "Device discovery is unavailable. Open Bluetooth settings.";
            }
            Notify();
        }

        public void Refresh()
        {
            if (!Ready || disposed) return;
            try { StartWatchers(); }
            catch (Exception) { Message = "Device list is unavailable. Open Bluetooth settings."; }
            Notify();
        }

        void StartWatchers()
        {
            StopWatchers();
            foreach (string id in entries.Where(p => !p.Value.Paired).Select(p => p.Key).ToArray())
                entries.Remove(id);
            Watch(Discovering ? BluetoothDevice.GetDeviceSelector() : BluetoothDevice.GetDeviceSelectorFromPairingState(true), false);
            Watch(Discovering ? BluetoothLEDevice.GetDeviceSelector() : BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), true);
        }

        void Watch(string selector, bool le)
        {
            var watcher = DeviceInformation.CreateWatcher(selector,
                new[] { ConnectedProperty, AddressProperty, Device.ContainerProperty },
                DeviceInformationKind.AssociationEndpoint);
            watchers.Add(watcher);
            watcher.Added += (s, info) => Post(() =>
            {
                if (!watchers.Contains(s)) return;
                entries[info.Id] = new Device(info, le);
                RequestUpdate();
            });
            watcher.Updated += (s, update) => Post(() =>
            {
                Device device;
                if (!watchers.Contains(s) || !entries.TryGetValue(update.Id, out device)) return;
                device.Info.Update(update);
                if (!Discovering && !device.Paired) entries.Remove(update.Id);
                RequestUpdate();
            });
            watcher.Removed += (s, removed) => Post(() =>
            {
                if (watchers.Contains(s) && entries.Remove(removed.Id)) RequestUpdate();
            });
            watcher.EnumerationCompleted += (s, args) => Post(() =>
            {
                if (!watchers.Contains(s)) return;
                foreach (string id in entries.Where(p => p.Value.Le == le && p.Value.Stale).Select(p => p.Key).ToArray())
                    entries.Remove(id);
                RequestUpdate();
            });
            foreach (Device device in entries.Values.Where(d => d.Le == le)) device.Stale = true;
            watcher.Start();
        }

        bool updateQueued;
        void RequestUpdate()
        {
            if (updateQueued) return;
            updateQueued = true;
            ui.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                updateQueued = false;
                Notify();
            }));
        }

        public async Task Pair(Device device)
        {
            if (Busy || device.Paired) return;
            Busy = true;
            Message = "Pairing with " + device.Name + "…";
            Notify();
            try
            {
                var result = await device.Info.Pairing.PairAsync();
                Message = result.Status == DevicePairingResultStatus.Paired || result.Status == DevicePairingResultStatus.AlreadyPaired
                    ? device.Name + " is paired." : "Pairing: " + result.Status + ". Try Windows settings.";
            }
            catch (Exception) { Message = "Couldn't pair this device. Try Windows settings."; }
            finally { Busy = false; Notify(); }
        }

        void Post(Action action)
        {
            ui.BeginInvoke(new Action(() => { if (!disposed) action(); }));
        }

        void Notify() { if (!disposed && Changed != null) Changed(); }

        void StopWatchers()
        {
            foreach (var watcher in watchers)
                if (watcher.Status == DeviceWatcherStatus.Started || watcher.Status == DeviceWatcherStatus.EnumerationCompleted)
                    watcher.Stop();
            watchers.Clear();
        }

        public void Dispose()
        {
            disposed = true;
            if (radio != null) radio.StateChanged -= RadioChanged;
            StopWatchers();
        }
    }

    sealed class Device
    {
        public const string ContainerProperty = "System.Devices.Aep.ContainerId";
        public readonly DeviceInformation Info;
        public readonly bool Le;
        public bool Stale;
        public Device(DeviceInformation info, bool le) { Info = info; Le = le; }
        public bool Paired { get { return Info.Pairing.IsPaired; } }
        public bool Connected { get { return Object.Equals(Property("System.Devices.Aep.IsConnected"), true); } }
        public string Address { get { return Property("System.Devices.Aep.DeviceAddress") as string ?? ""; } }
        public Guid Container
        {
            get
            {
                var value = Property(ContainerProperty);
                if (value is Guid) return (Guid)value;
                Guid result;
                return Guid.TryParse(value as string, out result) ? result : Guid.Empty;
            }
        }
        public string Name { get { return String.IsNullOrWhiteSpace(Info.Name) ? "Bluetooth device" : Info.Name; } }
        object Property(string key) { object value; return Info.Properties.TryGetValue(key, out value) ? value : null; }
    }
}
