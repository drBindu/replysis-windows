using System;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;

namespace InterviewCopilot
{
    public static class WindowStealth
    {
        #region Windows API
        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SetWindowDisplayAffinity(IntPtr hwnd, uint dwAffinity);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hwnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hwnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowDisplayAffinity(IntPtr hwnd, out uint pdwAffinity);

        private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd,
            int objectId, int childId, uint eventThread, uint eventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module,
            WinEventDelegate callback, uint processId, uint threadId, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        private const uint WDA_NONE = 0x00000000;
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
        private const uint WDA_MONITOR = 0x00000001;   // the window shows as a black box in a capture

        private static int _warned;
        private static readonly System.Collections.Generic.HashSet<IntPtr> _refusedLogged = new();
        /// <summary>
        /// One report per kind of window and error, three at most. The guard tries again every second, and a laptop that
        /// refused the main window sent the same report three times in one run (2026-11-22 and 29), so nothing was ever
        /// learned about its other windows.
        /// </summary>
        private static readonly System.Collections.Generic.HashSet<string> _reportedKinds = new();
        private static string? _probeResult;

        /// <summary>Set once Windows refuses full hiding on this computer: true when the black box took over, false when nothing hides.</summary>
        internal static bool? HidingRefusedBlackBox { get; private set; }

        /// <summary>Raised (once, on any thread) when full hiding is refused, so the user is warned before they share their screen.</summary>
        internal static event Action<bool>? HidingRefused;

        /// <summary>
        /// Windows before 10 version 2004 (build 19041) accepts the hiding request but only blacks the window out, and
        /// says nothing; treated the same as a refusal so the user is warned.
        /// </summary>
        internal static bool HidingUnsupportedByWindows => Environment.OSVersion.Version.Build < 19041;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private const int WS_EX_LAYERED = 0x00080000;

        /// <summary>
        /// Hides a window from screen capture. When full exclusion is refused, the black-box level (WDA_MONITOR) is used
        /// so a screen share shows a black rectangle instead of the answers.
        ///
        /// Three Windows 10 computers refused with error 8 (2026-10-22 and 23, none on Windows 11), and the report could not
        /// say which window: the guard hides every window of the app, including dropdowns and tooltips, and the first refusal
        /// of any of them raised the warning. Now each report names the window (its kind, whether it is layered, its size),
        /// and the customer is warned only when a window that shows answers (the main window or the answer window) is the one
        /// refused. A refused dropdown or tooltip is still reported, as minor, so the cause can be found from real computers.
        /// </summary>
        private static bool ApplyHide(IntPtr hwnd)
        {
#if DEBUG
            // Test builds only: REPLYSIS_TEST_REFUSE_HIDING=minor acts as if Windows refused the dropdowns and tooltips (what
            // three customers' laptops did on 2026-10-23), =main as if it refused the answer windows, =layered as the Windows 10
            // computers did: any see-through (layered) window is refused, so a test on Windows 11 shows what their screen share
            // would show. Never in a release build.
            string simulate = Environment.GetEnvironmentVariable("REPLYSIS_TEST_REFUSE_HIDING") ?? "";
            if (simulate.Length > 0)
            {
                var (_, answersWindow) = Describe(hwnd);
                bool layered = (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) != 0;
                if ((simulate == "minor" && !answersWindow) || (simulate == "main" && answersWindow) || (simulate == "layered" && layered))
                {
                    SetWindowDisplayAffinity(hwnd, WDA_NONE);
                    return Refused(hwnd, 8, false);
                }
            }
#endif
            if (SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE) != 0) return true;
            int err = Marshal.GetLastWin32Error();
            bool blackBox = SetWindowDisplayAffinity(hwnd, WDA_MONITOR) != 0;
            return Refused(hwnd, err, blackBox);
        }

