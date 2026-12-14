using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace InterviewCopilot
{
    /// <summary>
    /// Pure rules for Auto mode turn-taking, kept out of MainWindow so they can be tested.
    ///
    /// A 12-question mock interview through the real app found three ways one
    /// question was mistaken for another:
    ///   - The next question's opening words, heard a few seconds after a fast answer
    ///     ("Before we wrap up,", "And how do you see a role"), were joined onto the
    ///     previous question as its "continuation" and answered together.
    ///   - Speech recognition sent a corrected copy of a question already answered
    ///     ("do you have questions for me" became "do you have for me"), and it was
    ///     answered again as new. Without "questions" it no longer looked like the
    ///     wrap-up, so the candidate asked three more questions.
    ///   - Garbled letters ("Capital m o t o g p f") were joined onto "What is Java".
    /// </summary>
    internal static class AutoTurnRules
    {
        /// <summary>
        /// A continuation is the interviewer carrying on after a pause, so its first
        /// words arrive right after the previous submission. Words starting later
        /// than this are the next question, however they begin.
        /// </summary>
        internal static readonly TimeSpan ContinuationStartWindow = TimeSpan.FromSeconds(4);

        internal static bool IsExplicitExtension(string text) =>
            Regex.IsMatch((text ?? "").Trim(),
                @"^(?:and|also|but|including|with|without|especially|specifically|for example|in particular|what about|how about)\b",
                RegexOptions.IgnoreCase) && !AsksItsOwnQuestion(text ?? "") &&
            !IsSpelledOutNoise(text ?? "") && Words(text ?? "").Length >= 2;

        internal static bool CanContinueAfterPause(string text, DateTime submitted, DateTime firstWords) =>
            StartedSoonEnoughToContinue(submitted, firstWords) ||
            (submitted != DateTime.MinValue && firstWords >= submitted &&
             firstWords - submitted <= TimeSpan.FromSeconds(8) && IsExplicitExtension(text));

        // ── How soon a plainly finished question is sent ──────────────────────────────
        //
        // Recorded questions played into the real app (2026-09-29) showed Auto waiting
        // 1.1 to 2.6 seconds, 1.8 on average, AFTER the speech service had already said the
        // speaker stopped, before it asked. That wait was ours: the service had already sat
        // through 300 ms of silence to say so, and Auto then asked for 1.5 s more.
        //
        // The service says it twice. "speech final" arrives about 0.3 s after the last word;
        // "utterance end" about a second after it. A question that is plainly finished (a
        // question mark, or a request like "Tell me about yourself.") needs only a short
        // confirmation on top of either one. A speaker who pauses a lot mid sentence still
        // gets their own longer floor, and a tail that does arrive is merged as a
        // continuation, exactly as before.
        //
        // 450 ms, down from 650 (2026-10-01, owner: "as much speed as instant"). Measured with recorded questions, the
        // time from the speaker's last word to the first word of the answer is the speech service saying they stopped
        // (about 0.55 s), this confirmation, and the answer starting (0.25 to 0.4 s). The confirmation is the only
        // part that is ours. The cost of too short a wait is a tail that arrives just after the question was sent,
        // which re-answers the whole question, so the first time that happens in an interview the wait goes back to
        // the cautious 650 ms for the rest of it (SpeechFinalConfirmAfterTailMs).
        // 250 ms, down from 450 (2026-10-14, owner: "I want it instant, 0.3"). A tail that arrives after the answer started is
        // merged and the answer redone, and after the first such tail the wait goes back to 650 ms for that interview.
        internal const int SpeechFinalConfirmMs = 250;
        internal const int SpeechFinalConfirmAfterTailMs = 650;

        // ── Asking early (2026-11-29, owner: "faster start") ──────────────────────────
        //
        // The confirmation above is the only wait that is ours, and the answer's own trip (about 0.4 s: upload, our
        // server, the model, the first words back) used to start only after it. Now the request goes out at the speech
        // service's first end signal and runs DURING the confirmation. Nothing is shown early: when the question is
        // sent as usual, the request already on its way is used only if what would be sent is exactly the same, byte for
        // byte. If more words come, it is cancelled. A cancel inside this window lands before our server writes any of
        // the answer (it holds the first 64 characters, and refunds anything cut off under 120), so nobody pays for it.
        //
        // Only for the quick path: a question the service called finished whose wait is short. A long wait (a speaker
        // who pauses a lot, or after a tail) would leave the early answer fully written, and so charged, before the
        // question is even confirmed.
        internal const int PrefetchMaxConfirmMs = 450;

        /// <summary>An early request older than this is not used: the conversation may have moved on.</summary>
        internal const int PrefetchMaxAgeMs = 2_000;

        /// <summary>Answers that must remain before an early request is made (it is charged until refunded).</summary>
        internal const int EarlyAskMinAnswersLeft = 3;
        /// <summary>Early requests a minute, under the server's 12 a minute for all answers together.</summary>
        internal const int EarlyAsksPerMinute = 6;

        /// <summary>
        /// Whether an early request may go out now: enough answers left that an unused one cannot hold the last of them,
        /// and at most six a minute, so the real questions never meet the server's rate limit. There was also a "one a
        /// second" rule; the real-audio test showed it cost speed: an early request dropped 40 ms in because the final
        /// words changed slightly could not be made again for the same question.
        /// </summary>
        internal static bool CanAskEarly(bool unlimited, int answersLeft, IEnumerable<DateTime> recentAsks, DateTime now)
        {
            if (!unlimited && answersLeft < EarlyAskMinAnswersLeft) return false;
            int lastMinute = 0;
            foreach (var t in recentAsks)
                if (now - t < TimeSpan.FromMinutes(1)) lastMinute++;
            return lastMinute < EarlyAsksPerMinute;
        }

        /// <summary>How long a finished-looking question must sit unchanged before it is asked ahead of the end signal.</summary>
        internal const int AskBeforeSignalStableMs = 150;

        /// <summary>
        /// A question that plainly ended, with a question mark, unchanged for a moment, and not the tail of the previous
        /// question: asked before the speech service says the speaker stopped. Held by the server until go, so a speaker
        /// who carries on costs nothing; Flux updates every 0.24 s, so 150 ms unchanged is the earliest honest "settled".
        /// </summary>
        internal static bool ShouldAskBeforeSignal(bool finished, bool isContinuation, string question, TimeSpan unchangedFor) =>
            finished && !isContinuation &&
            (question ?? "").TrimEnd().EndsWith('?') &&
            unchangedFor >= TimeSpan.FromMilliseconds(AskBeforeSignalStableMs) &&
            unchangedFor < TimeSpan.FromMilliseconds(PrefetchMaxAgeMs);

        internal static bool ShouldAskEarly(bool quickPath, bool isContinuation, bool speechFinalEnded,
                                            int requiredSilenceMs, bool waitStillRunning) =>
            quickPath && !isContinuation && speechFinalEnded && waitStillRunning &&
            requiredSilenceMs <= PrefetchMaxConfirmMs;
        internal const int UtteranceEndConfirmMs = 250;
        internal const int AmbiguousNoEndpointWaitMs = 1200;

        /// <summary>
        /// The speech service called the end of the speech, and nothing has been heard since.
        /// Ordered by the ticks the engine's own lines arrived with, so the 40 ms poll of the
        /// transcript file cannot make a fresh signal look old.
        /// </summary>
        internal static bool SpeechFinalIsLatest(
            long speechFinalTicks, long lastPartialTicks, long lastFinalTicks, DateTime listeningStarted) =>
            speechFinalTicks > 0 &&
            speechFinalTicks >= lastPartialTicks &&
            speechFinalTicks >= lastFinalTicks &&
            speechFinalTicks >= listeningStarted.Ticks;

        /// <summary>
        /// How long a plainly finished question must sit unchanged before it is sent.
        /// <paramref name="paceFloorMs"/> is the speaker's own longest pause inside a sentence,
        /// so someone who talks slowly is not cut off; <paramref name="ceilingMs"/> caps it.
        /// </summary>
        internal static int QuickSendWaitMs(bool utteranceEnded, int paceFloorMs, int ceilingMs, int tailMergesThisInterview = 0) =>
            Math.Min(ceilingMs, Math.Max(
                utteranceEnded ? UtteranceEndConfirmMs
                               : (tailMergesThisInterview > 0 ? SpeechFinalConfirmAfterTailMs : SpeechFinalConfirmMs),
                paceFloorMs));

        /// <summary>
        /// An unpunctuated question needs more room for a follow-up clause than a
        /// plainly finished one. A fresh provider endpoint is evidence that the
        /// speaker stopped, so it can use a shorter wait than the no-endpoint
        /// fallback. Keep the learned mid-sentence pause and increase the wait
        /// after this interview has already produced a late continuation.
        /// </summary>
        internal static int AmbiguousWaitMs(bool utteranceEnded, bool speechFinalEnded,
            int paceFloorMs, int ceilingMs, int tailMergesThisInterview = 0)
        {
            int minimum = utteranceEnded ? 650 : speechFinalEnded ? 850 : AmbiguousNoEndpointWaitMs;
            if (tailMergesThisInterview > 0 && (utteranceEnded || speechFinalEnded))
                minimum = Math.Max(minimum, utteranceEnded ? 850 : 1100);
            return Math.Min(ceilingMs, Math.Max(minimum, paceFloorMs));
        }

        // A recognizer may report an end after a greeting or a bare opener and
        // then deliver the actual question. That gap says little about how long
        // the interviewer pauses *inside a usable question*. Treating it as a
        // pace sample made the first real question wait over two seconds in a
        // Practice test, despite a confirmed final and an ordinary fast path.
        internal static bool CanLearnPaceFrom(string previousFragment) =>
            IsLikelyCompleteQuestion(PromptBuilder.NormalizeInterviewerQuestion(previousFragment));

        // With microphone and system audio mixed, timing alone cannot identify
        // the speaker. A candidate's short statement after an answer must not
        // become a paid re-answer to the previous question. In mixed mode only
        // a clear extension is eligible for automatic merging; the system-only
        // Interview mode retains its existing continuation behavior.
        //
        // A question that was sent ending on "and", "or", "also"... was cut mid-sentence: the speaker paused and then
        // carried on. Its continuation is the rest of the SAME question whatever it begins with, so it merges too.
        // Found in a real Practice test (2026-10-14): "Tell me what is Java and also tell me about your experience. And"
        // was answered, then "what work you've done before" was answered again as a separate question.
        internal static bool CanMergeContinuationFromMixedAudio(string candidate, bool mixedAudio, string previousQuestion = "") =>
            !mixedAudio || IsExplicitExtension(candidate) || EndsOnConnector(previousQuestion);

        /// <summary>
        /// The words point back at what was just asked ("that language", "it", "those projects") rather than at something new.
        /// Only consulted for a follow-up within seconds of a question that stopped on "and"/"or".
        /// </summary>
        internal static bool RefersBack(string text) =>
            Regex.IsMatch(text ?? "", @"\b(?:that|this|it|its|those|these|them|same|there)\b", RegexOptions.IgnoreCase);

        /// <summary>
        /// A short follow-up about the question just answered, whatever it starts with: "Give me an example of that",
        /// "Why did you choose it?", "Tell me more about that project", "Can you elaborate?". The owner (2026-10-14): when the
        /// interviewer asks one more thing about the same question, the answer has to be updated, not a new card started.
        /// A new topic ("What work have you done before?") does not match and gets its own answer.
        /// </summary>
        internal static bool IsFollowUpOnPrevious(string text)
        {
            string t = (text ?? "").Trim();
            int words = Regex.Matches(t, @"[\p{L}\p{N}']+").Count;
            if (words < 2 || words > 14) return false;
            if (Regex.IsMatch(t, @"\bwhat(?:'s| is) it like\b", RegexOptions.IgnoreCase)) return false;
            return Regex.IsMatch(t,
                @"\b(?:elaborate|expand on|more about (?:that|this|it|them)|more detail|go deeper|for example|an example|example of|tell me more)\b" +
                @"|\b(?:about|of|with|on|for|in|behind|use|used|using|choose|chose|like|prefer|explain|describe|do|did|does)\s+(?:that|this|it|those|these|them)\b" +
                @"|\b(?:that|this|those|these|the same)\s+(?:language|project|projects|tool|tools|framework|one|role|company|technology|approach|example|experience|part|feature|system|team|problem|code)\b",
                RegexOptions.IgnoreCase);
        }

        /// <summary>The text stops on a joining word, so the sentence plainly goes on.</summary>
        internal static bool EndsOnConnector(string text) =>
            Regex.IsMatch((text ?? "").Trim(),
                @"\b(?:and|or|but|also|plus|then|with|because|like)[\s.,;:!?…-]*$", RegexOptions.IgnoreCase);

        // The mixed Practice stream can have microphone audio in flight even when
        // Deepgram's latest text still looks settled. This is a short, bounded
        // guard against sending an answer between the sound and its next partial.
        // It does not change the normal question wait when no such audio exists.
        internal static bool HoldForInFlightMicAudio(DateTime now, DateTime transcriptChanged,
            long lastMicActivityTicks, int requiredSilenceMs, bool microphoneInStream)
        {
            if (!microphoneInStream || lastMicActivityTicks <= transcriptChanged.Ticks)
                return false;
            DateTime lastActivity = new(lastMicActivityTicks, DateTimeKind.Utc);
            TimeSpan sinceActivity = now - lastActivity;
            TimeSpan sinceTranscript = now - transcriptChanged;
            // 900 ms, up from 450: the words for a sound arrive 0.5 to 1 s after it. In a real test (2026-10-14) a question
            // was sent 0.5 s after the speaker started again ("...experience. And"), the new words landing a moment later.
            return sinceActivity >= TimeSpan.Zero && sinceActivity < TimeSpan.FromMilliseconds(900) &&
                   sinceTranscript < TimeSpan.FromMilliseconds(requiredSilenceMs + 1000);
        }

        /// <summary>
        /// Whether a gap between two changes of the transcript was the speaker pausing.
        ///
        /// It used to be assumed. The longest gap between updates became "this speaker's pause",
        /// and the wait before answering was raised to match. But the speech service sends an
        /// update roughly every second on a slow connection, so ordinary delivery gaps were
        /// learned as pauses, and questions that plainly ended waited 1.2 to 1.6 s for nothing
        /// (recorded questions through the real app, 2026-09-29).
        ///
        /// When the service reports endpoints, only a gap it heard a pause in counts: it called
        /// an end (a speech final or an utterance end) after the previous change, and the
        /// speaker then carried on. That last part matters. The call to end the speech arrives
        /// with the final words themselves, so when the change that closes the gap IS that
        /// final, the call came at the gap's end, not in the middle of it, and nobody paused.
        /// A service that reports neither (the fallback engines) is judged as it always was.
        /// </summary>
        internal static bool GapWasASpeakerPause(
            bool serviceReportsEndpoints, long speechFinalTicks, long utteranceEndTicks,
            DateTime previousChange, DateTime now)
        {
            if (!serviceReportsEndpoints) return true;
            long after = previousChange.Ticks - TimeSpan.FromMilliseconds(100).Ticks;   // the file is polled every 40 ms
            long before = now.Ticks - TimeSpan.FromMilliseconds(150).Ticks;             // words that came later, not the same instant
            return (speechFinalTicks > 0 && speechFinalTicks >= after && speechFinalTicks <= before) ||
                   (utteranceEndTicks > 0 && utteranceEndTicks >= after && utteranceEndTicks <= before);
        }

        /// <summary>
        /// Whether one person spoke on both sides of a pause, so it can teach that person's pace.
        ///
        /// A pause between two people is nobody's pace. In the smoke test of the 1.0.55 build (2026-12-02) a voice in the
        /// room, 1.2 s of quiet and then the interviewer's "What is Java?" taught Auto that the interviewer pauses 1.2 s
        /// inside a sentence. The finished question then waited 1.5 s instead of 0.25 s, the room voice came back inside
        /// that wait, and the question was never answered.
        ///
        /// The engine writes a new speaker's first words a moment before it says who they are, so a change of speaker
        /// named up to <see cref="PaceSampleSettleMs"/> after the pause ended still belongs to it.
        /// </summary>
        internal static bool PauseWasInsideOneTurn(long speakerChangedTicks, DateTime previousChange, DateTime pauseEnded) =>
            speakerChangedTicks <= 0 ||
            speakerChangedTicks < previousChange.Ticks - TimeSpan.FromMilliseconds(100).Ticks ||
            speakerChangedTicks > pauseEnded.Ticks + TimeSpan.FromMilliseconds(PaceSampleSettleMs).Ticks;

        /// <summary>How long a pause waits before it counts as the speaker's pace (see <see cref="PauseWasInsideOneTurn"/>).</summary>
        internal const int PaceSampleSettleMs = 150;

        /// <summary>
        /// How many 20 ms reads with no change the last look at the transcript needs before
        /// the question is sent. When the service has already called the end of the speech
        /// nothing is in flight, so one read is enough; otherwise 300 ms, or 800 ms when the
        /// sentence plainly is not over.
        ///
        /// 300 and not 100 since 2026-10-16: the speech service (Flux) updates the words every 240 ms and
        /// runs about half a second behind the voice, so 100 ms of no change is the gap between two
        /// updates, not the end of the words. A real log showed the question sent with 78 of its 98
        /// characters and shown that way on screen. Only reached when no end of speech has been called yet.
        /// </summary>
        /// <summary>
        /// Whether the speech service is still behind the voice when the key is pressed to answer, so the last words
        /// are still on their way. The engine writes speech_lag.txt as "<seconds behind> <unix time>" on every Flux
        /// message. Behind means: a lag over 0.6 s, or no message at all for 0.7 s (Flux sends one every 0.24 s while
        /// it is keeping up). A file from before this stretch of listening, an unreadable one, or none at all (an older
        /// engine, or nova-3) says nothing, and the app sends as it always has.
        ///
        /// 2026-10-16, a real run: the words stopped at "design a URL", 5.1 s of voice was never answered, and the
        /// question went out cut. Measured the same evening, the last words land 0.1 to 0.5 s after the voice when
        /// Flux keeps up, and Flux sometimes falls 1.5 to 5 s behind.
        /// </summary>
        internal static bool SpeechServiceBehind(string? lagFileContent, double nowUnix, double listeningStartedUnix)
        {
            if (string.IsNullOrWhiteSpace(lagFileContent)) return false;
            var parts = lagFileContent.Trim().Split(' ');
            if (parts.Length < 2) return false;
            if (!double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double behind)) return false;
            if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double writtenAt)) return false;
            if (writtenAt < listeningStartedUnix) return false;
            return behind > 0.6 || nowUnix - writtenAt > 0.7;
        }

        /// <summary>
        /// Listening for over a second and the speech service has not answered once since it began (no lag file
        /// written since then). Uploads step aside for this; the answer key does not wait on it, because then there
        /// is nothing on its way to wait for.
        /// </summary>
        internal static bool UnansweredSinceListening(string? lagFileContent, double nowUnix, double listeningStartedUnix)
        {
            if (nowUnix - listeningStartedUnix < 1.0) return false;
            if (string.IsNullOrWhiteSpace(lagFileContent)) return true;
            var parts = lagFileContent.Trim().Split(' ');
            if (parts.Length < 2 || !double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double writtenAt)) return true;
            return writtenAt < listeningStartedUnix;
        }

        /// <summary>The most the app waits, on top of the normal wait, for a speech service that is behind.</summary>
        internal const int BehindExtraWaitMs = 1500;

        internal static int FlushStableChecks(bool speechFinalIsLatest, bool looksUnfinished) =>
            looksUnfinished ? 40 : speechFinalIsLatest ? 1 : 15;

        /// <summary>
        /// Whether recognition has genuinely stopped changing. Providers often
        /// repeat the same partial text while audio is still arriving; text
        /// stability alone therefore cuts a live sentence in half.
        /// </summary>
        internal static bool RecognitionSettled(
            DateTime now, DateTime transcriptChanged, DateTime lastPartial,
            DateTime lastFinal, DateTime listeningStarted, bool providerEnded)
        {
            if (providerEnded) return true;
            bool finalForTurn = lastFinal >= listeningStarted && lastFinal >= lastPartial;
            if (finalForTurn) return true;
            if (transcriptChanged == DateTime.MinValue || now - transcriptChanged < TimeSpan.FromSeconds(2))
                return false;
            return lastPartial == DateTime.MinValue || now - lastPartial >= TimeSpan.FromSeconds(2);
        }

        /// <summary>
        /// Speech recognizers often put a full stop on a request when the speaker
        /// merely pauses: "Could you explain dependency injection? ...and describe
        /// when you use it?"  Treating '.' like a real question mark produced two
        /// answers (and two charges) for one interviewer turn. The provider may infer
        /// either '.' or '?' from the same audio, so punctuation cannot safely shorten
        /// the continuation grace period. Any new partial resets transcriptChanged,
        /// so the second clause cancels the pending submission naturally.
        /// </summary>
        internal static int CompletionGraceMs(int continuationGraceMs) => continuationGraceMs;

        /// <summary>
        /// What the conversation panel shows. The candidate's own words, while an interviewer is in the call, are never
        /// shown: they replaced the interviewer's question on screen while the candidate was answering it (owner's real
        /// interview, 2026-12-14: "when I am speaking or repeating the answer it is displaying the transcription"). The
        /// question stays up until the interviewer speaks again. Alone, practising, the candidate's words still show.
        /// Only the display: what Auto decides from is the real transcript, untouched.
        /// </summary>
        internal static string ShownTranscript(string heard, bool candidateSpeaking, bool interviewerPresent, string shownBefore) =>
            !string.IsNullOrEmpty(heard) && candidateSpeaking && interviewerPresent ? shownBefore ?? "" : heard ?? "";

        internal static bool HoldCompletedQuestionOnEmptyRestart(
            bool autoMode, string shownQuestion, string incomingTranscript) =>
            autoMode && string.IsNullOrWhiteSpace(incomingTranscript) &&
            !string.IsNullOrWhiteSpace(shownQuestion);

        internal static bool StartedSoonEnoughToContinue(DateTime lastSubmitUtc, DateTime firstWordsAfterUtc) =>
            lastSubmitUtc != DateTime.MinValue &&
            firstWordsAfterUtc != DateTime.MinValue &&
            firstWordsAfterUtc >= lastSubmitUtc &&
            firstWordsAfterUtc - lastSubmitUtc <= ContinuationStartWindow;

        private static string[] Words(string s) =>
            Regex.Matches((s ?? "").ToLowerInvariant(), @"[\p{L}\p{N}']+").Select(m => m.Value).ToArray();

        /// <summary>
        /// UnconsumedTranscript for the Auto poll, which runs every 40 ms on the UI thread. In Auto the transcript holds
        /// the whole interview, so matching it from the start each time grew with the interview: about 4 ms a poll after
        /// an hour of talk (a tenth of the UI thread) and 8 ms after two, measured 2026-11-07. Between answers the
        /// answered part does not change, so once it has matched exactly, later polls only check that the transcript
        /// still starts with the same characters and return what follows; the full match runs again only when that
        /// check fails or the answered part changes.
        /// </summary>
        internal sealed class UnconsumedTail
        {
            private string? _consumed;
            private string? _decided;

            internal string Get(string captured, string consumed)
            {
                captured ??= "";
                consumed ??= "";
                string? decided = _decided;
                if (decided != null && consumed == _consumed && captured.StartsWith(decided, StringComparison.Ordinal) &&
                    (captured.Length == decided.Length || !IsWordChar(captured[decided.Length])))
                {
                    string tail = captured[decided.Length..];
                    // No word after the answered part is nothing new, as in the full match.
                    return tail.Any(IsWordChar) ? tail.TrimStart(' ', '?', '.', '!', ',', ';', ':') : "";
                }
                string result = UnconsumedTranscript(captured, consumed, out int decidedBy);
                _consumed = consumed;
                _decided = decidedBy > 0 ? captured[..decidedBy] : null;
                return result;
            }

            // The regex's [\p{L}\p{N}'], and any surrogate counted as a word so an unusual character only costs a full match.
            private static bool IsWordChar(char c) => char.IsLetter(c) || char.IsNumber(c) || c == '\'' || char.IsSurrogate(c);
        }

        /// <summary>How long a pause must be before words already judged not to be a question are set aside.</summary>
        internal static readonly TimeSpan StaleRejectedSpeechPause = TimeSpan.FromSeconds(3);

        private static readonly HashSet<string> JoiningWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "or", "and", "but", "nor", "to", "of", "for", "with", "without", "from", "into",
            "in", "on", "at", "by", "about", "over", "between", "the", "a", "an", "my", "our",
            "your", "their", "its", "than", "because", "while", "if", "like", "is", "are", "was",
        };

        /// <summary>Ends on a word no finished sentence ends on, punctuated or not.</summary>
        internal static bool EndsOnJoiningWord(string text)
        {
            string[] w = Words(text);
            return w.Length > 0 && JoiningWords.Contains(w[^1]);
        }

        /// <summary>
        /// How many words at the end of what was already answered the recogniser
        /// may still rewrite. The snapshot is taken while the last words can still
        /// be a partial result; the final version often differs ("rest full"
        /// becomes "RESTful").
        /// </summary>
        private const int RevisableTailWords = 10;

        /// <summary>
        /// What was said after the part already answered.
        ///
        /// In Auto the transcript is never cleared between turns, so it holds the
        /// whole interview, and the answered part is found by matching words from
        /// the start. That match used to be exact: one word revised by the
        /// recogniser after the snapshot, and the whole interview so far came back
        /// as "new" speech, old questions included (2026-09-28 audit). A mismatch
        /// confined to the last few answered words is now treated as the revision
        /// it is. A transcript that differs earlier than that is a fresh one (the
        /// engine restarted) and is returned whole, as before.
        /// </summary>
        internal static string UnconsumedTranscript(string captured, string consumed) =>
            UnconsumedTranscript(captured, consumed, out _);

        /// <summary>
        /// The same, plus how much of the start of <paramref name="captured"/> decided the answer when the answered
        /// words matched exactly: everything up to the end of the last answered word. Any later transcript that starts
        /// with exactly those characters, followed by a non word character, gives the same cut. -1 when the result
        /// depended on more than that (a revised tail, or a fresh transcript).
        /// </summary>
        internal static string UnconsumedTranscript(string captured, string consumed, out int decidedBy)
        {
            decidedBy = -1;
            string[] done = Words(consumed);
            var matches = Regex.Matches(captured ?? "", @"[\p{L}\p{N}']+");
            if (done.Length == 0) return captured ?? "";

            int same = 0;
            while (same < done.Length && same < matches.Count &&
                   string.Equals(matches[same].Value, done[same], StringComparison.OrdinalIgnoreCase))
                same++;

            int cut;
            if (same == done.Length)
            {
                cut = done.Length;
            }
            // A revision rewrites the end of what was answered, never most of it.
            // Short answered text that barely matches is a fresh transcript.
            else if (same >= done.Length - RevisableTailWords && same * 2 >= done.Length && same > 0)
            {
                // Align the revised tail: find each answered word a little further on.
                int pos = same, lastFound = -1;
                for (int i = same; i < done.Length; i++)
                {
                    for (int j = pos; j < Math.Min(matches.Count, pos + 3); j++)
                    {
                        if (string.Equals(matches[j].Value, done[i], StringComparison.OrdinalIgnoreCase))
                        {
                            lastFound = j;
                            pos = j + 1;
                            break;
                        }
                    }
                }
                int estimate = lastFound >= 0 ? lastFound + 1 : done.Length;

                // The answered question ended where the recogniser put its full
                // stop or question mark once it finalised. Prefer that boundary
                // when it sits near the estimate: word counts change in a
                // revision ("rest full" -> "RESTful"), punctuation does not lie.
                int best = -1;
                for (int j = Math.Max(0, same - 1); j < matches.Count; j++)
                {
                    int after = matches[j].Index + matches[j].Length;
                    int next = j + 1 < matches.Count ? matches[j + 1].Index : captured!.Length;
                    if (captured![after..next].IndexOfAny(new[] { '?', '.', '!' }) < 0) continue;
                    int boundary = j + 1;
                    if (Math.Abs(boundary - estimate) <= 2 &&
                        (best < 0 || Math.Abs(boundary - estimate) < Math.Abs(best - estimate)))
                        best = boundary;
                    if (boundary > estimate + 2) break;
                }
                cut = Math.Min(best >= 0 ? best : estimate, matches.Count);
            }
            else
            {
                return captured ?? "";
            }

            if (cut > 0 && same == done.Length) decidedBy = matches[cut - 1].Index + matches[cut - 1].Length;
            if (cut >= matches.Count) return "";
            if (cut == 0) return captured ?? "";
            Match last = matches[cut - 1];
            return captured![(last.Index + last.Length)..].TrimStart(' ', '?', '.', '!', ',', ';', ':');
        }

        /// <summary>Mostly single letters: recognition hearing noise, not a sentence.</summary>
        internal static bool IsSpelledOutNoise(string text)
        {
            string[] words = Words(text);
            if (words.Length < 3) return false;
            int single = words.Count(w => w.Length == 1 && w != "i" && w != "a");
            return single * 2 >= words.Length;
        }

        /// <summary>
        /// "Can you tell me", "Could you walk me through", "Tell me about": the opening
        /// of a request with nothing asked yet. The recogniser often delivers these a
        /// beat before the rest, and answering them lost the rest of the question.
        /// </summary>
        internal static bool IsBareRequestOpener(string question) =>
            Regex.IsMatch((question ?? "").Trim().TrimEnd('?', '.', '!', ',').ToLowerInvariant(),
                @"^(?:so |and |okay |ok |now |alright )?" +
                @"(?:(?:can|could|would|will) (?:you|u) (?:please )?)?" +
                @"(?:tell|walk|describe|explain|talk|share|give|go over|go through|take)" +
                @"(?: (?:me|us))?(?: (?:about|through|a bit about|more about|how|what|why))?" +
                @"(?: a time(?: when| where| that)?)?$");

        /// <summary>
        /// A recognizer may punctuate an opening clause as a complete question
        /// when the interviewer pauses: "What is?" or "Why did you?". Neither
        /// contains the subject needed for a useful answer. Hold these exact
        /// openers without slowing a finished short question like "What is Java?".
        /// </summary>
        internal static bool IsBareQuestionOpener(string question) =>
            Regex.IsMatch((question ?? "").Trim().TrimEnd('?', '.', '!', ',').ToLowerInvariant(),
                @"^(?:so |and |okay |ok |now |alright )?" +
                @"(?:what (?:is|are|was|were|do|does|did)|" +
                @"why (?:do|does|did|would|should|can|could) (?:you|we|they)|" +
                @"how (?:do|does|did|would|should|can|could) (?:you|we|they)|" +
                @"(?:can|could|would|will|should|do|did|have|are) you(?: please)?)$");

        /// <summary>
        /// A recogniser-confirmed utterance that contains enough substance to answer even
        /// when punctuation or the first word was transcribed imperfectly.
        ///
        /// This is deliberately used only for system-audio Auto mode after the speech
        /// provider emits an explicit utterance boundary. It recovers real recruiter
        /// prompts such as "Your experience with Kubernetes" and "I'd like to hear about
        /// the migration" without turning mic noise, acknowledgements, or half a request
        /// into paid answer calls.
        /// </summary>
        internal static bool IsSubstantiveBoundaryUtterance(string text)
        {
            string value = text ?? "";
            string[] words = Words(value);
            if (words.Length < 3 || value.Trim().Length < 12) return false;
            if (IsSpelledOutNoise(value) || IsBareRequestOpener(value) || IsBareQuestionOpener(value)) return false;

            string normalized = string.Join(" ", words);
            if (normalized is "okay thank you" or "yes thank you" or "that is fine" or
                              "that sounds good" or "nice to meet you" or "thanks for that")
                return false;
            // This fallback only fired by luck until 2026-09-28: a timing race
            // expired the provider's end-of-speech signal before a punctuated
            // utterance could be sent. With that fixed it would have answered
            // "Great, thanks for that." and "Let me pull up my notes.", replacing
            // the answer the candidate was still reading.
            if (PromptBuilder.IsAcknowledgement(value) || IsInterviewerAside(value) || IsCallCheck(DropLeadingAcknowledgements(value)))
                return false;
            // Only a prompt aimed at the candidate. The interviewer describing
            // the role, or anything else audible on the computer, is not one.
            if (!AddressesTheCandidate(value))
                return false;

            // An utterance boundary is useful evidence, not permission to answer a
            // paragraph of background conversation.
            int stops = value.Count(c => c is '.' or '?' or '!');
            return stops <= 3;
        }

        // Practice audio mixes the meeting with the candidate's microphone, so a
        // generic provider boundary is not enough to answer arbitrary statements.
        // These elliptical prompts explicitly address the candidate, however, and
        // are common in interviews even when STT supplies no question mark.
        internal static bool IsDirectBoundaryPromptInMixedAudio(string text)
        {
            if (!IsSubstantiveBoundaryUtterance(text)) return false;
            string core = PromptBuilder.StripLeadingDiscourse(DropLeadingAcknowledgements(text));
            return Regex.IsMatch(core, @"^(?:your (?:experience|background|resume|cv|projects?|work|skills|approach|thoughts|career)|you (?:mentioned|described|built|led|worked))\b",
                RegexOptions.IgnoreCase);
        }

        internal static string IncompleteQuestionReason(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "empty transcript";
            if (IsBareRequestOpener(text) || IsBareQuestionOpener(text)) return "unfinished opener";
            if (IsSpelledOutNoise(text)) return "recognition noise";
            if (IsInterviewerAside(text)) return "interviewer aside";
            if (IsCallCheck(DropLeadingAcknowledgements(text))) return "call check";
            if (PromptBuilder.IsAcknowledgement(text) || PromptBuilder.IsGreeting(text) ||
                PromptBuilder.IsSmallTalk(text)) return "pleasantry";
            if (!AddressesTheCandidate(text)) return "not candidate-directed";
            return "no complete question pattern";
        }

        private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "and", "or", "but", "if", "so", "to", "of", "in", "on", "at", "by", "for", "with",
            "from", "into", "about", "as", "is", "are", "was", "were", "be", "been", "am", "do", "does", "did",
            "have", "has", "had", "can", "could", "would", "will", "should", "may", "might", "must",
            "i", "i'm", "i've", "me", "my", "we", "our", "us", "you", "your", "you're", "they", "them", "their",
            "it", "it's", "its", "this", "that", "these", "those", "what", "which", "who", "how", "when", "where",
            "why", "there", "here", "not", "no", "yes", "all", "any", "some", "more", "most", "also", "just",
            "than", "then", "very", "really", "work", "use", "used", "using", "like", "make", "get", "need",
        };

        /// <summary>
        /// The share of the meaningful words just heard that are already in the
        /// answer on screen. Counting every word made an ordinary question look like
        /// the candidate reading the answer aloud: "Are you authorized to work in the
        /// US, and will you need sponsorship in the future?" shares "you", "to",
        /// "work", "in", "the", "and", "will" with almost any answer, and it was
        /// ignored in a mock interview. Returns 0 when there is too little to judge.
        /// </summary>
        /// <summary>
        /// A question put to the candidate, as opposed to a line of our own answer
        /// being read aloud.
        ///
        /// The read-back guard compares vocabulary with the answer on screen, and a
        /// follow-up about that answer shares its vocabulary by nature: "Why did you
        /// move from Baxter to Ava?" scored 0.80 against an answer naming both, and
        /// was ignored as reading back. In Practice mode that left Auto silent until
        /// the next unrelated question, minutes later (tester report, 2026-09-28).
        ///
        /// What separates the two is who is being spoken to. Our answers are in
        /// the first person; an interviewer's question opens like a question and
        /// addresses "you". A bullet read aloud that happens to open with "How"
        /// ("How I prioritize multiple concurrent tasks") is still first person
        /// straight after the opener, so it stays a read-back.
        /// </summary>
        /// <summary>
        /// Whether Auto should treat this as a question worth answering now.
        ///
        /// Moved here from MainWindow (2026-09-28) so it can be tested, and taught
        /// what comes in front of a question in a real interview. "Got it. So walk
        /// me through your resume." used to fail twice: two sentences read as
        /// background talk, and "So" is not a question word. The only thing that
        /// could rescue it was the system-audio boundary fallback, which a timing
        /// race kept from firing on punctuated speech. So the interviewer's
        /// acknowledgement and "So, / Now, / Next question," are set aside first,
        /// and requests that are not phrased as questions ("Let's talk about your
        /// Kubernetes work", "I'd like to hear about...") count as questions.
        /// </summary>
        internal static bool IsLikelyCompleteQuestion(string question)
        {
            if (string.IsNullOrWhiteSpace(question)) return false;

            string core = PromptBuilder.StripLeadingDiscourse(DropLeadingAcknowledgements(question));
            if (core.Length == 0) return false;
            if (IsInterviewerAside(core) || IsCallCheck(core)) return false;
            if (IsBareRequestOpener(core) || IsBareQuestionOpener(core)) return false;

            string[] words = Words(core);
            if (words.Length == 0) return false;

            string normalized = string.Join(" ", words);
            if (normalized is "okay" or "okay sir" or "yes" or "yes sir" or "no" or
                              "no sir" or "thanks" or "thank you" or "hello" or "hi" or
                              "la la la")
                return false;

            bool hasQuestionMark = core.Contains('?');
            string first = words[0];

            if (CompleteQuestionStarters.Contains(first))
                return words.Length >= 2 || (hasQuestionMark && first is "what" or "why" or "how");

            if (CompleteQuestionCommands.Contains(first))
            {
                if (first == "tell" && words.Length == 2 && words[1] == "me") return false;
                return words.Length >= 2;
            }

            // Requests that are not phrased as questions, and are how many
            // interviewers actually ask: "Let's talk about...", "I'd like to hear
            // about...", "I'm curious about...".
            if (words.Length >= 4 && Regex.IsMatch(normalized,
                    @"^(?:let's|let us) (?:talk|discuss|move|go|dive|start|switch|turn|focus|look|get)\b|" +
                    @"^(?:i'd|i would|i) (?:really )?(?:like|love|want|wanted) to (?:hear|know|understand|learn|see|talk|discuss|ask)\b|" +
                    @"^(?:i'm|i am) (?:curious|interested)\b"))
                return true;

            if (hasQuestionMark) return words.Length >= 2;

            // "Any example", "And the downside", "Any drawbacks" heard without a question mark waited for Space (round 46).
            // Two words at least: a lone "Why" or "How" with no mark is as likely a thought said aloud.
            // Never "For example, ...": our own answers say it, and in Practice the candidate reads them aloud.
            if (words.Length >= 2 && PromptBuilder.IsShortFollowUp(core) &&
                !Regex.IsMatch(core, @"^\W*for example\b", RegexOptions.IgnoreCase)) return true;

            if (IsHinglishQuestionToCandidate(words)) return true;
            if (IsHinglishInterviewQuestion(core)) return true;

            // One sentence of context, then the question that leans on it: "Your
            // resume says you led a team of six. Walk me through that." The
            // normaliser keeps that sentence on purpose, so judge the last one.
            string[] sentences = Regex.Split(core, @"(?<=[?.!])\s+")
                                      .Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
            if (sentences.Length is >= 2 and <= 3 && Words(sentences[^1]).Length >= 3 &&
                PromptBuilder.IsCompleteInterviewQuestion(sentences[^1]))
                return true;

            // Multiple declarative sentences are normally background conversation, not
            // a question. Question starters and coding/command requests returned above,
            // so this guard no longer blocks a valid question followed by a constraint.
            int periodCount = core.Count(character => character == '.');
            if (periodCount >= 2) return false;

            char last = core.TrimEnd()[^1];
            bool hasClosingPunctuation = last is '.' or '!';
            // A statement is a prompt only when it is aimed at the candidate
            // ("Your resume mentions Kafka.", "I see you led the migration.").
            // Any five-word sentence used to count, so a film playing on the
            // computer was answered line by line in a live Practice test, and
            // an interviewer describing their own team got an answer too.
            return words.Length >= 5 && core.Length >= 20 && hasClosingPunctuation &&
                   AddressesTheCandidate(core);
        }

        /// <summary>
        /// A Hinglish question or request to the candidate: "Apna introduction do.", "Apne current project ke baare mein
        /// batao.", "Aap job change kyun kar rahe ho". These waited for Space in Auto mode (round 19, 2026-11-30): no English
        /// question word, often no question mark. All three are needed, so side talk stays unanswered: a Hindi "you"
        /// (aap, apna, tum...), a Hindi question or request word (kya, kyun, kitna, batao, samjhao, do...), and a topic word
        /// that is not everyday Hindi ("introduction", "project", "experience"). "Tum kya kar rahe ho yaar" has no topic.
        /// </summary>
        internal static bool IsHinglishQuestionToCandidate(string[] words)
        {
            if (words.Length < 3) return false;
            bool you = words.Any(HinglishYou.Contains);
            bool asks = words.Any(HinglishAsk.Contains);
            bool topic = words.Any(w => w.Length >= 4 && !HinglishYou.Contains(w) && !HinglishAsk.Contains(w) && !EverydayHindi.Contains(w));
            return you && asks && topic;
        }

        /// <summary>
        /// A Hinglish interview question with no Hindi "you" (round 37): "Spring Boot kya hota hai", "Java mein polymorphism
        /// kya hai", "Binary search Java mein likho", "Apne baare mein batao". The rule above needs "aap", which most technical
        /// questions never say, so they waited for Space while "What is Spring Boot" in English was answered at once. Only the
        /// shapes PromptBuilder.HinglishForType knows count, and a "what is X" / "explain X" / "write X" / "tell me about X"
        /// needs a topic that is not everyday talk, so "Time kya hai" and "Khana kya hai" are still left alone. Yes or no
        /// questions stay with the rule above.
        /// </summary>
        internal static bool IsHinglishInterviewQuestion(string text)
        {
            string english = PromptBuilder.HinglishForType(text);
            if (english == text || english == "Are you able to do this?") return false;
            var topic = Regex.Match(english,
                @"^(?:What is the difference between |What is |How does |Explain |Write |Tell me about (?!yourself|a time))(.+?)(?: work)?[?.]$");
            if (!topic.Success) return true;   // the introduction, a story, questions for us, start date, why this role
            return Words(topic.Groups[1].Value).Any(w => w.Length >= 3 && !CommonWords.Contains(w) && !EverydayHindi.Contains(w) &&
                                                         !HinglishYou.Contains(w) && !HinglishAsk.Contains(w) && !SideTalkTopics.Contains(w));
        }

        /// <summary>What "X kya hai" means in everyday talk rather than in an interview (round 37).</summary>
        private static readonly HashSet<string> SideTalkTopics = new(StringComparer.Ordinal)
        {
            "time", "date", "din", "plan", "scene", "problem", "issue", "matter", "baat", "naam", "status", "update", "news",
            "score", "match", "weather", "mausam", "price", "rate", "kimat", "keemat", "address", "khabar", "haal", "game",
            "movie", "film", "song", "gaana", "khana", "chai", "coffee", "paani", "pani", "yeh", "woh", "isme", "usme", "iska",
            "uska", "inka", "unka", "mummy", "papa", "bhaiya", "didi", "ghar", "office", "bhai", "and", "the",
        };

        private static readonly HashSet<string> HinglishYou = new(StringComparer.Ordinal)
        {
            "aap", "aapka", "aapke", "aapki", "aapko", "aapne", "apna", "apne", "apni", "apko", "apka", "apke", "apki",
            "tum", "tumhara", "tumhare", "tumhari", "tumne", "tumko", "tera", "tere", "teri",
        };
        private static readonly HashSet<string> HinglishAsk = new(StringComparer.Ordinal)
        {
            "kya", "kyun", "kyon", "kaise", "kitna", "kitne", "kitni", "kab", "kaun", "kahan", "kaunsa", "konsa",
            "batao", "bataiye", "bataye", "bataen", "samjhao", "samjhaiye", "samjhaye", "do", "dijiye", "dijie",
            "kijiye", "karo", "likho", "likhiye", "dikhao", "dikhaiye", "bolo", "boliye",
        };
        private static readonly HashSet<string> EverydayHindi = new(StringComparer.Ordinal)
        {
            "kar", "rahe", "raha", "rahi", "mein", "main", "baare", "yaar", "bhai", "abhi", "accha", "acha", "theek", "thik",
            "nahi", "nahin", "haan", "toh", "bhi", "aur", "wala", "wali", "wale", "chahiye", "pani", "khana", "ghar", "kuch",
            "sab", "kaam", "hain", "hota", "hoti", "hote", "tha", "thi", "the", "gaya", "gayi", "liye", "saath", "pehle",
            "baad", "aaj", "kal", "bahut", "zyada", "thoda", "sirf", "matlab", "waise", "ekdum", "bilkul", "sahi", "galat",
            "kaha", "suno", "dekho", "chalo", "jaldi", "hello",
        };

        /// <summary>Speaks to the candidate: second person, or a request.</summary>
        internal static bool AddressesTheCandidate(string text)
        {
            string[] w = Words(text);
            if (w.Any(SecondPerson.Contains) || w.Contains("u")) return true;
            string n = string.Join(" ", w);
            return Regex.IsMatch(n,
                @"^(?:let's|let us) (?:talk|discuss|move|go|dive|start|switch|turn|focus|look|get)\b|" +
                @"^(?:i'd|i would|i) (?:really )?(?:like|love|want|wanted) to (?:hear|know|understand|learn|see|talk|discuss|ask)\b|" +
                @"^(?:i'm|i am) (?:curious|interested)\b");
        }

        /// <summary>
        /// The interviewer talking to themselves or asking for a moment: "Let me
        /// pull up my notes", "One second", "Bear with me". Not a question, and
        /// answering it replaces the answer on screen.
        /// </summary>
        internal static bool IsInterviewerAside(string text) =>
            Regex.IsMatch(PromptBuilder.StripLeadingDiscourse(DropLeadingAcknowledgements(text ?? "")).ToLowerInvariant(),
                @"^(?:let me (?:see|check|look|pull|find|open|share|just|grab|note|write|make)|" +
                @"(?:one|just a|give me a|wait a) (?:second|sec|moment|minute)|hold on|bear with me|" +
                @"sorry,? (?:one|just a|give me a) (?:second|sec|moment|minute)|i'm just|i am just|" +
                @"my (?:dog|kid|internet|connection|camera|mic)\b)");

        /// <summary>
        /// Checking the call works: "Can you hear me?", "Am I audible?", "Can you see my screen?", "You're on mute". Not an
        /// interview question, whoever says it. At the start of a call, before the interviewer has spoken, the candidate's
        /// own "Can you hear me?" was answered as the first question (owner, 2026-11-29); asked by the interviewer, the
        /// candidate just says yes.
        /// </summary>
        internal static bool IsCallCheck(string text)
        {
            string t = PromptBuilder.StripLeadingDiscourse((text ?? "").Trim()).ToLowerInvariant();
            t = Regex.Replace(t, @"^(?:(?:hello|hi|hey|okay|ok|sorry)\b[\s,.!?]*)+", "");
            return Regex.IsMatch(t,
                @"^(?:" +
                @"(?:can|could|do) (?:you|everyone|everybody)(?: all| guys)? (?:hear|see) me|" +
                @"(?:are|is) (?:you|everyone|everybody) able to (?:hear|see) me|" +
                @"am i (?:audible|visible|clear|loud enough|on mute|muted|coming through)|" +
                @"(?:is|was) my (?:audio|voice|mic|microphone|video|camera|screen|sound|connection|internet) (?:okay|ok|fine|clear|working|visible|audible|coming through|good|on)|" +
                @"(?:is|are) (?:the|my) (?:audio|sound|voice|video) (?:okay|ok|fine|clear|good|working)|" +
                @"(?:can|could|are) you (?:able to )?(?:see|view) my screen|" +
                @"is my screen (?:visible|showing|shared|coming through)|" +
                @"(?:i think )?you(?:'re| are) (?:on mute|muted|breaking up|frozen|cutting out|not audible)|" +
                @"is this (?:working|on)|testing(?: one two)?" +
                @")(?:[\s,]+(?:now|okay|ok|clearly|properly|well|fine|alright|all right|sir|madam|ma'am|guys|everyone))*[\s,.!?]*$");
        }

        /// <summary>Removes "Got it.", "Great, thanks for that." and greetings from the front.</summary>
        internal static string DropLeadingAcknowledgements(string text)
        {
            string[] sentences = Regex.Split((text ?? "").Trim(), @"(?<=[?.!])\s+");
            int i = 0;
            // "Can you hear me? Great. Tell me about yourself.": the call check goes too, so the question is what is judged.
            while (i < sentences.Length - 1 && (PromptBuilder.IsAcknowledgement(sentences[i]) || IsCallCheck(sentences[i])))
                i++;
            return string.Join(" ", sentences.Skip(i)).Trim();
        }

        private static readonly HashSet<string> CompleteQuestionStarters = new(StringComparer.OrdinalIgnoreCase)
        {
            "what", "why", "how", "when", "where", "who", "which", "can", "could",
            "would", "will", "do", "does", "did", "are", "is", "was", "were",
            "have", "has", "should", "what's", "whats", "how's", "where's", "who's",
        };

        private static readonly HashSet<string> CompleteQuestionCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "tell", "explain", "describe", "walk", "share", "discuss", "design",
            "implement", "compare", "define", "introduce", "summarize", "summarise", "write",
            "create", "build", "code", "program", "solve", "develop", "generate", "show",
            "talk", "take", "give", "elaborate", "list", "name",
        };

        internal static bool IsQuestionToTheCandidate(string text)
        {
            string[] w = Words(text);
            if (w.Length < 3) return false;
            if (!QuestionOpeners.Contains(w[0])) return false;
            if (FirstPerson.Contains(w[1])) return false;
            return w.Any(SecondPerson.Contains);
        }

        private static readonly HashSet<string> QuestionOpeners = new(StringComparer.Ordinal)
        {
            "what", "what's", "whats", "why", "how", "when", "where", "which", "who", "whose",
            "can", "could", "would", "will", "do", "does", "did", "are", "is", "was", "were",
            "have", "has", "should", "tell", "walk", "explain", "describe", "share", "give",
            "talk", "so", "and", "okay", "ok", "now",
        };
        private static readonly HashSet<string> FirstPerson = new(StringComparer.Ordinal)
        {
            "i", "i'm", "i've", "i'd", "i'll", "my", "we", "we've", "we're", "our",
        };
        private static readonly HashSet<string> SecondPerson = new(StringComparer.Ordinal)
        {
            "you", "your", "yours", "yourself", "you've", "you're", "you'd", "you'll",
        };

        internal static double MeaningfulShareOnScreen(string heard, string shown)
        {
            string[] said = Words(heard).Where(w => !CommonWords.Contains(w)).ToArray();
            if (said.Length < 5) return 0;
            var onScreen = new HashSet<string>(Words(shown).Where(w => !CommonWords.Contains(w)));
            if (onScreen.Count < 15) return 0;
            return (double)said.Count(onScreen.Contains) / said.Length;
        }

        /// <summary>
        /// True when a tail is a new question with a subject of its own, however it
        /// begins. "And what is a memory leak?" opens with a joining word but asks
        /// about something new, and merging it answered three questions as one.
        ///
        /// A tail that points back at what was just asked - "and where have you used
        /// it?", "with an example" - is a genuine addition, and still merges.
        /// </summary>
        private static readonly Regex EmbeddedClause = new(
            @"^(?:what|how|why|when|where|which|who)\s+" +
            @"(?:(?!(?:am|is|are|was|were|do|does|did|have|has|had|can|could|will|would|shall|should|may|might|must)\b)[a-z'\-]+\s+){0,3}" +
            @"(?:(?:i|you|we|they|he|she)(?:'d|'ll|'ve|'re)?|your team|the team|your company|the company)\s+[a-z']{2,}",
            RegexOptions.Compiled);

        internal static bool AsksItsOwnQuestion(string tail)
        {
            string q = Regex.Replace((tail ?? "").Trim().ToLowerInvariant(),
                @"^(?:and|or|but|also|plus|so|then|okay|ok)\s+", "");
            if (q.Length == 0) return false;

            // Pointing back: the subject is the question before, not a new one.
            if (Regex.IsMatch(q, @"\b(it|that|this|them|those|these|there|the same)\b")) return false;

            // A clause that is still part of the sentence before it. "Can you tell me how you would monitor a service
            // ... and what alerts YOU WOULD set up?" is one question with a long pause in the middle, and the second
            // half was being answered as a question of its own. The grammar tells them apart: a new question puts the
            // verb ahead of its subject ("what alerts WOULD YOU set up?"), and only a clause inside a sentence can put
            // the subject first ("what alerts you would set up").
            if (EmbeddedClause.IsMatch(q.Replace('\u2019', '\'')) ) return false;

            // Interrogative opening with a word of its own after it.
            return Regex.IsMatch(q,
                @"^(?:what|what's|whats|how|why|which|when|where|who|whose|can you|could you|do you|does|did|is|are|tell me about|explain|describe|define)\b" +
                @"[^?]*\b[a-z]{3,}\b");
        }

        /// <summary>
        /// Removes the question already answered from the front of a transcript and
        /// returns what was said after it. Recognition re-delivers the last sentence
        /// with the next words attached: "Before we wrap up, do you have any questions
        /// for me? Good. Our top priority is..." was read as the wrap-up invitation
        /// again, so a closing line appeared while the interviewer was still answering.
        /// Returns the text unchanged when it does not start with that question.
        /// </summary>
        internal static string StripAnsweredPrefix(string transcript, string answered)
        {
            string text = transcript ?? "";
            string[] done = Words(answered);
            if (done.Length < 3) return text;

            var matches = Regex.Matches(text, @"[\p{L}\p{N}']+");
            if (matches.Count <= done.Length) return text;
            for (int i = 0; i < done.Length; i++)
                if (!string.Equals(matches[i].Value, done[i], StringComparison.OrdinalIgnoreCase))
                    return text;

            Match last = matches[done.Length - 1];
            return text[(last.Index + last.Length)..].TrimStart(' ', '?', '.', '!', ',', ';', ':');
        }

        /// <summary>
        /// True when this is the question just answered, heard again or corrected by
        /// recognition, rather than a new one: nearly every word of it is already in
        /// that question and it is no longer.
        /// </summary>
        internal static bool IsRevisionOf(string candidate, string lastQuestion)
        {
            string[] said = Words(candidate);
            string[] last = Words(lastQuestion);
            if (said.Length < 3 || last.Length == 0 || said.Length > last.Length) return false;
            // Same vocabulary does not imply the same request. Reversing the
            // operands or removing a negation changes the answer.
            static bool Negative(string word) => word is "not" or "never" or "no" || word.EndsWith("n't");
            if (said.Any(Negative) != last.Any(Negative)) return false;
            var interrogatives = new HashSet<string> { "what", "why", "how", "when", "where", "who", "which" };
            if (interrogatives.Contains(said[0]) && said[0] != last[0]) return false;
            int cursor = 0;
            foreach (string word in said)
            {
                while (cursor < last.Length && last[cursor] != word) cursor++;
                if (cursor == last.Length) return false;
                cursor++;
            }
            return true;
        }
    }
}
