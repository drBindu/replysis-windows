using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// Windows 10 refuses to hide a layered (AllowsTransparency) window from a screen share: 3 of 3 Windows 10 customers had
/// the main window refused with err 8 while their plain sign-in window was hidden. There the glass windows are drawn by
/// the compositor instead (SeeThroughWindow). These check that the choice is right, and, with REPLYSIS_TEST_GLASS_SCREEN
/// set to a folder, put both kinds on screen over a coloured backdrop for a moment and compare them pixel by pixel.
/// </summary>
internal static class GlassModeTests
{
    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }

        Check(SeeThroughWindow.UseCompositor(19045, null), "Windows 10 22H2 draws the glass with the compositor");
        Check(SeeThroughWindow.UseCompositor(19041, null), "and so does Windows 10 2004");
        Check(!SeeThroughWindow.UseCompositor(22000, null) && !SeeThroughWindow.UseCompositor(26300, null), "Windows 11 keeps the layered way");
        Check(SeeThroughWindow.UseCompositor(26300, "compositor"), "the compositor way can be chosen by hand for a test");
        Check(!SeeThroughWindow.UseCompositor(19045, "layered"), "and the layered way can be chosen back on Windows 10");
        Check(SeeThroughWindow.ShouldBlockTooltip(compositor: true, stealthOn: true), "on Windows 10 with stealth on, tooltips do not open");
        Check(!SeeThroughWindow.ShouldBlockTooltip(compositor: true, stealthOn: false), "with stealth off they do");
        Check(!SeeThroughWindow.ShouldBlockTooltip(compositor: false, stealthOn: true), "and Windows 11 keeps them, hidden");

        // The text box right-click menu (Cut, Copy, Paste) is another layered window WPF makes itself; the window check on
        // 2026-12-01 right-clicked the main window's text box in the Windows 10 drawing and it came up unhidden. Same rule.
        bool wasCompositor = SeeThroughWindow.Compositor;
        try
        {
            bool stealth = true;
            SeeThroughWindow.Compositor = true;
            SeeThroughWindow.BlockTooltipsWhileHidden(() => stealth);
            static ContextMenuEventArgs Menu() => (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new object[] { new object(), true }, null)!;
            var blocked = Menu(); SeeThroughWindow.BlockMenu(new object(), blocked);
            Check(blocked.Handled, "on Windows 10 with stealth on, the text box right-click menu does not open");
            stealth = false;
            var open = Menu(); SeeThroughWindow.BlockMenu(new object(), open);
            Check(!open.Handled, "with stealth off it opens");
            SeeThroughWindow.Compositor = false; stealth = true;
            var win11 = Menu(); SeeThroughWindow.BlockMenu(new object(), win11);
            Check(!win11.Handled, "and Windows 11 keeps it, hidden");
        }
        finally { SeeThroughWindow.Compositor = wasCompositor; }

        string? folder = Environment.GetEnvironmentVariable("REPLYSIS_TEST_GLASS_SCREEN");
        if (!string.IsNullOrWhiteSpace(folder)) failed += ScreenCheck(folder, Check);

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "glass mode: all passed" : $"glass mode: {failed} FAILED");
        return failed;
    }

    private const int Left = 120, Top = 140, Gap = 340, W = 300, H = 200;
    private static readonly Color Backdrop = Color.FromRgb(0x2E, 0x8B, 0x57);
    private static readonly Color Glass = Color.FromArgb(0x99, 0x09, 0x0B, 0x12);   // the main window's glass, at its default

    private static int ScreenCheck(string folder, Action<bool, string> check)
    {
        int before = 0;
        void Count(bool ok, string label) { if (!ok) before++; check(ok, label); }
        Directory.CreateDirectory(folder);
        string? problem = null;
        var t = new Thread(() =>
        {
            try
            {
                var backdrop = new Window
                {
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false,
                    Topmost = true, Left = Left - 40, Top = Top - 40, Width = Gap + W + 80, Height = H + 80,
                    Background = new SolidColorBrush(Backdrop), WindowStartupLocation = WindowStartupLocation.Manual,
                };
                Window MakeGlass(double left, bool compositor)
                {
                    var w = new Window
                    {
                        WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                        ShowActivated = false, ShowInTaskbar = false, Topmost = true, ResizeMode = ResizeMode.NoResize,
                        Left = left, Top = Top, Width = W, Height = H, WindowStartupLocation = WindowStartupLocation.Manual,
                        Content = new Border
                        {
                            Margin = new Thickness(12), CornerRadius = new CornerRadius(26), Background = new SolidColorBrush(Glass),
                            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
                            Child = new TextBlock
                            {
                                Text = compositor ? "Windows 10 way" : "Windows 11 way (today)", Foreground = Brushes.White,
                                FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                            },
                        },
                    };
                    SeeThroughWindow.Prepare(w, compositor);
                    return w;
                }
                backdrop.Show();
                var layered = MakeGlass(Left, false);
                var compositor = MakeGlass(Left + Gap, true);
                layered.Show(); compositor.Show();
                Pump(700);
                double k = VisualTreeHelper.GetDpi(backdrop).DpiScaleX;
                int S(double v) => (int)Math.Round(v * k);

                var a = new WindowInteropHelper(layered).Handle;
                var b = new WindowInteropHelper(compositor).Handle;
                bool aLayered = (GetWindowLong(a, -20) & 0x80000) != 0, bLayered = (GetWindowLong(b, -20) & 0x80000) != 0;
                Count(aLayered && !bLayered, "the Windows 10 way is not a layered window (the kind Windows 10 refuses)");

                var shot = Capture(S(Left - 40), S(Top - 40), S(Gap + W + 80), S(H + 80));
                Save(shot, Path.Combine(folder, "glass-both-ways.png"));
                // Same spots in each window: a corner outside the rounded glass, the glass itself, and its edge line.
                foreach (var (x, y, what) in new[] { (3, 3, "outside the rounded corner"), (W / 2, 30, "the glass"), (W / 2, 12, "the glass edge") })
                {
                    Color pa = Pixel(shot, S(40 + x), S(40 + y)), pb = Pixel(shot, S(40 + Gap + x), S(40 + y));
                    Console.WriteLine($"      {what}: today {Hex(pa)}  Windows 10 way {Hex(pb)}");
                    Count(Close(pa, pb, 6), $"{what} looks the same both ways");
                }
                Color expect = Blend(Glass, Backdrop);
                Count(Close(Pixel(shot, S(40 + Gap + W / 2), S(40 + 30)), expect, 6), $"the Windows 10 way shows the backdrop through the glass ({Hex(expect)} expected)");
                Count(Close(Pixel(shot, S(40 + Gap + 3), S(40 + 3)), Backdrop, 4), "and nothing at all outside its rounded corners");
                Count(Close(Pixel(shot, S(40 + Gap - 4), S(40 + H / 2)), Backdrop, 4) && Close(Pixel(shot, S(40 + Gap + W + 4), S(40 + H / 2)), Backdrop, 4)
                      && Close(Pixel(shot, S(40 + Gap + W / 2), S(40 + H + 4)), Backdrop, 4), "and no frame or shadow around it");

                // Where hiding fails, a screen read fades the main window out (Opacity 0) instead; that has to work both ways.
                layered.Opacity = 0; compositor.Opacity = 0;
                Pump(400);
                var faded = Capture(S(Left - 40), S(Top - 40), S(Gap + W + 80), S(H + 80));
                Console.WriteLine($"      faded out: today {Hex(Pixel(faded, S(40 + W / 2), S(40 + 30)))}  Windows 10 way {Hex(Pixel(faded, S(40 + Gap + W / 2), S(40 + 30)))}");
                Count(Close(Pixel(faded, S(40 + W / 2), S(40 + 30)), Backdrop, 4), "fading the window out works today");
                Count(Close(Pixel(faded, S(40 + Gap + W / 2), S(40 + 30)), Backdrop, 4), "and the Windows 10 way");
                layered.Opacity = 1; compositor.Opacity = 1;
                Pump(300);

                bool hidA = SetWindowDisplayAffinity(a, 0x11), hidB = SetWindowDisplayAffinity(b, 0x11);
                Pump(400);
                var hidden = Capture(S(Left - 40), S(Top - 40), S(Gap + W + 80), S(H + 80));
                Save(hidden, Path.Combine(folder, "glass-hidden.png"));
                Count(hidB, "the Windows 10 way accepts hiding");
                Count(Close(Pixel(hidden, S(40 + Gap + W / 2), S(40 + 30)), Backdrop, 4) && Close(Pixel(hidden, S(40 + Gap + W / 2), S(40 + H / 2)), Backdrop, 4),
                    "and a capture then shows only the backdrop where it is");
                Console.WriteLine($"      today's way accepted hiding on this computer: {hidA}");
                layered.Close(); compositor.Close();

                // The menus (profile, saved resumes, mode) are Popups, each its own window: the same check for them.
                System.Windows.Controls.Primitives.Popup MakeMenu(double left, bool comp)
                {
                    var p = new System.Windows.Controls.Primitives.Popup
                    {
                        Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint, HorizontalOffset = left, VerticalOffset = Top,
                        AllowsTransparency = true, StaysOpen = true,
                        Child = new Border
                        {
                            Width = W, Height = H, Background = Brushes.Transparent,
                            Child = new Border
                            {
                                Margin = new Thickness(12), CornerRadius = new CornerRadius(26), Background = new SolidColorBrush(Glass),
                                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
                                Child = new TextBlock { Text = comp ? "Windows 10 way (menu)" : "Windows 11 way (menu)", Foreground = Brushes.White, FontSize = 16,
                                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                            },
                        },
                    };
                    SeeThroughWindow.PreparePopup(p, comp);
                    return p;
                }
                var menuToday = MakeMenu(Left, false);
                var menuNew = MakeMenu(Left + Gap, true);
                menuToday.IsOpen = true; menuNew.IsOpen = true;
                Pump(700);
                var menuHandle = (PresentationSource.FromVisual(menuNew.Child) as HwndSource)?.Handle ?? IntPtr.Zero;
                Count(menuHandle != IntPtr.Zero && (GetWindowLong(menuHandle, -20) & 0x80000) == 0, "a menu the Windows 10 way is not layered either");
                var menus = Capture(S(Left - 40), S(Top - 40), S(Gap + W + 80), S(H + 80));
                Save(menus, Path.Combine(folder, "glass-menus.png"));
                foreach (var (x, y, what) in new[] { (3, 3, "outside the menu's rounded corner"), (W / 2, 30, "the menu's glass"), (W / 2, 12, "the menu's edge") })
                {
                    Color pa = Pixel(menus, S(40 + x), S(40 + y)), pb = Pixel(menus, S(40 + Gap + x), S(40 + y));
                    Console.WriteLine($"      {what}: today {Hex(pa)}  Windows 10 way {Hex(pb)}");
                    Count(Close(pa, pb, 6), $"{what} looks the same both ways");
                }
                Count(menuHandle != IntPtr.Zero && SetWindowDisplayAffinity(menuHandle, 0x11), "a menu the Windows 10 way accepts hiding");
                menuToday.IsOpen = false; menuNew.IsOpen = false;

                // Tooltips: WPF makes their window itself, always layered, with or without a shadow. So on Windows 10 they
                // cannot be hidden and do not open while stealth is on (SeeThroughWindow.BlockTooltipsWhileHidden).
                bool allLayered = true;
                foreach (bool shadow in new[] { true, false })
                {
                    var tip = new ToolTip { Content = "tooltip", HasDropShadow = shadow, Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint,
                                            HorizontalOffset = Left, VerticalOffset = Top };
                    tip.IsOpen = true;
                    Pump(400);
                    IntPtr th = (PresentationSource.FromVisual(tip) as HwndSource)?.Handle ?? IntPtr.Zero;
                    allLayered &= th != IntPtr.Zero && (GetWindowLong(th, -20) & 0x80000) != 0;
                    tip.IsOpen = false;
                }
                Count(allLayered, "a tooltip is always a layered window, so Windows 10 has to go without them while hidden");

                // The app's own drop-down list (DarkComboBox in App.xaml), as it is in Settings and Setup.
                bool wasCompositor = SeeThroughWindow.Compositor;
                SeeThroughWindow.Compositor = true;
                try
                {
                    if (Application.Current == null)
                        Application.LoadComponent(new Uri("/InterviewCopilot;component/App.xaml", UriKind.Relative));
                    var combo = new ComboBox { Width = 200, ItemsSource = new[] { "Full time", "Contract", "Part time" }, SelectedIndex = 0 };
                    if (Application.Current?.TryFindResource("DarkComboBox") is Style dark) combo.Style = dark;
                    var host = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false,
                                            Topmost = true, Left = Left, Top = Top, Width = 240, Height = 60, Content = combo,
                                            WindowStartupLocation = WindowStartupLocation.Manual };
                    host.Show();
                    Pump(300);
                    combo.IsDropDownOpen = true;
                    Pump(500);
                    var list = combo.Template?.FindName("Popup", combo) as System.Windows.Controls.Primitives.Popup;
                    IntPtr lh = list?.Child != null ? (PresentationSource.FromVisual(list.Child) as HwndSource)?.Handle ?? IntPtr.Zero : IntPtr.Zero;
                    Count(lh != IntPtr.Zero && (GetWindowLong(lh, -20) & 0x80000) == 0, "the app's drop-down list, the Windows 10 way, is not layered");
                    Count(lh != IntPtr.Zero && SetWindowDisplayAffinity(lh, 0x11), "and accepts hiding");
                    combo.IsDropDownOpen = false;
                    host.Close();
                }
                finally { SeeThroughWindow.Compositor = wasCompositor; }
                backdrop.Close();
            }
            catch (Exception ex) { problem = ex.GetBaseException().Message; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(TimeSpan.FromSeconds(30));
        if (problem != null) Count(false, "glass screen check ran: " + problem);
        return before;
    }

    private static void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Thread.Sleep(15);
        }
    }

    private static Color Blend(Color over, Color under)
    {
        double a = over.A / 255.0;
        byte Mix(byte o, byte u) => (byte)Math.Round(o * a + u * (1 - a));
        return Color.FromRgb(Mix(over.R, under.R), Mix(over.G, under.G), Mix(over.B, under.B));
    }

    private static bool Close(Color x, Color y, int tolerance) =>
        Math.Abs(x.R - y.R) <= tolerance && Math.Abs(x.G - y.G) <= tolerance && Math.Abs(x.B - y.B) <= tolerance;

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Color Pixel(BitmapSource bmp, int x, int y)
    {
        var px = new byte[4];
        bmp.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        return Color.FromRgb(px[2], px[1], px[0]);
    }

    /// <summary>What a screen capture sees, so hidden windows are left out, as in a screen share.</summary>
    private static BitmapSource Capture(int x, int y, int w, int h)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, w, h);
        try
        {
            IntPtr old = SelectObject(mem, bmp);
            BitBlt(mem, 0, 0, w, h, screen, x, y, 0x00CC0020 | 0x40000000);   // SRCCOPY | CAPTUREBLT
            SelectObject(mem, old);
            var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            conv.Freeze();
            return conv;
        }
        finally { DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
    }

    private static void Save(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path);
        enc.Save(f);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
}
