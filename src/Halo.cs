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
            if (args.Length == 2 && args[0] == "--wifi-probe")
            {
                try
                {
                    var networks = WifiNetworks.List(true, System.Threading.CancellationToken.None);
                    File.WriteAllText(args[1], "Nearby networks: " + networks.Length + "\nConnected profiles: " +
                        networks.Count(n => n.Connected) + "\nJoinable networks: " + networks.Count(n => n.CanJoin));
                    return 0;
                }
                catch (System.ComponentModel.Win32Exception error)
                {
                    File.WriteAllText(args[1], "Native Wi-Fi error: " + error.NativeErrorCode);
                    return 1;
                }
            }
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
        const string Surface = "#1AFFFFFF";
        const string Edge = "#22FFFFFF";
        const string White = "#F7F7F7";
        const string Soft = "#E5E5E5";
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
        readonly Border bodyHost;
        readonly Grid header;
        readonly StackPanel body;
        readonly Button collapse;
        readonly TextBlock notice;
        readonly ContextMenu menu;
        ClickAway clickAway;
        string page = "main";
        TextBlock bluetoothDetail, wifiDetail, brightnessLabel, volumeLabel, volumeIcon;
        Button wifiRadioButton, bluetoothRadioButton;
        Slider brightness, volume;
        bool collapsed, refreshingMedia, brightnessWriting, brightnessPending, volumeWriting, volumePending, mediaReading, closed;
        int? brightnessValue;
        int? volumeValue;
        bool muted;
        string wifiName;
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
 <Grid Height='25' Background='Transparent'>
  <Border x:Name='Trough' Height='6' Margin='8,0' Background='#46C6C6C6' CornerRadius='3'/>
  <Track x:Name='PART_Track'>
   <Track.DecreaseRepeatButton><RepeatButton Command='Slider.DecreaseLarge' Focusable='False'>
    <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Grid Background='Transparent'>
     <Border Height='6' Margin='8,0,-8,0' Background='#F2F4F7' CornerRadius='3'/></Grid>
    </ControlTemplate></RepeatButton.Template>
   </RepeatButton></Track.DecreaseRepeatButton>
   <Track.Thumb><Thumb Width='17' Height='17'><Thumb.Template><ControlTemplate TargetType='Thumb'>
    <Border x:Name='Knob' CornerRadius='10' BorderBrush='#D6FFFFFF' BorderThickness='1'>
     <Border.Background><LinearGradientBrush StartPoint='0,0' EndPoint='0,1'>
      <GradientStop Color='#FFFFFF' Offset='0'/><GradientStop Color='#CFD1D8' Offset='1'/>
     </LinearGradientBrush></Border.Background>
    </Border>
    <ControlTemplate.Triggers>
     <Trigger Property='IsDragging' Value='True'><Setter TargetName='Knob' Property='Background' Value='#E0EEFF'/></Trigger>
    </ControlTemplate.Triggers>
   </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
   <Track.IncreaseRepeatButton><RepeatButton Command='Slider.IncreaseLarge' Focusable='False'>
    <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template>
   </RepeatButton></Track.IncreaseRepeatButton>
  </Track>
 </Grid>
 <ControlTemplate.Triggers>
  <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter TargetName='Trough' Property='Background' Value='#718EAECE'/></Trigger>
  <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.48'/></Trigger>
 </ControlTemplate.Triggers>
</ControlTemplate>";

        const string PressFeedback = @"<Trigger Property='IsPressed' Value='True'><Setter TargetName='Highlight' Property='Background' Value='#43FFFFFF'/></Trigger>";
        const string ButtonXaml = @"<ControlTemplate TargetType='Button'
 xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <Grid>
  <Border x:Name='Fill' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='13'/>
  <Border x:Name='Highlight' CornerRadius='13' IsHitTestVisible='False'/>
  <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/>
 </Grid>
 <ControlTemplate.Triggers>
  " + PressFeedback + @"
  <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>
 </ControlTemplate.Triggers>
</ControlTemplate>";
        const string KeyboardFocusXaml = @"<Style TargetType='Control'
 xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
 <Setter Property='Template'>
  <Setter.Value>
   <ControlTemplate TargetType='Control'>
    <Rectangle Margin='2' RadiusX='7' RadiusY='7' Stroke='#E4FFFFFF'
               StrokeThickness='1.5' StrokeDashArray='2,2' IsHitTestVisible='False'/>
   </ControlTemplate>
  </Setter.Value>
 </Setter>
