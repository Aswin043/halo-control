using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.Devices;

namespace Halo
{
    sealed class StudioEffect
    {
        public readonly uint Id;
        public readonly string Name;
        public readonly int PayloadSize;
        public readonly ulong Mask;
        public readonly ulong OnFlag = 1;

        public StudioEffect(uint id, string name, int payloadSize, ulong mask)
        {
            Id = id; Name = name; PayloadSize = payloadSize; Mask = mask;
        }

        public bool Enabled(byte[] payload) { return (BitConverter.ToUInt64(payload, 16) & Mask) != 0; }
    }

    static class StudioCamera
    {
        static readonly Guid ExtendedCameraControl = new Guid("1CB79112-C0D2-4213-9CA6-CD4FDB927972");
        public static readonly StudioEffect[] Effects =
        {
            new StudioEffect(41, "Background blur", 40, 5),
            new StudioEffect(40, "Eye contact", 40, 3),
            new StudioEffect(43, "Automatic framing", 48, 1)
        };

        public static async Task<DeviceInformation[]> FindCameras()
        {
            return (await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture))
                .Where(device => device.IsEnabled && device.Name.IndexOf("IR Camera", StringComparison.OrdinalIgnoreCase) < 0 &&
                    !device.Name.StartsWith("Halo Camera", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(device => device.EnclosureLocation != null && device.EnclosureLocation.Panel == Panel.Front)
                .ThenBy(device => device.Name).ToArray();
        }

        public static async Task<MediaCapture> Open(string deviceId, MediaCaptureSharingMode sharing)
        {
            var capture = new MediaCapture();
            try
            {
                await capture.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = deviceId,
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                    SharingMode = sharing
                });
                return capture;
            }
            catch
            {
                capture.Dispose();
                throw;
            }
        }

        public static byte[] Read(VideoDeviceController controller, StudioEffect effect)
        {
            var query = controller.GetDevicePropertyByExtendedId(Property(effect.Id, 1), (uint)effect.PayloadSize);
            if (query.Status != VideoDeviceControllerGetDevicePropertyStatus.Success) return null;
            var payload = query.Value as byte[];
            if (payload == null || payload.Length < effect.PayloadSize ||
                BitConverter.ToUInt32(payload, 0) != 1 || BitConverter.ToUInt32(payload, 4) != uint.MaxValue ||
                BitConverter.ToUInt32(payload, 8) < effect.PayloadSize ||
                (BitConverter.ToUInt64(payload, 24) & effect.OnFlag) == 0) return null;
            return payload;
        }

        public static void Write(VideoDeviceController controller, StudioEffect effect, byte[] existing, ulong flags)
        {
            byte[] payload = existing.Take(effect.PayloadSize).ToArray();
            BitConverter.GetBytes(payload.Length).CopyTo(payload, 8);
            Array.Clear(payload, 12, 4);
            BitConverter.GetBytes(flags).CopyTo(payload, 16);
            Array.Clear(payload, 24, 8);
            var accepted = controller.SetDevicePropertyByExtendedId(Property(effect.Id, 2), payload);
            if (accepted != VideoDeviceControllerSetDevicePropertyStatus.Success)
                throw new InvalidOperationException("Windows camera control returned " + accepted + ".");
        }

        public static void Toggle(VideoDeviceController controller, StudioEffect effect, byte[] current)
        {
            ulong flags = BitConverter.ToUInt64(current, 16);
            Write(controller, effect, current, effect.Enabled(current) ? flags & ~effect.Mask : flags | effect.OnFlag);
        }

        static byte[] Property(uint id, uint operation)
        {
            var property = new byte[24];
            ExtendedCameraControl.ToByteArray().CopyTo(property, 0);
            BitConverter.GetBytes(id).CopyTo(property, 16);
            BitConverter.GetBytes(operation).CopyTo(property, 20);
            return property;
        }

        public static async Task<string> TestLiveChanges()
        {
            var cameras = await FindCameras();
            if (cameras.Length == 0) return "No camera found.";
            var id = cameras[0].Id;
            var results = new List<string>();
            using (var capture = await Open(id, MediaCaptureSharingMode.ExclusiveControl))
            {
                foreach (var effect in Effects)
                {
                    var original = Read(capture.VideoDeviceController, effect);
                    if (original == null) { results.Add(effect.Name + ": unavailable"); continue; }
                    bool changed = false;
                    try
                    {
                        Toggle(capture.VideoDeviceController, effect, original);
                        changed = true;
                        var read = Read(capture.VideoDeviceController, effect);
                        results.Add(effect.Name + ": " + (read != null && effect.Enabled(read) != effect.Enabled(original) ? "verified" : "unchanged"));
                    }
                    catch (Exception error) { results.Add(effect.Name + ": " + error.Message); }
                    finally
                    {
                        if (changed) Write(capture.VideoDeviceController, effect, original, BitConverter.ToUInt64(original, 16));
                    }
                }
            }
            var blur = Effects[0];
            byte[] before;
            using (var capture = await Open(id, MediaCaptureSharingMode.ExclusiveControl))
            {
                before = Read(capture.VideoDeviceController, blur);
                if (before == null) return String.Join("\n", results);
                Toggle(capture.VideoDeviceController, blur, before);
            }
            Exception reopenError = null;
            try
            {
                using (var capture = await Open(id, MediaCaptureSharingMode.SharedReadOnly))
                {
                    var read = Read(capture.VideoDeviceController, blur);
                    results.Add("Blur in a fresh camera session: " +
                        (read != null && blur.Enabled(read) != blur.Enabled(before) ? "changed" : "original"));
                }
            }
            catch (Exception error) { reopenError = error; }
            using (var capture = await Open(id, MediaCaptureSharingMode.ExclusiveControl))
                Write(capture.VideoDeviceController, blur, before, BitConverter.ToUInt64(before, 16));
            if (reopenError != null) results.Add("Reopening the camera returned " + reopenError.Message);
            var received = new TaskCompletionSource<int>();
            using (var preview = await StudioPreview.Start(id, (sender, width, height, bytes) =>
            {
                received.TrySetResult(bytes.Length);
                sender.FrameDisplayed();
            }, sender => received.TrySetException(new InvalidOperationException("The camera preview failed."))))
            {
                if (await Task.WhenAny(received.Task, Task.Delay(5000)) != received.Task || await received.Task <= 0)
                    throw new InvalidOperationException("The in-app preview did not receive a camera frame.");
                results.Add("Live preview: verified frame delivery without saving frames.");
                foreach (var effect in Effects)
                {
                    byte[] original = Read(preview.Controls, effect);
                    if (original == null) continue;
                    try
                    {
                        Toggle(preview.Controls, effect, original);
                        byte[] applied = Read(preview.Controls, effect);
                        if (applied == null || effect.Enabled(applied) == effect.Enabled(original))
                            throw new InvalidOperationException(effect.Name + " didn't switch during preview.");
                        results.Add(effect.Name + " during preview: verified");
                    }
                    finally { Write(preview.Controls, effect, original, BitConverter.ToUInt64(original, 16)); }
                }
            }
            return String.Join("\n", results);
        }
    }
}
