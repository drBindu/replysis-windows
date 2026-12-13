using System.Text.RegularExpressions;
using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// The rule behind "no more silent problems" (owner, 2026-09-29): every reason
/// the app can be open and deaf has to be explained in words, and a new reason
/// cannot be added without one.
///
/// It exists because a Free-plan tester with 55 credits and no listening time
/// saw a small red label, spoke to a silent app for minutes, and decided her
/// laptop was broken.
/// </summary>
internal static class ListeningProblemTests
{
    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }

        // Every value of the enum, so adding one without describing it fails here.
        foreach (ListeningProblems.Kind kind in Enum.GetValues<ListeningProblems.Kind>())
        {
            var d = ListeningProblems.Describe(kind);
            Check(d.Title.Length is >= 8 and <= 60, $"{kind}: has a short title");
            Check(d.Body.Length >= 60, $"{kind}: explains itself in a full sentence or two");
            Check(d.Label.Length > 0 && d.Label == d.Label.ToUpperInvariant(), $"{kind}: has the mic label");

            // Numbers belong to the server and the website. A copy here goes stale.
            // Key names such as F8 and Ctrl+Alt+F12 are not plan numbers.
            string words = Regex.Replace(d.Title + d.Body, @"\bF\d{1,2}\b", "");
            Check(!Regex.IsMatch(words, @"\d"), $"{kind}: states no number that could drift from the server");
            Check(!Regex.IsMatch(words, @"\b(minutes?|hours?|mins?)\b", RegexOptions.IgnoreCase),
                $"{kind}: never talks in minutes or hours, credits are the only meter");

            // Never the customer's line, and there are no modes to name any more (owner, 2026-11-02).
            Check(!Regex.IsMatch(d.Title + d.Body, @"(network|internet|wifi|wi-fi|hotspot|vpn|connection)|(interview|practice) mode", RegexOptions.IgnoreCase),
                $"{kind}: blames no network and names no mode");

            // The owner's copy rules: no dashes, no middle dots.
            Check(!(d.Title + d.Body).Any(ch => ch is '—' or '–' or '·' or '•'),
                $"{kind}: no dashes or middle dots");
            Check(!d.Body.Contains("error", StringComparison.OrdinalIgnoreCase) &&
                  !d.Body.Contains("exception", StringComparison.OrdinalIgnoreCase),
                $"{kind}: says what to do, not what the code called it");
        }

        // The limits are told apart, and the two meters are named.
        var time = ListeningProblems.Describe(ListeningProblems.Kind.NoListeningTime);
        var trialOver = ListeningProblems.Describe(ListeningProblems.Kind.NoListeningTime, freeTrial: true);
        Check(time.Body.Contains("answers are safe"), "monthly limit: says answers are fine, so answers left over is not a contradiction");
        Check(time.Body.Contains("F8"), "monthly limit: says what still works");
        Check(time.Step == ListeningProblems.NextStep.None && time.Body.Contains("contact support"),
            "monthly limit: a paid plan is told to contact support, not sent to plans");
        Check(trialOver.Title == "Your free trial is over" && trialOver.Step == ListeningProblems.NextStep.SeePlans,
            "on the free trial the same limit is simply the end of the trial, with the way to continue");
        // The customer is told about answers and nothing else: no listening, minutes, hours or fair use, anywhere in it.
        foreach (var d in new[] { time, trialOver })
        {
            string all = d.Label + " " + d.Title + " " + d.Body;
            Check(!System.Text.RegularExpressions.Regex.IsMatch(all, @"listening|minute|hour|fair use", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                $"\"{d.Title}\" never mentions listening, minutes, hours or fair use");
        }
        Check(ListeningProblems.Describe(ListeningProblems.Kind.NoCredits).Step == ListeningProblems.NextStep.MoreAnswers,
            "no answers: offers to add answers or upgrade");

        // Detection
        ListeningProblems.Kind? D(bool online = false, int code = 0, bool audio = false, bool wait = false,
                                  bool noMic = false, bool stalled = false, bool credits = false) =>
            ListeningProblems.Detect(online, code, audio, wait, noMic, stalled, credits);
        Check(D(online: true, code: 402) is null, "nothing is wrong while it is hearing");
        Check(D(code: 402, audio: true) == ListeningProblems.Kind.NoListeningTime, "402 for listening time");
        Check(D(code: 402, audio: false) == ListeningProblems.Kind.NoCredits, "402 for credits");
        Check(D(code: 401) == ListeningProblems.Kind.SignInExpired, "401 is a sign in problem");
        Check(D(code: 503) == ListeningProblems.Kind.ServiceUnavailable, "503 is the service");
        Check(ListeningProblems.Detect(false, 0, false, false, false, true, providerFault: true) == ListeningProblems.Kind.ServiceUnavailable,
              "the provider refusing is the service, not the customer's network");
        Check(ListeningProblems.Detect(false, 0, false, false, false, true, connectionKeepsDropping: true, providerFault: true) == ListeningProblems.Kind.ServiceUnavailable,
              "a provider fault outranks repeated drops");
        Check(SpeechHealth.IsProviderFaultLine(">>> [DEEPGRAM] Refused with 402; waiting for a new token or credit, then trying again."), "402 is a provider fault");
        Check(SpeechHealth.IsProviderFaultLine(">>> [DEEPGRAM] HTTP 503: server rejected WebSocket connection"), "503 is a provider fault");
        Check(!SpeechHealth.IsProviderFaultLine(">>> [DEEPGRAM] Refused with 401; waiting for a new token or credit, then trying again."), "401 is a token to renew");
        Check(!SpeechHealth.IsProviderFaultLine(">>> [DEEPGRAM] HTTP 401: nope"), "an HTTP 401 is a token to renew");
        Check(!SpeechHealth.IsProviderFaultLine(">>> [DEEPGRAM] error: timed out"), "a line problem is not a provider fault");
        Check(D(wait: true) == ListeningProblems.Kind.WaitingToReconnect, "a backoff is a reconnect");
        Check(D(noMic: true) == ListeningProblems.Kind.NoMicrophone, "no microphone");
        Check(D(stalled: true) == ListeningProblems.Kind.NoSpeechService, "a stalled connection");
        Check(D() is null, "just starting is not a problem");

        // The bug a tester met: after "no listening time" the app kept asking, hit the
        // hourly request limit, and the rate limit reply hid the real reason.
        Check(D(code: 429, audio: true, wait: true) == ListeningProblems.Kind.NoListeningTime,
            "a rate limit reply does not hide 'no listening time'");
        Check(D(code: 429, credits: true, wait: true) == ListeningProblems.Kind.NoCredits,
            "a rate limit reply does not hide 'no credits'");
        Check(D(code: 0, audio: true) == ListeningProblems.Kind.NoListeningTime,
            "the reason survives the status code being cleared");
        Check(D(online: true, code: 429, audio: true) is null, "once it is hearing, nothing is wrong");
        Check(D(code: 429, wait: true) == ListeningProblems.Kind.WaitingToReconnect,
            "a rate limit with no known reason is just a reconnect");

        // What one answer costs in the words matches the server's number.
        Check(MainWindow.AnswerCreditCost == 5, "an answer costs 5 credits, as INTERVIEW_QUESTION_COST on the server");
        Check(MainWindow.ExplainCredits(55, false).Contains("About 11 answers left"),
            "55 credits reads as about 11 answers");
        Check(MainWindow.ExplainCredits(100, false).Contains("About 20 answers"),
            "100 credits reads as 20 answers");
        Check(MainWindow.ExplainCredits(55, false).Contains("uses one answer") &&
              !Regex.IsMatch(MainWindow.ExplainCredits(55, false), "credits?", RegexOptions.IgnoreCase),
            "the tooltip talks in answers and never says credits");
        Check(!Regex.IsMatch(MainWindow.ExplainCredits(55, true), @"\b(minutes?|hours?)\b"),
            "even at the limit, the tooltip never talks in minutes");

        // A connection that was up and keeps breaking is named as that, not blamed on a VPN.
        var now = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        Check(!SpeechHealth.ConnectionKeepsDropping(new[] { now.AddSeconds(-30) }, now), "one drop is a hiccup, not a pattern");
        Check(!SpeechHealth.ConnectionKeepsDropping(new[] { now.AddSeconds(-110), now.AddSeconds(-50) }, now), "two drops are not yet a pattern (false drops came in pairs)");
        Check(SpeechHealth.ConnectionKeepsDropping(new[] { now.AddSeconds(-170), now.AddSeconds(-110), now.AddSeconds(-50) }, now), "three drops within minutes keep dropping");
        Check(!SpeechHealth.ConnectionKeepsDropping(new[] { now.AddMinutes(-20), now.AddSeconds(-50) }, now), "an old drop does not count");
        Check(ListeningProblems.Detect(false, 0, false, false, false, true, connectionKeepsDropping: true) == ListeningProblems.Kind.UnstableConnection,
            "an engine that keeps dropping says so, instead of blaming a VPN");
        Check(ListeningProblems.Detect(false, 402, true, false, false, false, connectionKeepsDropping: true) == ListeningProblems.Kind.NoListeningTime,
            "a definite refusal still wins over a bad connection");
        var unstable = ListeningProblems.Describe(ListeningProblems.Kind.UnstableConnection);
        Check(!unstable.Body.Contains("VPN", StringComparison.OrdinalIgnoreCase) && !unstable.Body.Contains("hotspot", StringComparison.OrdinalIgnoreCase)
              && !unstable.Body.Contains("connection", StringComparison.OrdinalIgnoreCase),
            "the text does not blame the person's internet: on 2026-10-29 it showed while the speech provider was failing");

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "listening problems: all passed" : $"listening problems: {failed} FAILED");
        // Round 17 (2026-11-07): a customer's own state never counts towards the outage email. The server's rule
        // (DiagnosticsController.isRealError) treats "nocredits", "free-answers", "trial", "upgrade" and a "-minor" ending
        // as not an error; the same rule is copied here so the app's kinds are checked against it.
        static bool ServerCountsAsError(string kind)
        {
            string t = ("Problem." + kind).ToLowerInvariant();
            return !(t.Contains("nocredits") || t.Contains("free-answers") || t.Contains("trial") || t.Contains("upgrade")
                     || t.EndsWith("-minor"));
        }
        foreach (var k in new[] { ListeningProblems.Kind.NoCredits, ListeningProblems.Kind.NoListeningTime, ListeningProblems.Kind.NoMicrophone })
            Check(!ServerCountsAsError(ListeningProblems.ReportKind(k)), $"{k} is the customer's own state, never an outage alert");
        foreach (var k in new[] { ListeningProblems.Kind.ServiceUnavailable, ListeningProblems.Kind.NoSpeechService,
                                  ListeningProblems.Kind.UnstableConnection, ListeningProblems.Kind.SignInExpired })
            Check(ServerCountsAsError(ListeningProblems.ReportKind(k)), $"{k} still counts as a real problem");
        Check(!ServerCountsAsError(PlanFacts.AnswerProblemKind(true, "")), "out of answers before asking is never an outage alert");
        string main = System.IO.File.ReadAllText(System.IO.Path.GetFullPath(System.IO.Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "MainWindow.xaml.cs")));
        int once = main.IndexOf("private void ShowProblemOnce(", StringComparison.Ordinal);
        int end = once < 0 ? -1 : main.IndexOf("_bannerIsProblem = ", once, StringComparison.Ordinal);
        string body = once < 0 || end < 0 ? "" : main[once..end];
        Check(body.Contains("ListeningProblems.ReportKind(kind)") && body.Contains("report: false"),
            "a problem banner is reported once, by its kind, not again by its title");
        // Information banners are not app errors: reported by their title, a microphone being found or a bank asking
        // to approve minutes within ten minutes counted toward the outage email (round 22).
        foreach (string title in new[] { "ShowInAppAlert(\"Microphone found\"", "\"Nothing heard yet\",", "\"Your minutes are almost over\"" })
        {
            int at = main.IndexOf(title, StringComparison.Ordinal);
            int close = at < 0 ? -1 : main.IndexOf(");", at, StringComparison.Ordinal);
            string call = at < 0 || close < 0 ? "" : main[at..close];
            Check(call.Contains("report: false"), $"the {title} banner is not reported as an app error");
        }
        // Speech runs on nova-3 (2026-12-13): Flux misheard a normal speaking voice ("auto Java" for "What is Java?") on a
        // recorded real-voice comparison where nova-3 was right. The engine uses Flux only when the app sets this variable.
        Check(!main.Contains("EnvironmentVariables[\"REPLYSIS_DEEPGRAM_MODEL\"]"),
            "the app does not switch speech to Flux (nova-3 heard a normal voice right, Flux did not)");
        // speech_lag.txt comes from Flux only: on nova-3 the screen upload must not wait on it, or it waits for ever.
        int vn = main.IndexOf("private bool VoiceNeedsTheLine()", StringComparison.Ordinal);
        Check(vn >= 0 && main.IndexOf("if (!SpeechOnFlux) return false;", vn, StringComparison.Ordinal) is int g && g > vn && g < vn + 200
              && main.Contains("private static readonly bool SpeechOnFlux = false;"),
            "on nova-3 the screen upload is not held by a speech timing file only Flux writes");

        return failed;
    }
}
