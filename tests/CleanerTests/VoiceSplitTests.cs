using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// Two people on one mic: the owner's real interview, 2026-12-14, was a phone call on speaker beside the laptop. The
/// replays below are what the real engine reported for two recorded one-mic calls (a woman interviewer through a phone
/// speaker, and two men's voices), streamed through Deepgram nova-3 with voice labels: each turn's words, the voice that
/// said most of them, and how many words carried a label. Who really said each turn is from the script.
/// </summary>
internal static class VoiceSplitTests
{
    // Interviewer 0, candidate 1. "I am good." is the one trusted turn the service got wrong.
    private static readonly (string text, int voice, int words, char who)[] WomanOnPhone =
    {
        ("Hi, Pavan.", 0, 2, 'I'),
        ("This is Maxine from CompStac.", 0, 5, 'I'),
        ("How are you doing today?", 0, 5, 'I'),
        ("I am good.", 0, 3, 'C'),
        ("Thank you.", 0, 2, 'C'),
        ("How are you?", 1, 3, 'C'),
        ("Good.", 1, 1, 'I'),
        ("Thanks. Can you tell me a little bit about yourself?", 0, 10, 'I'),
        ("Sure.", 0, 1, 'C'),
        ("For the past two years, I have been building LLM agents that automate manual data work at a bank.", 1, 19, 'C'),
        ("What do you currently do with your bank?", 0, 8, 'I'),
        ("I build MCP servers and retrieval pipelines so the agents can search and write back data safely.", 1, 17, 'C'),
        ("And what are you looking for in your next role?", 0, 10, 'I'),
        ("I am looking for an AI agent engineer role where I can ship production agents.", 1, 15, 'C'),
        ("What is your work authorization in The United States?", 0, 9, 'I'),
        ("And when does it expire?", 0, 5, 'I'),
        ("I am on H1B, and it is valid until 2028.", 1, 10, 'C'),
        ("Are you comfortable working in the office three days a week in New York City?", 0, 15, 'I'),
        ("Yes.", 0, 1, 'C'),
        ("That works for me.", 1, 4, 'C'),
        ("What are your salary expectations?", 0, 5, 'I'),
        ("I am looking for something in line with the market for this role. What would be the next steps in the process?", 1, 22, 'C'),
    };

    // The same call streamed again: the service gave the candidate's greeting and short bits one number (0) and the rest
    // of the candidate another (2). The interviewer kept hers (1).
    private static readonly (string text, int voice, int words, char who)[] WomanOnPhoneAgain =
    {
        ("Hi, Pavan.", 0, 2, 'I'),
        ("This is Maxine from CompStac.", 1, 5, 'I'),
        ("How are you doing today?", 1, 5, 'I'),
        ("I am good.", 0, 3, 'C'),
        ("Thank you.", 0, 2, 'C'),
        ("How are you?", 0, 3, 'C'),
        ("Good.", 0, 1, 'I'),
        ("Thanks. Can you tell me a little bit about yourself?", 1, 10, 'I'),
        ("Sure.", 0, 1, 'C'),
        ("For the past two years, I have been building LLM agents that automate manual data work at a bank.", 2, 19, 'C'),
        ("What do you currently do with your bank?", 1, 8, 'I'),
        ("I build MCP servers and retrieval pipelines so the agents can search and write back data safely.", 2, 17, 'C'),
        ("And what are you looking for in your next role?", 1, 10, 'I'),
        ("I am looking for an AI agent engineer role where I can ship production agents.", 2, 15, 'C'),
        ("What is your work authorization in The United States?", 1, 9, 'I'),
        ("And when does it expire?", 1, 5, 'I'),
        ("I am on H1B, and it is valid until 2028.", 2, 10, 'C'),
        ("Are you comfortable working in the office three days a week in New York City?", 1, 15, 'I'),
        ("Yes.", 0, 1, 'C'),
        ("That works for me.", 2, 4, 'C'),
        ("What are your salary expectations?", 1, 5, 'I'),
        ("I am looking for something in line with the market for this role. What would be the next steps in the process?", 2, 22, 'C'),
    };

