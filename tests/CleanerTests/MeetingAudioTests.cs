using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// The interviewer's voice is captured on the output device the meeting app plays on, not only on Windows' default.
/// Proved 2026-11-29: questions played on the laptop speakers while the default was another device were not heard.
/// </summary>
internal static class MeetingAudioTests
{
    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }
        MeetingAudio.RenderDevice D(string id, bool def, bool meeting, float peak = 0) => new(id, id, def, meeting, peak);

        Check(MeetingAudio.ChooseLoopback("speakers", new[] { D("speakers", true, false), D("headset", false, false) }) == null,
            "no meeting playing anywhere: the Windows default, as before");
        Check(MeetingAudio.ChooseLoopback("speakers", new[] { D("speakers", true, false), D("headset", false, true) }) == "headset",
            "Zoom set to a headset while the default is the speakers: the headset");
        Check(MeetingAudio.ChooseLoopback("speakers", new[] { D("speakers", true, true), D("headset", false, true, 0.9f) }) == "speakers",
            "the meeting plays on the default too: stays on the default");
        Check(MeetingAudio.ChooseLoopback("headset", new[] { D("speakers", true, true, 0.9f), D("headset", false, true) }) == "headset",
            "already on a device the meeting plays on: no hopping");
        Check(MeetingAudio.ChooseLoopback("speakers", new[] { D("speakers", true, false), D("a", false, true, 0.1f), D("b", false, true, 0.6f) }) == "b",
            "two other devices: the one the voice is on now");

        // Independent review: Zoom on a headset while a browser plays anything on the default speakers.
        Check(MeetingAudio.ChooseLoopback("speakers", new[] {
                new MeetingAudio.RenderDevice("speakers", "speakers", true, true, 0.8f, AppActive: false),
                new MeetingAudio.RenderDevice("headset", "headset", false, true, 0.1f, AppActive: true) }) == "headset",
            "a meeting app outranks a browser playing on the default");
        Check(MeetingAudio.ChooseLoopback("speakers", new[] {
                new MeetingAudio.RenderDevice("speakers", "speakers", true, false, 0, false),
                new MeetingAudio.RenderDevice("headset", "headset", false, true, 0.3f, AppActive: false) }) == "headset",
            "with no meeting app, a browser meeting (Google Meet) on a headset is still followed");

        foreach (string app in new[] { "Zoom", "ms-teams", "Teams", "chrome", "msedge", "firefox", "webex", "slack", "discord" })
            Check(MeetingAudio.IsMeetingProcess(app), $"{app} counts as a meeting app");
        foreach (string app in new[] { "spotify", "vlc", "explorer", "", "InterviewCopilot" })
            Check(!MeetingAudio.IsMeetingProcess(app), $"\"{app}\" does not");

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "meeting audio: all passed" : $"meeting audio: {failed} FAILED");
        return failed;
    }
}
