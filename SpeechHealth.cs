using System;
using System.Runtime.CompilerServices;

// The test project calls the shipping decision directly. Granting it access is
// preferable to widening these types to public: the alternative is a test that
// re-implements the rule and then agrees with itself, which is the failure the
// old string-presence test demonstrated for a fortnight.
[assembly: InternalsVisibleTo("CleanerTests")]
[assembly: InternalsVisibleTo("StealthCheck")]

namespace InterviewCopilot
{
    // Sustained loud audio, not a speech classifier. Isolated taps must not
    // restart a healthy recognizer. Reset per engine process.
    internal sealed class SustainedAudioEvidence
    {
        // A loud piece counts only when the one before it came within this gap: a voice runs on for several 100 ms
        // pieces in a row, a tap or a click on the desk is one piece, sometimes two. Taps near the laptop microphone
        // (loud peaks, room level around 600) were counted as speech, the app decided speech had stopped working,
        // and restarted it at the very moment the next question began, losing its first words (1.0.58 test,
        // 2026-12-14: "What is polymorphism?" arrived as "morphism?").
        internal static readonly TimeSpan RunGap = TimeSpan.FromMilliseconds(200);

        private readonly System.Collections.Generic.Queue<DateTime> samples = new();
        private DateTime previous = DateTime.MinValue;

        internal bool Observe(DateTime now, int amplitude)
        {
            while (samples.Count > 0 && now - samples.Peek() > TimeSpan.FromSeconds(3))
                samples.Dequeue();
            bool inRun = previous != DateTime.MinValue && now >= previous && now - previous <= RunGap;
            previous = now;
            if (inRun && SpeechHealth.IsConfidentSpeechAmplitude(amplitude)) samples.Enqueue(now);
            return samples.Count >= 10 && now - samples.Peek() >= TimeSpan.FromSeconds(1);
        }
    }

    // A much shorter signal than the deafness detector: two microphone peaks
    // separated in time suggest sound is currently reaching the recognizer.
    // It is only used to briefly defer an Auto submission, never to label the
    // sound as speech or to trigger an answer by itself.
    internal sealed class RecentMicActivityEvidence
    {
        private DateTime previousPeak = DateTime.MinValue;

        internal bool Observe(DateTime now, int amplitude)
        {
            if (amplitude < 1500) return false;   // voice, not room hum (a fan peaked at 630, 2026-10-22)
            bool sustained = previousPeak != DateTime.MinValue &&
                now - previousPeak >= TimeSpan.FromMilliseconds(70) &&
                now - previousPeak <= TimeSpan.FromMilliseconds(400);
            previousPeak = now;
            return sustained;
        }
    }

    /// <summary>
    /// Whether the speech engine has gone deaf while still reporting itself
    /// healthy.
    ///
    /// The decision lives here, apart from the window that acts on it, for one
    /// reason: it can be tested. It used to be a private method on MainWindow
    /// reading five instance fields, which meant the only way to see it work
    /// was to run a real interview and hope the engine broke — so nobody had
    /// ever watched it fire, and a safety net nobody has seen catch anything is
    /// a belief rather than a net. Three separate audio-reader bugs produced
    /// exactly the failure this exists to catch, and every one of them was
    /// found by a person noticing an empty transcript.
    ///
    /// Pure and static, so a test calls the shipping decision rather than a
    /// second copy of the rule written to match it.
    /// </summary>
    internal static class SpeechHealth
    {
        /// <summary>
        /// How long speech may arrive with nothing coming back before this is a
        /// fault rather than a pause. Speechmatics runs about 0.7s behind live
        /// speech, so anything under a few seconds is ordinary; twelve seconds
        /// of continuous speech returning nothing is not.
        ///
        /// THE THRESHOLD IS THE CONTRACT; THE POLL INTERVAL IS NOT.
        ///
        /// This is consulted from ListeningMeterTick, which runs every 5
        /// seconds, and the session clock starts when listening starts — so the
        /// ticks land at 5, 10, 15. Twelve is not one of them. The warning
        /// therefore appears at 15s, quantised upward, and 12 is a threshold
        /// nobody will ever observe directly.
        ///
        /// Stated because the Mac session measured exactly 15.000s against its
        /// own 12s threshold and a 5s meter, and two platforms reporting
        /// different numbers for identical logic would otherwise look like a
        /// bug in one of them. The honest statement of the behaviour is
        /// "warns between the threshold and the threshold plus one poll
        /// interval". If either platform changes its poll, the observed number
        /// moves, and that should read as a documented consequence rather than
        /// a mystery.
        /// </summary>
        internal static readonly TimeSpan DeafnessThreshold = TimeSpan.FromSeconds(12);

