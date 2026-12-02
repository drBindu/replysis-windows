using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// How a screen answer is cleaned before it is shown, and before it is kept for follow-up questions. Found 2026-12-01 with a
/// screen read test on eleven real interview screens and a review of the code.
/// </summary>
internal static class ScreenAnswerCleanTests
{
    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }

        // The long dash rule had been saved with broken characters, so it matched a closing curly quote instead of a dash.
        string quoted = ScreenAnalyzer.PostProcess("The error says “undefined” here, so the list never arrived.");
        Check(quoted.Contains("“undefined” here"), "a closing curly quote is left alone (it was turned into a comma)");
        string dashed = ScreenAnalyzer.PostProcess("I would use a hash map — it gives constant time lookups.");
        Check(dashed == "I would use a hash map, it gives constant time lookups.", "a long dash in prose becomes plain punctuation");
        Check(!ScreenAnalyzer.PostProcess("Sort first – then merge.").Contains('–'), "and so does a short dash used as one");

        // A fenced block under SOLUTION was put away twice (once as a fence, once inside the section) and only the outer one
        // came back, so the code itself was replaced by a private placeholder character.
        string solved = ScreenAnalyzer.PostProcess("APPROACH\nTwo pointers.\nSOLUTION\n```python\nx = 1\n```\nCOMPLEXITY\nTime O(1)");
        Check(solved.Contains("```python\nx = 1\n```") && !solved.Contains(''), "a fenced block under SOLUTION comes back whole");

        // A title with a hyphen (TRADE-OFF) was not seen as a title, so it ran straight on from the section above.
        string design = ScreenAnalyzer.PostProcess("DESIGN\nA cache in front of the database.\nTRADE-OFF\nConsistency against speed.");
        Check(design.Contains("database.\n\nTRADE-OFF\nConsistency"), "TRADE-OFF gets the same gap above it as every other title");

        // What is kept for follow-up questions went through an older clean-up that ran over code: C++ pointers and
        // Python keyword arguments lost their stars, so a follow-up read back code that does not compile.
        string kept = ScreenAnalyzer.CleanContent("APPROACH\n**Two pointers.**\nSOLUTION\n```cpp\nListNode* reverse(ListNode* head) {\n    return head;\n}\n```\n```python\ndef f(*args, **kwargs):\n    return my_var_name\n```");
        Check(kept.Contains("ListNode* reverse(ListNode* head)"), "code kept for follow-ups keeps its pointer stars");
        Check(kept.Contains("def f(*args, **kwargs):") && kept.Contains("my_var_name"), "and its keyword stars and underscores");
        Check(kept.Contains("\nTwo pointers.\n"), "while bold markers in the prose are still removed");

        // Section titles reach the answer box in capitals (ANSWER, WHY, SCOPE ...). The owner chose no capital labels
        // (2026-12-01), so the titles that stay on screen read in normal case.
        string mcq = ScreenAnalyzer.CalmHeadings("ANSWER\nC. FETCH\n\nWHY\nFetch is a browser API.\n\nTRADE-OFF\nSpeed.\n\nWHAT THIS IS\nA form.\n\nDO THIS\nSubmit.");
        Check(mcq == "Answer\nC. FETCH\n\nWhy\nFetch is a browser API.\n\nTrade-off\nSpeed.\n\nWhat this is\nA form.\n\nDo this\nSubmit.",
            "the titles left on screen read in normal case");
        Check(ScreenAnalyzer.CalmHeadings("SELECT name FROM users\nWHERE id = 1") == "SELECT name FROM users\nWHERE id = 1",
            "a line of code in capitals is not a title");
        Check(ScreenAnalyzer.CalmHeadings("The answer is C. FETCH is not a method.") == "The answer is C. FETCH is not a method.",
            "capitals inside a sentence are left alone");

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "screen answer clean up: all passed" : $"screen answer clean up: {failed} FAILED");
        return failed;
    }
}
