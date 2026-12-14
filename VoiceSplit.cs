using System;
using System.Collections.Generic;
using System.Linq;

namespace InterviewCopilot
{
    /// <summary>
    /// Two people on one microphone: a phone call on speaker next to the laptop.
    ///
    /// The owner's real interview, 2026-12-14: the recruiter called his phone, on speaker, so her voice and his both
    /// reached the laptop mic. The engine tells the interviewer from the candidate by which side the sound came from (the
    /// computer or the mic), so it saw one person. Before a restart the app answered nothing; after it, everything,
    /// including the candidate asking about next steps, and his own words filled the screen while he answered.
    ///
    /// The speech service now labels each mic turn with the voice that said most of it (">>> SOURCE candidate voice=1
    /// words=9"). This learns which voice is the candidate during the call:
    ///   - the voice whose question the app answered is the interviewer, so the other voice is the candidate
    ///     (greetings and small talk teach nothing: a candidate picking up with "Hello?" is not the interviewer);
    ///   - the voice that reads the answer on screen aloud is the candidate (certain, and it overrides).
    /// Once one is known, the other mic voice is the interviewer: shown and answered. The candidate's voice is neither.
    /// Once both are known, a third voice number counts as nobody: held off the screen, and never teaches anything.
    ///
    /// Measured by streaming two one-mic phone-speaker recordings through the real engine (2026-12-14):
    ///   - a turn's final label is right; the labels on words still being spoken lag one speaker behind, so nothing here
    ///     uses them, and while the split is on, new words are shown only once the turn has ended as the interviewer's;
    ///   - a turn of one or two words ("Sure.", "Yes.", "Good.") carries the previous speaker's label, so it counts for
    ///     nothing (Auto never answers such a bit anyway);
    ///   - a stray third number appeared once, on two words.
    ///
    /// Off, so everything works exactly as before, when:
    ///   - only one voice has spoken on the mic on this connection (practising alone, owner: "what if I only ask the
    ///     question and only speak the answer Replysis gives?");
    ///   - the same voice both asked a question that was answered and read an answer aloud (practising alone, even if the
    ///     service splits one person into two voices);
    ///   - the interviewer was heard on the computer in the last ten minutes (an ordinary Zoom or Teams call, where the
    ///     side the sound came from already tells them apart);
    ///   - nothing carries voice labels (Flux, or an older engine).
    /// Voice numbers start again on every speech connection (">>> VOICES NEW"), and so does what was learned.
    /// </summary>
    internal sealed class VoiceSplit
    {
        /// <summary>Fewer words than this and a turn's voice label is not trusted.</summary>
        public const int TrustedWords = 3;

        /// <summary>A voice counts as a person after this many trusted turns. One: with two, the candidate's first answer was
        /// already on screen before the split turned on. A stray number was only ever seen on a short bit, which is not
        /// trusted, and practising alone turns the split off at the first answer read aloud.</summary>
        public const int TurnsToCount = 1;

        private static readonly TimeSpan ComputerQuiet = TimeSpan.FromMinutes(10);

        public Func<DateTime> Clock = () => DateTime.UtcNow;

        // Voice numbers known to be each person's. One person can get two numbers (the streamed test call gave the
        // candidate's greeting one number and the rest of the call another), so these are sets.
        private readonly HashSet<int> _interviewers = new();
        private readonly HashSet<int> _candidates = new();   // read an answer aloud: certain
        private bool _solo;
        private bool _hold;
        private DateTime _computerUtc = DateTime.MinValue;
        private readonly Dictionary<int, int> _turns = new();
        private readonly HashSet<int> _answered = new();
        private bool _twoVoices;
        // The engine's lines arrive on its reader thread and the screen asks on the UI thread.
        private readonly object _gate = new();

        /// <summary>The voice of the last mic turn when it was trusted; null for a short bit or a computer-sound turn.</summary>
        public int? LastVoice { get { lock (_gate) return _lastVoice; } }
        private int? _lastVoice;

        /// <summary>Two voices have each said a trusted turn on the mic.</summary>
        public bool TwoVoices { get { lock (_gate) return _twoVoices; } }

        /// <summary>The split decides who spoke: two voices on the mic, no interviewer on the computer, not one person alone.</summary>
        public bool Active { get { lock (_gate) return ActiveNow; } }
        private bool ActiveNow => !_solo && _twoVoices && Clock() - _computerUtc > ComputerQuiet;

