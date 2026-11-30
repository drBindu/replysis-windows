using InterviewCopilot;

namespace CleanerTests;

/// <summary>What is sent about a fault on somebody's computer: method names only, once each, a few a run.</summary>
internal static class ClientErrorReporterTests
{
    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }

        string trace =
            @"   at InterviewCopilot.LoginWindow.Window_Loaded(Object sender, RoutedEventArgs e) in C:\Users\Swathi\src\LoginWindow.xaml.cs:line 88" + "\n" +
            "   at System.Windows.RoutedEventHandlerInfo.InvokeHandler(Object target, RoutedEventArgs routedEventArgs)\n" +
            "   at System.Windows.EventRoute.InvokeHandlersImpl(Object source, RoutedEventArgs args, Boolean reRaised)";
        string frames = ClientErrorReporter.Frames(trace);
        Check(frames.StartsWith("InterviewCopilot.LoginWindow.Window_Loaded <"), "frames are method names, innermost first");
        Check(!frames.Contains("Swathi") && !frames.Contains("C:") && !frames.Contains("line 88"),
            "no user name, path or line text leaves the computer");
        Check(ClientErrorReporter.Frames(trace, 2).Split(" < ").Length == 2, "and it is bounded");
        Check(ClientErrorReporter.Frames(null) == "" && ClientErrorReporter.Frames("") == "", "no stack, no frames");

        Check(ClientErrorReporter.ShouldSend("a|x") && !ClientErrorReporter.ShouldSend("a|x"), "the same fault is sent once a run");
        int sent = 0;
        for (int i = 0; i < 20; i++) if (ClientErrorReporter.ShouldSend("fault-" + i)) sent++;
        Check(sent + 1 <= ClientErrorReporter.MaxPerRun, "never more than a few a run");

        // Round 8 (2026-11-29): all 14 "nothing heard" reports from customers carried 40 mic level lines and nothing else,
        // so none of them said whether speech recognition was online or returned anything.
        ClientErrorReporter.NoteEngineLine(">>> [DEEPGRAM] Connecting...");
        ClientErrorReporter.NoteEngineLine(">>> STATUS: ONLINE ✓");
        for (int i = 0; i < 60; i++)
            ClientErrorReporter.NoteEngineLine(i % 3 == 0 ? $">>> mic ambient amp={100 + i} (below 400 threshold)" : $">>> MIC SIGNAL DETECTED: amp={500 + i * 20}");
        ClientErrorReporter.NoteEngineLine(">>> PARTIAL received (12 chars)");
        ClientErrorReporter.NoteEngineLine(">>> PARTIAL received (20 chars)");
        ClientErrorReporter.NoteEngineLine(">>> FINAL received (31 chars)");
        ClientErrorReporter.NoteEngineLine(">>> FINAL: my name is Swathi and I work at the bank");
        string tail = ClientErrorReporter.EngineTail();
        Console.WriteLine("      tail: " + tail);
        Check(tail.Contains("[DEEPGRAM] Connecting") && tail.Contains("STATUS: ONLINE"),
            "the speech connection lines survive a long run of mic levels");
        Check(tail.Split(" | ").Count(l => l.Contains("amp=")) == 0, "mic levels no longer fill the report line by line");
        Check(tail.Contains("mic loud 40 times, quiet 20, loudest 1680"), "they are one summary line instead");
        Check(tail.Contains("2 partial and 1 final transcripts"), "and it says whether anything was recognised");
        Check(!tail.Contains("Swathi") && !tail.Contains("bank"), "what a person said never leaves the computer");
        ClientErrorReporter.NoteEngineLine(">>> ENGINE BUILD: abc src:def built:2026-11-29");
        Check(ClientErrorReporter.EngineTail().Contains("mic loud 0 times"), "a new engine start begins new counts");

        // A sign-in refresh that fails for want of a connection is not a sign-out.
        Check(UserSession.ClassifyRefreshStatus(200) == UserSession.RefreshOutcome.Refreshed, "a good reply refreshes");
        Check(UserSession.ClassifyRefreshStatus(400) == UserSession.RefreshOutcome.Refused &&
              UserSession.ClassifyRefreshStatus(401) == UserSession.RefreshOutcome.Refused &&
              UserSession.ClassifyRefreshStatus(403) == UserSession.RefreshOutcome.Refused,
            "Google refusing the saved sign-in (revoked, disabled) is the only thing that asks for a new one");
        Check(UserSession.ClassifyRefreshStatus(500) == UserSession.RefreshOutcome.NoConnection &&
              UserSession.ClassifyRefreshStatus(503) == UserSession.RefreshOutcome.NoConnection &&
              UserSession.ClassifyRefreshStatus(429) == UserSession.RefreshOutcome.NoConnection &&
              UserSession.ClassifyRefreshStatus(408) == UserSession.RefreshOutcome.NoConnection,
            "an outage, a rate limit or a timeout never signs anybody out");
        Check(!UserSession.ContinueOfflineWithSavedSession(), "with nothing saved there is nothing to continue with");

        // Sign-in mistakes the person typed reach admin marked minor, so they never raise an "apps are reporting errors" alert.
        Check(LoginWindow.FirebaseErrorMessage("INVALID_LOGIN_CREDENTIALS") == "Incorrect email or password.", "a wrong password has its own words");
        Check(LoginWindow.FirebaseErrorMessage("SOMETHING_NEW") == null, "an unknown code keeps the general message");
        Check(LoginWindow.IsTypingMistake("Incorrect email or password.") && LoginWindow.IsTypingMistake("Invalid email address.")
              && LoginWindow.IsTypingMistake("Use a password with at least 6 characters.")
              && LoginWindow.IsTypingMistake("Login failed. Check your email and password."),
            "wrong password, bad email and a short password are typing mistakes");
        Check(!LoginWindow.IsTypingMistake("This account has been disabled.") && !LoginWindow.IsTypingMistake("Too many attempts. Try again later.")
              && !LoginWindow.IsTypingMistake("Could not sign in just now. Please try again.")
              && !LoginWindow.IsTypingMistake("Google sign-in failed. Please try again or contact support. (E6-502)"),
            "a disabled account, a lockout and app failures are still real problems");

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "client error reporter: all passed" : $"client error reporter: {failed} FAILED");
        return failed;
    }
}