    // Two men's voices. A stray third number (2) came once, on a one-word turn.
    private static readonly (string text, int voice, int words, char who)[] TwoMen =
    {
        ("Hi, Yvonne.", 0, 2, 'I'),
        ("This is Maxine from CompStacks. How are you doing today?", 0, 10, 'I'),
        ("I am good. Thank you.", 1, 5, 'C'),
        ("How are you?", 1, 3, 'C'),
        ("Good.", 0, 1, 'I'),
        ("Thanks.", 0, 1, 'I'),
        ("Can you tell me a little bit about yourself?", 0, 9, 'I'),
        ("Sure.", 0, 1, 'C'),
        ("For the past two years, I have been building LLM agents that automate manual data work at a bank.", 1, 19, 'C'),
        ("What do you currently do at your bank?", 0, 8, 'I'),
        ("I build MCP servers and retrieval pipelines so the agents can search and write back data safely.", 1, 17, 'C'),
        ("And what are you looking for in your next role?", 0, 10, 'I'),
        ("I am looking for an AI agent engineer role where I can shift production agents.", 1, 15, 'C'),
        ("What is your work authorization in The United States?", 0, 9, 'I'),
        ("And when does it expire?", 0, 5, 'I'),
        ("I am on H1B, and it is valid until 2028.", 1, 10, 'C'),
        ("Are you comfortable working in the office three days a week in New York? City?", 0, 15, 'I'),
        ("Yes.", 2, 1, 'C'),
        ("That works for me.", 1, 4, 'C'),
        ("What are your salary expectations?", 0, 5, 'I'),
        ("I am looking for something in line with the market for this role. What would be the next steps in the process?", 1, 22, 'C'),
    };

    private sealed record Outcome(List<string> Answered, List<string> CandidateAnswered, List<string> CandidateShown,
                                  List<string> QuestionsMissed);