        /// <summary>
        /// How often <see cref="ShouldWarn"/> is actually consulted. Not used
        /// by the decision — recorded here so the observed latency above can be
        /// derived from the source rather than from a comment that drifts.
        /// </summary>
        internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

        /// <summary>How recently speech must have arrived to count as "now".</summary>
        internal static readonly TimeSpan SpeechIsCurrent = TimeSpan.FromSeconds(3);

        /// <summary>How often the warning may be repeated.</summary>
        internal static readonly TimeSpan WarningInterval = TimeSpan.FromSeconds(60);

        // The engine logs MIC SIGNAL DETECTED from 400 upward for diagnostics,
        // but keyboard taps and laptop vibration commonly reach that level.
        // They are not evidence that a recognizer is deaf. Real speech peaks on
        // the supported microphones are normally several thousand or more.
        internal const int ConfidentSpeechAmplitude = 2500;

        internal static bool IsConfidentSpeechAmplitude(int amplitude) =>
            amplitude >= ConfidentSpeechAmplitude;

        /// <summary>
        /// How long the engine may sit connecting before that stops being
        /// progress and starts being a fault.
        ///
        /// A healthy connection completes in a few seconds. Twenty-five is
        /// generous for a slow network and still short enough that somebody
        /// standing in front of the machine gets an answer rather than a
        /// spinner.
        /// </summary>
        internal static readonly TimeSpan ConnectPatience = TimeSpan.FromSeconds(25);

        // Restarting speech kills whatever is being said at that moment. When the computer's sound has just started,
        // that is most likely the interviewer's next question, and a working engine shows its words within a second.
        // So the restart waits one more check (5 s) instead, once at most per 20 s, so an engine that really has
        // stopped is still restarted a few seconds later.
        internal static readonly TimeSpan NewSoundGrace = TimeSpan.FromSeconds(2);
        internal static readonly TimeSpan HoldAtMostOncePer = TimeSpan.FromSeconds(20);

        internal static bool HoldRestartForNewSound(DateTime now, DateTime lastComputerSoundUtc, DateTime lastHoldUtc) =>
            lastComputerSoundUtc != DateTime.MinValue && now >= lastComputerSoundUtc
            && now - lastComputerSoundUtc < NewSoundGrace
            && (lastHoldUtc == DateTime.MinValue || now - lastHoldUtc >= HoldAtMostOncePer);

        /// <summary>
        /// Whether "CONNECTING" has stopped meaning anything.
        ///
        /// The mic pill said CONNECTING from a bare <c>else if (!engineOnline)</c>
        /// with no timeout, so an engine that started but never reached the
        /// speech service showed the same thing at four seconds and at four
        /// minutes. Someone tried the app on a shop-floor machine whose network
        /// blocked the websocket, stood watching a pill that said it was
        /// connecting, and had no way to learn it never would.
        ///
        /// This is the third state in this file that looked like health and was
        /// not: an engine hearing and returning nothing, a flush that sent
        /// nothing, and now a connection that is not being attempted any more
        /// than it was a minute ago. The pattern is a state whose display is
        /// indistinguishable from its own failure.
        /// </summary>
        /// <summary>
        /// How many times, within how long, the connection must have dropped after being up before the
        /// app says "your connection keeps dropping" instead of a vague wait. One drop is a hiccup.
        /// </summary>
        // Three, not two: false drops (room hum, the app's own screenshot upload) made two in a few minutes on healthy lines,
        // and "your connection keeps dropping" frightened a paying customer (2026-10-22). Real instability repeats.
        internal const int DropsThatMeanUnstable = 3;
        internal static readonly TimeSpan DropWindow = TimeSpan.FromMinutes(4);

