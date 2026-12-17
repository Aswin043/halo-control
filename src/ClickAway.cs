using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Halo
{
    sealed class ClickAway : IDisposable
    {
        readonly IntPtr window;
        readonly Dispatcher dispatcher;
        readonly Action collapse;
        readonly HookProcedure callback;
        IntPtr hook;
        int generation;
        public IntPtr MenuWindow { get; set; }
        public bool Active { get { return hook != IntPtr.Zero; } }

        public ClickAway(IntPtr window, Dispatcher dispatcher, Action collapse)
        {
            this.window = window;
            this.dispatcher = dispatcher;
            this.collapse = collapse;
            callback = OnMouse;
        }

        public void Start()
        {
            if (!Active) hook = SetWindowsHookEx(14, callback, GetModuleHandle(null), 0);
        }

        public void Dispose()
        {
            generation++;
            if (Active) UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }

        IntPtr OnMouse(int code, IntPtr message, IntPtr data)
        {
            long kind = message.ToInt64();
            if (code == 0 && (kind == 0x201 || kind == 0x204 || kind == 0x207 || kind == 0x20B))
            {
                var point = new ScreenPoint { X = Marshal.ReadInt32(data), Y = Marshal.ReadInt32(data, 4) };
                var target = GetAncestor(WindowFromPhysicalPoint(point), 2);
                if (target != window && (MenuWindow == IntPtr.Zero || target != MenuWindow))
                {
                    int queuedFor = generation;
                    dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                    {
                        if (Active && queuedFor == generation) collapse();
                    }));
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ScreenPoint { public int X, Y; }
        delegate IntPtr HookProcedure(int code, IntPtr message, IntPtr data);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SetWindowsHookEx(int type, HookProcedure callback, IntPtr module, uint thread);
        [DllImport("user32.dll")]
        static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll")]
        static extern IntPtr WindowFromPhysicalPoint(ScreenPoint point);
        [DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr window, uint flags);
    }
}
