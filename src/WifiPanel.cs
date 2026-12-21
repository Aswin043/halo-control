using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using System.Xml;
using Windows.Devices.Radios;

namespace Halo
{
    sealed partial class Widget
    {
        WifiNetwork[] nearbyWifi = new WifiNetwork[0];
        WifiNetwork wifiSelection;
        CancellationTokenSource wifiScan;
        PasswordBox wifiPassword;
        Radio wifiRadio;
        RadioState wifiRadioState;
        bool hasWifiRadio, wifiJoining, togglingWifi;
        string wifiMessage;
        int wifiPageVisit;

        async Task<Radio> ReadWifiRadio()
        {
            try
            {
                if (wifiRadio == null)
                    wifiRadio = (await Radio.GetRadiosAsync()).FirstOrDefault(item => item.Kind == RadioKind.WiFi);
                hasWifiRadio = wifiRadio != null;
                wifiRadioState = hasWifiRadio ? wifiRadio.State : RadioState.Unknown;
                return wifiRadio;
            }
            catch (Exception)
            {
                wifiRadio = null;
                hasWifiRadio = false;
                wifiRadioState = RadioState.Unknown;
                return null;
            }
        }

        void LeaveWifiPage()
        {
            wifiPageVisit++;
            StopWifiScan();
            if (wifiPassword != null) wifiPassword.Clear();
            wifiPassword = null;
            wifiSelection = null;
            nearbyWifi = new WifiNetwork[0];
            wifiMessage = null;
        }

        void StopWifiScan()
        {
            var scan = wifiScan;
            wifiScan = null;
            if (scan != null) scan.Cancel();
        }

        async Task FindWifi(bool scan = true)
        {
            if (smokePath != null || wifiScan != null || wifiJoining || closed || page != "wifi") return;
            var loading = new CancellationTokenSource();
            wifiScan = loading;
            wifiMessage = null;
            ShowWifi();
            try
            {
                await ReadWifiRadio();
                if (wifiScan != loading) return;
                if (wifiRadioState == RadioState.Off || wifiRadioState == RadioState.Disabled)
                {
                    nearbyWifi = new WifiNetwork[0];
                    return;
                }
                var cached = await Task.Run(() => WifiNetworks.List(false, loading.Token));
                if (wifiScan != loading) return;
                nearbyWifi = cached;
                if (wifiSelection == null) ShowWifi();
                if (!scan) return;
                var found = await Task.Run(() => WifiNetworks.List(true, loading.Token));
                if (wifiScan == loading) nearbyWifi = found;
            }
            catch (OperationCanceledException) { }
            catch (Win32Exception error)
            {
                if (wifiScan == loading) wifiMessage = WifiError(error);
            }
            catch (Exception)
            {
                if (wifiScan == loading) wifiMessage = "Wi-Fi networks are unavailable.";
            }
            finally
            {
                if (wifiScan == loading)
                {
                    wifiScan = null;
                    if (wifiSelection == null) ShowWifi();
                }
                loading.Dispose();
            }
        }

        static string WifiError(Win32Exception error)
        {
            return error.NativeErrorCode == 5
                ? "Windows denied Wi-Fi access. Allow location access for desktop apps to see nearby networks."
                : error.NativeErrorCode == 1062 ? "Windows WLAN AutoConfig is stopped." : "Windows could not complete the Wi-Fi request.";
        }