        private bool Learned => _interviewers.Count > 0 || _candidates.Count > 0;

        /// <summary>On, and nothing learned yet: a question from either voice may be the interviewer's, so none is held back.</summary>
        public bool Unsure { get { lock (_gate) return ActiveNow && !Learned; } }

        /// <summary>On and learned: a mic voice is known to be the interviewer's or the candidate's, so an interviewer is on.</summary>
        public bool Sure { get { lock (_gate) return ActiveNow && Learned; } }

        /// <summary>On and learned, and the words since the last turn are not yet known to be the interviewer's.</summary>
        public bool HoldDisplay { get { lock (_gate) return ActiveNow && Learned && _hold; } }

        public bool Solo { get { lock (_gate) return _solo; } }

        public void Reset()
        {
            lock (_gate)
            {
                _interviewers.Clear(); _candidates.Clear(); _solo = false; _hold = false;
                _turns.Clear(); _answered.Clear(); _lastVoice = null; _twoVoices = false;
            }
            // The time the computer last spoke is kept: a new connection is still the same call.
        }

        /// <summary>The engine's SOURCE line: who by the sound's side and, for a mic turn, its voice and word count.
        /// "candidate voice=1 words=4" gives (candidate, 1, 4). A line without a count is taken as trusted.</summary>
        public static (string who, int? voice, int words) Parse(string sourceLine)
        {
            string[] parts = (sourceLine ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string who = parts.Length > 0 ? parts[0] : "unknown";
            int? voice = null;
            int words = TrustedWords;
            foreach (string p in parts)
            {
                if (p.StartsWith("voice=", StringComparison.Ordinal) && int.TryParse(p.AsSpan(6), out int v)) voice = v;
                if (p.StartsWith("words=", StringComparison.Ordinal) && int.TryParse(p.AsSpan(6), out int n)) words = n;
            }
            return (who, voice, words);
        }

        /// <summary>New words arrived: whose they are is known only when the turn ends.</summary>
        public void Heard() { lock (_gate) _hold = true; }

        /// <summary>A turn ended. Returns who said it: as the engine said or, with the split on, by voice ("unknown" for a
        /// short bit, whose label cannot be trusted).</summary>
        public string TurnEnded(string heardFrom, int? voice, int words)
        {
            lock (_gate)
            {
                _lastVoice = null;
                if (heardFrom == "interviewer") { _computerUtc = Clock(); _hold = false; return heardFrom; }
                if (heardFrom != "candidate" || voice is not int v) return heardFrom;
                if (words < TrustedWords) return ActiveNow && Learned ? "unknown" : heardFrom;
                _lastVoice = v;
                _turns[v] = _turns.GetValueOrDefault(v) + 1;
                _twoVoices = _turns.Count(kv => kv.Value >= TurnsToCount) >= 2;
                if (!ActiveNow) return heardFrom;
                string who = _candidates.Contains(v) ? "candidate"
                           : _interviewers.Contains(v) ? "interviewer"
                           // A voice not placed yet is the other person, while only one side is known...
                           : _candidates.Count == 0 && _interviewers.Count > 0 ? "candidate"
                           : _interviewers.Count == 0 && _candidates.Count > 0 ? "interviewer"
                           // ...and nobody when both are: a third number, most often one person heard as two.
                           : Learned ? "unknown"
                           : heardFrom;
                if (who == "interviewer") _hold = false;
                return who;
            }
        }

        /// <summary>The voice of the last turn read the answer on screen aloud: it is the candidate. If that same voice had a
        /// question answered, one person is asking and reading: practising alone, and the split stays off.</summary>
        public void ReadBack(int? voice)
        {
            if (voice is not int v) return;
            lock (_gate)
            {
                if (_answered.Contains(v) && !_candidates.Contains(v)) { _solo = true; return; }
                _candidates.Add(v);
                _interviewers.Remove(v);
            }
        }

        /// <summary>The app answered a real question in this voice: it is the interviewer, unless a read-back said otherwise.</summary>
        public void Answered(int? voice)
        {
            if (voice is not int v) return;
            lock (_gate)
            {
                _answered.Add(v);
                if (!_candidates.Contains(v)) _interviewers.Add(v);
            }
        }
    }
}
