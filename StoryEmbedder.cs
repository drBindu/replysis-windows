using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace InterviewCopilot
{
    /// <summary>
    /// Turns a piece of text into 256 numbers that describe what it is about, so a question and a story can be compared by
    /// meaning rather than by shared words. The model is minishlab/potion-base-8M (MIT, see Assets/storybank), a "static"
    /// model: every word piece has a fixed vector and a text is their average. No neural network runs, so it takes
    /// microseconds, works offline, and the story text never leaves the computer for this.
    ///
    /// The tokenizer reproduces the model's own (BERT uncased WordPiece) exactly; StoryBankTests checks the word piece ids
    /// and the vectors against golden values produced by the reference tokenizer in Python.
    /// The file is the model shrunk to 8-bit numbers with one scale per row: 7.7 MB instead of 30, 99.996% the same.
    /// </summary>
    internal sealed class StoryEmbedder
    {
        public const int Dims = 256;

        private readonly Dictionary<string, int> _vocab;
        private readonly float[] _scales;
        private readonly sbyte[] _weights;
        private readonly int _unk;

        private StoryEmbedder(Dictionary<string, int> vocab, float[] scales, sbyte[] weights)
        {
            _vocab = vocab; _scales = scales; _weights = weights;
            _unk = vocab.TryGetValue("[UNK]", out int u) ? u : -1;
        }

        private static readonly Lazy<StoryEmbedder?> Shared = new(() =>
        {
            try { return Load(Path.Combine(AppContext.BaseDirectory, "Assets", "storybank")); }
            catch { return null; }
        });

        /// <summary>The model shipped with the app, or null if its files are missing (the search then uses words alone).</summary>
        public static StoryEmbedder? Default => Shared.Value;

        public static StoryEmbedder Load(string folder)
        {
            var vocab = new Dictionary<string, int>(32_000, StringComparer.Ordinal);
            int id = 0;
            foreach (string line in File.ReadLines(Path.Combine(folder, "story-vocab.txt"), Encoding.UTF8))
                vocab[line] = id++;

            using var fs = File.OpenRead(Path.Combine(folder, "story-model.bin"));
            using var br = new BinaryReader(fs);
            if (new string(br.ReadChars(4)) != "RXSB") throw new InvalidDataException("not a story model");
            if (br.ReadUInt32() != 1) throw new InvalidDataException("unknown story model version");
            int rows = (int)br.ReadUInt32(), dims = (int)br.ReadUInt32();
            if (dims != Dims || rows != vocab.Count) throw new InvalidDataException("story model does not match its vocabulary");
            var scales = new float[rows];
            for (int r = 0; r < rows; r++) scales[r] = br.ReadSingle();
            byte[] raw = br.ReadBytes(rows * dims);
            if (raw.Length != rows * dims) throw new InvalidDataException("story model is cut short");
            var weights = new sbyte[raw.Length];
            Buffer.BlockCopy(raw, 0, weights, 0, raw.Length);
            return new StoryEmbedder(vocab, scales, weights);
        }

        /// <summary>The average of the text's word piece vectors, scaled to length 1. All zeros for text with no known pieces.</summary>
        public float[] Embed(string text)
        {
            var v = new float[Dims];
            var ids = TokenIds(text);
            if (ids.Count == 0) return v;
            foreach (int t in ids)
            {
                float s = _scales[t];
                int o = t * Dims;
                for (int d = 0; d < Dims; d++) v[d] += _weights[o + d] * s;
            }
            double norm = 0;
            for (int d = 0; d < Dims; d++) norm += v[d] * v[d];
            norm = Math.Sqrt(norm);
            if (norm > 0) for (int d = 0; d < Dims; d++) v[d] = (float)(v[d] / norm);
            return v;
        }

        public static float Cosine(float[] a, float[] b)
        {
            double s = 0;
            for (int d = 0; d < a.Length && d < b.Length; d++) s += a[d] * b[d];
            return (float)s;
        }

        /// <summary>Word piece ids, no special tokens, unknown pieces dropped: what model2vec averages.</summary>
        public List<int> TokenIds(string text)
        {
            var ids = new List<int>();
            foreach (string word in PreTokenize(Normalize(text ?? "")))
                WordPiece(word, ids);
            return ids;
        }

        // ── BertNormalizer: clean_text, handle_chinese_chars, strip accents (follows lowercase), lowercase ──────────────
        internal static string Normalize(string text)
        {
            var sb = new StringBuilder(text.Length + 8);
            foreach (char c in text)
            {
                if (c == '\0' || c == '�' || IsControl(c)) continue;
                if (IsWhitespace(c)) { sb.Append(' '); continue; }
                if (IsChinese(c)) { sb.Append(' ').Append(c).Append(' '); continue; }
                sb.Append(c);
            }
            string decomposed = sb.ToString().Normalize(NormalizationForm.FormD);
            var stripped = new StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) stripped.Append(c);
            return stripped.ToString().ToLowerInvariant();
        }

        // ── BertPreTokenizer: split on whitespace, and every punctuation character is a word of its own ────────────────
        internal static List<string> PreTokenize(string text)
        {
            var words = new List<string>();
            var cur = new StringBuilder();
            void Flush() { if (cur.Length > 0) { words.Add(cur.ToString()); cur.Clear(); } }
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c)) { Flush(); continue; }
                if (IsPunctuation(c)) { Flush(); words.Add(c.ToString()); continue; }
                cur.Append(c);
            }
            Flush();
            return words;
        }

        // ── WordPiece: greedy longest match, "##" for pieces inside a word, a word with no match is one [UNK] ─────────────
        private void WordPiece(string word, List<int> ids)
        {
            if (word.Length > 100) return;   // [UNK], which is dropped
            var pieces = new List<int>();
            int start = 0;
            while (start < word.Length)
            {
                int end = word.Length, found = -1;
                while (start < end)
                {
                    string sub = start > 0 ? "##" + word[start..end] : word[start..end];
                    if (_vocab.TryGetValue(sub, out int pid)) { found = pid; break; }
                    end--;
                }
                if (found < 0) return;   // the whole word is [UNK], which is dropped
                pieces.Add(found);
                start = end;
            }
            foreach (int p in pieces) if (p != _unk) ids.Add(p);
        }

        private static bool IsWhitespace(char c) =>
            c is ' ' or '\t' or '\n' or '\r' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

        private static bool IsControl(char c)
        {
            if (c is '\t' or '\n' or '\r') return false;
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            return cat is UnicodeCategory.Control or UnicodeCategory.Format;
        }

        private static bool IsPunctuation(char c)
        {
            if ((c >= 33 && c <= 47) || (c >= 58 && c <= 64) || (c >= 91 && c <= 96) || (c >= 123 && c <= 126)) return true;
            return CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
                or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
                or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;
        }

        private static bool IsChinese(char c) =>
            (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) || (c >= 0xF900 && c <= 0xFAFF);
    }
}
