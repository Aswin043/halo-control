using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Halo
{
    static class AirplaneMode
    {
        public static bool Read() { return WithRadioManager(false); }
        public static bool Toggle() { return WithRadioManager(true); }

        static bool WithRadioManager(bool toggle)
        {
            var clsid = new Guid("581333F6-28DB-41BE-BC7A-FF201F12F3F6");
            var iid = typeof(IRadioManager).GUID;
            IRadioManager radio;
            Marshal.ThrowExceptionForHR(CoCreateInstance(ref clsid, IntPtr.Zero, 4, ref iid, out radio));
            try
            {
                int enabled, physical;
                uint reason;
                Marshal.ThrowExceptionForHR(radio.GetSystemRadioState(out enabled, out physical, out reason));
                if (toggle)
                {
                    Marshal.ThrowExceptionForHR(radio.SetSystemRadioState(enabled == 0 ? 1 : 0));
                    Marshal.ThrowExceptionForHR(radio.GetSystemRadioState(out enabled, out physical, out reason));
                }
                return enabled == 0;
            }
            finally { Marshal.ReleaseComObject(radio); }
        }

        // Desktop Radio Management COM contract. Windows policies and hardware remain in control.
        [ComImport, Guid("DB3AFBFB-08E6-46C6-AA70-BF9A34C30AB7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IRadioManager
        {
            [PreserveSig] int IsRadioManagementSupported(out uint state);
            [PreserveSig] int GetUiRadioInstances(out IntPtr instances);
            [PreserveSig] int GetSystemRadioState(out int enabled, out int physical, out uint reason);
            [PreserveSig] int SetSystemRadioState(int enabled);
        }

        [DllImport("ole32.dll")]
        static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IRadioManager instance);
    }

    sealed class AccessibilitySetting
    {
        public readonly string Name;
        public readonly uint ReadAction, WriteAction;
        public readonly int Size;
        public AccessibilitySetting(string name, uint get, uint set, int size)
        {
            Name = name;
            ReadAction = get;
            WriteAction = set;
            Size = size;
        }
    }

    static class AccessibilityControls
    {
        public static readonly AccessibilitySetting[] All =
        {
            new AccessibilitySetting("Sticky keys", 0x003A, 0x003B, 8),
            new AccessibilitySetting("Filter keys", 0x0032, 0x0033, 24),
            new AccessibilitySetting("Toggle keys", 0x0034, 0x0035, 8),
            new AccessibilitySetting("Mouse keys", 0x0036, 0x0037, 28)
        };

        public static bool Read(AccessibilitySetting setting)
        {
            return (BitConverter.ToUInt32(ReadBuffer(setting), 4) & 1) != 0;
        }

        public static void Toggle(AccessibilitySetting setting)
        {
            byte[] buffer = ReadBuffer(setting);
            buffer[4] ^= 1;
            if (!SystemParametersInfo(setting.WriteAction, (uint)buffer.Length, buffer, 3))
                throw new System.ComponentModel.Win32Exception();
        }

        static byte[] ReadBuffer(AccessibilitySetting setting)
        {
            byte[] buffer = new byte[setting.Size];
            BitConverter.GetBytes(setting.Size).CopyTo(buffer, 0);
            if (!SystemParametersInfo(setting.ReadAction, (uint)buffer.Length, buffer, 0))
                throw new System.ComponentModel.Win32Exception();
            return buffer;
        }

        public static void OpenTool(string executable)
        {
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, executable)) { UseShellExecute = true });
        }

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint parameter, [In, Out] byte[] buffer, uint flags);
    }
}
