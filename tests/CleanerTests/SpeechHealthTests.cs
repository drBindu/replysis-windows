using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// Watches the deafness detector fire, and watches it stay quiet.
///
/// The engine can fail in a way that looks exactly like success: still
/// connected, still reporting online, microphone level still moving, and no
/// words ever coming back. Three separate audio-reader bugs produced precisely
/// that shape, and a person noticed the empty transcript every time.
///
/// This is the net for that, and until now nobody had seen it catch anything.
/// A safety net nobody has watched work is a belief. These call the shipping
/// decision, so what passes here is what runs.
/// </summary>
internal static class SpeechHealthTests
{
    private static readonly DateTime T0 = new(2026, 8, 25, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Never = DateTime.MinValue;

    private static bool Warn(
        DateTime now, DateTime speech, DateTime words,
        DateTime since, DateTime warned, out int secs) =>
        SpeechHealth.ShouldWarn(true, now, speech, words, since, warned, out secs);

    internal static int Run()
    {
        int failed = 0;

        void Case(string label, bool got, bool want, string why)
        {
            bool ok = got == want;
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) { failed++; Console.WriteLine($"        expected {want}: {why}"); }
        }

        var taps = new SustainedAudioEvidence();
        bool tapTriggered = false;
        for (int i = 0; i < 60; i++)
            tapTriggered |= taps.Observe(T0.AddSeconds(i), 8000);
        Case("isolated loud taps do not establish sustained audio", tapTriggered, false, "peak alone is insufficient");
        var sustained = new SustainedAudioEvidence();
        bool sustainedTriggered = false;
        for (int i = 0; i < 20; i++)
            sustainedTriggered |= sustained.Observe(T0.AddMilliseconds(i * 100), 4000);
        Case("sustained loud audio establishes recovery evidence", sustainedTriggered, true, "repeated audio is present");
        Case("old evidence expires after silence", sustained.Observe(T0.AddSeconds(10), 100), false, "no stale restart evidence");

        // The 1.0.58 test (2026-12-14): taps near the laptop microphone, as the engine reported them (seconds after
        // 12:15:25, amplitude). Loud, but one or two 100 ms pieces at a time. Counted as speech, they restarted the
        // engine just as "What is polymorphism?" began, and only "morphism?" came through.
        var tapRun = new SustainedAudioEvidence();
        bool tapRunTriggered = false;
        (double s, int a)[] taps1058 =
        {
            (0.142, 7464), (1.242, 7630), (1.342, 1786), (1.642, 5711), (1.742, 6364), (2.442, 4271), (2.542, 2456),
            (2.642, 4503), (2.742, 8231), (2.842, 1813), (3.342, 4053), (3.442, 2784), (4.342, 10558), (4.444, 12958),
            (4.544, 5684), (4.644, 2212), (4.744, 1636), (4.844, 1577),
        };
        foreach (var (sec, amp) in taps1058) tapRunTriggered |= tapRun.Observe(T0.AddSeconds(sec), amp);
        Case("taps near the microphone (1.0.58 test) are not speech", tapRunTriggered, false, "lone loud pieces, not a voice");

        // A voice: loud pieces back to back with the odd quieter one between words.
        var voice = new SustainedAudioEvidence();
        bool voiceTriggered = false;
        for (int i = 0; i < 30; i++)
            voiceTriggered |= voice.Observe(T0.AddMilliseconds(i * 100), i % 5 == 4 ? 1700 : 4500);
        Case("a voice with gaps between words is speech", voiceTriggered, true, "runs of loud pieces");

        // Lines read in a burst arrive with the same timestamp; still a run.
        var burst = new SustainedAudioEvidence();
        bool burstTriggered = false;
        for (int i = 0; i < 20; i++)
            burstTriggered |= burst.Observe(T0.AddMilliseconds((i / 4) * 400), 5000);
        Case("a voice read in bursts is still speech", burstTriggered, true, "same-time lines are back to back");

        // ── A restart waits when the computer's sound has just started ─────────
        Case("holds: computer sound 0.1 s ago, no hold yet",
            SpeechHealth.HoldRestartForNewSound(T0.AddMilliseconds(100), T0, Never), true, "the next question has begun");
        Case("no hold: computer sound 3 s ago",
            SpeechHealth.HoldRestartForNewSound(T0.AddSeconds(3), T0, Never), false, "words would be back by now");
        Case("no hold: never any computer sound",
            SpeechHealth.HoldRestartForNewSound(T0, Never, Never), false, "nothing to protect");
        Case("no second hold within 20 s",
            SpeechHealth.HoldRestartForNewSound(T0.AddSeconds(10), T0.AddSeconds(9.5), T0.AddSeconds(5)), false, "a dead engine is still restarted");
        Case("holds again after 20 s",
            SpeechHealth.HoldRestartForNewSound(T0.AddSeconds(30), T0.AddSeconds(29.5), T0.AddSeconds(5)), true, "a fresh question");

        // ── A quick reconnect is not announced ───────────────────────────────
        Case("a drop 0.2 s ago is only a blip", SpeechHealth.IsJustABlip(T0.AddMilliseconds(200), T0), true, "replaced already");
        Case("a drop 1.4 s ago is still a blip", SpeechHealth.IsJustABlip(T0.AddMilliseconds(1400), T0), true, "inside the allowance");
        Case("a drop 1.6 s ago is announced", SpeechHealth.IsJustABlip(T0.AddMilliseconds(1600), T0), false, "it is lasting");
        Case("an engine never online is never a blip", SpeechHealth.IsJustABlip(T0, DateTime.MinValue), false, "nothing known");

        // ── It fires ──────────────────────────────────────────────────────────
        // Speech arriving now, nothing ever returned, listening for 20s.
        // This is the exact shape a broken FIFO reader produces.
        Case("fires: speech now, nothing ever returned, 20s in",
            Warn(T0.AddSeconds(20), T0.AddSeconds(19), Never, T0, Never, out int s1),
            true, "the failure it exists to catch");
        Console.WriteLine($"        reported {s1}s silent");
        if (s1 != 20) { failed++; Console.WriteLine("FAIL  silent seconds should be 20"); }

        // Words came back once, then stopped, while speech kept arriving.
        Case("fires: words stopped 15s ago, speech still arriving",
            Warn(T0.AddSeconds(30), T0.AddSeconds(29), T0.AddSeconds(15), T0, Never, out _),
            true, "transcription stopped mid-session");

        // Fires exactly at the threshold boundary, not a tick later.
        Case("fires: at 12s exactly",
            Warn(T0.AddSeconds(12), T0.AddSeconds(11), Never, T0, Never, out _),
            true, "12s is the threshold, not 12s+1");

        // The threshold is the contract; the poll interval is not. This is
        // consulted every 5s from the listening meter, so the ticks land at
        // 5, 10, 15 and a user observes 15s, never 12. Asserted so that
        // changing either number breaks a test rather than quietly moving a
        // figure the two platforms compare against each other.
        Case("quiet at the 10s tick, fires at the 15s tick",
            Warn(T0.AddSeconds(10), T0.AddSeconds(9), Never, T0, Never, out _),
            false, "10s < 12s threshold - the tick before is still silent");
        Case("observed latency is one poll past the threshold",
            Warn(T0.AddSeconds(15), T0.AddSeconds(14), Never, T0, Never, out int s15),
            true, "15s is the first tick past 12s");
        if (SpeechHealth.PollInterval != TimeSpan.FromSeconds(5))
        {
            failed++;
            Console.WriteLine("FAIL  poll interval changed; the observed-latency note is now wrong");
        }
        Console.WriteLine($"        threshold {SpeechHealth.DeafnessThreshold.TotalSeconds}s, "
                        + $"poll {SpeechHealth.PollInterval.TotalSeconds}s, observed {s15}s");

        // ── It stays quiet ────────────────────────────────────────────────────
        Case("quiet: engine offline",
            SpeechHealth.ShouldWarn(false, T0.AddSeconds(20), T0.AddSeconds(19), Never, T0, Never, out _),
            false, "an offline engine already says so itself");

        Case("quiet: keyboard and fan noise are not speech",
            SpeechHealth.IsConfidentSpeechAmplitude(1800),
            false, "weak laptop noise must not restart a healthy recognizer");

        Case("voice peaks count as speech",
            SpeechHealth.IsConfidentSpeechAmplitude(8000),
            true, "real spoken audio must still detect a deaf recognizer");

        Case("quiet: a silent room",
            Warn(T0.AddSeconds(20), Never, Never, T0, Never, out _),
            false, "no speech has ever arrived - this is the false positive that would matter most");

        Case("quiet: speech stopped 5s ago",
            Warn(T0.AddSeconds(25), T0.AddSeconds(20), Never, T0, Never, out _),
            false, "they stopped talking; nothing is wrong");

        Case("quiet: words came back 2s ago",
            Warn(T0.AddSeconds(30), T0.AddSeconds(29), T0.AddSeconds(28), T0, Never, out _),
            false, "it is plainly working");

        Case("quiet: session only 5s old",
            Warn(T0.AddSeconds(5), T0.AddSeconds(4), Never, T0, Never, out _),
            false, "no time to return anything yet");

        Case("quiet: warned 30s ago",
            Warn(T0.AddSeconds(60), T0.AddSeconds(59), Never, T0, T0.AddSeconds(30), out _),
            false, "once a minute at most");

        Case("fires again: warned 61s ago",
            Warn(T0.AddSeconds(120), T0.AddSeconds(119), Never, T0, T0.AddSeconds(59), out _),
            true, "the minute has passed and it is still broken");

        Case("quiet: listening start unknown",
            Warn(T0.AddSeconds(20), T0.AddSeconds(19), Never, Never, Never, out _),
            false, "nothing to measure against");

        // ── Connecting has to stop meaning connecting ─────────────────────────
        // The mic pill said CONNECTING from a bare !engineOnline with no time
        // limit, so a blocked network looked the same at four seconds and four
        // minutes. Someone watched it on a shop machine and had no way to learn
        // it never would connect.
        Console.WriteLine();
        Case("connecting: 5s in, still plausible",
            SpeechHealth.ConnectionStalled(false, T0.AddSeconds(5), T0),
            false, "a normal connection takes a few seconds");

        Case("connecting: 24s in, still within patience",
            SpeechHealth.ConnectionStalled(false, T0.AddSeconds(24), T0),
            false, "slow networks exist");

        Case("stalled: 26s in, say so",
            SpeechHealth.ConnectionStalled(false, T0.AddSeconds(26), T0),
            true, "this is the shop-floor case - it is never going to connect");

        Case("stalled: 4 minutes in",
            SpeechHealth.ConnectionStalled(false, T0.AddMinutes(4), T0),
            true, "the state that used to be indistinguishable from 4 seconds");

        Case("quiet: engine is online",
            SpeechHealth.ConnectionStalled(true, T0.AddMinutes(4), T0),
            false, "connected, however long it took");

        Case("quiet: engine never started",
            SpeechHealth.ConnectionStalled(false, T0.AddMinutes(4), Never),
            false, "nothing to measure against - a different fault, said elsewhere");

        return failed;
    }
}
