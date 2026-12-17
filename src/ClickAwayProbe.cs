using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;

namespace Halo
{
    static class ClickAwayProbe
    {
        public static async Task Click(Point position, IntPtr expectedWindow)
        {
            var point = new ScreenPoint { X = (int)Math.Round(position.X), Y = (int)Math.Round(position.Y) };
            if (GetAncestor(WindowFromPhysicalPoint(point), 2) != expectedWindow)
                throw new InvalidOperationException("The test click is covered by another window.");
            ScreenPoint original;
            if (!GetPhysicalCursorPos(out original) || !SetPhysicalCursorPos(point.X, point.Y))
                throw new InvalidOperationException("Couldn't set the test cursor.");
            try
            {
                mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                await Task.Delay(180);
            }
            finally { SetPhysicalCursorPos(original.X, original.Y); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ScreenPoint { public int X, Y; }
        [DllImport("user32.dll")]
        static extern bool GetPhysicalCursorPos(out ScreenPoint point);
        [DllImport("user32.dll")]
        static extern bool SetPhysicalCursorPos(int x, int y);
        [DllImport("user32.dll")]
        static extern IntPtr WindowFromPhysicalPoint(ScreenPoint point);
        [DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll")]
        static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extraInfo);
    }
}