        /// <summary>Windows refused full hiding for this window: log it, report it, and warn only for a window that shows answers.</summary>
        private static bool Refused(IntPtr hwnd, int err, bool blackBox)
        {
            var (kind, showsAnswers) = Describe(hwnd);
            // Logged once per window: the guard re-applies hiding every second, and a refused main window filled the log.
            lock (_refusedLogged)
                if (_refusedLogged.Add(hwnd))
                    DebugWindow.Log("STEALTH", $"Full hiding refused for {kind} (err {err}); black box {(blackBox ? "applied" : "also refused")}.");
            // A window with no area shows nothing in a screen share. 1.0.52 skipped these in the guard only, and the popup path
            // still reported a 251x0 and a 302x0 SysHeader32 (err 87) from two customers, which emailed the owner (2026-11-01).
            if (!GetWindowRect(hwnd, out RECT area) || area.Right - area.Left <= 0 || area.Bottom - area.Top <= 0) return blackBox;
            // Only a top-level window can be hidden; its child windows go with it. Windows refuses a child with err 87, which
            // the file dialog's hook used to ask for: 8 customers reported SysHeader32 and SHELLDLL_DefView (2026-11-29).
            if (GetAncestor(hwnd, GA_ROOT) != hwnd) return blackBox;
            bool report;
            lock (_reportedKinds) report = _reportedKinds.Count < 3 && _reportedKinds.Add(ReportKey(kind, err));
            if (report)
            {
                string gpu = GraphicsDriverName();
                // Every Windows 10 customer so far (3 of 3, Intel HD 520 and 620) is refused for the main window with err 8,
                // and no Windows 11 one is. These say whether this computer refuses every window or only see-through ones.
                string probe = showsAnswers ? "; " + (_probeResult ??= ProbeHiding()) : "";
                ClientErrorReporter.NoteEngineLine($">>> STEALTH: full hiding refused for {kind} (err {err}); black box {(blackBox ? "applied" : "refused")}; graphics device: {gpu}; Windows {Environment.OSVersion.Version}{probe}");
                ClientErrorReporter.ReportProblem("stealth", showsAnswers ? "stealth-refused" : "stealth-refused-minor",
                    $"Hiding from screen share was refused for {kind} (err {err}); black box {(blackBox ? "on" : "also refused")}; graphics: {gpu}{probe}");
            }
            if (showsAnswers && System.Threading.Interlocked.Exchange(ref _warned, 1) == 0)
            {
                HidingRefusedBlackBox = blackBox;
                try { HidingRefused?.Invoke(blackBox); } catch { }
            }
            return blackBox;
        }

        /// <summary>What Windows says a window's capture setting is now: hidden, black box, or none. For the self-test's report.</summary>
        internal static string AffinityOf(IntPtr hwnd)
        {
            try
            {
                if (hwnd == IntPtr.Zero || GetWindowDisplayAffinity(hwnd, out uint a) == 0) return "unknown";
                return a == WDA_EXCLUDEFROMCAPTURE ? "hidden" : a == WDA_MONITOR ? "black box" : "none";
            }
            catch { return "unknown"; }
        }

        /// <summary>"MainWindow, layered, 930x560" and whether that window shows answers. Never fails.</summary>
        private static (string kind, bool showsAnswers) Describe(IntPtr hwnd)
        {
            string name = "";
            bool answers = false;
            try
            {
                if (Application.Current?.Dispatcher.CheckAccess() == true && HwndSource.FromHwnd(hwnd)?.RootVisual is Window w)
                {
                    name = w.GetType().Name;
                    answers = w is MainWindow || w is AnswerWindow;
                }
                else if (HwndSource.FromHwnd(hwnd) == null)
                {
                    var cls = new System.Text.StringBuilder(64);
                    GetClassName(hwnd, cls, cls.Capacity);
                    name = "class " + cls;
                }
                else name = "a popup";   // a WPF dropdown or tooltip, or a window looked at off the UI thread
            }
            catch { name = "unknown"; }
            try
            {
                bool layered = (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) != 0;
                string size = GetWindowRect(hwnd, out RECT r) ? $"{r.Right - r.Left}x{r.Bottom - r.Top}" : "?";
                return ($"{name}, {(layered ? "layered" : "not layered")}, {size}", answers);
            }
            catch { return (name, answers); }
        }

