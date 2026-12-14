using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// Settings showed "CABLE Output" while the app listened to the Intel mic the owner had chosen (2026-12-13): the list
/// was matched by a device number that changes between runs. Pressing Save there would have moved him to the cable.
/// </summary>
internal static class MicChoiceTests
{
    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }

        var items = new List<string>
        {
            "SteelSeries Sonar - Microphone", "Microphone (NVIDIA Broadcast)", "CABLE Output (VB-Audio Virtual",
            "Microphone Array (2- Intel® Sma",
            "SteelSeries Sonar - Microphone (SteelSeries Sonar Virtual Audio Device)", "Microphone (NVIDIA Broadcast)",
            "CABLE Output (VB-Audio Virtual Cable)", "Microphone Array (2- Intel® Smart Sound Technology for Digital Microphones)",
        };
        string intel = "Microphone Array (2- Intel® Smart Sound Technology for Digital Microphones)";
        Check(SettingsWindow.MicListPosition(items, intel) == 7, "the saved Intel mic is shown as the Intel mic, by name");
        Check(SettingsWindow.MicListPosition(items, "Microphone Array (2- Intel® Sma") == 7,
            "a short saved name finds the full entry");
        Check(SettingsWindow.MicListPosition(items, "") == -1, "nothing saved: falls back to the old way");
        Check(SettingsWindow.MicListPosition(items, "USB Headset") == -1, "a mic no longer plugged in is not guessed");
        return failed;
    }
}
