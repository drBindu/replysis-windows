using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// Feeds real answers through the real cleaner and compares bytes.
///
/// The question this asks is "does the shipping cleaner damage code", and it
/// asks it of the shipping cleaner rather than of a description of it. The
/// version of this idea that came before greps the C# for a function name and
/// confirms the call exists; it was green for the whole period the cleaner was
/// corrupting every unfenced line it was given, because a call being wired up
/// says nothing about what comes out of it.
/// </summary>
internal static class Program
{
    private static int _failed;

    private static void Check(bool ok, string label, string? detail = null)
    {
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
        if (!ok)
        {
            _failed++;
            if (detail != null) Console.WriteLine($"        {detail}");
        }
    }

    /// <summary>Lines that must arrive byte-identical.</summary>
    private static readonly string[] Code =
    {
        // The line this all started from. Pasted into LeetCode it gave
        // "invalid argument type 'ListNode' to unary expression", over and
        // over, while the server log showed the code leaving correct.
        "ListNode* insertionSortList(ListNode* head) {",
        "int *a, *b;",
        "*dst = *src;",
        "void f(char **argv, int *n)",
        "def f(*args, **kwargs):",            // never was a pointer
        "area = w * h * depth;",              // nor was this
        "/* copy */ memcpy(dst, *src, n);",
        "user_name = get_user_name(user_id)", // the underscore rule's reach
        "std::vector<int>* p = &v;",
        "a *= 2; b **= 3;",
        "x = y_1 * z_2;",
        "p = *q++;",
        "__init__ and __repr__",
    };

    private static readonly (string Given, string Want)[] Markdown =
    {
        ("This is **important** to say",   "This is important to say"),
        ("Use *emphasis* sparingly",       "Use emphasis sparingly"),
        ("The _key_ idea",                 "The key idea"),
        ("Both **bold** and *italic* here","Both bold and italic here"),
        ("__strong__ text",                "strong text"),
    };

    /// <summary>
    /// Dunders in ordinary prose, nowhere near a code section. Held by an
    /// exact list, because no shape test separates __init__ from __strong__.
    /// </summary>
    private static readonly string[] ProseDunders =
    {
        "You override __init__ to set that up.",
        "Define __enter__ and __exit__ for the context manager.",
        "The __name__ == __main__ guard stops it running on import.",
        "__len__ makes len() work on your own type.",
    };

