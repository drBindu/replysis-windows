using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// The punctuation the owner reads as "AI generated", checked against the real
/// cleaner rather than a description of it.
///
/// The em dash and en dash were already rewritten here. The non-breaking hyphen
/// was not: it is not a dash, so the dash rules never saw it, and the model
/// reaches for it constantly in compound adjectives ("statically-typed",
/// "key-value", "real-time", "self-healing"). It renders as an ordinary hyphen
/// that refuses to wrap, which in the compact overlay drops a long compound onto
/// a line of its own.
///
/// The characters are built with escapes rather than pasted, because a sweep for
/// exactly these characters was once written in a shell heredoc that collapsed
/// the backslashes, found none in a file that had eight, and the zero was
/// reported as clean.
/// </summary>
internal static class HumanVoiceTests
{
    private const char EmDash  = '—';
    private const char EnDash  = '–';
    private const char NbHyph  = '‑';   // non-breaking hyphen
    private const char FigDash = '‒';   // figure dash
    private const char Minus   = '−';   // minus sign

    public static int Run()
    {
        int failed = 0;

        void Check(bool ok, string label, string? detail = null)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) { failed++; if (detail != null) Console.WriteLine($"        {detail}"); }
        }

        // Prove the detector fires before trusting any clean result below.
        Check("a‑b".IndexOf(NbHyph) >= 0,
              "self-check: the test can see a non-breaking hyphen at all");

        string outp = MainWindow.CleanAiOutput(
            $"Java is statically{NbHyph}typed and handles key{NbHyph}value data in real{NbHyph}time.");
        Check(outp.IndexOf(NbHyph) < 0 && outp.Contains("statically-typed"),
              "non-breaking hyphen becomes a plain hyphen", outp);

        outp = MainWindow.CleanAiOutput($"Latency ran 20{FigDash}30ms, so it was {Minus}5 percent.");
        Check(outp.IndexOf(FigDash) < 0 && outp.IndexOf(Minus) < 0,
              "figure dash and minus sign become plain hyphens", outp);

        // What was already working, so the new rules cannot quietly undo it.
        outp = MainWindow.CleanAiOutput($"I owned the pipeline {EmDash} end to end {EmDash} for two years.");
        Check(outp.IndexOf(EmDash) < 0, "em dash still removed", outp);

        outp = MainWindow.CleanAiOutput("Each call checks the bucket; if a token is free it goes through.");
        Check(outp == "Each call checks the bucket. If a token is free it goes through.",
            "a semicolon becomes a full stop, easier to read aloud", outp);
        // Round 14: 480 of 525 MORE TO SAY lines from the live model tonight began "- " and 21 "* ", whatever the prompt
        // said; both windows showed them as written, a column of dashes the owner reads as machine-made.
        outp = MainWindow.CleanAiOutput("Kafka keeps order per partition.\n\nMORE TO SAY\n- trade-off with parallelism\n* hot keys\n+ consumer rebalancing");
        Check(outp.EndsWith("MORE TO SAY\n• trade-off with parallelism\n• hot keys\n• consumer rebalancing"),
            "list lines show the bullet, never a dash or an asterisk", outp);
        outp = MainWindow.CleanAiOutput("Here is the loop.\n```python\nfor x in items:\n    - x\n* y\n```\nMORE TO SAY\n- edge cases");
        Check(outp.Contains("    - x\n* y") && outp.EndsWith("• edge cases"), "code keeps its own dashes and asterisks", outp);
        outp = MainWindow.CleanAiOutput("It returned -1 when empty, a well-known pattern.");
        Check(outp == "It returned -1 when empty, a well-known pattern.", "a minus or a hyphen inside a sentence is untouched", outp);
        // Round 40 (overnight): short screening answers on the live model ended with the heading and nothing under it, 3 times
        // in 13 ("Full time permanent role, hybrid work setting.\nMORE TO SAY").
        outp = MainWindow.CleanAiOutput("Full time permanent role, hybrid work setting.  \nMORE TO SAY");
        Check(outp == "Full time permanent role, hybrid work setting.", "an empty MORE TO SAY heading is dropped", outp);
        outp = MainWindow.CleanAiOutput("I'm in final rounds with other companies.\n\nMORE TO SAY\n   \n");
        Check(!outp.Contains("MORE TO SAY"), "including one followed only by blank lines", outp);

        outp = MainWindow.CleanAiOutput("Use a queue, e.g. Kafka, for that.");
        Check(outp == "Use a queue, for example Kafka, for that.", "e.g. is said as 'for example'", outp);
        outp = MainWindow.CleanAiOutput("Here it is:\n```python\nfor i in range(3): print(i); x = 1\n```");
        Check(outp.Contains("print(i); x = 1"), "semicolons inside code are left alone", outp);

        outp = MainWindow.CleanAiOutput($"I was there 2020{EnDash}2023.");
        Check(outp.IndexOf(EnDash) < 0 && outp.Contains("2020-2023"),
              "tight en dash range still becomes a hyphen", outp);

        // A hyphen inside code must survive: these rules run over prose only, and
        // a decrement or a flag rewritten silently is code the candidate pastes.
        string code = "```c\nfor (int i = n; i-- > 0;) { run(--x); }\n```";
        outp = MainWindow.CleanAiOutput(code);
        Check(outp.Contains("i-- > 0") && outp.Contains("--x"),
              "hyphens inside a fenced block are untouched", outp);

        return failed;
    }
}