        /// <summary>
        /// The engine's own line saying the speech provider refused it (no credit, forbidden, too many requests) or failed
        /// (5xx). A 401 is not here: that is an expired token, and the app renews it.
        /// </summary>
        internal static bool IsProviderFaultLine(string line)
        {
            const string http = ">>> [DEEPGRAM] HTTP ";
            const string refused = ">>> [DEEPGRAM] Refused with ";
            int at = line.IndexOf(refused, StringComparison.Ordinal);
            if (at >= 0)
                return string.CompareOrdinal(line, at + refused.Length, "401", 0, 3) != 0;
            at = line.IndexOf(http, StringComparison.Ordinal);
            return at >= 0 && at + http.Length < line.Length && line[at + http.Length] == '5';
        }

        internal static bool ConnectionKeepsDropping(System.Collections.Generic.IReadOnlyList<DateTime> dropsUtc, DateTime now)
        {
            int recent = 0;
            foreach (DateTime d in dropsUtc)
                if (now - d >= TimeSpan.Zero && now - d <= DropWindow) recent++;
            return recent >= DropsThatMeanUnstable;
        }

        /// <summary>
        /// How long the speech connection may be down before the person is told anything. The engine now replaces a dead
        /// connection in a quarter of a second, on a line that drops several times a minute; a warning that flashed for a
        /// quarter of a second each time was noise, and read as the app being unwell when it was recovering.
        /// </summary>
        internal static readonly TimeSpan BlipPatience = TimeSpan.FromMilliseconds(1500);

        /// <summary>
        /// True while the connection has only just dropped, so it is too early to say anything. Never true for an engine that
        /// has not been online yet (nothing is known about when it went down).
        /// </summary>
        internal static bool IsJustABlip(DateTime now, DateTime offlineSinceUtc) =>
            offlineSinceUtc != DateTime.MinValue && now >= offlineSinceUtc && now - offlineSinceUtc < BlipPatience;

        internal static bool ConnectionStalled(bool engineOnline, DateTime now, DateTime engineStartedUtc)
        {
            if (engineOnline) return false;
            if (engineStartedUtc == DateTime.MinValue) return false;
            return now - engineStartedUtc > ConnectPatience;
        }

        /// <param name="engineOnline">An offline engine already says so itself.</param>
        /// <param name="lastSpeechUtc">When the microphone last heard speech.</param>
        /// <param name="lastWordsUtc">When words last came back. MinValue if never.</param>
        /// <param name="listeningSinceUtc">When this listening session began.</param>
        /// <param name="lastWarningUtc">When this warning was last given.</param>
        /// <param name="silentSeconds">How long it has been hearing and returning nothing.</param>
        internal static bool ShouldWarn(
            bool engineOnline,
            DateTime now,
            DateTime lastSpeechUtc,
            DateTime lastWordsUtc,
            DateTime listeningSinceUtc,
            DateTime lastWarningUtc,
            out int silentSeconds)
        {
            silentSeconds = 0;

            if (!engineOnline) return false;

            // Speech has to be arriving right now. Without this, a quiet room
            // would look identical to a broken transcriber.
            if (lastSpeechUtc == DateTime.MinValue) return false;
            if (now - lastSpeechUtc > SpeechIsCurrent) return false;

            // Words at any point recently mean it is working.
            if (lastWordsUtc != DateTime.MinValue &&
                now - lastWordsUtc < DeafnessThreshold) return false;

            // And it must have been going on a while. A session that has only
            // just started has not had time to return anything yet.
            DateTime since = lastWordsUtc == DateTime.MinValue ? listeningSinceUtc : lastWordsUtc;
            if (since == DateTime.MinValue || now - since < DeafnessThreshold) return false;

            // Said once a minute at most. Repeating it every tick would bury
            // the answer under the warning about the answer.
            if (now - lastWarningUtc < WarningInterval) return false;

            silentSeconds = (int)(now - since).TotalSeconds;
            return true;
        }
    }
}
