using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Halo
{
    static class DesktopGlass
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Margins { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int length);

        public static bool Apply(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;
            var source = HwndSource.FromHwnd(handle);
            if (source == null || source.CompositionTarget == null) return false;
            int acrylic = 3;
            if (DwmSetWindowAttribute(handle, 38, ref acrylic, 4) < 0) return false;
            var fullClient = new Margins { Left = -1 };
            if (DwmExtendFrameIntoClientArea(handle, ref fullClient) < 0) return false;
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            int dark = 1;
            DwmSetWindowAttribute(handle, 20, ref dark, 4);
            int corners = 2;
            DwmSetWindowAttribute(handle, 33, ref corners, 4);
            int border = unchecked((int)0xFFFFFFFE);
            DwmSetWindowAttribute(handle, 34, ref border, 4);
            return true;
        }
    }
}
