using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Devices.Enumeration;
using System.Windows.Automation;
using Forms = System.Windows.Forms;

namespace Halo
{
    sealed partial class Widget
    {
        DeviceInformation[] studioCameras;
        DeviceInformation studioCamera;
        StudioPreview studioPreview;
        volatile bool studioPreviewVisible;
        VirtualCamera virtualCamera;
        Forms.NotifyIcon cameraTrayIcon;
        bool virtualCameraStarting;
        WriteableBitmap studioBitmap;
        Image studioImage;
        readonly Dictionary<StudioEffect, bool> studioEffects = new Dictionary<StudioEffect, bool>();
        bool studioFinding, studioStarting, chooseStudioCamera;
        int studioGeneration;
        string studioStatus;

        void ShowStudio()
        {
            QuickPageHeader("Studio effects");
            if (studioCameras == null)
                AddStudioMessage(studioStatus ?? (smokePath == null ? "Looking for cameras…" : "Select a camera to start its preview."));
            else if (studioCameras.Length == 0)
                AddStudioMessage("Windows didn't find a color camera.");
            else if (chooseStudioCamera)
            {
                AddQuickSection("CAMERA");
                var choices = new StackPanel();
                foreach (var camera in studioCameras)
                {
                    AddQuickRow(camera.Name, "Select", camera == studioCamera, () =>
                    {
                        studioCamera = camera;
                        chooseStudioCamera = false;
                        studioStatus = null;
                        ShowStudio();
                    }, choices);
                }
                body.Children.Add(new ScrollViewer { Content = choices, MaxHeight = 215, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            }
            else
            {
                if (studioCameras.Length > 1)
                    AddQuickRow(studioCamera.Name, "Change", false,
                        !studioStarting && studioPreview == null ? (Action)(() =>
                        {
                            chooseStudioCamera = true;
                            ShowStudio();
                        }) : null);
                else
                {
                    var title = Text(studioCamera.Name, 12, Soft, FontWeights.Medium);
                    title.Margin = new Thickness(3, 9, 3, 0);
                    body.Children.Add(title);
                }
                if (studioPreview == null)
                {
                    var start = Button(Text(studioStarting ? "Starting camera…" : "Start camera preview", 13, White, FontWeights.SemiBold),
                        "Start camera preview", "#395584CF", Edge, 39, Double.NaN, async () => await StartStudioPreview());
                    start.Margin = new Thickness(0, 10, 0, 0);
                    start.IsEnabled = !studioStarting;
                    body.Children.Add(start);
                }
                else
                {
                    studioImage = new Image { Source = studioBitmap, Stretch = Stretch.UniformToFill };
                    var preview = Card(studioImage, "#FF151A24", Edge, 12, 8);
                    preview.Height = 189;
                    preview.ClipToBounds = true;
                    body.Children.Add(preview);
                    foreach (var effect in StudioCamera.Effects)
                    {
                        bool active;
                        bool supported = studioEffects.TryGetValue(effect, out active);
                        AddQuickRow(effect.Name, supported ? (active ? "On" : "Off") : "—", active,
                            supported ? (Action)(() => SetStudioEffect(effect)) : null);
                    }
                    bool installed = VirtualCamera.IsInstalled();
                    var actions = Columns(-1, 8, -1);
                    actions.Margin = new Thickness(0, 8, 0, 0);
                    string calling = virtualCamera != null ? "Stop sharing" : virtualCameraStarting ? "Starting…" : "Use in calls";
                    var share = Button(Text(calling, 12, White, FontWeights.SemiBold), calling, "#395584CF", Edge, 34,
                        Double.NaN, async () =>
                        {
                            if (virtualCamera != null) { StopVirtualCamera(); ShowStudio(); }
                            else await StartVirtualCamera();
                        });
                    share.IsEnabled = installed && !virtualCameraStarting;
                    Place(actions, share, 0);
                    var stop = Button(Text("Stop camera", 12, Lilac, FontWeights.SemiBold), "Stop camera and preview",
                        Surface, Edge, 33, Double.NaN, () => { StopStudioPreview(); ShowStudio(); });
                    Place(actions, stop, 2);
                    body.Children.Add(actions);
                    if (!installed) AddStudioMessage("Install Halo Camera from the release ZIP to use the effects in calls.");
                }
                AddStudioMessage(studioStatus ?? (virtualCamera == null ? "Preview and adjust the effects here." :
                    "Halo Camera stays active while Halo is hidden. Use Stop camera when you’re done."));
            }
            studioPreviewVisible = !collapsed && !chooseStudioCamera && studioPreview != null && studioImage != null;
            Footer();
        }

        void AddStudioMessage(string message)
        {
            var label = Text(message, 11.5, Soft, FontWeights.Normal);
            label.TextWrapping = TextWrapping.Wrap;
            label.Margin = new Thickness(3, 10, 3, 2);
            body.Children.Add(label);
        }

        async void FindStudioCameras()
        {
            if (studioFinding || smokePath != null) return;
            studioFinding = true;
            studioStatus = null;
            try
            {
                string selectedId = studioCamera == null ? null : studioCamera.Id;
                studioCameras = await StudioCamera.FindCameras();
                studioCamera = studioCameras.FirstOrDefault(camera => camera.Id == selectedId) ?? studioCameras.FirstOrDefault();
            }
            catch (Exception) { studioStatus = "Windows couldn't list the cameras. Reopen this panel to try again."; }
            finally
            {
                studioFinding = false;
                if (!closed && page == "studio") ShowStudio();
            }
        }

        async Task StartStudioPreview()
        {
            if (studioCamera == null || studioStarting || studioPreview != null) return;
            studioStarting = true;
            studioStatus = null;
            int generation = studioGeneration;
            ShowStudio();
            try
            {
                var preview = await StudioPreview.Start(studioCamera.Id, OnStudioFrame, OnStudioFailure);
                if (closed || collapsed || page != "studio" || generation != studioGeneration)
                {
                    preview.Dispose();
                    return;
                }
                studioPreview = preview;
                RefreshStudioEffects();
            }
            catch (UnauthorizedAccessException)
            {
                if (generation == studioGeneration) studioStatus = "Windows denied camera access.";
            }
            catch (Exception)
            {
                if (generation == studioGeneration)
                    studioStatus = "The camera preview couldn't start. If another app is using the camera, close it and try again.";
            }
            finally
            {
                studioStarting = false;
                if (!closed && page == "studio") ShowStudio();
            }
        }

        void OnStudioFrame(StudioPreview source, int width, int height, byte[] pixels)
        {
            var bridge = Volatile.Read(ref virtualCamera);
            if (bridge != null) bridge.QueueFrame(width, height, pixels);
            if (!studioPreviewVisible)
            {
                source.FrameDisplayed();
                return;
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                try
                {
                    if (source != studioPreview || studioImage == null || collapsed || page != "studio") return;
                    if (studioBitmap == null || studioBitmap.PixelWidth != width || studioBitmap.PixelHeight != height)
                    {
                        studioBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                        studioImage.Source = studioBitmap;
                    }
                    studioBitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
                }
                finally { source.FrameDisplayed(); }
            }));
        }

