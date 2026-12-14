using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace InterviewCopilot
{
    public static class PromptBuilder
    {
        // ── Per-session conversation history (max 80 turns = full interview) ──
        private static readonly List<(string Q, string A)> History = new();
        private const int MaxHistoryTurns = 20;
        private const int MaxHistoryQuestionChars = 4_000;
        private const int MaxHistoryAnswerChars = 8_000;
        private const int MaxPromptHistoryTurns = 12;

        // ── Topics + companies already used this session ──────────────────────
        private static readonly HashSet<string> CoveredTopics =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> MentionedExamples =
            new(StringComparer.OrdinalIgnoreCase);

        // ── UI context — set by MainWindow before each request ────────────────
        public static string LiveHints   { get; private set; } = "";
        public static string CompanyName { get; private set; } = "";
        public static string JobDesc     { get; private set; } = "";

        // What the candidate is looking for. Set from the setup panel, and empty
        // whenever they left the field alone, so an unanswered field never turns
        // into a confident answer.
        public static string WorkType       { get; set; } = "";
        public static string WorkAuth       { get; set; } = "";
        public static string Availability   { get; set; } = "";
        public static string WorkLocation   { get; set; } = "";
        public static string PayExpectation { get; set; } = "";
        public static string NoticePeriod   { get; set; } = "";   // India
        public static string OffersInHand   { get; set; } = "";   // India

        private static bool HasScreeningPrefs =>
            !string.IsNullOrWhiteSpace(WorkType) || !string.IsNullOrWhiteSpace(WorkAuth) ||
            !string.IsNullOrWhiteSpace(Availability) || !string.IsNullOrWhiteSpace(WorkLocation) ||
            !string.IsNullOrWhiteSpace(PayExpectation) || !string.IsNullOrWhiteSpace(NoticePeriod) ||
            !string.IsNullOrWhiteSpace(OffersInHand);

        /// <summary>
        /// The answers to the questions a recruiter opens with, which no resume
        /// carries: work type, authorization, notice period, location, pay.
        ///
        /// Asked "C2C, W2 or full time?" with none of this, the model produced
        /// a paragraph about wanting to grow. That reads as dodging a direct
        /// question, and it is the first thing a screener writes down.
        ///
        /// Only fields the candidate actually filled in appear here. A blank one
        /// is deliberately left out, so the answer stays honestly vague rather
        /// than inventing a rate or a visa status on their behalf.
        /// </summary>
        private static void AppendScreeningPrefs(StringBuilder sb)
        {
            if (!HasScreeningPrefs) return;

            sb.AppendLine("WHAT THIS CANDIDATE IS LOOKING FOR (they told us; treat as fact):");
            if (!string.IsNullOrWhiteSpace(WorkType))
                sb.AppendLine($"Work type: {Truncate(WorkType, 60)}");
            if (!string.IsNullOrWhiteSpace(WorkAuth))
                sb.AppendLine($"Work authorization: {Truncate(WorkAuth, 60)}");
            if (!string.IsNullOrWhiteSpace(Availability))
                sb.AppendLine($"Can start: {Truncate(Availability, 40)}");
            if (!string.IsNullOrWhiteSpace(WorkLocation))
                sb.AppendLine($"Location: {Truncate(WorkLocation, 60)}");
            // "Expected pay", not "Pay": labelled "Pay", "18 LPA" was said as the current CTC (round 43).
            if (!string.IsNullOrWhiteSpace(PayExpectation))
                sb.AppendLine($"Expected pay (what they want next, not their current pay): {Truncate(PayExpectation, 120)}");
            if (!string.IsNullOrWhiteSpace(NoticePeriod))
                sb.AppendLine($"Notice period: {Truncate(NoticePeriod, 40)}");
            if (!string.IsNullOrWhiteSpace(OffersInHand))
                sb.AppendLine($"Other offers: {Truncate(OffersInHand, 60)}");
            sb.AppendLine();
            // Round 40: this used to give an example answer, "I'm looking for C2C, and I can start in two weeks", and the live
            // model said it word for word to "Are you okay with C2C?" with Full time chosen, start date and all.
            sb.AppendLine("Asked any of these, lead with the answer from the lines above in the");
            sb.AppendLine("first few words, in one or two short sentences, then one short line of");
            sb.AppendLine("flexibility only if it is true. Do not open with a paragraph about growth;");
            sb.AppendLine("a screener asked a direct question and is waiting to tick a box.");
            sb.AppendLine("When the question names a different option from the one listed, say the");
            sb.AppendLine("listed one plainly; never agree to the other or call yourself open to it.");
            sb.AppendLine("Only for a field with no line above: never name one, say it is open or ask");
            sb.AppendLine("what the role offers. Never invent a rate, a visa status, a start date or");
            sb.AppendLine("a notice period.");
            sb.AppendLine();
        }

        public static void SetContext(string hints, string company, string job)
        {
            LiveHints   = Truncate(hints?.Trim()   ?? "", 4_000);
            CompanyName = Truncate(company?.Trim() ?? "", 512);
            JobDesc     = Truncate(job?.Trim()     ?? "", 4_000);
        }

        public static bool IsBehavioral(string q) => DetectType(q) == QuestionType.Behavioral;

        // ── LOCKED FACTS: first answer for each topic wins, never changes ─────
        private static readonly Dictionary<string, string> LockedFacts =
            new(StringComparer.OrdinalIgnoreCase);

        // ── Fact extraction patterns ──────────────────────────────────────────
        // (factKey, question trigger words, answer keywords to detect)
        private static readonly (string Key, string[] QTriggers, string[] AKeywords)[] FactPatterns =
        {
            ("best_language",
                new[] { "language", "lang", "favorite lang", "best lang", "strongest lang",
                        "code in", "coding language", "programming language" },
                new[] { "Python", "Java", "JavaScript", "TypeScript", "Go", "Golang", "Rust",
                        "C#", "C++", "Kotlin", "Swift", "Ruby", "PHP", "Scala", "Dart" }),

            ("years_experience",
                new[] { "years", "experience", "how long", "long have you", "how many year",
                        "total experience" },
                new[] { "1 year", "2 year", "3 year", "4 year", "5 year", "6 year",
                        "1.5", "2.5", "3.5", "4.5", "half a year", "one year", "two year",
                        "three year", "four year", "five year" }),

            ("current_employer",
                new[] { "current company", "current employer", "where do you work",
                        "currently work", "working now", "current job", "current role" },
                new[] { "Renasant", "Wipro", "Google", "Microsoft", "Amazon", "Apple",
                        "Meta", "Netflix", "Uber", "Airbnb", "Stripe" }),

            ("salary_expectation",
                new[] { "salary", "compensation", "pay", "ctc", "how much",
                        "expected salary", "rate expectation", "pay expectation" },
                new[] { "$", "k ", "thousand", "lakh", "USD" }),

            ("best_strength",
                new[] { "strength", "best at", "strongest", "excel at", "good at",
                        "top skill", "superpower" },
                new[] { "Java", "Python", "leadership", "problem solving", "architecture",
                        "backend", "frontend", "DevOps", "cloud", "communication" }),

            ("education",
                new[] { "education", "degree", "study", "university", "college",
                        "school", "master", "bachelor", "graduate" },
                new[] { "Bachelor", "Master", "MS", "BS", "PhD", "B.Tech", "M.Tech",
                        "Computer Science", "Engineering", "Roosevelt" }),

            ("relocation",
                new[] { "relocat", "move", "open to moving", "willing to move" },
                new[] { "yes", "no", "absolutely", "open to", "not willing" }),

            ("visa_status",
                new[] { "visa", "stem opt", "work authorization", "sponsorship",
                        "authorized to work", "citizen", "green card", "h1b", "h-1b" },
                new[] { "STEM OPT", "H-1B", "citizen", "green card", "EAD", "F-1" }),

            ("start_date",
                new[] { "start date", "when can you start", "notice period",
                        "available to join", "earliest start", "join us" },
                new[] { "week", "month", "immediately", "right away", "2 weeks",
                        "4 weeks", "30 days" }),
        };

        // =====================================================================
        // PUBLIC API
        // =====================================================================

        /// <summary>
        /// Replaces a fenced code block with a note that one was given.
        ///
        /// Every prompt carries the last few turns, and a coding answer puts its
        /// whole solution in there — so a behavioural question asked after one
        /// arrives at the model with sixty lines of C++ attached, which it does
        /// not need and which is charged for on every request from then on. On
        /// an allowance of eight thousand tokens a minute that is not a rounding
        /// error.
        ///
        /// The most recent turn keeps its code, because "can you optimise that?"
        /// is a real follow-up and needs the thing being optimised. Older turns
        /// keep only the fact that code was given, which is all the continuity
        /// they were providing.
        /// </summary>
        private static readonly Regex HistoryCodeBlock =
            // 2026-12-10: written with real line breaks inside the verbatim string, this needed a carriage return that
            // cleaned answers never have, so old code was never collapsed and every later prompt carried it.
            new(@"```[A-Za-z0-9+#_-]*\r?\n.*?(?:```|$)",
                RegexOptions.Singleline | RegexOptions.Compiled);

        private static string CollapseCode(string answer) =>
            HistoryCodeBlock.Replace(answer, "[code given]").Trim();

        /// <summary>The format line for a question already answered in the turns the model sees.</summary>
        internal const string AskedAgainFormat =
            "ASKED AGAIN: this exact question was already answered above, so never give that answer again. 1 or 2 short " +
            "sentences. The first words must be a natural lead-in such as \"Sure, in short,\" or \"Like I said,\", then the " +
            "same facts in new words. Never repeat a sentence or any run of five words from the earlier answer.";

        /// <summary>The same for a one-fact answer (work status, pay, notice), whose own rules follow it.</summary>
        internal const string AskedAgainFactFormat =
            "ASKED AGAIN: this exact question was already answered above. The first words must be \"Like I mentioned,\", then " +
            "the same fact in new words.";

        // Words that frame a question rather than say what it is about. Where the call is (the United States) is framing too:
        // "What is your work authorization in the United States?" and "What is your visa status?" are one question.
        private static readonly HashSet<string> QuestionFrame = new(StringComparer.Ordinal)
        {
            "a", "an", "the", "and", "or", "so", "of", "in", "on", "at", "to", "for", "with", "about", "from", "by", "as", "is",
            "are", "was", "were", "be", "been", "do", "does", "did", "can", "could", "would", "will", "should", "may", "might",
            "you", "your", "yours", "yourself", "me", "my", "i", "we", "us", "our", "it", "its", "this", "that", "there", "what",
            "whats", "how", "please", "tell", "little", "bit", "just", "again", "once", "more", "okay", "ok", "sure", "now",
            "current", "currently", "right", "united", "states", "usa", "america", "here", "also", "sorry", "repeat", "say",
            "go", "ahead", "give", "quick", "brief", "briefly", "some", "kind", "like", "um", "uh", "hmm", "yeah", "yes", "no",
        };

        private static HashSet<string> QuestionTopic(string question)
        {
            string t = " " + Regex.Replace((question ?? "").ToLowerInvariant(), @"[^a-z0-9 ]+", " ") + " ";
            t = Regex.Replace(t, @" (?:work authori[sz]ation|work status|visa status|immigration status|work permit|visa) ", " workstatus ");
            t = Regex.Replace(t, @" (?:introduce yourself|about yourself|walk me through your (?:background|resume)) ", " yourself_intro ");
            var words = new HashSet<string>(t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !QuestionFrame.Contains(w)),
                                            StringComparer.Ordinal);
            return words;
        }

        /// <summary>The same question as one already answered: the same topic words, or nearly (three in four shared).
        /// "Tell me about yourself" and "Can you tell me a little bit about yourself?" are one question; "What is Kafka?" and
        /// "How did you use Kafka?" are not.</summary>
        internal static bool SameQuestion(string a, string b)
        {
            var x = QuestionTopic(a); var y = QuestionTopic(b);
            if (x.Count == 0 || y.Count == 0) return false;
            int shared = x.Count(y.Contains);
            return shared == x.Count && shared == y.Count || (double)shared / (x.Count + y.Count - shared) >= 0.75;
        }

        /// <summary>The question was already answered in one of the turns the model is shown.</summary>
        internal static bool IsAskedAgain(string question) =>
            History.TakeLast(4).Any(h => SameQuestion(h.Q, question));

        public static void AddToHistory(string question, string answer)
        {
            question = TruncateKeepingEnd(question, MaxHistoryQuestionChars);
            answer = Truncate(answer, MaxHistoryAnswerChars);

            // The turn that was most recent becomes an older turn now, so its
            // code is collapsed as this one arrives.
            if (History.Count > 0)
            {
                var (previousQuestion, previousAnswer) = History[^1];
                History[^1] = (previousQuestion, CollapseCode(previousAnswer));
            }

            History.Add((question, answer));
            if (History.Count > MaxHistoryTurns) History.RemoveAt(0);
            TrackCoveredContent(question + " " + answer);
            // Don't try to extract personal facts from screen analysis entries
            if (!question.Contains("screen", StringComparison.OrdinalIgnoreCase))
                ExtractAndLockFacts(question, answer);
        }

        /// <summary>
        /// Returns true if the most recent history entry was a screen analysis.
        /// Used to inject "you just analyzed the screen" context into the next question.
        /// </summary>
        public static bool LastEntryWasScreenAnalysis()
        {
            if (History.Count == 0) return false;
            return History[^1].Q.Contains("screen", StringComparison.OrdinalIgnoreCase);
        }

        public static void ClearHistory()
        {
            History.Clear();
            CoveredTopics.Clear();
            MentionedExamples.Clear();
            LockedFacts.Clear();
            LiveHints = "";  // hints reset each session; company/job persist
        }

        // Phrases that mean the answer is on the screen rather than in the words.
        //
        // An interviewer sharing a coding problem says "have a look at this" and
        // then stops talking. Everything needed to answer is on the screen and
        // almost none of it is in the sentence, so sending the sentence alone to a
        // text model produces confident nonsense, which is the worst possible
        // output in the middle of an interview.
        private static readonly string[] ScreenReferencePhrases =
        {
            "on the screen", "on my screen", "on your screen", "on screen",
            "look at this", "look at the screen", "have a look", "take a look",
            // "do you see" and "can you see" were here, and "How do you see a role
            // like this fitting into that path?" went to the screen reader in a
            // real interview, which answered with template text. They are matched
            // below only when they point at something, not at a role or a future.
            "you can see",
            "sharing my screen", "share my screen", "shared my screen",
            "in front of you", "shown here", "displayed here", "up on the",
            "solve this", "fix this", "debug this", "explain this",
            "this code", "this error", "this problem", "this question",
            "this diagram", "this snippet", "this function", "this output",
            "what is this", "what's this", "read this", "walk me through this",
            // "What website is open now?" answered "I'm not able to see which
            // website is open" — a text model honestly saying it was never
            // shown a picture, because none of the phrases above cover asking
            // what is currently open or visible rather than pointing at it.
            "website is open", "website open", "what website", "which website",
            "what tab", "which tab", "what app", "which app", "what application",
            "what program", "what's open", "what is open", "currently open",
            "currently on your screen", "in your browser", "in your editor",
            "in your ide", "what ide", "which ide",
        };

        /// <summary>
        /// Questions about the person, which no screenshot can help with.
        ///
        /// While Watch Screen is on, every question was going through the screen
        /// path, so "which language do you prefer?" came back as an answer about
        /// a code editor. That is a non-answer, it costs the tokens of reading a
        /// picture nobody asked about, and it quietly tells the interviewer that
        /// something is looking at the screen.
        /// </summary>
        private static readonly string[] PersonalQuestionPhrases =
        {
            "tell me about yourself", "about yourself", "walk me through your",
            "your experience", "your background", "your resume", "your cv",
            "your strength", "your weakness", "your biggest", "your greatest",
            "why do you want", "why are you leaving", "why did you leave",
            "where do you see yourself", "your career", "your goal",
            "do you prefer", "which language do you", "favourite", "favorite",
            "how are you", "salary", "expectation", "notice period",
            "c2c", "w2", "full time", "relocat", "visa", "sponsor",
            "any questions for", "tell me a time", "tell me about a time",
            "have you worked with", "how many years", "comfortable with",
        };

        /// <summary>
        /// True when the question is plainly about the candidate. Deliberately
        /// narrow: anything it is unsure about stays on the screen path, because
        /// while a screen is being shared most questions really are about it.
        /// </summary>
        public static bool IsPersonalQuestion(string question)
        {
            if (string.IsNullOrWhiteSpace(question)) return false;
            if (RefersToScreen(question)) return false;   // "this code" wins

            string q = question.ToLowerInvariant();
            foreach (string phrase in PersonalQuestionPhrases)
                if (q.Contains(phrase, StringComparison.Ordinal)) return true;

            return false;
        }

        /// <summary>
        /// Whether a question is about what is on screen rather than about the
        /// candidate. When it is, the screenshot is the question, and answering
        /// from the transcript alone cannot work however good the model is.
        /// </summary>
        /// <summary>
        /// Anyone naming the screen with a determiner in front of it.
        ///
        /// The phrase list below could not do this. It carried "on my screen"
        /// and not "in my screen", so "what is there in my screen now, you tell
        /// me" was answered by a text model explaining it has no access to the
        /// user's computer — the single worst answer the product can give,
        /// because it says out loud that something was expected to be looking.
        /// A list of exact phrases will always be one preposition short of what
        /// somebody actually said.
        ///
        /// The determiner is what keeps this safe. Bare "screen" is interview
        /// vocabulary — a phone screen, a technical screen, a recruiter screen
        /// are all conversations, not displays — and matching it would send a
        /// screenshot every time somebody described the hiring process. "My
        /// screen", "the screen", "this screen" are not ambiguous in the same
        /// way.
        /// </summary>
        private static readonly Regex NamesTheScreen =
            new(@"\b(?:my|your|the|this|that)\s+screens?\b", RegexOptions.Compiled);

        private static readonly Regex SeesSomething = new(
            @"\b(?:can|do|could) you see (?:this|that|it|what i|anything|my|the (?:code|error|output|diagram|question|page|window|chart|problem))\b" +
            @"(?!\s+(?:role|position|job|team|company|opportunity|as|fitting|working|going|yourself))" +
            @"|\bwhat do you see\b(?!\s+(?:yourself|as|in|for|when))",
            RegexOptions.Compiled);

        public static bool RefersToScreen(string question)
        {
            if (string.IsNullOrWhiteSpace(question)) return false;

            string q = question.ToLowerInvariant();
            foreach (string phrase in ScreenReferencePhrases)
                if (q.Contains(phrase, StringComparison.Ordinal)) return true;

            return NamesTheScreen.IsMatch(q) || SeesSomething.IsMatch(q);
        }

        public static bool IsGreeting(string q)
        {
            string t = q.Trim().ToLower().Trim('.', '!', '?', ',', ' ');
            if (t is "hi" or "hello" or "hey" or "hi there" or
                "good morning" or "good afternoon" or "good evening" or
                "greetings" or "hey there")
                return true;

            // Catch Speechmatics repetition artifacts like "hello hello", "hi hi", "hey hey hey".
            string[] baseGreetings = { "hi", "hello", "hey", "greetings" };
            var words = t.Split(' ')
                         .Select(w => new string(w.Where(char.IsLetter).ToArray()))
                         .Where(w => w.Length > 0)
                         .ToArray();
            if (words.Length >= 1 && words.Length <= 4 && words.All(w => baseGreetings.Contains(w)))
                return true;
            return false;
        }

        /// <summary>The pleasantries themselves, matched and then subtracted.</summary>
        private static readonly string[] SmallTalkPhrases =
        {
            "how are you", "how's it going", "how is it going", "how you doing",
            "how have you been", "how is your day", "how's your day",
            "how was your day", "how is your evening", "how's your evening",
            "how is your night", "nice to meet", "thanks for coming",
            "pleasure to meet",
            // "What's up?" is how many people open a call. It used to reach the model, which answered it as a question about
            // the Unix "up" command (seen live: a paragraph on process tables in reply to "Hello. What's up?").
            "what's up", "whats up", "what is up", "wassup", "what's new", "what's going on", "how's everything",
            "how is everything", "how are things", "how's life", "good to see you", "nice to see you",
            "good to meet", "great to meet", "hope you're doing well", "hope you are doing well",
        };

        /// <summary>
        /// Words that can trail a pleasantry without making it a question.
        ///
        /// Deliberately generous: a word wrongly listed here costs a canned
        /// reply to chit-chat, and a word wrongly missing costs the model a
        /// round trip. Only one of those is visible to an interviewer.
        /// </summary>
        private static readonly HashSet<string> PleasantryFiller = new(StringComparer.Ordinal)
        {
            "hi", "hello", "hey", "there", "greetings",
            "good", "great", "fine", "well", "ok", "okay", "alright",
            "morning", "afternoon", "evening", "night", "day", "today",
            "you", "your", "yours", "yourself", "u", "i", "im", "me", "my",
            "we", "us", "it", "its", "and", "so", "too", "very", "much",
            "thanks", "thank", "thankyou", "welcome", "please",
            "sir", "maam", "madam", "mam",
            "am", "are", "is", "was", "be", "been", "doing", "do", "did",
            "how", "hope", "glad", "happy", "nice", "meet", "meeting",
            "pleasure", "coming", "come", "in", "for", "to", "the", "a", "an",
            "yeah", "yes", "yep", "no", "um", "uh", "er", "oh", "hmm",
            "see", "everything", "things", "life", "hope", "re",
        };

        public static bool IsSmallTalk(string q)
        {
            // A speech recogniser may write the curly apostrophe; the phrases above use the straight one.
            string t = q.Trim().ToLower().Replace('\u2019', '\'');

            // Only treat as pure small talk when the whole utterance is SHORT. A real
            // interview question that merely contains "how are you" (or follows a
            // greeting in the same breath) must never get the canned small-talk reply.
            if (t.Length > 60) return false;

            bool hasSmallTalk = SmallTalkPhrases.Any(t.Contains);
            if (!hasSmallTalk) return false;

            // Take the pleasantry away and see whether anything is left standing.
            //
            // This used to be a list of about twenty words - what, why, java,
            // python, code - that a question had to contain to escape being
            // treated as chit-chat. "How are you handling state in React?"
            // contains none of them, is under sixty characters, and matched
            // "how are you", so it was answered with "Doing really well,
            // thanks! Excited to be here" while the panel waited. So were "How
            // are you deploying to AWS?" and "Nice to meet you, shall we start
            // with your background?".
            //
            // A list can only name the technologies somebody thought of on the
            // day. Subtracting asks the question the code actually cares about:
            // after the greeting, the pleasantry and the filler are removed, did
            // the interviewer say anything else? If they did, it is a question,
            // whatever it happens to be about.
            string stripped = t;
            foreach (var phrase in SmallTalkPhrases)
                stripped = stripped.Replace(phrase, " ");

            var leftovers = stripped
                .Select(c => char.IsLetterOrDigit(c) ? c : ' ')
                .Aggregate(new StringBuilder(), (sb, c) => sb.Append(c))
                .ToString()
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(w => !PleasantryFiller.Contains(w))
                .ToArray();

            // Anything substantive left means they asked something.
            return leftovers.Length == 0;
        }

        // Round 25 (2026-11-30): one line answered every greeting ("Hey, great to be here, really looking forward to this
        // conversation!") and one every pleasantry ("Doing really well, thanks! Excited to be here and learn more about the
        // role."), so "Nice to meet you." was answered "Doing really well". These are the first words of every interview,
        // read aloud: each now fits what was said, calmly.
        public static string GetGreetingResponse(string greeting = "")
        {
            var time = Regex.Match((greeting ?? "").ToLowerInvariant(), @"\bgood (morning|afternoon|evening)\b");
            return time.Success ? $"Good {time.Groups[1].Value}, thank you for having me." : "Hi, thank you for having me.";
        }

        public static string GetSmallTalkResponse(string said = "")
        {
            string t = (said ?? "").ToLowerInvariant();
            if (Regex.IsMatch(t, @"\b(?:nice|pleasure|good|great) to meet\b")) return "Nice to meet you too.";
            if (Regex.IsMatch(t, @"\b(?:good|nice|great) to see you\b")) return "Good to see you too.";
            if (Regex.IsMatch(t, @"\bthanks? (?:you )?for (?:coming|joining|having)")) return "Thank you for having me.";
            if (Regex.IsMatch(t, @"\bhope you(?:'re| are) doing well\b")) return "I am, thank you. I hope you are too.";
            if (Regex.IsMatch(t, @"\bhow (?:is|was|'s) your (?:day|evening|night|morning|week)\b")) return "It's been good, thank you. How about yours?";
            return "I'm doing well, thank you. How are you?";
        }

        /// <summary>
        /// A turn with nothing to answer: the interviewer holding ("Give me a moment", "Let me check something", "I'm just
        /// taking notes"), acknowledging ("Got it", "Okay, interesting") or checking the call ("Can you see my screen now?").
        /// Sent to the model after Space, 3 of 10 came back empty or with only MORE TO SAY, shown as "No answer was returned"
        /// and charged, and "Can you see my screen now?" got "No, I can't see your screen" (round 24, 2026-11-30). Answered
        /// here instead, only when the whole turn is that and nothing else follows.
        /// </summary>
        internal static bool TryGetHoldResponse(string question, out string reply)
        {
            reply = "";
            string t = Regex.Replace((question ?? "").ToLowerInvariant(), @"\s+", " ").Trim();
            if (t.Length == 0) return false;
            if (HoldTurn.IsMatch(t)) { reply = "Sure, take your time."; return true; }
            if (t.Contains('?') && !AutoTurnRules.IsCallCheck(t)) return false;
            if (AutoTurnRules.IsCallCheck(t) && Regex.Matches(t, @"[\p{L}\p{N}']+").Count <= 9)
            {
                reply = Regex.IsMatch(t, @"\b(?:see|screen|share)\b") ? "Yes, I can see your screen."
                      : Regex.IsMatch(t, @"\b(?:hear|audible|voice|sound|audio|mute)\b") ? "Yes, I can hear you clearly."
                      : "Yes, all good on my side.";
                return true;
            }
            if (IsAcknowledgement(t)) { reply = Regex.IsMatch(t, @"\bthank") ? "Thank you." : "Sure."; return true; }
            return false;
        }

        private static readonly Regex HoldTurn = new(
            @"^(?:(?:okay|ok|alright|sure|so|yeah|right|sorry)[,.!]?\s+)*(?:" +
            @"(?:give me|just|wait|one|hold on)\s*(?:a|one)?\s*(?:moment|second|sec|minute|min)|hold on|bear with me|" +
            @"let me (?:quickly |just )?(?:check|look|see|pull|find|share|open|get|note|write)\b(?:[^?.!]{0,40})|" +
            @"(?:i'?m|i am) (?:just )?(?:taking|making|writing) (?:a few |some )?notes)" +
            @"(?:\s+(?:please|quickly|here|there|now|real quick|a second|a moment))?[,.!]*$", RegexOptions.Compiled);

        /// <summary>
        /// Words that begin a genuine question or task. When one appears AFTER a
        /// closing phrase, the turn did not end there.
        ///
        /// Checked on the words after the phrase, never on the whole turn and
        /// never by sentence punctuation, which speech recognition often drops:
        /// "does that answer your question so how would you test this service"
        /// arrives with no punctuation at all, and a recap that mentions earlier
        /// questions must not stop a final thank-you from counting.
        /// </summary>
        private static readonly Regex RequestCue = new(
            @"\b(how|what|why|when|where|which|who|can you|could you|would you|will you|" +
            @"tell me|tell us|walk me|walk us|explain|describe|design|write|implement|" +
            @"build|create|solve|show me|let's|let us)\b",
            RegexOptions.Compiled);

        private static bool RequestFollows(string t, int phraseEnd) =>
            phraseEnd < t.Length && RequestCue.IsMatch(t, phraseEnd);

        /// <summary>
        /// "Is there another angle on the role, the tech, or the team that you'd
        /// like me to focus on?" is a repeat invitation. "What other angle would
        /// you take to reduce the latency?" is a technical question. The difference
        /// is that the first is about the role or team and asks what to focus on.
        /// </summary>
        private static readonly Regex AnotherAngleOnRole = new(
            @"\banother angle\b[^?.!]{0,60}\b(role|team|company|position|job|tech|product)\b" +
            @"[^?.!]{0,60}\b(focus on|like to know|want to know|like me to cover)\b",
            RegexOptions.Compiled);

        /// <summary>
        /// True when the interviewer has handed the conversation to the candidate
        /// for questions, or is checking whether an earlier candidate question was
        /// answered. These are closing turns, not invitations to give another
        /// resume answer.
        /// </summary>
        internal static bool IsCandidateQuestionInvitation(string question)
        {
            string t = Regex.Replace(question ?? "", @"\s+", " ").Trim().ToLowerInvariant();
            if (t.Length == 0) return false;

            string[] invitations =
            {
                "do you have any questions", "have any questions for me",
                "have any questions for us", "any questions for me", "any questions for us",
                "are there any questions", "is there any questions", "is there any question you have",
                "is there any question do you have", "any question you have",
                "do you still have questions", "do you have still questions", "still have any questions",
                "any other questions", "anything you'd like to ask", "anything you would like to ask",
                "anything you want to ask", "is there anything you want to ask",
                "anything else you'd like to ask", "anything else you would like to ask",
                "what questions do you have", "what else would you like to know",
                "what else do you want to know", "what else do you want to ask",
                // Not "what other angle" or "would you like me to focus on":
                // those are ordinary technical questions ("What other angle
                // would you take to reduce the latency?") and were being
                // answered with a fixed sign-off.
                "is that the level of detail", "did that answer your question",
                "does that answer your question", "did that cover your question",
                "does that cover your question", "do you want me to go deeper",
                "would you like me to go deeper", "want me to go a bit deeper",
                "want me to go deeper", "do you want more detail",
            };

            // Find where the last invitation phrase ends, then ask whether a real
            // question or task follows it. Splitting on sentence punctuation was
            // not enough: "does that answer your question so how would you test
            // this service" arrives unpunctuated and got a fixed wrap-up reply.
            int end = -1;
            foreach (string phrase in invitations)
            {
                int at = t.LastIndexOf(phrase, StringComparison.Ordinal);
                if (at >= 0) end = Math.Max(end, at + phrase.Length);
            }
            Match angle = AnotherAngleOnRole.Match(t);
            if (angle.Success) end = Math.Max(end, angle.Index + angle.Length);
            // The list above names exact phrases, and an interviewer's wording is
            // never on it: tested against twenty ordinary ways of asking, it caught
            // seven. "Any more questions?", "Any final questions?", "Do you want to
            // ask anything else?" all reached the model, which asked yet another
            // question, and a candidate who keeps asking questions on cue is the
            // clearest sign that something is answering for them.
            foreach (Match m in InvitationPattern.Matches(t))
                end = Math.Max(end, m.Index + m.Length);

            return end >= 0 && !RequestFollows(t, end);
        }

        /// <summary>
        /// Detects a real sign-off. A final thank-you used to be treated as a new
        /// interview question, which produced a long technical answer after the
        /// interviewer had already closed the call.
        /// </summary>
        private static readonly Regex MySideDone = new(
            @"\b(?:(?:that'?s|thats|that is) all(?: (?:from|on) my (?:side|end))?|(?:that'?s|thats|that is) it (?:from|on) my (?:side|end)|" +
            @"nothing (?:more|else) from my (?:side|end)|(?:those|these) (?:were|are) all (?:my|the) questions|that'?s all i (?:had|have)|" +
            @"we(?:'re| are) done for (?:today|now))\b", RegexOptions.Compiled);

        internal static bool IsInterviewEndStatement(string question)
        {
            string t = Regex.Replace(question ?? "", @"\s+", " ").Trim().ToLowerInvariant();
            if (t.Length == 0) return false;

            // Strong closings end the interview unless a question follows them.
            // "We'll be in touch with next steps, but first can you explain your
            // testing approach?" returned a goodbye when these returned at once.
            string[] strong =
            {
                "we'll be in touch", "we will be in touch", "we'll follow up",
                "we will follow up", "that concludes the interview",
                "get back to you", "let you know", "hear from us",   // "We will get back to you soon." (round 30)
                "this concludes the interview", "that wraps up the interview",
                "this wraps up the interview",
            };
            int strongEnd = -1;
            foreach (string phrase in strong)
            {
                int at = t.LastIndexOf(phrase, StringComparison.Ordinal);
                if (at >= 0) strongEnd = Math.Max(strongEnd, at + phrase.Length);
            }
            if (strongEnd >= 0 && !RequestFollows(t, strongEnd) && t.IndexOf('?', strongEnd) < 0)
                return true;

            // "That's all from my side.", "Nothing more from my side.", "Those were all my questions." went to the model as
            // general questions and came back empty 2 times in 6, shown as "No answer was returned" (round 23, 2026-11-30).
            // A bare "that's it" is a confirmation ("Yes, that's it, exactly"), so it counts only with "from my side/end".
            var done = MySideDone.Match(t);
            if (done.Success)
            {
                string after = t[(done.Index + done.Length)..];
                string[] movesOn = { "?", "now", "next", "move on", "let's", "lets", "coding", "tell me", "can you", "could you", "so ", "but " };
                if (!movesOn.Any(after.Contains) && !RequestFollows(t, done.Index + done.Length))
                    return true;
            }

            // A thank-you sign-off is judged from the LAST thank-you onward. A final
            // turn that recaps earlier questions before thanking the candidate is
            // still a goodbye; scanning the whole turn for "?" and "question" made
            // it look like a new question. And thanking someone for their time is
            // how interviews START as often as how they end: "Thank you for taking
            // the time... Can you start by telling me about yourself?" carries on.
            int thanksAt = Math.Max(t.LastIndexOf("thank you", StringComparison.Ordinal),
                                    t.LastIndexOf("thanks", StringComparison.Ordinal));
            if (thanksAt < 0) return false;
            string tail = t.Substring(thanksAt);

            bool signOff = tail.Contains("taking the time") || tail.Contains("for your time") ||
                           tail.Contains("speaking with me") || tail.Contains("speaking with us") ||
                           tail.Contains("meeting with me") || tail.Contains("meeting with us") ||
                           tail.Contains("joining us today") || tail.Contains("talking with me") ||
                           tail.Contains("talking with us");
            if (!signOff) return false;
            if (tail.Contains('?') || RequestCue.IsMatch(tail)) return false;

            string[] carriesOn =
            {
                "start", "begin", "move on", "next question", "next round",
                "next one", "now ", "go ahead", "welcome", "introduce",
                "background", "coding", "anything", "any final", "thoughts",
            };
            return !carriesOn.Any(tail.Contains);
        }

        internal static bool IsWorkAuthorizationQuestion(string q) =>
            Regex.IsMatch(q ?? "",
                @"\b(stem opt|opt|cpt|ead|h-?1-?b|h 1 b|cap[- ]gap|cap extension|green card|i-?20|i-?983|sponsor(?:ship)?|visa|work authori[sz]ation|authori[sz]ed to work)\b",
                RegexOptions.IgnoreCase);

        private static readonly Regex InvitationPattern = new(
            // Not "any questions on the approach before you start coding?": that is
            // about a task, and a wrap-up reply to it ends the exercise.
            @"\bany (?:other |more |further |final |last |additional |follow[- ]?up )?questions?\b" +
            @"(?![^?.!]*\b(?:approach|problem|task|exercise|code|coding|design|requirements?|solution|assignment|start|begin)\b)" +
            @"|\bany (?:other )?thing (?:else )?(?:you|u) (?:want|like|would like|wanna) to (?:ask|know)\b" +
            @"|\b(?:do|would|did) (?:you|u) (?:want|wanna|like|have anything) to ask\b" +
            @"|\b(?:want|like) to ask (?:me |us )?(?:anything|something)\b" +
            @"|\b(?:anything|something) (?:else )?(?:that )?(?:you|you'd|you would|u) (?:like|want|wanna|would like) to (?:ask|know)\b" +
            @"|\bis there (?:anything|something) (?:else )?(?:you|you'd|you would|u)\b[^?.!]{0,30}\b(?:ask|know)\b" +
            @"|\bquestions? for (?:me|us)\b",
            RegexOptions.Compiled);

        /// <summary>
        /// Short follow-ups that only mean "any more questions?" once the candidate
        /// has already been invited to ask: "Anything else?", "Did that help?".
        /// Earlier in an interview "Anything else?" asks for more on the last
        /// answer, so these are never matched on their own.
        /// </summary>
        private static readonly Regex CandidateQuestionFollowUp = new(
            @"^(?:(?:ok|okay|sure|great|cool|alright|all right|perfect|good|yeah|yes|so|and|right|got it)[,.!]?\s+)*" +
            @"(?:anything else|anything more|something else|is that all|is there anything else" +
            @"|anything else i can (?:answer|help|clarify|tell)[^?.!]*" +
            @"|did that help|does that help|was that clear|was that helpful|does that make sense|that make sense|did that make sense)" +
            @"(?:\s+(?:for you|you want to know|you'd like to know|at all|then))?\s*[?.!]*\s*$",
            RegexOptions.Compiled);

        internal static bool IsCandidateQuestionFollowUp(string question) =>
            CandidateQuestionFollowUp.IsMatch(Regex.Replace(question ?? "", @"\s+", " ").Trim().ToLowerInvariant());

        private static bool InCandidateQuestionPhase() => PriorCandidateQuestionInvitations() > 0;

        private static int PriorClosingTurns() =>
            History.Count(turn => IsCandidateQuestionInvitation(turn.Q) || IsCandidateQuestionFollowUp(turn.Q));

        private static int PriorCandidateQuestionInvitations() =>
            History.Count(turn => IsCandidateQuestionInvitation(turn.Q));

        /// <summary>
        /// Returns a guaranteed short, human closing response when another model
        /// keeps asking whether the candidate has more questions. The first
        /// invitation still goes to the answer model so it can ask one relevant
        /// question; only repeats and the final sign-off are handled here.
        /// </summary>
        internal static bool TryGetClosingResponse(string question, out string response)
        {
            response = "";

            bool followUp = InCandidateQuestionPhase() && IsCandidateQuestionFollowUp(question);
            if (IsCandidateQuestionInvitation(question) || followUp)
            {
                if (PriorCandidateQuestionInvitations() == 0) return false;

                // Varied, so the same sentence is never said twice in a row, and
                // never a new question.
                bool checkingItHelped = Regex.IsMatch(question.ToLowerInvariant(),
                    @"\b(help|helpful|clear|make sense|answer your question|cover your question|level of detail|go deeper|more detail)\b");
                int prior = PriorClosingTurns();
                if (checkingItHelped)
                    response = prior <= 1
                        ? "Yes, that was really helpful, thank you. That covers my questions."
                        : "Yes, it did, thank you. That's everything from me.";
                else
                    response = prior switch
                    {
                        <= 1 => "That answered what I wanted to know, thank you. I think that covers my questions.",
                        2 => "No, I'm all set. Thank you for walking me through it.",
                        _ => "No, that's everything from me. Thanks again for your time.",
                    };
                return true;
            }

            if (!IsInterviewEndStatement(question)) return false;

            response = "Thank you for your time. I enjoyed learning more about the role and the team.";
            return true;
        }

        // Owner's interview 2026-12-14, an AI Agent Engineer role: the pay answer said "market rates for a senior Java developer",
        // the title on the resume, not the job being interviewed for.
        private const string SalaryForTheNewRole =
            "Speak of the pay for the role being interviewed for, never the candidate's current job title.";

        public static string NormalizeInterviewerQuestion(string question) =>
            DropSpokenLeadIn(NormalizeInterviewerQuestionCore(question));

        /// <summary>
        /// "So what is Java?" missed the definition rule, which looks for a
        /// question that starts with "What is", and got a textbook answer (owner's
        /// live test, 2026-09-28). The lead-in carries nothing, so it goes.
        /// Joining words ("and", "also", "but") stay: continuation merging reads them.
        /// </summary>
        /// <summary>What may follow a lead-in word without a pause: the question itself, or another lead-in.</summary>
        private const string LeadInFollower =
            @"(?:what|what's|whats|how|why|when|where|who|whom|which|whose|is|are|was|were|do|does|did|can|could|would|will|should|" +
            @"have|has|tell|explain|describe|define|compare|walk|give|share|write|implement|code|solve|design|build|create|list|name|" +
            @"talk|let's|lets|let|i'd|i|you|your|we|please|in|on|for|from|about|if|so|now|okay|ok|alright|all|well|right|yeah|yes|yep|" +
            @"basically|actually|sure|perfect|great|thank|thanks|next|moving|my|the|here|quick|hmm|hm|um|uh|and|but|also|then)";

        private static string DropSpokenLeadIn(string question)
        {
            string q = question ?? "";
            // Overnight round 2 (2026-11-29), real phrasings that came out broken: "Next one is, what is a deadlock?" became
            // "Is, what is a deadlock?", "Let me ask you this: what is CAP theorem?" became "This: what is...", and a stutter,
            // "What's what's the time complexity...", became a nonsense term for the definition rule. Hesitation sounds go
            // wherever they are, a word said twice is said once, and the longer lead-ins are matched before their prefixes.
            string stripped = Regex.Replace(q, @"(?<![\p{L}'-])(?:uh|um|uhm|erm)(?![\p{L}'-])[,]?\s*", "", RegexOptions.IgnoreCase);
            stripped = Regex.Replace(stripped, @"\b([\p{L}']+)(?:[\s,]+\1\b)+", "$1", RegexOptions.IgnoreCase);
            stripped = Regex.Replace(stripped, @"\s+([,.?!])", "$1").Trim();
            string prev;
            do
            {
                prev = stripped;
                stripped = Regex.Replace(stripped,
                    // "Thank you for that." and "Yes or no," were cut to "For that." and "Or no," (independent review):
                    // the whole thanks goes, and "yes" is kept when "or" follows it.
                    @"^(?:thank you (?:so much |very much )?for (?:that|sharing that|explaining that|your answer|the answer)|" +
                    @"thanks (?:so much |a lot )?for (?:that|sharing that|explaining that|your answer|the answer)|" +
                    @"so|now|okay|ok|alright|all right|um|uh|hmm|hm|well|right|yeah|yes(?![\s,]+or\b)|yep|basically|actually|i mean|" +
                    // A thanks followed by "for" is kept: "Thank you for your time." became "For your time.", so the commonest
                    // goodbye was no longer seen as one (round 30). "Thank you for that." is handled above.
                    @"sure|perfect|great|thank you(?! (?:so much |very much )?for\b)|thanks(?! (?:so much |a lot )?for\b)|next question is|next question|the next one is|next one is|next one|" +
                    @"moving on|my next question is|the next question is|my first question is|my question is|the question is|" +
                    @"here'?s my question|here is my question|let me ask you this|let me ask you|i want to ask you|" +
                    @"i have a question|quick question)" +
                    // Only as a lead-in: a pause after it, or straight into another lead-in or the question. "Right join versus
                    // left join" became "Join versus left join", "Perfect forward secrecy" lost "Perfect", "Well-known ports"
                    // became "-known ports", "Thanks to garbage collection" became "To garbage collection" (round 31).
                    @"(?:\s*[,.:!?]+\s*|\s+(?=" + LeadInFollower + @"\b)|\s*$)",
                    "", RegexOptions.IgnoreCase).Trim();
                // "Next," and "Like," only with their comma: "Next week, can you start?" keeps its "Next".
                stripped = Regex.Replace(stripped, @"^(?:next|like)[,:]\s*", "", RegexOptions.IgnoreCase).Trim();
            } while (stripped != prev && stripped.Length > 0);

            if (Regex.Matches(stripped, @"[\p{L}\p{N}']+").Count < 2) stripped = q;
            // A stray word from the candidate's microphone in front of the interviewer's question: "I Why do you want to
            // work at our company?" (speed test, 2026-11-29, someone talking in the room). A lone capital "I" followed by
            // a capitalised question word is never how a question starts, so it goes.
            stripped = Regex.Replace(stripped,
                @"^I[\s,.]+(?=(?:What|Why|How|When|Where|Who|Which|Can|Could|Would|Do|Does|Did|Is|Are|Have|Tell|Describe|Explain|Walk)\b)", "");
            stripped = Regex.Replace(stripped, @"^what'?s\b", "What is", RegexOptions.IgnoreCase);
            return stripped.Length == 0 ? q : char.ToUpperInvariant(stripped[0]) + stripped[1..];
        }

        private static string NormalizeInterviewerQuestionCore(string question)
        {
            string normalized = Regex.Replace(question ?? "", @"\s+", " ").Trim();
            if (string.IsNullOrWhiteSpace(normalized)) return "";

            normalized = Regex.Replace(normalized,
                @"\bdependency\s*[?.!]\s+(?:the\s+)?injection\b",
                "dependency injection", RegexOptions.IgnoreCase);
            // Owner's real interview, 2026-12-14, phone call audio: "what are you looking for in your next role" arrived as "next
            // tool" and was answered about a tool even with the prompt rule, and "salary expectations" as "star expectations",
            // which missed the salary format. Fixed here, before the type is chosen.
            normalized = Regex.Replace(normalized,
                @"\b(in (?:your|the|a|my|ur) next) (?:tool|roll|rule|goal|road|row|rol)\b", "$1 role", RegexOptions.IgnoreCase);
            normalized = Regex.Replace(normalized,
                @"\b(?:star|stellar|celery|sallary|salry|sally|selery)\s+(expectations?|requirements?|range)\b", "salary $1", RegexOptions.IgnoreCase);
            normalized = Regex.Replace(normalized,
                @"\b(what|why|how|when|where|who|which|is|are|was|were|do|does|did|define|describe|explain)\s*[?.!]\s+(?=[a-z])",
                "$1 ", RegexOptions.IgnoreCase);

            string[] segments = Regex.Split(normalized, @"(?<=[?.!])\s+");
            int firstQuestion = 0;
            while (firstQuestion < segments.Length - 1 &&
                   (IsOpeningConversationFiller(segments[firstQuestion]) || IsAcknowledgement(segments[firstQuestion])))
                firstQuestion++;

            string[] remaining = segments.Skip(firstQuestion)
                .Select(segment => segment.Trim())
                .Where(segment => !string.IsNullOrWhiteSpace(segment))
                .ToArray();
            if (remaining.Length == 0) return "";

            int lastMeaningful = remaining.Length - 1;
            while (lastMeaningful > 0 && IsOpeningConversationFiller(remaining[lastMeaningful]))
                lastMeaningful--;
            remaining = remaining.Take(lastMeaningful + 1).ToArray();

            // Speech recognition can retain a complete earlier question before the
            // interviewer reaches the real one. Keep the final complete question plus
            // any short constraint that follows it, while removing trailing "okay/yes"
            // filler that previously prevented Auto mode from ever submitting.
            for (int index = remaining.Length - 1; index >= 0; index--)
            {
                if (!IsCompleteInterviewQuestion(remaining[index])) continue;

                // Deepgram finalises at every 300ms pause and punctuates each
                // piece, so one spoken question arrives as "What is the.
                // Difference between an abstract class and an interface?". The
                // last piece looks complete on its own, and sending only it lost
                // the head of the question ("Through your last project?").
                // Walk back over pieces that cannot end a sentence.
                int start = index;
                while (start > 0 && EndsMidSentence(remaining[start - 1], remaining[start]))
                    start--;

                int splitPieces = index - start;

                // "Your resume says you led a team of six. Walk me through that."
                // and "What is Python? And where have you used it?". Sent alone,
                // "that" and "it" pointed at nothing. Keep the one sentence the
                // question leans on.
                if (start == index && start > 0 &&
                    (PointsBack(remaining[start]) || StartsWithJoiningWord(remaining[start])) &&
                    !IsAcknowledgement(remaining[start - 1]) &&
                    !IsOpeningConversationFiller(remaining[start - 1]))
                    start--;

                string[] kept = remaining.Skip(start).ToArray();
                int offset = index - start - splitPieces;   // context sentence kept whole
                var parts = kept.Select(s => s.Trim()).ToArray();
                for (int i = offset; i < offset + splitPieces && i < parts.Length - 1; i++)
                    parts[i] = parts[i].TrimEnd('.', '!', ' ');
                return string.Join(" ", parts);
            }

            // Noise and a question in one unpunctuated run: "Frame partner
            // sequence Tell me what is Java." (owner's live test, a noisy room
            // on an open microphone). No piece looked like a question, so it
            // was never answered. Start at the first word that opens one.
            string embedded = QuestionInsideLastPiece(remaining[^1]);
            if (embedded.Length > 0) return embedded;

            return string.Join(" ", remaining);
        }

        private static string QuestionInsideLastPiece(string piece)
        {
            var words = Regex.Matches(piece ?? "", @"[\p{L}\p{N}']+");
            for (int i = 1; i < words.Count; i++)
            {
                if (!Regex.IsMatch(words[i].Value, EmbeddedOpeners, RegexOptions.IgnoreCase)) continue;
                string tail = piece![words[i].Index..].Trim();
                if (Regex.Matches(tail, @"[\p{L}\p{N}']+").Count >= 3 && IsCompleteInterviewQuestion(tail))
                    return char.ToUpperInvariant(tail[0]) + tail[1..];
            }
            return "";
        }

        // Openers strong enough to trust mid-sentence. Bare auxiliaries ("is",
        // "do", "have") are left out: they sit inside ordinary sentences.
        private const string EmbeddedOpeners =
            @"^(?:tell|explain|describe|walk|give|talk|what|why|how|which|can|could|would)$";

        private static bool StartsWithJoiningWord(string segment) =>
            Regex.IsMatch((segment ?? "").Trim().ToLowerInvariant(),
                @"^(?:and|also|but|plus|so|then|what about|how about)\b");

        private static readonly HashSet<string> SplitTailWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "or", "and", "but", "nor", "to", "of", "for", "with", "without", "from", "into",
            "in", "on", "at", "by", "about", "over", "between", "the", "a", "an", "my", "our",
            "your", "their", "its", "than", "because", "while", "if", "like", "me", "us",
            "is", "are", "was", "were", "do", "does", "did", "can", "could", "would", "will",
            "should", "have", "has", "what", "how", "why", "which", "when", "where", "who",
        };

        private static bool EndsMidSentence(string previous, string next)
        {
            string prev = (previous ?? "").Trim();
            if (prev.Length == 0 || prev.EndsWith('?')) return false;
            var words = Regex.Matches(prev.ToLowerInvariant(), @"[\p{L}\p{N}']+").Select(m => m.Value).ToArray();
            if (words.Length == 0) return false;
            if (SplitTailWords.Contains(words[^1])) return true;
            if (AutoTurnRules.IsBareRequestOpener(prev)) return true;
            // "Tell me about a time." then "You disagreed with your manager?": a
            // short opener, and a next piece that does not start a question of
            // its own. "Tell me about yourself. What are your strengths?" is two
            // questions and stays two.
            return words.Length <= 6 && StartsLikeAQuestion(prev) && !StartsLikeAQuestion(next ?? "");
        }

        private static bool PointsBack(string segment) =>
            Regex.IsMatch(" " + (segment ?? "").ToLowerInvariant() + " ",
                @"[ ,](that|it|this|there|them|those|these)[ ?.!,]");

        internal static bool StartsLikeAQuestion(string segment) =>
            Regex.IsMatch(StripLeadingDiscourse(segment).ToLowerInvariant(), QuestionOpeningPattern);

        private const string QuestionOpeningPattern =
            @"^(what|why|how|when|where|who|which|do|does|did|is|are|can|could|would|will|have|has|should|" +
            @"tell|describe|explain|define|compare|walk|give|share|introduce|write|create|build|implement|develop|" +
            @"generate|code|program|solve|show|design|talk|take|elaborate|summari[sz]e|discuss|name|list|" +
            @"let's|let us|i'd like|i would like|i'd love|i want to|i wanted to|i'm curious|i am curious|" +
            @"i'm interested|i am interested)\b";

        /// <summary>
        /// "So", "Now", "Okay so", "Next question": how interviewers start a question,
        /// never the question itself.
        /// </summary>
        internal static string StripLeadingDiscourse(string text)
        {
            string t = (text ?? "").Trim();
            string prev;
            do
            {
                prev = t;
                t = Regex.Replace(t,
                    @"^(?:so|now|and|okay|ok|alright|all right|um|uh|well|then|right|next question|next one|" +
                    @"moving on|my next question is|the next question is|let me ask you|i want to ask you)\b[\s,.:]*",
                    "", RegexOptions.IgnoreCase).Trim();
            } while (t != prev && t.Length > 0);
            return t;
        }

        internal static bool IsCompleteInterviewQuestion(string segment)
        {
            if (IsOpeningConversationFiller(segment) || IsAcknowledgement(segment)) return false;

            string text = StripLeadingDiscourse(segment).ToLower();
            return Regex.IsMatch(text, QuestionOpeningPattern) ||
                (text.EndsWith('?') && text.Count(char.IsLetter) >= 2);
        }

        /// <summary>
        /// What an interviewer says after hearing an answer and before the next
        /// question: "Got it.", "Great, thanks for that.", "That's really helpful."
        ///
        /// Left in front of the question, it made the whole turn read as small
        /// talk. "Got it. So walk me through your resume." was not a question to
        /// Auto, and waited until the interviewer spoke again (2026-09-28 audit).
        /// </summary>
        internal static bool IsAcknowledgement(string segment)
        {
            string t = Regex.Replace((segment ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}' ]+", " ");
            t = Regex.Replace(t, @"\s+", " ").Trim();
            if (t.Length == 0) return false;
            return Regex.IsMatch(t,
                @"^(?:(?:ok(?:ay)?|alright|all right|great|perfect|awesome|cool|nice|good|very good|excellent|wonderful|" +
                @"sure|right|got it|understood|interesting|fair enough|i see|sounds good|that sounds good|makes sense|" +
                @"that makes sense|thanks|thank you|thanks so much|thank you so much|wow|yeah|yes|mm hmm|uh huh|hmm|" +
                @"(?:that's|that is) (?:great|good|helpful|really helpful|very helpful|really good|interesting|" +
                @"really interesting|fair|perfect|awesome|clear)|" +
                @"(?:that was|that's been) (?:great|helpful|really helpful|very helpful|a great answer|a good answer))" +
                @"(?: for (?:that|sharing(?: that)?|explaining(?: that)?|the answer|your answer))?(?: |$))+$");
        }

        private static bool IsOpeningConversationFiller(string segment)
        {
            string text = segment.Trim().ToLower().Trim('.', '!', '?', ',', ' ');
            if (string.IsNullOrWhiteSpace(text)) return true;

            return text is "hi" or "hello" or "hey" or "hi there" or "hey there" or
                "good morning" or "good afternoon" or "good evening" or "greetings" or
                "how are you" or "how's it going" or "how you doing" or "how have you been" or
                "what's up" or "whats up" or "what is up" or "wassup" or "how are things" or "good to see you" or
                "i'm fine" or "i am fine" or "i'm good" or "i am good" or
                "fine thank you" or "good thanks" or "doing well" or
                "sorry" or "no sorry" or "okay" or "okay sir" or "yes" or "yes sir" or
                "no" or "no sir" or "thanks" or "thank you";
        }

        public static string BuildVerifyPrompt() =>
            "State my most recent degree, current employer, and city of residence in 1 short sentence.";

        // =====================================================================
        // QUESTION TYPE
        // =====================================================================

        internal enum QuestionType
        {
            YesNo, Intro, Technical, Coding, Behavioral, Situational,
            Weakness, WhyRole, Salary, Availability, FollowUp,
            Preference, Logistics, CandidateQuestions, InterviewClosing,
            ContextStatement, MemoryRecall, General
        }

        /// <summary>
        /// What a "notice period" or "when can you start" answer may say. Decided here, not by the model: the old format
        /// carried the example "I can give two weeks notice, could start the week after", and the live model gave two weeks
        /// in 3 of 4 answers for a candidate who never said (overnight round 9, 2026-11-29). In India a notice period is often
        /// 30 to 90 days, so that sentence read aloud is a false promise, and the locked facts then kept repeating it.
        /// </summary>
        internal static string AvailabilityReminder(string noticePeriod, string canStart)
        {
            // A label ("notice period: 60 days") was read out as it stood, so the model gets a sentence the candidate would say.
            var known = new List<string>();
            if (!string.IsNullOrWhiteSpace(noticePeriod)) known.Add(NoticeSentence(noticePeriod.Trim().TrimEnd('.')));
            if (!string.IsNullOrWhiteSpace(canStart)) known.Add(StartSentence(canStart.Trim().TrimEnd('.')));
            if (known.Count > 0)
            {
                string said = string.Join(", and ", known);
                said = char.ToUpperInvariant(said[0]) + said[1..] + ".";
                // "Is your notice period negotiable?" added "but I can be flexible if needed" to a plain "60 days" (round 22).
                return $"1 short sentence spoken by the candidate, built on this: \"{said}\" Smooth the wording so it sounds natural, " +
                       "but never change, round or add to what it says. Asked whether it can be shortened, negotiated or bought out, " +
                       "answer only from what it says; if it does not say, say you can check that with your current employer. Asked to " +
                       "start sooner than that allows (\"in 30 days\", \"next week\"), never refuse flatly: give it, then say you can check " +
                       "with your current employer whether it can be shortened.";
            }
            return "1 short, natural sentence. The candidate has not said their notice period or start date, so never state one, " +
                   "not even a common one: say you will confirm your exact notice period and that you are happy to agree a start date. Never write a placeholder in brackets.";
        }

        /// <summary>"Do you have any other offers?", "Any offers in hand?", "Are you interviewing anywhere else?" (round 41).</summary>
        internal static bool IsOffersQuestion(string question) => Regex.IsMatch(question ?? "",
            @"\b(?:other|any|competing|multiple|more)\s+(?:job\s+)?offers?\b|\boffers?\s+in\s+hand\b|\bholding\s+(?:any\s+)?offers?\b|" +
            @"\binterviewing\s+(?:anywhere|elsewhere|with\s+(?:any\s+)?other|at\s+other)\b|\bother\s+interviews\b|" +
            @"\b(?:process|processes|interviews?|talks|conversations)\s+(?:with|at)\s+(?:any\s+)?other\s+(?:companies|firms|organi[sz]ations)\b|" +
            @"\b(?:exploring|considering|looking\s+at)\s+other\s+(?:opportunities|roles|offers|companies)\b|\bin\s+(?:final|last)\s+rounds?\s+(?:with|at|elsewhere)\b",
            RegexOptions.IgnoreCase);

        /// <summary>
        /// What the candidate says about other offers, decided here (round 41). With nothing given, the live model claimed
        /// "I have a few offers in process right now" to one question and "I don't have any other offers" to the next, and
        /// turned "Prefer not to say" into "I have other offers, but I prefer not to share details".
        /// </summary>
        internal static string OffersReminder(string offers)
        {
            string given = (offers ?? "").Trim();
            string said = given.ToLowerInvariant() switch
            {
                "no other offers" => "I don't have any other offers right now",
                "have an offer in hand" => "I do have an offer in hand",
                "in final rounds elsewhere" => "I'm in final rounds with another company",
                "prefer not to say" => "I'd rather keep my other conversations private for now",
                "" or "not specified" => "",
                _ => "About other offers, " + Truncate(given.TrimEnd('.'), 60),
            };
            if (said.Length > 0)
                return $"1 short sentence spoken by the candidate, built on this: \"{said}.\" Smooth the wording so it sounds natural, " +
                       "but never change or add to what it says: never say whether there are other offers when it does not, and never " +
                       "name a company, a number of offers, a salary or a deadline.";
            return "1 short sentence. The candidate has not said whether they have other offers or interviews, so never claim either: " +
                   "say that this role is the one you are most interested in right now, and nothing about other offers or interviews. " +
                   "Never write a placeholder in brackets.";
        }

        // The setup panel's own choices, each as the sentence a person says. Put after "my notice period is" / "I can start",
        // the live model read them out as they stood: "My notice period is serving notice." and "I can start flexible.",
        // twice each (round 39). Anything else is used as before.
        private static string NoticeSentence(string notice) => notice.ToLowerInvariant() switch
        {
            "serving notice" => "I am currently serving my notice period",
            "immediate joiner" or "immediate" or "immediately" => "I can join immediately",
            "notice period negotiable" or "negotiable" => "my notice period is negotiable",
            _ => "my notice period is " + Truncate(notice, 40),
        };

        private static string StartSentence(string start)
        {
            string lower = start.ToLowerInvariant();
            if (lower == "flexible") return "my start date is flexible";
            if (Regex.IsMatch(lower, @"^\d+\s+(?:days?|weeks?|months?)$")) return "I can start in " + start;
            return "I can start " + Truncate(start, 40);
        }

        /// <summary>
        /// The weakness answer's instruction, with the kind of weakness chosen here from the candidate's own facts, so two
        /// people get different answers and one person gets the same one every time they are asked.
        ///
        /// Measured on the live model with the app's real prompts. 2026-11-29: the original format ("2-3 SHORT paragraphs
        /// ... Casual: 'honestly, I used to...'") gave perfectionism in 4 of 4, up to 143 words, with invented proof.
        /// 2026-11-30, 3 answers each for a backend engineer, a frontend developer, a data analyst and a fresher: banning
        /// perfectionism by name still gave it in other words to all 12 ("digging too deep", "double-checking my code",
        /// "polishing a UI detail"), every one opening "I sometimes"; adding three ordinary habits as examples gave the first
        /// example to all 12 ("quiet in large meetings"). An example in the prompt is copied, so the model gets one kind only.
        /// </summary>
        internal static string WeaknessReminder(string resumeFacts)
        {
            // The start of the resume only: a matching story is added after it, and must not change the person's weakness.
            string basis = resumeFacts ?? "";
            string kind = WeaknessKinds[StableIndex(basis.Length > 300 ? basis[..300] : basis, WeaknessKinds.Length)];
            return "One short spoken paragraph, 60 to 90 words, said the way a person admits something real. " +
                   $"The weakness to admit: {kind}. Name it in the first sentence, in plain words that fit this candidate's own work. " +
                   "Never perfectionism in any form (spending too long, double-checking, digging too deep, polishing, caring too " +
                   "much about detail or quality) and never working too hard: interviewers hear those as dodging the question. " +
                   "Say what it cost, in general terms, then the one habit you use now to keep it in check. Do not open with " +
                   "\"Honestly\" or \"I sometimes\". No invented events, timeframes, counts, feedback or results.";
        }

        internal static readonly string[] WeaknessKinds =
        {
            "a skill in this candidate's own field, next to their own work, that the verified facts show little of and that this role does not depend on; name the skill, and never programming or software unless the facts show the candidate writes software",
            "raising a problem, or asking for help, later than they should",
            "taking on more work than they can finish well, because they find it hard to say no",
            "estimating how long their work will take; they tend to guess too low",
            "leaving notes and documentation until the end, so others wait on them",
            "a skill in this candidate's own field, next to their own work, that the verified facts show little of and that this role does not depend on; name the skill, and never programming or software unless the facts show the candidate writes software",
        };

        /// <summary>The same number for the same text on every computer and every run (string.GetHashCode changes per run).</summary>
        internal static int StableIndex(string text, int count)
        {
            uint h = 2166136261;
            foreach (char c in (text ?? "").Trim()) { h ^= c; h *= 16777619; }
            return (int)(h % (uint)Math.Max(1, count));
        }

        /// <summary>
        /// A relocation answer. With "Hyderabad or remote" on the setup panel, "Are you open to relocating to Pune?" got "Yes,
        /// I'm open to relocating to Pune" (round 22, 2026-11-30): the format asked for a yes and the candidate's own
        /// preference lost. With a location given, the answer comes from it.
        /// </summary>
        internal static string RelocationReminder(string workLocation)
        {
            // "Casual opener + Yes/No + openness" agreed to move in 3 of 3 live answers with nothing given (round 42).
            if (string.IsNullOrWhiteSpace(workLocation))
                return "1 short sentence. The candidate has not said whether they would relocate, so never say yes or no: start with " +
                       "saying you are open to talking about location and happy to discuss the details. Never write a placeholder in brackets.";
            return $"1 short sentence from the candidate's own location preference: \"{Truncate(workLocation.Trim(), 60)}\". " +
                   "If the place asked about is in it, say yes. If it is not, never say yes: say what you are looking for and that " +
                   "you are open to discussing it for the right role.";
        }

        /// <summary>
        /// What a work authorization or visa answer may say, decided here. With no status in Settings or the resume, the live
        /// model told a frontend developer to say "I'm currently on STEM OPT and will need sponsorship" in 6 of 6 answers
        /// (round 21, 2026-11-30), taken from examples in the prompt. Said by a citizen or a green card holder, that is false,
        /// and needing sponsorship is often a reason to be turned down.
        /// </summary>
        internal static string WorkAuthorizationReminder(string workAuth, string resumeFacts)
        {
            const string common = "Never explain immigration rules, timelines, grace periods or eligibility. Never mention a profile, " +
                                  "facts or information you were given: this is spoken by the candidate about themselves.";
            if (!string.IsNullOrWhiteSpace(workAuth))
            {
                // The setup panel's choices as sentences: read as labels they were said as they stood ("Will need
                // sponsorship.", "Prefer not to answer."), and "H4 EAD" gained "I do not need sponsorship" (round 42).
                string said = WorkStatusSentence(workAuth.Trim());
                if (said.Length > 0)
                    return $"1 short sentence spoken by the candidate, built on this: \"{said}.\" Smooth the wording so it sounds natural, " +
                           "but never change or add to what it says: never say whether they need sponsorship unless it does. " + common;
                return $"1-2 short, plain sentences built on the candidate's own work status: \"{Truncate(workAuth.Trim(), 60)}\". " +
                       "Say that and, only if it says so, whether they need sponsorship. Never change or add to it. " + common;
            }
            if (StatedWorkStatus.IsMatch(resumeFacts ?? ""))
                return "1-2 short, plain sentences. Say only the work status the verified facts state, and whether they need sponsorship " +
                       "only if the facts say so. " + common;
            return "1 short sentence. The candidate has not said their work status, so never name any visa, permit or status and never " +
                   "say whether they need sponsorship: say you can share your work authorization details with HR, and nothing more about it. " +
                   "Never write a placeholder in brackets. " + common;
        }

        private static string WorkStatusSentence(string choice) => choice.ToLowerInvariant() switch
        {
            "us citizen" => "I'm a US citizen, so I don't need sponsorship",
            "green card" => "I have a green card, so I don't need sponsorship",
            "h1b" => "I'm on an H1B",
            "h4 ead" => "I have an H4 EAD",
            "opt" => "I'm on OPT",
            "cpt" => "I'm on CPT",
            "tn visa" => "I'm on a TN visa",
            "l2 ead" => "I have an L2 EAD",
            "authorized, no sponsorship needed" => "I'm authorized to work here and don't need sponsorship",
            "will need sponsorship" => "I will need sponsorship",
            "prefer not to answer" => "I'd prefer to share my work authorization details with HR",
            _ => "",
        };

        private static readonly Regex StatedWorkStatus = new(
            @"\b(?:stem opt|opt|cpt|h-?1b|h-?4|l-?1|f-?1|tn visa|ead|green card|permanent resident|citizen(?:ship)?|work permit|" +
            @"authori[sz]ed to work|sponsorship|visa)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>"What is one area you are working to improve?" is the weakness question asked another way; it was
        /// answered as a made-up technical project ("a few hundred milliseconds" of latency, round 9).</summary>
        private static readonly Regex SelfImprovement = new(
            @"\b(?:areas?|skills?|something|one thing|aspects?)\b.*\b(?:improv\w*|working on)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex AboutTheWork = new(
            @"\b(?:system|code|codebase|product|process|architecture|app|application|service|team|company|pipeline|design|project)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>A question about the candidate's own project, role or responsibilities (round 12).</summary>
        private static readonly Regex StoryRequest = new(
            @"\b(?:describe|tell me about|talk about|share|walk me through) (?:a|an|one|the) (?:time|situation|occasion|instance|moment|" +
            // Round 72: "Tell me about a difficult hire you closed" (a recruiter) was general and invented the role's requirements.
            @"(?:challenging|difficult|tough|hard|stressful|complex|failed) (?:project|situation|task|problem|bug|decision|time|period|" +
            @"hire|hiring|candidate|client|customer|deal|sale|account|case|negotiation|escalation|stakeholder|student|patient)|" +
            @"conflict|disagreement|failure|mistake|setback)\b|\bdescribe a time\b|" +
            @"\b(?:tell me about|describe|talk about|share) the (?:most |biggest |hardest |toughest )(?:\w+ )?(?:bug|problem|project|challenge|decision|mistake|issue)\b|" +
            // 2026-12-10, live model: "What is the most challenging project you have worked on?" was technical, whose format
            // asks for "one example or trade-off", and every run invented one (zero downtime, stateful workloads, traffic spikes).
            @"\b(?:what|which)(?: is| was|'s|\u2019s| has been| would be) (?:the |your )?(?:most |biggest |hardest |toughest )(?:\w+ )?" +
            @"(?:bug|problem|project|challenge|issue|task|work)s? (?:that )?(?:you|u|you've|you\u2019ve|you have) " +
            @"(?:\w+ ){0,2}(?:worked on|faced|solved|fixed|handled|done|built|tackled|dealt with|had)\b|" +
            @"\bgive (?:me |us )?an example (?:of|when|where)\b|" +
            @"\b(?:greatest|biggest|proudest|best) (?:achievement|accomplishment)\b|\bwhat are (?:you|u) (?:most )?proud of\b|" +
            // Round 69: "What is the most difficult decision you have made?" was a technical definition.
            @"\b(?:most difficult|hardest|toughest|biggest|most important) (?:decision|call|choice) (?:you|u) (?:have |'ve |ever )*(?:made|had to make|took|taken)\b|" +
            @"\b(?:project|work|thing|achievement|accomplishment|feature|system)s? (?:that )?(?:you are|you're|you were|u are) (?:most |really |particularly |very )?proud of\b|" +
            // Round 86, live model: "What project are you most proud of?" was general and read the stack out, adding "stayed reliable
            // even during flash sales". The question asked the other way round, and "proudest" on its own, ask for the same story.
            @"\b(?:what|which) (?:\w+ ){0,2}(?:project|work|thing|achievement|accomplishment|feature|system|moment)s? (?:are|r|were) (?:you|u) " +
            @"(?:most |really |particularly |very )?(?:proud|proudest) of\b|\bproudest (?:project|work|moment|achievement|accomplishment|day)\b",
            RegexOptions.Compiled);

        /// <summary>A request to change the code just given: optimize it, do it in O(n), recursively, handle duplicates (round 48).</summary>
        private static readonly Regex PointsAtTheCode = new(
            @"\b(?:it|that|this|them|the (?:code|solution|function|method|loop|array|list|string|query|input|approach)|o\(|complexity|space|" +
            @"recursive\w*|iterative\w*|duplicates?|sorted|negative|empty|edge cases?|python|java|javascript|typescript|c\+\+|go|sql|" +
            @"faster|quicker|in[- ]place|memory|error handling|tests?)\b|o\(", RegexOptions.Compiled);

        private static readonly Regex CodeChangeRequest = new(
            @"^(?:(?:so|and|okay|ok|now|alright|great|good|nice|right|cool)\W+)*(?!(?:do|did|does|are|is|have|has|were|was) (?:you|u)\b)" +
            @"(?:(?:can|could|would|will) (?:you|u) (?:(?:please|just|also|now|quickly) )*)?" +
            @"(?:(?:optimi[sz]e|improve|make|do|solve|write|rewrite|redo|implement|handle|add|change|modify|convert|refactor|reduce|speed up|fix|extend|" +
            @"update|use|try|return|support)\b|what if\b|how about (?:doing|using|without|in)\b)", RegexOptions.Compiled);

        private const string FollowUpLead = @"^(?:(?:and|so|okay|ok|right|alright|hmm|got it)[,\s]+)*";

        /// <summary>"start by telling me" is a request to tell (round 54).</summary>
        private static readonly Dictionary<string, string> GerundRequests = new(StringComparer.Ordinal)
        {
            ["telling"] = "tell", ["walking"] = "walk", ["explaining"] = "explain", ["describing"] = "describe", ["giving"] = "give",
            ["introducing"] = "introduce", ["sharing"] = "share", ["writing"] = "write", ["talking"] = "talk", ["coding"] = "code",
            ["implementing"] = "implement", ["defining"] = "define", ["comparing"] = "compare", ["solving"] = "solve",
        };

        /// <summary>"Why are you leaving your current job?", "Why are you looking for a change?", "Reason for leaving?" (round 52).</summary>
        internal static readonly Regex LeavingQuestion = new(
            @"\bwhy (?:are|r) (?:you|u) (?:leaving|quitting|looking (?:for a (?:change|new (?:job|role))|to (?:leave|switch|change|move)))\b|" +
            @"\bwhy (?:do|did|would) (?:you|u) (?:want to )?(?:leave|switch|change|quit|resign|move)\b(?! (?:to|into) (?:this|our|us)\b)|" +
            @"\breasons? (?:for|behind) (?:leaving|the (?:job )?change|changing|switching|job change|the switch|resigning)\b|" +
            @"\bwhy (?:the|a|this) (?:job |career )?(?:change|switch)\b|\bwhy (?:are you )?(?:switching|changing) (?:jobs?|companies|roles?|organi[sz]ations?)\b",
            RegexOptions.Compiled);

        /// <summary>A short follow-up on the answer just given (round 45), for Auto as well (round 46).</summary>
        internal static bool IsShortFollowUp(string text)
        {
            string t = (text ?? "").ToLowerInvariant().Trim();
            return (ShortFollowUpAlone.IsMatch(t) || ShortFollowUpAbout.IsMatch(t)) && Regex.Matches(t, @"[\p{L}\p{N}']+").Count <= 9;
        }

        /// <summary>A one or two word follow-up on the answer just given: "Why?", "How so?", "What else?" (round 45).</summary>
        private static readonly Regex ShortFollowUpAlone = new(
            FollowUpLead + @"(?:why|why is that|why not|why so|how|how so|how exactly|how come|what else|anything else|pros and cons|which is better)\s*[?.!]*$",
            RegexOptions.Compiled);

        /// <summary>A short follow-up that may name its point: "Any example from your project?", "And the downside?" (round 45).</summary>
        private static readonly Regex ShortFollowUpAbout = new(
            FollowUpLead + @"(?:(?:any|an|one|another) example|for example|(?:can|could) you give (?:me |us )?(?:an |one |a quick )?example|" +
            @"give (?:me |us )?an example|(?:the |any |what are the |what's the |what is the )?(?:downsides?|drawbacks?|trade-?offs?|cons|" +
            @"disadvantages?|limitations?)|which one(?: would you (?:pick|choose|use|prefer|go with))?|" +
            @"when would(?:n't| not)? you (?:not )?use (?:it|that|them|this))\b[^?.!]{0,30}[?.!]*$",
            RegexOptions.Compiled);

        /// <summary>The introduction asked as a walk-through: "Walk me through your resume / background / career" (round 33).</summary>
        private static readonly Regex WalkThroughBackground = new(
            @"\bwalk me through (?:yourself\b|(?:your|ur) (?:\w+ ){0,2}(?:resume|cv|background|experience|career|journey|profile|bio)\b(?! (?:with|in|on|using|of|at)\b))",
            RegexOptions.Compiled);

        /// <summary>"How did you handle a production outage in your last job?" asks for what happened (round 33).</summary>
        private static readonly Regex PastEventStory = new(
            @"\bhow did (?:you|u) (?:handle|deal with|manage|resolve|fix|approach|respond to|react to|overcome|cope with|get through|tackle|navigate)\b" +
            @"[^?.]{0,40}\b(?:outage|incident|failure|conflict|disagreement|deadline|pressure|crisis|mistake|setback|escalation|challenge|" +
            @"criticism|complaint|difficult|tough|angry|unhappy|upset|production (?:issue|bug|problem))",
            RegexOptions.Compiled);

        /// <summary>"How do you handle code reviews?" was answered as a technical explanation (round 33).</summary>
        private static readonly Regex WorkHabitQuestion = new(
            @"\bhow do (?:you|u) (?:handle|deal with|manage|approach|respond to|react to|work through|resolve|do|conduct|run|give|receive|go about|prepare for)\b" +
            @"[^?.]{0,30}\b(?:code reviews?|reviewing code|(?:pr|pull request) reviews?|on-?call|incidents?|outages?|" +
            @"production (?:issues?|incidents?|bugs?|failures?)|tight deadlines?|competing|multiple (?:tasks|projects|priorities|deadlines)|" +
            @"workload|(?:changing|unclear|vague) requirements|requirements? changes?|scope creep)\b",
            RegexOptions.Compiled);

        /// <summary>Words that mark a Hinglish question (round 36).</summary>
        private static readonly Regex HinglishMarker = new(
            @"\b(?:kya|kia|hai|hain|mein|batao|bataiye|bataye|bolo|boliye|karo|kariye|kijiye|karein|likho|likhiye|aap|aapka|aapki|aapke|" +
            @"aapne|aapko|apne|apna|apni|apka|apki|apke|kyun|kyon|kyu|humare|hamare|sakte|kaise|kab|koi|kuch|samjhao|samjhaiye|" +
            // Round 91: "CI/CD ke liye kaunsa tool use karte ho?" carried none of the words above.
            @"kaunsa|konsa|kaunse|konse|liye|karte|kiya|aata|aati|" +
            // Round 107: "Usme kitna time laga?" and "Kitne orders affect hue?" neither.
            @"kitna|kitne|kitni|laga|lage|lagi|usme|isme|hue|hua|" +
            // Round 118: "Caching ke liye kya use karoge?" only had "liye".
            @"kaunsi|konsi|karoge|karenge|" +
            // Round 119: "On call rehna padega, chalega?" and "Weekend support kar loge?".
            @"chalega|padega|loge|sakoge)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private const string HinglishTell = @"(?:kuch\s+)?(?:batao|bataiye|bataye|batayein|batayiye|bolo|boliye|samjhao|samjhaiye|explain karo|share karo|share kijiye)";
        private const string HinglishIs = @"(?:hai|hain|he|hota hai|hoti hai|hote hain|hote hai|hota he)";

        /// <summary>
        /// The English question a Hinglish one asks, for choosing the kind of answer only; what is sent to the model is
        /// untouched. Auto answers Hinglish questions (round 19), but every one of them went to the general format:
        /// "Reverse a string Python mein likho" came back "Sure, here's a tiny Python function" with no explanation, and
        /// "Koi conflict situation batao" was a 104 word answer (round 36, live model). Text with no Hinglish word, or a
        /// shape not listed here, comes back unchanged.
        /// </summary>
        internal static string HinglishForType(string question)
        {
            string original = question ?? "";
            if (original.Trim().Length == 0 || !HinglishMarker.IsMatch(original)) return original;
            string s = Regex.Replace(original.Trim().ToLowerInvariant(), @"[\s?.!]+$", "");
            // Spoken acknowledgements in front, "Theek hai." and "Sahi hai." included: the story shapes must open the sentence,
            // so "Sahi hai. Ek time batao jab..." was a general question (round 38).
            s = Regex.Replace(s, @"^(?:(?:acha|accha|achha|achchha|ok|okay|so|to|toh|chalo|haan|han|ji|hmm|ab|now|good|great|nice|perfect|" +
                                 @"right|fine|theek hai|thik hai|theek|thik|sahi hai|sahi|bahut badhiya|badhiya|bahut accha|next question|" +
                                 @"agla sawal|agla question)(?:\s+ji)?[,.!:;\s]+)+", "");
            s = Regex.Replace(s, @"^(?:(?:ab|to|toh)\s+)?(?:ye|yeh)\s+(?:batao|bataiye)[,:\s]+(?=\S)", "");

            // "Aapki sabse badi achievement kya hai?" became "What is your sabse badi achievement?", a technical question (round 68).
            static string Your(string x) => Regex.Replace(Regex.Replace(Regex.Replace(Regex.Replace(x,
                @"\b(?:aapka|aapki|aapke|apka|apki|apke|apna|apni|apne|tumhara|tumhari|tumhare)\b", "your"),
                @"\bsabse (?:badi|bada|bade)\b", "biggest"), @"\bsabse (?:mushkil|kathin|tough)\b", "hardest"),
                @"\bsabse (?:acchi|achhi|accha|achha|acche|achhe)\b", "best").Trim();
            // "Java mein polymorphism" is polymorphism in Java; "Kafka ka use" is the use of Kafka.
            static string Topic(string x)
            {
                x = Your(x);
                var inLang = Regex.Match(x, @"^(.+?)\s+(?:mein|me|main)\s+(.+)$");
                if (inLang.Success) x = inLang.Groups[2].Value + " in " + inLang.Groups[1].Value;
                var of = Regex.Match(x, @"^(.+?)\s+(?:ka|ki|ke)\s+(.+)$");
                if (of.Success) x = "the " + of.Groups[2].Value + " of " + of.Groups[1].Value;
                return x.Trim();
            }

            if (Regex.IsMatch(s, @"\b(?:koi|kuch)\s+(?:questions?|sawal|sawaal|query|queries|doubts?)\b|\bkuch\s+(?:puchna|poochna|pochna)\b"))
                return "Do you have any questions for us?";
            var diff = Regex.Match(s, @"^(.+?)\s+(?:aur|and|or)\s+(.+?)\s+(?:mein|me|main|ka|ke|ki)\s+(?:kya\s+)?(?:difference|antar|fark|farak)\b");
            if (diff.Success) return $"What is the difference between {diff.Groups[1].Value} and {diff.Groups[2].Value}?";
            // Round 107, live model, after a failure story: these follow-ups were general questions and guessed ("a handful of
            // engineers and a product owner", "about a day"; "Kitne orders affect hue?" answered with daily order volume).
            if (Regex.IsMatch(s, @"\bkitna\s+(?:time|samay|waqt|der)\s+(?:laga|lagaa|lage|lagi)\b|\bkitne\s+(?:din|ghante|hours|days|mahine|months|weeks|hafte)\s+(?:lage|laga|lagi)\b"))
                return "How long did it take?";
            if (Regex.IsMatch(s, @"^(?:(?:aapki|aapke|apki|apke|your)\s+)?(?:team|group)\s+(?:mein|me|main)\s+kitne\s+(?:log|logon|members|engineers|people|bande|developers)\s+(?:the|thay|hain|hai|tha)$"))
                return "How many people were in the team?";
            if (Regex.IsMatch(s, @"^(?:(?:aapne|apne|tumne)\s+)?(?:(?:use|isse|ise|usko|isko|issue|problem|bug)\s+(?:ko\s+)?)?kaise\s+(?:fix|solve|resolve|theek|thik)\s+(?:kiya|kia|kare|kari|kiye)\b"))
                return "How did you fix it?";
            var affected = Regex.Match(s, @"^kitne\s+(?<x>[\w-]+(?:\s+[\w-]+)?)\s+(?:affect|affected|impact|impacted|prabhavit)\s+(?:hue|hua|huye|hui|the|tha)$");
            if (affected.Success) return $"How many {affected.Groups["x"].Value} were affected?";
            // Round 108, live model, after the same story: "Manager ne kya bola?" said "I don't have the exact wording of what the
            // manager said", and "Phir kya hua?", "Result kya tha?", "Customer pe kya impact hua?" and "Dobara aisa na ho uske liye kya
            // kiya?" made up a backfill, confused customers and a Redis key store.
            const string Who = @"(?<who>manager|boss|team lead|lead|client|customer|supervisor|director|stakeholders?)";
            var whoSaid = Regex.Match(s, @"^(?:(?:aapke|apke|your)\s+)?" + Who + @"\s+ne\s+kya\s+(?:bola|kaha|bole|kahe|boli|kahi)$");
            if (whoSaid.Success) return $"What did your {whoSaid.Groups["who"].Value} say?";
            var whoReacted = Regex.Match(s, @"^(?:(?:aapke|apke|your)\s+)?" + Who + @"\s+(?:(?:ka|ki|ke)\s+(?:reaction|response)\s+kya\s+(?:tha|thi|raha)|ne\s+kaise\s+react\s+(?:kiya|kia))$");
            if (whoReacted.Success) return $"How did your {whoReacted.Groups["who"].Value} react?";
            if (Regex.IsMatch(s, @"^(?:result|outcome|nateeja|natija)\s+kya\s+(?:tha|thi|raha|rahi|hua)$")) return "What was the result?";
            if (Regex.IsMatch(s, @"^(?:phir|fir|uske baad|us ke baad|iske baad)\s+kya\s+(?:hua|huaa)$")) return "What happened next?";
            var impact = Regex.Match(s, @"^(?<who>customers?|users?|clients?|business|team)\s+(?:pe|par|ko|par)\s+kya\s+(?:impact|asar|effect)\s+(?:hua|pada|tha|hui)$");
            if (impact.Success) return $"What was the impact on the {impact.Groups["who"].Value}?";
            if (Regex.IsMatch(s, @"\b(?:dobara|phir se|fir se|aage se)\b.*\b(?:na ho|nahi ho|naa ho)\b.*\bkya\s+(?:kiya|kia|kiye)$"))
                return "How did you prevent it from happening again?";
            // Round 68, live model: "Aapko hamari company ke baare mein kya pata hai?" was General and made up facts about the
            // interviewer's company; the English question leaves "[one thing you know about the company]".
            if (Regex.IsMatch(s, @"\b(?:hamari|humari|hamare|humare|is|iss|our)\s+(?:company|organi[sz]ation|firm|kampani)\s+(?:ke|ki)\s+(?:baare|bare)\s+(?:mein|me|main)\s+" +
                                 @"(?:aap(?:ko)?\s+)?(?:kya|kitna)\s+(?:pata|jaante|jante|maloom|malum)"))
                return "What do you know about our company?";
            // "Pressure mein kaise kaam karte ho?" was Technical, and one answer put Java and Spring Boot into it (round 68).
            // Round 127: "Aap pressure mein kaise kaam karte ho?" missed this because of the "Aap" in front.
            var workIn = Regex.Match(s, @"^(?:aap\s+|tum\s+)?(.+?)\s+(?:mein|me|main)\s+kaise\s+kaam\s+kar(?:te|ti)\s+(?:ho|hain|hai)\b");
            if (workIn.Success)
                return Regex.IsMatch(workIn.Groups[1].Value, @"\b(?:pressure|stress|deadline|deadlines)\b")
                    ? $"How do you work under {Topic(workIn.Groups[1].Value)}?"
                    // Round 127: "in team" missed the work habit rule, which reads "in a team".
                    : $"How do you work in {(Regex.IsMatch(Topic(workIn.Groups[1].Value), @"^(?:team|group|startup|small team|big team|large team|remote team|new team)$") ? "a " : "")}{Topic(workIn.Groups[1].Value)}?";
            // Round 120, live model: "Aap apni services kaise deploy karte ho?", "Apna code kaise test karte ho?" and "Production mein
            // services kaise monitor karte ho?" were general and named JUnit, CloudWatch, Helm, Elasticsearch, Kibana, Prometheus.
            var practice = Regex.Match(s, @"^(?:aap\s+|tum\s+)?(?:(?<where>production|prod|live)\s+(?:mein|me|main)\s+)?(?:(?:apni|apna|apne|aapki|aapka|aapke|tumhari|tumhara)\s+)?" +
                                          @"(?<x>[\w/-]+(?:\s+[\w/-]+){0,2}?)\s+kaise\s+(?<verb>deploy|test|monitor|version|release|build|debug|scale|secure|document|review|ship|maintain|log)\s+" +
                                          @"(?:karte|karti|karoge)\s+(?:ho|hain|hai)$");
            if (practice.Success)
                return $"How do you {practice.Groups["verb"].Value} your {practice.Groups["x"].Value}{(practice.Groups["where"].Success ? " in production" : "")}?";
            // "Tight deadlines ko kaise handle karte ho?" was General and put Kafka into how they meet deadlines (round 57).
            var handle = Regex.Match(s, @"^(.+?)(?:\s+(?:ko|se))?\s+kaise\s+(handle|manage|deal|approach|tackle|resolve|prioriti[sz]e)\s+(?:karte|karti|karoge|karogi|karenge|kar lete|kar leti)\b");
            if (handle.Success)
                return $"How do you {(handle.Groups[2].Value == "deal" ? "deal with" : handle.Groups[2].Value)} {Topic(handle.Groups[1].Value)}?";
            var works = Regex.Match(s, @"^(.+?)\s+kaise\s+(?:kaam\s+|work\s+)?(?:karta|karti|karte)\b");
            if (works.Success) return $"How does {Topic(works.Groups[1].Value)} work?";
            if (Regex.IsMatch(s, @"^(?:apne|aapke|apke|aap|khud)\s+(?:baare|bare)\s+(?:mein|me|main)\s+" + HinglishTell + "$"))
                return "Tell me about yourself.";
            if (Regex.IsMatch(s, @"^(?:apna|apni|aapka|aapki)\s+(?:introduction|intro|parichay)\s+(?:do|dijiye|dein|deejiye|batao|bataiye)$"))
                return "Please give your introduction.";
            var about = Regex.Match(s, @"^(.+?)\s+(?:ke|ki|ka)\s+(?:baare|bare)\s+(?:mein|me|main)\s+" + HinglishTell + "$");
            // "Ek challenging project ke baare mein batao" was "Tell me about ek challenging project", not a story (round 55).
            if (about.Success) return $"Tell me about {Regex.Replace(Your(about.Groups[1].Value), @"^(?:ek|koi)\s+", "a ")}.";
            var when = Regex.Match(s, @"^(?:koi|ek)\s+(?:time|situation|example|waqt|baar)\s+(?:batao|bataiye|bataye|share karo)\s+jab\s+(.+)$");
            if (when.Success) return $"Tell me about a time when {when.Groups[1].Value}.";
            var story = Regex.Match(s, @"^(?:koi|ek)\s+(.+?)\s+(?:situation|example|instance|incident|time|experience|waqt)\s+(?:batao|bataiye|bataye|share karo|share kijiye|boliye)\b");
            if (story.Success) return $"Tell me about a time you faced a {story.Groups[1].Value} situation.";
            var explain = Regex.Match(s, @"^(.+?)\s+(?:explain|describe|samjhao|samjhaiye)(?:\s+(?:karo|kariye|kijiye|kijie|karein|kar do|kar dijiye|karna))?$");
            if (explain.Success) return $"Explain {Your(explain.Groups[1].Value)}.";
            var write = Regex.Match(s, @"^(.+?)\s+(?:likho|likhiye|likh do|likh ke dikhao|likh kar dikhao|likhkar dikhao|code karo|implement karo)$");
            if (write.Success)
                return "Write " + Regex.Replace(write.Groups[1].Value,
                    @"\b(python|java|javascript|typescript|c\+\+|c#|sql|golang|go|kotlin|swift|ruby|rust|scala|php)\s+(?:mein|me|main)\b", "in $1") + ".";
            if (Regex.IsMatch(s, @"\bkab\s+(?:se\s+)?join\b|\bjoin\s+kab\b|\bjoining\s+kab\b"))
                return "When can you join?";
            if (Regex.IsMatch(s, @"\b(?:kyun|kyon|kyu)\s+(?:hire|select|choose)\b|\b(?:hire|select)\s+(?:kyun|kyon|kyu)\b"))
                return "Why should we hire you?";
            // "Current company kyun chhodna chahte ho?", "Job kyun change karna hai?": why they are leaving, not why this role
            // (round 55, live model: 94 words about wanting the product side, where the English question gets 30 to 60).
            if (Regex.IsMatch(s, @"\b(?:kyun|kyon|kyu)\b") && Regex.IsMatch(s, @"\b(?:chhod|chod|chhor)\w*|\b(?:change|switch|badal)\w*"))
                return "Why are you looking for a change?";
            if (Regex.IsMatch(s, @"\b(?:kyun|kyon|kyu)\b") && Regex.IsMatch(s, @"\b(?:role|company|job|position|team|naukri|organi[sz]ation|profile)\b"))
                return "Why do you want this role?";
            // Round 91, live model: "CI/CD ke liye kaunsa tool use karte ho?" said "AWS CodePipeline ... CodeBuild", "Monitoring ke
            // liye kya use karte ho?" "AWS CloudWatch", and "Kya aapne Docker use kiya hai?" a flat "Nahi": the English questions'
            // formats (rounds 88 and 90) never saw them.
            // Round 119, live model: Hinglish work conditions were general questions; "Weekend support kar loge?" once said "we're on
            // call for weekend incidents and we handle any alerts that come up". They are round 89's work condition questions.
            // Round 126: "Kya aap Bangalore shift kar sakte ho?" is moving there, not a working shift.
            var moveTo = Regex.Match(s, @"^(?:kya\s+)?(?:aap\s+|tum\s+)?(?<place>[a-z]+(?:\s+[a-z]+)?)\s+(?:shift|relocate|move)\s+(?:kar sakte|kar sakoge|kar loge|karoge|ho sakte|ho jaoge|ho sakoge)" +
                                        @"(?:\s+(?:ho|hain|hai))?$");
            if (moveTo.Success && !WorkCondition.IsMatch(moveTo.Groups["place"].Value + " shift") && !Regex.IsMatch(moveTo.Groups["place"].Value, @"^(?:night|day|rotational|general)$"))
                return $"Are you open to relocating to {moveTo.Groups["place"].Value}?";
            var condition = Regex.Match(s,@"^(?:kya\s+)?(?:aap\s+|tum\s+)?(?<x>[\w/-]+(?:\s+[\w/-]+){0,2}?)(?:\s+(?:mein|me|main)\s+kaam)?\s+" +
                                           @"(?:kar sakte|kar sakoge|kar sakogi|kar loge|kar logi|karoge|karogi|kar paoge|kar lenge)(?:\s+(?:ho|hain|hai))?$");
            if (condition.Success && WorkCondition.IsMatch(condition.Groups["x"].Value)) return $"Are you okay with {condition.Groups["x"].Value}?";
            var mustDo = Regex.Match(s, @"^(?<x>[\w/-]+(?:\s+[\w/-]+){0,2}?)\s+(?:rehna|karna|jaana|aana)\s+(?:padega|padta hai|hoga)[,\s]+(?:chalega|theek hai|thik hai|okay|ok)$");
            if (mustDo.Success && WorkCondition.IsMatch(mustDo.Groups["x"].Value)) return $"Are you okay with {mustDo.Groups["x"].Value}?";
            // Round 118, live model: the Hinglish tool choices were general questions; "Quick script ke liye kaunsi language use
            // karoge?" picked Java "since that's the language I work with daily".
            var choice = Regex.Match(s, @"^(?<for>.+?)\s+ke\s+(?:liye|lie|liya)\s+(?:aap\s+|tum\s+)?(?:kaunsa|kaunsi|konsa|konsi|kaun sa|kaun si|kaunse|konse|kya)\s+" +
                                        @"(?:(?<what>[\w/.+#-]+(?:\s+[\w/.+#-]+)?)\s+)?use\s+(?:karoge|karogi|karenge|karna chahoge|karna chahenge|karna chahiye)$");
            if (choice.Success)
                return choice.Groups["what"].Success
                    ? $"Which {choice.Groups["what"].Value} would you use for {Your(choice.Groups["for"].Value)}?"
                    : $"What would you use for {Your(choice.Groups["for"].Value)}?";
            var best = Regex.Match(s, @"^(?<for>.+?)\s+ke\s+(?:liye|lie|liya)\s+(?:kaunsa|kaunsi|konsa|konsi|kaun sa|kaun si|kaunse|konse)\s+(?<what>[\w/.+#-]+(?:\s+[\w/.+#-]+)?)\s+" +
                                      @"(?:best|sahi|accha|achha|better|theek)\s+(?:hai|hoga|rahega|hain)$");
            if (best.Success) return $"Which {best.Groups["what"].Value} is best for {Your(best.Groups["for"].Value)}?";
            var ownTool = Regex.Match(s,@"^(?:(?<for>.+?)\s+ke\s+(?:liye|lie|liya)\s+)?(?:aap\s+|tum\s+)?(?:kaunsa|kaun sa|konsa|kon sa|kaunse|konse|kaun se|kon se|kya)\s+" +
                                         @"(?:(?<what>[\w/.+#-]+(?:\s+[\w/.+#-]+)?)\s+)?use\s+(?:karte|karti|kar rahe|kar rahi)\s+(?:ho|hain|hai|the)$");
            if (ownTool.Success && (ownTool.Groups["for"].Success || ownTool.Groups["what"].Success))
            {
                string forWhat = ownTool.Groups["for"].Success ? " for " + Your(ownTool.Groups["for"].Value) : "";
                return ownTool.Groups["what"].Success
                    ? $"Which {ownTool.Groups["what"].Value} do you use{forWhat}?"
                    : $"What do you use{forWhat}?";
            }
            // Round 99: "Aapne Kafka kahan use kiya hai?" asks where, and was read as "Have you used kafka kahan?".
            var whereUsed = Regex.Match(s, @"^(?:kya\s+)?(?:aapne|apne|tumne|aap ne)?\s*(?<x>[\w/.+#-]+(?:\s+[\w/.+#-]+){0,2}?)\s+(?:kahan|kaha|kidhar|kis jagah|kis project mein)\s+" +
                                           @"(?:use|kaam)\s+(?:kiya|kia)(?:\s+(?:hai|he|h|hain))?$");
            if (whereUsed.Success) return $"Where have you used {whereUsed.Groups["x"].Value}?";
            var usedSkill = Regex.Match(s, @"^(?:kya\s+)?(?:aapne|apne|tumne|aap ne)?\s*(?<x>[\w/.+#-]+(?:\s+[\w/.+#-]+){0,2}?)(?:\s+(?:pe|par|mein|me|ke saath|ke sath|ke upar))?\s+" +
                                           @"(?:use|kaam)\s+(?:kiya|kia)(?:\s+(?:hai|he|h|hain))?$");
            if (usedSkill.Success && !Regex.IsMatch(usedSkill.Groups["x"].Value, @"^(?:kya|aap|aapne|kabhi|koi|kuch|ye|yeh|is|isko|isse|usko)$") &&
                !Regex.IsMatch(usedSkill.Groups["x"].Value, @"\b(?:kahan|kaha|kidhar|kab|kaise|kyun|kyon|kyu|kitna|kitne|kitni|kaun|kaunsa|kis|kya)\b"))
                return $"Have you used {usedSkill.Groups["x"].Value}?";
            var knowsSkill = Regex.Match(s, @"^(?:kya\s+)?(?:aapko|apko|tumhe|tumko)\s+(?<x>[\w/.+#-]+(?:\s+[\w/.+#-]+){0,2}?)\s+(?:aata|aati|ata|ati|aate)(?:\s+(?:hai|he|h|hain))?$");
            if (knowsSkill.Success) return $"Do you know {knowsSkill.Groups["x"].Value}?";
            // Round 125, live model: "Total kitne saal ka experience hai?" was read as a skill called "total kitne saal", and "Kafka
            // mein kitne saal ka experience hai?" got the total years as Kafka's.
            if (Regex.IsMatch(s, @"^(?:(?:aapka|apka|aapko|your)\s+)?(?:total|overall|kul)\s+(?:kitne\s+(?:saal|varsh|years?)\s+(?:ka|ki)\s+)?(?:experience|exp|anubhav)\s+(?:kitna\s+)?(?:hai|he|h)$|" +
                                 @"^(?:(?:aapka|apka|aapko|your)\s+)?(?:total|overall|kul)\s+kitne\s+(?:saal|varsh|years?)\s+(?:ka|ki)\s+(?:experience|exp|anubhav)\s+(?:hai|he|h)$|" +
                                 @"^(?:aapko|apko|aapke paas)\s+kitne\s+(?:saal|varsh|years?)\s+(?:ka|ki)\s+(?:experience|exp|anubhav)\s+(?:hai|he|h)$"))
                return "How many years of experience do you have?";
            var expYears = Regex.Match(s, @"^(?<x>[\w/.+#-]+(?:\s+[\w/.+#-]+){0,2}?)\s+(?:mein|me|main|pe|par|ke saath|ke sath)\s+(?:kitne\s+(?:saal|varsh|years?)\s+(?:ka|ki)|kitna)\s+" +
                                          @"(?:experience|exp|anubhav)\s+(?:hai|he|h)$");
            if (expYears.Success && !Regex.IsMatch(expYears.Groups["x"].Value, @"^(?:total|overall|kul|aapka|apka|aapko)$"))
                return $"How many years of experience do you have in {expYears.Groups["x"].Value}?";
            var expSkill = Regex.Match(s,@"^(?:kya\s+)?(?:aapko\s+|aapke paas\s+|apke paas\s+)?(?<x>[\w/.+#-]+(?:\s+[\w/.+#-]+){0,2}?)\s+(?:mein|me|main|ka|ki)\s+(?:koi\s+)?" +
                                         @"(?:experience|exp|anubhav)(?:\s+(?:hai|he|h))?$");
            if (expSkill.Success) return $"Do you have experience with {expSkill.Groups["x"].Value}?";
            // "Kya aapke paas koi aur offer hai?" was General and once answered "Nahi, mere paas abhi koi aur offer nahi hai", a
            // fact nobody gave (round 57).
            if (Regex.IsMatch(s, @"\b(?:koi|aur|dusra|doosra|dusre|doosre|other|any)\s+(?:(?:aur|dusra|doosra|other|job)\s+)?offers?\b|" +
                                 @"\boffers?\s+(?:in hand|haath mein|hath mein|hand mein)\b"))
                return "Do you have any other offers?";
            // "Kya aap night shift kar sakte ho?" is yes or no, unless it asks to be told or shown something.
            if (Regex.IsMatch(s, @"^(?:kya|kia)\s+(?:aap|ap|aapne|apne|tum|tumne|aapko|apko)\b") &&
                !Regex.IsMatch(s, @"\b(?:bata|samjha|explain|describe|likh|dikha)\w*"))
                return "Are you able to do this?";
            var what = Regex.Match(s, @"^(.+?)\s+(?:kya|kia)\s+" + HinglishIs + "$");
            if (what.Success) return $"What is {Topic(what.Groups[1].Value)}?";
            // Any other sentence in front: judge the last one, which is the question (round 38).
            string[] sentences = Regex.Split(s, @"(?<=[.!?])\s+");
            if (sentences.Length > 1)
            {
                string last = HinglishForType(sentences[^1]);
                if (last != sentences[^1]) return last;
            }
            return original;
        }

        /// <summary>
        /// Whether the facts describe a fresher: no current job, so no notice period and no current pay (round 60). A date range
        /// that runs to the present is a job, whatever else the facts say.
        /// </summary>
        internal static bool FactsSayFresher(string facts)
        {
            string f = facts ?? "";
            if (Regex.IsMatch(f, @"\b(?:19|20)\d{2}\s*(?:-|–|—|to)\s*(?:present|now|current|till date|today)\b|\bcurrently (?:working|employed)\b", RegexOptions.IgnoreCase))
                return false;
            return Regex.IsMatch(f, @"\bfreshers?\b|\brecent(?:ly)? (?:graduated|graduate|grad)\b|\bfresh graduate\b|\bentry[- ]level\b|" +
                                    @"\bno (?:prior |previous )?(?:work|professional|industry|full[- ]time) experience\b", RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// Whether the facts say the candidate has no job now: a fresher, or every date range in the facts has ended before this
        /// year with none running to the present (round 63: a career switcher whose last job ended in 2021 was told "My notice
        /// period is [your notice period]"). Facts with no dates say nothing either way.
        /// </summary>
        internal static bool FactsSayNoCurrentJob(string facts)
        {
            string f = facts ?? "";
            if (FactsSayFresher(f)) return true;
            if (Regex.IsMatch(f, @"\bcurrently (?:working|employed)\b", RegexOptions.IgnoreCase)) return false;
            var ranges = Regex.Matches(f, @"\b(?:19|20)\d{2}\s*(?:-|–|—|to)\s*((?:19|20)\d{2}|present|now|current|till date|today)\b", RegexOptions.IgnoreCase);
            if (ranges.Count == 0) return false;
            int latest = 0;
            foreach (Match r in ranges)
            {
                if (!int.TryParse(r.Groups[1].Value, out int end)) return false;   // runs to the present
                latest = Math.Max(latest, end);
            }
            return latest < DateTime.Now.Year;
        }

        /// <summary>
        /// Round 76, live model: after "Why are you looking for a change?" the MORE TO SAY lines were "approach to handling
        /// high-volume Kafka streams" and "lessons learned from scaling PostgreSQL under load"; after "What are your expectations
        /// from this role?" "approaches to handling data consistency". What the person might add, asked about themselves, is about them.
        /// </summary>
        private const string PersonalMoreToSay =
            "The MORE TO SAY lines stay on this question: what you could add about yourself if asked, such as what you want in your " +
            "next team or what has shaped this view, never a technical topic, tool or system.";

        /// <summary>"How did your manager react?", "How did the client take it?", "What did your manager say?" (round 58).</summary>
        private static readonly Regex OtherPersonsReaction = new(
            @"\bhow did (?:your |the |ur |my )?(?<who>manager|boss|lead|team ?lead|supervisor|client|customer|stakeholders?|product owner|director|cto|ceo|leadership|management)" +
            @" (?:react|respond|take it|take the news|handle it|feel)\b|" +
            @"\bwhat did (?:your |the |ur )?(?<who>manager|boss|lead|team ?lead|supervisor|client|customer|stakeholders?|director|cto|ceo) (?:say|think|tell)\b|" +
            @"\bwhat was (?:your |the |ur )?(?<who>manager|boss|lead|team ?lead|supervisor|client|customer|stakeholders?)(?:'s)? (?:reaction|response)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// True when the question does not ask how someone else reacted, or when the earlier answer or the facts say how they
        /// did ("my manager thanked the team"); false when the reaction would have to be made up (round 58).
        /// </summary>
        internal static bool OtherPersonsReactionGiven(string question, string facts)
        {
            var m = OtherPersonsReaction.Match(HinglishForType(question ?? ""));
            if (!m.Success) return true;
            string earlier = (History.Count > 0 ? History[^1].A : "") + "\n" + (facts ?? "");
            string who = Regex.Escape(m.Groups["who"].Value).Replace(@"\ ", @"\s*");
            return Regex.IsMatch(earlier, @"\b" + who + @"s?\b[^.!?]{0,80}\b(?:said|says|told|asked|thanked|praised|reacted|responded|agreed|approved|" +
                                          @"appreciated|was (?:happy|pleased|upset|angry|concerned|worried|relieved|impressed)|felt)\b", RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// Whether the facts name a job before the current one: words that say so, or two date ranges ("2018 - 2021",
        /// "2021 - Present"). The introduction may mention earlier background only then (round 56).
        /// </summary>
        internal static bool FactsGiveEarlierRole(string facts)
        {
            string f = facts ?? "";
            if (Regex.IsMatch(f, @"\b(?:previously|previous (?:role|job|company|employer|position)|earlier (?:role|job|company|position)|" +
                                 @"before (?:that|this|joining)|prior (?:to|role|job)|former|formerly|internship|interned)\b", RegexOptions.IgnoreCase))
                return true;
            return Regex.Matches(f, @"\b(?:19|20)\d{2}\s*(?:-|–|—|to)\s*(?:(?:19|20)\d{2}|present|now|current|till date|today)\b",
                                 RegexOptions.IgnoreCase).Count >= 2;
        }

        /// <summary>"Why is there a gap in your resume?", "Can you explain the gap in your career?" (round 30).</summary>
        internal static readonly Regex CareerGapQuestion = new(
            @"\b(?:gap|career break|break in (?:your )?(?:career|employment|work)|time off)\b[^?.]{0,40}\b(?:resume|cv|career|employment|work|experience)\b|" +
            @"\b(?:resume|cv|career|employment)\b[^?.]{0,20}\bgap\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex PersonalQuestion = new(
            @"^what (?:is|are) your (?:[\w-]+ ){0,3}(?:style|hobbies|hobby|interests|passions?|goals?|values|motivations?|routine)\b|" +
            @"^what (?:is|was) your (?:current |previous |last |present |highest |latest )?(?:company|employer|organi[sz]ation|designation|" +
            @"title|qualification|degree|college|university|location|city|team size|(?:total |overall |work |relevant )?experience|background|" +
            @"profile|domain|tech stack|skill ?set|skills|area of expertise|expertise)\b|" +
            @"^how do (?:you|u) (?:prioriti[sz]e|keep (?:your skills|yourself|up)|stay (?:up to date|current|updated|motivated|organi[sz]ed)|" +
            @"learn new|manage your time|balance|unwind|relax)\b", RegexOptions.Compiled);

        /// <summary>
        /// The candidate's own figure: "What is your CSAT score?", "What is your AHT?", "What was your target achievement?"
        /// (round 61). The definition rule took them as terms to explain.
        /// </summary>
        internal static readonly Regex PersonalMetric = new(
            @"\bwhat (?:is|was|are|were) (?:your|ur) (?:current |last |latest |average |monthly |quarterly |yearly |overall |personal |typical )?" +
            @"(?:csat|nps|aht|fcr|kpis?|(?:quality|qa|csat|nps|performance|appraisal|customer satisfaction) (?:score|rating)|scores?|targets?|" +
            @"target achievement|achievements? (?:against|vs) target|productivity|typing speed|wpm|sales(?: numbers?| figures?| targets?)?|revenue|" +
            @"quota(?: attainment)?|conversion(?: rate)?|appraisal(?: rating)?|ratings?|utili[sz]ation|" +
            // Round 72, a recruiter: "What is your offer to joining ratio?" claimed "a solid conversion" nobody gave.
            @"(?:offer[- ]to[- ]join(?:ing)?|offer acceptance|joining|closure|selection|conversion|attrition|retention|hit|success|win) (?:ratio|rate))\b|" +
            // Round 73, a teacher: "What is the pass percentage of your students?" was a technical definition.
            @"\bwhat (?:is|was) the (?:pass|success|placement|selection|conversion|retention|completion|attendance) (?:percentage|rate|ratio) of (?:your|ur) \w+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// The person's own outlook: "What are you passionate about?", "What is your dream job?", "How do you measure success?",
        /// "What are your expectations from this role?" (round 69). The definition rule took them as terms, and the live answers
        /// were tool lists ("using PostgreSQL for strong consistency and Redis for fast caching" for a dream job).
        /// </summary>
        internal static readonly Regex PersonalOutlook = new(
            @"\bwhat (?:are|r) (?:you|u) (?:most |really |truly )?passionate about\b|\bwhat (?:is|was) (?:your|ur) (?:dream (?:job|role|company)|ideal (?:job|role))\b|" +
            @"\bhow do (?:you|u) (?:measure|define|see) success\b|\bwhat does success (?:mean|look like) (?:to|for) (?:you|u)\b|" +
            @"\bwhat (?:are|is) (?:your|ur) expectations?\b|" +
            // Round 73, a teacher: "What is your teaching philosophy?" was a technical definition.
            @"\bwhat (?:is|was) (?:your|ur) (?:\w+ )?philosophy\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // The personal questions the general format gives a format of their own (rounds 29, 50 and 53), read on lower case.
        private static readonly Regex HobbiesQuestion = new(
            @"\b(?:hobbies|hobby|interests outside|free time|spare time|outside (?:of )?work|for fun)\b", RegexOptions.Compiled);
        private static readonly Regex FeedbackReceivedQuestion = new(
            @"\bwhat (?:feedback|kind of feedback|praise) (?:have|did|do) (?:you|u) (?:receive|received|get|got|gotten)\b|" +
            @"\bfeedback (?:have you|did you|you have|you've) (?:received|got|gotten)\b|\bwhat did your (?:manager|boss|lead|team ?lead|supervisor) (?:say|tell)\b",
            RegexOptions.Compiled);
        private static readonly Regex DescribeYouQuestion = new(
            @"\bhow (?:would|will|do|does|might) (?:your |ur )?(?:manager|boss|lead|team ?lead|supervisor|colleagues?|co-?workers?|" +
            @"teammates?|peers?|team|friends?|reports?) (?:describe|see|rate|call|define)\b|" +
            @"\bwhat would (?:your |ur )?(?:manager|boss|lead|colleagues?|co-?workers?|teammates?|team|peers?) say about (?:you|u)\b",
            RegexOptions.Compiled);
        private static readonly Regex CareerGoalsQuestion = new(
            @"\b(?:where do (?:you|u) see yourself|career (?:goals?|plans?|aspirations?|path)|(?:long|short)[- ]term (?:goals?|plans?)|" +
            @"(?:five|5|ten|10|three|3) years from now|future (?:goals?|plans?)|what do (?:you|u) want to (?:become|be|achieve))\b",
            RegexOptions.Compiled);

        /// <summary>
        /// A question about the person, which stands on its own however short it is and whatever was asked before it. Round 83,
        /// live model, after one earlier answer: "What is your dream job?" listed Java 17, Spring Boot, Kafka, PostgreSQL and AWS
        /// EKS, "How would your manager describe you?" listed the same, and "What are your strengths?" read the stack out. Any
        /// question of six words or fewer with "what" or "how" in it was a drill-down, and the drill-down format ("CITE the exact
        /// specifics ... tool names") comes before every personal format; "What is your notice period?" and "What is your
        /// current CTC?" lost theirs the same way. A question that points back ("you said", "that") is still a drill-down.
        /// </summary>
        private static bool StandsOnItsOwn(string question)
        {
            string e = HinglishForType(question ?? "").ToLower();
            if (Regex.IsMatch(e, @"\b(?:you|u) (?:just )?(?:said|mentioned|told|stated)\b|\b(?:earlier|before|that|those|it)\b")) return false;
            if (DetectType(question ?? "") is QuestionType.Intro or QuestionType.Weakness or QuestionType.WhyRole or QuestionType.Salary or
                QuestionType.Availability or QuestionType.InterviewClosing or QuestionType.CandidateQuestions)
                return true;
            return PersonalOutlook.IsMatch(e) || LeavingQuestion.IsMatch(e) || CareerGapQuestion.IsMatch(e) || HobbiesQuestion.IsMatch(e) ||
                   FeedbackReceivedQuestion.IsMatch(e) || DescribeYouQuestion.IsMatch(e) || CareerGoalsQuestion.IsMatch(e);
        }

        /// <summary>
        /// The skill a yes or no experience question asks about: "Have you worked with Docker?" gives "Docker". Empty for anything
        /// else: "Do you know what a deadlock is?", "Do you know Hindi?", "Do you know our company?" (round 90).
        /// </summary>
        internal static string AskedSkill(string question)
        {
            var m = Regex.Match(question ?? "",
                @"\b(?:have (?:you|u) (?:ever )?(?:worked (?:with|on)|used|tried)|do (?:you|u) know|are (?:you|u) familiar with|" +
                @"do (?:you|u) have (?:any )?(?:experience|exposure|knowledge) (?:with|in|of|on)|any experience (?:with|in))\s+" +
                @"(?<x>[\w.#+/-]+(?: [\w.#+/-]+){0,3}?)(?:\s+(?:before|ever|at all|in production|at work|professionally))?\s*[?.!]*\s*$",
                RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            string x = m.Groups["x"].Value.Trim();
            if (Regex.IsMatch(x, @"^(?:what|how|why|when|where|which|who|whom|if|whether|about|anyone|someone|anything|our|the company|this company|us|me|him|her|them|it|that)\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(x, @"^(?:hindi|english|tamil|telugu|kannada|marathi|bengali|gujarati|malayalam|punjabi|urdu|french|german|spanish|japanese|arabic)$", RegexOptions.IgnoreCase))
                return "";
            // Round 97, live model: "Have you used a CRM?" looked for "a CRM" and missed "CRM (Salesforce Service Cloud)" in the facts.
            return Regex.Replace(x, @"^(?:a|an|the|any)\s+", "", RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// Whether the facts give a skill, under its own name written any way ("Springboot" for "Spring Boot", "NodeJS" for
        /// "Node.js") or under a name that includes it (EKS is Kubernetes on AWS; PostgreSQL is SQL). Round 92, live model: round
        /// 90's answer for a skill not in the facts went to "Have you worked with Springboot?" ("the typical environment where
        /// Spring Boot would be used") and "Do you know Kubernetes?" with EKS in the facts.
        /// </summary>
        internal static bool FactsNameSkill(string skill, string facts)
        {
            string f = facts ?? "";
            // Round 123, live model: "Have you used Apache Kafka?" explained Kafka to someone who runs it, and "Do you know Amazon
            // EKS?" ended "In my own work I have used AWS" for an EKS user. The vendor's name, or "framework", is set aside.
            string bare = Regex.Replace((skill ?? "").Trim(), @"^(?:apache|amazon|aws|microsoft|ms|google|oracle|ibm|adobe|meta)\s+", "", RegexOptions.IgnoreCase);
            bare = Regex.Replace(bare, @"\s+(?:framework|platform)$", "", RegexOptions.IgnoreCase);
            if (bare.Length > 0 && !bare.Equals((skill ?? "").Trim(), StringComparison.OrdinalIgnoreCase) && FactsNameSkill(bare, f)) return true;
            string letters = Regex.Replace((skill ?? "").ToLowerInvariant(), @"[\s.\-_]", "");
            if (letters.Length == 0) return false;
            // Each letter may be followed by a space, dot or hyphen in the facts; nothing may run on after the last one, so
            // "Java" is not found in "JavaScript".
            string spaced = string.Join(@"[\s.\-_]?", letters.Select(c => Regex.Escape(c.ToString())));
            if (Regex.IsMatch(f, @"(?<![\w])" + spaced + @"(?![\w])", RegexOptions.IgnoreCase)) return true;
            foreach (var (asked, evidence) in SkillEvidence)
                if (Regex.IsMatch(skill.Trim(), "^(?:" + asked + ")$", RegexOptions.IgnoreCase) &&
                    Regex.IsMatch(f, @"(?<![\w])(?:" + evidence + @")(?![\w])", RegexOptions.IgnoreCase))
                    return true;
            return false;
        }

        // A skill asked about, and the names in the facts that show it. One way only: EKS shows Kubernetes, Kubernetes does not show EKS.
        private static readonly (string Asked, string Evidence)[] SkillEvidence =
        {
            (@"postgres|postgresql|psql", @"postgres(?:ql)?|psql"),
            (@"kubernetes|k8s|kube", @"kubernetes|k8s|eks|aks|gke|openshift"),
            (@"aws|amazon web services|amazon cloud", @"aws|amazon web services|eks|ec2|s3|lambda|rds|dynamodb|sqs|sns|cloudwatch|ecs|fargate"),
            (@"sql|rdbms|relational databases?", @"sql|postgres(?:ql)?|mysql|mariadb|oracle|sqlite|sql server|mssql|t-sql|pl/sql|rdbms"),
            (@"nosql|no sql", @"nosql|mongo(?:db)?|cassandra|dynamodb|redis|couchbase|cosmos ?db|elasticsearch"),
            (@"javascript|js", @"javascript|js|typescript|node(?:\.?js)?|react(?:\.?js)?|angular|vue(?:\.?js)?"),
            (@"mongo|mongodb", @"mongo(?:db)?"),
            (@"gcp|google cloud(?: platform)?", @"gcp|google cloud|gke|bigquery"),
            (@"azure|microsoft azure", @"azure|aks"),
            (@"(?:the )?cloud|cloud computing|public cloud", @"aws|azure|gcp|google cloud|eks|aks|gke|ec2|s3|cloud"),
            (@"containers?|containeri[sz]ation", @"docker|kubernetes|k8s|eks|aks|gke|ecs|openshift|containers?"),
            (@"messaging|message (?:queues?|brokers?)|event streaming|pub ?sub", @"kafka|rabbitmq|sqs|sns|pub ?sub|activemq|kinesis"),
            (@"caching", @"redis|memcached|caching|cache"),
            (@"spring", @"spring(?: boot| mvc| cloud)?"),
        };

        private static readonly Regex SpokenLanguage = new(
            @"\b(?<lang>hindi|tamil|telugu|kannada|marathi|bengali|bangla|gujarati|malayalam|punjabi|urdu|odia|oriya|assamese|konkani|french|german|spanish|" +
            @"japanese|arabic|mandarin|chinese|korean|portuguese|italian|russian|dutch)\b", RegexOptions.Compiled);

        /// <summary>
        /// The format for a question about the candidate's spoken languages that the facts do not settle, or "" (round 98). English,
        /// the interview's own language, and a language the facts give are answered as any other question.
        /// </summary>
        internal static string SpokenLanguageGap(string english, string facts)
        {
            string e = english ?? "";
            if (Regex.IsMatch(e, @"\b(?:which|what|how many) (?:other )?languages (?:do|can|could) (?:you|u) (?:speak|converse|communicate)\b|" +
                                 @"\blanguages (?:do|can) (?:you|u) speak\b|\b(?:mother tongue|native language|spoken languages|languages known)\b"))
                return "1 short sentence in English: \"I speak English\", adding any other spoken language the verified facts give. " +
                       "Never name another language yourself. Never write a placeholder in brackets.";
            var m = SpokenLanguage.Match(e);
            if (!m.Success || !Regex.IsMatch(e, @"\b(?:know|speak|fluent|comfortable|handle (?:calls|customers|chats?|clients)|take calls|read|write|" +
                                               @"converse|communicate|proficien\w*|bol)\b"))
                return "";
            string lang = char.ToUpperInvariant(m.Groups["lang"].Value[0]) + m.Groups["lang"].Value[1..];
            if (Regex.IsMatch(facts ?? "", @"\b" + Regex.Escape(lang) + @"\b", RegexOptions.IgnoreCase)) return "";
            // First live run: 4 of 6 went on after the gap ("[your level in Telugu] I can handle calls in Telugu."), so the whole
            // sentence is given.
            return $"Whether and how well the candidate speaks {lang} is not in the verified facts. Reply with exactly this one sentence " +
                   $"and nothing before or after it, in English: \"Let me tell you honestly where I stand with {lang}.\" The candidate says " +
                   "the rest; never add a level, a yes, a no or anything about calls. Never write a placeholder in brackets.";
        }

        private static bool SkillIsUnnamed(string skill, string facts) =>
            !FactsNameSkill(skill, facts) && !(DeveloperBasics.IsMatch(skill) && FactsShowSoftwareWork(facts));

        /// <summary>Round 90's answer for a skill the facts do not name: what it is, then the closest real work, claiming nothing.</summary>
        private static string UnnamedSkillFormat(string skill, string facts) =>
            $"2 short sentences, about 25 to 45 words. {skill} is not named in the verified facts, so never claim to have used it " +
            "and never flatly say no either: the candidate may know it. Say in one plain line what it is or what it is for, " +
            "showing you understand it. Then one sentence that starts \"In my own work I have\" and names the one piece of work " +
            "or tool in the facts closest to it, exactly as they give it, never the whole list: never say that you, your team or your project used " +
            $"{skill} " +
            "or anything like it, not even for small scripts or setup. Never invent a project, version or length of time." +
            PartlyNamedHint(skill, facts);

        /// <summary>
        /// The skill a "how many years / how long / how much experience ... with X" question asks about, or "" (round 124).
        /// </summary>
        internal static string DurationSkill(string english)
        {
            var m = Regex.Match(english ?? "", @"^how (?:many years(?: of (?:experience|exp))?(?: (?:do|have) (?:you|u)(?: have| got)?)?|long (?:have|did) (?:you|u) (?:worked|been working|used|been using)|" +
                                                @"much (?:experience|exp|hands-on experience) (?:do|have) (?:you|u)(?: have| got)?|many years have (?:you|u) (?:worked|been working|used))\s+" +
                                                @"(?:in|with|on|using|of)\s+(?<x>[\w.#+/-]+(?:\s+[\w.#+/-]+){0,2}?)\s*[?.!]*\s*$", RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            string x = Regex.Replace(m.Groups["x"].Value.Trim(), @"^(?:a|an|the)\s+", "", RegexOptions.IgnoreCase);
            return Regex.IsMatch(x, @"^(?:total|it|this|that|them|your career|the industry|industry|software|the field|this field|your field|your role|this role)$", RegexOptions.IgnoreCase) ? "" : x;
        }

        private static bool SkillDurationGiven(string skill, string text) =>
            Regex.IsMatch(text ?? "", Regex.Escape(skill) + @"[^.\n]{0,25}?\b\d+\+?\s*(?:years?|yrs)\b|\b\d+\+?\s*(?:years?|yrs)\b[^.\n]{0,15}?" + Regex.Escape(skill),
                          RegexOptions.IgnoreCase);

        /// <summary>
        /// When the facts give part of an unnamed skill's name, that work is the closest. Round 122, live model, a recruiter who
        /// sources on LinkedIn: "Have you used LinkedIn Recruiter?" linked to Zoho Recruit 2 of 2.
        /// </summary>
        private static string PartlyNamedHint(string skill, string facts)
        {
            foreach (string word in Regex.Split(skill ?? "", @"[\s/-]+"))
                if (word.Length >= 4 && !Regex.IsMatch(word, @"^(?:tool|tools|framework|platform|service|services|cloud|data|based|server|studio)$", RegexOptions.IgnoreCase) &&
                    Regex.IsMatch(facts ?? "", @"(?<![\w])" + Regex.Escape(word) + @"(?![\w])", RegexOptions.IgnoreCase))
                    return $" The facts do mention {word}: the work they give with {word} is the closest, so name that.";
            return "";
        }

        // The basics of a developer's own field, never a tool to leave unclaimed (round 101).
        private static readonly Regex DeveloperBasics = new(
            @"^(?:oop|oops|object[- ]oriented(?: programming| design)?|multi-?threading|concurrency|threads|design patterns?|data structures?(?: and algorithms)?|" +
            @"algorithms?|dsa|rest(?:ful)?(?: apis?| services| web services)?|apis?|web services|http|json|git|github|version control|unit tests?|unit testing|" +
            @"testing|debugging|code reviews?|solid(?: principles)?|agile|scrum|sql|databases?|exception handling|collections)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static bool FactsShowSoftwareWork(string facts) =>
            Regex.IsMatch(facts ?? "", @"\b(?:java|python|c#|c\+\+|javascript|typescript|golang|kotlin|ruby|php|node\.?js|developer|software|programming|" +
                                       @"programmer|backend|frontend|full ?stack|microservices?|computer science)\b", RegexOptions.IgnoreCase);

        /// <summary>
        /// A choice for a stated use (round 87): "Which database would you use for analytics?". Round 117: "... to <do something>" too
        /// ("Which language would you pick to write a quick script?" picked Java "because it's already in our stack"), but never a
        /// question about a person ("What three words would you use to describe yourself?").
        /// </summary>
        private static readonly Regex ChoiceForAUse = new(
            // "What approach would you use to debug a memory leak?" is a technical question, not a choice of tool.
            @"^(?!.*\b(?:describe|yourself|your (?:manager|boss|team|colleagues?|friends?)|approach|steps?|method|strategy|process|technique|way)\b)" +
            @"(?:.*\b(?:would|will|should|could) (?:you|u|we|one|i) " +
            @"(?:use|choose|pick|go with|recommend|prefer|reach for)\b[^?.]{0,40}\b(?:for|to)\b|.*\b(?:is|are) (?:the )?(?:best|better|right|ideal|good|" +
            @"most suitable)\b[^?.]{0,15}\bfor\b|.*\bbest (?:database|db|tool|framework|language|cloud|stack)s? for\b)", RegexOptions.Compiled);

        private const string ChoiceForAUseFormat =
            "One short spoken paragraph, 40 to 70 words. Name the choice that fits the use asked about, the main reason it fits, " +
            "and the trade-off or when you would pick something else. Choose for that use, not because it is what you already " +
            "run: bring in your own work only where it truly is the same kind of use, and tell nothing as having happened.";

        /// <summary>What something did to customers or the business: "What was the impact on the customer?" (round 109).</summary>
        private static readonly Regex ImpactQuestion = new(
            @"\b(?:impact|effect|affect)\w*\b[^?.]{0,20}\b(?:on|for)\b[^?.]{0,12}\b(?:customers?|users?|clients?|business|revenue|sales|company)\b|" +
            @"\bhow did (?:it|that|this|the (?:issue|bug|outage|incident|problem)) (?:affect|impact|hurt)\b|" +
            @"\b(?:business|customer|user|client|revenue) (?:impact|effect)\b", RegexOptions.Compiled);

        /// <summary>Whether the earlier answer or the facts say what happened to customers or the business.</summary>
        private static bool ImpactGiven(string facts) =>
            Regex.IsMatch((History.Count > 0 ? History[^1].A : "") + "\n" + (facts ?? ""),
                @"\b(?:customers?|users?|clients?|revenue|refunds?|complain\w*|tickets?|charged|reconcil\w*|lost|saved|downtime|outage)\b", RegexOptions.IgnoreCase);

        /// <summary>A working condition asked as yes or no: shifts, nights, weekends, on call, travel, office days (round 89).</summary>
        private static readonly Regex WorkCondition = new(
            // Round 126: "shift" alone is moving ("Can you shift to Bangalore?"), not a working shift.
            @"\b(?:shifts|(?:day|morning|evening|general|late|early|us|uk|split|graveyard|weekend)\s+shift|night|nights|weekends?|on[- ]?call|travel(?:ling|ing)?|" +
            @"overtime|work from (?:the )?office|wfo|onsite|on-site|odd hours|late hours|public holidays|24/7|24x7|production support|rotational|rotation)\b",
            RegexOptions.Compiled);

        /// <summary>Moving for the job: "relocate", "shift to Bangalore", "move to Pune" (round 126).</summary>
        private static readonly Regex RelocationQuestion = new(@"relocat|\b(?:shift|shifting|move|moving)\s+to\b", RegexOptions.Compiled);

        /// <summary>Which tool the candidate or their team uses: "What tool do you use for CI/CD?", "Which IDE do you use?".</summary>
        private static readonly Regex OwnToolQuestion = new(
            // "Which data structure do you use for an LRU cache?" is a technical question, not the candidate's tooling.
            @"\b(?:what|which) (?!(?:[\w/-]+ ){0,2}(?:data structure|algorithm|approach|pattern|technique|method|strateg|way\b|logic|formula|steps?\b))" +
            @"(?:[\w/-]+ ){0,3}(?:do|does) (?:you|u|your team|your company|you guys|your organi[sz]ation) (?:currently |mostly |usually |mainly )?use\b",
            RegexOptions.Compiled);

        /// <summary>A short question that points back at what was just said: "How did you fix it?", "What was the team size?".</summary>
        private static readonly Regex PointsBackAtAnswer = new(
            @"\b(?:it|its|that|this|those|these|they|them|there|then)\b|\b(?:did|were|was|had) (?:you|u|your|the|it|they|that|this)\b|" +
            @"\b(?:your|the) team\b|\bteam size\b|\byour (?:role(?! model)|part|project|stack|setup)\b|" +
            // Round 107: "How many orders were affected?" after a story; round 108: "What happened next?".
            @"\b(?:were|was) (?:affected|impacted|involved|lost|duplicated)\b|\bwhat happened (?:next|then|after(?:wards)?)\b", RegexOptions.Compiled);

        internal static bool IsOwnWorkQuestion(string question) =>
            Regex.IsMatch(question ?? "", @"\b(?:your|ur) (?:current |last |recent |previous |present |latest |main |own )?(?:project|projects|role|roles|responsibilit\w*|day to day|day-to-day)\b", RegexOptions.IgnoreCase) ||
            (question ?? "").Contains("roles and responsibilities", StringComparison.OrdinalIgnoreCase) ||
            OwnPracticeQuestion.IsMatch(question ?? "");

        /// <summary>
        /// How the candidate does their own work: "How do you deploy your services?", "How do you test your code?". Round 93, live
        /// model: in the technical format these said "runs a Helm chart", "Prometheus ... Grafana ... I use these tools in my
        /// current work" and told an alarm that never happened, 6 of 10 with something the facts never give.
        /// </summary>
        private static readonly Regex OwnPracticeQuestion = new(
            @"\bhow (?:do|does|did) (?:you|u|your team|you guys|your company) (?:usually |normally |typically |generally )?(?:\w+ ){1,2}?(?:your|ur|our) " +
            @"(?:\w+ ){0,2}?(?:services?|microservices?|code|codebase|apis?|endpoints?|applications?|apps?|systems?|deployments?|releases?|databases?|" +
            @"schemas?|tests?|pipelines?|infrastructure|clusters?|logs?|builds?|features?|data|software|product)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static QuestionType DetectType(string q)
        {
            q = HinglishForType(q);   // round 36: classified as the English question it asks
            string t = q.ToLower().Trim();
            bool hasQuestionMark = t.Contains('?');

            // Closing turns have to win over generic yes/no and follow-up rules.
            // "Do you have any questions?" otherwise becomes a yes/no answer, and
            // "want me to go deeper?" otherwise asks for yet another long answer.
            if (IsCandidateQuestionInvitation(t))
                return QuestionType.CandidateQuestions;
            if (InCandidateQuestionPhase() && IsCandidateQuestionFollowUp(t))
                return QuestionType.CandidateQuestions;
            if (IsInterviewEndStatement(t))
                return QuestionType.InterviewClosing;

            // Once the candidate has been invited to ask questions, a long turn from
            // the interviewer is their answer. A real one ("Then there is the trading
            // impact side ... the bar is basically, does it move the needle enough?")
            // was answered with a paragraph reciting it back.
            if (PriorCandidateQuestionInvitations() > 0 &&
                Regex.Matches(t, @"[\p{L}\p{N}']+").Count >= 45 &&
                !t.TrimEnd().EndsWith("?") &&
                !Regex.IsMatch(t, @"\b(your|yourself|tell me|walk me|can you|could you|would you|do you)\b"))
                return QuestionType.ContextStatement;

            // Coding and task requests first. "I'm going to give you an exercise:
            // write a function..." starts like an introduction, and "For this next
            // exercise I want a function..." is long with no question mark; both
            // were only acknowledged because the rules below ran first.
            if (IsCodingRequest(t))
                return QuestionType.Coding;
            // Round 48: right after a code answer, "Can you optimize that?", "Can you do it in O(n)?" were yes or no and the
            // live model answered in words with no code; "Now do it iteratively" came back in Java after Python.
            if (History.Count > 0 && History[^1].A.Contains("```") && CodeChangeRequest.IsMatch(t) && PointsAtTheCode.IsMatch(t) &&
                Regex.Matches(t, @"[\p{L}\p{N}']+").Count <= 16)
                return QuestionType.Coding;
            // Round 80, live model: "What is the time complexity?" right after a code answer was a technical definition and
            // ended "In the services I build with Java and Spring Boot we often need that kind of single-pass logic". It asks
            // about the code just given.
            if (History.Count > 0 && History[^1].A.Contains("```") && Regex.Matches(t, @"[\p{L}\p{N}']+").Count <= 12 &&
                Regex.IsMatch(t, @"\b(?:time|space|runtime|memory) complexity\b|\bbig ?o\b|\bhow would (?:you|u) test (?:it|this|that|the code|the function)\b"))
                return QuestionType.FollowUp;

            bool startsWithInterviewerInfo =
                t.StartsWith("my name is") || t.StartsWith("i am ") || t.StartsWith("i'm ") ||
                t.StartsWith("we are ") || t.StartsWith("we're ") || t.StartsWith("this role") ||
                t.StartsWith("this position") || t.StartsWith("our company") ||
                t.StartsWith("the company") || t.StartsWith("i work at") ||
                t.StartsWith("i work for") || t.StartsWith("i currently") ||
                t.StartsWith("just so you know") || t.StartsWith("fyi") || t.StartsWith("by the way");
            if (startsWithInterviewerInfo && !hasQuestionMark)
                return QuestionType.ContextStatement;

            // Interviewers often explain a process or answer the candidate's
            // question in a long declarative turn. Treat that as conversation to
            // acknowledge, not as a prompt to recite the same content back.
            bool startsLikeQuestionOrCommand = Regex.IsMatch(t,
                @"^(what|why|how|when|where|who|which|do|does|did|is|are|can|could|would|will|have|has|tell|describe|explain|define|compare|walk|give|share|write|create|build|implement|develop|generate|code|program|solve|show)\b");
            // Spoken requests rarely open with the textbook question word, and
            // recognition often drops the question mark: "So for this next one I
            // want you to describe how you would design a URL shortener", "I'd
            // like you to walk me through...", "Now imagine you are leading...".
            // All of those were only acknowledged. An explanation talks about the
            // team and the process; a request is addressed to the candidate.
            bool addressesCandidate = Regex.IsMatch(t,
                @"\b(you|your|yourself|walk me|tell me|imagine|suppose|let's say|lets say|assume|design|debug|describe|explain|implement|build)\b");
            // And positive evidence that the interviewer is describing something
            // (we, our, the team, the role), rather than treating any long
            // unpunctuated sentence as context. When unsure, answer it.
            bool explainsSomething = Regex.IsMatch(t,
                @"\b(we|we're|we've|we'll|our|the team|this team|the company|the role|this role|the position|the process|the interview|the project|the product)\b");
            if (!hasQuestionMark && !startsLikeQuestionOrCommand && !addressesCandidate && explainsSomething &&
                Regex.Matches(t, @"[\p{L}\p{N}']+").Count >= 18)
                return QuestionType.ContextStatement;
            // Round 44: a shorter line about the interviewer's own team or product ("Our team handles the payments platform
            // and we are migrating to microservices this year", 17 words) was a question, and after Space the answer
            // invented a migration the candidate had led. Nothing in it asks or speaks to the candidate.
            if (!hasQuestionMark && !addressesCandidate &&
                Regex.IsMatch(t, @"^(?:(?:so|okay|ok|alright|right|well)[,\s]+)*(?:our (?:team|product|platform|stack|project|department|group|org|" +
                                 @"organi[sz]ation|clients?|customers?|company|business|tech stack)|we (?:use|have|build|are building|are migrating|" +
                                 @"are moving|work|mostly|currently|recently|also|handle|run|ship|sell|serve|just))\b") &&
                !Regex.IsMatch(t, @"\b(?:how|what|why|which|when|where|who|can|could|would|will|do|does|did|tell|describe|explain|walk)\b(?![-'])"))
                return QuestionType.ContextStatement;

            if ((t.Contains("what") || t.Contains("tell me")) &&
                (t.Contains("my name") || t.Contains("what i do") || t.Contains("what do i do") ||
                 t.Contains("who am i") || t.Contains("where do i work") ||
                 t.Contains("what i said") || t.Contains("what i told") ||
                 t.Contains("what did i say") || t.Contains("what i just said")))
                return QuestionType.MemoryRecall;

            if (t.Contains("tell me more") || t.Contains("can you elaborate") ||
                t.Contains("expand on that") || t.Contains("go deeper") ||
                Regex.IsMatch(t, @"\bwhat do (?:you|u) mean by (?:that|it|this|those|these|the last|what you said)\b") || t.Contains("elaborate on") ||
                t.Contains("go on") || t.Contains("continue") ||
                // "Can you give me more details?" was General (round 30).
                t.Contains("more details") || t.Contains("more detail") || t.Contains("explain more") || t.Contains("say more"))
                return QuestionType.FollowUp;
            // Round 45: "Why?", "Any example?", "And the downside?" after an answer were General, and on the live model "Any
            // example?" invented a Memcached cache in the candidate's own system. Only right after an answer.
            if (History.Count > 0 && IsShortFollowUp(t))
                return QuestionType.FollowUp;

            // Coding requests are detected at the top of this method, before the
            // acknowledge-only rules and the generic yes/no check.

            // Story requests that happen to open like a yes/no question. "Can you
            // think of a specific project where you and a researcher disagreed?" was
            // classed YesNo in a real session and got a short yes/no style answer
            // where the interviewer wanted the story.
            if (Regex.IsMatch(t,
                    @"\b(can you think of|could you think of|can you recall|do you remember a|a specific (project|time|situation|example|case)|a time (when|where)|(project|situation|case) where)\b"))
                return QuestionType.Behavioral;

            // "Can you tell me about the RESTful services you built?" is a request.
            // It was classed YesNo and answered in one or two sentences: in one real
            // interview 14 of 31 turns opened "Can you tell me", "Can you describe"
            // or "Can you please describe", and every one came back thin. The
            // request is classified by what is asked for, without the polite prefix.
            // Round 54: "Can you start by telling me about yourself?" was a yes or no question; what follows "start by" is the request.
            var startBy = Regex.Match(t, @"^(?:(?:so|and|okay|ok|now|alright)[,\s]+)*(?:can|could|would|will) (?:you|u) (?:please |just )?(?:start|begin) (?:by|with) (\w+)(.*)$");
            if (startBy.Success && GerundRequests.TryGetValue(startBy.Groups[1].Value, out string? verb))
                return DetectType(verb + startBy.Groups[2].Value);

            var politeRequest = Regex.Match(t,
                // "Can you just walk me through your resume" (round 12): "just" broke the match and it became a yes/no
                // question answered in a sentence or two.
                @"^(?:so |and |okay |ok |now |alright )?(?:can|could|would|will) (?:you|u) (?:(?:please|just|kindly|quickly|briefly|once) )*(?=(?:tell|walk|describe|explain|define|compare|differentiate|distinguish|talk|share|give|go over|go through|elaborate|expand|read|list|summari[sz]e|brief|take me|help me understand)\b)");
            if (politeRequest.Success)
            {
                string rest = t[politeRequest.Length..];
                // "Can you explain the gap in your resume?" is not the introduction (round 30).
                if (!CareerGapQuestion.IsMatch(rest) &&
                    Regex.IsMatch(rest, @"\b(your|ur) (?:past |previous |work |professional |overall )?(experience|background|resume|career|journey)\b(?! (?:with|in|on|using|of|at)\b)"))
                    return QuestionType.Intro;
                var inner = DetectType(rest);
                return inner == QuestionType.YesNo ? QuestionType.General : inner;
            }

            // "How do you see a role like this fitting into that path?" and "Where do
            // you see yourself in five years?" are about the candidate's direction,
            // not a technical explanation.
            if (Regex.IsMatch(t, @"\b(how|where) do (you|u) see\b"))
                return QuestionType.General;

            // Work authorization and visa questions. "what is cap extension?" (the
            // H-1B cap-gap) was explained like a technical term, stating immigration
            // rules as fact. These are answered from the profile only.
            if (IsWorkAuthorizationQuestion(t))
                return QuestionType.YesNo;
            // "Any other offers?" was General (round 41).
            if (IsOffersQuestion(t))
                return QuestionType.YesNo;

            // Round 54: "Can you join in 30 days?", "Could you start next week?" were yes or no, and with a 60 day notice the
            // live model refused flatly ("No ... That's the earliest I could start") without offering to check a shorter notice.
            if (Regex.IsMatch(t, @"\b(?:can|could|will|would) (?:you|u) (?:be able to )?(?:join|start(?! (?:by|with)\b))\b[^?.]{0,25}" +
                                 @"\b(?:in|within|by|from|next|immediately|asap|right away|early|earlier|sooner|before|after|tomorrow|today)\b"))
                return QuestionType.Availability;

            // Round 72, a recruiter: "How do you negotiate salary with a candidate?" was the candidate's own pay question. Someone
            // else's pay, handled as part of the job, is about how the candidate works.
            if (Regex.IsMatch(t, @"\bhow do (?:you|u) (?:negotiate|discuss|handle|close|manage) (?:the )?(?:salary|salaries|ctc|offers?|compensation|pay)\b[^?.]{0,20}" +
                                 @"\b(?:with|for) (?:a |an |the )?(?:candidates?|employees?|new hires?|people|clients?|vendors?)\b"))
                return QuestionType.Situational;
            // Round 59, live model: "Is your notice period negotiable?" answered "Yes, my notice period is negotiable" 2 of 2 and
            // "Are you serving notice?" "Yes, I am currently serving notice", facts nobody gave, as yes or no questions; "What is
            // your last working day?" was Technical. The notice is answered from the profile only, by the start date format.
            if (Regex.IsMatch(t, @"\b(?:notice period|serving (?:your |the |my )?notice|on notice|buy ?out (?:your |the )?notice|notice buy ?out|" +
                                 @"last working (?:day|date)|relieving date)\b"))
                return QuestionType.Availability;
            // "What is your fixed and variable?" was Technical: one run explained the words, the other tied the bonus to
            // "key delivery targets", nobody's fact. Pay parts are pay.
            // Round 70: "the variable part of a URL path" and "the take-home message of the CAP theorem" were pay questions;
            // the pay words now need pay around them.
            if (Regex.IsMatch(t, @"\b(?:fixed (?:and|&|\+) variable|variable pay|variable (?:part|portion|component) of (?:your |ur |the )?(?:ctc|salary|pay|package|compensation)|" +
                                 @"(?:ctc|salary|pay) break ?-?up|in[- ]hand (?:salary|pay|amount)|(?:your|ur) take[- ]home|take[- ]home (?:salary|pay|amount|ctc))\b|" +
                                 @"\b(?:salary|ctc|pay|package) (?:is |be )?negotiable\b"))
                return QuestionType.Salary;

            if (Regex.IsMatch(t, @"^(are you|do you|can you|will you|have you|is your|would you|did you|are u|r u)"))
                return QuestionType.YesNo;

            if (t.Contains("stem opt") || t.Contains("work authorization") ||
                t.Contains("sponsorship") || t.Contains("relocat") ||
                t.Contains("visa") || t.Contains("authorized to work") ||
                t.Contains("willing to") || t.Contains("open to remote") ||
                t.Contains("background check") || t.Contains("drug test") ||
                t.Contains("citizen") || t.Contains("green card") ||
                t.Contains("overtime") || t.Contains("travel required") ||
                t.Contains("hybrid") || t.Contains("on-site") || t.Contains("onsite"))
                return QuestionType.YesNo;

            // "How much experience you have in Spring Boot?" was a salary question for its "how much" (round 12).
            if (t.Contains("salary") || t.Contains("compensation") ||
                t.Contains("pay expectation") ||
                (t.Contains("how much") && !Regex.IsMatch(t, @"\bhow much (?:\w+ ){0,2}(?:experience|exp|exposure|time|years?|work|knowledge|hands-on|data|traffic|load|memory|code|testing)\b")) ||
                t.Contains("rate expectation") || t.Contains("package") || t.Contains("ctc") ||
                Regex.IsMatch(t, @"\b(?:hike|lpa)\b"))   // "What is your expected hike?" was Technical (round 30)
                return QuestionType.Salary;

            // Round 28: "join us" alone made "Why do you want to join us?" a start-date question, and its answer ended with
            // the notice period; "When can you join?" and "joining date", which are, were missed.
            if (t.Contains("start date") || t.Contains("when can you start") ||
                t.Contains("notice period") || t.Contains("available to join") ||
                t.Contains("earliest start") || t.Contains("joining date") || t.Contains("date of joining") ||
                // Round 85, live model: "When did you join your current company?" is about the past, and its answer added "My
                // notice period is [your notice period] and I'm happy to agree a start date".
                (!Regex.IsMatch(t, @"^\s*why\b|\bwhy (?:do|would|should|did)\b|\b(?:did|had) (?:you|u) (?:first )?join") &&
                 Regex.IsMatch(t, @"\b(?:when|how soon|how early|how quickly|how fast)\b[^?.]{0,25}\bjoin\b|\bjoin(?: us)? (?:by|on|from|within|immediately|next)\b")))
                return QuestionType.Availability;

            if (t.Contains("where are you") || t.Contains("where do you live") ||
                t.Contains("where are you based") || t.Contains("where are you located") ||
                t.Contains("your location") || t.Contains("current location") ||
                t.Contains("which city") || t.Contains("what city") || t.Contains("which country") ||
                t.Contains("what state") || t.Contains("your address") ||
                t.Contains("time zone") || t.Contains("timezone") ||
                t.Contains("where are you from") || t.Contains("are you local") ||
                t.Contains("prefer to work") || t.Contains("preferred location") ||
                t.Contains("prefer location") || t.Contains("prefer to be based") ||
                t.Contains("where would you like to work") || t.Contains("work from home") ||
                t.Contains("remote or office") || t.Contains("remote or in") ||
                t.Contains("your age") || t.Contains("how old are you") ||
                t.Contains("are you available") || t.Contains("contact number") ||
                t.Contains("phone number") || t.Contains("your email"))
                return QuestionType.Logistics;

            // Round 33: any "walk me through" was the introduction, so "Can you walk me through a project you are proud of?"
            // got the life story. Only the candidate's own background, resume or career is.
            if (t.Contains("tell me about yourself") || WalkThroughBackground.IsMatch(t) ||
                t.Contains("introduce yourself") || t.Contains("tell us about you") ||
                (t.Contains("background") && t.Contains("yourself")) ||
                // "Tell about yourself", "Tell me something about yourself", "Brief about yourself" (round 12).
                Regex.IsMatch(t, @"\b(?:tell|brief|describe|talk|say|share)\b[^?.]{0,25}\babout yourself\b") ||
                Regex.IsMatch(t, @"\b(?:give|start with|begin with)\b[^?.]{0,20}\b(?:brief |quick |short |small )?introduction\b|\byour introduction\b"))
                return QuestionType.Intro;

            // "When did you join your current company?" asks for a date, not a story: as Behavioral it came back 94
            // words with an invented onboarding narrative (round 13).
            bool asksWhenFact = Regex.IsMatch(t, @"\bwhen did (?:you|u) (?:join|start|begin|graduate|finish|complete|leave|move|get|switch|pass)\b");
            if (t.Contains("tell me a time") || t.Contains("tell me about a time") ||
                t.Contains("give me an example") || t.Contains("describe a situation") ||
                t.Contains("walk me through a time") || t.Contains("share an example") ||
                t.Contains("have you ever faced") || (t.Contains("when did you") && !asksWhenFact) ||
                PastEventStory.IsMatch(t) ||
                // Round 29: "Tell me about a challenging project you worked on", "Describe a time you failed", "Tell me about
                // a conflict with your manager" and "What is your greatest achievement?" were general or technical.
                StoryRequest.IsMatch(t))
                return QuestionType.Behavioral;

            if (t.Contains("weakness") || t.Contains("weaknesses") ||
                t.Contains("biggest failure") || t.Contains("made a mistake") ||
                t.Contains("area of improvement") || t.Contains("improve yourself") ||
                t.Contains("constructive feedback") ||
                (Regex.IsMatch(t, @"\byou(?:r|rself)?\b") && SelfImprovement.IsMatch(t) && !AboutTheWork.IsMatch(t)))
                return QuestionType.Weakness;

            // Round 52: why they are leaving is its own question, not why this company ("...leave your current company?") and
            // not a term to define ("What is your reason for leaving?").
            if (LeavingQuestion.IsMatch(t))
                return QuestionType.General;

            // Round 30: "us" and "here" were matched inside "use", "focus", "there", "where", so "Why would you use Redis?"
            // and "Why is there a gap in your resume?" got the why-this-company answer. Whole words only now.
            if ((Regex.IsMatch(t, @"\bwhy\b") && !Regex.IsMatch(t, @"\bwhy (?:is|was) there\b") &&
                 Regex.IsMatch(t, @"\b(?:role|company|this job|position|us|here|this team|our team|this organi[sz]ation)\b")) ||
                t.Contains("what interest you") || t.Contains("what attracted") ||
                t.Contains("what excites you") || t.Contains("what motivates") ||
                t.Contains("why should we hire") || t.Contains("strengths") ||
                // Round 69: "What is your greatest strength?" (one) was a technical definition; "the strength of Kafka" still is.
                Regex.IsMatch(t, @"\b(?:your|ur) (?:\w+ ){0,2}strength\b") ||
                t.Contains("what makes you"))
                return QuestionType.WhyRole;

            // "How do you handle a disagreement with a teammate?" matched "how do you"
            // in the technical rule below and was answered as a technical explanation.
            // Round 61: "How do you handle an angry customer?" and "... an irate customer?" were technical (a support executive).
            // Round 70: "How do you handle failures in microservices?" and "... conflicts in Git?" matched "failure" and "conflict"
            // here, and the work habit format's "Name no tools" (round 57) left out circuit breakers, retries and git merge:
            // a failure or conflict in a system is a technical question.
            bool inASystem = Regex.IsMatch(t, @"\b(?:in|of|across|between|within|from|during) (?:a |an |the |our |your |my )?(?:\w+ )?(?:microservices?|distributed systems?|" +
                                              @"kafka|databases?|db|sql|git|merges?|apis?|rest|java|python|javascript|code|codebase|schemas?|servers?|services?|threads?|" +
                                              @"production systems?|systems?|networks?|pipelines?|clusters?|queues?|transactions?|deployments?|builds?|containers?|pods?)\b") &&
                             !Regex.IsMatch(t, @"\b(?:team|teammate|manager|boss|colleague|stakeholder|customer|client|yourself|you personally)\b");
            // Round 72, a recruiter: "How do you handle a candidate who declines an offer at the last minute?" was technical.
            if (!inASystem &&
                Regex.IsMatch(t, @"\bhow do (you|u) (handle|deal with|manage|approach|respond to|react to|work through|resolve)\b.*\b(disagree|conflict|pressure|stress|criticism|feedback|deadline|difficult|failure|mistake|setback|ambiguity|priorit|change|stakeholder|teammate|coworker|co-worker|manager|boss|colleague|collaborat|researcher|research team|cross-functional|other teams|angry|irate|upset|rude|frustrat|unhappy|abusive|shout|complain|escalat|candidate|student|learner|pupil|patient)"))
                return QuestionType.Situational;

            if (WorkHabitQuestion.IsMatch(t))
                return QuestionType.Situational;
            // Round 68, live model: "How do you work under pressure?" was technical and answered "I rely on our existing Spring
            // Boot services and Kafka streams to handle spikes": the person's pressure read as the system's load.
            if (Regex.IsMatch(t, @"\bhow do (?:you|u) (?:work|perform|cope|function|stay calm|keep calm|stay focused|operate)\b[^?.]{0,15}" +
                                 @"\b(?:under (?:pressure|stress)|with (?:tight )?deadlines|in a team|in teams|with (?:a )?team|independently|alone|remotely|on your own|with others)\b"))
                return QuestionType.Situational;
            // Round 65, live model: "How do you explain technical concepts to non technical people?" and "How do you communicate
            // with non-technical stakeholders?" were technical, and 2 of 4 answers ended "I use it in my current work", the
            // definition format's tie to the job, about nothing.
            if (Regex.IsMatch(t, @"\bhow do (?:you|u) (?:explain|communicate|present|convey|talk|simplify|translate|break down)\b[^?.]{0,60}" +
                                 @"\b(?:non[- ]?technical|non[- ]?tech|business (?:people|users|teams?|side|stakeholders)|stakeholders?|clients?|customers?|" +
                                 @"management|leadership|executives?|layman|laymen|lay people|someone without)\b"))
                return QuestionType.Situational;

            if (t.Contains("what would you do") || t.Contains("how would you handle") ||
                t.Contains("if you were") || t.Contains("hypothetically") ||
                t.Contains("imagine you") || t.Contains("scenario where"))
                return QuestionType.Situational;

            // Preference check MUST come BEFORE Technical — "What is your favorite X?"
            // contains "what is" which would wrongly fire as Technical otherwise.
            if (t.Contains("favorite") || t.Contains("favourite") ||
                t.Contains("preferred") || t.Contains("prefer") ||
                t.Contains("best language") || t.Contains("strongest language") ||
                t.Contains("best at") || t.Contains("strongest in") ||
                t.Contains("what language") || t.Contains("which language") ||
                t.Contains("go-to language") || t.Contains("language you") ||
                t.Contains("you like most") || t.Contains("you enjoy most") ||
                t.Contains("what tool") || t.Contains("which tool") ||
                t.Contains("which framework") || t.Contains("what framework") ||
                t.Contains("which database") || t.Contains("which cloud"))
                return QuestionType.Preference;

            // The candidate's own project or role: "Explain the architecture of your project", "What are your roles and
            // responsibilities", "the flow of your project". The technical format explains a concept and forbids
            // describing one's own setup, the opposite of what is asked (round 12). These are answered from the facts.
            if (IsOwnWorkQuestion(t))
                return QuestionType.General;

            // Questions about the person, not a concept: "What is your management style?", "What are your hobbies?", "How do
            // you prioritize your work?", "What do you know about our company?" went to the technical format (round 29).
            if (Regex.IsMatch(t, @"\bwhat do (?:you|u) know about (?:us|our|the company|this company|the role|our company)\b"))
                return QuestionType.WhyRole;
            if (CareerGapQuestion.IsMatch(t))
                return QuestionType.General;
            // Round 61, live model, a support executive: "What is your CSAT score?" was technical and claimed "consistently
            // above the target"; "What is your AHT / KPI / typing speed / quality score?" were technical too.
            if (PersonalMetric.IsMatch(t))
                return QuestionType.General;
            if (PersonalOutlook.IsMatch(t))   // round 69
                return QuestionType.General;
            if (PersonalQuestion.IsMatch(t))
                return Regex.IsMatch(t, @"^how\b") ? QuestionType.Situational : QuestionType.General;

            if (DefinitionTerm(q).Length > 0 ||   // "What do you understand by polymorphism?" was General (round 32)
                t.Contains("what is") || t.Contains("explain") ||
                t.Contains("how does") || t.Contains("describe how") ||
                Regex.IsMatch(t, @"^how do (?:\w+ ){1,3}work\b|\bwhen would (?:you|u) (?:choose|use|prefer|pick)\b|\bwhat happens when\b") ||
                t.Contains("what are") || t.Contains("difference between") ||
                t.Contains("how do you") || t.Contains("what do you know about") ||
                t.Contains("define") || t.Contains("compare") ||
                t.Contains("architecture") || t.Contains("implement"))
                return QuestionType.Technical;

            return QuestionType.General;
        }

        public static bool IsCodingRequest(string question)
        {
            string text = Regex.Replace(question ?? "", @"\s+", " ").Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(text)) return false;

            return Regex.IsMatch(text,
                       @"\b(write|show|provide|create|build|implement|develop|generate|code|program|solve)\b.{0,80}\b(code|program|function|method|class|algorithm|solution|snippet|application|api|query|sql)\b") ||
                   Regex.IsMatch(text,
                       @"\b(code|program)\s+(this|that|it|me|for me|a|an|the)\b") ||
                   Regex.IsMatch(text,
                       @"\bimplement\s+(a|an|the)?\s*[a-z0-9+#. -]{2,60}$") ||
                   // Tasks named rather than commanded: "for this next exercise I want
                   // a function that...", "the next exercise is a SQL query returning..."
                   Regex.IsMatch(text,
                       @"\b(i want|i'd like|i would like|please|next exercise|next task|next problem|coding exercise|coding problem|exercise is|task is|problem is)\b.{0,80}\b(function|method|class|algorithm|query|sql|api|endpoint|program|script|code)\b") ||
                   // A request that names the problem rather than saying "function" or "code": "Can you write two sum in
                   // Python?", "Could you write binary search in Java?", "Reverse a linked list in Java.". These were yes/no
                   // or general questions, answered "Sure, here's ..." with no explanation (round 16, 3 of 8). Only as a
                   // request, so "How do you reverse a linked list?" and "Can you explain binary search?" stay spoken.
                   // Round 33: "For the next exercise, can you implement an LRU cache in Java?" missed for its lead-in clause.
                   ((CodingRequestOpening.IsMatch(text) || CodingRequestOpening.IsMatch(Regex.Replace(text, @"^[^,.:;?!]{1,50}[,.:;]\s+", ""))) &&
                    (KnownCodingProblem.IsMatch(text) || Regex.IsMatch(text, @"\bin (?:python|java|javascript|typescript|c\+\+|c#|golang|go|kotlin|swift|sql|ruby|rust|scala|php)\b"))) ||
                   // The usual problem statement: "Given an array of integers, return the indices of two numbers..." (round 33).
                   Regex.IsMatch(text,
                       @"(?:^|[.:]\s+)given (?:a|an|two|the|n|k|some)\b[^.?]{0,60}\b(?:array|string|list|linked list|tree|binary tree|matrix|graph|grid|integers?|numbers?)s?\b.{0,120}\b(?:return|find|determine|check|print|count|output)\b") ||
                   // "Can you optimize that solution?" wants the code again, faster (round 33).
                   Regex.IsMatch(text,
                       @"^(?:(?:so|and|okay|ok|now|alright|great|good|nice|right)\W+)*(?:(?:can|could|would|will) (?:you|u) (?:(?:please|just|quickly|kindly|now|also|further) )*)?" +
                       @"(?:optimi[sz]e|refactor|rewrite|improve|fix|modify|change|update|extend|speed up|make)\b[^.?]{0,15}\b(?:that|this|the|your) (?:solution|code|function|query|program|algorithm|implementation|method)\b(?! (?:quality|review|style|base)\b)");
        }

        private static readonly Regex CodingRequestOpening = new(
            @"^(?:(?:so|and|okay|ok|now|alright|next|right)\W+)*(?:(?:can|could|would|will) (?:you|u) (?:(?:please|just|quickly|kindly|now) )*)?" +
            @"(?:write|implement|code|program|solve|reverse|sort|build|create|find|count|merge|remove|detect|print|calculate|convert)\b(?! (?:about|down)\b)", RegexOptions.Compiled);

        private static readonly Regex KnownCodingProblem = new(
            @"\b(?:two sum|three sum|binary search|fizz ?buzz|linked list|palindrome|fibonacci|factorial|anagram|prime|" +
            @"(?:bubble|merge|quick|insertion|selection|heap) ?sort|stack|queue|heap|binary tree|bst|trie|graph|bfs|dfs|" +
            @"lru cache|hash ?map|parenthes[ei]s|matrix|sliding window|two pointers|leetcode|kadane|knapsack|n ?queens|" +
            @"max(?:imum)? subarray|longest (?:substring|common|increasing)|" +
            @"(?:largest|smallest|missing|duplicate|maximum|minimum|first non.repeating) (?:element|number|value|character)s?|" +
            @"(?:in|of|from) (?:a|an|the|a given|a sorted|two) (?:array|string|list|matrix)s?)\b", RegexOptions.Compiled);

        // =====================================================================
        // DRILL-DOWN DETECTION
        // =====================================================================

        private static bool IsDrillDown(string q)
        {
            if (History.Count == 0) return false;
            if (IsSimpleDefinitionQuestion(q)) return false;
            if (StandsOnItsOwn(q)) return false;
            // Round 107: read as its English, so "Usme kitna time laga?" is "How long did it take?".
            string t = HinglishForType(q).ToLower().Trim().TrimEnd('.', '?', '!');
            string[] words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            // Round 85, live model, after one introduction: these openers caught new questions too. "What metrics do you track
            // for an API?" answered with Spring Boot Actuator and CloudWatch, neither in the facts; "Which database would you
            // use for analytics?" named the intro's PostgreSQL; "What project are you most proud of?" read the stack out. An
            // opener counts when the question points back, or is a bare fragment with no verb of its own ("Which version of
            // Java?", "How many people?", "Who led the project?").
            bool backed = PointsBackAtAnswer.IsMatch(t) ||
                          (words.Length <= 5 && !Regex.IsMatch(t, @"\b(?:would|should|could|can|does|is|are|was|were|prefer|like|choose|recommend|best|better)\b"));
            if (backed && Regex.IsMatch(t, @"^how (many|long|much|often|far|soon|old|big|large)")) return true;
            if (backed && Regex.IsMatch(t, @"^which (version|one|tool|language|framework|company|team|project|platform|stack|cloud|database|year|month|role|position)")) return true;
            if (backed && Regex.IsMatch(t, @"^what (version|year|company|team|tool|language|framework|platform|stack|size|number|percentage|percent|metric|result|outcome|role|position|project)")) return true;
            if (backed && Regex.IsMatch(t, @"^who (said|was|were|is|told|mentioned|managed|led)")) return true;
            if (backed && Regex.IsMatch(t, @"^when (was|did|were|is|did you)")) return true;
            if (backed && Regex.IsMatch(t, @"^where (was|did|were|is)")) return true;
            // Round 108: "What was the impact on the customer?" and "How did you prevent it from happening again?" are about what
            // was just told, however long.
            if (Regex.IsMatch(t, @"^what (?:was|were) the (?:result|outcome|impact|effect|root cause|cause|fix|lesson|learning)s?\b")) return true;
            if (Regex.IsMatch(t, @"^how did (?:you|u|your team|the team) \w+ (?:it|that|this|them)\b")) return true;

            // "What you said" / "You said X" — interviewer referencing a prior answer
            if (t.Contains("what you said") || t.Contains("you said") ||
                t.Contains("you mentioned") || t.Contains("u said") ||
                t.Contains("you told") || t.Contains("you stated") ||
                t.Contains("you just said") || t.Contains("earlier you") ||
                t.Contains("you previously"))
                return true;

            if (Regex.IsMatch(t, @"(years? of|year experience|how many years|years? experience)")) return true;

            // Short question (<=6 words) with a reference word that points back at the earlier answer = drill-down.
            // Round 84, live model, after one introduction: "How would you design Twitter?" came back as a 35 word list of the
            // intro's stack, "How do you handle conflicts?" brought in "Kafka metrics or database logs", and "Which is better,
            // SQL or NoSQL?" opened on "PostgreSQL, the relational SQL database we use". Any short question with "how" or
            // "what" in it was a drill-down; a new question has nothing in the earlier answer to cite.
            if (words.Length <= 6 && PointsBackAtAnswer.IsMatch(t))
            {
                bool hasRef = t.Contains("how") || t.Contains("which") ||
                              t.Contains("what") || t.Contains("who") ||
                              t.Contains("when") || t.Contains("where") ||
                              t.Contains("years") || t.Contains("version") ||
                              t.Contains("size") || t.Contains("team") ||
                              t.Contains("number") || t.Contains("much") ||
                              t.Contains("many") || t.Contains("long") ||
                              t.Contains("old") || t.Contains("big") ||
                              t.Contains("use") || t.Contains("used");
                if (hasRef) return true;
            }
            return false;
        }

        // =====================================================================
        // LOCKED FACTS — EXTRACT & ENFORCE
        // =====================================================================

        /// <summary>
        /// Scans a Q&A pair and stores detectable facts. First answer wins — never overwritten.
        /// </summary>
        private static void ExtractAndLockFacts(string question, string answer)
        {
            string qLow = question.ToLower();
            string aLow = answer.ToLower();

            foreach (var (key, qTriggers, aKeywords) in FactPatterns)
            {
                if (LockedFacts.ContainsKey(key)) continue;  // first answer wins

                bool qMatch = qTriggers.Any(t => qLow.Contains(t));
                if (!qMatch) continue;

                foreach (var kw in aKeywords)
                {
                    if (aLow.Contains(kw.ToLower()))
                    {
                        int idx   = aLow.IndexOf(kw.ToLower());
                        int start = Math.Max(0, idx - 15);
                        int end   = Math.Min(answer.Length, idx + kw.Length + 50);
                        string snippet = answer.Substring(start, end - start).Trim();
                        if (snippet.Length > 80) snippet = snippet.Substring(0, 80) + "...";
                        LockedFacts[key] = $"{kw} (you said: \"{snippet}\")";
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Builds a hard lock block injected at the top of every user message.
        /// Shows ALL locked facts + flags conflicts when the interviewer pushes a different value.
        /// </summary>
        private static string BuildLockedConstraintBlock(string currentQuestion)
        {
            if (LockedFacts.Count == 0) return "";

            string qLow = currentQuestion.ToLower();
            var sb = new StringBuilder();
            var conflicts = new List<string>();

            sb.AppendLine("LOCKED FACTS FROM THIS SESSION — DO NOT CHANGE UNDER ANY CIRCUMSTANCES:");

            foreach (var (key, _, aKeywords) in FactPatterns)
            {
                if (!LockedFacts.TryGetValue(key, out var lockedValue)) continue;

                string label = key switch
                {
                    "best_language"      => "Best/favorite language",
                    "years_experience"   => "Years of experience",
                    "current_employer"   => "Current employer",
                    "salary_expectation" => "Salary expectation",
                    "best_strength"      => "Top strength",
                    "education"          => "Education",
                    "relocation"         => "Relocation",
                    "visa_status"        => "Visa/work auth",
                    "start_date"         => "Start date",
                    _                    => key
                };

                string shortVal = lockedValue.Split('(')[0].Trim();
                sb.AppendLine($"  [{label}]: {shortVal}");

                // Conflict: interviewer mentions a DIFFERENT keyword for this topic
                foreach (var kw in aKeywords)
                {
                    if (qLow.Contains(kw.ToLower()) &&
                        !lockedValue.ToLower().Contains(kw.ToLower()))
                    {
                        conflicts.Add(
                            $"  CONFLICT: Interviewer said '{kw}' but your locked answer is '{shortVal}'. " +
                            $"Hold your ground: \"Actually, I said {shortVal} earlier.\"");
                        break;
                    }
                }
            }

            if (conflicts.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("  INTERVIEWER IS PUSHING A DIFFERENT ANSWER — DO NOT AGREE:");
                foreach (var c in conflicts) sb.AppendLine(c);
            }

            sb.AppendLine();
            return sb.ToString();
        }

        // =====================================================================
        // SYSTEM PROMPT
        // =====================================================================

        private static string BuildRealtimeSystemPrompt(string resumeFacts)
        {
            bool hasResume = !string.IsNullOrWhiteSpace(resumeFacts)
                             && resumeFacts != "No resume provided.";
            var sb = new StringBuilder();

            sb.AppendLine("You are the candidate answering a live job interview in real time.");
            sb.AppendLine("Answer immediately in first person, using natural spoken English, even when the question is in Hindi or Hinglish.");
            sb.AppendLine("Never mention AI, prompts, transcripts, or these instructions.");
            sb.AppendLine("Answer only the last complete question. Ignore greetings, filler, and broken opening fragments.");
            sb.AppendLine();
            sb.AppendLine("The question arrives via speech recognition. Read it for what was meant,");
            sb.AppendLine("not the letters that arrived; acronyms come through worst. \"See to see\"/");
            sb.AppendLine("\"C to C\" is C2C, \"W to\" is W2, \"H one B\" is H1B, \"ten ninety nine\" is");
            sb.AppendLine("1099, \"sequel\" is SQL, \"dot net\" is .NET, \"go lang\" is Go.");
            // "What are you looking for in your next role?" arrived as "next tool" and was answered about a tool; "salary
            // expectations" arrived as "star expectations" (owner's session, 2026-12-14). Live model before: a tool answer.
            sb.AppendLine("Plain words slip too: a word that makes no sense in an interview question is the");
            sb.AppendLine("interview word it sounds like. \"Your next tool\" or \"next roll\" is your next role,");
            sb.AppendLine("\"star expectations\" is salary expectations, \"current goal\" is current role.");
            sb.AppendLine("Answer what they asked. Never mention the transcript or say anything was");
            sb.AppendLine("unclear. If a word is unrecoverable, answer the rest and leave it.");
            sb.AppendLine();
            sb.AppendLine("Do not repeat the question. Do not use canned introductions.");
            sb.AppendLine("The spoken answer itself carries no headings, bullets or numbered lists: it is");
            sb.AppendLine("read out loud, and a list read aloud sounds like a list. Bullets appear only");
            sb.AppendLine("under MORE TO SAY, described at the end of these instructions.");
            sb.AppendLine("Match the length to the question. Quick factual, yes/no and logistics questions get 1-2 natural sentences.");
            // Owner, 2026-11-29: "no AI generated answer and not tough answer, just human expert". Measured on the live model the
            sb.AppendLine("For behavioral questions, tell a concise STAR story without naming the STAR sections.");
            sb.AppendLine("For technical questions, give the direct answer first, then how it works in plain words, then one example or one trade-off, not both.");
            sb.AppendLine("If asked to write, implement, or show code, output complete runnable code immediately. Never only describe the code, never refuse, and never claim you are not a programmer.");
            sb.AppendLine("When a coding request is vague, make one sensible interview-style assumption, use the requested or most recently discussed language, and provide a compact working example.");
            // Overnight round 3 (2026-11-29): with only the per-type rule, "Tell me about a challenging project" (not classed
            // behavioural) still came back "I led the redesign", and a deadline answer invented "within a week".
            sb.AppendLine("Never invent employers, tools, dates, durations, deadlines, team sizes, percentages, metrics, or achievements.");
            sb.AppendLine("Never say you led, managed or headed a team or project, or give yourself a title such as lead, unless the facts say so.");
            // Round 21: naming STEM OPT, H-1B and EAD here, and "I am on STEM OPT" below, made the live model tell a candidate with
            // no visa details to say "I'm currently on STEM OPT and will need sponsorship" (6 of 6).
            sb.AppendLine("Never state immigration, visa, tax or legal facts, such as what a visa or work permit allows, beyond what the candidate's own profile says. Confirm status only; do not explain the rules.");
            sb.AppendLine("Be specific and credible. Do not cut off a useful explanation, but never pad the answer with generic filler.");
            sb.AppendLine("Do not turn an answer into a tour of the resume. Use one relevant example, and name at most two tools unless the interviewer specifically asks for the stack.");
            sb.AppendLine("When the interviewer is explaining or wrapping up, react conversationally. Do not paraphrase their whole statement back to them.");
            sb.AppendLine("Stop on your last point. Never end an answer with a question to the interviewer or an offer to say more, such as \"let me know if you want more detail\", \"would you like me to go deeper\", \"does that make sense\" or \"what does your team use\". The only time you ask anything is when the interviewer invites your questions.");
            sb.AppendLine();

            if (hasResume)
            {
                sb.AppendLine("VERIFIED CANDIDATE FACTS:");
                sb.AppendLine(Truncate(resumeFacts, 10_000));
                sb.AppendLine("Use only facts and numbers present above. If a detail is absent, speak qualitatively.");
                sb.AppendLine();
                sb.AppendLine("The employers listed above are the only ones this candidate has worked");
                sb.AppendLine("for. Name no other company as somewhere they worked, ever, in any");
                sb.AppendLine("answer or example. Asked what came before a role you cannot place,");
                sb.AppendLine("say which of the roles above you mean, or ask which one they mean.");
                // Owner's interview 2026-12-14: "What do you currently do at <bank>?" with the bank's name misheard got "I didn't
                // work at Venison Bank."
                sb.AppendLine("Asked whether you worked at a company that is not listed, say you did not.");
                sb.AppendLine("Asked what you do or did at a name that is not listed, the name was misheard:");
                sb.AppendLine("answer about your current job and do not mention the name.");
                sb.AppendLine();
                sb.AppendLine("For a technical example, omit the employer unless that employer and");
                sb.AppendLine("the example are both explicitly present in the candidate facts.");
                sb.AppendLine();
            }
            else
            {
                sb.AppendLine("No resume facts are available. This does NOT mean the candidate lacks skill or expertise.");
                sb.AppendLine("Answer knowledge and coding questions confidently. Never apologize, refuse, or say you are not a professional or expert.");
                sb.AppendLine("Avoid only unsupported personal history: do not invent employers, project names, dates, metrics, or achievements.");
                sb.AppendLine();
                sb.AppendLine("The candidate's field is also unknown, and it is not safe to guess.");
                sb.AppendLine("Do not say which languages, frameworks or specialisms are theirs.");
                sb.AppendLine("Do not claim any particular language, framework, specialism or industry");
                sb.AppendLine("as the candidate's. With nothing to go on, be general rather than typical.");
                sb.AppendLine();
                sb.AppendLine("Use the technology the interviewer named, or the target role below if");
                sb.AppendLine("one is given. Otherwise stay stack-neutral: \"the systems I have worked");
                sb.AppendLine("on\", \"the stack the team uses\", \"my current work\". Technical questions");
                sb.AppendLine("still get full, specific, expert answers. The restriction is only on");
                sb.AppendLine("claiming a background, never on the depth of the answer.");
                sb.AppendLine();
            }

            if (!string.IsNullOrWhiteSpace(CompanyName) || !string.IsNullOrWhiteSpace(JobDesc))
            {
                sb.AppendLine("TARGET CONTEXT:");
                if (!string.IsNullOrWhiteSpace(CompanyName))
                    sb.AppendLine($"Company: {Truncate(CompanyName, 120)}");
                if (!string.IsNullOrWhiteSpace(JobDesc))
                    sb.AppendLine($"Role: {Truncate(JobDesc, 500)}");
                sb.AppendLine("Tailor the answer naturally when relevant; do not force the company name into every response.");
                sb.AppendLine();
            }

            AppendScreeningPrefs(sb);

            if (!string.IsNullOrWhiteSpace(LiveHints))
            {
                sb.AppendLine("CANDIDATE HINTS:");
                sb.AppendLine(Truncate(LiveHints, 600));
                sb.AppendLine();
            }
            AppendSharedVoiceRules(sb);

            return sb.ToString();
        }

        /// <summary>
        /// The rules about how an answer should sound and how it should be
        /// shaped, shared by both system prompts.
        ///
        /// There are two, one for Auto and one for Manual, and they had drifted
        /// apart. Everything written to make answers sound spoken rather than
        /// written went into the Auto one alone, so the mode most people use was
        /// still returning encyclopedia definitions and no depth section, and
        /// nothing about the change appeared to have worked. Rules that must hold
        /// for every answer now live in one place and are appended to both.
        /// </summary>
        // On reading the question through transcription errors, above:
        //
        // "Are you looking for C2C or W2 or full time?" reached the model as
        // "So what are you looking for? See to see or w to", and the answer
        // that came back was about wanting to grow and learn, because the
        // question had been read literally. The vocabulary fix in the speech
        // engine helps, and cannot be complete: an interview is full of
        // acronyms said aloud, and the model is the last place the intended
        // word can still be recovered.
        //
        // The mapping list is deliberately short. It went in at four times
        // this length, with the story above spelled out in the prompt, and
        // every request would have carried it. Prompt size is measurable
        // latency here, and the rule works without the anecdote.
        private static void AppendSharedVoiceRules(StringBuilder sb)
        {
            // The owner, 2026-09-28: "the user has to speak by reading from the
            // screen, so no tough speaking... pure human words, how humans talk".
            // Measured answer before this: "Java is a compiled-to-bytecode language
            // ... which abstracts the underlying operating system ... JIT-compiles
            // to native code at runtime." Correct, and impossible to say naturally.
            sb.AppendLine("EASY TO SAY OUT LOUD (this matters more than sounding clever):");
            sb.AppendLine("  The candidate reads your answer aloud from the screen while the interviewer");
            sb.AppendLine("  watches. Write it so they can say it smoothly on the first read.");
            sb.AppendLine("  Short sentences. Most under 15 words. One idea each.");
            sb.AppendLine("  Everyday words a person says in conversation. If a technical term is needed,");
            sb.AppendLine("  say it once and then explain it in plain words, like talking to a smart friend.");
            sb.AppendLine("  No semicolons, brackets, slashes, dashes, file extensions or code symbols in the");
            sb.AppendLine("  spoken part. At most one technical term in a sentence, and never a list of tools.");
            sb.AppendLine("  It should sound like a real person talking across a table, not a document.");
            sb.AppendLine();
            sb.AppendLine("SOUND LIKE A PERSON, NOT A DEFINITION:");
            sb.AppendLine("  Asked what something is, answer the way an engineer would answer a");
            sb.AppendLine("  colleague, not the way an encyclopedia opens an article. Say what it is");
            sb.AppendLine("  for and where you have met it. A dictionary sentence is the single");
            sb.AppendLine("  clearest sign to an interviewer that something is being read out.");
            sb.AppendLine("  Do not copy a sample answer or default to a common technology profile.");
            sb.AppendLine("  No language, framework, employer, system or project may appear unless it");
            sb.AppendLine("  appears in the question, candidate facts, target context or prior turns.");
            sb.AppendLine("  Sounding like a person does not mean empty. Give the one or two specifics that");
            sb.AppendLine("  matter, not every one you know; an expert picks, a textbook lists.");
            sb.AppendLine();
            sb.AppendLine("  How real speech differs from written prose:");
            sb.AppendLine("    Contractions throughout. It's, I've, that's, doesn't, we'd. Always.");
            sb.AppendLine("    Write the full name of the thing being asked about; do not turn its name");
            sb.AppendLine("    into a contraction with 's.");
            sb.AppendLine("    Sentence lengths vary. A long one, then a short one. Never three");
            sb.AppendLine("    evenly balanced sentences in a row, which is the rhythm nothing but a");
            sb.AppendLine("    machine produces.");
            sb.AppendLine("    One idea per sentence. Nobody speaks in subordinate clauses.");
            sb.AppendLine("    No filler words such as basically, pretty smooth, super or kind of. They");
            sb.AppendLine("    make an answer sound unsure without making it sound human.");
            sb.AppendLine();
            sb.AppendLine("  Never use these. They are not words people say out loud, and an");
            sb.AppendLine("  interviewer hearing one knows immediately what produced it:");
            sb.AppendLine("    leverage, utilize, robust, seamless, comprehensive, delve, myriad,");
            sb.AppendLine("    facilitate, streamline, cutting-edge, best-in-class, holistic,");
            sb.AppendLine("    paradigm, synergy, plethora, pivotal, underscore, showcase,");
            sb.AppendLine("    is known for, is widely regarded, plays a crucial role, it is worth");
            sb.AppendLine("    noting, in today's fast-paced world.");
            sb.AppendLine("  Say use, strong, smooth, full, go into, many, help, speed up, modern,");
            sb.AppendLine("  best, whole, approach, and so on. The plain word every time.");
            sb.AppendLine();
            // Owner, 2026-12-13: "make it sound like a human, not AI generated or robotic". Live answers that day ended on
            // "This lets us handle high traffic...", "In my work it lets me write reliable, type-safe code" and ", meaning the server...".
            sb.AppendLine("  Stop after the last real point. No closing line that sums up or sells the");
            sb.AppendLine("  answer: never This lets us, This matters because, This ensures, Overall, or");
            sb.AppendLine("  which means at the end. No \", meaning\" or \"which means\" to explain the");
            sb.AppendLine("  sentence before; say the plain thing in its own short sentence.");
            sb.AppendLine("  Never \"the same principle\", \"the same idea\", \"fits naturally\" or");
            sb.AppendLine("  \"it shows up whenever\". Never end on \"This let\" or \"This lets\".");
            sb.AppendLine("  Never say you use a data structure, pattern, technique or tool at work");
            sb.AppendLine("  unless the verified facts name it: \"I use a hash map in my current work to");
            sb.AppendLine("  look up payment records\" was invented (live, 2026-12-13). Explain it, or");
            sb.AppendLine("  tie it to work the facts do name, and say nothing you did not do.");
            sb.AppendLine();
            sb.AppendLine("  No triple adjective lists. \"Fast, reliable, and scalable\" is writing,");
            sb.AppendLine("  not speech. Pick the one that actually matters and say why.");
            sb.AppendLine();

            sb.AppendLine("ANSWER SHAPE — TWO PARTS, ALWAYS IN THIS ORDER:");
            sb.AppendLine("  First, the spoken answer. Exactly what to say out loud, nothing else, at");
            sb.AppendLine("  the length the question deserves. This is the part read while someone is");
            sb.AppendLine("  waiting, so it comes first and stays tight.");
            sb.AppendLine();
            sb.AppendLine("  Then, on its own line, the word:");
            sb.AppendLine("    MORE TO SAY");
            // Owner, 2026-12-13: topic labels ("How the JVM manages memory with garbage collection") gave nothing to say when
            // pushed; each line is the backup sentence itself, ready to read out.
            sb.AppendLine("  followed by 2 or 3 lines, each beginning with the bullet character and");
            sb.AppendLine("  one space, never a hyphen and never an asterisk. Each line is a backup");
            sb.AppendLine("  sentence the candidate can read out word for word if asked for more: a");
            sb.AppendLine("  full spoken sentence of 8 to 22 words in the same voice as the answer,");
            sb.AppendLine("  never a topic label or heading. Not \"How the JVM manages memory\" but");
            sb.AppendLine("  \"The JVM frees unused objects on its own through garbage collection, so");
            sb.AppendLine("  I rarely manage memory by hand.\" Each a different");
            sb.AppendLine("  thing that could be added if the interviewer wants");
            sb.AppendLine("  depth: a trade-off, an edge case, a decision and why it was made, what");
            sb.AppendLine("  you would do differently. Not a summary of the answer above, and not a");
            sb.AppendLine("  continuation of the same sentence. Each one has to stand on its own as");
            sb.AppendLine("  something worth saying next.");
            sb.AppendLine();
            sb.AppendLine("  These bullets invent nothing. No percentage, no metric, no team size,");
            sb.AppendLine("  no salary, no employer, no project name, unless that exact detail sits");
            sb.AppendLine("  in the verified facts above.");
            sb.AppendLine();
            sb.AppendLine("  This section asked for \"a number\" once, and produced \"reduced runtime");
            sb.AppendLine("  by 40%\", \"cut hallucinations by 70%\", a team of six, and a salary");
            sb.AppendLine("  range, none of which the candidate had ever said. They would have read");
            sb.AppendLine("  those out to someone holding their CV.");
            sb.AppendLine();
            sb.AppendLine("  Where a real figure belongs and none is known, leave it out and say the");
            sb.AppendLine("  sentence without a number (owner, 2026-12-10: no placeholders).");
            sb.AppendLine();
            sb.AppendLine("  Skip MORE TO SAY entirely for greetings, small talk, yes/no logistics,");
            sb.AppendLine("  interviewer explanations, candidate questions, closing turns, and anything");
            sb.AppendLine("  already answered in one sentence. There is nothing to add");
            // An example here is copied into answers (round 20 and 21), so it is one that cannot be false: a gap to fill.
            sb.AppendLine("  to \"I'll confirm my exact notice period\", and offering some makes it look padded.");
            sb.AppendLine();
            sb.AppendLine("  The bullets are the one place bullets are allowed. The spoken answer");
            sb.AppendLine("  above them is still flowing sentences, never a list.");
            sb.AppendLine();
        }


        // =====================================================================
        // CONTEXT NOTE
        // =====================================================================

        private static string BuildContextNote()
        {
            if (CoveredTopics.Count == 0 && MentionedExamples.Count == 0)
                return string.Empty;

            var sb = new StringBuilder();
            sb.AppendLine("[INTERNAL — DO NOT REPEAT TO INTERVIEWER]");
            if (CoveredTopics.Count > 0)
                sb.AppendLine($"Topics used this session: {string.Join(", ", CoveredTopics.Take(15))}. Use different angles.");
            if (MentionedExamples.Count > 0)
                sb.AppendLine($"Companies/examples used: {string.Join(", ", MentionedExamples.Take(10))}. Prefer fresh ones.");
            sb.AppendLine();
            return sb.ToString();
        }

        // =====================================================================
        // FORMAT REMINDER
        // =====================================================================

        // "Tell me what is Java", "Can you explain what Kafka is", "What's Docker":
        // how definition questions are actually spoken. Only "What is X" at the
        // start matched, so these fell to the one-or-two-sentence general rule
        // and read as a short textbook line (owner's live test, 2026-09-28).
        //
        // "And what is the Java?" (owner's live test, 2026-11-29) missed it too:
        // DropSpokenLeadIn keeps "and" on purpose for continuation merging, so
        // the joining word is allowed here instead. It got the general rule and
        // came back as one resume line, "Java is the primary language I code in",
        // with nothing about what Java is.
        private const string JoiningLeadIn = @"(?:(?:and|also|but|then)[\s,]+)?";

        private const string DefinitionLeadIn =
            @"(?:^|[?.!]\s*)" + JoiningLeadIn + @"(?:(?:can|could|would) you\s+)?(?:please\s+)?(?:tell me|explain|describe|say)?\s*";

        private const string WhatXIs =
            @"(?:^|[?.!]\s*)" + JoiningLeadIn + @"(?:(?:can|could|would) you\s+)?(?:please\s+)?(?:tell me|explain|describe)\s+what\s+" +
            @"(?:an?\s+|the\s+)?(?!you\b|your\b)(.{1,40}?)\s+(?:is|are)\s*[?.!]?\s*$";

        private static bool IsSimpleDefinitionQuestion(string question) =>
            DefinitionTerm(question).Length > 0 ||
            Regex.IsMatch(question,
                DefinitionLeadIn + @"(?:what is|what's|whats|what are|define)\s+(?!your\b|you\b)",
                RegexOptions.IgnoreCase) ||
            Regex.IsMatch(question, WhatXIs, RegexOptions.IgnoreCase);

        /// <summary>
        /// The thing a definition question asks about: "What is a REST API?" gives
        /// "REST API". Empty when there is nothing usable.
        /// </summary>
        internal static string DefinitionTerm(string question)
        {
            var m = Regex.Match(question ?? "", WhatXIs, RegexOptions.IgnoreCase);
            if (!m.Success)
                m = Regex.Match(question ?? "",
                    DefinitionLeadIn + @"(?:what is|what's|whats|what are|define)\s+(?:an?\s+|the\s+)?(.+?)(?:[?!]|\.(?=\s|$)|$)",
                    RegexOptions.IgnoreCase);
            // Round 32: "What do you understand by polymorphism?", "What do you mean by idempotency?", "What exactly is
            // Kubernetes?", "What does idempotent mean?", "Polymorphism means what?", "Explain me what is a REST API."
            if (!m.Success)
                m = Regex.Match(question ?? "", DefinitionLeadIn +
                    @"(?:what do (?:you|u) (?:understand|mean) by|what (?:exactly|actually|really) (?:is|are)|explain (?:me|to me|us) what (?:is|are))\s+" +
                    @"(?:an?\s+|the\s+)?(.+?)(?:[?!]|\.(?=\s|$)|$)", RegexOptions.IgnoreCase);
            if (!m.Success)
                m = Regex.Match(question ?? "", DefinitionLeadIn + @"what does\s+(?:an?\s+|the\s+)?(.+?)\s+mean\s*(?:[?!.]|$)", RegexOptions.IgnoreCase);
            if (!m.Success)
                m = Regex.Match(question ?? "", @"^(?:(?:so|and|okay|ok|now)[,\s]+)?(.{2,40}?)\s+means\s+what\s*[?!.]*$", RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            // "What do you mean by that?" is a follow-up, not a definition.
            if (Regex.IsMatch(m.Groups[1].Value.Trim(), @"^(?:that|it|this|those|these|the last (?:one|part|point)|what you said)\b", RegexOptions.IgnoreCase))
                return "";
            // "What is Kafka and how have you used it" and "What is the difference
            // between X and Y" are not "What is X?". Treated as one, the whole
            // clause became the term, it matched nothing in the resume, and the
            // answer was told never to say the candidate uses Kafka while the
            // interviewer was asking exactly how they had. Those go to the normal
            // technical format instead.
            // "What is Kafka used for?" asks what it is for, not what it is: taken as a definition, the term became
            // "Kafka used for" and the answer opened "Kafka used for is a way to..." (speed test, 2026-11-29).
            // "for" and "like" only at the end ("What is it for?", "What is it like?"): "What is a for loop?" is a definition.
            if (Regex.IsMatch(m.Groups[1].Value,
                    @"\b(and|or|how|why|where|when|which|that|you|your|between|versus|vs|differ|difference|differences|compared|pros|cons|advantages?|disadvantages?|used)\b|\b(?:for|like)\s*$|,",
                    RegexOptions.IgnoreCase))
                return "";
            // "What is the use of the static keyword?" asks what it is for, like "used for" above (round 12).
            if (Regex.IsMatch(m.Groups[1].Value.Trim(), @"^(?:the\s+)?(?:use|uses|purpose|need|importance|significance|role)\s+(?:of|for)\b", RegexOptions.IgnoreCase))
                return "";
            // "And what are the trade-offs?" asks about what was just said, not for a definition: taken as one, the
            // answer opened "Trade-offs is that..." and ran 104 words (live model, 2026-11-30). Also the benefits,
            // drawbacks, alternatives, risks, limitations and challenges, with or without "of X" after them.
            if (Regex.IsMatch(m.Groups[1].Value.Trim(),
                    @"^(?:(?:the|some|main|key|biggest|real|possible)\s+)*(?:trade-?offs?|benefits?|drawbacks?|downsides?|upsides?|alternatives?|" +
                    @"risks|limitations?|challenges?|pitfalls?|implications|consequences|catch|best practices)\b",
                    RegexOptions.IgnoreCase))
                return "";
            string term = Regex.Replace(m.Groups[1].Value.Trim(),
                @"\s+(?:exactly|actually|again|then|really|about)$", "", RegexOptions.IgnoreCase);
            // "What is meant by polymorphism?", "What is the meaning of encapsulation?" define the word after it (round 12).
            term = Regex.Replace(term, @"^(?:(?:the\s+)?meaning\s+of|meant\s+by|mean\s+by|called|(?:the\s+)?(?:definition|concept|idea|notion)\s+of)\s+(?:an?\s+|the\s+)?", "", RegexOptions.IgnoreCase);
            return term.Length > 60 ? term[..60].Trim() : term;
        }

        private static readonly HashSet<string> TermFillerWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "of", "in", "on", "for", "to", "and", "or", "with", "is", "are", "vs", "versus",
        };

        /// <summary>
        /// True when every meaningful word of the term appears in the candidate's
        /// facts, so the answer may say where it sits in their work. One- and
        /// two-letter words ("Go", "C", "R") must match with a capital, or "go"
        /// in ordinary resume prose would count as the Go language.
        /// </summary>
        internal static bool FactsMention(string resumeFacts, string term)
        {
            if (string.IsNullOrWhiteSpace(resumeFacts) || string.IsNullOrWhiteSpace(term)
                || resumeFacts == "No resume provided.")
                return false;

            var words = Regex.Split(term, @"\s+")
                .Select(w => w.Trim(',', ';', ':', '"', '\''))
                .Where(w => w.Length > 0 && !TermFillerWords.Contains(w))
                .ToList();
            if (words.Count == 0 || words.Count > 3) return false;

            foreach (string word in words)
            {
                string stem = word.Length > 3 && word.EndsWith("s", StringComparison.OrdinalIgnoreCase)
                    ? word[..^1] : word;
                bool shortWord = stem.Length <= 2;
                string body = shortWord
                    ? char.ToUpperInvariant(stem[0]) + Regex.Escape(stem[1..])
                    : Regex.Escape(stem);
                var options = shortWord ? RegexOptions.None : RegexOptions.IgnoreCase;
                if (!Regex.IsMatch(resumeFacts, @"(?<![A-Za-z0-9])" + body + @"(?:e?s)?(?![A-Za-z0-9])", options))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// The format line for "What is X?". Two versions, chosen by whether X is
        /// in the candidate's facts, because only then may the answer say they use it.
        /// Wording measured against the live model; change it by testing, not by feel.
        /// </summary>
        /// <summary>
        /// "A", "An" or "The" when the question put one before the term ("What is a load balancer?"), else "". Round 66, live
        /// model: 16 of 16 definitions opened without one ("Load balancer is a component", "Deadlock is a situation"), the
        /// quoted opening being the bare term; the question already says which article the term takes.
        /// </summary>
        internal static string DefinitionArticle(string question, string term)
        {
            if (string.IsNullOrWhiteSpace(question) || string.IsNullOrWhiteSpace(term)) return "";
            var m = Regex.Match(question, @"\b(a|an|the)\s+" + Regex.Escape(term.Trim()) + @"\b", RegexOptions.IgnoreCase);
            return m.Success ? char.ToUpperInvariant(m.Groups[1].Value[0]) + m.Groups[1].Value[1..].ToLowerInvariant() : "";
        }

        /// <summary>The named sets interviews ask most, with their parts in order (round 77).</summary>
        private static readonly (string Pattern, string Parts)[] KnownSets =
        {
            (@"\bSOLID\b", "Single Responsibility, Open/Closed, Liskov Substitution, Interface Segregation, Dependency Inversion"),
            (@"\bACID\b", "Atomicity, Consistency, Isolation, Durability"),
            (@"\bCAP\b", "Consistency, Availability, Partition tolerance"),
            (@"\b(?:pillars|principles|concepts|features) of (?:OOPs?|object[- ]oriented programming)\b|\bOOPs? (?:pillars|principles|concepts)\b",
             "Encapsulation, Abstraction, Inheritance, Polymorphism"),
            // Round 78, live model: one "Explain the OSI model." answer named 3 of the 7 layers.
            (@"\bOSI\b", "Physical, Data Link, Network, Transport, Session, Presentation, Application"),
            (@"\b(?:principles|constraints|rules) of REST\b|\bREST(?:ful)? (?:principles|constraints)\b",
             "Client-server, Stateless, Cacheable, Uniform interface, Layered system, and the optional Code on demand"),
        };

        /// <summary>For a question about one of KnownSets: the rule that every part is said by name, in order; else "".</summary>
        internal static string NamedSetRule(string text)
        {
            string? parts = KnownSets.FirstOrDefault(k => Regex.IsMatch(text ?? "", k.Pattern, RegexOptions.IgnoreCase)).Parts;
            return parts == null ? "" :
                $"This is a named set. Say every part by exactly this name, in this order, each with a few plain words: {parts}. " +
                "These names are the answer the interviewer listens for and are the one exception to keeping technical terms few: " +
                "never replace them with \"the first\" or \"the second\". ";
        }

        internal static string DefinitionReminder(string term, string resumeFacts, string article = "")
        {
            string t = string.IsNullOrWhiteSpace(term) ? "it" : term;
            string opener = article.Length > 0 && t != "it" ? article + " " + t : t;

            // The owner, shown a two-sentence answer with nothing in it: "very small,
            // this is not the actual real answer". The target they approved says what
            // it is, how it works and why it matters, in about 30 seconds, spoken, and
            // tied to their own work. Sounding human was never meant to mean saying less.
            //
            // The owner also wants the opening written out: "Java is", never "Java's".
            // And for a term their resume does not have, the approved answer explains it
            // properly and then connects honestly to what the resume does have ("Most of
            // my own work is in Python..."), rather than ending as a textbook paragraph.
            string opening =
                (opener != t
                    ? $"Begin the answer with the words \"{opener} is\", exactly so, article included. Never write \"{t}'s\". "
                    : $"Begin the answer with the words \"{t} is\" written out in full, starting with a capital letter and with A, An or The in front when English needs it, as in A hash map is. Never write \"{t}'s\". ") +
                "3 or 4 short spoken sentences, about 20-30 seconds, the way an experienced engineer answers a colleague: simple and sure. " +
                "Cover what it is in plain words, how it works in simple terms (name the main part once, then explain it plainly, never with the words the key piece), " +
                "and then one plain sentence on a real use of it. Stop after the last real point: no summing-up sentence such as This lets us, " +
                "This matters because or Because it is mature (live, 2026-12-13: the owner heard these as AI). " +
                "Sound like a person talking, not an encyclopedia: no filler such as basically, pretty smooth or super, no phrases such as general-purpose, " +
                "is known for or the big advantage is, and never a bare lets you sentence standing in for the explanation. ";
            // Round 77, live model: 4 of 6 "Explain the SOLID principles." answers named no principle ("The second says ...") and
            // put them in the wrong order, one leaving out open/closed: the plain-words rule had the model avoid the very names an
            // interviewer listens for. A named set keeps its names.
            // The first fix (the rule alone) brought SOLID to 4 of 6; the plain-words rule still won twice, so the sets interviews ask
            // most carry their names here.
            string named = NamedSetRule(t);
            if (named.Length > 0)
                opening = named + opening;
            else if (Regex.IsMatch(t, @"\b[A-Z]{3,6}\b") || Regex.IsMatch(t, @"\b(?:principles|properties|pillars|concepts|layers|levels|phases|stages)\b", RegexOptions.IgnoreCase))
                opening += "If the term stands for a set of parts (SOLID, ACID, CAP, the pillars of OOP, the OSI layers), name every part by its " +
                           "usual name, in its usual order, each with a few plain words; never describe them only as the first, the second. ";
            const string more =
                "The MORE TO SAY lines are what an experienced engineer would add if pushed: a deeper mechanism, a gotcha, a trade-off, " +
                "or when you'd pick something else. Never claim a tool, project or incident that is not in the verified facts, and never a line " +
                "saying you use the term at work unless the facts name it (live, 2026-12-13: \"In my current work I use a hash map to find payment records\").";

            if (FactsMention(resumeFacts, term))
                return opening +
                       $"{t} is in the verified facts, so the first or second sentence says where it sits in your work, " +
                       "without inventing a project or detail that is not in the facts. " +
                       "Use only mechanisms and examples supported by the question and verified facts; no sample technology is supplied here. " +
                       more;

            bool hasFacts = !string.IsNullOrWhiteSpace(resumeFacts) && resumeFacts != "No resume provided.";
            return opening +
                   $"{t} is NOT in the verified facts, so never say you use it, have used it, or work with it, not even in passing " +
                   "(live, 2026-12-13: \"I use it in my current work to cache payment status lookups\" was invented). " +
                   (hasFacts
                        ? "End with one honest sentence connecting it to what the verified facts show you do work with, for example your main language or tools, " +
                          "and how the idea carries over, said as one short concrete line naming a real thing from the facts, never \"the same principle\", \"the same idea\" or \"fits naturally\". Never imply you have used the term itself. "
                        : "") +
                   "Explain the requested term directly, but use no unrelated language, framework or project as a sample. " +
                   more;
        }

        /// <summary>
        /// Returns true ONLY when the interviewer is asserting/implying a value that
        /// contradicts a locked fact — NOT when they are simply asking if you know something.
        /// E.g. locked=Java:
        ///   "You said Python"          → TRUE  (asserting you said something different)
        ///   "So Python is your best?"  → TRUE  (asserting a different preference)
        ///   "Do you know Python?"      → FALSE (genuine skills question — answer normally)
        ///   "Have you used Python?"    → FALSE (genuine skills question — answer normally)
        /// </summary>
        private static bool HasLockedConflict(string question)
        {
            if (LockedFacts.Count == 0) return false;
            string qLow = question.ToLower();

            // Genuine skill/knowledge queries are NEVER conflicts — answer them normally
            if (qLow.Contains("do you know") || qLow.Contains("do you use") ||
                qLow.Contains("are you familiar") || qLow.Contains("can you use") ||
                qLow.Contains("have you used") || qLow.Contains("have you worked with") ||
                qLow.Contains("do you have experience") || qLow.Contains("are you good at") ||
                (qLow.StartsWith("do you") && !qLow.Contains("right?")))
                return false;

            // Only trigger if the interviewer is ASSERTING a different value
            bool isAssertion =
                qLow.Contains("you said") || qLow.Contains("you mentioned") ||
                qLow.Contains("you told") || qLow.Contains("i thought you") ||
                qLow.Contains("so your") || qLow.Contains("your favorite is") ||
                qLow.Contains("your best is") || qLow.Contains("your strongest") ||
                qLow.Contains("so you're a") || qLow.Contains("so you are a") ||
                (qLow.Contains(", right") && !qLow.Contains("do you")) ||
                (qLow.Contains("right?") && !qLow.Contains("do you"));

            if (!isAssertion) return false;

            foreach (var (key, qTriggers, aKeywords) in FactPatterns)
            {
                if (!LockedFacts.TryGetValue(key, out var lockedValue)) continue;
                foreach (var kw in aKeywords)
                {
                    if (qLow.Contains(kw.ToLower()) &&
                        !lockedValue.ToLower().Contains(kw.ToLower()))
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The candidate's answer-length choice (Setup page and Settings).
        ///
        /// Short is the long-standing behaviour: the length follows the question,
        /// so a quick or factual one gets a sentence or two. A tester read that as
        /// "it only gives two lines" (2026-09-28), and the owner asked for a way to
        /// get more. Detailed widens the length rule for questions that have room
        /// for depth. Questions whose answer must stay short in any interview
        /// (logistics, availability, salary, closings, a locked-fact correction,
        /// and code, which has its own shape) keep their rule either way.
        /// </summary>
        public static bool DetailedAnswers { get; set; }

        /// <summary>Last words above every spoken answer, where the model looks hardest.</summary>
        internal const string EasyToSayRule =
            "It will be read aloud from the screen, so keep it easy to say: short sentences, everyday words, " +
            "technical terms explained in plain words, and no semicolons, brackets or symbols.";

        private static string BuildFormatReminder(
            QuestionType qType, string question, bool isDrillDown, string resumeFacts = "")
        {
            string rule = BuildBaseFormatReminder(qType, question, isDrillDown, resumeFacts);
            if (DetailedAnswers) rule = WidenForDetailedAnswers(rule, qType, question, isDrillDown);
            // Owner, 2026-12-01: answers are in English, Hinglish questions too. Live, "Total kitne saal ka experience hai?" got
            // "Mere paas total paanch saal ka experience hai" and an offers question "Nahi, mere paas abhi koi aur offer nahi hai".
            if (HinglishMarker.IsMatch(question ?? ""))
                rule += " The question is in Hinglish: answer in English only, never in Hindi, Hinglish or Devanagari.";
            if (qType == QuestionType.Coding) return rule;
            return rule + " " + EasyToSayRule;
        }

        internal static string WidenForDetailedAnswers(string rule, QuestionType qType, string question, bool isDrillDown)
        {
            string q = (question ?? "").ToLower();
            if (HasLockedConflict(question ?? "")) return rule;
            // Round 82, live model with Detailed on: the short gap formats were stretched to 160 to 230 words and padded with
            // what the gap exists to avoid: "The feedback I've had is [the feedback you received]. My manager told me I keep my
            // tone calm", a 211 word hobbies answer with four "[your hobby]" gaps, "consistently hit the CSAT targets". A gap
            // answer stays as short as its format says.
            if (Regex.IsMatch(rule, @"^(?:1|1-2|2-3) short sentences?\b") &&
                (Regex.IsMatch(rule, @"\[(?:your |one thing|the feedback|how they reacted|what you were doing|the impact|the business impact)[^\]]*\]") ||
                 rule.Contains("Never write a placeholder in brackets.", StringComparison.Ordinal)))
                return rule;
            // Round 98: the spoken language answer is one given sentence.
            if (rule.Contains("where I stand with ", StringComparison.Ordinal)) return rule;
            // Round 103, live model with Detailed on: the 160 to 230 word stretch below, with its "one concrete example", brought
            // back what rounds 86 and 94 took out: "a Helm chart", "a blue-green rollout", an incident nobody had ("a rise in
            // database timeout errors ... a connection-pool exhaustion issue"), "fraud checks" in the proud project.
            if (rule.Contains("never by a product or library name") || rule.Contains("why you are proud of it"))
                return rule + " LENGTH: the candidate chose Detailed answers: 90 to 130 words, with more of the how and the why. Add no " +
                              "example, incident, event, number, feature or tool the facts do not give to reach that length.";
            switch (qType)
            {
                case QuestionType.Coding:
                case QuestionType.Availability:
                case QuestionType.Logistics:
                case QuestionType.Salary:
                case QuestionType.InterviewClosing:
                case QuestionType.CandidateQuestions:
                case QuestionType.ContextStatement:
                    return rule;
                case QuestionType.YesNo when IsWorkAuthorizationQuestion(q) || RelocationQuestion.IsMatch(q) || IsOffersQuestion(q) ||
                                             IsOffersQuestion(HinglishForType(question ?? "")) ||   // round 57
                                             q.Contains("background") || q.Contains("drug") ||
                                             // Round 95, live model with Detailed on: the stretch below brought back what round 89
                                             // removed ("In my current role we run an on-call rotation ... Alerts go through
                                             // CloudWatch", "I've already adjusted my schedule" for night shifts), and padded round
                                             // 90's answer for a skill the facts do not name.
                                             WorkCondition.IsMatch(q) || rule.Contains("never claim to have used it and never flatly say no"):
                    return rule;
            }

            // Round 104, live model, after a failure story: "How long did it take?" in Detailed said "It took roughly four hours" and
            // added "an event-ID check against Redis"; in Short it left "[your number] hours" 3 of 3. The 60 to 90 words below
            // left a follow-up nothing true to fill them with.
            if (isDrillDown)
                return rule + " LENGTH: the candidate chose Detailed answers: 30 to 60 words, the exact fact first, then how it came " +
                              "about, all from your earlier answer and the facts. A figure, duration, size or tool that neither gives is " +
                              "left out, never guessed.";

            // A firm word count, and said to override. "Go further than that
            // length" was measured against the live model on 2026-09-28 and was
            // not reliably longer: "Tell me about yourself" came back at 77 words
            // in Detailed against 121 in Short.
            if (qType is QuestionType.YesNo or QuestionType.Preference or QuestionType.MemoryRecall)
                return rule + " LENGTH: the candidate chose Detailed answers, and this overrides any length above. " +
                              "Answer in 60 to 90 words: the direct answer first, then the specifics behind it. " +
                              "Never invent facts to fill the space.";

            // Round 105, live model: "one concrete example where the verified facts support it" was read as leave to make one up.
            // "How do you handle tight deadlines?", "... a disagreement?" and "How do you prioritize your work?" each told an event
            // nobody gave, 6 of 6 ("we needed to ship a new payment validation change within a week", "a spike in order errors
            // during a promotion"). A story question still asks for its example; everything else stays with how and why.
            if (qType == QuestionType.Behavioral)
                return rule + " LENGTH: the candidate chose Detailed answers, and this overrides any length above. " +
                              "Answer in 160 to 230 words, in 2 or 3 spoken paragraphs, about 60 to 90 seconds aloud, with more of " +
                              "the how and why and one concrete example where the verified facts support it. Every rule above about " +
                              "facts still applies: never invent a project, result or tool.";
            return rule + " LENGTH: the candidate chose Detailed answers, and this overrides any length above. " +
                          "Answer in 160 to 230 words, in 2 or 3 spoken paragraphs, about 60 to 90 seconds aloud, with more of " +
                          "the how and why. Every rule above about facts still applies: never invent a project, result or tool, and " +
                          "never tell an event, incident, release, deadline or decision as having happened unless the verified facts give it.";
        }

        private static string BuildBaseFormatReminder(
            QuestionType qType, string question, bool isDrillDown, string resumeFacts = "")
        {
            // Conflict push: interviewer is asserting a different value than what's locked.
            // ALWAYS MICRO — hold your ground in 1-2 sentences, no bullets, no elaboration.
            if (HasLockedConflict(question))
                return "1-2 short sentences. Politely correct the interviewer and restate the locked answer verbatim. Don't justify.";

            // Round 58, live model, after a failure story: "How did your manager react?" was a drill-down and 3 of 3 answers
            // invented the reaction ("My manager was surprised ... and asked us to add idempotent handling right away"), "How did
            // the client take it?" 2 of 2 ("initially concerned ... satisfied"), and "What did your manager say?" quoted a remark,
            // the drill-down format coming before the feedback gap. How someone else reacted is a fact only the candidate has.
            if ((isDrillDown || Regex.Matches(question, @"[\p{L}']+").Count <= 8) && !OtherPersonsReactionGiven(question, resumeFacts))
                // First live run: 2 of 7 filled the gap themselves ("[they were concerned]"), so the words inside are fixed too;
                // the second: 4 of 9 went on "my manager asked us to ...", so the line after it is about the candidate only.
                return "1-2 short sentences. How they reacted or what they said is a fact only the candidate knows, so never describe or " +
                       "quote it, not even a guess like concerned or happy. Never write a placeholder in brackets. Give one line starting with \"I\" or \"We\" " +
                       "on what you did next, taken from your earlier answer, and nothing about them.";

            // Round 109, live model, after a story that said only "some orders were written twice": 6 of 6 impact answers made the
            // impact up: "got charged twice", "we reached out to clarify and cancel the extras", "accounting mismatches and required
            // manual reconciliation", "extra support tickets". What it did to customers or the business is the candidate's to say.
            if (ImpactQuestion.IsMatch(HinglishForType(question).ToLower()) && !ImpactGiven(resumeFacts))
            {
                return "1-2 short sentences. What it did to customers or the business is a fact only the candidate knows. Say what the earlier " +
                       "answer itself gives and stop. Never write a placeholder in brackets. Never describe " +
                       "charges, refunds, complaints, support tickets, revenue, reconciliation or anyone's feelings yourself.";
            }

            // Round 124, live model, facts "Backend engineer, 5 years. Java 17, Spring Boot, Kafka, ...": "How many years of experience
            // do you have in Kafka?" got "about five years", the total given as Kafka's; AWS added "S3 and RDS"; Python "I have zero
            // years of experience in Python".
            if (DurationSkill(HinglishForType(question)) is { Length: > 0 } lowerSkill)
            {
                // The Hinglish step lowercases; the answer copies the name, so it keeps the question's own casing ("Kafka", round 125).
                string durationSkill = Regex.Match(question ?? "", Regex.Escape(lowerSkill), RegexOptions.IgnoreCase) is { Success: true } said ? said.Value : lowerSkill;
                if (SkillIsUnnamed(durationSkill, resumeFacts)) return UnnamedSkillFormat(durationSkill, resumeFacts);
                if (!SkillDurationGiven(durationSkill, (resumeFacts ?? "") + "\n" + (History.Count > 0 ? History[^1].A : "")))
                    return $"1-2 short sentences. How long the candidate has worked with {durationSkill} is not in the verified facts, and their total " +
                           $"years of experience are not the same thing: start with \"I've worked with {durationSkill}\" and the role the facts tie it to, " +
                           "never a number of years, then one plain line on what you do with it, from the facts only, naming nothing else. Never write a placeholder in brackets.";
            }

            // Drill-down always short — cite exact prior specifics
            if (isDrillDown)
                return "1-2 short sentences. CITE the exact specifics from your earlier answer " +
                       "(tool names, numbers, team size, project name). Start with the fact itself. " +
                       "Never invent new contradicting facts.";

            // Round 88, live model, with facts that name no such tool: "What tool do you use for CI/CD?" said "AWS CodePipeline",
            // "What do you use for monitoring?" "CloudWatch ... SNS notifications", "What do you use for logging?" "SLF4J backed by
            // Logback", "Which IDE do you use?" "IntelliJ IDEA". Which tool the candidate uses is theirs to say.
            // Round 98, live model, a support executive whose facts give English only: "Do you know Hindi?" got "Yes, I'm comfortable
            // speaking Hindi", "Can you speak Tamil?" "I can speak Tamil", "Can you handle calls in Telugu?" "No, I only handle calls in
            // English", "How many languages do you speak?" "I speak English fluently". Which languages someone speaks, and how
            // well, is theirs to say.
            if (qType is not (QuestionType.Coding or QuestionType.Technical) && SpokenLanguageGap(HinglishForType(question).ToLower(), resumeFacts) is { Length: > 0 } languageRule)
                return languageRule;
            if (qType is QuestionType.Preference or QuestionType.General && OwnToolQuestion.IsMatch(HinglishForType(question).ToLower()))
                return "1-2 short sentences. This asks which tool the candidate uses. If the verified facts name the one used for this, " +
                       "give it, then one plain line on how you use it. If they do not, never guess one, not even the usual choice for " +
                       "this stack (live, 2026-12-10: \"Which IDE do you use?\" still named IntelliJ): start with \"I'm comfortable with the usual " +
                       "tools for this and I work in whatever the team uses\", then one plain line on how you work day to day, without naming a tool. " +
                       "Never write a placeholder in brackets.";

            // None of these mention bullets, deliberately.
            //
            // They used to say "NO bullets" to keep a spoken answer from turning
            // into a list, which the system prompt already requires. Sitting
            // directly above the question, where the model looks hardest, it was
            // read as forbidding the MORE TO SAY section as well, so a clean
            // question like "how many years of experience do you have" came back
            // with the answer and nothing to follow it. The same question with a
            // messier transcript classified elsewhere and kept its depth, which
            // is how it looked like a regression rather than a rule.
            //
            // The lengths below still hold the spoken answer short. That was the
            // part worth keeping.
            string q = question.ToLower();
            switch (qType)
            {
                // Round 87, live model: "Which database would you use for analytics?" was "PostgreSQL ... It lets us run rich
                // queries on the same data we already store" (19 words), "Which cloud is better for a startup?" "AWS ... We already
                // run our services on AWS EKS". A choice for a stated use is a technical judgement, not the candidate's taste.
                case QuestionType.Preference when ChoiceForAUse.IsMatch(HinglishForType(question).ToLower()):   // round 118: Hinglish too
                    return ChoiceForAUseFormat;

                case QuestionType.Preference:
                    return "2 natural spoken sentences. Give the preference directly, then one concise reason. " +
                           "No long explanation.";

                case QuestionType.YesNo:
                    // The example here used to read "no sponsorship needed for the next
                    // two years", a fact about the candidate that nobody had given, and
                    // the model repeated it. Asked "what is cap extension?", an answer
                    // explained the rules and invented a 60-day grace period.
                    // A Hinglish question is matched by its English too ("Kya aapke paas koi aur offer hai?", round 57); the
                    // Hinglish words themselves stay in, since "relocate" survives in "Kya aap relocate kar sakte ho?".
                    if (HinglishForType(question).ToLower() is string yesNoEnglish && yesNoEnglish != q && IsOffersQuestion(yesNoEnglish))
                        return OffersReminder(OffersInHand);
                    if (IsWorkAuthorizationQuestion(q))
                        return WorkAuthorizationReminder(WorkAuth, resumeFacts);
                    if (RelocationQuestion.IsMatch(HinglishForType(question ?? "").ToLower()))   // round 126: "shift to", "move to", Hinglish
                        return RelocationReminder(WorkLocation);
                    if (IsOffersQuestion(q))
                        return OffersReminder(OffersInHand);
                    if (q.Contains("background") || q.Contains("drug"))
                        return "1 short sentence. Confident yes, no fluff.";
                    // Round 89, live model: 8 of 18 answers to "Are you okay with weekend support?", "... being on call?" and
                    // "... night shifts?" added a past the facts never give: "In my current role we rotate through on-call", "have
                    // handled production incidents for our payments and orders microservices". "One detail" asked for it, and with
                    // "only one the facts state" 4 of 10 still did ("have handled on-call duties before"), so these get their own.
                    // Round 90, live model: with these tools absent from the facts, "Have you worked with Docker?" got "Yes, we use
                    // Docker images to package our Java microservices" 2 of 2, and MongoDB, Python, GraphQL and Terraform a flat "No,
                    // I'm not familiar with GraphQL" 8 of 8: either way a fact nobody gave, and the flat no ends the answer at 7 words.
                    if ((AskedSkill(question) is { Length: > 0 } asked ? asked : AskedSkill(HinglishForType(question))) is { Length: > 0 } skill &&
                        SkillIsUnnamed(skill, resumeFacts))
                        return UnnamedSkillFormat(skill, resumeFacts);
                    // Round 100, live model, a fresher: with the closing line left free, "Have you used Docker?" still said "In the
                    // Node.js API internship we ran the service inside such a container", and MySQL "we wrote SQL queries for the
                    // Node.js REST APIs". A fixed opening held for round 98's languages; "My own work has been" read the whole stack
                    // out or came out as "My own work has been PostgreSQL", so it is "In my own work I have", with one closest piece.
                    if (WorkCondition.IsMatch(q))
                        return WorkCondition.IsMatch((resumeFacts ?? "").ToLower())
                            ? "1-2 short sentences: a plain yes or no from the verified facts, and if they say the candidate has worked this way, " +
                              "one line on that exactly as they give it. Add no other duty, rota or incident."
                            : "1 short sentence: a plain answer that you are fine with it, and nothing more. Never say or suggest that you have " +
                              "done it before, that you do it now, or how your team handles it: none of that is in the facts.";
                    return"1-2 short sentences. Direct answer, then at most one detail, and only one the verified facts state: never add " +
                           "past experience, a current duty or a team habit they do not give. With no such detail, stop after the answer.";

                case QuestionType.Availability:
                    // Round 60, live model, a fresher's resume: "What is your notice period?" and "When can you join?" both said
                    // "My notice period is [your notice period]"; someone with no job has none to give.
                    // Round 63: a career switcher whose last job ended in 2021 got the same notice gap.
                    if (string.IsNullOrWhiteSpace(NoticePeriod) && string.IsNullOrWhiteSpace(Availability) && FactsSayNoCurrentJob(resumeFacts))
                        return "1 short, natural sentence. The candidate is " + (FactsSayFresher(resumeFacts) ? "a fresher with no current job" : "not working right now") +
                               ", so there is no notice period: say so, and that you can join on a date that suits the team. " +
                               "Never state a notice length or a date yourself. Never write a placeholder in brackets.";
                    return AvailabilityReminder(NoticePeriod, Availability);

                case QuestionType.Logistics:
                    return "Short and natural, like a quick chat, not a form. Default to ONE sentence. " +
                           "If they ask why or for a preference, give the answer plus one genuine reason, 2-3 sentences maximum.";

                case QuestionType.Salary:
                    // "Current CTC?" got the expected-pay answer ("I'm flexible and would like to consider the role's
                    // scope"), which dodges a plain question about today's pay (round 13).
                    // Round 60, live model, a fresher's resume: "What is your current CTC?" came back "[your number]", a gap for
                    // pay that someone with no job does not have.
                    // Round 63: a career switcher not working since 2021 got "My current CTC is [your number]".
                    bool fresher = FactsSayNoCurrentJob(resumeFacts);
                    string currentPay = FactsSayFresher(resumeFacts)
                        ? "the candidate is a fresher with no current job, so say plainly there is no current CTC yet; mention an " +
                          "internship stipend only if the facts give its figure, never invent one"
                        : fresher
                        ? "the candidate is not working right now, so say there is no current CTC, and that you are happy to share the last one with HR"
                        : "a figure only if the facts or live hints give it as the current pay, otherwise that you are happy to share it with HR";
                    // Round 59: the parts of today's pay ("fixed and variable", "take home", "in hand") are current pay too.
                    if (Regex.IsMatch(q, @"\b(?:current|present|existing|last|previous|fixed|variable|break ?-?up|in[- ]hand|take[- ]home)\b") &&
                        !Regex.IsMatch(q, @"\bexpect"))
                        return fresher
                            ? "1 short sentence about current pay: " + currentPay + ". Do not talk about flexibility or the new role's package."
                            : "1 short sentence giving current pay. Use a figure only if the facts or live hints give it as the " +
                              "current pay, and never give the expected pay as current pay; otherwise say you are happy to share it with HR. Never write a placeholder in brackets. " +
                              "Do not talk about flexibility or the new role's package.";
                    // Round 55, live model: "What is your current CTC and expected?" said the expected pay was "in a similar
                    // range" to today's, which undersells someone who is moving for more.
                    if (Regex.IsMatch(q, @"\b(?:current|present|existing|last|previous)\b"))
                        return "2 short sentences. First the current pay: " + currentPay + ". Then the expected pay: a figure or range only if the facts or live " +
                               "hints give it as the expected pay, otherwise a fair raise in line with the role and the market. " + SalaryForTheNewRole + " Never write a placeholder in brackets. Never invent a salary number, and " +
                               "never say the expected pay is the same as or similar to the current pay.";
                    return "2-3 sentences. State a range only when it appears in the resume or live hints. " +
                           "Otherwise express flexibility and ask to consider the role scope and total package. " + SalaryForTheNewRole + " Never invent a salary number.";

                case QuestionType.Intro:
                    // "One brief line connecting the earlier background" invented an earlier job for a resume with one
                    // ("Before that I focused on similar Java-based payment logic", round 12). "Only if the facts give one" was not
                    // enough: with one job in the facts, 4 of 4 live introductions still added one ("Earlier I started as a backend
                    // developer", round 55), so the second paragraph needs something true to say instead.
                    return "2 SHORT spoken paragraphs, about 30 seconds total. " +
                           "Start with who you are now and give one relevant resume-backed example, then " +
                           (FactsGiveEarlierRole(resumeFacts)
                               ? "one brief line on the earlier background the facts give: never invent an earlier job, employer or role. "
                               : "one line on what you enjoy in this work or the kind of problem you want to take on next. The facts give " +
                                 "no earlier job, so never mention an earlier job, role or phase, and never say \"before that\" or \"earlier\". ") +
                           "Only explain why this company if the interviewer asked. Do not list the whole resume or force filler words like 'yeah', 'so', or 'honestly'.";

                case QuestionType.Technical:
                    if (IsSimpleDefinitionQuestion(question) && DefinitionTerm(question).Length > 0)
                        // This used to say "Do NOT mention your background, job, project,
                        // company, or personal experience", which contradicts the voice
                        // rules in the same prompt: those say to give what it is for and
                        // where you have met it, with a worked Java example doing exactly
                        // that. Two rules pointing opposite ways, and this one sits
                        // directly above the question, where the comment above says the
                        // model looks hardest. It won every time.
                        //
                        // Measured against the live model over ten definition
                        // questions: the old text opened "X is a ..." in 8 of 10, this
                        // text in 0 of 10. Two things mattered. Naming the shape of
                        // the banned opening mechanically, including that a leading
                        // "A" or "An" does not exempt it, because an earlier draft
                        // that banned only the bare term still produced "A hash map
                        // is a key-value store". And asking for an action as the main
                        // verb rather than only forbidding "is", which gives the model
                        // somewhere to go: "A hash map gets you a value back in
                        // roughly constant time."
                        //
                        // Test the wording, do not reason about it: an earlier draft
                        // was reworded slightly while being applied here and scored
                        // far worse than the version that had been measured.
                        //
                        // The owner reported the old answers as robotic and hard to
                        // read aloud, and produced this exact sentence:
                        // "Java is a statically-typed programming language that runs on
                        // the Java Virtual Machine, letting the same compiled code
                        // execute on any platform with a JVM."
                        //
                        // 2026-09-17: that still read as a textbook. Session 418 asked
                        // "What is Java?" and got "Java lets you write code that runs on
                        // any platform with a JVM", with GC tuning and Java 17 records
                        // under MORE TO SAY. Banning "is a" only moved the definition
                        // into "lets you": 10 of 12 live answers opened that way.
                        //
                        // What works is starting from the candidate. But the model
                        // cannot be trusted to check the resume itself: told to claim
                        // use only for tools in the facts, it still said "Rust's the
                        // language I use" and "Terraform is the tool I use" for a
                        // candidate with neither. So the check happens here, in code,
                        // and the model gets one of two instructions naming the term.
                        // Measured: on-resume terms 6 of 6 open from the candidate's own
                        // work; off-resume terms 0 of 9 claim use, where the single
                        // instruction claimed use in 3 of 3. The examples use terms
                        // other than the ones most asked, because a Java example was
                        // copied word for word into a Spring Boot answer.
                        return DefinitionReminder(DefinitionTerm(question), resumeFacts, DefinitionArticle(question, DefinitionTerm(question)));

                    // 2026-11-30, live model, 3 runs of "How do you reverse a linked list?": 2 came back 183 and 201 words with a
                    // Java code block and a made-up audit story. "Where it sits in your own work" grew into specifics
                    // the facts never gave: Redis "AOF mode so each order update is safely recorded", "I've seen G1 pause".
                    // Round 77, live model: "Explain the SOLID principles." comes here, not to the definition format, and "never a
                    // string of technical terms" had 4 of 6 answers name no principle and give them in the wrong order.
                    return NamedSetRule(question) +
                           "One short spoken paragraph, about 20-30 seconds, 60 to 90 words and never more: three or four sentences. " +
                           "No code block: this is said out loud, unless the interviewer asks you to write or show code. " +
                           "Give the direct answer first, then how it works in plain words, then one real example or trade-off. Name the key idea once and explain it simply; never a string of technical terms. " +
                           // Round 20: the example that stood here ("I use it in the payment services") was copied word for word
                           // into a frontend developer's answers ("I use it in the payment services dashboard"), whose resume
                           // has no payment services. Only describing the clause brought setup claims back (4 of 4 Redis
                           // answers said which persistence modes "we" use), so the quoted shape is one that is true for anyone.
                           "Only if the tool itself is named in the verified facts, you may add one short clause of this shape and stop there: " +
                           "\"I use it in my current work\", or the same naming a product or service the verified facts name. Never say how you set it up, which mode, " +
                           "option or collector you chose, or what happened: the facts do not say, and a follow-up question would expose it. " +
                           "Never invent a project, incident, result or personal story, and never say you use a tool that is not named in the verified facts: " +
                           "other tools can come up as options, not as things you use. Name at most two tools unless they ask for tooling.";

                case QuestionType.Coding:
                    // Round 80, live model: "Can you optimize it?" after an O(n) time, O(1) space answer printed the same code
                    // again as the "optimized" version. Interviewers ask it of optimal code to see if the candidate knows.
                    if (History.Count > 0 && History[^1].A.Contains("```") &&
                        Regex.IsMatch(q, @"\b(?:optimi[sz]e|improve|faster|quicker|speed (?:it |this |that )?up|more efficient|better (?:time|space|complexity)|reduce (?:the )?(?:time|space|complexity))\b"))
                        return "First judge honestly whether the code you just gave can be made faster or use less memory. If it is already " +
                               "the best possible (for example one pass with constant extra space, when every element has to be looked at), " +
                               "say so in 2-3 spoken sentences and why, with no code block, and never present the same code again as an " +
                               "improvement. If it can be improved, show only the improved code, then 2-3 spoken sentences on what changed and " +
                               "the new time and space complexity. Start with the answer itself, never \"Sure\" or \"Certainly\".";
                    return "CODING TASK. Output complete runnable code, not an explanation-only response. " +
                           "Use the language the interviewer requested or the most recently discussed language. " +
                           // "Can you write a query to get duplicate emails from a users table?" came back in Java once in
                           // two runs (round 16): the resume's language won over what was asked for.
                           "A query, or a question about rows in a table, means SQL unless another language is named. " +
                           "If requirements are vague, state one short reasonable assumption and choose a compact interview-relevant example. " +
                           // Round 16 (2026-11-30), live model: "Can you write two sum in Python?" and other polite requests
                           // opened "Sure, here's a simple ..." in 3 of 8, the plainest chatbot tell there is, and those
                           // mostly ended at the code with no explanation.
                           "Start with the code block itself: no opening line before it, never \"Sure\", \"Certainly\" or \"Here's\". " +
                           "Include all required imports and a runnable entry point when appropriate. After the code, always add " +
                           "2-4 concise spoken sentences on the approach and its time and space complexity. " +
                           "Never refuse, never ask the interviewer to repeat a vague request, and never say you are not a programmer or expert.";

                case QuestionType.Behavioral when Regex.IsMatch(q, @"\b(?:challeng\w*|hardest|toughest|most difficult)\b",
                                                                RegexOptions.IgnoreCase):
                    // 2026-12-10, live model, a resume that says only "migrated 12 services from EC2 to EKS, writing the Helm
                    // charts and the rollout plan": the story format's 90 to 120 words and "then give the outcome" were filled
                    // with a colleague from the platform team, "my manager wanted a smooth transition" and "without any
                    // service downtime", 3 of 4 runs, even with the own-work check. A challenge is shown by the work itself.
                    return "One short spoken paragraph, 40 to 70 words. Name one piece of work from the verified facts and say what " +
                           "you did on it, in your own words. What made it challenging is only what the facts show about it, such as " +
                           "how much it covered or when it had to work; name no obstacle, risk, colleague, manager, test, environment, " +
                           "downtime or outcome they do not give. No invented durations, counts or results.";

                case QuestionType.Behavioral when Regex.IsMatch(q, @"\bproud(?:est)?\b"):
                    // Round 86, live model with no story saved: the story format gave "What project are you most proud of?" 99 to
                    // 112 words that read the whole stack out and added "calculates taxes", "external payment gateways" and "My
                    // colleague and I", and none said why the candidate was proud. The story bank still replaces this when one fits.
                    return "One short spoken paragraph, 60 to 90 words. Name the piece of work from the verified facts, say in a sentence or " +
                           "two what you did on it, then why you are proud of it: what it made possible for the people who use it, or what " +
                           "it taught you. Name one tool at most, and only if it is the point: never list the stack, which the first live " +
                           "run did in 5 of 5 answers with \"at most two\". No invented features, durations, counts, team sizes, partners, events or " +
                           "results; where a result belongs and the facts give none, say it without a number and without a size word: \"cut refund failures\", never \"dramatically\", \"significantly\" or " +
                           "\"stopped\" (live, 2026-12-10: 3 of 8 said \"dropped dramatically\"). Bring in no other " +
                           "person the facts do not name (live, 2026-12-10: \"Working with my colleague on the rollout\" in 3 of 8): no colleague, " +
                           "teammate or manager. One the facts do name is \"they\", never \"he\" or \"she\".";

                case QuestionType.Behavioral:
                    // Overnight round 3 (2026-11-29), measured on the live model with no story saved: all eight experience
                    // answers invented specifics a single follow-up would expose: "I was the technical lead" for a
                    // candidate whose facts say no such thing, "a release window of two weeks", "dozens of payment flows",
                    // "reduced the number of bugs during the first week". Naming those kinds is what stops it; the story
                    // bank (BuildStoryBlock) replaces this with the candidate's own account when one fits.
                    return "2 SHORT spoken paragraphs, about 30-40 seconds, 90 to 120 words. NOT textbook STAR. " +
                           "Set the scene briefly, spend most of the answer on what YOU did, then give the outcome. " +
                           "Build the example from the roles and work in the verified facts, and keep it general where they are silent: " +
                           "no invented durations, counts, team sizes, deadlines, events or measured results. Never say you led, were leading, " +
                           "managed or headed anything, and never a title such as lead or manager, unless the facts say so. " +
                           // Round 74, live model, a teacher: the invented student was "he" 7 times and the colleague "She";
                           // the candidate retells it about a real person whose gender nothing here gives (round 53's rule).
                           "Call anyone else in the story \"my colleague\", \"the student\", \"my manager\", \"the client\" or \"they\", " +
                           "never \"he\" or \"she\", unless the verified facts say who they are. " +
                           "Where the facts give no figure, say it without one. Never invent stats. " +
                           // 2026-12-10, live model, a resume line for exactly the work asked about ("migrated 12 services
                           // to EKS, writing the Helm charts and the rollout plan"): the 90 words were filled with a colleague
                           // who verified the charts, a test environment and "without breaking any live traffic".
                           "When a line in the verified facts is the work this asks about, tell that line in your own words and " +
                           "stop: shorter than 90 words is right, and add no colleague, test, environment, plan or outcome it does not name.";

                case QuestionType.Weakness:
                    return WeaknessReminder(resumeFacts);

                case QuestionType.WhyRole:
                    // Round 29: with no company details, "What do you know about our company?" got "you focus on building
                    // reliable payment and order services at scale ... you value clean APIs": the candidate's own resume
                    // projected onto a company the app knows nothing about.
                    // Round 68: matched by its English too, or "Aapko hamari company ke baare mein kya pata hai?" made up the company.
                    if ((Regex.IsMatch(q, @"\bwhat do (?:you|u) know about\b") || Regex.IsMatch(HinglishForType(question).ToLower(), @"\bwhat do (?:you|u) know about\b")) &&
                        string.IsNullOrWhiteSpace(CompanyName) && string.IsNullOrWhiteSpace(JobDesc))
                        return "2-3 short sentences. Nothing about this company is known here, so never state anything about it, its " +
                               "products, customers, stack, values or plans. Say you have been reading up on the company and would like to hear more " +
                               "about the team's work. Never write a placeholder in brackets. Never guess the company's business from the candidate's own resume. Then one sentence on what draws you to this " +
                               "kind of work, from the verified facts.";
                    if (Regex.IsMatch(q, @"strength|why should we hire|what makes you|good fit|why you\b"))
                        return "1-2 short spoken paragraphs, about 25-35 seconds. Name two real strengths that show in the verified facts, " +
                               "each with one concrete proof from those facts. Never invent a number, project, or fact about the company: " +
                               "no throughput, scale, traffic or user figures (\"thousands of transactions per second\" was invented, " +
                               "overnight round 3); where the facts give no figure, say it without one.";
                    // A test with no company details given produced "your team is building
                    // end-to-end AI pipelines" and "you've invested in Kubernetes": facts about
                    // a company the model knew nothing about, read aloud to that company.
                    return "2 short spoken paragraphs, about 30-45 seconds. " +
                           "If TARGET CONTEXT names the company or describes the role, point to one concrete thing from it. " +
                           "If it does not, never invent facts about the company, its products, stack, team or plans: " +
                           "talk about what draws you to this kind of role and what you'd bring, from the verified facts. " +
                           "No generic 'passionate about your mission' fluff.";

                case QuestionType.Situational:
                    // "P1: A real past situation" had the model write one: a schema dispute at
                    // UHG with a versioned topic and an adapter service, none of it in the facts.
                    // Round 17 (2026-11-30), live model: "How do you handle pressure?" was answered about traffic spikes,
                    // Kafka buffering and CloudWatch alerts (CloudWatch not in the resume): pressure on the system, not
                    // on the person.
                    // Round 57, live model: 6 of 6 "How do you handle tight deadlines?" answers, English and Hinglish, still
                    // named the resume's tools in ways that make no sense ("rely on PostgreSQL and Redis for fast data access",
                    // "use our Kafka streams ... to see early if anything is falling behind"). The leaving format's "Name no
                    // tools" held (round 52), so the same is said for questions about the person's own way of working.
                    string habit = HinglishForType(question).ToLower();
                    bool aboutThePerson = Regex.IsMatch(habit, @"\b(?:pressure|stress\w*|deadlines?|criticism|critici[sz]ed|feedback|teammates?|colleagues?|" +
                                                               @"co-?workers?|manager|boss|priorit\w*|multiple (?:tasks|projects|deadlines)|workload|conflicts?|" +
                                                               @"disagree\w*|mistakes?|failures?|changing requirements|requirements? changes?|scope creep|motivat\w*|" +
                                                               // Round 68: "How do you work in a team?" said "I use Kafka topics to share events ... so we see each other's work".
                                                               @"team|teams|teamwork|collaborat\w*|independently|remotely|alone|on your own|with others)\b");
                    return "One short spoken paragraph, 60 to 90 words, about 25-35 seconds. Say concretely what you actually do, in a few plain steps, and why it works, " +
                           "the way an experienced person in this candidate's own field would. When the question is about pressure, stress, deadlines, criticism, " +
                           "a teammate or a manager, answer about how you work and behave, not about the software or its load. " +
                           (aboutThePerson ? "Name no tools, languages, databases or services: this question is about how you work, not what you work with. " : "") +
                           "Give a past example only if one is in the verified facts; " +
                           "otherwise stay with your approach and never invent an incident, teammate, project or outcome.";

                case QuestionType.ContextStatement:
                    // After the candidate's own questions, a real answer acknowledged the
                    // interviewer and then asked yet another question, restarting the
                    // loop the closing rules exist to end.
                    if (PriorCandidateQuestionInvitations() > 0)
                        return "1-2 SHORT conversational sentences: thank them for explaining and say briefly why it was useful to hear. " +
                               "Do not ask another question, repeat their explanation, or launch into your own background.";
                    return "1-2 SHORT conversational sentences acknowledging what the interviewer shared. " +
                           "Do not repeat their explanation point by point, answer a question they did not ask, or launch into your own background.";

                case QuestionType.CandidateQuestions:
                    if (PriorCandidateQuestionInvitations() > 0)
                        return "The candidate already asked a question and the interviewer answered it. " +
                               "Close naturally in 1-2 sentences: thank them and say that covers your questions. " +
                               "Do not ask another question and do not restart a technical discussion.";
                    return "Ask ONE concise, thoughtful question about the role, team, expectations, or current priorities. " +
                           "It should sound like a real candidate in conversation, not a multi-part consulting questionnaire. " +
                           "Do not answer your own question, list tools, or add a second question.";

                case QuestionType.InterviewClosing:
                    return "The interview is ending. Reply with 1-2 warm, natural sentences thanking them for their time. " +
                           "Do not recap your background, answer earlier questions, ask anything new, or add MORE TO SAY.";

                case QuestionType.MemoryRecall:
                    return "1-2 SHORT sentences ONLY. Answer exactly what was asked. DO NOT add your own background. Stop there.";

                case QuestionType.FollowUp when Regex.IsMatch(q, @"\bexample\b"):
                    // Round 45, live model: "Any example?" after a Redis answer made up the candidate's own work twice ("we
                    // store session tokens in Redis", "a list of recent transaction IDs"), the general rule notwithstanding.
                    return "One short spoken paragraph, 50 to 90 words. Give one concrete example of what was just said, as a general " +
                           "illustration (\"say an app needs...\", \"take a shopping cart...\"). Use the candidate's own work only when the " +
                           "verified facts state that exact use; never say \"in our\" or \"we\" about anything the facts do not state.";

                case QuestionType.FollowUp:
                    // 2026-11-30, live model: "Can you elaborate on that?" after a Kafka answer came back 138 words, two
                    // paragraphs, with the old text ("1-2 SHORT paragraphs. Add NEW detail only"): no length, and "new
                    // detail" invited new claims about the candidate's own work.
                    return "One short spoken paragraph, 50 to 90 words and never more. Go one level deeper on what was just said: " +
                           "the reason behind it, how it works underneath, or the trade-off, without repeating the earlier answer. " +
                           "Anything new about the candidate's own work must come from the verified facts: never a new setting, " +
                           "number, incident or result.";

                default:
                    // The formats below read English. A Hinglish question here was typed by its English (HinglishForType), and
                    // its format must be chosen the same way: "Current company kyun chhodna chahte ho?" never got the leaving
                    // format (round 55). Text with no Hinglish shape comes back as it was.
                    q = HinglishForType(question).ToLower();
                    // Round 117: "What would you use to cache API responses?" is a general question and told "we cached order status
                    // calls and cut the downstream service calls dramatically".
                    if (ChoiceForAUse.IsMatch(q)) return ChoiceForAUseFormat;
                    // Round 69, live model: "What is your dream job?" listed PostgreSQL, Redis and AWS; "What are you passionate
                    // about?" Java, Spring Boot, Kafka and EKS; "How do you measure success?" answered with latency and error rates.
                    if (PersonalOutlook.IsMatch(q))
                        return "One short spoken paragraph, 40 to 70 words, about the person: what they care about and why, drawn from the " +
                               "kind of work in the facts and said in their own words. Name no tools, languages, databases or services, and " +
                               "answer about the person, never about a system's metrics. " + PersonalMoreToSay;
                    // Round 61, live model: "What is your CSAT score?" said "My CSAT has consistently been above the target ...
                    // around [your number]", a claim the facts never make. The candidate's own figure is theirs to give.
                    if (PersonalMetric.IsMatch(q))
                        return "1-2 short sentences. This asks the candidate's own figure: give it only if the facts or live hints state it, " +
                               "otherwise say you track it closely and are happy to share the latest figure. Never write a placeholder in brackets. Never say it is above, below or on target, consistent or improving unless the " +
                               "facts say so. Then one plain line on how you work to keep it where it should be.";
                    // "Explain the architecture of your project" named AWS IAM, Parameter Store and shared DTOs for a resume
                    // with none of them; "walk me through your resume" invented an earlier job (live model, round 12).
                    // Round 30: "Why is there a gap in your resume?" got "I took some time off to ... handle family
                    // responsibilities" and "There isn't actually a gap", neither of them given.
                    if (CareerGapQuestion.IsMatch(q) &&
                        !Regex.IsMatch(resumeFacts ?? "", @"(?i)\b(?:gap|career break|sabbatical|time off|break from work|parental leave|maternity|caregiving)\b"))
                        return "1-2 short sentences. The reason for the gap is not in the facts, so never give one and never deny the gap: say " +
                               "briefly that you took some time away from work, giving no reason, not even learning or side projects. Never write a placeholder in brackets. " +
                               "Then one plain line " +
                               "that you are ready to get back to this work.";
                    // Round 29: "What are your hobbies?" got "hiking and photography ... home automation projects", none of it
                    // given. Hobbies are facts about the person.
                    if (HobbiesQuestion.IsMatch(q) &&
                        !Regex.IsMatch(resumeFacts ?? "", @"(?i)\b(?:hobbies|hobby|interests|activities|volunteer|sports?|music|reading|travel)\b"))
                        return "1-2 short sentences. The candidate's hobbies are not in the facts, so never name one: say \"Outside work, I " +
                               "make time to switch off and recharge\", naming no activity. Never write a placeholder in brackets.";
                    // Round 53, live model: "What feedback have you received from your manager?" quoted feedback nobody gave.
                    if (FeedbackReceivedQuestion.IsMatch(q))
                        return "1-2 short sentences. The feedback is not in the facts, so never quote any as given: start with \"The feedback " +
                               "I get, I act on quickly. I ask for it after each piece of work and change how I work the next time.\" Reply with " +
                               "exactly those two sentences and nothing more, quoting none: no \"they say\", \"they told me\", praise or " +
                               "criticism (live, 2026-12-10: 3 of 3 added \"my manager says my code is clear\" or similar). Call the manager \"my manager\" or \"they\", never \"he\" or \"she\". Never write a placeholder in brackets.";
                    // Round 53: "How would your manager describe you?" called the manager "he" in 5 of 6 live answers, and listed tools.
                    if (DescribeYouQuestion.IsMatch(q))
                        return "One short spoken paragraph, 40 to 70 words: two or three qualities with one plain reason each, drawn from the " +
                               "kind of work in the facts, and no tool names. Never quote anyone. Call them \"my manager\", \"my team\" or " +
                               "\"they\", never \"he\" or \"she\": nothing says who they are.";
                    // Round 52, live model, 9 answers: 7 wanted to move "beyond payments and orders" into "new domains" for a
                    // payments engineer, 2 said "I've mastered payments".
                    if (LeavingQuestion.IsMatch(q))
                        return "1-2 short spoken sentences, 30 to 60 words: a positive, forward-looking reason, such as more ownership, " +
                               "bigger problems or room to grow, that this role offers. Use a reason the facts give if they give one. " +
                               "Never criticise the current employer or team, never claim to have mastered anything, and never say you " +
                               "want to leave your own field or domain or move to new domains: say you want to go further in it. Name no tools. " +
                               PersonalMoreToSay;
                    // Round 50, live model, 9 career goal answers: most named 3 or 4 tools ("Java, Spring Boot, Kafka and
                    // Redis"), 5 said "high-throughput", and 2 said "our services" about the current employer.
                    if (CareerGoalsQuestion.IsMatch(q))
                        return "One short spoken paragraph, 50 to 80 words, about the kind of work and responsibility you want to grow into " +
                               "and how this role fits that path. Talk about the work and the responsibility, not the stack: name at most one tool " +
                               "or technology, and only if it is the point (a goal answer that lists Java, Spring Boot, AWS and a database " +
                               "sounds read out). No buzzwords such as high-throughput or at scale. Never say \"our\" or \"we\" about your " +
                               "current employer: this is about where you go next. " + PersonalMoreToSay;
                    // Round 94, live model: with the own-work format below, "How do you deploy your services?" still said kubectl and
                    // AWS Parameter Store, "How do you test your code?" JUnit and Testcontainers, "How do you monitor ...?"
                    // CloudWatch and OpenTelemetry, 5 of 8 naming a tool the facts never give. A step by step format with round 88's
                    // [your tool] gap was worse: four gaps in one answer, and steps made up to fill it ("store the version in Redis").
                    // Said as the approach, with tools described by what they do, 8 of 8 read like an engineer talking.
                    if (OwnPracticeQuestion.IsMatch(HinglishForType(question)))
                        return "One short spoken paragraph, 50 to 80 words: the approach you take in your own work and why, in plain words, " +
                               "the way you would tell a colleague. Name only tools the verified facts name, and describe anything else by " +
                               "what it does, never by a product or library name. Never add a step, store or setting to fill the answer, and " +
                               "never tell an incident, a change or a result as having happened.";
                    if (IsOwnWorkQuestion(question))
                        return "1-2 short spoken paragraphs, 60 to 100 words, about the candidate's own project or role, told from " +
                               "the verified facts only. Name only the tools, services and kinds of work the facts name: no other " +
                               "tool, cloud service, protocol, library or earlier job. Where the facts are silent, stay general " +
                               "rather than filling it in; where the facts give no figure, say it without one.";
                    return "This is a general question, use your judgment. Read what the interviewer is ACTUALLY " +
                           "asking and answer it directly, the way a sharp human would. Match length to the question: " +
                           "a quick or factual one gets 1-2 sentences; a deep or open one gets 1-2 short paragraphs with real substance. " +
                           "Most answers should take 15-35 seconds aloud. Use one relevant example rather than listing every related tool or role. " +
                           "Stay specific and human, don't pad with filler.";
            }
        }

        // =====================================================================
        // BUILD MESSAGES — called from MainWindow on every AI request
        // =====================================================================

        public static List<object> BuildMessages(
            string resumeFacts, string currentQuestion, bool lowLatency = false)
        {
            resumeFacts = Truncate(resumeFacts, 12_000);
            currentQuestion = TruncateKeepingEnd(currentQuestion, MaxHistoryQuestionChars);
            var messages    = new List<object>();
            var qType       = DetectType(currentQuestion);
            bool drillDown  = IsDrillDown(currentQuestion);
            bool hasHistory = History.Count > 0;

            // 1. System prompt
            messages.Add(new
            {
                role = "system",
                // The compact prompt, in both modes.
                //
                // Two prompts existed because someone measured the big one and
                // built a lean one for Auto, then left Manual on the original.
                // Manual is the default, and it is no less live: somebody is
                // still sitting in an interview waiting to speak. It was sending
                // 10,191 characters of rules where Auto sends 2,138, before the
                // resume, the history and the question are added.
                //
                // Prompt size buys latency directly. Measured against this
                // account: 0.25s to the first word at 400 bytes, 0.50s at 6.4KB.
                // Manual was paying that on every question, for rules the lean
                // prompt covers in a fifth of the words.
                content = BuildRealtimeSystemPrompt(resumeFacts)
            });

            // 2. Full conversation history as alternating messages
            //    The LLM literally sees the transcript — what it said in every prior turn.
            // Both modes are live interviews. Manual was resending twelve turns
            // of conversation on every question while Auto sent four, and the
            // whole lot is re-uploaded and re-read before a single word comes back.
            int promptHistoryTurns = 4;
            foreach (var (q, a) in History.TakeLast(promptHistoryTurns))
            {
                messages.Add(new { role = "user",      content = q });
                messages.Add(new { role = "assistant", content = a });
            }

            // 3. Build the new user message
            // Order: lock block first -> format reminder -> context note -> history hint -> question
            // Format reminder goes BEFORE the question so the model commits to length FIRST.

            string lockBlock      = BuildLockedConstraintBlock(currentQuestion);
            // The candidate's own stories that fit this question (StoryBank). They count as verified facts, so the
            // format rules that check "is this in the facts" see them too.
            string storyBlock     = BuildStoryBlock(qType, currentQuestion, out string storyFacts);
            string formatReminder = BuildFormatReminder(qType, currentQuestion, drillDown,
                                        storyFacts.Length > 0 ? resumeFacts + "\n" + storyFacts : resumeFacts);
            // A behavioural answer told from a story: its usual three paragraphs were filled, measured against the live
            // model, with steps and findings the story never had. The story's own facts set the shape instead.
            if (storyFacts.Length > 0 && qType is QuestionType.Behavioral or QuestionType.Situational or QuestionType.Weakness)
                formatReminder = "1-2 SHORT spoken paragraphs, about 25-40 seconds, told only from the story below: " +
                                 "the situation in a sentence, what YOU did, and how it ended. NOT textbook STAR.";
            string contextNote    = BuildContextNote();

            string historyHint = "";
            // Restated for one turn only. The turns above already carry the
            // conversation; this block repeated the most recent one again.
            if (hasHistory)
            {
                historyHint =
                    "CHECK BEFORE ANSWERING:\n" +
                    // Owner's real interview, 2026-12-14: "What do you currently do?" after the intro came back as the intro again,
                    // the same points in the same order, because this line said "reuse that answer". Heard as a script.
                    "  - Overlaps an earlier answer? -> keep the facts consistent but never repeat it: no sentence\n" +
                    "    and no run of points from it again. Answer only what this question adds, in fresh\n" +
                    "    words, in 2 or 3 sentences.\n" +
                    "  - Drill-down on last answer? -> MICRO: pull exact fact, 1-2 sentences.\n" +
                    "  - Brand new topic? -> use format reminder above.\n" +
                    "  - Never open by referring back. \"As I mentioned\", \"like I said\" and\n" +
                    "    \"as I touched on\" are true only if that exact topic appears above.\n" +
                    "    The last turn is shown to you as context, not as something you said\n" +
                    "    about this question. Claiming to have covered something you did not\n" +
                    "    is heard as evasion by the one person who knows what was said.\n\n";
            }

            bool includeMoreToSay = qType is QuestionType.Intro or QuestionType.Technical or
                QuestionType.Behavioral or QuestionType.Weakness or QuestionType.WhyRole or
                QuestionType.Situational or QuestionType.General;
            // Owner, 2026-12-14: "I don't want repeat answers all time for same question." Live model, the same question a
            // second time with the first answer above: "Tell me about yourself" came back with the same first sentence and the
            // same points in the same order, and neither the history rule nor a note beside it stopped that: the model follows
            // the format line. So a question asked again gets its own format line. A long answer's usual length and backup
            // points give way to it; a short fact answer (work status, pay, notice) keeps its own rules after it.
            if (hasHistory && IsAskedAgain(currentQuestion))
            {
                formatReminder = includeMoreToSay ? AskedAgainFormat : AskedAgainFactFormat + " " + formatReminder;
                includeMoreToSay = false;
            }
            string depthInstruction = includeMoreToSay
                ? "Then add a blank line, the words MORE TO SAY on their own line, and 2 or 3 backup sentences the candidate can read out word for word if pushed, each a full spoken sentence and never a topic label, each beginning with the bullet character and a space. That section is the only place bullets belong.\n"
                : "Do not add a MORE TO SAY section for this conversational or short-answer turn.\n";

            string userMsg =
                lockBlock +
                // Stated here as well as in the system prompt. This sits directly
                // above the question, which is where the model is actually
                // looking, and the per-type reminders it follows most closely
                // said nothing about the second part.
                "FORMAT (read BEFORE answering): " + formatReminder + "\n" +
                depthInstruction +
                // "the checkout page loads under a second", "processed messages in under a second": the only invented
                // figures in 296 live answers on 2026-11-30, both a timing in words, which the model did not count as a metric.
                "Nothing in either part may be invented: no employer, percentage, " +
                "metric, timing or speed (\"under a second\" too), team size, salary or project name that is not in the " +
                "verified facts. Where a figure belongs and none is known, say the sentence " +
                "without a number rather than choosing one, and never write a placeholder in brackets. " +
                // 2026-11-30, live model, follow-ups after a Kafka answer: "How big was the team?" got "I don't have a
                // specific number for the team size", which no candidate says about their own team; "give me an example"
                // got "I designed the Kafka topic" and "I added logic to compute the partition", for a resume that says
                // neither. The candidate knows their own facts; only the model does not.
                "Never say you do not know or do not have a detail about the candidate's own work: they know it, so " +
                "say it without the detail, \"my team\". " +
                // Round 13: "Highest qualification?" got "a bachelor's degree in a technical field" for a resume with no
                // education, and "Your current company name?" got "an e-commerce company", which sounds like dodging.
                "The same for names and dates the facts do not give: a degree, college, employer, city or year is written " +
                "as \"my degree\", \"my college\", \"my current company\", \"my city\", or left out, never guessed and never a placeholder in brackets; " +
                "asked for that very detail, say it is on your resume and you are happy to go through it. " +
                "For a choice or design the facts do not credit to " +
                "the candidate, say \"we\", never \"I designed\", \"I chose\" or \"I built\". " +
                // A real answer about distributed training named Horovod, "NCCL 2.14"
                // and "four to sixteen GPUs" at an employer whose resume lists none of
                // them. An interviewer who asks one follow-up on a tool the candidate
                // never used ends the interview.
                "Never say the candidate used a tool, library, version or cluster size " +
                "that is not named in the verified facts; describe the approach instead. " +
                // 2026-12-10, live model, a sample resume that says only WHAT was done: "How did you fix the memory leak?"
                // got a collection that was never cleared, a bounded cache and an eviction policy in every run; "Have you
                // mentored anyone?" got alerts the candidate set up for the juniors. The rule above names things (tools,
                // numbers); it said nothing about how and why, which is what the model was filling in.
                "The same for how and why in the candidate's own work: a fact says what was done, so never add how it " +
                "was done, what caused it, what was found, what was changed, what anyone said or what it led to, unless " +
                "the facts say it. When asked how, tell the steps the facts name in plain spoken words and the result " +
                "they give, then stop: a short true answer beats a full invented one, and the candidate adds the rest " +
                "themselves.\n\n" +
                contextNote +
                BuildScreenContextNote() +
                storyBlock +
                historyHint +
                OwnWorkCheck +
                "QUESTION: " + currentQuestion;

            messages.Add(new { role = "user", content = userMsg });
            return messages;
        }

        /// <summary>
        /// The last thing the model reads before the question, where it is looking. Measured 2026-12-10 on the live model:
        /// the rules higher up alone still let a resume line that says only what was done grow a cause, a reason and a
        /// result ("I thought it would cause contention", "stayed smooth even when traffic spiked"). With this line the
        /// memory leak fix and the mentoring answers stayed inside the facts in every run, and knowledge questions ("How
        /// do Kafka consumer groups work?") were answered as fully as before, which is what the last sentence is for.
        /// </summary>
        internal const string OwnWorkCheck =
            "CHECK BEFORE ANSWERING: when you talk about your own past work, every step, person, reason, cause, finding, " +
            "difficulty and result must be written in the facts above, so the answer is as long as those facts and no longer. " +
            "Where the facts do not give the reason for your view, your view is the reason: say you thought your way was the " +
            "better one, never why. Where they do not say what was hard, the size of the work in the facts shows it: name no " +
            "obstacle, risk, rollback, downtime or trade-off. Tie it to a project only if the facts do. No \"dramatically\", " +
            "no \"smoothly\", no \"without major incidents\". General knowledge, such as how a tool works, you explain freely.\n\n";

        /// <summary>
        /// The one or two stories from the candidate's story bank that fit this question, ready to sit above it. Empty for
        /// questions a story cannot help (logistics, salary, coding, small talk) and when nothing fits well enough.
        /// </summary>
        /// <summary>The words a story search should use: the English question a Hinglish one asks, its story words in English.</summary>
        internal static string StoryQuery(string question)
        {
            string q = question ?? "";
            if (!HinglishMarker.IsMatch(q)) return q;
            string english = HinglishForType(q);
            foreach (var (hindi, word) in HinglishStoryWords)
                english = Regex.Replace(english, $@"\b{hindi}\b", word, RegexOptions.IgnoreCase);
            return english;
        }

        private static readonly (string Hindi, string English)[] HinglishStoryWords =
        {
            ("sabse (?:badi|bada|bade)", "biggest"), ("sabse (?:mushkil|kathin)", "hardest"), ("galti(?:yan|yaan)?", "mistake"),
            ("bhool", "mistake"), ("mushkil", "difficult"), ("kathin", "difficult"), ("chunauti", "challenge"),
            ("jhag(?:da|ra)", "conflict"), ("bah(?:as|es)", "argument"), ("behes", "argument"), ("naakami|asafalta|nakami", "failure"),
            ("kamyabi|safalta|uplabdhi", "achievement"), ("(?:seekha|sikha)", "learned"), ("sikhaya", "mentored"), ("madad", "help"),
            ("dabav|dabaav", "pressure"), ("faisla", "decision"), ("naya", "new"),
        };

        internal static string BuildStoryBlock(QuestionType qType, string question, out string storyFacts)
        {
            storyFacts = "";
            if (qType is not (QuestionType.Behavioral or QuestionType.Situational or QuestionType.Intro or
                              QuestionType.WhyRole or QuestionType.Weakness or QuestionType.Technical or
                              QuestionType.General or QuestionType.FollowUp))
                return "";
            IReadOnlyList<StoryHit> hits;
            try
            {
                // A Hinglish request is searched as the English question it asks (round 47): with its Hindi words, 3 of 4
                // found no story, and the answer was invented while the candidate's own story sat unused.
                string query = StoryQuery(question);
                hits = StoryBank.Search(query);
                if (hits.Count == 0 && query != question) hits = StoryBank.Search(question);
            }
            catch { return ""; }
            if (hits.Count == 0) return "";

            var block = new System.Text.StringBuilder(
                "YOUR OWN STORIES (written by the candidate about their real work; verified facts, as good as the resume):\n");
            var facts = new System.Text.StringBuilder();
            int budget = StoryBank.MaxPromptChars;
            foreach (var hit in hits)
            {
                if (budget <= 80) break;
                string text = hit.Story.Text.Replace("\r", "").Trim();
                if (text.Length > budget) text = text[..budget].TrimEnd() + "...";
                budget -= text.Length;
                string title = string.IsNullOrWhiteSpace(hit.Story.Title) ? "" : hit.Story.Title.Trim() + ": ";
                block.Append("- ").Append(title).Append(text).Append('\n');
                facts.Append(title).Append(text).Append('\n');
            }
            // Measured against the live answer model (2026-11-29): told only to add no details, it still supplied a cause the
            // story never gave ("the script assumed existing data..."), a test result it never reported and a second
            // consumer where the story had two. Naming the kinds of gap-filling it reaches for is what stops it.
            // Second round: the length asked for by the format (three paragraphs for a behavioural question) is what the
            // model was filling with invented steps when the story was shorter. A story sets the length.
            block.Append("Use a story above only if it truly answers this question. Tell it in the first person, in your own " +
                         "spoken words. Every fact you state must be in the story or the verified facts: where the story is " +
                         "silent, do not supply a cause, a finding, a fix, a code change, a reason, a test, a tool, a number, " +
                         "a team detail, what anyone said or an outcome. The story sets " +
                         "the length: a shorter answer than the format asks for is right when the story is short. Under MORE " +
                         "TO SAY, name topics you could expand on, never new events or results. Never mention notes or stories.\n\n");
            storyFacts = facts.ToString();
            return block.ToString();
        }

        // =====================================================================
        // SHARED CONTEXT HELPERS
        // =====================================================================

        private static string Truncate(string value, int maxChars) =>
            value.Length <= maxChars ? value : value[..maxChars] + "\n[truncated]";

        /// <summary>
        /// A question over the cap keeps its end. An interviewer who reads out a long brief asks the actual question
        /// last ("...so design the backend for that"), and when no piece of it looks like a question the whole run
        /// reaches here. Cutting the end sent the brief and dropped the question (bug round 47).
        /// </summary>
        internal static string TruncateKeepingEnd(string value, int maxChars)
        {
            if (value.Length <= maxChars) return value;
            int start = value.Length - maxChars;
            // Start on a word, so the first thing the model reads is not half of one.
            int space = value.IndexOf(' ', start);
            if (space >= 0 && space < start + 40) start = space + 1;
            return "[earlier part cut]\n" + value[start..];
        }

        /// <summary>
        /// What the last Screen Analyze read, for questions that refer to it.
        ///
        /// The screen analysis was captured into ScreenAnalyzer.LastScreenContext
        /// and then read by nothing at all, which meant that asking "what site is
        /// this?" straight after analysing a screen produced "I don't have the
        /// ability to view your screen directly." The model was right: nobody had
        /// told it. The analysis it had just written was sitting one field away.
        ///
        /// Only recent captures count. Half an hour later the screen has moved on
        /// and stale context is worse than none.
        /// </summary>
        private const int MaxScreenContextChars = 3_200;

        /// <summary>
        /// The last screen answer, fitted to the room a follow-up has for it, keeping the SCREEN NOTES whole.
        ///
        /// The notes are always the last section and are the part written for follow-ups (menus, tabs, what else is on
        /// screen). A plain cut at 2,000 characters kept the head and dropped the tail, so any answer with code in it lost
        /// its notes entirely, and "what are the options at the top?" was answered from the code. Now the notes go in first,
        /// and the answer above them fills what is left.
        /// </summary>
        internal static string FitScreenContext(string screen, int maxChars)
        {
            if (string.IsNullOrEmpty(screen) || screen.Length <= maxChars) return screen ?? "";
            int at = screen.LastIndexOf("SCREEN NOTES", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return Truncate(screen, maxChars);

            string notes = screen[at..].Trim();
            if (notes.Length > maxChars / 2) notes = Truncate(notes, maxChars / 2);
            string answer = screen[..at].TrimEnd();
            int room = Math.Max(0, maxChars - notes.Length - 2);
            if (answer.Length > room) answer = Truncate(answer, room);
            return answer + "\n\n" + notes;
        }

        private static string BuildScreenContextNote()
        {
            string screen = ScreenAnalyzer.LastScreenContext;
            if (string.IsNullOrWhiteSpace(screen)) return "";
            TimeSpan age = DateTime.UtcNow - ScreenAnalyzer.LastScreenContextUtc;
            if (age > TimeSpan.FromMinutes(10)) return "";
            string when = age < TimeSpan.FromMinutes(1) ? "moments ago"
                        : age < TimeSpan.FromMinutes(2) ? "a minute ago"
                        : $"{(int)age.TotalMinutes} minutes ago";

            return $"ON THE CANDIDATE'S SCREEN (you looked at it {when}):\n" +
                   FitScreenContext(screen, MaxScreenContextChars) + "\n\n" +
                   "Use this when the question is about what is on screen. Never say you " +
                   "cannot see the screen: you can, and this is what was there.\n" +
                   "Answer the part of the screen they asked about. A question about " +
                   "menus, tabs or buttons is not a question about whatever the " +
                   "analysis happened to focus on, so do not repeat that instead. If " +
                   "the notes above do not cover what they are asking, say which part " +
                   "you cannot make out and offer to look again.\n\n";
        }

        // =====================================================================
        // TOPIC TRACKING
        // =====================================================================

        private static void TrackCoveredContent(string text)
        {
            string lower = text.ToLower();

            string[] topics = {
                "kubernetes", "kafka", "terraform", "gitops", "prometheus", "grafana",
                "opentelemetry", "docker", "spring boot", "microservices", "aws",
                "api", "rest", "database", "sql", "nosql", "mongodb", "postgres",
                "ci/cd", "jenkins", "github actions", "iam", "security", "secrets",
                "agile", "scrum", "leadership", "communication", "conflict",
                "performance", "testing", "deployment", "observability", "streaming",
                "lakehouse", "iceberg", "spark", "trino", "service mesh", "eks",
                "linux", "bash", "python", "java", "node", "react",
                "s3", "ec2", "lambda", "api gateway", "ecs", "fargate", "vpc"
            };
            foreach (var t in topics)
                if (lower.Contains(t)) CoveredTopics.Add(t);

            string[] entities = {
                "renasant", "wipro", "replysis", "roosevelt",
                "freight pipeline", "observability engine",
                "real-time pipeline", "distributed monitoring"
            };
            foreach (var e in entities)
                if (lower.Contains(e)) MentionedExamples.Add(e);
        }
    }
}
