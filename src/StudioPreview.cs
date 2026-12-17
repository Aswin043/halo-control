using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;

namespace Halo
{
    sealed class StudioPreview : IDisposable
    {
        readonly MediaCapture capture;
        readonly MediaFrameReader reader;
        readonly Action<StudioPreview, int, int, byte[]> showFrame;
        readonly Action<StudioPreview> captureFailed;
        long lastFrame;
        int disposed;
        int frameQueued;

        StudioPreview(MediaCapture capture, MediaFrameReader reader, Action<StudioPreview, int, int, byte[]> showFrame,
            Action<StudioPreview> captureFailed)
        {
            this.capture = capture;
            this.reader = reader;
            this.showFrame = showFrame;
            this.captureFailed = captureFailed;
            reader.FrameArrived += OnFrame;
            capture.Failed += OnFailed;
        }

        public VideoDeviceController Controls { get { return capture.VideoDeviceController; } }

        public static async Task<StudioPreview> Start(string deviceId, Action<StudioPreview, int, int, byte[]> showFrame,
            Action<StudioPreview> captureFailed)
        {
            var capture = await StudioCamera.Open(deviceId, MediaCaptureSharingMode.ExclusiveControl);
            StudioPreview preview = null;
            try
            {
                var source = capture.FrameSources.Values.Where(frame => frame.Info.SourceKind == MediaFrameSourceKind.Color)
                    .OrderByDescending(frame => frame.Info.MediaStreamType == MediaStreamType.VideoPreview)
                    .FirstOrDefault();
                if (source == null) throw new InvalidOperationException("Windows found no color video stream.");
                var format = source.CurrentFormat.VideoFormat;
                const uint width = 640;
                var size = new BitmapSize
                {
                    Width = width,
                    Height = format == null || format.Width == 0 ? 360 :
                        Math.Max(2u, (uint)Math.Round(width * (double)format.Height / format.Width / 2) * 2)
                };
                var reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8, size);
                preview = new StudioPreview(capture, reader, showFrame, captureFailed);
                var status = await reader.StartAsync();
                if (status != MediaFrameReaderStartStatus.Success)
                    throw new InvalidOperationException("Windows couldn't start the camera preview (" + status + ").");
                return preview;
            }
            catch
            {
                if (preview != null) preview.Dispose();
                else capture.Dispose();
                throw;
            }
        }

        void OnFrame(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            long now = Stopwatch.GetTimestamp();
            if (now - Interlocked.Read(ref lastFrame) < Stopwatch.Frequency / 15 ||
                Interlocked.CompareExchange(ref frameQueued, 1, 0) != 0) return;
            bool delivered = false;
            try
            {
                using (var frame = sender.TryAcquireLatestFrame())
                using (var bitmap = frame == null || frame.VideoMediaFrame == null ? null : frame.VideoMediaFrame.SoftwareBitmap)
                {
                    if (bitmap == null || bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8) return;
                    int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
                    var bytes = new byte[checked(width * height * 4)];
                    bitmap.CopyToBuffer(bytes.AsBuffer());
                    Interlocked.Exchange(ref lastFrame, now);
                    showFrame(this, width, height, bytes);
                    delivered = true;
                }
            }
            catch (COMException) { }
            catch (ObjectDisposedException) { }
            finally { if (!delivered) FrameDisplayed(); }
        }

        public void FrameDisplayed() { Interlocked.Exchange(ref frameQueued, 0); }
        void OnFailed(MediaCapture sender, MediaCaptureFailedEventArgs args) { captureFailed(this); }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            reader.FrameArrived -= OnFrame;
            capture.Failed -= OnFailed;
            try { reader.Dispose(); }
            finally { capture.Dispose(); }
        }
    }
}
