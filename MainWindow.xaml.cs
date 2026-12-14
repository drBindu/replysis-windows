using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace InterviewCopilot
{
    public partial class MainWindow : Window
    {
        private static string BackendUrl => SettingsWindow.GetBackendUrl();

        // ── Tunable constants (change here, takes effect everywhere) ──────────
        private const int    TranscriptPollMs        = 40;    // while listening: every word counts
        // While nothing is being transcribed there is nothing to read, and reading
        // an unchanged file 25 times a second is pure idle cost. The fast poll
        // returns the moment listening starts, so no word arrives late.
        private const int    TranscriptIdlePollMs    = 250;
        private const int    ThinkingAnimMs          = 800;   // thinking dot animation interval
        private const int    CreditRefreshMinutes    = 5;     // background credits refresh
        private const int    EngineMonitorSecs       = 3;     // how often to check engine health
        private const int    CreditsLowThreshold     = 10;    // amber warning at two answers left or fewer
        private const int    CreditsCriticalThreshold= 5;     // red warning / block below this
        private const int    TranscriptRetryCount    = 5;     // retries on torn file read
        private const int    TranscriptRetryDelayMs  = 5;     // delay between retries
        // How long a pause has to last before Auto decides the interviewer has
        // finished. This is dead time on top of the 0.7s the recogniser already
        // holds words for, and it is the largest remaining delay between a
        // question ending and an answer starting, since the model itself replies
        // in about 0.15s.
        //
        // Provider punctuation is not a reliable end-of-turn signal. In a live
        // split-question test Deepgram inserted a question mark after the first
        // clause, then delivered "and describe..." as a second utterance. The
        // completed-looking clause therefore receives the full continuation grace
        // period; otherwise one interviewer question produces two answers.
        //
        // Firing slightly early is recoverable: the question is deduplicated, and
        // Space interrupts an answer instantly. Firing late is not, because the
        // candidate has already been silent in front of someone.
        // How long to wait, after the words stop changing, before deciding the
        // question is finished.
        //
        // This is dead time the candidate stands in. Speechmatics is already
        // 700ms behind live speech and cannot go lower - 0.7 is its floor - and
        // the model takes about 640ms, so every millisecond here is one third
        // of a budget that is already close to two seconds.
        //
        // An early answer is not harmless: it can replace the screen, consume a
        // second charge when the continuation arrives, and break the candidate's
        // flow. Reliability therefore wins over speculative sub-second submission.
        private const int    AutoTurnFinishedSilenceMs = 2_800; // period/statement may only be a clause pause
        private const int    AutoTurnMaxSilenceMs      = 2_800;
        private const int    AutoTurnMinimumSpeechMs = 500;   // reject clicks/noise bursts
        private const int    AutoTurnMinimumChars    = 4;     // reject empty or tiny fragments
        private const int    RecordingSaveTimeoutMs  = 10_000;
        // Shorter on exit: the app must still close promptly, and anything left
        // unprotected is secured by SecurePendingAudioRecordings on next launch.
        private const int    ShutdownRecordingSaveTimeoutMs = 3_000;
        private const long   MaxResumeFileBytes      = 10 * 1024 * 1024;
        private const int    MaxResumeTextChars      = 100_000;
        private const int    MaxAiResponseChars      = 100_000;
        private const double DefaultMainWindowWidth  = 930;
        private const double DefaultMainWindowHeight = 560;

        private bool _suppressOpacitySlider = false;
        private bool isMuted = true;
        private bool isListening = false;
        private bool isProcessing = false;
        private bool   _engineAuthFailed  = false;
        private bool   _engineUsageLimitReached = false;
        private string _engineFatalReason = "";
        /// <summary>Starts with "No microphone": CurrentProblem and the mic label key off that prefix.</summary>
        private const string NoMicrophoneMessage =
            "No microphone found on this computer. Plug in earphones with a mic and Replysis starts listening by itself."; // non-empty = fatal, used by ShowEngineAuthError
        private bool _creditsFetched = false;
        private bool isRecording = false;
        // A session file can be prepared before a call begins, but the visible
        // interview presentation (timer and pin) starts only once the user
        // actually begins listening.
        private bool _interviewStarted;
        private bool _newSessionInProgress;
        private bool _resumeCollapsed = false;
        private const double ResumePanelExpandedWidth = 260;
        private bool _isCameraMode = false;
        private bool _stealthMode = SettingsWindow.GetStealthMode();
        private bool _keepOnTop = SettingsWindow.GetKeepOnTop();
        // Load the persisted mic choice so it survives restarts (-1 = Windows default).
        private int _audioDeviceId = SettingsWindow.GetAudioDeviceIndex();
        private bool _justStartedListening = false;  // suppress stale reads for 400ms after unmute
        private int  _listenStartTicks = 0;
        // Cancels the in-flight AI answer (and the transcript-flush grace window) so
        // pressing Space mid-answer or mid-flush interrupts instantly and re-listens.
        private System.Threading.CancellationTokenSource? _aiCts;
        // True during the brief "flushing final transcript" window after you stop talking,
        // before the AI fires. A Space press here must re-listen in ONE press, not be
        // swallowed, so HandleSpacePress treats this exactly like the answering state.
        private volatile bool _flushing = false;

        // ── Feature state ────────────────────────────────────────────────────
        private string _liveHints        = "";
        private string _companyName      = "";
        private string _jobDescription   = "";
        private List<(string Name, string Content)> _savedResumes = new();
        private bool _answerIsBehavioral = false;
        /// <summary>
        /// WHEN the app answers. Nothing else.
        ///
        /// This used to be Manual / InterviewAuto / PracticeAuto, which put two
        /// unrelated questions in one list of three. "Interview" and "Practice"
        /// answer *whose voice is heard*; "Press Space" answers *when it
        /// answers*. Picking one silently changed the other, so a user who
        /// wanted manual control also chose an audio source without knowing it,
        /// and a user who switched to Practice lost manual control.
        ///
        /// The two questions are now asked separately: this one here, and
        /// <see cref="SessionType"/> in Settings.
        /// </summary>
        private enum ListeningMode
        {
            Manual,
            Auto
        }

        private ListeningMode _listeningMode = ListeningMode.Manual;
        private bool AutoModeEnabled => _listeningMode == ListeningMode.Auto;

        /// <summary>
        /// There is no longer a Practice mode or an Interview mode. There is one
        /// mode, and it listens to both the microphone and the computer's sound
        /// at the same time.
        ///
        /// The two "modes" only ever differed by where the question arrived
        /// from: the interviewer through system audio, or the candidate through
        /// the microphone. Listening to both answers both, so the question stops
        /// needing to be asked - and asking it was the whole problem, because
        /// getting it wrong is silent. A real interview with Practice selected
        /// hears the candidate instead of the interviewer, the app looks
        /// completely normal, and no answer ever arrives.
        ///
        /// This was not safe to do before 2026-09-11. With the microphone open
        /// during a real interview the app hears the candidate read its answer
        /// aloud and treated that as a new question, replacing the answer they
        /// were half-way through and charging for it. Read-back detection
        /// (commit d391348) is what makes one mode possible, and it is now
        /// load-bearing rather than a nicety.
        ///
        /// MicCaptureEnabled survives as a Settings preference, not a mode:
        /// default on, and available to turn off for anyone who does not want
        /// their microphone opened at all. See CaptureMode().
        /// </summary>
        private static bool MicrophoneInUse => SettingsWindow.GetMicCaptureEnabled();

        // Interview / Practice. The same preference the Settings switch writes, so the
        // two can never disagree. Practice means the microphone is open too.
        // One mode (2026-10-22): the microphone is always heard too, so everything that asked "is Practice on" is now yes.
        // Who spoke is decided per turn (">>> SOURCE"), not by a mode the user has to pick.
        private static bool PracticeAudioOn => true;
        private DispatcherTimer? _audioSourceWatchTimer;
        private bool _interviewTipShown;
        private bool _practiceTipShown;
        private bool _audioSourceChangePending;
        private DateTime _audioListeningStartedUtc = DateTime.MinValue;
        private Action? _inAppAlertAction;
        private bool _autoTurnSubmitting;
        private string _autoLastTranscript = "";
        private string _lastAutoRejectedTranscript = "";
        private string _lastAutoSubmittedQuestion = "";
        private DateTime _lastAutoSubmitUtc = DateTime.MinValue;
        private DateTime _autoTranscriptChangedUtc = DateTime.MinValue;
        // Set by the engine reader when the speech provider confirms the speaker has
        // finished an utterance. Interlocked ticks make the background reader/UI handoff
        // atomic without dispatching every engine line through the UI thread.
        private long _lastUtteranceEndUtcTicks;
        private long _lastLikelyMicActivityUtcTicks;
        // When the engine last printed ">>> SPEECH FINAL": the speech service's own call that
        // the speaker stopped, about 0.3 s after the last word.
        private long _lastSpeechFinalUtcTicks;
        // Whether the engine now running is on the speech service that reports endpoints
        // (Deepgram). The fallback engines do not, and their pauses are judged the old way.
        // Read from the engine's own start-up line, so the very first question of a session
        // is judged by the right rule too.
        private volatile bool _engineReportsEndpoints;

        // The question already asked, waiting to be joined to the tail still
        // arriving. Empty except between recognising a continuation and sending it.
        private string _autoContinuationPrefix = "";

        // The tail last joined on, so the same one cannot be joined on twice.
        private string _lastAutoSubmittedFragment = "";
        // When words first appeared after the last Auto submission. A continuation
        // starts right after it; the next question starts later. See AutoTurnRules.
        private DateTime _autoFirstWordsAfterSubmitUtc = DateTime.MinValue;

        // The longest gap this speaker has left in the MIDDLE of the current turn.
        // Used to tell a slow talker's pause from the end of their question.
        private double _autoLongestMidTurnGapMs = 0;
        private DateTime _autoListeningStartedUtc = DateTime.MinValue;

        private DispatcherTimer? transcriptTimer;
        private DispatcherTimer? thinkingTimer;
        private DispatcherTimer? creditsRefreshTimer;
        private DispatcherTimer? warmupTimer;
        private DispatcherTimer? _listeningWarmTimer;
        private DispatcherTimer? _sessionTimer;
        private DispatcherTimer? _jobContextSaveTimer;
        private DispatcherTimer? _autoModeNoticeTimer;
        private readonly SemaphoreSlim _creditsFetchGate = new(1, 1);
        private DateTime _lastCreditsFetchUtc = DateTime.MinValue;
        private CreditsWindow? _creditsWindow;
        private int _sessionSeconds = 0;
        private int thinkingStep = 0;

        private Process? speechmaticsProcess;
        private CancellationTokenSource _engineCts = new CancellationTokenSource();
        private int _engineStartGeneration;
        private bool _engineStarting;
        private bool _engineRecoveryInProgress;
        // Renewals of rejected speech credentials since the engine last connected; paces the
        // next one (RecoveryPolicy.CredentialRenewalWaitSeconds) and is what lets the app keep
        // trying for as long as it is open instead of giving up after one.
        private int _authRecoveryAttempts;
        private DateTime _lastTokenRecoveryUtc = DateTime.MinValue;
        private DateTime _lastDeafnessRestartUtc = DateTime.MinValue;
        private DateTime _lastDeafnessHoldUtc = DateTime.MinValue;
        // The question answered before the current one, so a transcript that still
        // carries it can have it removed. See AutoTurnRules.StripAnsweredPrefix.
        private string _previousAutoSubmittedQuestion = "";
        private int _engineRestartCount;
        private DateTime _nextEngineRestartUtc = DateTime.MinValue;
        // True once the Python engine reports "STATUS: ONLINE". Startup remains
        // visually MUTED while this becomes ready in the background; exposing a
        // network handshake as the primary mic state made a healthy launch look slow.
        private volatile bool _engineOnline = false;
        private string projectRoot = "";
        private string scriptFolder = "";
        private AnswerWindow? answerWindow;
        private Action? _cameraModeClosedHandler;   // stored so we can -= it in OnClosed
        private bool _guestTransitionInProgress;

        private const string AnswerDidNotGoThrough = "That did not go through. Please try again.";
        private static readonly TimeSpan FirstWordTimeout = TimeSpan.FromSeconds(20);

        private sealed class BackendRequestException : Exception
        {
            public BackendRequestException(string message, bool noAnswersLeft = false) : base(message)
                => NoAnswersLeft = noAnswersLeft;

            /// <summary>The server refused the charge for want of answers: a normal state, not a fault.</summary>
            public bool NoAnswersLeft { get; }
        }

        private int sessionNumber = 1;
        private string sessionLogPath = "";
        private string _recordingSessionId = "";
        // Whether this session's audio is being saved to disk. Read once per
        // session rather than on every mic repaint.
        private bool _savingSessionAudio;

        private GlobalHotkey? _globalHotkey;
        private DebugWindow? _debugWindow;
        private DispatcherTimer? _engineMonitorTimer;

        // HTTP — shared singletons defined in SharedHttpClient.cs
        private static HttpClient _backendClient => SharedHttpClient.Http;
        // Set when a server answered a compressed request with "cannot read that", so the rest
        // of this run sends plain (see RequestCompression).
        private static volatile bool _serverRefusedCompression;
        private static HttpClient _creditsClient => SharedHttpClient.HttpShort;

        // Cached once — Directory.CreateDirectory on every access was a redundant syscall per tick
        private readonly string AppDataFolder = InitAppDataFolder();
        private static string InitAppDataFolder()
        {
            var p = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "InterviewCopilot");
            Directory.CreateDirectory(p);
            return p;
        }

        public MainWindow()
        {
            InitializeComponent();
            SeeThroughWindow.Prepare(this);   // Windows 10 hides only non-layered windows from a screen share
            SeeThroughWindow.PreparePopup(SavedResumesPopup);
            SeeThroughWindow.PreparePopup(ModeMenuPopup);
            SeeThroughWindow.PreparePopup(ProfileDropdownPopup);
            string buildVersion = typeof(MainWindow).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion ?? "unknown";
            DebugWindow.Log("APP", $"Build {buildVersion}");
            EnterSetupStep(animate: false);
            projectRoot = AppDomain.CurrentDomain.BaseDirectory;
            scriptFolder = FindScriptFolder(projectRoot);

            // Bring the transcription engine up before this window is shown. A user
            // can press Space as soon as the UI appears, so waiting for Loaded leaves
            // the first words exposed to the key/Python/WebSocket startup race.
            isMuted = true;
            isListening = false;
            WritePauseFlag();
            NuclearKillOldProcesses();
            _ = RemoteAppConfig.RefreshAsync();   // early, so the first engine start already has the server's settings
            _ = ResolvePythonExecutableAsync();
            // The story bank and its meaning model load in the background, so the first question pays for neither.
            StoryBank.Changed += () => Dispatcher.BeginInvoke(new Action(UpdateStoriesCount));
            _ = StoryBank.LoadAsync();
            // Start transcription before the window is painted. The engine owns
            // an early-audio prebuffer, so an immediate Space press can open the
            // pause flag and have those first words retained while its websocket
            // finishes connecting.
            _ = InitializeSpeechPipelineAsync();

            this.PreviewKeyDown += Window_PreviewKeyDown;
            this.PreviewKeyUp   += Window_PreviewKeyUp;

            // Close floating popups the moment the app loses focus. These popups are
            // StaysOpen=True (so an in-app click elsewhere doesn't dismiss them), but that
            // also meant switching to another window (e.g. Claude) left them hovering on
            // top of it. Deactivated fires when the whole app loses activation — dismiss
            // them there so nothing bleeds over other apps.
            this.Deactivated += (_, __) => CloseFloatingPopups();

            // Position top-center on the primary screen
            var workArea = SystemParameters.WorkArea;
            this.Left = workArea.Left + (workArea.Width - this.Width) / 2;
            this.Top  = workArea.Top + 12;

            this.Loaded += async (s, e) =>
            {
#if DEBUG
                ArmAutoTestHarness();
#endif
                // Report presence to Firestore so the admin dashboard shows
                // accurate Live/last-seen (self-guards while logged out)
                PresenceTracker.Start();
                // The activity diary notes that an answer was scrolled (once per answer); the wheel's own handling is untouched.
                AiAnswerBox.AddHandler(UIElement.PreviewMouseWheelEvent,
                    new System.Windows.Input.MouseWheelEventHandler(DiaryAnswerScrolled), handledEventsToo: true);
                // The phone app's Companion screen: what this laptop hears, and its Stop button.
                CompanionLink.OnStopRequested = () => Dispatcher.BeginInvoke(new Action(StopFromPhone));
                CompanionLink.OnAnswerRequested = () => Dispatcher.BeginInvoke(new Action(() => HandleSpacePress("PHONE")));
                CompanionLink.Start();

                // Keep track of the window the user is actually working in, so
                // pressing Analyze on our own window still reads their work
                // rather than falling back to a picture of the whole desktop.
                ScreenAnalyzer.StartTrackingActiveWindow();

                try
                {
                    try { WindowStealth.SetStealthMode(this, _stealthMode); } catch (Exception ex) { DebugWindow.Log("STEALTH", ex.Message); }
                    // Always said, and kept for problem reports: the owner's own copy had stealth off and nothing showed it.
                    DebugWindow.Log("STEALTH", _stealthMode ? "Stealth: on" : "Stealth: OFF (Replysis can be seen in a screen share)");
                    ClientErrorReporter.StealthState = _stealthMode ? "STEALTH: on" : "STEALTH: OFF in Settings";
                    // Every window and popup the app ever shows is hidden from capture while stealth is on, not only the
                    // ones that ask for it (the mode menu and tooltips are separate windows).
                    try { WindowStealth.StartGlobalGuard(() => _stealthMode); } catch (Exception ex) { DebugWindow.Log("STEALTH", "guard: " + ex.Message); }
                    try { SeeThroughWindow.BlockTooltipsWhileHidden(() => _stealthMode); } catch (Exception ex) { DebugWindow.Log("GLASS", "tooltips: " + ex.Message); }
                    // Tested at every start, before any interview: if this computer cannot hide Replysis from a screen
                    // share, the user is told now, not after the interviewer has seen it (owner, 2026-10-22).
                    WindowStealth.HidingRefused += blackBox => Dispatcher.BeginInvoke(new Action(() => WarnHidingNotAvailable(blackBox)));
                    if (_stealthMode && WindowStealth.HidingRefusedBlackBox is bool refused) WarnHidingNotAvailable(refused);
                    else if (_stealthMode && WindowStealth.HidingUnsupportedByWindows) WarnHidingNotAvailable(true);
                    else if (_stealthMode) _ = VerifyHidingAsync();
                    UpdateScreenShareStatus();
                    UpdateStealthBtn();
                    ApplyKeepOnTop();
                    UpdateAudioSourceUi();
                    _audioSourceWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
                    _audioSourceWatchTimer.Tick += (_, _) => CheckAudioSourceTip();
                    _audioSourceWatchTimer.Start();

                    answerWindow = new AnswerWindow();
                    answerWindow.ShowInTaskbar = false;
                    // Store the delegate so we can -= it in OnClosed (prevents memory leak)
                    _cameraModeClosedHandler = () => Dispatcher.Invoke(() => ExitCameraMode());
                    answerWindow.CameraModeClosedByUser += _cameraModeClosedHandler;
                    // Reads the screen once, the same as F8 and the same as the
                    // READ SCREEN pill in the main toolbar.
                    //
                    // This used to toggle Watch Screen, which is the setting that
                    // moved into Settings precisely because it is not something
                    // anyone changes mid-interview. Compact was left carrying the
                    // old control, so the slim bar — the thing on screen during an
                    // in-person interview, where there is no main window to fall
                    // back on — had no way to actually read the screen. Pressing
                    // it silently changed a preference instead.
                    answerWindow.ModeMenuRequested += rows => Dispatcher.Invoke(() =>
                    {
                        BuildModeMenuInto(rows, () => answerWindow?.CloseModeMenu(), compact: true);
                        ActivityDiary.Track("menu_opened", ("which", "compact_mode"));
                    });
                    answerWindow.AnalyzeRequested += () => Dispatcher.Invoke(() =>
                    {
                        ActivityDiary.Track("screen_read_requested", ("via", "button"));
                        _ = HandleScreenAnalysisAsync().ContinueWith(t =>
                        {
                            if (t.IsFaulted)
                                Dispatcher.Invoke(() =>
                                {
                                    DebugWindow.Log("SCREEN_ERR",
                                        t.Exception?.GetBaseException().Message ?? "unknown");
                                    StopThinkingUi();
                                });
                        }, TaskScheduler.Default);
                    });

                    _debugWindow = new DebugWindow();

                    SecurePendingAudioRecordings();
                    SweepStaleRecordingFlags();
                    _ = NotifyIfUpdateAvailableAsync();
                    UpdateMicUi();
                    SavePathLabel.Text = AppDataFolder;
                    LoadHints(); LoadJobContext(); LoadSavedResumes();
                    UpdateSavedResumesButton();
                    RestoreLastResume();
                    // Expand the resume panel WITHOUT focusing the resume text box.
                    // SwitchToResumeTab() would call ResumeTextBox.Focus(), which left a
                    // text field holding keyboard focus on startup — and the global Space
                    // toggle bails out via IsTypingInTextField() whenever a text field is
                    // focused. That's exactly why Space did nothing until the user clicked
                    // somewhere else in the app first (which moved focus off the text box).
                    ExpandResumeContent();
                    ApplyMainWindowOpacity();

                    IntPtr mainHwnd = new WindowInteropHelper(this).Handle;

                    // Fix "first click only activates the window, doesn't reach the button"
                    // — a well-known Windows quirk for borderless layered windows
                    // (WindowStyle=None + AllowsTransparency=True, exactly this window).
                    // Without this hook, WM_MOUSEACTIVATE consumes the very first click
                    // purely to bring the window forward, and it never reaches whatever
                    // control (mic button, Screen AI, etc.) was actually clicked — forcing
                    // the user to click once to focus, then again to do anything.
                    try
                    {
                        HwndSource.FromHwnd(mainHwnd)?.AddHook(WndProcActivateFix);
                    }
                    catch (Exception ex) { DebugWindow.Log("FOCUS_FIX", $"Mouse-activate hook failed: {ex.Message}"); }

                    try
                    {
                        _globalHotkey = new GlobalHotkey(
                            onSpacePressed:                 () => Dispatcher.BeginInvoke(() => HandleSpacePress("GLOBAL")),
                            onSpaceReleased:                null,
                            onF12Pressed:                   () => Dispatcher.BeginInvoke(() => ToggleDebugWindow()),
                            onKillPressed:                  () => Dispatcher.BeginInvoke(() => Close()),
                            onScreenAnalysisPressed:        () => _ = Dispatcher.InvokeAsync(async () =>
                            {
                                ActivityDiary.Track("screen_read_requested", ("via", "f8"));
                                try { await HandleScreenAnalysisAsync(); }
                                catch (Exception ex) { DebugWindow.Log("SCREEN_ERR", ex.Message); StopThinkingUi(); }
                            }),
                            onPrimaryScreenAnalysisPressed: () => _ = Dispatcher.InvokeAsync(async () =>
                            {
                                ActivityDiary.Track("screen_read_requested", ("via", "f9"));
                                try { await HandlePrimaryScreenAnalysisAsync(); }
                                catch (Exception ex) { DebugWindow.Log("SCREEN_ERR", ex.Message); StopThinkingUi(); }
                            }),
                            onRegionAnalysisPressed:        () => _ = Dispatcher.InvokeAsync(async () =>
                            {
                                ActivityDiary.Track("screen_read_requested", ("via", "f7"));
                                try { await HandleRegionScreenAnalysisAsync(); }
                                catch (Exception ex) { DebugWindow.Log("SCREEN_ERR", ex.Message); StopThinkingUi(); }
                            })
                        );
                        _globalHotkey.OwnerWindowHandle = mainHwnd;
                        _globalHotkey.PlainSpaceEverywhere = SettingsWindow.LoadConfig().PlainSpaceEverywhere;
                        _globalHotkey.OnBringToFront = () => Dispatcher.BeginInvoke(() => BringToFront());
                        _globalHotkey.OnTogglePhoneOnly = () => Dispatcher.BeginInvoke(() => SetPhoneOnlyHidden(!_phoneOnlyHidden, "Ctrl+Alt+H"));
                        _globalHotkey.OnPreviousAnswer = () => Dispatcher.BeginInvoke(GoToPreviousAnswer);
                        _globalHotkey.OnNextAnswer = () => Dispatcher.BeginInvoke(GoToNextAnswer);
                        // Cleanup is deliberately left to OnClosed rather than an
                        // app-lifetime event. A DispatcherUnhandledException handler
                        // would fire for recoverable errors and kill the Space hotkey
                        // mid-session, and an AppDomain.ProcessExit handler would pin
                        // this window in memory for the life of the process.
                        // OnClosed disposes it, Dispose() is idempotent, and Windows
                        // releases a WH_KEYBOARD_LL hook itself if the process dies.
                    }
                    catch (Exception ex) { DebugWindow.Log("HOTKEY_ERR", $"Global hotkey registration failed: {ex.Message}"); }

                    _engineMonitorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(EngineMonitorSecs) };
                    _engineMonitorTimer.Tick += (s2, e2) => MonitorEngine();

                    // App owns the authentication-first launch flow. MainWindow is
                    // constructed only after a valid session exists, so the dashboard
                    // can never flash behind the sign-in page.
                    if (!UserSession.IsLoggedIn)
                    {
                        DebugWindow.Log("AUTH", "Main window was reached without an authenticated session");
                        Close();
                        return;
                    }

                    // Establish the local muted session before any network work.
                    // A user can press Space as soon as the window is visible;
                    // profile repair and credit refresh must never reset that turn
                    // after it has already begun.
                    await StartNewSessionAsync();

                    // Watching the speech engine starts HERE, before the network calls below. It
                    // started after them, and each can take seconds to fail when the network is not
                    // up yet (a laptop opened before its Wi-Fi is back): the engine was not even
                    // retried until they gave up. It is what asks for the speech key again.
                    _engineMonitorTimer.Start();

                    // Warm the answer connection immediately. Profile and usage
                    // refreshes below are independent network calls and must not
                    // delay first-answer readiness.
                    _ = WarmBackendAsync();
                    // Every 25 s: shorter than the time a proxy or a home router keeps a quiet connection, so the
                    // next question never has to open a new one. (60 s measured worse: the first question after a
                    // quiet minute paid for DNS, TCP and TLS again.)
                    warmupTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(25) };
                    warmupTimer.Tick += (s2, e2) => _ = WarmBackendAsync();
                    warmupTimer.Start();
                    // While the microphone is open every second counts, so the check is much more frequent: a connection that
                    // died is found and replaced within about ten seconds, before the next question needs it. A HEAD with no
                    // body, only while listening, so a quiet app costs the server nothing extra.
                    _listeningWarmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                    _listeningWarmTimer.Tick += (s2, e2) => { if (isListening) _ = WarmBackendAsync(); };
                    _listeningWarmTimer.Start();

                    // Also repairs accounts restored from disk that have never
                    // signed in through replysis.com. Both calls are deliberately
                    // after local session readiness because they require network I/O.
                    await UserProfileSync.EnsureCurrentUserAsync();
                    await FetchAndDisplayCreditsAsync();
                    UpdateProfileUI();

                    creditsRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(CreditRefreshMinutes) };
                    creditsRefreshTimer.Tick += async (s2, e2) =>
                    {
                        try { await FetchAndDisplayCreditsAsync(); }
                        catch (Exception ex) { DebugWindow.Log("CREDITS_TIMER", ex.Message); }
                    };
                    creditsRefreshTimer.Start();

                    // KEEP-WARM: the answer backend spins its container down when idle, so the
                    // first question after a quiet gap pays a 2-3s cold start ("thinking so long
                    // sometimes"). Ping it every 75s — well under the idle timeout — so the
                    // container stays hot and first-token stays at its ~0.7s warm number.
                    // Defense-in-depth for the "Space does nothing until I click in the app"
                    // bug: after ALL startup work settles, if keyboard focus still landed in
                    // one of the text fields, move it to the window itself so the global Space
                    // toggle isn't swallowed by IsTypingInTextField(). Runs at Input priority
                    // so it fires after any focus changes queued during load.
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            if (IsTypingInTextField())
                            {
                                this.Focusable = true;
                                System.Windows.Input.Keyboard.Focus(this);
                            }
                        }
                        catch (Exception ex) { DebugWindow.Log("FOCUS_RESET", ex.Message); }
                    }), System.Windows.Threading.DispatcherPriority.Input);

                    // Extend stealth (screen-capture exclusion) to the popups — they're
                    // separate windows the main-window stealth doesn't reach.
                    HookPopupStealth(ProfileDropdownPopup);
                    HookPopupStealth(SavedResumesPopup);
                    UpdateListeningModeUi();

                    // On by default and remembered (see AppConfig). The capture
                    // timer itself does not start until an interview has begun,
                    // so nothing is captured on Setup or Past Sessions.
                    _watchScreenMode = SettingsWindow.GetWatchScreenEnabled();
#if DEBUG
                    // Developer builds only: the screen speed test watches the screen whatever this computer's saved
                    // setting is, without changing that setting.
                    if (TestPreparesShots) _watchScreenMode = true;
                    // And presses F8 the way the hotkey does, leaving the focus on the page: Windows' injected key presses
                    // are ignored here on purpose, and the on-screen button brings this window forward, which redraws the
                    // window shadows and title bars the screen check compares.
                    if (TestPreparesShots) StartTestF8Listener();
#endif
                    UpdateWatchScreenUi();
                    // Test the upload line now, while Setup is on screen, so the first question of the interview never
                    // finds a picture still going up. And again whenever the network changes.
                    if (_watchScreenMode) _ = ProbeUplinkAsync();
                    _networkChangedHandler = (_, _) => Dispatcher.BeginInvoke(new Action(() => { _uplink.Reset(); ApplyLineSpeedToCaptures(); }));
                    System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += _networkChangedHandler;

                    // Ready the moment the computer wakes. A connection that was open when the lid closed is dead after it,
                    // and left alone the speech engine finds that out by timing out (twenty seconds) and then backing off,
                    // so the first question after opening the lid met a deaf app. Reconnect as soon as the network is back.
                    _powerHandler = (_, args) =>
                    {
                        if (args.Mode != Microsoft.Win32.PowerModes.Resume) return;
                        Dispatcher.BeginInvoke(new Action(async () => await ReconnectAfterWakeAsync(2500)));
                    };
                    Microsoft.Win32.SystemEvents.PowerModeChanged += _powerHandler;

                    PromptBuilder.DetailedAnswers = SettingsWindow.GetDetailedAnswers();
#if DEBUG
                    ApplyAutoTestLengthOverride();
#endif
                    UpdateAnswerLengthUi();

                    // First launch (no seen-flag yet): show the onboarding so new users
                    // immediately understand the flow, resume/company setup and stealth.
                    if (!File.Exists(OnboardingSeenPath)) ShowOnboarding();
                }
                catch (Exception ex)
                {
                    // Logged and reported, and the app carries on: what failed is almost always one optional piece of the
                    // window, and closing the whole app behind a dialog turned any of them into a crash.
                    DebugWindow.Log("STARTUP_ERR", $"Window load failed: {ex.Message}");
                    ClientErrorReporter.Report("WINDOW-STARTUP", ex);
                }
            };

            transcriptTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TranscriptPollMs) };
            transcriptTimer.Tick += (s, e) => UpdateTranscript();
            transcriptTimer.Start();

            thinkingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ThinkingAnimMs) };
            thinkingTimer.Tick += (s, e) =>
            {
                // Don't overwrite the label when screen analysis is running
                if (_isScreenAnalyzing) return;
                thinkingStep++;
                string dots = new string('.', thinkingStep % 4);
                ThinkingLabel.Text = "Thinking" + dots;
                if (_isCameraMode && answerWindow != null)
                    answerWindow.UpdateAnswer("Thinking" + dots);
            };
        }

        // ══════════════════════════════════════════════════════════════════════
        // LOGIN / LOGOUT
        // ══════════════════════════════════════════════════════════════════════
        private async void SignInHeaderBtn_Click(object sender, RoutedEventArgs e)
        {
            await RequireSignInAsync();
        }

        /// <summary>Temporarily leaves the workspace and returns only after login.</summary>
        private async Task<bool> RequireSignInAsync()
        {
            try
            {
                if (isRecording)
                    await FinalizeSessionAsync();

                var loginWin = new LoginWindow();
                // AnswerWindow is Topmost=True; lower it so the login dialog isn't hidden behind it.
                bool wasTopmost = answerWindow != null && answerWindow.Topmost;
                if (wasTopmost && answerWindow != null) answerWindow.Topmost = false;
                Hide();
                loginWin.ShowDialog();
                if (wasTopmost && answerWindow != null) answerWindow.Topmost = true;
                if (loginWin.LoginSuccess)
                {
                    Show();
                    Activate();
                    UpdateProfileUI();
                    await FetchAndDisplayCreditsAsync();
                    _ = InitializeSpeechPipelineAsync();
                    await StartNewSessionAsync();
                    // Do not persist account PII in the local diagnostic log.
                    DebugWindow.Log("AUTH", "Signed-in account ready");
                    return true;
                }
                Close();
                return false;
            }
            catch (Exception ex)
            {
                DebugWindow.Log("AUTH_ERR", ex.Message);
                Close();
                return false;
            }
        }

        private void ProfileBadge_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
            => ToggleProfileDropdown(ProfileBadge);

        private void ToggleProfileDropdown(FrameworkElement? anchor = null)
        {
            if (ProfileDropdownPopup.IsOpen)
            {
                ProfileDropdownPopup.IsOpen = false;
                return;
            }
            if (anchor != null)
                ProfileDropdownPopup.PlacementTarget = anchor;
            UpdateProfileDropdown();
            ProfileDropdownPopup.IsOpen = true;
            ActivityDiary.Track("menu_opened", ("which", "profile"));
        }

        // Popups are their own top-level windows, so the main window's stealth doesn't cover
        // them — apply capture-exclusion each time one opens (matching current stealth state)
        // so dropdowns never flash into a screen recording during an interview.
        private void HookPopupStealth(System.Windows.Controls.Primitives.Popup popup)
        {
            if (popup == null) return;
            popup.Opened += (s, e) =>
            {
                try
                {
                    if (popup.Child != null &&
                        PresentationSource.FromVisual(popup.Child) is HwndSource src)
                        WindowStealth.SetCaptureExclusion(src.Handle, _stealthMode);
                }
                catch (Exception ex) { DebugWindow.Log("STEALTH", $"popup stealth failed: {ex.Message}"); }
            };
        }

        // Dismiss every floating popup — called when the app loses focus so none of them
        // stay painted on top of whatever window the user switched to.
        private void CloseFloatingPopups()
        {
            try
            {
                if (SavedResumesPopup   != null) SavedResumesPopup.IsOpen   = false;
                if (ProfileDropdownPopup != null) ProfileDropdownPopup.IsOpen = false;
            }
            catch { }
        }

        // Close popups when the user clicks anywhere outside them
        private void Window_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // Close saved-resumes popup
            if (SavedResumesPopup.IsOpen)
            {
                var src2 = e.OriginalSource as DependencyObject;
                var spc = SavedResumesPopup.Child as FrameworkElement;
                bool insidePopup2 = spc != null && src2 != null && IsDescendantOf(src2, spc);
                bool onBtn = src2 != null && IsDescendantOf(src2, SavedResumesBtn);
                if (!insidePopup2 && !onBtn) SavedResumesPopup.IsOpen = false;
            }

            // Close the profile dropdown the same way - it only ever closed by
            // clicking the avatar again (ToggleProfileDropdown's own toggle),
            // never by clicking away, which is the one thing every other menu
            // in the app already does.
            if (ProfileDropdownPopup.IsOpen)
            {
                var src3 = e.OriginalSource as DependencyObject;
                var ppc = ProfileDropdownPopup.Child as FrameworkElement;
                bool insidePopup3 = ppc != null && src3 != null && IsDescendantOf(src3, ppc);
                bool onAvatar = src3 != null && IsDescendantOf(src3, ProfileBadge);
                if (!insidePopup3 && !onAvatar) ProfileDropdownPopup.IsOpen = false;
            }
        }

        private static bool IsDescendantOf(DependencyObject child, DependencyObject parent)
        {
            var cur = child;
            while (cur != null)
            {
                if (cur == parent) return true;
                cur = System.Windows.Media.VisualTreeHelper.GetParent(cur) ??
                      System.Windows.LogicalTreeHelper.GetParent(cur);
            }
            return false;
        }

        private void UpdateProfileDropdown()
        {
            bool loggedIn = UserSession.IsLoggedIn;

            // Avatar + name + status
            string initials = loggedIn ? (UserSession.Initials ?? "?") : "GU";
            string name     = loggedIn ? (UserSession.Name ?? UserSession.Email ?? "User") : "Guest";
            string status   = loggedIn ? (UserSession.Email ?? "") : "Free trial (guest)";

            PopupAvatarInitials.Text  = initials;
            PopupProfileName.Text     = name;
            PopupProfileStatus.Text   = status;
            ApplyAvatarPhoto();

            // Credits card — always use real backend value (guests get 100/month by device ID)
            if (loggedIn && UserSession.IsUnlimited)
            {
                PopupCreditsAmount.Text = "Unlimited";
                PopupCreditsAmount.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFFFF"));
                PopupCreditsPlan.Text = PlanFacts.PlanLabel(UserSession.Plan, loggedIn);
                PopupSignInCardBtn.Visibility = Visibility.Collapsed;
            }
            else if (!_creditsFetched)
            {
                // Backend hasn't responded yet — show loading state and trigger a fresh fetch.
                // When the fetch completes it will re-invoke UpdateProfileDropdown if the popup is still open.
                PopupCreditsAmount.Text = "Loading...";
                PopupCreditsAmount.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#6b7280"));
                PopupCreditsPlan.Text = PlanFacts.PlanLabel(UserSession.Plan, loggedIn);
                PopupSignInCardBtn.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
                _ = FetchAndDisplayCreditsAsync().ContinueWith(_ =>
                    Dispatcher.InvokeAsync(() => { if (ProfileDropdownPopup.IsOpen) UpdateProfileDropdown(); }),
                    TaskScheduler.Default);
            }
            else
            {
                int credits = UserSession.Credits;
                PopupCreditsAmount.Text = PlanFacts.BadgeText(credits);
                string color = credits > 5 ? "#FFFFFF" : "#F87171";
                PopupCreditsAmount.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
                PopupCreditsPlan.Text = PlanFacts.PlanLabel(UserSession.Plan, loggedIn);
                PopupSignInCardBtn.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
            }

            // The slider's 1-100 range maps to a safe real-opacity range of 50-100%.
            double storedOp = SettingsWindow.GetMainWindowOpacity();
            double opPct    = Math.Clamp(1 + (storedOp - 0.50) / 0.50 * 99, 1, 100);
            _suppressOpacitySlider = true;
            PopupOpacitySlider.Value = opPct;
            _suppressOpacitySlider = false;
            PopupOpacityLabel.Text   = $"{(int)opPct}%";

            // Sign In / Sign Out rows
            PopupSignInRow.Visibility  = loggedIn ? Visibility.Collapsed : Visibility.Visible;
            PopupSignOutRow.Visibility = loggedIn ? Visibility.Visible   : Visibility.Collapsed;
        }

        private void PopupOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressOpacitySlider) return;
            if (PopupOpacityLabel != null)
                PopupOpacityLabel.Text = $"{(int)e.NewValue}%";
            // Slider maps to shared app opacity from 50%-100%.
            double opacity = 0.50 + (e.NewValue - 1) / 99.0 * 0.50;
            ApplyGlassOpacity(opacity);
            // Persist the shared preference for the main and eye-mode windows.
            var cfg = SettingsWindow.LoadConfig();
            cfg.MainWindowOpacity = Math.Round(opacity, 3);   // 2 places turned 30% into 31% on reopen
            cfg.OverlayOpacity    = cfg.MainWindowOpacity;
            SettingsWindow.SaveConfig(cfg);

            // Every other window that happens to be open follows the slider too.
            // They each read this setting when they open, so without this a
            // window already on screen keeps the old glass while the main window
            // changes underneath it — the two sitting side by side at different
            // transparencies is more obviously wrong than either value alone.
            Glass.ApplyToOpenWindows(opacity);
        }

        private void PopupSettings_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            ProfileDropdownPopup.IsOpen = false;
            SettingsBtn_Click(sender, new RoutedEventArgs());
        }

        private void PopupSessions_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            ProfileDropdownPopup.IsOpen = false;
            SessionsBtn_Click(sender, new RoutedEventArgs());
        }

        private void PopupSignIn_Click(object sender, RoutedEventArgs e)
        {
            ProfileDropdownPopup.IsOpen = false;
            SignInHeaderBtn_Click(sender, new RoutedEventArgs());
        }

        private async void PopupSignOut_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            ProfileDropdownPopup.IsOpen = false;
            if (isRecording)
                await FinalizeSessionAsync();
            ActivityDiary.SignedOut("user");   // before Clear: sent with this account's own token
            UserSession.Clear();
            _creditsFetched = false;
            SetLoggedOutUI();
            DebugWindow.Log("AUTH", "Signed out; sign-in is required to continue");
            if (!await RequireSignInAsync()) Close();
        }

        private async Task SwitchToGuestSessionAsync()
        {
            if (_guestTransitionInProgress) return;
            _guestTransitionInProgress = true;
            try
            {
                if (isRecording)
                    await FinalizeSessionAsync();
                ActivityDiary.SignedOut("refused");
                UserSession.Clear();
                _creditsFetched = false;
                SetLoggedOutUI();
                // Kept as the recovery call site for an expired Firebase token,
                // but there is no guest fallback anymore. Falling back used to
                // give a device its free answers and then give the signed-in account
                // another set.
                if (!await RequireSignInAsync()) Close();
            }
            catch (Exception ex)
            {
                DebugWindow.Log("AUTH", $"Could not return to sign-in: {ex.Message}");
            }
            finally
            {
                _guestTransitionInProgress = false;
            }
        }

        private long _answerIdentityGeneration = -1;
        private void CancelAnswerAfterIdentityChange()
        {
            long identity = UserSession.Identity.Current;
            if (identity == _answerIdentityGeneration) return;
            _answerIdentityGeneration = identity;
            ResetScreenSession();
            _ = CloudSessionSync.ResetSessionAsync();
            try { _aiCts?.Cancel(); } catch { }
            _aiCts = null;
            _flushing = false;
            StopThinkingUi();
            _answers.Clear();
            UpdateHistoryNav();
            ClearAnswer();
            SetTranscript("");
            TranscriptHint.Visibility = Visibility.Visible;
            answerWindow?.UpdateAnswer("");
            answerWindow?.UpdateQuestion("");
        }

        private void UpdateProfileUI()
        {
            CancelAnswerAfterIdentityChange();
            SessionsPanelHost?.ResetForIdentityChange();
            // Header profile badge — always visible
            ProfileBadge.Visibility    = Visibility.Visible;
            SignInHeaderBtn.Visibility = Visibility.Collapsed;

            string initials = UserSession.IsLoggedIn ? (UserSession.Initials ?? "?") : "GU";
            string firstName = UserSession.IsLoggedIn
                ? (UserSession.Name?.Split(' ')[0] ?? UserSession.Email ?? "")
                : "";
            AvatarInitials.Text    = initials;
            ProfileNameLabel.Text  = firstName;
            AvatarInitials.Foreground = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString("#FFFFFF"));
            ApplyAvatarPhoto();
        }

        // ── Google/account profile photo ──────────────────────────────────────
        private ImageBrush? _avatarBrush;
        private string      _avatarBrushUrl = "";

        private string _avatarLoadingUrl = "";

        private void ApplyAvatarPhoto()
        {
            string url = UserSession.IsLoggedIn ? (UserSession.PhotoUrl ?? "") : "";
            if (string.IsNullOrWhiteSpace(url) ||
                !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                HideAvatarPhoto();
                return;
            }

            if (_avatarBrush != null && _avatarBrushUrl == url)
            {
                ShowAvatarBrush(_avatarBrush);
                return;
            }

            // The initials stand in until the picture is here. The picture is fetched in the background: loading it
            // straight from the address here made the whole window wait for the network, and on a slow or captive
            // connection the app showed "Not responding" at launch for as long as the request took.
            HideAvatarPhoto();
            if (_avatarLoadingUrl == url) return;
            _avatarLoadingUrl = url;
            _ = LoadAvatarPhotoAsync(url, uri);
        }

        private async Task LoadAvatarPhotoAsync(string url, Uri uri)
        {
            try
            {
                byte[] bytes;
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                    bytes = await SharedHttpClient.HttpShort.GetByteArrayAsync(uri, timeout.Token);
                // Resumes here on the window's own thread. Dropped when the window is gone or a different account is
                // signed in by now, and when the file is not a sensible size for a profile picture.
                if (_windowClosed || !UserSession.IsLoggedIn || (UserSession.PhotoUrl ?? "") != url) return;
                if (bytes.Length == 0 || bytes.Length > 4 * 1024 * 1024) return;

                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                using (var stream = new MemoryStream(bytes))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
                    bmp.StreamSource = stream;
                    bmp.EndInit();
                }
                bmp.Freeze();
                _avatarBrush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                _avatarBrushUrl = url;
                ShowAvatarBrush(_avatarBrush);
            }
            catch (Exception ex)
            {
                DebugWindow.Log("AVATAR", $"photo load failed: {ex.GetType().Name}");
                if (!_windowClosed) HideAvatarPhoto();
            }
            finally
            {
                if (_avatarLoadingUrl == url) _avatarLoadingUrl = "";
            }
        }

        private void ShowAvatarBrush(ImageBrush brush)
        {
            if (AvatarPhoto != null)        { AvatarPhoto.Fill = brush;      AvatarPhoto.Visibility = Visibility.Visible; }
            if (PopupAvatarPhoto != null)   { PopupAvatarPhoto.Fill = brush; PopupAvatarPhoto.Visibility = Visibility.Visible; }
            if (AvatarInitials != null)      AvatarInitials.Visibility = Visibility.Hidden;
            if (PopupAvatarInitials != null) PopupAvatarInitials.Visibility = Visibility.Hidden;
        }

        private void HideAvatarPhoto()
        {
            if (AvatarPhoto != null)         AvatarPhoto.Visibility = Visibility.Collapsed;
            if (PopupAvatarPhoto != null)    PopupAvatarPhoto.Visibility = Visibility.Collapsed;
            if (AvatarInitials != null)      AvatarInitials.Visibility = Visibility.Visible;
            if (PopupAvatarInitials != null) PopupAvatarInitials.Visibility = Visibility.Visible;
        }

        private void SetLoggedOutUI()
        {
            CancelAnswerAfterIdentityChange();
            SessionsPanelHost?.ResetForIdentityChange();
            // No guest mode: show the account action rather than a trial balance.
            ProfileBadge.Visibility    = Visibility.Collapsed;
            SignInHeaderBtn.Visibility = Visibility.Visible;
            AvatarInitials.Text        = "";
            ProfileNameLabel.Text      = "";
            AvatarInitials.Foreground  = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString("#FFFFFF"));
            HideAvatarPhoto();

            // Never fetch a device-scoped guest balance; accounts have one server
            // balance that follows them across both desktop and website.
            CreditsLabel.Text           = "Answers";
            CreditsPlanLabel.Text       = "";
            CreditsPlanLabel.Visibility = Visibility.Collapsed;
            CreditsIcon.Text            = "";
            CreditsLabel.Foreground     = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString("#FFFFFF"));
            SetCreditsBadgeStyle("#0f2a1a", "#1a6b3a");

            UserSession.IsGuestSession = false;

        }

        // ══════════════════════════════════════════════════════════════════════
        // CREDITS
        // ══════════════════════════════════════════════════════════════════════
        private bool OutOfAnswersHere() =>
            !UserSession.IsUnlimited && _creditsFetched && UserSession.Credits < CreditsCriticalThreshold && _minutesBalance <= 0;

        private DateTime _lastCreditsOnFocusUtc;

        /// <summary>Coming back from the website after paying: the new answers should be there, not five minutes later.</summary>
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (!OutOfAnswersHere() || DateTime.UtcNow - _lastCreditsOnFocusUtc < TimeSpan.FromSeconds(20)) return;
            _lastCreditsOnFocusUtc = DateTime.UtcNow;
            _ = FetchAndDisplayCreditsAsync(force: true);
        }

        private async Task FetchAndDisplayCreditsAsync(bool force = false)
        {
            await _creditsFetchGate.WaitAsync();
            try
            {
                if (!force && _creditsFetched &&
                    DateTime.UtcNow - _lastCreditsFetchUtc < TimeSpan.FromSeconds(2))
                    return;

            // Refresh token for signed-in users only; guests have no token to refresh.
            if (UserSession.IsLoggedIn)
                await UserSession.TryRefreshAsync();

            await FetchListeningTimeAsync();

            void CLog(string msg) => DebugWindow.Log("CREDITS", msg);

            CLog($"Fetching... guest={UserSession.IsGuestSession}");

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get,
                    $"{BackendUrl}/api/v1/interview/credits");

                // Only add Authorization header when we have a real token;
                // sending "Bearer " (empty) can throw a header parse exception in .NET.
                if (!string.IsNullOrEmpty(UserSession.IdToken))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");

                // Always send device ID — backend uses this to track per-device guest credits
                // and enforce the monthly 100-credit limit per physical machine.
                req.Headers.TryAddWithoutValidation("X-Device-Id", DeviceIdentity.Current);

                using var res = await _creditsClient.SendAsync(req);
                string body = await res.Content.ReadAsStringAsync();
                // Response bodies may gain account fields over time. Log the
                // status and the parsed non-PII balance below, not raw JSON.
                CLog($"HTTP {(int)res.StatusCode}");

                if (!res.IsSuccessStatusCode)
                {
                    KeepLastKnownBalanceOnFailedRefresh();
                    return;
                }

                using var doc = JsonDocument.Parse(body);
                int credits = doc.RootElement.TryGetProperty("credits", out var c) ? c.GetInt32() : 0;
                string plan = doc.RootElement.TryGetProperty("plan", out var p) ? p.GetString() ?? "free" : "free";
                // The Practice plan sits on a free account (2026-10-27): not the one-time free answers. The free trial runs on
                // "pro" but is not Pro: read as "trial", it is never called Pro, never promised a refill, and its last answer
                // brings the upgrade prompt (a trial customer saw "pro plan" and "500 answers each month").
                bool practiceFlag = doc.RootElement.TryGetProperty("practice", out var pr) && pr.ValueKind == JsonValueKind.True;
                bool trialFlag = doc.RootElement.TryGetProperty("trial", out var tr) && tr.ValueKind == JsonValueKind.True;
                plan = PlanFacts.PlanFromReply(plan, trialFlag, practiceFlag);
                bool isUnlimited = doc.RootElement.TryGetProperty("isUnlimited", out var u) ? u.GetBoolean() : false;
                _minutesBalance = doc.RootElement.TryGetProperty("minutesBalance", out var mb) && mb.TryGetInt32(out int mbv)
                    ? Math.Max(0, mbv) : 0;

                UserSession.Credits = credits;
                UserSession.Plan = plan;
                UserSession.IsUnlimited = isUnlimited;
                // When the answers refresh, from the server (round 38): a monthly subscription refills on its own day.
                UserSession.RefreshesAt = PlanFacts.ParseRefreshesAt(
                    doc.RootElement.TryGetProperty("refreshesAt", out var ra) && ra.ValueKind == JsonValueKind.String ? ra.GetString() : null);
                CLog($"Parsed: {credits} credits | {plan} | unlimited={isUnlimited}");

                // A refusal for credits that the balance contradicts is stale: forget it and ask for the
                // speech key now, instead of sitting out the five minute wait (see CreditsRefusalIsStale).
                if (RecoveryPolicy.CreditsRefusalIsStale(UserSession.SpeechmaticsOutOfCredits, isUnlimited, credits, AnswerCreditCost))
                {
                    CLog("The speech key was refused for credits, but the balance says otherwise; asking again now.");
                    UserSession.ForceSpeechRetry();
                }

                Dispatcher.Invoke(() =>
                {
                    CreditsPlanLabel.Visibility = Visibility.Collapsed;

                    if (isUnlimited)
                    {
                        // "Unlimited" here means the owner allow-list, not a specific
                        // plan tier, so name whichever plan the backend actually sent
                        // rather than assuming Pro. A Max subscriber must not see "Pro".
                        string planName = string.IsNullOrWhiteSpace(plan)
                            ? "Pro"
                            : char.ToUpperInvariant(plan[0]) + plan[1..];
                        CreditsLabel.Text = $"{planName}, unlimited";
                        // The Setup summary shows this text beside the label, and it used to carry the XAML's " left".
                        CreditsPlanLabel.Text = "";
                        CreditsIcon.Text = "";
                        SetCreditsBadgeStyle("", "");
                        CreditsLabel.Foreground = new SolidColorBrush(
                            (Color)ColorConverter.ConvertFromString("#FFFFFF"));
                    }
                    else
                    {
                        string display = credits >= 1000 ? $"{credits / 1000.0:F1}k" : credits.ToString("N0");

                        // Two limits stop an interview, and showing only one of them
                        // is how a support ticket starts. Somebody with two thousand
                        // credits on the badge and no listening time left reads a
                        // healthy number and a dead microphone, and concludes the
                        // app is broken rather than that they reached a limit.
                        //
                        // So both are shown, and whichever one is actually about to
                        // stop them is the one coloured. Credits alone were never
                        // the whole truth: they meter questions, and the microphone
                        // bills by the hour.
                        // One meter for the user: credits. The badge used to add the
                        // listening time ("55 credits, 0m left") and read as a
                        // contradiction when one ran out before the other (a tester on
                        // the Free plan, 2026-09-29). Owner: "credits, and no minutes,
                        // no hours, nothing". Listening is still limited on the server
                        // as a fair use guard, and says so in words only if it is ever hit.
                        bool limitReached = _audioMinutesRemaining == 0;
                        // Minutes only for someone living on minutes. A Pro customer with a gift minute left saw "1 min left"
                        // while holding 500 answers (2026-10-22): a paid plan with answers shows answers.
                        bool planCovers = UserSession.IsUnlimited || (IsPaidPlan(UserSession.Plan) && credits >= CreditsCriticalThreshold * 4);
                        CreditsLabel.Text = _minutesBalance > 0 && !planCovers
                            ? $"{_minutesBalance} min left"
                            : PlanFacts.BadgeText(credits);
                        if (CreditsBadge != null)
                            CreditsBadge.ToolTip = ExplainCredits(credits, limitReached, OnFreeTrial());
                        CreditsIcon.Text = "";

                        // Pure glass: badge stays neutral; only the numeral flips to soft
                        // red when the balance is genuinely critical.
                        SetCreditsBadgeStyle("", "");
                        bool creditsLow = credits <= CreditsCriticalThreshold;
                        string creditColor = creditsLow ? "#F87171" : "#FFFFFF";
                        CreditsLabel.Foreground = new SolidColorBrush(
                            (Color)ColorConverter.ConvertFromString(creditColor));

                        // Nothing next to the answers badge. It used to say "Monthly listening limit reached" in red; the
                        // banner explains a limit in words when there is one, and the badge only ever talks about answers.
                        CreditsPlanLabel.Text = "";
                        CreditsPlanLabel.Visibility = Visibility.Collapsed;
                    }
                    CLog($"Badge set to: {CreditsLabel.Text}");
                });

                _creditsFetched = true;
                _lastCreditsFetchUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                KeepLastKnownBalanceOnFailedRefresh();
                CLog($"EXCEPTION {ex.GetType().Name}: {ex.Message}");
            }
            }
            finally
            {
                _creditsFetchGate.Release();
            }
        }

        /// <summary>
        /// A refresh that fails (a dropped connection, a server hiccup) must not wipe a balance that was already
        /// on screen. It used to replace "1,358 answers" with the bare word "Answers" until the next refresh five
        /// minutes later, which looks exactly like "where are my answers". Only when no balance has ever been
        /// shown is there nothing to keep, and the neutral word stays.
        /// </summary>
        private void KeepLastKnownBalanceOnFailedRefresh()
        {
            if (_creditsFetched) return;
            Dispatcher.Invoke(() => { CreditsLabel.Text = "Answers"; CreditsPlanLabel.Visibility = Visibility.Collapsed; });
        }

        private void SetCreditsBadgeStyle(string bg, string border)
        {
            // Pure-glass theme: the credits badge is always neutral frosted glass,
            // regardless of balance. (Status is conveyed by the numeral only.)
            CreditsBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0DFFFFFF"));
            CreditsBadge.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1AFFFFFF"));
        }

        private async void CreditsBadge_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // Clicking the balance also asks the speech service again, so someone who has
            // just upgraded or topped up does not have to restart the app or wait.
            if (!_engineOnline && CurrentProblem() is { } p &&
                p is ListeningProblems.Kind.NoListeningTime or ListeningProblems.Kind.NoCredits)
            {
                UserSession.ForceSpeechRetry();
                _problemsShown.Clear();
                DebugWindow.Log("MODE", "Balance clicked: asking the speech service again.");
                _ = InitializeSpeechPipelineAsync();
            }
            await OpenCreditsDetailsAsync();
        }

        private async void PopupCreditsCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source && IsDescendantOf(source, PopupSignInCardBtn))
                return;
            e.Handled = true;
            ProfileDropdownPopup.IsOpen = false;
            await OpenCreditsDetailsAsync();
        }

        private async Task OpenCreditsDetailsAsync()
        {
            if (_creditsWindow?.IsVisible == true)
            {
                _creditsWindow.Activate();
                return;
            }

            _creditsWindow = new CreditsWindow { Owner = this };
            _creditsWindow.Closed += (_, _) => _creditsWindow = null;
            _creditsWindow.Show();

            await FetchAndDisplayCreditsAsync();
            _creditsWindow?.RefreshFromSession();
        }

        // ══════════════════════════════════════════════════════════════════════
        // OPACITY / SCRIPT FOLDER
        // ══════════════════════════════════════════════════════════════════════
        private void ApplyMainWindowOpacity()
        {
            ApplyGlassOpacity(SettingsWindow.GetMainWindowOpacity());
        }

        // Backdrop and button fills follow the shared glass setting; labels and icons
        // remain crisp. Window opacity itself never fades the content.
        private void ApplyGlassOpacity(double op)
        {
            Glass.ApplyButtonMaterials(op);
            this.Opacity = 1.0;
            // Map the stored 0.50-1.0 preference onto backdrop alpha 0-100% so the
            // slider percentage reads directly as glass darkness (25% slider = ~25%
            // black backdrop = mostly see-through glass; 100% = solid). A small floor
            // keeps the frame faintly visible at the extreme.
            double bd = Math.Clamp((op - 0.50) / 0.50, 0.06, 1.0);
            byte a = (byte)Math.Clamp(bd * 255.0, 0, 255);
            if (MainAppBorder != null)
                MainAppBorder.Background = new SolidColorBrush(Color.FromArgb(a, 0x09, 0x0B, 0x12));
            answerWindow?.ApplyOverlayOpacity();
        }

        private static string FindScriptFolder(string startDir)
        {
            if (File.Exists(Path.Combine(startDir, "speechmatics_engine.py"))) return startDir;
            string? dir = startDir;
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir, "speechmatics_engine.py"))) return dir;
                dir = Directory.GetParent(dir)?.FullName;
            }
            return startDir; // fallback to app directory
        }

        // ══════════════════════════════════════════════════════════════════════
        // STEALTH MODE
        // ══════════════════════════════════════════════════════════════════════
        private void StealthBtn_Click(object sender, RoutedEventArgs e) => ToggleStealth();
        private void StealthToggle_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => ToggleStealth();

        private void ToggleStealth()
        {
            _stealthMode = !_stealthMode;
            ClientErrorReporter.StealthState = _stealthMode ? "STEALTH: on" : "STEALTH: OFF in Settings";

            // Persist BEFORE applying: every other window reads
            // SettingsWindow.GetStealthMode() in its constructor, so one created
            // right after this point must see the new value, not the old one.
            // Persist so the Settings toggle and the account-menu toggle stay in sync.
            try
            {
                var cfg = SettingsWindow.LoadConfig();
                cfg.StealthMode = _stealthMode;
                SettingsWindow.SaveConfig(cfg);
            }
            catch (Exception ex) { DebugWindow.Log("STEALTH", $"persist failed: {ex.Message}"); }

            ApplyStealthToAllWindows();
            UpdateStealthBtn();
            UpdateScreenShareStatus();
            if (_stealthMode && _hidingResult == "checking") _ = VerifyHidingAsync();
        }

        /// <summary>
        /// Applies the current stealth setting to every open window rather than only
        /// the main one. The answer/camera overlay is a separate top-level window with
        /// its own HWND, so its capture-exclusion flag stays exactly as it was set when
        /// the window was constructed until something clears it. That is why turning
        /// stealth off used to leave the overlay hidden from screen capture while the
        /// main window correctly became visible again.
        /// </summary>
        private void ApplyStealthToAllWindows()
        {
            try { WindowStealth.SetStealthMode(this, _stealthMode); }
            catch (Exception ex) { DebugWindow.Log("STEALTH", ex.Message); }
            WindowStealth.RefreshPointer();   // the plain arrow while hidden, at once rather than on the next sweep

            // The overlay may not be in Application.Current.Windows yet if it has
            // never been shown, so set it explicitly.
            if (answerWindow != null)
            {
                try { WindowStealth.SetStealthMode(answerWindow, _stealthMode); }
                catch (Exception ex) { DebugWindow.Log("STEALTH", $"overlay: {ex.Message}"); }
            }

            try
            {
                var app = Application.Current;
                if (app == null) return;
                foreach (Window w in app.Windows)
                {
                    if (w == null || ReferenceEquals(w, this) || ReferenceEquals(w, answerWindow)) continue;
                    try { WindowStealth.SetStealthMode(w, _stealthMode); }
                    catch (Exception ex) { DebugWindow.Log("STEALTH", $"{w.GetType().Name}: {ex.Message}"); }
                }
            }
            catch (Exception ex) { DebugWindow.Log("STEALTH", $"enumerate failed: {ex.Message}"); }
        }

        // Clicking the stealth pill toggles stealth — a fast, discoverable control.

        // Drive the premium toolbar stealth pill (dot + icon + label + halo glow) so the
        // user can SEE at a glance whether they're hidden from screen capture.
        /// <summary>
        /// Kept as a no-op. The stealth pill was removed from the toolbar and the
        /// setting now lives in Settings alone, but the toggle paths still call this
        /// and there is no toolbar element left to repaint.
        /// </summary>
        private void UpdateStealthBtn() { }

        // ── FIRST-RUN ONBOARDING ────────────────────────────────────────────
        private string OnboardingSeenPath => Path.Combine(AppDataFolder, "onboarding_seen.flag");

        private void ShowOnboarding()
        {
            try { if (OnboardingOverlay != null) OnboardingOverlay.Visibility = Visibility.Visible; }
            catch (Exception ex) { DebugWindow.Log("ONBOARD", ex.Message); }
        }

        private async void OnboardingClose_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (OnboardingOverlay != null) OnboardingOverlay.Visibility = Visibility.Collapsed;
                try { File.WriteAllText(OnboardingSeenPath, "1"); } catch { }
                // Hand keyboard focus back to the window so SPACE works right away.
                this.Focusable = true;
                System.Windows.Input.Keyboard.Focus(this);
            }
            catch (Exception ex) { DebugWindow.Log("ONBOARD", ex.Message); }
        }

        private void HelpBtn_Click(object sender, RoutedEventArgs e) => ShowOnboarding();

        /// <summary>
        /// Invite a friend (owner 2026-10-21): copies this person's referral link. When the friend signs up through it, both get
        /// five free answers; the website's /api/referral makes the code and pays the reward on the server.
        /// </summary>
        private async void ProfileInvite_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            try { if (ProfileDropdownPopup != null) ProfileDropdownPopup.IsOpen = false; } catch { }
            if (!UserSession.IsLoggedIn)
            {
                ShowInAppAlert("Sign in to invite friends", "Sign in first, then your invite link is one click away.", report: false);
                return;
            }
            try
            {
                await UserSession.EnsureFreshTokenAsync();
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://replysis.com/api/referral");
                req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using HttpResponseMessage res = await SharedHttpClient.HttpShort.SendAsync(req, cts.Token);
                string body = await res.Content.ReadAsStringAsync();
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                string link = res.IsSuccessStatusCode && doc.RootElement.TryGetProperty("link", out var l) ? l.GetString() ?? "" : "";
                if (link.Length == 0) throw new InvalidOperationException($"HTTP {(int)res.StatusCode}");

                try { Clipboard.SetText(link); } catch { }
                string share = "I use Replysis for interview practice and live help. Sign up with my link and we both get 5 free answers: " + link;
                ShowInAppAlert("Invite link copied",
                    $"Send it to a friend. When they sign up, you both get 5 free answers. {link}",
                    persist: true, actionLabel: "Share on WhatsApp",
                    action: () =>
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo("https://wa.me/?text=" + Uri.EscapeDataString(share)) { UseShellExecute = true });
                        }
                        catch { }
                    },
                    report: false);
                DebugWindow.Log("INVITE", "Invite link copied.");
            }
            catch (Exception ex)
            {
                DebugWindow.Log("INVITE", $"Invite link failed: {ex.GetType().Name} {ex.Message}");
                ShowInAppAlert("Invite link not ready", "Try again in a moment, or open replysis.com/account to copy it there.", report: false);
            }
        }

        private void ProfileHowItWorks_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            try { if (ProfileDropdownPopup != null) ProfileDropdownPopup.IsOpen = false; } catch { }
            ShowOnboarding();
        }

        // CAMERA MODE
        // ══════════════════════════════════════════════════════════════════════
        private void CameraMode_Click(object sender, RoutedEventArgs e) => EnterCompactMode("menu");

        private void EnterCompactMode(string via)
        {
            UpdateModeMenuPill();   // the compact bar's pill shows the current choice from the start
            if (answerWindow == null)
            {
                DebugWindow.Log("CAMERA", "Overlay is unavailable; keeping the main workspace visible.");
                return;
            }

            if (!_isCameraMode) ActivityDiary.Track("window_changed", ("to", "compact"), ("via", via));
            _isCameraMode = true;
            NormalModeGrid.Visibility = Visibility.Collapsed;
            answerWindow.ToggleCameraMode(true);

            // The switch may have been set before compact was opened, and the
            // overlay starts from its XAML default, so it would have shown OFF
            // while the screen was being watched.
            answerWindow.SetWatchScreenState(_watchScreenMode);
            // The same goes for the microphone. The compact bar starts at "Ready, Ctrl+Alt+Space to listen" and is only told the
            // state when it next changes, so opening it in the middle of a listening session showed "Ready" while the app was
            // listening, and a person who pressed the shortcut it suggested turned listening off. Found in the real installed
            // app on 2026-10-10: the bar read "Ready" with Auto listening and answering questions.
            UpdateMicUi();
            this.Hide();
        }

        private void ExitCameraMode_Click(object sender, RoutedEventArgs e) => ExitCameraMode();

        private void ExitCameraMode()
        {
            // The compact bar's own button and its menu's "Full window" both arrive here.
            if (_isCameraMode) ActivityDiary.Track("window_changed", ("to", "full"), ("via", "menu"));
            _isCameraMode = false;
            this.Show();
            RestoreMainWindowFrame();
            NormalModeGrid.Visibility = Visibility.Visible;
            if (answerWindow != null) answerWindow.ToggleCameraMode(false);
        }

        private void RestoreMainWindowFrame()
        {
            var workArea = SystemParameters.WorkArea;
            Width = Math.Min(DefaultMainWindowWidth, workArea.Width);
            Height = Math.Min(DefaultMainWindowHeight, workArea.Height);
            Top = workArea.Top + (workArea.Height - Height) / 2;
            Left = workArea.Left + (workArea.Width - Width) / 2;
        }

        // ══════════════════════════════════════════════════════════════════════
        // MIC
        // ══════════════════════════════════════════════════════════════════════
        private bool _spaceHandling = false;


        // ══════════════════════════════════════════════════════════════════════
        // IN-APP ALERT
        // Replaces MessageBox for anything that can fire while an interview is
        // running. A MessageBox is its own top-level window, so it never gets the
        // WDA_EXCLUDEFROMCAPTURE flag WindowStealth applies, and it showed up on
        // the interviewer's screen share. This banner is inside a window that is
        // already excluded from capture, and it is not modal.
        // ══════════════════════════════════════════════════════════════════════

        private DispatcherTimer? _alertTimer;

        /// <param name="persist">
        /// Keep the banner up until dismissed. Used for faults the user has to act
        /// on, which a timed banner would hide again before they had read it.
        /// </param>
        private bool _bannerIsUpdate;

        // True while the banner on screen is the explanation of a speech problem (see ShowProblemOnce), which is
        // taken down by itself when the problem goes away. Any other banner is never touched by that.
        private bool _bannerIsProblem;

        private void HideProblemBannerIfShowing()
        {
            if (!_bannerIsProblem) return;
            _bannerIsProblem = false;
            _alertTimer?.Stop();
            _inAppAlertAction = null;
            if (InAppAlert != null) InAppAlert.Visibility = Visibility.Collapsed;
            DebugWindow.Log("MODE", "The problem is over; its notice was taken down.");
        }

        internal void ShowInAppAlert(string title, string message, bool persist = false,
                                    string? actionLabel = null, Action? action = null, bool isUpdate = false,
                                    bool report = true)
        {
            if (!isUpdate && report)
                ReportProblem("alert", "alert-" + ClientErrorReporter.Slug(title),
                              title + ": " + (message.Length > 120 ? message[..120] : message));
            else
                ActivityDiary.NoticeShown(isUpdate ? "update" : "alert-" + ClientErrorReporter.Slug(title));
            _bannerIsProblem = false;
            _engineStartNoticeUp = false;
            _updateComingNoticeFor = null;
            _bannerIsUpdate = isUpdate;
            // In compact overlay the main window is hidden, so the banner would
            // never be seen. The overlay is the visible surface there.
            if (_isCameraMode && answerWindow != null)
            {
                // An update notice is not worth an answer: it waits for the full window (UpdatePolicy.HoldNotice).
                if (!isUpdate)
                    answerWindow.UpdateAnswer(string.IsNullOrWhiteSpace(message) ? title : title + "\n\n" + message);
                return;
            }

            if (InAppAlert == null) return;

            InAppAlertTitle.Text = title;
            InAppAlertBody.Text = message;
            if (InAppAlertAction != null)
            {
                InAppAlertAction.Content = actionLabel ?? "";
                InAppAlertAction.Visibility = string.IsNullOrWhiteSpace(actionLabel) || action == null
                    ? Visibility.Collapsed : Visibility.Visible;
            }
            _inAppAlertAction = action;
            InAppAlertBody.Visibility = string.IsNullOrWhiteSpace(message)
                ? Visibility.Collapsed
                : Visibility.Visible;
            InAppAlert.Visibility = Visibility.Visible;

            _alertTimer?.Stop();
            if (persist) return;

            _alertTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
            _alertTimer.Tick += (_, _) =>
            {
                _alertTimer?.Stop();
                if (InAppAlert != null) InAppAlert.Visibility = Visibility.Collapsed;
            };
            _alertTimer.Start();
        }

        /// <summary>
        /// Keeps an installed copy current on its own. On an installed copy the
        /// new version is fetched in the background and swapped in the next time
        /// the app closes, so the user never has to go looking for it and is never
        /// interrupted to get it. On a copy that cannot update itself, a build
        /// straight out of a folder or an older packaged install, it falls back to
        /// simply saying a newer version exists.
        ///
        /// Deliberately quiet either way: it waits so it never competes with the
        /// engine starting, says nothing at all when there is nothing to say, and
        /// uses the in-app banner rather than a dialog, which would show up on a
        /// screen share.
        /// </summary>
        private string? _updateAnnouncedFor;

        private async Task NotifyIfUpdateAvailableAsync()
        {
            TimeSpan every = UpdatePolicy.RecheckEvery;
#if DEBUG
            if (int.TryParse(Environment.GetEnvironmentVariable("REPLYSIS_UPDATE_RECHECK_SECONDS"), out int testSeconds) && testSeconds > 0)
                every = TimeSpan.FromSeconds(testSeconds);
#endif
            try { await Task.Delay(UpdatePolicy.FirstCheck); } catch { return; }

            // Not once. It used to look a single time, twelve seconds after opening, so an app
            // left open when a release came out never noticed it (2026-09-29).
            while (!_windowClosed)
            {
                try { await CheckForUpdateOnceAsync(); }
                catch (Exception ex) { DebugWindow.Log("UPDATE", $"Update check skipped: {ex.GetType().Name}"); }

                try { await Task.Delay(every); } catch { return; }
            }
        }

        private string? _updateComingFor;

        // The version whose "on its way" notice is the banner on screen right now; null once anything replaces it.
        private string? _updateComingNoticeFor;

        /// <summary>The early notice: an update was found and is downloading. Replaced by "ready" when it is staged.</summary>
        private void OnUpdateFound(string version)
        {
            if (_updateComingFor == version || _updateAnnouncedFor == version) return;
            _updateComingFor = version;
            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                if (HoldUpdateNotice() || _updateAnnouncedFor == version) return;   // never during a live interview
                DebugWindow.Log("UPDATE", $"Update found, getting it ready: {version}.");
                ShowInAppAlert($"Replysis {version} is on its way",
                    "Getting it ready in the background. Keep working; a Restart button appears here in a moment.",
                    persist: true, isUpdate: true);
                _updateComingNoticeFor = version;
            }));
        }

        private bool HoldUpdateNotice() =>
            UpdatePolicy.HoldNotice(isListening, _interviewStarted, isProcessing, _flushing, _isCameraMode);

        private async Task CheckForUpdateOnceAsync()
        {
            if (_updateComingFor == null) { UpdateService.UpdateFound -= OnUpdateFound; UpdateService.UpdateFound += OnUpdateFound; }
            string? found;
            bool managed = UpdateService.IsManaged;
            bool store = AppUpdates.Current == AppUpdates.Channel.Store;
            found = managed || store
                ? await AppUpdates.CheckAndStageAsync()
                : await SettingsWindow.GetNewerVersionOrNullAsync();

            DebugWindow.Log("UPDATE", string.IsNullOrEmpty(found) ? "Checked for updates: none." : $"Checked for updates: {found} found.");
            if (UpdatePolicy.WithdrawComingNotice(found, _updateComingFor))
            {
                // The download did not finish, so the promised Restart button is not coming this time.
                _updateComingFor = null;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_updateComingNoticeFor == null) return;
                    _updateComingNoticeFor = null;
                    if (InAppAlert != null) InAppAlert.Visibility = Visibility.Collapsed;
                    DebugWindow.Log("UPDATE", "The update did not finish downloading; its notice was taken down until the next check.");
                    RestoreProblemNoticeAfterUpdateNotice();
                });
            }
            if (!UpdatePolicy.ShouldAnnounce(found, _updateAnnouncedFor)) return;

            // Never during a live interview: held until it is over, then shown straight away.
            while (HoldUpdateNotice() && !_windowClosed)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(10)); } catch { return; }
            }
            if (_windowClosed) return;
            _updateAnnouncedFor = found;

            // Announced whatever else is on screen. It used to be skipped while a problem
            // notice was showing, which hid the update from exactly the person the update
            // fixes. The problem is still explained by the badge and the answer area, and the
            // notice comes back when this one is dismissed.
            await Dispatcher.InvokeAsync(() =>
            {
                DebugWindow.Log("UPDATE", $"Update announced: {found}.");
                if (store)
                    ShowInAppAlert(
                        "A new Replysis is ready",
                        "Update from the Microsoft Store when you are not in an interview. Nothing changes until you choose.",
                        persist: true, actionLabel: "Update", action: StoreUpdateService.OpenStoreListing, isUpdate: true);
                else if (managed)
                    ShowInAppAlert(
                        $"Replysis {found} is ready",
                        "Restart now to update, or it installs by itself the next time you open Replysis. Nothing changes until you choose.",
                        persist: true, actionLabel: "Restart and update", action: AppUpdates.RestartToUpdate, isUpdate: true);
                else
                    ShowInAppAlert(
                        $"Version {found} is available",
                        $"You are on {SettingsWindow.InstalledVersion()}. Download the new version and install it over this one.",
                        persist: true, actionLabel: "Download", action: AppUpdates.OpenDownloadPage, isUpdate: true);
            });
        }

        /// <summary>After an update notice is closed, a problem notice it replaced comes back.</summary>
        private void RestoreProblemNoticeAfterUpdateNotice()
        {
            if (!_bannerIsUpdate) return;
            _bannerIsUpdate = false;
            if (_problemsShown.Count == 0) return;
            _problemsShown.Clear();
            UpdateMicUi();
        }

        private void InAppAlertDismiss_Click(object sender, RoutedEventArgs e)
        {
            _alertTimer?.Stop();
            if (InAppAlert != null) InAppAlert.Visibility = Visibility.Collapsed;
            RestoreProblemNoticeAfterUpdateNotice();
        }

        private void CompactOverlayPill_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            ProfileDropdownPopup.IsOpen = false;
            SavedResumesPopup.IsOpen = false;
            CameraMode_Click(sender, new RoutedEventArgs());
        }

        private void InAppAlertAction_Click(object sender, RoutedEventArgs e)
        {
            var act = _inAppAlertAction;
            _inAppAlertAction = null;
            if (InAppAlert != null) InAppAlert.Visibility = Visibility.Collapsed;
            act?.Invoke();
        }

        // ── Interview / Practice ────────────────────────────────────────────────
        private void SegInterview_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
            SelectAudioSource(practice: false);
        }

        private void SegPractice_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
            SelectAudioSource(practice: true);
        }

        /// <summary>
        /// Switches between hearing the meeting only and hearing the meeting plus the
        /// microphone. The engine is told by restarting it, which takes about a second,
        /// so it waits while a question is being listened to rather than cutting it off.
        /// </summary>
        private void SelectAudioSource(bool practice)
        {
            if (PracticeAudioOn == practice) return;
            try
            {
                var cfg = SettingsWindow.LoadConfig();
                cfg.MicCaptureEnabled = practice;
                SettingsWindow.SaveConfig(cfg);
            }
            catch (Exception ex) { DebugWindow.Log("AUDIO", $"persist failed: {ex.Message}"); }

            UpdateAudioSourceUi();
            DebugWindow.Log("AUDIO", practice
                ? "Practice: hears the meeting and the microphone"
                : "Interview: hears the meeting only");

            if (AudioSwitchMustWait())
            {
                // The switch is already shown on the bar; it is applied between questions without a message over the bar.
                _audioSourceChangePending = true;
                return;
            }
            ApplyAudioSourceNow();
        }

        private bool AudioSwitchMustWait() => AudioSourceRules.SwitchMustWait(
            AutoModeEnabled, isListening, isProcessing, _flushing, DateTime.UtcNow, _lastWordsReceivedUtc);

        /// <summary>
        /// Restarts the engine on the new source. In Auto the app is "listening" between questions, so it
        /// stands down first; the engine coming back online re-arms Auto by itself.
        /// </summary>
        private void ApplyAudioSourceNow()
        {
            _audioSourceChangePending = false;
            DebugWindow.Log("AUDIO", "Switching now; restarting the speech engine on the new source.");
            RestartEngineBetweenQuestions();
        }

        /// <summary>
        /// Restarts the speech engine at a moment when nobody is mid-question. In Auto the app is "listening"
        /// between questions, so it stands down first; the engine coming back online re-arms Auto by itself.
        /// Used for a new audio source and for swapping the hourly speech pass.
        /// </summary>
        private void RestartEngineBetweenQuestions()
        {
            if (isListening)
            {
                StopListeningMeter();
                isListening = false;
                isMuted = true;
                _autoTurnSubmitting = false;
                ResetAutoTurnDetection();
                WritePauseFlag();
                UpdateMicUi();
            }
            StartSpeechmaticsEngine();
        }

        private readonly Dictionary<string, DateTime> _audioAlertShownUtc = new();
        private DateTime _lastDeviceChangeRestartUtc = DateTime.MinValue;

        /// <summary>
        /// Turns an engine line about a hearing problem into a message the user sees. Returns true when the
        /// line was one of them. Each kind is shown at most once every five minutes so a stuck device does
        /// not keep shouting.
        /// </summary>
        private bool TryAudioProblemAlert(string line)
        {
            string? key = null, title = null, body = null, actionLabel = null;
            Action? action = null;

            if (line.Contains("loopback is not available in this engine session", StringComparison.Ordinal))
            {
                // Headphones, a headset or Bluetooth connected after the app started: the engine only knows
                // the devices that existed when it opened. Restart it so it follows the new one by itself.
                if (DateTime.UtcNow - _lastDeviceChangeRestartUtc > TimeSpan.FromSeconds(30))
                {
                    _lastDeviceChangeRestartUtc = DateTime.UtcNow;
                    DebugWindow.Log("AUDIO", "New speaker or headphones found; restarting audio to follow them.");
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        ShowListeningModeNotice("New speaker or headphones found. Switching to them.");
                        RestartEngineBetweenQuestions();
                    }));
                }
                return true;
            }
            if (line.Contains("MIC NO_AUDIO", StringComparison.Ordinal))
            {
                key = "mic-silent";
                title = "Your microphone is silent";
                body = "Replysis can not hear any microphone on this computer. Check it is not muted (a mute key, " +
                       "or a switch on the headset). If it stays silent, Windows may be blocking it.";
                actionLabel = "Allow microphone";
                action = () => OpenWindowsPage("ms-settings:privacy-microphone");
            }
            else if (line.Contains("SYSTEM AUDIO unavailable", StringComparison.Ordinal)
                     || line.Contains("Could not open system audio stream", StringComparison.Ordinal))
            {
                key = "system-audio";
                title = "Replysis can not hear this computer's sound";
                body = "The interviewer's voice must play on this computer. If the call is on your phone or another " +
                       "device, Replysis can not hear it. Press Restart audio after the call starts here.";
                actionLabel = "Restart audio";
                action = RestartEngineBetweenQuestions;
            }
            else if (line.Contains("Mic fallback failed", StringComparison.Ordinal)
                     && line.Contains("-9999", StringComparison.Ordinal) && !MicPrivacyBlocked())
            {
                // The same error with every privacy switch on: Windows' own audio service is stuck. Swathi's laptop had
                // all switches on and was told to turn them on (2026-10-22); a restart is what fixes this.
                key = "audio-service-stuck";
                title = "Windows sound is not responding";
                body = "This computer's sound system did not let any app use the microphone or speakers. " +
                       "Restart the computer, then open Replysis again.";
                actionLabel = "Restart audio";
                action = RestartEngineBetweenQuestions;
            }
            else if (line.Contains("Mic fallback failed", StringComparison.Ordinal)
                     && line.Contains("-9999", StringComparison.Ordinal))
            {
                // "Unanticipated host error" from every microphone entry is Windows' privacy switch, not another app:
                // a Cirrus Logic laptop showed it while nothing else was using the mic (2026-10-21).
                key = "mic-blocked";
                title = "Windows is blocking the microphone";
                body = "Turn on \"Let desktop apps access your microphone\" in Windows settings, then press Restart audio.";
                actionLabel = "Allow microphone";
                action = () => OpenWindowsPage("ms-settings:privacy-microphone");
            }
            else if (line.Contains("Mic fallback failed", StringComparison.Ordinal))
            {
                key = "mic-open";
                title = "Your microphone could not be opened";
                body = "Another app may be holding it. Close other apps that use the microphone, then press Restart audio.";
                actionLabel = "Restart audio";
                action = RestartEngineBetweenQuestions;
            }
            if (key == null) return false;

            ClientErrorReporter.ReportProblem("audio", key, $"{title} ({(PracticeAudioOn ? "Practice" : "Interview")})");
            if (_audioAlertShownUtc.TryGetValue(key, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(5))
                return true;
            _audioAlertShownUtc[key] = DateTime.UtcNow;
            DebugWindow.Log("AUDIO", $"Told the user: {title}");
            _ = Dispatcher.BeginInvoke(new Action(() =>
                ShowInAppAlert(title!, body!, persist: true, actionLabel: actionLabel, action: action)));
            return true;
        }

        /// <summary>Sends a problem to admin with the situation it happened in (mode, trigger, step).</summary>
        private void ReportProblem(string source, string kind, string message)
        {
            try
            {
                string where = $"{(PracticeAudioOn ? "Practice" : "Interview")}, {(AutoModeEnabled ? "Auto" : "Manual")}" +
                               (_interviewStarted ? ", in interview" : ", setup");
                ClientErrorReporter.ReportProblem(source, kind, $"{message} [{where}]");
            }
            catch { }
        }

        private const string NoMicrophoneTitle = "No microphone on this computer";
        private const string NoMicrophoneBody =
            "Replysis still hears the interview playing on this computer and answers it. " +
            "To practise by speaking yourself, plug in earphones with a mic and Replysis starts hearing you by itself.";

        [System.Runtime.InteropServices.DllImport("winmm.dll")]
        private static extern uint waveInGetNumDevs();

        private DispatcherTimer? _micWatchTimer;

        /// <summary>
        /// While Practice runs on a computer with no microphone, look every 3 seconds for one being plugged in, and
        /// restart listening on it at once. Windows counts real recording devices here; speaker loopbacks are not
        /// included, so a plugged in headset is the only thing that changes the answer.
        /// </summary>
        /// <summary>True only when a Windows microphone privacy switch is actually off (machine, user, or desktop apps).</summary>
        private static bool MicPrivacyBlocked()
        {
            static string? Read(Microsoft.Win32.RegistryKey root, string sub)
            {
                try
                {
                    using var k = root.OpenSubKey(sub);
                    return k?.GetValue("Value") as string;
                }
                catch { return null; }
            }
            return FirstRunRules.MicrophoneRefused(p => Read(Microsoft.Win32.Registry.LocalMachine, p),
                p => Read(Microsoft.Win32.Registry.CurrentUser, p), FirstRunRules.PackageFamilyName());
        }

        private static bool IsPaidPlan(string? plan) =>
            plan is not null && (plan.Equals("pro", StringComparison.OrdinalIgnoreCase) || plan.Equals("max", StringComparison.OrdinalIgnoreCase)
                                 || plan.Equals("teams", StringComparison.OrdinalIgnoreCase) || plan.Equals("lifetime", StringComparison.OrdinalIgnoreCase));

        private bool _hidingWarned;

        /// <summary>
        /// Proves hiding on this computer a few seconds after start (StealthSelfTest): a computer that accepts the request
        /// but still shows the window is caught too, not only one that says no. Reported to admin either way it fails.
        /// </summary>
        private async Task VerifyHidingAsync()
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4));
                if (!_stealthMode || _windowClosed) return;
                var result = await StealthSelfTest.RunAsync();
                string mainSetting = WindowStealth.AffinityOf(new System.Windows.Interop.WindowInteropHelper(this).Handle);
                DebugWindow.Log("STEALTH", $"Self-test: {result} ({StealthSelfTest.LastDetail}); main window: {mainSetting}.");
                ClientErrorReporter.NoteEngineLine($">>> STEALTH self-test: {result}; main window: {mainSetting}");
                if (result is StealthSelfTest.Result.Visible or StealthSelfTest.Result.BlackBox)
                {
                    ClientErrorReporter.NoteEngineLine($">>> STEALTH self-test detail: {StealthSelfTest.LastDetail}; Windows {Environment.OSVersion.Version}");
                    ClientErrorReporter.ReportProblem("stealth", "stealth-selftest", $"Screen share can see Replysis: self-test {result}");
                    WarnHidingNotAvailable(result == StealthSelfTest.Result.BlackBox);
                }
                else if (_hidingResult == "checking")
                {
                    // The test square was hidden; the main window's own setting decides (it is what shows the answers).
                    _hidingResult = mainSetting == "hidden" ? "hidden" : mainSetting == "black box" ? "blackbox" : mainSetting == "none" ? "visible" : "hidden";
                    UpdateScreenShareStatus();
                }
            }
            catch (Exception ex) { DebugWindow.Log("STEALTH", $"Self-test failed to run: {ex.GetType().Name}"); }
        }

        /// <summary>
        /// This computer cannot hide Replysis (or only as a black box). Shown as the "Screen share" row in setup, never as a
        /// popup: the warning popup scared new customers away before they pressed Start, and it was raised by a refused
        /// dropdown or tooltip as often as by the answer window (owner, 2026-10-23: "no need to warn, show it in the setup").
        /// </summary>
        private void WarnHidingNotAvailable(bool blackBox)
        {
            if (_hidingWarned) return;
            _hidingWarned = true;
            _hidingResult = blackBox ? "blackbox" : "visible";
            DebugWindow.Log("STEALTH", $"Screen share status: {_hidingResult}.");
            UpdateScreenShareStatus();
        }

        /// <summary>"checking", "hidden", "blackbox" or "visible": what this computer's check found, kept even while stealth is off.</summary>
        private string _hidingResult = "checking";

        private void UpdateScreenShareStatus()
        {
            if (ScreenShareChip == null) return;
            string state = !_stealthMode ? "off" : _hidingResult;
            var (maker, _) = GraphicsDriverHelp(WindowStealth.GraphicsDriverName());
            (string chip, string hint, string fg, string bg, string fix) = state switch
            {
                "hidden"   => ("Hidden", "People you share your screen with cannot see Replysis.", "#34E08A", "#1A34E08A", ""),
                "blackbox" => ("Black box", "Sharing your entire screen shows a black box here. Share one window or a tab instead.", "#F5B942", "#1AF5B942", $"Update the {maker} graphics driver"),
                "visible"  => ("Visible", "Sharing your entire screen shows Replysis. Share one window or a tab instead.", "#F5B942", "#1AF5B942", $"Update the {maker} graphics driver"),
                "off"      => ("Off", "Stealth is off, so screen sharing shows Replysis. Turn it on in Settings.", "#AEB8C6", "#1A8A97A8", ""),
                _          => ("Checking", "Checking this computer", "#AEB8C6", "#1A8A97A8", ""),
            };
            DebugWindow.Log("STEALTH", $"Screen share row: {chip}.");
            ScreenShareChipText.Text = chip;
            ScreenShareHint.Text = hint;
            var conv = new System.Windows.Media.BrushConverter();
            ScreenShareChipText.Foreground = (System.Windows.Media.Brush)conv.ConvertFromString(fg)!;
            ScreenShareChip.Background = (System.Windows.Media.Brush)conv.ConvertFromString(bg)!;
            ScreenShareFix.Text = fix;
            ScreenShareFix.Visibility = fix.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ScreenShareFix_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var (_, page) = GraphicsDriverHelp(WindowStealth.GraphicsDriverName());
            OpenWindowsPage(page);
        }

        /// <summary>
        /// Whose graphics driver to update, and where. Named, because "update the graphics driver" alone was not enough on
        /// an Intel HD 520 plus AMD laptop that refused hiding (2026-10-23). On a two-chip laptop Intel draws the screen, so
        /// Intel comes first. Anything else falls back to Windows' own optional driver updates.
        /// </summary>
        internal static (string maker, string page) GraphicsDriverHelp(string adapters)
        {
            string a = adapters ?? "";
            if (a.Contains("Intel", StringComparison.OrdinalIgnoreCase))
                return ("Intel", "https://www.intel.com/content/www/us/en/support/detect.html");
            if (a.Contains("AMD", StringComparison.OrdinalIgnoreCase) || a.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
                return ("AMD", "https://www.amd.com/en/support/download/drivers.html");
            if (a.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
                return ("NVIDIA", "https://www.nvidia.com/en-us/drivers/");
            return ("Windows", "ms-settings:windowsupdate-optionalupdates");
        }

        private void StartWatchingForMicrophone()
        {
            if (_micWatchTimer != null) return;
            // Compared with what Windows lists now, so a device the engine already turned down never causes a restart loop.
            uint baseline = 0;
            // Real microphones only: turning on Stereo Mix (it records the computer's sound) said "Microphone found"
            // on a laptop with no mic, and the person then spoke into nothing (2026-10-22).
            baseline = NativeAudioFeed.CountRealMics();
            _micWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _micWatchTimer.Tick += (_, _) =>
            {
                uint inputs = 0;
                inputs = NativeAudioFeed.CountRealMics();
                if (!PracticeAudioOn || inputs > baseline)
                {
                    _micWatchTimer?.Stop();
                    _micWatchTimer = null;
                    if (inputs > baseline && PracticeAudioOn)
                    {
                        DebugWindow.Log("AUDIO", "A microphone was plugged in; restarting listening on it.");
                        ShowInAppAlert("Microphone found", "Replysis is listening to your microphone now.", persist: false, report: false);
                        RestartEngineBetweenQuestions();
                    }
                }
            };
            _micWatchTimer.Start();
        }

        private static void OpenWindowsPage(string uri)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception ex) { DebugWindow.Log("AUDIO", $"Could not open {uri}: {ex.Message}"); }
        }

        // ── The header fits the window ──────────────────────────────────────────────────────────────
        // At the app's width the mic, the Auto/Manual and Interview/Practice switch, Screen, Compact, the
        // timer and the profile did not all fit, so the switch was cut off under the Screen button
        // ("Practice" half hidden, 2026-10-19). When space runs short the header gives up words, never
        // controls: first the "Replysis AI" title (the logo stays), then the words on Screen and Compact
        // (their icons and tooltips stay). It takes them back as soon as there is room again.
        private double _brandTitleWidth, _toolLabelsWidth;
        private bool _fittingHeader;

        private void HeaderFit_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_fittingHeader) return;
            _fittingHeader = true;
            try { FitHeader(); }
            finally { _fittingHeader = false; }
        }

        private void FitHeader()
        {
            if (HeaderMicArea == null || BrandTitle == null || WatchScreenPillLabel == null || CompactPillLabel == null) return;
            if (HeaderMicArea.Visibility != Visibility.Visible || HeaderMicArea.Parent is not System.Windows.Controls.Grid header) return;

            // What the middle needs: its pieces at their natural size (each DesiredSize includes its margin).
            double needed = HeaderMicArea.Margin.Left;
            foreach (UIElement child in HeaderMicArea.Children)
                if (child.Visibility == Visibility.Visible) needed += child.DesiredSize.Width;

            // What it gets: the middle column. Not HeaderMicArea.ActualWidth: WPF arranges an element that does not
            // fit at its full size and clips it, so its own width always looked big enough (the first try, 2026-10-19).
            double available = header.ColumnDefinitions[1].ActualWidth;
            if (available <= 0) return;

            bool brandShown = BrandTitle.Visibility == Visibility.Visible;
            bool labelsShown = WatchScreenPillLabel.Visibility == Visibility.Visible;
            if (brandShown && BrandTitle.ActualWidth > 0) _brandTitleWidth = BrandTitle.ActualWidth;
            if (labelsShown && WatchScreenPillLabel.ActualWidth > 0)
                _toolLabelsWidth = WatchScreenPillLabel.ActualWidth + CompactPillLabel.ActualWidth;

            const double margin = 8, slackToRestore = 18;
            bool changed = false;
            double overflow = needed + margin - available;
            if (overflow > 0)
            {
                if (brandShown) { BrandTitle.Visibility = Visibility.Collapsed; changed = true; overflow -= _brandTitleWidth; }
                if (overflow > 0 && labelsShown)
                {
                    WatchScreenPillLabel.Visibility = Visibility.Collapsed;
                    CompactPillLabel.Visibility = Visibility.Collapsed;
                    changed = true;
                }
            }
            else
            {
                double slack = -overflow;
                if (!labelsShown && slack > _toolLabelsWidth + slackToRestore)
                {
                    WatchScreenPillLabel.Visibility = Visibility.Visible;
                    CompactPillLabel.Visibility = Visibility.Visible;
                    changed = true;
                }
                else if (labelsShown && !brandShown && slack > _brandTitleWidth + slackToRestore)
                {
                    BrandTitle.Visibility = Visibility.Visible;
                    changed = true;
                }
            }

            // Check again once the header has laid itself out with the change; stops when nothing changes.
            if (changed && _headerFitPasses++ < 4)
                Dispatcher.BeginInvoke(new Action(FitHeader), System.Windows.Threading.DispatcherPriority.Background);
            else if (!changed)
                _headerFitPasses = 0;
        }
        private int _headerFitPasses;
        private double _lastHeaderMiddleWidth = -1;

        // LayoutUpdated fires often, so this only does work when the middle column actually changed width.
        private void HeaderGrid_LayoutUpdated(object? sender, EventArgs e)
        {
            if (HeaderMicArea?.Parent is not System.Windows.Controls.Grid header) return;
            double w = header.ColumnDefinitions[1].ActualWidth;
            if (Math.Abs(w - _lastHeaderMiddleWidth) < 0.5) return;
            _lastHeaderMiddleWidth = w;
            HeaderFit_SizeChanged(this, null!);
        }

        /// <summary>Applies a switch that was asked for mid-question, as soon as the question is over.</summary>
        private void ApplyPendingAudioSourceChange()
        {
            if (!_audioSourceChangePending || AudioSwitchMustWait()) return;
            ApplyAudioSourceNow();
        }

        private void UpdateAudioSourceUi()
        {
            if (SegInterview == null || SegPractice == null) return;

            bool practice = PracticeAudioOn;
            static SolidColorBrush Tone(string hex) =>
                new((Color)ColorConverter.ConvertFromString(hex));
            var onFg = Tone("#FAFAFC");
            var offFg = Tone("#92929F");

            SegPractice.Background = Brushes.Transparent;     // the sliding thumb shows the selection
            SegInterview.Background = Brushes.Transparent;

            SegInterviewText.Foreground = practice ? offFg : onFg;
            SegPracticeText.Foreground = practice ? onFg : offFg;
            SegInterviewIcon.Foreground = practice ? offFg : onFg;
            SegPracticeIcon.Foreground = practice ? onFg : offFg;
            if (ModeSegments != null) ModeSegments.ToolTip = AudioSourceRules.HearingLine(practice);
            UpdateModeMenuPill();

            SetupSource.SetSelected(practice ? 1 : 0);
            SetupSourceHint.Text = practice
                ? "Hears the meeting and your microphone. For practising on your own or with someone nearby."
                : "Hears the meeting only. Your own voice is not picked up. Best for real interviews.";
            UpdateHeaderThumbs(animate: true);
        }

        /// <summary>
        /// Says something only when the setting is about to cost the user an
        /// interview: the microphone is open with a meeting app running, or the app
        /// has been listening to silence for minutes with no meeting anywhere.
        /// </summary>
        private void CheckAudioSourceTip()
        {
            return;   // Trial: one mode, nothing to suggest switching to.
#pragma warning disable CS0162
            try
            {
                bool practice = PracticeAudioOn;
                bool meeting = AudioSourceRules.MeetingAppRunning();

                if (AudioSourceRules.ShouldSuggestInterview(practice, meeting, _interviewTipShown))
                {
                    _interviewTipShown = true;
                    ShowInAppAlert(
                        "In a real interview?",
                        "Replysis can hear your microphone, so your own answers can be taken as new questions. "
                        + "Interview hears the meeting only.",
                        persist: true,
                        actionLabel: "Switch to Interview",
                        action: () => SelectAudioSource(practice: false));
                    return;
                }

                TimeSpan quiet = AudioSourceRules.QuietDuration(DateTime.UtcNow,
                    _audioListeningStartedUtc, _lastWordsReceivedUtc);
                if (AudioSourceRules.ShouldSuggestPractice(!practice, isListening, meeting, quiet, _practiceTipShown))
                {
                    _practiceTipShown = true;
                    ShowInAppAlert(
                        "Practising on your own?",
                        "Right now Replysis hears the meeting only, so nothing you say is picked up. "
                        + "It can hear your microphone too.",
                        persist: true,
                        actionLabel: "Use my microphone",
                        action: () => SelectAudioSource(practice: true));
                }
            }
            catch (Exception ex) { DebugWindow.Log("AUDIO", $"tip check failed: {ex.Message}"); }
#pragma warning restore CS0162
        }

        // ── Minimal top bar: one pill, one menu ──────────────────────────────────────────────────────────────
        private void UpdateModeMenuPill()
        {
            if (ModeMenuText == null) return;
            bool practice = PracticeAudioOn;
            // No Interview or Practice any more: the pill names how it answers.
            ModeMenuText.Text = AutoModeEnabled ? "Auto" : "Manual";
            ModeMenuIcon.Text = "\uE720";
            ModeMenuSub.Text = "";
            ModeMenuSub.Visibility = Visibility.Collapsed;
            answerWindow?.SetModeText(practice, ModeMenuText.Text, ModeMenuSub.Text);
        }

        private void ModeMenuPill_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
            DebugWindow.Log("MENU", ModeMenuPopup.IsOpen ? "Mode menu closed." : "Mode menu opened.");
            if (ModeMenuPopup.IsOpen) { ModeMenuPopup.IsOpen = false; return; }
            BuildModeMenu();
            ModeMenuPopup.PlacementTarget = ModeMenuPill;
            ModeMenuPopup.IsOpen = true;
            ActivityDiary.Track("menu_opened", ("which", "mode"));
            if (!_modeMenuClosersHooked)
            {
                // StaysOpen=False closed it a second after opening (owner, 2026-10-19). It now stays until a choice,
                // a click elsewhere in the window, Esc, or the app losing focus, like the profile menu.
                _modeMenuClosersHooked = true;
                PreviewMouseDown += (_, args) =>
                {
                    if (!ModeMenuPopup.IsOpen) return;
                    // Clicks inside the menu reach the window too (a popup's events travel up to it), so they count as inside.
                    if (ModeMenuPopup.Child is UIElement menu && menu.IsMouseOver) return;
                    if (args.OriginalSource is DependencyObject d && (IsInside(d, ModeMenuPill))) return;
                    ModeMenuPopup.IsOpen = false;
                };
                PreviewKeyDown += (_, args) => { if (args.Key == System.Windows.Input.Key.Escape && ModeMenuPopup.IsOpen) { ModeMenuPopup.IsOpen = false; args.Handled = true; } };
                Deactivated += (_, _) => ModeMenuPopup.IsOpen = false;
            }
        }
        private bool _modeMenuClosersHooked;

        private static bool IsInside(DependencyObject d, DependencyObject container)
        {
            for (var cur = d; cur != null; cur = cur is Visual || cur is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur))
                if (ReferenceEquals(cur, container)) return true;
            return false;
        }

        private void BuildModeMenu() => BuildModeMenuInto(ModeMenuRows, () => ModeMenuPopup.IsOpen = false, compact: false);

        /// <summary>The one mode menu, for the top bar and for Compact. In Compact the window choice is "Full window".</summary>
        internal void BuildModeMenuInto(System.Windows.Controls.Panel ModeMenuRows, Action close, bool compact)
        {
            ModeMenuRows.Children.Clear();
            bool practice = PracticeAudioOn, auto = AutoModeEnabled;

            void Heading(string text) => ModeMenuRows.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = text, Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x88, 0x99)), FontSize = 10.5,
                FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI"), Margin = new Thickness(10, 8, 10, 4),
            });
            void Row(string title, string sub, string shortcut, bool chosen, Action pick)
            {
                var grid = new System.Windows.Controls.Grid();
                grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(22) });
                grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
                var tick = new System.Windows.Controls.TextBlock
                {
                    Text = chosen ? "\uE73E" : "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x54, 0xD9, 0x9A)), VerticalAlignment = VerticalAlignment.Center,
                };
                var words = new System.Windows.Controls.StackPanel();
                words.Children.Add(new System.Windows.Controls.TextBlock { Text = title, Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI") });
                words.Children.Add(new System.Windows.Controls.TextBlock { Text = sub, Foreground = new SolidColorBrush(Color.FromRgb(0x92, 0x92, 0x9F)), FontSize = 11, FontFamily = new FontFamily("Segoe UI"), Margin = new Thickness(0, 1, 0, 0) });
                var keys = new System.Windows.Controls.TextBlock { Text = shortcut, Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x76, 0x88)), FontSize = 10.5, FontFamily = new FontFamily("Segoe UI"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
                System.Windows.Controls.Grid.SetColumn(words, 1); System.Windows.Controls.Grid.SetColumn(keys, 2);
                grid.Children.Add(tick); grid.Children.Add(words); grid.Children.Add(keys);
                var row = new System.Windows.Controls.Border { Child = grid, Padding = new Thickness(8, 7, 8, 7), CornerRadius = new CornerRadius(9), Cursor = System.Windows.Input.Cursors.Hand, Background = Brushes.Transparent };
                row.MouseEnter += (_, _) => row.Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
                // Acts on the press: a release could be lost when the popup closed under it, and nothing switched
                // (owner, 2026-10-19). The choice runs first, then the menu closes.
                row.PreviewMouseLeftButtonDown += (_, args) =>
                {
                    args.Handled = true;
                    DebugWindow.Log("MENU", $"Picked {title}.");
                    try { pick(); } catch (Exception ex) { DebugWindow.Log("MENU", $"{title} failed: {ex.Message}"); }
                    close();
                };
                ModeMenuRows.Children.Add(row);
            }
            void Line() => ModeMenuRows.Children.Add(new System.Windows.Controls.Border { Height = 1, Background = new SolidColorBrush(Color.FromRgb(0x18, 0x23, 0x38)), Margin = new Thickness(8, 6, 8, 2) });

            Heading("How it answers");
            Row("Auto", "Answers by itself", "Ctrl+Shift+A", auto, () => SelectListeningMode(ListeningMode.Auto));
            Row("Manual", "Press Space to answer", "Ctrl+Shift+A", !auto, () => SelectListeningMode(ListeningMode.Manual));
            Line();
            Heading("Window");
            if (compact)
                Row("Full window", "Back to the full Replysis window", "Ctrl+Shift+C", false, () => answerWindow?.ReturnToFullWindow());
            else
                Row("Compact", "A slim bar on your screen", "Ctrl+Shift+C", false, () => CameraMode_Click(this, new RoutedEventArgs()));
            Row(_keepOnTop ? "Unpin" : "Pin on top", _keepOnTop ? "Stops staying in front" : "Stays in front of other windows", "", _keepOnTop, () => PinWindowBtn_Click(this, new RoutedEventArgs()));
        }

        private void SegAuto_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
            SelectListeningMode(ListeningMode.Auto);
        }

        private void SegManual_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
            SelectListeningMode(ListeningMode.Manual);
        }



        private void SelectListeningMode(ListeningMode mode, string via = "menu")
        {
            if (_listeningMode == mode)
            {
                if (AutoModeEnabled) StartAutoListeningIfReady();
                return;
            }

            ActivityDiary.Track("mode_changed", ("to", mode == ListeningMode.Auto ? "auto" : "manual"), ("via", via));
            DiaryListeningStopped("user");   // a mode change ends the listening it interrupts

            // Switching Auto/Manual cannot change the audio source any more, so
            // it never needs to restart the engine. Kept as a comparison rather
            // than deleted, because the engine restart below is still the right
            // thing if a future change does affect capture.
            string previousCaptureMode = CaptureMode();
            string nextCaptureMode = CaptureMode();

            // Mode changes never submit a half-finished transcript. They stop capture,
            // clear only the auto-turn detector, and leave the user's saved Settings intact.
            if (isListening)
            {
                isListening = false;
                isMuted = true;
                WritePauseFlag();
                UpdateMicUi();
            }

            _listeningMode = mode;
            _autoPausedForIdle = false;
            _lastAutoSubmittedQuestion = "";
            _lastAutoRejectedTranscript = "";
            _lastAutoSubmitUtc = DateTime.MinValue;
            // A mode change ends any chain in progress along with everything
            // else, or the caps would carry into a session that never started
            // one.
            _continuationChainStartedUtc = DateTime.MinValue;
            _continuationCount = 0;
            ResetAutoTurnDetection();
            UpdateListeningModeUi();

            if (!string.Equals(previousCaptureMode, nextCaptureMode, StringComparison.Ordinal))
            {
                ShowListeningModeNotice("Switching audio");
                StartSpeechmaticsEngine();
            }
            else if (AutoModeEnabled)
            {
                StartAutoListeningIfReady();
            }

            DebugWindow.Log("MODE",
                (mode == ListeningMode.Auto ? "Auto: answers on its own" : "Manual: you press Space")
                + (MicrophoneInUse ? " | hears computer sound and microphone" : " | hears computer sound only"));
        }

        /// <summary>
        /// What the engine captures. Depends ONLY on the session type now.
        ///
        /// Previously Auto overrode this: choosing "Interview" forced system
        /// audio and "Practice" forced the microphone, whatever the user had
        /// saved in Settings. That is why Settings had to grey out the audio
        /// cards and explain itself with a notice while Auto was on. Auto no
        /// longer touches the audio source, so the notice and the greying-out
        /// are gone with it.
        /// </summary>
        // Trial (one mode, 2026-10-22): always the mic and the computer's sound. Who spoke is decided per turn by the
        // engine (">>> SOURCE"), so there is no mode to choose and one failing device no longer silences the app.
        private static string CaptureMode() => "both";

        // Who said the last finished turn, from the engine's ">>> SOURCE" line: interviewer, candidate or unknown.
        private string _lastTurnSource = "unknown";
        private DateTime _lastInterviewerTurnUtc = DateTime.MinValue;
        // Two people on one mic (a phone call on speaker): which voice is the candidate, learned during the call.
        private readonly VoiceSplit _voiceSplit = new();
        private int? _lastTurnVoice;   // the voice of the last mic turn, null for a computer-sound turn

        /// <summary>An interviewer has been heard in the last ten minutes: the candidate's own words are then never a question.</summary>
        private bool InterviewerPresent() => DateTime.UtcNow - _lastInterviewerTurnUtc < TimeSpan.FromMinutes(10);

        /// <summary>
        /// Paints the Auto / Manual switch and clears any status message that
        /// was standing in for it.
        /// </summary>
        private void UpdateListeningModeUi()
        {
            if (ModeSegments == null) return;
            static SolidColorBrush Brush(string hex) =>
                new((Color)ColorConverter.ConvertFromString(hex));

            // Neutral, like every other control in the toolbar. The green dot and
            // glow it had were off the app's palette, which keeps colour for state
            // that needs attention rather than for decoration.
            var onFg  = Brush("#FAFAFC");
            var offFg = Brush("#92929F");

            bool auto = _listeningMode == ListeningMode.Auto;

            ModeMenuPill.Visibility   = Visibility.Visible;
            ModeNoticeText.Visibility = Visibility.Collapsed;
            UpdateModeMenuPill();
            ModeSegments.ToolTip      = null;

            SegAuto.Background = Brushes.Transparent;         // the sliding thumb shows the selection
            SegManual.Background = Brushes.Transparent;
            SegAutoText.Foreground   = auto ? onFg : offFg;
            SegManualText.Foreground = auto ? offFg : onFg;

            SetupTrigger.SetSelected(auto ? 0 : 1);
            SetupTriggerHint.Text = auto
                ? "Answers on its own after each complete question."
                : "Press Space to listen, then Space again to answer.";
            UpdateHeaderThumbs(animate: true);
        }

        // ── The header switch's sliding thumbs ─────────────────────────────────────
        private void ModeSegmentsLayer_Loaded(object sender, RoutedEventArgs e) => UpdateHeaderThumbs(animate: false);
        private void ModeSegmentsLayer_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateHeaderThumbs(animate: false);

        /// <summary>Puts each thumb under the chosen segment of its group, sliding when the choice changed.</summary>
        private void UpdateHeaderThumbs(bool animate)
        {
            if (ModeSegmentsLayer == null || ThumbMode == null || ThumbSource == null) return;
            PlaceHeaderThumb(ThumbMode, _listeningMode == ListeningMode.Auto ? SegAuto : SegManual, animate);
            PlaceHeaderThumb(ThumbSource, PracticeAudioOn ? SegPractice : SegInterview, animate);
        }

        private void PlaceHeaderThumb(System.Windows.Controls.Border thumb, System.Windows.Controls.Border segment, bool animate)
        {
            // A segment that is not on screen (a status message is standing in for the switch, or the header is
            // narrow) has no place to put a thumb.
            if (!segment.IsLoaded || segment.Visibility != Visibility.Visible || segment.ActualWidth <= 0)
            {
                thumb.Visibility = Visibility.Collapsed;
                return;
            }

            Point origin = segment.TranslatePoint(new Point(0, 0), ModeSegmentsLayer);
            bool wasHidden = thumb.Visibility != Visibility.Visible;
            thumb.Visibility = Visibility.Visible;
            thumb.Height = segment.ActualHeight;
            System.Windows.Controls.Canvas.SetTop(thumb, origin.Y);

            if (!animate || wasHidden || !SystemParameters.ClientAreaAnimation)
            {
                thumb.BeginAnimation(System.Windows.Controls.Canvas.LeftProperty, null);
                thumb.BeginAnimation(FrameworkElement.WidthProperty, null);
                System.Windows.Controls.Canvas.SetLeft(thumb, origin.X);
                thumb.Width = segment.ActualWidth;
                return;
            }

            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            var time = TimeSpan.FromMilliseconds(170);
            thumb.BeginAnimation(System.Windows.Controls.Canvas.LeftProperty,
                new System.Windows.Media.Animation.DoubleAnimation(origin.X, time) { EasingFunction = ease });
            thumb.BeginAnimation(FrameworkElement.WidthProperty,
                new System.Windows.Media.Animation.DoubleAnimation(segment.ActualWidth, time) { EasingFunction = ease });
        }

        // The setup sidebar's explained cards are a second entry point to the
        // exact same state as the toolbar switch - same methods, same effects,
        // just reached from where a candidate is reading what each choice
        // does instead of from a tooltip.
        private void SetupTrigger_Requested(object? sender, int index) =>
            SelectListeningMode(index == 0 ? ListeningMode.Auto : ListeningMode.Manual, via: "setup");
        private void SetupSource_Requested(object? sender, int index) => SelectAudioSource(practice: index == 1);
        private void SetupLength_Requested(object? sender, int index) => SelectAnswerLength(detailed: index == 1);

        // Applies from the next question; an answer already streaming keeps the
        // length it was asked for.
        private void SelectAnswerLength(bool detailed)
        {
            if (PromptBuilder.DetailedAnswers == detailed) return;
            PromptBuilder.DetailedAnswers = detailed;
            try { SettingsWindow.SetDetailedAnswers(detailed); }
            catch (Exception ex) { DebugWindow.Log("SETTINGS", $"answer length persist failed: {ex.Message}"); }
            UpdateAnswerLengthUi();
            DebugWindow.Log("SETTINGS", detailed ? "Answer length: Detailed" : "Answer length: Short");
        }

        private void UpdateAnswerLengthUi()
        {
            bool detailed = PromptBuilder.DetailedAnswers;
            SetupLength.SetSelected(detailed ? 1 : 0);
            SetupLengthHint.Text = detailed
                ? "Fuller answers with more depth and an example, about a minute to say."
                : "Fits the question. Quick ones get a sentence or two, easy to say fast.";
        }



        private void ShowListeningModeNotice(string message)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(message ?? "",
                    @"(?i)could not|couldn't|failed|nothing heard|no microphone|not available|unavailable|blocked|silent|retry"))
                ReportProblem("notice", "notice-" + ClientErrorReporter.Slug(message!), message!);
            else
                ActivityDiary.NoticeShown(ClientErrorReporter.Slug(message ?? ""));   // the kind only, from the app's own fixed wording
            if (ModeSegments == null) return;

            // The message REPLACES the switch for a few seconds, the way it used
            // to replace the old pill's label. When the pill became two segments
            // the message was moved into a tooltip, which nobody hovers, and nine
            // warnings went invisible at once - among them "Another device is
            // using your account" and "Not transcribing. Restart the app."
            // The pill stays: hiding it for the message made it unclickable for 4 seconds after every switch.
            ModeNoticeText.Text = message;
            ModeNoticeText.Visibility = Visibility.Visible;
            ModeSegments.ToolTip = message;
            UpdateHeaderThumbs(animate: false);

            // Four seconds rather than 2.5: several of these are instructions,
            // and 2.5s was not long enough to read "Restart the app" and act.
            _autoModeNoticeTimer?.Stop();
            _autoModeNoticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _autoModeNoticeTimer.Tick += (_, _) =>
            {
                _autoModeNoticeTimer?.Stop();
                UpdateListeningModeUi();
            };
            _autoModeNoticeTimer.Start();
        }

        // ── Activity diary (2026-11-14) ─────────────────────────────────────────────────────────────────
        // A listening session in the diary's sense: from the first listen to a real stop (the person, the idle timeout,
        // Finish, or a fault). Auto's own pauses between questions are inside one session, or Auto would log a start and
        // a stop for every question.
        private bool _diaryListening;
        private DateTime _diaryPhonePressUtc = DateTime.MinValue;
        private bool _diaryScrolledThisAnswer;
        private bool _diarySpeechDropped;

        private void DiaryListeningStarted()
        {
            if (_diaryListening) return;
            _diaryListening = true;
            ActivityDiary.Track("listening_started", ("mode", AutoModeEnabled ? "auto" : "manual"));
        }

        private void DiaryListeningStopped(string why)
        {
            if (!_diaryListening) return;
            _diaryListening = false;
            ActivityDiary.Track("listening_stopped", ("why", why));
        }

        /// <summary>An answer finished on screen: timings and a word count, never the words.</summary>
        private void DiaryAnswerShown(string source, long msToFirstWords, long msTotal, string answer)
        {
            _diaryScrolledThisAnswer = false;
            int words = 0;
            try { words = Regex.Matches(answer ?? "", @"[\p{L}\p{N}']+").Count; } catch { }
            // Whether the answer drew on one of the person's stories and whether it came from the early request (2026-11-29):
            // the admin page shows how often each helps. Yes or no only, never which story.
            ActivityDiary.Track("answer_shown",
                ("ms_to_first_words", Math.Max(0, msToFirstWords)), ("ms_total", Math.Max(0, msTotal)),
                ("source", source), ("words", words), ("story", _answerUsedStory), ("early", _answerUsedEarly));
            _answerUsedStory = false;
            _answerUsedEarly = false;
        }

        // Set while an answer is being asked for, read when it is shown (DiaryAnswerShown).
        private bool _answerUsedStory;
        private bool _answerUsedEarly;

        /// <summary>The person scrolled an answer with the wheel: once per answer.</summary>
        private void DiaryAnswerScrolled(object? sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (_diaryScrolledThisAnswer) return;
            _diaryScrolledThisAnswer = true;
            ActivityDiary.Track("answer_scrolled");
        }

        private void StartAutoListeningIfReady()
        {
            // Picking Auto on the Setup page is choosing a preference, not
            // pressing Start Interview - it must never itself begin listening
            // and snap the page into Interview. Only Start Interview, Space,
            // or the mic button count as that decision.
            if (_inSetupStep || _autoPausedForIdle) return;
            if (!AutoModeEnabled || !_engineOnline || isListening || isProcessing ||
                _flushing || _isScreenAnalyzing)
                return;

            // Not listening and not muted is not a real state; it is what a
            // path that forgot isMuted leaves behind. Auto starts only from muted,
            // so without this it would wait forever. Heal it and carry on.
            if (!isMuted)
            {
                DebugWindow.Log("MIC", "Found the mic neither listening nor muted; resetting so Auto can listen.");
                isMuted = true;
            }

            this.Focusable = true;
            System.Windows.Input.Keyboard.Focus(this);
            HandleSpaceDown("AUTO");
        }

        // ══════════════════════════════════════════════════════════════════════
        // LISTENING TIME
        //
        // Credits count questions. Speechmatics charges by the hour of audio,
        // and nothing was counting that, so the expensive half of the bill was
        // invisible: a microphone left open all afternoon cost real money and
        // showed up nowhere.
        //
        // Two halves. This side measures the time and reports it as it goes,
        // rather than at the end, because an app that is closed, crashes or
        // loses its connection would otherwise have listened for free. The
        // server keeps the running total and refuses a new speech token once
        // the month's allowance is gone.
        //
        // And the mic switches itself off after a long silence. Most of the
        // waste will never be anybody being greedy, it will be somebody who
        // opened the app and went to lunch, and an empty room costs the same
        // per hour as an interview.
        // ══════════════════════════════════════════════════════════════════════
        private static readonly TimeSpan ListeningReportInterval = TimeSpan.FromMinutes(1);

        /// <summary>
        /// How long a silence has to run before the microphone gives up.
        ///
        /// Three minutes, because in a real interview somebody speaks every few
        /// seconds and even a long thinking pause is well under a minute. It is
        /// meant to catch an empty room, never a person deciding what to say.
        /// </summary>
        private static readonly TimeSpan IdleListeningTimeout = TimeSpan.FromMinutes(3);

        /// <summary>
        /// How long to wait when nothing has been said at all.
        ///
        /// Three minutes is right for a pause inside a conversation. It is far
        /// too patient for a session where not one word arrived: pressing Space
        /// and saying nothing is a stray keypress, not a pause, and waiting
        /// three minutes to notice meant the notice appeared over and over while
        /// somebody was reading an answer with the microphone still open.
        /// </summary>
        private static readonly TimeSpan SilentSessionTimeout = TimeSpan.FromSeconds(45);

        /// <summary>
        /// Auto's only idle stop. Long, because a coding round can be ten silent
        /// minutes of the candidate typing, and missing the interviewer's next
        /// question is far worse than a few listening minutes. When it fires, Auto
        /// stays paused until the mic is clicked, rather than restarting itself.
        /// </summary>
        private static readonly TimeSpan AutoIdleListeningTimeout = TimeSpan.FromMinutes(15);
#if DEBUG
        // Developer builds only: REPLYSIS_AUTOTEST_IDLE_MINUTES stops a listening test from pausing itself in an empty room, so a long
        // run keeps the speech engine working for the whole time. A release build ignores it and always uses the 15 minutes above.
        private static readonly TimeSpan AutoIdleTimeoutInUse =
            int.TryParse(Environment.GetEnvironmentVariable("REPLYSIS_AUTOTEST_IDLE_MINUTES"), out int idleMinutes) && idleMinutes > 0
                ? TimeSpan.FromMinutes(idleMinutes)
                : AutoIdleListeningTimeout;
#else
        private static readonly TimeSpan AutoIdleTimeoutInUse = AutoIdleListeningTimeout;
#endif

        // Auto stopped for an empty room and must not restart on its own.
        private bool _autoPausedForIdle;

        // Whether anything was heard at all in the current listening session.
        private bool _heardAnythingThisSession;

        private DispatcherTimer? _listeningMeterTimer;
        private DateTime _listeningSinceUtc = DateTime.MinValue;
        private DateTime _lastSpeechHeardUtc = DateTime.MinValue;
        private double _unreportedListeningSeconds;
        // The account the unreported seconds belong to. Kept minutes ride along with the next report, and a 401 often comes
        // just before a sign out or a guest switch, so seconds from one account must never be sent with another's token.
        private string _listeningSecondsOwner = "";
        private int _audioMinutesRemaining = -1;   // -1 = unknown or unlimited
        // Bought interview minutes (India, Rs 5 a minute). While any are left the badge shows them, not answers.
        private int _minutesBalance;
        private DateTime _lastAutoAddAskUtc = DateTime.MinValue;
        private const int AutoAddWhenLeft = 2;   // matches AUTO_ADD_WHEN_LEFT on the website

        private void StartListeningMeter()
        {
            _listeningSinceUtc  = DateTime.UtcNow;
            _lastSpeechHeardUtc = DateTime.UtcNow;
            _heardAnythingThisSession = false;

            if (_listeningMeterTimer == null)
            {
                _listeningMeterTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                _listeningMeterTimer.Tick += (_, _) => ListeningMeterTick();
            }
            _listeningMeterTimer.Start();
        }

        private void StopListeningMeter()
        {
            _listeningMeterTimer?.Stop();
            if (_listeningSinceUtc != DateTime.MinValue)
            {
                ClaimListeningSeconds();
                _unreportedListeningSeconds += ListeningBilling.CountableSeconds(
                    _listeningSinceUtc, DateTime.UtcNow, _lastWordsReceivedUtc);
                _listeningSinceUtc = DateTime.MinValue;
            }
            // Whole minutes only, and the remainder carries into the next turn.
            //
            // This used to round the remainder up to a whole minute here, at
            // the end of every turn, on top of the whole minutes the tick had
            // already reported. Since both Manual and Auto stop the meter after
            // every exchange, that landed once per turn rather than once per
            // sitting, and what a user paid depended on how they happened to
            // talk: ten 40-second turns billed 50% over, while thirty
            // 25-second turns fell under the floor every time and billed
            // nothing at all for twelve and a half minutes of listening.
            //
            // The session is the billing unit now. The floor still exists — a
            // brief interview is not free — but it is applied once, on the way
            // out, in FlushListeningMeterOnExit.
            int minutes = ListeningBilling.MinutesOnTick(
                _unreportedListeningSeconds, out _unreportedListeningSeconds);
            if (minutes > 0) _ = ReportListeningMinutesAsync(minutes);
        }

        // Swaps the hourly speech pass for a new one before it runs out, in a quiet moment, on its own timer.
        // See SttRenewalRules for why this matters for an app left open for hours or days.
        private DispatcherTimer? _sttRenewalTimer;

        private void StartSttRenewalTimer()
        {
            if (_sttRenewalTimer != null) return;
            TimeSpan every = TimeSpan.FromSeconds(30);
#if DEBUG
            if (SttRenewalWindowForTest() != null) every = TimeSpan.FromSeconds(5);
#endif
            _sttRenewalTimer = new DispatcherTimer { Interval = every };
            _sttRenewalTimer.Tick += (_, _) => _ = RenewSttTokenBeforeItExpiresAsync();
            _sttRenewalTimer.Start();
        }

#if DEBUG
        /// <summary>Developer builds: REPLYSIS_STT_RENEW_WINDOW_MIN=59 makes the renewal happen about a minute after launch.</summary>
        private static TimeSpan? SttRenewalWindowForTest() =>
            int.TryParse(Environment.GetEnvironmentVariable("REPLYSIS_STT_RENEW_WINDOW_MIN"), out int minutes) && minutes > 0
                ? TimeSpan.FromMinutes(minutes) : null;
#endif

        private async Task RenewSttTokenBeforeItExpiresAsync()
        {
            try
            {
                TimeSpan window = SttRenewalRules.RenewWithin;
#if DEBUG
                window = SttRenewalWindowForTest() ?? window;
#endif
                DateTime now = DateTime.UtcNow;
                if (!SttRenewalRules.ShouldRenew(now, UserSession.SttKeyExpiresAtUtc, _lastTokenRecoveryUtc,
                        _engineStarting || _engineRecoveryInProgress, isProcessing, AudioSwitchMustWait(), window))
                    return;

                _lastTokenRecoveryUtc = now;
                DebugWindow.Log("STT_KEY", "Speech pass expires soon; renewing it in a quiet moment.");
                UserSession.InvalidateSpeechmaticsKey();
                if (await UserSession.EnsureSpeechmaticsKeyAsync(DeviceIdentity.Current))
                {
                    _nextEngineRestartUtc = DateTime.MinValue;
                    RestartEngineBetweenQuestions();
                }
            }
            catch (Exception ex) { DebugWindow.Log("STT_KEY", $"Early renewal skipped: {ex.Message}"); }
        }

        // Words heard at any point in this interview, in any listening turn. Auto
        // restarts listening after every answer, so the per-turn flag cannot say.
        private bool _wordsHeardThisInterview;
        private bool _interviewSilentTipShown;

        private void ListeningMeterTick()
        {
            // A switch to Practice or Interview asked for mid-question applies once the question is over.
            // In Auto that can be while "listening", so this cannot wait for an answer to finish.
            if (_audioSourceChangePending) ApplyPendingAudioSourceChange();
            if (!isListening) { StopListeningMeter(); return; }

            var now = DateTime.UtcNow;

            // A tester in Interview mode (the default) spoke for minutes and saw
            // nothing, because Interview hears the meeting only and never her own
            // voice (2026-09-29). After 45 seconds with nothing heard at all, say
            // so once, and offer the switch.
            // Nothing heard at all for 45 seconds of listening: said once, and reported with what the engine saw, so a
            // laptop listening to the wrong input (Stereo Mix on a laptop with no mic, 2026-10-22) is found from admin
            // without asking anyone for a log. Before one mode this only ran in Interview mode, so it never fired.
            if (!_wordsHeardThisInterview && !_interviewSilentTipShown &&
                _interviewStarted && _sessionSeconds >= 90)   // 45 s was a normal wait for the interviewer to start (2026-10-22)
            {
                _interviewSilentTipShown = true;
                DebugWindow.Log("MODE", "Nothing heard for 90s of listening; told the user and reported it.");
                ClientErrorReporter.ReportProblem("audio", "nothing-heard", "Nothing heard for 90 seconds of listening");
                ShowInAppAlert(
                    "Nothing heard yet",
                    "Replysis has not heard any voice. Practising? Speak into your microphone; earphones with a mic work best. " +
                    "In an online interview, the interviewer is heard from this computer's sound.",
                    persist: false, report: false);
            }

            WarnIfHearingButNotTranscribing(now);

            // Auto listens by design and restarts itself after every answer, so
            // the Space-press timeouts below cannot apply to it. They used to:
            // each restart reset "heard anything" to false, and 45 seconds of
            // the candidate answering (inaudible in Interview mode) stopped the
            // mic, flashed "Mic off. Nothing was heard.", and the Auto loop
            // turned it straight back on. Every 45 seconds, in every interview
            // (2026-09-28 audit). Auto only stops for a genuinely empty room.
            TimeSpan patience = AutoModeEnabled
                ? AutoIdleTimeoutInUse
                : _heardAnythingThisSession ? IdleListeningTimeout : SilentSessionTimeout;

            if (now - _lastSpeechHeardUtc >= patience)
            {
                DebugWindow.Log("METER", _heardAnythingThisSession
                    ? $"No speech for {IdleListeningTimeout.TotalMinutes:0} minutes; stopping the microphone."
                    : $"Nothing heard in {SilentSessionTimeout.TotalSeconds:0}s; stopping the microphone.");
                StopForIdle();
                return;
            }

            if (_listeningSinceUtc != DateTime.MinValue)
            {
                ClaimListeningSeconds();
                _unreportedListeningSeconds += ListeningBilling.CountableSeconds(
                    _listeningSinceUtc, now, _lastWordsReceivedUtc);
                _listeningSinceUtc = now;
            }

            if (_unreportedListeningSeconds >= ListeningReportInterval.TotalSeconds)
            {
                int minutes = ListeningBilling.MinutesOnTick(
                    _unreportedListeningSeconds, out _unreportedListeningSeconds);
                _ = ReportListeningMinutesAsync(minutes);
            }
        }

        // ══════════════════════════════════════════════════════════════════════
        // HEARING, BUT NOT TRANSCRIBING
        //
        // The speech engine can fail in a way that looks exactly like success.
        // It stays connected, it reports itself online, the microphone level
        // moves — and no words ever come back. Three separate bugs in the audio
        // reader produced precisely that shape, and every one of them was found
        // by a person noticing an empty transcript rather than by the app
        // noticing anything at all.
        //
        // A user cannot diagnose this and cannot work around it. The app looks
        // healthy, so they assume they are doing something wrong, and the
        // interview is over before anybody works out otherwise.
        //
        // The engine already says enough to catch it: it prints when the
        // microphone hears speech, and it prints how many characters came back.
        // Speech arriving with nothing returned, for long enough that no normal
        // pause explains it, is the signature. Either line alone is worthless —
        // silence is normal, and so is a lull — but the pair is decisive.
        // ══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// How long speech may arrive with nothing coming back before this is a
        /// fault rather than a pause. Speechmatics runs about 0.7s behind live
        /// speech, so anything under a few seconds is ordinary; twelve seconds
        /// of continuous speech returning nothing is not.
        /// </summary>
        /// <summary>
        /// The character count in "PARTIAL received (12 chars)". Only
        /// "received (", the digits, and " char" are load-bearing; the rest of
        /// the sentence can be reworded without breaking the detector.
        /// </summary>
        private static readonly Regex EngineCharCount =
            new(@"received \((\d+) chars?\)", RegexOptions.Compiled);

        private static readonly Regex EngineMicAmplitude =
            new(@"MIC SIGNAL DETECTED: amp=(\d+)", RegexOptions.Compiled);

        // When the engine process last started. MinValue until it has.
        private DateTime _engineStartedUtc = DateTime.MinValue;

        // When a connection that had been working went away (a dropped session, an engine that exited). The wait for a
        // connection is counted from the later of this and the engine's start, so a long-running session is not
        // "stalled" the instant it drops.
        private DateTime _engineOfflineSinceUtc = DateTime.MinValue;
        private DateTime ConnectionWaitBeganUtc =>
            _engineStartedUtc > _engineOfflineSinceUtc ? _engineStartedUtc : _engineOfflineSinceUtc;

        private DateTime _lastSpeechDetectedUtc = DateTime.MinValue;
        private DateTime _lastWordsReceivedUtc = DateTime.MinValue;
        private DateTime _lastDeafnessWarningUtc = DateTime.MinValue;

        // The decision itself is in SpeechHealth, apart from the acting on it,
        // so a test can call the shipping rule instead of a copy written to
        // match it. It sat here as a private method over five instance fields,
        // which meant the only way to see it work was to run a real interview
        // and hope the engine broke - so nobody ever had.
        private void WarnIfHearingButNotTranscribing(DateTime now)
        {
            if (!SpeechHealth.ShouldWarn(
                    _engineOnline, now,
                    _lastSpeechDetectedUtc, _lastWordsReceivedUtc,
                    _listeningSinceUtc, _lastDeafnessWarningUtc,
                    out int silentSeconds))
                return;

            // The computer's sound just started: most likely the next question, and a restart now would cut its
            // first words. A working engine shows them within a second; check again at the next tick instead.
            DateTime computerSoundUtc = _nativeSys?.LastSoundUtc ?? DateTime.MinValue;
            if (SpeechHealth.HoldRestartForNewSound(now, computerSoundUtc, _lastDeafnessHoldUtc))
            {
                _lastDeafnessHoldUtc = now;
                DebugWindow.Log("ENGINE",
                    $"No words for {silentSeconds}s, but the computer's sound just started; checking again before restarting speech.");
                return;
            }

            _lastDeafnessWarningUtc = now;

            DebugWindow.Log("ENGINE",
                $"Sustained audio but no words for {silentSeconds}s — "
                + "transcription appears to have stopped while the engine still reports online.");

            // Telling somebody mid-interview to restart the app is not a recovery.
            // A process that is alive but deaf looks healthy to a monitor that only
            // restarts dead ones, so the app restarts it here: the socket survived
            // a sleep or a network drop and is holding a connection that carries
            // nothing. One restart per minute at most, so a genuinely quiet room
            // cannot turn into a restart loop.
            if (DateTime.UtcNow - _lastDeafnessRestartUtc > TimeSpan.FromMinutes(1))
            {
                _lastDeafnessRestartUtc = DateTime.UtcNow;
                ShowListeningModeNotice("Reconnecting speech");
                _nextEngineRestartUtc = DateTime.MinValue;
                // Same as on wake: the connection carries nothing, so there is no session worth six seconds to close.
                _engineConnectionIsDead = true;
                StartSpeechmaticsEngine();
            }
            else
            {
                ShowListeningModeNotice("Reconnecting speech");
            }
        }

        /// <summary>
        /// Ends a listening session nobody is using, and says so plainly.
        ///
        /// Silently muting would be worse than the waste it prevents: someone
        /// coming back to the app would speak into a microphone they believed
        /// was on. So it stops, explains, and says how to start again.
        /// </summary>
        private void StopForIdle()
        {
            DiaryListeningStopped("idle");
            StopListeningMeter();
            isListening = false;
            isMuted = true;
            WritePauseFlag();
            if (AutoModeEnabled)
            {
                _autoTurnSubmitting = false;
                _autoPausedForIdle = true;
                ShowListeningModeNotice("Auto paused, nothing was heard for a while. Click the mic to resume.");
                DebugWindow.Log("METER", "Auto paused after the idle timeout.");
                UpdateMicUi();
                return;
            }

            // Said in the badge, not in the answer.
            //
            // It used to overwrite AiAnswerBox, so an answer somebody was still
            // reading was replaced by a notice about the microphone. The
            // microphone going quiet is worth knowing and is not worth losing
            // the answer over, and it happened every time they read a long one
            // with the mic still on — which is exactly when the answer mattered
            // most.
            ShowListeningModeNotice(_heardAnythingThisSession
                ? "Mic off, nothing was heard for a while. Press Space to resume."
                : "Mic off. Nothing was heard.");
            DebugWindow.Log("METER", "Microphone stopped after the idle timeout.");
            UpdateMicUi();
        }

        /// <summary>
        /// Listening time in the units a person would say it in.
        ///
        /// "1672" is a number nobody can price against their afternoon; "27h
        /// 52m" is. Minutes only below an hour, because that is when it starts
        /// to matter and precision is worth the width.
        /// </summary>
        /// <summary>
        /// The one meter, in plain words: credits, and what they buy in answers.
        /// Listening is not shown to the user at all.
        /// </summary>
        internal static string ExplainCredits(int credits, bool limitReached, bool freeTrial = false)
        {
            int answers = Math.Max(0, credits) / AnswerCreditCost;
            // The free answers are one time; saying "this month" would promise a refill that never comes.
            string line = freeTrial
                ? $"About {answers:N0} free answers left. Free answers do not refresh."
                : $"About {answers:N0} answers left this month.";
            string cost = "Each answer or screen read uses one answer.";
            // The free plan's ceiling does not renew: reached, it is the end of the trial, as the banner says (round 34).
            if (limitReached && freeTrial)
                return $"{line}\n{cost}\nYour free trial is over, so nothing more can be heard. Click for plans.";
            return limitReached
                ? $"{line}\n{cost}\nYou have reached this month's limit, so nothing more can be heard until it renews. Click for plans."
                : $"{line}\n{cost}\nClick for plans.";
        }

        /// <summary>What one answer or screen read costs. Must equal INTERVIEW_QUESTION_COST on the server.</summary>
        internal const int AnswerCreditCost = PlanFacts.AnswerCost;

        /// <summary>On the one-time free answers rather than a paid plan (a guest counts).</summary>
        private static bool OnFreeTrial() =>
            !UserSession.IsUnlimited && PlanFacts.IsFreeTrial(UserSession.Plan, UserSession.IsLoggedIn);

        private readonly System.Collections.Generic.HashSet<ListeningProblems.Kind> _problemsShown = new();

        // When the speech connection dropped after being up. Two within a few minutes is "your connection
        // keeps dropping", which is not the same as never reaching the service.
        private readonly System.Collections.Generic.List<DateTime> _connectionDropsUtc = new();

        private bool ConnectionKeepsDropping()
        {
            lock (_connectionDropsUtc) return SpeechHealth.ConnectionKeepsDropping(_connectionDropsUtc.ToArray(), DateTime.UtcNow);
        }

        private ListeningProblems.Kind? CurrentProblem() => ListeningProblems.Detect(
            // A connection that dropped less than a second and a half ago is not announced: it is being replaced already.
            _engineOnline || SpeechHealth.IsJustABlip(DateTime.UtcNow, _engineOfflineSinceUtc),
            UserSession.SpeechmaticsLastStatusCode,
            UserSession.SpeechmaticsOutOfListeningTime,
            outOfCredits: UserSession.SpeechmaticsOutOfCredits,
            waitingToRetry: DateTime.UtcNow < UserSession.SpeechmaticsRetryAfterUtc ||
                            (_engineRestartCount > 0 && DateTime.UtcNow < _nextEngineRestartUtc),
            fatalNoMicrophone: _engineAuthFailed &&
                               _engineFatalReason.StartsWith("No microphone", StringComparison.Ordinal),
            // Nothing to connect: the antivirus notice is the true one, not a word about networks.
            connectionStalled: !EngineCannotStart && SpeechHealth.ConnectionStalled(_engineOnline, DateTime.UtcNow, ConnectionWaitBeganUtc),
            connectionKeepsDropping: ConnectionKeepsDropping(),
            providerFault: SpeechProviderAtFault());

        // When the engine last printed that the speech provider refused it or failed (HTTP 402, 403, 429, 5xx). It keeps
        // trying every few seconds, so a fault stops counting soon after the last one.
        private long _lastProviderFaultUtcTicks;

        private bool SpeechProviderAtFault() =>
            DateTime.UtcNow - new DateTime(Interlocked.Read(ref _lastProviderFaultUtcTicks), DateTimeKind.Utc) < TimeSpan.FromSeconds(45);

        /// <summary>
        /// Says, once per occurrence, in words, why nothing is being heard. Every
        /// one of these was a small coloured label and nothing else, so a tester
        /// with 55 credits and no listening time spoke to a silent app and
        /// concluded her laptop was broken (2026-09-29). The text lives in
        /// ListeningProblems, where a test fails if a problem has none.
        /// </summary>
        private void ShowProblemOnce(ListeningProblems.Kind kind, bool speechProblem = true)
        {
            if (!_problemsShown.Add(kind)) return;
            var d = ListeningProblems.Describe(kind, OnFreeTrial());
            DebugWindow.Log("MODE", $"Problem shown to the user: {kind}.");
            // Reported once, here; the banner below does not report its title again (that counted every problem twice
            // towards the outage email). A customer's own state (no answers, the month's limit, no microphone) is minor.
            ReportProblem("listening", ListeningProblems.ReportKind(kind), d.Title);
            // Out of answers goes to the account, where "Add more answers" (no subscription) and the
            // plans are both offered; the listening limit goes to the plans.
            string page = d.Step == ListeningProblems.NextStep.MoreAnswers
                ? "https://replysis.com/account#add-answers"
                : "https://replysis.com/pricing";
            ShowInAppAlert(
                d.Title, d.Body, persist: true,
                actionLabel: d.Step == ListeningProblems.NextStep.MoreAnswers ? "Get more answers"
                           : d.Step == ListeningProblems.NextStep.SeePlans ? "Upgrade now" : null,
                action: d.Step != ListeningProblems.NextStep.None
                    ? () =>
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page)
                                { UseShellExecute = true });
                        }
                        catch (Exception ex) { DebugWindow.Log("UPDATE", $"Could not open pricing: {ex.GetType().Name}"); }
                    }
                    : null,
                report: false);
            // It stayed on screen after the problem was over, so "Cannot reach the speech service" sat above a transcript
            // that was plainly working. Now it comes down by itself when nothing is wrong any more (UpdateMicUi).
            // Not an answer that was refused for want of answers: speech is fine then, so UpdateMicUi saw no problem and
            // took the banner down the moment it went up.
            _bannerIsProblem = !_isCameraMode && speechProblem;
        }

        /// <summary>
        /// Reads the listening allowance without spending any of it.
        ///
        /// Called beside the credits fetch, so the badge is right from the
        /// moment the app opens rather than only after the first minute of an
        /// interview has been reported.
        /// </summary>
        private async Task FetchListeningTimeAsync()
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get,
                    $"{BackendUrl}/api/v1/usage/listening");
                if (!string.IsNullOrEmpty(UserSession.IdToken))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");
                req.Headers.TryAddWithoutValidation("X-Device-Id", DeviceIdentity.Current);

                using var res = await _creditsClient.SendAsync(req);
                if (!res.IsSuccessStatusCode) return;

                string body = await res.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("remainingMinutes", out var rem))
                {
                    _audioMinutesRemaining = rem.GetInt32();
                    DebugWindow.Log("METER", $"{_audioMinutesRemaining} listening minutes left this month.");
                }
            }
            catch (Exception ex) { DebugWindow.Log("METER", $"Allowance fetch failed: {ex.Message}"); }
        }

        /// <summary>Best-effort final report, on the way out.</summary>
        private void FlushListeningMeterOnExit()
        {
            try
            {
                if (_listeningSinceUtc != DateTime.MinValue)
                {
                    ClaimListeningSeconds();
                    _unreportedListeningSeconds += ListeningBilling.CountableSeconds(
                        _listeningSinceUtc, DateTime.UtcNow, _lastWordsReceivedUtc);
                    _listeningSinceUtc = DateTime.MinValue;
                }
                // The one place the remainder is rounded up, once per sitting.
                int minutes = ListeningBilling.MinutesAtSessionEnd(_unreportedListeningSeconds);
                if (minutes <= 0) return;

                _unreportedListeningSeconds = 0;

                // Sent synchronously, and NOT by blocking on the async version.
                //
                // This runs on the closing UI thread. ReportListeningMinutesAsync
                // awaits without ConfigureAwait(false), so its continuation needs
                // the UI thread to resume - and .Wait() here is holding it. The
                // continuation could never run, the wait always burned its full
                // timeout, and the result was never read. The Mac session found
                // the same shape on its side: a flush that existed, ran,
                // computed the right number, and sent nothing.
                //
                // Bounded, because a lost minute is better than an app that will
                // not close.
                ReportListeningMinutesOnExit(minutes, TimeSpan.FromSeconds(3));
            }
            catch { }
        }

        /// <summary>
        /// The last report, sent on the way out, on the thread that is closing.
        ///
        /// Separate from the async version rather than sharing it, because the
        /// two have opposite requirements. The async one resumes on the UI
        /// thread on purpose: it updates the remaining-minutes display and the
        /// low-allowance warning. This one must never touch the UI and must
        /// never await back onto a thread it is itself blocking - it exists to
        /// get one number onto the wire before the process goes away.
        ///
        /// Nothing is read from the response. There is no longer a window to
        /// show it in.
        /// </summary>
        private void ReportListeningMinutesOnExit(int minutes, TimeSpan timeout)
        {
            if (minutes <= 0) return;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post,
                    $"{BackendUrl}/api/v1/usage/listening");
                if (!string.IsNullOrEmpty(UserSession.IdToken))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");
                req.Headers.TryAddWithoutValidation("X-Device-Id", DeviceIdentity.Current);
                req.Content = new StringContent("{\"minutes\":" + minutes + "}",
                    System.Text.Encoding.UTF8, "application/json");

                using var cts = new System.Threading.CancellationTokenSource(timeout);
                using var res = _creditsClient.Send(req, cts.Token);
                DebugWindow.Log("METER",
                    $"Final report on exit: {minutes} min, HTTP {(int)res.StatusCode}");
            }
            catch (Exception ex) { DebugWindow.Log("METER", $"Final report failed: {ex.Message}"); }
        }

        private async Task ReportListeningMinutesAsync(int minutes)
        {
            if (minutes <= 0) return;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post,
                    $"{BackendUrl}/api/v1/usage/listening");
                if (!string.IsNullOrEmpty(UserSession.IdToken))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");
                req.Headers.TryAddWithoutValidation("X-Device-Id", DeviceIdentity.Current);
                req.Content = new StringContent("{\"minutes\":" + minutes + "}",
                    System.Text.Encoding.UTF8, "application/json");

                HttpResponseMessage response;
                try { response = await _creditsClient.SendAsync(req); }
                catch (Exception sendError)
                {
                    // No answer at all: kept only when the connection never opened (see KeepFailedReport).
                    DebugWindow.Log("METER", $"Report not sent: {sendError.Message}");
                    KeepUnreportedMinutes(minutes, null, sendError);
                    return;
                }
                using var res = response;
                if (!res.IsSuccessStatusCode)
                {
                    DebugWindow.Log("METER", $"Report failed: HTTP {(int)res.StatusCode}");
                    KeepUnreportedMinutes(minutes, (int)res.StatusCode, null);
                    return;
                }

                string body = await res.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("remainingMinutes", out var rem))
                {
                    _audioMinutesRemaining = rem.GetInt32();
                    DebugWindow.Log("METER", $"Reported {minutes} min; {_audioMinutesRemaining} left this month.");
                    _ = FetchAndDisplayCreditsAsync(force: true);
                }
                if (doc.RootElement.TryGetProperty("minutesBalance", out var bal) && bal.TryGetInt32(out int balance))
                {
                    bool hadMinutes = _minutesBalance > 0;
                    _minutesBalance = Math.Max(0, balance);
                    if ((hadMinutes || _minutesBalance > 0) && _minutesBalance <= AutoAddWhenLeft)
                        _ = AskForMoreMinutesAsync();
                }
            }
            catch (Exception ex) { DebugWindow.Log("METER", $"Report error: {ex.Message}"); }
        }

        /// <summary>Seconds left over from another account (or from before a sign in) are dropped, never sent with this one.</summary>
        private void ClaimListeningSeconds()
        {
            string who = UserSession.UserId ?? "";
            double kept = ListeningBilling.SecondsForOwner(_unreportedListeningSeconds, _listeningSecondsOwner, who);
            if (kept != _unreportedListeningSeconds)
                DebugWindow.Log("METER", $"Dropped {_unreportedListeningSeconds:0} s kept for another account.");
            _unreportedListeningSeconds = kept;
            _listeningSecondsOwner = who;
        }

        /// <summary>Minutes the server cannot have counted go back into the meter and ride along with the next report.</summary>
        private void KeepUnreportedMinutes(int minutes, int? status, Exception? error)
        {
            if (!ListeningBilling.KeepFailedReport(status, error)) return;
            // The account changed while the report was out (a 401 is often followed by a sign out): those minutes were
            // heard under the old account and are not added to the new one.
            if (!string.Equals(UserSession.UserId ?? "", _listeningSecondsOwner, StringComparison.Ordinal)) return;
            _unreportedListeningSeconds = Math.Min(ListeningBilling.MaxKeptSeconds, _unreportedListeningSeconds + minutes * 60.0);
            DebugWindow.Log("METER", $"Kept {minutes} min to send with the next report.");
        }

        /// <summary>
        /// Bought minutes are nearly gone. Asks the website to auto add 15 minutes on the saved card (when the
        /// user switched auto add on). Most Indian banks want the person to approve such a charge, so when the
        /// website says so, a notice offers the one tap payment: nothing opens on screen by itself during an
        /// interview. Asked at most once every three minutes; the website also refuses a second charge.
        /// </summary>
        private async Task AskForMoreMinutesAsync()
        {
            if (!UserSession.IsLoggedIn || string.IsNullOrEmpty(UserSession.IdToken)) return;
            // A paid plan with answers left keeps answering when the minutes run out: never charge for minutes then
            // (review, 2026-10-22: a Pro customer with a gift minute left would have been charged for 15 more).
            if (UserSession.IsUnlimited || UserSession.Credits >= CreditsCriticalThreshold * 4) return;
            if (DateTime.UtcNow - _lastAutoAddAskUtc < TimeSpan.FromMinutes(3)) return;
            _lastAutoAddAskUtc = DateTime.UtcNow;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://replysis.com/api/minutes");
                req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");
                req.Content = new StringContent("{\"action\":\"add\"}", System.Text.Encoding.UTF8, "application/json");
                using var res = await _creditsClient.SendAsync(req);
                string body = await res.Content.ReadAsStringAsync();
                if (!res.IsSuccessStatusCode) { DebugWindow.Log("MINUTES", $"Auto add: HTTP {(int)res.StatusCode}"); return; }
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                int added = root.TryGetProperty("added", out var a) && a.TryGetInt32(out int av) ? av : 0;
                string reason = root.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";
                if (added > 0)
                {
                    DebugWindow.Log("MINUTES", $"Auto add: +{added} minutes on the saved card.");
                    _ = FetchAndDisplayCreditsAsync(force: true);
                    return;
                }
                if (root.TryGetProperty("needsApproval", out var na) && na.ValueKind == JsonValueKind.True &&
                    root.TryGetProperty("url", out var u) && u.GetString() is string url &&
                    url.StartsWith("https://checkout.stripe.com/", StringComparison.Ordinal))
                {
                    DebugWindow.Log("MINUTES", "Auto add: the bank wants approval; offering the one tap payment.");
                    Dispatcher.Invoke(() => ShowInAppAlert(
                        "Your minutes are almost over",
                        "Your bank asks you to approve the 15 minutes. Tap to pay, and the interview keeps going meanwhile.",
                        persist: true, report: false,
                        actionLabel: "Add 15 minutes",
                        action: () =>
                        {
                            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
                            catch (Exception ex) { DebugWindow.Log("MINUTES", $"Could not open payment: {ex.GetType().Name}"); }
                        }));
                    return;
                }
                DebugWindow.Log("MINUTES", $"Auto add not used ({(reason.Length > 0 ? reason : "no reason given")}).");
            }
            catch (Exception ex) { DebugWindow.Log("MINUTES", $"Auto add failed: {ex.GetType().Name}"); }
        }

        private void ResetAutoTurnDetection()
        {
            _autoTurnSubmitting = false;
            _autoRejectedRaw = "";
            _autoRejectedTranscript = "";
            _autoContinuationPrefix = "";
            _autoLastTranscript = "";
            _autoListeningStartedUtc = DateTime.UtcNow;
            _autoTranscriptChangedUtc = DateTime.UtcNow;
            _autoLongestMidTurnGapMs = 0;
            _pendingPaceAt = DateTime.MinValue;
            Interlocked.Exchange(ref _lastUtteranceEndUtcTicks, 0);
            Interlocked.Exchange(ref _lastLikelyMicActivityUtcTicks, 0);
            Interlocked.Exchange(ref _lastSpeechFinalUtcTicks, 0);
        }

        // ══════════════════════════════════════════════════════════════════════
        // CONTINUATIONS
        //
        // Silence cannot tell "finished" from "still thinking". An interviewer
        // who says "what's the difference between W2 and C2C", pauses, and then
        // adds "and full time" leaves a gap identical to the end of a question.
        // Slow speakers, laggy calls and people who think mid-sentence all
        // produce it, and no threshold fixes it: longer feels sluggish for
        // everyone, shorter cuts people off.
        //
        // So the guess is allowed to be wrong and then corrected. When the tail
        // arrives it is joined to what was already asked and the whole question
        // is answered again, replacing the half answer on screen. The candidate
        // sees an answer immediately either way, and a better one if there was
        // more coming.
        //
        // Without this the tail was not merely unmerged, it was discarded: "and
        // full time" is not a question by itself, so it was rejected as an
        // incomplete fragment and never answered at all.
        // ══════════════════════════════════════════════════════════════════════
        private static readonly HashSet<string> QuestionStarters = new(StringComparer.OrdinalIgnoreCase)
        {
            "what", "why", "how", "when", "where", "who", "which", "can", "could",
            "would", "will", "do", "does", "did", "are", "is", "was", "were",
            "have", "has", "should",
        };

        private static readonly HashSet<string> InterviewCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "tell", "explain", "describe", "walk", "share", "discuss", "design",
            "implement", "compare", "define", "introduce", "summarize", "write",
            "create", "build", "code", "program", "solve", "develop", "generate", "show",
        };

        private static readonly TimeSpan ContinuationWindow = TimeSpan.FromSeconds(12);

        /// <summary>Words that join a tail onto the sentence before it.</summary>
        private static readonly HashSet<string> ContinuationOpeners = new(StringComparer.OrdinalIgnoreCase)
        {
            "and", "or", "but", "also", "plus", "versus", "vs", "nor",
            "instead", "rather", "besides", "along", "including", "except",
        };

        /// <summary>
        /// Noises that are not a continuation of anything. Without this, an
        /// interviewer saying "okay" after an answer would re-run the previous
        /// question and charge a credit for it.
        /// </summary>
        private static readonly HashSet<string> ContinuationFillers = new(StringComparer.OrdinalIgnoreCase)
        {
            "okay", "ok", "yes", "yeah", "yep", "no", "nope", "right", "sure",
            "thanks", "thank you", "got it", "great", "good", "nice", "cool",
            "perfect", "understood", "makes sense", "fine", "alright", "mm hmm",
            "uh huh", "hmm", "sorry", "hello", "hi",
        };

        /// <summary>
        /// When the current run of merges began. A merge does not move it.
        ///
        /// The window was measured from the last submission, and a merge IS a
        /// submission, so every merge pushed the deadline forward and the chain
        /// could never close. A bound that resets itself is not a bound: the
        /// only thing that could stop it was the speaker going quiet, and a
        /// television in the next room never does.
        ///
        /// The Mac session hit this first - roughly two hundred credits in five
        /// minutes, one API call per fragment of background speech, with the
        /// answer on screen being replaced mid-read and the "question" growing
        /// into a paragraph of noise. Nothing errored. Nothing looked broken
        /// except the product.
        /// </summary>
        private DateTime _continuationChainStartedUtc = DateTime.MinValue;
        private int _continuationCount;

        // Tails merged into a question already sent, over this whole interview. The first one means the interviewer
        // tends to add to a question after a short pause, so the quick send wait goes back to the cautious value.
        private int _tailMergesThisInterview;

        /// <summary>At most two merges onto one question, however well they score.</summary>
        private const int MaxContinuations = 2;

        /// <summary>A question is not a paragraph.</summary>
        private const int MaxContinuationWords = 60;

        /// <summary>
        /// Whether this reads like a room with people in it rather than one
        /// person asking something.
        ///
        /// Background speech arrives as confetti: many short fragments, many
        /// full stops, few words between them. A real question - even a long,
        /// rambling one - has far more words per sentence than a podcast
        /// bleeding into a microphone.
        ///
        /// Deliberately refuses to judge below twelve words and five stops, so
        /// a genuine "Okay. Sure." is never caught by it. Ported from the Mac
        /// session's AutoTurnDetector, and the part worth having even if every
        /// other guard here were removed: no rule about length or timing can
        /// tell one person from a room, and this can.
        /// </summary>
        /// <summary>
        /// Whether a question depends on something already said or shown.
        ///
        /// Used to decide whether a question may ride the screen path after an
        /// earlier screen question. That path costs two models and about seven
        /// seconds against half a second, so anything that does not need it
        /// must not take it.
        ///
        /// Two ways to depend on what came before: join onto it explicitly, or
        /// point back at it. "And the complexity?" does the first. "Why that
        /// approach" does the second. "What is Java" does neither - it names
        /// its own subject and is a new question, however short.
        ///
        /// "Why" and "how" are deliberately not openers on their own: "why is
        /// Java slow" is a new question that happens to start with one.
        /// </summary>
        private static bool LeansOnWhatCameBefore(string question)
        {
            if (string.IsNullOrWhiteSpace(question)) return false;
            string q = " " + question.Trim().ToLowerInvariant() + " ";

            foreach (string opener in new[]
                     { "and ", "so ", "then ", "also ", "plus ", "but ",
                       "what about", "how about", "ok so", "okay so" })
                if (q.TrimStart().StartsWith(opener, StringComparison.Ordinal)) return true;

            // Pointing back. Spaced so "that" does not match inside "thatch"
            // and "it" does not match inside "with".
            foreach (string backRef in new[]
                     { " that ", " this ", " it ", " them ", " those ", " these ",
                       " one ", " ones ", " above ", " here " })
                if (q.Contains(backRef, StringComparison.Ordinal)) return true;

            return false;
        }

        /// <summary>
        /// Whether this transcript is the answer currently on screen, spoken.
        ///
        /// Deliberately lenient about wording. Somebody reading aloud
        /// paraphrases, skips, stumbles and adds "um" - so this compares
        /// vocabulary rather than sequence, and asks what fraction of what they
        /// said is already sitting on the screen in front of them.
        ///
        /// Short utterances are exempt. "Yes", "and the complexity", "tell me
        /// more" share words with any answer by accident, and a real follow-up
        /// must never be swallowed by this. Below eight words it does not judge.
        /// </summary>
        private bool IsReadingOurAnswerBack(string candidate)
        {
            string shown = AiAnswerBox?.Text ?? "";
            if (string.IsNullOrWhiteSpace(shown) || string.IsNullOrWhiteSpace(candidate))
                return false;

            static string[] Words(string s) =>
                Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}']+")
                     .Select(m => m.Value)
                     .ToArray();

            string[] said = Words(candidate);

            // A real follow-up is short. Only a passage long enough to be
            // reading is judged here.
            if (said.Length < 8) return false;

            // A question put to the candidate is never our answer read aloud,
            // however many of the answer's words it reuses. Follow-ups about the
            // answer reuse them by nature, and were being ignored for minutes.
            if (AutoTurnRules.IsQuestionToTheCandidate(candidate)) return false;

            // Meaningful words only. Counting "you", "the", "to" and "work" made
            // a new question about work authorization look like reading back.
            double share = AutoTurnRules.MeaningfulShareOnScreen(candidate, shown);

            // Over half of what they said, by meaning, is already on screen.
            return share >= 0.55;
        }

        private static bool IsFragmentedNoise(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            int stops = text.Count(c => c is '.' or '?' or '!');
            int words = Regex.Matches(text, @"[\p{L}\p{N}']+").Count;

            // Too little to judge. Silence is the right answer here.
            if (words < 12 || stops < 5) return false;

            return (double)words / stops < 3.0;
        }

        private bool LooksLikeContinuation(string candidate, DateTime now)
        {
            if (string.IsNullOrWhiteSpace(_lastAutoSubmittedQuestion)) return false;

            // A follow-up about the question just answered updates that answer, whatever word it starts with and even after
            // the answer has been read for a while (owner, 2026-10-14). A new topic falls through and gets its own answer.
            if (now - _lastAutoSubmitUtc <= TimeSpan.FromSeconds(20) && _continuationCount < MaxContinuations &&
                AutoTurnRules.IsFollowUpOnPrevious(candidate) &&
                !AutoTurnRules.IsRevisionOf(candidate, _lastAutoSubmittedQuestion))
                return true;

            if (now - _lastAutoSubmitUtc > ContinuationWindow) return false;
            if (!AutoTurnRules.CanMergeContinuationFromMixedAudio(candidate, CaptureMode() != "system", _lastAutoSubmittedQuestion))
                return false;

            // The next question, not the rest of this one: its first words came
            // well after the last submission. Timing from the submission alone let
            // "Before we wrap up," join onto "Why should we hire you".
            // The question that was sent stopped on "and"/"or"/"but": the speaker said there was more. What follows is the
            // rest of the SAME question, whatever it asks ("...your preferred? And ... tell me about that language"), and it
            // may come after a longer breath than an ordinary tail.
            bool sentOnJoiningWord = AutoTurnRules.EndsOnConnector(_lastAutoSubmittedQuestion);
            bool soonAfterJoiningWord = sentOnJoiningWord && _autoFirstWordsAfterSubmitUtc >= _lastAutoSubmitUtc &&
                                        _autoFirstWordsAfterSubmitUtc - _lastAutoSubmitUtc <= TimeSpan.FromSeconds(8);
            if (!soonAfterJoiningWord &&
                !AutoTurnRules.CanContinueAfterPause(candidate, _lastAutoSubmitUtc, _autoFirstWordsAfterSubmitUtc))
                return false;
            if (AutoTurnRules.IsSpelledOutNoise(candidate)) return false;
            // Already part of the question that was sent: recognition re-delivering
            // its last words after the flush. Joining it on doubled the question
            // ("...will you need and will you need sponsorship...").
            if (AutoTurnRules.IsRevisionOf(candidate, _lastAutoSubmittedQuestion)) return false;

            // Anchored to the START of the chain, which a merge never moves.
            // This is the whole fix; everything below is a second opinion.
            if (_continuationChainStartedUtc != DateTime.MinValue &&
                now - _continuationChainStartedUtc > ContinuationWindow) return false;

            // Hard caps, independent of any clock. Timing alone is what failed.
            if (_continuationCount >= MaxContinuations) return false;

            string merged = MergeContinuation(_lastAutoSubmittedQuestion, candidate);
            if (Regex.Matches(merged, @"[\p{L}\p{N}']+").Count > MaxContinuationWords) return false;
            if (IsFragmentedNoise(merged)) return false;

            string[] words = Regex.Matches(candidate, @"[\p{L}\p{N}']+")
                                  .Cast<Match>()
                                  .Select(m => m.Value.ToLowerInvariant())
                                  .ToArray();
            if (words.Length < 2) return false;

            // After a joining word, a follow-up ABOUT the same thing ("Tell me about that language", "Why do you like it")
            // is the rest of that question: merged, the answer redone. A new topic ("What work have you done before")
            // is its own question and gets its own answer (owner, 2026-10-14), so it goes through the rules below.
            if (soonAfterJoiningWord && words.Length <= 20 && AutoTurnRules.RefersBack(candidate))
                return true;

            // A tail is short. Anything longer is the interviewer moving on, even
            // if they happened to begin it with "and".
            if (words.Length > 8 && !AutoTurnRules.IsExplicitExtension(candidate)) return false;

            if (ContinuationFillers.Contains(string.Join(" ", words))) return false;

            // It has to add something. "And, um, and" is not more question.
            bool addsContent = words.Any(w => !ContinuationOpeners.Contains(w) &&
                                              !ContinuationFillers.Contains(w));
            if (!addsContent) return false;

            // Either it is joined on explicitly, or it does not ask anything by
            // itself, which is exactly what the tail of an interrupted sentence
            // looks like.
            //
            // "Asks nothing" is the test, not "is not a sentence". "C2C or W2 or
            // full time." is a well-formed sentence and still obviously the rest
            // of "what are you looking for": it names options and poses no
            // question. Judged on sentence-completeness it was missed.
            bool asksSomething = candidate.Contains('?') ||
                                 QuestionStarters.Contains(words[0]) ||
                                 InterviewCommands.Contains(words[0]);

            // A tail that asks about something new is a new turn, even when it opens
            // with "and". Merging those answered three questions as one, and charged
            // for each merge. Reported from the Mac, where eight questions asked two
            // seconds apart left five unanswered.
            if (AutoTurnRules.AsksItsOwnQuestion(candidate)) return false;

            // "And what work have you done before?" opens with "and" but asks about something else: its own answer
            // (owner, 2026-10-14). "And full time." or "and how would you scale it" stay part of the question before.
            string[] afterOpener = words.SkipWhile(w => ContinuationOpeners.Contains(w)).ToArray();
            if (afterOpener.Length >= 3 && afterOpener.Length < words.Length &&
                (QuestionStarters.Contains(afterOpener[0]) || InterviewCommands.Contains(afterOpener[0])) &&
                !AutoTurnRules.RefersBack(candidate))
                return false;

            return ContinuationOpeners.Contains(words[0]) || !asksSomething;
        }

        /// <summary>
        /// Joins a tail onto the question it belongs to, without repeating the
        /// joining word or doubling the punctuation.
        /// </summary>
        private static string MergeContinuation(string asked, string tail)
        {
            string left = (asked ?? "").TrimEnd().TrimEnd('?', '.', '!', ',', ' ');
            string right = (tail ?? "").Trim();
            if (left.Length == 0) return right;
            if (right.Length == 0) return asked ?? "";
            return left + " " + right;
        }

        // Words Auto already judged not to be a question (small talk, the
        // candidate reading our answer aloud, an acknowledgement), and the raw
        // transcript at that moment. After a real pause they are set aside, so
        // they cannot sit in front of the next question and hide it. In a tester's
        // Practice session they did exactly that for minutes (2026-09-28).
        private string _autoRejectedRaw = "";
        private string _autoRejectedTranscript = "";
        private long _lastAutoIgnoredBoundaryTicks;

        // What had been answered before the last set-aside, so Space can bring the
        // set-aside words back. In the owner's test the question was said, lost
        // among room noise, set aside after a pause, and Space then answered only
        // the noise that followed.
        private string _consumedBeforeSetAside = "";
        private DateTime _setAsideUtc = DateTime.MinValue;

        private void NoteAutoRejected(string transcript, string candidate)
        {
            // A question still being spoken ("My next question is") is not
            // rejected speech; it is waiting for the rest, and must be kept.
            if (ClassifyTurnEnding(candidate) == TurnEnding.Unfinished ||
                AutoTurnRules.EndsOnJoiningWord(candidate))
            {
                _autoRejectedRaw = "";
                _autoRejectedTranscript = "";
                return;
            }
            _autoRejectedRaw = _lastRawTranscriptRead;
            _autoRejectedTranscript = transcript;
        }

        private void TrySubmitAutomaticTurn(string transcript)
        {
            // An early request that no longer fits: more words came, Auto stopped listening, or it is too old to use.
            // Not while a question is being sent: that send takes it, or drops it if what it sends differs.
            if (_earlyAsk != null && !_autoTurnSubmitting && !_flushing && !isProcessing &&
                (!AutoModeEnabled || !isListening ||
                 !string.Equals(transcript, _earlyAsk.Transcript, StringComparison.Ordinal) ||
                 _earlyAsk.Clock.ElapsedMilliseconds > AutoTurnRules.PrefetchMaxAgeMs))
                DropEarlyAsk(string.Equals(transcript, _earlyAsk.Transcript, StringComparison.Ordinal)
                    ? "not sent in time" : "more words came");

            if (!AutoModeEnabled || _autoTurnSubmitting || !isListening ||
                isProcessing || _flushing || _isScreenAnalyzing)
                return;

            string question = transcript.Trim();
            DateTime now = DateTime.UtcNow;
            CommitPendingPace(now);   // a pause that has settled counts before the wait below is worked out
            // Judge only what was said after the question already answered.
            if (now - _lastAutoSubmitUtc < TimeSpan.FromSeconds(45))
                question = AutoTurnRules.StripAnsweredPrefix(question, _lastAutoSubmittedQuestion);
            string candidateQuestion = PromptBuilder.NormalizeInterviewerQuestion(question);
            // Even an end-of-speech signal can land on a recognizer-punctuated
            // opener. There is no subject to answer yet, including when this
            // fragment follows a previous question as a possible continuation.
            if (AutoTurnRules.IsBareQuestionOpener(candidateQuestion))
            {
                NoteAutoRejected(transcript, candidateQuestion);
                return;
            }
            bool isContinuation = LooksLikeContinuation(candidateQuestion, now);
            long boundaryTicks = Interlocked.Read(ref _lastUtteranceEndUtcTicks);
            // The provider said the speaker stopped, and said it after the last
            // words we have. This used to count only for 1.5s after the signal.
            // Deepgram sends it about a second after the last word, and a
            // punctuated question must then be quiet for 2.8s before it is sent,
            // so by the time it could be sent the evidence had always expired and
            // the fallback below never fired on punctuated speech (2026-09-28).
            bool providerConfirmedEnd = boundaryTicks > 0 &&
                boundaryTicks >= _autoTranscriptChangedUtc.Ticks;
            // This relaxed fallback is safe only when we hear the interviewer's system
            // audio alone. With the microphone mixed in, the candidate's own speech can
            // also end at a provider boundary and must continue through the stricter
            // question/read-back rules below.
            bool boundaryFallback = providerConfirmedEnd &&
                                    (CaptureMode() == "system"
                                        ? AutoTurnRules.IsSubstantiveBoundaryUtterance(candidateQuestion)
                                        : AutoTurnRules.IsDirectBoundaryPromptInMixedAudio(candidateQuestion));
            bool isCompleteQuestion = isContinuation ||
                                      IsLikelyCompleteAutomaticQuestion(candidateQuestion) ||
                                      boundaryFallback;
            // A continuation skips the duplicate check against the merged
            // question, since the tail never equals it. It still needs one of
            // its own: HandleSpaceUp has early exits that release the latch
            // without clearing the transcript, and the very same tail would
            // then be seen again, still inside the window, and joined on a
            // second time. "...and full time. And full time."
            bool isRepeatedFragment = isContinuation &&
                                      string.Equals(
                                          candidateQuestion,
                                          _lastAutoSubmittedFragment,
                                          StringComparison.OrdinalIgnoreCase) &&
                                      now - _lastAutoSubmitUtc < TimeSpan.FromSeconds(12);

            bool isRecentDuplicate = isRepeatedFragment ||
                                     (!isContinuation &&
                                      (string.Equals(
                                           candidateQuestion,
                                           _lastAutoSubmittedQuestion,
                                           StringComparison.OrdinalIgnoreCase) ||
                                       // A corrected copy of the question just answered.
                                       AutoTurnRules.IsRevisionOf(candidateQuestion, _lastAutoSubmittedQuestion)) &&
                                      now - _lastAutoSubmitUtc < TimeSpan.FromSeconds(12));
            if (!isCompleteQuestion || isRecentDuplicate)
            {
                NoteAutoRejected(transcript, candidateQuestion);
                if (!isCompleteQuestion && providerConfirmedEnd && boundaryTicks != _lastAutoIgnoredBoundaryTicks)
                {
                    _lastAutoIgnoredBoundaryTicks = boundaryTicks;
                    ActivityDiary.Track("turn_ignored", ("why",
                        AutoTurnRules.IsCallCheck(AutoTurnRules.DropLeadingAcknowledgements(candidateQuestion)) ? "callcheck"
                        : PromptBuilder.IsGreeting(candidateQuestion) || PromptBuilder.IsSmallTalk(candidateQuestion) ? "greeting" : "filler"));
                    DebugWindow.Log("AUTO", $"Completed utterance not submitted ({candidateQuestion.Length} chars; " +
                        $"{AutoTurnRules.IncompleteQuestionReason(candidateQuestion)}); transcript omitted.");
                }
                if (!isCompleteQuestion &&
                    !string.Equals(question, _lastAutoRejectedTranscript, StringComparison.Ordinal))
                {
                    _lastAutoRejectedTranscript = question;
                    // Keep diagnostic shape information, not private interview text.
                    DebugWindow.Log("AUTO", $"Waiting for a complete question ({question.Length} chars); transcript omitted.");
                }
                return;
            }

            // The candidate reading our own answer out loud is not a question.
            //
            // This is what the product is FOR: an answer appears and the
            // candidate says it. In practice mode the microphone hears them do
            // it, the words come back as a transcript, and the app treated them
            // as a new question - so the answer they were part-way through
            // reading was replaced, mid-sentence, by an answer to itself. Then
            // it happened again. Every round cost a credit.
            //
            // Nobody would report this as "the echo suppression is missing".
            // They report that the answer vanishes while they are reading it,
            // and they blame the app, which is fair.
            //
            // Compared against the answer on screen rather than against a
            // recording, because that is what they can be reading. Half the
            // words already present means it is not a new question - a genuine
            // follow-up shares vocabulary but not that much of it.
            if (CaptureMode() != "system" && IsReadingOurAnswerBack(candidateQuestion))
            {
                // Whoever reads the answer aloud is the candidate: on a call on speaker, that settles which voice is theirs.
                _voiceSplit.ReadBack(_lastTurnVoice);
                NoteAutoRejected(transcript, candidateQuestion);
                if (!string.Equals(question, _lastAutoRejectedTranscript, StringComparison.Ordinal))
                {
                    _lastAutoRejectedTranscript = question;
                    ActivityDiary.Track("turn_ignored", ("why", "echo"));
                    DebugWindow.Log("AUTO",
                        "That is our own answer being read aloud, not a new question. Ignored.");
                }
                return;
            }

            // The candidate's own words are never a question while an interviewer is present: they are answering, or
            // asking the interviewer something ("can you repeat that?"). Alone, with no interviewer heard, they are
            // practising, and their questions are answered.
            // Two voices on the mic and nothing learned about them yet: a question from either may be the interviewer's (a call
            // on speaker), so it is not held back. The first one answered teaches which voice is which.
            if (_lastTurnSource == "candidate" && (InterviewerPresent() || _voiceSplit.Sure) && !_voiceSplit.Unsure)
            {
                NoteAutoRejected(transcript, candidateQuestion);
                if (!string.Equals(question, _lastAutoRejectedTranscript, StringComparison.Ordinal))
                {
                    _lastAutoRejectedTranscript = question;
                    ActivityDiary.Track("turn_ignored", ("why", "candidate"));
                    DebugWindow.Log("AUTO", "The candidate is speaking (mic only) with an interviewer present. Not answered.");
                }
                return;
            }

            TurnEnding ending = ClassifyTurnEnding(candidateQuestion);
            // "Why did you choose that" with no full stop ends on a word a
            // sentence rarely ends on, and waits for the rest. If the provider
            // then says the speaker stopped and four seconds pass with nothing
            // more, the rest is not coming: answer what was asked rather than
            // wait for the next question to push it along. A bare opener ("Can
            // you tell me") has nothing to answer yet and still waits.
            if (ending == TurnEnding.Unfinished && providerConfirmedEnd &&
                now - _autoTranscriptChangedUtc >= TimeSpan.FromSeconds(4) &&
                !AutoTurnRules.IsBareRequestOpener(candidateQuestion) &&
                !AutoTurnRules.IsBareQuestionOpener(candidateQuestion))
            {
                DebugWindow.Log("AUTO", "No punctuation, but the speaker stopped 4s ago; treating the question as finished.");
                ending = TurnEnding.Unclear;
            }
            if (ending == TurnEnding.Unfinished)
            {
                if (!string.Equals(question, _lastAutoRejectedTranscript, StringComparison.Ordinal))
                {
                    _lastAutoRejectedTranscript = question;
                    DebugWindow.Log("AUTO", "Ends on a word that cannot finish a sentence; still listening.");
                }
                return;
            }

            // Waiting longer is only ever right when it is genuinely unclear
            // whether they stopped. Making every question wait for the worst
            // case is the same bug in the other direction: the candidate sits
            // in silence after a question that plainly ended.
            long finalTicks = Interlocked.Read(ref _lastFinalResultUtcTicks);
            long partialTicks = Interlocked.Read(ref _lastPartialResultUtcTicks);
            DateTime lastFinal = finalTicks > 0 ? new DateTime(finalTicks, DateTimeKind.Utc) : DateTime.MinValue;
            DateTime lastPartial = partialTicks > 0 ? new DateTime(partialTicks, DateTimeKind.Utc) : DateTime.MinValue;
            bool speechFinalEnded = AutoTurnRules.SpeechFinalIsLatest(
                Interlocked.Read(ref _lastSpeechFinalUtcTicks), partialTicks, finalTicks, _autoListeningStartedUtc);

            // Asked before the speech service's end signal (overnight round 5, 2026-11-29): a question that plainly ended
            // ("?" after a question opening) and has not changed for a moment is asked now. The real-audio test showed the
            // signal often lands after the app's own wait is already over, so asking at it saved nothing on 6 of 8
            // questions. The server holds an early answer until go, so a question that carries on costs nothing.
            string settledCore = StripTrailingJoiningWord(candidateQuestion);
            if (AutoTurnRules.ShouldAskBeforeSignal(ending == TurnEnding.Finished, isContinuation, settledCore,
                    now - _autoTranscriptChangedUtc) &&
                question.Length >= AutoTurnMinimumChars &&
                now - _autoListeningStartedUtc >= TimeSpan.FromMilliseconds(AutoTurnMinimumSpeechMs) &&
                IsLikelyCompleteAutomaticQuestion(settledCore) &&
                PromptBuilder.StartsLikeAQuestion(LastSentence(settledCore)))
                MaybeAskEarly(transcript);

            if (!AutoTurnRules.RecognitionSettled(
                    now, _autoTranscriptChangedUtc, lastPartial, lastFinal,
                    _autoListeningStartedUtc, providerConfirmedEnd))
                return;
            int requiredSilenceMs;
            bool quickPath = false;
            // "Tell me about yourself." is as plainly finished as a question mark
            // (silent live test: 2.9s to the first word, against 1.4s for "?").
            // A statement prompt ("Your resume says...") still waits the full time.
            // Judged without a trailing "And"/"Or": "What language do you prefer? And" is a finished question with a
            // breath on the end, and the "?" test failed on it, so it waited 2.8 s (scenario test, 2026-10-14).
            string coreQuestion = StripTrailingJoiningWord(candidateQuestion);
            if (ending == TurnEnding.Finished && (providerConfirmedEnd || speechFinalEnded) &&
                IsLikelyCompleteAutomaticQuestion(coreQuestion) &&
                (coreQuestion.TrimEnd().EndsWith('?') ||
                 PromptBuilder.StartsLikeAQuestion(LastSentence(coreQuestion))))
            {
                // A question mark, and the provider itself heard the speaker stop.
                // Waiting the full 2.8s here put 3.5s between the last word and the
                // first word of the answer in the owner's live test, and "too late"
                // was the complaint. The speaker's own mid-question pauses still set
                // a floor, so a slow speaker is not cut off; a tail that does come
                // is merged as a continuation.
                //
                // And once the service itself has called the end of the speech, that wait
                // was 1.5 s on top of the 0.3 s it had already sat through: 1.8 s of nothing
                // on average, measured with recorded questions on 2026-09-29. Now a short
                // confirmation, longer only for a speaker who pauses a lot.
                int paceFloorMs = (int)Math.Round(_autoLongestMidTurnGapMs * 1.3);
                requiredSilenceMs = AutoTurnRules.QuickSendWaitMs(providerConfirmedEnd, paceFloorMs, AutoTurnFinishedSilenceMs, _tailMergesThisInterview);
                quickPath = true;
            }
            else if (ending == TurnEnding.Finished)
            {
                requiredSilenceMs = AutoTurnRules.CompletionGraceMs(AutoTurnFinishedSilenceMs);
            }
            else
            {
                int paceFloorMs = (int)Math.Round(_autoLongestMidTurnGapMs * 1.3);
                requiredSilenceMs = AutoTurnRules.AmbiguousWaitMs(
                    providerConfirmedEnd, speechFinalEnded, paceFloorMs,
                    AutoTurnMaxSilenceMs, _tailMergesThisInterview);
            }

            // The answer's request leaves now, while the short confirmation below runs (see AutoTurnRules.PrefetchMaxConfirmMs).
            if (question.Length >= AutoTurnMinimumChars &&
                now - _autoListeningStartedUtc >= TimeSpan.FromMilliseconds(AutoTurnMinimumSpeechMs) &&
                AutoTurnRules.ShouldAskEarly(quickPath, isContinuation, speechFinalEnded, requiredSilenceMs,
                    now - _autoTranscriptChangedUtc < TimeSpan.FromMilliseconds(requiredSilenceMs)))
                MaybeAskEarly(transcript);

            if (question.Length < AutoTurnMinimumChars ||
                now - _autoListeningStartedUtc < TimeSpan.FromMilliseconds(AutoTurnMinimumSpeechMs) ||
                now - _autoTranscriptChangedUtc < TimeSpan.FromMilliseconds(requiredSilenceMs))
                return;

            // In Practice, audio can start arriving before Deepgram updates the
            // transcript. Do not send the old question during that small window.
            // The hold is bounded to one extra second even on a noisy microphone.
            if (AutoTurnRules.HoldForInFlightMicAudio(now, _autoTranscriptChangedUtc,
                    Interlocked.Read(ref _lastLikelyMicActivityUtcTicks), requiredSilenceMs,
                    // Only when the candidate is the one asking (practising alone). For the interviewer's question, mic
                    // sound is the candidate, the room or a fan, and holding for it delayed answers by up to 1 s (2026-10-22).
                    CaptureMode() != "system" && _lastTurnSource == "candidate"))
                return;

            _autoTurnSubmitting = true;
            _previousAutoSubmittedQuestion = _lastAutoSubmittedQuestion;
            _autoContinuationPrefix = isContinuation ? _lastAutoSubmittedQuestion : "";
            _lastAutoSubmittedFragment = isContinuation ? candidateQuestion : "";
            _lastAutoSubmittedQuestion = isContinuation
                ? MergeContinuation(_lastAutoSubmittedQuestion, candidateQuestion)
                : candidateQuestion;
            _lastAutoSubmitUtc = now;

            // The chain's start moves only when a chain begins. A merge does
            // not touch it, which is what stops the window extending itself.
            if (isContinuation)
            {
                _continuationCount++;
                _tailMergesThisInterview++;   // this interviewer adds tails: stop sending quickly (AutoTurnRules)
            }
            else
            {
                _continuationChainStartedUtc = now;
                _continuationCount = 0;
            }

            if (isContinuation)
                DebugWindow.Log("AUTO",
                    $"Continuation {_continuationCount}/{MaxContinuations} heard; re-answering "
                    + $"the whole question ({_lastAutoSubmittedQuestion.Length} chars); transcript omitted.");
            DebugWindow.Log("AUTO", $"{ending} ending, stable for {requiredSilenceMs}ms; submitting {candidateQuestion.Length} normalized characters.");
            HandleSpaceUp("AUTO");
        }

        /// <summary>
        /// Remembers the longest pause this speaker has taken while still talking.
        ///
        /// The silence thresholds are one number for everybody, and people do not
        /// share a speaking speed. A slow speaker leaves 700ms between phrases,
        /// which is longer than the 380ms that counts as "they have finished",
        /// so their question was submitted while they were still asking it. Their
        /// remaining words then arrived as the start of the next question.
        ///
        /// Their own pauses are the only fair yardstick, so the wait is measured
        /// against those rather than against an average of everyone.
        /// </summary>
        private void NoteAutoSpeechPace(DateTime now)
        {
            CommitPendingPace(now);
            if (_autoTranscriptChangedUtc == DateTime.MinValue) return;
            double gapMs = (now - _autoTranscriptChangedUtc).TotalMilliseconds;

            // Only a gap the speech service heard a pause in. Otherwise the pace was the
            // connection's, not the speaker's (see AutoTurnRules.GapWasASpeakerPause).
            if (!AutoTurnRules.GapWasASpeakerPause(
                    _engineReportsEndpoints,
                    Interlocked.Read(ref _lastSpeechFinalUtcTicks),
                    Interlocked.Read(ref _lastUtteranceEndUtcTicks),
                    _autoTranscriptChangedUtc, now))
                return;

            if (!AutoTurnRules.CanLearnPaceFrom(_autoLastTranscript))
            {
                if (gapMs is >= 700 and <= 2_000)
                    DebugWindow.Log("AUTO", "Opening fragment pause ignored for speaker pace.");
                return;
            }

            // Above two seconds it is no longer a pause inside a sentence: they
            // stopped, and something else (a slow packet, thinking) explains it.
            // It counts only once the engine has had a moment to say who spoke after the pause (it writes the words
            // first): a pause between two people is nobody's pace (see AutoTurnRules.PauseWasInsideOneTurn).
            if (gapMs > _autoLongestMidTurnGapMs && gapMs <= 2_000 &&
                (_pendingPaceAt == DateTime.MinValue || gapMs > _pendingPaceGapMs))
            {
                _pendingPaceGapMs = gapMs;
                _pendingPacePreviousChange = _autoTranscriptChangedUtc;
                _pendingPaceAt = now;
            }
        }

        // A pause waiting to count as the speaker's pace, until it is clear one person spoke on both sides of it.
        private double _pendingPaceGapMs;
        private DateTime _pendingPacePreviousChange = DateTime.MinValue;
        private DateTime _pendingPaceAt = DateTime.MinValue;
        private long _lastSpeakerChangeUtcTicks;   // when the engine last named a different speaker (its reader thread)

        private void CommitPendingPace(DateTime now)
        {
            if (_pendingPaceAt == DateTime.MinValue ||
                now - _pendingPaceAt < TimeSpan.FromMilliseconds(AutoTurnRules.PaceSampleSettleMs))
                return;
            if (!AutoTurnRules.PauseWasInsideOneTurn(Interlocked.Read(ref _lastSpeakerChangeUtcTicks), _pendingPacePreviousChange, _pendingPaceAt))
                DebugWindow.Log("AUTO", "A pause between two speakers was not taken as the speaker's pace.");
            else if (_pendingPaceGapMs > _autoLongestMidTurnGapMs)
                _autoLongestMidTurnGapMs = _pendingPaceGapMs;
            _pendingPaceAt = DateTime.MinValue;
        }

        /// <summary>
        /// How the transcript ends, which decides how long to wait before answering.
        ///
        /// The wait was one number for every question, and that cannot be right:
        /// too short and it answers while the interviewer is still asking, too
        /// long and the candidate sits in silence after a question that clearly
        /// ended. Both were reported, days apart, from the same setting.
        ///
        /// So the two are told apart instead of averaged. Most questions end
        /// unmistakably and get answered faster than before; only the genuinely
        /// unclear ones wait, and only they pay for it.
        /// </summary>
        private enum TurnEnding
        {
            /// <summary>Ended on a word no sentence can end on. Never submit.</summary>
            Unfinished,
            /// <summary>Punctuated and lands on a real word. Answer quickly.</summary>
            Finished,
            /// <summary>Could go either way. Give them room.</summary>
            Unclear,
        }

        /// <summary>
        /// Words no English sentence can end on, whatever the punctuation.
        ///
        /// "Are you looking for C2C or W2 or full time" is punctuated by the
        /// engine the moment it hears "for", and the options arrive after. A
        /// question mark after a preposition or a conjunction is the engine
        /// hearing a pause, not the speaker finishing.
        ///
        /// Conjunctions, prepositions and determiners only. Pronouns are
        /// deliberately absent: "How would you scale this?" and "Have you done
        /// that?" are finished questions, and treating them as half-spoken
        /// would slow down the ordinary case to guard against a rare one.
        /// </summary>
        private static readonly HashSet<string> NeverEndsSentence = new(StringComparer.OrdinalIgnoreCase)
        {
            "or", "and", "but", "nor", "plus", "versus", "vs",
            "to", "of", "for", "with", "without", "from", "into", "onto",
            "in", "on", "at", "by", "about", "over", "under", "between",
            "the", "a", "an", "my", "our", "your", "their", "its",
            "than", "because", "while", "if", "such", "like", "per",
        };

        /// <summary>
        /// Words that, with no punctuation after them, mean the sentence is
        /// still running. Wider than the list above, because without a full
        /// stop even "do you" or "have they" is plainly mid-air.
        /// </summary>
        private static readonly HashSet<string> DanglingTailWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "is", "are", "was", "were", "be", "been", "being", "am",
            "do", "does", "did", "have", "has", "had",
            "can", "could", "would", "should", "will", "shall", "may", "might", "must",
            "you", "we", "they", "he", "she", "it", "i", "that", "this",
            "any", "some", "more", "most", "very", "really", "so",
            "when", "then", "what", "which", "who", "how",
        };

        /// <summary>The question without a trailing and/or/but/plus, when what comes before it is a finished sentence.</summary>
        private static string StripTrailingJoiningWord(string question)
        {
            string trimmed = (question ?? "").TrimEnd();
            var m = Regex.Match(trimmed, @"^(.*[?.])\s*(\w+)[\s.,;:!?]*$", RegexOptions.Singleline);
            return m.Success && JoiningTails.Contains(m.Groups[2].Value) ? m.Groups[1].Value.TrimEnd() : trimmed;
        }

        /// <summary>Joining words that can trail a finished question while the speaker draws breath.</summary>
        private static readonly HashSet<string> JoiningTails = new(StringComparer.OrdinalIgnoreCase) { "and", "or", "but", "plus" };
        private static readonly HashSet<string> StrandedPrepositions = new(StringComparer.OrdinalIgnoreCase)
            { "for", "about", "with", "to", "from", "on", "in", "of", "at", "by", "into" };

        private static TurnEnding ClassifyTurnEnding(string question)
        {
            if (string.IsNullOrWhiteSpace(question)) return TurnEnding.Unclear;

            string trimmed = question.TrimEnd();
            char last = trimmed[^1];
            bool punctuated = last is '?' or '.' or '!';

            var words = Regex.Matches(trimmed, @"[\p{L}\p{N}']+");
            if (words.Count == 0) return TurnEnding.Unclear;

            string tail = words[^1].Value;

            // Nothing can follow these and still be a finished sentence, so the
            // speaker is mid-air no matter what the engine punctuated.
            if (NeverEndsSentence.Contains(tail))
            {
                // "What language is your preferred? And": a finished question, then a pause on a joining word. Waiting for
                // the rest made the answer 4.5 s late (owner's test, 2026-10-14). It is answered now, and whatever follows
                // the "And" merges into it and the answer is redone (LooksLikeContinuation).
                string before = trimmed.Substring(0, words[^1].Index).TrimEnd();
                if (JoiningTails.Contains(tail) && words.Count >= 4 && before.Length > 0 && before[^1] is '?' or '.')
                    return TurnEnding.Finished;
                // English questions end on a preposition all the time: "What is Kafka used for?", "Who did you work
                // with?", "What was it about?". With the question mark and a question opening, that is a finished
                // question; held as unclear it waited 0.65 s more (speed test, 2026-11-29).
                // Only a "what / who / which / where" question can end on its preposition ("What is it used for?").
                // "Are you looking for?" is the front of "...for C2C or W2?" with a pause in it: answered at once it
                // was charged, then the rest merged in and was charged again (independent review, 2026-11-29).
                if (last == '?' && StrandedPrepositions.Contains(tail) && words.Count >= 3 &&
                    Regex.IsMatch(LastSentence(trimmed), @"^\W*(?:what|who|whom|which|where|whose)\b", RegexOptions.IgnoreCase))
                    return TurnEnding.Finished;
                return punctuated ? TurnEnding.Unclear : TurnEnding.Unfinished;
            }

            // "Can you tell me" is how a request starts, not a request. Answered as
            // soon as it paused, the rest of the question was lost.
            if (AutoTurnRules.IsBareRequestOpener(trimmed) ||
                AutoTurnRules.IsBareQuestionOpener(trimmed))
                return TurnEnding.Unfinished;

            // No full stop yet, and hanging on an auxiliary or a pronoun: still
            // going. Waiting costs nothing, because their next word submits it.
            if (!punctuated && DanglingTailWords.Contains(tail))
                return TurnEnding.Unfinished;

            // Punctuated and landing on a real word: "Tell me about yourself.",
            // "How would you scale this?", "What is a closure?". The ordinary
            // case, and it should feel immediate.
            if (punctuated) return TurnEnding.Finished;

            return TurnEnding.Unclear;
        }

        private static bool IsLikelyCompleteAutomaticQuestion(string question) =>
            AutoTurnRules.IsLikelyCompleteQuestion(question);

        // Push-to-talk: DOWN = start listening, UP = fire AI.
        // Toggle callers (button, in-app Space) call both in sequence.
        private long _listeningStartTicks = 0;
        private bool _preserveAutoCapture;
        private string _autoCaptureConsumedText = "";
        private string _lastRawTranscriptRead = "";
        // The Auto poll's match against the answered part, kept so it does not grow with the interview.
        private readonly AutoTurnRules.UnconsumedTail _unconsumedTail = new();
        private long _lastFinalResultUtcTicks;
        private long _lastPartialResultUtcTicks;

        // True while the user is actively typing in one of the app's own text fields —
        // Space must insert a space character there, not toggle the mic. Checked here
        // (rather than only in a WPF key handler) so the global hook's unconditional
        // Space toggle still respects it regardless of call source.
        // Any editable field of any Replysis window counts, not a list of names: the pay box was missing from the list, so
        // its spaces were swallowed and a pause before one started listening (round 20).
        private bool IsTypingInTextField() =>
            ResumeTextBox.IsKeyboardFocusWithin || AskBox.IsKeyboardFocusWithin ||
            CompanyNameBox.IsKeyboardFocusWithin || JobDescBox.IsKeyboardFocusWithin ||
            GlobalHotkey.IsEditableTextFocus(System.Windows.Input.Keyboard.FocusedElement);

        private void HandleSpaceDown(string source)
        {
            if (source != "BUTTON" && source != "AUTO" && IsTypingInTextField()) return;
            if (_engineUsageLimitReached)
            {
                ShowEngineUsageLimitError();
                return;
            }
            if (_spaceHandling || isProcessing || !isMuted) return;
            // Space or the mic button starting to listen is as real an
            // intent to begin as pressing Start Interview - most often this
            // IS how someone starts, mic first, never having clicked the
            // button. Advance the step first so SetResumePanelCollapsed
            // below has an Interview view to collapse onto, not a hidden one.
            //
            // collapseResumeColumn: false - SetResumePanelCollapsed(true, ...)
            // fires a few lines below because listening is starting, and it
            // animates the SAME ResumeColumn width property. Two BeginAnimation
            // calls on one property race: the second replaces the first
            // mid-flight, using whatever ActualWidth the first had reached by
            // then, which is how "Start Interview" from Setup left a dead gap
            // where the sidebar used to be. Let this call handle everything
            // except that one width, and leave the collapse entirely to
            // SetResumePanelCollapsed's own animation.
            if (_inSetupStep) EnterInterviewStep(animate: true, collapseResumeColumn: false);
            _spaceHandling = true;
            try
            {
                BeginInterviewPresentation();
                _listeningStartTicks = Environment.TickCount64;
                isMuted = false; isListening = true;
                DiaryListeningStarted();
                _audioListeningStartedUtc = DateTime.UtcNow;
                SetResumePanelCollapsed(true, animate: true);
                string latestPath = Path.Combine(AppDataFolder, "latest.txt");
                bool preserveCapture = source == "AUTO" && _preserveAutoCapture;
                _preserveAutoCapture = false;
                if (!preserveCapture)
                {
                _autoCaptureConsumedText = "";
                try { File.Delete(latestPath); } catch { }
                try { File.WriteAllText(latestPath, ""); } catch (Exception ex) { DebugWindow.Log("FILE", $"latest.txt clear failed: {ex.Message}"); }
                try { File.WriteAllText(Path.Combine(AppDataFolder, "reset.flag"), "1"); } catch (Exception ex) { DebugWindow.Log("FILE", $"reset.flag write failed: {ex.Message}"); }
                }
                _justStartedListening = true;
                _listenStartTicks = 0;
                // Auto immediately starts another listening turn after an answer.
                // Keep the completed interviewer question visible while the fresh
                // transcript is still empty; replace it only when new words arrive.
                // Manual mode is an explicit new turn and still clears normally.
                if (source != "AUTO")
                {
                    SetTranscript("");
                    TranscriptHint.Visibility = Visibility.Visible;
                }
                // Manual listening starts a fresh visual turn. Auto modes resume listening
                // immediately after an answer, so keep that answer visible until the next
                // answer actually begins instead of flashing it and clearing it at once.
                //
                // Not while the user is reading an older answer, though. Found in a
                // live run: they had stepped back to the answer that was taken from
                // them, the interviewer started the next question, and the moment
                // listening began the screen went blank underneath them. Going back
                // is worth nothing if the next sentence anybody speaks wipes it.
                if (source != "AUTO" && !BrowsingOlderAnswer)
                {
                    ClearAnswer();
                    if (answerWindow != null) answerWindow.UpdateAnswer("");
                }
                if (source != "AUTO" && answerWindow != null) answerWindow.UpdateQuestion("");
                DeletePauseFlag();
                // Deleting the flag is the real "microphone on" operation; the
                // booleans above only update the app's UI.  A device/engine restart
                // can finish at the same moment as this toggle and recreate the
                // startup pause flag just after the first delete.  That produced a
                // particularly dangerous split state in a live run: the window said
                // LISTENING at 16:42:23, while every engine heartbeat remained
                // paused=True until the user tried Space again a minute later.
                // Re-check briefly after the toggle and remove a late flag, but stop
                // immediately if this listening turn has already ended.
                _ = ConfirmCaptureResumedAsync(_listeningStartTicks);
                DebugWindow.Log("MIC", $"[{source}] UNMUTED — listening");
                _lastMicUseUtc = DateTime.UtcNow;
                // Unmuting is the moment a question becomes possible, so take a
                // shot now rather than waiting for the next tick. This is what
                // lets the muted interval above be long without costing the
                // first question its screenshot.
                _ = PrepareShotAsync();
                // The answer connection is checked at this moment too: whatever it did while nobody was speaking, the next
                // question must not be the thing that finds out it is dead.
                _ = WarmBackendAsync();
                StartListeningMeter();
                if (AutoModeEnabled) ResetAutoTurnDetection();
                UpdateMicUi();
            }
            finally { _spaceHandling = false; }
        }

        private async void HandleSpaceUp(string source)
        {
            // Auto mode latches _autoTurnSubmitting immediately before calling this, so
            // every early return below has to release it. Without that the latch stays
            // set, TrySubmitAutomaticTurn refuses every later turn, and the restart in
            // UpdateTranscript never runs because it waits for listening to stop, which
            // it never does. Auto mode then goes quiet for the rest of the interview
            // with nothing on screen to say why. Releasing it simply lets the detector
            // try again on the next poll. Reachable in practice when a manual Space
            // lands while an automatic turn is being submitted: _spaceHandling is set
            // by the other handler and this call bails.
            void ReleaseAutoLatch() { if (source == "AUTO") _autoTurnSubmitting = false; }

            if (source != "BUTTON" && source != "AUTO" && IsTypingInTextField()) { ReleaseAutoLatch(); return; }
            if (_spaceHandling || isProcessing || _flushing || isMuted) { ReleaseAutoLatch(); return; }

            // GLOBAL fires HandleSpacePress once per discrete toggle press. A sub-200ms hold
            // is an accidental double-fire, not a real utterance, so re-mute and bail.
            // PREVIEW pairs one physical KeyDown with its own KeyUp (a human tap is ~100-160ms),
            // so the floor is not applied there.
            if (source != "PREVIEW")
            {
                long heldMs = Environment.TickCount64 - _listeningStartTicks;
                if (heldMs < 200)
                {
                    DebugWindow.Log("MIC", $"[{source}] Quick space tap ignored ({heldMs}ms) — re-muting");
                    if (source != "AUTO") DiaryListeningStopped("user");
                    StopListeningMeter();
                    isListening = false; WritePauseFlag(); isMuted = true;
                    ReleaseAutoLatch();
                    UpdateMicUi();
                    return;
                }
            }

            // Enter the flush phase IMMEDIATELY. Setting _flushing here (instead of holding
            // _spaceHandling across the async grace window) means a Space press during this
            // window routes straight to InterruptAiAndListen and re-listens in ONE press,
            // instead of being swallowed until the AI happened to start.
            // The clock the user actually experiences starts here, when they
            // stop speaking, not when the request is sent.
            _turnStopwatch = Stopwatch.StartNew();
            // Manual: the press that ends listening. Auto keeps listening between turns, so its own turn ends are not stops.
            if (source != "AUTO") DiaryListeningStopped("user");
            StopListeningMeter();
            isListening = false; isMuted = true; _flushing = true;
            try { _aiCts?.Dispose(); } catch { }
            _aiCts = new System.Threading.CancellationTokenSource();
            var ct = _aiCts.Token;
            DebugWindow.Log("MIC", $"[{source}] MUTED — flushing final transcript");
            _ = Dispatcher.BeginInvoke(new Action(ApplyPendingAudioSourceChange),
                                       System.Windows.Threading.DispatcherPriority.Background);
            UpdateMicUi();

            // Stop capturing NEW audio, but do NOT set pause.flag yet: Speechmatics runs
            // ~max_delay behind live speech, so the tail of the utterance is still in flight.
            // Poll latest.txt for a brief grace window so the complete question lands first.
            string question = "";
            try
            {
                // Speechmatics runs behind live speech, so after the key is
                // released the tail of the sentence is still arriving. This waits
                // for it, and how long it waits is felt directly: every
                // millisecond here happens before the request is even sent, and
                // the model itself answers in about 0.15s. Measured end to end,
                // this wait was the largest single part of the delay between
                // speaking and reading, larger than the model and the network
                // together.
                //
                // Polling four times more often finds the same moment sooner. The
                // cap is unchanged, and the file being read is a few hundred
                // bytes on local disk.
                question = ReadLatestTxtSafe().Trim();
                int stableCount = 0;
                int emptyCount  = 0;
                // When the speech service is behind the voice, the last words are still on their way: keep waiting for
                // them, at most BehindExtraWaitMs longer, instead of sending half a question (see SpeechServiceBehind).
                // Judged as of the press: once listening stops the speech service has nothing new to answer, so
                // its silence after the press is not a sign of being behind. And once it has called the end of the
                // sentence, every word is in and there is nothing to wait for.
                double pressUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
                double listenStartUnix = pressUnix - (Environment.TickCount64 - _listeningStartTicks) / 1000.0;
                var flushClock = Stopwatch.StartNew();
                const long NormalFlushCapMs = 1280;
                bool loggedBehind = false;
                bool Behind()
                {
                    if (flushClock.ElapsedMilliseconds > NormalFlushCapMs + AutoTurnRules.BehindExtraWaitMs) return false;
                    if (AutoTurnRules.SpeechFinalIsLatest(
                            SpeechEndTicks(),
                            Interlocked.Read(ref _lastPartialResultUtcTicks),
                            Interlocked.Read(ref _lastFinalResultUtcTicks), DateTime.MinValue))
                        return false;
                    string lag = "";
                    try { lag = File.ReadAllText(Path.Combine(AppDataFolder, "speech_lag.txt")); } catch { }
                    bool b = AutoTurnRules.SpeechServiceBehind(lag, pressUnix, listenStartUnix);
                    if (b && !loggedBehind)
                    {
                        loggedBehind = true;
                        DebugWindow.Log("MIC", $"Speech service is behind the voice ({lag.Trim()}); waiting for the last words.");
                    }
                    return b;
                }
                for (int i = 0; ; i++)   // the same ~1.28s cap, longer only while behind (by the clock: a 20 ms wait is ~31 ms on Windows)
                {
                    if ((i >= 64 || flushClock.ElapsedMilliseconds >= NormalFlushCapMs) && !Behind()) break;
                    await Task.Delay(20, ct);  // throws if the user interrupted
                    string t = ReadLatestTxtSafe().Trim();
                    if (!string.IsNullOrWhiteSpace(t) && !string.Equals(t, question, StringComparison.Ordinal))
                    {
                        question = t;
                        stableCount = 0;
                        emptyCount  = 0;
                    }
                    else if (!string.IsNullOrWhiteSpace(question))
                    {
                        // Text has stopped growing: the utterance has landed.
                        //
                        // Unless it plainly has not. A question ending on "or",
                        // "to" or "you" with no full stop is a sentence still in
                        // the air, and pressing Space is not proof it finished —
                        // people press it the moment they stop talking, and
                        // often a beat before.
                        //
                        // Every listening mode reads a sentence the same way
                        // now. Auto had this and Press Space did not, so the
                        // mode most people use was the one that cut them off:
                        // "do you know coding or coding language? You" went to
                        // the model exactly like that, and came back an answer
                        // to nothing.
                        //
                        // Waiting is bounded and costs nothing when they really
                        // had finished, because a finished sentence does not
                        // reach this branch at all.
                        stableCount++;
                        int stableNeeded = AutoTurnRules.FlushStableChecks(
                            AutoTurnRules.SpeechFinalIsLatest(
                                SpeechEndTicks(),
                                Interlocked.Read(ref _lastPartialResultUtcTicks),
                                Interlocked.Read(ref _lastFinalResultUtcTicks), DateTime.MinValue),
                            ClassifyTurnEnding(PromptBuilder.NormalizeInterviewerQuestion(question))
                                == TurnEnding.Unfinished);   // 800ms, 100ms, or a single look

                        if (stableCount >= stableNeeded && Behind()) continue;   // the words are not all here yet
                        if (stableCount >= stableNeeded)
                        {
                            if (stableNeeded > 5)
                                DebugWindow.Log("MIC",
                                    "Question looked unfinished; waited for the rest before sending.");
                            break;
                        }
                    }
                    else
                    {
                        // Nothing has been transcribed at all. Waiting out the
                        // full cap for a sentence that was never spoken cost more
                        // than a second before the app could even say it had
                        // heard nothing, which is the case where the delay is
                        // most obvious because there is no answer at the end of
                        // it either.
                        emptyCount++;
                        if (emptyCount >= 20 && !Behind()) break;   // 400ms of silence, unless the words are still coming
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // User pressed Space during the flush: a fresh listening session already
                // took over in InterruptAiAndListen. Leave that state alone.
                DebugWindow.Log("MIC", $"[{source}] flush interrupted — re-listening");
                return;
            }
            catch (Exception ex) { DebugWindow.Log("MIC", $"HandleSpaceUp flush error: {ex.Message}"); }
            finally { _flushing = false; }

            // A tail joins the question it belongs to. The transcript was cleared
            // when listening restarted, so what arrived here is only "and full
            // time"; sent alone it would be answered as if that were the whole
            // question, which is how it read on screen before this existed.
            // The flushed transcript can still open with the question already
            // answered; send only what follows it.
            if (source == "AUTO" && string.IsNullOrWhiteSpace(_autoContinuationPrefix) &&
                !string.IsNullOrWhiteSpace(question) &&
                DateTime.UtcNow - _lastAutoSubmitUtc < TimeSpan.FromSeconds(45))
            {
                string rest = AutoTurnRules.StripAnsweredPrefix(question, _previousAutoSubmittedQuestion);
                if (!string.IsNullOrWhiteSpace(rest)) question = rest;
            }

            if (source == "AUTO" && !string.IsNullOrWhiteSpace(_autoContinuationPrefix))
            {
                if (!string.IsNullOrWhiteSpace(question))
                    question = MergeContinuation(_autoContinuationPrefix, question);
                _autoContinuationPrefix = "";
            }

            if (!string.IsNullOrWhiteSpace(question))
                SetTranscript(question);

            // Remember what is actually being sent, not the shorter text the
            // submission was decided on. Recognition often finishes the sentence
            // during the flush ("Can you tell me about the restful" becomes "...the
            // restful services you have built?"), and a late copy of that tail was
            // then compared against the short version, did not match, and was
            // answered a second time as a new question.
            if (source == "AUTO" && !string.IsNullOrWhiteSpace(question))
            {
                _lastAutoSubmittedQuestion = PromptBuilder.NormalizeInterviewerQuestion(question);
                // The voice that asked a real question is the interviewer's. A greeting or small talk teaches nothing: the
                // candidate picking up the phone with "Hello?" is not the interviewer.
                string asked = _lastAutoSubmittedQuestion;
                if (!PromptBuilder.IsGreeting(asked) && !PromptBuilder.IsSmallTalk(asked) &&
                    !PromptBuilder.TryGetClosingResponse(asked, out _) && !PromptBuilder.TryGetHoldResponse(asked, out _))
                    _voiceSplit.Answered(_lastTurnVoice);
            }
            // Preserve audio arriving while an answer streams, in every
            // capture mode. This used to be system-only, out of concern that
            // Practice mode's open microphone would pick up the candidate
            // reading the answer aloud and misfire it as the next question -
            // but that exact case already has its own guard a few turns
            // later (see IsReadingOurAnswerBack, applied here whenever
            // CaptureMode() != "system"), so restricting capture itself was
            // redundant caution that just cost Practice mode every word said
            // while an answer was streaming. The next Auto turn strips the
            // answered prefix from this transcript either way.
            _preserveAutoCapture = source == "AUTO";
            _setAsideUtc = DateTime.MinValue;
            if (_preserveAutoCapture)
            {
                // Snapshot the full cumulative transcript, not the normalized
                // question. Later reads expose only speech added after this.
                _autoCaptureConsumedText = _lastRawTranscriptRead;
            }
            if (!_preserveAutoCapture) WritePauseFlag();
            _waitedForWordsMs = _turnStopwatch?.ElapsedMilliseconds ?? 0;
            DebugWindow.Log("MIC", $"[{source}] firing AI ({question.Length} chars)");
#if DEBUG
            if (_autoTestHarness) DebugWindow.Log("AUTOTEST", $"sent ({(PromptBuilder.DetailedAnswers ? "detailed" : "short")}): {question}");
#endif

            if (string.IsNullOrWhiteSpace(question))
            {
                DropEarlyAsk("nothing to send");
                // Empty because they said nothing is normal and needs no comment.
                // Empty because the speech service never started is not, and it
                // looked identical: press Space, speak, get nothing, with the
                // only clue in a debug window nobody has open.
                if (!_engineOnline)
                {
                    var wait = UserSession.SpeechmaticsRetryAfterUtc - DateTime.UtcNow;
                    AiAnswerBox.Text = wait > TimeSpan.Zero
                        ? $"Speech is still starting up. It should be listening again in about "
                          + (wait.TotalMinutes >= 1
                             ? $"{(int)Math.Ceiling(wait.TotalMinutes)} minute" + (wait.TotalMinutes >= 2 ? "s" : "")
                             : $"{Math.Max(1, (int)wait.TotalSeconds)} seconds")
                          + ". Nothing you said was lost, because nothing was being heard yet."
                        : "Speech has not connected yet, so nothing was heard. It is retrying on its own.";
                    if (answerWindow != null) answerWindow.UpdateAnswer(AiAnswerBox.Text);
                }
                UpdateMicUi();   // nothing said — plain mute
                return;
            }

            try { await AskAiAsync(question, ct); }
            catch (Exception ex) { DebugWindow.Log("MIC", $"HandleSpaceUp ask error: {ex.Message}"); }
            // Used by the answer if it matched; anything still here was not (a canned reply, for instance).
            DropEarlyAsk("not used by this answer");
        }

        // Space is a single always-responsive toggle. Whatever state we're in, one
        // press does the obvious next thing instantly:
        //   ANSWERING  -> cancel the answer and start listening again (interrupt anytime)
        //   MUTED/IDLE -> start listening
        //   LISTENING  -> stop and fire the AI
        private void HandleSpacePress(string source)
        {
            if (source == "PHONE") _diaryPhonePressUtc = DateTime.UtcNow;   // so the answer it asks for is counted as "phone"
            // A space typed into one of the app's own fields is text. The Auto branches below used to run first and
            // resumed a paused Auto or answered from it while the candidate was typing.
            if (source == "GLOBAL" && IsTypingInTextField()) return;
            // Auto owns the listening lifecycle. Global Space presses in an Auto mode used
            // to cancel the active answer and launch many tiny requests, exhausting Groq and
            // forcing a slow fallback. Manual Space behavior is unchanged in Manual mode.
            if (AutoModeEnabled && source != "AUTO" && _autoPausedForIdle)
            {
                _autoPausedForIdle = false;
                DebugWindow.Log("MODE", $"Auto resumed by {source}.");
                StartAutoListeningIfReady();
                return;
            }
            if (AutoModeEnabled && source != "AUTO" && TryAnswerNowInAuto(source))
                return;
            if (AutoModeEnabled && source != "AUTO")
            {
                ShowListeningModeNotice("Auto is on");
                DebugWindow.Log("MODE", $"Ignored {source} Space while {_listeningMode} controls the turn.");
                return;
            }

            // Answering OR flushing the final transcript -> one press cancels and re-listens.
            if (isProcessing || _flushing) { InterruptAiAndListen(source); return; }
            if (isMuted)      HandleSpaceDown(source);
            else              HandleSpaceUp(source);
        }

        private static string LastSentence(string text)
        {
            string[] s = Regex.Split((text ?? "").Trim(), @"(?<=[?.!])\s+");
            return s.Length == 0 ? "" : s[^1];
        }

        private DateTime _lastAnswerNowUtc = DateTime.MinValue;

        /// <summary>
        /// Space (or the mic) while Auto is listening means "answer what you heard,
        /// now". The owner asked for it as the second way to get an answer when
        /// Auto has not decided a question is finished. Only while listening with
        /// words on screen, never while an answer is streaming, and at most once a
        /// second: Space presses used to cancel answers and fire many tiny requests
        /// in Auto, which is why Space was switched off here in the first place.
        /// </summary>
        private bool TryAnswerNowInAuto(string source)
        {
            if (!isListening || isProcessing || _flushing || _autoTurnSubmitting) return false;
            if (source != "BUTTON" && source != "PHONE" && IsTypingInTextField()) return false;
            if (DateTime.UtcNow - _lastAnswerNowUtc < TimeSpan.FromSeconds(1)) return true;

            string heard = (ReadLatestTxtSafe() ?? "").Trim();
            if (DateTime.UtcNow - _lastAutoSubmitUtc < TimeSpan.FromSeconds(45))
                heard = AutoTurnRules.StripAnsweredPrefix(heard, _lastAutoSubmittedQuestion);

            // No question in what is on screen, but one may have been set aside a
            // moment ago. Space means "answer the question", so look there too.
            if (!AutoTurnRules.IsLikelyCompleteQuestion(PromptBuilder.NormalizeInterviewerQuestion(heard)) &&
                DateTime.UtcNow - _setAsideUtc < TimeSpan.FromSeconds(30))
            {
                string saved = _autoCaptureConsumedText;
                _autoCaptureConsumedText = _consumedBeforeSetAside;
                string withSetAside = (ReadLatestTxtSafe() ?? "").Trim();
                if (AutoTurnRules.IsLikelyCompleteQuestion(PromptBuilder.NormalizeInterviewerQuestion(withSetAside)))
                {
                    heard = withSetAside;
                    DebugWindow.Log("AUTO", "Space: the question was in words set aside a moment ago; using them.");
                }
                else
                {
                    _autoCaptureConsumedText = saved;
                }
            }
            _setAsideUtc = DateTime.MinValue;
            if (string.IsNullOrWhiteSpace(PromptBuilder.NormalizeInterviewerQuestion(heard)))
            {
                ShowListeningModeNotice("Nothing heard yet");
                return true;
            }

            _lastAnswerNowUtc = DateTime.UtcNow;
            _autoTurnSubmitting = true;
            _previousAutoSubmittedQuestion = _lastAutoSubmittedQuestion;
            _autoContinuationPrefix = "";
            _lastAutoSubmittedFragment = "";
            _lastAutoSubmittedQuestion = PromptBuilder.NormalizeInterviewerQuestion(heard);
            _lastAutoSubmitUtc = DateTime.UtcNow;
            _continuationChainStartedUtc = DateTime.UtcNow;
            _continuationCount = 0;
            DebugWindow.Log("AUTO", $"{source} pressed: answering what was heard now ({heard.Length} chars).");
            HandleSpaceUp("AUTO");
            return true;
        }

        // Cancel an in-flight answer (or the transcript-flush window) and immediately begin
        // a fresh listening session, so the user is never "stuck" waiting before they can
        // ask the next thing. This is what makes unmute feel instant, every time.
        private void InterruptAiAndListen(string source)
        {
            if (source != "BUTTON" && source != "PHONE" && IsTypingInTextField()) return;
            DebugWindow.Log("MIC", $"[{source}] interrupt — cancelling, back to listening");
            try { _aiCts?.Cancel(); } catch { }
            _aiCts = null; // The cancelled task no longer owns the display.
            isProcessing = false;
            _isScreenAnalyzing = false;
            _flushing = false;
            thinkingTimer?.Stop();
            ThinkingPanel.Visibility = Visibility.Collapsed;
            // isMuted is already true during processing/flushing, so this starts listening cleanly.
            HandleSpaceDown(source);
        }

        private void MicBtn_Click(object sender, RoutedEventArgs e)
        {
            ActivityDiary.Track("button_clicked", ("id", "mic"));
            HandleSpacePress("BUTTON");
        }

        // ══════════════════════════════════════════════════════════════════════
        // AI requests route through the secured backend, where credits are deducted.
        // ══════════════════════════════════════════════════════════════════════
        private async Task AskAiAsync(string? customQuestion = null,
                                      System.Threading.CancellationToken externalCt = default,
                                      string diarySource = "voice")
        {
            if (isProcessing) return;
            isProcessing = true; // guard: set before any await so no second call can sneak through
            CancelPreparedUpload();

            // Reuse the caller's cancellation token when the voice flow already owns one
            // (so a single _aiCts.Cancel() interrupts flush + answer together); otherwise
            // (e.g. the typed AskBox path) create a fresh source for this answer.
            System.Threading.CancellationToken aiCt;
            if (externalCt.CanBeCanceled)
            {
                aiCt = externalCt;
            }
            else
            {
                try { _aiCts?.Dispose(); } catch { }
                _aiCts = new System.Threading.CancellationTokenSource();
                aiCt = _aiCts.Token;
            }

            // Outer try/catch wraps the ENTIRE method body — including setup awaits —
            // so no exception can ever escape this Task unobserved.
            var requestOwner = _aiCts;
            string q = "";
            var streamedAnswer = new StringBuilder();
            try
            {
                string rawQuestion = string.IsNullOrWhiteSpace(customQuestion)
                    ? _transcriptTarget.Trim()
                    : customQuestion.Trim();
                q = PromptBuilder.NormalizeInterviewerQuestion(rawQuestion);
                if (string.IsNullOrWhiteSpace(q)) { isProcessing = false; UpdateMicUi(); return; }
                bool isLocalReply = PromptBuilder.IsGreeting(q) || PromptBuilder.IsSmallTalk(q) ||
                                    PromptBuilder.TryGetClosingResponse(q, out _) || PromptBuilder.TryGetHoldResponse(q, out _);
                bool allowClosingQuestion = PromptBuilder.IsCandidateQuestionInvitation(q);
                if (!string.Equals(rawQuestion, q, StringComparison.Ordinal))
                    DebugWindow.Log("AI", $"Ignored opening transcript filler: {rawQuestion.Length - q.Length} chars");
                var answerTimer = System.Diagnostics.Stopwatch.StartNew();
                // The diary's clock: from the press that ended listening on a spoken turn, from here otherwise.
                Stopwatch? diaryClock = externalCt.CanBeCanceled ? _turnStopwatch : null;
                long diaryFirstMs = 0;
                if (diarySource == "voice" && DateTime.UtcNow - _diaryPhonePressUtc < TimeSpan.FromSeconds(8))
                {
                    diarySource = "phone";
                    _diaryPhonePressUtc = DateTime.MinValue;
                }

                await UserSession.FreshEnoughForAnswerAsync(capMs: 3000);
                aiCt.ThrowIfCancellationRequested();

                // Someone who just bought answers on the website still shows none here until the five minute refresh, and was
                // told so on every question. Only an empty balance waits for this, so no answer is slowed.
                // Capped: the fetch refreshes the token and asks two endpoints, with nothing on screen while it runs.
                if (OutOfAnswersHere()) await Task.WhenAny(FetchAndDisplayCreditsAsync(force: true), Task.Delay(3000));
                aiCt.ThrowIfCancellationRequested();

                // Block once credits have been fetched and confirmed exhausted.
                // _creditsFetched prevents false-blocking before the first backend response.
                // Bought minutes pay for live answers, so they also let the question go: a customer bought 45 minutes and
                // was told "You have 0 answers left" for every question (2026-10-21). The server decides the charge.
                if (OutOfAnswersHere())
                {
                    // This fires the instant a user asks a question, so it used to
                    // put a Windows dialog on screen in the middle of a live,
                    // possibly shared, interview. Shown in-app instead.
                    // The free trial's end gets the same banner as F8, with Upgrade now: it shows once, and this repeats.
                    if (OnFreeTrial()) ShowProblemOnce(ListeningProblems.Kind.NoCredits, speechProblem: false);
                    else
                    {
                        // A customer out of answers is not an app error: reported as "nocredits", which never counts towards
                        // the outage email. As the banner's own title it did, once for every Space press.
                        ReportProblem("answer", PlanFacts.AnswerProblemKind(true, ""), "Out of answers before asking");
                        ShowInAppAlert(
                            $"You have {PlanFacts.AnswersLabel(UserSession.Credits)} left",
                            "Open the answers badge at the top to add more. Your session stays open.",
                            report: false);
                    }
                    isProcessing = false;
                    UpdateMicUi();
                    return;
                }

                thinkingStep = 0;
                _answerIsBehavioral = PromptBuilder.IsBehavioral(q);
                StarBadge.Visibility = _answerIsBehavioral ? Visibility.Visible : Visibility.Collapsed;
                ThinkingPanel.Visibility = Visibility.Visible;
                thinkingTimer?.Start();
                UpdateMicUi();

                // The answer panel shows ONLY the current answer. The question already
                // appears in the Interviewer transcript, so we don't repeat a "Q:" label
                // here, and each new question replaces the previous answer instead of
                // stacking old ones underneath.
                if (!BrowsingOlderAnswer)
                {
                    ClearAnswer();
                    if (answerWindow != null) { answerWindow.UpdateAnswer(""); answerWindow.UpdateQuestion(q); }
                }

                int tokenCount = 0;

                // A request that hangs held Auto for up to 90 s (the client's own limit) with Space refused. Nobody in an
                // interview is helped by a first word later than this.
                using var firstWord = CancellationTokenSource.CreateLinkedTokenSource(aiCt);
                firstWord.CancelAfter(FirstWordTimeout);

                // The server performs provider recovery within one charge. Do not
                // submit another billable POST: refunds are best-effort and the
                // endpoint has no verified idempotency contract.
                    await foreach (var token in StreamFromBackend(q, ResumeTextBox.Text, firstWord.Token))
                    {
                        aiCt.ThrowIfCancellationRequested();
                        streamedAnswer.Append(token); tokenCount++;
                        if (tokenCount == 1)
                        {
                            firstWord.CancelAfter(Timeout.InfiniteTimeSpan);
                            thinkingTimer?.Stop();
                            ThinkingPanel.Visibility = Visibility.Collapsed;
                            long total = _turnStopwatch?.ElapsedMilliseconds ?? 0;
                            long model = answerTimer.ElapsedMilliseconds;
                            diaryFirstMs = diaryClock?.ElapsedMilliseconds ?? model;
                            if (isLocalReply)
                                DebugWindow.Log("SPEED", $"Local canned reply in {total}ms; no backend/model request.");
                            else
                                DebugWindow.Log("SPEED",
                                    $"answer submission -> first word: {total}ms  " +
                                    $"(waiting for transcript {_waitedForWordsMs}ms, " +
                                    $"request path {model}ms)");
                        }
                        // Paint the first token immediately. After that, repaint every two
                        // tokens (or on a newline) to keep the stream smooth without
                        // thrashing the UI thread.
                        if ((tokenCount == 1 || tokenCount % 2 == 0 || token.Contains('\n'))
                            && !BrowsingOlderAnswer)
                        {
                            string soFar = CleanAiOutput(streamedAnswer.ToString(), allowClosingQuestion);
                            ShowAnswer(soFar, scrollToEnd: true);
                            if (answerWindow != null) answerWindow.UpdateAnswer(soFar);
                        }
                    }

                aiCt.ThrowIfCancellationRequested();
                string final = CleanAiOutput(streamedAnswer.ToString(), allowClosingQuestion);
                if (!HasUsableAiAnswer(final))
                    throw new BackendRequestException("No answer was returned. Please try again.");
                // Kept whatever happens next, so it can be returned to. Whether it
                // also goes on screen is the history's decision, not this code's:
                // someone reading an older answer keeps reading it.
                bool showNow = _answers.Append(q, final);
                if (showNow)
                {
                    ShowAnswer(final, scrollToEnd: false);
                    AiAnswerBox.ScrollToHome();   // land at the top so the answer reads from the start
                    if (answerWindow != null) { answerWindow.UpdateAnswer(final); answerWindow.UpdateQuestion(q); }
                }
                else
                {
                    DebugWindow.Log("HISTORY",
                        $"Answer {_answers.Count} kept without taking the screen: the user is reading {_answers.Position}");
                }
                UpdateHistoryNav();
                PromptBuilder.AddToHistory(q, final);
                AppendToSessionLog(q, final);
                DiaryAnswerShown(diarySource, diaryFirstMs, diaryClock?.ElapsedMilliseconds ?? answerTimer.ElapsedMilliseconds, final);
                DebugWindow.Log("AI", $"Done — {tokenCount} tokens");
#if DEBUG
                if (_autoTestHarness)
                    DebugWindow.Log("AUTOTEST", $"answer ({AiAnswerBox.Text.Length} chars, " +
                        $"{Regex.Matches(AiAnswerBox.Text, @"[\p{L}\p{N}']+").Count} words): " +
                        AiAnswerBox.Text.Replace("\r", " ").Replace("\n", " / "));
                // Handles that stay after a forced cleanup are a leak; ones that drop were just
                // waiting to be collected.
                if (_autoTestHarness)
                {
                    int handlesNow;
                    using (var me = Process.GetCurrentProcess()) handlesNow = me.HandleCount;
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(3000);
                        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                        using var me2 = Process.GetCurrentProcess();
                        DebugWindow.Log("AUTOTEST", $"handles {handlesNow} -> {me2.HandleCount} after a forced cleanup");
                    });
                }
#endif

                // Refresh credits display after AI call
                _ = FetchAndDisplayCreditsAsync().ContinueWith(t => {
                    if (t.IsFaulted) DebugWindow.Log("CREDITS_ERR", t.Exception?.GetBaseException().Message ?? "unknown");
                }, TaskScheduler.Default);
            }
            catch (OperationCanceledException) when (aiCt.IsCancellationRequested)
            {
                // User pressed Space to interrupt this answer — a fresh listening session
                // has already taken over. Stay silent: no error text, no partial dump.
                DebugWindow.Log("AI", "Answer interrupted by user.");
            }
            catch (BackendRequestException ex)
            {
                if (aiCt.IsCancellationRequested || !ReferenceEquals(_aiCts, requestOwner)) return;
                DebugWindow.Log("AI_ERR", ex.Message);
                ReportProblem("answer", PlanFacts.AnswerProblemKind(ex.NoAnswersLeft, ClientErrorReporter.Slug(ex.Message)), ex.Message);
                // Most out of answers replies come inside the stream (the charge runs there), and only the 402 path ever
                // showed the trial's Upgrade banner. Either way the trial's end now gets it.
                if (ex.NoAnswersLeft && OnFreeTrial()) ShowProblemOnce(ListeningProblems.Kind.NoCredits, speechProblem: false);
                string partial = CleanAiOutput(streamedAnswer.ToString());
                AiAnswerBox.Text = string.IsNullOrWhiteSpace(partial)
                    ? ex.Message
                    : $"{partial}\n\n{ex.Message}";
                if (answerWindow != null)
                    answerWindow.UpdateAnswer(AiAnswerBox.Text);
                _ = FetchAndDisplayCreditsAsync();
            }
            catch (Exception ex)
            {
                if (aiCt.IsCancellationRequested || !ReferenceEquals(_aiCts, requestOwner)) return;
                // Cancelled without anyone pressing anything: the first word limit ran out. Named, so the log and the
                // admin panel say "no first word in 20 s" rather than a bare TaskCanceledException.
                bool firstWordTimedOut = ex is OperationCanceledException && streamedAnswer.Length == 0;
                if (firstWordTimedOut)
                    DebugWindow.Log("AI_ERR", $"No first word within {FirstWordTimeout.TotalSeconds:0} s; the request was stopped.");
                // The type and the inner exception, not just the message. A
                // message alone cannot distinguish a dropped socket from a
                // rejected payload from a bug in our own capture path, and those
                // need completely different fixes. Several failures have already
                // been diagnosed twice over because this line threw away the one
                // fact that identified them.
                DebugWindow.Log("AI_ERR",
                    $"{ex.GetType().Name}: {ex.Message}" +
                    (ex.InnerException is null ? "" : $"  <- {ex.InnerException.GetType().Name}: {ex.InnerException.Message}"));

                string partial = CleanAiOutput(streamedAnswer.ToString());

                // "Connection interrupted" used to cover every failure that was not
                // a BackendRequestException, including the ones that say exactly
                // what went wrong and what to do: out of credits, signed out,
                // asking too fast. Telling someone their connection dropped when
                // their credits ran out sends them to check their wifi.
                string failure = ex is InvalidOperationException && !string.IsNullOrWhiteSpace(ex.Message)
                    ? ex.Message
                    : AnswerDidNotGoThrough;
                ReportProblem("answer", firstWordTimedOut ? "answer-first-word-timeout" : "answer-failed-" + ex.GetType().Name,
                              $"{ex.GetType().Name}: {ex.Message}" + (ex.InnerException is null ? "" : $" <- {ex.InnerException.GetType().Name}"));
                AiAnswerBox.Text = string.IsNullOrWhiteSpace(partial)
                    ? failure
                    : $"{partial}\n\n{failure}";
                if (answerWindow != null)
                    answerWindow.UpdateAnswer(string.IsNullOrWhiteSpace(partial)
                        ? failure
                        : $"{partial}\n\n{failure}");
            }
            finally
            {
                // Only tear down the thinking UI if THIS answer is still the active one.
                // If the user already interrupted and started a new listening session,
                // leave that state alone so we don't stomp the live mic UI.
                if (ReferenceEquals(_aiCts, requestOwner))
                {
                    if (!isListening) StopThinkingUi();
                    else
                    {
                        // Keeps the mic state, but the thinking panel and pill must still end, or a request that
                        // failed before its first word showed Thinking until the next answer.
                        thinkingTimer?.Stop();
                        ThinkingPanel.Visibility = Visibility.Collapsed;
                        isProcessing = false;
                        UpdateMicUi();
                    }
                }
            }
        }

        /// <summary>
        /// Captures the screen with our own windows kept out of the picture,
        /// returning null if the capture fails.
        ///
        /// Shared by the Analyze hotkey and by questions that turn out to be
        /// about the screen, so both get the same instant, blink-free capture.
        /// </summary>
        // ══════════════════════════════════════════════════════════════════════
        // SCREENSHOT TAKEN BEFORE IT IS ASKED FOR
        //
        // Everything between the question ending and the answer starting is time
        // the candidate spends silent, and capturing the screen sits right in the
        // middle of it: hide our own windows, wait for the frame, grab the pixels,
        // downscale them, encode a PNG, then encode a second one to compare sizes.
        // None of that depends on the question.
        //
        // In Watch Screen mode every question is a screen question, so it can all
        // happen beforehand and be waiting. The measured cost of the capture then
        // leaves the path entirely and what is left is the upload and the model,
        // which answered in 0.72s when timed directly.
        //
        // Deliberately only in Watch Screen mode. Grabbing the screen on a timer
        // when the user has not asked for that is not a performance decision, and
        // it is not one to make quietly on their behalf.
        // ══════════════════════════════════════════════════════════════════════
        private static readonly TimeSpan PreparedShotInterval = TimeSpan.FromSeconds(2);

        // How stale a prepared shot may be and still be used.
        //
        // This was 1.5s while shots are taken every 2s, so for the last half
        // second of every cycle the prepared shot had already expired. A question
        // asked in that window - about a quarter of them - skipped it entirely:
        // the screen was captured again while the candidate waited, and the full
        // image went up inside the request instead of the id already on the
        // server. The comment here argued for four seconds ("four seconds of it
        // is the same screen") and the number never matched it.
        //
        // 2.5s is one interval plus the time a capture takes, so the shot from the
        // most recent tick is always usable. Past that it is still captured fresh,
        // because being fast about the wrong screen is worse than being slow about
        // the right one.
        private static readonly TimeSpan PreparedShotMaxAge = TimeSpan.FromMilliseconds(2_500);

        private DispatcherTimer? _preparedShotTimer;
        private byte[]? _preparedShot;
        private long _screenSessionGeneration;

        private void ResetScreenSession()
        {
            _screenSessionGeneration++;
            _preparedShot = null;
            _preparedShotUtc = DateTime.MinValue;
            _preparedShotId = "";
            _preparedShotIdUtc = DateTime.MinValue;
            _preparedWords = "";
            _recentShotIds.Clear();
            _uploadedCaptureSerial = _captureSerial;
            _uploadedFineSignature = "";
            _uploadedShotFingerprint = "";
            _lastKeptSignature = "";
            _rescanQuestion = "";
            _rescanArmedUtc = DateTime.MinValue;
            _screenFollowUpsLeft = 0;
            ScreenAnalyzer.ClearContext();
        }
        private DateTime _preparedShotUtc = DateTime.MinValue;
        private volatile bool _preparingShot;

        // Keeps a picture sent ahead from clogging a slow connection. See UplinkGovernor.
        private readonly UplinkGovernor _uplink = new();
        private System.Net.NetworkInformation.NetworkAddressChangedEventHandler? _networkChangedHandler;
        private Microsoft.Win32.PowerModeChangedEventHandler? _powerHandler;

        /// <summary>
        /// What the app does when the computer wakes: wait a moment for the network adapter, then reconnect speech at once instead
        /// of waiting for the dead connection to time out. A method of its own so a test can run it without sleeping the computer.
        /// </summary>
        // Set on wake: the socket did not survive the sleep, whatever _engineOnline still says, so waiting six seconds for the
        // engine to close it politely is six seconds nothing is heard.
        private volatile bool _engineConnectionIsDead;

        private async Task ReconnectAfterWakeAsync(int waitMs)
        {
            await Task.Delay(waitMs);
            if (_windowClosed) return;
            DebugWindow.Log("ENGINE", "The computer woke up; reconnecting speech now instead of waiting for the old connection to time out.");
            _nextEngineRestartUtc = DateTime.MinValue;
            _engineConnectionIsDead = true;
            _globalHotkey?.Reinstall();
            StartSpeechmaticsEngine();
            _uplink.Reset();
            ApplyLineSpeedToCaptures();
        }
        private CancellationTokenSource? _preparedUploadCts;
        private volatile bool _preparedUploadDroppedForQuestion;

        /// <summary>
        /// A question is about to be sent: stop any screenshot still going up, so the question has the
        /// connection to itself. On a slow connection a half-sent 500 KB picture otherwise sits in front of it.
        /// </summary>
        private void CancelPreparedUpload()
        {
            try
            {
                var cts = _preparedUploadCts;
                if (cts == null) return;
                _preparedUploadDroppedForQuestion = true;
                cts.Cancel();
            }
            catch (ObjectDisposedException) { }
        }

        // How recently the microphone must have been used for screen preparation
        // to be worth doing. Long enough to cover a gap between questions, short
        // enough that an app left open all afternoon captures nothing.
        private static readonly TimeSpan PrepareShotsAfterMicWithin = TimeSpan.FromMinutes(5);

        /// <summary>
        /// How long to leave between prepared shots while the microphone is
        /// MUTED, as opposed to the two seconds used while listening.
        ///
        /// Measured from a real session: the app captured and encoded a ~500 KB
        /// screenshot every two seconds for the whole time the user sat muted,
        /// because the only guard was "the mic was used within five minutes" -
        /// one press of Space bought five minutes of capturing whatever was on
        /// the screen. That is ~150 captures, several hundred milliseconds of
        /// CPU each, for a question nobody can be asking while muted.
        ///
        /// Not zero, because a shot must be reasonably fresh the moment they
        /// unmute. Fifteen seconds bounds how stale it can be, and unmuting
        /// prepares one immediately anyway.
        /// </summary>
        private static readonly TimeSpan PreparedShotIntervalWhileMuted = TimeSpan.FromSeconds(15);

        private DateTime _lastMicUseUtc = DateTime.MinValue;
        private bool _warnedNoCloak;

        // Whether this machine can hide the app from a capture. Null until asked.
        private bool? _canHideFromCapture;

        // How many more questions may be treated as follow-ups about the screen
        // without saying so. Three covers the run that actually happens after
        // "solve this" — the complexity, the edge case, the alternative — and
        // stops a conversation that has moved on from still being answered with
        // a photograph of a code editor.
        private const int ScreenFollowUpBudget = 3;
        private int _screenFollowUpsLeft;

        // The commit and source hash the running engine was built from, as it
        // reported them on startup. "unknown" means it has not spoken yet.
        private string _engineBuildId = "unknown";

        private void StartPreparedShots()
        {
            // A saved preference is not consent to capture outside an active
            // interview. This also prevents startup, Setup and Past Sessions
            // from ever arming the timer.
            if (!_watchScreenMode || !(_interviewStarted || TestPreparesShots) || _inSetupStep ||
                SessionsPanelHost?.Visibility == Visibility.Visible)
            {
                DebugWindow.Log("SCREEN", _watchScreenMode
                    ? "Not watching the screen yet: no interview is running."
                    : "Watching the screen is off in Settings; F8 reads the screen when pressed.");
                return;
            }

            DebugWindow.Log("SCREEN", "Watching the screen during this interview, so screen questions and F8 start from a read already done.");
            if (_preparedShotTimer == null)
            {
                _preparedShotTimer = new DispatcherTimer { Interval = PreparedShotInterval };
                _preparedShotTimer.Tick += (_, _) => _ = PrepareShotAsync();
            }
            _preparedShotTimer.Start();
            _ = PrepareShotAsync();   // one straight away, so the first question benefits
        }

        // Why the screen is not being read ahead right now, logged only when it changes so a tick every two seconds
        // costs no log lines. Without it a reader that never ran looked exactly like one that was never started.
        private string _preparedSkipReason = "";

        // Developer builds only (REPLYSIS_PREPARE_SHOTS=1): the screen speed test reads the screen ahead without the
        // microphone and without listening, so nothing is heard, answered or played. Always false in a customer build.
#if DEBUG
        private static readonly bool TestPreparesShots = Environment.GetEnvironmentVariable("REPLYSIS_PREPARE_SHOTS") == "1";

        private void StartTestF8Listener()
        {
            var signal = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, @"Local\ReplysisTestF8");
            new System.Threading.Thread(() =>
            {
                while (!_windowClosed)
                {
                    if (!signal.WaitOne(500)) continue;
                    _ = Dispatcher.InvokeAsync(async () =>
                    {
                        DebugWindow.Log("SCREEN", "Test: F8 pressed by the screen speed test.");
                        try { await HandleScreenAnalysisAsync(); }
                        catch (Exception ex) { DebugWindow.Log("SCREEN_ERR", ex.Message); StopThinkingUi(); }
                    });
                }
                signal.Dispose();
            }) { IsBackground = true, Name = "TestF8" }.Start();
        }
#else
        private const bool TestPreparesShots = false;
#endif
        private void NotePreparedSkip(string why)
        {
            if (why == _preparedSkipReason) return;
            _preparedSkipReason = why;
            DebugWindow.Log("SCREEN", why.Length == 0 ? "Reading the screen ahead." : "Not reading the screen ahead: " + why + ".");
        }

        private void StopPreparedShots()
        {
            _preparedShotTimer?.Stop();
            ResetScreenSession();
        }

        private async Task PrepareShotAsync()
        {
            // Never while an answer is being produced: the capture would fight the
            // request for the network, and cloaking our own windows mid-answer is
            // visible to the user.
            if (_windowClosed || !_watchScreenMode || !(_interviewStarted || TestPreparesShots) || _inSetupStep ||
                SessionsPanelHost?.Visibility == Visibility.Visible) { NotePreparedSkip("no interview on screen"); return; }
            if (_preparingShot || isProcessing || _isScreenAnalyzing) return;   // busy for a moment; the next tick tries again

            // A picture goes ahead only on a line that has shown it can carry one in good time: a picture that takes ten
            // seconds to send is not "ahead" of anything and holds up everything behind it. A small test upload decides
            // that, so a slow line costs one cheap test instead of the first question's answer (see UplinkGovernor).
            //
            // On any other line the words on the screen go instead: a few kilobytes, which cost neither the question nor
            // the speech anything, so a screen question is still answered from a screen that was read before it was
            // asked. Where there is no way to read the words, the question reads the screen on demand as before.
            bool pictureLine = LineCarriesPictures();
            if (!pictureLine)
            {
                if (_uplink.MayUpload(DateTime.UtcNow) && !_uplink.Verified && _uplink.NeedsProbe(DateTime.UtcNow))
                    _ = ProbeUplinkAsync();
                if (!ScreenOcr.IsAvailable) { NotePreparedSkip("the line is not yet shown to carry pictures and there is no text reader"); return; }
            }

            // And never when no interview is happening.
            //
            // Screen answers became the default, which quietly turned this into
            // a screenshot every two seconds for as long as the app was open —
            // uploaded whenever the picture changed, which while somebody is
            // working is constantly. Nobody asked for that, it is their screen,
            // and it is around eleven megabytes a minute of their connection.
            //
            // The microphone having been used recently is what "an interview is
            // happening" means here. Open the app and leave it, and nothing is
            // captured at all.
            bool forcedForTest = TestPreparesShots;
            if (!forcedForTest && DateTime.UtcNow - _lastMicUseUtc > PrepareShotsAfterMicWithin)
            {
                NotePreparedSkip("the microphone has not been on in the last few minutes");
                return;
            }

            // While muted, slow right down. Nobody can be asking a question, so
            // the only job left is keeping a shot fresh enough to be useful the
            // instant they unmute - and unmuting prepares one directly.
            if (!forcedForTest && isMuted
                && _preparedShotUtc != DateTime.MinValue
                && DateTime.UtcNow - _preparedShotUtc < PreparedShotIntervalWhileMuted) return;

            // If our own windows cannot be hidden from a capture, the fallback
            // drops the opacity to zero for ninety milliseconds. Once, before an
            // answer, that is invisible. Every two seconds, forever, it is a
            // flickering window. On such a machine the screen is read on demand
            // only, which costs a fraction of a second and nothing else.
            // Asked once. The probe sets the exclusion flag and puts it back, so
            // running it every two seconds would churn that flag forever and
            // leave brief windows where the app really is capturable.
            _canHideFromCapture ??= WindowStealth.CanHideFromCapture(this);

            if (_canHideFromCapture == false)
            {
                if (!_warnedNoCloak)
                {
                    _warnedNoCloak = true;
                    DebugWindow.Log("SCREEN",
                        "This machine cannot hide the app from a capture; preparing screenshots is off "
                        + "to avoid flicker. F8 still reads the screen on demand.");
                }
                return;
            }

            NotePreparedSkip("");
            _preparingShot = true;
            long screenSession = _screenSessionGeneration;
            try
            {
                // Decide whether the encode is even worth running, off the same
                // signal the upload trusts: an id still fresh, pointing at a
                // screen that has not moved. Snapshotted here on the UI thread so
                // the background capture reads stable values.
                string lastFingerprint = _uploadedShotFingerprint;
                bool idStillUsable = !string.IsNullOrEmpty(_preparedShotId)
                    && ScreenShotRules.ShouldReuseUnchangedShot(DateTime.UtcNow - _preparedShotIdUtc);
                Func<string, bool> skipEncodeIfUnchanged = signature =>
                    idStillUsable
                    && !string.IsNullOrEmpty(signature)
                    && SignatureDistance(signature, lastFingerprint) < MinSignatureChange;

                if (!pictureLine)
                {
                    await PrepareWordsAsync(skipEncodeIfUnchanged, screenSession);
                    return;
                }

                byte[]? shot = await CaptureScreenUnseenAsync(skipEncodeIfUnchanged);
                if (_windowClosed || screenSession != _screenSessionGeneration) return;

                // An empty array is the encode-skipped signal: the screen is the
                // one we already hold an id for, so keep the timer honest and do
                // nothing else.
                if (shot != null && shot.Length == 0) { _preparedShotUtc = DateTime.UtcNow; return; }

                if (shot != null && shot.Length > 0)
                {
                    _preparedShot = shot;
                    _preparedShotUtc = DateTime.UtcNow;
                    long serial = ++_captureSerial;
                    await UploadPreparedShotAsync(shot, screenSession, serial, ScreenAnalyzer.LastCaptureFineSignature);
                }
            }
            catch { /* a missed prepared shot just means capturing on demand */ }
            finally { _preparingShot = false; }
        }

        // The picture, sent while nobody is waiting.
        //
        // Timed on a real capture: 1,483ms from the candidate stopping speaking
        // to the first word, of which the model was 720ms. Most of the rest was
        // the screenshot going up the wire, and taking it early only removed the
        // capture, not the upload.
        //
        // So the upload moves too. The shot is already taken before the question
        // exists, so it is sent then, and what travels on the path that matters
        // is an id short enough to fit in a tweet.
        //
        // The server holds it in memory for ninety seconds, hands it back only
        // to the identity that sent it, and gives it back exactly once.
        private string _preparedShotId = "";
        private DateTime _preparedShotIdUtc = DateTime.MinValue;

        // The words last sent ahead in place of a picture, kept so the request can be repeated once if the answer is a refusal.
        private string _preparedWords = "";

        // The last few views of the screen, oldest first.
        //
        // A coding problem rarely fits on one screen. The candidate scrolls to
        // read it, and any single screenshot then holds the statement or the
        // constraints but not both, so the answer was built from half a
        // question with no way to tell from reading it.
        //
        // Keeping the views that differ turns scrolling into exactly the right
        // behaviour: by the time they ask, the app has seen the whole problem,
        // in the order they read it.
        private readonly List<(string Id, int Bytes, DateTime UploadedUtc)> _recentShotIds = new();

        // Which capture is newest, and which one the held ids show. They differ while the newest is still going up; see
        // ScreenShotRules.HeldIdsShowNewestCapture.
        private long _captureSerial;
        private long _uploadedCaptureSerial;

        // The fine fingerprint of the screen behind the held id (see ScreenAnalyzer.LastCaptureFineSignature), so F8 can
        // tell whether the view sent ahead still shows the screen exactly enough to answer from.
        private string _uploadedFineSignature = "";

        /// <summary>
        /// Whether a view sent ahead can answer F8 in place of a new picture, before the screen itself is checked: watching
        /// is on, an id is held, it shows the newest capture, and the server still has it.
        /// </summary>
        private bool PreparedViewUsableForF8() =>
            _watchScreenMode
            && !string.IsNullOrEmpty(_preparedShotId)
            && !string.IsNullOrEmpty(_uploadedFineSignature)
            && ScreenShotRules.HeldIdsShowNewestCapture(_captureSerial, _uploadedCaptureSerial)
            && ScreenShotRules.IdStillUsable(DateTime.UtcNow - _preparedShotIdUtc);

        // How much picture one question may carry.
        //
        // Raising the full-screen resolution so the text could be read took a
        // capture to about 380 KB. Three of those is a megabyte and a half of
        // base64, which the provider refuses outright with a 413, and the
        // candidate reads "temporarily unavailable" with an interviewer
        // waiting. Views are added newest-first until this is reached, so the
        // screen they are looking at now is always the one that fits.
        //
        // 700 KB was wrong and quietly disabled the whole feature. A full-screen
        // capture is about 384 KB, so two of them is 768 KB, so the second was
        // always dropped and every question went out with a single view. The log
        // said nothing, because the line that reports multiple views only prints
        // when there is more than one.
        //
        // Measured against the provider directly: 1.9 MB of base64 in one request
        // is accepted. Two captures is roughly 1 MB of PNG, near 1.4 MB encoded,
        // which sits inside that with room for the prompt. Two views is also what
        // the problem actually needs — the half above the fold and the half
        // below — and the server drops to the newest one if a request is refused
        // anyway.
        private const int MaxTotalShotBytes = 1_000 * 1024;

        // Three is a scrolled problem statement. More is a screen recording,
        // and the cost of reading them lands on somebody waiting to speak.
        private const int MaxShotsPerQuestion = 3;

        // How much of the coarse signature must differ before two captures count
        // as different parts of the page. Sixteen of 256 cells is a scroll; a
        // counter ticking over moves none of them.
        private const int MinSignatureChange = 16;

        private string _lastKeptSignature = "";

        // Its own lifetime, shorter than the server's ninety seconds, so the app
        // gives up on an id before the server does rather than sending one that
        // has just gone. See ScreenShotRules for the three ages and why.
        private static readonly TimeSpan PreparedShotIdMaxAge = ScreenShotRules.IdMaxAge;

        // What was last sent, so the same still screen is not sent again.
        private string _uploadedShotFingerprint = "";

        /// <summary>How many of the 256 cells differ. 256 when either is missing.</summary>
        private static int SignatureDistance(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a.Length != b.Length) return 256;

            int differing = 0;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) differing++;
            return differing;
        }

        private async Task UploadPreparedShotAsync(byte[] shot, long screenSession, long serial, string fineSignature)
        {
            try
            {
                // An interview screen sits still. A problem statement is read for
                // minutes, and every two seconds the app was sending the same
                // pixels again, purely to hold an id it already had.
                //
                // Only a screen that changed is worth sending. The id already on
                // hand still points at an identical picture, so nothing is lost
                // by staying quiet, and the traffic drops to what actually
                // happens rather than what the timer does.
                // Compared on what the picture SHOWS, not on its bytes.
                //
                // This hashed the PNG, and a hash of the exact bytes almost never
                // matches on a real screen: a caret blinks, a clock ticks, an
                // online counter changes, and a handful of pixels makes a
                // completely different hash. So the check that was meant to stop
                // repeat uploads never once stopped one. Measured from a real
                // session, every two seconds without pause: 528 KB, 529 KB,
                // 542 KB, 547 KB, 546 KB - a screen that was not being used,
                // uploaded over and over, about fifteen megabytes a minute of
                // somebody's connection.
                //
                // LastCaptureSignature is 16x16 in sixteen greys and already
                // exists for exactly this distinction - it is what tells
                // scrolling from a ticking counter a few lines below. Using it
                // here means an upload happens when the screen actually changes,
                // which is what the code above always said it did.
                string fingerprint = ScreenAnalyzer.LastCaptureSignature;
                if (!string.IsNullOrEmpty(fingerprint)
                    && SignatureDistance(fingerprint, _uploadedShotFingerprint) < MinSignatureChange
                    && !string.IsNullOrEmpty(_preparedShotId)
                    // An id is only as alive as the picture behind it. This used to
                    // push the clock forward on every skipped upload, so the id
                    // looked fresh for as long as the screen sat still while the
                    // server deleted the image ninety seconds after the upload. A
                    // problem statement read for two minutes - the case this whole
                    // feature exists for - then sent a question pointing at nothing.
                    // The clock now measures the upload, and an unchanged screen is
                    // sent again before the id ages out.
                    && ScreenShotRules.ShouldReuseUnchangedShot(DateTime.UtcNow - _preparedShotIdUtc))
                {
                    // The id held already shows this screen.
                    _uploadedCaptureSerial = Math.Max(_uploadedCaptureSerial, serial);
                    return;
                }

                var sw = Stopwatch.StartNew();
                using var req = new HttpRequestMessage(HttpMethod.Post,
                    $"{BackendUrl}/api/v1/interview/screen-cache");
                if (!string.IsNullOrEmpty(UserSession.IdToken))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");
                req.Headers.TryAddWithoutValidation("X-Device-Id", DeviceIdentity.Current);
                // The picture steps aside for the live voice: small pieces, capped while listening, and held
                // whenever the speech service falls behind (see PacedContent; 2026-10-16 an unpaced 651 KB
                // upload left the speech service answering nothing for 8 seconds).
                bool pacedForVoice = isListening && !isMuted;
                var paced = new PacedContent(
                    System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { image = Convert.ToBase64String(shot) })),
                    "application/json",
                    pacedForVoice ? PacedContent.ListeningBytesPerSecond : int.MaxValue / 2,
                    VoiceNeedsTheLine);
                req.Content = paced;

                // A paced upload is slow on purpose; it gets longer before it counts as failed.
                using var uploadCts = new CancellationTokenSource(
                    pacedForVoice ? UplinkGovernor.UploadTimeout + TimeSpan.FromSeconds(12) : UplinkGovernor.UploadTimeout);
                _preparedUploadDroppedForQuestion = false;
                _preparedUploadCts = uploadCts;
                using var res = await _creditsClient.SendAsync(req, uploadCts.Token);
                if (_windowClosed || screenSession != _screenSessionGeneration) return;
                // Time spent waiting for the voice was chosen, not a slow line.
                NoteUplinkOutcome(true, sw.Elapsed - paced.Held, shot.Length);
                if (paced.Holds > 0)
                    DebugWindow.Log("SCREEN", $"Screenshot upload stepped aside for the voice {paced.Holds} times ({paced.Held.TotalMilliseconds:F0}ms).");
                if (!res.IsSuccessStatusCode)
                {
                    // Not worth a word to the user: the next question simply
                    // sends the bytes the old way and is a little slower.
                    DebugWindow.Log("SCREEN", $"Early upload declined: HTTP {(int)res.StatusCode}");
                    _preparedShotId = "";
                    _uploadedShotFingerprint = "";
                    return;
                }

                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                if (_windowClosed || screenSession != _screenSessionGeneration) return;
                _preparedShotId = doc.RootElement.TryGetProperty("imageId", out var id)
                    ? id.GetString() ?? "" : "";
                _preparedShotIdUtc = DateTime.UtcNow;
                _uploadedShotFingerprint = fingerprint;

                if (!string.IsNullOrEmpty(_preparedShotId))
                {
                    _uploadedCaptureSerial = Math.Max(_uploadedCaptureSerial, serial);
                    _uploadedFineSignature = fineSignature;
                    // Only a screen that moved is a second view worth sending.
                    //
                    // A page with a live "2,332 Online" counter and a blinking
                    // caret produces a different image every two seconds, so
                    // every capture was kept as a new view and every question
                    // carried two pictures of the same screen. Twice the tokens
                    // for nothing, against an allowance of eight thousand a
                    // minute, which is why testing kept ending in "temporarily
                    // unavailable".
                    string signature = ScreenAnalyzer.LastCaptureSignature;
                    bool pageMoved = SignatureDistance(signature, _lastKeptSignature) >= MinSignatureChange;

                    if (pageMoved || _recentShotIds.Count == 0)
                    {
                        _lastKeptSignature = signature;
                        _recentShotIds.Add((_preparedShotId, shot.Length, DateTime.UtcNow));
                        Dispatcher.Invoke(RescanAfterScrollIfArmed);
                    }
                    else
                    {
                        // Same view, newer picture: replace rather than add.
                        _recentShotIds[^1] = (_preparedShotId, shot.Length, DateTime.UtcNow);
                    }
                    while (_recentShotIds.Count > MaxShotsPerQuestion)
                        _recentShotIds.RemoveAt(0);
                }
                DebugWindow.Log("SCREEN",
                    $"Screenshot sent ahead in {sw.ElapsedMilliseconds}ms; the question now carries an id.");
            }
            catch (Exception ex)
            {
                if (ex is OperationCanceledException && _preparedUploadDroppedForQuestion)
                {
                    // A question needed the connection. Nothing is wrong with it, so no penalty.
                    DebugWindow.Log("SCREEN", "Screenshot upload dropped so the question has the connection.");
                }
                else
                {
                    DebugWindow.Log("SCREEN", $"Early upload failed: {ex.Message}");
                    NoteUplinkOutcome(false, UplinkGovernor.UploadTimeout, shot.Length);
                }
                if (screenSession == _screenSessionGeneration) _preparedShotId = "";
            }
            finally
            {
                _preparedUploadCts = null;
            }
        }

        /// <summary>
        /// True while someone is listening and the speech service is falling behind the voice, so an upload
        /// should wait. Reads the engine's speech_lag.txt; see AutoTurnRules.SpeechServiceBehind.
        /// </summary>
        /// <summary>
        /// When the speech service last said the sentence ended: its early call (SPEECH FINAL) or its confirmation
        /// (UTTERANCE END). Flux sends the confirmation as a FINAL line followed by UTTERANCE END, so judged on SPEECH FINAL
        /// alone a finished sentence looked like words had come after the end, and every answer waited the full 300 ms
        /// for nothing (2026-10-16, about 0.45 s of each measured answer).
        /// </summary>
        private long SpeechEndTicks() =>
            Math.Max(Interlocked.Read(ref _lastSpeechFinalUtcTicks), Interlocked.Read(ref _lastUtteranceEndUtcTicks));

        private bool VoiceNeedsTheLine()
        {
            if (!isListening || isMuted) return false;
            string lag = "";
            try { lag = File.ReadAllText(Path.Combine(AppDataFolder, "speech_lag.txt")); } catch { }
            double nowUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            double listenStartUnix = nowUnix - (Environment.TickCount64 - _listeningStartTicks) / 1000.0;
            // Not one answer since listening began, a second or more in: the voice is not getting through, and that is
            // exactly when an upload must not take the line (2026-10-16: ten seconds of nothing while 590 KB went up).
            if (AutoTurnRules.UnansweredSinceListening(lag, nowUnix, listenStartUnix)) return true;
            return AutoTurnRules.SpeechServiceBehind(lag, nowUnix, listenStartUnix);
        }

        // ── The screen's words, sent ahead in place of a picture ───────────────────────────────────────────────────
        // Used on a line that cannot carry a picture in good time. Same ids, same server stash, same one-question life;
        // what is held is a few kilobytes of text instead of a few hundred of image, and the server starts reading it
        // the moment it arrives, so the question lands on a finished read.

        /// <summary>Whether this line has shown it can carry a picture in good time. When not, the screen's words go instead.</summary>
        private bool LineCarriesPictures()
        {
#if DEBUG
            // Developer builds only: REPLYSIS_LINE=slow sends words, fast sends pictures, whatever the line really is.
            string force = Environment.GetEnvironmentVariable("REPLYSIS_LINE") ?? "";
            if (force == "slow") return false;
            if (force == "fast") return true;
#endif
            return _uplink.MayUpload(DateTime.UtcNow) && _uplink.Verified;
        }

        private async Task PrepareWordsAsync(Func<string, bool> skipIfUnchanged, long screenSession)
        {
            var sw = Stopwatch.StartNew();
            ScreenAnalyzer.ScreenWords words = await CaptureWordsUnseenAsync(skipIfUnchanged);
            if (_windowClosed || screenSession != _screenSessionGeneration) return;

            if (words.Outcome == ScreenAnalyzer.ScreenWordsOutcome.Unchanged) { _preparedShotUtc = DateTime.UtcNow; return; }
            if (words.Outcome != ScreenAnalyzer.ScreenWordsOutcome.Words) return;

            _preparedShotUtc = DateTime.UtcNow;
            long serial = ++_captureSerial;
            string fine = ScreenAnalyzer.LastCaptureFineSignature;
            DebugWindow.Log("SCREEN", $"Read {words.Text.Length} characters from the screen in {sw.ElapsedMilliseconds}ms.");
            await UploadPreparedWordsAsync(words.Text, screenSession, serial, fine);
        }

        private async Task UploadPreparedWordsAsync(string words, long screenSession, long serial, string fineSignature)
        {
            try
            {
                string fingerprint = ScreenAnalyzer.LastCaptureSignature;
                var sw = Stopwatch.StartNew();
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{BackendUrl}/api/v1/interview/screen-cache");
                if (!string.IsNullOrEmpty(UserSession.IdToken))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");
                req.Headers.TryAddWithoutValidation("X-Device-Id", DeviceIdentity.Current);
                req.Content = new StringContent(JsonSerializer.Serialize(new { text = words }),
                    System.Text.Encoding.UTF8, "application/json");

                using var uploadCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                _preparedUploadDroppedForQuestion = false;
                _preparedUploadCts = uploadCts;
                using var res = await _creditsClient.SendAsync(req, uploadCts.Token);
                if (_windowClosed || screenSession != _screenSessionGeneration) return;

                if (!res.IsSuccessStatusCode)
                {
                    DebugWindow.Log("SCREEN", $"Words sent ahead were declined: HTTP {(int)res.StatusCode}");
                    _preparedShotId = "";
                    _uploadedShotFingerprint = "";
                    return;
                }

                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                if (_windowClosed || screenSession != _screenSessionGeneration) return;
                string id = doc.RootElement.TryGetProperty("imageId", out var idEl) ? idEl.GetString() ?? "" : "";
                RememberPreparedId(id, words.Length, fingerprint);
                if (!string.IsNullOrEmpty(id))
                {
                    _preparedWords = words;
                    _uploadedCaptureSerial = Math.Max(_uploadedCaptureSerial, serial);
                    _uploadedFineSignature = fineSignature;
                }
                DebugWindow.Log("SCREEN", $"Words sent ahead in {sw.ElapsedMilliseconds}ms ({words.Length} characters); the question now carries an id.");
            }
            catch (Exception ex)
            {
                if (ex is OperationCanceledException && _preparedUploadDroppedForQuestion)
                    DebugWindow.Log("SCREEN", "Words upload dropped so the question has the connection.");
                else
                    DebugWindow.Log("SCREEN", $"Sending the words ahead failed: {ex.GetType().Name}");
                if (screenSession == _screenSessionGeneration) _preparedShotId = "";
            }
            finally
            {
                _preparedUploadCts = null;
            }
        }

        /// <summary>Remembers an id the server gave for what was sent ahead, the same way a picture's id is remembered.</summary>
        private void RememberPreparedId(string id, int size, string fingerprint)
        {
            _preparedShotId = id;
            _preparedShotIdUtc = DateTime.UtcNow;
            _uploadedShotFingerprint = fingerprint;
            if (string.IsNullOrEmpty(id)) return;

            // Only a screen that moved is a second view worth keeping (a ticking counter moves none of the cells).
            string signature = ScreenAnalyzer.LastCaptureSignature;
            bool pageMoved = SignatureDistance(signature, _lastKeptSignature) >= MinSignatureChange;
            if (pageMoved || _recentShotIds.Count == 0)
            {
                _lastKeptSignature = signature;
                _recentShotIds.Add((id, size, DateTime.UtcNow));
                Dispatcher.Invoke(RescanAfterScrollIfArmed);
            }
            else
            {
                _recentShotIds[^1] = (id, size, DateTime.UtcNow);
            }
            while (_recentShotIds.Count > MaxShotsPerQuestion)
                _recentShotIds.RemoveAt(0);
        }

        /// <summary>The words on the screen right now, for a question asked before any were sent ahead. Null if none could be read.</summary>
        private async Task<string?> ReadScreenWordsNowAsync()
        {
            var sw = Stopwatch.StartNew();
            ScreenAnalyzer.ScreenWords words = await CaptureWordsUnseenAsync(null);
            if (words.Outcome != ScreenAnalyzer.ScreenWordsOutcome.Words)
            {
                DebugWindow.Log("SCREEN", "No words could be read from the screen; sending a picture instead.");
                return null;
            }
            DebugWindow.Log("SCREEN", $"Read {words.Text.Length} characters from the screen in {sw.ElapsedMilliseconds}ms; no picture to upload.");
            return words.Text;
        }

        /// <summary>
        /// The same hiding of our own windows as <see cref="CaptureScreenUnseenAsync"/>, around reading the screen's
        /// words instead of encoding a picture.
        /// </summary>
        private async Task<ScreenAnalyzer.ScreenWords> CaptureWordsUnseenAsync(Func<string, bool>? skipIfUnchanged)
        {
            bool answerWasVisible = answerWindow?.IsVisible == true;
            AnswerWindow? cloakedAnswer = answerWasVisible ? answerWindow : null;

            bool mainCloaked = WindowStealth.TryBeginCaptureHidden(this, out bool mainWasExcluded);
            bool answerCloaked = true, answerWasExcluded = true;
            if (cloakedAnswer != null)
                answerCloaked = WindowStealth.TryBeginCaptureHidden(cloakedAnswer, out answerWasExcluded);

            bool cloaked = mainCloaked && answerCloaked;
            double savedOpacity = this.Opacity;

            if (!cloaked)
            {
                this.Opacity = 0;
                if (cloakedAnswer != null) cloakedAnswer.Opacity = 0;
                await WaitForRenderedFrameAsync();
                await Task.Delay(90);
            }
            else if (!mainWasExcluded || !answerWasExcluded)
            {
                await WaitForRenderedFrameAsync();
            }

            try
            {
                bool wholeScreen = _watchScreenMode;
                return await Task.Run(() => ScreenAnalyzer.CaptureScreenWords(wholeScreen, skipIfUnchanged));
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SCREEN_ERR", ex.Message);
                return new ScreenAnalyzer.ScreenWords(ScreenAnalyzer.ScreenWordsOutcome.Failed, "");
            }
            finally
            {
                WindowStealth.EndCaptureHidden(this, mainWasExcluded);
                WindowStealth.EndCaptureHidden(cloakedAnswer, answerWasExcluded);
                if (!cloaked)
                {
                    this.Opacity = savedOpacity;
                    if (cloakedAnswer != null) cloakedAnswer.Opacity = 1.0;
                }
            }
        }

        // Incompressible filler of the test size, made once. Repeating letters would be squeezed to nothing by anything
        // on the way that compresses, and the test would measure nothing.
        private static readonly Lazy<string> UplinkProbeBody = new(() =>
            "{\"probe\":\"" + Convert.ToBase64String(
                System.Security.Cryptography.RandomNumberGenerator.GetBytes(UplinkGovernor.ProbeBytes * 3 / 4)) + "\"}");

        private int _uplinkProbeRunning;

        /// <summary>A line that has failed a test or lost a picture gets lighter screenshots until it proves itself again.</summary>
        private void ApplyLineSpeedToCaptures()
        {
            bool slow = _uplink.FailureStreak > 0;
#if DEBUG
            // Developer builds only: compare screen answers at the normal and the slow-line picture size on the same screen.
            string force = Environment.GetEnvironmentVariable("REPLYSIS_LINE") ?? "";
            if (force == "fast") slow = false; else if (force == "slow") slow = true;
#endif
            ScreenAnalyzer.SetSlowLine(slow);
        }

        /// <summary>
        /// Times a small upload to the same server the pictures go to. The server reads the body, finds no image in
        /// it, answers 400 and keeps nothing, so the only thing measured is how fast this line carries 32 KB. Run
        /// at launch (while Setup is on screen) and again whenever the line is in doubt, never with a picture.
        /// </summary>
        private async Task ProbeUplinkAsync()
        {
            if (Interlocked.Exchange(ref _uplinkProbeRunning, 1) == 1) return;
            try
            {
                if (_windowClosed || !UserSession.IsLoggedIn) return;

                var sw = Stopwatch.StartNew();
                using var req = new HttpRequestMessage(HttpMethod.Post,
                    $"{BackendUrl}/api/v1/interview/screen-cache");
                if (!string.IsNullOrEmpty(UserSession.IdToken))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");
                req.Headers.TryAddWithoutValidation("X-Device-Id", DeviceIdentity.Current);
                req.Content = new StringContent(UplinkProbeBody.Value, System.Text.Encoding.UTF8, "application/json");

                using var timeout = new CancellationTokenSource(UplinkGovernor.ProbeTimeout);
                // A question that is about to be asked takes the line: the test stops and counts for nothing.
                _preparedUploadDroppedForQuestion = false;
                _preparedUploadCts = timeout;
                int status;
                try
                {
                    using var res = await _creditsClient.SendAsync(req, timeout.Token);
                    status = (int)res.StatusCode;
                }
                finally { _preparedUploadCts = null; }
                if (_windowClosed) return;

                // 400 is the expected answer (no picture in the body). 200 would mean the server took it as a picture,
                // which it cannot be. Anything else says the server, not the line, is the problem.
                bool reached = status is 400 or 200;
                TimeSpan quiet = _uplink.RecordProbe(DateTime.UtcNow, reached, sw.Elapsed);
                SetWeakLineFlag(quiet != TimeSpan.Zero);
                ApplyLineSpeedToCaptures();
                DebugWindow.Log("SCREEN", quiet == TimeSpan.Zero
                    ? $"Upload test: {UplinkGovernor.ProbeBytes / 1024} KB in {sw.ElapsedMilliseconds}ms; this line can carry screenshots ahead of a question."
                    : $"Upload test: {UplinkGovernor.ProbeBytes / 1024} KB took {sw.ElapsedMilliseconds}ms (HTTP {status}); no screenshots ahead of questions for " +
                      $"{quiet.TotalSeconds:F0}s, so answers do not wait behind a picture. F8 and screen questions still read the screen on demand.");
            }
            catch (OperationCanceledException) when (_preparedUploadDroppedForQuestion)
            {
                DebugWindow.Log("SCREEN", "Upload test dropped so the question has the connection.");
            }
            catch (Exception ex)
            {
                if (_windowClosed) return;
                // The test could not even be sent: no connection, or too slow to finish in four seconds.
                TimeSpan quiet = _uplink.RecordProbe(DateTime.UtcNow, false, UplinkGovernor.ProbeTimeout);
                SetWeakLineFlag(true);
                ApplyLineSpeedToCaptures();
                DebugWindow.Log("SCREEN", $"Upload test failed ({ex.GetType().Name}); no screenshots ahead of questions for {quiet.TotalSeconds:F0}s.");
            }
            finally { Interlocked.Exchange(ref _uplinkProbeRunning, 0); }
        }

        /// <summary>
        /// Tells the speech engine whether the upload line is weak, so it sends the voice in half the bytes (8 bit mu-law
        /// instead of 16 bit PCM). The engine reads this file each time it connects; a flag older than 15 minutes is ignored.
        /// </summary>
        private void SetWeakLineFlag(bool weak)
        {
            try
            {
                string path = Path.Combine(AppDataFolder, "slowline.flag");
                if (weak) File.WriteAllText(path, DateTime.UtcNow.ToString("o"));
                else if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex) { DebugWindow.Log("SCREEN", $"Could not update the weak line flag: {ex.GetType().Name}"); }
        }

        /// <summary>Tells the governor how a picture sent ahead went, and says so once when it backs off.</summary>
        private void NoteUplinkOutcome(bool succeeded, TimeSpan elapsed, int imageBytes)
        {
            TimeSpan quiet = _uplink.Record(DateTime.UtcNow, succeeded, elapsed);
            SetWeakLineFlag(quiet != TimeSpan.Zero);
            ApplyLineSpeedToCaptures();
            if (quiet == TimeSpan.Zero) return;
            DebugWindow.Log("SCREEN",
                $"Sending the screenshot ahead is too slow on this connection ({imageBytes / 1024} KB, " +
                $"{(succeeded ? $"took {elapsed.TotalSeconds:F0}s" : "gave up")}). Pausing it for " +
                $"{quiet.TotalSeconds:F0}s so questions and speech keep the connection. F8 and screen questions still read the screen on demand.");
        }

        /// <summary>
        /// The id of a screenshot already sitting on the server, or empty when
        /// there is none to use.
        /// </summary>
        /// <summary>
        /// Every view held on the server for this question, oldest first, or an
        /// empty list when there is nothing usable.
        /// </summary>
        private List<string> TakePreparedShotIds()
        {
            var ids = new List<string>();
            if (string.IsNullOrEmpty(_preparedShotId)) return ids;
            if (!ScreenShotRules.HeldIdsShowNewestCapture(_captureSerial, _uploadedCaptureSerial))
            {
                // The screen changed and its picture is still going up: the ids held show the screen before. The
                // question carries the newest capture itself.
                DebugWindow.Log("SCREEN", "The newest view of the screen is still going up; the question carries it directly.");
                return ids;
            }
            if (_recentShotIds.Count == 0) { ids.Add(_preparedShotId); _preparedShotId = ""; return ids; }
            if (DateTime.UtcNow - _preparedShotIdUtc > PreparedShotIdMaxAge) return ids;
            if (DateTime.UtcNow - _preparedShotUtc > PreparedShotMaxAge) return ids;

            // The newest view and the oldest one, not the last two.
            //
            // Someone reading a problem scrolls from the top down, so the oldest
            // view held is the top of the statement and the newest is wherever
            // they are now. Taking the last two instead loses the statement
            // whenever they scroll slowly enough to fill the buffer — three
            // views of the bottom half, and the question itself gone.
            //
            // The newest is added first so it is never the one dropped for size:
            // it is the screen they are actually looking at.
            int total = 0;
            var chosen = new List<(string Id, int Bytes, DateTime UploadedUtc)>();

            var newest = _recentShotIds[^1];
            chosen.Add(newest);
            total += newest.Bytes;

            if (_recentShotIds.Count > 1)
            {
                // The oldest view still on the server: one past the id lifetime has been deleted there, and sending it only
                // made the server drop it without a word.
                var oldest = _recentShotIds.Take(_recentShotIds.Count - 1)
                    .FirstOrDefault(v => ScreenShotRules.IdStillUsable(DateTime.UtcNow - v.UploadedUtc));
                if (oldest.Id != null && total + oldest.Bytes <= MaxTotalShotBytes)
                {
                    chosen.Insert(0, oldest);   // top of the page first
                    total += oldest.Bytes;
                }
            }

            foreach (var (id, _, _) in chosen) ids.Add(id);

            if (!ids.Contains(_preparedShotId)) ids.Add(_preparedShotId);

            // Each id is good for one question on the server too, so the whole
            // set is spent together and the next question starts fresh.
            _recentShotIds.Clear();
            _preparedShotId = "";

            DebugWindow.Log("SCREEN", ids.Count > 1
                ? $"Sending {ids.Count} views of the screen, as scrolled ({total / 1024} KB)."
                : $"Sending 1 view ({total / 1024} KB); no earlier view fit the budget.");
            return ids;
        }

        /// <summary>
        /// The prepared screenshot when there is a fresh one, otherwise a new
        /// capture. Same bytes either way; the only difference is who waited.
        /// </summary>
        private async Task<byte[]?> GetScreenshotForAnswerAsync()
        {
            byte[]? prepared = _preparedShot;
            if (prepared != null && DateTime.UtcNow - _preparedShotUtc <= PreparedShotMaxAge)
            {
                int ageMs = (int)(DateTime.UtcNow - _preparedShotUtc).TotalMilliseconds;
                DebugWindow.Log("SCREEN", $"Using a screenshot taken {ageMs}ms ago; no capture wait.");
                return prepared;
            }
            return await CaptureScreenUnseenAsync();
        }

        /// <summary>
        /// Where the private notes section starts, or -1.
        ///
        /// Matches a line that is exactly "SCREEN" or begins "SCREEN NOTES".
        /// Written as a line test rather than a phrase test because the model
        /// does not always finish the heading, and a half-written one used to
        /// reach the user: an answer that ended on the word "SCREEN".
        ///
        /// A spoken reply does not begin a line with SCREEN in capitals, so
        /// this cannot swallow anything the candidate was meant to say.
        /// </summary>
        private static int IndexOfNotesHeading(StringBuilder buffer)
        {
            string text = buffer.ToString();
            int from = 0;
            while (true)
            {
                int at = text.IndexOf("SCREEN", from, StringComparison.Ordinal);
                if (at < 0) return -1;

                // A line beginning with SCREEN in capitals is the heading,
                // whatever follows it on that line.
                //
                // The real failure was not a tidy "SCREEN NOTES" on its own
                // line. The model wrote "SCREEN what is this claude is open and
                // behind that vs studio", echoing the question straight into
                // the answer, and requiring the word NOTES or a line break
                // missed exactly that.
                bool atLineStart = at == 0 || text[at - 1] == '\n' || text[at - 1] == '\r';
                if (atLineStart) return at;
                from = at + 1;
            }
        }

        // ══════════════════════════════════════════════════════════════════════
        // ANSWERING AGAIN ONCE THEY HAVE SCROLLED
        //
        // The answer asked for the rest of the page — "let me scroll down and
        // read the constraints" — and then nothing happened. The candidate
        // scrolled, and waited, and no better answer came, because the app only
        // answers when it is asked and scrolling is not asking.
        //
        // That is the app telling somebody to do something and then ignoring
        // them for doing it. Having asked for the rest of the page, it waits for
        // the screen to change and answers the same question again, now with
        // both halves.
        //
        // Once only, and briefly. Answering repeatedly as somebody scrolls
        // through a document would spend a credit per scroll and put a new
        // answer on screen every two seconds while they are trying to read.
        // ══════════════════════════════════════════════════════════════════════
        private static readonly TimeSpan RescanWindow = TimeSpan.FromSeconds(25);

        private string _rescanQuestion = "";
        private DateTime _rescanArmedUtc = DateTime.MinValue;

        /// <summary>
        /// Phrases the answer uses when it cannot see all of the question. NEED:
        /// is the marker the prompt asks for; the rest are what the model
        /// writes when it follows the spirit and not the letter.
        /// </summary>
        private static readonly string[] AskedForMorePage =
        {
            "NEED:", "scroll down", "scroll up", "see the rest", "read the rest",
            "the constraints before", "rest of the examples", "rest of the question",
        };

        private void ArmRescanIfAnswerAskedToScroll(string answer, string question)
        {
            if (string.IsNullOrWhiteSpace(answer) || string.IsNullOrWhiteSpace(question)) return;

            bool askedForMore = AskedForMorePage.Any(
                phrase => answer.Contains(phrase, StringComparison.OrdinalIgnoreCase));
            if (!askedForMore) return;

            _rescanQuestion = question;
            _rescanArmedUtc = DateTime.UtcNow;
            DebugWindow.Log("SCREEN", "Answer asked for the rest of the page; will answer again once it changes.");

            Dispatcher.Invoke(() => ShowListeningModeNotice("Scroll to show the rest of the question"));
        }

        /// <summary>
        /// Called when a newly captured screen differs from the last one. Answers
        /// the same question again if that is what the previous answer asked for.
        /// </summary>
        private void RescanAfterScrollIfArmed()
        {
            if (string.IsNullOrEmpty(_rescanQuestion)) return;

            if (DateTime.UtcNow - _rescanArmedUtc > RescanWindow)
            {
                _rescanQuestion = "";
                return;
            }

            // Never while an answer is already being produced, or while they are
            // speaking: they have moved on and this would talk over them.
            if (isProcessing || isListening || _flushing) return;

            string question = _rescanQuestion;
            _rescanQuestion = "";
            DebugWindow.Log("SCREEN", "Screen changed; answering the same question with the rest of the page.");
            _ = AskAiAsync(question, diarySource: "screen");
        }

        private async Task<byte[]?> CaptureScreenUnseenAsync(Func<string, bool>? skipEncodeIfUnchanged = null)
        {
            bool answerWasVisible = answerWindow?.IsVisible == true;
            AnswerWindow? cloakedAnswer = answerWasVisible ? answerWindow : null;

            bool mainCloaked = WindowStealth.TryBeginCaptureHidden(this, out bool mainWasExcluded);
            bool answerCloaked = true, answerWasExcluded = true;
            if (cloakedAnswer != null)
                answerCloaked = WindowStealth.TryBeginCaptureHidden(cloakedAnswer, out answerWasExcluded);

            bool cloaked = mainCloaked && answerCloaked;
            double savedOpacity = this.Opacity;

            if (!cloaked)
            {
                this.Opacity = 0;
                if (cloakedAnswer != null) cloakedAnswer.Opacity = 0;
                await WaitForRenderedFrameAsync();
                await Task.Delay(90);
            }
            else if (!mainWasExcluded || !answerWasExcluded)
            {
                await WaitForRenderedFrameAsync();
            }

            try
            {
                var sw = Stopwatch.StartNew();
                // Watching means the whole monitor. Pointing at one window is
                // for F8, where the user chose the window by being in it.
                bool wholeScreen = _watchScreenMode;
                byte[]? shot = await Task.Run(() => ScreenAnalyzer.CaptureScreen(wholeScreen, skipEncodeIfUnchanged));
                if (shot != null && shot.Length == 0)
                {
                    // The signature said the screen had not moved, so the encode
                    // never ran. Nothing to send, and nothing wasted.
                    DebugWindow.Log("SCREEN", $"Unchanged screen, skipped encode ({sw.ElapsedMilliseconds}ms)");
                    return shot;
                }
                DebugWindow.Log("SCREEN",
                    $"Capture+encode took {sw.ElapsedMilliseconds}ms ({(shot?.Length ?? 0) / 1024} KB)");
                return shot;
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SCREEN_ERR", ex.Message);
                return null;
            }
            finally
            {
                WindowStealth.EndCaptureHidden(this, mainWasExcluded);
                WindowStealth.EndCaptureHidden(cloakedAnswer, answerWasExcluded);
                if (!cloaked)
                {
                    this.Opacity = savedOpacity;
                    if (cloakedAnswer != null) cloakedAnswer.Opacity = 1.0;
                }
            }
        }

        // ── Streaming iterator — NO try/catch wrapping yield statements ────────
        private async IAsyncEnumerable<string> StreamFromBackend(
            string question, string resume,
            [EnumeratorCancellation] System.Threading.CancellationToken ct = default)
        {
            // Fast-path: local responses that need no network call
            if (PromptBuilder.IsGreeting(question)) { yield return PromptBuilder.GetGreetingResponse(question); yield break; }
            if (PromptBuilder.IsSmallTalk(question)) { yield return PromptBuilder.GetSmallTalkResponse(question); yield break; }
            // Holds, acknowledgements and call checks: nothing to answer, so no request and no charge (round 24).
            if (PromptBuilder.TryGetHoldResponse(question, out string holdReply)) { yield return holdReply; yield break; }
            if (PromptBuilder.TryGetClosingResponse(question, out string closingResponse))
            {
                // Once the candidate has already asked a question, another
                // "anything else?" should end the loop rather than spend a
                // credit inventing a new multi-part question. A final thank-you
                // gets the same guaranteed conversational treatment.
                yield return closingResponse;
                yield break;
            }

            // Some questions cannot be answered from the words in them. An
            // interviewer who says "have a look at this and walk me through it"
            // has put everything that matters on the screen and almost nothing in
            // the sentence, so a text model receives a request with the substance
            // missing and fills the gap confidently, which in the middle of an
            // interview is the worst thing it could do.
            //
            // So the screen is captured and the question is answered from the
            // picture instead. This sits in the one funnel every answer passes
            // through, which means it works the same whether the user pressed
            // Space or the app is running the turn itself in Auto.
            // Watching a screen does not make every question about it. A
            // behavioural question sent down this path comes back as an answer
            // about a code editor, in the wrong shape, having paid to read a
            // picture nobody asked about.
            // The screen is used when the question is about the screen, not
            // whenever the screen happens to be being watched.
            //
            // This was the wrong way round: everything except a short list of
            // personal questions went down the screen path. So "tell me what is
            // Java?" was answered by sending a photograph of the desktop — three
            // times the tokens, a worse answer, and it exhausted the minute's
            // allowance on a question that never needed a picture. Watching
            // became a tax on every question rather than a feature for some.
            //
            // A question is about the screen when it says so — "solve this",
            // "this error", "can you see" — or when the last answer came from
            // the screen and this one continues it, which is how "and what is
            // the time complexity?" keeps working after "solve this".
            // Both clauses check the setting. The first one did not, which meant
            // a user who had turned screen answers off and then said "can you
            // solve this?" still had their screen captured and uploaded — the
            // opposite of what they had just asked for. It was not a decision,
            // it was the order the clauses happened to be written in. Pressing
            // F8 still reads the screen whatever the setting says, because that
            // is someone deliberately asking for it rather than a phrase caught
            // in passing.
            bool askedAboutScreen =
                _watchScreenMode && PromptBuilder.RefersToScreen(question);

            // A follow-up keeps looking at the same thing, but not forever.
            //
            // This used to be a sticky bool with no bound: once an answer came
            // from the screen, every later question that was not on the personal
            // list came from the screen too, however much the conversation had
            // moved on. The limit is a turn count rather than a stopwatch
            // because what ends the topic is drift, not elapsed time — "what is
            // the complexity?" three minutes later is still about the screen,
            // and "so tell me about yourself" ten seconds later is not.
            // A follow-up has to look like one, not merely fail to be personal.
            //
            // The screen path costs two models. Measured against production:
            //
            //     spoken answer    gpt-oss-20b        0.64s
            //     screen stage 1   gemini flash-lite  3.89s   (text only)
            //     screen stage 2   gpt-oss-120b       2.87s
            //
            // Seven seconds against half a second, and an image on stage one
            // adds more. In an interview that is the difference between an
            // answer and a silence the candidate has to fill.
            //
            // "Not personal" let anything through. Ask "solve this", then "what
            // is Java", and Java went to the screen: a photograph of a code
            // editor, two models, seven seconds, to answer a question that
            // needed none of it.
            //
            // Length cannot do this. "What is Java" is three words and needs the
            // fast path; "and the time complexity?" is four and needs the
            // screen. The first draft of this rule used a word count and let
            // Java straight through to the slow path, which is the exact case
            // that prompted it.
            //
            // What separates them is whether the question stands on its own. A
            // follow-up either joins on explicitly - "and", "so", "what about" -
            // or points back at something already on screen - "that", "this",
            // "it". A new question names its own subject and does neither.
            bool looksLikeFollowUp = LeansOnWhatCameBefore(question)
                                     || PromptBuilder.RefersToScreen(question);

            bool continuesScreen =
                _watchScreenMode
                && _screenFollowUpsLeft > 0
                && looksLikeFollowUp
                && !PromptBuilder.IsPersonalQuestion(question);

            bool aboutTheScreen = askedAboutScreen || continuesScreen;

            // Asking about the screen refills the follow-up budget; spending a
            // follow-up draws it down; anything else ends the topic. Tracked as
            // a count here rather than guessed from the question text, because
            // the helper for that only matched questions containing the word
            // "screen", which "can you solve this?" does not.
            if (askedAboutScreen)     _screenFollowUpsLeft = ScreenFollowUpBudget;
            else if (continuesScreen) _screenFollowUpsLeft--;
            else                      _screenFollowUpsLeft = 0;

            if (aboutTheScreen)
            {
                DropEarlyAsk("answered from the screen");
                // A line that cannot carry a picture sends the screen's words instead (see PrepareWordsAsync): the ones
                // already sent ahead if there are any, otherwise the screen is read now. The picture is the fallback.
                bool wordsLine = ScreenOcr.IsAvailable && !LineCarriesPictures();
                List<string> wordIds = wordsLine ? TakePreparedShotIds() : new List<string>();
                string? inlineWords = null;
                byte[]? shot = null;
                if (wordsLine && wordIds.Count == 0) inlineWords = await ReadScreenWordsNowAsync();
                if (wordIds.Count == 0 && string.IsNullOrEmpty(inlineWords)) shot = await GetScreenshotForAnswerAsync();

                if (shot != null || wordIds.Count > 0 || !string.IsNullOrEmpty(inlineWords))
                {
                    DebugWindow.Log("SCREEN", shot != null
                        ? $"Question is about the screen; answering from a {shot.Length / 1024} KB capture " +
                          $"of {ScreenAnalyzer.LastCaptureTarget}"
                        : $"Question is about the screen; answering from the words on it " +
                          $"({(wordIds.Count > 0 ? "sent ahead" : $"read just now, {inlineWords!.Length} characters")})");

                    // SCREEN NOTES is the model's private record of what was on
                    // screen, kept so the next question has something to work
                    // from. It leaked into the spoken answer here because this
                    // path streams straight to the display and never passes
                    // through the post-processor that strips it. The stream is
                    // still consumed to the end after the marker, so the notes
                    // reach the context they exist for.
                    var visionSoFar = new StringBuilder();
                    var visionClock = Stopwatch.StartNew();
                    long visionFirstTokenMs = -1;
                    bool reachedNotes = false;
                    int visionCharsShown = 0;
                    const int NotesMarkerHoldback = 16;

                    await foreach (var visionToken in
                        ScreenAnalyzer.AnalyzeStreamAsync(shot ?? Array.Empty<byte>(), ResumeParser.ExtractFacts(resume), question,
                                                          wordsLine ? wordIds : TakePreparedShotIds(), ct,
                                                          screenText: wordsLine ? (inlineWords ?? _preparedWords) : null))
                    {
                        if (reachedNotes) continue;

                        if (visionFirstTokenMs < 0 && !string.IsNullOrEmpty(visionToken))
                        {
                            visionFirstTokenMs = visionClock.ElapsedMilliseconds;
                            DebugWindow.Log("SCREEN",
                                $"First word back in {visionFirstTokenMs}ms after the question landed.");
                        }

                        visionSoFar.Append(visionToken);

                        // Cut at the heading, however the model writes it.
                        //
                        // This looked only for "SCREEN NOTES" and the model wrote
                        // "SCREEN" on its own line, so the heading was shown to the
                        // user as the last word of their answer. The notes are for
                        // the next question, never for this one, so the line itself
                        // is the marker rather than the exact phrase.
                        int notesAt = IndexOfNotesHeading(visionSoFar);
                        if (notesAt < 0)
                        {
                            // Keep a short suffix private until the next token.
                            // Otherwise a marker split as "SC" + "REEN NOTES"
                            // shows its first fragment before it can be detected.
                            int safeThrough = Math.Max(visionCharsShown,
                                visionSoFar.Length - NotesMarkerHoldback);
                            if (safeThrough > visionCharsShown)
                            {
                                yield return visionSoFar.ToString(
                                    visionCharsShown, safeThrough - visionCharsShown);
                                visionCharsShown = safeThrough;
                            }
                            continue;
                        }

                        // The marker can arrive split across tokens, so trim from
                        // the accumulated text rather than from this token alone.
                        reachedNotes = true;
                        if (notesAt > visionCharsShown)
                            yield return visionSoFar.ToString(visionCharsShown, notesAt - visionCharsShown);
                    }

                    if (!reachedNotes && visionCharsShown < visionSoFar.Length)
                        yield return visionSoFar.ToString(visionCharsShown, visionSoFar.Length - visionCharsShown);

                    ArmRescanIfAnswerAskedToScroll(visionSoFar.ToString(), question);
                    DebugWindow.Log("SCREEN",
                        $"Screen answer finished in {visionClock.ElapsedMilliseconds}ms.");
                    yield break;
                }
                // Capture failed. Fall through and answer from the words alone,
                // which is weak but better than returning nothing mid-interview.
                DebugWindow.Log("SCREEN", "Capture failed; answering from the transcript alone.");
            }

            // ── 1. Send request — errors handled outside the iterator ──────────
            HttpResponseMessage res = await SendBackendRequestAsync(question, resume, ct);

            // A 401 used to sign the user out on the spot, and it could not have
            // been avoided.
            //
            // UserSession.Clear() wipes the refresh token and deletes the session
            // file, so a paying user was dropped into guest mode mid-answer and
            // had to log in again to get their plan back. The comment on
            // EnsureFreshTokenAsync above names that outcome exactly, and the
            // mitigation it added could never work: TryRefreshAsync asked
            // IsTokenExpired() first, which is the CLIENT's opinion, a timestamp
            // under 55 minutes old, and returned true without refreshing anything
            // whenever the client disagreed with the server. A token the server
            // rejects and the client believes in was unrepairable by construction,
            // so the only path left was to destroy the session.
            //
            // Now: ask for a new token, forcing past that check, and try once more.
            // Signing out is for when the refresh itself is refused, which is the
            // only evidence that the session is really gone.
            var refreshOutcome = UserSession.RefreshOutcome.Refreshed;
            if ((int)res.StatusCode == 401)
            {
                DebugWindow.Log("AUTH", "Backend rejected the token; forcing a refresh before giving up.");
                refreshOutcome = await UserSession.RefreshAsync(force: true);
                if (refreshOutcome == UserSession.RefreshOutcome.Refreshed)
                {
                    res.Dispose();
                    res = await SendBackendRequestAsync(question, resume, ct);
                    DebugWindow.Log("AUTH", $"Retried with a fresh token: HTTP {(int)res.StatusCode}");
                }
            }

            using HttpResponseMessage ownedResponse = res;

            // ── 2. Handle non-200 status codes with plain yields (no try/catch) ─
            int status = (int)res.StatusCode;
            if (status == 402)
                throw new BackendRequestException(PlanFacts.OutOfAnswersMessage, noAnswersLeft: true);
            if (status == 401)
            {
                // A slow or failing token service is not a lost sign-in: the first version of this treated a timeout as a
                // refusal and signed a paying customer out in the middle of an answer.
                if (refreshOutcome == UserSession.RefreshOutcome.Refused)
                {
                    Dispatcher.Invoke(() => { _ = SwitchToGuestSessionAsync(); });
                    throw new BackendRequestException("Your sign-in expired. Sign in again to continue.");
                }
                throw new BackendRequestException(AnswerDidNotGoThrough);
            }
            if (!res.IsSuccessStatusCode)
            {
                // Keep the real status for diagnosis; the user gets plain language.
                DebugWindow.Log("AI_ERR", $"Answer request failed with HTTP {status}");
                throw new BackendRequestException(FriendlyBackendMessage(status));
            }

            // ── 3. Stream SSE lines — collect then yield (no try/catch around yield) ─
            await foreach (string token in StreamSseTokensAsync(res, ct))
                yield return token;
        }

        // Handles the HTTP request; exceptions bubble up to AskAiAsync's catch block.
        /// <summary>
        /// Fire-and-forget lightweight request that keeps the answer backend's container
        /// warm so the next real question doesn't pay a cold-start. Cheap GET, short
        /// timeout, all errors swallowed — this must never affect the UI or throw.
        /// </summary>
        private async Task WarmBackendAsync()
        {
            try
            {
                // On the SAME client the answers use. This went through the short-timeout client,
                // which has its own connection pool, so it kept a connection warm that no answer
                // ever used, and the first question after a quiet minute paid for a new
                // connection (DNS, TCP and TLS) on top of everything else. HEAD, so the reply
                // carries no body, and to the answer server's own constant status route: /health
                // is not the answer server's, it lands on the website, which renders a whole
                // page to say "not found" and would feel every open app pinging it every 25 s.
                using var req = new HttpRequestMessage(HttpMethod.Head, $"{BackendUrl}/api/v1/resume/status");
                // Six seconds. A shorter allowance was tried (three) and taken back: on a line that loses packets a slow but
                // working connection would be cancelled, which closes its socket and makes the next real question pay for a
                // new connection (SYN, TLS) on that same line. Keeping it warm every eight seconds is what helps; cancelling it
                // early is a gamble that has not been measured.
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(6));
                using var res = await _backendClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                // Any response (even 404) means the connection is open — that's all we need.
                // It also says whether this server holds early answers until go (see _serverHoldsAnswers).
                _serverHoldsAnswers = res.Headers.Contains("X-Answer-Hold");
            }
            catch { /* offline / cold / 404 — nothing to do, this is best-effort */ }
        }

        private async Task<HttpResponseMessage> SendBackendRequestAsync(
            string question, string resume, System.Threading.CancellationToken ct)
        {
            string payloadJson = BuildAnswerPayload(question, resume, out int messageCount);
            _answerUsedStory = payloadJson.Contains("YOUR OWN STORIES", StringComparison.Ordinal);
            _answerUsedEarly = false;
            DebugWindow.Log("AI", $"Request prepared: {messageCount} messages, {Encoding.UTF8.GetByteCount(payloadJson)} bytes");

            // Asked already, at the speech service's first end signal, with exactly these bytes: use that request
            // instead of sending a second one. Anything different and it is dropped (see AutoTurnRules.PrefetchMaxConfirmMs).
            var early = TakeEarlyAsk(payloadJson);
            if (early != null)
            {
                using var stopEarly = ct.Register(() => { try { early.Cts.Cancel(); } catch { } });
                // The server made the answer and is holding it: say go. 404 means it holds nothing for this id, so the
                // question is asked the normal way; anything else waits for the held answer.
                int go;
                try
                {
                    go = await SendGoAheadAsync(early.HoldId, ct);
                    // The go travels on its own connection and can overtake the early request itself on a slow line (it
                    // waits for a sign-in check first). A 404 then means "not here yet", not "gone": asking again at once
                    // would charge twice (independent review, 2026-11-29). So the go is tried twice more, briefly.
                    for (int retry = 0; go == 404 && retry < 2 && !early.Response.IsCompleted; retry++)
                    {
                        await Task.Delay(150, ct);
                        go = await SendGoAheadAsync(early.HoldId, ct);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Interrupted (Space, or the first-word limit) while saying go: the held answer may already be on its
                    // way into that connection, and left open it would be streamed in full and counted as delivered.
                    CloseEarlyAsk(early);
                    throw;
                }
                if (go == 404)
                {
                    DebugWindow.Log("AI", "The early answer was no longer held; asking the normal way.");
                    CloseEarlyAsk(early);
                    return await SendAnswerPayloadAsync(payloadJson, ct);
                }
                try
                {
                    HttpResponseMessage response = await early.Response;
                    _answerUsedEarly = true;
                    DebugWindow.Log("AI", $"Used the request asked {early.Clock.ElapsedMilliseconds}ms earlier (go: HTTP {go}).");
                    return response;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (BackendRequestException) { throw; }
                catch (Exception ex)
                {
                    // Not sent again: a POST that may have been charged is never repeated (see below).
                    DebugWindow.Log("AI_ERR", $"Early request failed: {ex.GetType().Name}: {ex.Message}");
                    throw new BackendRequestException(AnswerDidNotGoThrough);
                }
            }

            return await SendAnswerPayloadAsync(payloadJson, ct);
        }

        // ── Asking early ─────────────────────────────────────────────────────────
        // The request for a question the speech service has just called finished goes out while Auto is still
        // confirming it, and is used only if the question that is then sent is byte for byte the same. See
        // AutoTurnRules.PrefetchMaxConfirmMs for why this is safe to charge for.
        private sealed class EarlyAsk
        {
            public string HoldId = Guid.NewGuid().ToString("N");
            public string Payload = "";
            public string Transcript = "";
            public Task<HttpResponseMessage> Response = null!;
            public CancellationTokenSource Cts = new();
            public Stopwatch Clock = Stopwatch.StartNew();
        }
        private EarlyAsk? _earlyAsk;
        private readonly Queue<DateTime> _earlyAskTimes = new();

        // Set when our server says it holds an early answer until go (header X-Answer-Hold on the warm-up ping). An older
        // server would stream an early answer straight away, and one dropped after that could be charged, so the app asks
        // early only once it has seen this.
        private volatile bool _serverHoldsAnswers;

        /// <summary>Tells the server to send the answer it is holding. Returns the HTTP status, or 0 if it could not be sent.</summary>
        private async Task<int> SendGoAheadAsync(string holdId, System.Threading.CancellationToken ct)
        {
            try
            {
                using var go = new HttpRequestMessage(HttpMethod.Post, $"{BackendUrl}/api/v1/interview/ask/go");
                if (!string.IsNullOrEmpty(UserSession.IdToken))
                    go.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");
                go.Headers.TryAddWithoutValidation("X-Device-Id", DeviceIdentity.Current);
                go.Headers.TryAddWithoutValidation("X-Answer-Hold", holdId);
                using var res = await _backendClient.SendAsync(go, HttpCompletionOption.ResponseHeadersRead, ct);
                return (int)res.StatusCode;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                DebugWindow.Log("AI_ERR", $"Go-ahead for the early answer failed: {ex.GetType().Name}: {ex.Message}");
                return 0;
            }
        }

        /// <summary>The question Auto will send for this transcript, worked out the way HandleSpaceUp and AskAiAsync do.</summary>
        private string PredictAutoQuestion(string transcript)
        {
            string question = (transcript ?? "").Trim();
            if (string.IsNullOrWhiteSpace(question)) return "";
            string rest = AutoTurnRules.StripAnsweredPrefix(question, _lastAutoSubmittedQuestion);
            if (!string.IsNullOrWhiteSpace(rest)) question = rest;
            return PromptBuilder.NormalizeInterviewerQuestion(question);
        }

        private void MaybeAskEarly(string transcript)
        {
            if (_earlyAsk != null && string.Equals(_earlyAsk.Transcript, transcript, StringComparison.Ordinal)) return;
            DropEarlyAsk("the question changed");
            try
            {
                string q = PredictAutoQuestion(transcript);
                if (string.IsNullOrWhiteSpace(q)) return;
                // Answered here without a request, or from the screen, or not at all: nothing to ask early.
                if (PromptBuilder.IsGreeting(q) || PromptBuilder.IsSmallTalk(q) || PromptBuilder.TryGetClosingResponse(q, out _) ||
                    PromptBuilder.TryGetHoldResponse(q, out _))
                    return;
                if (WouldAnswerFromScreen(q) || OutOfAnswersHere()) return;
                // Only where it cannot cost anyone: a server that holds early answers, and a signed-in person (a guest's
                // free answers are counted per day, and the server does not hold for guests).
                if (!_serverHoldsAnswers || UserSession.IsGuestSession || !UserSession.IsLoggedIn) return;
#if DEBUG
                // Developer builds only: the same recorded questions with and without asking early, for a before and after.
                if (Environment.GetEnvironmentVariable("REPLYSIS_AUTOTEST_NO_EARLY") == "1") return;
#endif
                // An early request is charged up front and refunded if unused. With the last couple of answers left, an
                // unused one could hold the very answer the real question needs for a few seconds (independent review,
                // 2026-11-29), and a burst of questions could use up the server's 12 a minute. Neither is worth the speed.
                if (!AutoTurnRules.CanAskEarly(UserSession.IsUnlimited, UserSession.Credits, _earlyAskTimes, DateTime.UtcNow)) return;

                string payloadJson = BuildAnswerPayload(q, ResumeTextBox.Text, out _);
                _earlyAskTimes.Enqueue(DateTime.UtcNow);
                while (_earlyAskTimes.Count > 20) _earlyAskTimes.Dequeue();
                var ask = new EarlyAsk { Payload = payloadJson, Transcript = transcript };
                ask.Response = SendAnswerPayloadAsync(payloadJson, ask.Cts.Token, ask.HoldId);
                _earlyAsk = ask;
                // The early request has the warm connection; the go-ahead needs another, opened now rather than then.
                _ = WarmBackendAsync();
                DebugWindow.Log("PREFETCH", "Asked early; used only if the question sent is the same.");
            }
            catch (Exception ex) { DebugWindow.Log("PREFETCH", $"Could not ask early: {ex.Message}"); }
        }

        private EarlyAsk? TakeEarlyAsk(string payloadJson)
        {
            var ask = _earlyAsk;
            if (ask == null) return null;
            if (string.Equals(ask.Payload, payloadJson, StringComparison.Ordinal) &&
                ask.Clock.ElapsedMilliseconds <= AutoTurnRules.PrefetchMaxAgeMs)
            {
                _earlyAsk = null;
                return ask;
            }
            DropEarlyAsk(string.Equals(ask.Payload, payloadJson, StringComparison.Ordinal)
                ? "too old" : "the question sent was different");
            return null;
        }

        /// <summary>Cancels an early request that was already taken off _earlyAsk and closes its connection when it lands.</summary>
        private static void CloseEarlyAsk(EarlyAsk ask)
        {
            try { ask.Cts.Cancel(); } catch { }
            _ = ask.Response.ContinueWith(t =>
            {
                if (t.Status == TaskStatus.RanToCompletion) t.Result?.Dispose();
                else _ = t.Exception;
                try { ask.Cts.Dispose(); } catch { }
            }, TaskScheduler.Default);
        }

        private void DropEarlyAsk(string reason)
        {
            var ask = _earlyAsk;
            if (ask == null) return;
            _earlyAsk = null;
            try { ask.Cts.Cancel(); } catch { }
            // Closing the response is what ends the connection, and with it the answer on the server.
            _ = ask.Response.ContinueWith(t =>
            {
                if (t.Status == TaskStatus.RanToCompletion) t.Result?.Dispose();
                else _ = t.Exception;   // observed, so a failed early request is not reported as unhandled
                try { ask.Cts.Dispose(); } catch { }
            }, TaskScheduler.Default);
            DebugWindow.Log("PREFETCH", $"Early request dropped after {ask.Clock.ElapsedMilliseconds}ms: {reason}.");
            // Its connection is closed with it; open a fresh one now so the next question does not pay for it.
            _ = WarmBackendAsync();
        }

        /// <summary>
        /// Whether StreamFromBackend would answer this from the screen. The same tests, without its side effect on the
        /// follow-up budget.
        /// </summary>
        private bool WouldAnswerFromScreen(string question) =>
            _watchScreenMode &&
            (PromptBuilder.RefersToScreen(question) ||
             (_screenFollowUpsLeft > 0 && LeansOnWhatCameBefore(question) && !PromptBuilder.IsPersonalQuestion(question)));

        private string BuildAnswerPayload(string question, string resume, out int messageCount)
        {
            PromptBuilder.SetContext(_liveHints, _companyName, _jobDescription);
            string resumeFacts = ResumeParser.ExtractFacts(resume);
            var messages = PromptBuilder.BuildMessages(resumeFacts, question, AutoModeEnabled);

            // The raw resume is no longer sent at all.
            //
            // The backend reads that field in one place only: a fallback for when
            // the client sends no messages array. This client always sends one,
            // and it already carries the curated resume facts, so the field was
            // uploaded with every question and dropped on arrival. Up to 30KB of
            // it, over a home connection, before the answer could even be asked
            // for.
            //
            // Auto mode had already stopped sending it for exactly this reason.
            // Manual mode, which is the default, kept paying for it every time.
            string transportResume = string.Empty;
            // No provider field. The backend chooses Cerebras and falls back to
            // Gemini; the field it still accepts is, in its own words, a label
            // that selects nothing, and this client was sending "groq" for
            // answers Cerebras wrote. Omitted rather than blanked: the server
            // reads it with textOrEmpty, so absent becomes its own default.
            var payload = new { question, resume = transportResume, messages };
            messageCount = messages.Count;
            return JsonSerializer.Serialize(payload);
        }

        private async Task<HttpResponseMessage> SendAnswerPayloadAsync(string payloadJson, System.Threading.CancellationToken ct,
                                                                       string? holdId = null)
        {
            // An hour-old token is rejected. The answer path has already waited for this; it is only a short look here.
            await UserSession.FreshEnoughForAnswerAsync(capMs: 500);

            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"{BackendUrl}/api/v1/interview/ask");
            if (!string.IsNullOrEmpty(UserSession.IdToken))
                request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");
            request.Headers.TryAddWithoutValidation("X-Device-Id", DeviceIdentity.Current);
            if (holdId != null) request.Headers.TryAddWithoutValidation("X-Answer-Hold", holdId);

            // Compressed: the prompt is 19 to 23 KB and its upload was the slowest, most erratic
            // part of an answer on a slow uplink (see RequestCompression).
            byte[] bodyBytes = Encoding.UTF8.GetBytes(payloadJson);
            bool compressed = !_serverRefusedCompression && RequestCompression.ShouldCompress(bodyBytes.Length);
            request.Content = compressed
                ? RequestCompression.Content(bodyBytes)
                : new StringContent(payloadJson, Encoding.UTF8, "application/json");
            DebugWindow.Log("AI", $"Upload {request.Content.Headers.ContentLength} bytes{(compressed ? " (compressed)" : "")}.");

            // Losing response headers does not prove the server did not charge.
            // Without server idempotency, automatic POST replay is unsafe.
                try
                {
                    var requestTimer = Stopwatch.StartNew();
                    HttpResponseMessage response = await _backendClient.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead, ct);

                    // A server that cannot read a compressed body says so before it does anything
                    // else, so before any charge, and asking again in plain is the one safe repeat.
                    if (compressed && RequestCompression.ServerRefusedCompression((int)response.StatusCode))
                    {
                        _serverRefusedCompression = true;
                        DebugWindow.Log("AI",
                            $"The server refused a compressed request (HTTP {(int)response.StatusCode}); sending it plain from now on.");
                        response.Dispose();
                        using var plain = CloneRequest(request, payloadJson);
                        requestTimer.Restart();
                        response = await _backendClient.SendAsync(
                            plain, HttpCompletionOption.ResponseHeadersRead, ct);
                        if (!RequestCompression.CompressionWasTheCause((int)response.StatusCode))
                        {
                            _serverRefusedCompression = false;
                            DebugWindow.Log("AI",
                                $"The plain copy was refused too (HTTP {(int)response.StatusCode}), so compression was not the cause; keeping it on.");
                        }
                    }
                    DebugWindow.Log("AI", $"Backend headers in {requestTimer.ElapsedMilliseconds}ms (HTTP {(int)response.StatusCode}).");
                    return response;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // User interrupted with Space. Let this propagate so AskAiAsync's
                    // cancellation catch stays silent instead of showing a fake 503 error.
                    throw;
                }
                catch (Exception ex)
                {
                    DebugWindow.Log("AI_ERR", $"{ex.GetType().Name}: {ex.Message}");
                }

            throw new BackendRequestException(
                AnswerDidNotGoThrough);
        }

        /// <summary>
        /// A fresh copy of a request, because an HttpRequestMessage that has been
        /// sent cannot be sent again: .NET disposes its content and throws on the
        /// second attempt, which would turn a retry into a different error.
        /// </summary>
        private static HttpRequestMessage CloneRequest(HttpRequestMessage original, string payloadJson)
        {
            var copy = new HttpRequestMessage(original.Method, original.RequestUri)
            {
                Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
            };
            foreach (var header in original.Headers)
                copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
            return copy;
        }

        private static async IAsyncEnumerable<string> StreamSseTokensAsync(
            HttpResponseMessage res,
            [EnumeratorCancellation] System.Threading.CancellationToken ct = default)
        {
            int responseLength = 0;
            using var stream = await res.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream);

            await foreach (string line in StreamLines.ReadAsync(reader, ct))
            {
                if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data: ")) continue;
                string data = line["data: ".Length..];
                if (data == "[DONE]") yield break;
                if (!TryReadSseToken(data, out string token, out bool isTerminal)) continue;

                int remaining = MaxAiResponseChars - responseLength;
                if (remaining <= 0)
                {
                    yield return "\n[Response truncated]";
                    yield break;
                }

                if (token.Length > remaining) token = token[..remaining];
                responseLength += token.Length;
                yield return token;

                if (isTerminal || responseLength >= MaxAiResponseChars)
                {
                    if (!isTerminal && responseLength >= MaxAiResponseChars)
                        yield return "\n[Response truncated]";
                    yield break;
                }
            }
        }

        // Turns a failed backend response into something worth reading. The status
        // code itself stays in the debug log: it means nothing to the person in the
        // middle of an interview, and every one of these cases is recoverable.
        private static string FriendlyBackendMessage(int status) => status switch
        {
            408 or 504 => "That took longer than expected. Press space to try again. Your balance will refresh automatically.",
            429        => "Too many requests in a short time. Wait a few seconds, then press space to try again.",
            503        => "The answer service is briefly unavailable. Your session is safe. Press space to try again.",
            _          => "We could not generate an answer this time. Press space to try again. Your balance will refresh automatically.",
        };

        private static bool TryReadSseToken(string data, out string token, out bool isTerminal)
        {
            token = "";
            isTerminal = false;

            try
            {
                using var doc = JsonDocument.Parse(data);
                if (doc.RootElement.TryGetProperty("error", out var error))
                {
                    // Words only when the server sent words (see ScreenAnalyzer.ParseSseToken).
                    string? said = error.ValueKind == JsonValueKind.String ? error.GetString()
                        : error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var msg)
                          && msg.ValueKind == JsonValueKind.String ? msg.GetString() : null;
                    // The answer path charges inside the stream, so running out arrives here, not as a 402.
                    if (PlanFacts.IsServerNoAnswersLeft(said))
                        throw new BackendRequestException(PlanFacts.OutOfAnswersMessage, noAnswersLeft: true);
                    throw new BackendRequestException(string.IsNullOrWhiteSpace(said)
                        ? "The answer service could not complete this request." : said);
                }

                if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
                    choices.GetArrayLength() == 0 ||
                    !choices[0].TryGetProperty("delta", out var delta) ||
                    !delta.TryGetProperty("content", out var content))
                    return false;

                token = content.GetString() ?? "";
                return !string.IsNullOrEmpty(token);
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>
        /// Words that do not survive being said out loud. Each maps to what a
        /// person would have used instead, chosen to keep the grammar intact so
        /// the swap is invisible rather than obviously patched.
        /// </summary>
        private static readonly (string Tell, string Plain)[] AiTellReplacements =
        {
            ("leverages",     "uses"),
            ("leveraging",    "using"),
            ("leverage",      "use"),
            ("utilizes",      "uses"),
            ("utilizing",     "using"),
            ("utilize",       "use"),
            ("facilitates",   "helps"),
            ("facilitate",    "help"),
            ("streamlines",   "speeds up"),
            ("streamline",    "speed up"),
            ("robust",        "solid"),
            ("seamless",      "smooth"),
            ("seamlessly",    "smoothly"),
            ("comprehensive", "complete"),
            ("myriad",        "many"),
            ("plethora",      "plenty"),
            ("pivotal",       "key"),
            ("holistic",      "overall"),
            ("cutting-edge",  "modern"),
            ("best-in-class", "best"),
            ("delve into",    "get into"),
            ("delve",         "dig"),
            ("showcase",      "show"),
            ("underscores",   "shows"),
            ("underscore",    "show"),
        };

        // Static and internal so the test project can call this one, rather than
        // a second copy of its rules. It touches no instance state.
        internal static string CleanAiOutput(string ans, bool allowClosingQuestion = false)
        {
            // Fences stay. They were stripped here because everything was shown in
            // one prose box and a stray ``` was just noise on screen. The code
            // panel needs them: they are how it knows where code starts and ends,
            // and removing them first put the code straight back into the
            // paragraph it was meant to be lifted out of.
            ans = ans.Trim();

            // Markdown cleanup runs over the prose and never over the code.
            //
            // These three rules used to run across the whole answer, fences and
            // all, and the emphasis characters they strip are ordinary syntax in
            // most languages. The italic rule matched from one asterisk to the
            // next and removed both, so a spoken answer that included
            // "ListNode* next = curr->next;" arrived with the pointer gone and
            // would not compile; the underscore rule had the same reach over
            // snake_case names sharing a line. The screen path had this exact
            // defect and it cost a long evening to find, because the server was
            // sending correct code and the damage happened after it arrived.
            // Both paths now share one implementation so neither can drift.
            ans = ScreenAnalyzer.TransformProseOnly(ans, prose =>
            {
                // List lines get the bullet the prompt asks for. The live model began 480 of 525 MORE TO SAY lines with
                // "- " and 21 with "* " (round 14, 2026-11-30), and both windows showed a column of dashes, which reads
                // as machine-made. Done before the emphasis rule, which would otherwise eat a leading asterisk.
                prose = Regex.Replace(prose, @"^([ \t]*)[-*+][ \t]+(?=\S)", "$1• ", RegexOptions.Multiline);
                // One shared implementation, not a second copy of the rule. The
                // copy that used to live here was not even the same rule - it
                // stripped one to three asterisks where the screen path stripped
                // two - and rules that are nearly the same in two places are how
                // a fix lands in one path and misses the other.
                return ScreenAnalyzer.StripEmphasis(prose);
            });

            // Rewrite the punctuation that most makes text read as AI-generated into
            // plain human writing. A long dash used mid-sentence as a break (word,
            // space, dash, space) becomes a comma the way most people actually write.
            // Only horizontal whitespace is matched so line breaks and bullets are
            // never merged; anything left (e.g. a tight number range like 2020–2023)
            // falls through to a plain hyphen.
            ans = ScreenAnalyzer.TransformProseOnly(ans, prose =>
            {
                prose = Regex.Replace(prose, @"(\S)[ \t]*[—–―][ \t]+", "$1, ");   // mid-sentence break -> comma
                prose = prose.Replace("—", "-").Replace("–", "-").Replace("―", "-");  // any remaining -> hyphen

                // The model also reaches for the non-breaking hyphen in compound
                // adjectives, writing statically‑typed and key‑value. It is not a dash
                // so the rules above never saw it, and it renders as a hyphen that
                // refuses to wrap, which pushes a long compound onto its own line in
                // the compact overlay. The figure dash and the minus sign turn up in
                // numbers for the same reason.
                prose = prose.Replace("‑", "-").Replace("‒", "-").Replace("−", "-");

                // Written-only marks that trip someone reading aloud (owner, 2026-09-28:
                // "the user has to speak by reading from the screen"). A semicolon
                // survived the prompt's own rule in a live answer ("checks the bucket;
                // if a token is available"). Code is untouched: this is prose only.
                prose = Regex.Replace(prose, @";[ \t]+(\p{Ll})", m => ". " + char.ToUpperInvariant(m.Groups[1].Value[0]));
                prose = Regex.Replace(prose, @";[ \t]+", ". ");
                prose = Regex.Replace(prose, @"\be\.g\.,?[ \t]*", "for example ", RegexOptions.IgnoreCase);
                prose = Regex.Replace(prose, @"\bi\.e\.,?[ \t]*", "that is, ", RegexOptions.IgnoreCase);
                prose = Regex.Replace(prose, @",\s*,", ",");           // collapse accidental double commas
                return prose;
            });

            // Drop an opening callback to something that was never said.
            //
            // Shown the previous turn as context, the model reaches for
            // continuity it has not earned: "Yeah so like I mentioned, Java is a
            // statically typed language" as the very first answer about Java. The
            // one person who cannot be fooled by that is the interviewer, who
            // knows exactly what was said, and it reads as evasion or as not
            // listening.
            //
            // Stripped here as well as forbidden in the prompt, because this
            // arrives mid-sentence in a live interview and a rule the model can
            // quietly ignore is not enough on its own.
            ans = Regex.Replace(
                ans,
                @"^\s*(?:yeah[,\s]+|yes[,\s]+|so[,\s]+|well[,\s]+|right[,\s]+)*" +
                @"(?:so\s+)?(?:like|as)\s+(?:i|I)\s+(?:mentioned|said|noted|touched on|explained)" +
                @"(?:\s+(?:earlier|before|already|just now))?\s*[,:]?\s*",
                "",
                RegexOptions.IgnoreCase);

            // Swap the words that give a machine away.
            //
            // The prompt forbids these, and a prompt is a request. This runs on
            // the finished answer, so the interviewer never hears "leverage" or
            // "robust" because one instruction out of forty got less attention.
            // Every replacement is the plain word a person would have said, so
            // the sentence still reads correctly after the swap.
            // Word swaps and whitespace tidying are prose work, so they run on the
            // prose only.
            //
            // Collapsing runs of whitespace is the dangerous one: applied to a
            // whole answer it rewrites every indented line of code to a single
            // leading space, so a class arrives flattened against the left margin
            // and is unreadable in the panel the candidate is about to paste
            // from. The word swaps are the same kind of reach - a variable
            // legitimately named "robust" or "leverage" would be renamed inside
            // working code by a rule written for spoken English.
            ans = ScreenAnalyzer.TransformProseOnly(ans, prose =>
            {
                foreach (var (tell, plain) in AiTellReplacements)
                    prose = Regex.Replace(prose, $@"\b{Regex.Escape(tell)}\b", plain, RegexOptions.IgnoreCase);

                prose = Regex.Replace(prose, @"[ \t]{2,}", " ");   // collapse doubled spaces
                return prose;
            });

            // Re-capitalise whatever now starts the answer.
            if (ans.Length > 0 && char.IsLower(ans[0]))
                ans = char.ToUpper(ans[0]) + ans[1..];

            ans = ans.Replace("\r\n", "\n").Replace("\r", "\n");

            // Normalise the depth section's bullets.
            //
            // Asked for a bullet the model reaches for a hyphen, which reads as a
            // dash mid-sentence rather than as a list, and the whole point of this
            // section is being scannable in one glance while somebody is talking.
            // Only lines after the MORE TO SAY marker are touched, so a hyphen
            // inside the spoken answer above stays a hyphen.
            int moreAt = ans.IndexOf("MORE TO SAY", StringComparison.OrdinalIgnoreCase);
            if (moreAt >= 0)
            {
                string head = ans[..moreAt];
                // Prose only. A code line that begins with - or * is not a bullet,
                // and rewriting it to one silently edits code the candidate is
                // about to paste — a pointer declaration, a decrement, a comment.
                string tail = ScreenAnalyzer.TransformProseOnly(ans[moreAt..], prose =>
                    // A model line that already starts "• " or "- • " came out "• •" (owner's session, 2026-12-14).
                    Regex.Replace(prose, @"(?m)^[ \t]*(?:[-*–—•][ \t]+)+", "• "));
                ans = head + tail;
            }
            ans = Regex.Replace(ans, @"\n{3,}", "\n\n");

            // An answer stops on its last point. "Let me know if you'd like more" and a question handed back to the
            // interviewer are taken off the end (see AnswerClosers); a closing question stays only when the
            // interviewer has just invited the candidate's questions.
            ans = AnswerClosers.StripTrailingOffer(ans.Trim(), allowClosingQuestion);
            // A MORE TO SAY heading with nothing under it is taken off: short screening answers on the live model ended with
            // the bare heading 3 times in 13 (round 40), shown as a capitals label over nothing.
            ans = Regex.Replace(ans.Trim(), @"\s*\bMORE TO SAY\b[ \t:]*$", "", RegexOptions.IgnoreCase);
            return ans.Trim();
        }

        private void StopThinkingUi()
        {
            // If the timer was still ticking (error before any token), the overlay
            // is stuck showing "Thinking..." dots — clear them now.
            bool wasThinking = thinkingTimer?.IsEnabled == true;
            thinkingTimer?.Stop();
            ThinkingPanel.Visibility     = Visibility.Collapsed;
            ThinkingHintLabel.Visibility = Visibility.Visible;
            ThinkingLabel.Text           = "Thinking...";
            isProcessing       = false;
            _isScreenAnalyzing = false;
            if (_isCameraMode && wasThinking && answerWindow != null)
                answerWindow.UpdateAnswer(""); // clear stuck thinking dots
            UpdateMicUi();
        }

        // ══════════════════════════════════════════════════════════════════════
        // SESSION
        // ══════════════════════════════════════════════════════════════════════
        private async Task StartNewSessionAsync()
        {
            ResetScreenSession();
            // Deduplication and continuation state belongs to one interview only.
            _lastAutoSubmittedQuestion = "";
            _previousAutoSubmittedQuestion = "";
            _lastAutoRejectedTranscript = "";
            _lastAutoSubmittedFragment = "";
            _autoContinuationPrefix = "";
            _lastAutoSubmitUtc = DateTime.MinValue;
            _autoFirstWordsAfterSubmitUtc = DateTime.MinValue;
            _continuationChainStartedUtc = DateTime.MinValue;
            _continuationCount = 0;
            ResetAutoTurnDetection();
            await CloudSessionSync.ResetSessionAsync();
            // Find next available session number
            while (File.Exists(Path.Combine(AppDataFolder, "interview_" + sessionNumber + ".txt")))
                sessionNumber++;
            sessionLogPath = Path.Combine(AppDataFolder, "interview_" + sessionNumber + ".txt");
            _recordingSessionId = Guid.NewGuid().ToString("N");

            // Write header with timestamp so the Sessions window can parse it
            string header = $"SESSION {sessionNumber} | {SettingsWindow.GetActiveModelId()} | {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}" + SessionAccount.HeaderSuffix(UserSession.UserId);
            try
            {
                SecureDataProtector.WriteProtectedFile(sessionLogPath, header + "\n\n");
                File.WriteAllText(RecordingIdPath, _recordingSessionId);
                File.WriteAllText(RecordingSessionNumberPath, sessionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
                // Record only when the user turned on Save session audio. It used to
                // run for every session with nothing asking for it and nothing
                // playing it back. The flag is removed otherwise, so one left by a
                // crash cannot start a recording nobody asked for.
                _savingSessionAudio = SettingsWindow.GetSaveSessionAudio();
                string recordFlag = Path.Combine(AppDataFolder, "record.flag");
                if (_savingSessionAudio) File.WriteAllText(recordFlag, "1");
                else if (File.Exists(recordFlag)) File.Delete(recordFlag);
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SESSION", $"Could not create session log: {ex.Message}");
                sessionLogPath = "";
                return;
            }
            isRecording = true;

            // Clear conversation history for a fresh session
            PromptBuilder.ClearHistory();
            LockResume();
            PromptBuilder.SetContext(_liveHints, _companyName, _jobDescription);

            // The session is ready, but its visible timer and pin wait until the
            // interview really starts (the first listen action).
            _sessionSeconds = 0;
            SessionTimerLabel.Text = "0:00";
            SessionTimerBadge.Visibility = Visibility.Collapsed;
            _sessionTimer?.Stop();
            _interviewStarted = false;
            AlwaysReady.HoldAwake(false);
            PresenceTracker.SetListening(false);
            ApplyKeepOnTop();
            DebugWindow.Log("SESSION", $"Prepared session #{sessionNumber}");
        }

        /// <summary>
        /// A successful SSE connection is not the same thing as a delivered answer.
        /// Providers sometimes emit one formatting chunk (a newline, a bullet, or
        /// punctuation) and then close cleanly. The old client counted that as one
        /// token, hid the thinking state, and logged "Done" while the answer panel
        /// was effectively blank. Require at least one real letter or number before
        /// accepting the stream; short legitimate answers such as "C" or "No" still
        /// pass, while formatting-only chunks trigger the safe one-time retry.
        /// </summary>
        internal static bool HasUsableAiAnswer(string? answer) =>
            !string.IsNullOrWhiteSpace(answer) &&
            Regex.IsMatch(answer, @"[\p{L}\p{N}]");

        internal static bool TryParseWorkingMicrophone(
            string? engineLine, out int index, out string name)
        {
            index = -1;
            name = "";
            if (string.IsNullOrWhiteSpace(engineLine)) return false;

            Match match = Regex.Match(
                engineLine,
                @"^>>> MIC SWITCHED \[(\d+)\] (.+?) \(peak \d+\)$",
                RegexOptions.CultureInvariant);
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out index))
                return false;

            name = match.Groups[2].Value.Trim();
            return index >= 0 && name.Length > 0;
        }

        private void BeginInterviewPresentation()
        {
            if (_interviewStarted) return;
            _interviewStarted = true;
            AlwaysReady.HoldAwake(true);
            // Phone only: hidden once Start has finished setting up, so the answers are seen only in the phone app.
            if (SettingsWindow.LoadConfig().PhoneOnly)
                Dispatcher.BeginInvoke(() => SetPhoneOnlyHidden(true, "Start with phone only on"),
                    System.Windows.Threading.DispatcherPriority.Background);
            PresenceTracker.SetListening(true);
            _tailMergesThisInterview = 0;
            _wordsHeardThisInterview = false;
            _interviewSilentTipShown = false;
            if (_watchScreenMode) StartPreparedShots();
            else DebugWindow.Log("SCREEN", "Watching the screen is off in Settings; screen questions and F8 read the screen when asked.");
            _sessionSeconds = 0;
            SessionTimerLabel.Text = "0:00";
            SessionTimerBadge.Visibility = Visibility.Visible;
            _sessionTimer?.Stop();
            _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _sessionTimer.Tick += (s, e) =>
            {
                _sessionSeconds++;
                int minutes = _sessionSeconds / 60, seconds = _sessionSeconds % 60;
                SessionTimerLabel.Text = $"{minutes}:{seconds:D2}";
            };
            _sessionTimer.Start();
            ApplyKeepOnTop();
            DebugWindow.Log("SESSION", "Interview started");
        }

        // Trailing marker in a session log holding the elapsed seconds.
        // The sessions panel reads it; kept in one place so both sides agree.
        internal const string SessionDurationTag = "DURATION_SECONDS:";

        /// <summary>
        /// Serialises session-log writes onto one background worker.
        ///
        /// The file is encrypted as a whole, so appending a turn means decrypting
        /// all of it, concatenating, and encrypting all of it again. That ran on
        /// the UI thread at the end of every answer, and its cost grows with the
        /// length of the interview: by the fortieth question the app was
        /// decrypting and re-encrypting the entire transcript before it could
        /// repaint, during the interview it was recording.
        ///
        /// Queue insertion happens on the UI thread; the same worker writes
        /// answers and the final duration marker, and is drained on shutdown.
        /// </summary>
        private static readonly OrderedSessionWriter _sessionWriter = new();

        private void AppendToSessionLog(string q, string a)
        {
            string path = sessionLogPath;
            if (!string.IsNullOrEmpty(path))
            {
                _ = _sessionWriter.Enqueue(() =>
                {
                    try
                    {
                        string content = SecureDataProtector.ReadProtectedFile(path);
                        SecureDataProtector.WriteProtectedFile(path, content + $"Q: {q}\nA: {a}\n\n");
                    }
                    catch (Exception ex) { DebugWindow.Log("SESSION", $"Log write failed: {ex.Message}"); }
                });
            }
            _ = CloudSessionSync.SyncTurnAsync(q, a, ResumeTextBox.Text, _sessionSeconds);
        }

        private void EndSession()
        {
            // Finishing means all proactive screen activity stops now. Merely
            // clearing the prepared image left the timer alive, so it captured
            // the desktop again while Past Sessions was open. Stop increments
            // the generation too, invalidating any capture already in flight.
            StopPreparedShots();
            try
            {
                string f = Path.Combine(AppDataFolder, "record.flag");
                if (File.Exists(f)) File.Delete(f);
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SESSION", $"Could not stop recording: {ex.Message}");
            }
            isRecording = false;

            // Stamp how long the interview ran so the session report can show it.
            // Written as a trailing line, so session files from older builds stay readable.
            if (!string.IsNullOrEmpty(sessionLogPath) && _sessionSeconds > 0)
            {
                string completedPath = sessionLogPath;
                int completedSeconds = _sessionSeconds;
                _ = _sessionWriter.Enqueue(() =>
                {
                    try
                    {
                        string content = SecureDataProtector.ReadProtectedFile(completedPath);
                        if (!content.Contains(SessionDurationTag))
                            SecureDataProtector.WriteProtectedFile(
                                completedPath, content + SessionDurationTag + " " + completedSeconds + "\n");
                    }
                    catch (Exception ex) { DebugWindow.Log("SESSION", $"Could not record duration: {ex.Message}"); }
                });
            }

            sessionLogPath = "";

            // Stop and hide session timer
            _sessionTimer?.Stop();
            SessionTimerBadge.Visibility = Visibility.Collapsed;
            _interviewStarted = false;
            AlwaysReady.HoldAwake(false);
            PresenceTracker.SetListening(false);
            ApplyKeepOnTop();
            PromptBuilder.ClearHistory();
            UnlockResume();
            DebugWindow.Log("SESSION", "Session ended");
        }

        private readonly record struct SessionFinalizationResult(
            int SessionNumber,
            bool HadSession,
            bool TranscriptSaved,
            bool AudioExpected,
            bool AudioSaved,
            bool CloudFinished);

        /// <summary>
        /// The single session-finalization path. Session state is captured before
        /// EndSession clears it, then transcript, audio and queued cloud writes are
        /// allowed to finish before callers move to another session or identity.
        /// </summary>
        private async Task<SessionFinalizationResult> FinalizeSessionAsync(
            int recordingTimeoutMs = RecordingSaveTimeoutMs,
            int cloudTimeoutMs = 5_000)
        {
            int completedSession = sessionNumber;
            bool hadSession = isRecording;
            bool audioExpected = isRecording && _savingSessionAudio;
            string recordingId = _recordingSessionId;

            EndSession();

            bool transcriptSaved = await Task.Run(
                () => _sessionWriter.Drain(TimeSpan.FromSeconds(5)));

            bool audioSaved = !audioExpected;
            if (audioExpected && await WaitForRecordingSaveAsync(recordingId, recordingTimeoutMs))
            {
                ProtectRecording(completedSession);
                audioSaved = !File.Exists(Path.Combine(AppDataFolder, $"interview_{completedSession}.wav"));
            }

            bool cloudFinished = false;
            try
            {
                using var timeout = new CancellationTokenSource(cloudTimeoutMs);
                await CloudSessionSync.DrainAsync(timeout.Token);
                cloudFinished = true;
            }
            catch (OperationCanceledException)
            {
                DebugWindow.Log("CLOUD_SYNC", "Timed out waiting for queued session backup.");
            }

            return new SessionFinalizationResult(
                completedSession, hadSession, transcriptSaved,
                audioExpected, audioSaved, cloudFinished);
        }

        // ══════════════════════════════════════════════════════════════════════
        // UI
        // ══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Shows past sessions over the interview screen.
        ///
        /// This used to open a second window. One window means one taskbar
        /// entry, nothing to lose behind another app, and - the reason that
        /// decided it - one fewer surface to keep hidden from a screen capture
        /// while a screen is being shared.
        /// </summary>
        private void SessionsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (SessionsPanelHost == null) return;

            if (SessionsPanelHost.Visibility == Visibility.Visible)
            {
                CloseSessionsPanel();
                return;
            }

            if (!_sessionsPanelWired)
            {
                SessionsPanelHost.CloseRequested += CloseSessionsPanel;
                _sessionsPanelWired = true;
            }

            // Past Sessions is a review surface, not a live interview surface.
            // Never keep preparing or uploading screenshots behind it.
            StopPreparedShots();

            // A real view switch: the interview screen is hidden, not covered.
            //
            // Layering the panel on top and relying on its background to hide
            // what was underneath left both visible at once - the panel is
            // translucent by design, so the interview screen showed straight
            // through it and clicking Past Sessions looked like it did nothing.
            if (InterviewContent != null) InterviewContent.Visibility = Visibility.Collapsed;
            SessionsPanelHost.Visibility = Visibility.Visible;
            SessionsPanelHost.Open();
        }

        private bool _sessionsPanelWired;

        private void CloseSessionsPanel()
        {
            if (SessionsPanelHost != null)
                SessionsPanelHost.Visibility = Visibility.Collapsed;
            if (InterviewContent != null)
                InterviewContent.Visibility = Visibility.Visible;
            if (_interviewStarted && _watchScreenMode)
                StartPreparedShots();
        }

        private string _emptyHintKey = "";

        /// <summary>
        /// The words shown before the first question, in the answer area and the
        /// Interviewer panel. They described Manual ("Press SPACE to start
        /// listening") even with Auto on, where Space does nothing, so a tester
        /// in Auto was told to do something that could not work.
        /// </summary>
        private void UpdateEmptyStateHints()
        {
            if (AiAnswerHint == null || TranscriptHintText == null) return;
            bool practice = PracticeAudioOn;
            var problem = CurrentProblem();
            string key = problem is { } pk ? "problem:" + pk
                       : !AutoModeEnabled ? "manual"
                       : _autoPausedForIdle ? "paused"
                       : !_engineOnline ? "starting"
                       : practice ? "auto-practice" : "auto-interview";
            if (key == _emptyHintKey) return;
            _emptyHintKey = key;

            AiAnswerHint.Inlines.Clear();
            // Dimmer than an answer on purpose: this is a hint, and must never be mistaken for one.
            var white = new SolidColorBrush(Color.FromRgb(0xB4, 0xC0, 0xD0));
            switch (key)
            {
                case var k when k.StartsWith("problem:", StringComparison.Ordinal):
                {
                    var d = ListeningProblems.Describe(problem!.Value);
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run(d.Title + ". ") { FontWeight = FontWeights.SemiBold, Foreground = white });
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run(d.Body));
                    TranscriptHintText.Text = d.Label.Substring(0, 1) + d.Label.Substring(1).ToLowerInvariant();
                    break;
                }
                case "manual":
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("Press "));
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("SPACE") { FontWeight = FontWeights.SemiBold, Foreground = white });
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run(" to start listening, then "));
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("SPACE") { FontWeight = FontWeights.SemiBold, Foreground = white });
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run(" again to get your answer."));
                    TranscriptHintText.Text = "Conversation will appear here";
                    break;
                case "paused":
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("Auto is paused after a long silence. "));
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("Click the mic") { FontWeight = FontWeights.SemiBold, Foreground = white });
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run(" to listen again."));
                    TranscriptHintText.Text = "Paused";
                    break;
                case "starting":
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("Starting the audio. Auto will begin listening in a moment."));
                    TranscriptHintText.Text = "Connecting to your audio";
                    break;
                case "auto-practice":
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("Auto is on. When the interviewer "));
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("asks a question") { FontWeight = FontWeights.SemiBold, Foreground = white });
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run(", the answer appears here on its own. Practising alone? Ask out loud. If it has not answered, press "));
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("SPACE") { FontWeight = FontWeights.SemiBold, Foreground = white });
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run(" to answer right away."));
                    TranscriptHintText.Text = "Listening to your microphone and computer audio";
                    break;
                default:
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("Auto is on. When the interviewer "));
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("asks a question in your meeting") { FontWeight = FontWeights.SemiBold, Foreground = white });
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run(", the answer appears here on its own. If an answer does not come, press "));
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("SPACE") { FontWeight = FontWeights.SemiBold, Foreground = white });
                    AiAnswerHint.Inlines.Add(new System.Windows.Documents.Run("."));
                    TranscriptHintText.Text = "Listening for the interviewer on your computer audio";
                    break;
            }
        }

        private void UpdateMicUi()
        {
            Color c; string label;
            if (isProcessing) { c = Colors.Orange; label = "THINKING"; }
            else if (isListening) { c = Colors.LimeGreen; label = "LISTENING"; }
            else if (!_engineOnline && UserSession.SpeechmaticsLastStatusCode == 402)
            {
                // Two limits, two messages. "NO CREDITS" beside a badge showing
                // two thousand credits reads as a bug rather than a limit.
                c = Color.FromRgb(239, 68, 68);
                label = UserSession.SpeechmaticsOutOfListeningTime
                    ? "MONTHLY LIMIT"
                    : "NO ANSWERS";
            }
            else if (!_engineOnline && UserSession.SpeechmaticsLastStatusCode == 401)
            {
                c = Color.FromRgb(239, 68, 68);
                label = "SIGN IN";
            }
            else if (!_engineOnline && UserSession.SpeechmaticsLastStatusCode is 502 or 503)
            {
                c = Color.FromRgb(239, 68, 68);
                label = "SERVICE OFFLINE";
            }
            // Engine still handshaking with Speechmatics — it literally can't hear yet,
            // so tell the user to wait a moment rather than letting them speak into a void.
            else if (!_engineOnline && DateTime.UtcNow < UserSession.SpeechmaticsRetryAfterUtc)
            {
                // A bare "WAITING" is indistinguishable from the app being idle,
                // and this state can last the best part of an hour. Someone sat
                // pressing Space and speaking into it, with nothing on screen
                // saying the speech service had not started. Counting down at
                // least says it is a wait with an end.
                var left = UserSession.SpeechmaticsRetryAfterUtc - DateTime.UtcNow;
                c = Color.FromRgb(245, 178, 60);
                label = left.TotalMinutes >= 1
                    ? $"WAITING {(int)left.TotalMinutes}m"
                    : $"WAITING {Math.Max(1, (int)left.TotalSeconds)}s";
            }
            // Backing off between restart attempts. Distinct from CONNECTING so a
            // first connection is not confused with a recovery that is already
            // several attempts in.
            else if (!_engineOnline && _engineRestartCount > 0 && DateTime.UtcNow < _nextEngineRestartUtc)
            {
                c = Color.FromRgb(245, 178, 60);
                label = "RETRYING";
            }
            // The engine gave up and said why. Shown before the connecting and
            // stalled branches, because a machine with no microphone is not
            // connecting to anything and never was.
            else if (_engineAuthFailed
                     && _engineFatalReason.StartsWith("No microphone", StringComparison.Ordinal))
            {
                c = Color.FromRgb(239, 68, 68);
                label = "NO MICROPHONE";
                MicBtn.ToolTip = _engineFatalReason;
            }
            // A connection that has exceeded the startup allowance is a real
            // failure and remains visible. Ordinary startup itself stays MUTED.
            //
            // This was a bare "CONNECTING" with no time limit, so an engine that
            // started and never reached the speech service looked identical at
            // four seconds and at four minutes. On a shop-floor machine whose
            // network blocked the websocket it simply said connecting, forever,
            // and there was no way to find out that it never would.
            else if (SpeechHealth.ConnectionStalled(_engineOnline, DateTime.UtcNow, ConnectionWaitBeganUtc)
                     && !SpeechProviderAtFault() && !EngineCannotStart)
            {
                c = Color.FromRgb(239, 68, 68);
                label = "NO SPEECH SERVICE";
                MicBtn.ToolTip = ListeningProblems.Describe(ListeningProblems.Kind.NoSpeechService).Body;
            }
            // Auto is never "muted" from the user's point of view: it is starting,
            // paused, or about to listen again. A red MUTED after choosing
            // Interview (the audio restarts for a moment) read as broken.
            else if (AutoModeEnabled && _autoPausedForIdle) { c = Color.FromRgb(245, 178, 60); label = "PAUSED"; }
            else if (AutoModeEnabled && !_engineOnline) { c = Color.FromRgb(245, 178, 60); label = "STARTING"; }
            else if (AutoModeEnabled && !_inSetupStep) { c = Color.FromRgb(245, 178, 60); label = "GETTING READY"; }
            else if (!_engineOnline) { c = Color.FromRgb(239, 68, 68); label = "MUTED"; }
            else if (isMuted) { c = Color.FromRgb(239, 68, 68); label = "MUTED"; }
            else { c = Color.FromRgb(239, 68, 68); label = isRecording && _savingSessionAudio ? "RECORDING" : "LISTENING"; }

            // These two are the only labels that set a tooltip; left set, it kept saying so after speech came back.
            if (label is not "NO SPEECH SERVICE" and not "NO MICROPHONE") MicBtn.ToolTip = null;

            var brush = new SolidColorBrush(c);
            MicIndicator.Fill = brush;
            MicGlow.Color = c;
            MicBtn.BorderBrush = brush;
            MicIndicatorText.Text = label;

            // Anything that stops it hearing gets an explanation in words, once.
            // A transient reconnect does not: it clears itself in seconds.
            var problem = CurrentProblem();
            if (problem is null) { _problemsShown.Clear(); HideProblemBannerIfShowing(); }
            else if (problem != ListeningProblems.Kind.WaitingToReconnect) ShowProblemOnce(problem.Value);
            UpdateEmptyStateHints();

            // Premium: tint the whole status pill + a soft halo to match the state color,
            // with state-coloured (lightened) text — so MUTED reads red, LISTENING green, etc.
            try
            {
                Color lite = Color.FromRgb(
                    (byte)(c.R + (255 - c.R) * 0.45),
                    (byte)(c.G + (255 - c.G) * 0.45),
                    (byte)(c.B + (255 - c.B) * 0.45));
                // The status no longer sits in its own bordered box: the mic beside it
                // already shows the same state as a coloured ring and glow, so a second
                // tinted container repeated it and read as another button in the row.
                // The dot and the state-coloured text carry it now.
                MicIndicatorText.Foreground = new SolidColorBrush(lite);
                if (MicPillGlow != null) { MicPillGlow.Opacity = 0; }
            }
            catch { }

            // A soft "breathing" glow when listening starts, then a steady glow.
            //
            // It used to breathe for as long as the app was listening, which is the
            // whole interview. That is the most expensive thing this window can do:
            // AllowsTransparency makes Windows render it in software and push the
            // entire surface every frame, so an animation costs roughly one percent
            // of a CPU core per frame per second no matter how small it is.
            // Measured: listening cost 28.6% of a core with the glow breathing and
            // 8% without, on a window that also captures the screen and runs a
            // speech engine. An hour of that is battery a candidate may need.
            //
            // Three breaths, not forever. The movement says the state changed, which
            // is the moment it carries information; after that a steady glow says
            // the same thing for free. The base value is set first, so when the
            // animation stops the property settles there by itself.
            if (isListening)
            {
                // Kept within the header row. At 26 the halo reached 13px past the
                // button on every side, more than the row could show, so while
                // listening the glow and the ring under it were sliced flat by the
                // window edge. The breathing still reads at this range.
                MicGlow.BlurRadius = 10;
                var pulse = new System.Windows.Media.Animation.DoubleAnimation
                {
                    From = 6,
                    To = 12,
                    Duration = TimeSpan.FromMilliseconds(950),
                    AutoReverse = true,
                    RepeatBehavior = new System.Windows.Media.Animation.RepeatBehavior(3),
                    FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop,
                    EasingFunction = new System.Windows.Media.Animation.SineEase
                    {
                        EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut
                    }
                };
                MicGlow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty, pulse);
            }
            else
            {
                // Stop any running pulse, then settle on a static glow for the state.
                MicGlow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty, null);
                MicGlow.BlurRadius = isProcessing ? 12 : 0;
            }

            if (answerWindow != null) answerWindow.UpdateMicState(isListening, isProcessing);
        }

        /// <summary>Poll fast while listening, slowly while idle.</summary>
        private void ApplyTranscriptPollRate()
        {
            if (transcriptTimer == null) return;
            int wanted = (isListening || isProcessing || _flushing) ? TranscriptPollMs : TranscriptIdlePollMs;
            if ((int)transcriptTimer.Interval.TotalMilliseconds != wanted)
                transcriptTimer.Interval = TimeSpan.FromMilliseconds(wanted);
        }

        private void UpdateTranscript()
        {
            ApplyTranscriptPollRate();
            // Auto mode continuously returns to listening after each answer. It uses the
            // existing transcript only; no microphone, engine or provider behavior changes.
            if (AutoModeEnabled && !isListening && !isProcessing && !_flushing)
            {
                StartAutoListeningIfReady();
                return;
            }

            // Capture stays open while an answer streams, but this loop only
            // started reading again once the answer finished. The interviewer's
            // "and full time", said a second after the question, was therefore
            // timestamped several seconds late and no longer counted as the rest
            // of the question. Note when new words first appear, even mid-answer.
            if (AutoModeEnabled && !isListening && isProcessing && _preserveAutoCapture &&
                _autoFirstWordsAfterSubmitUtc < _lastAutoSubmitUtc &&
                !string.IsNullOrWhiteSpace(ReadLatestTxtSafe()))
                _autoFirstWordsAfterSubmitUtc = DateTime.UtcNow;

            if (!isListening) return;

            // Briefly suppress stale engine output right after unmute so the tail of a
            // previous utterance can't flash before reset.flag takes effect. 4 ticks at
            // the 60ms poll ≈ 240ms — long enough for the reset to land, short enough that
            // your live words show almost immediately for a real-time feel.
            if (_justStartedListening)
            {
                _listenStartTicks++;
                // An Auto restart is not a new visible turn yet. Clearing here made
                // the question disappear as soon as its answer arrived.
                if (!AutoModeEnabled)
                    SetTranscript("");      // force blank during suppression
                if (_listenStartTicks >= 4) _justStartedListening = false;
                return;
            }

            try
            {
                string text = ReadLatestTxtSafe();
                if (AutoModeEnabled && text != _autoLastTranscript &&
                    !string.IsNullOrEmpty(_autoRejectedRaw) &&
                    string.Equals(_autoRejectedTranscript, _autoLastTranscript, StringComparison.Ordinal) &&
                    DateTime.UtcNow - _autoTranscriptChangedUtc >= AutoTurnRules.StaleRejectedSpeechPause)
                {
                    _consumedBeforeSetAside = _autoCaptureConsumedText;
                    _setAsideUtc = DateTime.UtcNow;
                    _autoCaptureConsumedText = _autoRejectedRaw;
                    _autoRejectedRaw = "";
                    _autoRejectedTranscript = "";
                    text = ReadLatestTxtSafe();
                    DebugWindow.Log("AUTO", "New speech after a pause; set aside earlier words that were not a question.");
                }
                bool autoTranscriptChanged = AutoModeEnabled && text != _autoLastTranscript;
                bool displayChanged = text != _transcriptTarget;
                bool holdCompletedAutoQuestion = AutoTurnRules.HoldCompletedQuestionOnEmptyRestart(
                    AutoModeEnabled, _transcriptTarget, text);

                if (autoTranscriptChanged && !string.IsNullOrWhiteSpace(text) &&
                    string.IsNullOrWhiteSpace(_autoLastTranscript) &&
                    _autoFirstWordsAfterSubmitUtc < _lastAutoSubmitUtc)
                    _autoFirstWordsAfterSubmitUtc = DateTime.UtcNow;

                if (displayChanged && !holdCompletedAutoQuestion)
                {
                    SetTranscript(text);
                    TranscriptHint.Visibility = string.IsNullOrWhiteSpace(_displayTarget) ? Visibility.Visible : Visibility.Collapsed;
                    TranscriptScroll.ScrollToBottom();
                    if (_isCameraMode && answerWindow != null)
                        answerWindow.UpdateQuestion(_displayTarget);
                }

                if ((AutoModeEnabled ? autoTranscriptChanged : displayChanged) &&
                    !string.IsNullOrWhiteSpace(text))
                {
                    // Speech arriving is speech arriving, whichever mode is on.
                    // The idle timer used to read _autoTranscriptChangedUtc, which
                    // only Auto winds, so in Press Space mode it saw silence while
                    // somebody was talking and would cut the microphone off three
                    // minutes into a long answer.
                    _lastSpeechHeardUtc = DateTime.UtcNow;
                    _heardAnythingThisSession = true;
                    _wordsHeardThisInterview = true;
                }

                if (autoTranscriptChanged)
                {
                    if (!string.IsNullOrWhiteSpace(text))
                        NoteAutoSpeechPace(DateTime.UtcNow);
                    _autoLastTranscript = text;
                    _autoTranscriptChangedUtc = DateTime.UtcNow;
                }

                if (AutoModeEnabled)
                    TrySubmitAutomaticTurn(_autoLastTranscript);
            }
            catch (Exception ex) { DebugWindow.Log("TRANSCRIPT", $"UpdateTranscript failed: {ex.Message}"); }
        }

        private string ReadLatestTxtSafe()
        {
            string path = Path.Combine(AppDataFolder, "latest.txt");
            for (int i = 0; i < TranscriptRetryCount; i++)
            {
                try
                {
                    // FileShare.Delete allows Python's os.replace() atomic rename to succeed
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                                                  FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs, System.Text.Encoding.UTF8);
                    string captured = sr.ReadToEnd();
                    _lastRawTranscriptRead = captured;
                    if (AutoModeEnabled && !string.IsNullOrWhiteSpace(_autoCaptureConsumedText))
                        return _unconsumedTail.Get(captured, _autoCaptureConsumedText);
                    return captured;
                }
                catch { }
            }
            return _transcriptTarget;
        }

        // ══════════════════════════════════════════════════════════════════════
        // THE TRANSCRIPT TYPES ITSELF OUT
        //
        // Words used to appear in whole phrases, each time the speech service sent a new
        // version of the sentence, which reads as lag even when it is not. They now type
        // in at speed, a few characters every frame, and never fall more than about a
        // third of a second behind what was actually heard. Everything that decides
        // anything (Auto, what is sent to the model) reads _transcriptTarget, the real
        // text, never the part typed so far.
        // ══════════════════════════════════════════════════════════════════════
        private string _transcriptTarget = "";
        private string _displayTarget = "";     // what the panel types toward: the real text, less the candidate's own words
        private DispatcherTimer? _typerTimer;   // the safety net: keeps typing when no frames are being drawn
        private bool _typerOnFrames;            // stepping once per drawn frame, the smooth way
        private long _typerLastStamp;

        private void SetTranscript(string text)
        {
            text ??= "";
            _transcriptTarget = text;
            // The phone shows the interviewer only. Words the engine puts down to the microphone are the candidate, or a
            // TV and voices in the room (owner, 2026-10-25), and the phone has no use for either.
            bool held = _voiceSplit.HoldDisplay;
            bool candidateSpeaking = (_lastTurnSource == "candidate" && !_voiceSplit.Unsure) || held;
            CompanionLink.Heard(_lastTurnSource == "candidate" || held ? "" : text);
            // On screen, the interviewer's question stays while the candidate answers it (AutoTurnRules.ShownTranscript).
            // _transcriptTarget above is still the real text, so nothing Auto decides changes.
            text = AutoTurnRules.ShownTranscript(text, candidateSpeaking, InterviewerPresent() || _voiceSplit.Sure, _displayTarget);
            _displayTarget = text;

            // Nothing to type: clearing, an empty answer, or a person who has turned
            // animation off in Windows.
            if (text.Length == 0 || _windowClosed || !SystemParameters.ClientAreaAnimation)
            {
                StopTyper();
                if (TranscriptTextBlock.Text != text) TranscriptTextBlock.Text = text;
                return;
            }
            if (TranscriptTextBlock.Text == text) { StopTyper(); return; }

            if (_typerTimer == null)
            {
                // A timer alone steps every 15 to 45 ms, which shows as jumps of several
                // characters. It stays only so typing still finishes when nothing is being
                // drawn (a hidden or covered window produces no frames).
                _typerTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
                _typerTimer.Tick += (_, _) => TypeTranscriptStep();
            }
            if (!_typerTimer.IsEnabled)
            {
                _typerLastStamp = Stopwatch.GetTimestamp() - Stopwatch.Frequency / 60;
                _typerTimer.Start();
            }
            if (!_typerOnFrames)
            {
                CompositionTarget.Rendering += OnTypeFrame;
                _typerOnFrames = true;
            }
            TypeTranscriptStep();   // the first characters do not wait for the next frame
        }

        private void TypeTranscriptStep()
        {
            long now = Stopwatch.GetTimestamp();
            double seconds = (now - _typerLastStamp) / (double)Stopwatch.Frequency;
            _typerLastStamp = now;

            string shown = TranscriptTextBlock.Text;
            string next = TranscriptTyper.Advance(shown, _displayTarget, Math.Min(seconds, 0.25));
            if (!string.Equals(next, shown, StringComparison.Ordinal))
            {
                TranscriptTextBlock.Text = next;
                TranscriptScroll.ScrollToBottom();
#if DEBUG
                if (_autoTestHarness) DebugWindow.Log("TYPER", $"{next.Length}/{_displayTarget.Length}");
#endif
            }
            if (string.Equals(next, _displayTarget, StringComparison.Ordinal)) StopTyper();
        }

        private void OnTypeFrame(object? sender, EventArgs e) => TypeTranscriptStep();

        private void StopTyper()
        {
            if (_typerOnFrames)
            {
                CompositionTarget.Rendering -= OnTypeFrame;
                _typerOnFrames = false;
            }
            if (_typerTimer != null && _typerTimer.IsEnabled) _typerTimer.Stop();
        }

        // ══════════════════════════════════════════════════════════════════════
        // ENGINE
        // ══════════════════════════════════════════════════════════════════════
        private async Task InitializeSpeechPipelineAsync()
        {
            try
            {
                StartSttRenewalTimer();
                _engineAuthFailed = false;
                _engineUsageLimitReached = false;
                UpdateMicUi();
                bool keyReady = await UserSession.EnsureSpeechmaticsKeyAsync(DeviceIdentity.Current);
                if (!keyReady)
                {
                    UpdateMicUi();
                    return;
                }
                StartSpeechmaticsEngine();
            }
            catch (Exception ex)
            {
                DebugWindow.Log("ENGINE", $"Audio initialization failed: {ex.Message}");
                UpdateMicUi();
            }
        }

        // Only one start may be at work at a time. Two were: on a launch where the speech key had to be fetched (the
        // first start of the day, a new computer) the 3-second engine check and the launch's own start both waited
        // for the same key, both saw it arrive in the same millisecond, and both launched an engine. Measured: two
        // engines started 6 ms apart, one of them forgotten by the app, so it kept listening, kept a speech
        // connection open and kept writing the transcript file until the computer was restarted.
        private readonly SemaphoreSlim _engineStartGate = new(1, 1);

        private async void StartSpeechmaticsEngine()
        {
            int generation = Interlocked.Increment(ref _engineStartGeneration);
            _engineStarting = true;
            bool haveStartGate = false;
            try
            {
                await _engineStartGate.WaitAsync();
                haveStartGate = true;
                // A newer start was asked for while this one waited its turn; that one does the work.
                if (generation != Volatile.Read(ref _engineStartGeneration) || _windowClosed) return;

                // Cancel any existing stream-reader tasks, then issue a fresh token
                _engineCts.Cancel();
                _engineCts.Dispose();
                _engineCts = new CancellationTokenSource();
                var ct = _engineCts.Token;

                // Closing a running engine politely means waiting for it to end its speech session, which takes a
                // couple of seconds and up to six. Done on this thread it froze the whole window for that long on
                // every restart (a new audio source, a Settings change, the hourly speech pass). Done in the
                // background instead, and still finished before the next engine starts, so two never overlap.
                if (EngineCloseNeeded())
                {
                    await Task.Run(KillAndDisposeEngine).ConfigureAwait(false);
                    // Another restart was asked for while this one waited; that one owns the start now.
                    if (generation != Volatile.Read(ref _engineStartGeneration)) return;
                }
                // The wake flag is about the engine that was running at wake. With none running, it was never read, and the next
                // deliberate restart would kill a healthy engine at once and lose the end of a question.
                _engineConnectionIsDead = false;
                if (_engineOnline) _engineOfflineSinceUtc = DateTime.UtcNow;   // a deliberate restart: the wait starts now
                _engineOnline      = false; // fresh process: not ready to transcribe yet
                _engineReportsEndpoints = false;   // until its start-up line says which service it is on
                _engineAuthFailed  = false; // reset so MonitorEngine can restart after a key change
                _engineUsageLimitReached = false;
                _engineFatalReason = "";

                string pyScript = Path.Combine(scriptFolder, "speechmatics_engine.py");
                string bundledEngine = BundledEnginePath();
                bool haveBundledEngine = bundledEngine.Length > 0;

                // Only the script path needs a Python interpreter behind it. When the
                // self-contained engine ships alongside the app there is nothing for
                // the user to install, so a missing script is not a problem.
                // An installed copy whose engine was taken away (antivirus quarantine) must not fall back to the developer
                // path: that told a customer to install Python. Counted like a failed start, so it is retried and said once.
                if (!haveBundledEngine && FirstRunRules.BundledEngineRemoved(AppContext.BaseDirectory))
                {
                    DebugWindow.Log("ENGINE_ERR", "The bundled speech engine is missing from the engine folder (antivirus quarantine?)");
                    if (_engineStartFailures == 0)
                        ReportProblem("engine", "engine-missing", "speechmatics_engine.exe missing from engine folder");
                    if (++_engineStartFailures == EngineStartFailuresToSay)
                    {
                        _engineFatalReason = FirstRunRules.EngineRemovedMessage;
                        _ = Dispatcher.BeginInvoke(new Action(() =>
                        {
                            ShowEngineAuthError();
                            _engineStartNoticeUp = !_isCameraMode;
                        }));
                    }
                    return;
                }
                if (!haveBundledEngine && !File.Exists(pyScript))
                {
                    DebugWindow.Log("ENGINE", "Engine not found under: " + scriptFolder);
                    return;
                }
                // Speechmatics key is always allocated server-side per device/user —
                // there is no user-facing override; keys are admin-managed only.
                string smKey = UserSession.HasValidSpeechmaticsKey
                    ? UserSession.SpeechmaticsKey
                    : "";
                if (string.IsNullOrWhiteSpace(smKey))
                {
                    DebugWindow.Log("ENGINE", "SM key not yet available, awaiting warm fetch...");
                    // Await the SAME fetch started at the top of Loaded — no second
                    // serialized round-trip; usually already complete by now.
                    await UserSession.EnsureSpeechmaticsKeyAsync(DeviceIdentity.Current).ConfigureAwait(false);
                    smKey = UserSession.SpeechmaticsKey;
                    // A newer start began while the key was being fetched. Two engines must never run at once: both
                    // would listen, and both would write the same transcript file.
                    if (generation != Volatile.Read(ref _engineStartGeneration)) return;
                }
                if (string.IsNullOrWhiteSpace(smKey))
                {
                    if (DateTime.UtcNow < UserSession.SpeechmaticsRetryAfterUtc)
                        DebugWindow.Log("ENGINE", $"Speechmatics key rate-limited; waiting until {UserSession.SpeechmaticsRetryAfterUtc:HH:mm:ss} UTC");
                    else
                        DebugWindow.Log("ENGINE", "Speechmatics key unavailable; waiting for automatic retry.");
                    _ = Dispatcher.BeginInvoke(new Action(UpdateMicUi));
                    return;
                }

                // Prefer the engine we ship. Falling back to a system Python keeps
                // working for anyone running from source, where engine\ is absent.
                string engineExe;
                string scriptArg;

                if (haveBundledEngine)
                {
                    engineExe = bundledEngine;
                    scriptArg = "";
                    DebugWindow.Log("ENGINE", "Using the bundled speech engine");
                }
                else
                {
                    // Note: only the "py" launcher is probed, so the -3 below is
                    // always a launcher argument and never passed to python.exe.
                    string? pyExe = await ResolvePythonExecutableAsync().ConfigureAwait(false);
                    if (generation != Volatile.Read(ref _engineStartGeneration)) return;
                    if (string.IsNullOrWhiteSpace(pyExe))
                    {
                        // Python alone is not enough: the engine also needs the packages
                        // in requirements.txt, so naming only the runtime sent people
                        // away to install it and hit the same wall again.
                        _engineFatalReason =
                            "Install Python 3.11 or newer, then run: pip install -r requirements.txt";
                        _engineAuthFailed = true;
                        _ = Dispatcher.BeginInvoke(new Action(ShowEngineAuthError));
                        return;
                    }
                    engineExe = pyExe;
                    scriptArg = $"-3 \"{pyScript}\"";
                    DebugWindow.Log("ENGINE", $"No bundled engine; using Python at {pyExe}");
                }

                // Sound straight from Windows, the way Zoom and Teams capture (2026-10-21). The engine's own device
                // search failed on a customer's laptop (-9996 on every speaker). Each feed that cannot open is simply
                // left out and the engine captures that source the old way. Switchable from the server.
                // In the background: speech never waits for the settings file (a blocked or slow line cost up to 3 s on
                // every engine start). The current value is used now; a change applies from the next start.
                _ = RemoteAppConfig.RefreshAsync();
                StopNativeAudio();
                if (RemoteAppConfig.NativeAudio && Environment.GetEnvironmentVariable("REPLYSIS_NATIVE_AUDIO") != "0")
                {
                    if (CaptureMode() == "both")
                        _nativeMic = NativeAudioFeed.TryStart(false, SettingsWindow.GetAudioDeviceName());
                    _nativeSys = NativeAudioFeed.TryStart(true, null);
                    // Windows refused every sound device (its audio service was stuck on a tester's laptop, 2026-10-22):
                    // try again by itself a few times, so a recovery needs nothing from the user.
                    if (_nativeSys == null && (_nativeMic == null || CaptureMode() != "both") && _audioRetries < 3)
                    {
                        _audioRetries++;
                        DebugWindow.Log("AUDIO", $"No sound device could be opened; trying again in 15 s ({_audioRetries} of 3).");
                        _ = Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ =>
                            Dispatcher.BeginInvoke(new Action(() => { if (_nativeSys == null && !_windowClosed) RestartEngineBetweenQuestions(); })));
                    }
                    else if (_nativeSys != null) _audioRetries = 0;
                }

                speechmaticsProcess = new Process();
                speechmaticsProcess.StartInfo.FileName = engineExe;
                if (_nativeMic != null) speechmaticsProcess.StartInfo.EnvironmentVariables["REPLYSIS_MIC_PIPE"] = _nativeMic.PipePath;
                if (_nativeSys != null) speechmaticsProcess.StartInfo.EnvironmentVariables["REPLYSIS_SYS_PIPE"] = _nativeSys.PipePath;
                // Tuning numbers from the server (replysis.com/app-config.json), so a fix needs no update.
                foreach (var kv in RemoteAppConfig.EngineSettings)
                    speechmaticsProcess.StartInfo.EnvironmentVariables[kv.Key] = kv.Value;
                WriteVocabFile();   // interview-specific terms → better STT accuracy
                string deviceArg = _audioDeviceId >= 0 ? $" --device {_audioDeviceId}" : "";
                // The name goes too, and the engine prefers it. Windows renumbers
                // audio endpoints between runs, so the stored index can point at
                // a device the user never chose - they then get silence having
                // done everything right.
                string savedName = SettingsWindow.GetAudioDeviceName();
                if (!string.IsNullOrWhiteSpace(savedName))
                    deviceArg += $" --device-name \"{savedName.Replace("\"", "")}\"";
                string modeArg = $" --mode {CaptureMode()}";
#if DEBUG
                // Developer builds only: feed system audio from a chosen device (a
                // virtual cable) so Auto can be tested with recorded speech in
                // silence. Never compiled into a release build.
                string testSysDevice = Environment.GetEnvironmentVariable("REPLYSIS_AUTOTEST_SYSDEVICE") ?? "";
                if (int.TryParse(testSysDevice, out int testSysIndex))
                    modeArg += $" --sysdevice {testSysIndex}";
#endif
                string langArg   = $" --language {SettingsWindow.GetTranscriptLanguage()}";
                speechmaticsProcess.StartInfo.Arguments = $"{scriptArg}{deviceArg}{modeArg}{langArg}";
                // Deepgram is the only recogniser for English: if its connection fails the engine retries it, it never hands
                // the session to Speechmatics (slower, and the owner does not want it: 2026-10-13). Other languages are
                // unaffected, because Deepgram is English only here.
                //
                // An environment variable, NOT a command line flag. The first version passed --deepgram-only, and an engine
                // that did not know it (a Visual Studio debug build next to an engine copied on 10 October) printed a usage
                // error and exited, so speech never connected at all (2026-10-14, the owner's screen). An unknown environment
                // variable is ignored by every engine ever shipped; a new setting must never be able to stop speech.
                speechmaticsProcess.StartInfo.EnvironmentVariables["REPLYSIS_DEEPGRAM_ONLY"] = "1";
                // Flux: the words while someone speaks every quarter second instead of once a second, and its own call that
                // the speaker finished (owner: the transcript felt rough and late, 2026-10-14). An environment variable, so an
                // engine that does not know it simply carries on with nova-3.
                // Back on Flux 2026-12-13 after a day on nova-3: the owner compared both with his own voice and chose Flux.
                // The "Flux mishears me" problem was his laptop lid closed over the mic (plus a loud GPU fan), not Flux.
                // nova-3 again from 2026-12-14, the owner's choice after a real interview lost to a phone call on speaker:
                // only nova-3 labels voices, so only nova-3 can tell the interviewer from the candidate on one mic (see
                // VoiceSplit). Measured on a one-mic phone-speaker recording: 1.7% word errors, the end of a turn known
                // 0.67 s after the voice stopped, the voices told apart. The engine uses nova-3 when this is not "flux".
                speechmaticsProcess.StartInfo.EnvironmentVariables["SM_API_KEY"] = smKey;
                // Deepgram goes first for English when the server issued a token. The
                // engine hands over to Speechmatics on its own if Deepgram refuses or
                // cannot connect, so an empty token simply means Speechmatics.
                speechmaticsProcess.StartInfo.EnvironmentVariables["DG_TOKEN"] = UserSession.DeepgramToken;
                // The folder the app reads latest.txt from, so the engine never works it out differently (it used the
                // LOCALAPPDATA variable while the app asks Windows for the folder).
                speechmaticsProcess.StartInfo.EnvironmentVariables["APP_DATA_DIR"] = AppDataFolder;
                // Sarvam key for Telugu / other Speechmatics-unsupported languages. Passed via
                // env (never on the command line) exactly like the Speechmatics key.
                speechmaticsProcess.StartInfo.EnvironmentVariables["SARVAM_API_KEY"] = SettingsWindow.GetSarvamApiKey();
                speechmaticsProcess.StartInfo.WorkingDirectory = scriptFolder;
                speechmaticsProcess.StartInfo.CreateNoWindow = true;
                speechmaticsProcess.StartInfo.UseShellExecute = false;
                speechmaticsProcess.StartInfo.RedirectStandardOutput = true;
                speechmaticsProcess.StartInfo.RedirectStandardError = true;
                // The engine forces its pipes to UTF-8; decode them the same way,
                // otherwise any non-ASCII it prints arrives as mojibake.
                speechmaticsProcess.StartInfo.StandardOutputEncoding = Encoding.UTF8;
                speechmaticsProcess.StartInfo.StandardErrorEncoding = Encoding.UTF8;
                try { speechmaticsProcess.Start(); }
                catch (Exception ex)
                {
                    // An antivirus block or a file held during a scan. Left assigned, the monitor asked HasExited of a process
                    // that never started, which throws every three seconds, so it was never retried and nothing was said.
                    DebugWindow.Log("ENGINE_ERR", $"The speech engine could not start: {ex.GetType().Name}: {ex.Message}");
                    if (_engineStartFailures == 0)
                        ReportProblem("engine", "engine-start-failed", $"{ex.GetType().Name} 0x{ex.HResult:X8}");
                    try { speechmaticsProcess.Dispose(); } catch { }
                    speechmaticsProcess = null;
                    // The feeds opened above have no engine to read them: left open, the microphone stayed in use until
                    // the next try, and with an antivirus block that is every try.
                    StopNativeAudio();
                    if (++_engineStartFailures == EngineStartFailuresToSay)
                        _ = Dispatcher.BeginInvoke(new Action(() =>
                        {
                            ShowEngineAuthError();
                            _engineStartNoticeUp = !_isCameraMode;   // after it: ShowInAppAlert clears it
                        }));
                    return;
                }
                if (EngineCannotStart)
                {
                    // The notice said it could not start, and now it has. Only that notice comes down: anything shown since
                    // replaced it and is left alone.
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_engineStartNoticeUp) return;
                        _engineStartNoticeUp = false;
                        _bannerIsProblem = true;
                        HideProblemBannerIfShowing();
                    }));
                }
                _engineStartFailures = 0;
                AlwaysReady.OptOutOfThrottling(speechmaticsProcess);
                // When the wait began, so "CONNECTING" can stop being shown once
                // it has stopped being true.
                _engineStartedUtc = DateTime.UtcNow;
                DebugWindow.Log("ENGINE", $"STARTED | PID: {speechmaticsProcess.Id}");

                // The window closed while this engine was being launched. The close has already looked for an engine
                // to stop and found none, so nobody else will stop this one.
                if (_windowClosed)
                {
                    DebugWindow.Log("ENGINE", "The window closed while the engine was starting; stopping it.");
                    KillAndDisposeEngine();
                    return;
                }

                // Save PID so NuclearKillOldProcesses can target only this process on next startup
                try
                {
                    long startedAt = speechmaticsProcess.StartTime.ToFileTimeUtc();
                    File.WriteAllText(EnginePidPath, $"{speechmaticsProcess.Id}|{startedAt}");
                }
                catch { }

                // Stream-reader tasks exit cleanly when ct is cancelled or process EOF
                var proc = speechmaticsProcess; // capture snapshot for the lambda
                var audioEvidence = new SustainedAudioEvidence();
                var recentMicActivity = new RecentMicActivityEvidence();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            string? line = await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                            if (line == null) break; // EOF
                            ClientErrorReporter.NoteEngineLine(line);
                            // The engine prints "STATUS: ONLINE" the moment Speechmatics
                            // accepts the session — that's when transcription actually works.
                            // Flip the readiness flag so the mic pill can show READY.
                            // Transcription has stopped and is retrying. The flag
                            // was set true on the first success and never cleared,
                            // so a dropped session left the app believing speech
                            // still worked: the user spoke, nothing was recorded,
                            // and the question arrived empty with nothing on
                            // screen to explain why.
                            // Which engine this actually is. Logged rather than
                            // merely passed through, so a support log answers
                            // "what was running?" instead of inviting a guess.
                            // The Mac app shipped a fork of the engine for
                            // months without anything noticing, and nothing in
                            // either app would have caught it recurring.
                            // The engine saying it cannot start, and why.
                            //
                            // Nothing read these. The engine printed
                            // "FATAL: Cannot open audio stream - No Default
                            // Input Device Available", the app discarded it,
                            // showed CONNECTING, and restarted the engine with
                            // backoff - which failed for the same reason, and
                            // again, and again. A user watched that for a
                            // minute and a half on a machine with no default
                            // microphone. The one component that knew the
                            // answer was saying it out loud the whole time.
                            //
                            // Retrying is right for a dropped connection and
                            // wrong for a missing microphone. Nothing about
                            // waiting thirty seconds makes a device appear.
                            // Expired credentials, recoverable. A real session died this
                            // way after an hour: the Deepgram token expired, the
                            // reconnect got 401, Speechmatics refused the stale key too,
                            // and the engine printed FATAL and stopped for good. Nothing
                            // was transcribed for the rest of the interview. The engine
                            // only reports it; the app is what can fetch a new token.
                            if (line.Contains("Refused with 401", StringComparison.Ordinal) ||
                                line.Contains("API key rejected", StringComparison.OrdinalIgnoreCase) ||
                                line.Contains("not_authorised", StringComparison.OrdinalIgnoreCase) ||
                                line.Contains("Not Authorized", StringComparison.OrdinalIgnoreCase))
                            {
                                DebugWindow.Log("ENGINE", "Transcription credentials rejected; renewing the token.");
                                _ = Dispatcher.BeginInvoke(new Action(() =>
                                    _ = RecoverSpeechmaticsAuthenticationAsync()));
                                continue;
                            }

                            if (SpeechHealth.IsProviderFaultLine(line))
                                Interlocked.Exchange(ref _lastProviderFaultUtcTicks, DateTime.UtcNow.Ticks);

                            // Problems the engine could always see but the user never could: they went to the
                            // hidden log only, so the app looked like it was listening while it heard nothing
                            // (India tester, 2026-10-18). Each is said once, in words, with the fix on a button.
                            if (TryAudioProblemAlert(line)) continue;

                            // A computer with no microphone (most desktops). In Practice mode the engine waits for
                            // one and starts by itself when it is plugged in; until then the app says so plainly,
                            // instead of looking like it is listening (India tester, 2026-10-18).
                            if (line.Contains("NO_MICROPHONE_WAITING", StringComparison.Ordinal))
                            {
                                _engineFatalReason = NoMicrophoneMessage;
                                _engineAuthFailed = true;   // the engine is alive and waiting; do not restart it
                                DebugWindow.Log("ENGINE", "No microphone on this computer; waiting for one.");
                                ClientErrorReporter.ReportProblem("audio", "no-microphone", "No microphone on this computer (Practice)");
                                _ = Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    ShowListeningModeNotice(NoMicrophoneMessage);
                                    UpdateMicUi();
                                }));
                                continue;
                            }
                            if (line.Contains("MICROPHONE CONNECTED", StringComparison.Ordinal))
                            {
                                _engineFatalReason = "";
                                _engineAuthFailed = false;
                                DebugWindow.Log("ENGINE", "A microphone was plugged in; listening.");
                                _ = Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    ShowListeningModeNotice("Microphone found. Replysis is listening.");
                                    UpdateMicUi();
                                }));
                                continue;
                            }
                            if (line.Contains(">>> NO_MICROPHONE:", StringComparison.Ordinal))
                            {
                                DebugWindow.Log("ENGINE", "No microphone on this computer; listening to computer sound only.");
                                ClientErrorReporter.ReportProblem("audio", "no-microphone", "No microphone on this computer");
                                // Only Practice opens the microphone, so this is a Practice user speaking to a computer that
                                // cannot hear them. A header note for a few seconds was missed (India tester on 1.0.39,
                                // 2026-10-19): it is a message that stays, and listening starts by itself once a
                                // microphone is plugged in.
                                _ = Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    ShowInAppAlert(NoMicrophoneTitle, NoMicrophoneBody, persist: true);
                                    StartWatchingForMicrophone();
                                }));
                                continue;
                            }

                            if (line.Contains("FATAL", StringComparison.Ordinal))
                            {
                                string reason =
                                    line.Contains("NO_INPUT_DEVICE", StringComparison.Ordinal)
                                    || line.Contains("Input Device", StringComparison.OrdinalIgnoreCase)
                                        ? NoMicrophoneMessage
                                        : "Listening could not start. Close Replysis and open it again. If it still does not start, your antivirus may be blocking Replysis; allow it there.";

                                _engineFatalReason = reason;
                                _engineAuthFailed = true;   // stops the restart loop
                                DebugWindow.Log("ENGINE", $"Engine gave up: {line}");
                                ReportProblem("engine", "engine-fatal-" + ClientErrorReporter.Slug(line), line.Trim());
                                _ = Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    ShowListeningModeNotice(reason);
                                    UpdateMicUi();
                                }));
                            }

                            if (line.StartsWith(">>> ENGINE BUILD:", StringComparison.Ordinal))
                            {
                                _engineBuildId = line[">>> ENGINE BUILD:".Length..].Trim();
                                DebugWindow.Log("ENGINE", $"Build {_engineBuildId}");
                            }

                            // The engine can prove that a different input is carrying
                            // the user's voice. Remember that endpoint immediately.
                            // Without this, an STT watchdog restart reopened the stale
                            // silent virtual microphone and threw away another 20 seconds
                            // of speech before rediscovering the same working device.
                            if (TryParseWorkingMicrophone(line, out int workingMicIndex,
                                                         out string workingMicName))
                            {
                                _audioDeviceId = workingMicIndex;
                                bool saved = SettingsWindow.RememberWorkingAudioDevice(
                                    workingMicIndex, workingMicName);
                                DebugWindow.Log("ENGINE",
                                    $"Remembered working microphone [{workingMicIndex}] " +
                                    $"{workingMicName}{(saved ? "" : " (settings save failed)")}");
                            }

                            if (_engineOnline && line.Contains("STATUS: OFFLINE"))
                            {
                                _engineOnline = false;
                                // The wait for a connection starts now, not when the engine process was started. Counted
                                // from the start, any drop in a session older than 25 s was already "stalled" the
                                // instant it happened and showed "Cannot reach the speech service" for a hiccup.
                                _engineOfflineSinceUtc = DateTime.UtcNow;
                                _diarySpeechDropped = true;
                                ActivityDiary.TrackThrottled(TimeSpan.FromMinutes(1), "speech_dropped", "speech_dropped:offline", ("why", "offline"));
                                DebugWindow.Log("ENGINE", "Speech connection lost; reconnecting.");
                                lock (_connectionDropsUtc)
                                {
                                    _connectionDropsUtc.Add(DateTime.UtcNow);
                                    if (_connectionDropsUtc.Count > 20) _connectionDropsUtc.RemoveAt(0);
                                }
                                _ = Dispatcher.BeginInvoke(new Action(UpdateMicUi));
                                // Looked at again once the blip allowance has passed, so a drop that does last is announced
                                // then, not at the next unrelated refresh.
                                _ = System.Threading.Tasks.Task.Delay(SpeechHealth.BlipPatience + TimeSpan.FromMilliseconds(150))
                                    .ContinueWith(_ => Dispatcher.BeginInvoke(new Action(UpdateMicUi)));
                            }

                            // The engine says when it hears speech and when words
                            // come back. Either alone means nothing; the pair is
                            // the only thing that can tell a quiet room from a
                            // transcriber that has stopped working.
                            if (line.Contains("MIC SIGNAL DETECTED"))
                            {
                                var amplitude = EngineMicAmplitude.Match(line);
                                if (amplitude.Success &&
                                    int.TryParse(amplitude.Groups[1].Value, out int level))
                                {
                                    DateTime detectedAt = DateTime.UtcNow;
                                    if (recentMicActivity.Observe(detectedAt, level))
                                        Interlocked.Exchange(ref _lastLikelyMicActivityUtcTicks, detectedAt.Ticks);
                                    if (audioEvidence.Observe(detectedAt, level))
                                        _lastSpeechDetectedUtc = detectedAt;
                                }
                            }
                            else if (line.Contains("audio upload stalled", StringComparison.Ordinal))
                            {
                                // The voice could not get out: whatever else is using the line must give way. On a slow line
                                // the screenshot sent ahead filled the upload, the voice stalled for 3 s, and the user was told
                                // their connection keeps dropping (tester's log, 2026-10-22). Voice always comes first.
                                DebugWindow.Log("SCREEN", "The voice upload stalled; pausing screenshots sent ahead so speech keeps the line.");
                                NoteUplinkOutcome(false, UplinkGovernor.UploadTimeout, 0);
                            }
                            else if (line.StartsWith(">>> TURN DROPPED", StringComparison.Ordinal))
                            {
                                // Unclear speech near the microphone the engine took off the screen (room voices, another
                                // language): once a minute at most, for the admin page.
                                ActivityDiary.TrackThrottled(TimeSpan.FromMinutes(1), "turn_ignored", "unclear", ("why", "unclear"));
                            }
                            else if (line.StartsWith(">>> VOICES NEW", StringComparison.Ordinal))
                                _voiceSplit.Reset();
                            else if (line.StartsWith(">>> SOURCE ", StringComparison.Ordinal))
                            {
                                var (heardFrom, voice, words) = VoiceSplit.Parse(line.Substring(11));
                                bool wasHeld = _voiceSplit.HoldDisplay;
                                // Two people on one mic (a phone call on speaker): the voice says who it was (VoiceSplit).
                                string who = _voiceSplit.TurnEnded(heardFrom, voice, words);
                                _lastTurnVoice = _voiceSplit.LastVoice;
                                if (who != heardFrom)
                                    DebugWindow.Log("AUTO", $"Mic voice {voice} ({words} words) taken as: {who} (a call on speaker).");
                                // The interviewer's words were held until her turn ended as hers: show them now.
                                if (wasHeld && !_voiceSplit.HoldDisplay)
                                    Dispatcher.BeginInvoke(() => SetTranscript(_transcriptTarget));
                                if (who != _lastTurnSource)
                                    Interlocked.Exchange(ref _lastSpeakerChangeUtcTicks, DateTime.UtcNow.Ticks);
                                _lastTurnSource = who;
                                if (who == "interviewer") _lastInterviewerTurnUtc = DateTime.UtcNow;
                                if (who == "candidate") CompanionLink.Heard("");
                                DebugWindow.Log("AUTO", $"Turn spoken by: {who}{(voice is int heardVoice ? $" (mic voice {heardVoice})" : "")}{(who == "candidate" && InterviewerPresent() ? " (interviewer present, will not answer)" : "")}");
                            }
                            else if (line.Contains("UTTERANCE END", StringComparison.Ordinal))
                                Interlocked.Exchange(ref _lastUtteranceEndUtcTicks, DateTime.UtcNow.Ticks);
                            else if (line.Contains("SPEECH FINAL", StringComparison.Ordinal))
                                Interlocked.Exchange(ref _lastSpeechFinalUtcTicks, DateTime.UtcNow.Ticks);
                            else if (line.Contains("DEEPGRAM ENGINE: READY", StringComparison.Ordinal))
                                _engineReportsEndpoints = true;
                            else if (line.Contains("SPEECHMATICS ENGINE: READY", StringComparison.Ordinal) ||
                                     line.Contains("SARVAM ENGINE: READY", StringComparison.Ordinal) ||
                                     line.Contains("Speechmatics takes over", StringComparison.Ordinal))
                                _engineReportsEndpoints = false;
                            else if (line.Contains("PARTIAL received") || line.Contains("FINAL received"))
                            {
                                _voiceSplit.Heard();
                                if (line.Contains("FINAL received"))
                                    Interlocked.Exchange(ref _lastFinalResultUtcTicks, DateTime.UtcNow.Ticks);
                                else
                                    Interlocked.Exchange(ref _lastPartialResultUtcTicks, DateTime.UtcNow.Ticks);
                                // Read the count out of the line rather than
                                // matching the phrasing of the empty case.
                                //
                                // This tested line.Contains("(0 chars)"), a
                                // literal that appears nowhere in the engine -
                                // it is built by
                                // print(f">>> FINAL received ({len(display)} chars)").
                                // So half the deafness detector was coupled to
                                // the wording of a log line: reword it and the
                                // app silently stops telling an empty result
                                // from a real one, with nothing in C# changing.
                                // The Mac session had the identical coupling.
                                var count = EngineCharCount.Match(line);
                                bool empty = count.Success
                                             && int.TryParse(count.Groups[1].Value, out int n)
                                             && n == 0;
                                if (!empty) _lastWordsReceivedUtc = DateTime.UtcNow;
                            }

                            if (!_engineOnline && line.Contains("STATUS: ONLINE"))
                            {
                                _engineOnline = true;
                                // How long the connection took: after a drop, from the drop; otherwise from the engine's start.
                                if (_diarySpeechDropped && _engineOfflineSinceUtc != DateTime.MinValue)
                                    ActivityDiary.TrackThrottled(TimeSpan.FromMinutes(1), "speech_reconnected", "speech_reconnected",
                                        ("ms", (long)Math.Clamp((DateTime.UtcNow - _engineOfflineSinceUtc).TotalMilliseconds, 0, 3_600_000)));
                                else if (_engineStartedUtc != DateTime.MinValue)
                                    ActivityDiary.Track("speech_connected",
                                        ("ms", (long)Math.Clamp((DateTime.UtcNow - _engineStartedUtc).TotalMilliseconds, 0, 3_600_000)));
                                _diarySpeechDropped = false;
                                _engineRestartCount = 0;
                                _nextEngineRestartUtc = DateTime.MinValue;
                                _authRecoveryAttempts = 0;
                                _ = Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    UpdateMicUi();
                                    StartAutoListeningIfReady();
                                }));
                            }
                            // Logged straight from this reader thread. Marshalling to the UI
                            // thread first meant every line the engine printed did a
                            // synchronous file write there; DebugWindow.Log is already
                            // thread-safe and dispatches its own UI update.
                            DebugWindow.Log("PY", line);
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { DebugWindow.Log("PY_OUT", ex.Message); }
                }, ct);

                _ = Task.Run(async () =>
                {
                    try
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            string? line = await proc.StandardError.ReadLineAsync(ct).ConfigureAwait(false);
                            if (line == null) break; // EOF
                            DebugWindow.Log("PY_ERR", line);

                            // Fatal Python errors that cannot self-recover — stop the restart loop.
                            // ModuleNotFoundError / ImportError means a pip package is missing.
                            if (line.Contains("ModuleNotFoundError") || line.Contains("ImportError"))
                            {
                                string missing = line.Contains("'") ? line.Split('\'')[1] : "a required package";
                                _engineFatalReason = $"pip install {missing}";
                                _engineAuthFailed  = true;
                                _ = Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    DebugWindow.Log("ENGINE", $"❌ Missing Python package: {missing}  →  run: pip install {missing}");
                                    ShowEngineAuthError();
                                }));
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { DebugWindow.Log("PY_ERR_READER", ex.Message); }
                }, ct);
            }
            catch (Exception ex) { DebugWindow.Log("ENGINE_ERR", ex.Message); }
            finally
            {
                if (haveStartGate) _engineStartGate.Release();
                if (generation == Volatile.Read(ref _engineStartGeneration))
                    _engineStarting = false;
            }
        }

        private static bool IsSarvamLanguage(string code) => LanguageRules.IsSarvamLanguage(code);

        // Common words that get capitalized at sentence starts — never useful as STT vocab.
        private static readonly HashSet<string> _vocabStop = new(StringComparer.OrdinalIgnoreCase)
        {
            "The","And","For","With","You","Your","Our","We","This","That","Are","Is","As","At",
            "Or","By","Be","It","If","So","But","Not","All","Can","Will","Job","Role","Team","Work",
            "Years","Year","Experience","Skills","Company","About","Requirements","Responsibilities",
            "Description","Position","Please","Must","Have","Strong","Good","New","More","Who","What",
            "When","Where","Why","How","We're","You'll","We'll","Their","There","Here","Then","Than"
        };

        /// <summary>
        /// Write the current interview's distinctive terms (company, role tech stack, resume
        /// names/projects) to vocab.txt so the speech engine recognises them instead of
        /// guessing. Big accuracy win on exactly the words that matter in THIS interview.
        /// </summary>
        // False until RestoreLastResume has run at launch. See VocabResume.
        private volatile bool _startupResumeRestored;

        /// <summary>The most recently saved resume, read straight from disk, or empty. Safe on any thread.</summary>
        private string LatestSavedResumeContent()
        {
            try
            {
                string path = Path.Combine(AppDataFolder, "savedresumes.json");
                if (!File.Exists(path)) return "";
                var raw = JsonSerializer.Deserialize<List<SavedResumeEntry>>(ReadProtectedLocalText(path));
                return raw is { Count: > 0 } ? raw[0].Content ?? "" : "";
            }
            catch { return ""; }
        }

        private void WriteVocabFile()
        {
            try
            {
                // Read the resume on the UI thread, whatever thread we are on.
                //
                // StartSpeechmaticsEngine awaits the Speechmatics key with
                // ConfigureAwait(false), so everything after that line, including this
                // method, runs on a thread-pool thread. Touching ResumeTextBox from
                // there throws, and the catch below was empty, so the throw silently
                // became an empty resume and the file was rewritten with nothing.
                //
                // From the owner's log, same app, same day:
                //     12:04  Wrote 170 interview terms   key cached, no await, UI thread
                //     20:00  Wrote 0 interview terms     key fetched, await, pool thread
                //
                // An empty vocabulary costs Speechmatics the candidate's name, their
                // technologies and the company: exactly the words a recogniser gets
                // wrong. It degraded on every engine restart that had to fetch a key,
                // and said nothing.
                string resume = "";
                try
                {
                    resume = Dispatcher.CheckAccess()
                        ? (ResumeTextBox?.Text ?? "")
                        : Dispatcher.Invoke(() => ResumeTextBox?.Text ?? "");
                }
                catch (Exception ex)
                {
                    DebugWindow.Log("VOCAB", $"resume text unreadable: {ex.GetType().Name}: {ex.Message}");
                }

                // At launch the engine starts before the saved resume is put back in the box, so the box is still empty
                // here and the whole session would run without the person's own names and tools (2026-10-12, a real log).
                string fromBox = resume;
                resume = VocabResume.Choose(resume, _startupResumeRestored, LatestSavedResumeContent);
                if (string.IsNullOrWhiteSpace(fromBox) && !string.IsNullOrWhiteSpace(resume))
                    DebugWindow.Log("VOCAB", $"The resume box was still empty at engine start; built the dictionary from the saved resume ({resume.Length} chars).");

                string blob = $"{_companyName}\n{_jobDescription}\n{_liveHints}\n{resume}";
                var terms = ExtractVocabTerms(blob, _companyName);
                File.WriteAllLines(Path.Combine(AppDataFolder, "vocab.txt"), terms);

                // Zero terms is a fault, not a result, so it does not get to look like one.
                if (terms.Count == 0)
                    DebugWindow.Log("VOCAB",
                        $"No terms written; STT loses its custom dictionary. resume={resume.Length} chars, "
                        + $"company={_companyName.Length}, jd={_jobDescription.Length}, hints={_liveHints.Length}");
                else
                    DebugWindow.Log("VOCAB", $"Wrote {terms.Count} interview terms for STT accuracy");
            }
            catch (Exception ex) { DebugWindow.Log("VOCAB", $"write failed: {ex.Message}"); }
        }

        /// <summary>
        /// Contact details and other fragments that are neither speech nor
        /// anybody's business.
        ///
        /// This list is written to vocab.txt in plain text, because the speech
        /// engine reads that file directly and cannot decrypt what everything
        /// else on disk is protected with. It was carrying the candidate's
        /// email address, their LinkedIn URL and their city, lifted straight
        /// out of the resume and left unencrypted beside files that are not.
        ///
        /// None of it belongs there on its own terms either. Nobody says their
        /// email address out loud in an interview, so as speech vocabulary it
        /// is dead weight, and short fragments are worse than useless: a resume
        /// from Illinois put "IL" in the list, and a vocabulary hint is exactly
        /// the nudge that turns "I'll" into "IL" in a transcript.
        /// </summary>
        private static bool IsPersonalDetail(string word)
        {
            if (word.Contains('@')) return true;                       // email
            if (word.Contains('/')) return true;                       // URL or handle

            // A domain, but only where something precedes the dot. ".NET" is a
            // framework this candidate may well be asked about, and filtering it
            // would remove a term the vocabulary exists to protect.
            if (IndexOfDomain(word) > 0) return true;

            // Mostly digits: a phone number, a postcode, a house number.
            int digits = word.Count(char.IsDigit);
            if (digits > 0 && digits * 2 >= word.Length) return true;

            // A long word ending in a run of digits is a username or the local
            // part of an email — "pavankrishna2528" — rather than a technology.
            // Four in a row, so "gpt-oss-20b" and "llama3" survive.
            if (word.Length >= 8 &&
                System.Text.RegularExpressions.Regex.IsMatch(word, @"\d{4}")) return true;

            // Two capitals is a state code far more often than a term worth
            // recognising, and the cost of a wrong one is high.
            if (word.Length == 2 && word.All(char.IsUpper)) return true;

            return false;
        }

        /// <summary>Where a domain suffix starts, or -1. Position 0 is not a domain.</summary>
        private static int IndexOfDomain(string word)
        {
            foreach (string suffix in new[] { ".com", ".org", ".net", ".io", ".co", ".dev" })
            {
                int at = word.IndexOf(suffix, StringComparison.OrdinalIgnoreCase);
                if (at > 0) return at;
            }
            return -1;
        }

        private static List<string> ExtractVocabTerms(string text, string company)
        {
            var found = new List<string>();
            var seen  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string w)
            {
                w = w.Trim().Trim('.', ',', ';', ':', '(', ')', '"', '\'', '!', '?');
                if (w.Length < 2 || w.Length > 40) return;
                if (_vocabStop.Contains(w)) return;
                if (IsPersonalDetail(w)) return;
                if (seen.Add(w)) found.Add(w);
            }

            if (!string.IsNullOrWhiteSpace(company)) Add(company.Trim());

            text ??= "";
            // Count frequencies so we can keep repeated proper nouns and drop one-off
            // sentence-start capitalizations (which are usually just ordinary words).
            var freq = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var tokens = System.Text.RegularExpressions.Regex.Matches(text, @"[A-Za-z][A-Za-z0-9\.\+/#\-]*");
            foreach (System.Text.RegularExpressions.Match m in tokens)
                freq[m.Value] = freq.TryGetValue(m.Value, out var c) ? c + 1 : 1;

            foreach (System.Text.RegularExpressions.Match m in tokens)
            {
                string w = m.Value;
                if (found.Count >= 170) break;
                bool acronym = w.Length is >= 2 and <= 6 && w.All(ch => char.IsUpper(ch) || char.IsDigit(ch)) && w.Any(char.IsLetter);
                bool tech    = w.IndexOfAny(new[] { '.', '+', '#', '/' }) >= 0 || (w.Any(char.IsDigit) && w.Any(char.IsLetter));
                bool internalCaps = w.Length >= 3 && w.Skip(1).Any(char.IsUpper);          // React, MongoDB, TypeScript
                bool repeatedProper = char.IsUpper(w[0]) && w.Length >= 3 && freq[w] >= 2;  // a recurring proper noun
                if (acronym || tech || internalCaps || repeatedProper) Add(w);
            }
            return found;
        }

        /// <summary>
        /// Ask the engine to close its connection, then take it away.
        ///
        /// This killed the process outright, and a killed engine never closes
        /// its websocket. Speechmatics then holds that session slot until it
        /// times out server-side — and the account has a limit on sessions
        /// running at once. So every engine restart, every settings change,
        /// every app close left a ghost holding a slot, and enough ghosts
        /// exhaust the account.
        ///
        /// The Mac session found this from the other end: its quota was
        /// exhausted by the remains of its own test runs, and it observed that
        /// with one shared account a leak on either platform starves the other.
        /// A Windows leak silences a Mac user mid-interview and nothing on
        /// either machine connects the two events.
        ///
        /// The engine already polls shutdown.flag and exits cleanly on it,
        /// closing the socket on the way out. That mechanism existed and this
        /// path did not use it.
        ///
        /// The wait is bounded because a hung engine must not hold the app up;
        /// past that it is killed as before, which is no worse than what
        /// happened every time.
        /// </summary>
        // One close at a time. A restart asked for while the previous engine is still closing waits for it here,
        // so the shutdown flag written for the old engine can never be read by the new one.
        private readonly object _engineKillLock = new();

        private void KillAndDisposeEngine()
        {
            lock (_engineKillLock) KillAndDisposeEngineCore();
        }

        /// <summary>True when there is a running engine to close, or another restart is still closing one.</summary>
        private bool EngineCloseNeeded()
        {
            if (speechmaticsProcess != null) return true;
            if (!Monitor.TryEnter(_engineKillLock)) return true;
            Monitor.Exit(_engineKillLock);
            return false;
        }

        private int _audioRetries;
        private NativeAudioFeed? _nativeMic;
        private NativeAudioFeed? _nativeSys;

        private void StopNativeAudio()
        {
            var mic = Interlocked.Exchange(ref _nativeMic, null);
            var sys = Interlocked.Exchange(ref _nativeSys, null);
            try { mic?.Dispose(); } catch { }
            try { sys?.Dispose(); } catch { }
        }

        private void KillAndDisposeEngineCore()
        {
            StopNativeAudio();
            var proc = speechmaticsProcess;
            speechmaticsProcess = null;
            if (proc == null) return;

            string shutdownFlag = Path.Combine(AppDataFolder, "shutdown.flag");
            try
            {
                // The bound was 1.5s and it was a guess. Measured on two real
                // sessions it was never enough: once with a recording to flush
                // first, once with nothing to flush at all, so the websocket
                // close alone exceeds it. Every app close therefore stranded a
                // Speechmatics slot until the server timed it out - which
                // mattered little at a quota of 2 and matters more at 50, since
                // a leak is now invisible for far longer before anyone notices.
                //
                // Raised to 6s, and the ACTUAL time is logged either way rather
                // than another number being picked by feel. A longer bound costs
                // nothing when the engine is quick, because WaitForExit returns
                // the moment it exits; it only spends time that was going to be
                // spent leaking a session instead.
                var closeWatch = System.Diagnostics.Stopwatch.StartNew();

                // Only an engine that is actually connected is worth waiting for.
                //
                // The graceful close exists to free the Speechmatics session slot,
                // and only a live session holds one. When the engine is not online
                // there is nothing to close politely, and the six seconds spent
                // discovering that are six seconds the user waits with nothing
                // transcribing. Measured on a real session: the wait ran out in
                // full, 6003ms, while the user was pressing Space to ask a
                // question, and the whole restart took eleven seconds.
                if (!_engineOnline || _engineConnectionIsDead)
                {
                    _engineConnectionIsDead = false;
                    closeWatch.Stop();
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    DebugWindow.Log("ENGINE",
                        "Engine was not connected, so there was no session to close; killed at once.");
                }
                else if (!WaitForGracefulExit(proc, shutdownFlag))
                {
                    closeWatch.Stop();
                    DebugWindow.Log("ENGINE",
                        $"Engine did not close its session within {closeWatch.ElapsedMilliseconds}ms; killing it. "
                        + "Speechmatics will hold that session slot until it times out.");
                    try { proc.Kill(entireProcessTree: true); } catch { }
                }
                else
                {
                    closeWatch.Stop();
                    DebugWindow.Log("ENGINE",
                        $"Engine closed its Speechmatics session cleanly in {closeWatch.ElapsedMilliseconds}ms.");
                }
            }
            catch
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
            }
            finally
            {
                // A flag left behind would stop the NEXT engine before it
                // started. The engine clears it when it acts on it, but not
                // when it was killed before reading it.
                try { if (File.Exists(shutdownFlag)) File.Delete(shutdownFlag); } catch { }
            }

            try { proc.Dispose(); } catch { }
            // Clean up PID file on a normal kill so NuclearKill doesn't double-attempt it
            try { if (File.Exists(EnginePidPath)) File.Delete(EnginePidPath); } catch { }
        }

        /// <summary>
        /// Asks a live engine to close its Speechmatics session and waits for it.
        /// True when it exited on its own, false when the bound ran out.
        /// </summary>
        private static bool WaitForGracefulExit(Process proc, string shutdownFlag)
        {
            File.WriteAllText(shutdownFlag, "1");
            return proc.WaitForExit(6000);
        }

        private void WritePauseFlag() { try { File.WriteAllText(Path.Combine(AppDataFolder, "pause.flag"), "1"); } catch (Exception ex) { DebugWindow.Log("FILE", $"pause.flag write failed: {ex.Message}"); } }
        private void DeletePauseFlag()
        {
            try
            {
                // File.Delete already succeeds when the file is absent. Avoid the
                // File.Exists/Delete time-of-check race: the engine may be changing
                // state while the user presses Space.
                File.Delete(Path.Combine(AppDataFolder, "pause.flag"));
            }
            catch (Exception ex)
            {
                DebugWindow.Log("FILE", $"pause.flag delete failed: {ex.Message}");
            }
        }

        private async Task ConfirmCaptureResumedAsync(long listeningTurn)
        {
            string pausePath = Path.Combine(AppDataFolder, "pause.flag");
            int[] retryDelaysMs = { 40, 100, 250, 500 };

            foreach (int delayMs in retryDelaysMs)
            {
                await Task.Delay(delayMs);
                if (isMuted || !isListening || _listeningStartTicks != listeningTurn)
                    return;

                if (!File.Exists(pausePath))
                    continue;

                DebugWindow.Log("MIC",
                    $"pause.flag reappeared {delayMs}ms after unmute; clearing it again.");
                DeletePauseFlag();
            }

            if (!isMuted && isListening && _listeningStartTicks == listeningTurn &&
                File.Exists(pausePath))
            {
                // Never leave the UI claiming it is listening when capture is known
                // to be paused. Keep this recoverable with another Space press and
                // make the failure visible instead of silently losing the question.
                isListening = false;
                isMuted = true;
                DiaryListeningStopped("error");
                StopListeningMeter();
                UpdateMicUi();
                ShowListeningModeNotice("Microphone could not start. Press Space to retry.");
                DebugWindow.Log("MIC",
                    "Capture resume failed: pause.flag remained set after verified retries.");
            }
        }
        // ── PID file path — stores our engine's PID for crash-recovery cleanup ─
        private string EnginePidPath => Path.Combine(AppDataFolder, "engine.pid");
        private string RecordingIdPath => Path.Combine(AppDataFolder, "recording.id");
        private string RecordingSessionNumberPath => Path.Combine(AppDataFolder, "recording_session_number.txt");

        private string RecordingSavedPath(string recordingId) => Path.Combine(
            AppDataFolder, $"recording_saved_{recordingId}.flag");

        /// <summary>
        /// Removes recording-saved markers that no longer refer to anything.
        ///
        /// One of these is written per recording so a crash mid-save can be
        /// recovered on the next launch, and nothing ever removed them again:
        /// measured on a working install, 97 of them going back five weeks,
        /// one byte each and one more every session forever. Harmless
        /// individually and untidy at any scale — a support engineer opening
        /// the data folder should see the handful of files that mean something,
        /// not a wall of them.
        ///
        /// A week is far longer than the window they are useful for: they are
        /// read once, on the launch immediately after the recording, and never
        /// again. Deleting on a timer rather than on read keeps the crash-
        /// recovery path exactly as it was.
        /// </summary>
        private void SweepStaleRecordingFlags()
        {
            try
            {
                DateTime cutoff = DateTime.UtcNow.AddDays(-7);
                foreach (string path in Directory.EnumerateFiles(
                             AppDataFolder, "recording_saved_*.flag"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(path) < cutoff) File.Delete(path);
                    }
                    catch { /* one stuck file must not stop the sweep */ }
                }

                // Old interview audio goes too.
                //
                // Every session records itself. Nothing asked for it, nothing
                // plays it back — the Sessions panel only ever deletes these —
                // and nothing removed them, so they accumulated: 77 files and
                // 457 MB in one month on one machine, individual recordings up
                // to 64 MB. A heavy user reaches gigabytes in a season.
                //
                // Two reasons that matters, and the second is the larger one.
                // It is somebody's disk. And it is a month of their interviews
                // sitting there — encrypted for this Windows user, so not
                // readable by others, but kept indefinitely by a product whose
                // entire value is discretion, without anyone choosing that.
                //
                // Seven days, matching the flag sweep above, so there is one
                // retention rule in the app rather than two. Whether to record
                // at all is a product decision and is not made here.
                try
                {
                    long freed = 0; int removed = 0;
                    // Extensions listed, not globbed.
                    //
                    // Recordings and transcripts share a directory and a prefix
                    // and differ only by extension - interview_12.wav.dpapi
                    // beside interview_12.txt. A pattern one character looser
                    // deletes every Past Session, which is the feature the
                    // panel exists for.
                    //
                    // "interview_*.wav*" was already narrow enough and was
                    // verified against the real directory before shipping: 77
                    // recordings matched, 0 of 374 transcripts. The Mac session
                    // pointed out that on their side the same folder holds
                    // interview_1.txt through interview_16.txt, so the margin
                    // there is thinner and the verification was the only thing
                    // standing between the sweep and the transcripts. A rule
                    // that is safe because somebody checked is weaker than one
                    // that is safe because it cannot match.
                    var recordings = new[] { "interview_*.wav", "interview_*.wav.dpapi" }
                        .SelectMany(p => Directory.EnumerateFiles(AppDataFolder, p));

                    foreach (string rec in recordings)
                    {
                        try
                        {
                            if (File.GetLastWriteTimeUtc(rec) >= cutoff) continue;
                            freed += new FileInfo(rec).Length;
                            File.Delete(rec);
                            removed++;
                        }
                        catch { /* one locked file must not stop the sweep */ }
                    }
                    if (removed > 0)
                        DebugWindow.Log("SESSION",
                            $"Removed {removed} interview recording(s) older than 7 days, "
                            + $"freeing {freed / 1024 / 1024} MB. Transcripts are kept.");
                }
                catch (Exception ex) { DebugWindow.Log("SESSION", $"Recording sweep failed: {ex.Message}"); }

                // The live transcript is deleted on the way out, but only on a
                // clean way out. Ending the app from Task Manager, or a crash,
                // skips the closing handler entirely and strands the last thing
                // an interviewer said in plain text until the next launch — the
                // one file the app keeps that is not encrypted for this user.
                //
                // Swept here as well as deleted on exit, because a leak that
                // only happens when something already went wrong is still a
                // leak. It costs nothing: the engine rewrites this file from
                // scratch as soon as it starts listening.
                try
                {
                    string livePath = Path.Combine(AppDataFolder, "latest.txt");
                    if (File.Exists(livePath)) File.Delete(livePath);
                }
                catch { }
            }
            catch (Exception ex)
            {
                DebugWindow.Log("FILE", $"Stale recording-flag sweep failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Kills orphaned speechmatics_engine processes from a previous crash.
        /// Uses a saved PID file rather than sweeping all Python processes — the
        /// old approach would blindly kill the user's Jupyter notebooks, other scripts, etc.
        /// </summary>
        private void NuclearKillOldProcesses()
        {
            KillAndDisposeEngine();

            // Kill only the specific PID we saved last time we started the engine.
            // If the file doesn't exist there are no orphans to clean up.
            try
            {
                if (File.Exists(EnginePidPath))
                {
                    string[] parts = File.ReadAllText(EnginePidPath).Trim().Split('|');
                    if (parts.Length == 2 && int.TryParse(parts[0], out int savedPid) &&
                        long.TryParse(parts[1], out long savedStartTime))
                    {
                        try
                        {
                            var orphan = Process.GetProcessById(savedPid);
                            if (!orphan.HasExited && orphan.StartTime.ToFileTimeUtc() == savedStartTime)
                            {
                                // An orphan is the likeliest session leak of the
                                // lot: it has been holding a Speechmatics slot
                                // unattended since the app last died. Ask it to
                                // close before killing it, for the same reason
                                // as above - a killed engine leaves the session
                                // open and the account has a limit.
                                //
                                // Safe to write the flag here: this runs before
                                // any engine of ours is started, so nothing else
                                // can read it by mistake.
                                // This bound stays short, unlike the one in
                                // KillAndDisposeEngine which was raised to 6s.
                                // NuclearKillOldProcesses runs synchronously in
                                // the MainWindow constructor, before the window
                                // is shown, so every millisecond here is a
                                // frozen app on startup. Six seconds of white
                                // screen to reclaim a slot that has ALREADY been
                                // leaked since the last crash is the wrong
                                // trade; the server times that slot out anyway.
                                //
                                // It cannot be made async either: the flag must
                                // be written before our own engine starts, or
                                // the new engine reads it and exits immediately.
                                //
                                // Logged with the real elapsed time so the cost
                                // of this compromise is visible rather than
                                // assumed.
                                var orphanWatch = System.Diagnostics.Stopwatch.StartNew();
                                string flag = Path.Combine(AppDataFolder, "shutdown.flag");
                                try { File.WriteAllText(flag, "1"); } catch { }
                                if (!orphan.WaitForExit(1500))
                                {
                                    orphan.Kill(entireProcessTree: true);
                                    orphanWatch.Stop();
                                    DebugWindow.Log("ENGINE",
                                        $"Orphaned engine PID {savedPid} would not close in {orphanWatch.ElapsedMilliseconds}ms; killed. "
                                        + "Its Speechmatics session will linger until it times out.");
                                }
                                else
                                {
                                    DebugWindow.Log("ENGINE",
                                        $"Orphaned engine PID {savedPid} closed its session cleanly.");
                                }
                                try { if (File.Exists(flag)) File.Delete(flag); } catch { }
                            }
                            else if (!orphan.HasExited)
                                DebugWindow.Log("ENGINE", $"Skipped reused PID {savedPid}");
                            orphan.Dispose();
                        }
                        catch { } // Process already gone — normal after a clean shutdown
                    }
                    File.Delete(EnginePidPath);
                }
            }
            catch (Exception ex) { DebugWindow.Log("ENGINE", $"NuclearKill: {ex.Message}"); }
        }

        /// <summary>
        /// Finds the Windows Python launcher from the system directory.
        /// Avoids executing an untrusted python.exe supplied by the working directory or PATH.
        /// Result is cached after first resolution so UI thread never blocks twice.
        /// </summary>
        private static string? _cachedPythonExe;
        private static readonly object PythonResolutionLock = new();
        private static Task<string?>? _pythonResolutionTask;

        private static Task<string?> ResolvePythonExecutableAsync()
        {
            if (_cachedPythonExe != null) return Task.FromResult<string?>(_cachedPythonExe);

            lock (PythonResolutionLock)
            {
                if (_cachedPythonExe != null) return Task.FromResult<string?>(_cachedPythonExe);
                if (_pythonResolutionTask is { IsCompleted: false }) return _pythonResolutionTask;

                _pythonResolutionTask = Task.Run(ResolvePythonExecutable);
                return _pythonResolutionTask;
            }
        }

        /// <summary>
        /// Path to the self-contained speech engine shipped beside the app, or ""
        /// when running from source without a build of it.
        /// </summary>
        private string BundledEnginePath()
        {
            foreach (string root in new[] { AppContext.BaseDirectory, scriptFolder })
            {
                if (string.IsNullOrEmpty(root)) continue;
                string candidate = Path.Combine(root, "engine", "speechmatics_engine.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return "";
        }

        private static string? ResolvePythonExecutable()
        {
            if (_cachedPythonExe != null) return _cachedPythonExe;
            string launcher = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe");
            if (File.Exists(launcher))
            {
                try
                {
                    using var probe = new Process();
                    probe.StartInfo.FileName = launcher;
                    probe.StartInfo.Arguments = "-3 --version";
                    probe.StartInfo.CreateNoWindow = true;
                    probe.StartInfo.UseShellExecute = false;
                    probe.StartInfo.RedirectStandardOutput = true;
                    probe.StartInfo.RedirectStandardError = true;
                    probe.Start();
                    probe.WaitForExit(2000);
                    if (probe.ExitCode == 0) { _cachedPythonExe = launcher; return launcher; }
                }
                catch { }
            }
            return null;
        }
        private void MonitorEngine()
        {
            // Repaint the pill while the engine is not online, before any of
            // the early returns below.
            //
            // Everything that shows engine state is event-driven - a key press,
            // a process exiting, a status line arriving. Nothing repaints on a
            // clock. So a state that becomes true purely through the passage of
            // time could never be displayed: SpeechHealth.ConnectionStalled
            // turns true twenty-five seconds after the engine starts, and the
            // pill went on saying CONNECTING because nothing asked it again.
            //
            // That is exactly what happened in 1.0.15. The engine could not
            // connect, retried its endpoints internally without ever exiting,
            // and the process therefore never triggered a repaint. The logic
            // added to explain the failure was correct and unreachable - which
            // is the same fault as the check that could not fail, wearing
            // different clothes.
            //
            // This timer runs every three seconds regardless, so the state
            // appears within one tick of becoming true.
            if (!_engineOnline) Dispatcher.Invoke(UpdateMicUi);

            if (_engineUsageLimitReached) return;
            if (_engineRecoveryInProgress) return;
            if (DateTime.UtcNow < _nextEngineRestartUtc) return;
            if (_engineStarting || _engineAuthFailed) return; // auth failure — do not restart
            if (string.IsNullOrWhiteSpace(UserSession.SpeechmaticsKey) &&
                DateTime.UtcNow < UserSession.SpeechmaticsRetryAfterUtc) return;
            if (speechmaticsProcess == null || speechmaticsProcess.HasExited)
            {
                // The engine is gone, so nothing is transcribing. A dropped
                // session prints STATUS: OFFLINE on its way down and clears this,
                // but a crashed process prints nothing at all, and the flag stayed
                // true through every branch below including the ones that give up
                // entirely. The app went on believing speech worked while the
                // process that provides it no longer existed.
                if (_engineOnline)
                {
                    _engineOnline = false;
                    _engineOfflineSinceUtc = DateTime.UtcNow;   // the wait for a connection starts now (see the STATUS: OFFLINE handler)
                    _diarySpeechDropped = true;
                    ActivityDiary.TrackThrottled(TimeSpan.FromMinutes(1), "speech_dropped", "speech_dropped:engine_exit", ("why", "engine_exit"));
                    Dispatcher.Invoke(UpdateMicUi);
                }

                int code = -1;
                try { code = speechmaticsProcess?.ExitCode ?? -1; } catch { }
                if (speechmaticsProcess != null)
                    ReportProblem("engine", "engine-exit-" + code, $"Speech engine stopped (exit code {code})");
                if (code == SpeechRecognitionExitCodes.AudioUsageLimit)
                {
                    _engineUsageLimitReached = true;
                    DebugWindow.Log("ENGINE", "Speechmatics audio usage limit reached; engine stopped without retrying.");
                    Dispatcher.Invoke(ShowEngineUsageLimitError);
                    return;
                }
                // The account is busy, not broken.
                //
                // This shared a code with a genuine auth failure, so a full
                // account was reported as "fix your Speechmatics key in
                // Settings" - wrong, unactionable, and it sent the owner to
                // check a key that was perfectly good. It also stopped the
                // retry loop, so the app stayed dead after the other device
                // had finished and only a relaunch brought it back.
                //
                // The cached token is thrown away too. It is still valid, so
                // nothing would refetch it, and after a server-side account
                // change that stale token is the reason a fix appears to do
                // nothing - which cost hours. A refusal is exactly the moment
                // to stop trusting it.
                if (code == SpeechRecognitionExitCodes.ConcurrentSessionLimit)
                {
                    UserSession.InvalidateSpeechmaticsKey();
                    _nextEngineRestartUtc = DateTime.UtcNow.AddSeconds(20);
                    DebugWindow.Log("ENGINE",
                        "Speechmatics account is at its session limit; another device is using "
                        + "it. Retrying in 20s. Nothing needs fixing here.");
                    Dispatcher.Invoke(() =>
                    {
                        ShowListeningModeNotice("Another device is using your account");
                        UpdateMicUi();
                    });
                    return;
                }

                if (code == SpeechRecognitionExitCodes.AuthenticationFailure)
                {
                    if (!IsSarvamLanguage(SettingsWindow.GetTranscriptLanguage()))
                    {
                        // Never a permanent stop. The credentials are temporary and issued by our
                        // server; being refused means they expired or could not be renewed yet,
                        // and both clear up. This used to try once, and a second refusal inside a
                        // minute of the first marked the engine failed for good ("fix your key in
                        // Settings", a key the person cannot see). A laptop waking from sleep hit
                        // it: the network was not up for the first attempt, and nothing ever
                        // tried again after it was (2026-09-29, RecoveryPolicy).
                        _nextEngineRestartUtc = DateTime.UtcNow.AddSeconds(
                            RecoveryPolicy.CredentialRenewalWaitSeconds(_authRecoveryAttempts));
                        _ = RecoverSpeechmaticsAuthenticationAsync();
                        return;
                    }
                    _engineAuthFailed = true;
                    // Name the right engine: Telugu (and the other Sarvam-routed languages)
                    // authenticate with the Sarvam key, not the Speechmatics key.
                    string whichKey = IsSarvamLanguage(SettingsWindow.GetTranscriptLanguage())
                        ? "Sarvam" : "Speechmatics";
                    DebugWindow.Log("ENGINE", $"❌ Auth failure (exit 2) — engine stopped. Fix your {whichKey} key in Settings.");
                    Dispatcher.Invoke(() => ShowEngineAuthError());
                    return;
                }
                // No engine process because there was no key to start it with (no network, a
                // refused key) is not an engine that keeps crashing. The key request has its own
                // pacing (RecoveryPolicy), so this must not also climb toward 30 s: after a long
                // outage that made the first speech after the network returned wait half a minute.
                bool waitingForKey = speechmaticsProcess == null
                                     && string.IsNullOrWhiteSpace(UserSession.SpeechmaticsKey);
                int retrySeconds = waitingForKey ? 1 : Math.Min(30, 1 << Math.Min(_engineRestartCount, 5));
                if (!waitingForKey) _engineRestartCount++;
                _nextEngineRestartUtc = DateTime.UtcNow.AddSeconds(retrySeconds);
                DebugWindow.Log("ENGINE", $"Engine stopped; retrying with {retrySeconds}-second backoff.");
                if (isListening)
                {
                    // Muted as well as not listening. This cleared only isListening,
                    // leaving a state that is neither: the pill showed a red
                    // LISTENING, and Auto could never listen again, because it only
                    // starts from muted and ignores Space and the mic button. After
                    // one engine crash Auto stayed silent until the app was
                    // restarted (2026-09-28 audit, reproduced in a live run).
                    isListening = false;
                    isMuted = true;
                    try { File.WriteAllText(Path.Combine(AppDataFolder, "latest.txt"), ""); } catch { }
                    Dispatcher.Invoke(() =>
                    {
                        DiaryListeningStopped("error");
                        StopListeningMeter();
                        if (AutoModeEnabled) ResetAutoTurnDetection();
                        UpdateMicUi();
                    });
                }
                StartSpeechmaticsEngine();
            }
        }

        private int _engineStartFailures;
        private const int EngineStartFailuresToSay = 3;
        private bool _engineStartNoticeUp;   // the "could not start" notice is the banner on screen
        private bool EngineCannotStart => _engineStartFailures >= EngineStartFailuresToSay;

        private async Task RecoverSpeechmaticsAuthenticationAsync()
        {
            // Once per run was enough for one expiry. An interview can outlive two.
            if (_engineRecoveryInProgress) return;
            // Paced, not once a minute and not once ever: quick at first, a minute at most.
            if (DateTime.UtcNow - _lastTokenRecoveryUtc <
                TimeSpan.FromSeconds(RecoveryPolicy.CredentialRenewalWaitSeconds(_authRecoveryAttempts))) return;
            _lastTokenRecoveryUtc = DateTime.UtcNow;
            _authRecoveryAttempts++;
            _engineRecoveryInProgress = true;
            _engineAuthFailed = true;
            try
            {
                DebugWindow.Log("ENGINE", "Temporary transcription token expired; requesting a fresh token.");
                UserSession.InvalidateSpeechmaticsKey();
                bool refreshed = await UserSession.EnsureSpeechmaticsKeyAsync(DeviceIdentity.Current);
                _engineAuthFailed = false;
                if (refreshed)
                {
                    _nextEngineRestartUtc = DateTime.MinValue;
                    StartSpeechmaticsEngine();
                }
                else
                {
                    UpdateMicUi();
                }
            }
            catch (Exception ex)
            {
                _engineAuthFailed = false;
                DebugWindow.Log("ENGINE", $"Token recovery failed: {ex.Message}");
                UpdateMicUi();
            }
            finally
            {
                _engineRecoveryInProgress = false;
            }
        }

        private void ShowEngineAuthError()
        {
            // "KEY INVALID" named a credential the person using the app does not
            // own and cannot replace. The specific cause is in the debug log.
            string label = string.IsNullOrEmpty(_engineFatalReason) ? "UNAVAILABLE" : "SETUP NEEDED";
            MicIndicator.Fill     = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#ef4444"));
            MicIndicatorText.Text = label;
            MicBtn.BorderBrush    = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#ef4444"));

            // The reason was computed and then thrown away: the only signal was a
            // red dot reading "SETUP NEEDED", with the explanation buried in a
            // debug log the user has no reason to open. Someone whose machine is
            // missing the speech engine just saw transcription silently not work.
            string detail = string.IsNullOrEmpty(_engineFatalReason)
                ? "Listening could not start. Close Replysis and open it again. If it still does not start, your antivirus may be blocking Replysis; allow it there."
                : _engineFatalReason.EndsWith(".", StringComparison.Ordinal) ? _engineFatalReason : $"Listening could not start. {_engineFatalReason}.";

            if (_isCameraMode && answerWindow != null)
                answerWindow.ShowServiceUnavailable("Setup needed", detail);
            else
                ShowInAppAlert("Speech transcription is not available", detail, persist: true);
        }

        private void ShowEngineUsageLimitError()
        {
            // "Add available transcription capacity, then restart the audio
            // service from Settings" is an instruction to an operator, and the
            // person reading it cannot do either. It is our capacity, not theirs.
            const string message = "Speech is temporarily unavailable on our side, and nothing is wrong with your account or your answers. It usually clears within a few minutes. If it does not, please contact support.";
            DiaryListeningStopped("error");
            isListening = false;
            isMuted = true;
            MicIndicator.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF6B73"));
            MicIndicatorText.Text = "SERVICE BUSY";
            MicBtn.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF6B73"));
            if (_isCameraMode && answerWindow != null)
                answerWindow.ShowServiceUnavailable("Speech is busy", message);
            else
                AiAnswerBox.Text = message;
        }

        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.IsRepeat) return; // Ignore auto-repeat key down events from holding space down
            if (e.Key == System.Windows.Input.Key.F12) { e.Handled = true; ToggleDebugWindow(); return; }

            // Shortcuts for what used to be buttons in the top bar.
            var mods = System.Windows.Input.Keyboard.Modifiers;
            if (mods == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift))
            {
                if (e.Key == System.Windows.Input.Key.A) { e.Handled = true; SelectListeningMode(AutoModeEnabled ? ListeningMode.Manual : ListeningMode.Auto, via: "shortcut"); return; }
                if (e.Key == System.Windows.Input.Key.C) { e.Handled = true; EnterCompactMode("shortcut"); return; }
            }

            // Esc leaves the sessions view. Handled only while that view is up,
            // so Esc keeps whatever meaning it already had everywhere else -
            // and the button's tooltip promises this, which is reason enough
            // for it to actually work.
            if (e.Key == System.Windows.Input.Key.Escape
                && SessionsPanelHost != null
                && SessionsPanelHost.Visibility == Visibility.Visible)
            {
                e.Handled = true;
                CloseSessionsPanel();
                return;
            }
            if (e.Key == System.Windows.Input.Key.F8)
            {
                e.Handled = true;
                ActivityDiary.Track("screen_read_requested", ("via", "f8"));
                _ = HandleScreenAnalysisAsync().ContinueWith(t =>
                {
                    if (t.IsFaulted)
                        Dispatcher.Invoke(() => { DebugWindow.Log("SCREEN_ERR", t.Exception?.GetBaseException().Message ?? "unknown"); StopThinkingUi(); });
                }, TaskScheduler.Default);
                return;
            }
            if (e.Key == System.Windows.Input.Key.F9)
            {
                e.Handled = true;
                ActivityDiary.Track("screen_read_requested", ("via", "f9"));
                _ = HandlePrimaryScreenAnalysisAsync().ContinueWith(t =>
                {
                    if (t.IsFaulted)
                        Dispatcher.Invoke(() => { DebugWindow.Log("SCREEN_ERR", t.Exception?.GetBaseException().Message ?? "unknown"); StopThinkingUi(); });
                }, TaskScheduler.Default);
                return;
            }
            // The global hook (GlobalHotkey.cs, WH_KEYBOARD_LL) is the single source of truth
            // for what Space DOES — it operates below WPF's routed-event system entirely, so
            // marking the event handled here cannot stop it from firing, and does not create
            // a second path. What it does stop is WPF's own default behavior: any Button that
            // currently has keyboard focus (e.g. the Screen AI button after it was clicked)
            // activates itself on Space and fires its own Click handler. Without this, one
            // physical Space press could both toggle the mic (via the hook) AND re-trigger
            // Screen Analysis (via the focused button), which is what a user reported seeing.
            // Typing a literal space in a text field is unaffected: WPF checks focus before
            // this handler runs, so a focused TextBox never reaches this branch.
            if (e.Key == System.Windows.Input.Key.Space && !IsTypingInTextField())
            {
                e.Handled = true;
            }
        }

        private void Window_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
        {
        }

        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e) { /* handled by PreviewKeyDown */ }
        private void Border_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e) { try { DragMove(); } catch { } }

        // ── WM_MOUSEACTIVATE fix ─────────────────────────────────────────────
        // Borderless, layered windows (WindowStyle=None + AllowsTransparency=True)
        // otherwise consume the very first click purely to activate the window,
        // never delivering it to the control underneath — so every button (mic,
        // Screen AI, etc.) needs an extra "wasted" click first. Returning
        // MA_ACTIVATE tells Windows: activate AND let this same click go through.
        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_ACTIVATE = 1;

        private IntPtr WndProcActivateFix(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return (IntPtr)MA_ACTIVATE;
            }
            return IntPtr.Zero;
        }
        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            DebugWindow.Log("EXIT", "Close button pressed");
            Close();
        }
        private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        // ── Pin: keep the window in front of other apps ─────────────────────────
        private void PinWindowBtn_Click(object sender, RoutedEventArgs e)
        {
            _keepOnTop = !_keepOnTop;
            try
            {
                var cfg = SettingsWindow.LoadConfig();
                cfg.KeepOnTop = _keepOnTop;
                SettingsWindow.SaveConfig(cfg);
            }
            catch (Exception ex) { DebugWindow.Log("PIN", $"persist failed: {ex.Message}"); }
            ApplyKeepOnTop();
            DebugWindow.Log("PIN", _keepOnTop ? "Pinned in front of other windows" : "Unpinned");
        }

        private void ApplyKeepOnTop()
        {
            // Pin is an interview control, not a permanent desktop behavior.
            // Compact remains independent and is intentionally untouched.
            Topmost = _interviewStarted && _keepOnTop;
            if (PinWindowBtn != null)
                PinWindowBtn.Visibility = _interviewStarted ? Visibility.Visible : Visibility.Collapsed;
            if (PinWindowIcon != null)
            {
                PinWindowIcon.Text = _keepOnTop ? "\uE718" : "\uE77A";
                PinWindowIcon.Foreground = new SolidColorBrush(_keepOnTop
                    ? Color.FromRgb(0xEA, 0xF1, 0xF8)
                    : Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
            }
            if (PinWindowBtn != null)
                PinWindowBtn.ToolTip = _keepOnTop
                    ? "Pinned: stays in front of other windows. Click to unpin."
                    : "Unpinned: other windows can cover it. Click to pin, or press Ctrl+Alt+R to bring it back.";
        }

        /// <summary>
        /// Ctrl+Alt+R. Restores and raises the window from anywhere, pinned or not.
        /// Raising through Topmost works even when Windows refuses to hand focus to
        /// a background app, so the window always becomes visible.
        /// </summary>
        /// <summary>Replysis opened again while this copy runs: show it, even when phone only had hidden every window.</summary>
        internal void ShowFromSecondLaunch()
        {
            DebugWindow.Log("PIN", "Opened again while running: showing the window");
            BringToFront();
        }

        private void BringToFront()
        {
            _phoneOnlyHidden = false;
            try
            {
                // Compact mode hides the main window on purpose. Showing it here
                // left both windows up with the main one empty.
                if (_isCameraMode)
                {
                    if (answerWindow != null)
                    {
                        if (answerWindow.WindowState == WindowState.Minimized) answerWindow.WindowState = WindowState.Normal;
                        if (!answerWindow.IsVisible) answerWindow.Show();
                        answerWindow.Topmost = true;
                        answerWindow.Activate();
                    }
                    DebugWindow.Log("PIN", "Brought the compact window to front with Ctrl+Alt+R");
                    return;
                }
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                if (!IsVisible) Show();
                Topmost = true;
                Activate();
                Topmost = _interviewStarted && _keepOnTop;
                DebugWindow.Log("PIN", "Brought to front with Ctrl+Alt+R");
            }
            catch (Exception ex) { DebugWindow.Log("PIN", $"bring to front failed: {ex.Message}"); }
        }

        // Phone only (owner, 2026-10-24): the person chooses to see answers only on their phone. Every Replysis window
        // on the laptop is hidden while listening, answering and the phone relay carry on exactly as before; nothing
        // stops or pauses. Ctrl+Alt+H toggles it, Ctrl+Alt+R also brings the window back.
        private bool _phoneOnlyHidden;

        /// <summary>
        /// Stop pressed in the phone app. The same as Finish here, once any answer still being written has finished, so
        /// the last turn is saved whole.
        /// </summary>
        private async void StopFromPhone()
        {
            for (int i = 0; i < 40 && (isProcessing || _flushing); i++) await Task.Delay(500);
            if (!_interviewStarted) return;
            DebugWindow.Log("COMPANION", "Finishing the interview: Stop pressed on the phone");
            FinishInterviewBtn_Click(FinishInterviewBtn, new RoutedEventArgs());
        }

        private void SetPhoneOnlyHidden(bool hide, string why)
        {
            if (hide == _phoneOnlyHidden) return;
            try
            {
                if (hide)
                {
                    _phoneOnlyHidden = true;
                    answerWindow?.Hide();
                    Hide();
                    // Nobody can press Space on a hidden window, so it answers each question by itself (owner, 2026-10-25:
                    // "it has to give answers, not only show what the laptop hears"). The phone's Answer button is the Space.
                    if (!AutoModeEnabled) SelectListeningMode(ListeningMode.Auto, via: "phone_only");
                }
                else BringToFront();
                DebugWindow.Log("PHONE_ONLY", $"{(hide ? "Hidden on this laptop" : "Shown again")} ({why})");
            }
            catch (Exception ex) { DebugWindow.Log("PHONE_ONLY", $"could not {(hide ? "hide" : "show")}: {ex.Message}"); }
        }

        private void SettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            ActivityDiary.Track("button_clicked", ("id", "settings"));
            // Auto no longer overrides the audio source, so Settings no longer
            // needs to know whether Auto is on in order to grey the cards out.
            var sw = new SettingsWindow(_audioDeviceId);
            sw.Owner = this;
            sw.ShowDialog();
            if (sw.SignInRequested) { SignInHeaderBtn_Click(sender, e); return; }
            if (sw.SettingsChanged)
            {
                if (_globalHotkey != null)
                    _globalHotkey.PlainSpaceEverywhere = SettingsWindow.LoadConfig().PlainSpaceEverywhere;
                if (sw.SelectedDeviceIndex >= 0) _audioDeviceId = sw.SelectedDeviceIndex;
                StartSpeechmaticsEngine();
                // The session type may have changed in there, and it is what the
                // pill and popup describe.
                UpdateListeningModeUi();
                UpdateAudioSourceUi();
                ApplyMainWindowOpacity();
                // Re-apply stealth in case it was changed in Settings. This must reach
                // the overlay too, not just the main window.
                _stealthMode = SettingsWindow.GetStealthMode();
                ClientErrorReporter.StealthState = _stealthMode ? "STEALTH: on" : "STEALTH: OFF in Settings";
                ApplyStealthToAllWindows();
                UpdateStealthBtn();
                UpdateScreenShareStatus();
                if (_stealthMode && _hidingResult == "checking") _ = VerifyHidingAsync();
                if (UserSession.IsLoggedIn)
                    _ = FetchAndDisplayCreditsAsync().ContinueWith(t => {
                        if (t.IsFaulted) DebugWindow.Log("CREDITS_ERR", t.Exception?.GetBaseException().Message ?? "unknown");
                    }, TaskScheduler.Default);
            }

        }

        private void VerifyResume_Click(object sender, RoutedEventArgs e)
        {
            string facts = ResumeParser.ExtractFacts(ResumeTextBox.Text);
            StealthDialog.Show(this, "Resume Facts Preview", facts);
        }

        /// <summary>Puts text on the clipboard, waiting out another program that has it for a moment. False if it never opened.</summary>
        private static bool TryCopyToClipboard(string text)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);   // retries internally for about a second
                return true;
            }
            catch (Exception ex)
            {
                DebugWindow.Log("CLIPBOARD", $"Copy failed: {ex.GetType().Name}");
                return false;
            }
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            ActivityDiary.Track("button_clicked", ("id", "copy"));
            if (TryCopyToClipboard(AiAnswerBox.Text)) ActivityDiary.Track("answer_copied");
        }

        // ── Toolbar: Copy answer ──────────────────────────────────────────────
        private void CopyAnswerBtn_Click(object sender, RoutedEventArgs e)
        {
            ActivityDiary.Track("button_clicked", ("id", "copy"));
            if (!string.IsNullOrWhiteSpace(AiAnswerBox.Text) && TryCopyToClipboard(AiAnswerBox.Text))
                ActivityDiary.Track("answer_copied");
        }

        // ── Toolbar: Clear transcript + answer ───────────────────────────────
        private void ClearAnswerBtn_Click(object sender, RoutedEventArgs e)
        {
            ActivityDiary.Track("button_clicked", ("id", "clear"));
            SetTranscript("");
            TranscriptHint.Visibility = Visibility.Visible;
            ClearAnswer();
            StarBadge.Visibility = Visibility.Collapsed;
            if (answerWindow != null) { answerWindow.UpdateAnswer(""); answerWindow.UpdateQuestion(""); }
            PromptBuilder.ClearHistory();
            // The arrows must never offer answers from a conversation the user
            // has deliberately ended.
            _answers.Clear();
            UpdateHistoryNav();
            try { File.WriteAllText(Path.Combine(AppDataFolder, "latest.txt"), ""); } catch { }
        }

        private bool _lastAnswerEmpty = true;

        // ══════════════════════════════════════════════════════════════════════
        // THE ANSWERS ALREADY GIVEN
        //
        // An interview is live and the screen can be taken away in a second: a
        // cough, a colleague's sentence in the background, a transcript that
        // catches it, and the answer being read is replaced by an answer to a
        // question nobody asked. Ctrl+Alt+Left brings it back instantly, from
        // memory, with no question spent and no network call, because the moment
        // it is needed is the moment there is no time.
        // ══════════════════════════════════════════════════════════════════════
        private readonly AnswerHistory _answers = new();

        /// <summary>
        /// True while the screen belongs to the user rather than to the next
        /// answer. Checked before anything paints the answer box, so a reply
        /// arriving mid-read does not snap them away from what they are reading.
        /// </summary>
        private bool BrowsingOlderAnswer => !_answers.IsFollowingNewest;

        private void ShowFromHistory(AnswerHistory.Entry? entry)
        {
            if (entry == null) return;

            ShowAnswer(entry.Value.Answer, scrollToEnd: false);
            AiAnswerBox.ScrollToHome();
            if (answerWindow != null)
            {
                answerWindow.UpdateAnswer(entry.Value.Answer);
                answerWindow.UpdateQuestion(entry.Value.Question);
            }
            UpdateHistoryNav();
        }

        /// <summary>
        /// Keeps the counter honest: hidden until there is a second answer,
        /// arrows disabled at each end, and a count of what arrived while the
        /// user was reading something older.
        /// </summary>
        private void UpdateHistoryNav()
        {
            if (HistoryNav == null) return;

            bool worthShowing = _answers.Count > 1;
            HistoryNav.Visibility = worthShowing ? Visibility.Visible : Visibility.Collapsed;
            if (!worthShowing) return;

            HistoryLabel.Text = _answers.Label();
            HistoryBackBtn.IsEnabled = _answers.CanGoBack;
            HistoryForwardBtn.IsEnabled = _answers.CanGoForward;

            int waiting = _answers.NewerWaiting;
            HistoryNewerBadge.Visibility = waiting > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (waiting > 0) HistoryNewerText.Text = waiting == 1 ? "1 new answer" : $"{waiting} new answers";
        }

        private void HistoryBackBtn_Click(object sender, RoutedEventArgs e) => GoToPreviousAnswer();

        private void HistoryForwardBtn_Click(object sender, RoutedEventArgs e) => GoToNextAnswer();

        private void HistoryLabelBtn_Click(object sender, RoutedEventArgs e) =>
            ShowFromHistory(_answers.JumpToNewest());

        private void GoToPreviousAnswer() => ShowFromHistory(_answers.Back());

        private void GoToNextAnswer() => ShowFromHistory(_answers.Forward());
        // ══════════════════════════════════════════════════════════════════════
        // THE ANSWER, AND THE CODE, SHOWN SEPARATELY
        //
        // Both used to land in the same box: a wrapped, proportional font sized
        // for prose. Indentation collapsed, long lines folded mid-expression,
        // and the part a candidate has to read most carefully was the hardest
        // thing on the screen to read. It also had to be picked out of the
        // surrounding sentences by eye before it could be copied.
        //
        // They are different things and are treated as such. Prose stays above
        // in the reading font; code goes below in a monospace panel that does
        // not wrap, with a copy button, because pasting it into the editor is
        // the next thing that happens to it.
        // ══════════════════════════════════════════════════════════════════════

        /// <summary>Everything between fences in the current answer.</summary>
        private string _currentAnswerCode = "";

        private static readonly Regex FencedCode =
            new(@"```[ \t]*([A-Za-z0-9+#_-]*)[ \t]*\r?\n(.*?)(?:```|$)",
                RegexOptions.Singleline | RegexOptions.Compiled);

        /// <summary>
        /// Complexity, when the answer states it. Matched loosely because models
        /// write it every way there is: "O(n)", "Time: O(n log n)", "time
        /// complexity is O(1) space".
        /// </summary>
        // A line that IS the complexity statement: it starts with Time, Space, Runtime or Complexity (or with O( itself)
        // and gives the figure. This used to be any line containing "O(...)", which took the spoken answer's own sentence
        // ("I'll use a hash map; this gives O(n) time and O(n) space") out of the answer box and left it in the small
        // complexity bar, so the one thing the candidate has to say was missing from where they were reading.
        private static readonly Regex ComplexityLine =
            new(@"^[ \t\u2022*\-]*(?:(?:time|space|runtime|complexity|overall|total)\b[^\n]*?\bO\s*\(\s*[^)\n]{1,24}\)[^\n]*|O\s*\(\s*[^)\n]{1,24}\)[^\n]*)$",
                RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>The complexity lines of an answer joined for the bar ("Time O(n)   Space O(1)"), or null when it states none.</summary>
        internal static string? ComplexityOf(string prose)
        {
            var found = new List<string>();
            foreach (Match m in ComplexityLine.Matches(prose ?? ""))
            {
                string line = m.Value.Trim(' ', '\t', '-', '*', '\u2022', '\r');
                if (line.Length is < 4 or > 160) continue;
                found.Add(line);
                if (found.Count == 2) break;   // time and space; the bar is one line
            }
            return found.Count == 0 ? null : string.Join("   ", found);
        }

        /// <summary>Clears both halves, so no answer is shown beside older code.</summary>
        private void ClearAnswer()
        {
            AiAnswerBox.Text = "";
            _currentAnswerCode = "";
            if (CodePanel != null) CodePanel.Visibility = Visibility.Collapsed;
            if (ComplexityBar != null) ComplexityBar.Visibility = Visibility.Collapsed;
        }

        private void ShowAnswer(string answer, bool scrollToEnd)
        {
            string prose = answer;
            var code = new StringBuilder();
            string language = "";

            foreach (Match m in FencedCode.Matches(answer))
            {
                if (language.Length == 0) language = m.Groups[1].Value.Trim();
                if (code.Length > 0) code.AppendLine();
                code.Append(m.Groups[2].Value.TrimEnd());
            }

            // A fence that has opened and not yet closed is still arriving. Its
            // text is already in the panel, so leaving the half-written fence in
            // the prose as well would show the same code twice, once badly.
            prose = FencedCode.Replace(prose, "").Trim();

            string codeText = code.ToString().Trim();
            if (codeText.Length == 0)
            {
                _currentAnswerCode = "";
                CodePanel.Visibility = Visibility.Collapsed;
                ComplexityBar.Visibility = Visibility.Collapsed;
                AiAnswerBox.Text = StripScaffolding(prose);
                if (scrollToEnd) AiAnswerBox.ScrollToEnd();
                return;
            }

            _currentAnswerCode = codeText;
            CodeBox.Text = codeText;
            CodeLanguageLabel.Text = language.Length > 0 ? language.ToLowerInvariant() : "";
            CodePanel.Visibility = Visibility.Visible;

            // Read the complexity out of the prose before the prose is trimmed,
            // because trimming removes that very line.
            ShowComplexity(prose);

            AiAnswerBox.Text = StripScaffolding(prose);
            if (scrollToEnd) AiAnswerBox.ScrollToEnd();
        }

        /// <summary>
        /// Section headings the model is told to write, which the layout has
        /// already replaced. "SAY THIS" labels the spoken line — but that box IS
        /// the spoken line, so the label says nothing the position does not.
        /// "DETAIL" labels the code, which now lives in its own panel titled
        /// SOLUTION, so after the fence is lifted out the word is left pointing
        /// at nothing.
        /// </summary>
        /// <summary>"NEED" + what is missing, as a sentence a person reads.</summary>
        internal static string RewriteNeedHeading(string prose) => NeedHeading.Replace(prose, "Still need to see: ");

        private static readonly Regex NeedHeading =
            new(@"^[ \t]*NEED[ \t]*:?[ \t]*(?:\r?\n[ \t]*)?(?=\S)",
                RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex ScaffoldHeading =
            new(@"^[ \t]*(SAY THIS|DETAIL|NEED|CAUSE|FIX|APPROACH|SOLUTION|COMPLEXITY)[ \t]*:?[ \t]*\r?$",
                RegexOptions.Multiline | RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// What is left of the answer once every part of it that has its own
        /// place on screen has been moved there.
        ///
        /// The model is asked for headed sections because that is what makes its
        /// output parseable; the person reading it mid-interview should never see
        /// the headings. They were being shown "SAY THIS", then the sentence,
        /// then "DETAIL" pointing at a code block that had been lifted into a
        /// separate panel, then a complexity line repeated underneath the copy of
        /// it already in the complexity bar. Four labels and a duplicate around
        /// one sentence, read while somebody is waiting for an answer.
        ///
        /// The complexity line goes for the same reason as the headings: it is
        /// not being deleted, it is being shown once instead of twice, in the bar
        /// directly beneath the code it describes.
        /// </summary>
        private string StripScaffolding(string prose)
        {
            if (string.IsNullOrWhiteSpace(prose)) return "";

            // "NEED" followed by what is missing is the reply to a problem that runs past the bottom of the screen. With
            // the heading taken off, all that was left was a stray "The constraints section." under "Let me scroll down".
            string cleaned = RewriteNeedHeading(prose);
            cleaned = ScaffoldHeading.Replace(cleaned, "");

            // Only when the bar is actually showing it — otherwise removing it
            // here would lose it altogether.
            if (ComplexityBar != null && ComplexityBar.Visibility == Visibility.Visible)
                cleaned = ComplexityLine.Replace(cleaned, "");

            // Collapse the blank lines those removals leave behind.
            cleaned = Regex.Replace(cleaned, @"(\r?\n){3,}", "\n\n");
            return ScreenAnalyzer.CalmHeadings(cleaned.Trim());
        }

        /// <summary>
        /// Lifts a complexity line out of the prose and shows it under the code,
        /// where it is read at the same moment as the code it describes.
        /// </summary>
        private void ShowComplexity(string prose)
        {
            string? complexity = ComplexityOf(prose);
            if (complexity != null)
            {
                ComplexityLabel.Text = complexity;
                ComplexityBar.Visibility = Visibility.Visible;
                return;
            }
            ComplexityBar.Visibility = Visibility.Collapsed;
        }

        private void CopyCodeBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentAnswerCode)) return;
            // Another program (a clipboard manager, a remote-desktop client) often holds the clipboard for a moment;
            // the first attempt then fails with "Clipboard can't open". The button used to log that and stay silent, so
            // the candidate pasted old text into the editor. SetDataObject retries, and the label says if it still failed.
            bool copied = TryCopyToClipboard(_currentAnswerCode);
            ActivityDiary.Track("button_clicked", ("id", "copy_code"));
            if (copied) ActivityDiary.Track("answer_copied", ("what", "code"));
            CopyCodeBtn.Content = copied ? "Copied" : "Copy failed, try again";
            var revert = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            revert.Tick += (_, _) => { revert.Stop(); CopyCodeBtn.Content = "Copy code"; };
            revert.Start();
        }

        private void AiAnswerBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            bool empty = string.IsNullOrEmpty(AiAnswerBox.Text);
            if (AiAnswerHint != null)
                AiAnswerHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;

            // Motion: gently fade the answer in the instant it first appears (once per answer,
            // not on every streamed token) for a premium reveal instead of a hard pop.
            if (_lastAnswerEmpty && !empty)
            {
                var fade = new System.Windows.Media.Animation.DoubleAnimation(0.25, 1.0,
                    new Duration(TimeSpan.FromMilliseconds(240)))
                {
                    EasingFunction = new System.Windows.Media.Animation.CubicEase
                    { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                };
                AiAnswerBox.BeginAnimation(UIElement.OpacityProperty, fade);
            }
            _lastAnswerEmpty = empty;
        }

        // ── Toolbar: End current session and immediately start a new one ─────
        private async void FinishInterviewBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_newSessionInProgress) return;

            _newSessionInProgress = true;
            var button = sender as System.Windows.Controls.Button;
            object? originalContent = button?.Content;
            if (button != null)
            {
                button.IsEnabled = false;
                button.Content = "Saving...";
            }

            try
            {
                // Finish pressed while an answer is still being written: it waits for that answer and then finishes, so
                // the whole turn is saved. It used to stop with "Answer still finishing, choose Finish again", which a
                // customer hit on 2026-10-25 (problem report from 1.0.51). Never longer than 30 s.
                ActivityDiary.Track("button_clicked", ("id", "finish"));
                for (int i = 0; i < 150 && (isProcessing || _flushing); i++) await Task.Delay(200);
                if (isProcessing || _flushing)
                {
                    ShowInAppAlert(
                        "Answer still finishing",
                        "The current answer is taking unusually long. Your other answers are saved. Choose Finish again in a moment.");
                    return;
                }

                // Finished means finished. Auto's own timer put listening back on within a quarter of a second, with the
                // mic open, the PC held awake and speech spending answers that were saved nowhere. Space, the mic, the
                // Start button or a mode change bring it back.
                _autoPausedForIdle = true;

                // Finishing is not the same action as submitting a question. If
                // the microphone is open, stop capture without sending a partial
                // sentence to the model, then finalize the encrypted transcript.
                if (isListening)
                {
                    StopListeningMeter();
                    isListening = false;
                    isMuted = true;
                    _autoTurnSubmitting = false;
                    ResetAutoTurnDetection();
                    WritePauseFlag();
                    UpdateMicUi();
                }
                DiaryListeningStopped("finish");
                int diaryMinutes = (int)Math.Round(_sessionSeconds / 60.0);
                int diaryAnswers = _answers.Count;

                SessionFinalizationResult result = await FinalizeSessionAsync();
                ActivityDiary.Track("interview_finished", ("minutes", diaryMinutes), ("answers", diaryAnswers));
                if (!result.TranscriptSaved)
                {
                    ShowInAppAlert(
                        "Still saving",
                        "The interview is finished, but its final local write is taking longer than expected. Past Sessions will refresh when you open it again.");
                }
                else if (result.HadSession)
                {
                    DebugWindow.Log("SESSION", $"Session {result.SessionNumber} finished and opened in Past Sessions");
                }
                if (result.AudioExpected && !result.AudioSaved)
                    ShowInAppAlert("Audio still saving", "The transcript is safe, but the optional audio recording could not be protected. Check disk space and permissions.");
                // No popup for a slow cloud backup: the local transcript is safe and Past Sessions shows it. Said in the log
                // only, because a notice here appeared on every Finish over a weak connection and gave the person nothing to do.
                if (!result.CloudFinished)
                    DebugWindow.Log("CLOUD_SYNC", "Cloud backup did not finish before the timeout; the local transcript is safe.");

                SessionsBtn_Click(sender, new RoutedEventArgs());
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SESSION", $"Finish interview failed: {ex.Message}");
                ShowInAppAlert("Could not finish the interview", "Your existing answers remain saved. Please try Finish again.");
            }
            finally
            {
                _newSessionInProgress = false;
                if (button != null)
                {
                    button.IsEnabled = true;
                    button.Content = originalContent;
                }
            }
        }

        private async void NewSessionBtn_Click(object sender, RoutedEventArgs e)
        {
            if (isProcessing || _newSessionInProgress) return;

            ActivityDiary.Track("button_clicked", ("id", "new_session"));
            _newSessionInProgress = true;
            var button = sender as System.Windows.Controls.Button;
            object? originalContent = button?.Content;
            if (button != null)
            {
                button.IsEnabled = false;
                button.Content = "Starting...";
            }
            try
            {
            SessionFinalizationResult previous = await FinalizeSessionAsync();
            int previousSessionNumber = previous.SessionNumber;
            // Don't increment here — StartNewSession's while(File.Exists) scan is the sole source of truth
            SetTranscript("");
            TranscriptHint.Visibility = Visibility.Visible;
            ClearAnswer();
            // A new session is a new interview. The arrows must not reach back into
            // the last one.
            _answers.Clear();
            UpdateHistoryNav();
            StarBadge.Visibility = Visibility.Collapsed;
            if (answerWindow != null) { answerWindow.UpdateAnswer(""); answerWindow.UpdateQuestion(""); }
            await StartNewSessionAsync();

            if (!isRecording)
            {
                ReportProblem("session", "session-start-failed", "Could not start a new session");
                AiAnswerBox.Text = "We could not start a new session. Please try again.";
            }
            else if (previous.AudioExpected && previous.AudioSaved)
                AiAnswerBox.Text = $"Session {previousSessionNumber} saved. You are now in session {sessionNumber}, with your resume and role still loaded.";
            else if (previous.AudioExpected)
                AiAnswerBox.Text = $"Session {sessionNumber} started. The previous audio recording could not be confirmed saved. Check disk space and permissions. Transcript saving is separate from audio.";
            else
                AiAnswerBox.Text = $"Session {sessionNumber} started. Your resume and role are still loaded.";

            // A new session is the person starting the next interview, so Auto stops waiting after Finish and listens again.
            if (isRecording && AutoModeEnabled && _autoPausedForIdle)
            {
                _autoPausedForIdle = false;
                DebugWindow.Log("MODE", "Auto resumed by New session.");
                StartAutoListeningIfReady();
            }
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SESSION", $"New session failed: {ex.Message}");
                ReportProblem("session", "session-start-failed", "Could not start a new session");
                AiAnswerBox.Text = "We could not start a new session. Please try again.";
            }
            finally
            {
                _newSessionInProgress = false;
                if (button != null)
                {
                    button.IsEnabled = true;
                    button.Content = originalContent;
                }
            }
        }

        // Filename of the loaded resume, shown on the loaded card ("" = none yet).
        private string _loadedResumeName = "";

        // ── Resume card: swap between the empty upload prompt and the loaded state ──
        private void ResumeTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            UpdateResumeCardState();
            ResumeParser.InvalidateCache();
            // The resume's pieces of work become searchable like stories (StoryBank.SetResume), off the UI thread.
            string resume = ResumeTextBox.Text;
            _ = Task.Run(() => { try { StoryBank.SetResume(resume); } catch { } });
        }

        private void UpdateResumeCardState()
        {
            bool loaded = !string.IsNullOrWhiteSpace(ResumeTextBox.Text);
            if (ResumeEmptyState != null)
                ResumeEmptyState.Visibility = loaded ? Visibility.Collapsed : Visibility.Visible;
            if (ResumeLoadedState != null)
                ResumeLoadedState.Visibility = loaded ? Visibility.Visible : Visibility.Collapsed;
            if (loaded && ResumeLoadedName != null)
                ResumeLoadedName.Text = string.IsNullOrWhiteSpace(_loadedResumeName)
                    ? "Resume loaded" : _loadedResumeName;
        }

        // Clicking anywhere on the resume card opens the file picker (drop also works).
        private void ResumeCard_Click(object sender, RoutedEventArgs e)
            => ResumeUploadBtn_Click(sender, e);

        private void ScreenAnalyzeBtn_Click(object sender, RoutedEventArgs e)
        {
            ActivityDiary.Track("button_clicked", ("id", "read_screen"));
            ActivityDiary.Track("screen_read_requested", ("via", "button"));
            _ = HandleScreenAnalysisAsync();
        }

        private void RegionAnalyzeBtn_Click(object sender, RoutedEventArgs e)
        {
            ActivityDiary.Track("button_clicked", ("id", "read_region"));
            ActivityDiary.Track("screen_read_requested", ("via", "button"));
            _ = HandleRegionScreenAnalysisAsync();
        }

        // ── Resume: Upload button ─────────────────────────────────────────────
        private void ResumeUploadBtn_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title  = "Upload Resume",
                Filter = "Document files|*.pdf;*.docx;*.txt|All files|*.*"
            };
            // The always-on-top overlay window would otherwise cover the file dialog,
            // making a click look like it did nothing. Lower it while the dialog is open
            // and own the dialog to this window so it comes to the front reliably.
            bool wasTopmost = answerWindow != null && answerWindow.Topmost;
            if (wasTopmost && answerWindow != null) answerWindow.Topmost = false;
            try
            {
                if (WindowStealth.ShowNativeDialogProtected(() => dlg.ShowDialog(this)) == true)
                    LoadResumeFromFile(dlg.FileName);
            }
            finally
            {
                if (wasTopmost && answerWindow != null) answerWindow.Topmost = true;
            }
        }

        private bool _resumeImportInProgress;
        private bool _windowClosed;
        private async void LoadResumeFromFile(string filePath)
        {
            if (_resumeImportInProgress || _windowClosed) return;
            _resumeImportInProgress = true;
            long identity = UserSession.Identity.Current;
            string originalText = ResumeTextBox.Text;
            try
            {
                var fileInfo = new FileInfo(filePath);
                if (!fileInfo.Exists || fileInfo.Length > MaxResumeFileBytes)
                {
                    StealthDialog.Show(this, "File Too Large", "Choose a resume smaller than 10 MB.");
                    return;
                }

                string ext = Path.GetExtension(filePath).ToLowerInvariant();
                string text = await Task.Run(() => ext switch
                {
                    ".txt"  => System.Text.Encoding.UTF8.GetString(ReadFileShared(filePath)),
                    ".docx" => ExtractDocxText(filePath),
                    ".pdf"  => ExtractPdfText(filePath),
                    _       => null!
                });
                if (_windowClosed || !UserSession.Identity.IsCurrent(identity)) return;
                if (isListening || isProcessing || ResumeTextBox.Text != originalText)
                {
                    ShowInAppAlert("Resume not changed", "Listening started or your resume changed while the file was being read. Try importing again when you are ready.");
                    return;
                }

                if (text == null)
                {
                    StealthDialog.Show(this, "Unsupported Format", "Unsupported file type. Please upload a PDF, DOCX, or TXT file.");
                    return;
                }

                if (string.IsNullOrWhiteSpace(text))
                {
                    StealthDialog.Show(this, "No Text Found", "No readable text was found in the file. The document may be image-based or protected.\n\nPlease paste your resume text manually.");
                    return;
                }

                if (text.Length > MaxResumeTextChars)
                {
                    StealthDialog.Show(this, "Document Too Large", "The extracted resume text is too large. Please upload a shorter document.");
                    return;
                }

                _loadedResumeName = Path.GetFileName(filePath);
                ResumeTextBox.Text = text;   // fires TextChanged -> shows the loaded card
                // A resume filename often contains the person's full name.
                // Keep useful size diagnostics without persisting that PII.
                DebugWindow.Log("RESUME", $"Loaded {text.Length} chars from a resume file");
                SaveCurrentResume();   // auto-save silently so it appears in history
                CollapseResumeForAsk();
                // Rebuild the speech engine's interview vocabulary from this resume (tools,
                // projects, names) and restart so it recognises those words during the
                // interview instead of mishearing them. Setup-time action — safe to restart.
                try { StartSpeechmaticsEngine(); } catch (Exception ex) { DebugWindow.Log("VOCAB", $"engine refresh skipped: {ex.Message}"); }
            }
            catch (Exception ex)
            {
                DebugWindow.Log("RESUME", $"File load failed: {ex.Message}");
                if (_windowClosed || !UserSession.Identity.IsCurrent(identity)) return;
                StealthDialog.Show(this, "Could not load file", ex.Message);
            }
            finally { _resumeImportInProgress = false; }
        }

        private void CollapseResumeForAsk()
        {
            // The card reflects loaded/empty automatically via UpdateResumeCardState().
            UpdateResumeCardState();
        }

        private void ExpandResumeContent()
        {
            UpdateResumeCardState();
        }

        /// <summary>
        /// Text out of a .docx, with the gaps the document actually contains.
        ///
        /// Two things were being lost, both silently, and together they made the
        /// app misread a resume badly enough to misstate someone's career.
        ///
        /// Tabs produce no character. InnerText concatenates the runs and drops
        /// the tab elements between them, so a line laid out as
        /// "AI Engineer [tab] April 2024" arrives as "AI EngineerApril 2024".
        /// One resume held 23 of them. Everything that reads this text
        /// afterwards then has to cope with words fused to the words after them.
        ///
        /// Tables were skipped entirely. Elements&lt;Paragraph&gt;() returns only
        /// the paragraphs that are direct children of the body, and a paragraph
        /// inside a table is a child of a cell. Resumes are very often laid out
        /// in tables, and every one of those lines was simply absent.
        ///
        /// Tabs and line breaks become spaces and newlines. Nothing is inserted
        /// anywhere the document did not already have a gap, so a word split
        /// across two runs for formatting stays one word.
        /// </summary>
        /// <summary>
        /// Reads a file that another program may currently have open.
        ///
        /// Word, LibreOffice and Acrobat all hold a lock on the document while it
        /// is open, and every reader here used to open the path directly - which
        /// Windows refuses with "the process cannot access the file because it is
        /// being used by another process". Someone reading their own resume and
        /// then uploading it, which is the obvious order to do those two things
        /// in, hit that every time and the app simply said no.
        ///
        /// FileShare.ReadWrite says "I do not mind who else has this open". The
        /// content is copied into memory immediately, so nothing downstream holds
        /// the handle either.
        /// </summary>
        private static byte[] ReadFileShared(string filePath)
        {
            return ResumeFileSafety.ReadFile(filePath);
        }

        internal static string ExtractDocxText(string filePath)
        {
            byte[] bytes = ReadFileShared(filePath);
            ResumeFileSafety.ValidateDocx(bytes);
            using var stream = new MemoryStream(bytes);
            using var doc = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(stream, false,
                new DocumentFormat.OpenXml.Packaging.OpenSettings { MaxCharactersInPart = 2_000_000 });
            var body = doc.MainDocumentPart?.Document?.Body;
            if (body == null) return "";

            var sb = new System.Text.StringBuilder();

            // Descendants, not Elements: this reaches paragraphs inside tables.
            foreach (var para in body.Descendants<DocumentFormat.OpenXml.Wordprocessing.Paragraph>())
            {
                var line = new System.Text.StringBuilder();
                foreach (var node in para.Descendants())
                {
                    switch (node)
                    {
                        case DocumentFormat.OpenXml.Wordprocessing.TabChar:
                            line.Append(' ');
                            break;
                        case DocumentFormat.OpenXml.Wordprocessing.Break:
                            line.Append(' ');
                            break;
                        case DocumentFormat.OpenXml.Wordprocessing.Text t:
                            line.Append(t.Text);
                            break;
                    }
                }

                string text = line.ToString().Trim();
                if (text.Length == 0) continue;

                if (sb.Length + text.Length + Environment.NewLine.Length > MaxResumeTextChars)
                    throw new InvalidDataException("The document contains too much text.");
                sb.AppendLine(text);
            }

            return sb.ToString().Trim();
        }

        internal static string ExtractPdfText(string filePath)
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(ReadFileShared(filePath));
            var sb = new System.Text.StringBuilder();
            int pageCount = 0;
            foreach (var page in doc.GetPages())
            {
                if (++pageCount > 100)
                    throw new InvalidDataException("The document has too many pages.");
                var words = page.GetWords();
                string line = string.Join(" ", words.Select(w => w.Text));
                if (!string.IsNullOrWhiteSpace(line))
                {
                    if (sb.Length + line.Length + Environment.NewLine.Length > MaxResumeTextChars)
                        throw new InvalidDataException("The document contains too much text.");
                    sb.AppendLine(line);
                }
            }
            return sb.ToString().Trim();
        }

        // ── Resume: Drag & drop ───────────────────────────────────────────────
        private void ResumeDropBorder_DragEnter(object sender, System.Windows.DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Text))
            {
                e.Effects = DragDropEffects.Copy;
                ResumeDragOverlay.Visibility = Visibility.Visible;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void ResumeDropBorder_DragOver(object sender, System.Windows.DragEventArgs e)
        {
            e.Effects = (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Text))
                ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void ResumeDropBorder_DragLeave(object sender, System.Windows.DragEventArgs e)
        {
            ResumeDragOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }

        private void ResumeDropBorder_Drop(object sender, System.Windows.DragEventArgs e)
        {
            ResumeDragOverlay.Visibility = Visibility.Collapsed;
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                    LoadResumeFromFile(files[0]);
            }
            else if (e.Data.GetDataPresent(DataFormats.Text))
            {
                ResumeTextBox.Text = (string)e.Data.GetData(DataFormats.Text);
            }
            e.Handled = true;
        }

        // ══════════════════════════════════════════════════════════════════════
        // SCREEN ANALYSIS  (F8 = the active screen  |  F9 = the primary monitor)
        // ══════════════════════════════════════════════════════════════════════
        private bool _isScreenAnalyzing = false;

        /// <summary>
        /// Size of the last screenshot sent, in KB. Recorded because the wait
        /// after pressing F8 is mostly this number travelling up a home
        /// connection, and that is the one part of the delay we can act on.
        /// </summary>
        private int _lastCaptureKb;

        private Task HandleScreenAnalysisAsync()            => RunScreenAnalysis(primaryOnly: false);
        private Task HandlePrimaryScreenAnalysisAsync()     => RunScreenAnalysis(primaryOnly: true);

        /// <summary>
        /// True while the interviewer is sharing their screen, so every question
        /// is answered from the screen without the user pressing anything.
        ///
        /// Deciding when to press Analyze is the hard part of this feature in a
        /// real interview. The interviewer says "so, solve this one" and by the
        /// time the user has thought about which key to press, they have been
        /// silent for three seconds in front of someone. Turning this on once,
        /// when sharing starts, removes the decision for the rest of the call.
        /// </summary>
        private bool _watchScreenMode;

        private void WatchScreenOption_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
            ProfileDropdownPopup.IsOpen = false;
            SavedResumesPopup.IsOpen = false;
            ToggleWatchScreen();
        }

        /// <summary>Reads the screen once, the same as F8 and the compact bar.</summary>
        private void ReadScreenPill_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            ActivityDiary.Track("button_clicked", ("id", "read_screen"));
            ActivityDiary.Track("screen_read_requested", ("via", "button"));
            _ = HandleScreenAnalysisAsync();
        }

        /// <summary>
        /// Flips the watch preference and tells the compact bar, which shows it
        /// as a colour on its Read screen button.
        ///
        /// Reached from Settings only. Both toolbars used to carry it as a
        /// switch, and it is not a thing anyone changes with an interviewer
        /// waiting — the button in each toolbar is now the one-shot read, which
        /// is what someone actually presses mid-interview.
        /// </summary>
        private void ToggleWatchScreen()
        {
            _watchScreenMode = !_watchScreenMode;
            SettingsWindow.SetWatchScreenEnabled(_watchScreenMode);
            UpdateWatchScreenUi();
            DebugWindow.Log("SCREEN", $"Screen-share watch {(_watchScreenMode ? "ON" : "OFF")}");

            // Watching means every question is a screen question, so the screen
            // can be captured before one is asked instead of during the silence
            // after it. Only while watching: taking the screen on a timer when
            // the user has not asked for that is not a performance decision.
            if (_watchScreenMode && _interviewStarted && !_inSetupStep)
                StartPreparedShots();
            else
                StopPreparedShots();

            AiAnswerBox.Text = _watchScreenMode
                ? "Watching the shared screen.\n\n" +
                  "Every question now gets answered from your whole screen, so you do not need " +
                  "to press anything when they ask you to look at something, and it does not " +
                  "matter which window you clicked last.\n\n" +
                  "Keep the problem large on screen. The whole monitor is read at once, so a " +
                  "maximised window is easier for it than a small one.\n\n" +
                  "Turn this off when they stop sharing. F8 still reads just the window you are in."
                : "Stopped watching the screen.\n\n" +
                  "Questions are answered from what is said again. Press F8 any time you want " +
                  "the screen read.";
        }

        private void UpdateWatchScreenUi()
        {
            if (WatchScreenPillLabel == null || WatchScreenIcon == null) return;

            // The button remains a one-shot action, but a subtle colour alone
            // is not enough disclosure when continuous screen context is armed.
            WatchScreenPillLabel.Text = _watchScreenMode ? "Screen live" : "Screen";
            if (AnalyzePill != null)
                AnalyzePill.ToolTip = _watchScreenMode
                    ? "Screen context is ON for this interview. Click to read it now; turn continuous screen context off in Settings."
                    : "Read the screen once and answer from it (F8 this window, F9 main screen, F7 a part you select).";

            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                _watchScreenMode ? "#EDF4FF" : "#A7B6C8"));
            WatchScreenPillLabel.Foreground = Brushes.White;
            WatchScreenIcon.Stroke = brush;

            answerWindow?.SetWatchScreenState(_watchScreenMode);
        }

        /// <summary>
        /// True while the region picker is on screen. isProcessing and
        /// _isScreenAnalyzing are only set once a capture starts, and the picker
        /// runs before that, so nothing stopped a second F7 from opening a second
        /// full-screen selection overlay on top of the first. Both would be
        /// waiting for a drag, over the interview.
        /// </summary>
        private bool _regionPickerOpen;

        /// <summary>
        /// Times the wait the user actually feels: from releasing the key to the
        /// first word appearing. Server-side measurements kept saying the model
        /// answers in 0.15s while the person in front of the app was waiting
        /// seconds, because almost none of that time was the model.
        /// </summary>
        private Stopwatch? _turnStopwatch;
        private long _waitedForWordsMs;

        private async Task HandleRegionScreenAnalysisAsync()
        {
            if (isProcessing || _isScreenAnalyzing || _regionPickerOpen) return;

            bool? selected;
            RegionCaptureWindow picker;
            _regionPickerOpen = true;
            try
            {
                picker = new RegionCaptureWindow();
                selected = picker.ShowDialog();
            }
            finally { _regionPickerOpen = false; }
            if (selected != true || picker.SelectedRegion.Width <= 0 || picker.SelectedRegion.Height <= 0)
                return;

            await RunScreenAnalysis(primaryOnly: false, selectedRegion: picker.SelectedRegion);
        }

        /// <summary>
        /// Completes once the compositor has drawn a frame, so a caller that just
        /// hid a window knows the screen no longer contains it. Falls back to a
        /// short wait if no frame arrives, which keeps a capture from hanging on a
        /// machine where rendering has stalled.
        /// </summary>
        private static Task WaitForRenderedFrameAsync()
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            EventHandler? onRendered = null;
            onRendered = (_, _) =>
            {
                CompositionTarget.Rendering -= onRendered;
                done.TrySetResult(true);
            };
            CompositionTarget.Rendering += onRendered;

            return Task.WhenAny(done.Task, Task.Delay(250))
                       .ContinueWith(_ => CompositionTarget.Rendering -= onRendered,
                                     TaskScheduler.FromCurrentSynchronizationContext());
        }

        private async Task RunScreenAnalysis(bool primaryOnly, Int32Rect? selectedRegion = null)
        {
            // Guard: don't double-fire while already processing
            if (isProcessing || _isScreenAnalyzing) return;

            // Someone reading their screen (a coding round) can be silent for minutes; "Nothing heard yet" told a paying
            // customer something was wrong in the middle of one, twice (2026-10-28). Not shown once the screen is used.
            _interviewSilentTipShown = true;

            // Credits check. A guest gets the free answers once (tracked by device ID).
            if (OutOfAnswersHere())
            {
                await Task.WhenAny(FetchAndDisplayCreditsAsync(force: true), Task.Delay(3000));
                // A second F8 got past the guard above while this waited.
                if (isProcessing || _isScreenAnalyzing) return;
            }
            if (OutOfAnswersHere())
            {
                int remaining = UserSession.Credits;
                bool isGuest = !UserSession.IsLoggedIn;
                AiAnswerBox.Text = isGuest
                    // No numbers for paid plans (owner, 2026-10-27: a number reads as a small limit).
                    ? "Your free answers are used.\n\n" +
                      "Pro gives you a whole month of answers, enough for many interviews, and you can cancel any time.\n" +
                      "Upgrade now at replysis.com/pricing"
                    : OnFreeTrial()
                      ? "Your free answers are used.\n\n" +
                        "That is what Replysis does in a real interview. Pro gives you a whole month of answers, " +
                        "enough for many interviews, and you can cancel any time.\n" +
                        "Upgrade now at replysis.com/pricing"
                      : "You are out of answers.\n\n" +
                        "Upgrade your plan or add answers to continue\n" +
                        "using Screen AI and other advanced features.";
                // The answer box is plain text, so the direct link is the banner's Upgrade now button (owner, 2026-10-27).
                if (isGuest || OnFreeTrial()) ShowProblemOnce(ListeningProblems.Kind.NoCredits, speechProblem: false);
                return;
            }

            _isScreenAnalyzing = true;
            isProcessing       = true;
            var diaryClock = Stopwatch.StartNew();
            long diaryFirstMs = 0;
            try { _aiCts?.Cancel(); } catch { }
            using var screenOwner = new CancellationTokenSource();
            _aiCts = screenOwner;
            var screenCt = screenOwner.Token;
            UpdateMicUi();

            // ── Phase 1: scanning state ───────────────────────────────────────
            string captureLabel = selectedRegion.HasValue ? "the selected area" : primaryOnly ? "the main screen" : "your screen";
            ThinkingLabel.Text = $"Capturing {captureLabel}...";
            ThinkingHintLabel.Visibility = Visibility.Collapsed;
            ThinkingPanel.Visibility = Visibility.Visible;

            // Keep our own windows out of the screenshot.
            //
            // The way to do that is not to hide them. Windows can mark a window as
            // invisible to screen capture, and a marked window is simply absent
            // from the copied pixels while staying on screen for the person using
            // it. So there is nothing to hide, and nothing to wait for.
            //
            // This used to drop both windows to zero opacity and wait for the
            // compositor, which the user saw as the app blinking out and back on
            // every single capture. That blink is the whole reason this felt like
            // a screenshot tool instead of part of the app.
            //
            // Hiding remains as the fallback for Windows 10 builds older than
            // version 2004, where the capture flag does not exist.
            bool answerWasVisible = answerWindow?.IsVisible == true;
            AnswerWindow? cloakedAnswer = answerWasVisible ? answerWindow : null;

            bool mainCloaked = WindowStealth.TryBeginCaptureHidden(this, out bool mainWasExcluded);

            bool answerCloaked = true, answerWasExcluded = true;
            if (cloakedAnswer != null)
                answerCloaked = WindowStealth.TryBeginCaptureHidden(cloakedAnswer, out answerWasExcluded);

            bool cloaked = mainCloaked && answerCloaked;
            double savedOpacity = this.Opacity;

            void RestoreWindows()
            {
                WindowStealth.EndCaptureHidden(this, mainWasExcluded);
                WindowStealth.EndCaptureHidden(cloakedAnswer, answerWasExcluded);

                if (cloaked) return;
                this.Opacity = savedOpacity;
                // Window.Opacity back to 1.0; the visual opacity the user chose
                // stays controlled by MainBorder.Opacity.
                if (cloakedAnswer != null) cloakedAnswer.Opacity = 1.0;
            }

            if (!cloaked)
            {
                this.Opacity = 0;
                if (cloakedAnswer != null) cloakedAnswer.Opacity = 0;
                await WaitForRenderedFrameAsync();
                await Task.Delay(90);
            }
            else if (!mainWasExcluded || !answerWasExcluded)
            {
                // The flag was applied just now rather than already being on, so
                // give the compositor the single frame it needs to take effect.
                await WaitForRenderedFrameAsync();
            }

            // ── Phase 2: capture ──────────────────────────────────────────────
            byte[] imageBytes;
            // The view the background reader already sent, when it still shows this screen. The server read it the moment
            // it arrived, so the answer skips the read it would otherwise start now: measured 1.0 to 1.6 s of every F8 on a
            // coding screen (server log 2026-12-01, read=now), and on a slow line the upload of a new picture as well.
            var reusedIds = new List<string>();
            string? reusedWords = null;
            try
            {
                if (!selectedRegion.HasValue && !primaryOnly && PreparedViewUsableForF8())
                {
                    var check = Stopwatch.StartNew();
                    // Signatures only: the capture stops before the encode, which is most of its cost.
                    string nowFine = await Task.Run(() =>
                    {
                        ScreenAnalyzer.CaptureScreen(wholeScreen: true, _ => true);
                        return ScreenAnalyzer.LastCaptureFineSignature;
                    });
                    double aheadSecs = (DateTime.UtcNow - _preparedShotIdUtc).TotalSeconds;
                    if (ScreenAnalyzer.SameScreenClosely(nowFine, _uploadedFineSignature) && PreparedViewUsableForF8())
                    {
                        reusedIds.Add(_preparedShotId);
                        if (!LineCarriesPictures() && !string.IsNullOrEmpty(_preparedWords)) reusedWords = _preparedWords;
                        // Each id answers one question on the server, so it is spent here.
                        _recentShotIds.Clear();
                        _preparedShotId = "";
                        DebugWindow.Log("SCREEN", $"F8: the screen matches the view sent ahead {aheadSecs:F0}s ago; answering from it, no upload ({check.ElapsedMilliseconds}ms check; " +
                            ScreenAnalyzer.DescribeDifference(_uploadedFineSignature, nowFine) + ").");
                    }
                    else
                    {
                        DebugWindow.Log("SCREEN", $"F8: the screen changed since the view sent ahead; reading it fresh ({check.ElapsedMilliseconds}ms check; " +
                            ScreenAnalyzer.DescribeDifference(_uploadedFineSignature, nowFine) + ").");
                    }
                }
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SCREEN", "F8: could not compare with the view sent ahead (" + ex.GetType().Name + "); reading it fresh.");
                reusedIds.Clear();
                reusedWords = null;
            }
            try
            {
                // The picture still goes with a reused view, unless the one sent ahead is to hand: it only travels if the
                // model declines and the question is asked again, since the id is spent the moment the server uses it.
                byte[]? sentAhead = reusedIds.Count > 0 && LineCarriesPictures() ? _preparedShot : null;
                imageBytes = sentAhead is { Length: > 0 } ? sentAhead : await Task.Run(() => selectedRegion.HasValue
                    ? ScreenAnalyzer.CaptureRegion(
                        selectedRegion.Value.X, selectedRegion.Value.Y,
                        selectedRegion.Value.Width, selectedRegion.Value.Height)
                    : primaryOnly
                        ? ScreenAnalyzer.CapturePrimaryScreen()
                        : ScreenAnalyzer.CaptureScreen());
                _lastCaptureKb = imageBytes.Length / 1024;
#if DEBUG
                // Developer builds only: keep what the model is sent, to look at it.
                try { File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "replysis-last-capture.png"), imageBytes); } catch { }
#endif
                DebugWindow.Log("SCREEN", sentAhead is { Length: > 0 }
                    ? $"Captured nothing new: the view sent ahead ({_lastCaptureKb} KB) is the screen, kept only for a retry"
                    : $"Captured {_lastCaptureKb} KB from {ScreenAnalyzer.LastCaptureTarget}");
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SCREEN_ERR", ex.Message);
                RestoreWindows();
                if (screenCt.IsCancellationRequested || !ReferenceEquals(_aiCts, screenOwner)) return;
                ReportProblem("screen", "screen-capture-failed", "Screen capture failed: " + ex.Message);
                AiAnswerBox.Text = "Could not read the screen this time. Press F8 to try again.";
                _isScreenAnalyzing = false;
                StopThinkingUi();
                return;
            }

            // Undo whatever was needed to keep us out of the shot. When the capture
            // flag did the work this is a no-op the user never saw.
            RestoreWindows();
            if (screenCt.IsCancellationRequested || !ReferenceEquals(_aiCts, screenOwner)) return;

            // Clear overlay content so user sees a clean state while analysis streams in
            if (_isCameraMode && answerWindow != null)
            {
                answerWindow.UpdateAnswer("");
                answerWindow.UpdateQuestion("Analyzing screen...");
            }

            // ── Phase 3: stream from vision AI ───────────────────────────────
            // Deliberately not naming the model. The Groq vision model this used to
            // name is decommissioned and requests fall through to the other
            // provider, so a named label told the user something untrue.
            ThinkingLabel.Text = "Reading your screen...";

            // A picture the background timer was sending ahead would share the line with this one. F8 is the one being
            // waited on, so the other steps aside, the same as it does for a spoken question.
            CancelPreparedUpload();

            string resumeCtx  = ResumeParser.ExtractFacts(ResumeTextBox.Text);

            // Name what was captured. An answer about the wrong window used to be
            // indistinguishable from a bad answer about the right one, so the only
            // way to tell was to reason about which window happened to be in front
            // when the key was pressed. Saying it outright turns that into a
            // mistake the user spots instantly.
            string target     = ScreenAnalyzer.LastCaptureTarget;
            // One quiet line saying what was read, then the answer in exactly the shape a spoken answer has: the part to
            // say, the code in its own panel, the complexity under it. It used to stack every screen answer on top of
            // the one before, with the code of only the newest in the panel, so older answers lost their code; those
            // are now one step back with Ctrl+Alt+Left, like every other answer.
            // A reused view is the whole screen, whose name is the generic "your screen"; it reads once, not twice.
            string header     = string.IsNullOrWhiteSpace(target) || target == "your screen"
                ? "From your screen\n\n"
                : $"From your screen: {target}\n\n";

            // What the screen shows for the text so far: the same cleaning a finished answer gets, so headings and
            // fences never show raw while it streams and then jump into place at the end.
            string ComposeScreenAnswer(string raw)
            {
                try { return ScreenAnalyzer.RewriteNothingAsked(AnswerClosers.StripTrailingOffer(ScreenAnalyzer.PostProcess(raw), allowClosingQuestion: true)); }
                catch { return raw; }
            }

            void ShowScreenAnswer(string composed, bool scrollToEnd)
            {
                ShowAnswer(composed, scrollToEnd);
                AiAnswerBox.Text = header + AiAnswerBox.Text;
                if (scrollToEnd) AiAnswerBox.ScrollToEnd();
            }

            // Nothing of the previous answer stays up beside the new one (its code panel least of all).
            ClearAnswer();

            var sb = new StringBuilder();
            int tokenCount = 0;

            try
            {
                try
                {
                    await foreach (var token in ScreenAnalyzer.AnalyzeStreamAsync(
                                       imageBytes, resumeCtx, spokenQuestion: null,
                                       preparedImageIds: reusedIds.Count > 0 ? reusedIds : null, ct: screenCt,
                                       screenText: reusedWords))
                    {
                        screenCt.ThrowIfCancellationRequested();
                        sb.Append(token);
                        tokenCount++;

                        // First token → hide the "analyzing..." indicator
                        if (tokenCount == 1)
                        {
                            ThinkingPanel.Visibility = Visibility.Collapsed;
                            diaryFirstMs = diaryClock.ElapsedMilliseconds;
                            DebugWindow.Log("SPEED", $"F8 first words {diaryFirstMs}ms after the press ({(reusedIds.Count > 0 ? "view sent ahead" : "new picture")}).");
                        }

                        // Paint the first few tokens the moment they land, then
                        // settle into batches of three. Batching from the start
                        // left a gap where the indicator had gone and no words had
                        // appeared yet, so the fastest part of the wait was the
                        // part that looked emptiest.
                        if (tokenCount <= 3 || tokenCount % 3 == 0 || token.Contains('\n'))
                        {
                            string soFar = ComposeScreenAnswer(sb.ToString());
                            ShowScreenAnswer(soFar, scrollToEnd: true);
                            if (_isCameraMode && answerWindow != null)
                                answerWindow.UpdateAnswer(soFar);
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (screenCt.IsCancellationRequested || !ReferenceEquals(_aiCts, screenOwner)) return;
                    DebugWindow.Log("SCREEN_ERR", $"Stream failed: {ex.Message}");
                    // Whatever already arrived stays up. Replacing it with the error took away the part the candidate
                    // was already reading aloud, which a spoken answer that stops part way never does.
                    string partial = sb.Length > 0 ? ComposeScreenAnswer(sb.ToString()) : "";
                    if (!string.IsNullOrWhiteSpace(partial))
                    {
                        const string stopped = "The rest of this answer did not arrive. Press F8 to read the screen again.";
                        // Added to the prose after the layout, so a code block cut off part way cannot swallow it.
                        ShowScreenAnswer(partial, scrollToEnd: false);
                        AiAnswerBox.Text = AiAnswerBox.Text.TrimEnd() + "\n\n" + stopped;
                        AiAnswerBox.ScrollToEnd();
                        if (_isCameraMode && answerWindow != null)
                            answerWindow.UpdateAnswer(partial + "\n\n" + stopped);
                    }
                    else
                    {
                        AiAnswerBox.Text = ex.Message;
                        if (_isCameraMode && answerWindow != null)
                            answerWindow.UpdateAnswer(ex.Message);
                    }
                    _ = FetchAndDisplayCreditsAsync();
                    return;
                }

                // ── Phase 4: post-process + finalise display ──────────────────────
                // PostProcess normalises section headers, removes stray markdown,
                // and collapses excess blank lines — runs instantly on the final string.
                if (screenCt.IsCancellationRequested || !ReferenceEquals(_aiCts, screenOwner)) return;
                // Offers to say more come off the end of a screen answer too (a question stays: here it is part of reading the screen).
                // Through the same function the streaming text used, so the plain "no question on this screen" line is not replaced
                // by the raw heading when the answer finishes (the streaming view had it, the final step did not).
                string finalResult = ComposeScreenAnswer(sb.ToString());
                if (string.IsNullOrWhiteSpace(finalResult))
                {
                    ReportProblem("screen", "screen-no-answer", "Screen AI returned no answer");
                    AiAnswerBox.Text = "Screen AI returned no answer. Please try again.";
                    return;
                }

                // The code goes to the SOLUTION panel, the same as it does for a
                // spoken answer.
                //
                // This path wrote straight to the text box instead, so the panel
                // and its Copy code button never appeared for a screen answer —
                // the one place they matter most, because a screen answer is
                // usually the code the candidate is about to paste. They were
                // left copying it out of a paragraph by hand, fence markers and
                // all, guessing where the code started and stopped. The panel
                // has existed the whole time; F8 simply never reached it.
                //
                // ShowAnswer fills the panel and leaves the prose behind; the one-line
                // header goes in front of that prose.
                ShowScreenAnswer(finalResult, scrollToEnd: false);
                AiAnswerBox.ScrollToHome();
                DiaryAnswerShown("screen", diaryFirstMs, diaryClock.ElapsedMilliseconds, finalResult);
#if DEBUG
                // Developer builds only: write down exactly what the screen answer shows, to read it back.
                try
                {
                    string nl = Environment.NewLine;
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "replysis-last-screen-answer.txt"),
                        "=== RAW FROM THE MODEL ===" + nl + sb + nl + nl +
                        "=== ANSWER BOX ===" + nl + AiAnswerBox.Text + nl + nl +
                        "=== CODE PANEL (" + (CodePanel.Visibility == Visibility.Visible ? "visible" : "hidden") + ", " + CodeLanguageLabel.Text + ") ===" + nl + _currentAnswerCode + nl + nl +
                        "=== COMPLEXITY (" + (ComplexityBar.Visibility == Visibility.Visible ? "visible" : "hidden") + ") ===" + nl + ComplexityLabel.Text);
                }
                catch { }
#endif

                string screenLabel = string.IsNullOrWhiteSpace(target) ? "From your screen" : $"From your screen: {target}";
                if (_isCameraMode && answerWindow != null)
                {
                    answerWindow.UpdateAnswer(finalResult);
                    answerWindow.UpdateQuestion(screenLabel);
                }

                // Kept like every other answer, so Ctrl+Alt+Left / Right reach it. Pressing the screen key is a
                // deliberate act, so it is shown even if an older answer was being read.
                _answers.Append(screenLabel, finalResult);
                _answers.JumpToNewest();
                UpdateHistoryNav();

                // Persist to session log + history for smart follow-up voice questions
                AppendToSessionLog("[Screen Analysis]", finalResult);
                PromptBuilder.AddToHistory("Analyze what is currently on my screen", finalResult);
                _ = FetchAndDisplayCreditsAsync();

                DebugWindow.Log("SCREEN", $"Done — {tokenCount} tokens, {finalResult.Length} chars");
            }
            finally
            {
                if (ReferenceEquals(_aiCts, screenOwner)) StopThinkingUi();
            }
        }

        private void ResumeToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            SetResumePanelCollapsed(!_resumeCollapsed, animate: true);
        }

        // ══════════════════════════════════════════════════════════════════════
        // SETUP STEP  →  INTERVIEW STEP
        //
        // The app opens on a full-panel Setup: resume, job details, and the
        // explained Auto/Manual and Interview/Practice cards, all at full
        // width rather than squeezed into the 260px sidebar. "Start Interview"
        // shrinks Setup back to that sidebar width and slides the Interview
        // view (transcript, AI answer, the mic toolbar's segments) in from the
        // right. Nothing about the interview engine changes - this only
        // decides which part of the existing layout is on screen and how wide
        // the resume column is, reusing the same GridLengthAnimation the old
        // collapse/expand toggle already used.
        // ══════════════════════════════════════════════════════════════════════
        private bool _inSetupStep = true;

        private void EnterSetupStep(bool animate)
        {
            // Setup may contain resume and account data. Never capture it as
            // interview screen context, even when the preference is enabled.
            StopPreparedShots();
            _inSetupStep = true;
            BackToSetupBtn.Visibility = Visibility.Collapsed;
            ResumeToggleBtn.Visibility = Visibility.Collapsed;
            HeaderMicArea.Visibility = Visibility.Collapsed;
            HeaderScreenToolsArea.Visibility = Visibility.Collapsed;
            SetupCreditsSummary.Visibility = Visibility.Visible;
            // ResumeColumn is about to be forced to the full-page Setup width
            // below regardless of collapse state, so the flag SetResumePanelCollapsed
            // tracks would go stale here - reset it so the next "Start
            // Interview" (EnterInterviewStep) actually re-collapses instead of
            // seeing _resumeCollapsed already true and doing nothing.
            _resumeCollapsed = false;
            ResumePanel.Opacity = 1;
            ResumePanel.Visibility = Visibility.Visible;
            // The glass backdrop's transparency is for hiding this window from
            // screen share during a real interview - it exists to be hard to
            // see. Setup is never on screen during a call, so that same
            // transparency here just makes the page hard to read against
            // whatever's behind it. Force it solid; EnterInterviewStep restores
            // whatever the user actually configured.
            if (MainAppBorder != null)
                MainAppBorder.Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0F, 0x17));
            SetupPageTitle.Visibility = Visibility.Visible;
            MainContentColumn.Width = new GridLength(0);
            SetupRightCol.Width = new GridLength(1.1, GridUnitType.Star);
            SetupDividerCol.Width = new GridLength(28);
            SetupRightDivider.Visibility = Visibility.Visible;
            SetupRightScroll.Visibility = Visibility.Visible;
            StartInterviewPin.Visibility = Visibility.Visible;

            if (!animate)
            {
                ResumeColumn.BeginAnimation(System.Windows.Controls.ColumnDefinition.WidthProperty, null);
                ResumeColumn.Width = new GridLength(1, GridUnitType.Star);
                MainContentArea.BeginAnimation(UIElement.OpacityProperty, null);
                MainContentArea.Opacity = 0;
                MainContentArea.Visibility = Visibility.Collapsed;
                ResumePanel.Opacity = 1;
                ResumePanel.Visibility = Visibility.Visible;
                return;
            }

            // GridLengthAnimation interpolates raw GridLength.Value numbers and
            // always rebuilds the result as Pixel (see GridLengthAnimation.cs) -
            // animating straight to GridLength(1, Star) makes it land on
            // "1 pixel wide", not "fill the space". That's the black screen
            // this used to produce going back to Setup: the sidebar really was
            // rendering, at ~1px. Animate to an actual pixel target instead,
            // then snap to true Star on completion so it stays responsive to
            // window resizes afterward.
            double targetPixelWidth = Math.Max(240, InterviewContent.ActualWidth - 40);
            var duration = new Duration(TimeSpan.FromMilliseconds(260));
            var widthAnim = new GridLengthAnimation
            {
                From = new GridLength(Math.Max(0, ResumeColumn.ActualWidth)),
                To = new GridLength(targetPixelWidth),
                Duration = duration
            };
            widthAnim.Completed += (_, _) =>
            {
                ResumeColumn.BeginAnimation(System.Windows.Controls.ColumnDefinition.WidthProperty, null);
                ResumeColumn.Width = new GridLength(1, GridUnitType.Star);
            };
            var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(MainContentArea.Opacity, 0, duration);
            fadeOut.Completed += (_, _) => MainContentArea.Visibility = Visibility.Collapsed;

            ResumeColumn.BeginAnimation(System.Windows.Controls.ColumnDefinition.WidthProperty, widthAnim);
            MainContentArea.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }

        // collapseResumeColumn=false skips animating ResumeColumn's width here
        // entirely, for the one caller (HandleSpaceDown's auto-advance) where
        // SetResumePanelCollapsed animates that same property a moment later
        // anyway - see the comment at that call site for what went wrong when
        // both tried to.
        private void EnterInterviewStep(bool animate, bool collapseResumeColumn = true)
        {
            // Start Interview, or Space / the mic straight from Setup: both begin the interview.
            if (_inSetupStep) ActivityDiary.Track("interview_started");
            _inSetupStep = false;
            _problemsShown.Clear();
            _autoPausedForIdle = false;
            if ((_interviewStarted || TestPreparesShots) && _watchScreenMode) StartPreparedShots();
            SetupPageTitle.Visibility = Visibility.Collapsed;
            MainContentColumn.Width = new GridLength(1, GridUnitType.Star);
            // Same narrow, resume-only sidebar production has always had - the
            // explained listening cards and the pinned Start button belong to
            // the full-page Setup step only, not the cramped Interview sidebar.
            SetupRightCol.Width = new GridLength(0);
            SetupDividerCol.Width = new GridLength(0);
            SetupRightDivider.Visibility = Visibility.Collapsed;
            SetupRightScroll.Visibility = Visibility.Collapsed;
            StartInterviewPin.Visibility = Visibility.Collapsed;
            HeaderMicArea.Visibility = Visibility.Visible;
            HeaderScreenToolsArea.Visibility = Visibility.Visible;
            SetupCreditsSummary.Visibility = Visibility.Collapsed;
            ApplyMainWindowOpacity(); // restore the user's actual glass setting

            if (!animate)
            {
                // Setup is done - collapse the resume sidebar out of the way
                // immediately rather than leaving it expanded until the user
                // presses Space, since "Start Interview" already says they're
                // finished with it. SetResumePanelCollapsed is the same
                // mechanism the toggle arrow uses, so re-expanding later
                // behaves exactly like it always has.
                if (collapseResumeColumn) SetResumePanelCollapsed(true, animate: false);
                MainContentArea.BeginAnimation(UIElement.OpacityProperty, null);
                MainContentArea.Opacity = 1;
                MainContentArea.Visibility = Visibility.Visible;
                MainContentShift.X = 0;
                // Not ResumeToggleBtn: re-opening a bare sidebar next to the
                // interview is the thing being removed here. Back to Setup is
                // the one way back to the resume/job details now - they were
                // already handled before Start Interview was pressed.
                BackToSetupBtn.Visibility = Visibility.Visible;
                return;
            }

            if (collapseResumeColumn) SetResumePanelCollapsed(true, animate: true);

            MainContentArea.Visibility = Visibility.Visible;
            MainContentArea.Opacity = 0;
            MainContentShift.X = 36;
            var fadeIn  = new System.Windows.Media.Animation.DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(360)))
                { BeginTime = TimeSpan.FromMilliseconds(120), EasingFunction = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
            var slideIn = new System.Windows.Media.Animation.DoubleAnimation(36, 0, new Duration(TimeSpan.FromMilliseconds(400)))
                { BeginTime = TimeSpan.FromMilliseconds(120), EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
            fadeIn.Completed += (_, _) =>
            {
                BackToSetupBtn.Visibility = Visibility.Visible;
            };

            MainContentArea.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            MainContentShift.BeginAnimation(TranslateTransform.XProperty, slideIn);
        }

#if DEBUG
        // Developer builds only: REPLYSIS_AUTOTEST=1 opens straight into an Auto,
        // Interview-audio session and logs the exact question each turn sends,
        // so Auto can be tested end to end with recorded speech and no clicks.
        // Never compiled into a release build.
        private bool _autoTestHarness;

        // Not saved: the owner's own Short/Detailed choice is left alone.
        private void ApplyAutoTestLengthOverride()
        {
            string len = Environment.GetEnvironmentVariable("REPLYSIS_AUTOTEST_LENGTH") ?? "";
            if (len == "detailed") PromptBuilder.DetailedAnswers = true;
            if (len == "short") PromptBuilder.DetailedAnswers = false;
        }
        private void ArmAutoTestHarness()
        {
            ArmWindowTour();   // REPLYSIS_TEST_WINDOW_TOUR: every window and menu, one at a time (MainWindow.WindowTour.cs)

            // Developer builds only: REPLYSIS_AUTOTEST_WAKE=<seconds> runs what the app does when the computer wakes, that long after
            // launch, so the reconnect can be tested without putting the computer to sleep. The operating system's own wake
            // notification is the one part this cannot cover.
            if (int.TryParse(Environment.GetEnvironmentVariable("REPLYSIS_AUTOTEST_WAKE"), out int wakeAfter) && wakeAfter > 0)
            {
                var wake = new DispatcherTimer { Interval = TimeSpan.FromSeconds(wakeAfter) };
                wake.Tick += (_, _) =>
                {
                    wake.Stop();
                    DebugWindow.Log("AUTOTEST", "pretending the computer just woke up");
                    _ = ReconnectAfterWakeAsync(0);
                };
                wake.Start();
            }

            // Developer builds only: REPLYSIS_AUTOTEST_SCREEN=<seconds> presses the screen-read key (F8) that long after
            // launch, with the interview view showing, so the screen answer can be tested and photographed without
            // anyone at the keyboard (the real hook ignores synthetic keys on purpose). REPLYSIS_AUTOTEST_SCREEN_REPEAT=<seconds>
            // presses it again at that interval. Never compiled into a release build.
            if (int.TryParse(Environment.GetEnvironmentVariable("REPLYSIS_AUTOTEST_SCREEN"), out int screenAfter) && screenAfter > 0)
            {
                int.TryParse(Environment.GetEnvironmentVariable("REPLYSIS_AUTOTEST_SCREEN_REPEAT"), out int screenRepeat);
                var press = new DispatcherTimer { Interval = TimeSpan.FromSeconds(screenAfter) };
                press.Tick += (_, _) =>
                {
                    if (screenRepeat > 0) press.Interval = TimeSpan.FromSeconds(screenRepeat); else press.Stop();
                    if (_inSetupStep) StartInterviewStep_Click(this, new RoutedEventArgs());
                    DebugWindow.Log("AUTOTEST", "pressing F8 (screen read)");
                    _ = HandleScreenAnalysisAsync();
                };
                press.Start();
            }

            if (Environment.GetEnvironmentVariable("REPLYSIS_SHOW_NOLISTEN") == "1")
            {
                // Screenshot aid: show the out-of-listening-time screens.
                var show = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                show.Tick += (_, _) =>
                {
                    show.Stop();
                    UserSession.SimulateOutOfListeningTime();
                    _audioMinutesRemaining = 0;
                    _engineOnline = false;
                    UpdateMicUi();
                    DebugWindow.Log("AUTOTEST", "showing the out-of-listening-time screens");
                };
                show.Start();
            }
            if (Environment.GetEnvironmentVariable("REPLYSIS_AUTOTEST") != "1") return;
            _autoTestHarness = true;
            var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            wait.Tick += (_, _) =>
            {
                if (!_engineOnline) return;
                wait.Stop();
                SelectAudioSource(practice: Environment.GetEnvironmentVariable("REPLYSIS_AUTOTEST_PRACTICE") == "1");
                ApplyAutoTestLengthOverride();
                SelectListeningMode(ListeningMode.Auto);
                StartInterviewStep_Click(this, new RoutedEventArgs());
                DebugWindow.Log("AUTOTEST", "armed: Auto, interview step");
            };
            wait.Start();
        }
#endif

        private async void StartInterviewStep_Click(object sender, RoutedEventArgs e)
        {
            if (!_inSetupStep) return;

            // Finish intentionally closes the previous session before showing
            // Past Sessions. Starting again from Setup must therefore prepare a
            // fresh encrypted transcript instead of reusing the finished file.
            if (!isRecording)
            {
                var button = sender as System.Windows.Controls.Button;
                if (button != null) button.IsEnabled = false;
                try
                {
                    await StartNewSessionAsync();
                }
                finally
                {
                    if (button != null) button.IsEnabled = true;
                }

                if (!isRecording)
                {
                    ShowInAppAlert(
                        "Interview could not start",
                        "Replysis could not create the local session file. Check available storage and try again.");
                    return;
                }
            }
            ActivityDiary.Track("button_clicked", ("id", "start"));
            EnterInterviewStep(animate: true);
        }

        private void BackToSetupStep_Click(object sender, RoutedEventArgs e)
        {
            if (_inSetupStep) return;
            ActivityDiary.Track("button_clicked", ("id", "setup"));
            ActivityDiary.Track("back_to_setup");
            EnterSetupStep(animate: true);
        }

        private void SetResumePanelCollapsed(bool collapse, bool animate)
        {
            if (_resumeCollapsed == collapse) return;

            _resumeCollapsed = collapse;
            ResumeToggleBtn.Content = collapse ? "" : "";

            if (!animate)
            {
                ResumeColumn.BeginAnimation(System.Windows.Controls.ColumnDefinition.WidthProperty, null);
                ResumePanel.BeginAnimation(UIElement.OpacityProperty, null);
                ResumeColumn.Width = collapse ? new GridLength(0) : new GridLength(ResumePanelExpandedWidth);
                ResumePanel.Opacity = 1;
                ResumePanel.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
                return;
            }

            double fromWidth = Math.Max(0, ResumeColumn.ActualWidth);
            double toWidth = collapse ? 0 : ResumePanelExpandedWidth;
            double fromOpacity = collapse ? ResumePanel.Opacity : 0;
            double toOpacity = collapse ? 0 : 1;

            ResumePanel.Visibility = Visibility.Visible;
            if (!collapse)
            {
                ResumeColumn.BeginAnimation(System.Windows.Controls.ColumnDefinition.WidthProperty, null);
                ResumeColumn.Width = new GridLength(0);
                ResumePanel.Opacity = 0;
                fromWidth = 0;
            }

            var duration = new Duration(TimeSpan.FromMilliseconds(180));
            var widthAnimation = new GridLengthAnimation
            {
                From = new GridLength(fromWidth),
                To = new GridLength(toWidth),
                Duration = duration
            };
            var opacityAnimation = new System.Windows.Media.Animation.DoubleAnimation
            {
                From = fromOpacity,
                To = toOpacity,
                Duration = duration
            };

            widthAnimation.Completed += (_, _) =>
            {
                if (_resumeCollapsed != collapse) return;

                ResumeColumn.BeginAnimation(System.Windows.Controls.ColumnDefinition.WidthProperty, null);
                ResumePanel.BeginAnimation(UIElement.OpacityProperty, null);
                ResumeColumn.Width = new GridLength(toWidth);
                ResumePanel.Opacity = 1;
                ResumePanel.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
            };

            ResumeColumn.BeginAnimation(System.Windows.Controls.ColumnDefinition.WidthProperty, widthAnimation);
            ResumePanel.BeginAnimation(UIElement.OpacityProperty, opacityAnimation);
        }

        private void ToggleDebugWindow()
        {
            if (_debugWindow == null) return;
            if (_debugWindow.IsVisible) _debugWindow.Hide();
            else { _debugWindow.Show(); _debugWindow.Activate(); }
        }

        /// <summary>
        /// The last chance to stop an exit, and the place every exit is named.
        ///
        /// Both platforms found the same hole. The Mac was found not running with
        /// nothing in the log; so was this app, twice. The Mac added logging and
        /// it named the cause within minutes, one of which was its close button
        /// calling terminate outright. Ours did the same: the cross ended the
        /// process, mid-interview, on one mis-click, with no prompt and no trace.
        ///
        /// So a close while the app is actually working now asks first. Only
        /// then: an idle window closes as it always did, because a confirmation
        /// nobody needs is how people learn to click through confirmations they
        /// do need.
        ///
        /// The kill chord, Ctrl+Shift+F4, deliberately does not ask. It exists
        /// for the case where the window is hidden and there is no taskbar button
        /// to reach, and a prompt would defeat the one thing it is for. It writes
        /// its own line to the log, which now survives the next launch.
        /// </summary>
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);

            bool working = isListening || isProcessing || _flushing || _isScreenAnalyzing;
            if (!working)
            {
                DebugWindow.Log("EXIT", "Closing while idle");
                return;
            }

            bool closeAnyway = StealthDialog.Confirm(
                this,
                "Close Replysis?",
                "Your session is still active. Closing stops listening and any answer in progress. Completed answers stay saved on this computer.",
                "Close app",
                "Keep running",
                destructive: true);

            if (!closeAnyway)
            {
                e.Cancel = true;
                UpdateService.RestartAfterExit = false;
                DebugWindow.Log("EXIT", "Close cancelled: the user kept the session running");
                return;
            }

            DebugWindow.Log("EXIT",
                $"Closing while working (listening={isListening}, answering={isProcessing}), confirmed by the user");
        }

        protected override void OnClosed(EventArgs e)
        {
            // First: the bounded waits below are a slow close, never a freeze to report next launch.
            FreezeWatchdog.Stop(CrashMarker.DefaultFolder);
            _windowClosed = true;
            try { _aiCts?.Cancel(); } catch { }
            _aiCts = null;
            // Stop all timers first so no callbacks fire during teardown
            StopTyper();   // also lets go of the static per-frame event, which would keep this window alive
            transcriptTimer?.Stop();
            thinkingTimer?.Stop();
            creditsRefreshTimer?.Stop();
            warmupTimer?.Stop();
            _engineMonitorTimer?.Stop();
            _sessionTimer?.Stop();
            _autoModeNoticeTimer?.Stop();
            _audioSourceWatchTimer?.Stop();
            _listeningMeterTimer?.Stop();
            _preparedShotTimer?.Stop();
            if (_networkChangedHandler != null)
            {
                System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= _networkChangedHandler;
                _networkChangedHandler = null;
            }
            if (_powerHandler != null)
            {
                Microsoft.Win32.SystemEvents.PowerModeChanged -= _powerHandler;
                _powerHandler = null;
            }
            AlwaysReady.HoldAwake(false);

            // Listening time accumulates between reports, and closing the app
            // mid-interview would have thrown that away. Reporting as you go
            // was meant to stop exactly this, and the last minute was the one
            // case still going unpaid: closing the window is the most likely
            // moment for it, not the least.
            //
            // Bounded, because a shutdown must not hang on a network call. If
            // it does not land in a second and a half the minute is lost, which
            // is the same as before and no worse.
            FlushListeningMeterOnExit();

            // The live transcript is the one thing left in plain text.
            //
            // Everything else the app keeps — the session transcripts, the saved
            // resumes, the job context, the cached speech token — is encrypted
            // for this Windows user. latest.txt is not, because the speech
            // engine writes it and cannot encrypt anything, and it held the last
            // thing an interviewer said until the next launch overwrote it.
            //
            // It has no value once the app is closed: it is a scratch file for
            // the turn in progress. Deleting it on the way out costs nothing and
            // leaves nothing behind.
            try
            {
                string livePath = Path.Combine(AppDataFolder, "latest.txt");
                if (File.Exists(livePath)) File.Delete(livePath);
            }
            catch { }

            // The job-context save is debounced by 500ms, so an edit typed just
            // before closing is still sitting in that window. Flush it before
            // stopping the timer, otherwise the edit is silently discarded.
            if (_jobContextSaveTimer?.IsEnabled == true) SaveJobContext();
            _jobContextSaveTimer?.Stop();

            // Unsubscribe camera events and close overlay window
            if (answerWindow != null && _cameraModeClosedHandler != null)
                answerWindow.CameraModeClosedByUser -= _cameraModeClosedHandler;
            try { answerWindow?.Close(); } catch { }
            answerWindow = null;
            try { _creditsWindow?.Close(); } catch { }
            _creditsWindow = null;
            // Sessions is a panel inside this window now, so there is nothing to
            // close - only its in-flight cloud requests to cancel.
            try { SessionsPanelHost?.Shutdown(); } catch { }

            _globalHotkey?.Dispose();
            _debugWindow?.ForceClose();
            bool hadActiveRecording = isRecording && _savingSessionAudio;
            string recordingId = _recordingSessionId;
            try { File.WriteAllText(Path.Combine(AppDataFolder, "shutdown.flag"), "1"); } catch { }
            EndSession();
            PresenceTracker.Leave();
            PresenceTracker.Stop();
            if (!_sessionWriter.Drain(TimeSpan.FromSeconds(5)))
                DebugWindow.Log("SESSION", "Session writes did not finish within the shutdown deadline.");

            try
            {
                if (!CloudSessionSync.DrainAsync().Wait(TimeSpan.FromSeconds(3)))
                    DebugWindow.Log("CLOUD_SYNC", "Cloud backup did not drain before shutdown.");
            }
            catch (Exception ex)
            {
                DebugWindow.Log("CLOUD_SYNC", $"Shutdown drain failed: {ex.GetBaseException().Message}");
            }

            // Let the engine finish writing the current recording before killing it.
            // This used to be fire-and-forget running alongside the kill below, which
            // lost the race two ways: the process died mid-write, and once
            // KillAndDisposeEngine had nulled the field the wait saw no process and
            // reported success immediately, so an incomplete file was protected.
            // The process also exits as soon as this method returns, so a detached
            // task had no chance to finish. Bounded and shorter than the in-session
            // timeout so closing the app still feels immediate; anything still
            // unprotected is picked up by SecurePendingAudioRecordings on next launch.
            if (hadActiveRecording)
            {
                try
                {
                    bool saved = Task.Run(() =>
                        WaitForRecordingSaveAsync(recordingId, ShutdownRecordingSaveTimeoutMs))
                        .GetAwaiter().GetResult();
                    if (saved) ProtectRecording(sessionNumber);
                }
                catch (Exception ex)
                {
                    DebugWindow.Log("SESSION", $"Could not finish saving the recording on exit: {ex.Message}");
                }
            }

            Interlocked.Increment(ref _engineStartGeneration);
            _engineCts.Cancel();
            _engineCts.Dispose();
            KillAndDisposeEngine();

            base.OnClosed(e);
        }

        private async Task<bool> WaitForRecordingSaveAsync(string recordingId, int timeoutMs)
        {
            if (string.IsNullOrWhiteSpace(recordingId)) return false;

            string path = RecordingSavedPath(recordingId);
            var started = Stopwatch.StartNew();
            while (started.ElapsedMilliseconds < timeoutMs)
            {
                if (File.Exists(Path.Combine(AppDataFolder, $"recording_failed_{recordingId}.flag")))
                {
                    DebugWindow.Log("SESSION", "Audio recording could not be saved. Check disk space and permissions.");
                    return false;
                }
                if (File.Exists(path)) return true;
                try
                {
                    if (speechmaticsProcess == null || speechmaticsProcess.HasExited) return false;
                }
                catch
                {
                    return false;
                }
                await Task.Delay(50).ConfigureAwait(false);
            }

            DebugWindow.Log("SESSION", "Timed out waiting for recording save.");
            return false;
        }

        private void ProtectRecording(int completedSessionNumber)
        {
            string rawPath = Path.Combine(AppDataFolder, $"interview_{completedSessionNumber}.wav");
            if (!File.Exists(rawPath)) return;

            string protectedPath = rawPath + ".dpapi";
            if (!SecureDataProtector.TryProtectBinaryFile(rawPath, protectedPath))
                DebugWindow.Log("SESSION", "Could not protect the completed audio recording; the raw file was retained for recovery.");
        }

        private void SecurePendingAudioRecordings()
        {
            try
            {
                if (!Directory.Exists(AppDataFolder)) return;
                foreach (string rawPath in Directory.EnumerateFiles(AppDataFolder, "interview_*.wav"))
                {
                    if (!SecureDataProtector.TryProtectBinaryFile(rawPath, rawPath + ".dpapi"))
                        DebugWindow.Log("SESSION", $"Could not protect recovered recording: {Path.GetFileName(rawPath)}");
                }
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SESSION", $"Audio recovery cleanup failed: {ex.Message}");
            }
        }

        // ══════════════════════════════════════════════════════════════════════
        // TAB SWITCHING
        // ══════════════════════════════════════════════════════════════════════
        // Tab-less side panel: Resume and Target Role are both always visible.
        // These remain so existing callers keep working.
        private void SwitchToResumeTab()
        {
            ExpandResumeContent();
            if (ResumeTextBox != null) ResumeTextBox.Focus();
        }

        private void SwitchToJobTab()
        {
            if (JobDescBox != null) JobDescBox.Focus();
        }

        // ══════════════════════════════════════════════════════════════════════
        // TARGET ROLE (company + job description)
        // ══════════════════════════════════════════════════════════════════════
        private void CompanyNameBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            _companyName = CompanyNameBox.Text;
            if (CompanyNameWatermark != null)
                CompanyNameWatermark.Visibility = string.IsNullOrWhiteSpace(_companyName)
                    ? Visibility.Visible : Visibility.Collapsed;
            ScheduleJobContextSave();
        }

        private void JobDescBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            _jobDescription = JobDescBox.Text;
            if (JobDescWatermark != null)
                JobDescWatermark.Visibility = string.IsNullOrWhiteSpace(_jobDescription)
                    ? Visibility.Visible : Visibility.Collapsed;
            ScheduleJobContextSave();
        }

        // ══════════════════════════════════════════════════════════════════════
        // SCREENING DETAILS
        //
        // Work type, authorization, availability and pay are asked in the first
        // two minutes of nearly every contract screen, and none of them are on
        // a resume. Without them the app could only guess, and it guessed like
        // a model rather than like this candidate: asked "C2C, W2 or full time?"
        // it produced a paragraph about wanting to grow, which answers nothing
        // and sounds evasive to a recruiter who asked a yes/no question.
        //
        // The user is the only one who knows, so they are asked once, in setup,
        // and it is remembered. Anything left on "Not specified" is left out of
        // the prompt entirely, so a blank stays vague instead of becoming an
        // invented number.
        // ══════════════════════════════════════════════════════════════════════
        private const string PrefUnset = "Not specified";

        private static readonly string[] WorkTypeOptions =
        {
            PrefUnset, "C2C (corp to corp)", "W2 contract", "C2H (contract to hire)",
            "Full time / permanent", "1099 independent", "Open to any of these",
        };

        private static readonly string[] WorkAuthOptions =
        {
            PrefUnset, "US citizen", "Green card", "H1B", "H4 EAD", "OPT", "CPT",
            "TN visa", "L2 EAD", "Authorized, no sponsorship needed",
            "Will need sponsorship", "Prefer not to answer",
        };

        private static readonly string[] AvailabilityOptions =
        {
            PrefUnset, "Immediately", "1 week", "2 weeks", "3 weeks",
            "1 month", "2 months", "Flexible",
        };

        private static readonly string[] WorkLocationOptions =
        {
            PrefUnset, "Remote only", "Hybrid", "Onsite", "Open to relocation",
            "Remote, can travel", "Open to any of these",
        };

        // India asks different things in the first call: notice period, other offers, current and expected CTC.
        // Nobody there is asked about H1B or C2C, so those lists are not shown to them at all.
        private static readonly string[] IndiaWorkTypeOptions =
        {
            PrefUnset, "Full time / permanent", "Contract (third party payroll)", "Contract to hire",
            "Freelance", "Internship", "Open to any of these",
        };

        private static readonly string[] IndiaNoticeOptions =
        {
            PrefUnset, "Immediate joiner", "Serving notice", "15 days", "30 days", "45 days",
            "60 days", "90 days", "Notice period negotiable",
        };

        private static readonly string[] IndiaOfferOptions =
        {
            PrefUnset, "No other offers", "Have an offer in hand", "In final rounds elsewhere", "Prefer not to say",
        };

        private static readonly string[] IndiaWorkLocationOptions =
        {
            PrefUnset, "Work from office", "Hybrid", "Remote only", "Open to relocation", "Open to any of these",
        };

        private string _workType     = PrefUnset;
        private string _workAuth     = PrefUnset;
        private string _availability = PrefUnset;
        private string _workLocation = PrefUnset;
        private string _payExpectation = "";
        private bool   _screeningPrefsLoading;

        // India keeps its own answers, so switching the country back and forth never mixes the two.
        private bool   _india = DetectIndia();
        private string _inWorkType     = PrefUnset;
        private string _inNotice       = PrefUnset;
        private string _inOffers       = PrefUnset;
        private string _inWorkLocation = PrefUnset;
        private string _inPay          = "";

        /// <summary>First guess before the server answers: the PC's time zone or region.</summary>
        internal static bool DetectIndia()
        {
            try
            {
                if (TimeZoneInfo.Local.Id == "India Standard Time") return true;
                return System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName == "IN";
            }
            catch { return false; }
        }

        /// <summary>
        /// The country the user is connecting from, as the website sees it (owner: no choosing, detect it). The same
        /// answer the checkout uses for rupee prices. Falls back to the time zone guess when the site cannot be reached.
        /// </summary>
        private async Task DetectCountryFromServerAsync()
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                string json = await SharedHttpClient.HttpShort.GetStringAsync("https://replysis.com/api/geo", timeout.Token);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("country", out var c) || c.ValueKind != JsonValueKind.String) return;
                string code = c.GetString() ?? "";
                if (code.Length != 2) return;
                ApplyCountry(code == "IN");
                DebugWindow.Log("SETUP", $"Screening options for {(code == "IN" ? "India" : "outside India")} ({code})");
            }
            catch (Exception ex) { DebugWindow.Log("SETUP", $"Country check skipped: {ex.GetType().Name}"); }
        }

        private void ApplyCountry(bool india)
        {
            if (india == _india) return;
            _india = india;
            _screeningPrefsLoading = true;
            try
            {
                InitScreeningPrefCombos();
                if (PayExpectationBox != null) PayExpectationBox.Text = _india ? _inPay : _payExpectation;
            }
            finally { _screeningPrefsLoading = false; }
            PushScreeningPrefsToPrompt();
            ScheduleJobContextSave();
        }

        private void InitScreeningPrefCombos()
        {
            if (WorkAuthLabel != null)     WorkAuthLabel.Text     = _india ? "Notice period" : "Work authorization";
            if (AvailabilityLabel != null) AvailabilityLabel.Text = _india ? "Other offers" : "Can start";
            if (PayExpectationWatermark != null)
                PayExpectationWatermark.Text = _india ? "e.g. current 12 LPA, expecting 18 LPA" : "e.g. $65/hr on C2C, or $140k base";
            if (_india)
            {
                FillCombo(WorkTypeCombo,     IndiaWorkTypeOptions,     _inWorkType);
                FillCombo(WorkAuthCombo,     IndiaNoticeOptions,       _inNotice);
                FillCombo(AvailabilityCombo, IndiaOfferOptions,        _inOffers);
                FillCombo(WorkLocationCombo, IndiaWorkLocationOptions, _inWorkLocation);
                return;
            }
            FillCombo(WorkTypeCombo,     WorkTypeOptions,     _workType);
            FillCombo(WorkAuthCombo,     WorkAuthOptions,     _workAuth);
            FillCombo(AvailabilityCombo, AvailabilityOptions, _availability);
            FillCombo(WorkLocationCombo, WorkLocationOptions, _workLocation);

            static void FillCombo(System.Windows.Controls.ComboBox box, string[] options, string selected)
            {
                if (box == null) return;
                box.Items.Clear();
                foreach (string option in options) box.Items.Add(option);
                box.SelectedItem = options.Contains(selected) ? selected : options[0];
            }
        }

        private void ScreeningPref_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_screeningPrefsLoading) return;
            string type  = WorkTypeCombo?.SelectedItem     as string ?? PrefUnset;
            string auth  = WorkAuthCombo?.SelectedItem     as string ?? PrefUnset;
            string avail = AvailabilityCombo?.SelectedItem as string ?? PrefUnset;
            string where = WorkLocationCombo?.SelectedItem as string ?? PrefUnset;
            if (_india) { _inWorkType = type; _inNotice = auth; _inOffers = avail; _inWorkLocation = where; }
            else        { _workType = type; _workAuth = auth; _availability = avail; _workLocation = where; }
            PushScreeningPrefsToPrompt();
            ScheduleJobContextSave();
        }

        private void PayExpectationBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_india) _inPay = PayExpectationBox.Text; else _payExpectation = PayExpectationBox.Text;
            if (PayExpectationWatermark != null)
                PayExpectationWatermark.Visibility = string.IsNullOrWhiteSpace(PayExpectationBox.Text)
                    ? Visibility.Visible : Visibility.Collapsed;
            if (_screeningPrefsLoading) return;
            PushScreeningPrefsToPrompt();
            ScheduleJobContextSave();
        }

        private void PushScreeningPrefsToPrompt()
        {
            PromptBuilder.WorkType       = Clean(_india ? _inWorkType : _workType);
            PromptBuilder.WorkAuth       = _india ? "" : Clean(_workAuth);
            PromptBuilder.Availability   = _india ? "" : Clean(_availability);
            PromptBuilder.WorkLocation   = Clean(_india ? _inWorkLocation : _workLocation);
            PromptBuilder.PayExpectation = ((_india ? _inPay : _payExpectation) ?? "").Trim();
            PromptBuilder.NoticePeriod   = _india ? Clean(_inNotice) : "";
            PromptBuilder.OffersInHand   = _india ? Clean(_inOffers) : "";

            static string Clean(string value) =>
                string.IsNullOrWhiteSpace(value) || value == PrefUnset ? "" : value;
        }

        private void ScheduleJobContextSave()
        {
            _jobContextSaveTimer?.Stop();
            if (_jobContextSaveTimer == null)
            {
                _jobContextSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _jobContextSaveTimer.Tick += (s, _) => { _jobContextSaveTimer.Stop(); SaveJobContext(); };
            }
            _jobContextSaveTimer.Start();
        }

        // ══════════════════════════════════════════════════════════════════════
        // ASK or GUIDE
        // ══════════════════════════════════════════════════════════════════════
        private void AskBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (AskBoxWatermark != null)
                AskBoxWatermark.Visibility = string.IsNullOrWhiteSpace(AskBox.Text)
                    ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AskBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter &&
                (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control)
                 == System.Windows.Input.ModifierKeys.Control)
            {
                e.Handled = true;
                _ = AskAiAsync(AskBox.Text, diarySource: "typed");
            }
        }

        private void PinBtn_Click(object sender, RoutedEventArgs e)
        {
            string text = AskBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(text)) return;
            _liveHints = string.IsNullOrWhiteSpace(_liveHints)
                ? text
                : _liveHints + "\n" + text;
            AskBox.Clear();
            UpdatePinnedHintsDisplay();
            SaveHints();
        }

        private void ClearHintsBtn_Click(object sender, RoutedEventArgs e)
        {
            _liveHints = "";
            UpdatePinnedHintsDisplay();
            SaveHints();
        }

        private void AskSubmitBtn_Click(object sender, RoutedEventArgs e)
        {
            string question = AskBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(question)) return;
            _ = AskAiAsync(question, diarySource: "typed");
        }

        private void UpdatePinnedHintsDisplay()
        {
            if (PinnedHintsBar == null || PinnedHintsText == null) return;
            if (string.IsNullOrWhiteSpace(_liveHints))
            {
                PinnedHintsBar.Visibility = Visibility.Collapsed;
            }
            else
            {
                PinnedHintsText.Text = _liveHints;
                PinnedHintsBar.Visibility = Visibility.Visible;
            }
        }

        // ══════════════════════════════════════════════════════════════════════
        // SAVED RESUMES
        // ══════════════════════════════════════════════════════════════════════
        // ── Your stories (StoryBank) ─────────────────────────────────────────────
        private void StoriesBtn_Click(object sender, RoutedEventArgs e)
        {
            var w = new StoryBankWindow { Owner = this, Topmost = Topmost };
            w.ShowDialog();
            UpdateStoriesCount();
        }

        private void UpdateStoriesCount()
        {
            if (StoriesCountText == null) return;
            int n = StoryBank.Stories.Count;
            StoriesCountText.Text = n == 0 ? "Add" : n == 1 ? "1 story" : $"{n} stories";
        }

        private void SavedResumesBtn_Click(object sender, RoutedEventArgs e)
        {
            if (SavedResumesPopup.IsOpen) { SavedResumesPopup.IsOpen = false; return; }
            SavedResumesPopup.PlacementTarget = SavedResumesBtn;
            PopulateSavedResumesPopup();
            SavedResumesPopup.IsOpen = true;
            ActivityDiary.Track("menu_opened", ("which", "saved_resumes"));
        }

        private void PopulateSavedResumesPopup()
        {
            SavedResumesListPanel.Children.Clear();
            bool hasSaved = _savedResumes.Count > 0;

            // Two lines, not one, and no icon chip.
            //
            // Every row here used to be built the same way as the Save and Clear
            // actions above and below it: a 26px icon chip and one line of text,
            // same size, same weight. Seven identical rows where one is a primary
            // action, five are data and one is destructive - so the list read as
            // filler rather than as a considered menu, and the name and the time
            // it was saved were crushed into a single string.
            //
            // A saved resume has two facts worth showing, and they are not equally
            // important: which resume it is, and when it was kept. Splitting them
            // gives the row a shape - a strong first line, a quiet second - which
            // is what makes a list look designed rather than generated. The chip
            // goes because six identical icons carry no information; a thin rail
            // marks the row instead, and turns accent green on the one currently
            // loaded, which is the one thing the list could never tell you before.
            foreach (var (name, content) in _savedResumes)
            {
                string cnt = content;
                bool isCurrent = !string.IsNullOrEmpty(_loadedResumeName)
                                 && string.Equals(name, _loadedResumeName, StringComparison.OrdinalIgnoreCase);

                // A real file name is the title, whole and unaltered - it is what
                // the person recognises. Only the older entries saved before the
                // name was carried through look like "Resume - Aug 18, 1:07 PM",
                // and for those the date is all there is, so it becomes the title
                // rather than being hidden as a subtitle under the word "Resume".
                string title = name, when = "";
                int sep = name.IndexOf('\u00b7');
                bool legacyDatedEntry = sep > 0
                    && name[..sep].Trim().Equals("Resume", StringComparison.OrdinalIgnoreCase);
                if (legacyDatedEntry)
                {
                    title = name[(sep + 1)..].Trim();   // the date, shown plainly
                    when  = "Saved before file names were kept";
                }

                var row = new System.Windows.Controls.Border
                {
                    Padding      = new Thickness(10, 7, 11, 7),
                    Margin       = new Thickness(1, 1, 1, 1),
                    CornerRadius = new CornerRadius(8),
                    Cursor       = System.Windows.Input.Cursors.Hand,
                    Background   = System.Windows.Media.Brushes.Transparent,
                };

                var layout = new System.Windows.Controls.Grid();
                layout.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition
                    { Width = new GridLength(2) });
                layout.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition
                    { Width = new GridLength(11) });
                layout.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());

                var rail = new System.Windows.Controls.Border
                {
                    CornerRadius = new CornerRadius(1),
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                        isCurrent ? "#34E08A" : "#24405F")),
                    VerticalAlignment = VerticalAlignment.Stretch,
                };
                System.Windows.Controls.Grid.SetColumn(rail, 0);
                layout.Children.Add(rail);

                var text = new System.Windows.Controls.StackPanel();
                text.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text       = title,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                        isCurrent ? "#EAF1F8" : "#DCE6F0")),
                    FontSize   = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                if (when.Length > 0)
                {
                    text.Children.Add(new System.Windows.Controls.TextBlock
                    {
                        Text       = isCurrent ? when + "   in use" : when,
                        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                            isCurrent ? "#7FD8AC" : "#7E90A8")),
                        FontSize   = 10.5,
                        FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                        Margin     = new Thickness(0, 2, 0, 0),
                    });
                }
                System.Windows.Controls.Grid.SetColumn(text, 2);
                layout.Children.Add(text);

                row.Child = layout;
                row.MouseEnter += (s2, _) => ((System.Windows.Controls.Border)s2).Background =
                    new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1AFFFFFF"));
                row.MouseLeave += (s2, _) => ((System.Windows.Controls.Border)s2).Background =
                    System.Windows.Media.Brushes.Transparent;
                string rowName = name;
                row.MouseLeftButtonDown += (_, _2) =>
                {
                    LoadSavedResume(cnt, rowName);
                    SavedResumesPopup.IsOpen = false;
                };
                SavedResumesListPanel.Children.Add(row);
            }

            ClearSeparator.Visibility       = hasSaved ? Visibility.Visible   : Visibility.Collapsed;
            ClearResumesPopupItem.Visibility = hasSaved ? Visibility.Visible   : Visibility.Collapsed;
        }

        private void SaveResumePopupItem_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            SaveCurrentResume();
            SavedResumesPopup.IsOpen = false;
        }

        private void ClearResumesPopupItem_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            _savedResumes.Clear();
            PersistSavedResumes();
            UpdateSavedResumesButton();
            SavedResumesPopup.IsOpen = false;
        }

        private void SaveCurrentResume()
        {
            string content = ResumeTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(content))
            {
                StealthDialog.Show(this, "Save Resume", "No resume text to save.");
                return;
            }
            string name = string.IsNullOrWhiteSpace(_loadedResumeName)
                ? "Resume (" + DateTime.Now.ToString("MMM d, h:mm tt", System.Globalization.CultureInfo.InvariantCulture) + ")"
                : _loadedResumeName;
            _savedResumes.Insert(0, (name, content));
            if (_savedResumes.Count > 10) _savedResumes.RemoveAt(_savedResumes.Count - 1);
            PersistSavedResumes();
            UpdateSavedResumesButton();
        }

        /// <summary>
        /// Puts a saved resume back in the box, and remembers what it is called.
        ///
        /// The name used to be dropped here: only the text was restored, so
        /// _loadedResumeName went empty and the next Save fell back to naming the
        /// entry "Resume - <date>". That is why a list of saved resumes filled up
        /// with timestamps instead of file names - the real name was known when
        /// the file was first uploaded and thrown away on the first reload.
        /// </summary>
        private void LoadSavedResume(string content, string name = "")
        {
            ResumeTextBox.Text = content;
            if (!string.IsNullOrWhiteSpace(name)) _loadedResumeName = name;
            PopulateSavedResumesPopup();
        }

        /// <summary>
        /// Puts the most recently saved resume back in the box on startup.
        ///
        /// The resumes were being saved and listed, but never reloaded, so every
        /// launch began with an empty box. Nothing said so: the panel is collapsed
        /// by default and an empty card looks like a normal one, and the user had
        /// uploaded the file days earlier and reasonably believed the app still
        /// had it.
        ///
        /// With no resume the model has no facts, so it answers as a generic
        /// software engineer. In session #277 it told a Gen AI and Python
        /// candidate to say they wanted to build on their "backend experience,
        /// especially with Java and Spring Boot". Every word was fluent and
        /// none of it was them. That is worse than an error message, because
        /// they were about to read it out loud.
        /// </summary>
        private void RestoreLastResume()
        {
            try
            {
                if (_savedResumes.Count == 0) return;
                if (!string.IsNullOrWhiteSpace(ResumeTextBox.Text)) return;

                var (name, content) = _savedResumes[0];
                if (string.IsNullOrWhiteSpace(content)) return;

                _loadedResumeName = name;
                ResumeTextBox.Text = content;   // fires TextChanged -> shows the loaded card
                DebugWindow.Log("RESUME", $"Restored last resume ({content.Length} chars)");
            }
            catch { }
            finally { _startupResumeRestored = true; }
        }

        private void UpdateSavedResumesButton()
        {
            if (SavedResumesBtn == null) return;
            SavedResumesBtn.Visibility = _savedResumes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ══════════════════════════════════════════════════════════════════════
        // RESUME LOCK / UNLOCK
        // ══════════════════════════════════════════════════════════════════════
        // The resume is now upload-only (no editable text box), so there is nothing to
        // lock during an interview. Kept as no-ops so existing callers stay valid.
        private void LockResume()   { }
        private void UnlockResume() { }

        // ══════════════════════════════════════════════════════════════════════
        // PERSISTENCE  (hints · job context · saved resumes)
        // ══════════════════════════════════════════════════════════════════════
        private void LoadHints()
        {
            // Hints are intentionally not restored between sessions — always start fresh.
            _liveHints = "";
            UpdatePinnedHintsDisplay();
        }

        private void SaveHints()
        {
            try { WriteProtectedLocalText(Path.Combine(AppDataFolder, "hints.txt"), _liveHints); }
            catch { }
        }

        private void LoadJobContext()
        {
            try
            {
                string path = Path.Combine(AppDataFolder, "jobcontext.json");
                if (!File.Exists(path)) return;
                var doc = JsonSerializer.Deserialize<System.Text.Json.JsonElement>(ReadProtectedLocalText(path));
                _companyName    = doc.TryGetProperty("company", out var c) ? c.GetString() ?? "" : "";
                _jobDescription = doc.TryGetProperty("job",     out var j) ? j.GetString() ?? "" : "";

                CompanyNameBox.Text = _companyName;
                JobDescBox.Text     = _jobDescription;
                if (CompanyNameWatermark != null)
                    CompanyNameWatermark.Visibility = string.IsNullOrWhiteSpace(_companyName)
                        ? Visibility.Visible : Visibility.Collapsed;
                if (JobDescWatermark != null)
                    JobDescWatermark.Visibility = string.IsNullOrWhiteSpace(_jobDescription)
                        ? Visibility.Visible : Visibility.Collapsed;

                _workType     = Read("workType");
                _workAuth     = Read("workAuth");
                _availability = Read("availability");
                _workLocation = Read("workLocation");
                _payExpectation = doc.TryGetProperty("pay", out var p) ? p.GetString() ?? "" : "";
                _inWorkType     = Read("inWorkType");
                _inNotice       = Read("inNotice");
                _inOffers       = Read("inOffers");
                _inWorkLocation = Read("inWorkLocation");
                _inPay          = doc.TryGetProperty("inPay", out var ip) ? ip.GetString() ?? "" : "";

                string Read(string key) =>
                    doc.TryGetProperty(key, out var v) ? v.GetString() ?? PrefUnset : PrefUnset;
            }
            catch { }
            finally
            {
                // Filling the boxes raises SelectionChanged, which would write the
                // defaults straight back over what was just restored.
                _screeningPrefsLoading = true;
                try
                {
                    InitScreeningPrefCombos();
                    if (PayExpectationBox != null) PayExpectationBox.Text = _india ? _inPay : _payExpectation;
                }
                finally { _screeningPrefsLoading = false; }
                PushScreeningPrefsToPrompt();
                _ = DetectCountryFromServerAsync();
            }
        }

        private void SaveJobContext()
        {
            try
            {
                var obj = new
                {
                    company      = _companyName,
                    job          = _jobDescription,
                    workType     = _workType,
                    workAuth     = _workAuth,
                    availability = _availability,
                    workLocation = _workLocation,
                    pay          = _payExpectation,
                    inWorkType     = _inWorkType,
                    inNotice       = _inNotice,
                    inOffers       = _inOffers,
                    inWorkLocation = _inWorkLocation,
                    inPay          = _inPay,
                };
                string json = JsonSerializer.Serialize(obj);
                string path = Path.Combine(AppDataFolder, "jobcontext.json");
                WriteProtectedLocalText(path, json);
            }
            catch { }
        }

        private void LoadSavedResumes()
        {
            try
            {
                string path = Path.Combine(AppDataFolder, "savedresumes.json");
                if (!File.Exists(path)) return;
                var raw = JsonSerializer.Deserialize<List<SavedResumeEntry>>(ReadProtectedLocalText(path));
                if (raw == null) return;
                _savedResumes = raw.ConvertAll(r => (r.Name, r.Content));
            }
            catch { }
        }

        private void PersistSavedResumes()
        {
            try
            {
                var list = _savedResumes.ConvertAll(r => new SavedResumeEntry { Name = r.Name, Content = r.Content });
                string path = Path.Combine(AppDataFolder, "savedresumes.json");
                WriteProtectedLocalText(path, JsonSerializer.Serialize(list));
            }
            catch { }
        }

        private static string ReadProtectedLocalText(string path)
        {
            string raw = File.ReadAllText(path);
            if (SecureDataProtector.IsProtected(raw))
            {
                if (!SecureDataProtector.TryUnprotect(raw, out string value))
                    throw new InvalidDataException("Could not decrypt local data.");
                return value;
            }

            WriteProtectedLocalText(path, raw);
            return raw;
        }

        private static void WriteProtectedLocalText(string path, string value)
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            string tmp = path + ".tmp";
            File.WriteAllText(tmp, SecureDataProtector.Protect(value));
            File.Move(tmp, path, overwrite: true);
        }

        private class SavedResumeEntry
        {
            public string Name    { get; set; } = "";
            public string Content { get; set; } = "";
        }
    }
}
