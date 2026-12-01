using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace InterviewCopilot
{
    /// <summary>
    /// How the see-through glass windows are drawn. The look is the same either way; only who draws the see-through part
    /// changes.
    ///
    /// WPF's own way (AllowsTransparency) makes a "layered" window. Windows 10 refuses to hide a layered window from a
    /// screen share: every Windows 10 customer so far (3 of 3, 2026-10-23 to 11-29) got err 8 for the main window at every
    /// start, black box too, so the interviewer could see Replysis with stealth on. On those same laptops the sign-in window,
    /// the only window that is not layered, was hidden without a single refusal, and no Windows 11 customer was refused.
    ///
    /// So on Windows 10 these windows are ordinary windows, and the Windows compositor draws the see-through part (the
    /// window's frame is extended over the whole window, and WPF draws onto a clear background). Glass, rounded corners and
    /// the glass slider stay as they are. Windows 11 keeps the layered way, which it hides fine.
    /// REPLYSIS_GLASS_MODE=compositor or =layered chooses one by hand, for testing on one computer and as a way back.
    /// </summary>
    internal static class SeeThroughWindow
    {
        internal static bool UseCompositor(int windowsBuild, string? chosen) => chosen switch
        {
            "compositor" => true,
            "layered" => false,
            _ => windowsBuild < 22000,   // Windows 10
        };

        internal static bool Compositor { get; set; } = UseCompositor(Environment.OSVersion.Version.Build,
            Environment.GetEnvironmentVariable("REPLYSIS_GLASS_MODE")?.Trim().ToLowerInvariant());

        /// <summary>
        /// For a Popup inside a template (the drop-down list of every ComboBox, App.xaml): set
        /// local:SeeThroughWindow.SeeThroughPopup="True" on it and it is drawn the same way as the menus on Windows 10.
        /// </summary>
        public static readonly DependencyProperty SeeThroughPopupProperty = DependencyProperty.RegisterAttached(
            "SeeThroughPopup", typeof(bool), typeof(SeeThroughWindow), new PropertyMetadata(false, (d, e) =>
            {
                if (d is System.Windows.Controls.Primitives.Popup p && e.NewValue is true)
                    PreparePopup(p, Compositor, alreadyChecked: true);   // a template may set AllowsTransparency after this
            }));

        public static void SetSeeThroughPopup(DependencyObject d, bool value) => d.SetValue(SeeThroughPopupProperty, value);
        public static bool GetSeeThroughPopup(DependencyObject d) => (bool)d.GetValue(SeeThroughPopupProperty);

        /// <summary>
        /// Tooltips are always layered (WPF makes their window, with or without a shadow, checked in GlassModeTests), so
        /// Windows 10 cannot hide them: one would show in the interviewer's screen share whenever the user hovered a button.
        /// On Windows 10 with stealth on they do not open. Windows 11 hides them and keeps them.
        /// </summary>
        internal static bool ShouldBlockTooltip(bool compositor, bool stealthOn) => compositor && stealthOn;

        private static Func<bool>? _tooltipStealth;

        /// <summary>
        /// Tooltips, and the right-click menu WPF gives every text box (Cut, Copy, Paste): both are windows WPF makes itself,
        /// always layered, so Windows 10 cannot hide them. The window check on 2026-12-01 right-clicked the main window's text
        /// box in the Windows 10 drawing and the menu came up layered and unhidden, so it would have shown in the share. On
        /// Windows 10 with stealth on neither opens (copy and paste still work from the keyboard). Windows 11 keeps both, hidden.
        /// </summary>
        internal static void BlockTooltipsWhileHidden(Func<bool> stealthOn)
        {
            if (!Compositor || _tooltipStealth != null) return;
            _tooltipStealth = stealthOn;
            EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.ToolTipOpeningEvent,
                new System.Windows.Controls.ToolTipEventHandler((_, e) =>
                {
                    try { if (ShouldBlockTooltip(Compositor, _tooltipStealth?.Invoke() == true)) e.Handled = true; } catch { }
                }));
            var noMenu = new System.Windows.Controls.ContextMenuEventHandler(BlockMenu);
            // On the text box types themselves as well: their own handler opens the menu, and the more specific class runs first.
            foreach (var type in new[] { typeof(System.Windows.Controls.TextBox), typeof(System.Windows.Controls.RichTextBox),
                                         typeof(System.Windows.Controls.PasswordBox), typeof(FrameworkElement) })
                EventManager.RegisterClassHandler(type, FrameworkElement.ContextMenuOpeningEvent, noMenu);
        }

        internal static void BlockMenu(object sender, System.Windows.Controls.ContextMenuEventArgs e)
        {
            try { if (ShouldBlockTooltip(Compositor, _tooltipStealth?.Invoke() == true)) e.Handled = true; } catch { }
        }

        /// <summary>Call after InitializeComponent and before the window is shown. Does nothing on Windows 11.</summary>
        internal static void Prepare(Window window) => Prepare(window, Compositor);

        internal static void Prepare(Window window, bool compositor)
        {
            if (!compositor || window == null || !window.AllowsTransparency) return;
            try
            {
                if (new WindowInteropHelper(window).Handle != IntPtr.Zero) return;   // too late to change how it is drawn
                window.AllowsTransparency = false;
                // A layered window has no frame, so nobody could resize these by an edge; an ordinary one would get a
                // resize frame and a thin line along the top. Kept as it was.
                if (window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip) window.ResizeMode = ResizeMode.NoResize;
                window.SourceInitialized += (_, _) => Apply(window);
            }
            catch (Exception ex) { DebugWindow.Log("GLASS", $"{window.GetType().Name}: {ex.Message}"); }
        }

        /// <summary>
        /// The same for a menu (a WPF Popup is its own window, layered when it allows transparency). Call before it first
        /// opens. Each time it opens, its window gets the clear background and the compositor's see-through drawing.
        /// </summary>
        internal static void PreparePopup(System.Windows.Controls.Primitives.Popup popup) => PreparePopup(popup, Compositor);

        internal static void PreparePopup(System.Windows.Controls.Primitives.Popup popup, bool compositor, bool alreadyChecked = false)
        {
            if (!compositor || popup == null || (!alreadyChecked && !popup.AllowsTransparency)) return;
            try
            {
                popup.AllowsTransparency = false;
                popup.Opened += (_, _) =>
                {
                    try
                    {
                        if (popup.Child != null && PresentationSource.FromVisual(popup.Child) is HwndSource source)
                            ApplyTo(source.Handle, "menu");
                    }
                    catch (Exception ex) { DebugWindow.Log("GLASS", "menu: " + ex.Message); }
                };
            }
            catch (Exception ex) { DebugWindow.Log("GLASS", "menu: " + ex.Message); }
        }

        private static void Apply(Window window) => ApplyTo(new WindowInteropHelper(window).Handle, window.GetType().Name);

        private static void ApplyTo(IntPtr hwnd, string name)
        {
            try
            {
                if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target) target.BackgroundColor = Colors.Transparent;
                // Blur behind an empty region: the compositor then uses each pixel's own transparency, with no blur, no
                // frame and no shadow. Extending the frame instead (the first try) drew the see-through parts white on a
                // window with no frame, caught by the on-screen test (GlassModeTests).
                IntPtr none = CreateRectRgn(0, 0, -1, -1);
                var behind = new DWM_BLURBEHIND { dwFlags = DWM_BB_ENABLE | DWM_BB_BLURREGION, fEnable = true, hRgnBlur = none };
                int hr = DwmEnableBlurBehindWindow(hwnd, ref behind);
                DeleteObject(none);
                int square = DWMWCP_DONOTROUND;   // Windows 11 only (testing there); the app draws its own corners
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref square, sizeof(int));
                DebugWindow.Log("GLASS", $"{name}: drawn by the compositor (Windows {Environment.OSVersion.Version.Build}, result {hr}).");
            }
            catch (Exception ex) { DebugWindow.Log("GLASS", $"{name}: {ex.Message}"); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DWM_BLURBEHIND
        {
            public int dwFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fEnable;
            public IntPtr hRgnBlur;
            [MarshalAs(UnmanagedType.Bool)] public bool fTransitionOnMaximized;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref DWM_BLURBEHIND blurBehind);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);

        private const int DWM_BB_ENABLE = 0x1, DWM_BB_BLURREGION = 0x2;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_DONOTROUND = 1;
    }
}
