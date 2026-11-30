using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace InterviewCopilot
{
    /// <summary>One thing that really happened, in the candidate's own words: a project, a conflict, a failure, a win.</summary>
    internal sealed record Story(string Id, string Title, string Text, DateTime UpdatedUtc)
    {
        public static Story New(string title, string text) =>
            new(Guid.NewGuid().ToString("N"), (title ?? "").Trim(), (text ?? "").Trim(), DateTime.UtcNow);
    }

    internal sealed record StoryHit(Story Story, float Score);

    /// <summary>
    /// The candidate's stories, kept on this computer, and the search that picks the one or two that fit a question.
    ///
    /// Hybrid search (owner, 2026-11-29: "hybrid RAG"): a dense meaning score and a sparse word score together, because
    /// each misses what the other catches. Meaning (StoryEmbedder, per sentence and for the whole story) finds "a time
    /// you disagreed with a colleague" in a story that never says "disagree", and exact terms like "Kafka"; the
    /// interview-theme word families below find "your biggest mistake" in a story about an outage, which meaning alone
    /// missed. Tuned on 18 question and story pairs: all 18 right, including 6 unrelated questions given no story, where
    /// meaning alone picked 5 of 8 and gave a story to an unrelated question.
    ///
    /// Everything runs in memory in well under a millisecond for a few dozen stories, at the moment the prompt is built,
    /// so it adds nothing a candidate could feel. Nothing here touches the network.
    /// </summary>
    internal static class StoryBank
    {
        public const int MaxStories = 60;
        public const int MaxStoryChars = 2_000;
        /// <summary>The most story text one question can carry: the prompt's size is part of the answer's speed.</summary>
        public const int MaxPromptChars = 1_600;
        public const float MinScore = 0.32f;

        private static readonly object Gate = new();
        private static List<Story> _stories = new();
        private static StoryIndex _index = StoryIndex.Build(Array.Empty<Story>(), null);
        private static string? _pathOverride;

        public static string FilePath => _pathOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InterviewCopilot", "story-bank.json");

        public static IReadOnlyList<Story> Stories { get { lock (Gate) return _stories.ToList(); } }

        public static event Action? Changed;

        // Whether the saved stories have been read yet. Until they have, what is in memory is not the candidate's stories,
        // so nothing may be saved: the stories window opened in the first moments after start showed none, and closing it
        // wrote that empty list over the real file (overnight round 1, 2026-11-29, proved by a test before the fix).
        private static volatile bool _loaded;
        private static TaskCompletionSource _whenLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public static bool IsLoaded => _loaded;
        public static Task WhenLoaded => _whenLoaded.Task;

        /// <summary>Reads the saved stories and builds the index off the UI thread, so the first question pays for nothing.</summary>
        public static Task LoadAsync() => Task.Run(() =>
        {
            List<Story> loaded = new();
            try
            {
                if (File.Exists(FilePath))
                {
                    // Encrypted for this Windows user, like saved resumes: these are personal accounts of real work.
                    var file = JsonSerializer.Deserialize<StoryFile>(SecureDataProtector.ReadProtectedFile(FilePath));
                    loaded = (file?.Stories ?? new()).Where(s => !string.IsNullOrWhiteSpace(s.Text)).Take(MaxStories).ToList();
                }
            }
            catch (Exception ex)
            {
                // Cannot be read here (damaged, or encrypted for another Windows account). Kept aside under another name
                // rather than overwritten by the next save, so it can still be recovered.
                try
                {
                    string aside = Path.Combine(Path.GetDirectoryName(FilePath)!,
                        Path.GetFileNameWithoutExtension(FilePath) + $".unreadable-{DateTime.Now:yyyyMMdd-HHmmss}" + Path.GetExtension(FilePath));
                    File.Move(FilePath, aside);
                    DebugWindow.Log("STORIES", $"The story file could not be read ({ex.GetType().Name}); kept aside as {Path.GetFileName(aside)}.");
                }
                catch { /* left where it is; a later save still replaces only what could not be read */ }
            }
            Apply(loaded, save: false);
            _loaded = true;
            _whenLoaded.TrySetResult();
        });

        public static void Save(IEnumerable<Story> stories)
        {
            if (!_loaded)
            {
                DebugWindow.Log("STORIES", "Not saved: the saved stories have not been read yet.");
                return;
            }
            Apply(stories.ToList(), save: true);
        }

        /// <summary>For tests: use these stories, and write to this file instead of the real one.</summary>
        internal static void UseForTests(IEnumerable<Story> stories, string? path = null, bool loaded = true)
        {
            _pathOverride = path;
            Apply(stories.ToList(), save: false);
            _loaded = loaded;
            if (loaded) _whenLoaded.TrySetResult();
            else if (_whenLoaded.Task.IsCompleted) _whenLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private static void Apply(List<Story> stories, bool save)
        {
            var clean = stories
                .Where(s => !string.IsNullOrWhiteSpace(s.Text))
                .Select(s => s with
                {
                    Title = Cap(s.Title, 120),
                    Text = Cap(s.Text, MaxStoryChars),
                })
                .Take(MaxStories)
                .ToList();
            var index = StoryIndex.Build(clean, StoryEmbedder.Default);
            lock (Gate) { _stories = clean; _index = index; }
            if (save)
                SecureDataProtector.WriteProtectedFile(FilePath, JsonSerializer.Serialize(new StoryFile { Stories = clean }));
            Changed?.Invoke();
        }

        /// <summary>
        /// The stories that fit this question, best first; none when nothing fits well enough. The person's own stories come
        /// first; when none fits, the work described in their resume is searched the same way.
        /// </summary>
        public static IReadOnlyList<StoryHit> Search(string question)
        {
            StoryIndex index, resume;
            lock (Gate) { index = _index; resume = _resumeIndex; }
            var hits = index.Search(question);
            return hits.Count > 0 ? hits : resume.Search(question);
        }

        // ── The resume as stories (2026-11-29) ───────────────────────────────────────────────────────────────────────
        // Most people will never type a story. Without one, a behavioural answer was invented whole ("a teammate wanted to
        // cache every request in Redis..."), because the resume sat in the prompt as a list of facts and nothing pointed the
        // answer at one real piece of work. Each piece of work the resume describes is now searchable like a story, so
        // "tell me about a challenging project" is told from a real line of the resume.
        private static StoryIndex _resumeIndex = StoryIndex.Build(Array.Empty<Story>(), null);
        private static string _resumeText = "";

        public static void SetResume(string? resumeText)
        {
            string text = resumeText ?? "";
            lock (Gate) { if (string.Equals(text, _resumeText, StringComparison.Ordinal)) return; }
            var index = StoryIndex.Build(ResumeStories(text), StoryEmbedder.Default);
            lock (Gate) { _resumeText = text; _resumeIndex = index; }
        }

        private static readonly Regex BulletRx = new(@"^\s*(?:[•●▪◦\-\*–·]|\d{1,2}[.)])\s*", RegexOptions.Compiled);

        /// <summary>
        /// The pieces of work a resume describes: its bullet points (a line wrapped by the PDF is joined back on), each under
        /// the heading above it. A resume with no bullets gives its longer sentences that say what was done.
        /// </summary>
        internal static List<Story> ResumeStories(string resume)
        {
            var items = new List<(string Heading, string Text)>();
            string heading = "";
            string? current = null;
            void Flush() { if (current != null) { items.Add((heading, current.Trim())); current = null; } }
            foreach (string raw in (resume ?? "").Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) { Flush(); continue; }
                if (BulletRx.IsMatch(line) && line.Length > 2)
                {
                    Flush();
                    current = BulletRx.Replace(line, "");
                    continue;
                }
                int words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                bool looksLikeHeading = words <= 8 && !line.EndsWith('.') ;
                if (current != null && !looksLikeHeading && !current.TrimEnd().EndsWith('.'))
                {
                    current += " " + line;   // the PDF wrapped this bullet onto the next line
                    continue;
                }
                Flush();
                if (looksLikeHeading) heading = line.Length > 70 ? line[..70] : line;
                else items.Add((heading, line));
            }
            Flush();

            bool hadBullets = items.Count(i => WordCount(i.Text) >= 8) >= 3;
            var stories = new List<Story>();
            foreach (var (h, t) in items)
            {
                int n = WordCount(t);
                if (n < 8 || n > 90) continue;
                // Without bullets, only sentences that say what was done (a past-tense verb) are work, not a summary.
                if (!hadBullets && !Regex.IsMatch(t, @"\b\w{3,}ed\b", RegexOptions.IgnoreCase)) continue;
                stories.Add(new Story($"resume-{stories.Count + 1}", string.IsNullOrWhiteSpace(h) ? "From the resume" : h, t, DateTime.MinValue));
                if (stories.Count >= 40) break;
            }
            return stories;
        }

        private static int WordCount(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

        private static string Cap(string s, int max)
        {
            s = (s ?? "").Trim();
            return s.Length <= max ? s : s[..max].TrimEnd();
        }

        private sealed class StoryFile
        {
            public int Version { get; set; } = 1;
            public List<Story> Stories { get; set; } = new();
        }
    }

    /// <summary>The searchable form of the stories. Built once per change; read-only afterwards, so it is safe to share.</summary>
    internal sealed class StoryIndex
    {
        private sealed record Entry(Story Story, float[]? Whole, List<float[]> Sentences, Dictionary<string, int> Themes, HashSet<string> Words);

        private readonly List<Entry> _entries;
        private readonly StoryEmbedder? _embedder;

        private StoryIndex(List<Entry> entries, StoryEmbedder? embedder) { _entries = entries; _embedder = embedder; }

        public int Count => _entries.Count;

        public static StoryIndex Build(IReadOnlyList<Story> stories, StoryEmbedder? embedder)
        {
            var entries = new List<Entry>(stories.Count);
            foreach (var s in stories)
            {
                string full = string.IsNullOrWhiteSpace(s.Title) ? s.Text : s.Title + ". " + s.Text;
                var sentences = new List<float[]>();
                if (embedder != null)
                    foreach (string sentence in Sentences(full))
                        sentences.Add(embedder.Embed(sentence));
                entries.Add(new Entry(s, embedder?.Embed(full), sentences, Themes(full), ContentWords(full)));
            }
            return new StoryIndex(entries, embedder);
        }

        public IReadOnlyList<StoryHit> Search(string question)
        {
            if (_entries.Count == 0 || string.IsNullOrWhiteSpace(question)) return Array.Empty<StoryHit>();
            float[]? q = _embedder?.Embed(question);
            var qThemes = Themes(question);
            var qWords = ContentWords(question);

            // Weights and threshold tuned on 18 recorded question and story pairs (2026-11-29), all 18 right. An exact
            // word score was tried and dropped: it pulled "a production incident you caused" to a story that says "no
            // incidents", and the meaning side already finds exact terms such as "Kafka" (0.70 on its own sentence).
            var scored = new List<StoryHit>(_entries.Count);
            foreach (var e in _entries)
            {
                float theme = ThemeCosine(qThemes, e.Themes);
                float score;
                if (q != null && e.Whole != null)
                {
                    float whole = StoryEmbedder.Cosine(q, e.Whole);
                    float best = e.Sentences.Count == 0 ? whole : e.Sentences.Max(v => StoryEmbedder.Cosine(q, v));
                    score = 0.5f * best + 0.5f * whole + 0.45f * theme;
                }
                else
                {
                    // No model file: themes and shared words, scaled to the same threshold.
                    float words = qWords.Count == 0 ? 0f : (float)qWords.Count(e.Words.Contains) / qWords.Count;
                    score = 0.6f * theme + 0.4f * words;
                }
                scored.Add(new StoryHit(e.Story, score));
            }

            // Best first; ties broken by the story id so the same question always builds the same prompt.
            scored.Sort((a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score) : string.CompareOrdinal(a.Story.Id, b.Story.Id));
            var hits = new List<StoryHit>(2);
            if (scored[0].Score < StoryBank.MinScore) return hits;
            hits.Add(scored[0]);
            // A second story only when it fits nearly as well: two half-fitting examples make a muddled answer.
            if (scored.Count > 1 && scored[1].Score >= StoryBank.MinScore + 0.15f && scored[1].Score >= 0.9f * scored[0].Score)
                hits.Add(scored[1]);
            return hits;
        }

        // ── Interview themes: the families of words a behavioural question and a story about it tend to use ───────────
        // Whole words, listed with their usual forms rather than stemmed: "down" is not here because "wrote down" is not
        // an outage, and stemming made that kind of mistake.
        private static readonly Dictionary<string, HashSet<string>> ThemeWords = new()
        {
            ["conflict"] = Set("conflict conflicts disagree disagreed disagreement disagreements argument argued argue pushback tension clash clashed difficult coworker colleague colleagues teammate teammates stakeholder stakeholders"),
            ["failure"] = Set("failure failures fail failed mistake mistakes error errors incident incidents outage outages downtime broke broken bug bugs postmortem rollback regret wrong"),
            ["leadership"] = Set("lead led leading leader leadership mentor mentored mentoring managed manage managing owned ownership drove"),
            ["learning"] = Set("learn learned learnt learning quickly new technology picked ramp taught studied course"),
            ["pressure"] = Set("deadline deadlines pressure tight urgent stress stressful overtime crunch"),
            ["success"] = Set("proud achievement accomplishment accomplished impact success successful win result results"),
            ["change"] = Set("migration migrate migrated migrating moved cloud aws azure gcp eks kubernetes modernize modernized rewrite rewrote upgrade upgraded"),
            ["performance"] = Set("performance latency slow faster optimize optimized optimise optimised speed throughput lag scale scaled scaling bottleneck"),
            ["teamwork"] = Set("team teams collaborate collaborated collaboration together cross-functional helped support supported"),
            ["customer"] = Set("customer customers client clients user users complaint complaints escalation escalated"),
            ["ambiguity"] = Set("ambiguous ambiguity unclear uncertain uncertainty vague requirements changing"),
            ["initiative"] = Set("initiative proactive volunteered beyond improved improve improvement automated automate"),
            ["feedback"] = Set("feedback criticism criticised criticized review reviews constructive"),
            ["communication"] = Set("explain explained communicate communicated communication presentation presented non-technical"),
            ["priorities"] = Set("prioritize prioritise prioritized priorities priority tradeoff trade-off tradeoffs juggle juggled"),
            // "fixed", "leak", "crashed", "heap dumps": how a resume says it (resume stories, 2026-11-29).
            ["debugging"] = Set("debug debugged debugging root cause investigate investigated troubleshoot troubleshooting diagnose diagnosed " +
                                "fixed fix leak leaks crash crashed crashes heap dump dumps profiled profiling traced"),
        };

        private static HashSet<string> Set(string words) => new(words.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

        private static readonly Regex WordRx = new(@"[a-z0-9][a-z0-9+#.\-]*", RegexOptions.Compiled);

        private static IEnumerable<string> Words(string text) =>
            WordRx.Matches((text ?? "").ToLowerInvariant()).Select(m => m.Value.TrimEnd('.', '-'));

        internal static Dictionary<string, int> Themes(string text)
        {
            var found = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string w in Words(text))
                foreach (var (theme, words) in ThemeWords)
                    if (words.Contains(w)) found[theme] = found.TryGetValue(theme, out int n) ? n + 1 : 1;
            return found;
        }

        private static float ThemeCosine(Dictionary<string, int> a, Dictionary<string, int> b)
        {
            if (a.Count == 0 || b.Count == 0) return 0f;
            double dot = 0, na = 0, nb = 0;
            foreach (var (k, v) in a) { na += v * v; if (b.TryGetValue(k, out int w)) dot += v * w; }
            foreach (var v in b.Values) nb += v * v;
            return (float)(dot / (Math.Sqrt(na) * Math.Sqrt(nb)));
        }

        // Words that say nothing about which story fits: question scaffolding and everyday glue.
        private static readonly HashSet<string> StopWords = Set(
            "the a an and or but of to in on for with that this these those it its is are was were be been being am " +
            "i me my we us our you your they them their he she his her from at by as so if then than there here out up " +
            "about tell describe give example examples can could would should will do does did done have has had how what " +
            "why when where which who whom time times one two any some more most much very just also like get got make made " +
            "please explain walk through share talk experience worked work working into over again ever");

        internal static HashSet<string> ContentWords(string text)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string w in Words(text))
            {
                if (w.Length < 3 && !w.Any(char.IsDigit) && w != "go" && w != "c#" ) continue;
                if (StopWords.Contains(w)) continue;
                set.Add(Stem(w));
            }
            return set;
        }

        private static string Stem(string w)
        {
            if (w.Length > 5 && w.EndsWith("ing", StringComparison.Ordinal)) return w[..^3];
            if (w.Length > 4 && w.EndsWith("ed", StringComparison.Ordinal)) return w[..^2];
            if (w.Length > 4 && w.EndsWith("es", StringComparison.Ordinal)) return w[..^2];
            if (w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal)) return w[..^1];
            return w;
        }

        internal static IEnumerable<string> Sentences(string text) =>
            Regex.Split(text ?? "", @"(?<=[.!?])\s+|\n+").Select(s => s.Trim()).Where(s => s.Length > 0);
    }
}