        void OnStudioFailure(StudioPreview source)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (source != studioPreview) return;
                StopStudioPreview();
                studioStatus = "Windows ended the camera preview.";
                if (!closed && page == "studio") ShowStudio();
            }));
        }

        void RefreshStudioEffects()
        {
            studioEffects.Clear();
            foreach (var effect in StudioCamera.Effects)
            {
                try
                {
                    var payload = StudioCamera.Read(studioPreview.Controls, effect);
                    if (payload != null) studioEffects[effect] = effect.Enabled(payload);
                }
                catch (Exception) { }
            }
        }

        void SetStudioEffect(StudioEffect effect)
        {
            try
            {
                var controls = studioPreview.Controls;
                var current = StudioCamera.Read(controls, effect);
                if (current == null) throw new InvalidOperationException();
                bool enabled = effect.Enabled(current);
                StudioCamera.Toggle(controls, effect, current);
                RefreshStudioEffects();
                bool applied;
                studioStatus = studioEffects.TryGetValue(effect, out applied) && applied != enabled ?
                    null : "Windows didn't confirm the " + effect.Name.ToLowerInvariant() + " change.";
            }
            catch (Exception) { studioStatus = "Windows couldn't change " + effect.Name.ToLowerInvariant() + "."; }
            ShowStudio();
        }

        void StopStudioPreview()
        {
            studioGeneration++;
            StopVirtualCamera();
            var preview = studioPreview;
            studioPreview = null;
            studioPreviewVisible = false;
            if (studioImage != null) studioImage.Source = null;
            studioImage = null;
            studioBitmap = null;
            studioEffects.Clear();
            studioStatus = null;
            if (preview != null) preview.Dispose();
        }

        async Task StartVirtualCamera()
        {
            if (virtualCameraStarting || virtualCamera != null || studioPreview == null) return;
            virtualCameraStarting = true;
            studioStatus = null;
            int generation = studioGeneration;
            ShowStudio();
            try
            {
                var bridge = await Task.Run((Func<VirtualCamera>)VirtualCamera.Start);
                if (closed || studioPreview == null || generation != studioGeneration)
                {
                    await Task.Run((Action)bridge.Dispose);
                    return;
                }
                Volatile.Write(ref virtualCamera, bridge);
                ShowCameraTrayIcon();
                UpdateCameraIndicator();
            }
            catch (Exception error)
            {
                if (generation == studioGeneration)
                {
                    StopVirtualCamera();
                    studioStatus = "Halo Camera couldn’t start. " + error.Message;
                }
            }
            finally
            {
                virtualCameraStarting = false;
                if (!closed && page == "studio") ShowStudio();
            }
        }

        void StopVirtualCamera()
        {
            var bridge = Interlocked.Exchange(ref virtualCamera, null);
            if (bridge != null) Task.Run((Action)bridge.Dispose);
            if (cameraTrayIcon != null)
            {
                var trayMenu = cameraTrayIcon.ContextMenuStrip;
                cameraTrayIcon.Dispose();
                trayMenu.Dispose();
                cameraTrayIcon = null;
            }
            UpdateCameraIndicator();
            studioStatus = null;
        }

        void ShowCameraTrayIcon()
        {
            var trayMenu = new Forms.ContextMenuStrip();
            trayMenu.Items.Add("Stop camera", null, (s, e) =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    StopStudioPreview();
                    if (IsVisible && page == "studio") ShowStudio();
                })));
            cameraTrayIcon = new Forms.NotifyIcon
            {
                ContextMenuStrip = trayMenu,
                Text = "Halo Camera is active",
                Icon = System.Drawing.SystemIcons.Information
            };
            cameraTrayIcon.Visible = true;
        }

        async Task TestCameraTrayStop()
        {
            if (cameraTrayIcon == null || !cameraTrayIcon.Visible)
                throw new InvalidOperationException("The active camera has no notification-area control.");
            cameraTrayIcon.ContextMenuStrip.Items[0].PerformClick();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (studioPreview != null || virtualCamera != null || cameraTrayIcon != null)
                throw new InvalidOperationException("The notification-area control didn't stop the camera.");
        }

        void UpdateCameraIndicator()
        {
            if (!collapsed) return;
            bool sharing = virtualCamera != null;
            collapse.Background = Brush(sharing ? "#4A38C19A" : null);
            collapse.ToolTip = sharing ? "Halo Camera is sharing · Expand widget" : "Expand widget";
            AutomationProperties.SetName(collapse, (string)collapse.ToolTip);
        }

        public async Task TestStudioPage()
        {
            OpenPage("studio");
            for (int attempt = 0; studioCamera == null && attempt < 25; attempt++) await Task.Delay(100);
            if (studioCamera == null) throw new InvalidOperationException("The Studio page didn't find a camera.");
            string id = studioCamera.Id;
            await StartStudioPreview();
            for (int attempt = 0; studioBitmap == null && attempt < 40; attempt++) await Task.Delay(100);
            if (studioBitmap == null || studioEffects.Count == 0)
                throw new InvalidOperationException("The Studio page didn't display a live preview and effects.");
            SetCollapsed(true);
            if (studioPreview != null || studioBitmap != null || studioEffects.Count != 0)
                throw new InvalidOperationException("The Studio page retained its camera session after collapsing.");
            using (await StudioCamera.Open(id, Windows.Media.Capture.MediaCaptureSharingMode.ExclusiveControl)) { }
        }

        public async Task TestStudioCall()
        {
            OpenPage("studio");
            for (int attempt = 0; studioCamera == null && attempt < 25; attempt++) await Task.Delay(100);
            if (studioCamera == null) throw new InvalidOperationException("No physical camera was found.");
            await StartStudioPreview();
            if (studioPreview == null || studioEffects.Count == 0)
                throw new InvalidOperationException("The physical camera preview or effects were unavailable.");
            await StartVirtualCamera();
            var bridge = virtualCamera;
            if (bridge == null) throw new InvalidOperationException(studioStatus ?? "Halo Camera didn't start.");
            try
            {
                SetCollapsed(true);
                if (virtualCamera != bridge || studioPreview == null)
                    throw new InvalidOperationException("Collapsing the widget stopped call sharing.");
                if (cameraTrayIcon == null || !cameraTrayIcon.Visible)
                    throw new InvalidOperationException("The active camera has no notification-area control.");
                var camera = await VirtualCamera.FindDevice();
                var received = new TaskCompletionSource<bool>();
                using (await StudioPreview.Start(camera.Id, (source, width, height, bytes) =>
                {
                    if (bridge.HasSentFrame) received.TrySetResult(true);
                    source.FrameDisplayed();
                }, source => received.TrySetException(new InvalidOperationException("The virtual camera stopped."))))
                {
                    if (await Task.WhenAny(received.Task, Task.Delay(7000)) != received.Task)
                        throw new InvalidOperationException("No frame reached the virtual camera while Halo was collapsed.");
                    await received.Task;
                }
                await TestCameraTrayStop();
            }
            finally { StopStudioPreview(); }
        }
    }
}
