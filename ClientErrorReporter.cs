using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace InterviewCopilot
{
    /// <summary>
    /// Tells the server, quietly, that something broke on this computer.
    ///
    /// Added 2026-10-01. A new person's first launch showed "Replysis recovered from an unexpected problem" on a
    /// PC nobody could look at, and the only record was a log file on that machine. Every new computer was a new
    /// unknown, found one at a time by somebody photographing a screen.
    ///
    /// It sends the app version, the Windows version, the kind of fault, a trimmed message and the METHOD NAMES
    /// from the stack. No account, address, file path, answer or resume: the server strips emails and user names
    /// from paths as well, and keeps the report in its log only. It never shows the person anything, never waits
    /// for a reply, sends at most a few a run, and never twice for the same fault.
    /// </summary>
    internal static class ClientErrorReporter
    {
        internal const int MaxPerRun = 6;
        /// <summary>Problems (not crashes) a person ran into. Each kind once per run, at most this many kinds.</summary>
        internal const int MaxProblemsPerRun = 40;
        private static readonly HashSet<string> _problemsSeen = new();

        private static readonly HashSet<string> _seen = new();
        private static int _sent;

        private static readonly Regex FrameName = new(@"^\s*at\s+([^\s(]+)", RegexOptions.Compiled);
        private static readonly Regex WindowsPath = new(@"(?i)\b[a-z]:\\[^\r\n\t\""<>|]+", RegexOptions.Compiled);
        private static readonly Regex Email = new(@"\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex BearerOrToken = new(@"(?i)\b(bearer|token|api[_-]?key|password)\s*[:=]?\s*[^\s,;]+", RegexOptions.Compiled);
        private static readonly Regex Jwt = new(@"\beyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\b", RegexOptions.Compiled);

        /// <summary>The method names from a stack trace, innermost first, and nothing else (no paths, no line text).</summary>
        internal static string Frames(string? stackTrace, int max = 8)
        {
            if (string.IsNullOrEmpty(stackTrace)) return "";
            var names = new List<string>();
            foreach (string line in stackTrace.Split('\n'))
            {
                var m = FrameName.Match(line);
                if (!m.Success) continue;
                names.Add(m.Groups[1].Value);
                if (names.Count >= max) break;
            }
            return string.Join(" < ", names);
        }

        /// <summary>One fault is one fingerprint: its type and where it came from. Used to send each only once a run.</summary>
        internal static string Fingerprint(Exception ex) =>
            ex.GetType().Name + "|" + Frames(ex.StackTrace, 2);

        internal static string SanitizeMessage(string? message)
        {
            string safe = message ?? "";
            safe = WindowsPath.Replace(safe, "[path]");
            safe = Email.Replace(safe, "[email]");
            safe = BearerOrToken.Replace(safe, "$1 [redacted]");
            safe = Jwt.Replace(safe, "[token]");
            return safe.Length > 200 ? safe[..200] : safe;
        }

        /// <summary>Whether this fault should be sent now. At most <see cref="MaxPerRun"/>, each fault once.</summary>
        internal static bool ShouldSend(string fingerprint)
        {
            lock (_seen)
            {
                if (_sent >= MaxPerRun) return false;
                if (!_seen.Add(fingerprint)) return false;
                _sent++;
                return true;
            }
        }

        /// <summary>
        /// A problem that is not a crash but stops the app working for this person: no microphone, a silent or
        /// blocked microphone, no computer sound, nothing heard. These used to reach only the local log, so the
        /// admin portal never showed that a tester in India had no microphone (2026-10-19). Same endpoint, same
        /// privacy rules as a crash (no account, no paths), each kind once per run.
        /// </summary>
        /// <summary>A short, stable id from free text, so the same problem groups together in admin.</summary>
        internal static string Slug(string text)
        {
            string t = System.Text.RegularExpressions.Regex.Replace((text ?? "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            return t.Length > 48 ? t[..48] : t;
        }

        // The engine's own setup lines (which microphone and speaker it found, Windows' error text), kept so a problem
        // report says WHY, not only what. Before this a laptop reported "microphone could not be opened" and the cause
        // stayed in its local log, out of reach (2026-10-21). Allowlist only: never a line that can carry speech or an
        // answer, so nothing a person said leaves their computer.
        private static readonly Queue<string> _engineTail = new();
        private static readonly string[] TechWords = { "MIC", "SYSTEM AUDIO", "WASAPI", "loopback", "VB-Cable", "FATAL",
            "WARNING", "failed", "error", "device", "MODE", "Deepgram", "connection", "NO_MICROPHONE", "ENGINE", "PROVIDER", "STEALTH",
            "STATUS:" };
        private static readonly string[] SpeechWords = { "words were", "DEBUG", "FINAL", "PARTIAL", "segment", "said" };

        // Counted, not kept line by line. The engine prints a mic level several times a second, and every one of the 14
        // "nothing heard" reports from customers (2026-11-04 to 26) was 40 of these and nothing else, so none said whether
        // speech recognition was online or had returned anything.
        private static readonly System.Text.RegularExpressions.Regex MicLevel = new(
            @"^>>> (?:MIC SIGNAL DETECTED: amp=(?<loud>\d+)|mic ambient amp=(?<quiet>\d+))", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex Recognised = new(
            @"^>>> (?<kind>FINAL|PARTIAL) received \(\d+ chars\)$", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static int _micLoud, _micQuiet, _micLoudest, _micLast, _partials, _finals, _turns;

        internal static void NoteEngineLine(string line)
        {
            try
            {
                if (string.IsNullOrEmpty(line) || !line.StartsWith(">>>", StringComparison.Ordinal)) return;
                if (CountedLine(line)) return;
                bool tech = false;
                foreach (var w in TechWords) if (line.Contains(w, StringComparison.OrdinalIgnoreCase)) { tech = true; break; }
                if (!tech) return;
                foreach (var w in SpeechWords) if (line.Contains(w, StringComparison.OrdinalIgnoreCase)) return;
                string clean = SanitizeMessage(line.Length > 240 ? line[..240] : line);
                lock (_engineTail)
                {
                    _engineTail.Enqueue(clean);
                    while (_engineTail.Count > 40) _engineTail.Dequeue();
                }
            }
            catch { }
        }

        /// <summary>"STEALTH: on" or "STEALTH: OFF in Settings", set by the main window and put at the top of every report.</summary>
        internal static string StealthState = "";

        /// <summary>A mic level, a recognised piece (its length only) or a turn: counted, and true so it is not kept as a line.</summary>
        private static bool CountedLine(string line)
        {
            lock (_engineTail)
            {
                if (line.StartsWith(">>> ENGINE BUILD:", StringComparison.Ordinal))
                {
                    _micLoud = _micQuiet = _micLoudest = _micLast = _partials = _finals = _turns = 0;   // a new engine, new counts
                    return false;
                }
                var m = MicLevel.Match(line);
                if (m.Success)
                {
                    bool loud = m.Groups["loud"].Success;
                    int amp = int.TryParse(loud ? m.Groups["loud"].Value : m.Groups["quiet"].Value, out int a) ? a : 0;
                    if (loud) _micLoud++; else _micQuiet++;
                    _micLoudest = Math.Max(_micLoudest, amp);
                    _micLast = amp;
                    return true;
                }
                var r = Recognised.Match(line);
                if (r.Success)
                {
                    if (r.Groups["kind"].Value == "FINAL") _finals++; else _partials++;
                    return true;
                }
                if (line.StartsWith(">>> TURN CONF ", StringComparison.Ordinal)) { _turns++; return true; }
                return false;
            }
        }

        internal static string EngineTail()
        {
            lock (_engineTail)
            {
                string counts = $">>> HEARD SO FAR: mic loud {_micLoud} times, quiet {_micQuiet}, loudest {_micLoudest}, last {_micLast}; " +
                                $"{_partials} partial and {_finals} final transcripts, {_turns} turns";
                return _engineTail.Count == 0 ? counts : string.Join(" | ", _engineTail) + " | " + counts;
            }
        }

        internal static void ReportProblem(string source, string kind, string message)
        {
            // The diary gets the kind only, never the message (see ActivityDiary).
            ActivityDiary.ProblemShown(kind);
#if DEBUG
            return;
#else
            try
            {
                lock (_problemsSeen)
                {
                    if (_problemsSeen.Count >= MaxProblemsPerRun || !_problemsSeen.Add(kind)) return;
                }
                string version = "";
                try { version = FileVersionInfo.GetVersionInfo(Environment.ProcessPath ?? "").ProductVersion ?? ""; } catch { }
                var payload = new
                {
                    version,
                    os = $"{Environment.OSVersion.Version} {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}",
                    source,
                    type = "Problem." + kind,
                    message = SanitizeMessage(message),
                    frames = "",
                    // Stealth first, always: a copy with stealth off was invisible from admin (2026-10-22).
                    detail = (StealthState.Length > 0 ? ">>> " + StealthState + " | " : "") + EngineTail(),
                    // Who it happened to, so admin can tell one customer's report from another's (owner, 2026-10-22).
                    user = UserSession.Email ?? "",
                };
                Post(payload);
            }
            catch { }
#endif
        }

        private static void Post(object payload)
        {
            string url = SettingsWindow.GetBackendUrl().TrimEnd('/') + "/api/v1/diagnostics/client-error";
            _ = Task.Run(async () =>
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    using var req = new HttpRequestMessage(HttpMethod.Post, url)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
                    };
                    using var _ = await SharedHttpClient.HttpShort.SendAsync(req, cts.Token).ConfigureAwait(false);
                }
                catch { }
            });
        }

        /// <summary>
        /// Sends a crash report in the background. The returned task finishes when the send does (at most 5 s), so the fatal
        /// path, where the process ends as soon as its handler returns, can wait a moment for it (bug round 39).
        /// </summary>
        internal static Task Report(string source, Exception? ex)
        {
#if DEBUG
            return Task.CompletedTask;   // a developer build does not report to the live server
#else
            if (ex == null) return Task.CompletedTask;
            try
            {
                if (!ShouldSend(Fingerprint(ex))) return Task.CompletedTask;

                string version = "";
                try { version = FileVersionInfo.GetVersionInfo(Environment.ProcessPath ?? "").ProductVersion ?? ""; } catch { }

                var payload = new
                {
                    version,
                    os = $"{Environment.OSVersion.Version} {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}",
                    source,
                    type = ex.GetType().FullName ?? ex.GetType().Name,
                    message = SanitizeMessage(ex.Message),
                    frames = Frames(ex.StackTrace),
                };
                string url = SettingsWindow.GetBackendUrl().TrimEnd('/') + "/api/v1/diagnostics/client-error";

                return Task.Run(async () =>
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        using var req = new HttpRequestMessage(HttpMethod.Post, url)
                        {
                            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
                        };
                        using var _ = await SharedHttpClient.HttpShort.SendAsync(req, cts.Token).ConfigureAwait(false);
                    }
                    catch { /* a report that cannot be sent is not worth a second fault */ }
                });
            }
            catch { /* reporting must never itself crash the handler */ }
            return Task.CompletedTask;
#endif
        }
    }
}