    private static int Main()
    {
        Console.WriteLine("1. Code inside a fence");
        foreach (string c in Code)
            Check(ScreenAnalyzer.PostProcess($"```python\n{c}\n```").Contains(c), c);

        Console.WriteLine("\n2. Code under a bare SOLUTION heading, no fence");
        string body = "APPROACH\nTwo pointers.\nSOLUTION\n"
                    + string.Join("\n", Code) + "\nCOMPLEXITY\nTime: O(n)\n";
        string got = ScreenAnalyzer.PostProcess(body);
        foreach (string c in Code) Check(got.Contains(c), c);

        Console.WriteLine("\n3. Markdown in prose is still removed");
        foreach (var (given, want) in Markdown)
        {
            string g = ScreenAnalyzer.PostProcess(given).Trim();
            Check(g == want, given, $"got \"{g}\" want \"{want}\"");
        }

        Console.WriteLine("\n4. Dunders in plain prose, no code section");
        foreach (string line in ProseDunders)
        {
            string g = ScreenAnalyzer.PostProcess(line).Trim();
            Check(g == line, line, $"got {g}");
        }

        Console.WriteLine("\n5. A whole answer survives a round trip");
        string answer =
            "SAY THIS\n" +
            "I'd sort it with **merge sort** to keep it stable.\n" +
            "APPROACH\n" +
            "Insertion sort on a linked list, *in place*.\n" +
            "SOLUTION\n" +
            "ListNode* insertionSortList(ListNode* head) {\n" +
            "    ListNode *dummy = new ListNode(0), *curr = head;\n" +
            "    while (curr) { ListNode* next = curr->next; }\n" +
            "    return dummy->next;\n" +
            "}\n" +
            "COMPLEXITY\n" +
            "Time: O(n^2)   Space: O(1)\n";
        string outp = ScreenAnalyzer.PostProcess(answer);
        Check(outp.Contains("ListNode* insertionSortList(ListNode* head) {"), "pointer signature intact");
        Check(outp.Contains("ListNode *dummy = new ListNode(0), *curr = head;"), "declaration intact");
        Check(outp.Contains("ListNode* next = curr->next;"), "inner pointer intact");
        Check(outp.Contains("merge sort") && !outp.Contains("**merge sort**"), "prose bold stripped");
        Check(outp.Contains("in place") && !outp.Contains("*in place*"), "prose italic stripped");
        Check(!MainWindow.HasUsableAiAnswer("\n"), "a newline is not a delivered answer");
        Check(!MainWindow.HasUsableAiAnswer("• ..."), "formatting and punctuation are not a delivered answer");
        Check(MainWindow.HasUsableAiAnswer("C"), "a one-letter multiple-choice answer is still valid");
        Check(MainWindow.HasUsableAiAnswer("No."), "a short spoken answer is still valid");
        Check(MainWindow.TryParseWorkingMicrophone(
                  ">>> MIC SWITCHED [2] Microphone (NVIDIA Broadcast) (peak 1266)",
                  out int switchedIndex, out string switchedName)
              && switchedIndex == 2 && switchedName == "Microphone (NVIDIA Broadcast)",
              "a proven working microphone survives an engine restart");
        Check(!MainWindow.TryParseWorkingMicrophone(
                  ">>> MIC SIGNAL DETECTED: amp=1266", out _, out _),
              "ordinary signal logs do not overwrite the saved microphone");

        Console.WriteLine("\n6. The deafness detector fires, and stays quiet");
        _failed += SpeechHealthTests.Run();

        Console.WriteLine("\n7. What a listening session costs");
        _failed += BillingTests.Run();

        Console.WriteLine("\n8. Background chatter is not a continuation");
        _failed += ContinuationTests.Run();

        Console.WriteLine("\n9. Reading our answer aloud is not a question");
        _failed += ReadBackTests.Run();

        Console.WriteLine("\n9b. What Auto treats as a question, and what it sends");
        _failed += AutoQuestionTests.Run();

        Console.WriteLine("\n9c. Every reason it cannot hear is explained in words");
        _failed += ListeningProblemTests.Run();
        _failed += MicChoiceTests.Run();

        Console.WriteLine("\n9d. Scrolling is slow in every box");
        _failed += WheelScrollTests.Run();

        Console.WriteLine("\n9e. An open app keeps looking for updates, and says so");
        _failed += UpdateTests.RunPolicy();

        Console.WriteLine("\n9g. The plans as agreed: 5 free answers once, Pro 500, Max 1,500");
        _failed += PlanFactsTests.Run();

        Console.WriteLine("\n9f. Instant response: Auto does not wait on top of the wait, and words type in");
        _failed += InstantResponseTests.Run();
        _failed += UplinkGovernorTests.Run();
        _failed += PacedUploadTests.Run();
        _failed += AnswerClosersTests.Run();
        _failed += ScreenWordsTests.Run();
        _failed += AppIdentityTests.Run();
        _failed += OpacityDefaultTests.Run();
        _failed += NothingAskedTests.Run();
        _failed += ScreenAnswerCleanTests.Run();
        _failed += ScreenReadSafetyTests.Run();
        _failed += ClientErrorReporterTests.Run();
        _failed += XamlTemplateTests.Run();
        _failed += MacSegmentedTests.Run();
        _failed += StealthDialogTests.Run();
        _failed += StealthCaptureTests.Run();
        _failed += StealthPointerTests.Run();
        _failed += GlassModeTests.Run();
        _failed += UpdateDownloadGuardTests.Run();
        _failed += VocabResumeTests.Run();

        Console.WriteLine("\n10. Punctuation that reads as AI generated");
        _failed += HumanVoiceTests.Run();

        Console.WriteLine("\n11. Greetings and small talk, and questions wearing one");
        _failed += SmallTalkTests.Run();

        Console.WriteLine("\n12. Candidate questions and interview closing turns");
        _failed += ClosingTurnTests.Run();

        Console.WriteLine("\n13. Windows update release tags");
        _failed += UpdateTests.Run();

        Console.WriteLine("\n14. Space typed in another app is not a toggle");
        _failed += SpaceHotkeyTests.Run();

        Console.WriteLine("\n15. What is X? sounds like the candidate, never claims a tool they lack");
        _failed += DefinitionVoiceTests.Run();
        Console.WriteLine("\n15c. The interviewer is heard on the device the meeting plays on");
        _failed += MeetingAudioTests.Run();
        Console.WriteLine("\n15b. Story bank: hybrid search over the candidate's own stories");
        _failed += StoryBankTests.Run();

        Console.WriteLine("\n16. Turns from real interviews reach the right answer path");
        _failed += InterviewTurnTests.Run();
        _failed += RoutingSweepTests.Run();

        Console.WriteLine("\n17. Auto mode keeps questions apart");
        _failed += AutoTurnTests.Run();
        _failed += VoiceSplitTests.Run();

        Console.WriteLine("\n18. Interview hears the meeting, Practice hears you too");
        _failed += AudioSourceTests.Run();

        Console.WriteLine("\n19. A prepared screenshot id never outlives the image");
        _failed += ScreenShotTests.Run();

        Console.WriteLine("\n20. A Store update never interrupts a running session");
        _failed += StoreUpdateTests.Run();

        Console.WriteLine("\n21. An answer taken away can always be got back");
        _failed += AnswerHistoryTests.Run();

        Console.WriteLine("\n22. Account changes, ordered saves, safe shortcuts and stalled streams");
        _failed += ReliabilityTests.Run();

        Console.WriteLine("\n23. Resume bounds, OAuth callbacks and small-screen safety");
        _failed += AuditHardeningTests.Run();

        Console.WriteLine("\n24. Loaded resume evidence reaches the answer without prompt contamination");
        _failed += ResumeGroundingTests.Run();

        Console.WriteLine("\n25. Windows-only login creates the admin-visible user profile");
        _failed += UserProfileSyncTests.Run();

        Console.WriteLine("\n26. Sound straight from Windows reaches the engine at real time");
        _failed += NativeAudioFeedTests.Run();

        Console.WriteLine("\n27. Saving Settings keeps what is not on the form");
        _failed += SettingsSaveTests.Run();

        Console.WriteLine("\n28. A first run works on any Windows (removed engine, Thai calendar, Store microphone switch)");
        _failed += FirstRunTests.Run();

        Console.WriteLine("\n29. The sound pipes to the engine are this Windows user's only");
        _failed += EnginePipeSecurityTests.Run();

        Console.WriteLine("\n30. Space in the app's own fields, repeated spaces while indenting, code in the compact window");
        _failed += UiHotkeyTests.Run();

        Console.WriteLine("\n31. Sign-in window names for screen readers");
        _failed += SignInAccessibilityTests.Run();

        Console.WriteLine("\n32. Local sessions stay with the account that recorded them");
        _failed += SessionAccountTests.Run();

        Console.WriteLine("\n33. A crash reaches admin even when the process dies first");
        _failed += CrashMarkerTests.Run();

        Console.WriteLine("\n34. A window that stops responding is noticed and reported quietly");
        _failed += FreezeWatchdogTests.Run();

        Console.WriteLine("\n35. A long question keeps its end, where the question is");
        _failed += PromptTruncationTests.Run();

        Console.WriteLine("\n36. Every language a customer can pick starts listening");
        _failed += LanguageRulesTests.Run();

        _failed += ActivityDiaryTests.Run();

        Console.WriteLine("\n" + new string('=', 60));
        Console.WriteLine(_failed == 0 ? "all passed" : $"{_failed} FAILED");
        return _failed == 0 ? 0 : 1;
    }
}
