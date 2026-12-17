using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Halo
{
    sealed class DesktopPresence : IDisposable
    {
        const int ExtendedStyle = -20;
        const long ToolWindow = 0x80;
        const long AppWindow = 0x40000;
        const string DesktopKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
        readonly IntPtr window;
        IVirtualDesktopManager desktops;
        Guid lastDesktop;

        public DesktopPresence(IntPtr hwnd)
        {
            window = hwnd;
            long style = GetWindowLongPtr(window, ExtendedStyle).ToInt64();
            SetWindowLongPtr(window, ExtendedStyle, new IntPtr((style | ToolWindow) & ~AppWindow));
            SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, 0x37);
        }

        public bool IsToolWindow
        {
            get { return (GetWindowLongPtr(window, ExtendedStyle).ToInt64() & (ToolWindow | AppWindow)) == ToolWindow; }
        }

        public bool HiddenByDesktop
        {
            get
            {
                int cloaked;
                return DwmGetWindowAttribute(window, 14, out cloaked, 4) == 0 && (cloaked & 2) != 0;
            }
        }

        public bool FollowDesktop(bool force = false)
        {
            try
            {
                Guid current = CurrentDesktop();
                if (current == Guid.Empty) return false;
                if (!force && !HiddenByDesktop && current == lastDesktop) return true;
                if (desktops == null) desktops = (IVirtualDesktopManager)new VirtualDesktopManager();
                Guid actual;
                if (desktops.GetWindowDesktopId(window, out actual) < 0) return false;
                if (actual != current && desktops.MoveWindowToDesktop(window, ref current) < 0) return false;
                lastDesktop = current;
                return true;
            }
            catch (COMException)
            {
                Dispose();
                return false;
            }
            catch (UnauthorizedAccessException) { return false; }
        }

        public async Task<string> TestFollowDesktop()
        {
            try
            {
                if (desktops == null) desktops = (IVirtualDesktopManager)new VirtualDesktopManager();
                Guid current = CurrentDesktop();
                if (current == Guid.Empty) return "Current desktop ID unavailable";
                Guid before;
                int query = desktops.GetWindowDesktopId(window, out before);
                if (query < 0) return "Tool window has no managed desktop assignment (" + query.ToString("X8") + ")";
                Guid other = Guid.Empty;
                using (var key = Registry.CurrentUser.OpenSubKey(DesktopKey))
                {
                    var ids = key == null ? null : key.GetValue("VirtualDesktopIDs") as byte[];
                    if (ids != null)
                        for (int i = 0; i + 16 <= ids.Length; i += 16)
                        {
                            var bytes = new byte[16];
                            Array.Copy(ids, i, bytes, 0, 16);
                            var desktop = new Guid(bytes);
                            if (desktop != current) { other = desktop; break; }
                        }
                }
                if (other == Guid.Empty) return "No second virtual desktop";
                int moved = desktops.MoveWindowToDesktop(window, ref other);
                if (moved < 0) return "Tool window move returned " + moved.ToString("X8");
                await Task.Delay(400);
                int cloaked;
                DwmGetWindowAttribute(window, 14, out cloaked, 4);
                Guid offDesktop;
                int offResult = desktops.GetWindowDesktopId(window, out offDesktop);
                int locallyVisible;
                desktops.IsWindowOnCurrentVirtualDesktop(window, out locallyVisible);
                bool followed = FollowDesktop(true);
                await Task.Delay(500);
                Guid after;
                int restored = desktops.GetWindowDesktopId(window, out after);
                if (restored >= 0 && after != current)
                    desktops.MoveWindowToDesktop(window, ref current);
                return followed && restored >= 0 && after == current ? "Restored the widget to the active virtual desktop" :
                    offResult >= 0 && offDesktop == other && locallyVisible != 0 && cloaked == 0 ?
                        "The tool window stayed visible while assigned to the other virtual desktop" :
                    "Virtual desktop follow could not be confirmed (cloak " + cloaked + ", visible " + locallyVisible +
                    ", assigned before test " + (before == current) + ", assigned to test desktop " + (offDesktop == other) +
                    ", final assigned to first desktop " + (after == before) + ")";
            }
            catch (COMException error) { return "Virtual desktop test: " + error.ErrorCode.ToString("X8"); }
        }

        static Guid CurrentDesktop()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(DesktopKey))
            {
                var value = key == null ? null : key.GetValue("CurrentVirtualDesktop") as byte[];
                if (value != null && value.Length == 16) return new Guid(value);
            }
            int session = Process.GetCurrentProcess().SessionId;
            using (var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\SessionInfo\" + session + @"\VirtualDesktops"))
            {
                var value = key == null ? null : key.GetValue("CurrentVirtualDesktop") as byte[];
                return value == null || value.Length != 16 ? Guid.Empty : new Guid(value);
            }
        }

        public void Dispose()
        {
            if (desktops != null) Marshal.ReleaseComObject(desktops);
            desktops = null;
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll")]
        static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int length);

        [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
        class VirtualDesktopManager { }

        [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IVirtualDesktopManager
        {
            [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr hwnd, out int current);
            [PreserveSig] int GetWindowDesktopId(IntPtr hwnd, out Guid desktop);
            [PreserveSig] int MoveWindowToDesktop(IntPtr hwnd, ref Guid desktop);
        }
    }
}
