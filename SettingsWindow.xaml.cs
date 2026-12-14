using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace InterviewCopilot
{
    public partial class SettingsWindow : Window
    {
        // A clean install has no config.json, so every first run uses this value.
        // It must be the live domain: the old one no longer serves the site.
        private const string DefaultBackendUrl = "https://replysis.com";
        public bool SettingsChanged { get; set; } = false;
        public int SelectedDeviceIndex { get; set; } = -1;
        // What the user actually picked. The index is a position in a list
        // Windows reorders; the name is the thing they chose.
        public string SelectedDeviceName { get; set; } = "";
        private List<int> deviceIndices = new List<int>();

        // ── Config file — persists in AppData ──
        private static string ConfigDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InterviewCopilot");

        private static string ConfigPath => Path.Combine(ConfigDir, "config.json");

        // ── Model definitions (index matches ComboBox order in XAML) ──
        public static readonly string[] ModelIds = {
            "gpt-4.1",                    // 0 — Best quality
            "gpt-4o-mini",                // 1 — Fast + cheap
            "gpt-4o",                     // 2 — Balanced
            // Groq shut down the Llama models on 2026-08-16. The backend picks the
            // real model; this list only labels session records, so it has to match
            // or every saved session is stamped with a model that no longer exists.
            "openai/gpt-oss-20b",         // 3 — Groq fast
            "gemini-2.0-flash",           // 4 — Google
        };

        public static readonly string[] ModelEndpoints = {
            "https://api.openai.com/v1/chat/completions",       // 0
            "https://api.openai.com/v1/chat/completions",       // 1
            "https://api.openai.com/v1/chat/completions",       // 2
            "https://api.groq.com/openai/v1/chat/completions",  // 3
            "https://generativelanguage.googleapis.com/v1beta/", // 4
        };

        // ═══════════════════════════════════════════════════════════════
        // CONSTRUCTOR
        // ═══════════════════════════════════════════════════════════════
        // Groq = model index 3, OpenAI GPT-4o = model index 2
        private const int IdxGroq   = 3;
        private const int IdxOpenAi = 2;
        private const double PreferredDialogWidth = 460;
        private const double PreferredDialogHeight = 560;
        private const double OwnerInset = 32;
        public SettingsWindow(int currentDeviceId)
        {
            InitializeComponent();
            SeeThroughWindow.Prepare(this);   // Windows 10 hides only non-layered windows from a screen share
            // Same glass as the main window, from the same stored setting.
            // Every window painted its own solid near-black before this, so
            // opening one dropped an opaque slab on top of a translucent app.
            Glass.Apply(this, RootGlass);
            try { WindowStealth.SetStealthMode(this, GetStealthMode()); } catch { }
            Loaded += SettingsWindow_Loaded;
            LoadDevices();

            var cfg = LoadConfig();

            // The saved mic is found by its name first. Device numbers change between runs (a device plugged in, a
            // loopback listed), so the number alone showed "CABLE Output" while the app was listening to the Intel
            // mic the owner had chosen, and pressing Save would have moved it to the cable (2026-12-13).
            int byName = MicListPosition(AudioDeviceCombo.Items.Cast<object>().Select(o => o?.ToString() ?? "").ToList(),
                                         cfg.AudioDeviceName ?? "");
            if (byName > -1)
                AudioDeviceCombo.SelectedIndex = byName;
            else if (currentDeviceId > -1)
                for (int i = 0; i < deviceIndices.Count; i++)
                    if (deviceIndices[i] == currentDeviceId) { AudioDeviceCombo.SelectedIndex = i; break; }

            BackendUrlBox.Text      = cfg.BackendUrl        ?? "";
            CoopilotEmailBox.Text   = cfg.CoopilotEmail     ?? "";
            TempSlider.Value        = cfg.Temperature;

            // Session type. The cards were greyed out and overridden whenever
            // Auto was on, because Auto used to force the audio source, and a
            // notice had to explain that the setting on screen was not the
            // setting in effect. Auto no longer touches audio, so the choice is
            // always the user's and always live.
            MicCaptureCheckBox.IsChecked = cfg.MicCaptureEnabled;
            UpdateMicSafetyTip();
            CloudSyncCheckBox.IsChecked = cfg.CloudSyncEnabled;
            StealthCheckBox.IsChecked   = cfg.StealthMode;
            WatchScreenCheckBox.IsChecked = cfg.WatchScreenEnabled;
            SaveAudioCheckBox.IsChecked   = cfg.SaveSessionAudio;
            ScreenKeysCheckBox.IsChecked  = cfg.ScreenKeysEverywhere;
            PlainSpaceCheckBox.IsChecked = cfg.PlainSpaceEverywhere;
            PhoneOnlyCheckBox.IsChecked = cfg.PhoneOnly;
            SystemProxyCheckBox.IsChecked = cfg.UseSystemProxy;

            LoadLanguages(cfg.TranscriptLanguage);

            double sharedSliderVal = Math.Clamp(1 + (cfg.MainWindowOpacity - 0.50) / 0.50 * 99, 1, 100);
            MainOpacitySlider.Value    = Math.Round(sharedSliderVal);
            OverlayOpacitySlider.Value = Math.Round(sharedSliderVal);


            // About
            // On an installed copy this is the package version the updater
            // compares against, so the number here is the one that decides whether
            // an update is offered.
            VersionLabel.Text      = UpdateService.CurrentVersion;
            AccountLabel.Text      = UserSession.IsLoggedIn
                                         ? (UserSession.Email ?? "Signed in")
                                         : "Free trial (not signed in)";
            // Always use real credit count from backend — guests get 100/month tracked by device ID
            if (UserSession.IsUnlimited)
                CreditsAboutLabel.Text = "Unlimited";
            else if (UserSession.Credits > 0)
                CreditsAboutLabel.Text = $"{PlanFacts.Answers(UserSession.Credits)} left";
            else
                CreditsAboutLabel.Text = UserSession.IsLoggedIn ? "0 left" : "Loading...";
            SignInSettingsBtn.Visibility = UserSession.IsLoggedIn
                                         ? Visibility.Collapsed : Visibility.Visible;
        }

        private void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
        {
            double availableWidth = SystemParameters.WorkArea.Width - OwnerInset;
            double availableHeight = SystemParameters.WorkArea.Height - OwnerInset;

            if (Owner != null && Owner.ActualWidth > 0 && Owner.ActualHeight > 0)
            {
                availableWidth = Math.Min(availableWidth, Owner.ActualWidth - OwnerInset);
                availableHeight = Math.Min(availableHeight, Owner.ActualHeight - OwnerInset);
            }

            MaxWidth = Math.Max(MinWidth, availableWidth);
            MaxHeight = Math.Max(MinHeight, availableHeight);
            Width = Math.Min(PreferredDialogWidth, MaxWidth);
            Height = Math.Min(PreferredDialogHeight, MaxHeight);
        }

        // ═══════════════════════════════════════════════════════════════
        // AUDIO DEVICES
        // ═══════════════════════════════════════════════════════════════
        private void LoadDevices()
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "devices.txt");
                if (!File.Exists(path))
                    path = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "InterviewCopilot", "devices.txt");
                if (File.Exists(path))
                {
                    var lines = File.ReadAllLines(path);
                    foreach (var line in lines)
                    {
                        var parts = line.Split('|', 2);
                        // Guard: skip malformed lines — int.Parse would throw and abort ALL devices
                        if (parts.Length >= 2 && int.TryParse(parts[0].Trim(), out int deviceIndex))
                        {
                            string name = parts[1].Trim();
                            // Hide legacy MME passthroughs — they aren't real capture devices
                            // and cause the engine to close/restart mid-session. Keeping the
                            // list to real microphones is both more stable and more premium.
                            string lower = name.ToLowerInvariant();
                            if (lower.Contains("sound mapper") || lower.Contains("primary sound capture"))
                                continue;
                            deviceIndices.Add(deviceIndex);
                            // Add plain strings (not ComboBoxItem objects) so the dark
                            // themed item styling actually applies.
                            AudioDeviceCombo.Items.Add(name);
                        }
                    }
                    if (AudioDeviceCombo.SelectedIndex == -1 && AudioDeviceCombo.Items.Count > 0)
                        AudioDeviceCombo.SelectedIndex = 0;
                }
                else
                {
                    AudioDeviceCombo.Items.Add("No devices found (start the app first)");
                }
            }
            catch (Exception ex) { DebugWindow.Log("SETTINGS", $"LoadDevices failed: {ex.Message}"); }
        }

        // Interview languages offered in Settings. Left = display name, Right = Speechmatics
        // language code passed to the engine (--language). Kept to widely-used, well-supported
        // languages; extend this list to add more.
        // Languages the engine can transcribe. Most run on Speechmatics ("enhanced"
        // operating point). Telugu (and other Speechmatics-gaps) are routed to Sarvam AI
        // by the engine — those need a Sarvam API key set in config.
        private static readonly (string Name, string Code)[] Languages =
        {
            ("English",              "en"),
            ("Hindi",                "hi"),
            ("Tamil",                "ta"),
            ("Bengali",              "bn"),
            ("Marathi",              "mr"),
            ("Urdu",                 "ur"),
            ("Spanish",              "es"),
            ("French",               "fr"),
            ("German",               "de"),
            ("Portuguese",           "pt"),
            ("Italian",              "it"),
            ("Mandarin Chinese",     "cmn"),
            ("Japanese",             "ja"),
            ("Korean",               "ko"),
            ("Arabic",               "ar"),
            ("Russian",              "ru"),
        };

        private void LoadLanguages(string savedCode)
        {
            try
            {
                LanguageCombo.Items.Clear();
                int selected = 0;
                for (int i = 0; i < Languages.Length; i++)
                {
                    LanguageCombo.Items.Add(Languages[i].Name);
                    if (string.Equals(Languages[i].Code, savedCode, StringComparison.OrdinalIgnoreCase))
                        selected = i;
                }
                LanguageCombo.SelectedIndex = selected;
            }
            catch (Exception ex) { DebugWindow.Log("SETTINGS", $"LoadLanguages failed: {ex.Message}"); }
        }

        private string SelectedLanguageCode()
        {
            int i = LanguageCombo.SelectedIndex;
            return (i >= 0 && i < Languages.Length) ? Languages[i].Code : "en";
        }

        // ═══════════════════════════════════════════════════════════════
        // EVENT HANDLERS
        // ═══════════════════════════════════════════════════════════════



        private static void ApplyCardStyle(System.Windows.Controls.Border card,
                                           System.Windows.Shapes.Ellipse dot, bool selected)
        {
            card.Background = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                    selected ? "#18FFFFFF" : "#0AFFFFFF"));
            card.BorderBrush = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                    selected ? "#40FFFFFF" : "#18FFFFFF"));
            card.BorderThickness = new Thickness(1);
            dot.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }

        public bool SignInRequested { get; private set; } = false;

        private void SignInSettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            SignInRequested = true;
            this.Close();
        }

        private async void CheckUpdatesBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as System.Windows.Controls.Button;
            if (btn != null) { btn.IsEnabled = false; btn.Content = "Checking..."; }

            string current = InstalledVersion();

            // A Store install is updated by the Store, and deliberately not from
            // here: an update swaps the package and closes the app to do it, so
            // offering it from a window the user opened mid-session is exactly
            // the interruption this product cannot afford. The check that can
            // act runs at launch, before anybody is using anything.
            if (AppUpdates.Current == AppUpdates.Channel.Store)
            {
                try
                {
                    StealthDialog.Show(this, "Replysis AI",
                        $"Replysis {AppUpdates.CurrentVersion} is installed.\n\n" +
                        "Updates are installed by the Microsoft Store, and a required " +
                        "update is offered the next time you open Replysis. Nothing " +
                        "will interrupt you while the app is open.");
                }
                finally
                {
                    if (btn != null) { btn.IsEnabled = true; btn.Content = "Check for Updates..."; }
                }
                return;
            }

            // An installed copy updates itself, so the button downloads the new
            // version rather than pointing the user at a website and leaving them
            // to reinstall by hand.
            if (UpdateService.IsManaged)
            {
                try
                {
                    if (btn != null) btn.Content = "Downloading...";
                    var (outcome, staged) = await UpdateService.CheckForUpdateAsync();

                    // A failed check and "nothing newer" used to share one null, so a
                    // dropped connection told the user they were up to date.
                    if (outcome == UpdateService.UpdateCheckOutcome.Failed || staged == null)
                    {
                        if (outcome == UpdateService.UpdateCheckOutcome.UpToDate)
                            StealthDialog.Show(this, "Replysis AI",
                                $"You are up to date ({UpdateService.CurrentVersion}).");
                        else
                            ShowUpdateCheckFailed(UpdateService.CurrentVersion);
                        return;
                    }

                    // Restarting is offered, never taken. Someone may be sitting in
                    // an interview with this window open.
                    bool restart = StealthDialog.Confirm(this,
                        "Update Ready",
                        $"Replysis {staged} has been downloaded and is ready.\n\n" +
                        "Restart Replysis now to update? If not, it installs by itself " +
                        "the next time you open Replysis.", "Restart now", "Later");

                    if (restart)
                    {
                        Close();
                        AppUpdates.RestartToUpdate();
                    }
                }
                finally
                {
                    if (btn != null) { btn.IsEnabled = true; btn.Content = "Check for Updates..."; }
                }
                return;
            }

            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
                // The release feed file, never the GitHub API (60 an hour per shared address; 2026-10-22).
                using var req = new System.Net.Http.HttpRequestMessage(
                    System.Net.Http.HttpMethod.Get, UpdateService.LatestFeedUrl + "/releases.win.json");
                req.Headers.TryAddWithoutValidation("User-Agent", "Replysis-Win");

                using var resp = await SharedHttpClient.Http.SendAsync(req, cts.Token);

                // A failed call is reported as a failed call. Falling through to
                // the comparison here is how this used to answer "up to date"
                // after GitHub returned an error.
                if (!resp.IsSuccessStatusCode)
                {
                    DebugWindow.Log("UPDATE", $"Release lookup failed: HTTP {(int)resp.StatusCode}");
                    ShowUpdateCheckFailed(current);
                    return;
                }

                string json = await resp.Content.ReadAsStringAsync(cts.Token);
                using var doc = System.Text.Json.JsonDocument.Parse(json);

                string? latest = null;
                if (doc.RootElement.TryGetProperty("Assets", out var assets) && assets.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var a in assets.EnumerateArray())
                        if (a.TryGetProperty("Version", out var v) && v.GetString() is string ver &&
                            (latest == null || IsVersionNewer(ver, latest)))
                            latest = ver;

                if (latest == null)
                {
                    DebugWindow.Log("UPDATE", "The release feed listed no version");
                    ShowUpdateCheckFailed(current);
                    return;
                }

                if (IsVersionNewer(latest, current))
                {
                    bool open = StealthDialog.Confirm(this,
                        "Update Available",
                        $"A new version is available: {latest}\nYou have {current}.\n\n" +
                        "Open the download page now?", "Open page", "Later");
                    if (open) AppUpdates.OpenDownloadPage();
                }
                else
                {
                    StealthDialog.Show(this, "Replysis AI", $"You are up to date ({current}).");
                }
            }
            catch (Exception ex)
            {
                DebugWindow.Log("UPDATE", $"Update check failed: {ex.GetType().Name}");
                ShowUpdateCheckFailed(current);
            }
            finally
            {
                if (btn != null) { btn.IsEnabled = true; btn.Content = "Check for Updates..."; }
            }
        }

        // Never claims a verdict it does not have.
        private void ShowUpdateCheckFailed(string current)
        {
            StealthDialog.Show(this, "Replysis AI",
                $"We could not check for updates just now. You have {current}.\n\n" +
                "Replysis is still fully usable. Please try again later.");
        }

        /// <summary>
        /// Current releases are tagged <c>v1.0.19</c>. Older releases used the
        /// <c>windows-v1.0.11.0</c> form, so both shapes remain valid. Any other
        /// tag is ignored rather than compared against the installed version.
        /// </summary>
        internal static string? ParseWindowsReleaseTag(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;

            string value = tag.Trim();
            const string legacyPrefix = "windows-v";
            if (value.StartsWith(legacyPrefix, StringComparison.OrdinalIgnoreCase))
                value = value.Substring(legacyPrefix.Length);
            else if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(1);
            else
                return null;

            return Version.TryParse(value, out Version? parsed) ? parsed.ToString() : null;
        }

        /// <summary>
        /// The shipping version. AssemblyVersion is set from the .csproj and is
        /// kept equal to the Identity version in Package.appxmanifest, so this
        /// is the number the user actually has installed.
        /// </summary>
        internal static string InstalledVersion()
        {
            Version? v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            return v?.ToString(4) ?? "0.0.0.0";
        }

        private void TempSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TempLabel != null) TempLabel.Text = e.NewValue.ToString("F1");
        }
        private void MainOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (MainOpacityLabel != null) MainOpacityLabel.Text = $"{(int)e.NewValue}%";
        }
        private void OverlayOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (OverlayOpacityLabel != null) OverlayOpacityLabel.Text = $"{(int)e.NewValue}%";
        }

        private void SaveBtn_Click(object sender, RoutedEventArgs e)
        {
            // A microphone missing from the list (unplugged while Settings is open) keeps the one chosen before.
            bool micPicked = AudioDeviceCombo.SelectedIndex > -1 && deviceIndices.Count > AudioDeviceCombo.SelectedIndex;
            if (micPicked)
            {
                SelectedDeviceIndex = deviceIndices[AudioDeviceCombo.SelectedIndex];
                SelectedDeviceName  = AudioDeviceCombo.SelectedItem?.ToString() ?? "";
            }

            // Start from what is stored, not a blank AppConfig: settings that are not on this form (Keep on top, Detailed
            // answers, the opacity move marker, the Sarvam key) were reset on every save. A copy, so a failed save leaves
            // the settings in use untouched.
            var cfg = CopyConfig(LoadConfig());
            // The model picker was removed: the backend chooses the model and ignores
            // this value. It now only feeds the provider label and a log header.
            cfg.ModelIndex        = IdxGroq;
            cfg.BackendUrl        = BackendUrlBox.Text?.Trim()       ?? "";
            cfg.CoopilotEmail     = CoopilotEmailBox.Text?.Trim()    ?? "";
            cfg.Temperature       = Math.Round(TempSlider.Value, 1);
            cfg.MainWindowOpacity = Math.Round(0.50 + (MainOpacitySlider.Value - 1) / 99.0 * 0.50, 3);
            cfg.OverlayOpacity    = cfg.MainWindowOpacity;
            cfg.MicCaptureEnabled = MicCaptureCheckBox.IsChecked == true;
            if (micPicked)
            {
                cfg.AudioDeviceIndex = SelectedDeviceIndex;   // persist the chosen mic across restarts
                cfg.AudioDeviceName  = SelectedDeviceName;    // and the name, which outlives the number
            }
            cfg.CloudSyncEnabled     = CloudSyncCheckBox.IsChecked == true;
            cfg.StealthMode          = StealthCheckBox.IsChecked == true;
            cfg.WatchScreenEnabled   = WatchScreenCheckBox.IsChecked == true;
            cfg.SaveSessionAudio     = SaveAudioCheckBox.IsChecked == true;
            cfg.ScreenKeysEverywhere = ScreenKeysCheckBox.IsChecked == true;
            cfg.PlainSpaceEverywhere = PlainSpaceCheckBox.IsChecked == true;
            cfg.PhoneOnly            = PhoneOnlyCheckBox.IsChecked == true;
            cfg.UseSystemProxy       = SystemProxyCheckBox.IsChecked == true;
            cfg.TranscriptLanguage   = SelectedLanguageCode();
            if (!SaveConfig(cfg))
            {
                StealthDialog.Show(this, "Settings Not Saved",
                    "Your settings could not be saved. Nothing was changed. Please check that the InterviewCopilot folder in Local AppData is writable, then try again.");
                return;
            }
            SettingsChanged = true;
            this.Close();
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e) => this.Close();

        private void MicCaptureCheckBox_StateChanged(object sender, RoutedEventArgs e) =>
            UpdateMicSafetyTip();

        /// <summary>
        /// Keeps the first card in Settings honest about the current state. A
        /// generic warning is easy to skim past; a green confirmation when the
        /// microphone is already off, or an amber instruction when it is on,
        /// tells the user what will actually happen in their next call.
        /// </summary>
        private void UpdateMicSafetyTip()
        {
            if (RealInterviewTipBorder == null || RealInterviewTipTitle == null ||
                RealInterviewTipText == null || RealInterviewTipIcon == null)
                return;

            bool microphoneOn = MicCaptureCheckBox?.IsChecked == true;

            RealInterviewTipBorder.Background =
                new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                        microphoneOn ? "#241B09" : "#10291F"));
            RealInterviewTipBorder.BorderBrush =
                new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                        microphoneOn ? "#7A5A18" : "#266B50"));
            RealInterviewTipIcon.Foreground =
                new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                        microphoneOn ? "#F6C85F" : "#61D39B"));
            RealInterviewTipTitle.Foreground =
                new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                        microphoneOn ? "#FFF4CC" : "#D7FFEC"));
            RealInterviewTipText.Foreground =
                new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                        microphoneOn ? "#D9C58F" : "#9ED8BD"));

            if (microphoneOn)
            {
                RealInterviewTipTitle.Text = "Real interview: turn your microphone off";
                RealInterviewTipText.Text =
                    "Before Zoom, Teams or Meet, turn off Use my microphone under Listening. " +
                    "The app will still hear the interviewer through your computer sound, " +
                    "without mistaking your spoken answer for a new question.";
            }
            else
            {
                RealInterviewTipTitle.Text = "Ready for a real interview";
                RealInterviewTipText.Text =
                    "Use my microphone is off. Replysis will hear the interviewer through " +
                    "your computer sound and will not listen to your own spoken answers.";
            }
        }

        /// <summary>
        /// Looks up the latest published Windows release and returns its version if
        /// it is newer than the installed one, otherwise null. Silent by design: no
        /// dialogs, no state changes, and every failure is treated as "nothing to
        /// report", so a GitHub outage never interrupts an interview. The caller
        /// decides how to surface it. Used by the automatic check on launch, which
        /// is how someone who installed an older build learns an update exists
        /// without having to open Settings and press a button.
        /// </summary>
        internal static async System.Threading.Tasks.Task<string?> GetNewerVersionOrNullAsync(
            System.Threading.CancellationToken ct = default)
        {
            try
            {
                using var timeout = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));

                // The release feed file, not the GitHub API: the API's 60 requests an hour per address ran out for
                // users behind shared Indian connections, so no update was ever announced to them (2026-10-22).
                using var req = new System.Net.Http.HttpRequestMessage(
                    System.Net.Http.HttpMethod.Get, UpdateService.LatestFeedUrl + "/releases.win.json");
                req.Headers.TryAddWithoutValidation("User-Agent", "Replysis-Win");

                using var resp = await SharedHttpClient.Http.SendAsync(req, timeout.Token);
                if (!resp.IsSuccessStatusCode) return null;

                string json = await resp.Content.ReadAsStringAsync(timeout.Token);
                using var doc = System.Text.Json.JsonDocument.Parse(json);

                string? latest = null;
                if (doc.RootElement.TryGetProperty("Assets", out var assets) && assets.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var a in assets.EnumerateArray())
                        if (a.TryGetProperty("Version", out var v) && v.GetString() is string ver &&
                            (latest == null || IsVersionNewer(ver, latest)))
                            latest = ver;
                if (latest == null) return null;

                return IsVersionNewer(latest, InstalledVersion()) ? latest : null;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsVersionNewer(string candidate, string current) =>
            Version.TryParse(candidate, out Version? candidateVersion) &&
            Version.TryParse(current, out Version? currentVersion) &&
            candidateVersion.CompareTo(currentVersion) > 0;

        // ═══════════════════════════════════════════════════════════════
        // CONFIG MODEL
        // ═══════════════════════════════════════════════════════════════
        public class AppConfig
        {
            public int    ModelIndex         { get; set; } = 3;  // 3 = Groq (fast) by default
            public string BackendUrl         { get; set; } = DefaultBackendUrl;
            public string CoopilotEmail      { get; set; } = "";
            // WARNING: this default is a per-project Firebase Web API key (not a secret key).
            // It is safe to ship in a desktop app config for your own Firebase project,
            // but do NOT commit this to a public source repository.
            public string FirebaseApiKey     { get; set; } = "AIzaSyAGGmuFpR0qkCHLI3q2cPv_o3cQlbIU8lE";
            public double Temperature        { get; set; } = 0.2;
            // Default ~25% on the slider = mostly transparent glass out of the box.
            public double MainWindowOpacity  { get; set; } = 0.646;   // 30% on the slider, the default for new users (owner, 2026-10-16)
            public double OverlayOpacity     { get; set; } = 0.646;   // Compact shares the main window's value
            // Set once the old 25% default has been moved to 30%. Null in every settings file written before 1.0.38.
            public int?   OpacityDefaultVersion { get; set; }

            /// <summary>
            /// Whether questions are answered from the screen without being asked
            /// to look at it. On by default, and that is a product decision, not
            /// an oversight (owner, 2026-09-17): an answer about what is on screen
            /// depends on a screenshot already being ready. The capture itself only
            /// runs during an active interview; see StartPreparedShots.
            ///
            /// It used to be a toolbar switch that started off, so the feature
            /// most likely to be needed in a coding round was the one a candidate
            /// had to remember to turn on, in the seconds before an interviewer
            /// started talking.
            /// </summary>
            public bool   WatchScreenEnabled { get; set; } = true;
            // Short keeps the length following the question; Detailed asks for
            // fuller answers. Off by default so nothing changes for anyone who
            // has not chosen it. See PromptBuilder.DetailedAnswers.
            public bool   DetailedAnswers    { get; set; } = false;
            // Off by default. Every session used to be recorded to disk
            // automatically, kept seven days and never played back. Audio of
            // an interviewer is not something to keep without being asked.
            // Config files written before this existed load it as false.
            public bool   SaveSessionAudio   { get; set; } = false;
            // Plain F7, F8 and F9 read the screen from any app unless turned off.
            public bool   ScreenKeysEverywhere { get; set; } = true;
            // Main window stays in front of other apps. In stealth mode the app has
            // no taskbar button and no Alt+Tab entry, so once another window covers
            // it there was no way back to it.
            public bool   KeepOnTop          { get; set; } = true;
            // true  = system audio + mic (default)
            // false = system audio only  (mic never opened — fully invisible, no OS mic indicator)
            // Interview by default: most sessions are real interviews in a meeting,
            // and with the microphone open the app hears the candidate's own answers
            // and takes them as new questions. Practice turns it on. Anyone who has
            // already chosen keeps their choice, because their config file has the key.
            public bool   MicCaptureEnabled  { get; set; } = false;
            // Chosen microphone's PyAudio device index. -1 = use the Windows default input.
            // Persisted so the user's mic choice survives app restarts instead of silently
            // reverting to whatever Windows currently calls the default device.
            public int    AudioDeviceIndex   { get; set; } = -1;
            // Stored beside the index because the index does not survive.
            // Windows renumbers audio endpoints when devices come and go, so a
            // saved number can point at a different microphone after a reboot
            // or a headset unplug. The name is what the user actually chose.
            public string AudioDeviceName    { get; set; } = "";
            // Cloud backups contain interview transcript content. Keep them off
            // until the signed-in user explicitly opts in from Settings.
            public bool   CloudSyncEnabled   { get; set; } = false;
            public bool PlainSpaceEverywhere { get; set; } = false;
            // Phone only (2026-10-24): Replysis hides itself on this laptop when Start is pressed, and the answers are seen
            // only in the phone app. Ctrl+Alt+H shows it again at any time.
            public bool PhoneOnly { get; set; } = false;
            public bool UseSystemProxy { get; set; } = false;
            // Stealth = exclude from screen capture + hide from taskbar/Alt-Tab.
            // On by default so the window is invisible to recorders out of the box.
            public bool   StealthMode        { get; set; } = true;
            // Speechmatics transcription language code (en, hi, te, ta, es, fr, de, ...).
            // The engine hears ONLY this language, so it must match the interview language;
            // otherwise other-language speech comes out as garbled words in this language.
            public string TranscriptLanguage { get; set; } = "en";
            // Sarvam AI API key — used only for languages Speechmatics can't do (Telugu, etc.).
            // Stored encrypted like every other secret; empty until the user provides one.
            public string SarvamApiKey       { get; set; } = "";
        }

        // ═══════════════════════════════════════════════════════════════
        // PERSISTENCE  (with in-memory cache — avoids disk read on every
        // static getter call; cache is invalidated on every SaveConfig)
        // ═══════════════════════════════════════════════════════════════
        private static AppConfig?  _cachedConfig = null;
        private static DateTime    _cacheTime    = DateTime.MinValue;
        private const  double      CacheTtlSec   = 60.0; // 60-second TTL is safe for config

        public static AppConfig LoadConfig()
        {
            // Fast path — return cached value if still fresh
            if (_cachedConfig != null &&
                (DateTime.UtcNow - _cacheTime).TotalSeconds < CacheTtlSec)
                return _cachedConfig;

            try
            {
                if (File.Exists(ConfigPath))
                {
                    string raw = File.ReadAllText(ConfigPath);
                    bool isProtected = SecureDataProtector.IsProtected(raw);
                    string json = raw;
                    if (isProtected && !SecureDataProtector.TryUnprotect(raw, out json))
                        throw new InvalidDataException("Could not decrypt settings file.");
                    _cachedConfig = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
                    _cacheTime    = DateTime.UtcNow;
                    _diarySettings ??= DiarySettings(_cachedConfig);
                    bool movedOpacity = MoveOldOpacityDefault(_cachedConfig);
                    if (!isProtected || movedOpacity)
                        SaveConfig(_cachedConfig);
                    return _cachedConfig;
                }
            }
            catch (Exception ex) { DebugWindow.Log("SETTINGS", $"LoadConfig failed: {ex.Message}"); }

            // First run / missing file — cache defaults too so getters don't keep hitting disk
            _cachedConfig = FreshConfig();
            _cacheTime    = DateTime.UtcNow;
            _diarySettings ??= DiarySettings(_cachedConfig);
            return _cachedConfig;
        }

        // The settings as last saved, for the activity diary's setting_changed. Values, not the object: callers change the
        // cached object in place before saving it, so comparing with it would never see a change.
        private static Dictionary<string, object>? _diarySettings;

        /// <summary>
        /// The settings the activity diary may name: true/false switches and fixed choices only. Never the opacity slider
        /// (a drag would be dozens of events), never a device name, an address, a key or an email.
        /// </summary>
        internal static Dictionary<string, object> DiarySettings(AppConfig c) => new()
        {
            ["watch_screen"] = c.WatchScreenEnabled,
            ["detailed_answers"] = c.DetailedAnswers,
            ["save_session_audio"] = c.SaveSessionAudio,
            ["screen_keys_everywhere"] = c.ScreenKeysEverywhere,
            ["keep_on_top"] = c.KeepOnTop,
            ["practice_audio"] = c.MicCaptureEnabled,
            ["cloud_sync"] = c.CloudSyncEnabled,
            ["plain_space_everywhere"] = c.PlainSpaceEverywhere,
            ["phone_only"] = c.PhoneOnly,
            ["system_proxy"] = c.UseSystemProxy,
            ["stealth"] = c.StealthMode,
            ["language"] = c.TranscriptLanguage ?? "",
            ["model"] = c.ModelIndex,
        };

        private static void NoteSettingChanges(AppConfig saved)
        {
            try
            {
                var now = DiarySettings(saved);
                var before = _diarySettings;
                _diarySettings = now;
                if (before == null) return;
                foreach (var (name, value) in now)
                    if (!before.TryGetValue(name, out var old) || !Equals(old, value))
                        ActivityDiary.Track("setting_changed", ("name", name), ("value", value));
            }
            catch { }
        }

        /// <summary>A separate copy of the settings, so changing it does not change the ones in use until it is saved.</summary>
        internal static AppConfig CopyConfig(AppConfig cfg) =>
            JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(cfg)) ?? new AppConfig();

        /// <summary>
        /// Settings for a copy with no settings file, or one that could not be read. Marked as already moved to 30%, or
        /// the first save would write no marker and the next start would put a level the user chose back to 30%.
        /// </summary>
        internal static AppConfig FreshConfig() => new AppConfig { OpacityDefaultVersion = 3 };

        public static bool SaveConfig(AppConfig cfg)
        {
            string tmp = "";
            try
            {
                Directory.CreateDirectory(ConfigDir);
                string json = JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true });
                tmp = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tmp, SecureDataProtector.Protect(json));
                File.Move(tmp, ConfigPath, overwrite: true);
                // Immediately update the in-memory cache so the next getter call
                // gets the new values without a disk round-trip.
                _cachedConfig = cfg;
                _cacheTime    = DateTime.UtcNow;
                NoteSettingChanges(cfg);
                return true;
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SETTINGS", $"SaveConfig failed: {ex.Message}");
                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tmp) && File.Exists(tmp))
                {
                    try { File.Delete(tmp); }
                    catch (Exception ex) { DebugWindow.Log("SETTINGS", $"Temporary config cleanup failed: {ex.Message}"); }
                }
            }
        }

        // ═══════════════════════════════════════════════════════════════
        // STATIC HELPERS
        // ═══════════════════════════════════════════════════════════════
        public static string GetActiveModelId()
        {
            var cfg = LoadConfig();
            int idx = Math.Clamp(cfg.ModelIndex, 0, ModelIds.Length - 1);
            return ModelIds[idx];
        }

        public static string GetActiveEndpoint()
        {
            var cfg = LoadConfig();
            int idx = Math.Clamp(cfg.ModelIndex, 0, ModelEndpoints.Length - 1);
            return ModelEndpoints[idx];
        }

        public static string GetFirebaseApiKey() => LoadConfig().FirebaseApiKey ?? "AIzaSyAGGmuFpR0qkCHLI3q2cPv_o3cQlbIU8lE";
        public static string GetBackendUrl()
        {
#if DEBUG
            // Developer builds only: tests/scenarios runs the real app against a fake server
            // that plays each account situation (no listening time, no credits, signed out,
            // service down...). Loopback only, and never compiled into a release build.
            string? testUrl = Environment.GetEnvironmentVariable("REPLYSIS_BACKEND_URL");
            if (!string.IsNullOrWhiteSpace(testUrl) &&
                Uri.TryCreate(testUrl.Trim().TrimEnd('/'), UriKind.Absolute, out Uri? testUri) &&
                testUri.Scheme == Uri.UriSchemeHttp && testUri.IsLoopback)
                return testUri.ToString().TrimEnd('/');
#endif
            string value = (LoadConfig().BackendUrl ?? "").Trim().TrimEnd('/');
            if (Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) &&
                string.IsNullOrEmpty(uri.Query) &&
                string.IsNullOrEmpty(uri.Fragment) &&
                ((uri.Scheme == Uri.UriSchemeHttps &&
                  (uri.Host.Equals("coopilotxai.com", StringComparison.OrdinalIgnoreCase) ||
                   uri.Host.Equals("www.coopilotxai.com", StringComparison.OrdinalIgnoreCase) ||
                   uri.Host.Equals("replysis.com", StringComparison.OrdinalIgnoreCase) ||
                   uri.Host.Equals("www.replysis.com", StringComparison.OrdinalIgnoreCase))) ||
                 (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
                return value;

            return DefaultBackendUrl;
        }
        public static string GetCoopilotEmail() => LoadConfig().CoopilotEmail ?? "";
        public static bool IsCloudSyncEnabled() => LoadConfig().CloudSyncEnabled;
        public static double GetTemperature() => LoadConfig().Temperature;
        public static bool IsGemini() => LoadConfig().ModelIndex == 4;
        // Groq is the FAST provider and the default for instant answers. Only route
        // to OpenAI when the user has explicitly picked it (index 2) in Settings — every
        // other value, including the legacy default (0), uses fast Groq.
        public static bool IsGroq() => LoadConfig().ModelIndex != IdxOpenAi;

        public static bool   GetMicCaptureEnabled() => LoadConfig().MicCaptureEnabled;
        public static bool   GetWatchScreenEnabled() => LoadConfig().WatchScreenEnabled;
        public static bool   GetSaveSessionAudio()   => LoadConfig().SaveSessionAudio;
        public static bool   GetScreenKeysEverywhere() => LoadConfig().ScreenKeysEverywhere;
        public static bool   GetKeepOnTop()          => LoadConfig().KeepOnTop;

        public static bool   GetDetailedAnswers()    => LoadConfig().DetailedAnswers;
        public static void SetDetailedAnswers(bool detailed)
        {
            var config = LoadConfig();
            config.DetailedAnswers = detailed;
            SaveConfig(config);
        }

        public static void SetWatchScreenEnabled(bool enabled)
        {
            var config = LoadConfig();
            config.WatchScreenEnabled = enabled;
            SaveConfig(config);
        }
        /// <summary>
        /// Where the saved microphone is in the Settings list, by name, or -1. The list has the same device several
        /// times (short and full names); the longest match wins, and a short name matches the full one it starts.
        /// </summary>
        internal static int MicListPosition(IList<string> items, string saved)
        {
            saved = (saved ?? "").Trim();
            if (saved.Length == 0) return -1;
            int best = -1, bestLen = 0;
            for (int i = 0; i < items.Count; i++)
            {
                string have = (items[i] ?? "").Trim();
                if (have.Length == 0) continue;
                bool same = have.StartsWith(saved, System.StringComparison.OrdinalIgnoreCase)
                         || saved.StartsWith(have, System.StringComparison.OrdinalIgnoreCase);
                if (same && have.Length > bestLen) { best = i; bestLen = have.Length; }
            }
            return best;
        }

        public static int    GetAudioDeviceIndex()  => LoadConfig().AudioDeviceIndex;
        public static string GetAudioDeviceName()   => LoadConfig().AudioDeviceName ?? "";
        public static bool RememberWorkingAudioDevice(int index, string name)
        {
            if (index < 0 || string.IsNullOrWhiteSpace(name)) return false;
            var config = LoadConfig();
            config.AudioDeviceIndex = index;
            config.AudioDeviceName = name.Trim();
            return SaveConfig(config);
        }
        public static string GetTranscriptLanguage()
        {
            var cfg = LoadConfig();
            return LanguageRules.EngineLanguage(cfg.TranscriptLanguage, cfg.SarvamApiKey);
        }
        public static string GetSarvamApiKey() => (LoadConfig().SarvamApiKey ?? "").Trim();
#if DEBUG
        // Test builds only: the hiding simulation (REPLYSIS_TEST_REFUSE_HIDING) needs stealth on whatever the saved setting is.
        // REPLYSIS_TEST_STEALTH=1 turns stealth on for one test run without touching the saved setting (Windows 10 mode check).
        public static bool   GetStealthMode()       => Environment.GetEnvironmentVariable("REPLYSIS_TEST_REFUSE_HIDING") is { Length: > 0 } ||
                                                       Environment.GetEnvironmentVariable("REPLYSIS_TEST_STEALTH") == "1" || LoadConfig().StealthMode;
#else
        public static bool   GetStealthMode()       => LoadConfig().StealthMode;
#endif

        public static double GetMainWindowOpacity()
        {
            double value = LoadConfig().MainWindowOpacity;
            return Math.Clamp(value > 0 ? value : 0.646, 0.50, 1.0);
        }

        /// <summary>
        /// Every existing copy moves to 30% on the slider (0.646) once. The first move (version 2, 2026-10-16) only
        /// touched copies on the old 25%, so a copy on 50% stayed there after updating; the owner asked again on
        /// 2026-10-21 for 30% everywhere. After this one move, whatever the user picks is kept. Returns true when the
        /// file needs saving.
        /// </summary>
        internal static bool MoveOldOpacityDefault(AppConfig config)
        {
            if (config.OpacityDefaultVersion >= 3) return false;
            config.MainWindowOpacity     = 0.646;
            config.OverlayOpacity        = 0.646;
            config.OpacityDefaultVersion = 3;
            return true;
        }

        // Eye mode overlay always uses the same opacity as the main window
        public static double GetOverlayOpacity() => GetMainWindowOpacity();
    }
}
