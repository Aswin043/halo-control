using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Halo
{
    sealed partial class Widget
    {
        Button airplaneControl, nightControl;
        bool? airplaneState, nightState;
        bool readingQuickControls, airplaneBusy, nightBusy;

        async Task ReadQuickControls()
        {
            if (closed || collapsed || page != "main" || readingQuickControls || smokePath != null) return;
            readingQuickControls = true;
            try
            {
                var state = await Task.Run(() => new[] { TryRead(AirplaneMode.Read), TryRead(NightLight.Read) });
                if (!airplaneBusy) airplaneState = state[0];
                if (!nightBusy) nightState = state[1];
                if (!closed) UpdateQuickControls();
            }
            finally { readingQuickControls = false; }
        }

        static bool? TryRead(Func<bool> read)
        {
            try { return read(); }
            catch (Exception) { return null; }
        }

        void UpdateQuickControls()
        {
            if (page != "main") return;
            SetUtilityState(airplaneControl, "Airplane mode", airplaneState, airplaneBusy);
            SetUtilityState(nightControl, "Night light", nightState, nightBusy);
        }

        void SetUtilityState(Button button, string label, bool? state, bool busy)
        {
            if (state == true) button.Background = Material(68, "#F4506E9E", "#F02E4267");
            else button.Background = Brush("Transparent");
            ((TextBlock)((StackPanel)button.Content).Children[0]).Foreground = Brush(state == true ? Lilac : Soft);
            string status = label + (state == true ? " on" : state == false ? " off" : "");
            AutomationProperties.SetName(button, status);
            button.IsEnabled = !busy;
        }

        async Task ToggleQuickControl(bool airplane)
        {
            if (airplane ? airplaneBusy : nightBusy) return;
            if (airplane) airplaneBusy = true;
            else nightBusy = true;
            notice.Visibility = Visibility.Collapsed;
            UpdateQuickControls();
            try
            {
                if (airplane)
                {
                    bool? before = airplaneState;
                    airplaneState = await Task.Run((Func<bool>)AirplaneMode.Toggle);
                    if (before == airplaneState) await Task.Delay(250);
                    airplaneState = await Task.Run((Func<bool>)AirplaneMode.Read);
                    if (before == airplaneState) ShowNotice("Windows kept airplane mode in its current state.");
                    await ReadMedia();
                }
                else nightState = await Task.Run((Func<bool>)NightLight.Toggle);
            }
            catch (Exception)
            {
                ShowNotice(airplane ? "Windows couldn't change airplane mode." :
                    "Windows couldn't change Night light on this display.");
            }
            finally
            {
                if (airplane) airplaneBusy = false;
                else nightBusy = false;
                if (!closed) UpdateQuickControls();
            }
        }

        void QuickPageHeader(string title)
        {
            body.Children.Clear();
            body.Children.Add(PanelHeading(title, () => OpenPage("main")));
        }

        void AddQuickSection(string title)
        {
            var heading = Text(title, 10.5, Soft, FontWeights.SemiBold);
            heading.Margin = new Thickness(3, 12, 0, 1);
            body.Children.Add(heading);
        }

        void AddQuickRow(string label, string status, bool active, Action action, Panel destination = null)
        {
            var row = Columns(-1, 65);
            row.Margin = new Thickness(3, 6, 3, 6);
            var name = Text(label, 13, White, FontWeights.Medium);
            name.VerticalAlignment = VerticalAlignment.Center;
            Place(row, name, 0);
            var button = Button(Text(status, 11, active ? "#132D50" : Lilac, FontWeights.SemiBold),
                label + " " + status, active ? Lilac : "#387BA6D3", Edge, 29, 60, action ?? (() => { }));
            button.Template = detailButtons;
            if (action != null) Place(row, button, 1);
            else Place(row, Text("Unavailable", 11, Soft, FontWeights.Normal), 1);
            (destination ?? body).Children.Add(DividedRow(row));
        }

        void ShowAccessibility()
        {
            QuickPageHeader("Accessibility");
            AddQuickSection("KEYBOARD");
            foreach (var setting in AccessibilityControls.All)
            {
                bool? state = TryRead(() => AccessibilityControls.Read(setting));
                AddQuickRow(setting.Name, state == true ? "On" : state == false ? "Off" : "—", state == true, state.HasValue ? (Action)(() =>
                {
                    try
                    {
                        notice.Visibility = Visibility.Collapsed;
                        AccessibilityControls.Toggle(setting);
                        ShowAccessibility();
                    }
                    catch (Exception) { ShowNotice("Windows couldn't change " + setting.Name.ToLowerInvariant() + "."); }
                }) : null);
            }
            AddQuickSection("TOOLS");
            AddQuickRow("Magnifier", "Open", false, () => StartAccessibleTool("Magnify.exe"));
            AddQuickRow("On-screen keyboard", "Open", false, () => StartAccessibleTool("osk.exe"));
            AddQuickRow("Narrator", "Open", false, () => StartAccessibleTool("Narrator.exe"));
            Footer();
        }

        void StartAccessibleTool(string tool)
        {
            try { AccessibilityControls.OpenTool(tool); }
            catch (Exception) { ShowNotice("Windows couldn't open that accessibility tool."); }
        }

        static async Task<string> ProbeQuickControls()
        {
            var lines = new List<string>();
            foreach (var probe in new[]
            {
                Tuple.Create("Airplane mode", (Func<bool>)AirplaneMode.Read),
                Tuple.Create("Night light", (Func<bool>)NightLight.Read)
            })
                try { lines.Add(probe.Item1 + ": " + await Task.Run(probe.Item2)); }
                catch (Exception e) { lines.Add(probe.Item1 + ": " + e.Message); }
            lines.AddRange(AccessibilityControls.All.Select(setting =>
                setting.Name + ": " + TryRead(() => AccessibilityControls.Read(setting))));
            try { lines.Add("Available color cameras: " + (await StudioCamera.FindCameras()).Length); }
            catch (Exception e) { lines.Add("Cameras: " + e.Message); }
            return "\n" + String.Join("\n", lines);
        }
    }
}
