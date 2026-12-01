#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace InterviewCopilot
{
    public partial class MainWindow
    {
        // Developer builds only: REPLYSIS_TEST_WINDOW_TOUR=<folder> opens every window and menu the app has, one at a time,
        // so a script can photograph each the way a screen share sees it (the Windows 10 hiding check, 2026-12-01: Windows 10
        // refuses to hide a see-through window, and a test on Windows 11 alone cannot show that). Each step is written to
        // step.txt as "<n> <name> [x y]", where x y is a point on screen for the script to hover or right-click; the script
        // answers with ack-<n>.txt. Never compiled into a release build.
        private async void ArmWindowTour()
        {
            string? dir = Environment.GetEnvironmentVariable("REPLYSIS_TEST_WINDOW_TOUR");
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                Directory.CreateDirectory(dir);
                await Task.Delay(8000);   // start-up finishes first: the hiding self-test and the overlay
                int n = 0;
                async Task Step(string name, FrameworkElement? point = null)
                {
                    n++;
                    string where = "";
                    if (point != null && point.IsVisible)
                    {
                        Point p = point.PointToScreen(new Point(point.ActualWidth / 2, point.ActualHeight / 2));
                        where = $" {(int)p.X} {(int)p.Y}";
                    }
                    await Task.Delay(1200);   // drawn and hidden (the guard's sweep runs every second)
                    File.WriteAllText(Path.Combine(dir, "step.txt"), $"{n} {name}{where}");
                    DebugWindow.Log("TOUR", $"step {n}: {name}{where}");
                    string ack = Path.Combine(dir, $"ack-{n}.txt");
                    for (int i = 0; i < 150 && !File.Exists(ack); i++) await Task.Delay(200);
                }

                await Step("main");
                await Step("tooltip", TourDescendants(this).OfType<FrameworkElement>()
                    .FirstOrDefault(e => e.ToolTip != null && e.IsVisible && e.ActualWidth > 8 && e.ActualHeight > 8));
                await Step("right-click", await TourTextBox(this));

                ToggleProfileDropdown(ProfileBadge);
                await Step("profile-menu");
                ProfileDropdownPopup.IsOpen = false;

                BuildModeMenu();
                ModeMenuPopup.PlacementTarget = ModeMenuPill;
                ModeMenuPopup.IsOpen = true;
                await Step("mode-menu");
                ModeMenuPopup.IsOpen = false;

                SavedResumesBtn_Click(this, new RoutedEventArgs());
                await Step("saved-resumes");
                SavedResumesPopup.IsOpen = false;

                _ = OpenCreditsDetailsAsync();
                await Step("credits");
                _creditsWindow?.Close();

                var settings = new SettingsWindow(_audioDeviceId) { Owner = this };
                settings.Show();
                await Step("settings");
                var combo = TourDescendants(settings).OfType<ComboBox>().FirstOrDefault(c => c.IsVisible && c.IsEnabled);
                if (combo != null) { combo.IsDropDownOpen = true; await Step("settings-dropdown"); combo.IsDropDownOpen = false; }
                await Step("settings-right-click", await TourTextBox(settings));
                settings.Close();

                var stories = new StoryBankWindow { Owner = this };
                stories.Show();
                await Step("story-bank");
                await Step("story-right-click", await TourTextBox(stories));
                stories.Close();

                var dialog = StealthDialog.Create(this, "Window check", "A test message from the developer build.");
                dialog.Show();
                await Step("message");
                dialog.Close();

                var update = new UpdateRequiredWindow("9.9.9");
                update.Show();
                await Step("update-window");
                update.Close();

                var picker = new RegionCaptureWindow();
                picker.Show();
                await Step("region-picker");
                picker.Close();

                EnterCompactMode("tour");
                await Step("compact");
                if (answerWindow != null)
                {
                    BuildModeMenuInto(answerWindow.CompactModeRows, () => answerWindow?.CloseModeMenu(), compact: true);
                    answerWindow.CompactModePopup.IsOpen = true;
                    await Step("compact-menu");
                    answerWindow.CloseModeMenu();
                }
                ExitCameraMode();
                await Step("done");
            }
            catch (Exception ex)
            {
                DebugWindow.Log("TOUR", "stopped: " + ex);
                try { File.WriteAllText(Path.Combine(dir!, "step.txt"), "999 failed " + ex.Message.Replace('\n', ' ')); } catch { }
            }
        }

        /// <summary>A text box in the window, scrolled into view, whose middle is inside the window; or null.</summary>
        private static async Task<TextBox?> TourTextBox(Window window)
        {
            var boxes = TourDescendants(window).OfType<TextBox>().Where(b => b.IsVisible && b.IsEnabled && b.ActualWidth >= 40 && b.ActualHeight >= 10).ToList();
            DebugWindow.Log("TOUR", $"{window.GetType().Name}: {boxes.Count} text boxes");
            foreach (var box in boxes)
            {
                box.BringIntoView();
                await Task.Delay(400);
                window.UpdateLayout();
                Point mid = box.TranslatePoint(new Point(Math.Min(60, box.ActualWidth / 2), Math.Min(14, box.ActualHeight / 2)), window);
                if (mid.X >= 8 && mid.Y >= 8 && mid.X <= window.ActualWidth - 8 && mid.Y <= window.ActualHeight - 8) return box;
            }
            return null;
        }

        private static IEnumerable<DependencyObject> TourDescendants(DependencyObject root)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var d in TourDescendants(child)) yield return d;
            }
        }
    }
}
#endif
