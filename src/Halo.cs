using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Threading;
using Windows.Devices.Radios;
using Windows.Media.Control;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Halo
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);
            if (args.Length == 2 && args[0] == "--corner-test")
            {
                var testApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                testApp.Startup += async (s, e) =>
                {
                    try
                    {
                        var widget = new Widget(true, null, null, null, cornerTest: true);
                        widget.Show();
                        int displays = await widget.TestCorner();
                        widget.Close();
                        File.WriteAllText(args[1], "PASS: four-display geometry and live hover, placement, click-away, and idle timers on " + displays + " connected display(s).");
                        testApp.Shutdown();
                    }
                    catch (Exception error)
                    {
                        File.WriteAllText(args[1], error.ToString());
                        testApp.Shutdown(1);
                    }
                };
                return testApp.Run();
            }
            if (args.Length == 2 && args[0] == "--test-studio-call")
            {
                var testApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                testApp.Startup += async (s, e) =>
                {
                    Widget testWidget = null;
                    try
                    {
                        testWidget = new Widget(false, null, null, null, keepVisibleForTest: true);
                        testWidget.Show();
                        await testWidget.TestStudioCall();
                        File.WriteAllText(args[1], "The real camera fed Halo Camera. The feed continued after collapsing the widget.");
                        testApp.Shutdown();
                    }
                    catch (Exception error)
                    {
                        File.WriteAllText(args[1], error.ToString());
                        testApp.Shutdown(1);
                    }
                    finally { if (testWidget != null) testWidget.Close(); }
                };
                return testApp.Run();
            }
            if (args.Length == 2 && args[0] == "--test-registered-camera")
            {
                var testApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                testApp.Startup += async (s, e) =>
                {
                    try
                    {
                        await VirtualCamera.TestRegisteredCamera();
                        File.WriteAllText(args[1], "A separate camera client opened Halo Camera and received the synthetic test image.");
                        testApp.Shutdown();
                    }
                    catch (Exception error)
                    {
                        File.WriteAllText(args[1], error.ToString());
                        testApp.Shutdown(1);
                    }
                };
                return testApp.Run();
            }
            if (args.Length == 2 && args[0] == "--studio-live-test")
            {
                var testApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                testApp.Startup += async (s, e) =>
                {
                    try
                    {
                        string report = await StudioCamera.TestLiveChanges();
                        var widget = new Widget(false, null, null, null, keepVisibleForTest: true);
                        widget.Show();
                        await widget.TestStudioPage();
                        widget.Close();
                        File.WriteAllText(args[1], report + "\nHalo rendered the preview and released the camera on collapse.");
                        testApp.Shutdown();
                    }
                    catch (Exception error)
                    {
                        File.WriteAllText(args[1], error.ToString());
                        testApp.Shutdown(1);
                    }
                };
                return testApp.Run();
            }
            if (args.Length == 2 && args[0] == "--register-startup")
            {
                try { File.WriteAllText(args[1], StartupRegistration.Configure(true)); return 0; }
                catch (Exception error) { File.WriteAllText(args[1], error.Message); return 1; }
            }
            bool nativeSmoke = args.Length == 2 && args[0] == "--native-smoke";
            bool smoke = args.Length == 2 && (args[0] == "--smoke" || nativeSmoke);
            bool probe = (args.Length == 2 || args.Length == 4 && args[2] == "--headset") && args[0] == "--probe";
            bool first;
            using (var instance = new Mutex(true, smoke || probe ? null : "Local\\HaloControlWidget", out first))
            {
                if (!first && !smoke && !probe) return 0;
                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                var widget = new Widget(args.Contains("--collapsed"), smoke ? args[1] : null,
                    probe ? args[1] : null, probe && args.Length == 4 ? args[3] : null, nativeSmoke);
                return app.Run(widget);
            }
        }
    }

    sealed partial class Widget : Window
    {
        const double Wide = 372;
        const double Mini = 36;
        const string Surface = "#1DDBE7FD";
        const string Edge = "#2CF1F5FF";
        const string White = "#F6F7FB";
        const string Soft = "#CFD7E4";
        const string Lilac = "#C5DCFF";
        const string Mint = "#B9E6CE";
        const string Blue = "#1464B6";
        const string GlyphFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
        readonly Bluetooth bluetooth;
        readonly DispatcherTimer systemTimer;
        readonly DispatcherTimer brightnessTimer;
        readonly DispatcherTimer volumeTimer;
        readonly DispatcherTimer presenceTimer;
        DesktopPresence presence;
        int hiddenDesktopTicks;
        readonly Border shell;
        readonly Grid header;
        readonly Border brand;
        readonly StackPanel body;
        readonly TextBlock name;
        readonly TextBlock hint;
        readonly Button collapse;
        readonly TextBlock notice;
        readonly ContextMenu menu;
        ClickAway clickAway;
        string page = "main";
        TextBlock bluetoothDetail, wifiDetail, batteryDetail, brightnessLabel, volumeLabel, volumeIcon;
        Border bluetoothDot;
        Slider brightness, volume;
        bool collapsed, refreshingMedia, brightnessWriting, brightnessPending, volumeWriting, volumePending, mediaReading, closed;
        int? brightnessValue;
        int? volumeValue;
        bool muted;
        string wifiName;
        string batteryText = "";
        double wideLeft, desiredTop, miniLeft;
        string rendered;
        readonly string smokePath;
        readonly Stopwatch firstFrame = Stopwatch.StartNew();
        readonly MenuItem startAtSignIn;
        bool glass;
        AudioRoute[] audioRoutes = new AudioRoute[0];
        Device soundDevice;
        string routeSignature, routeMessage;
        bool readingRoutes, routingAudio;
        bool togglingWifi;
        GlobalSystemMediaTransportControlsSessionManager mediaManager;
        Button previous, play, next;
        TextBlock trackName, trackDetail;
        Image mediaArt;
        TextBlock mediaGlyph;
        string artworkKey;
        bool updatingPlayback;

        const string SliderXaml = @"<ControlTemplate TargetType='Slider'
 xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <Grid Height='23' Background='Transparent'>
  <Border Height='5' Margin='6,0' Background='#43A7B4CC' CornerRadius='3'/>
  <Track x:Name='PART_Track'>
   <Track.DecreaseRepeatButton><RepeatButton Command='Slider.DecreaseLarge' Focusable='False'>
    <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Grid Background='Transparent'>
     <Border Height='5' Margin='6,0,-6,0' Background='#C8DBFB' CornerRadius='3'/></Grid>
    </ControlTemplate></RepeatButton.Template>
   </RepeatButton></Track.DecreaseRepeatButton>
   <Track.Thumb><Thumb Width='13' Height='13'><Thumb.Template><ControlTemplate TargetType='Thumb'>
    <Ellipse Fill='#F7F9FF' Stroke='#E8EFFF' StrokeThickness='1'/>
   </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
   <Track.IncreaseRepeatButton><RepeatButton Command='Slider.IncreaseLarge' Focusable='False'>
    <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template>
   </RepeatButton></Track.IncreaseRepeatButton>
  </Track>
 </Grid>
</ControlTemplate>";

        const string ButtonXaml = @"<ControlTemplate TargetType='Button'
 xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <Grid>
  <Border x:Name='Fill' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='13'/>
  <Border x:Name='Highlight' CornerRadius='13' IsHitTestVisible='False'/>
  <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/>
 </Grid>
 <ControlTemplate.Triggers>
  <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Highlight' Property='Background' Value='#29E1F1FF'/></Trigger>
  <Trigger Property='IsPressed' Value='True'><Setter TargetName='Highlight' Property='Background' Value='#46E1F1FF'/></Trigger>
  <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Highlight' Property='BorderBrush' Value='#EBF5FF'/><Setter TargetName='Highlight' Property='BorderThickness' Value='2'/></Trigger>
  <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>
 </ControlTemplate.Triggers>
</ControlTemplate>";
        readonly ControlTemplate buttons;
        readonly ControlTemplate sliders;

        public Widget(bool startCollapsed, string smoke, string probe, string testHeadset, bool nativeSmoke = false,
            bool keepVisibleForTest = false, bool cornerTest = false)
        {
            smokePath = smoke;
            cornerMode = smoke == null && probe == null && !keepVisibleForTest;
            if (cornerTest) cornerPointer = () => null;
            Title = "Halo Control";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = !cornerMode;
            if (cornerMode) Opacity = 0;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.Manual;
            UseLayoutRounding = true;
            FontFamily = new FontFamily("Segoe UI");
            buttons = (ControlTemplate)XamlReader.Parse(ButtonXaml);
            sliders = (ControlTemplate)XamlReader.Parse(SliderXaml);

            bluetooth = new Bluetooth(Dispatcher);
            bluetooth.Changed += UpdateBluetooth;
            systemTimer = Timer(2200, async () => await Task.WhenAll(ReadMedia(), ReadPlayback(), RefreshRoutes(), ReadQuickControls()));
            brightnessTimer = Timer(120, async () => { brightnessTimer.Stop(); await WriteBrightness(); });
            volumeTimer = Timer(45, async () => { volumeTimer.Stop(); await WriteVolume(); });
            presenceTimer = Timer(375, KeepOnDesktop);

            var root = new StackPanel();
            shell = Card(root, "#FF151A24", "#49F0F5FF", 22, 0);
            shell.Background = GlassTint(true);
            if (smoke != null && !nativeSmoke)
                shell.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 16, ShadowDepth = 4, Opacity = 0.65 };
            Content = shell;

            header = Columns(37, -1, 32);
            header.Margin = new Thickness(16, 14, 16, 12);
            header.Background = Brushes.Transparent;
            brand = new Border
            {
                Child = ControlGlyph(), Width = 28, Height = 28, Background = Brush("#3061A6FF"),
                CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Place(header, brand, 0);
            var headerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            name = Text("Control Center", 17, White, FontWeights.SemiBold);
            hint = Text("Desktop quick settings", 11.5, Soft, FontWeights.Normal);
            headerText.Children.Add(name);
            headerText.Children.Add(hint);
            Place(header, headerText, 1);
            collapse = Button(Icon("\uE70E", White, 12), "Collapse widget", "#26D5EAFF", Edge, 29, 32, () =>
            {
                if (cornerMode) DismissCorner();
                else SetCollapsed(!collapsed);
            });
            Place(header, collapse, 2);
            header.MouseLeftButtonDown += (s, e) =>
            {
                if (cornerMode || e.ButtonState != MouseButtonState.Pressed) return;
                if (e.ClickCount == 2) { SetCollapsed(!collapsed); return; }
                try { DragMove(); }
                catch (InvalidOperationException) { return; }
                if (collapsed) { miniLeft = Left; wideLeft = RightAligned(Left, Mini, Wide); }
                else { wideLeft = Left; miniLeft = RightAligned(Left, Wide, Mini); }
                desiredTop = Top;
                Fit();
            };
            root.Children.Add(header);
            body = new StackPanel { Margin = new Thickness(14, 0, 14, 11) };
            root.Children.Add(body);
            notice = Text("", 12, Lilac, FontWeights.Normal);
            notice.TextWrapping = TextWrapping.Wrap;
            notice.Margin = new Thickness(18, 0, 18, 12);
            notice.Visibility = Visibility.Collapsed;
            root.Children.Add(notice);
            menu = new ContextMenu();
            startAtSignIn = new MenuItem
            {
                Header = "Open at sign-in", IsCheckable = true
            };
            startAtSignIn.Click += async (s, e) =>
            {
                try
                {
                    bool enabled = startAtSignIn.IsChecked;
                    var mode = await Task.Run(() => StartupRegistration.Configure(enabled));
                    startAtSignIn.IsChecked = mode != "Off";
                }
                catch (Exception)
                {
                    startAtSignIn.IsChecked = !startAtSignIn.IsChecked;
                    ShowNotice("Couldn't change sign-in startup.");
                }
            };
            menu.Items.Add(startAtSignIn);
            menu.Opened += async (s, e) => startAtSignIn.IsChecked = await Task.Run(() => StartupRegistration.Mode()) != "Off";
            menu.Opened += (s, e) =>
            {
                var source = PresentationSource.FromVisual(menu) as HwndSource;
                if (clickAway != null && source != null) clickAway.MenuWindow = source.Handle;
            };
            menu.Closed += (s, e) => { if (clickAway != null) clickAway.MenuWindow = IntPtr.Zero; };
            MenuItem exit = new MenuItem { Header = "Exit Halo" };
            exit.Click += (s, e) => Close();
            menu.Items.Add(exit);
            ContextMenu = menu;
            KeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                if (page == "sound") OpenPage(soundDevice == null ? "main" : "bluetooth");
                else if (page != "main") OpenPage("main");
                else if (cornerMode) DismissCorner();
                else SetCollapsed(true);
                e.Handled = true;
            };

            Rect area = SystemParameters.WorkArea;
            wideLeft = area.Right - Wide - 12;
            miniLeft = area.Right - Mini - 12;
            desiredTop = area.Top + 18;
            if (nativeSmoke)
            {
                wideLeft = (area.Left + area.Right - Wide) / 2;
                miniLeft = RightAligned(wideLeft, Wide, Mini);
                desiredTop = area.Top + 110;
            }
            ShowMain();
            SetCollapsed(startCollapsed || nativeSmoke || cornerMode);
            SourceInitialized += (s, e) =>
            {
                if (smokePath != null && !nativeSmoke) return;
                var handle = new WindowInteropHelper(this).Handle;
                presence = new DesktopPresence(handle);
                clickAway = new ClickAway(handle, Dispatcher, CollapseFromOutside);
                if (!collapsed) clickAway.Start();
                RefreshGlass();
            };
            ContentRendered += async (s, e) =>
            {
                if (!firstFrame.IsRunning) return;
                firstFrame.Stop();
                Fit();
                if (cornerMode) EnableCorner();
                if (nativeSmoke) { await RunNativeSmoke(smokePath); return; }
                if (smokePath != null) { await RunSmoke(smokePath); return; }
                if (probe != null)
                {
                    var startup = bluetooth.Start();
                    var media = Task.WhenAll(ReadMedia(), ReadPlayback());
                    await Task.WhenAny(Task.WhenAll(startup, media), Task.Delay(5000));
                    await Task.Delay(1000);
                    int paired = bluetooth.Devices.Count();
                    bool scanning = false;
                    if (bluetooth.State == RadioState.On)
                    {
                        bluetooth.Find(true);
                        await Task.Delay(1100);
                        scanning = bluetooth.Discovering;
                        bluetooth.Find(false);
                    }
                    string routing;
                    try
                    {
                        var routes = await Task.Run(() => SystemControls.Routes(true));
                        routing = "\n" + String.Join("\n", bluetooth.Devices.Select(d =>
                        {
                            var matching = SystemControls.ForHeadset(routes, d.Container);
                            return d.Name + " | Link: " + d.Connected + " | Output: " + matching.Any(r => !r.Input && r.Active) +
                                " | Mic: " + matching.Any(r => r.Input && r.Active) + " | Reconnect support: " +
                                SystemControls.RequestHeadset(matching, true, true);
                        }));
                        if (testHeadset != null)
                        {
                            var device = bluetooth.Devices.Single(d => String.Equals(d.Name, testHeadset, StringComparison.OrdinalIgnoreCase));
                            Guid container = device.Container;
                            var matching = SystemControls.ForHeadset(routes, container);
                            bool accepted = await Task.Run(() => SystemControls.RequestHeadset(matching, true, false));
                            var wait = Stopwatch.StartNew();
                            bool outputReady = false, micReady = false;
                            while (accepted && wait.ElapsedMilliseconds < 8000 && !(outputReady && micReady))
                            {
                                var current = await Task.Run(() => SystemControls.ForHeadset(SystemControls.Routes(false), container));
                                outputReady = current.Any(r => !r.Input && r.Active);
                                micReady = current.Any(r => r.Input && r.Active);
                                if (!(outputReady && micReady)) await Task.Delay(250);
                            }
                            routing += "\n" + device.Name + " direct reconnect accepted: " + accepted +
                                " | Output ready: " + outputReady + " | Microphone ready: " + micReady;
                        }
                    }
                    catch (Exception e2) { routing = "\nAudio inspect error: " + e2; }
                    string desktopReport = presence == null ? "Unavailable" : await presence.TestFollowDesktop();
                    string quickReport = await ProbeQuickControls();
                    File.WriteAllText(probe, "Bluetooth ready: " + bluetooth.Ready + "\nBluetooth state: " + bluetooth.State +
                        "\nPaired Bluetooth devices: " + paired + "\nDiscovery started: " + scanning +
                        "\nBluetooth message: " + bluetooth.Message +
                        "\nBluetooth error: " + bluetooth.StartupError +
                        "\nAudio endpoint: " + volumeValue.HasValue + "\nBrightness endpoint: " + brightnessValue.HasValue +
                        "\nMedia manager: " + (mediaManager != null) + "\nTransparency: " + glass +
                        "\nTool window: " + (presence != null && presence.IsToolWindow) +
                        "\nVirtual desktop: " + desktopReport +
                        "\nFirst frame ms: " + firstFrame.ElapsedMilliseconds + routing + quickReport);
                    Close();
                    return;
                }
                if (!cornerMode)
                {
                    systemTimer.Start();
                    presenceTimer.Start();
                    ReadOpenedPage();
                }
                await bluetooth.Start();
            };
            if (smoke == null && probe == null)
            {
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                SystemEvents.SessionSwitch += OnSessionSwitch;
            }
            SizeChanged += (s, e) => { if (IsLoaded) Fit(); };
            if (cornerMode)
                DpiChanged += (s, e) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Fit));
            Deactivated += (s, e) =>
            {
                if (clickAway != null && !clickAway.Active && !menu.IsOpen) CollapseFromOutside();
            };
            Closed += (s, e) =>
            {
                closed = true;
                systemTimer.Stop();
                brightnessTimer.Stop();
                volumeTimer.Stop();
                presenceTimer.Stop();
                if (cornerTimer != null)
                {
                    cornerTimer.Stop();
                    SystemEvents.DisplaySettingsChanged -= OnCornerDisplayChange;
                }
                if (presence != null) presence.Dispose();
                if (clickAway != null) clickAway.Dispose();
                bluetooth.Dispose();
                StopStudioPreview();
                if (smoke == null && probe == null)
                {
                    SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                    SystemEvents.SessionSwitch -= OnSessionSwitch;
                }
            };
        }

        void OnSessionSwitch(object sender, SessionSwitchEventArgs args)
        {
            if (args.Reason != SessionSwitchReason.SessionLock && args.Reason != SessionSwitchReason.SessionUnlock) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (closed) return;
                cornerPaused = args.Reason == SessionSwitchReason.SessionLock;
                if (cornerTimer != null)
                {
                    ResetCornerHover();
                    if (cornerPaused) cornerTimer.Stop();
                    else cornerTimer.Start();
                }
                if (!cornerPaused) return;
                if (studioPreview != null || studioStarting) StopStudioPreview();
                if (cornerMode) DismissCorner();
                else if (page == "studio") SetCollapsed(true);
            }));
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                if (closed) return;
                Fit();
                if (presence != null && IsVisible) presence.FollowDesktop();
                bluetooth.Refresh();
                await Task.WhenAll(ReadMedia(), ReadPlayback(), RefreshRoutes(), ReadQuickControls());
            }));
        }

        void KeepOnDesktop()
        {
            if (presence == null || closed || !IsVisible) return;
            presence.FollowDesktop();
            if (!presence.HiddenByDesktop) { hiddenDesktopTicks = 0; return; }
            if (cornerMode) { DismissCorner(); return; }
            if (++hiddenDesktopTicks < 4) return;
            // A shell restart or virtual desktop transition can leave an old tool HWND cloaked.
            // Create the replacement first so the resident process and widget position stay intact.
            hiddenDesktopTicks = 0;
            var next = new Widget(collapsed, null, null, null)
            {
                wideLeft = wideLeft, miniLeft = miniLeft, desiredTop = desiredTop, Topmost = Topmost
            };
            next.Fit();
            next.Show();
            Application.Current.MainWindow = next;
            Close();
        }

        static Brush GlassTint(bool opaque)
        {
            return new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Parse(opaque ? "#FF292D35" : "#BD202631"), 0),
                new GradientStop(Parse(opaque ? "#FF181B22" : "#D01B2029"), 0.58),
                new GradientStop(Parse(opaque ? "#FF20252E" : "#CC1B2027"), 1)
            }, 56);
        }

        void RefreshGlass()
        {
            bool enabled = DesktopGlass.IsEnabled();
            if (glass == enabled) return;
            glass = enabled;
            shell.Background = GlassTint(!glass);
        }

        static double RightAligned(double left, double before, double after) { return left + before - after; }

        void Fit()
        {
            if (closed) return;
            var handle = new WindowInteropHelper(this).Handle;
            if (cornerMode)
            {
                FitToCornerMonitor(handle);
                return;
            }
            Rect area = SystemParameters.WorkArea;
            var source = PresentationSource.FromVisual(this);
            if (handle != IntPtr.Zero && source != null && source.CompositionTarget != null)
            {
                var screen = Forms.Screen.FromHandle(handle).WorkingArea;
                var transform = source.CompositionTarget.TransformFromDevice;
                area = new Rect(transform.Transform(new Point(screen.Left, screen.Top)),
                    transform.Transform(new Point(screen.Right, screen.Bottom)));
            }
            double left = collapsed ? miniLeft : wideLeft;
            Left = Math.Max(area.Left, Math.Min(left, area.Right - Width));
            Top = Math.Max(area.Top, Math.Min(desiredTop, area.Bottom - ActualHeight));
        }

        void SetCollapsed(bool value)
        {
            collapsed = value;
            studioPreviewVisible = !value && page == "studio" && !chooseStudioCamera && studioPreview != null && studioImage != null;
            if (clickAway != null)
            {
                if (value) clickAway.Dispose();
                else clickAway.Start();
            }
            Width = value ? Mini : Wide;
            body.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            hint.Visibility = Visibility.Collapsed;
            name.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            brand.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            header.Margin = value ? new Thickness(3, 2, 3, 2) : new Thickness(16, 14, 16, 12);
            shell.CornerRadius = new CornerRadius(value ? 16 : 22);
            header.ColumnDefinitions[0].Width = new GridLength(value ? 0 : 37);
            header.ColumnDefinitions[2].Width = new GridLength(value ? 0 : 32);
            Grid.SetColumn(collapse, value ? 1 : 2);
            collapse.Width = value ? Mini - 8 : 32;
            collapse.Height = value ? 28 : 29;
            collapse.BorderThickness = new Thickness(value ? 0 : 1);
            collapse.Background = Brush(value ? null : "#26D5EAFF");
            collapse.Content = value ? (object)ControlGlyph() : Icon("\uE70E", White, 12);
            collapse.ToolTip = value ? "Expand widget" : cornerMode ? "Hide widget" : "Collapse widget";
            AutomationProperties.SetName(collapse, (string)collapse.ToolTip);
            UpdateCameraIndicator();
            if (value)
            {
                bluetooth.Find(false);
                if (page == "studio")
                {
                    if (virtualCamera == null) StopStudioPreview();
                    ShowStudio();
                }
                notice.Visibility = Visibility.Collapsed;
            }
            if (IsLoaded)
            {
                Fit();
                if (!value && smokePath == null) ReadOpenedPage();
            }
        }

        void CollapseFromOutside()
        {
            if (closed || collapsed) return;
            if (cornerMode) { DismissCorner(); return; }
            if (menu.IsOpen) menu.IsOpen = false;
            SetCollapsed(true);
        }

        async void ReadOpenedPage()
        {
            if (closed || collapsed) return;
            await Task.WhenAll(ReadMedia(), ReadPlayback(), RefreshRoutes(), ReadQuickControls());
        }

        static Grid ControlGlyph()
        {
            var grid = new Grid { Width = 19, Height = 16 };
            for (int index = 0; index < 2; index++)
            {
                double y = index * 7;
                grid.Children.Add(new Border
                {
                    Background = Brush("#74E2F2FF"), CornerRadius = new CornerRadius(3.5),
                    Width = 18, Height = 6, Margin = new Thickness(0, y + 1, 0, 0),
                    VerticalAlignment = VerticalAlignment.Top
                });
                grid.Children.Add(new Ellipse
                {
                    Fill = Brush(White), Width = 6, Height = 6,
                    Margin = new Thickness(index == 0 ? 1 : 11, y + 1, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
                });
            }
            return grid;
        }

        void OpenPage(string destination)
        {
            if (page == "studio" && destination != "studio" && virtualCamera == null) StopStudioPreview();
            if (destination != "studio") studioPreviewVisible = false;
            page = destination;
            notice.Visibility = Visibility.Collapsed;
            if (destination == "bluetooth")
            {
                soundDevice = null;
                ShowBluetooth();
                if (smokePath == null) ReadOpenedPage();
            }
            else if (destination == "sound")
            {
                ShowSound();
                if (smokePath == null) ReadOpenedPage();
            }
            else if (destination == "wifi") ShowWifi();
            else if (destination == "accessibility") ShowAccessibility();
            else if (destination == "studio")
            {
                ShowStudio();
                FindStudioCameras();
            }
            else
            {
                soundDevice = null;
                bluetooth.Find(false);
                ShowMain();
            }
        }

        void ShowMain()
        {
            body.Children.Clear();
            hint.Visibility = Visibility.Collapsed;
            var top = Columns(-1, 9, -1);
            var wifi = Shortcut("\uE701", "Wi-Fi", "Network", () => OpenPage("wifi"), out wifiDetail);
            var bt = Shortcut("\uE702", "Bluetooth", "Checking adapter…", () => OpenPage("bluetooth"), out bluetoothDetail);
            Place(top, wifi, 0);
            Place(top, bt, 2);
            body.Children.Add(top);

            TextBlock displayIcon;
            AddRange("Display", "Brightness", "\uE706", () => Launch("display"), out brightness, out brightnessLabel, out displayIcon);
            AddRange("Sound", "Volume", "\uE767", async () =>
            {
                try { await Task.Run((Action)SystemControls.ToggleMute); await ReadMedia(); }
                catch (Exception) { ShowNotice("No audio output is available."); }
            }, out volume, out volumeLabel, out volumeIcon);

            body.Children.Add(PlaybackCard());
            var shortcuts = Columns(-1, -1, -1, -1);
            shortcuts.Margin = new Thickness(3, 1, 3, 1);
            airplaneControl = Utility("\uE709", "Airplane", Soft, async () => await ToggleQuickControl(true));
            nightControl = Utility("\uE708", "Night light", Soft, async () => await ToggleQuickControl(false));
            Place(shortcuts, airplaneControl, 0);
            Place(shortcuts, nightControl, 1);
            Place(shortcuts, Utility("\uE776", "Accessibility", Soft, () => OpenPage("accessibility")), 2);
            Place(shortcuts, Utility("\uE714", "Studio effects", Soft, () => OpenPage("studio")), 3);
            body.Children.Add(Card(shortcuts, "#0CE4EFFF", Edge, 15, 9));
            brightness.ValueChanged += (s, e) =>
            {
                if (refreshingMedia || !brightnessValue.HasValue) return;
                brightnessValue = (int)Math.Round(brightness.Value);
                brightnessLabel.Text = brightnessValue + "%";
                brightnessTimer.Stop();
                brightnessTimer.Start();
            };
            volume.ValueChanged += (s, e) =>
            {
                if (refreshingMedia || !volumeValue.HasValue) return;
                volumeValue = (int)Math.Round(volume.Value);
                volumeLabel.Text = volumeValue + "%";
                volumeTimer.Stop();
                volumeTimer.Start();
            };

            Footer();
            UpdateBluetooth();
            UpdateMedia();
            UpdateQuickControls();
            if (IsLoaded && smokePath == null) ReadPlaybackSoon();
        }

        async void ReadPlaybackSoon() { await ReadPlayback(); }

        Button Shortcut(string glyph, string title, string subtitle, Action click, out TextBlock detail)
        {
            var row = Columns(42, -1, 12);
            bool bluetoothTile = title == "Bluetooth";
            var tint = IconBubble(glyph, bluetoothTile ? "#E7F3FF" : "#CFDEFA", bluetoothTile ? "#EF2D6FCB" : "#354D6EAA", 34);
            tint.CornerRadius = new CornerRadius(11);
            Place(row, tint, 0);
            var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            copy.Children.Add(Text(title, 13.5, White, FontWeights.SemiBold));
            detail = Text(subtitle, 11.5, Soft, FontWeights.Normal);
            detail.Margin = new Thickness(0, 1, 0, 0);
            copy.Children.Add(detail);
            Place(row, copy, 1);
            Place(row, Icon("\uE76C", Soft, 9), 2);
            var button = Button(row, title, Surface, Edge, 57, Double.NaN, click);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(9, 0, 9, 0);
            if (bluetoothTile)
            {
                button.Background = new LinearGradientBrush(Parse("#52416BAC"), Parse("#202D496C"), 22);
                button.BorderBrush = Brush("#6A739DD6");
            }
            return button;
        }

        void ShowWifi()
        {
            body.Children.Clear();
            hint.Text = "Network";
            hint.Visibility = Visibility.Collapsed;
            var heading = Columns(38, -1, 102);
            Place(heading, Button(Icon("\uE72B", Lilac, 14), "Back", Surface, Edge, 32, 32, () => OpenPage("main")), 0);
            var title = Text("Wi-Fi", 20, White, FontWeights.SemiBold);
            title.VerticalAlignment = VerticalAlignment.Center;
            Place(heading, title, 1);
            var toggle = Button(Text("Toggle Wi-Fi", 12, White, FontWeights.SemiBold), "Toggle Wi-Fi", "#4585B4E3", Edge, 32, 101,
                async () => await ToggleWifi());
            toggle.IsEnabled = !togglingWifi;
            Place(heading, toggle, 2);
            body.Children.Add(heading);
            var network = Text(wifiName ?? "No connected Wi-Fi network", 13, White, FontWeights.Medium);
            network.Margin = new Thickness(12);
            body.Children.Add(Card(network, Surface, Edge, 13, 9));
            var settings = Button(Text("Choose a network  ↗", 12, White, FontWeights.Medium), "Choose a Wi-Fi network",
                Surface, Edge, 34, Double.NaN, () => Launch("network-wifi"));
            settings.Margin = new Thickness(0, 7, 0, 0);
            body.Children.Add(settings);
            Footer();
        }

        async Task ToggleWifi()
        {
            if (togglingWifi) return;
            togglingWifi = true;
            ShowWifi();
            try
            {
                var radios = await Radio.GetRadiosAsync();
                var wifi = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
                if (wifi == null || await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed ||
                    await wifi.SetStateAsync(wifi.State == RadioState.On ? RadioState.Off : RadioState.On) != RadioAccessStatus.Allowed)
                    ShowNotice("Windows couldn't change Wi-Fi.");
                await ReadMedia();
            }
            catch (Exception) { ShowNotice("Wi-Fi controls are unavailable."); }
            finally
            {
                togglingWifi = false;
                if (page == "wifi" && !closed) ShowWifi();
            }
        }

        Border PlaybackCard()
        {
            var row = Columns(52, -1, 93);
            row.Margin = new Thickness(10, 9, 9, 9);
            var artwork = new Grid();
            mediaGlyph = Icon("\uE8D6", Lilac, 17);
            artwork.Children.Add(mediaGlyph);
            mediaArt = new Image
            {
                Stretch = Stretch.UniformToFill, Width = 42, Height = 42,
                Clip = new RectangleGeometry(new Rect(0, 0, 42, 42), 10, 10)
            };
            artwork.Children.Add(mediaArt);
            var cover = new Border { Width = 42, Height = 42, Background = Brush("#3A647AB0"), CornerRadius = new CornerRadius(10),
                HorizontalAlignment = HorizontalAlignment.Left, Child = artwork };
            Place(row, cover, 0);
            artworkKey = null;
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
            trackName = Text("Nothing playing", 13, White, FontWeights.SemiBold);
            titles.Children.Add(trackName);
            trackDetail = Text("Media playback", 11.5, Soft, FontWeights.Normal);
            trackDetail.Margin = new Thickness(0, 2, 0, 0);
            titles.Children.Add(trackDetail);
            Place(row, titles, 1);
            var buttons = Columns(29, 35, 29);
            previous = PlaybackButton("\uE892", "Previous track", s => s.TrySkipPreviousAsync().AsTask());
            play = PlaybackButton("\uE768", "Play or pause", s => s.TryTogglePlayPauseAsync().AsTask());
            next = PlaybackButton("\uE893", "Next track", s => s.TrySkipNextAsync().AsTask());
            Place(buttons, previous, 0);
            Place(buttons, play, 1);
            Place(buttons, next, 2);
            Place(row, buttons, 2);
            return Card(row, Surface, Edge, 15, 9);
        }

        Button PlaybackButton(string glyph, string title, Func<GlobalSystemMediaTransportControlsSession, Task<bool>> command)
        {
            var control = Button(Icon(glyph, White, 14), title, null, null, 27, Double.NaN, async () =>
            {
                try
                {
                    var session = mediaManager == null ? null : mediaManager.GetCurrentSession();
                    if (session != null && await command(session)) await ReadPlayback();
                }
                catch (Exception) { ShowNotice("Media controls are unavailable."); }
            });
            control.IsEnabled = false;
            return control;
        }

        async Task ReadPlayback()
        {
            if (closed || collapsed || page != "main" || updatingPlayback) return;
            updatingPlayback = true;
            try
            {
                if (mediaManager == null) mediaManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                var session = mediaManager == null ? null : mediaManager.GetCurrentSession();
                var info = session == null ? null : session.GetPlaybackInfo();
                var properties = session == null ? null : await session.TryGetMediaPropertiesAsync();
                if (closed || page != "main") return;
                trackName.Text = properties == null || String.IsNullOrWhiteSpace(properties.Title) ? "Nothing playing" : properties.Title;
                trackName.ToolTip = trackName.Text;
                trackDetail.Text = properties == null || String.IsNullOrWhiteSpace(properties.Artist) ? "Media playback" : properties.Artist;
                trackDetail.ToolTip = trackDetail.Text;
                previous.IsEnabled = info != null && info.Controls.IsPreviousEnabled;
                next.IsEnabled = info != null && info.Controls.IsNextEnabled;
                play.IsEnabled = info != null && info.Controls.IsPlayPauseToggleEnabled;
                play.Content = Icon(info != null && info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing ?
                    "\uE769" : "\uE768", White, 14);
                var key = session == null ? "" : session.SourceAppUserModelId + "|" + trackName.Text + "|" + trackDetail.Text;
                if (key != artworkKey)
                {
                    artworkKey = key;
                    mediaArt.Source = null;
                    mediaGlyph.Visibility = Visibility.Visible;
                    if (properties != null && properties.Thumbnail != null)
                    {
                        try
                        {
                            using (var image = await properties.Thumbnail.OpenReadAsync())
                            using (var stream = image.AsStreamForRead())
                            {
                                var picture = new BitmapImage();
                                picture.BeginInit();
                                picture.DecodePixelWidth = 96;
                                picture.CacheOption = BitmapCacheOption.OnLoad;
                                picture.StreamSource = stream;
                                picture.EndInit();
                                if (!closed && page == "main" && artworkKey == key)
                                {
                                    mediaArt.Source = picture;
                                    mediaGlyph.Visibility = Visibility.Collapsed;
                                }
                            }
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception)
            {
                previous.IsEnabled = play.IsEnabled = next.IsEnabled = false;
            }
            finally { updatingPlayback = false; }
        }

        Button Utility(string glyph, string title, string tint, Action click)
        {
            var stack = new StackPanel();
            stack.Children.Add(Icon(glyph, tint, 17));
            var label = Text(title, 11, White, FontWeights.Medium);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new Thickness(0, 5, 0, 0);
            stack.Children.Add(label);
            return Button(stack, title, null, null, 50, Double.NaN, click);
        }

        void AddRange(string title, string control, string glyph, Action click, out Slider slider, out TextBlock value, out TextBlock icon)
        {
            var stack = new StackPanel { Margin = new Thickness(10, 7, 10, 5) };
            var header = Columns(-1, 38);
            var label = Text(title, 12, White, FontWeights.SemiBold);
            label.Margin = new Thickness(5, 0, 0, 0);
            Place(header, label, 0);
            value = Text("—", 10.5, Soft, FontWeights.Medium);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            Place(header, value, 1);
            stack.Children.Add(header);
            var row = Columns(24, -1, 24);
            icon = Icon(glyph, White, 13);
            string action = control == "Volume" ? "Toggle mute" : "Open display settings";
            Place(row, Button(icon, action, null, null, 21, 22, click), 0);
            slider = new Slider { Minimum = 0, Maximum = 100, SmallChange = 2, LargeChange = 10, IsMoveToPointEnabled = true, Template = sliders };
            AutomationProperties.SetName(slider, control);
            Place(row, slider, 1);
            bool sound = control == "Volume";
            Place(row, Button(Icon(sound ? "\uE76C" : "\uE713", White, 12), sound ? "Output and microphone" : "Display settings",
                null, null, 21, 22, () =>
                {
                    if (sound) OpenSound(null);
                    else Launch("display");
                }), 2);
            stack.Children.Add(row);
            body.Children.Add(Card(stack, Surface, Edge, 15, 9));
        }

        void Footer()
        {
            var footer = Columns(-1, 33, 34);
            footer.Margin = new Thickness(5, 8, 0, 0);
            var status = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            bluetoothDot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Brush("#696B85"), Visibility = Visibility.Collapsed };
            status.Children.Add(bluetoothDot);
            var batteryIcon = Icon("\uE857", Soft, 14);
            batteryIcon.Margin = new Thickness(0, 0, 7, 0);
            status.Children.Add(batteryIcon);
            batteryDetail = Text(batteryText, 11, Soft, FontWeights.Medium);
            status.Children.Add(batteryDetail);
            Place(footer, status, 0);
            Place(footer, Button(Icon("\uE713", Soft, 15), "Windows settings", null, null, 30, 32, () => Launch("")), 1);
            Place(footer, Button(Icon("\uE712", Soft, 15), "Widget options", null, null, 30, 32, () =>
            {
                menu.PlacementTarget = footer;
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
            }), 2);
            body.Children.Add(footer);
        }

        void ShowBluetooth()
        {
            body.Children.Clear();
            hint.Text = "Bluetooth devices";
            hint.Visibility = Visibility.Collapsed;
            var nav = Columns(38, -1, 59);
            Place(nav, Button(Icon("\uE72B", Lilac, 14), "Back", Surface, Edge, 32, 32, () => OpenPage("main")), 0);
            var heading = Text("Bluetooth", 20, White, FontWeights.SemiBold);
            heading.VerticalAlignment = VerticalAlignment.Center;
            Place(nav, heading, 1);
            bool on = bluetooth.State == RadioState.On || smokePath != null;
            bool available = bluetooth.HasRadio && bluetooth.State != RadioState.Disabled;
            string radioLabel = !bluetooth.Ready && smokePath == null ? "…" : available || smokePath != null ? (on ? "On" : "Off") : "—";
            var toggle = Button(Text(radioLabel, 12, on ? "#163F66" : Soft, FontWeights.Bold),
                "Toggle Bluetooth", on ? Lilac : Surface, Edge, 31, 57, async () => await bluetooth.Toggle());
            toggle.IsEnabled = available && !bluetooth.Busy || smokePath != null;
            Place(nav, toggle, 2);
            body.Children.Add(nav);

            var actions = Columns(-1, 8, -1);
            actions.Margin = new Thickness(0, 13, 0, 13);
            var find = Button(Text(bluetooth.Discovering ? "Stop scan" : "+  Find devices", 12, Lilac, FontWeights.SemiBold),
                bluetooth.Discovering ? "Stop discovery" : "Find nearby devices", "#4585B4E3", Edge, 38, Double.NaN,
                () => bluetooth.Find(!bluetooth.Discovering));
            find.IsEnabled = on && !bluetooth.Busy;
            Place(actions, find, 0);
            Place(actions, Button(Text("Windows settings  ↗", 12, White, FontWeights.Medium),
                "Open Windows Bluetooth settings", Surface, Edge, 38, Double.NaN, () => Launch("bluetooth")), 2);
            body.Children.Add(actions);

            var connected = bluetooth.Devices.ToArray();
            string section = bluetooth.Discovering ? "DEVICES NEARBY AND PAIRED" : "PAIRED DEVICES";
            body.Children.Add(Text(section, 10, Soft, FontWeights.SemiBold));
            var listing = new StackPanel();
            if (smokePath != null)
            {
                listing.Children.Add(DeviceRow("Logi M196", "Connected", true, null, null));
                listing.Children.Add(DeviceRow("Studio Headphones", "Paired · Classic", false, "Open", () => Launch("bluetooth")));
                listing.Children.Add(DeviceRow("Travel Keyboard", "Paired · Bluetooth LE", false, "Connect", () => { }));
            }
            else if (connected.Length == 0 || !on && bluetooth.HasRadio)
            {
                string empty = !bluetooth.Ready ? "Checking for your Bluetooth adapter…" :
                    bluetooth.HasRadio && !on ? "Turn on Bluetooth to see your devices." :
                    !bluetooth.HasRadio ? "No Bluetooth adapter detected." :
                    bluetooth.Discovering ? "Looking for discoverable devices…" : "No paired devices yet.";
                var emptyText = Text(empty, 12, Soft, FontWeights.Normal);
                emptyText.Margin = new Thickness(13, 17, 13, 17);
                listing.Children.Add(Card(emptyText, Surface, Edge, 13, 7));
            }
            else
            {
                foreach (var device in connected)
                {
                    AudioRoute[] audio = SystemControls.ForHeadset(audioRoutes, device.Container);
                    string detail = device.Connected ? "Connected" : !device.Paired ? "Nearby" :
                        device.Le ? "Paired · Bluetooth LE" : "Paired · Classic";
                    Action action = null;
                    string label = null;
                    if (device.Paired && audio.Length > 0)
                    {
                        bool output = audio.Any(a => !a.Input && a.Active);
                        bool mic = audio.Any(a => a.Input && a.Active);
                        detail = (output ? "Output ready" : "Output unavailable") + (mic ? " · Mic ready" : "");
                        bool canConnect = !output && audio.Any(r => r.Bluetooth);
                        label = canConnect ? "Connect" : "Audio";
                        action = async () =>
                        {
                            OpenSound(device);
                            if (canConnect) await HeadsetAction(device, true);
                        };
                    }
                    else if (bluetooth.HasSession(device)) { label = "Release"; action = () => bluetooth.Release(device); }
                    else if (!device.Paired) { label = "Pair"; action = async () => await bluetooth.Pair(device); }
                    else if (!device.Connected && device.Le) { label = "Connect"; action = async () => await bluetooth.ConnectLe(device); }
                    else if (!device.Connected) { label = "Open"; action = () => Launch("bluetooth"); }
                    listing.Children.Add(DeviceRow(device.Name, detail, device.Connected, label, action));
                }
            }
            var scroll = new ScrollViewer { Content = listing, MaxHeight = 270, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            body.Children.Add(scroll);
            if (!String.IsNullOrEmpty(bluetooth.Message))
            {
                var message = Text(bluetooth.Message, 12, Lilac, FontWeights.Medium);
                message.Margin = new Thickness(2, 10, 2, 0);
                message.TextWrapping = TextWrapping.Wrap;
                body.Children.Add(message);
            }
            Footer();
            bluetoothDot.Background = Brush(on ? Mint : Soft);
        }

        Border DeviceRow(string title, string detail, bool connected, string label, Action action)
        {
            var row = Columns(40, -1, action == null ? 13 : 72);
            row.Margin = new Thickness(9, 7, 9, 7);
            Place(row, IconBubble("\uE702", connected ? "#1D5A43" : Blue, connected ? Mint : "#F2F8FF", 32), 0);
            var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            copy.Children.Add(Text(title, 13, White, FontWeights.SemiBold));
            copy.Children.Add(Text(detail, 11, connected ? Mint : Soft, FontWeights.Normal));
            Place(row, copy, 1);
            if (action != null)
            {
                var button = Button(Text(label, 11, Lilac, FontWeights.SemiBold), label + " " + title, "#387BA6D3", Edge, 29, 68, action);
                button.IsEnabled = !bluetooth.Busy;
                Place(row, button, 2);
            }
            else if (connected) Place(row, Icon("\uE73E", Mint, 11), 2);
            return Card(row, Surface, Edge, 13, 7);
        }

        void OpenSound(Device device)
        {
            routeMessage = null;
            soundDevice = device;
            OpenPage("sound");
        }

        void ShowSound()
        {
            body.Children.Clear();
            hint.Text = "Audio devices";
            hint.Visibility = Visibility.Collapsed;
            var heading = Columns(38, -1);
            Place(heading, Button(Icon("\uE72B", Lilac, 14), "Back", Surface, Edge, 32, 32,
                () => OpenPage(soundDevice == null ? "main" : "bluetooth")), 0);
            var title = Text(soundDevice == null ? "Sound" : soundDevice.Name, 19, White, FontWeights.SemiBold);
            title.VerticalAlignment = VerticalAlignment.Center;
            Place(heading, title, 1);
            body.Children.Add(heading);
            var matching = soundDevice == null ? audioRoutes : SystemControls.ForHeadset(audioRoutes, soundDevice.Container);
            if (soundDevice != null && matching.Any(r => r.Bluetooth))
            {
                Device device = soundDevice;
                var actions = Columns(-1, 7, -1);
                actions.Margin = new Thickness(0, 9, 0, 1);
                var connect = Button(Text("Connect audio", 12, White, FontWeights.SemiBold),
                    "Connect headset audio and select available output and microphone", "#4585B4E3", Edge, 35, Double.NaN,
                    async () => await HeadsetAction(device, true));
                connect.IsEnabled = !routingAudio;
                Place(actions, connect, 0);
                var disconnect = Button(Text("Disconnect", 12, White, FontWeights.Medium),
                    "Disconnect headset audio", Surface, Edge, 35, Double.NaN, async () => await HeadsetAction(device, false));
                disconnect.IsEnabled = !routingAudio && matching.Any(r => r.Active);
                Place(actions, disconnect, 2);
                body.Children.Add(actions);
            }
            var listing = new StackPanel();
            AddRouteList(listing, matching, false);
            AddRouteList(listing, matching, true);
            body.Children.Add(new ScrollViewer { Content = listing, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            if (!String.IsNullOrEmpty(routeMessage))
            {
                var message = Text(routeMessage, 12, Lilac, FontWeights.Medium);
                message.TextWrapping = TextWrapping.Wrap;
                message.Margin = new Thickness(3, 9, 3, 0);
                body.Children.Add(message);
            }
            Footer();
        }

        void AddRouteList(StackPanel list, AudioRoute[] routes, bool input)
        {
            var heading = Text(input ? "MICROPHONE" : "OUTPUT", 10.5, Soft, FontWeights.SemiBold);
            heading.Margin = new Thickness(2, 10, 0, 0);
            list.Children.Add(heading);
            var visible = routes.Where(r => r.Input == input && (soundDevice != null || r.Active || r.Bluetooth && r.State == 8))
                .OrderByDescending(r => r.IsDefault).ThenByDescending(r => r.Active)
                .ThenBy(r => r.State == 4).ThenBy(r => r.Name)
                .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToArray();
            if (visible.Length == 0)
            {
                var status = Text(input ? "Windows has no microphone available here." : "Windows has no output available here.", 12, Soft, FontWeights.Normal);
                status.Margin = new Thickness(11);
                list.Children.Add(Card(status, Surface, Edge, 13, 6));
                return;
            }
            foreach (var route in visible)
            {
                Action use = route.Active && !route.IsDefault && !routingAudio ? (Action)(async () => await SelectRoute(route)) : null;
                list.Children.Add(DeviceRow(route.Name, route.Status, route.IsDefault, "Use", use));
            }
        }

        async Task SelectRoute(AudioRoute route)
        {
            try
            {
                await Task.Run(() => SystemControls.UseRoute(route));
                await RefreshRoutes();
                await ReadMedia();
            }
            catch (Exception) { routeMessage = "Windows couldn't switch to that endpoint."; }
            if (page == "sound") ShowSound();
        }

        async Task RefreshRoutes()
        {
            if (closed || collapsed || readingRoutes || routingAudio ||
                (page != "sound" && page != "bluetooth")) return;
            readingRoutes = true;
            try
            {
                var routes = await Task.Run(() => SystemControls.Routes(true));
                if (!closed && !routingAudio) UpdateRoutes(routes);
            }
            catch (Exception)
            {
                if (page == "sound" && routeMessage == null)
                {
                    routeMessage = "Couldn't read Windows audio endpoints.";
                    ShowSound();
                }
            }
            finally { readingRoutes = false; }
        }

        void UpdateRoutes(AudioRoute[] routes)
        {
            audioRoutes = routes;
            string signature = String.Join("|", routes.Select(r => r.Id + ":" + r.State + ":" + r.IsDefault + ":" + r.Name + ":" + r.Filter));
            if (signature == routeSignature || closed) return;
            routeSignature = signature;
            if (page == "sound") ShowSound();
            else if (page == "bluetooth") ShowBluetooth();
        }

        async Task HeadsetAction(Device device, bool connect)
        {
            if (routingAudio || device.Container == Guid.Empty) return;
            routingAudio = true;
            routeMessage = connect ? "Waiting for Windows audio endpoints…" : "Disconnecting audio…";
            if (page == "sound") ShowSound();
            try
            {
                Guid container = device.Container;
                var known = SystemControls.ForHeadset(audioRoutes, container);
                bool needsMic = known.Any(r => r.Input);
                if (!await Task.Run(() => SystemControls.RequestHeadset(known, connect, false)))
                {
                    routeMessage = "This Windows audio driver rejected the request.";
                    return;
                }

                var elapsed = Stopwatch.StartNew();
                bool outputSelected = false, inputSelected = false, missingOutput = false;
                do
                {
                    var routes = await Task.Run(() => SystemControls.Routes(false));
                    var headset = SystemControls.ForHeadset(routes, container);
                    if (!connect && !headset.Any(r => r.Active))
                    {
                        routeMessage = "Headset audio disconnected.";
                        return;
                    }
                    if (connect)
                    {
                        var output = headset.FirstOrDefault(r => !r.Input && r.Active);
                        var input = headset.FirstOrDefault(r => r.Input && r.Active);
                        missingOutput = output == null;
                        if (output != null && !outputSelected)
                        {
                            await Task.Run(() => SystemControls.UseRoute(output));
                            outputSelected = true;
                            routeMessage = "Output ready. Waiting for the microphone…";
                            if (page == "sound" && soundDevice == device) ShowSound();
                        }
                        if (input != null && !inputSelected)
                        {
                            await Task.Run(() => SystemControls.UseRoute(input));
                            inputSelected = true;
                        }
                        if (outputSelected && inputSelected)
                        {
                            routeMessage = "Headset output and microphone are selected.";
                            return;
                        }
                        if (outputSelected && !needsMic && elapsed.ElapsedMilliseconds >= 2500)
                        {
                            routeMessage = "Output selected. Windows didn't expose a headset microphone.";
                            return;
                        }
                    }
                    await Task.Delay(250);
                } while (!closed && elapsed.ElapsedMilliseconds < 12000);
                routeMessage = !connect ? "Windows still reports an active endpoint." :
                    missingOutput ? "Windows didn't make the headset output available. Check the headset is awake and in range." :
                    "Output selected. Windows didn't make the microphone available.";
            }
            catch (Exception) { routeMessage = "The audio request couldn't be completed."; }
            finally
            {
                routingAudio = false;
                if (!closed && page == "sound") ShowSound();
                ReadOpenedPage();
            }
        }

        void UpdateBluetooth()
        {
            if (page == "bluetooth")
            {
                var signature = String.Join("\n", bluetooth.Devices.Select(d => d.Info.Id + "|" + d.Name + "|" + d.Paired + "|" + d.Connected + "|" + bluetooth.HasSession(d)))
                    + "|" + bluetooth.State + "|" + bluetooth.Busy + "|" + bluetooth.Discovering + "|" + bluetooth.Ready + "|" + bluetooth.Message;
                if (signature != rendered) { rendered = signature; ShowBluetooth(); }
                return;
            }
            if (page != "main") return;
            bool on = bluetooth.State == RadioState.On;
            var connected = bluetooth.Devices.Where(d => d.Connected).ToArray();
            bluetoothDetail.Text = smokePath != null ? "Logi M196" : !bluetooth.Ready ? "Checking adapter…" :
                !bluetooth.HasRadio ? "Adapter unavailable" : bluetooth.State == RadioState.Disabled ? "Disabled by Windows" :
                !on ? "Off" : connected.Length == 1 ? connected[0].Name :
                connected.Length > 1 ? connected.Length + " connected" : "On";
            bluetoothDot.Background = Brush(on || smokePath != null ? Mint : Soft);
        }

        async Task ReadMedia()
        {
            if (closed || mediaReading || collapsed) return;
            mediaReading = true;
            try
            {
                var audio = Task.Run(() =>
                {
                    try { bool m; int v = SystemControls.Volume(out m); return Tuple.Create((int?)v, m); }
                    catch (Exception) { return Tuple.Create((int?)null, false); }
                });
                var display = Task.Run(() => { try { return SystemControls.Brightness(); } catch (Exception) { return null; } });
                var network = Task.Run(() => { try { return SystemControls.Wifi(); } catch (Exception) { return null; } });
                var power = Forms.SystemInformation.PowerStatus;
                if ((power.BatteryChargeStatus & Forms.BatteryChargeStatus.NoSystemBattery) != 0)
                    batteryText = "AC power";
                else
                    batteryText = power.BatteryChargeStatus == Forms.BatteryChargeStatus.Unknown ? "Power status unavailable" :
                        Math.Round(power.BatteryLifePercent * 100) + "% battery" +
                        (power.PowerLineStatus == Forms.PowerLineStatus.Online ? " · Plugged in" : "");
                var audioResult = await audio;
                if (!volumeWriting && !volumeTimer.IsEnabled) { volumeValue = audioResult.Item1; muted = audioResult.Item2; }
                if (!brightnessWriting && !brightnessTimer.IsEnabled) brightnessValue = await display;
                string previousNetwork = wifiName;
                wifiName = await network;
                if (closed) return;
                if (page == "wifi" && previousNetwork != wifiName) ShowWifi();
                UpdateMedia();
            }
            finally { mediaReading = false; }
        }

        void UpdateMedia()
        {
            if (batteryDetail != null) batteryDetail.Text = batteryText;
            if (page != "main") return;
            refreshingMedia = true;
            wifiDetail.Text = wifiName ?? "Network settings";
            brightness.IsEnabled = brightnessValue.HasValue;
            brightness.ToolTip = brightnessValue.HasValue ? "Change built-in display brightness" : "Display brightness unavailable through Windows";
            brightness.Value = brightnessValue ?? 0;
            brightnessLabel.Text = brightnessValue.HasValue ? brightnessValue + "%" : "—";
            volume.IsEnabled = volumeValue.HasValue;
            volume.Value = volumeValue ?? 0;
            volumeLabel.Text = volumeValue.HasValue ? volumeValue + "%" : "—";
            volumeIcon.Text = muted ? "\uE74F" : "\uE767";
            refreshingMedia = false;
        }

        async Task WriteBrightness()
        {
            if (!brightnessValue.HasValue) return;
            if (brightnessWriting) { brightnessPending = true; return; }
            brightnessWriting = true;
            try
            {
                do
                {
                    brightnessPending = false;
                    int value = brightnessValue.Value;
                    await Task.Run(() => SystemControls.SetBrightness(value));
                } while (!closed && brightnessPending);
            }
            catch (Exception) { ShowNotice("This display couldn't change brightness."); }
            finally { brightnessWriting = false; }
        }

        async Task WriteVolume()
        {
            if (!volumeValue.HasValue) return;
            if (volumeWriting) { volumePending = true; return; }
            volumeWriting = true;
            try
            {
                do
                {
                    volumePending = false;
                    int value = volumeValue.Value;
                    await Task.Run(() => SystemControls.SetVolume(value));
                } while (!closed && volumePending);
            }
            catch (Exception) { ShowNotice("Couldn't change the current output volume."); }
            finally { volumeWriting = false; }
        }

        void Launch(string target)
        {
            try { SystemControls.Open(target); }
            catch (Exception) { ShowNotice("Couldn't open Windows Settings."); }
        }

        void ShowNotice(string text)
        {
            notice.Text = text;
            if (!collapsed) notice.Visibility = Visibility.Visible;
        }

        async Task RunSmoke(string path)
        {
            Directory.CreateDirectory(path);
            try
            {
                wifiName = "Home Wi-Fi";
                batteryText = "70% battery";
                brightnessValue = 76;
                volumeValue = 47;
                UpdateMedia();
                Snapshot(Path.Combine(path, "expanded.png"));
                if (!brightness.IsEnabled || volume.Value != 47 || Math.Abs(ActualWidth - Wide) > 1) throw new InvalidOperationException("Expanded state");
                OpenPage("bluetooth");
                await Task.Delay(100);
                Snapshot(Path.Combine(path, "bluetooth.png"));
                SetCollapsed(true);
                await Task.Delay(100);
                Snapshot(Path.Combine(path, "collapsed.png"));
                if (body.IsVisible || Math.Abs(ActualWidth - Mini) > 1) throw new InvalidOperationException("Collapsed state: " + ActualWidth);
                SetCollapsed(false);
                OpenPage("main");
                await Task.Delay(100);
                UpdateLayout();
                if (!body.IsVisible || volume.Value != 47) throw new InvalidOperationException("Restored state");
                OpenPage("accessibility");
                await Task.Delay(100);
                if (body.Children.Count != 11) throw new InvalidOperationException("Accessibility controls");
                Snapshot(Path.Combine(path, "accessibility.png"));
                OpenPage("studio");
                await Task.Delay(100);
                if (!body.Children.OfType<TextBlock>().Any(label => label.Text == "Select a camera to start its preview."))
                    throw new InvalidOperationException("Studio controls");
                Snapshot(Path.Combine(path, "studio.png"));
                ShowCameraTrayIcon();
                await TestCameraTrayStop();
                File.WriteAllText(Path.Combine(path, "result.txt"), "PASS");
                Close();
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(path, "result.txt"), error.ToString());
                Application.Current.Shutdown(1);
            }
        }

        async Task RunNativeSmoke(string path)
        {
            Directory.CreateDirectory(path);
            try
            {
                wifiName = "Home Wi-Fi";
                batteryText = "70% battery";
                brightnessValue = 76;
                volumeValue = 47;
                UpdateMedia();
                for (int cycle = 0; cycle < 3; cycle++)
                {
                    collapse.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    await Task.Delay(280);
                    if (!body.IsVisible || Math.Abs(ActualWidth - Wide) > 1)
                        throw new InvalidOperationException("Expanded layout");
                    double rightEdge = PointToScreen(new Point(ActualWidth, 0)).X;
                    CheckCompositedBody(Path.Combine(path, "expanded-" + (cycle + 1) + ".png"));
                    collapse.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    await Task.Delay(180);
                    if (body.IsVisible || Math.Abs(ActualWidth - Mini) > 1)
                        throw new InvalidOperationException("Collapsed layout");
                    var glyph = (FrameworkElement)collapse.Content;
                    double glyphCenter = glyph.TranslatePoint(new Point(glyph.ActualWidth / 2, 0), this).X;
                    if (Math.Abs(glyphCenter - ActualWidth / 2) > 0.5 ||
                        Math.Abs(PointToScreen(new Point(ActualWidth, 0)).X - rightEdge) > 1)
                        throw new InvalidOperationException("Collapsed alignment");
                }
                await TestGlassBackdrops(path);
                await TestClickAway();
                File.WriteAllText(Path.Combine(path, "result.txt"),
                    "PASS: native resize, light and dark glass backdrops, and click-away. Transparency: " + glass);
                Close();
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(path, "result.txt"), error.ToString());
                Application.Current.Shutdown(1);
            }
        }

        async Task TestGlassBackdrops(string path)
        {
            SetCollapsed(false);
            await Task.Delay(180);
            var backdrop = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = Left - 24, Top = Top - 24, Width = ActualWidth + 48, Height = ActualHeight + 48
            };
            try
            {
                backdrop.Background = new LinearGradientBrush(Parse("#FFF7F2"), Parse("#BDDDF7"), 25);
                backdrop.Show();
                var backdropHandle = new WindowInteropHelper(backdrop).Handle;
                var panelHandle = new WindowInteropHelper(this).Handle;
                const uint onlyChangeZOrder = 0x0013; // NOSIZE, NOMOVE, NOACTIVATE
                if (!SetWindowPos(backdropHandle, panelHandle, 0, 0, 0, 0, onlyChangeZOrder))
                    throw new InvalidOperationException("Could not place the test backdrop beneath Halo.");
                await Task.Delay(280);
                var light = CheckCompositedBody(Path.Combine(path, "glass-light.png"));
                backdrop.Background = new LinearGradientBrush(Parse("#161423"), Parse("#393452"), 25);
                await Task.Delay(280);
                var dark = CheckCompositedBody(Path.Combine(path, "glass-dark.png"));
                if (glass && light.R - dark.R < 12)
                    throw new InvalidOperationException("The translucent panel did not show the change in the backdrop.");
            }
            finally
            {
                backdrop.Close();
                SetCollapsed(true);
            }
        }

        async Task TestClickAway()
        {
            collapse.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(200);
            if (clickAway == null || !clickAway.Active) throw new InvalidOperationException("Click-away hook did not start.");
            var handle = new WindowInteropHelper(this).Handle;
            await ClickAwayProbe.Click(PointToScreen(new Point(ActualWidth / 2, ActualHeight - 4)), handle);
            if (collapsed) throw new InvalidOperationException("Click inside the panel collapsed it.");

            var item = new MenuItem { Header = "Click test" };
            bool menuClicked = false;
            item.Click += (s, e) => menuClicked = true;
            menu.Items.Add(item);
            menu.PlacementTarget = shell;
            menu.Placement = PlacementMode.Right;
            menu.IsOpen = true;
            await Task.Delay(150);
            var popup = PresentationSource.FromVisual(menu) as HwndSource;
            if (popup == null) throw new InvalidOperationException("Test menu did not open.");
            await ClickAwayProbe.Click(item.PointToScreen(new Point(item.ActualWidth / 2, item.ActualHeight / 2)), popup.Handle);
            if (!menuClicked || collapsed) throw new InvalidOperationException("Menu click didn't keep the panel open.");

            bool outsideClicked = false;
            var targetButton = new System.Windows.Controls.Button { Content = "Click test" };
            targetButton.Click += (s, e) => outsideClicked = true;
            var target = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, Width = 98, Height = 37, Content = targetButton,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = Left - 116, Top = Top + 50
            };
            try
            {
                target.Show();
                await Task.Delay(150);
                await ClickAwayProbe.Click(target.PointToScreen(new Point(49, 18)), new WindowInteropHelper(target).Handle);
                if (!collapsed || !outsideClicked || clickAway.Active)
                    throw new InvalidOperationException("Outside click didn't collapse the panel and reach its target.");
            }
            finally { target.Close(); }
        }

        Drawing.Color CheckCompositedBody(string path)
        {
            Point origin = PointToScreen(new Point(0, 0));
            Point end = PointToScreen(new Point(ActualWidth, ActualHeight));
            int width = (int)Math.Round(end.X - origin.X);
            int height = (int)Math.Round(end.Y - origin.Y);
            using (var pixels = new Drawing.Bitmap(width, height))
            {
                using (var graphics = Drawing.Graphics.FromImage(pixels))
                using (var desktop = Drawing.Graphics.FromHwnd(IntPtr.Zero))
                {
                    var target = graphics.GetHdc();
                    try
                    {
                        var source = desktop.GetHdc();
                        try
                        {
                            const uint copyLayeredWindows = 0x40CC0020; // SRCCOPY | CAPTUREBLT
                            if (!BitBlt(target, 0, 0, width, height, source, (int)origin.X, (int)origin.Y, copyLayeredWindows))
                                throw new InvalidOperationException("The composited panel could not be captured.");
                        }
                        finally { desktop.ReleaseHdc(source); }
                    }
                    finally { graphics.ReleaseHdc(target); }
                }
                pixels.Save(path, Drawing.Imaging.ImageFormat.Png);

                int upperControls = 0, lowerControls = 0;
                for (int y = height / 6; y < height - height / 12; y += 3)
                    for (int x = width / 13; x < width - width / 13; x += 3)
                    {
                        Drawing.Color color = pixels.GetPixel(x, y);
                        if (color.R < 165 || color.G < 175 || color.B < 187) continue;
                        if (y < height / 2) upperControls++;
                        else lowerControls++;
                    }
                if (upperControls < 30 || lowerControls < 30)
                    throw new InvalidOperationException("The composited body is clipped: " + upperControls + ", " + lowerControls);
                return pixels.GetPixel(width * 5 / 8, height / 16);
            }
        }

        [DllImport("gdi32.dll")]
        static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height,
            IntPtr source, int sourceX, int sourceY, uint operation);

        void Snapshot(string path)
        {
            UpdateLayout();
            var target = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth), (int)Math.Ceiling(ActualHeight), 96, 96, PixelFormats.Pbgra32);
            target.Render(this);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            using (var output = File.Create(path)) encoder.Save(output);
        }

        DispatcherTimer Timer(int interval, Action tick)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(interval) };
            timer.Tick += (s, e) => tick();
            return timer;
        }

        Button Button(object content, string title, string fill, string edge, double height, double width, Action click)
        {
            var button = new Button
            {
                Content = content, ToolTip = title, Template = buttons, Height = height, Width = width,
                Background = Brush(fill), BorderBrush = Brush(edge), BorderThickness = new Thickness(edge == null ? 0 : 1),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, title);
            button.Click += (s, e) => click();
            return button;
        }

        static Grid Columns(params int[] widths)
        {
            var grid = new Grid();
            foreach (int width in widths)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
            return grid;
        }

        static void Place(Grid grid, UIElement element, int column)
        {
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        static Border Card(UIElement child, string fill, string edge, int radius, int top)
        {
            return new Border
            {
                Child = child, Background = Brush(fill), BorderBrush = Brush(edge), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(radius), Margin = new Thickness(0, top, 0, 0)
            };
        }

        static Border IconBubble(string glyph, string tint, string fill, int diameter)
        {
            return new Border
            {
                Child = Icon(glyph, tint, 17), Width = diameter, Height = diameter, Background = Brush(fill),
                CornerRadius = new CornerRadius(diameter / 2.0), VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
        }

        static new TextBlock Icon(string glyph, string tint, double size)
        {
            var icon = Text(glyph, size, tint, FontWeights.Normal);
            icon.FontFamily = new FontFamily(GlyphFont);
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            return icon;
        }

        static TextBlock Text(string value, double size, string color, FontWeight weight)
        {
            return new TextBlock
            {
                Text = value, FontSize = size, Foreground = Brush(color), FontWeight = weight,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
        }

        static Color Parse(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }
        static Brush Brush(string hex) { return hex == null ? Brushes.Transparent : new SolidColorBrush(Parse(hex)); }
    }
}
