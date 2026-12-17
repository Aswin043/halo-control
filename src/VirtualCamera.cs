using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Halo
{
    sealed class VirtualCamera : IDisposable
    {
        const string SourceId = "{1D72C5AC-46E1-446E-8F64-A0C7DDE294C7}";
        const string RegistrySource = @"SOFTWARE\Classes\CLSID\" + SourceId + @"\InprocServer32";
        const int Width = 640, Height = 360, FrameBytes = Width * Height * 3 / 2;
        static readonly Guid PipeAttribute = new Guid("3FD96EA9-E0AD-4F2C-8D65-9F57CDA50857");
        readonly NamedPipeServerStream output;
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        IntPtr camera;
        byte[] latest;
        int disposed;
        int framesSent;
        public readonly string PipeName = "HaloCamera-" + Guid.NewGuid().ToString("N");
        internal bool HasSentFrame { get { return Volatile.Read(ref framesSent) > 0; } }

        public static bool IsInstalled()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(RegistrySource))
            {
                var module = key == null ? null : key.GetValue(null) as string;
                return module != null && File.Exists(module);
            }
        }

        VirtualCamera()
        {
            var security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null),
                PipeAccessRights.Read, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.Read, AccessControlType.Allow));
            output = new NamedPipeServerStream(PipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, FrameBytes * 2, security);
        }

        public static VirtualCamera Start()
        {
            if (!IsInstalled()) throw new InvalidOperationException("Install the Halo Camera component first.");
            var bridge = new VirtualCamera();
            try
            {
                bridge.Register();
                bridge.StartWriting();
                return bridge;
            }
            catch
            {
                bridge.Dispose();
                throw;
            }
        }

        void Register()
        {
            Check(MFStartup(0x00020070, 1), "Start Media Foundation");
            try
            {
                Check(MFCreateVirtualCamera(0, 0, 0, "Halo Camera", SourceId, IntPtr.Zero, 0, out camera), "Create Halo Camera");
                // IMFVirtualCamera inherits the 30 IMFAttributes entries.
                var key = PipeAttribute;
                string address = @"\\.\pipe\" + PipeName;
                Check(Method<SetString>(25)(camera, ref key, address), "Set camera source attributes");
                Check(Method<StartCall>(36)(camera, IntPtr.Zero), "Register Halo Camera with Windows");
            }
            catch
            {
                if (camera == IntPtr.Zero) MFShutdown();
                throw;
            }
        }

        public void QueueFrame(int width, int height, byte[] pixels)
        {
            if (Volatile.Read(ref disposed) == 0 && width == Width && height == Height) Interlocked.Exchange(ref latest, pixels);
        }

        void StartWriting() { Task.Run((Func<Task>)WriteFrames); }

        async Task WriteFrames()
        {
            var converted = new byte[FrameBytes];
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        await output.WaitForConnectionAsync(stop.Token);
                        byte[] previous = null;
                        while (!stop.IsCancellationRequested && output.IsConnected)
                        {
                            byte[] frame = Interlocked.Exchange(ref latest, null);
                            if (frame != null)
                            {
                                ConvertFrame(frame, converted);
                                previous = converted;
                            }
                            if (previous != null)
                            {
                                await output.WriteAsync(previous, 0, previous.Length, stop.Token);
                                Interlocked.Exchange(ref framesSent, 1);
                            }
                            await Task.Delay(1000 / 15, stop.Token);
                        }
                    }
                    catch (IOException) { }
                    finally
                    {
                        if (!stop.IsCancellationRequested && output.IsConnected) output.Disconnect();
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }

        internal static void ConvertFrame(byte[] bgra, byte[] nv12)
        {
            for (int y = 0; y < Height; y += 2)
                for (int x = 0; x < Width; x += 2)
                {
                    int top = y * Width + x, bottom = top + Width;
                    int i = top * 4, j = bottom * 4;
                    nv12[top] = Luma(bgra, i);
                    nv12[top + 1] = Luma(bgra, i + 4);
                    nv12[bottom] = Luma(bgra, j);
                    nv12[bottom + 1] = Luma(bgra, j + 4);
                    int b = bgra[i] + bgra[i + 4] + bgra[j] + bgra[j + 4];
                    int g = bgra[i + 1] + bgra[i + 5] + bgra[j + 1] + bgra[j + 5];
                    int r = bgra[i + 2] + bgra[i + 6] + bgra[j + 2] + bgra[j + 6];
                    int chroma = Width * Height + y / 2 * Width + x;
                    nv12[chroma] = (byte)(((-38 * r - 74 * g + 112 * b + 512) >> 10) + 128);
                    nv12[chroma + 1] = (byte)(((112 * r - 94 * g - 18 * b + 512) >> 10) + 128);
                }
        }

        static byte Luma(byte[] pixels, int index)
        {
            return (byte)(((66 * pixels[index + 2] + 129 * pixels[index + 1] + 25 * pixels[index] + 128) >> 8) + 16);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            stop.Cancel();
            output.Dispose();
            latest = null;
            if (camera == IntPtr.Zero) return;
            try
            {
                Method<CameraCall>(38)(camera);
                Method<CameraCall>(43)(camera);
            }
            finally
            {
                Marshal.Release(camera);
                camera = IntPtr.Zero;
                MFShutdown();
            }
        }

        T Method<T>(int slot) where T : class
        {
            IntPtr address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(camera), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        static void Check(int result, string operation)
        {
            if (result < 0) throw new InvalidOperationException(operation + " failed (0x" + result.ToString("X8") + ").", Marshal.GetExceptionForHR(result));
        }

        internal static async Task TestRegisteredCamera()
        {
            var bridge = await Task.Run((Func<VirtualCamera>)Start);
            Exception failure = null;
            try
            {
                var synthetic = new byte[Width * Height * 4];
                for (int i = 0; i < synthetic.Length; i += 4) { synthetic[i + 2] = 255; synthetic[i + 3] = 255; }
                bridge.QueueFrame(Width, Height, synthetic);
                var device = await FindDevice();
                var received = new TaskCompletionSource<bool>();
                using (var preview = await StudioPreview.Start(device.Id, (source, width, height, bytes) =>
                {
                    if (bytes.Length >= 4 && bytes[2] > 150 && bytes[1] < 60 && bytes[0] < 60) received.TrySetResult(true);
                    source.FrameDisplayed();
                }, source => received.TrySetException(new InvalidOperationException("The virtual camera client stopped."))))
                {
                    if (await Task.WhenAny(received.Task, Task.Delay(6000)) != received.Task)
                        throw new InvalidOperationException("The virtual camera client received no test image.");
                    await received.Task;
                }
            }
            catch (Exception error) { failure = error; }
            await Task.Run((Action)bridge.Dispose);
            if (failure != null) throw failure;
        }

        internal static async Task<Windows.Devices.Enumeration.DeviceInformation> FindDevice()
        {
            var devices = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(
                Windows.Devices.Enumeration.DeviceClass.VideoCapture);
            var device = devices.FirstOrDefault(item => item.Name.StartsWith("Halo Camera", StringComparison.OrdinalIgnoreCase));
            if (device == null) throw new InvalidOperationException("Windows did not enumerate Halo Camera.");
            return device;
        }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int SetString(IntPtr self, ref Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int StartCall(IntPtr self, IntPtr callback);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int CameraCall(IntPtr self);
        [DllImport("mfplat.dll")]
        static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")]
        static extern int MFShutdown();
        [DllImport("mfsensorgroup.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int MFCreateVirtualCamera(int type, int lifetime, int access,
            string name, string sourceId, IntPtr categories, uint count, out IntPtr value);
    }
}
