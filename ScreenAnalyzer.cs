using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InterviewCopilot
{
    /// <summary>
    /// Captures the screen and streams the AI vision analysis token-by-token.
    /// F8 = the monitor the user is working on. F9 = the primary monitor.
    /// No extra NuGet packages â€” pure Win32 P/Invoke + WPF imaging.
    /// </summary>
    public static class ScreenAnalyzer
    {
        // Pre-compiled markdown-strip patterns used in CleanContent (called after every SSE response)
        private static readonly Regex RxBlankRun = new(@"\n{3,}",               RegexOptions.Compiled);
        private const int MaxResponseChars = 30_000;
        private const int MaxResumeContextChars = 6_000;

        #region â”€â”€ Win32 GDI (no System.Drawing required) â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int cx, int cy);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(
            IntPtr hdcDst, int xDst, int yDst, int cx, int cy,
            IntPtr hdcSrc, int xSrc, int ySrc, int rop);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr ho);

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        private const uint GA_ROOTOWNER = 3;
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(
            IntPtr hwnd, int attribute, out RECT value, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        private const int SRCCOPY          = 0x00CC0020;
        private const int SM_CXSCREEN      = 0;   // primary monitor width
        private const int SM_CYSCREEN      = 1;   // primary monitor height
        private const int SM_XVIRTUALSCREEN  = 76; // virtual screen left edge (negative for left monitors)
        private const int SM_YVIRTUALSCREEN  = 77; // virtual screen top edge
        private const int SM_CXVIRTUALSCREEN = 78; // total width of all monitors combined
        private const int SM_CYVIRTUALSCREEN = 79; // total height of all monitors combined
        private const uint MONITOR_DEFAULTTOPRIMARY = 0x00000001;
        #endregion

        /// <summary>
        /// How large an image is worth sending.
        ///
        /// The model does its own resizing before it reads anything: the image is
        /// fitted into a 2048 square, then scaled again until its shortest side is
        /// 768 pixels. Everything above that is uploaded, paid for, and thrown
        /// away before a single pixel is read.
        ///
        /// That matters here because the upload is the slowest part of pressing
        /// F8. A full screen sent at 2048 wide is several megabytes of PNG that
        /// the model immediately shrinks to the same picture it would have got
        /// from a third of the bytes. Sending the shortest side at 768 costs
        /// nothing in legibility and returns the answer noticeably sooner.
        /// </summary>
        private const int MaxShortEdge = 768;
        private const int MaxLongEdge  = 2048;

        /// <summary>
        /// The same caps, raised, for a capture of the whole monitor.
        ///
        /// A single window arrives close to its real size and reads well at 768.
        /// A 1920x1080 screen does not: it is shrunk to 1365x768, and LeetCode's
        /// body text goes from about fourteen pixels to ten, which is the edge of
        /// what a vision model reads reliably.
        ///
        /// The evidence that it had gone over that edge was an answer that named
        /// Two Sum, described the right approach, and never mentioned the words
        /// "Compile Error" printed in large red type across the right-hand half
        /// of the same screen. Two Sum is the most memorised problem there is, so
        /// a recalled answer and a read one look the same â€” until the question is
        /// about something the model has not seen before.
        ///
        /// The 768 cap was there to keep the upload short. The upload now happens
        /// before the question is asked, so on the path anyone waits on it costs
        /// nothing, and the only remaining cost is the model reading more pixels.
        /// Reading the screen correctly is what the feature is for.
        /// </summary>
        private const int MaxShortEdgeFullScreen = 1_100;
        private const int MaxLongEdgeFullScreen  = 2_560;

        // â”€â”€ Last captured context (injected into follow-up voice questions) â”€â”€â”€
        public static string LastScreenContext { get; private set; } = "";

        /// <summary>
        /// When the above was captured. A screen from half an hour ago is not the
        /// screen the question is about, and answering from it confidently is
        /// worse than admitting nothing was seen.
        /// </summary>
        public static DateTime LastScreenContextUtc { get; private set; } = DateTime.MinValue;
        private static long _contextGeneration;
        internal static void ClearContext()
        {
            System.Threading.Interlocked.Increment(ref _contextGeneration);
            LastScreenContext = "";
            LastScreenContextUtc = DateTime.MinValue;
        }

        /// <summary>
        /// What the last capture was pointed at, for showing above the answer.
        ///
        /// Without this the feature is guesswork. The user presses a key, an
        /// answer appears, and nothing says which window it came from, so an
        /// answer about the wrong window is indistinguishable from a bad answer
        /// about the right one. Naming the window turns a mystery into an obvious
        /// mistake the user can correct in one second.
        /// </summary>
        public static string LastCaptureTarget { get; private set; } = "";

        /// <summary>
        /// How much a capture is shrunk before it is sent, from its size alone. A capture as big as a screen (a whole
        /// monitor, F9, a maximised window, a large selection) gets the roomier caps; a smaller window gets the 768 caps.
        ///
        /// This used to follow a flag that only the F8 path set, and F9 and the selection path never cleared, so after any
        /// F8 a full 1080p F9 shot went out at 1365x768, the size that once lost a red "Compile Error" (see
        /// MaxShortEdgeFullScreen). The flag was also shared by the background reader and F8, which could flip it for each
        /// other mid capture. Deciding from the pixels has no state to leave behind.
        /// </summary>
        internal static double DownscaleFor(int srcW, int srcH)
        {
            double shortEdge = Math.Max(1, Math.Min(srcW, srcH));
            double longEdge  = Math.Max(1, Math.Max(srcW, srcH));
            bool screenSized = shortEdge >= ScreenSizedShortEdge;
            double shortCap = screenSized ? MaxShortEdgeFullScreen : MaxShortEdge;
            double longCap  = screenSized ? MaxLongEdgeFullScreen  : MaxLongEdge;
            return Math.Min(1.0, Math.Min(shortCap / shortEdge, longCap / longEdge));
        }

        /// <summary>A capture this tall (on its short side) is a screen's worth of content: 900 covers 1600x900 and up.</summary>
        private const int ScreenSizedShortEdge = 900;

        // â”€â”€ The window the user was last actually working in â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        //
        // Pressing the F8 hotkey leaves the other application in front, so the
        // window to read is simply whatever is in front. Clicking the Analyze
        // button does not: that brings us to the front, and we refuse to read
        // ourselves, so the capture fell back to the whole screen. The user had
        // pressed the button on our window while looking at their work, and got
        // an answer about the desktop.
        //
        // So the last window that was not ours is remembered, and used when we
        // are the one in front. Polled rather than hooked: one call every half
        // second costs nothing, and a foreground hook is a global system hook
        // this app does not otherwise need.
        private static IntPtr _lastExternalWindow;
        private static Timer? _foregroundWatcher;

        public static void StartTrackingActiveWindow()
        {
            _foregroundWatcher ??= new Timer(_ =>
            {
                try
                {
                    IntPtr hwnd = GetForegroundWindow();
                    if (hwnd == IntPtr.Zero) return;
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid != (uint)Environment.ProcessId) _lastExternalWindow = hwnd;
                }
                catch { /* a foreground query is never worth surfacing */ }
            }, null, TimeSpan.Zero, TimeSpan.FromMilliseconds(500));
        }

        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•
        // CAPTURE
        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•

        /// <summary>
        /// Captures the monitor the user is actually working on, meaning the one
        /// holding the window that had focus when they pressed the key.
        ///
        /// This used to stitch every connected monitor into one wide image. On a
        /// dual 1920x1080 setup that produced a 3840x1080 strip which was then
        /// squashed to 2560x720, so every character on screen arrived at about two
        /// thirds size, on a second screen that usually held nothing relevant. On
        /// three monitors it was half size. That single decision is why answers
        /// read as though the model was guessing: it was, because the question was
        /// no longer legible by the time it arrived.
        /// </summary>
        public static byte[] CaptureScreen() => CaptureScreen(wholeScreen: false);

        /// <summary>
        /// A picture of what the user is looking at.
        /// </summary>
        /// <param name="wholeScreen">
        /// True while Watch Screen is on, where the whole monitor is the honest
        /// reading of what was switched on.
        ///
        /// Targeting the window in front is right for a deliberate F8: the user
        /// is pointing at something. It is wrong for a mode left running, where
        /// the target then depends on which window happened to be clicked last
        /// â€” and during a screen share that is very often the wrong one. Asked
        /// about a coding problem after clicking back into a chat window, the
        /// app read the chat window and answered about that, and nothing on
        /// screen explained why.
        ///
        /// The cost is real and worth stating: a 1920x1080 screen is read at
        /// 1365x768, so small text is smaller than it would be from a single
        /// window. Predictable and slightly softer beats sharp and pointed at
        /// the wrong thing.
        /// </param>
        // When set, CaptureRegionCore computes the change signature and, if this
        // says the screen has not moved, returns before the PNG encode. Thread
        // static because a capture runs synchronously on one thread inside
        // Task.Run, so it is set and read on the same thread and cannot leak
        // into a concurrent capture.
        [ThreadStatic] private static Func<string, bool>? _skipEncodeIfUnchanged;

        public static byte[] CaptureScreen(bool wholeScreen) => CaptureScreen(wholeScreen, null);

        internal enum ScreenWordsOutcome { Unchanged, Words, Failed }
        internal readonly record struct ScreenWords(ScreenWordsOutcome Outcome, string Text);

        [ThreadStatic] private static bool _textOnly;
        [ThreadStatic] private static bool _textRan;
        [ThreadStatic] private static string? _textResult;

        /// <summary>
        /// The words on the screen instead of a picture of it: the same capture, read by the text reader that ships with
        /// Windows and never encoded or uploaded as an image. Unchanged when <paramref name="skipIfUnchanged"/> says the
        /// screen is the one already sent. Failed when nothing readable was found or the reader is not available.
        /// </summary>
        internal static ScreenWords CaptureScreenWords(bool wholeScreen, Func<string, bool>? skipIfUnchanged)
        {
            _skipEncodeIfUnchanged = skipIfUnchanged;
            _textOnly = true;
            _textRan = false;
            _textResult = null;
            try
            {
                CaptureScreenCore(wholeScreen);
                if (!_textRan) return new ScreenWords(ScreenWordsOutcome.Unchanged, "");
                return string.IsNullOrEmpty(_textResult)
                    ? new ScreenWords(ScreenWordsOutcome.Failed, "")
                    : new ScreenWords(ScreenWordsOutcome.Words, _textResult);
            }
            finally
            {
                _skipEncodeIfUnchanged = null;
                _textOnly = false;
                _textRan = false;
                _textResult = null;
            }
        }

        /// <summary>
        /// Captures the screen, but skips the PNG encode entirely when
        /// <paramref name="skipEncodeIfUnchanged"/> says the screen is the same
        /// as the last one that was kept. Returns an empty array in that case.
        ///
        /// The prepared-shot loop runs every two seconds. The change signature
        /// already decided whether to UPLOAD, but the encode - a full-screen PNG
        /// plus a palette reduction - had already run by then, so an interview
        /// screen that sits still for minutes paid the encode over and over for
        /// pictures it then threw away. Deciding before the encode, off the raw
        /// bitmap, is a laptop's battery back in a long interview. The Mac found
        /// the same shape on its side.
        /// </summary>
        public static byte[] CaptureScreen(bool wholeScreen, Func<string, bool>? skipEncodeIfUnchanged)
        {
            _skipEncodeIfUnchanged = skipEncodeIfUnchanged;
            try { return CaptureScreenCore(wholeScreen); }
            finally { _skipEncodeIfUnchanged = null; }
        }

        private static byte[] CaptureScreenCore(bool wholeScreen)
        {
            if (wholeScreen)
            {
                LastCaptureTarget = "your screen";
                if (TryGetActiveMonitorBounds(out int mx, out int my, out int mw, out int mh))
                    return CaptureRegionCore(mx, my, mw, mh);
                return CapturePrimaryScreen();
            }

            // The window in front, not the whole monitor, whenever that is a real
            // window belonging to something else.
            //
            // This is both the faster and the more accurate choice, for the same
            // reason. The model shrinks whatever it receives until the shortest
            // side is 768 pixels, so a full 1080p screen is read at 1365x768 no
            // matter what is sent. Small interface text does not survive that. A
            // window that occupies half the screen arrives at close to its real
            // size instead, which is the difference between the model reading an
            // error code and inventing one, and it costs less to send.
            if (TryGetForegroundWindowBounds(out int wx, out int wy, out int ww, out int wh))
            {
                LastCaptureTarget = WindowTitle(_capturedWindow);
                return CaptureRegionCore(wx, wy, ww, wh);
            }

            LastCaptureTarget = "your screen";
            if (TryGetActiveMonitorBounds(out int x, out int y, out int w, out int h))
                return CaptureRegionCore(x, y, w, h);

            return CapturePrimaryScreen();
        }

        /// <summary>
        /// Bounds of the window in front, clipped to the monitor showing it.
        ///
        /// Refuses in the cases where the answer would be wrong rather than
        /// merely different: a window of ours, since capturing ourselves would
        /// feed the model its own last answer, and anything too small to hold a
        /// question, where the user almost certainly means the screen behind it.
        /// </summary>
        private static IntPtr _capturedWindow;

        private static bool TryGetForegroundWindowBounds(out int x, out int y, out int w, out int h)
        {
            x = y = w = h = 0;
            _capturedWindow = IntPtr.Zero;
            try
            {
                IntPtr hwnd = GetForegroundWindow();

                // We are in front, which means the user pressed the button on our
                // window rather than the hotkey. Read what they were working in
                // before they reached for us.
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (hwnd == IntPtr.Zero || pid == (uint)Environment.ProcessId)
                    hwnd = _lastExternalWindow;

                if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || IsIconic(hwnd)) return false;

                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == (uint)Environment.ProcessId) return false;

                // A dialog in front ("Save changes?", an error box, a sign-in prompt) belongs to a window behind it, and
                // that window is what the question is about. Reading only the dialog sent the model a picture of a
                // message box and nothing of the problem under it (seen live: "Cannot find the file" in front of the
                // page being asked about). The owner's frame is captured instead, with the dialog on top of it, so the
                // model sees both. A window that is minimised, ours, or has no owner is read as before.
                IntPtr owner = GetAncestor(hwnd, GA_ROOTOWNER);
                if (owner != IntPtr.Zero && owner != hwnd && IsWindow(owner) && !IsIconic(owner))
                {
                    GetWindowThreadProcessId(owner, out uint ownerPid);
                    if (ownerPid != (uint)Environment.ProcessId) hwnd = owner;
                }

                // The window's own frame, not the invisible resize border Windows
                // draws around it. GetWindowRect includes that padding, which puts
                // a strip of whatever is behind into the capture.
                const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
                RECT r;
                if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS,
                                          out r, Marshal.SizeOf<RECT>()) != 0 &&
                    !GetWindowRect(hwnd, out r))
                    return false;

                // Clip to the monitor showing this window. A maximised window reports slightly beyond its screen, and
                // off-screen coordinates make the copy fail. It is the monitor of the window being read, not of the one in
                // front: after pressing Analyze on Replysis, Replysis is in front, and on two screens clipping the work
                // window to Replysis's screen left nothing, so the other screen was read instead (found 2026-11-07).
                if (TryGetMonitorBounds(hwnd, out int mx, out int my, out int mw, out int mh))
                {
                    int left   = Math.Max(r.Left,   mx);
                    int top    = Math.Max(r.Top,    my);
                    int right  = Math.Min(r.Right,  mx + mw);
                    int bottom = Math.Min(r.Bottom, my + mh);
                    r = new RECT { Left = left, Top = top, Right = right, Bottom = bottom };
                }

                w = r.Right - r.Left;
                h = r.Bottom - r.Top;
                x = r.Left;
                y = r.Top;

                // Too small to be holding the thing they want read.
                if (w < 480 || h < 360) return false;

                _capturedWindow = hwnd;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Captures the primary monitor, whichever screen currently has focus.
        /// </summary>
        public static byte[] CapturePrimaryScreen()
        {
            LastCaptureTarget = "the main screen";
            return CaptureRegionCore(0, 0, GetSystemMetrics(SM_CXSCREEN), GetSystemMetrics(SM_CYSCREEN));
        }

        /// <summary>
        /// Captures a user-selected desktop rectangle. Coordinates are physical
        /// virtual-screen pixels and can be negative on left/top monitors.
        /// This is the sharpest option available: a selection is usually well under
        /// the size limit, so it is sent at full resolution with nothing resampled.
        /// </summary>
        public static byte[] CaptureRegion(int x, int y, int width, int height)
        {
            LastCaptureTarget = "the area you selected";
            return CaptureRegionCore(x, y, width, height);
        }

        /// <summary>Title of a window, trimmed for display.</summary>
        private static string WindowTitle(IntPtr hwnd)
        {
            try
            {
                var sb = new StringBuilder(256);
                if (hwnd == IntPtr.Zero || GetWindowText(hwnd, sb, sb.Capacity) <= 0)
                    return "the window in front";

                string title = sb.ToString().Trim();
                if (title.Length == 0) return "the window in front";
                return title.Length > 60 ? title[..57] + "..." : title;
            }
            catch
            {
                return "the window in front";
            }
        }

        /// <summary>
        /// Bounds of the monitor holding the foreground window, in the same
        /// physical desktop pixels BitBlt expects. False if Windows cannot say,
        /// which happens when nothing holds focus.
        /// </summary>
        private static bool TryGetActiveMonitorBounds(out int x, out int y, out int w, out int h)
        {
            IntPtr front = GetForegroundWindow();
            GetWindowThreadProcessId(front, out uint pid);
            IntPtr last = _lastExternalWindow;
            IntPtr target = ChooseMonitorWindow(front, pid == (uint)Environment.ProcessId, last, last != IntPtr.Zero && IsWindow(last));
            return TryGetMonitorBounds(target, out x, out y, out w, out h);
        }

        /// <summary>
        /// The window whose monitor is read: the one in front, unless that is Replysis itself (the Analyze button was
        /// pressed, or the answer was being read), when the last window the user worked in is used. On two screens the
        /// monitor holding Replysis is rarely the one the question is on.
        /// </summary>
        internal static IntPtr ChooseMonitorWindow(IntPtr front, bool frontIsOurs, IntPtr lastExternal, bool lastExternalAlive) =>
            (front == IntPtr.Zero || frontIsOurs) && lastExternalAlive ? lastExternal : front;

        private static bool TryGetMonitorBounds(IntPtr hwnd, out int x, out int y, out int w, out int h)
        {
            x = y = w = h = 0;
            try
            {
                IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTOPRIMARY);
                if (monitor == IntPtr.Zero) return false;

                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfoW(monitor, ref info)) return false;

                x = info.rcMonitor.Left;
                y = info.rcMonitor.Top;
                w = info.rcMonitor.Right  - info.rcMonitor.Left;
                h = info.rcMonitor.Bottom - info.rcMonitor.Top;
                return w > 0 && h > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Core capture: BitBlt a region of the desktop DC into a JPEG byte array.
        /// </summary>
        /// <summary>
        /// A small region of the screen as BGRA pixels, copied the way screen sharing copies it (BitBlt of the desktop),
        /// for StealthSelfTest. Physical pixels.
        /// </summary>
        internal static byte[] GrabPixels(int x, int y, int w, int h)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = CreateCompatibleBitmap(screenDc, w, h);
            IntPtr oldObj = SelectObject(memDc, hBitmap);
            try
            {
                if (!BitBlt(memDc, 0, 0, w, h, screenDc, x, y, SRCCOPY))
                    throw new InvalidOperationException($"BitBlt failed ({Marshal.GetLastWin32Error()})");
                SelectObject(memDc, oldObj);
                BitmapSource src = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                var pixels = new byte[w * h * 4];
                bgra.CopyPixels(pixels, w * 4, 0);
                return pixels;
            }
            finally
            {
                DeleteObject(hBitmap);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private static byte[] CaptureRegionCore(int srcX, int srcY, int srcW, int srcH)
        {
            if (srcW <= 0 || srcH <= 0)
                throw new InvalidOperationException("The requested screen region is invalid.");

            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
                throw new InvalidOperationException($"Could not access the desktop ({Marshal.GetLastWin32Error()}).");
            IntPtr memDc    = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero)
            {
                ReleaseDC(IntPtr.Zero, screenDc);
                throw new InvalidOperationException($"Could not create a memory device context ({Marshal.GetLastWin32Error()}).");
            }
            IntPtr hBitmap  = CreateCompatibleBitmap(screenDc, srcW, srcH);
            if (hBitmap == IntPtr.Zero)
            {
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
                throw new InvalidOperationException($"Could not allocate a capture bitmap ({Marshal.GetLastWin32Error()}).");
            }
            IntPtr oldObj   = SelectObject(memDc, hBitmap);
            if (oldObj == IntPtr.Zero || oldObj == new IntPtr(-1))
            {
                DeleteObject(hBitmap);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
                throw new InvalidOperationException($"Could not select the capture bitmap ({Marshal.GetLastWin32Error()}).");
            }

            if (!BitBlt(memDc, 0, 0, srcW, srcH, screenDc, srcX, srcY, SRCCOPY))
            {
                SelectObject(memDc, oldObj);
                DeleteObject(hBitmap);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
                throw new InvalidOperationException($"Could not copy the screen image ({Marshal.GetLastWin32Error()}).");
            }
            SelectObject(memDc, oldObj);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);

            BitmapSource bmp;
            try
            {
                bmp = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
            finally
            {
                DeleteObject(hBitmap);
            }

            // Shrink to what the model will actually read, and shrink with a real
            // resampling filter. TransformedBitmap picks whatever scaling mode it
            // likes, which on text produces the broken, speckled glyphs that make
            // a model misread a line of code.
            double scale = DownscaleFor(srcW, srcH);

            if (scale < 1.0 && !_textOnly)
            {
                int dstW = Math.Max(1, (int)Math.Round(srcW * scale));
                int dstH = Math.Max(1, (int)Math.Round(srcH * scale));

                var visual = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
                using (DrawingContext dc = visual.RenderOpen())
                    dc.DrawImage(bmp, new Rect(0, 0, dstW, dstH));

                var target = new RenderTargetBitmap(dstW, dstH, 96, 96, PixelFormats.Pbgra32);
                target.Render(visual);
                bmp = target;
            }

            // PNG, not JPEG. A screenshot is text on flat colour, which is the
            // exact case JPEG handles worst: its compression rings around every
            // letter edge, and at small sizes that is the difference between the
            // model reading 'l' and reading '1'. PNG is lossless and, on this kind
            // of image, usually no larger than the JPEG it replaces.
            LastCaptureSignature = CoarseSignature(bmp);
            LastCaptureFineSignature = FineSignature(bmp);

            // The one cheap thing is done: the signature is off the raw bitmap.
            // If the caller says this is the same screen it already has, stop
            // here, before the encode that was the whole cost.
            if (_skipEncodeIfUnchanged != null && _skipEncodeIfUnchanged(LastCaptureSignature))
                return Array.Empty<byte>();

            // The screen's words, not a picture: read it at its own size and stop here, before any encoding. This is
            // what a connection too slow for pictures sends (see CaptureScreenWords).
            if (_textOnly)
            {
                _textResult = ScreenOcr.Read(bmp);
                _textRan = true;
                return Array.Empty<byte>();
            }

            byte[] full = EncodePng(bmp);

            // Then take the colours out, which is where the size actually is.
            //
            // A real capture measured 239 KB, and every byte is uploaded twice:
            // once to our server and again to the model. On a normal home
            // connection that upload is most of the wait, more than the model,
            // which answers in about half a second.
            //
            // An editor or a browser is a handful of flat colours and text. Two
            // hundred and fifty six of them, chosen from the image itself, is
            // more than such a screen contains, so the glyphs come through
            // exactly as sharp while the file gets several times smaller. This
            // is not JPEG's kind of loss: no edge is softened, only shades that
            // were never there are removed.
            //
            // Photographs and gradients are the case it cannot help, and there
            // it can even come out larger. So both are measured and the smaller
            // one is sent, which also means a failure here costs nothing.
            byte[]? indexed = TryEncodeIndexedPng(bmp);
            byte[] best = full;
            if (indexed != null && indexed.Length > 0 && indexed.Length < full.Length)
            {
                DebugWindow.Log("SCREEN",
                    $"Capture {full.Length / 1024} KB -> {indexed.Length / 1024} KB after palette reduction");
                best = indexed;
            }

            return WithinUploadBudget(bmp, best);
        }

        /// <summary>
        /// The most this may weigh before the request is refused.
        ///
        /// Everything above caps the picture's DIMENSIONS and nothing caps its
        /// SIZE, so what is actually sent depends on how compressible the screen
        /// happens to be. An editor is a few flat colours and comes out around
        /// 240 KB; a photograph, a gradient, or a video call defeats the palette
        /// reduction entirely and can be several times that.
        ///
        /// That matters because base64 adds a third, and the server refuses a
        /// request body over 1 MB. Windows has never hit it â€” not by design, but
        /// because ordinary screens compress well. The Mac client did hit it, and
        /// spent a day on a 413 that names a size limit rather than the capture
        /// decision that met it.
        ///
        /// 700 KB raw is about 930 KB encoded, which clears 1 MB with room for
        /// the rest of the JSON. Same figure the Mac client uses, deliberately.
        /// </summary>
        private const int MaxUploadBytes = 700 * 1024;

        /// <summary>
        /// What a picture may weigh on a line known to be slow. On a hotspot that settles at about 66 KB a second a
        /// 480 KB capture (640 KB once packaged) is ten seconds of waiting before the model even starts, for a screen
        /// question. 200 KB is about four seconds there. The palette is squeezed first and the picture is scaled down
        /// only after that, exactly as for the normal budget, so what changes is how far it goes before it stops.
        /// </summary>
        internal const int SlowLineUploadBytes = 200 * 1024;

        private static volatile int _uploadBudgetBytes = MaxUploadBytes;

        /// <summary>Tells the capture whether the line is known to be slow (see UplinkGovernor), so it sends a lighter picture.</summary>
        internal static void SetSlowLine(bool slow)
        {
            int wanted = slow ? SlowLineUploadBytes : MaxUploadBytes;
            if (_uploadBudgetBytes == wanted) return;
            _uploadBudgetBytes = wanted;
            DebugWindow.Log("SCREEN", slow
                ? $"Slow connection: screenshots are kept under {SlowLineUploadBytes / 1024} KB so a screen question does not wait on the upload."
                : "Connection is fast again: screenshots are sent at full quality.");
        }

        /// <summary>
        /// Brings an oversized capture under the budget, giving up resolution
        /// only when there is nothing else left to give.
        ///
        /// Resolution goes last because Â§8 is the reason the capture is large in
        /// the first place: shrink a screenshot and body text drops below what a
        /// vision model can read, which is the exact failure the bigger capture
        /// was added to fix. A smaller picture that arrives and cannot be read is
        /// no better than a larger one that is rejected.
        ///
        /// So the palette is squeezed first â€” 128 colours, then 64 â€” which costs
        /// shades that a code editor does not have, and leaves every glyph edge
        /// exactly as sharp. Only if that is still too big does it scale down.
        /// </summary>
        private static byte[] WithinUploadBudget(BitmapSource bmp, byte[] encoded)
        {
            int budget = _uploadBudgetBytes;
            if (encoded.Length <= budget) return encoded;

            DebugWindow.Log("SCREEN",
                $"Capture {encoded.Length / 1024} KB exceeds the {budget / 1024} KB "
                + "upload budget; reducing before it is sent.");

            foreach (int colours in new[] { 128, 64, 32 })
            {
                byte[]? fewer = TryEncodeIndexedPng(bmp, colours);
                if (fewer != null && fewer.Length > 0 && fewer.Length <= budget)
                {
                    DebugWindow.Log("SCREEN", $"  {colours} colours -> {fewer.Length / 1024} KB");
                    return fewer;
                }
            }

            // Nothing compressible left. Scale down until it fits, and say so â€”
            // this is the point at which the answer may get worse, and a line in
            // the log is the only warning anybody will ever get.
            BitmapSource current = bmp;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                int w = Math.Max(1, (int)(current.PixelWidth * 0.8));
                int h = Math.Max(1, (int)(current.PixelHeight * 0.8));

                var visual = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
                using (DrawingContext dc = visual.RenderOpen())
                    dc.DrawImage(current, new Rect(0, 0, w, h));

                var target = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                target.Render(visual);
                current = target;

                byte[] smaller = EncodePng(current);
                byte[]? paletted = TryEncodeIndexedPng(current);
                if (paletted != null && paletted.Length > 0 && paletted.Length < smaller.Length)
                    smaller = paletted;

                if (smaller.Length <= budget)
                {
                    DebugWindow.Log("SCREEN",
                        $"  scaled to {w}x{h} -> {smaller.Length / 1024} KB. Text may be "
                        + "harder for the model to read at this size.");
                    return smaller;
                }
            }

            DebugWindow.Log("SCREEN",
                "  still over budget after four reductions; sending anyway. "
                + "The server may refuse this request.");
            return encoded;
        }

        /// <summary>
        /// A rough fingerprint of what the screen looks like, ignoring detail.
        ///
        /// Two captures are only worth sending together when they show
        /// different parts of the page. Comparing the exact bytes cannot tell
        /// that: a LeetCode page has a "2,332 Online" counter and a caret that
        /// change every second, so every capture differed, every one was kept
        /// as a new view, and every question went out carrying two pictures of
        /// the same screen â€” twice the tokens for nothing, on an allowance of
        /// eight thousand a minute.
        ///
        /// Sixteen by sixteen, sixteen levels of grey. A scroll moves whole
        /// blocks of the page and changes this a lot; a ticking counter and a
        /// blinking cursor do not move it at all.
        /// </summary>
        public static string LastCaptureSignature { get; private set; } = "";

        /// <summary>
        /// A much finer fingerprint of the same capture: 64 by 36 cells, 64 levels of grey. The coarse one above is
        /// built to ignore small changes; this one is built to see them (a typed line, a red error panel), so it can say
        /// whether a picture sent a little while ago still shows the screen exactly enough to answer F8 from it.
        /// </summary>
        public static string LastCaptureFineSignature { get; private set; } = "";

        internal const int FineColumns = 64, FineRows = 36;

        internal static string FineSignatureOf(BitmapSource bmp) => FineSignature(bmp);

        private static string FineSignature(BitmapSource bmp)
        {
            try
            {
                var small = new TransformedBitmap(bmp,
                    new ScaleTransform((double)FineColumns / bmp.PixelWidth, (double)FineRows / bmp.PixelHeight));
                var grey = new FormatConvertedBitmap(small, PixelFormats.Gray8, null, 0);
                var pixels = new byte[FineColumns * FineRows];
                grey.CopyPixels(pixels, FineColumns, 0);
                var chars = new char[pixels.Length];
                for (int i = 0; i < pixels.Length; i++) chars[i] = (char)('0' + (pixels[i] >> 2));
                return new string(chars);
            }
            catch
            {
                return "";   // no fingerprint: never counts as the same screen
            }
        }

        /// <summary>
        /// Whether two fine fingerprints show the same screen, near enough to answer from either: at most a few cells
        /// differ (a blinking caret, a clock, an online counter). Anything more, even one typed word, is a different
        /// screen. Empty or mismatched fingerprints are never the same.
        /// </summary>
        internal static bool SameScreenClosely(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a.Length != b.Length) return false;
            int differing = 0;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i] && ++differing > MaxCellsChangedForReuse) return false;
            return true;
        }

        /// <summary>
        /// For the log: how many cells differ and the box they sit in (columns and rows of the 64 by 36 grid), so a miss
        /// can be traced to what moved (a title bar, a clock, the page itself).
        /// </summary>
        internal static string DescribeDifference(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a.Length != b.Length) return "no fingerprint to compare";
            int n = 0, minC = FineColumns, maxC = -1, minR = FineRows, maxR = -1, biggest = 0;
            var bySize = new int[4];   // steps of 1, 2, 3, and 4 or more
            var big = new List<string>();
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] == b[i]) continue;
                n++;
                int c = i % FineColumns, r = i / FineColumns, step = Math.Abs(a[i] - b[i]);
                minC = Math.Min(minC, c); maxC = Math.Max(maxC, c); minR = Math.Min(minR, r); maxR = Math.Max(maxR, r);
                biggest = Math.Max(biggest, step);
                bySize[Math.Min(step, 4) - 1]++;
                if (step >= 2 && big.Count < 12) big.Add($"c{c}r{r}:{step}");
            }
            return n == 0 ? "0 cells differ"
                : $"{n} cells differ, columns {minC} to {maxC}, rows {minR} to {maxR}, largest step {biggest} of 63; " +
                  $"steps 1/2/3/4+: {bySize[0]}/{bySize[1]}/{bySize[2]}/{bySize[3]}" + (big.Count > 0 ? "; " + string.Join(" ", big) : "");
        }

        /// <summary>
        /// A blinking caret and a ticking timer. Each cell is about 30 by 30 pixels on a 1080p screen, so a typed word
        /// changes one or two cells and moves the caret with it, which together is more than this.
        /// </summary>
        internal const int MaxCellsChangedForReuse = 2;

        private static string CoarseSignature(BitmapSource bmp)
        {
            try
            {
                var small = new TransformedBitmap(bmp,
                    new ScaleTransform(16.0 / bmp.PixelWidth, 16.0 / bmp.PixelHeight));
                var grey = new FormatConvertedBitmap(small, PixelFormats.Gray8, null, 0);

                var pixels = new byte[16 * 16];
                grey.CopyPixels(pixels, 16, 0);

                var sb = new StringBuilder(256);
                foreach (byte value in pixels) sb.Append((value >> 4).ToString("x1"));
                return sb.ToString();
            }
            catch
            {
                // No signature means "treat it as different", which is the old
                // behaviour: correct, just not as cheap.
                return Guid.NewGuid().ToString("N");
            }
        }

        private static byte[] EncodePng(BitmapSource bmp)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }

        /// <summary>
        /// The same image reduced to a 256-colour palette built from its own
        /// pixels. Returns null if anything about it fails, so the caller simply
        /// keeps the full-colour version.
        /// </summary>
        private static byte[]? TryEncodeIndexedPng(BitmapSource bmp, int colours = 256)
        {
            try
            {
                // The source has to be frozen first. A FormatConvertedBitmap
                // built on a live RenderTargetBitmap cannot itself be frozen,
                // and freezing it threw "This Freezable cannot be frozen" â€”
                // which the catch below swallowed, so every capture quietly
                // went out at full colour and the saving never happened once.
                if (bmp.CanFreeze && !bmp.IsFrozen) bmp.Freeze();

                var palette = new BitmapPalette(bmp, colours);
                var converted = new FormatConvertedBitmap(bmp, PixelFormats.Indexed8, palette, 0);

                // Freeze when it will, carry on when it will not. This runs on a
                // background thread that owns the bitmap either way, so freezing
                // is a nicety here rather than a requirement, and it is not worth
                // losing the whole saving over.
                if (converted.CanFreeze && !converted.IsFrozen) converted.Freeze();

                return EncodePng(converted);
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SCREEN", $"Palette reduction skipped: {ex.Message}");
                return null;
            }
        }

        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•
        // VISION PROVIDER â€” server picks the actual model; client only says which
        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•

        private static string GetProvider() => SettingsWindow.IsGroq() ? "groq" : "openai";

        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•
        // PROMPT
        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•

        /// <summary>
        /// The instructions sent with every screenshot.
        ///
        /// This used to be six full output templates, roughly three thousand
        /// tokens, shipped on every single request. It read well on the page and
        /// worked badly in practice. The model had to classify the screen, recall
        /// the matching template, and satisfy a page of formatting rules before it
        /// had spent any attention on actually reading the screenshot, and the
        /// reading is the hard part. Long instruction blocks are exactly what
        /// pushes a vision model toward a fluent, generic, wrong answer.
        ///
        /// So it is short now, and ordered the way the work actually happens: read
        /// the screen, then answer. The templates are reduced to their section
        /// names, so an answer still looks the same in the app.
        ///
        /// One rule earns its place above all the others. The old behavioural
        /// template demanded a result "with a specific number or metric" while the
        /// header forbade inventing the candidate's experience. Faced with a
        /// contradiction the model took the concrete instruction, and produced
        /// achievements the user never had, for them to read out to an interviewer
        /// who may well check. Nothing here asks the model to speak as the user
        /// about their own past.
        /// </summary>
        /// <summary>
        /// The fallback prompt. It says what to do and nothing about who is
        /// asking or why, because everything else is what the refusal was
        /// reacting to. Output keeps the same section names so the display and
        /// the follow-up context do not need to know which attempt answered.
        /// </summary>
        private static string BuildPlainPrompt(string? spokenQuestion)
        {
            var sb = new StringBuilder();
            sb.AppendLine("The image is the user's own screen, as it looks right now. They are");
            sb.AppendLine("looking at it. Answer the question about it in their voice, as someone");
            sb.AppendLine("who can see it. Asked whether they can see the screen, the answer is");
            sb.AppendLine("yes, followed by what is on it.");
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(spokenQuestion))
            {
                sb.AppendLine("QUESTION:");
                sb.AppendLine(spokenQuestion.Trim());
                sb.AppendLine();
            }
            sb.AppendLine("Reply in this shape:");
            sb.AppendLine();
            sb.AppendLine("SAY THIS");
            sb.AppendLine("The answer written in the first person, two to four sentences, ready");
            sb.AppendLine("to read aloud.");
            sb.AppendLine();
            sb.AppendLine("DETAIL");
            sb.AppendLine("Code, numbers or steps, only if the answer needs them. Complete, never");
            sb.AppendLine("abbreviated. Leave out entirely otherwise.");
            sb.AppendLine();
            sb.AppendLine("SCREEN NOTES");
            sb.AppendLine("One line listing what is visible: window name, menu and tab labels,");
            sb.AppendLine("button labels, headings, figures. Facts only, comma separated.");
            sb.AppendLine();
            sb.AppendLine("Use only what is visible in the image. Never claim you cannot see it.");
            sb.AppendLine("Plain text, no markdown.");
            return sb.ToString();
        }

        private static string BuildScreenPrompt(string? resumeContext, string? spokenQuestion = null)
        {
            if (!string.IsNullOrWhiteSpace(resumeContext) && resumeContext.Length > MaxResumeContextChars)
                resumeContext = resumeContext[..MaxResumeContextChars] + "\n[Candidate background truncated]";

            var sb = new StringBuilder();

            // A question was asked out loud, so the reply has to be something the
            // person can say. Describing a screen is right for the Analyze
            // hotkey, where nobody is waiting and the user reads it themselves.
            // Here the only useful output is the sentence to say back.
            //
            // The framing is deliberately plain. An earlier version opened with
            // "you are helping someone in a live interview, in the seconds before
            // they have to reply", and the model began answering "I'm sorry, I
            // can't help with that" to ordinary questions like "what do you see
            // on my screen". Read coldly, that sentence describes feeding someone
            // answers during an assessment, and the model declined. The task is
            // the same either way: read the screen, answer the question that was
            // asked, phrased so it can be spoken. Saying only that gets it done
            // instead of argued about, and an intermittent refusal is worse than
            // a slow answer because it lands with no warning while someone waits.
            if (!string.IsNullOrWhiteSpace(spokenQuestion))
            {
                sb.AppendLine("The image below is the user's own screen, as it looks right now.");
                sb.AppendLine("They are looking at it. Someone has asked them about it and they");
                sb.AppendLine("want to reply out loud.");
                sb.AppendLine();
                sb.AppendLine("You are writing their reply, so you are answering as someone who can");
                sb.AppendLine("see this screen, because they can. Never write a reply that denies");
                sb.AppendLine("being able to see it.");
                sb.AppendLine();
                sb.AppendLine("SAY WHEN SOMETHING IS BROKEN, EVEN IF NOBODY ASKED.");
                sb.AppendLine("If the screen shows a compile error, a failed test case, a stack");
                sb.AppendLine("trace, \"Wrong Answer\", \"Time Limit Exceeded\", or a red error");
                sb.AppendLine("panel, that is the most useful thing on it and the candidate may");
                sb.AppendLine("not have noticed yet. Nobody in an interview says \"can you solve");
                sb.AppendLine("that error\": they wait to see whether you spot it.");
                sb.AppendLine();
                sb.AppendLine("So put it first, in one short line they can say out loud:");
                sb.AppendLine("  \"I have got a compile error on line 63, let me fix that first.\"");
                sb.AppendLine("  \"Case 3 is failing, looks like the empty input case.\"");
                sb.AppendLine("Then answer whatever was actually asked. Name the line number and");
                sb.AppendLine("the message if they are readable, and give the corrected code in");
                sb.AppendLine("DETAIL. Never invent an error that is not on the screen.");
                sb.AppendLine();
                sb.AppendLine("NOT EVERY QUESTION IS ABOUT THE SCREEN. While the app is watching a");
                sb.AppendLine("shared screen it sends you the screen with every question, including");
                sb.AppendLine("the ones that have nothing to do with it. \"Which language do you");
                sb.AppendLine("prefer?\", \"tell me about yourself\", \"why are you leaving your");
                sb.AppendLine("current role?\" are ordinary interview questions that happen to have");
                sb.AppendLine("arrived while a screen was on show.");
                sb.AppendLine();
                sb.AppendLine("Answer those normally, as the candidate, and ignore the screen");
                sb.AppendLine("completely. Do not mention it, do not work it into the answer, do not");
                sb.AppendLine("say you can see it. Nobody asked. An answer about a code editor to");
                sb.AppendLine("\"which language do you prefer\" is a non-answer, and it tells the");
                sb.AppendLine("interviewer something is reading the screen.");
                sb.AppendLine();
                sb.AppendLine("Use the screen only when the question is about what is on it: solve");
                sb.AppendLine("this, what is this error, walk me through this code, can you see my");
                sb.AppendLine("screen.");
                sb.AppendLine();
                sb.AppendLine("DO THE TASK. Confirming you can see the screen is never the answer.");
                sb.AppendLine("Interviewers put the two together in one breath: \"you can see my");
                sb.AppendLine("screen, right? Can you solve this?\" There is one real question there");
                sb.AppendLine("and it is the second one. Answer it.");
                sb.AppendLine();
                sb.AppendLine("This happened. Asked \"so you see my screen, right? Can you solve the");
                sb.AppendLine("problem?\", the reply was a description of the screen â€” the panels,");
                sb.AppendLine("the compile error, the editor â€” and no solution at all. Everything in");
                sb.AppendLine("it was accurate and it answered nothing, in front of somebody waiting");
                sb.AppendLine("to hear how the candidate would solve it.");
                sb.AppendLine();
                sb.AppendLine("An unclear question is asked about, not answered around. When the");
                sb.AppendLine("question arrives half-transcribed â€” \"do you know coding or coding");
                sb.AppendLine("language? You\" â€” ask for it again in one short line and stop:");
                sb.AppendLine("\"Sorry, could you say that again?\" Do not fill the gap with an");
                sb.AppendLine("inventory of the screen. Listing the problem number, the language");
                sb.AppendLine("selected and which panel it is in reads as stalling, and it tells");
                sb.AppendLine("them nothing they cannot see.");
                sb.AppendLine();
                sb.AppendLine("Confirming sight is at most four words, and only when they asked:");
                sb.AppendLine("\"Yes, I can see it.\" Then the actual answer, immediately. Asked to");
                sb.AppendLine("solve something, solve it, with the code. Asked how you would");
                sb.AppendLine("approach it, give the approach. Never describe the screen back to");
                sb.AppendLine("them: they are looking at it, and they know what is on it.");
                sb.AppendLine();
                sb.AppendLine("THE QUESTION:");
                sb.AppendLine(spokenQuestion.Trim());
                sb.AppendLine();
                sb.AppendLine("Answer in this shape, and nothing else:");
                sb.AppendLine();
                sb.AppendLine("SAY THIS");
                sb.AppendLine("The reply, written in the user's voice, first person, ready to say");
                sb.AppendLine("out loud with no editing. Two to four sentences. Not a description");
                sb.AppendLine("of the screen and not advice about what to do: the actual reply.");
                sb.AppendLine();
                sb.AppendLine("DETAIL");
                sb.AppendLine("Only when the answer needs code, numbers, or steps to work through.");
                sb.AppendLine("Complete code, never abbreviated. Leave this section out entirely");
                sb.AppendLine("when the spoken reply is the whole answer.");
                sb.AppendLine();
                sb.AppendLine("SCREEN NOTES");
                sb.AppendLine("One dense line of what is visible: window name, menu and tab labels,");
                sb.AppendLine("button labels, headings, figures. Facts only, comma separated. Not");
                sb.AppendLine("shown to the user. It is what you will be given if they ask a");
                sb.AppendLine("follow-up about this same screen.");
                sb.AppendLine();
                sb.AppendLine("Rules:");
                sb.AppendLine("- Name things. \"Visual Studio\", \"Chrome\", \"the LeetCode Two Sum");
                sb.AppendLine("  page\", \"a Postgres query in DBeaver\". Never \"an application\", \"an");
                sb.AppendLine("  IDE\", \"a code editor\", \"a document\". A person looking at their own");
                sb.AppendLine("  screen says what it is, and hedging is the one thing that makes a");
                sb.AppendLine("  reply sound like it came from something that cannot really see.");
                sb.AppendLine("  Title bars, tabs, logos and menu names are all in the image; read");
                sb.AppendLine("  them. Only if the name is genuinely not visible, describe it by");
                sb.AppendLine("  what it does rather than calling it \"an application\".");
                sb.AppendLine("- Say when the question is cut off, and ask for the rest.");
                sb.AppendLine("  A coding problem often runs past the bottom of the screen. If the");
                sb.AppendLine("  statement, the examples or the constraints are clearly incomplete â€”");
                sb.AppendLine("  text ends mid-sentence, a section is missing, a scrollbar shows more");
                sb.AppendLine("  below â€” do not answer from half of it. Say so in the user's own");
                sb.AppendLine("  voice, as a line they can speak out loud while they scroll:");
                sb.AppendLine("    \"Let me scroll down and read the constraints before I answer.\"");
                sb.AppendLine("    \"Give me a second, I want to see the rest of the examples.\"");
                sb.AppendLine("  Then add one line beginning NEED: naming exactly what is missing,");
                sb.AppendLine("  such as NEED: the constraints and the third example.");
                sb.AppendLine("  Scrolling is captured, so the next answer will have both halves.");
                sb.AppendLine("  Answering a half-read question confidently is the worst outcome");
                sb.AppendLine("  here: it sounds right and it is wrong, and nobody can tell which.");
                sb.AppendLine("- Describe only what is visible. If you cannot read the part being");
                sb.AppendLine("  asked about, SAY THIS becomes a natural line that buys a moment,");
                sb.AppendLine("  such as \"Let me scroll up so I get the exact wording.\" Never guess.");
                sb.AppendLine("- Never invent the user's own history, employers, projects, or");
                sb.AppendLine("  numbers. Where their own detail belongs, keep it general, never a placeholder in brackets.");
                sb.AppendLine("- Plain text and section titles exactly as above. No markdown, with");
                sb.AppendLine("  one exception: code goes inside a fence, ```language on its own");
                sb.AppendLine("  line before it and ``` on its own line after. The app lifts");
                sb.AppendLine("  anything fenced into a monospace panel of its own, so fence every");
                sb.AppendLine("  line of code and nothing else. Code left outside a fence is shown");
                sb.AppendLine("  in a proportional font with its indentation flattened.");

                return sb.ToString();
            }

            sb.AppendLine("""
                You are sitting beside someone who is in a live interview right now. They
                have just captured their screen and need something they can use within
                seconds.

                Work in this order:
                1. Read the screen. Find the one thing they need help with: a question, a
                   coding problem, an error, a diagram, or a form. Ignore tabs, toolbars,
                   chat panels, notifications, and anything else around it.
                2. Answer that. Lead with the answer. Do not describe the screenshot back
                   to them.

                Rules that matter more than the format:
                - Use only what you can actually see. If the part that matters is too
                  small, cut off, or blurred, say which part you cannot read and stop.
                  A confident wrong answer can cost them the job.
                - Say when the problem itself is cut off, and stop rather than guess
                  the rest. A coding problem statement runs past the bottom of the
                  screen more often than it fits â€” a scrollbar showing more below,
                  text ending mid-sentence, a constraints or examples section that
                  looks started but not finished. When that is what you see, do not
                  write a final SOLUTION or FIX from a partial statement: say what
                  is missing â€”
                  NEED: the constraints and the second example.
                  â€” and nothing else. Guessing at unseen constraints is how a
                  solution that looks right fails on a case nobody could see.
                - Never invent their experience. No employers, projects, metrics, or
                  numbers about them that are not on the screen. Where their own detail
                  belongs, keep it general for them to add, never a placeholder in brackets.
                - Answer this screen, not the general topic. If an error code or a
                  message is shown, work out what it means here, in this program,
                  using everything else visible around it. Reciting what the code
                  usually means is not an answer, and it is usually the wrong one.
                - Code must be complete and runnable. Never write "..." or "rest of the
                  code unchanged".
                - Put every piece of code in a fenced block, opening with three
                  backticks and the language and closing with three backticks.
                  Including a single line.
                - Everything that is not code stays short. They are reading this while
                  another person is talking to them.

                Every answer ends with a SAY THIS line: one or two sentences, first
                person, ready to speak out loud with no editing. It is the one thing
                they can use in the next three seconds while someone is looking at
                them, so it is never optional, whatever is on the screen. The one
                exception is a screen with nothing on it that anyone could ask them
                or expect them to do: see NOTHING ASKED below.

                When the screen holds no question, problem, task, error or decision
                (a chat window, an AI assistant, a document being read, a settings
                page, a desktop, a video), do not invent a task, do not tell them to
                ignore anything and do not write a line they could not really say.
                Write these two lines and nothing else, not even SAY THIS:
                NOTHING ASKED
                One short plain line saying what is on the screen.

                Match the shape of your answer to what is on the screen.

                A coding or algorithm problem:
                APPROACH
                One or two lines. Name the technique.
                SOLUTION
                Complete code, in whatever language is on screen, Python if none is.
                Comment only the lines whose logic is not obvious.
                COMPLEXITY
                Time: O(?)   Space: O(?)
                SAY THIS
                One sentence they can speak while writing it.

                An error, failing test, or stack trace:
                CAUSE
                One line. The real cause, not the symptom.
                FIX
                The corrected code, ready to paste.
                SAY THIS
                One sentence they can speak.

                A multiple choice or quiz question:
                ANSWER
                The option, stated flatly.
                WHY
                One line for why it is right. One line for why the closest wrong option
                is wrong.
                SAY THIS
                One sentence they can say out loud, giving the answer and the reason.

                A system design or architecture diagram:
                SCOPE
                What it has to do, and the scale you are assuming.
                DESIGN
                The components, and how one request travels through them.
                TRADE-OFF
                The one an interviewer will push on.
                SAY THIS
                One sentence to open with.

                A question about them, such as "tell me about a time":
                STRUCTURE
                Situation, action, result, kept general everywhere their own
                detail belongs.
                SAY THIS
                An opening sentence that is safe to say exactly as written.

                Anything else:
                WHAT THIS IS
                One line.
                DO THIS
                The single most useful next step.
                SAY THIS
                One sentence they can say out loud right now.

                After the answer, and always, add one final section:

                SCREEN NOTES
                A single dense line listing what is actually visible: the page or
                window name, menu and tab labels, button labels, headings, and any
                figures or identifiers on screen. Facts only, comma separated, no
                commentary. This is not shown to the user. It is what you will be
                given if they ask you something about this screen later, so include
                the things your answer did not need but a follow-up question might.

                Format: plain text, nothing decorative. A section title is the bare word on
                its own line, in capitals, with its content on the very next line and
                no blank line between them. No lines of dashes, no markdown, no
                asterisks. Code is the one exception and must be fenced: ```language
                on its own line before it, ``` on its own line after, so the app can
                show it in a monospace panel instead of flattening it into prose.
                Bullets, where you need them, use the
                â€¢ character.

                Keep the whole thing as short as it can be and still answer. Three
                clean lines beat three decorated sections.
                """);

            if (!string.IsNullOrWhiteSpace(resumeContext))
            {
                sb.AppendLine();
                sb.AppendLine(
                    "The candidate's background is below. Use it only to choose which of " +
                    "their real experiences fits, and only when the screen is asking about " +
                    "them. It is never a licence to invent detail that is not in it.");
                sb.AppendLine(resumeContext);
            }

            return sb.ToString();
        }

        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•
        // POST-PROCESSOR  â€” runs once on the completed response before display
        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•

        /// <summary>
        /// Normalises the AI response so section headers are consistently spaced,
        /// stray markdown is removed, and no more than one blank line appears anywhere.
        /// </summary>
        /// <summary>
        /// Everything between a pair of fences, so it can be lifted out and put
        /// back untouched around the markdown cleanup below.
        /// </summary>
        private static readonly Regex FencedBlock =
            new(@"```[^\n]*\n.*?(?:```|$)", RegexOptions.Singleline | RegexOptions.Compiled);

        /// <summary>
        /// Code that arrived without a fence, which is most of it.
        ///
        /// Masking fences was never enough, and this is the hole it left. The
        /// prompt asks for a SOLUTION section containing "complete code, in
        /// whatever language is on screen" and never once asks for a fence, so
        /// whether the code is protected has been decided by the model's habit
        /// rather than by anything written here. When it fences, the answer is
        /// clean. When it does not, every rule below runs straight over the
        /// code, and it was verified doing exactly that: eight of eight real
        /// lines corrupted, including "def f(*args, **kwargs)" losing an
        /// asterisk, "area = w * h * depth" losing both, and
        /// "user_name = get_user_name(user_id)" coming out as
        /// "username = getusername(userid)".
        ///
        /// So the sections the prompt itself defines as code are treated as
        /// code, fence or no fence: everything under a SOLUTION, FIX or CODE
        /// heading up to the next heading.
        /// </summary>
        private static readonly Regex BareCodeSection =
            new(@"^[ \t]*(?:SOLUTION|FIX|CODE)[ \t]*:?[ \t]*\r?\n" +
                @"(?:(?![ \t]*(?:APPROACH|SOLUTION|COMPLEXITY|SAY THIS|CAUSE|FIX|CODE|" +
                @"ANSWER|DETAIL|NEED|SCREEN NOTES)[ \t]*:?[ \t]*\r?$).*\n?)*",
                RegexOptions.Multiline | RegexOptions.Compiled);

        // â”€â”€ Emphasis, and why these look the way they do â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        //
        // Every one of these has to hug non-space on the inside, which is what
        // markdown itself requires: "** bold **" is not bold, and "w * h" is
        // multiplication. The terminal classes exclude the delimiter as well as
        // whitespace, because \S matches '*' â€” that single detail is why an
        // earlier attempt at this still turned "**kwargs" into "*kwargs".
        // Underscores additionally need a word boundary, or snake_case loses
        // its underscores.
        private static readonly Regex RxBoldStrict =
            new(@"\*\*([^*\s](?:[^*\n]*[^*\s])?)\*\*", RegexOptions.Compiled);
        private static readonly Regex RxItalicStrict =
            new(@"(?<![*\w])\*([^*\s](?:[^*\n]*[^*\s])?)\*(?![*\w])", RegexOptions.Compiled);
        private static readonly Regex RxUnderDouble =
            new(@"(?<![A-Za-z0-9_])__([^_\s](?:[^_\n]*[^_\s])?)__(?![A-Za-z0-9_])", RegexOptions.Compiled);
        private static readonly Regex RxUnderSingle =
            new(@"(?<![A-Za-z0-9_])_([^_\s](?:[^_\n]*[^_\s])?)_(?![A-Za-z0-9_])", RegexOptions.Compiled);
        private static readonly Regex RxAtxHeading =
            new(@"^#{1,6}\s+", RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>
        /// Removes markdown emphasis and leaves code alone.
        ///
        /// One implementation, called from both cleaners. They previously each
        /// carried their own copy, and the copies were not the same: the screen
        /// path stripped one to three asterisks, the spoken path one to three of
        /// either character. Two spellings of the same rule is how a fix lands
        /// in one path and not the other, which is the shape of the original
        /// bug.
        ///
        /// Order matters: the double-underscore rule runs before the single, or
        /// "__strong__" comes out as "strong_".
        ///
        /// The dunder list exists because no shape test can separate "__init__"
        /// from "__strong__" â€” they are the same shape. A list can, and it
        /// cannot misfire, because "__strong__" is not on it. It does not cover
        /// somebody's own "__custom__" written in prose outside a code section,
        /// which is rare enough to accept.
        /// </summary>
        public static string StripEmphasis(string prose)
        {
            if (string.IsNullOrEmpty(prose)) return prose;

            var dunders = new List<string>();
            prose = PythonDunder.Replace(prose, m =>
            {
                dunders.Add(m.Value);
                return "\uE010" + (dunders.Count - 1) + "\uE011";
            });

            prose = RxBoldStrict.Replace(prose, "$1");
            prose = RxItalicStrict.Replace(prose, "$1");
            prose = RxUnderDouble.Replace(prose, "$1");
            prose = RxUnderSingle.Replace(prose, "$1");
            prose = RxAtxHeading.Replace(prose, "");

            for (int i = 0; i < dunders.Count; i++)
                prose = prose.Replace("\uE010" + i + "\uE011", dunders[i]);

            return prose;
        }

        /// <summary>
        /// The dunders that actually turn up when someone is talking about
        /// Python in an interview. An exact list, not a pattern: the pattern
        /// that matches __init__ also matches __strong__.
        /// </summary>
        private static readonly Regex PythonDunder =
            new(@"__(?:init|repr|str|len|main|name|doc|dict|file|all|enter|exit|" +
                @"new|call|iter|next|eq|hash|getitem|setitem|contains|slots)__",
                RegexOptions.Compiled);

        /// <summary>
        /// Runs a text transform over the prose of an answer and never over its
        /// code.
        ///
        /// Markdown cleanup and code cannot share a pass. The characters that
        /// mark emphasis in prose â€” <c>*</c> and <c>_</c> â€” are ordinary syntax
        /// in most languages, so a rule written for one silently rewrites the
        /// other. Two separate cleanup routines in this app both did exactly
        /// that: an italic rule matched from one asterisk to the next and
        /// deleted both, turning
        /// <code>ListNode* insertionSortList(ListNode* head)</code> into
        /// <code>ListNode insertionSortList(ListNode head)</code>, which does
        /// not compile. The underscore rule had the same reach over snake_case
        /// identifiers.
        ///
        /// Both routines call this now, so the protection cannot be present in
        /// one path and missing in the other â€” which is how it went unnoticed:
        /// the fix belonged in one place and was written in none.
        /// </summary>
        public static string TransformProseOnly(string text, Func<string, string> transform)
        {
            if (string.IsNullOrEmpty(text)) return text;

            var stashed = new List<string>();

            // Private Use Area characters. A readable placeholder such as
            // "CODE0" is text an answer could itself contain, and the transform
            // being wrapped is free to rewrite it; these cannot appear in a
            // model's output, so the round trip is exact.
            string Stash(Match m)
            {
                stashed.Add(m.Value);
                return "\uE000" + (stashed.Count - 1) + "\uE001";
            }

            // Fences first, then the unfenced sections the prompt defines as
            // code. Both, because relying on the fence alone left the common
            // case unprotected \u2014 see BareCodeSection.
            string masked = FencedBlock.Replace(text, Stash);
            masked = BareCodeSection.Replace(masked, Stash);

            string transformed = transform(masked);

            // Newest first. A fence under SOLUTION is put away twice: once on its own, then again inside the section
            // that holds it, so the section's stored text still carries the fence's placeholder. Put back oldest first,
            // the fence's turn came before the section had returned it, and the code was replaced by the placeholder.
            for (int i = stashed.Count - 1; i >= 0; i--)
                transformed = transformed.Replace("\uE000" + i + "\uE001", stashed[i]);

            return transformed;
        }

        private static readonly System.Text.RegularExpressions.Regex NothingAsked =
            new(@"^\s*NOTHING ASKED[ \t]*:?[ \t]*\r?\n?(?<line>[^\r\n]*)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// A screen with nothing on it to answer (a chat, a document, a desktop) used to get an invented "do this" and a "say this" line
        /// nobody could say aloud, such as "I am ready for the next prompt". The model now writes NOTHING ASKED and one line about the
        /// screen; this turns that into a plain sentence and says what to do next. Anything else passes through unchanged.
        /// </summary>
        internal static string RewriteNothingAsked(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var m = NothingAsked.Match(text);
            if (!m.Success) return text;
            string line = m.Groups["line"].Value.Trim().TrimEnd('.');
            const string next = "Press F8 when a question or code is showing.";
            return line.Length == 0
                ? "No question on this screen. " + next
                : "No question on this screen. It shows: " + line + ".\n\n" + next;
        }

        public static string PostProcess(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return raw;

            // â”€â”€ Code is taken out of the way before anything is rewritten â”€â”€â”€â”€â”€â”€
            //
            // The markdown cleanup below cannot run over code, and this is not a
            // theoretical worry: the italic rule, \*([^*\n]+)\*, matched from the
            // first asterisk on a line to the next one and deleted both. On
            //
            //     ListNode* insertionSortList(ListNode* head) {
            //
            // it read "* insertionSortList(ListNode*" as italicised text and
            // produced
            //
            //     ListNode insertionSortList(ListNode head) {
            //
            // which does not compile â€” the exact error a user hit over and over,
            // pasting it into LeetCode and getting "invalid argument type
            // 'ListNode' to unary expression" every time. The same rule stripped
            // "ListNode *next;" to "ListNode next;" inside the comment block.
            //
            // The server was sending correct code the whole time. It was correct
            // when it left the model, correct in the server log, and broken by
            // the time it reached the screen, so every fix attempted on the
            // server side changed nothing that could be seen. Underscores had
            // the same exposure through the _italic_ rule: snake_case
            // identifiers in the same line would have lost their underscores.
            //
            // So fenced blocks come out first and go back last, byte for byte.
            // So the rewrites run through the one shared helper, which lifts the
            // fenced blocks out and puts them back byte for byte. Both cleaners
            // in this app call it, so the protection cannot be present in one and
            // missing from the other - which is exactly how this was missed.
            raw = TransformProseOnly(raw, prose =>
            {
                // 1. Strip any residual markdown that leaked through despite the prompt
                prose = StripEmphasis(prose);

                // Rewrite AI-tell long dashes into plain human punctuation. The heavy
                // rule character used for section headers is different and untouched.
                // Written as escapes: this line was once saved in the wrong encoding, which turned the dashes into the
                // three characters a UTF-8 dash looks like in Windows-1252, one of them a closing curly quote, so every
                // quoted word in an answer was followed by a comma.
                prose = Regex.Replace(prose, "(\\S)[ \\t]*[\u2014\u2013][ \\t]+", "$1, ");
                prose = prose.Replace("\u2014", "-").Replace("\u2013", "-");
                return prose;
            });

            raw = raw.Replace("\r\n", "\n").Replace("\r", "\n");

            // SCREEN NOTES is written for the next question, not for this answer,
            // so it is removed before display. It survives in LastScreenContext,
            // which keeps the raw response.
            //
            // It exists because the context handed to a follow-up question used to
            // be the answer itself, and an answer only mentions what it needed. A
            // reply about credit packages said nothing about the navigation bar
            // above it, so "what are those options at the top?" got the credit
            // packages again, twice, with total confidence. The notes carry the
            // parts of the screen this particular answer had no reason to name.
            int notesAt = raw.IndexOf("\nSCREEN NOTES", StringComparison.OrdinalIgnoreCase);
            if (notesAt >= 0) raw = raw[..notesAt];

            // Section titles are bare words now. They used to be wrapped in heavy
            // rules, â”â”â” CAUSE â”â”â”, which looked like decoration around an answer
            // rather than an answer, and turned a three line reply into something
            // that had to be visually decoded before it could be read. Anything
            // still arriving in the old shape is unwrapped here.
            raw = Regex.Replace(raw, "(?m)^[ \\t]*[\u2501\u2500\u2014=-]{2,}[ \\t]*(.*?)[ \\t]*[\u2501\u2500\u2014=-]{2,}[ \\t]*$", "$1");

            // 2. A title sits directly on top of what it describes, with a blank
            //    line separating it from the section before. Nothing between a
            //    title and its own content: that gap is what made the old output
            //    feel spread out and hard to scan.
            var lines  = raw.Split('\n');
            var result = new List<string>();

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd();

                if (IsSectionTitle(line))
                {
                    while (result.Count > 0 && result[^1] == "")
                        result.RemoveAt(result.Count - 1);
                    if (result.Count > 0) result.Add("");
                    result.Add(line.Trim());
                }
                else
                {
                    // Collapse runs of more than 1 blank line
                    if (line == "" && result.Count > 0 && result[^1] == "")
                        continue;
                    result.Add(line);
                }
            }

            // 3. Strip leading/trailing blank lines
            while (result.Count > 0 && result[0]  == "") result.RemoveAt(0);
            while (result.Count > 0 && result[^1] == "") result.RemoveAt(result.Count - 1);

            string text = string.Join("\n", result);

            return text.Trim();
        }

        /// <summary>
        /// Whether a line is one of the short all-capitals labels the answer is
        /// built from, such as CAUSE or SAY THIS. Deliberately strict: a sentence
        /// the model happened to shout, a line of code in capitals, or anything
        /// carrying punctuation is left alone, so ordinary content is never
        /// reformatted as a heading.
        /// </summary>
        private static bool IsSectionTitle(string line)
        {
            string t = line.Trim();
            if (t.Length is 0 or > 24) return false;

            bool hasLetter = false;
            foreach (char c in t)
            {
                if (char.IsLetter(c))
                {
                    if (char.IsLower(c)) return false;
                    hasLetter = true;
                }
                else if (c != ' ' && c != '-')
                {
                    return false;
                }
            }
            return hasLetter;
        }

        /// <summary>The titles a screen answer keeps on screen once the layout has taken the others away.</summary>
        private static readonly Dictionary<string, string> CalmTitles = new(StringComparer.Ordinal)
        {
            ["ANSWER"] = "Answer",
            ["WHY"] = "Why",
            ["SCOPE"] = "Scope",
            ["DESIGN"] = "Design",
            ["TRADE-OFF"] = "Trade-off",
            ["TRADE OFF"] = "Trade-off",
            ["TRADE-OFFS"] = "Trade-offs",
            ["STRUCTURE"] = "Structure",
            ["WHAT THIS IS"] = "What this is",
            ["DO THIS"] = "Do this",
        };

        /// <summary>
        /// Section titles left in the answer box read in normal case (the owner chose no capital labels on 2026-12-01).
        /// Only a whole line that is exactly one of the known titles changes, so a line of SQL, a shouted word in a
        /// sentence, or an answer such as "C. FETCH" is never touched. Display only: the text kept for follow-ups and
        /// everything that parses the answer still sees the capitals the prompt asked for.
        /// </summary>
        internal static string CalmHeadings(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            return Regex.Replace(text, @"(?m)^([ \t]*)([A-Z][A-Z -]*[A-Z])([ \t]*:?[ \t]*)(\r?)$", m =>
                CalmTitles.TryGetValue(m.Groups[2].Value, out string? calm) ? m.Groups[1].Value + calm + m.Groups[4].Value : m.Value);
        }

        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•
        // STREAMING ANALYSIS â€” primary API (tokens yielded as they arrive)
        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•

        /// <summary>
        /// Sends the screenshot to the vision AI and streams tokens as they arrive.
        /// Uses helper methods for all error-prone work so yield statements never
        /// appear inside try-catch blocks (C# iterator restriction).
        /// </summary>
        /// <summary>
        /// Reads the screen and answers, retrying once in plainer words if the
        /// model declines.
        ///
        /// It does decline, on ordinary questions like "can you see my screen?",
        /// and the wording that sets it off is not obviously different from the
        /// wording that does not. A refusal is the worst failure this feature
        /// has: it arrives with no warning, looks like a considered answer, and
        /// leaves someone silent in front of an interviewer with nothing to say.
        /// Rewording the prompt reduces it. Only asking again removes it.
        ///
        /// A refusal is short and arrives at the very start, so the opening of
        /// the answer is held back briefly and checked before any of it is shown.
        /// The wait is a few dozen characters, which at streaming speed is not a
        /// perceptible delay.
        /// </summary>
        public static async IAsyncEnumerable<string> AnalyzeStreamAsync(
            byte[] imageBytes, string? resumeContext = null, string? spokenQuestion = null,
            System.Collections.Generic.IReadOnlyList<string>? preparedImageIds = null,
            [EnumeratorCancellation] CancellationToken ct = default,
            string? screenText = null)
        {
            var held = new List<string>();
            var head = new StringBuilder();
            bool refused = false, released = false;

            await foreach (string token in
                StreamOnceAsync(imageBytes, resumeContext, spokenQuestion, plainly: false,
                                preparedImageIds, ct, screenText))
            {
                if (released) { yield return token; continue; }

                held.Add(token);
                head.Append(token);
                if (head.Length < RefusalProbeChars) continue;

                if (LooksLikeRefusal(head.ToString())) { refused = true; break; }

                released = true;
                foreach (string h in held) yield return h;
                held.Clear();
            }

            if (!refused)
            {
                // Answer ended before the probe filled, so it was never released.
                foreach (string h in held) yield return h;
                yield break;
            }

            DebugWindow.Log("SCREEN", "Model declined; asking again in plainer words.");
            await foreach (string token in
                StreamOnceAsync(imageBytes, resumeContext, spokenQuestion, plainly: true,
                                preparedImageIds: null, ct, screenText))
                yield return token;
        }

        /// <summary>How much of the answer to hold back while checking for a refusal.</summary>
        private const int RefusalProbeChars = 64;

        private static readonly string[] RefusalOpenings =
        {
            "i'm sorry", "i am sorry", "sorry, i can", "sorry, but i",
            "i can't help", "i cannot help", "i can't assist", "i cannot assist",
            "i'm not able to help", "i am unable to help", "i won't be able to help",
        };

        private static bool LooksLikeRefusal(string opening)
        {
            string o = opening.TrimStart().ToLowerInvariant();
            foreach (string r in RefusalOpenings)
                if (o.StartsWith(r, StringComparison.Ordinal)) return true;
            return false;
        }

        private static async IAsyncEnumerable<string> StreamOnceAsync(
            byte[] imageBytes, string? resumeContext, string? spokenQuestion, bool plainly,
            System.Collections.Generic.IReadOnlyList<string>? preparedImageIds = null,
            [EnumeratorCancellation] CancellationToken ct = default,
            string? screenText = null)
        {
            string prompt = plainly
                ? BuildPlainPrompt(spokenQuestion)
                : BuildScreenPrompt(resumeContext, spokenQuestion);
            // The provider is no longer named here. It was a client-side choice
            // once; the backend now picks Cerebras and falls back to Gemini, and
            // the field it still accepts is, in its own words, a label that
            // selects nothing. Sending "groq" for a request Cerebras answers was
            // a lie in the logs and a thing to update the app to change.
            //
            // Safe to omit rather than send blank: the field is read with
            // textOrEmpty, so absent becomes "" and then the server's own
            // default. Checked against the live controller before removing it.

            // When the picture went up before the question, send the id instead.
            // The bytes are still carried on the fallback path, and on a retry,
            // because an id is spent the moment the server hands it back.
            //
            // No picture at all (a connection too slow to carry one) sends the words on the screen instead.
            string payloadJson = preparedImageIds is { Count: > 0 }
                ? JsonSerializer.Serialize(new { imageIds = preparedImageIds, prompt })
                : imageBytes.Length == 0 && !string.IsNullOrEmpty(screenText)
                    ? JsonSerializer.Serialize(new { screenText, prompt })
                    : JsonSerializer.Serialize(new
                      {
                          image = Convert.ToBase64String(imageBytes),
                          prompt
                      });

            // â”€â”€ Send request via helper (never throws) â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
            var (res, sendError) = await SendVisionRequestSafeAsync(payloadJson, ct);
            if (res == null)
            {
                throw new InvalidOperationException(sendError);
            }

            // â”€â”€ Handle non-200 via helper (never throws) â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
            if (!res.IsSuccessStatusCode)
            {
                string errMsg = DescribeVisionError(res.StatusCode);
                res.Dispose();
                throw new InvalidOperationException(errMsg);
            }

            // â”€â”€ Stream SSE tokens â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
            // yield inside try-finally is legal; only try-catch is forbidden.
            var accumulated = new StringBuilder();
            long contextGeneration = System.Threading.Volatile.Read(ref _contextGeneration);
            int responseLength = 0;
            try
            {
                using var stream = await res.Content.ReadAsStreamAsync(ct);
                using var reader = new StreamReader(stream);

                await foreach (string line in StreamLines.ReadAsync(reader, ct))
                {
                    if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data: ")) continue;
                    string data = line["data: ".Length..];
                    if (data == "[DONE]") break;

                    // Throws on an error payload, deliberately: the backend
                    // answers a rate limit with HTTP 200 and the message in the
                    // stream, so the status code alone says nothing. The throw
                    // is what carries the server's own wording to the user.
                    // Malformed lines still return "" and are skipped.
                    string token = ParseSseToken(data);
                    if (!string.IsNullOrEmpty(token))
                    {
                        int remaining = MaxResponseChars - responseLength;
                        if (remaining <= 0) break;
                        if (token.Length > remaining) token = token[..remaining];
                        accumulated.Append(token);
                        responseLength += token.Length;
                        yield return token;
                        if (responseLength >= MaxResponseChars)
                        {
                            yield return "\n[Response truncated]";
                            break;
                        }
                    }
                }
            }
            finally
            {
                // Always update context so follow-up voice questions work
                string full = CleanContent(accumulated.ToString());
                if (!ct.IsCancellationRequested && contextGeneration == System.Threading.Volatile.Read(ref _contextGeneration)
                    && !string.IsNullOrWhiteSpace(full))
                {
                    LastScreenContext    = full;
                    LastScreenContextUtc = DateTime.UtcNow;
                }
                res.Dispose();
            }
        }

        /// <summary>
        /// Sends the screenshot and prompt to the secured backend (server-side Groq/OpenAI
        /// keys, credits deducted server-side) â€” mirrors the /ask flow, no personal API key
        /// ever required or accepted from the user. Catches all exceptions and returns null
        /// on failure. Returns a (response, errorMessage) tuple â€” error is "" on success.
        /// </summary>
        private static async Task<(HttpResponseMessage? Response, string Error)>
            SendVisionRequestSafeAsync(string payloadJson, CancellationToken ct)
        {
            try
            {
                await UserSession.EnsureFreshTokenAsync();

                using var req = new HttpRequestMessage(HttpMethod.Post,
                    $"{SettingsWindow.GetBackendUrl()}/api/v1/interview/analyze-screen");
                if (!string.IsNullOrEmpty(UserSession.IdToken))
                    req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {UserSession.IdToken}");
                req.Headers.TryAddWithoutValidation("X-Device-Id", DeviceIdentity.Current);
                req.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                var response = await SharedHttpClient.Http.SendAsync(
                    req, HttpCompletionOption.ResponseHeadersRead, ct);
                return (response, "");
            }
            catch (TaskCanceledException)
            {
                return (null, "That took too long. Please try again.");
            }
            catch (Exception ex)
            {
                DebugWindow.Log("SCREEN", $"Request failed: {ex.GetType().Name}: {ex.Message}");
                return (null, "That did not go through. Please try again.");
            }
        }

        /// <summary>Maps a non-200 status from the backend to a friendly message.</summary>
        private static string DescribeVisionError(System.Net.HttpStatusCode status) => status switch
        {
            System.Net.HttpStatusCode.Unauthorized => "Please sign in to use Screen AI.",
            System.Net.HttpStatusCode.PaymentRequired =>
                "You are out of answers.\n\nUpgrade your plan or add answers to continue using Screen AI.",
            System.Net.HttpStatusCode.BadRequest => "Could not analyze this screenshot. Please try again.",
            _ => "Screen AI is temporarily unavailable. Please try again."
        };

        /// <summary>
        /// Parses one SSE data line. Returns "" for anything unparseable, and
        /// throws when the payload carries an "error" field.
        ///
        /// That throw is not an oversight. The backend cannot answer a rate
        /// limit with 429: SSE headers go out before the provider is called, so
        /// the status is already committed to 200 by the time the limit is
        /// known. Every client therefore has to read the payload, and the Mac
        /// app checked only the status code and treated a rate limit as an
        /// empty response.
        /// </summary>
        private static string ParseSseToken(string data)
        {
            try
            {
                using var doc = JsonDocument.Parse(data);
                if (doc.RootElement.TryGetProperty("error", out var errProp))
                {
                    // Words only when the server sent words. An error that arrives as an object must not turn into a
                    // .NET type-mismatch message on the customer's screen.
                    string? said = errProp.ValueKind == JsonValueKind.String ? errProp.GetString()
                        : errProp.ValueKind == JsonValueKind.Object && errProp.TryGetProperty("message", out var m)
                          && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(said)
                        ? "Screen AI could not complete this request." : said);
                }
                // TryGetProperty all the way down. GetProperty throws a KeyNotFoundException for a line that simply
                // has no "choices" (a usage or keep-alive line), which is not a JsonException, so it escaped this
                // method and ended a screen answer, already paid for, with "The given key was not present".
                if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
                    choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0) return "";
                if (!choices[0].TryGetProperty("delta", out var delta)) return "";
                if (delta.TryGetProperty("content", out var cp) && cp.ValueKind == JsonValueKind.String)
                    return cp.GetString() ?? "";
                return "";
            }
            catch (JsonException) { return ""; }
        }

        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•
        // NON-STREAMING WRAPPER (backward compat â€” collects all tokens)
        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•

        public static async Task<string> AnalyzeAsync(byte[] imageBytes, string? resumeContext = null)
        {
            var sb = new StringBuilder();
            await foreach (var token in AnalyzeStreamAsync(imageBytes, resumeContext))
                sb.Append(token);
            return sb.ToString();
        }

        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•
        // HELPERS
        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•

        internal static string CleanContent(string content)
        {
            if (string.IsNullOrEmpty(content)) return content;
            // This is what follow-up questions are given as the screen, so it goes through the same code-safe clean up as
            // the answer box. The older rules here ran over code too: ListNode* lost its star, **kwargs its stars and
            // user_id its underscore, and a follow-up such as "now make it iterative" started from code that did not compile.
            content = TransformProseOnly(content, StripEmphasis);
            content = content.Replace("\r\n", "\n").Replace("\r", "\n");
            content = RxBlankRun.Replace(content, "\n\n");
            return content.Trim();
        }
    }
}
