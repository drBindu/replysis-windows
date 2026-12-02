using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// A window hidden from screen share is not in the share, but the mouse pointer is. Over a Replysis button the pointer
/// turned into a hand, so the interviewer saw a hand floating over empty desktop and could tell something was there (owner,
/// 2026-12-01, testing 1.0.55 on the second laptop). While hidden, the pointer must stay the plain arrow over every window.
///
/// The live part shows a small window with a hand-pointer button right where the mouse already is (the mouse is never
/// moved) and reads the pointer Windows actually draws.
/// </summary>
internal static class StealthPointerTests
{
    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }

        string? problem = null;
        Cursor? whileHidden = null, afterShown = Cursors.Wait;
        string live = "not run";
        bool liveHand = false, liveArrow = false;
        var thread = new Thread(() =>
        {
            try
            {
                WindowStealth.KeepPointerPlain(true);
                whileHidden = Mouse.OverrideCursor;

                // The live check: a hand button under the pointer, hidden.
                if (GetCursorPos(out POINT p))
                {
                    var w = new Window
                    {
                        WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false,
                        Topmost = true, Width = 120, Height = 80, WindowStartupLocation = WindowStartupLocation.Manual,
                        Content = new Button { Content = "Go", Cursor = Cursors.Hand },
                    };
                    w.Show();
                    // Placed in screen pixels around the pointer, whatever the display scaling (keep size, no activation).
                    SetWindowPos(new System.Windows.Interop.WindowInteropHelper(w).Handle, new IntPtr(-1), p.X - 60, p.Y - 40, 0, 0, 0x0001 | 0x0010);
                    Pump(TimeSpan.FromMilliseconds(400));
                    Mouse.Synchronize();
                    Mouse.UpdateCursor();
                    Pump(TimeSpan.FromMilliseconds(200));
                    IntPtr under = WindowFromPoint(p);
                    IntPtr ours = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                    var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
                    if (under != ours) live = "skipped: another window is under the pointer";
                    else if (!GetCursorInfo(ref info) || (info.flags & 1) == 0) live = "skipped: no pointer showing";
                    else
                    {
                        liveHand = info.hCursor == LoadCursor(IntPtr.Zero, 32649);    // IDC_HAND
                        liveArrow = info.hCursor == LoadCursor(IntPtr.Zero, 32512);   // IDC_ARROW
                        live = liveArrow ? "arrow" : liveHand ? "hand" : "other";
                    }
                    w.Close();
                }

                WindowStealth.KeepPointerPlain(false);
                afterShown = Mouse.OverrideCursor;
            }
            catch (Exception ex) { problem = ex.GetBaseException().Message; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(20));

        Check(problem == null, "the pointer check ran" + (problem == null ? "" : $" ({problem})"));
        Check(whileHidden == Cursors.Arrow, "while Replysis is hidden, every window keeps the plain arrow (no hand, no text bar)");
        Check(afterShown == null, "when hiding is off, buttons show the hand again");
        Console.WriteLine("      pointer over a hidden hand button: " + live);
        // "other" is Windows' own busy pointer while a program is starting (the first run after a build shows it), which
        // says nothing about the button. The tell this guards against is the hand.
        if (live is "arrow" or "hand")
            Check(liveArrow && !liveHand, "Windows draws the arrow over a hidden button, so a screen share shows nothing there");

        string guard = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "WindowStealth.cs"));
        int sweep = guard.IndexOf("private static void SweepAll()", StringComparison.Ordinal);
        Check(sweep > 0 && guard.IndexOf("KeepPointerPlain(", sweep, StringComparison.Ordinal) > sweep,
            "the once a second guard keeps the pointer plain, so turning hiding on or off reaches it");

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "stealth pointer: all passed" : $"stealth pointer: {failed} FAILED");
        return failed;
    }

    private static void Pump(TimeSpan time)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = time };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct CURSORINFO { public int cbSize; public int flags; public IntPtr hCursor; public POINT pt; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr instance, int name);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
