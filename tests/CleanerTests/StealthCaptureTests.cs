using System.Runtime.InteropServices;
using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// Reading the screen hides Replysis's own windows from that one capture, then undoes it. Two things went wrong (round 5,
/// 2026-11-07): on a computer where Windows refused full hiding, the undo cleared the black box, so the answers showed in a
/// screen share after every screen read until the guard put it back; and the undo could clear hiding that stealth needed.
/// Also: on two screens the screen holding Replysis was read instead of the window the user worked in.
/// </summary>
internal static class StealthCaptureTests
{
    private const uint None = 0x0, BlackBox = 0x1, Hidden = 0x11;

    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }

        Check(WindowStealth.PlanCloak(true, Hidden) == WindowStealth.CloakStart.AlreadyHidden,
            "a window already hidden by stealth is left as it is");
        Check(WindowStealth.PlanCloak(true, BlackBox) == WindowStealth.CloakStart.KeepBlackBox,
            "a black box window is never touched by a screen read, so the black box stays up");
        Check(WindowStealth.PlanCloak(true, None) == WindowStealth.CloakStart.TryHide,
            "a visible window is hidden for the capture");
        Check(WindowStealth.PlanCloak(false, Hidden) == WindowStealth.CloakStart.TryHide,
            "when Windows cannot say, the window is hidden for the capture");

        Check(WindowStealth.ShouldUndoCloak(hiddenByThisRead: true, stealthOnNow: false),
            "hiding put on by the read is taken off when stealth is off");
        Check(!WindowStealth.ShouldUndoCloak(hiddenByThisRead: true, stealthOnNow: true),
            "stealth turned on during the read keeps the window hidden");
        Check(!WindowStealth.ShouldUndoCloak(hiddenByThisRead: false, stealthOnNow: false),
            "a read that changed nothing undoes nothing (black box, refused, already hidden)");

        // Round 7 (2026-11-29): 8 customers reported "hiding refused" for SysHeader32 and SHELLDLL_DefView (err 87). Those are
        // the file dialog's column header and file list, child windows the dialog hook tried to hide one by one.
        Check(WindowStealth.CanBeHidden(topLevel: true, ownedByUs: true, 488, 440), "a top-level window of the app is hidden");
        Check(!WindowStealth.CanBeHidden(topLevel: false, ownedByUs: true, 488, 440), "a child window is not asked for (it goes with its dialog)");
        Check(!WindowStealth.CanBeHidden(topLevel: true, ownedByUs: false, 488, 440), "another app's window is not touched");
        Check(!WindowStealth.CanBeHidden(topLevel: true, ownedByUs: true, 302, 0), "a window with no area waits until it has one");

        IntPtr top = CreateWindowEx(0, "STATIC", "", 0x80000000, 0, 0, 200, 120, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        IntPtr child = CreateWindowEx(0, "STATIC", "", 0x40000000, 0, 0, 100, 60, top, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        IntPtr flat = CreateWindowEx(0, "STATIC", "", 0x80000000, 0, 0, 302, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        try
        {
            Check(top != IntPtr.Zero && child != IntPtr.Zero, "test windows made (never shown)");
            Check(!SetWindowDisplayAffinity(child, 0x11) && Marshal.GetLastWin32Error() == 87,
                "Windows itself refuses a child window with err 87 (the cause of the false reports)");
            Check(WindowStealth.IsHideable(top), "a real top-level window of the app counts as hideable");
            Check(!WindowStealth.IsHideable(child), "a real child window does not, so the dialog hook skips it");
            Check(!WindowStealth.IsHideable(flat), "a real window with no height does not");
        }
        finally
        {
            if (top != IntPtr.Zero) DestroyWindow(top);
            if (flat != IntPtr.Zero) DestroyWindow(flat);
        }

        // One report per kind of window: a laptop that refused the main window sent the same report three times in a run.
        Check(WindowStealth.ReportKey("MainWindow, layered, 1395x840", 8) == WindowStealth.ReportKey("MainWindow, layered, 1200x700", 8),
            "the same window at another size is the same report");
        Check(WindowStealth.ReportKey("MainWindow, layered, 1395x840", 8) != WindowStealth.ReportKey("a popup, layered, 300x200", 8),
            "a different window is a new report");
        Check(WindowStealth.ReportKey("MainWindow, layered, 1395x840", 8) != WindowStealth.ReportKey("MainWindow, layered, 1395x840", 5),
            "a different error is a new report");
        Check(WindowStealth.ReportKey("unknown", 8) == "unknown (err 8)", "a window that could not be described still has a key");

        string probe = WindowStealth.ProbeHiding();
        Console.WriteLine("      probe on this computer: " + probe);
        Check(probe.StartsWith("test windows: plain ") && probe.Contains("; remote session "), "the probe always says what it found");
        if (Environment.OSVersion.Version.Build >= 22000)
            Check(probe.StartsWith("test windows: plain hidden, layered hidden, child refused (err 87)"),
                "on Windows 11 both test windows hide and the child is refused, as Windows documents");

        IntPtr work = new(101), ours = new(202);
        Check(ScreenAnalyzer.ChooseMonitorWindow(ours, frontIsOurs: true, work, lastExternalAlive: true) == work,
            "with Replysis in front, the screen of the last work window is read");
        Check(ScreenAnalyzer.ChooseMonitorWindow(work, frontIsOurs: false, new IntPtr(303), lastExternalAlive: true) == work,
            "with another app in front, its own screen is read");
        Check(ScreenAnalyzer.ChooseMonitorWindow(ours, frontIsOurs: true, work, lastExternalAlive: false) == ours,
            "a closed work window falls back to the window in front");
        Check(ScreenAnalyzer.ChooseMonitorWindow(IntPtr.Zero, frontIsOurs: false, work, lastExternalAlive: true) == work,
            "nothing in front uses the last work window");

        return failed;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string name, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
}
