using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace InterviewCopilot
{
    /// <summary>
    /// Captures one sound source the way Zoom and Teams do: straight from Windows (WASAPI), on the device
    /// Windows says is the default, and hands it to the speech engine as 16 kHz mono 16-bit through a named
    /// pipe (REPLYSIS_MIC_PIPE / REPLYSIS_SYS_PIPE).
    ///
    /// Why it exists (2026-10-21): the engine used to find the mic and speakers itself through PortAudio, by
    /// walking a list of devices that is different on every laptop. On a customer's laptop every speaker
    /// failed to open (-9996) and the search had nothing left to try. Windows already knows which mic and
    /// speakers the person is using; asking it removes the guessing.
    ///
    /// It follows the default: a headset plugged in, Bluetooth connecting, or a change in Windows sound
    /// settings moves the capture within two seconds, while the engine keeps the same pipe. If anything here
    /// fails at start, TryStart returns null and the engine uses its old capture, so this can never leave a
    /// user with less than before.
    /// </summary>
    internal sealed class NativeAudioFeed : IDisposable
    {
        private const int OutRate = 16000;

        private readonly bool _loopback;
        private readonly string? _preferredName;
        private readonly string _label;
        private readonly NamedPipeServerStream _pipe;
        private readonly object _lock = new();
        private readonly Timer _watch;

        private volatile bool _connected;
        private volatile bool _pipeBroken;
        private volatile bool _disposed;
        private volatile bool _captureStopped;
        private int _watching;

        private IWaveIn? _capture;
        private MMDevice? _device;
        private string? _deviceId;
        private WaveFormat? _format;
        private bool _isFloat;
        private DateTime _lastDataUtc = DateTime.UtcNow;
        private DateTime _lastRestartUtc = DateTime.MinValue;
        private long _lastSoundTicks;

        // Quieter than any voice, louder than a silent stream's dither (16 bit units).
        private const int SoundLevel = 1000;

        /// <summary>When this feed last carried sound (UTC); MinValue until it has. Read from the UI thread.</summary>
        internal DateTime LastSoundUtc
        {
            get { long t = Interlocked.Read(ref _lastSoundTicks); return t == 0 ? DateTime.MinValue : new DateTime(t, DateTimeKind.Utc); }
        }

        // Resampler state, carried across buffers so no sample is lost or doubled at a buffer edge.
        private readonly List<float> _src = new();
        private double _pos;
        private byte[] _out = new byte[8192];

        internal string PipePath { get; }
        internal string DeviceName { get; private set; } = "";

        private NativeAudioFeed(bool loopback, string? preferredName)
        {
            _loopback = loopback;
            _preferredName = preferredName;
            _label = loopback ? "SYSTEM AUDIO" : "MIC";
            string name = $"replysis-{(loopback ? "sys" : "mic")}-{Environment.ProcessId}-{Guid.NewGuid():N}";
            PipePath = @"\\.\pipe\" + name;
            _pipe = CreateEnginePipe(name);
            _ = WaitForEngineAsync();

            try
            {
                StartCapture();   // throws when the device cannot be opened; TryStart turns that into "use the old way"
            }
            catch
            {
                try { _pipe.Dispose(); } catch { }
                throw;
            }
            _watch = new Timer(_ => Watch(), null, 2000, 2000);
        }

        /// <summary>
        /// The pipe the engine reads this source's sound from. Only this Windows user may open it.
        ///
        /// A pipe made without that option gets Windows' default security, which lets Everyone open it for reading,
        /// and pipe names can be listed. On a shared PC (another account signed in, or a remote desktop session)
        /// a program of that other account could connect before the engine and hear the microphone or the
        /// interviewer, while our engine fell back to its old capture without a word (2026-11-07, bug round 18).
        /// </summary>
        internal static NamedPipeServerStream CreateEnginePipe(string name) =>
            new(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 0, 1 << 16);

        /// <summary>The feed, or null when Windows would not give us the device (the engine then captures as before).</summary>
        internal static NativeAudioFeed? TryStart(bool loopback, string? preferredName)
        {
            try
            {
                return new NativeAudioFeed(loopback, preferredName);
            }
            catch (Exception ex)
            {
                Note($">>> NATIVE {(loopback ? "SYSTEM AUDIO" : "MIC")}: could not open ({ex.GetType().Name} 0x{ex.HResult:X8}); " +
                     "the engine uses its old capture.");
                return null;
            }
        }

        private async System.Threading.Tasks.Task WaitForEngineAsync()
        {
            try
            {
                await _pipe.WaitForConnectionAsync().ConfigureAwait(false);
                _connected = true;
            }
            catch { }
        }

        private static void Note(string line)
        {
            DebugWindow.Log("AUDIO", line);
            ClientErrorReporter.NoteEngineLine(line);
        }

        // ── Which device ────────────────────────────────────────────────────────────────────────────

        private static readonly string[] VirtualWords =
            { "cable", "stereo mix", "voicemeeter", "virtual", "wave out mix", "what u hear" };

        // Capture devices that record the computer's own sound, never a voice. Stereo Mix was enabled on a laptop with
        // no microphone, Windows made it the default input, and Replysis listened to it while the person spoke
        // (2026-10-22). Not "virtual" in general: a SteelSeries Sonar virtual mic is a real mic routed through software.
        private static readonly string[] NotAMicWords =
            { "stereo mix", "what u hear", "what you hear", "wave out mix", "wave out", "cable output", "voicemeeter out" };

        internal static bool IsNotAMic(string name)
        {
            foreach (string w in NotAMicWords)
                if (name.Contains(w, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Active capture devices that can hear a voice (Stereo Mix and the like are not counted).</summary>
        internal static uint CountRealMics()
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                uint n = 0;
                foreach (MMDevice d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                    if (!IsNotAMic(d.FriendlyName ?? "")) n++;
                return n;
            }
            catch { return 0; }
        }

        private static bool LooksVirtual(string name)
        {
            foreach (string w in VirtualWords)
                if (name.Contains(w, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // The output device the meeting app is actually playing on, when that is not the Windows default (MeetingAudio).
        private volatile string? _followId;
        private DateTime _meetingSeenUtc = DateTime.MinValue;

        private MMDevice PickDevice(MMDeviceEnumerator en)
        {
            DataFlow flow = _loopback ? DataFlow.Render : DataFlow.Capture;

            if (_loopback && _followId is string follow)
            {
                foreach (MMDevice d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                    if (d.ID == follow) return d;
                _followId = null;   // unplugged: back to the default below
            }

            // A microphone the person chose in Settings is honoured while it is plugged in, unless it is a
            // virtual device: those carry silence unless another app feeds them, which is how a laptop ended
            // up listening to an empty cable.
            if (!_loopback && !string.IsNullOrWhiteSpace(_preferredName) && !LooksVirtual(_preferredName!))
            {
                string want = _preferredName!.Trim();
                foreach (MMDevice d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                {
                    string have = d.FriendlyName ?? "";
                    if (have.StartsWith(want, StringComparison.OrdinalIgnoreCase) ||
                        want.StartsWith(have, StringComparison.OrdinalIgnoreCase))
                        return d;
                }
            }

            // The Windows default, as set in Sound settings. For the mic, never an input that only records the
            // computer's sound.
            foreach (Role role in new[] { Role.Console, Role.Communications, Role.Multimedia })
            {
                try
                {
                    if (!en.HasDefaultAudioEndpoint(flow, role)) continue;
                    MMDevice d = en.GetDefaultAudioEndpoint(flow, role);
                    if (_loopback || !IsNotAMic(d.FriendlyName ?? "")) return d;
                }
                catch { }
            }

            // No usable default: any working device that is not virtual, then anything that can be a mic.
            MMDevice? any = null;
            foreach (MMDevice d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                string n = d.FriendlyName ?? "";
                if (!_loopback && IsNotAMic(n)) continue;
                if (!LooksVirtual(n)) return d;
                any ??= d;
            }
            return any ?? throw new InvalidOperationException("no active " + (_loopback ? "speaker" : "microphone"));
        }

        private string? CurrentDefaultId()
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                return PickDevice(en).ID;
            }
            catch { return null; }
        }

        // Windows' own description of an endpoint: its form factor, and which bus enumerated it (BTHENUM, BTHHFENUM and
        // BTHLEDEVICE are Bluetooth).
        private static readonly PropertyKey FormFactorKey = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);
        private static readonly PropertyKey EnumeratorKey = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);

        /// <summary>speakers, headphones, bluetooth or other, from Windows' form factor and bus. Never the device name.</summary>
        internal static string DeviceType(int? formFactor, string? enumerator)
        {
            if (!string.IsNullOrEmpty(enumerator) && enumerator.StartsWith("BTH", StringComparison.OrdinalIgnoreCase)) return "bluetooth";
            return formFactor switch
            {
                1 => "speakers",
                3 or 5 or 6 => "headphones",   // headphones, headset, handset
                _ => "other",
            };
        }

        private string CurrentDeviceType()
        {
            try
            {
                MMDevice? d;
                lock (_lock) d = _device;
                if (d == null) return "other";
                int? ff = null;
                string? en = null;
                var props = d.Properties;
                try { if (props.Contains(FormFactorKey)) ff = System.Convert.ToInt32(props[FormFactorKey].Value); } catch { }
                try { if (props.Contains(EnumeratorKey)) en = props[EnumeratorKey].Value as string; } catch { }
                return DeviceType(ff, en);
            }
            catch { return "other"; }
        }

        // ── Capture ─────────────────────────────────────────────────────────────────────────────────

        private void StartCapture()
        {
            // The old device is closed OUTSIDE the lock. Closing waits for its capture thread, and that thread may be
            // inside OnData waiting for this lock: holding it here froze audio for good on a device change (review,
            // 2026-10-22). Detaching first means a late callback from the old device is ignored.
            (IWaveIn? oldCapture, MMDevice? oldDevice) = DetachCapture();
            CloseCapture(oldCapture, oldDevice);
            lock (_lock)
            {
                using var en = new MMDeviceEnumerator();
                MMDevice device = PickDevice(en);
                IWaveIn? capture = null;
                try
                {
                    capture = _loopback
                        ? new WasapiLoopbackCapture(device)
                        : new WasapiCapture(device, true, 20);
                    WaveFormat fmt = capture.WaveFormat;

                    _isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                               (fmt is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));
                    if (!_isFloat && fmt.BitsPerSample != 16 && fmt.BitsPerSample != 24 && fmt.BitsPerSample != 32)
                    {
                        capture.Dispose();
                        throw new NotSupportedException($"sample format {fmt.Encoding} {fmt.BitsPerSample} bit");
                    }

                    if (_disposed)
                    {
                        // Shut down while this was opening: never leave a device recording with nobody to stop it.
                        try { capture.Dispose(); } catch { }
                        try { device.Dispose(); } catch { }
                        return;
                    }
                    capture.DataAvailable += OnData;
                    capture.RecordingStopped += OnStopped;
                    _src.Clear();
                    _pos = 0;
                    _format = fmt;
                    _device = device;
                    _deviceId = device.ID;
                    DeviceName = device.FriendlyName ?? "";
                    _captureStopped = false;
                    _lastDataUtc = DateTime.UtcNow;
                    _lastRestartUtc = DateTime.UtcNow;
                    capture.StartRecording();
                    _capture = capture;
                    Note($">>> NATIVE {_label}: listening on \"{DeviceName}\" ({fmt.SampleRate}Hz {fmt.Channels}ch).");
                }
                catch
                {
                    // A device that will not open is tried again every five seconds (Watch), so what this attempt opened
                    // must be let go here, or each try leaks a capture and a device handle.
                    if (capture != null)
                    {
                        capture.DataAvailable -= OnData;
                        capture.RecordingStopped -= OnStopped;
                        try { capture.Dispose(); } catch { }
                    }
                    if (ReferenceEquals(_device, device)) _device = null;
                    try { device.Dispose(); } catch { }
                    throw;
                }
            }
        }

        /// <summary>Takes the current device out of use under the lock; the caller closes it after releasing the lock.</summary>
        private (IWaveIn?, MMDevice?) DetachCapture()
        {
            lock (_lock)
            {
                IWaveIn? old = _capture;
                MMDevice? dev = _device;
                _capture = null;
                _device = null;
                if (old != null)
                {
                    old.DataAvailable -= OnData;
                    old.RecordingStopped -= OnStopped;
                }
                return (old, dev);
            }
        }

        private static void CloseCapture(IWaveIn? old, MMDevice? dev)
        {
            if (old != null)
            {
                try { old.StopRecording(); } catch { }
                try { old.Dispose(); } catch { }
            }
            try { dev?.Dispose(); } catch { }
        }

        private void OnStopped(object? sender, StoppedEventArgs e)
        {
            if (_disposed) return;
            _captureStopped = true;
            if (e.Exception != null)
                Note($">>> NATIVE {_label}: the device stopped ({e.Exception.GetType().Name} 0x{e.Exception.HResult:X8}); reopening.");
        }

        /// <summary>Every two seconds: follow a new Windows default, and reopen a device that stopped.</summary>
        private void Watch()
        {
            if (_disposed) return;
            // Closing a device can outlast the two second timer, and two reopens at once would leave one capture recording
            // with nobody holding it.
            if (Interlocked.Exchange(ref _watching, 1) == 1) return;
            try
            {
                if (_loopback) FollowTheMeeting();
                string? want = CurrentDefaultId();
                bool moved = want != null && want != _deviceId;
                // A microphone that delivers nothing for five seconds has died without saying so (a USB headset
                // on some drivers). A loopback is quiet whenever nothing plays, so it is never judged by this.
                bool silentDeath = !_loopback && DateTime.UtcNow - _lastDataUtc > TimeSpan.FromSeconds(5);
                bool backoffOver = DateTime.UtcNow - _lastRestartUtc > TimeSpan.FromSeconds(5);

                // No capture at all: a move to another device failed to open, and the default then came back, so nothing above
                // is true and the interviewer would go unheard with no notice.
                bool noCapture = want != null && _capture == null;

                if ((moved || _captureStopped || silentDeath || noCapture) && backoffOver)
                {
                    if (moved) Note(_followId != null
                        ? $">>> NATIVE {_label}: moving to the device the meeting plays on."
                        : $">>> NATIVE {_label}: Windows default changed; moving to it.");
                    else if (silentDeath) Note($">>> NATIVE {_label}: no sound packets for 5 s; reopening the device.");
                    try
                    {
                        StartCapture();
                        // The activity diary hears the KIND of device only (speakers, headphones, Bluetooth), never its name.
                        if (moved)
                            ActivityDiary.Track(_loopback ? "audio_output_changed" : "audio_input_changed", ("type", CurrentDeviceType()));
                    }
                    catch (Exception ex)
                    {
                        _lastRestartUtc = DateTime.UtcNow;
                        Note($">>> NATIVE {_label}: reopen failed ({ex.GetType().Name} 0x{ex.HResult:X8}); trying again shortly.");
                    }
                }
            }
            catch { }
            finally { Interlocked.Exchange(ref _watching, 0); }
        }

        /// <summary>
        /// Points the system-audio capture at the output device a meeting app is playing on. Proved on 2026-11-29: questions
        /// played on the laptop speakers while Windows' default was another device were not heard at all, which is what
        /// happens when Zoom or Teams is set to a headset or to Windows' separate default communication device.
        /// </summary>
        private void FollowTheMeeting()
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                string? defaultId = null;
                try { if (en.HasDefaultAudioEndpoint(DataFlow.Render, Role.Console)) defaultId = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console).ID; } catch { }
                var states = new List<MeetingAudio.RenderDevice>();
                foreach (MMDevice d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    bool meeting = false, app = false;
                    float peak = 0;
                    // Released every pass: checked every two seconds, these COM objects otherwise waited for the garbage
                    // collector with their session callbacks still registered (independent review, 2026-11-29).
                    try
                    {
                        var manager = d.AudioSessionManager;
                        var sessions = manager.Sessions;
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            var s = sessions[i];
                            try
                            {
                                if (s.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive) continue;
                                string proc = MeetingAudio.ProcessName((int)s.GetProcessID);
                                if (!MeetingAudio.IsMeetingProcess(proc)) continue;
                                meeting = true;
                                if (MeetingAudio.IsMeetingApp(proc)) app = true;
                                try { peak = Math.Max(peak, s.AudioMeterInformation.MasterPeakValue); } catch { }
                            }
                            finally { try { s.Dispose(); } catch { } }
                        }
                        try { manager.Dispose(); } catch { }
                    }
                    catch { }
                    states.Add(new MeetingAudio.RenderDevice(d.ID, d.FriendlyName ?? "", d.ID == defaultId, meeting, peak, app));
                    try { d.Dispose(); } catch { }
                }

                string current = _deviceId ?? "";
                string? choice = MeetingAudio.ChooseLoopback(current, states);
                string? newFollow = choice == null || choice == defaultId ? null : choice;
                // A browser call can drop its sound stream for a moment between sentences. Leaving the meeting's device for
                // that, then coming back, would restart the capture twice and lose words; only a meeting gone for 20 s is left.
                if (choice != null) _meetingSeenUtc = DateTime.UtcNow;
                if (choice == null && _followId != null && DateTime.UtcNow - _meetingSeenUtc < TimeSpan.FromSeconds(20)) return;
                if (newFollow == _followId) return;
                _followId = newFollow;
                string name = states.Find(s => s.Id == (newFollow ?? defaultId))?.Name ?? "the default";
                Note(newFollow != null
                    ? $">>> NATIVE {_label}: the meeting is playing on \"{name}\"; following it there."
                    : $">>> NATIVE {_label}: back to the Windows default \"{name}\".");
                // For the admin page: how often a meeting plays somewhere other than the default. Never a device name.
                ActivityDiary.Track("audio_followed_meeting", ("to", newFollow != null ? "meeting_device" : "default"));
            }
            catch { /* the default stays in use */ }
        }

        private void OnData(object? sender, WaveInEventArgs e)
        {
            if (_disposed || e.BytesRecorded <= 0) return;
            _lastDataUtc = DateTime.UtcNow;
            if (!_connected || _pipeBroken) return;

            int count;
            lock (_lock)
            {
                if (_format == null || !ReferenceEquals(sender, _capture)) return;
                count = Convert(e.Buffer, e.BytesRecorded, _format);
                if (count <= 0) return;
                try
                {
                    _pipe.Write(_out, 0, count);
                }
                catch (Exception)
                {
                    // The engine has gone; it is restarted with a fresh feed.
                    _pipeBroken = true;
                }
            }
        }

        /// <summary>Device format to 16 kHz mono s16 in _out. Returns the byte count.</summary>
        private int Convert(byte[] buf, int bytes, WaveFormat fmt)
        {
            int ch = Math.Max(1, fmt.Channels);
            int bps = fmt.BitsPerSample / 8;
            int frames = bytes / (bps * ch);

            for (int f = 0; f < frames; f++)
            {
                float sum = 0;
                int baseOff = f * bps * ch;
                for (int c = 0; c < ch; c++)
                {
                    int o = baseOff + c * bps;
                    float v;
                    if (_isFloat) v = BitConverter.ToSingle(buf, o);
                    else if (bps == 2) v = BitConverter.ToInt16(buf, o) / 32768f;
                    else if (bps == 3) v = ((buf[o] << 8 | buf[o + 1] << 16 | buf[o + 2] << 24) >> 8) / 8388608f;
                    else v = BitConverter.ToInt32(buf, o) / 2147483648f;
                    sum += v;
                }
                _src.Add(sum / ch);
            }

            // Average over each output sample's span of input: a cheap low-pass, enough for speech.
            double step = (double)fmt.SampleRate / OutRate;
            int needed = (int)(_src.Count / step) * 2 + 4;
            if (_out.Length < needed) _out = new byte[needed * 2];
            int n = 0;
            int peak = 0;
            while (_pos + step <= _src.Count)
            {
                int a = (int)_pos;
                int b = Math.Max(a + 1, (int)(_pos + step));
                float acc = 0;
                for (int i = a; i < b; i++) acc += _src[i];
                float s = acc / (b - a);
                int v = (int)Math.Round(s * 32767f);
                if (v > 32767) v = 32767; else if (v < -32768) v = -32768;
                if (v > peak) peak = v; else if (-v > peak) peak = -v;
                _out[n++] = (byte)(v & 0xFF);
                _out[n++] = (byte)((v >> 8) & 0xFF);
                _pos += step;
            }
            if (peak >= SoundLevel) Interlocked.Exchange(ref _lastSoundTicks, DateTime.UtcNow.Ticks);
            int used = Math.Min((int)_pos, _src.Count);
            if (used > 0)
            {
                _src.RemoveRange(0, used);
                _pos -= used;
            }
            return n;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _watch?.Dispose(); } catch { }
            // The pipe first: a write the engine is not reading would hold the lock, and closing the pipe is
            // what releases it.
            try { _pipe.Dispose(); } catch { }
            (IWaveIn? oldCapture, MMDevice? oldDevice) = DetachCapture();
            CloseCapture(oldCapture, oldDevice);
        }
    }
}
