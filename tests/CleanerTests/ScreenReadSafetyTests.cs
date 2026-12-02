using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// The screen read takes the right picture, at the right size, of the screen as it is now, and keeps what a follow-up
/// needs. Each check here is a bug found 2026-12-01 in a review of the screen read.
/// </summary>
internal static class ScreenReadSafetyTests
{
    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }

        // Size: from the pixels, never from what the capture before this one was.
        Check(ScreenAnalyzer.DownscaleFor(1920, 1080) == 1.0, "a 1080p screen (F9) is sent at full size, never shrunk to 768");
        Check(ScreenAnalyzer.DownscaleFor(1920, 1032) == 1.0, "and so is a maximised window, where a red Compile Error was once lost");
        Check(Math.Abs(ScreenAnalyzer.DownscaleFor(1280, 800) - 768.0 / 800) < 1e-9, "a window smaller than a screen keeps the 768 cap");
        Check(ScreenAnalyzer.DownscaleFor(900, 600) == 1.0, "a small selection is never enlarged or shrunk");
        double fourK = ScreenAnalyzer.DownscaleFor(3840, 2160);
        Check(fourK < 0.52 && fourK > 0.50, "a 4K screen is brought down to about 1100 pixels tall");

        // Fresh: the old id is not used while the newest view is still going up.
        Check(!ScreenShotRules.HeldIdsShowNewestCapture(newestCapture: 7, newestUploaded: 6),
            "while the newest view is still uploading, the held ids are not sent (they show the screen before)");
        Check(ScreenShotRules.HeldIdsShowNewestCapture(newestCapture: 7, newestUploaded: 7), "once it is up, they are");
        string main = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "MainWindow.xaml.cs"));
        int take = main.IndexOf("private List<string> TakePreparedShotIds()", StringComparison.Ordinal);
        int firstReturn = take < 0 ? -1 : main.IndexOf("ids.Add(", take, StringComparison.Ordinal);
        int gate = take < 0 ? -1 : main.IndexOf("HeldIdsShowNewestCapture", take, StringComparison.Ordinal);
        Check(take > 0 && gate > 0 && gate < firstReturn, "and the question path asks that before it hands out any id");

        // Follow-ups: the screen notes survive the room limit, the code is cut instead.
        string longAnswer = "APPROACH\nTwo pointers.\nSOLUTION\n```python\n" + string.Concat(Enumerable.Repeat("x = compute(x)\n", 400))
                          + "```\nSCREEN NOTES\nTop bar: Problems, Contest, Discuss. Language picker set to Python3.";
        string fitted = PromptBuilder.FitScreenContext(longAnswer, 3_200);
        Check(fitted.Length <= 3_250, "the screen kept for follow-ups stays within its room");
        Check(fitted.Contains("Top bar: Problems, Contest, Discuss."), "and the SCREEN NOTES are kept whole (they were cut off whenever code came first)");
        Check(fitted.StartsWith("APPROACH\nTwo pointers."), "with the start of the answer kept too");
        Check(PromptBuilder.FitScreenContext("short", 3_200) == "short", "a short one is left as it is");

        // The window does not wait on the screen text reader while it is busy reading.
        if (!ScreenOcr.IsAvailable)
        {
            Console.WriteLine("skip  no Windows text reader on this machine; the lock check is not run here");
        }
        else
        {
            var big = new RenderTargetBitmap(2400, 1600, 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new System.Windows.Rect(0, 0, 2400, 1600));
                var face = new Typeface("Consolas");
                for (int i = 0; i < 60; i++)
                    dc.DrawText(new FormattedText($"line {i} def solve(nums: List[int]) -> int: return sum(nums) * {i}",
                        System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, face, 18, Brushes.Black, 1.0),
                        new System.Windows.Point(20, 20 + i * 26));
            }
            big.Render(visual);
            big.Freeze();

            var reading = Task.Run(() => ScreenOcr.Read(big));
            Thread.Sleep(250);   // past the enlargement, so the reading is inside the recognizer and holds its lock
            var clock = Stopwatch.StartNew();
            bool available = ScreenOcr.IsAvailable;
            long waitedMs = clock.ElapsedMilliseconds;
            bool readingStillRunning = !reading.IsCompleted;
            reading.Wait(TimeSpan.FromSeconds(20));
            Console.WriteLine($"      asking for the reader during a reading took {waitedMs} ms (reading still running then: {readingStillRunning})");
            Check(available && waitedMs < 50, "asking whether the reader exists does not wait for a reading to finish");
        }

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "screen read safety: all passed" : $"screen read safety: {failed} FAILED");
        return failed;
    }
}
