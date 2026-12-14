using System.IO;
using System.Text.Json;
using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// The story bank (hybrid search over the candidate's own stories, 2026-11-29). The meaning model must read text exactly
/// as its reference tokenizer does, or every score drifts silently; the search must pick the right story for questions
/// worded differently from it, and give nothing for questions no story answers.
/// </summary>
internal static class StoryBankTests
{
    private const string sampleResume = @"Ravi Kumar
Backend Engineer
Experience
Senior Software Engineer, ShopFast Payments
2021 - Present
• Rebuilt the refund service in Spring Boot and Kafka so refunds no longer blocked checkout during
  peak sales; cut refund failures to [your number] a day.
• Led a migration of 12 services from EC2 to EKS with a small team, writing the Helm charts and the rollout plan.
• Disagreed with the platform team about sharing one database; proposed separate schemas and won agreement after a load test.
Software Engineer, CartWise
2018 - 2021
• Fixed a memory leak in the order API that crashed pods every night, found with heap dumps and a load test.
• Mentored two junior engineers through their first on-call rotations.
Skills
Java, Spring Boot, Kafka, PostgreSQL, AWS";

    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label, string detail = "")
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}{(ok || detail.Length == 0 ? "" : "  -> " + detail)}");
            if (!ok) failed++;
        }

        // ── The model reads text exactly like the reference (HF tokenizers + numpy, see the golden file) ───────────────
        var embedder = StoryEmbedder.Default;
        Check(embedder != null, "the meaning model ships with the app and loads");
        string? golden = FindUp("tests/CleanerTests/storybank-golden.json");
        Check(golden != null, "golden vectors found");
        if (embedder != null && golden != null)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(golden));
            foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
            {
                string text = c.GetProperty("text").GetString() ?? "";
                var want = c.GetProperty("ids").EnumerateArray().Select(x => x.GetInt32()).ToList();
                var got = embedder.TokenIds(text);
                Check(got.SequenceEqual(want), $"word pieces match the reference: \"{Short(text)}\"",
                      $"got [{string.Join(",", got.Take(12))}] want [{string.Join(",", want.Take(12))}]");
                var wantVec = c.GetProperty("embedding").EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
                var gotVec = embedder.Embed(text);
                float cos = want.Count == 0 ? (gotVec.All(v => v == 0) ? 1f : 0f) : StoryEmbedder.Cosine(gotVec, wantVec);
                Check(cos > 0.9999f, $"vector matches the reference ({cos:F6}): \"{Short(text)}\"");
            }
        }

        // ── The search picks the story that answers the question ───────────────────────────────────────────────────
        var stories = new[]
        {
            new Story("conflict", "Disagreement on the payments team", "A senior engineer wanted to rewrite the retry logic; I thought it was too risky before the holiday freeze. We wrote down both options, ran a load test, and agreed to ship a smaller fix first. The rewrite went out in January with no incidents.", DateTime.UtcNow),
            new Story("kafka", "Kafka consumer lag", "Lag grew to two hours in the order service during a sale. I found one partition was hot because of a bad key, changed the partition key to the order id, added two consumers and an alert on lag. Lag stayed under one minute after that.", DateTime.UtcNow),
            new Story("failure", "A failed release", "I pushed a database migration without a rollback plan and the checkout page was down for 25 minutes. I owned it in the postmortem, wrote a migration checklist and we added a dry run step to the pipeline.", DateTime.UtcNow),
            new Story("leadership", "Moving to Kubernetes", "Led three engineers to move 40 services to Kubernetes on EKS over six months. I planned the order, paired with each person on the first service and set up shared Helm charts. Costs fell by about 30 percent.", DateTime.UtcNow),
            new Story("learning", "Learning Go fast", "Learned Go in two weeks to fix a performance problem in our API gateway. Read the tour, rewrote the hot path, and cut p99 latency from 900 ms to 120 ms.", DateTime.UtcNow),
        };
        var index = StoryIndex.Build(stories, embedder);
        var cases = new (string Q, string? Want)[]
        {
            ("Tell me about a time you disagreed with a colleague.", "conflict"),
            ("How do you handle conflict in a team?", "conflict"),
            ("Have you dealt with consumer lag or backpressure in a streaming system?", "kafka"),
            ("Tell me about a production incident you caused.", "failure"),
            ("What is your biggest mistake?", "failure"),
            ("Have you ever led a project or mentored people?", "leadership"),
            ("Tell me about a migration you did to the cloud.", "leadership"),
            ("How do you learn a new technology quickly?", "learning"),
            ("What is polymorphism in Java?", null),
            ("Where do you see yourself in five years?", null),
            ("What is your expected salary?", null),
            ("Explain the difference between a process and a thread.", null),
            ("Walk me through how you handled a tight deadline.", null),
            ("Tell me about your experience with Kafka.", "kafka"),
            ("Describe a time you improved the performance of a system.", "learning"),
            ("Have you ever had to roll back a deployment?", "failure"),
            ("How do you work with a difficult stakeholder?", "conflict"),
            ("Tell me about yourself.", null),
        };
        foreach (var (q, want) in cases)
        {
            var hits = index.Search(q);
            string got = hits.Count == 0 ? "nothing" : $"{hits[0].Story.Id} ({hits[0].Score:F2})";
            Check(want == null ? hits.Count == 0 : hits.Count > 0 && hits[0].Story.Id == want,
                  $"\"{Short(q)}\" -> {want ?? "nothing"}", "got " + got);
        }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 100; i++) index.Search("Tell me about a time you disagreed with a colleague.");
        Check(timer.Elapsed.TotalMilliseconds / 100 < 5, $"a search takes {timer.Elapsed.TotalMilliseconds / 100:F2} ms, nothing a person could feel");

        // ── Into the prompt, only where a story can help, and the same bytes every time ─────────────────────────────
        string file = Path.Combine(Path.GetTempPath(), $"replysis-stories-{Guid.NewGuid():N}.json");
        try
        {
            StoryBank.UseForTests(stories, file);
            string block = PromptBuilder.BuildStoryBlock(PromptBuilder.DetectType("Tell me about a time you disagreed with a colleague."),
                "Tell me about a time you disagreed with a colleague.", out string facts);
            Check(block.Contains("holiday freeze") && facts.Contains("holiday freeze"), "a behavioural question carries the matching story");
            Check(!block.Contains("Kafka"), "and not an unrelated one");
            // Round 47 (overnight): a Hinglish story request searched with its Hindi words.
            foreach (var (hq, want) in new[] { ("Koi conflict situation batao jo aapne handle kiya.", "holiday freeze"),
                                               ("Sahi hai. Ek time batao jab aapne colleague se disagree kiya.", "holiday freeze"),
                                               ("Apni sabse badi galti ke baare mein batao.", "checkout page was down"),
                                               ("Kafka mein consumer lag ka koi experience batao.", "Lag grew to two hours") })
            {
                string hb = PromptBuilder.BuildStoryBlock(PromptBuilder.DetectType(hq), hq, out _);
                Check(hb.Contains(want), $"a Hinglish story request finds the same story: \"{Short(hq)}\"", hb.Length == 0 ? "no story" : Short(hb[90..]));
            }
            Check(PromptBuilder.BuildStoryBlock(PromptBuilder.DetectType("Java mein polymorphism kya hai?"), "Java mein polymorphism kya hai?", out _).Length == 0,
                "a Hinglish definition question still carries no story");
            string none = PromptBuilder.BuildStoryBlock(PromptBuilder.DetectType("What is your expected salary?"), "What is your expected salary?", out _);
            Check(none.Length == 0, "a salary question carries no story");
            string m1 = JsonSerializer.Serialize(PromptBuilder.BuildMessages("Backend engineer.", "What is your biggest mistake?", true));
            string m2 = JsonSerializer.Serialize(PromptBuilder.BuildMessages("Backend engineer.", "What is your biggest mistake?", true));
            Check(m1 == m2 && m1.Contains("checkout page was down"), "the prompt with a story is built the same way twice (an early request can be matched)");
            // For a live check against the answer model: REPLYSIS_DUMP_STORY_PROMPTS=<folder> writes real prompts there.
            string? dump = Environment.GetEnvironmentVariable("REPLYSIS_DUMP_STORY_PROMPTS");
            if (!string.IsNullOrWhiteSpace(dump))
            {
                Directory.CreateDirectory(dump);
                string resume = "Backend engineer, 5 years. Java 17, Spring Boot, Kafka, PostgreSQL, AWS (EKS). Payments and orders at an e-commerce company.";
                int n = 0;
                foreach (string q in new[] { "What is your biggest mistake?", "Tell me about a time you disagreed with a colleague.",
                                             "Tell me about your experience with Kafka.", "What is polymorphism in Java?" })
                    File.WriteAllText(Path.Combine(dump, $"prompt{++n}.json"),
                        JsonSerializer.Serialize(new { question = q, messages = PromptBuilder.BuildMessages(resume, q, true) }));
            }

            StoryBank.Save(stories.Take(2));
            Check(File.Exists(file) && File.ReadAllText(file).StartsWith("dpapi:"), "stories are saved encrypted");
            StoryBank.UseForTests(Array.Empty<Story>(), file);
            StoryBank.LoadAsync().Wait();
            Check(StoryBank.Stories.Count == 2 && StoryBank.Stories[0].Text.Contains("holiday freeze"), "and read back");
        }
        finally
        {
            StoryBank.UseForTests(Array.Empty<Story>(), null);
            try { File.Delete(file); } catch { }
        }

        // Exploration aid: REPLYSIS_DUMP_TYPE_EXPECT="question=>Type|question=>Type" prints only the ones classed otherwise.
        string? expectList = Environment.GetEnvironmentVariable("REPLYSIS_DUMP_TYPE_EXPECT");
        if (!string.IsNullOrWhiteSpace(expectList))
        {
            int wrong = 0, total = 0;
            foreach (string pair in expectList.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                int arrow = pair.LastIndexOf("=>", StringComparison.Ordinal);
                if (arrow <= 0) continue;
                string q = pair[..arrow].Trim(), want = pair[(arrow + 2)..].Trim();
                PromptBuilder.ClearHistory();
                string got = PromptBuilder.DetectType(PromptBuilder.NormalizeInterviewerQuestion(q)).ToString();
                total++;
                if (!want.Split('/').Contains(got)) { wrong++; Console.WriteLine($"TYPE  {q,-60} want {want,-22} got {got}"); }
            }
            Console.WriteLine($"TYPE  {wrong} of {total} classed otherwise");
        }

        // Exploration aid: REPLYSIS_DUMP_AUTO_QUESTIONS="a|b" prints how Auto mode judges each phrasing as heard.
        string? autoList = Environment.GetEnvironmentVariable("REPLYSIS_DUMP_AUTO_QUESTIONS");
        if (!string.IsNullOrWhiteSpace(autoList))
            foreach (string raw in autoList.Split('|'))
                Console.WriteLine($"AUTO  {raw,-55} complete={AutoTurnRules.IsLikelyCompleteQuestion(raw)} reason='{AutoTurnRules.IncompleteQuestionReason(raw)}' " +
                                  $"opens={PromptBuilder.StartsLikeAQuestion(raw)} toCandidate={AutoTurnRules.IsQuestionToTheCandidate(raw)} type={PromptBuilder.DetectType(raw)} " +
                                  $"local={(PromptBuilder.IsGreeting(raw) || PromptBuilder.IsSmallTalk(raw) || PromptBuilder.TryGetClosingResponse(raw, out _))} end={PromptBuilder.IsInterviewEndStatement(raw)}");

        // Exploration aid: REPLYSIS_DUMP_NORMALIZE=1 prints how real phrasings are cleaned before they are sent.
        if (Environment.GetEnvironmentVariable("REPLYSIS_DUMP_NORMALIZE") == "1")
        {
            // REPLYSIS_DUMP_NORMALIZE_QUESTIONS="a|b|c" checks these phrasings instead of the built-in list.
            string? ownList = Environment.GetEnvironmentVariable("REPLYSIS_DUMP_NORMALIZE_QUESTIONS");
            foreach (string raw in !string.IsNullOrWhiteSpace(ownList) ? ownList.Split('|') : new[] {
                "So, um, what is Kafka?", "Okay so tell me about yourself.", "Uh what's the difference between REST and GraphQL?",
                "Right. Next question. How do you scale a database?", "Well, why should we hire you?",
                "Now, can you explain closures in JavaScript?", "And, uh, what about Docker?", "Alright alright, so what's your notice period?",
                "I see. What is polymorphism?", "Got it, thanks. So how would you design Twitter?", "Hmm, so what's your expected CTC?",
                "Yeah so basically what is a microservice?", "Next one is, what is a deadlock?",
                "My next question is about Kafka. How does it guarantee ordering?", "Let me ask you this: what is CAP theorem?",
                "So so so what is Java", "Okay so I Why do you want to join?", "I. What is Java?", "Um, uh, so, like, what is Redis?",
                "OK. So. What's a closure?", "Sure. Can you walk me through your last project?", "Right, right. What is a race condition?",
                "Moving on, what are your strengths?", "Okay, perfect. Thank you. Next, what is dependency injection?",
                "So what is the, uh, the JVM?", "What's what's the time complexity of quicksort?", "Uh-huh. And how about Python?",
                "Well I mean what is Kubernetes", "So my question is what is Spring Boot?", "Next question please explain REST." })
                Console.WriteLine($"NORM  {raw,-70} => {PromptBuilder.NormalizeInterviewerQuestion(raw)}   [term: {PromptBuilder.DefinitionTerm(PromptBuilder.NormalizeInterviewerQuestion(raw))}] [{PromptBuilder.DetectType(PromptBuilder.NormalizeInterviewerQuestion(raw))}]");
        }

        // For a live style check (no stories): REPLYSIS_DUMP_STYLE_PROMPTS=<folder> writes the speed test's questions.
        string? styleDump = Environment.GetEnvironmentVariable("REPLYSIS_DUMP_STYLE_PROMPTS");
        if (!string.IsNullOrWhiteSpace(styleDump))
        {
            Directory.CreateDirectory(styleDump);
            // REPLYSIS_DUMP_STYLE_RESUME=with|without: the sample resume as facts, with or without its lines searchable as stories.
            string resumeMode = Environment.GetEnvironmentVariable("REPLYSIS_DUMP_STYLE_RESUME") ?? "";
            // REPLYSIS_DUMP_STYLE_FACTS=<text>: a different candidate, to see whether answers fit the person.
            string customFacts = Environment.GetEnvironmentVariable("REPLYSIS_DUMP_STYLE_FACTS") ?? "";
            string resume = customFacts.Length > 0 ? customFacts : resumeMode.Length > 0 ? ResumeParser.ExtractFacts(sampleResume)
                : "Backend engineer, 5 years. Java 17, Spring Boot, Kafka, PostgreSQL, Redis, AWS (EKS). Payments and orders microservices at an e-commerce company.";
            StoryBank.SetResume(resumeMode == "with" ? sampleResume : "");
            // REPLYSIS_DUMP_STYLE_NOTICE=<text>: as if the candidate filled in a notice period in Settings.
            string notice = Environment.GetEnvironmentVariable("REPLYSIS_DUMP_STYLE_NOTICE") ?? "";
            string noticeBefore = PromptBuilder.NoticePeriod;
            if (notice.Length > 0) PromptBuilder.NoticePeriod = notice;
            // REPLYSIS_DUMP_STYLE_PREFS="PayExpectation=12 LPA;OffersInHand=...": as if filled in on the setup panel.
            var prefsBefore = (PromptBuilder.WorkType, PromptBuilder.WorkAuth, PromptBuilder.Availability, PromptBuilder.WorkLocation,
                               PromptBuilder.PayExpectation, PromptBuilder.OffersInHand);
            foreach (string pair in (Environment.GetEnvironmentVariable("REPLYSIS_DUMP_STYLE_PREFS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                string key = pair[..eq].Trim(), value = pair[(eq + 1)..].Trim();
                switch (key)
                {
                    case "WorkType": PromptBuilder.WorkType = value; break;
                    case "WorkAuth": PromptBuilder.WorkAuth = value; break;
                    case "Availability": PromptBuilder.Availability = value; break;
                    case "WorkLocation": PromptBuilder.WorkLocation = value; break;
                    case "PayExpectation": PromptBuilder.PayExpectation = value; break;
                    case "OffersInHand": PromptBuilder.OffersInHand = value; break;
                }
            }
            // REPLYSIS_DUMP_STYLE_JOB="company|job description": as if typed on the setup panel (owner's interview, 2026-12-14).
            var contextBefore = (PromptBuilder.LiveHints, PromptBuilder.CompanyName, PromptBuilder.JobDesc);
            string job = Environment.GetEnvironmentVariable("REPLYSIS_DUMP_STYLE_JOB") ?? "";
            if (job.Contains('|')) PromptBuilder.SetContext(contextBefore.LiveHints, job[..job.IndexOf('|')], job[(job.IndexOf('|') + 1)..]);
            // REPLYSIS_DUMP_STYLE_HISTORY="question=>answer||question=>answer": earlier turns, for follow-up questions.
            PromptBuilder.ClearHistory();
            foreach (string turn in (Environment.GetEnvironmentVariable("REPLYSIS_DUMP_STYLE_HISTORY") ?? "").Split("||", StringSplitOptions.RemoveEmptyEntries))
            {
                int arrow = turn.IndexOf("=>", StringComparison.Ordinal);
                if (arrow > 0) PromptBuilder.AddToHistory(turn[..arrow].Trim(), turn[(arrow + 2)..].Trim());
            }
            // REPLYSIS_DUMP_STYLE_DETAILED=1: as if the candidate chose Detailed answers in Settings (round 82).
            bool detailedBefore = PromptBuilder.DetailedAnswers;
            if (Environment.GetEnvironmentVariable("REPLYSIS_DUMP_STYLE_DETAILED") == "1") PromptBuilder.DetailedAnswers = true;
            int n = 0;
            string? custom = Environment.GetEnvironmentVariable("REPLYSIS_DUMP_STYLE_QUESTIONS");
            foreach (string q in !string.IsNullOrWhiteSpace(custom) ? custom.Split('|') : new[] { "What is the difference between a process and a thread?", "Can you explain how a hash map works?",
                                         "Tell me about a time you disagreed with a colleague.", "How do you handle a production incident?",
                                         "What is your biggest strength as an engineer?", "Why do you want to work at our company?",
                                         "How would you design a URL shortener?", "What is Kafka used for?" })
                File.WriteAllText(Path.Combine(styleDump, $"style{++n}.json"),
                    JsonSerializer.Serialize(new { question = q, type = PromptBuilder.DetectType(PromptBuilder.NormalizeInterviewerQuestion(q)).ToString(),
                                                   messages = PromptBuilder.BuildMessages(resume, PromptBuilder.NormalizeInterviewerQuestion(q), true) }));
            PromptBuilder.NoticePeriod = noticeBefore;
            PromptBuilder.DetailedAnswers = detailedBefore;
            PromptBuilder.SetContext(contextBefore.LiveHints, contextBefore.CompanyName, contextBefore.JobDesc);
            (PromptBuilder.WorkType, PromptBuilder.WorkAuth, PromptBuilder.Availability, PromptBuilder.WorkLocation,
             PromptBuilder.PayExpectation, PromptBuilder.OffersInHand) = prefsBefore;
        }

        // ── Import: a document becomes stories at its blank lines, a short line above text is its title ─────────────
        var parts = StoryBankWindow.SplitIntoStories(
            "Kafka lag\n\nLag grew during the sale. I fixed the partition key.\n\nA failed release\n\nI pushed a migration without a rollback plan.", "notes");
        Check(parts.Count == 2 && parts[0].Title == "Kafka lag" && parts[1].Body.Contains("rollback"), "an imported document splits into titled stories");

        // ── Never lose saved stories (overnight round 1, 2026-11-29) ───────────────────────────────────────────────
        // The window shows what is in memory. Opened before the saved stories had loaded (they load in the background at
        // start), or after a load that failed, it showed none, and closing it saved that empty list over the real file.
        string keepFile = Path.Combine(Path.GetTempPath(), $"replysis-stories-keep-{Guid.NewGuid():N}.json");
        try
        {
            StoryBank.UseForTests(stories, keepFile);
            StoryBank.Save(stories.Take(2));
            StoryBank.UseForTests(Array.Empty<Story>(), keepFile, loaded: false);   // as at start, before the load finishes
            string? windowProblem = OnSta(() => { var w = new StoryBankWindow(); w.Close(); });
            Check(windowProblem == null, "the stories window opens and closes before the stories have loaded", windowProblem ?? "");
            StoryBank.UseForTests(Array.Empty<Story>(), keepFile, loaded: false);
            StoryBank.LoadAsync().Wait();
            Check(StoryBank.Stories.Count == 2, "opening and closing it then does not wipe the saved stories",
                  $"{StoryBank.Stories.Count} left of 2");

            string? untouched = OnSta(() => { var w = new StoryBankWindow(); w.Close(); });
            StoryBank.LoadAsync().Wait();
            Check(untouched == null && StoryBank.Stories.Count == 2, "closing it without a change keeps them as they were");

            // A file that cannot be read is kept aside, never overwritten by the next save.
            File.WriteAllText(keepFile, "dpapi:not-really-encrypted");
            StoryBank.UseForTests(Array.Empty<Story>(), keepFile, loaded: false);
            StoryBank.LoadAsync().Wait();
            bool keptAside = Directory.GetFiles(Path.GetDirectoryName(keepFile)!, Path.GetFileNameWithoutExtension(keepFile) + ".unreadable-*").Length > 0;
            Check(keptAside, "a story file that cannot be read is kept aside before anything new is saved");
        }
        finally
        {
            StoryBank.UseForTests(Array.Empty<Story>(), null);
            foreach (var f in Directory.GetFiles(Path.GetDirectoryName(keepFile)!, Path.GetFileNameWithoutExtension(keepFile) + "*"))
                try { File.Delete(f); } catch { }
        }

        // ── The resume as stories: with none typed, a behavioural question is told from a real line of the resume ─────
        var resumeStories = StoryBank.ResumeStories(sampleResume);
        Check(resumeStories.Count == 5, $"the resume's five pieces of work are found ({resumeStories.Count})");
        Check(resumeStories.Any(s => s.Text.StartsWith("Rebuilt the refund service") && s.Text.Contains("peak sales")),
            "a bullet the PDF wrapped onto two lines is joined back");
        Check(resumeStories.All(s => !s.Text.Contains("Java, Spring Boot")), "a skills list is not a story");
        try
        {
            StoryBank.UseForTests(Array.Empty<Story>(), null);
            StoryBank.SetResume(sampleResume);
            string Pick(string q) { var h = StoryBank.Search(q); return h.Count == 0 ? "" : h[0].Story.Text; }
            Check(Pick("Tell me about a time you disagreed with another team.").StartsWith("Disagreed with the platform team"),
                "with no stories typed, a disagreement question finds the resume's disagreement");
            Check(Pick("Tell me about a production issue you debugged.").StartsWith("Fixed a memory leak"),
                "a debugging question finds the memory leak");
            Check(Pick("Have you mentored anyone?").StartsWith("Mentored two junior"), "a mentoring question finds the mentoring line");
            Check(Pick("What is your expected salary?") == "", "a salary question finds nothing in the resume");
            StoryBank.UseForTests(new[] { stories[0] }, null);
            Check(Pick("Tell me about a time you disagreed with a colleague.").Contains("holiday freeze"),
                "a story the person typed comes before the resume");
        }
        finally
        {
            StoryBank.SetResume("");
            StoryBank.UseForTests(Array.Empty<Story>(), null);
        }

        // ── What a person does in the window: type a title and a story, Done; then delete it, Done ──────────────────
        // Independent review, 2026-11-29: the typed title was never stored and a deletion was never saved. The earlier
        // tests only opened and closed the window, so neither was caught.
        string flowFile = Path.Combine(Path.GetTempPath(), $"replysis-stories-flow-{Guid.NewGuid():N}.json");
        try
        {
            StoryBank.UseForTests(Array.Empty<Story>(), flowFile);
            string? typed = OnSta(() =>
            {
                var w = new StoryBankWindow();
                w.NewBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                w.TitleBox.Text = "Kafka lag during the sale";
                w.StoryTextBox.Text = "Lag grew to two hours. I changed the partition key and added an alert.";
                w.Close();
            });
            var saved = StoryBank.Stories;
            Check(typed == null && saved.Count == 1 && saved[0].Title == "Kafka lag during the sale",
                  "a typed title is saved with its story", typed ?? $"{saved.Count} saved, title \"{(saved.Count > 0 ? saved[0].Title : "")}\"");

            string? deleted = OnSta(() =>
            {
                var w = new StoryBankWindow();
                // A story with text asks first; the test answers for the person by deleting through the same path.
                w.StoryTextBox.Text = "";   // an empty story is removed without the question
                w.DeleteBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                w.Close();
            });
            Check(deleted == null && StoryBank.Stories.Count == 0, "a deleted story stays deleted", deleted ?? $"{StoryBank.Stories.Count} left");

            StoryBank.UseForTests(Array.Empty<Story>(), flowFile, loaded: false);
            bool newAllowed = true;
            OnSta(() => { var w = new StoryBankWindow(); newAllowed = w.NewBtn.IsEnabled; w.Close(); });
            Check(!newAllowed, "nothing can be added while the saved stories are still loading");
        }
        finally
        {
            StoryBank.UseForTests(Array.Empty<Story>(), null);
            try { File.Delete(flowFile); } catch { }
        }

        // A picture of the window, for review without opening the app: REPLYSIS_STORY_PREVIEW=<png path>.
        string? preview = Environment.GetEnvironmentVariable("REPLYSIS_STORY_PREVIEW");
        if (!string.IsNullOrWhiteSpace(preview)) RenderPreview(stories, preview);

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "story bank: all passed" : $"story bank: {failed} FAILED");
        return failed;
    }

    /// <summary>Runs WPF work on its own STA thread with the app's styles loaded. Returns the failure, or null.</summary>
    private static string? OnSta(Action work)
    {
        string? problem = null;
        var t = new Thread(() =>
        {
            try
            {
                if (System.Windows.Application.Current == null)
                    System.Windows.Application.LoadComponent(new Uri("/InterviewCopilot;component/App.xaml", UriKind.Relative));
                work();
            }
            catch (Exception ex) { problem = ex.GetBaseException().Message; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(TimeSpan.FromSeconds(30));
        return problem;
    }

    private static void RenderPreview(IEnumerable<Story> stories, string png)
    {
        var t = new Thread(() =>
        {
            try
            {
                // Loading App.xaml makes the app's one Application, with its styles, which the window's StaticResources need.
                if (System.Windows.Application.Current == null)
                    System.Windows.Application.LoadComponent(new Uri("/InterviewCopilot;component/App.xaml", UriKind.Relative));
                StoryBank.UseForTests(stories, Path.Combine(Path.GetTempPath(), "replysis-preview-stories.json"));
                var w = new StoryBankWindow();
                var root = (System.Windows.FrameworkElement)w.Content;
                w.Content = null;
                root.Measure(new System.Windows.Size(w.Width, w.Height));
                root.Arrange(new System.Windows.Rect(0, 0, w.Width, w.Height));
                root.UpdateLayout();
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.Width, (int)w.Height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(root);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var f = File.Create(png);
                enc.Save(f);
                StoryBank.UseForTests(Array.Empty<Story>(), null);
            }
            catch (Exception ex) { Console.WriteLine("preview failed: " + ex.GetBaseException().Message); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(TimeSpan.FromSeconds(30));
    }

    private static string Short(string s) => s.Length <= 48 ? s : s[..48] + "...";

    private static string? FindUp(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string p = Path.Combine(dir.FullName, relative);
            if (File.Exists(p)) return p;
        }
        return null;
    }
}