        /// <summary>"MainWindow, layered (err 8)" from "MainWindow, layered, 1395x840" and 8: the same window at another size is the same report.</summary>
        internal static string ReportKey(string kind, int err)
        {
            int cut = kind.LastIndexOf(", ", StringComparison.Ordinal);
            string head = cut > 0 && kind.AsSpan(cut + 2).Contains('x') ? kind[..cut] : kind;
            return $"{head} (err {err})";
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(int exStyle, string className, string name, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        private const uint WS_POPUP = 0x80000000;
        private const uint WS_CHILD = 0x40000000;
        private const int SM_REMOTESESSION = 0x1000;

        /// <summary>
        /// Tries hiding on two test windows that are never shown, one plain and one see-through (layered, like the glass
        /// windows), plus a child window, and says what Windows answered:
        /// "test windows: plain hidden, layered refused (err 8), child refused (err 87); remote session no; drawing on the graphics card".
        /// Run once, only after a window that shows answers was refused. Never fails.
        /// </summary>
        internal static string ProbeHiding()
        {
            string Try(int exStyle, bool child, IntPtr parent)
            {
                IntPtr h = IntPtr.Zero;
                try
                {
                    h = CreateWindowEx(exStyle, "STATIC", "", child ? WS_CHILD : WS_POPUP, 0, 0, 64, 64, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    if (h == IntPtr.Zero) return "not made";
                    if (SetWindowDisplayAffinity(h, WDA_EXCLUDEFROMCAPTURE) != 0) return "hidden";
                    return $"refused (err {Marshal.GetLastWin32Error()})";
                }
                catch { return "unknown"; }
                finally { if (h != IntPtr.Zero && !child) DestroyWindow(h); }
            }
            string plain = "unknown", layered = "unknown", childResult = "unknown";
            IntPtr parentWindow = IntPtr.Zero;
            try
            {
                plain = Try(0, false, IntPtr.Zero);
                layered = Try(WS_EX_LAYERED, false, IntPtr.Zero);
                parentWindow = CreateWindowEx(0, "STATIC", "", WS_POPUP, 0, 0, 64, 64, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (parentWindow != IntPtr.Zero) childResult = Try(0, true, parentWindow);
            }
            catch { }
            finally { if (parentWindow != IntPtr.Zero) DestroyWindow(parentWindow); }   // takes its child with it
            string remote = "unknown";
            try { remote = GetSystemMetrics(SM_REMOTESESSION) != 0 ? "yes" : "no"; } catch { }
            string drawing = "unknown";
            try
            {
                if (Application.Current?.Dispatcher.CheckAccess() == true)
                    drawing = (System.Windows.Media.RenderCapability.Tier >> 16) == 0 ? "in software" : "on the graphics card";
            }
            catch { }
            return $"test windows: plain {plain}, layered {layered}, child {childResult}; remote session {remote}; drawing {drawing}";
        }

        /// <summary>
        /// Whether hiding can be asked for this window: a top-level window of this app with an area. A child window is hidden
        /// with its top-level window and Windows refuses it on its own (err 87); a window with no area shows nothing.
        /// </summary>
        internal static bool CanBeHidden(bool topLevel, bool ownedByUs, int width, int height) =>
            topLevel && ownedByUs && width > 0 && height > 0;

        internal static bool IsHideable(IntPtr hwnd)
        {
            try
            {
                if (hwnd == IntPtr.Zero) return false;
                GetWindowThreadProcessId(hwnd, out uint owner);
                bool hasRect = GetWindowRect(hwnd, out RECT r);
                return CanBeHidden(GetAncestor(hwnd, GA_ROOT) == hwnd, owner == (uint)Environment.ProcessId,
                    hasRect ? r.Right - r.Left : 0, hasRect ? r.Bottom - r.Top : 0);
            }
            catch { return false; }
        }

        /// <summary>The display adapter's name from the registry, e.g. "Microsoft Basic Display Adapter" when no driver is installed.</summary>
        internal static string GraphicsDriverName()
        {
            try
            {
                using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
                if (cls == null) return "unknown";
                var names = new System.Collections.Generic.List<string>();
                foreach (string sub in cls.GetSubKeyNames())
                {
                    if (sub.Length != 4) continue;
                    using var k = cls.OpenSubKey(sub);
                    if (k?.GetValue("DriverDesc") is string d && !names.Contains(d)) names.Add(d);
                }
                return names.Count == 0 ? "unknown" : string.Join(" + ", names);
            }
            catch { return "unknown"; }
        }

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint WINEVENT_OUTOFCONTEXT = 0;

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        private const uint GA_ROOT = 2;

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);
        #endregion

        // ── Global guard ────────────────────────────────────────────────────────
        // Every top-level window this process shows is hidden from capture, whatever made it: WPF windows, the mode menu
        // and Compact menu popups, tooltips, context menus, message boxes, the update window. The per-window calls only
        // covered windows that remembered to call SetStealthMode, and popups are separate windows, so the mode menu could
        // appear in a screen share (owner, 2026-10-21: "no window has to be visible"). A hook catches each window the
        // moment it shows; a once-a-second sweep catches anything the hook missed.
        private static WinEventDelegate? _guardCallback;   // kept alive: the hook calls it from native code
        private static IntPtr _guardHook = IntPtr.Zero;
        private static System.Windows.Threading.DispatcherTimer? _guardSweep;
        private static Func<bool>? _guardEnabled;

        public static void StartGlobalGuard(Func<bool> stealthOn)
        {
            _guardEnabled = stealthOn;
            if (_guardHook != IntPtr.Zero) return;
            uint pid = (uint)Environment.ProcessId;
            _guardCallback = (hook, evt, hwnd, objectId, childId, thread, time) =>
            {
                if (objectId != 0 || hwnd == IntPtr.Zero) return;   // OBJID_WINDOW only
                GuardOne(hwnd);
            };
            _guardHook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _guardCallback, pid, 0, WINEVENT_OUTOFCONTEXT);
            _guardSweep = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _guardSweep.Tick += (_, _) => SweepAll();
            _guardSweep.Start();
            SweepAll();
        }

        private static void GuardOne(IntPtr hwnd)
        {
            try
            {
                if (_guardEnabled == null || !_guardEnabled()) return;
                // Only top-level windows of this app with an area. A window with no area shows nothing to a screen share, and
                // Windows refused to hide a 302x0 SysHeader32 (err 87, 2026-10-28); the sweep runs every second, so it is
                // hidden as soon as it has a size.
                if (!IsHideable(hwnd)) return;
                if (GetWindowDisplayAffinity(hwnd, out uint current) != 0 &&
                    (current == WDA_EXCLUDEFROMCAPTURE || current == WDA_MONITOR)) return;
                ApplyHide(hwnd);
            }
            catch { }
        }

        private static bool _pointerPlain;

        /// <summary>
        /// A hidden window is not in a screen share, but the mouse pointer is. Over a Replysis button it turned into a hand,
        /// over a text box into a text bar, so the interviewer saw a hand floating over empty desktop and could tell something
        /// was there (owner, 2026-12-01, the 1.0.55 test on the second laptop). While hidden, the pointer stays the plain arrow
        /// over every window and popup of the app; with hiding off, each control shows its own pointer again. UI thread only.
        /// </summary>
        internal static void KeepPointerPlain(bool hidden)
        {
            if (hidden == _pointerPlain) return;
            _pointerPlain = hidden;
            try { System.Windows.Input.Mouse.OverrideCursor = hidden ? System.Windows.Input.Cursors.Arrow : null; }
            catch (Exception ex) { DebugWindow.Log("STEALTH", "pointer: " + ex.Message); }
        }

        /// <summary>Puts the pointer in step with the stealth setting now, e.g. right after it is switched.</summary>
        internal static void RefreshPointer()
        {
            try { KeepPointerPlain(_guardEnabled?.Invoke() == true); } catch { }
        }

        private static void SweepAll()
        {
            try
            {
                KeepPointerPlain(_guardEnabled?.Invoke() == true);
                if (_guardEnabled == null || !_guardEnabled()) return;
                uint pid = (uint)Environment.ProcessId;
                EnumWindows((hwnd, _) =>
                {
                    GetWindowThreadProcessId(hwnd, out uint owner);
                    if (owner == pid && IsWindowVisible(hwnd)) GuardOne(hwnd);
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
        }

        /// <summary>
        /// Apply (or clear) screen-capture exclusion on a raw HWND. WPF Popups (dropdowns,
        /// menus) live in their OWN top-level window, so the main window's stealth does NOT
        /// cover them — without this they flash into screen recordings even in stealth mode.
        /// </summary>
        public static bool TrySetCaptureExclusion(IntPtr hwnd, bool enable)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                return enable ? ApplyHide(hwnd) : SetWindowDisplayAffinity(hwnd, WDA_NONE) != 0;
            }
            catch (Exception ex)
            {
                DebugWindow.Log("STEALTH", "SetCaptureExclusion error: " + ex.Message);
                return false;
            }
        }

        public static void SetCaptureExclusion(IntPtr hwnd, bool enable)
            => TrySetCaptureExclusion(hwnd, enable);

        /// <summary>
        /// Runs a native common dialog while applying capture exclusion to every
        /// top-level window this process shows during the call.
        /// </summary>
        public static T ShowNativeDialogProtected<T>(Func<T> show)
        {
            if (!SettingsWindow.GetStealthMode()) return show();

            uint thisProcess = (uint)Process.GetCurrentProcess().Id;
            WinEventDelegate callback = (_, _, hwnd, objectId, _, _, _) =>
            {
                if (hwnd == IntPtr.Zero || objectId != 0) return;
                // The dialog's own window, not its parts: the file list (SHELLDLL_DefView) and its column header
                // (SysHeader32) are child windows, hidden with the dialog, and Windows refuses them on their own (err 87).
                if (IsHideable(hwnd)) TrySetCaptureExclusion(hwnd, true);
            };
            IntPtr hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero,
                callback, thisProcess, 0, WINEVENT_OUTOFCONTEXT);
            try { return show(); }
            finally
            {
                if (hook != IntPtr.Zero) UnhookWinEvent(hook);
                GC.KeepAlive(callback);
            }
        }

        /// <summary>
        /// Makes a window invisible to screen capture so a screenshot can be taken
        /// without hiding it first.
        ///
        /// This is what lets Screen Analyze feel instant. Hiding a window and
        /// waiting for the compositor is visible to the user as the app blinking
        /// out and back, every single capture. A window carrying
        /// WDA_EXCLUDEFROMCAPTURE is simply absent from the copied pixels, so
        /// there is nothing to hide and nothing to wait for.
        ///
        /// Returns false when Windows will not apply it, which means the caller
        /// must fall back to hiding. That happens below Windows 10 version 2004,
        /// where the flag does not exist.
        /// </summary>
        /// <param name="alreadyExcluded">
        /// True when the window was already excluded, usually because Stealth mode
        /// is on. The caller can then capture with no wait at all, since the screen
        /// has never contained the window. When false the flag was just applied and
        /// the caller should let one frame compose before capturing.
        /// </param>
        /// <summary>
        /// Whether this window can be hidden from a screen capture at all.
        ///
        /// Asked before doing something repeatedly. Where the answer is no, the
        /// caller falls back to dropping the opacity, which is fine once and a
        /// flickering window when it happens every two seconds.
        ///
        /// Sets the flag and puts it back, because there is no way to ask
        /// without trying. A window already excluded is left alone.
        /// </summary>
        public static bool CanHideFromCapture(Window? window)
        {
            if (window == null) return false;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return false;

                bool known = GetWindowDisplayAffinity(hwnd, out uint current) != 0;
                switch (PlanCloak(known, current))
                {
                    case CloakStart.AlreadyHidden: return true;
                    case CloakStart.KeepBlackBox: return false;   // full hiding was refused; the black box stays up
                }

                if (SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE) == 0) return false;
                SetWindowDisplayAffinity(hwnd, WDA_NONE);
                return true;
            }
            catch { return false; }
        }