        void ShowWifi()
        {
            body.Children.Clear();
            var heading = PanelHeading(wifiSelection == null ? "Wi-Fi" : wifiSelection.Name,
                wifiSelection == null ? (Action)(() => OpenPage("main")) : () =>
                {
                    if (wifiPassword != null) wifiPassword.Clear();
                    wifiPassword = null;
                    wifiSelection = null;
                    wifiMessage = null;
                    ShowWifi();
                }, wifiSelection == null);
            if (wifiSelection == null && hasWifiRadio && wifiRadioState != RadioState.Disabled)
            {
                bool on = wifiRadioState == RadioState.On;
                if (!wifiJoining)
                {
                    Place(heading, DetailRadioButton("Wi-Fi", on, togglingWifi, async () => await ToggleWifi()), 2);
                }
            }
            body.Children.Add(heading);

            if (wifiSelection != null)
            {
                ShowWifiPassword();
            }
            else if (wifiRadioState != RadioState.Off && wifiRadioState != RadioState.Disabled)
            {
                var toolbar = Columns(-1, 34);
                toolbar.Margin = new Thickness(5, 10, 0, 1);
                var caption = Text(wifiJoining ? "Connecting…" : wifiScan != null ? "Looking for networks…" : "Nearby networks", 12, Soft, FontWeights.Medium);
                caption.VerticalAlignment = VerticalAlignment.Center;
                Place(toolbar, caption, 0);
                if (wifiScan == null && !wifiJoining)
                    Place(toolbar, Button(Icon("\uE72C", White, 14), "Refresh nearby networks", Surface, Edge, 30, 32,
                        async () => await FindWifi()), 1);
                body.Children.Add(toolbar);

                if (nearbyWifi.Length > 0)
                {
                    var rows = new StackPanel();
                    foreach (var network in nearbyWifi)
                    {
                        string state = network.Connected ? "Connected" : !network.CanJoin ? "Requires a Windows profile" :
                            !String.IsNullOrEmpty(network.Profile) ? "Saved network" : network.Secured ? "Password required" : "Open network";
                        string glyph = network.Signal >= 70 ? "\uE701" : network.Signal >= 35 ? "\uE873" : "\uE872";
                        string action = !network.Connected && network.CanJoin && !wifiJoining ? "Join" : null;
                        rows.Children.Add(DeviceRow(network.Name, state, network.Connected, action,
                            action == null ? (Action)null : async () => await ChooseWifi(network), glyph, true));
                    }
                    body.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 260,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
                }
                else if (wifiScan == null && !wifiJoining && wifiMessage == null)
                    WifiStatus("No nearby Wi-Fi networks found.");
            }
            else WifiStatus(wifiRadioState == RadioState.Disabled ? "Wi-Fi is disabled by Windows." : "Wi-Fi is off.");
            if (wifiMessage != null) WifiStatus(wifiMessage);
            Footer();
        }

        void WifiStatus(string message)
        {
            var status = Text(message, 12, Soft, FontWeights.Medium);
            status.TextWrapping = TextWrapping.Wrap;
            status.Margin = new Thickness(4, 10, 4, 0);
            body.Children.Add(status);
        }

        async Task ChooseWifi(WifiNetwork network)
        {
            if (wifiJoining || togglingWifi) return;
            StopWifiScan();
            wifiMessage = null;
            if (!network.NeedsPassword)
            {
                await JoinWifi(network, null);
                return;
            }
            wifiSelection = network;
            ShowWifi();
        }

