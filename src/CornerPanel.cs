using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Halo
{
    sealed partial class Widget
    {
        readonly bool cornerMode;
        DispatcherTimer cornerTimer;
        Func<Drawing.Point?> cornerPointer;
        Drawing.Point? lastCornerPointer;
        long cornerEntered, panelLeft;
        bool cornerPaused;
        string hoveringMonitor, panelMonitor, suppressedMonitor;
        const int CornerEdge = 14;
        static readonly TimeSpan IdleCornerInterval = TimeSpan.FromMilliseconds(150);
        static readonly TimeSpan ActiveCornerInterval = TimeSpan.FromMilliseconds(60);

        void EnableCorner()
        {
            Hide();
            Opacity = 1;
            cornerTimer = Timer((int)IdleCornerInterval.TotalMilliseconds, CheckCorner);
            if (!cornerPaused) cornerTimer.Start();
            SystemEvents.DisplaySettingsChanged += OnCornerDisplayChange;
        }

        void OnCornerDisplayChange(object sender, EventArgs args)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (closed) return;
                DismissCorner();
                ResetCornerHover();
            }));
        }

        void ResetCornerHover()
        {
            lastCornerPointer = null;
            hoveringMonitor = suppressedMonitor = null;
            cornerEntered = 0;
        }

        void CheckCorner()
        {
            if (closed || cornerPaused) return;
            Drawing.Point? sampled = cornerPointer == null ? ReadPointer() : cornerPointer();
            if (!sampled.HasValue) return;
            if (!IsVisible && cornerEntered == 0 && lastCornerPointer == sampled) return;
            lastCornerPointer = sampled;
            Drawing.Point pointer = sampled.Value;
            var pointerScreen = Forms.Screen.FromPoint(pointer);
            var bounds = pointerScreen.Bounds;
            string hotMonitor = InHoverCorner(bounds, pointer) ? pointerScreen.DeviceName : null;
            long now = Stopwatch.GetTimestamp();

            if (!IsVisible)
            {
                if (hotMonitor != suppressedMonitor) suppressedMonitor = null;
                if (hotMonitor != hoveringMonitor)
                {
                    hoveringMonitor = hotMonitor;
                    cornerEntered = 0;
                }
                if (hotMonitor == null || hotMonitor == suppressedMonitor)
                {
                    SetCornerInterval(IdleCornerInterval);
                    return;
                }
                SetCornerInterval(ActiveCornerInterval);
                if (cornerEntered == 0) cornerEntered = now;
                if ((now - cornerEntered) * 1000 / Stopwatch.Frequency >= 160)
                {
                    cornerEntered = 0;
                    panelLeft = 0;
                    panelMonitor = hotMonitor;
                    RefreshGlass();
                    SetCollapsed(false);
                    Fit();
                    Topmost = true;
                    if (glass) Opacity = 0;
                    try
                    {
                        Show();
                        UpdateLayout();
                        Fit();
                        if (glass) CaptureBackdrop();
                    }
                    finally { Opacity = 1; }
                    systemTimer.Start();
                    presenceTimer.Start();
                }
                return;
            }

            // Cover the small gap from the screen corner to Halo's header.
            // While dragging a slider or using a menu, let that interaction finish.
            var handle = new WindowInteropHelper(this).Handle;
            NativeRect panel;
            bool besidePanel = GetWindowRect(handle, out panel) &&
                pointerScreen.DeviceName == panelMonitor &&
                pointer.X >= panel.Left - CornerEdge && pointer.X < bounds.Right &&
                pointer.Y >= bounds.Top && pointer.Y < panel.Bottom + CornerEdge;
            if (hotMonitor == panelMonitor || besidePanel || menu.IsOpen || Mouse.Captured != null) { panelLeft = 0; return; }
            if (panelLeft == 0) panelLeft = now;
            if ((now - panelLeft) * 1000 / Stopwatch.Frequency >= 375) DismissCorner(false);
        }

        void DismissCorner(bool waitForCornerExit = true)
        {
            if (closed || !IsVisible) return;
            if (menu.IsOpen) menu.IsOpen = false;
            suppressedMonitor = waitForCornerExit ? panelMonitor : null;
            lastCornerPointer = null;
            hoveringMonitor = panelMonitor = null;
            cornerEntered = panelLeft = 0;
            SetCornerInterval(IdleCornerInterval);
            systemTimer.Stop();
            presenceTimer.Stop();
            SetCollapsed(true);
            Hide();
            Topmost = false;
        }

        void SetCornerInterval(TimeSpan interval)
        {
            if (cornerTimer.Interval != interval) cornerTimer.Interval = interval;
        }

        static bool InHoverCorner(Drawing.Rectangle bounds, Drawing.Point pointer)
        {
            return bounds.Contains(pointer) && pointer.X >= bounds.Right - CornerEdge && pointer.Y < bounds.Top + CornerEdge;
        }

        static Drawing.Point CornerOrigin(Drawing.Rectangle area, int panelWidth, double scale)
        {
            return new Drawing.Point(
                Math.Max(area.Left, area.Right - panelWidth - (int)Math.Round(12 * scale)),
                area.Top + (int)Math.Round(18 * scale));
        }

        void FitToCornerMonitor(IntPtr handle)
        {
            if (panelMonitor == null || handle == IntPtr.Zero) return;
            var screen = Array.Find(Forms.Screen.AllScreens, candidate => candidate.DeviceName == panelMonitor);
            NativeRect panel;
            if (screen == null || !GetWindowRect(handle, out panel)) return;
            var source = PresentationSource.FromVisual(this);
            double scale = source == null || source.CompositionTarget == null
                ? 1 : source.CompositionTarget.TransformToDevice.M11;
            var origin = CornerOrigin(screen.WorkingArea, panel.Right - panel.Left, scale);
            if (origin.X != panel.Left || origin.Y != panel.Top)
                SetWindowPos(handle, IntPtr.Zero, origin.X, origin.Y, 0, 0, 0x0015); // NOSIZE, NOZORDER, NOACTIVATE
        }

        static Drawing.Point? ReadPointer()
        {
            NativePoint point;
            return GetPhysicalCursorPos(out point) ? new Drawing.Point(point.X, point.Y) : (Drawing.Point?)null;
        }

        public async Task<int> TestCorner()
        {
            for (int attempt = 0; cornerTimer == null && attempt < 30; attempt++) await Task.Delay(80);
            if (cornerTimer == null || IsVisible || Topmost) throw new InvalidOperationException("Halo did not start hidden.");
            if (systemTimer.IsEnabled || presenceTimer.IsEnabled || cornerTimer.Interval != IdleCornerInterval)
                throw new InvalidOperationException("The hidden widget kept its foreground timers running.");
            TestExtendedGeometry();
            var screens = Forms.Screen.AllScreens;
            foreach (var monitor in screens)
                await TestMonitorCorner(monitor);
            return screens.Length;
        }

        static void TestExtendedGeometry()
        {
            var displays = new[]
            {
                new Drawing.Rectangle(0, 0, 1920, 1080),
                new Drawing.Rectangle(-1440, -150, 1440, 900),
                new Drawing.Rectangle(400, -1440, 2560, 1440),
                new Drawing.Rectangle(1920, 30, 1080, 1920)
            };
            double[] scales = { 1, 1.25, 1.5, 2 };
            for (int i = 0; i < displays.Length; i++)
            {
                var display = displays[i];
                var corner = new Drawing.Point(display.Right - 1, display.Top);
                if (Array.FindAll(displays, item => InHoverCorner(item, corner)).Length != 1 ||
                    !InHoverCorner(display, corner) || InHoverCorner(display, new Drawing.Point(display.Right, display.Top)))
                    throw new InvalidOperationException("An extended display corner matched the wrong screen.");

                var area = new Drawing.Rectangle(display.Left, display.Top + 40, display.Width - 48, display.Height - 40);
                int width = (int)Math.Round(Wide * scales[i]);
                var origin = CornerOrigin(area, width, scales[i]);
                if (!area.Contains(origin) || area.Right - (origin.X + width) != (int)Math.Round(12 * scales[i]) ||
                    origin.Y != area.Top + (int)Math.Round(18 * scales[i]))
                    throw new InvalidOperationException("Panel placement failed in an extended display working area.");
            }
        }

        async Task TestMonitorCorner(Forms.Screen monitor)
        {
            var screen = monitor.Bounds;
            cornerPointer = () => new Drawing.Point(screen.Right - 2, screen.Top + 2);
            await Task.Delay(500);
            if (!IsVisible || collapsed || !Topmost || !body.IsVisible ||
                !systemTimer.IsEnabled || !presenceTimer.IsEnabled)
                throw new InvalidOperationException("The top-right hover did not reveal the panel.");
            if (glass && glassSurfaces.Count != 11)
                throw new InvalidOperationException("The blur did not attach to the eleven visible tiles on " + monitor.DeviceName + ".");
            NativeRect panel;
            if (!GetWindowRect(new WindowInteropHelper(this).Handle, out panel))
                throw new InvalidOperationException("The revealed window has no bounds.");
            var area = monitor.WorkingArea;
            if (panel.Left < area.Left || panel.Right > area.Right ||
                panel.Top < area.Top || panel.Bottom > area.Bottom ||
                area.Right - panel.Right > 50 || panel.Top - area.Top > 70)
                throw new InvalidOperationException("The panel did not align with the working area of " + monitor.DeviceName + ".");
            var inside = new Drawing.Point((panel.Right + panel.Left) / 2, (panel.Bottom + panel.Top) / 2);
            cornerPointer = () => inside;
            await Task.Delay(540);
            if (!IsVisible) throw new InvalidOperationException("Halo hid while the pointer was inside.");
            cornerPointer = () => new Drawing.Point(screen.Left + 10, screen.Bottom - 10);
            await Task.Delay(590);
            if (IsVisible || Topmost || systemTimer.IsEnabled || presenceTimer.IsEnabled || backdropImage != null)
                throw new InvalidOperationException("Halo didn't return to its idle state after the pointer left.");
            cornerPointer = () => new Drawing.Point(screen.Right - 2, screen.Top + 2);
            await Task.Delay(500);
            if (!IsVisible || collapsed) throw new InvalidOperationException("Halo couldn't reveal a second time.");
            CollapseFromOutside();
            if (IsVisible || Topmost) throw new InvalidOperationException("An outside click didn't hide Halo.");

            Drawing.Point? original = ReadPointer();
            if (!original.HasValue) throw new InvalidOperationException("The test couldn't read the desktop cursor.");
            cornerPointer = null;
            try
            {
                if (!SetPhysicalCursorPos(screen.Left + 10, screen.Bottom - 10))
                    throw new InvalidOperationException("The test couldn't position the desktop cursor.");
                await Task.Delay(250);
                if (!SetPhysicalCursorPos(screen.Right - 2, screen.Top + 2))
                    throw new InvalidOperationException("The test couldn't reach the desktop corner.");
                await Task.Delay(530);
                if (!IsVisible || collapsed) throw new InvalidOperationException("The actual cursor didn't reveal Halo.");
                SetPhysicalCursorPos(screen.Left + 10, screen.Bottom - 10);
                await Task.Delay(600);
                if (IsVisible || Topmost) throw new InvalidOperationException("Halo stayed visible after the actual cursor left.");
            }
            finally { SetPhysicalCursorPos(original.Value.X, original.Value.Y); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NativePoint { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        struct NativeRect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")]
        static extern bool GetPhysicalCursorPos(out NativePoint point);
        [DllImport("user32.dll")]
        static extern bool SetPhysicalCursorPos(int x, int y);
        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    }
}
