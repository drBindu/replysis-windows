using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// What Auto decides is a question, and what it sends, for the way people
/// actually talk in interviews and the way Deepgram actually punctuates them.
///
/// From the 2026-09-28 Auto audit, after a tester reported answers arriving
/// minutes late. Each case below was replayed through the shipping rules first
/// and failed before the fix: an acknowledgement in front of the question hid
/// it, a question split at a 300ms pause was sent without its first half, and
/// an answered question could come back when one word of it was revised.
/// </summary>
internal static class AutoQuestionTests
{
    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }
        string N(string s) => PromptBuilder.NormalizeInterviewerQuestion(s);
        bool Q(string s) => AutoTurnRules.IsLikelyCompleteQuestion(N(s));

        // Acknowledgement, then the question
        foreach (var said in new[]
        {
            "Got it. So walk me through your resume.",
            "Great, thanks for that. That's really helpful. Now, walk me through your most recent project.",
            "Alright. So let's talk about your experience with Kubernetes.",
            "That makes sense. I'd like to hear about your biggest achievement.",
            "Okay, cool. And what about your salary expectations?",
            "I'm curious about the migration project you mentioned.",
            "Let's move on to system design. Design a URL shortener.",
            "Talk to me about your strengths and weaknesses.",
        })
            Check(Q(said), $"answered: {said}");
        Check(!N("Got it. So walk me through your resume.").StartsWith("Got it"),
            "the acknowledgement is not sent as part of the question");

        // Split at a pause: the whole question is sent
        Check(N("What is the. Difference between an abstract class and an interface?")
                .StartsWith("What is the Difference"), "a question split after 'the' is rejoined");
        Check(N("Can you walk me. Through your last project?").StartsWith("Can you walk me"),
            "a question split after 'walk me' is rejoined");
        Check(N("Tell me about a time. You disagreed with your manager?").StartsWith("Tell me about a time"),
            "'Tell me about a time.' is not dropped from a behavioural question");
        Check(N("Tell me about yourself. What are your strengths?") == "What are your strengths?",
            "two separate questions are not glued together");

        // The sentence a question points back to stays with it
        Check(N("Your resume says you led a team of six. Walk me through that.") ==
              "Your resume says you led a team of six. Walk me through that.",
            "context kept for 'walk me through that', with its full stop");
        Check(Q("Your resume says you led a team of six. Walk me through that."),
            "a question after one context sentence is answered");
        Check(N("What is Python? And where have you used it?") == "What is Python? And where have you used it?",
            "'and where have you used it' keeps the question 'it' refers to");

        // Not questions, however they end
        foreach (var said in new[]
        {
            "Okay.", "Great, thanks for that.", "That makes sense.", "Mm hmm. Yeah. Okay.",
            "Let me pull up my notes.", "One second, my dog is barking.", "Bear with me.",
        })
        {
            Check(!Q(said), $"not answered: {said}");
            Check(!AutoTurnRules.IsSubstantiveBoundaryUtterance(N(said)),
                $"end-of-speech signal does not make it a question: {said}");
        }
        Check(AutoTurnRules.IsSubstantiveBoundaryUtterance("Your experience with Kubernetes"),
            "a recruiter prompt without a question word still counts at an utterance end");
        Check(AutoTurnRules.IsDirectBoundaryPromptInMixedAudio("Your experience with Kubernetes"),
            "an explicit candidate prompt is recovered at a Practice-mode boundary");
        Check(AutoTurnRules.IsDirectBoundaryPromptInMixedAudio("You mentioned leading the migration"),
            "a candidate-directed follow-up is recovered without punctuation");
        Check(!AutoTurnRules.IsDirectBoundaryPromptInMixedAudio("The team uses Kubernetes every day"),
            "a general statement is not promoted to a Practice-mode question");
        Check(!AutoTurnRules.IsDirectBoundaryPromptInMixedAudio("Let me pull up my notes"),
            "an interviewer aside is not promoted to a Practice-mode question");
        Check(AutoTurnRules.IncompleteQuestionReason("Let me pull up my notes") == "interviewer aside",
            "ignored boundary diagnostics identify asides without storing words");

        // Behavioural openers are not a whole question
        Check(AutoTurnRules.IsBareRequestOpener("Tell me about a time"), "'Tell me about a time' waits for the rest");
        Check(AutoTurnRules.IsBareRequestOpener("Can you tell me about a time when"), "'...a time when' waits for the rest");
        Check(!AutoTurnRules.IsBareRequestOpener("Tell me about a time you failed"), "a full behavioural question is not an opener");
        foreach (var opener in new[] { "What is?", "Why did you?", "How would you?", "Can you?", "And what are?" })
        {
            Check(AutoTurnRules.IsBareQuestionOpener(opener), $"bare question opener waits: {opener}");
            Check(!Q(opener), $"bare question opener is not submitted: {opener}");
            Check(!AutoTurnRules.IsSubstantiveBoundaryUtterance(opener),
                $"an utterance end does not submit a bare opener: {opener}");
        }
        foreach (var complete in new[] { "What is Java?", "Why did you choose Redis?", "How would you scale this?", "Can you introduce yourself?" })
        {
            Check(!AutoTurnRules.IsBareQuestionOpener(complete), $"finished question remains fast: {complete}");
            Check(Q(complete), $"finished question is submitted: {complete}");
        }
        Check(AutoTurnRules.EndsOnJoiningWord("My next question is"), "a question still being spoken is recognised");

        // What was said after the answered question, when the recogniser revised it
        Check(AutoTurnRules.UnconsumedTranscript(
                  "Tell me about the RESTful services? And what about SOAP?",
                  "Tell me about the rest full services") == "And what about SOAP?",
            "a revised word in the answered question does not bring it back");
        Check(AutoTurnRules.UnconsumedTranscript(
                  "Tell me about the RESTful? And what about SOAP?",
                  "Tell me about the rest full") == "And what about SOAP?",
            "a revision that changes the word count still cuts at the question mark");
        Check(AutoTurnRules.UnconsumedTranscript(
                  "Tell me about yourself. Why this company? How do you handle pressure?",
                  "Tell me about yourself. Why this company") == "How do you handle pressure?",
            "earlier questions in a long Auto transcript stay answered");
        Check(AutoTurnRules.UnconsumedTranscript("Hello there", "Tell me about yourself and your background please") ==
              "Hello there", "a fresh transcript after an engine restart is returned whole");
        Check(AutoTurnRules.UnconsumedTranscript("Tell me about the RESTful", "Tell me about the rest full") == "",
            "nothing new yet means nothing new");

        // From the owner's live Practice test (2026-09-28): a film was playing on
        // the computer, and "So what is Java?" got a textbook answer.
        Check(N("So what is Java?") == "What is Java?", "'So' is dropped, so the definition voice applies");
        // Speed test, 2026-11-29: a word from the room landed in front of the interviewer's question.
        Check(N("I Why do you want to work at our company?") == "Why do you want to work at our company?",
            "a stray 'I' from the microphone in front of a question is dropped");
        Check(N("I want to know why you left.") == "I want to know why you left.", "but a sentence that starts with I is kept");

        // Overnight round 2 (2026-11-29): how interviewers really lead into a question. Each of these came out broken,
        // and a broken "what is X" also missed the plain definition voice.
        foreach (var (raw, want) in new[] {
            ("Next one is, what is a deadlock?", "What is a deadlock?"),
            ("Let me ask you this: what is CAP theorem?", "What is CAP theorem?"),
            ("Um, uh, so, like, what is Redis?", "What is Redis?"),
            ("Yeah so basically what is a microservice?", "What is a microservice?"),
            ("So my question is what is Spring Boot?", "What is Spring Boot?"),
            ("Okay, perfect. Thank you. Next, what is dependency injection?", "What is dependency injection?"),
            ("So what is the, uh, the JVM?", "What is the JVM?"),
            ("What's what's the time complexity of quicksort?", "What is the time complexity of quicksort?"),
            ("Hmm, so what's your expected CTC?", "What is your expected CTC?") })
            Check(N(raw) == want, $"lead-in and fillers cleaned: \"{raw}\" -> \"{want}\" (got \"{N(raw)}\")");
        Check(PromptBuilder.DefinitionTerm(N("What's what's the time complexity of quicksort?")) == "time complexity of quicksort",
            "a stutter no longer turns into a nonsense definition term");
        Check(N("I know that that design works, but why?") == "I know that that design works, but why?" ||
              N("I know that that design works, but why?").Contains("design works"), "ordinary sentences keep their words");
        Check(N("And, uh, what about Docker?").StartsWith("And", StringComparison.Ordinal),
            "a joining 'And' stays, for follow-up merging");
        // Independent review, 2026-11-29: small damage from the lead-in list.
        Check(N("Thank you for that. What is Docker?") == "What is Docker?", $"a whole thanks is dropped (got \"{N("Thank you for that. What is Docker?")}\")");
        Check(N("Yes or no, are you open to relocation?").StartsWith("Yes or no", StringComparison.Ordinal),
            $"'Yes or no' keeps its yes (got \"{N("Yes or no, are you open to relocation?")}\")");
        Check(PromptBuilder.DefinitionTerm("What is a for loop?") == "for loop", "'What is a for loop?' is still a definition");
        Check(PromptBuilder.DefinitionTerm("What is Kafka for?") == "", "'What is Kafka for?' asks its purpose");
        Check(AutoTurnRules.CanAskEarly(false, 10, Array.Empty<DateTime>(), DateTime.UtcNow), "early asks are allowed with answers to spare");
        Check(!AutoTurnRules.CanAskEarly(false, 2, Array.Empty<DateTime>(), DateTime.UtcNow), "not with the last two answers");
        Check(AutoTurnRules.CanAskEarly(true, 0, Array.Empty<DateTime>(), DateTime.UtcNow), "an unlimited plan is never short");
        var now0 = DateTime.UtcNow;
        Check(!AutoTurnRules.CanAskEarly(false, 50, new[] { now0.AddSeconds(-55), now0.AddSeconds(-50), now0.AddSeconds(-40), now0.AddSeconds(-30), now0.AddSeconds(-20), now0.AddSeconds(-10) }, now0),
            "at most six early asks a minute, under the server's twelve");
        Check(AutoTurnRules.CanAskEarly(false, 50, new[] { now0.AddMilliseconds(-400) }, now0), "a dropped early ask can be made again for the same question");

        // Owner, 2026-11-29: at the start of a call the candidate's own "Can you hear me?" was answered as a question.
        foreach (string check in new[] { "Can you hear me?", "Hello, can you hear me now?", "Am I audible?", "Can you see my screen?",
                                         "Is my audio okay?", "You're on mute.", "Can everyone hear me?", "Hi, am I clear?",
                                         "Are you able to hear me?", "Could you hear me okay?", "Is my voice clear sir?" })
            Check(!AutoTurnRules.IsLikelyCompleteQuestion(check) && AutoTurnRules.IncompleteQuestionReason(check) == "call check",
                $"call check is not answered: \"{check}\"");
        Check(AutoTurnRules.IsLikelyCompleteQuestion("Can you hear me? Great. Tell me about yourself."),
            "a question after a call check is still answered");
        foreach (string real in new[] { "Can you see yourself in this role?", "Can you hear the difference between latency and throughput?",
                                        "Do you see any risk in that design?", "Is my understanding of your resume correct?" })
            Check(AutoTurnRules.IsLikelyCompleteQuestion(real), $"a real question that sounds similar is answered: \"{real}\"");
        // Round 19: Hinglish requests without a question mark waited for Space in Auto mode.
        foreach (string hi in new[] { "Apna introduction do.", "Apne current project ke baare mein batao.", "Aap job change kyun kar rahe ho",
                                      "Spring Boot mein aapka kitna experience hai", "Aapka notice period kitna hai", "Apne project ka architecture samjhao" })
            Check(AutoTurnRules.IsLikelyCompleteQuestion(N(hi)), $"Hinglish question to the candidate is answered: \"{hi}\"");
        foreach (string chat in new[] { "Tum kya kar rahe ho yaar", "Aap kaise ho", "Accha theek hai", "Haan bhai bolo", "Aapko pani chahiye kya" })
            Check(!AutoTurnRules.IsLikelyCompleteQuestion(N(chat)), $"Hindi side talk is not answered: \"{chat}\"");
        // Round 46: short follow-ups heard without a question mark waited for Space ("Any example", "And the downside").
        foreach (string f in new[] { "Any example", "And the downside", "Any drawbacks", "Can you give me an example", "Any example from your project",
                                     "What are the trade-offs", "How so" })
            Check(AutoTurnRules.IsLikelyCompleteQuestion(N(f)), $"a short follow-up without a question mark is answered: \"{f}\"");
        foreach (string f in new[] { "Why", "How", "Example", "And the team", "Any updates on the build", "For example, an online shop" })
            Check(!AutoTurnRules.IsLikelyCompleteQuestion(N(f)), $"a single word or an unrelated fragment still waits: \"{f}\"");

        // Round 37: round 19 needed a Hindi "you", and most Hinglish technical questions have none, so these waited for
        // Space while "What is Spring Boot" in English is answered at once.
        foreach (string hi in new[] { "Java mein polymorphism kya hai", "REST aur SOAP mein kya difference hai", "Java mein multithreading kaise kaam karta hai",
                                      "Apne baare mein batao", "Reverse a string Python mein likho", "Aapke koi questions hain humare liye",
                                      "OOPs ke concepts explain karo", "Spring Boot kya hota hai", "Binary search Java mein likho",
                                      "HashMap internally kaise kaam karta hai", "Kafka ke baare mein batao" })
            Check(AutoTurnRules.IsLikelyCompleteQuestion(N(hi)), $"Hinglish interview question without 'aap' is answered: \"{hi}\"");
        foreach (string chat in new[] { "Time kya hai", "Abhi time kya hai", "Khana kya hai", "Ye kya hai", "Kya hua", "Scene kya hai bhai",
                                        "Problem kya hai", "Match ka score kya hai", "Isme aur usme kya fark hai", "Movie ke baare mein batao" })
            Check(!AutoTurnRules.IsLikelyCompleteQuestion(N(chat)), $"Hindi side talk is still not answered: \"{chat}\"");

        Check(N("Okay so, tell me about yourself.") == "Tell me about yourself.", "'Okay so,' is dropped");
        Check(N("And where have you used it?").StartsWith("And"), "'And' stays, continuation merging reads it");
        foreach (var line in new[]
        {
            "Two days of counting my fingers.",
            "The dreams just keep getting worse. Every time I close my eyes.",
            "Everyone's safe for themselves.",
            "I have been at the company for five years.",
        })
        {
            Check(!Q(line), $"not answered as a question: {line}");
            Check(!AutoTurnRules.IsSubstantiveBoundaryUtterance(line), $"not answered at an utterance end: {line}");
        }
        Check(Q("I see you led the migration at Amazon."), "a statement aimed at the candidate is still a prompt");
        Check(N("Frame partner sequence Tell me what is Java.") == "Tell me what is Java.",
            "room noise glued in front of a question is dropped");
        Check(Q("Frame partner sequence Tell me what is Java."), "and the question is answered");
        Check(!Q("Sign a sequence frame number g. Handle low. Start point node c."),
            "noise with no question in it is still not a question");
        Check(Q("Your resume mentions Kafka and Spark."), "a statement about their resume is still a prompt");

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "auto questions: all passed" : $"auto questions: {failed} FAILED");
        return failed;
    }
}
