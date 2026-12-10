using System.Text.Json;
using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// A loaded resume must reach the model with its real responsibilities and
/// projects. Prompt-writing examples must never seed an unrelated career.
/// </summary>
internal static class ResumeGroundingTests
{
    internal static int Run()
    {
        int failed = 0;

        void Case(string label, bool ok, string detail = "")
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) { failed++; if (detail.Length > 0) Console.WriteLine($"        {detail}"); }
        }

        const string resume = """
            Tandrita Dey
            Machine Learning Engineer
            tandrita@example.com | +91 98765 43210 | linkedin.com/in/tandrita

            EXPERIENCE
            Machine Learning Engineer     May 2024 - Present
            Northstar Analytics
            • Built computer-vision pipelines for document classification using PyTorch.
            • Designed feature stores and model-monitoring dashboards for production inference.

            PROJECTS
            Claims anomaly detection
            Trained an isolation-forest workflow and documented false-positive trade-offs.

            SKILLS
            PyTorch, scikit-learn, pandas, computer vision, model monitoring

            EDUCATION
            Master of Science in Data Science
            """;

        string facts = ResumeParser.ExtractFacts(resume);
        Case("real responsibility survives resume extraction",
            facts.Contains("Built computer-vision pipelines", StringComparison.Ordinal));
        Case("project detail survives resume extraction",
            facts.Contains("Claims anomaly detection", StringComparison.Ordinal) &&
            facts.Contains("false-positive trade-offs", StringComparison.Ordinal));
        Case("education survives resume extraction",
            facts.Contains("Master of Science in Data Science", StringComparison.Ordinal));
        Case("email is removed from model context", !facts.Contains("tandrita@example.com", StringComparison.Ordinal));
        Case("phone is removed from model context", !facts.Contains("98765 43210", StringComparison.Ordinal));
        Case("profile URL is removed from model context", !facts.Contains("linkedin.com", StringComparison.OrdinalIgnoreCase));

        PromptBuilder.ClearHistory();
        PromptBuilder.SetContext("", "", "");
        string payload = JsonSerializer.Serialize(
            PromptBuilder.BuildMessages(facts, "Tell me about yourself"));

        Case("actual resume evidence reaches the request",
            payload.Contains("computer-vision pipelines", StringComparison.Ordinal) &&
            payload.Contains("model-monitoring dashboards", StringComparison.Ordinal));
        Case("prompt does not seed a dispatch-system career",
            !payload.Contains("dispatch system", StringComparison.OrdinalIgnoreCase));
        Case("prompt does not seed an unrelated employer",
            !payload.Contains("Uber", StringComparison.OrdinalIgnoreCase));
        Case("prompt does not seed Java or Spring Boot",
            !payload.Contains("Java", StringComparison.OrdinalIgnoreCase) &&
            !payload.Contains("Spring Boot", StringComparison.OrdinalIgnoreCase));

        // 2026-12-10: a resume line says what was done; the live model kept adding how and why (a never-cleared collection
        // for a memory leak, alerts set up while mentoring). The check must sit right above the question, where the model
        // reads last, and the how-and-why rule must be in the request.
        string lastUser;
        using (var doc = JsonDocument.Parse(payload))
        {
            var msgs = doc.RootElement;
            lastUser = msgs[msgs.GetArrayLength() - 1].GetProperty("content").GetString() ?? "";
        }
        Case("own-work check sits directly above the question",
            lastUser.Contains(PromptBuilder.OwnWorkCheck + "QUESTION: Tell me about yourself", StringComparison.Ordinal));
        Case("how-and-why rule reaches the request",
            lastUser.Contains("never add how it was done, what caused it, what was found", StringComparison.Ordinal));
        Case("own-work check leaves general knowledge free",
            PromptBuilder.OwnWorkCheck.Contains("General knowledge, such as how a tool works, you explain freely",
                StringComparison.Ordinal));
        Case("own-work rules add no placeholder of their own",
            !PromptBuilder.OwnWorkCheck.Contains('[') && !lastUser.Contains("[the cause", StringComparison.Ordinal));
        // Owner, 2026-12-10: no placeholders. A figure the facts do not give is left out, never "[your number]".
        Case("no number placeholder in the answer request",
            !payload.Contains("[your number]", StringComparison.Ordinal), "a rule still asks for [your number]");
        Case("figures the facts lack are said without a number",
            lastUser.Contains("without a number rather than choosing one, and never write a placeholder in brackets", StringComparison.Ordinal));

        // 2026-12-10: "most challenging project" filled 90 words with an invented colleague, manager and "no downtime".
        PromptBuilder.ClearHistory();
        string challenge = JsonSerializer.Serialize(
            PromptBuilder.BuildMessages(facts, "What is the most challenging project you have worked on?"));
        Case("a challenging project question gets the short facts-only format",
            challenge.Contains("What made it challenging is only what the facts show about it", StringComparison.Ordinal) &&
            challenge.Contains("40 to 70 words", StringComparison.Ordinal));

        // 2026-12-10: the collapse pattern needed a carriage return cleaned answers never have, so old code stayed in.
        PromptBuilder.ClearHistory();
        PromptBuilder.AddToHistory("Write two sum in Python.", "```python\ndef two_sum(nums, target):\n    seen = {}\n    return []\n```\nThis is O(n).");
        PromptBuilder.AddToHistory("What is a hash map?", "A hash map stores keys and values.");
        string withHistory = JsonSerializer.Serialize(PromptBuilder.BuildMessages(facts, "What is a set?"));
        Case("code in an older answer is collapsed", withHistory.Contains("[code given]", StringComparison.Ordinal) &&
            !withHistory.Contains("def two_sum", StringComparison.Ordinal));
        PromptBuilder.ClearHistory();
        PromptBuilder.AddToHistory("Write two sum in Python.", "```python\ndef two_sum(nums, target):\n    return []\n```");
        string latest = JsonSerializer.Serialize(PromptBuilder.BuildMessages(facts, "Can you optimise it?"));
        Case("code in the latest answer is kept for a follow-up", latest.Contains("def two_sum", StringComparison.Ordinal));
        PromptBuilder.ClearHistory();

        // Owner, 2026-12-10: "I don't want any placeholders". No rule may ask the model for a bracketed gap.
        var gapAsk = new System.Text.RegularExpressions.Regex(@"\[(?:your |year\]|how they|the (?:impact|business|feedback)|what you were|one thing)");
        foreach (string gq in new[] { "What is your notice period?", "When can you join?", "Do you have other offers?", "Are you willing to relocate?",
                                      "Do you need visa sponsorship?", "What is your current CTC?", "What is your current CTC and expected?",
                                      "What languages do you speak?", "Do you speak Telugu?", "How many years of experience do you have with Kafka?",
                                      "Which IDE do you use?", "What do you know about our company?", "What is your CSAT score?",
                                      "Why is there a gap in your resume?", "What are your hobbies?", "What feedback have you received from your manager?",
                                      "What is your highest qualification?", "Which college did you go to?" })
        {
            PromptBuilder.ClearHistory();
            string gp = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, PostgreSQL, AWS.", gq, true));
            Case($"no placeholder asked for: '{gq}'", !gapAsk.IsMatch(gp));
        }
        PromptBuilder.ClearHistory();
        PromptBuilder.AddToHistory("Tell me about a production issue.", "At Nimbus our refund jobs failed at peak, and I added retries.");
        foreach (string gq in new[] { "How did your manager react?", "What was the impact on the customer?" })
            Case($"no placeholder asked for after a story: '{gq}'", !gapAsk.IsMatch(string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years.", gq, true))));
        PromptBuilder.ClearHistory();

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "resume grounding: all passed" : $"resume grounding: {failed} FAILED");
        return failed;
    }
}