        /// <summary>What a screen read should do with one of our windows, from its capture setting now.</summary>
        internal enum CloakStart
        {
            /// <summary>Already hidden (stealth is on): nothing to do, and nothing to undo afterwards.</summary>
            AlreadyHidden,
            /// <summary>
            /// Shown as a black box because Windows refused full hiding. Left exactly as it is: trying to hide it again
            /// fails, and the undo used to clear the black box, so the answers showed in a screen share until the guard put
            /// it back up to a second later, after every screen read (found 2026-11-07).
            /// </summary>
            KeepBlackBox,
            /// <summary>Not hidden: hide it for the capture and undo that afterwards.</summary>
            TryHide,
        }

        internal static CloakStart PlanCloak(bool settingKnown, uint current) =>
            settingKnown && current == WDA_EXCLUDEFROMCAPTURE ? CloakStart.AlreadyHidden
            : settingKnown && current == WDA_MONITOR ? CloakStart.KeepBlackBox
            : CloakStart.TryHide;

        /// <summary>
        /// Whether the hiding a screen read put on a window is taken off again: only when the read itself put it there and
        /// stealth is still off. Turning stealth on during a read must not end with the window visible.
        /// </summary>
        internal static bool ShouldUndoCloak(bool hiddenByThisRead, bool stealthOnNow) => hiddenByThisRead && !stealthOnNow;