        void ShowWifiPassword()
        {
            var selected = wifiSelection;
            if (wifiJoining)
            {
                WifiStatus("Connecting…");
                return;
            }
            WifiStatus("Enter the network password");
            var password = new PasswordBox
            {
                Background = Brush(Surface), BorderBrush = Brush(Edge), Foreground = Brush(White),
                Padding = new Thickness(10, 7, 10, 5), Height = 38, MaxLength = 64,
                Margin = new Thickness(0, 7, 0, 0)
            };
            wifiPassword = password;
            AutomationProperties.SetName(password, "Wi-Fi password");
            body.Children.Add(password);
            Func<Task> submit = async () =>
            {
                if (wifiJoining || wifiPassword != password) return;
                string secret = password.Password;
                password.Clear();
                await JoinWifi(selected, secret);
            };
            password.KeyDown += async (s, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                await submit();
            };
            var join = Button(Text("Join network", 12, White, FontWeights.SemiBold), "Join " + selected.Name,
                "#62648FCE", Edge, 34, Double.NaN, async () => await submit());
            join.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(join);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (wifiPassword == password && IsVisible && !collapsed) password.Focus();
            }));
        }

        async Task JoinWifi(WifiNetwork network, string password)
        {
            int visit = wifiPageVisit;
            wifiJoining = true;
            wifiMessage = null;
            wifiPassword = null;
            ShowWifi();
            try
            {
                if (await Task.Run(() => WifiNetworks.Join(network, password)))
                {
                    if (visit == wifiPageVisit) wifiSelection = null;
                    await ReadMedia();
                }
                else if (visit == wifiPageVisit)
                {
                    var retry = network.WithoutSavedProfile();
                    if (!String.IsNullOrEmpty(network.Profile) && retry.NeedsPassword)
                    {
                        wifiSelection = retry;
                        wifiMessage = "The saved profile didn't connect. Enter the password to try again.";
                    }
                    else
                        wifiMessage = "Windows did not connect. Check the password or signal and try again.";
                }
            }
            catch (ArgumentException) { if (visit == wifiPageVisit) wifiMessage = "Enter a valid Wi-Fi password and try again."; }
            catch (Win32Exception error) { if (visit == wifiPageVisit) wifiMessage = WifiError(error); }
            catch (Exception) { if (visit == wifiPageVisit) wifiMessage = "Halo couldn't join that network."; }
            finally
            {
                password = null;
                wifiJoining = false;
            }
            if (closed || page != "wifi") return;
            if (wifiSelection == null && wifiMessage == null) await FindWifi(false);
            else ShowWifi();
        }

        async Task ToggleWifi()
        {
            if (togglingWifi || wifiJoining) return;
            StopWifiScan();
            int visit = wifiPageVisit;
            togglingWifi = true;
            if (page == "wifi") ShowWifi();
            else UpdateMedia();
            try
            {
                var radio = await ReadWifiRadio();
                if (radio == null || await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed ||
                    await radio.SetStateAsync(radio.State == RadioState.On ? RadioState.Off : RadioState.On) != RadioAccessStatus.Allowed)
                    throw new InvalidOperationException();
                wifiRadioState = radio.State;
                if (wifiRadioState == RadioState.Off) wifiName = null;
                await ReadMedia();
                if (!closed && page == "wifi") await FindWifi();
            }
            catch (Exception)
            {
                if (!closed && !collapsed && visit == wifiPageVisit)
                {
                    if (page == "wifi") wifiMessage = "Windows couldn't change Wi-Fi.";
                    else if (page == "main") ShowNotice("Windows couldn't change Wi-Fi.");
                }
            }
            finally
            {
                togglingWifi = false;
                if (!closed && page == "wifi") ShowWifi();
                else if (!closed && page == "main") UpdateMedia();
            }
        }

        async Task TestWifiPanel(string path)
        {
            var secured = new WifiNetwork
            {
                Name = "Workshop Wi-Fi", Ssid = Encoding.UTF8.GetBytes("Workshop Wi-Fi"),
                Authentication = 7, Cipher = 4, Connectable = true, Secured = true, Signal = 75
            };
            var profile = new XmlDocument();
            const string samplePassword = "fixture<&>password";
            profile.LoadXml(WifiNetworks.ProfileXml(secured, samplePassword));
            var namespaces = new XmlNamespaceManager(profile.NameTable);
            namespaces.AddNamespace("w", "http://www.microsoft.com/networking/WLAN/profile/v1");
            var key = profile.SelectSingleNode("/w:WLANProfile/w:MSM/w:security/w:sharedKey/w:keyMaterial", namespaces);
            var ssid = profile.SelectSingleNode("/w:WLANProfile/w:SSIDConfig/w:SSID/w:hex", namespaces);
            if (key == null || key.InnerText != samplePassword || ssid == null ||
                ssid.InnerText != BitConverter.ToString(secured.Ssid).Replace("-", ""))
                throw new InvalidOperationException("Wi-Fi profile serialization lost the password or SSID.");
            var open = new WifiNetwork
            {
                Name = "Guest Wi-Fi", Ssid = Encoding.UTF8.GetBytes("Guest Wi-Fi"), Connectable = true, Signal = 60
            };
            var saved = new WifiNetwork
            {
                Name = "Home Wi-Fi", Ssid = Encoding.UTF8.GetBytes("Home Wi-Fi"), Profile = "Home Wi-Fi",
                Connected = true, Connectable = true, Secured = true, Signal = 95
            };
            OpenPage("main");
            var connections = (StackPanel)((Grid)body.Children[0]).Children[0];
            foreach (var tile in connections.Children.OfType<Border>())
                foreach (var control in ((Grid)tile.Child).Children.OfType<Button>())
                    if (control.FocusVisualStyle == null || control.Template.Triggers.OfType<Trigger>()
                        .Any(trigger => trigger.Property == ButtonBase.IsPressedProperty || trigger.Property == IsKeyboardFocusedProperty))
                        throw new InvalidOperationException("Connection tiles must only show focus feedback for keyboard navigation.");
            var wifiControls = (Grid)((Border)connections.Children[0]).Child;
            var detailsButton = (Button)wifiControls.Children[1];
            if (wifiControls.Children[0] != wifiRadioButton ||
                AutomationProperties.GetName(detailsButton) != "Wi-Fi details")
                throw new InvalidOperationException("The Wi-Fi toggle and details are not separate controls.");
            detailsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            if (page != "wifi") throw new InvalidOperationException("The Wi-Fi details button did not open the picker.");
            nearbyWifi = new[] { saved, secured, open };
            hasWifiRadio = true;
            wifiRadioState = RadioState.On;
            ShowWifi();
            await Task.Delay(90);
            Snapshot(Path.Combine(path, "wifi.png"));
            await ChooseWifi(secured);
            if (wifiPassword == null) throw new InvalidOperationException("Wi-Fi did not open its inline password editor.");
            wifiPassword.Password = samplePassword;
            var input = wifiPassword;
            SetCollapsed(true);
            SetCollapsed(false);
            if (page != "main" || wifiPassword != null || input.Password.Length != 0 || wifiSelection != null)
                throw new InvalidOperationException("Halo retained the network page or its password after reopening.");
        }
    }
}