</Style>";
        const string ScrollbarXaml = @"<Style TargetType='ScrollBar'
 xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <Setter Property='Width' Value='7'/>
 <Setter Property='Template'>
  <Setter.Value>
   <ControlTemplate TargetType='ScrollBar'>
    <Grid Background='#12FFFFFF'>
     <Grid.Resources>
      <Style TargetType='RepeatButton'>
       <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'>
        <Border Background='Transparent'/>
       </ControlTemplate></Setter.Value></Setter>
      </Style>
     </Grid.Resources>
     <Track x:Name='PART_Track' Orientation='Vertical' IsDirectionReversed='True'>
      <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton>
      <Track.Thumb><Thumb MinHeight='22'><Thumb.Template><ControlTemplate TargetType='Thumb'>
       <Border Margin='2,1' Background='#79D9DFEB' CornerRadius='2'/>
      </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
      <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton>
     </Track>
    </Grid>
   </ControlTemplate>
  </Setter.Value>
 </Setter>
</Style>";
        static readonly string pillButtonXaml = ButtonXaml.Replace("CornerRadius='13'", "CornerRadius='24'");
        static readonly ControlTemplate pillButtons = (ControlTemplate)XamlReader.Parse(pillButtonXaml);
        static readonly ControlTemplate detailButtons = (ControlTemplate)XamlReader.Parse(ButtonXaml.Replace("CornerRadius='13'", "CornerRadius='7'"));
        static readonly ControlTemplate shortcutButtons = (ControlTemplate)XamlReader.Parse(pillButtonXaml.Replace(PressFeedback, ""));
        static readonly Style keyboardFocus = (Style)XamlReader.Parse(KeyboardFocusXaml);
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
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Resources.Add(typeof(ScrollBar), XamlReader.Parse(ScrollbarXaml));
            buttons = (ControlTemplate)XamlReader.Parse(ButtonXaml);
            sliders = (ControlTemplate)XamlReader.Parse(SliderXaml);

            bluetooth = new Bluetooth(Dispatcher);
            bluetooth.Changed += UpdateBluetooth;
            systemTimer = Timer(2200, async () => await Task.WhenAll(ReadMedia(), ReadPlayback(), RefreshRoutes(), ReadQuickControls()));
            brightnessTimer = Timer(120, async () => { brightnessTimer.Stop(); await WriteBrightness(); });
            volumeTimer = Timer(45, async () => { volumeTimer.Stop(); await WriteVolume(); });
            presenceTimer = Timer(375, KeepOnDesktop);

            var root = new StackPanel();
            Resources[WidgetSurfaceKey] = SolidWidget;
            Resources[DetailSurfaceKey] = SolidWidget;
            shell = new Border { Child = root };
            Content = shell;

            header = new Grid { Margin = new Thickness(3, 2, 3, 2) };
            collapse = Button(ControlGlyph(), "Expand widget", null, Edge, 28, Mini - 8,
                () => SetCollapsed(false));
            collapse.Template = pillButtons;
            header.Children.Add(collapse);
            root.Children.Add(header);
            body = new StackPanel();
            bodyHost = new Border { Child = body, Margin = new Thickness(14, 0, 14, 11), CornerRadius = new CornerRadius(24) };
            root.Children.Add(bodyHost);
            notice = Text("", 12, Lilac, FontWeights.Normal);
            notice.TextWrapping = TextWrapping.Wrap;
            notice.Margin = new Thickness(18, 0, 18, 12);
            notice.Padding = new Thickness(9, 4, 9, 4);
            notice.SetResourceReference(TextBlock.BackgroundProperty, WidgetSurfaceKey);
            notice.Visibility = Visibility.Collapsed;
            root.Children.Add(notice);
            menu = new ContextMenu { Background = Brush("#F6292929"), BorderBrush = PanelRim, Foreground = Brush(White) };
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
                DropBackdrop();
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
                LeaveWifiPage();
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

        static Brush Material(double angle, params string[] colors)
        {
            var stops = new GradientStopCollection();
            for (int i = 0; i < colors.Length; i++)
                stops.Add(new GradientStop(Parse(colors[i]), (double)i / (colors.Length - 1)));
            var brush = new LinearGradientBrush(stops, angle);
            brush.Freeze();
            return brush;
        }

        const string WidgetSurfaceKey = "Halo.WidgetSurface";
        const string DetailSurfaceKey = "Halo.DetailSurface";
        static readonly Brush SolidWidget = Material(59, "#FF454545", "#FF242424", "#FF323232");
        static readonly Brush GlassWidget = GlassFace();
        static readonly Brush DetailGlass = Material(59, "#E2252525", "#ED181818", "#E2202020");
        static readonly Brush PanelRim = Material(57, "#BEFFFFFF", "#43F5F5F5", "#28858585", "#66EAEAEA");
        static readonly Brush ModuleRim = Material(65, "#A0FFFFFF", "#3CFFFFFF", "#1ABABABA", "#54D3D3D3");
        static readonly Brush QuietFill = Material(72, "#22FFFFFF", "#11C5C5C5");

        static Brush GlassFace()
        {
            var bounds = new RectangleGeometry(new Rect(0, 0, 1, 1));
            var sheen = new RadialGradientBrush
            {
                Center = new Point(0.24, 0), GradientOrigin = new Point(0.24, 0),
                RadiusX = 0.75, RadiusY = 0.68,
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Parse("#3AFFFFFF"), 0),
                    new GradientStop(Parse("#1AFFFFFF"), 0.35),
                    new GradientStop(Parse("#00FFFFFF"), 1)
                }
            };
            var material = new DrawingGroup();
            material.Children.Add(new GeometryDrawing(
                Material(59, "#A5090909", "#BB101010", "#A80D0D0D"), null, bounds));
            material.Children.Add(new GeometryDrawing(sheen, null, bounds));
            var brush = new DrawingBrush(material);
            brush.Freeze();
            return brush;
        }

        void RefreshGlass()
        {
            bool enabled = DesktopGlass.IsEnabled();
            if (glass == enabled) return;
            glass = enabled;
            Resources[WidgetSurfaceKey] = glass ? GlassWidget : SolidWidget;
            Resources[DetailSurfaceKey] = glass ? DetailGlass : SolidWidget;
        }

        void UpdateDetailSurface()
        {
            bool detail = page != "main";
            bodyHost.Padding = detail ? new Thickness(11) : new Thickness(0);
            bodyHost.BorderThickness = detail ? new Thickness(1) : new Thickness(0);
            bodyHost.BorderBrush = detail ? ModuleRim : null;
            if (detail) bodyHost.SetResourceReference(Border.BackgroundProperty, DetailSurfaceKey);
            else bodyHost.ClearValue(Border.BackgroundProperty);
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
            if (value) DropBackdrop();
            studioPreviewVisible = !value && page == "studio" && !chooseStudioCamera && studioPreview != null && studioImage != null;
            if (clickAway != null)
            {
                if (value) clickAway.Dispose();
                else clickAway.Start();
            }
            Width = value ? Mini : Wide;
            bodyHost.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            header.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            collapse.BorderThickness = new Thickness(1);
            collapse.BorderBrush = ModuleRim;
            collapse.SetResourceReference(Control.BackgroundProperty, WidgetSurfaceKey);
            UpdateCameraIndicator();
            if (value)
            {
                bluetooth.Find(false);
                chooseStudioCamera = false;
                routeMessage = null;
                if (page != "main") OpenPage("main");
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
            var grid = new Grid { Width = 18, Height = 18 };
            grid.Children.Add(new Ellipse { Width = 15, Height = 15, StrokeThickness = 1.8, Stroke = PanelRim });
            grid.Children.Add(new Ellipse { Width = 7, Height = 7, StrokeThickness = 1.2, Stroke = Brush("#A2E4F2FF") });
            grid.Children.Add(new Ellipse
            {
                Width = 3.5, Height = 3.5, Fill = Brush(White), Margin = new Thickness(0, 2, 2, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top
            });
            return grid;
        }

        void OpenPage(string destination)
        {
            if (page == "wifi" && destination != "wifi") LeaveWifiPage();
            if (page == "studio" && destination != "studio" && virtualCamera == null) StopStudioPreview();
            if (destination != "studio") studioPreviewVisible = false;
            page = destination;
            UpdateDetailSurface();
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
            else if (destination == "wifi")
            {
                ShowWifi();
                FindWifiOnOpen();
            }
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
            if (backdropImage != null)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ApplyBackdrop));
        }

        void ShowMain()
        {
            body.Children.Clear();
            var top = Columns(-1, 9, -1);
            var wifi = Shortcut("\uE701", "Wi-Fi", "Checking adapter…", async () => await ToggleWifi(),
                () => OpenPage("wifi"), out wifiRadioButton, out wifiDetail);
            var bt = Shortcut("\uE702", "Bluetooth", "Checking adapter…", async () => await bluetooth.Toggle(),
                () => OpenPage("bluetooth"), out bluetoothRadioButton, out bluetoothDetail);
            bt.Margin = new Thickness(0, 8, 0, 0);
            var connections = new StackPanel();
            connections.Children.Add(wifi);
            connections.Children.Add(bt);
            Place(top, connections, 0);
            Place(top, PlaybackCard(), 2);
            body.Children.Add(top);

            var shortcuts = Columns(-1, 6, -1, 6, -1, 6, -1);
            shortcuts.Margin = new Thickness(0, 9, 0, 0);
            airplaneControl = Utility("\uE709", "Airplane", Soft, async () => await ToggleQuickControl(true));
            nightControl = Utility("\uE708", "Night light", Soft, async () => await ToggleQuickControl(false));
            Place(shortcuts, Module(airplaneControl, 24, 0), 0);
            Place(shortcuts, Module(nightControl, 24, 0), 2);
            Place(shortcuts, Module(Utility("\uE776", "Accessibility", Soft, () => OpenPage("accessibility")), 24, 0), 4);
            Place(shortcuts, Module(Utility("\uE714", "Studio effects", Soft, () => OpenPage("studio")), 24, 0), 6);
            body.Children.Add(shortcuts);

            TextBlock displayIcon;
            AddRange("Display", "Brightness", "\uE706", null, out brightness, out brightnessLabel, out displayIcon);
            AddRange("Sound", "Volume", "\uE767", async () =>
            {
                try { await Task.Run((Action)SystemControls.ToggleMute); await ReadMedia(); }
                catch (Exception) { ShowNotice("No audio output is available."); }
            }, out volume, out volumeLabel, out volumeIcon);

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
        async void FindWifiOnOpen() { await FindWifi(); }

        Grid PanelHeading(string title, Action back, bool trailingControl = false)
        {
            var row = trailingControl ? Columns(32, -1, 58) : Columns(32, -1);
            row.Margin = new Thickness(0, 0, 0, 3);
            var button = Button(Icon("\uE72B", White, 14), "Back", null, null, 29, 27, back);
            button.Template = detailButtons;
            Place(row, button, 0);
            var caption = Text(title, 20, White, FontWeights.SemiBold);
            caption.VerticalAlignment = VerticalAlignment.Center;
            Place(row, caption, 1);
            return row;
        }

        Button DetailRadioButton(string label, bool on, bool busy, Action click)
        {
            var knob = new Border
            {
                Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = Brush(White),
                HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            var track = new Border
            {
                Child = knob, Width = 31, Height = 17, Padding = new Thickness(3, 0, 3, 0),
                CornerRadius = new CornerRadius(9), Background = Brush(on ? "#3778CC" : "#626262")
            };
            var toggle = Button(track, (on ? "Turn off " : "Turn on ") + label, null, null, 30, 45, click);
            toggle.Template = detailButtons;
            toggle.IsEnabled = !busy;
            return toggle;
        }

        Border Shortcut(string glyph, string title, string subtitle, Action toggle, Action open,
            out Button radio, out TextBlock detail)
        {
            var row = Columns(47, -1);
            row.Height = 56;
            radio = Button(Icon(glyph, White, 16), "Toggle " + title, Surface, null, 36, 36, toggle);
            radio.Margin = new Thickness(8, 0, 3, 0);
            radio.Template = shortcutButtons;
            Place(row, radio, 0);

            var label = Columns(-1, 12);
            var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            copy.Children.Add(Text(title, 13.5, White, FontWeights.SemiBold));
            detail = Text(subtitle, 11.5, Soft, FontWeights.Normal);
            detail.Margin = new Thickness(0, 1, 0, 0);
            copy.Children.Add(detail);
            Place(label, copy, 0);
            Place(label, Icon("\uE76C", Soft, 9), 1);
            var details = Button(label, title + " details", "Transparent", null, 46, Double.NaN, open);
            details.Template = shortcutButtons;
            details.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            details.Padding = new Thickness(0, 0, 6, 0);
            details.Margin = new Thickness(0, 0, 4, 0);
            Place(row, details, 1);
            return Module(row, 25, 0);
        }

        void UpdateRadioIcon(Button button, string name, bool? on, bool enabled)
        {
            button.Background = on == true ? Brush("#F5F5F5") : QuietFill;
            ((TextBlock)button.Content).Foreground = Brush(on == true ? Blue : Soft);
            button.IsEnabled = enabled;
            var label = !on.HasValue ? name + " unavailable" : (on.Value ? "Turn off " : "Turn on ") + name;
            AutomationProperties.SetName(button, label);
        }

        static Border Module(UIElement child, int radius, int top)
        {
            var module = Card(child, null, null, radius, top);
            module.SetResourceReference(Border.BackgroundProperty, WidgetSurfaceKey);
            module.BorderBrush = ModuleRim;
            module.Tag = BackdropModule;
            return module;
        }

        Border PlaybackCard()
        {
            var row = new Grid { Margin = new Thickness(12, 9, 12, 7) };
            row.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
            row.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            row.RowDefinitions.Add(new RowDefinition { Height = new GridLength(27) });
            var artwork = new Grid();
            mediaGlyph = Icon("\uE8D6", White, 16);
            artwork.Children.Add(mediaGlyph);
            mediaArt = new Image
            {
                Stretch = Stretch.UniformToFill, Width = 34, Height = 34,
                Clip = new RectangleGeometry(new Rect(0, 0, 34, 34), 9, 9)
            };
            artwork.Children.Add(mediaArt);
            var cover = new Border { Width = 34, Height = 34, Background = Brush("#33F2E8DE"), CornerRadius = new CornerRadius(9),
                HorizontalAlignment = HorizontalAlignment.Left, Child = artwork };
            row.Children.Add(cover);
            artworkKey = null;
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            trackName = Text("Nothing playing", 12, White, FontWeights.SemiBold);
            titles.Children.Add(trackName);
            trackDetail = Text("", 10.5, Soft, FontWeights.Normal);
            titles.Children.Add(trackDetail);
            Grid.SetRow(titles, 1);
            row.Children.Add(titles);
            var buttons = Columns(-1, -1, -1);
            previous = PlaybackButton("\uE892", "Previous track", s => s.TrySkipPreviousAsync().AsTask());
            play = PlaybackButton("\uE768", "Play or pause", s => s.TryTogglePlayPauseAsync().AsTask());
            next = PlaybackButton("\uE893", "Next track", s => s.TrySkipNextAsync().AsTask());
            Place(buttons, previous, 0);
            Place(buttons, play, 1);
            Place(buttons, next, 2);
            Grid.SetRow(buttons, 2);
            row.Children.Add(buttons);
            return Module(row, 25, 0);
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
                trackDetail.Text = properties == null ? "" : properties.Artist ?? "";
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
            var button = Button(stack, title, "Transparent", null, 53, Double.NaN, click);
            button.Template = pillButtons;
            return button;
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
            if (click == null) Place(row, icon, 0);
            else Place(row, Button(icon, "Toggle mute", null, null, 25, 23, click), 0);
            slider = new Slider { Minimum = 0, Maximum = 100, SmallChange = 2, LargeChange = 10, IsMoveToPointEnabled = true, Template = sliders };
            AutomationProperties.SetName(slider, control);
            Place(row, slider, 1);
            bool sound = control == "Volume";
            if (sound)
                Place(row, Button(Icon("\uE76C", White, 12), "Output and microphone",
                    null, null, 25, 23, () => OpenSound(null)), 2);
            else Place(row, Icon("\uE706", Soft, 16), 2);
            stack.Children.Add(row);
            body.Children.Add(Module(stack, 22, 8));
        }

        void Footer()
        {
            if (page != "main") return;
            var footer = Columns(-1, 33, 34);
            footer.Margin = new Thickness(5, 8, 0, 0);
            var settings = Button(Icon("\uE713", Soft, 15), "Windows settings", null, null, 28, 29, () => Launch(""));
            var options = Button(Icon("\uE712", Soft, 15), "Widget options", null, null, 28, 29, () =>
            {
                menu.PlacementTarget = footer;
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
            });
            foreach (var button in new[] { settings, options })
            {
                button.Template = pillButtons;
                button.Background = Brushes.Transparent;
            }
            var settingsTile = Module(settings, 16, 0);
            settingsTile.HorizontalAlignment = HorizontalAlignment.Center;
            var optionsTile = Module(options, 16, 0);
            optionsTile.HorizontalAlignment = HorizontalAlignment.Center;
            Place(footer, settingsTile, 1);
            Place(footer, optionsTile, 2);
            body.Children.Add(footer);
        }

        void ShowBluetooth()
        {
            body.Children.Clear();
            var nav = PanelHeading("Bluetooth", () => OpenPage("main"), true);
            bool on = bluetooth.State == RadioState.On || smokePath != null;
            bool available = bluetooth.HasRadio && bluetooth.State != RadioState.Disabled;
            if (available || smokePath != null)
                Place(nav, DetailRadioButton("Bluetooth", on, bluetooth.Busy, async () => await bluetooth.Toggle()), 2);
            body.Children.Add(nav);

            var connected = bluetooth.Devices.ToArray();
            var toolbar = Columns(-1, 110);
            toolbar.Margin = new Thickness(5, 7, 0, 2);
            var section = Text(bluetooth.Discovering ? "Nearby and paired" : "My devices", 12, Soft, FontWeights.Medium);
            section.VerticalAlignment = VerticalAlignment.Center;
            Place(toolbar, section, 0);
            if (on && !bluetooth.Busy)
            {
                var find = Button(Text(bluetooth.Discovering ? "Stop scan" : "Find devices", 11, White, FontWeights.SemiBold),
                    bluetooth.Discovering ? "Stop discovery" : "Find nearby devices", null, null, 30, 105,
                    () => bluetooth.Find(!bluetooth.Discovering));
                find.Template = detailButtons;
                Place(toolbar, find, 1);
            }
            body.Children.Add(toolbar);
            var listing = new StackPanel();
            if (smokePath != null)
            {
                listing.Children.Add(DeviceRow("Logi M196", "Connected", true, null, null));
                listing.Children.Add(DeviceRow("Studio Headphones", "Paired", false, "Connect", () => { }));
                listing.Children.Add(DeviceRow("Travel Keyboard", "Paired", false, null, null));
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
                    string detail = device.Connected ? "Connected" : !device.Paired ? "Nearby" : "Paired";
                    Action action = null;
                    string label = null;
                    if (device.Paired && audio.Length > 0)
                    {
                        bool output = audio.Any(a => !a.Input && a.Active);
                        bool mic = audio.Any(a => a.Input && a.Active);
                        bool canConnect = !output && audio.Any(r => r.CanConnect) && !routingAudio;
                        if (output || mic || canConnect)
                        {
                            detail = output && mic ? "Output and microphone ready" : output ? "Output ready" : mic ? "Microphone ready" : detail;
                            label = canConnect ? "Connect" : "Audio";
                            action = async () =>
                            {
                                OpenSound(device);
                                if (canConnect) await HeadsetAction(device, true);
                            };
                        }
                    }
                    else if (!device.Paired) { label = "Pair"; action = async () => await bluetooth.Pair(device); }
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
        }

        Border DeviceRow(string title, string detail, bool connected, string label, Action action,
            string glyph = "\uE702", bool wifi = false)
        {
            var row = Columns(31, -1, action == null ? 18 : 73);
            row.Margin = new Thickness(1, 7, 3, 7);
            Place(row, Icon(glyph, connected ? Mint : Soft, 16), 0);
            var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            copy.Children.Add(Text(title, 13, White, FontWeights.SemiBold));
            copy.Children.Add(Text(detail, 11, connected ? Mint : Soft, FontWeights.Normal));
            Place(row, copy, 1);
            if (action != null)
            {
                var button = Button(Text(label, 11, White, FontWeights.SemiBold), label + " " + title, Surface, Edge, 27, 67, action);
                button.Template = detailButtons;
                button.IsEnabled = wifi || !bluetooth.Busy;
                Place(row, button, 2);
            }
            else if (connected) Place(row, Icon("\uE73E", Mint, 11), 2);
            return DividedRow(row);
        }

        static Border DividedRow(UIElement row)
        {
            return new Border { Child = row, BorderBrush = Brush("#24FFFFFF"),
                BorderThickness = new Thickness(0, 0, 0, 1) };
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
            body.Children.Add(PanelHeading(soundDevice == null ? "Sound" : soundDevice.Name,
                () => OpenPage(soundDevice == null ? "main" : "bluetooth")));
            var matching = soundDevice == null ? audioRoutes : SystemControls.ForHeadset(audioRoutes, soundDevice.Container);
            if (soundDevice != null && !routingAudio)
            {
                Device device = soundDevice;
                bool connect = matching.Any(r => r.CanConnect);
                if (connect || matching.Any(r => r.CanDisconnect))
                {
                    string label = connect ? "Connect headset audio" : "Disconnect headset audio";
                    var action = Button(Text(label, 12, White, FontWeights.SemiBold), label,
                        Surface, Edge, 34, Double.NaN, async () => await HeadsetAction(device, connect));
                    action.Template = detailButtons;
                    action.Margin = new Thickness(0, 6, 0, 0);
                    body.Children.Add(action);
                }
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
            var heading = Text(input ? "Microphone" : "Output", 12, Soft, FontWeights.Medium);
            heading.Margin = new Thickness(2, 10, 0, 0);
            list.Children.Add(heading);
            var visible = routes.Where(r => r.Input == input && r.Active)
                .OrderByDescending(r => r.IsDefault).ThenBy(r => r.Name)
                .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToArray();
            if (visible.Length == 0)
            {
                var status = Text(input ? "No microphone ready" : "No output ready", 11.5, Soft, FontWeights.Normal);
                status.Margin = new Thickness(2, 4, 0, 0);
                list.Children.Add(status);
                return;
            }
            foreach (var route in visible)
            {
                Action use = route.Active && !route.IsDefault && !routingAudio ? (Action)(async () => await SelectRoute(route)) : null;
                list.Children.Add(DeviceRow(route.Name, route.Status, route.IsDefault, "Use", use, input ? "\uE720" : "\uE767"));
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
                var routes = await Task.Run(() => SystemControls.AvailableAudioControls());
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
            string signature = String.Join("|", routes.Select(r => r.Id + ":" + r.State + ":" + r.IsDefault + ":" + r.Name + ":" + r.Filter + ":" + r.CanConnect + ":" + r.CanDisconnect));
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
                var signature = String.Join("\n", bluetooth.Devices.Select(d => d.Info.Id + "|" + d.Name + "|" + d.Paired + "|" + d.Connected))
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
            bool available = bluetooth.HasRadio && (bluetooth.State == RadioState.On || bluetooth.State == RadioState.Off);
            UpdateRadioIcon(bluetoothRadioButton, "Bluetooth", smokePath != null ? true : available ? (bool?)on : null,
                smokePath != null || available && !bluetooth.Busy);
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
                var radio = ReadWifiRadio();
                var audioResult = await audio;
                if (!volumeWriting && !volumeTimer.IsEnabled) { volumeValue = audioResult.Item1; muted = audioResult.Item2; }
                if (!brightnessWriting && !brightnessTimer.IsEnabled) brightnessValue = await display;
                wifiName = await network;
                await radio;
                if (closed) return;
                UpdateMedia();
            }
            finally { mediaReading = false; }
        }

        void UpdateMedia()
        {
            if (page != "main") return;
            refreshingMedia = true;
            bool wifiAvailable = wifiRadioState == RadioState.On || wifiRadioState == RadioState.Off;
            bool wifiOn = wifiRadioState == RadioState.On || smokePath != null;
            wifiDetail.Text = wifiName ?? (wifiOn ? "On" : wifiAvailable ? "Off" : "Nearby networks");
            UpdateRadioIcon(wifiRadioButton, "Wi-Fi", wifiAvailable || smokePath != null ? (bool?)wifiOn : null,
                (wifiAvailable || smokePath != null) && !togglingWifi && !wifiJoining);
            brightness.IsEnabled = brightnessValue.HasValue;
            AutomationProperties.SetHelpText(brightness, brightnessValue.HasValue ? "Change built-in display brightness" : "Display brightness unavailable through Windows");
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
                brightnessValue = 76;
                volumeValue = 47;
                UpdateMedia();
                string expanded = Path.Combine(path, "expanded.png");
                Snapshot(expanded);
                using (var pixels = new Drawing.Bitmap(expanded))
                    if (pixels.GetPixel(pixels.Width / 2, 70).A != 0 || pixels.GetPixel(2, pixels.Height / 2).A != 0)
                        throw new InvalidOperationException("The floating widgets have a visible background between them.");
                if (!brightness.IsEnabled || volume.Value != 47 || Math.Abs(ActualWidth - Wide) > 1) throw new InvalidOperationException("Expanded state");
                OpenPage("bluetooth");
                await Task.Delay(100);
                var devices = (StackPanel)body.Children.OfType<ScrollViewer>().Single().Content;
                if (devices.Children.OfType<Border>().Any(row => row.Background != null ||
                    row.CornerRadius != new CornerRadius(0) || row.BorderThickness != new Thickness(0, 0, 0, 1)))
                    throw new InvalidOperationException("Bluetooth device rows must remain flat with a single divider.");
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
                if (body.Children.Count != 10) throw new InvalidOperationException("Accessibility controls");
                Snapshot(Path.Combine(path, "accessibility.png"));
                OpenPage("studio");
                await Task.Delay(100);
                if (!body.Children.OfType<TextBlock>().Any(label => label.Text == "Select a camera to start its preview."))
                    throw new InvalidOperationException("Studio controls");
                Snapshot(Path.Combine(path, "studio.png"));
                ShowCameraTrayIcon();
                await TestCameraTrayStop();
                await TestWifiPanel(path);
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
                brightnessValue = 76;
                volumeValue = 47;
                UpdateMedia();
                for (int cycle = 0; cycle < 3; cycle++)
                {
                    SetCollapsed(false);
                    await Task.Delay(280);
                    if (!body.IsVisible || Math.Abs(ActualWidth - Wide) > 1)
                        throw new InvalidOperationException("Expanded layout");
                    double rightEdge = PointToScreen(new Point(ActualWidth, 0)).X;
                    CheckCompositedBody(Path.Combine(path, "expanded-" + (cycle + 1) + ".png"));
                    SetCollapsed(true);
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
                await TestConnectionDetailsClicks();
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

        async Task TestConnectionDetailsClicks()
        {
            SetCollapsed(false);
            try
            {
                foreach (string destination in new[] { "wifi", "bluetooth" })
                {
                    await Task.Delay(150);
                    var radio = destination == "wifi" ? wifiRadioButton : bluetoothRadioButton;
                    var details = (Button)((Grid)radio.Parent).Children[1];
                    await ClickAwayProbe.Click(details.PointToScreen(new Point(details.ActualWidth / 2,
                        details.ActualHeight / 2)), new WindowInteropHelper(this).Handle);
                    if (page != destination || collapsed)
                        throw new InvalidOperationException("The " + destination + " details click did not open its panel.");
                    OpenPage("main");
                }
            }
            finally { SetCollapsed(true); }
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
                await CaptureTestBackdrop();
                if (glass && glassSurfaces.Count < 11)
                    throw new InvalidOperationException("The blur did not reach all floating widgets.");
                var light = CheckCompositedBody(Path.Combine(path, "glass-light.png"));
                backdrop.Background = new LinearGradientBrush(Parse("#161423"), Parse("#393452"), 25);
                await Task.Delay(280);
                await CaptureTestBackdrop();
                var dark = CheckCompositedBody(Path.Combine(path, "glass-dark.png"));
                if (glass && light.R - dark.R < 40)
                    throw new InvalidOperationException("The translucent widgets obscured the change in the backdrop.");
                backdrop.Background = Brush("#8C8C8C");
                await Task.Delay(280);
                await CaptureTestBackdrop();
                var gray = CheckCompositedBody(Path.Combine(path, "glass-neutral.png"));
                if (Math.Abs(gray.R - gray.G) > 3 || Math.Abs(gray.G - gray.B) > 3)
                    throw new InvalidOperationException("The widgets added a color cast to a neutral backdrop.");
                if (glass) await TestBackdropSoftening(backdrop, path);
                backdrop.Background = Material(33, "#292146", "#699BB3", "#F2D7BE", "#70424F", "#252D46");
                await Task.Delay(280);
                await CaptureTestBackdrop();
                CheckCompositedBody(Path.Combine(path, "glass-color.png"));

                string images = Path.Combine(path, "backdrops");
                if (Directory.Exists(images))
                    foreach (string file in Directory.EnumerateFiles(images, "*.jpg").OrderBy(name => name))
                    {
                        backdrop.Background = new ImageBrush(new BitmapImage(new Uri(file))) { Stretch = Stretch.UniformToFill };
                        await Task.Delay(300);
                        await CaptureTestBackdrop();
                        CheckCompositedBody(Path.Combine(path, Path.GetFileNameWithoutExtension(file) + ".png"));
                    }
            }
            finally
            {
                backdrop.Close();
                SetCollapsed(true);
            }
        }

        async Task TestBackdropSoftening(Window backdrop, string path)
        {
            var pattern = new DrawingGroup();
            pattern.Children.Add(new GeometryDrawing(Brush("#D0D0D0"), null, new RectangleGeometry(new Rect(0, 0, 4, 4))));
            pattern.Children.Add(new GeometryDrawing(Brush("#161616"), null, new RectangleGeometry(new Rect(0, 0, 2, 2))));
            pattern.Children.Add(new GeometryDrawing(Brush("#161616"), null, new RectangleGeometry(new Rect(2, 2, 2, 2))));
            backdrop.Background = new DrawingBrush(pattern) { TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 4, 4), ViewportUnits = BrushMappingMode.Absolute };
            DropBackdrop();
            await Task.Delay(200);
            string sharp = Path.Combine(path, "sharp-checker.png");
            CheckCompositedBody(sharp);
            await CaptureTestBackdrop();
            string soft = Path.Combine(path, "soft-checker.png");
            CheckCompositedBody(soft);
            using (var original = new Drawing.Bitmap(sharp))
            using (var blurred = new Drawing.Bitmap(soft))
            {
                double sharpContrast = BackdropEdgeContrast(original);
                if (sharpContrast == 0 || BackdropEdgeContrast(blurred) > sharpContrast * 0.65)
                    throw new InvalidOperationException("The widgets did not soften the backdrop's fine details.");
                for (int y = 0; y < original.Height; y += 5)
                    if (original.GetPixel(original.Width / 2, y) != blurred.GetPixel(blurred.Width / 2, y) &&
                        y < original.Height / 4)
                        throw new InvalidOperationException("Backdrop blur leaked into a gap between widgets.");
            }
        }

        static double BackdropEdgeContrast(Drawing.Bitmap image)
        {
            double contrast = 0;
            int step = Math.Max(1, (int)Math.Round(2 * image.Width / Wide));
            for (int y = image.Height * 15 / 100; y < image.Height * 21 / 100; y++)
                for (int x = image.Width * 83 / 100; x < image.Width * 91 / 100; x++)
                    contrast += Math.Abs(image.GetPixel(x, y).R - image.GetPixel(x + step, y).R);
            return contrast;
        }

        async Task TestClickAway()
        {
            SetCollapsed(false);
            await Task.Delay(200);
            if (clickAway == null || !clickAway.Active) throw new InvalidOperationException("Click-away hook did not start.");
            var handle = new WindowInteropHelper(this).Handle;
            await ClickAwayProbe.Click(brightnessLabel.PointToScreen(new Point(brightnessLabel.ActualWidth / 2,
                brightnessLabel.ActualHeight / 2)), handle);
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
            menu.IsOpen = false;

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
                for (int check = 0; check < 10 && (!collapsed || !outsideClicked); check++)
                    await Task.Delay(50);
                if (!collapsed || !outsideClicked || clickAway.Active)
                    throw new InvalidOperationException("Outside click did not complete. Collapsed: " + collapsed +
                        ", reached target: " + outsideClicked + ", hook active: " + clickAway.Active + ".");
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
                if (!CopyDesktopPixels(pixels, (int)origin.X, (int)origin.Y))
                    throw new InvalidOperationException("The composited panel could not be captured.");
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
                return pixels.GetPixel(width * 3 / 4, height / 5);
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
                Content = content, Template = buttons, FocusVisualStyle = keyboardFocus, Height = height, Width = width,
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
