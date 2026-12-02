using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// The product is the speed (owner, 2026-09-29: "we made the app for instant response").
/// Recorded questions played into the real app showed Auto sitting 1.1 to 2.6 seconds after
/// the speech service had already said the speaker stopped, and words arriving in phrases
/// instead of typing in. These fail if either creeps back.
/// </summary>
internal static class InstantResponseTests
{
    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }

        // ── Asking early (2026-11-29) ───────────────────────────────────────────────
        // The request goes out at the first end signal and is used only if the question then sent is byte for byte
        // the same. That needs the prompt to come out identical when built twice for the same question.
        string facts = "Java 17, Spring Boot, Kafka. Backend engineer at a payments company.";
        string b1 = System.Text.Json.JsonSerializer.Serialize(PromptBuilder.BuildMessages(facts, "What is Kafka?", true));
        string b2 = System.Text.Json.JsonSerializer.Serialize(PromptBuilder.BuildMessages(facts, "What is Kafka?", true));
        Check(b1 == b2, "the same question builds the same request twice, so an early request can be matched exactly");
        string b3 = System.Text.Json.JsonSerializer.Serialize(PromptBuilder.BuildMessages(facts, "What is Kafka? And Spark?", true));
        Check(b1 != b3, "a question that grew builds a different request, so the early one is not used");
        Check(AutoTurnRules.ShouldAskEarly(true, false, true, AutoTurnRules.SpeechFinalConfirmMs, true),
            "a plainly finished question on the quick path is asked early");
        Check(!AutoTurnRules.ShouldAskEarly(true, true, true, AutoTurnRules.SpeechFinalConfirmMs, true),
            "a continuation is not: what it merges into is decided only when it is sent");
        Check(!AutoTurnRules.ShouldAskEarly(true, false, false, AutoTurnRules.SpeechFinalConfirmMs, true),
            "nor without the speech service's end signal");
        Check(!AutoTurnRules.ShouldAskEarly(true, false, true, AutoTurnRules.SpeechFinalConfirmAfterTailMs, true),
            "nor when the wait is long, where an early answer could be fully written, and charged, before it is confirmed");
        Check(!AutoTurnRules.ShouldAskEarly(false, false, true, AutoTurnRules.SpeechFinalConfirmMs, true),
            "nor for a question that is not plainly finished");
        Check(!AutoTurnRules.ShouldAskEarly(true, false, true, AutoTurnRules.SpeechFinalConfirmMs, false),
            "nor once the wait is over: it is being sent the normal way");

        // Overnight round 5: asked as soon as a plainly finished question settles, before the end signal.
        var after = (int n) => TimeSpan.FromMilliseconds(n);
        Check(AutoTurnRules.ShouldAskBeforeSignal(true, false, "What is Kafka used for?", after(200)),
            "a question with a question mark, settled for 200 ms, is asked before the end signal");
        Check(!AutoTurnRules.ShouldAskBeforeSignal(true, false, "What is Kafka used for?", after(60)),
            "not while the words may still be changing");
        Check(!AutoTurnRules.ShouldAskBeforeSignal(true, false, "Tell me about yourself.", after(400)),
            "not without a question mark: a statement may go on");
        Check(!AutoTurnRules.ShouldAskBeforeSignal(true, true, "And the time complexity?", after(400)),
            "not a continuation");
        Check(!AutoTurnRules.ShouldAskBeforeSignal(false, false, "What is Kafka used for?", after(400)),
            "not a question that does not look finished");

        // ── When Auto sends a question that plainly ended ────────────────────────────
        long t0 = DateTime.UtcNow.Ticks;
        DateTime started = new DateTime(t0 - 10 * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        long sec = TimeSpan.TicksPerSecond;

        Check(AutoTurnRules.SpeechFinalIsLatest(t0, t0 - sec, t0 - 10, started),
            "speech final after the last words counts as the end of the speech");
        Check(!AutoTurnRules.SpeechFinalIsLatest(t0, t0 + 1, t0 - 10, started),
            "words heard after it cancel it (a partial came in later)");
        Check(!AutoTurnRules.SpeechFinalIsLatest(t0, t0 - sec, t0 + 1, started),
            "words confirmed after it cancel it (a final came in later)");
        Check(!AutoTurnRules.SpeechFinalIsLatest(0, 0, 0, started), "no signal, no end");
        Check(!AutoTurnRules.SpeechFinalIsLatest(t0 - 20 * sec, t0 - 30 * sec, t0 - 30 * sec, started),
            "one from before this listening turn started is not evidence about this one");

        Check(AutoTurnRules.QuickSendWaitMs(false, 0, 2800) == AutoTurnRules.SpeechFinalConfirmMs,
            "after speech final, a plain question waits only the short confirmation");
        Check(AutoTurnRules.QuickSendWaitMs(true, 0, 2800) == AutoTurnRules.UtteranceEndConfirmMs,
            "after utterance end (a full second of silence) it waits less still");
        Check(AutoTurnRules.QuickSendWaitMs(false, 1950, 2800) == 1950,
            "a speaker who pauses 1.5 s inside a sentence keeps their own longer wait");
        Check(AutoTurnRules.QuickSendWaitMs(false, 9000, 2800) == 2800, "the wait is capped");
        Check(AutoTurnRules.QuickSendWaitMs(true, 100, 2800) == AutoTurnRules.UtteranceEndConfirmMs,
            "a tiny pace floor does not raise the minimum");

        Check(AutoTurnRules.AmbiguousWaitMs(false, false, 0, 2800) == 1200,
            "without an endpoint, an unpunctuated question keeps the cautious wait");
        Check(AutoTurnRules.AmbiguousWaitMs(false, true, 0, 2800) == 850,
            "speech final shortens the ambiguous-question wait");
        Check(AutoTurnRules.AmbiguousWaitMs(true, false, 0, 2800) == 650,
            "utterance end shortens it further because the provider already waited");
        Check(AutoTurnRules.AmbiguousWaitMs(false, true, 0, 2800, 1) == 1100 &&
              AutoTurnRules.AmbiguousWaitMs(true, false, 0, 2800, 1) == 850,
            "a late continuation makes subsequent ambiguous turns more cautious");
        Check(AutoTurnRules.AmbiguousWaitMs(false, true, 1950, 2800) == 1950 &&
              AutoTurnRules.AmbiguousWaitMs(true, false, 9000, 2800) == 2800,
            "speaker pace remains a floor, capped at the configured maximum");

        Check(!AutoTurnRules.CanLearnPaceFrom("What is?") &&
              !AutoTurnRules.CanLearnPaceFrom("Tell me about a time") &&
              !AutoTurnRules.CanLearnPaceFrom("Hello."),
            "an opening fragment or greeting cannot make the first real question slow");
        Check(AutoTurnRules.CanLearnPaceFrom("What is dependency injection?"),
            "a pause after a substantive question still teaches the speaker's pace");
        Check(AutoTurnRules.CanLearnPaceFrom("Your resume mentions Kafka and Spark."),
            "a pause after a resume-directed prompt still teaches the speaker's pace");
        Check(!AutoTurnRules.CanMergeContinuationFromMixedAudio("full time.", true) &&
              AutoTurnRules.CanMergeContinuationFromMixedAudio("and full time.", true) &&
              AutoTurnRules.CanMergeContinuationFromMixedAudio("full time.", false),
            "Practice requires an explicit extension to re-answer; Interview keeps the original rule");
        Check(AutoTurnRules.CanMergeContinuationFromMixedAudio("what work you've done before.", true,
                  "Tell me what is Java and also tell me about your experience. And") &&
              !AutoTurnRules.CanMergeContinuationFromMixedAudio("what work you've done before.", true,
                  "Tell me what is Java and also tell me about your experience."),
            "after a question sent ending on 'And', what follows is considered as its possible continuation, in Practice too");
        Check(AutoTurnRules.RefersBack("Tell me about that language.") && AutoTurnRules.RefersBack("Why do you like it?") &&
              !AutoTurnRules.RefersBack("What work you have done before.") && !AutoTurnRules.RefersBack("How many years of experience do you have?"),
            "a follow-up about the same thing points back at it; a new topic does not");
        Check(AutoTurnRules.IsFollowUpOnPrevious("Give me an example of that.") &&
              AutoTurnRules.IsFollowUpOnPrevious("Why did you choose it?") &&
              AutoTurnRules.IsFollowUpOnPrevious("Tell me more about that project.") &&
              AutoTurnRules.IsFollowUpOnPrevious("Can you elaborate?") &&
              AutoTurnRules.IsFollowUpOnPrevious("Tell me about that language."),
            "a follow-up about the question just answered updates that answer, whatever it starts with");
        Check(!AutoTurnRules.IsFollowUpOnPrevious("What work have you done before?") &&
              !AutoTurnRules.IsFollowUpOnPrevious("How many years of experience do you have?") &&
              !AutoTurnRules.IsFollowUpOnPrevious("What is it like working in a team?") &&
              !AutoTurnRules.IsFollowUpOnPrevious("What is the difference between a process and a thread?"),
            "a new topic is never taken for a follow-up");
        Check(AutoTurnRules.EndsOnConnector("about your experience. And") && AutoTurnRules.EndsOnConnector("Java or") &&
              !AutoTurnRules.EndsOnConnector("Tell me about Java.") && !AutoTurnRules.EndsOnConnector("What is a brand?"),
            "only a joining word at the very end counts");

        var hum = new RecentMicActivityEvidence();
        DateTime humTime = new DateTime(t0, DateTimeKind.Utc);
        hum.Observe(humTime, 630);
        Check(!hum.Observe(humTime.AddMilliseconds(140), 600), "a fan's steady hum (peaks near 630) never counts as speech in flight");

        var micActivity = new RecentMicActivityEvidence();
        DateTime micTime = new DateTime(t0, DateTimeKind.Utc);
        Check(!micActivity.Observe(micTime, 2100), "one microphone peak cannot delay Auto");
        Check(!micActivity.Observe(micTime.AddMilliseconds(20), 2200), "closely bunched peaks do not count twice");
        Check(micActivity.Observe(micTime.AddMilliseconds(140), 2000), "repeated microphone audio is in flight");
        DateTime changed = micTime.AddMilliseconds(-2800);
        Check(AutoTurnRules.HoldForInFlightMicAudio(micTime.AddMilliseconds(200), changed,
                micTime.AddMilliseconds(140).Ticks, 2800, true),
            "Practice defers a submission briefly while new microphone audio awaits words");
        Check(!AutoTurnRules.HoldForInFlightMicAudio(micTime.AddMilliseconds(200), changed,
                micTime.AddMilliseconds(140).Ticks, 2800, false),
            "system-only interview audio keeps its original fast path");
        Check(!AutoTurnRules.HoldForInFlightMicAudio(micTime.AddMilliseconds(200), micTime.AddMilliseconds(150),
                micTime.AddMilliseconds(140).Ticks, 250, true),
            "new transcript text supersedes earlier microphone activity");
        Check(!AutoTurnRules.HoldForInFlightMicAudio(micTime.AddMilliseconds(1200), changed,
                micTime.AddMilliseconds(1100).Ticks, 2800, true),
            "microphone noise cannot defer a question indefinitely");
        Check(AutoTurnRules.HoldForInFlightMicAudio(micTime.AddMilliseconds(640), changed,
                micTime.AddMilliseconds(140).Ticks, 2800, true),
            "speech half a second ago whose words have not landed yet still holds the question (the real 2026-10-14 cut)");

        // What the person feels: the service takes about 0.3 s of silence to say "speech final",
        // plus the trip. Measured on 2026-09-29 the whole wait after it was 1.8 s.
        Check(AutoTurnRules.SpeechFinalConfirmMs <= 800,
            $"the confirmation after speech final is {AutoTurnRules.SpeechFinalConfirmMs} ms, well under the 1,500 ms it used to be");
        Check(AutoTurnRules.UtteranceEndConfirmMs <= 400, "and after utterance end it is short");
        // 250 ms since 2026-10-14 (owner: "instant, 0.3"). A pause between two clauses that does get answered early is
        // merged as a continuation and the answer redone; the wait then returns to 650 ms for the interview.
        Check(AutoTurnRules.SpeechFinalConfirmMs >= 200,
            "but not so short that a breath inside a word is taken for the end");

        Check(AutoTurnRules.FlushStableChecks(true, false) == 1,
            "once the service called the end of the speech, nothing is in flight: one look");
        Check(AutoTurnRules.FlushStableChecks(false, false) == 15,
            "otherwise 300 ms of no change: longer than the 240 ms between two Flux updates, or the last words are lost");
        Check(AutoTurnRules.FlushStableChecks(true, true) == 40 && AutoTurnRules.FlushStableChecks(false, true) == 40,
            "a sentence that plainly is not over still waits, whatever the signal says");

        // The key pressed to answer while the speech service is still behind the voice (2026-10-16, real run: words
        // stopped at "design a URL" and 5.1 s of voice was never answered).
        double startU = 1_000.0;
        Check(!AutoTurnRules.SpeechServiceBehind(null, startU + 5, startU), "no lag file (older engine, nova-3): send as before");
        Check(!AutoTurnRules.SpeechServiceBehind("0.200 1004.900", startU + 5, startU), "keeping up: 0.2 s behind, fresh, send");
        Check(AutoTurnRules.SpeechServiceBehind("1.800 1004.900", startU + 5, startU), "1.8 s behind: wait for the last words");
        Check(AutoTurnRules.SpeechServiceBehind("0.200 1003.000", startU + 5, startU),
            "no message for 2 s while listening: stalled, wait");
        Check(!AutoTurnRules.SpeechServiceBehind("3.000 990.000", startU + 5, startU),
            "a file from before this listening started says nothing");
        Check(!AutoTurnRules.SpeechServiceBehind("garbage", startU + 5, startU), "an unreadable file says nothing");
        Check(AutoTurnRules.BehindExtraWaitMs <= 1500, "the extra wait for a late service is capped at 1.5 s");
        Check(!AutoTurnRules.UnansweredSinceListening(null, startU + 0.5, startU), "half a second in: too early to call it unanswered");
        Check(AutoTurnRules.UnansweredSinceListening("0.100 990.000", startU + 2, startU), "two seconds of listening, last answer from before: unanswered");
        Check(!AutoTurnRules.UnansweredSinceListening("0.100 1001.500", startU + 2, startU), "answered since listening began: not unanswered");

        // The slow-speaker floor must learn from the speaker, not from the connection.
        DateTime prev = new DateTime(t0, DateTimeKind.Utc);
        DateTime later = prev.AddSeconds(1.5);
        long ms = TimeSpan.TicksPerMillisecond;
        Check(!AutoTurnRules.GapWasASpeakerPause(true, 0, 0, prev, later),
            "an update gap with no pause heard by the service is the connection's pace, not the speaker's");
        Check(AutoTurnRules.GapWasASpeakerPause(true, t0 + sec / 2, 0, prev, later),
            "a speech final in the gap, then more words, means the speaker did pause");
        Check(AutoTurnRules.GapWasASpeakerPause(true, 0, t0 + sec, prev, later.AddSeconds(1)),
            "so does an utterance end");
        Check(!AutoTurnRules.GapWasASpeakerPause(true, later.Ticks - 20 * ms, 0, prev, later),
            "but a speech final that arrives WITH the words closing the gap is the end of the speech, not a pause in it");
        Check(AutoTurnRules.GapWasASpeakerPause(true, t0 - 60 * ms, 0, prev, later),
            "a speech final a few milliseconds before the file was polled still counts");
        Check(!AutoTurnRules.GapWasASpeakerPause(true, t0 - 2 * sec, t0 - 3 * sec, prev, later),
            "and one from an earlier pause does not count again");
        Check(AutoTurnRules.GapWasASpeakerPause(false, 0, 0, prev, later),
            "an engine that reports no endpoints (the fallbacks) is judged as it always was");

        // A pause between two people is nobody's pace (smoke test of the 1.0.55 build, 2026-12-02). A voice in the room,
        // 1.2 s of quiet, then the interviewer's "What is Java?": the 1.2 s was learned as the interviewer's own pause, the
        // finished question then waited 1.5 s instead of 0.25 s, the room voice came back inside that wait, and the
        // question was never answered.
        DateTime roomStopped = new DateTime(t0, DateTimeKind.Utc);
        DateTime interviewerStarts = roomStopped.AddMilliseconds(1200);
        Check(!AutoTurnRules.PauseWasInsideOneTurn(interviewerStarts.Ticks, roomStopped, interviewerStarts),
            "a pause that ends with a new speaker is not the speaker's pace");
        Check(!AutoTurnRules.PauseWasInsideOneTurn(interviewerStarts.AddMilliseconds(30).Ticks, roomStopped, interviewerStarts),
            "nor when the engine names the new speaker just after their first words appear (it writes the words first)");
        Check(AutoTurnRules.PauseWasInsideOneTurn(roomStopped.AddSeconds(-5).Ticks, roomStopped, interviewerStarts),
            "a pause inside one person's question still teaches their pace");
        Check(AutoTurnRules.PauseWasInsideOneTurn(0, roomStopped, interviewerStarts),
            "and so does every pause when no change of speaker was ever reported");
        Check(AutoTurnRules.PauseWasInsideOneTurn(interviewerStarts.AddSeconds(2).Ticks, roomStopped, interviewerStarts),
            "a change of speaker well after the pause says nothing about it");
        string mainSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "MainWindow.xaml.cs"));
        int paceAt = mainSrc.IndexOf("private void NoteAutoSpeechPace(", StringComparison.Ordinal);
        int paceEnd = paceAt < 0 ? -1 : mainSrc.IndexOf("private enum TurnEnding", paceAt, StringComparison.Ordinal);
        string paceBody = paceAt < 0 || paceEnd < 0 ? "" : mainSrc.Substring(paceAt, paceEnd - paceAt);
        Check(paceBody.Contains("PauseWasInsideOneTurn(") &&
              !System.Text.RegularExpressions.Regex.IsMatch(paceBody, @"_autoLongestMidTurnGapMs\s*=\s*gapMs"),
            "the app learns a pace only once it has checked one person spoke on both sides of the pause");
        int trySubmitAt = mainSrc.IndexOf("private void TrySubmitAutomaticTurn(", StringComparison.Ordinal);
        int commitAt = trySubmitAt < 0 ? -1 : mainSrc.IndexOf("CommitPendingPace(", trySubmitAt, StringComparison.Ordinal);
        int floorAt = trySubmitAt < 0 ? -1 : mainSrc.IndexOf("_autoLongestMidTurnGapMs * 1.3", trySubmitAt, StringComparison.Ordinal);
        Check(commitAt > 0 && commitAt < floorAt, "and a settled pause is counted before the wait for a question is worked out");

        // ── The upload is smaller ────────────────────────────────────────────────────
        var prompt = System.Text.Json.JsonSerializer.Serialize(new
        {
            question = "What is dependency injection?",
            resume = "",
            messages = PromptBuilder.BuildMessages("", "What is dependency injection?", true)
        });
        byte[] promptBytes = System.Text.Encoding.UTF8.GetBytes(prompt);
        byte[] packed = RequestCompression.Gzip(promptBytes);
        Check(packed.Length < promptBytes.Length * 0.55,
            $"the real prompt goes from {promptBytes.Length:N0} to {packed.Length:N0} bytes on the wire");

        using (var back = new System.IO.Compression.GZipStream(new System.IO.MemoryStream(packed), System.IO.Compression.CompressionMode.Decompress))
        using (var restored = new System.IO.MemoryStream())
        {
            back.CopyTo(restored);
            Check(restored.ToArray().AsSpan().SequenceEqual(promptBytes), "and comes back byte for byte, including non-ASCII text");
        }
        byte[] accents = System.Text.Encoding.UTF8.GetBytes(new string('é', 700) + " — ünïcode ✓ 😀");
        using (var back = new System.IO.Compression.GZipStream(new System.IO.MemoryStream(RequestCompression.Gzip(accents)), System.IO.Compression.CompressionMode.Decompress))
        using (var restored = new System.IO.MemoryStream())
        {
            back.CopyTo(restored);
            Check(restored.ToArray().AsSpan().SequenceEqual(accents), "accented and emoji text survives");
        }

        var content = RequestCompression.Content(promptBytes);
        Check(content.Headers.ContentEncoding.Contains("gzip") && content.Headers.ContentType?.MediaType == "application/json",
            "the request says it is gzip and still says it is JSON");
        Check(RequestCompression.ShouldCompress(20_000) && !RequestCompression.ShouldCompress(200),
            "a large request is compressed, a tiny one is not worth it");
        Check(RequestCompression.ServerRefusedCompression(400) && RequestCompression.ServerRefusedCompression(415) && RequestCompression.ServerRefusedCompression(501),
            "a server that cannot read the body triggers one plain retry");
        Check(!RequestCompression.ServerRefusedCompression(200) && !RequestCompression.ServerRefusedCompression(401) &&
              !RequestCompression.ServerRefusedCompression(402) && !RequestCompression.ServerRefusedCompression(429) &&
              !RequestCompression.ServerRefusedCompression(500) && !RequestCompression.ServerRefusedCompression(503),
            "and nothing else is ever repeated: not a sign-in, not credits, not a rate limit, not a failure that may have charged");
        Check(RequestCompression.CompressionWasTheCause(200) && RequestCompression.CompressionWasTheCause(402),
            "compression stays off only when the plain copy got through where the compressed one did not");
        Check(!RequestCompression.CompressionWasTheCause(400) && !RequestCompression.CompressionWasTheCause(415),
            "a question over the size limit is refused plain too, so it does not turn compression off for the whole run");

        // ── The transcript types in ──────────────────────────────────────────────────
        const double Frame = 1.0 / 60;

        Check(TranscriptTyper.Advance("anything", "", Frame) == "", "clearing shows nothing");
        Check(TranscriptTyper.Advance(null, null, Frame) == "", "nothing at all is nothing");
        Check(TranscriptTyper.Advance("What is Java?", "What is Java?", Frame) == "What is Java?", "already complete stays complete");
        Check(TranscriptTyper.Advance("What is Jav", "What is Java?", Frame) is "What is Java" or "What is Java?",
            "a couple of characters waiting appear within one frame");
        Check(TranscriptTyper.Advance("", "What", 0).Length >= 1, "the first character never waits, even with no time elapsed");

        // How far behind it falls when a phrase lands all at once.
        double Seconds(int chars)
        {
            string target = new string('a', chars);
            string shown = "";
            double t = 0;
            while (shown != target && t < 5) { shown = TranscriptTyper.Advance(shown, target, Frame); t += Frame; }
            return t;
        }
        Check(Seconds(15) <= 0.25, $"a 15 character phrase is fully typed in {Seconds(15):0.00} s");
        Check(Seconds(40) <= 0.40, $"a 40 character phrase in {Seconds(40):0.00} s, not a slow crawl");
        Check(Seconds(100) <= 0.55, $"even 100 characters at once in {Seconds(100):0.00} s");
        Check(Seconds(400) <= 0.90, $"a whole paragraph in {Seconds(400):0.00} s, so it can never fall far behind");

        // Never anything that is not in the real text.
        var rng = new Random(29);
        bool alwaysPrefix = true, neverLonger = true;
        string cur = "";
        string tgt = "";
        for (int i = 0; i < 4000; i++)
        {
            if (rng.Next(12) == 0)
            {
                // the service sends a longer sentence, or revises earlier words
                string[] words = { "what", "is", "dependency", "injection", "tell", "me", "about", "yourself", "kubernetes" };
                int n = rng.Next(1, 12);
                tgt = string.Join(" ", Enumerable.Range(0, n).Select(_ => words[rng.Next(words.Length)]));
                if (rng.Next(3) == 0) tgt = "";
            }
            cur = TranscriptTyper.Advance(cur, tgt, Frame * rng.Next(1, 4));
            if (!tgt.StartsWith(cur, StringComparison.Ordinal)) alwaysPrefix = false;
            if (cur.Length > tgt.Length) neverLonger = false;
        }
        Check(alwaysPrefix, "4,000 random updates and revisions: the screen always shows a prefix of the real text");
        Check(neverLonger, "and never shows more than exists");

        string revised = TranscriptTyper.Advance("Tell me about your self", "Tell me about yourself.", Frame);
        Check(revised.StartsWith("Tell me about your", StringComparison.Ordinal) && "Tell me about yourself.".StartsWith(revised, StringComparison.Ordinal),
            "when the service changes its mind, the changed words are taken back and typed again");

        bool splitPair = false;
        string emoji = "Hi \U0001F600 there";
        string shownEmoji = "";
        for (int i = 0; i < 40 && shownEmoji != emoji; i++)
        {
            shownEmoji = TranscriptTyper.Advance(shownEmoji, emoji, 0.001);
            if (shownEmoji.Length > 0 && char.IsHighSurrogate(shownEmoji[^1])) splitPair = true;
        }
        Check(!splitPair && shownEmoji == emoji, "a character made of two units is never shown half typed");

        // ── A laptop wakes up and the network is not there yet (2026-09-29) ─────────────
        // The app must keep asking, in seconds, for as long as it is open.
        Check(RecoveryPolicy.KeyRetryAfterNoConnection(1) == TimeSpan.FromSeconds(2),
            "the first retry after no connection is 2 seconds, not half a minute");
        Check(RecoveryPolicy.KeyRetryAfterNoConnection(5) == TimeSpan.FromSeconds(30) &&
              RecoveryPolicy.KeyRetryAfterNoConnection(500) == TimeSpan.FromSeconds(30),
            "and settles at 30 seconds however long it lasts");
        bool nonDecreasing = true;
        for (int n = 1; n < 20; n++)
            if (RecoveryPolicy.KeyRetryAfterNoConnection(n + 1) < RecoveryPolicy.KeyRetryAfterNoConnection(n)) nonDecreasing = false;
        Check(nonDecreasing, "it backs off, never speeds up");
        Check(RecoveryPolicy.CredentialRenewalWaitSeconds(0) == 5 && RecoveryPolicy.CredentialRenewalWaitSeconds(1) == 15 &&
              RecoveryPolicy.CredentialRenewalWaitSeconds(2) == 30 && RecoveryPolicy.CredentialRenewalWaitSeconds(3) == 60,
            "renewing rejected speech credentials: 5, 15, 30, then a minute");
        Check(RecoveryPolicy.CredentialRenewalWaitSeconds(100) == 60 && RecoveryPolicy.CredentialRenewalWaitSeconds(-1) == 5,
            "there is always a next attempt: it never gives up, and never spins");

        // The quick send wait is 250 ms, and goes back to 650 ms once an interviewer has added a tail to a question.
        Check(AutoTurnRules.QuickSendWaitMs(false, 0, 2800, 0) == 250, "a finished question is sent 250 ms after the service says the speaker stopped");
        Check(AutoTurnRules.QuickSendWaitMs(false, 0, 2800, 1) == 650 && AutoTurnRules.QuickSendWaitMs(false, 0, 2800, 3) == 650,
            "after a tail has been merged this interview, it is cautious again");
        Check(AutoTurnRules.QuickSendWaitMs(true, 0, 2800, 5) == AutoTurnRules.UtteranceEndConfirmMs,
            "an utterance end is still the short wait whatever happened before");
        Check(AutoTurnRules.QuickSendWaitMs(false, 1950, 2800, 0) == 1950, "a slow speaker's own pause still sets the floor");

        // A brand-new account's first speech key request was refused for credits (the server had not yet written the
        // account), and the app then said "no answers" with five answers on the badge and waited five minutes.
        Check(RecoveryPolicy.CreditsRefusalIsStale(true, false, 25, 5),
            "refused for credits but the balance shows five answers: the refusal is stale, ask again now");
        Check(RecoveryPolicy.CreditsRefusalIsStale(true, false, 5, 5),
            "exactly one answer is enough to be stale");
        Check(!RecoveryPolicy.CreditsRefusalIsStale(true, false, 0, 5) && !RecoveryPolicy.CreditsRefusalIsStale(true, false, 4, 5),
            "a balance below one answer still believes the refusal, so a really empty account is not hammered");
        Check(!RecoveryPolicy.CreditsRefusalIsStale(false, false, 25, 5),
            "with no refusal remembered there is nothing to forget");
        Check(RecoveryPolicy.CreditsRefusalIsStale(true, true, 0, 5),
            "an unlimited account is never really out of credits");

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "instant response: all passed" : $"instant response: {failed} FAILED");
        return failed;
    }
}