        /// <param name="alreadyExcluded">
        /// True when this call changed nothing, so <see cref="EndCaptureHidden"/> must leave the window alone: it was
        /// already hidden, it shows as a black box, or Windows refused to hide it.
        /// </param>
        public static bool TryBeginCaptureHidden(Window? window, out bool alreadyExcluded)
        {
            alreadyExcluded = true;
            if (window == null) return false;

            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return false;

                bool known = GetWindowDisplayAffinity(hwnd, out uint current) != 0;
                switch (PlanCloak(known, current))
                {
                    case CloakStart.AlreadyHidden: return true;
                    case CloakStart.KeepBlackBox: return false;
                }

                if (SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE) == 0) return false;
                alreadyExcluded = false;
                return true;
            }
            catch (Exception ex)
            {
                DebugWindow.Log("STEALTH", "TryBeginCaptureHidden error: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Undoes <see cref="TryBeginCaptureHidden"/>. Does nothing when that call changed nothing, or when stealth is on now,
        /// so a user in Stealth mode is never quietly taken out of it by a screen read.
        /// </summary>
        public static void EndCaptureHidden(Window? window, bool wasAlreadyExcluded)
        {
            if (window == null) return;
            bool stealthOnNow = false;
            try { stealthOnNow = _guardEnabled?.Invoke() == true; } catch { }
            if (!ShouldUndoCloak(!wasAlreadyExcluded, stealthOnNow)) return;

            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero) SetWindowDisplayAffinity(hwnd, WDA_NONE);
            }
            catch (Exception ex)
            {
                DebugWindow.Log("STEALTH", "EndCaptureHidden error: " + ex.Message);
            }
        }

        public static void SetStealthMode(Window window, bool enable)
        {
            if (window == null) return;
            try
            {
                // Always set WPF property immediately (works even before HWND handle creation)
                window.ShowInTaskbar = !enable;

                void ApplyHwndStealth()
                {
                    try
                    {
                        var helper = new WindowInteropHelper(window);
                        IntPtr hwnd = helper.Handle;
                        if (hwnd == IntPtr.Zero) return;

                        if (enable)
                        {
                            window.ShowInTaskbar = false;
                            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                            exStyle = (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
                            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);

                            // Exclude from screen capture (OBS, Teams, screen share, etc.)
                            ApplyHide(hwnd);
                        }
                        else
                        {
                            // If window is AnswerWindow, keep ShowInTaskbar = false
                            if (!(window is AnswerWindow))
                            {
                                window.ShowInTaskbar = true;
                            }
                            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                            exStyle = (exStyle & ~WS_EX_TOOLWINDOW) | WS_EX_APPWINDOW;
                            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);

                            SetWindowDisplayAffinity(hwnd, WDA_NONE);
                        }
                    }
                    catch (Exception ex)
                    {
                        DebugWindow.Log("STEALTH", "ApplyHwndStealth error: " + ex.Message);
                    }
                }

                var helper = new WindowInteropHelper(window);
                if (helper.Handle == IntPtr.Zero)
                {
                    EventHandler? handler = null;
                    handler = (s, e) =>
                    {
                        window.SourceInitialized -= handler;
                        ApplyHwndStealth();
                    };
                    window.SourceInitialized += handler;
                }
                else
                {
                    ApplyHwndStealth();
                }
            }
            catch (Exception ex)
            {
                DebugWindow.Log("STEALTH", "SetStealthMode error: " + ex.Message);
            }
        }
    }
}