    /// <summary>Plays a call through VoiceSplit the way the app does: words arrive (held while the split is sure), the turn
    /// ends with its voice, a real question that is not held back is answered, and, if asked, the candidate reads the
    /// answers aloud.</summary>
    private static Outcome Play((string text, int voice, int words, char who)[] call, bool readsAnswersAloud)
    {
        var split = new VoiceSplit();
        var o = new Outcome(new(), new(), new(), new());
        bool interviewerPresent = false;
        bool answeredOnce = false;
        foreach (var t in call)
        {
            split.Heard();
            // While the turn is spoken: shown unless the split is holding it. The candidate's first turn cannot be held: until
            // it ends nothing says a second person is on the mic.
            bool secondVoiceKnown = split.Active;
            if (t.who == 'C' && !split.HoldDisplay && answeredOnce && secondVoiceKnown) o.CandidateShown.Add(t.text);
            string who = split.TurnEnded("candidate", t.voice, t.words);
            if (who == "interviewer") interviewerPresent = true;
            if (t.who == 'C' && who == "interviewer" && t.words >= VoiceSplit.TrustedWords && answeredOnce && secondVoiceKnown)
                o.CandidateShown.Add(t.text);
            bool question = t.text.TrimEnd().EndsWith("?") && t.words >= 3 &&
                            !PromptBuilder.IsGreeting(t.text) && !PromptBuilder.IsSmallTalk(t.text);
            bool heldBack = who == "candidate" && (interviewerPresent || split.Sure) && !split.Unsure;
            if (question && !heldBack)
            {
                o.Answered.Add(t.text);
                if (t.who == 'C') o.CandidateAnswered.Add(t.text);
                split.Answered(split.LastVoice);
                answeredOnce = true;
            }
            else if (question && t.who == 'I') o.QuestionsMissed.Add(t.text);
            if (readsAnswersAloud && t.who == 'C' && t.words >= 8 && answeredOnce) split.ReadBack(split.LastVoice);
        }
        return o;
    }

    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }

        Check(VoiceSplit.Parse("candidate voice=1 words=4") == ("candidate", 1, 4) &&
              VoiceSplit.Parse("interviewer") == ("interviewer", null, VoiceSplit.TrustedWords) &&
              VoiceSplit.Parse("candidate") == ("candidate", null, VoiceSplit.TrustedWords),
            "the engine's SOURCE line gives who, the mic voice and its word count; older lines still read");

        foreach (var (name, call) in new[] { ("woman on a phone speaker", WomanOnPhone), ("the same call again", WomanOnPhoneAgain),
                                             ("two men's voices", TwoMen) })
            foreach (bool reads in new[] { false, true })
            {
                var o = Play(call, reads);
                string how = $"{name}, {(reads ? "reading the answers aloud" : "answering in own words")}";
                Check(o.CandidateAnswered.Count == 0,
                    $"{how}: the candidate's own words are never answered (got: {string.Join(" | ", o.CandidateAnswered)})");
                Check(o.QuestionsMissed.Count == 0,
                    $"{how}: every interviewer question is answered (missed: {string.Join(" | ", o.QuestionsMissed)})");
                Check(o.CandidateShown.Count == 0,
                    $"{how}: once both voices were heard, the candidate's words are never on screen (shown: {string.Join(" | ", o.CandidateShown)})");
            }

        // The next-steps question at the end of the real interview was the candidate's, and the app answered it.
        Check(!Play(WomanOnPhone, false).Answered.Any(q => q.Contains("next steps")),
            "the candidate asking about next steps is not answered");

        // Practising alone (owner: "what if I only ask the question and only speak the answer given by Replysis?").
        {
            var solo = new VoiceSplit();
            Check(solo.TurnEnded("candidate", 0, 9) == "candidate" && !solo.Active, "practising: one voice, nothing changes");
            solo.Answered(solo.LastVoice);
            Check(solo.TurnEnded("candidate", 0, 40) == "candidate" && !solo.Active, "practising: reading the answer aloud, still one voice");
            solo.ReadBack(solo.LastVoice);
            Check(solo.TurnEnded("candidate", 0, 9) == "candidate" && !solo.HoldDisplay, "practising: the next question shows and is answered as before");

            // Even if the service hears one person as two voices, asking and then reading in the same voice turns it off.
            var split = new VoiceSplit();
            split.TurnEnded("candidate", 0, 9); split.Answered(split.LastVoice);
            split.TurnEnded("candidate", 1, 6);   // a stray second number on the same person
            Check(split.Active, "a second voice turns the split on");
            split.TurnEnded("candidate", 0, 30); split.ReadBack(split.LastVoice);
            Check(split.Solo && !split.Active && !split.HoldDisplay && !split.Unsure,
                "practising: the voice that asked also read the answer, so it is one person and the split is off");
            Check(split.TurnEnded("candidate", 1, 9) == "candidate", "practising: after that every turn is as before");
        }

        // An ordinary call with the interviewer on the computer is left exactly as it was.
        {
            var zoom = new VoiceSplit();
            zoom.TurnEnded("interviewer", null, 9);
            zoom.TurnEnded("candidate", 0, 12);
            zoom.TurnEnded("candidate", 1, 6);   // a lagging label on the candidate's own mic
            zoom.Answered(1);
            Check(zoom.TurnEnded("candidate", 1, 8) == "candidate" && !zoom.Active && !zoom.HoldDisplay,
                "the interviewer on the computer: the voice split stays off");
            var later = DateTime.UtcNow.AddMinutes(11);
            zoom.Clock = () => later;
            zoom.TurnEnded("candidate", 0, 12);
            Check(zoom.Active, "ten quiet minutes from the computer and two mic voices: the split may turn on");
        }

        // Voice numbers start again on every speech connection.
        {
            var split = new VoiceSplit();
            split.TurnEnded("candidate", 0, 9); split.Answered(split.LastVoice);
            split.TurnEnded("candidate", 1, 9);
            Check(split.TurnEnded("candidate", 0, 9) == "interviewer", "learned: the voice whose question was answered is the interviewer");
            split.Reset();
            Check(split.TurnEnded("candidate", 0, 9) == "candidate" && !split.Active, "a new connection starts again");
        }

        // A read-back overrides a wrong guess: the candidate's question answered first, then the candidate read it aloud.
        {
            var split = new VoiceSplit();
            split.TurnEnded("candidate", 1, 9);
            split.TurnEnded("candidate", 0, 9); split.Answered(split.LastVoice);   // voice 0 asked, and was answered
            split.TurnEnded("candidate", 1, 30); split.ReadBack(split.LastVoice);  // voice 1 read the answer aloud
            Check(split.TurnEnded("candidate", 0, 9) == "interviewer" && split.TurnEnded("candidate", 1, 9) == "candidate",
                "the voice that reads the answer aloud is the candidate");
            split.Answered(1);
            Check(split.TurnEnded("candidate", 1, 9) == "candidate", "a read-back is not undone by a later answer");
        }

        // Both people known: a third number is nobody, not the interviewer.
        {
            var split = new VoiceSplit();
            split.TurnEnded("candidate", 1, 9); split.Answered(split.LastVoice);
            split.TurnEnded("candidate", 2, 19); split.ReadBack(split.LastVoice);
            Check(split.TurnEnded("candidate", 0, 4) == "unknown", "both known: a third voice number is nobody");
            Check(split.TurnEnded("candidate", 1, 9) == "interviewer" && split.TurnEnded("candidate", 2, 9) == "candidate",
                "and the two known voices keep their places");
        }

        // A short bit carries the previous speaker's label: once learned it counts as nobody, and is held off the screen.
        {
            var split = new VoiceSplit();
            split.TurnEnded("candidate", 0, 9); split.Answered(split.LastVoice);
            split.TurnEnded("candidate", 1, 12);
            split.Heard();
            Check(split.TurnEnded("candidate", 0, 1) == "unknown" && split.HoldDisplay && split.LastVoice is null,
                "\"Sure.\" with the interviewer's label: nobody, nothing learned, not shown");
            split.Heard();
            Check(split.TurnEnded("candidate", 0, 9) == "interviewer" && !split.HoldDisplay,
                "the interviewer's next question is shown once her turn ends");
        }

        Console.WriteLine(failed == 0 ? "voice split: all passed" : $"voice split: {failed} FAILED");
        return failed;
    }
}
