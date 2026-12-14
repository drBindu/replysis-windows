import sys  # bare exit() is only defined when the site module loads; under a
# PyInstaller build it is not, so every exit() below must be sys.exit().
import os
import json
import argparse
import asyncio
import base64
import wave
import threading
import tempfile
import socket
import struct
import time
import urllib.parse
import urllib.request
import urllib.error
from collections import deque

# A PyInstaller build gets stdout on the legacy Windows code page rather than
# UTF-8. Printing any non-ASCII character then raised UnicodeEncodeError, which
# the connection loop caught as a transport failure and retried forever, so the
# app sat on "connecting" and never came online. Force UTF-8 both ways; the C#
# side reads these pipes as UTF-8 to match.
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

# PyAudioWPatch supports WASAPI loopback (as_loopback=True); fall back to stock pyaudio.
try:
    import pyaudiowpatch as pyaudio
    _WPATCH = True
except ImportError:
    import pyaudio
    _WPATCH = False

# ── MIC TEST ──────────────────────────────────────────────────────────────────
def test_microphone():
    print("", flush=True)
    print("=" * 50, flush=True)
    print("   TESTING MICROPHONE...", flush=True)
    print("=" * 50, flush=True)

    try:
        p_test = pyaudio.PyAudio()
        num_devices = p_test.get_host_api_info_by_index(0).get('deviceCount', 0)
        print(f">>> Audio devices found: {num_devices}", flush=True)

        print(">>> Available INPUT devices:", flush=True)
        for i in range(p_test.get_device_count()):
            info = p_test.get_device_info_by_index(i)
            if info.get('maxInputChannels', 0) > 0:
                print(f"    [{i}] {info['name']} (rate={int(info['defaultSampleRate'])})", flush=True)

        default_input = p_test.get_default_input_device_info()
        print(f">>> Default input: {default_input['name']} (index {default_input['index']})", flush=True)

        # Try 16kHz mono first; fall back to device native rate if unsupported
        test_stream = None
        test_chunk = 4096
        try:
            test_stream = p_test.open(
                format=pyaudio.paInt16, channels=1, rate=16000,
                input=True, frames_per_buffer=test_chunk
            )
            print(">>> MIC test opened at 16kHz mono", flush=True)
        except Exception as ex16:
            print(f">>> MIC 16kHz open failed ({ex16}) — trying native rate...", flush=True)
            native_rate = int(default_input.get('defaultSampleRate', 44100))
            native_ch   = max(1, min(int(default_input.get('maxInputChannels', 1)), 2))
            test_chunk  = max(4096, int(4096 * native_rate / 16000))
            test_stream = p_test.open(
                format=pyaudio.paInt16, channels=native_ch, rate=native_rate,
                input=True, frames_per_buffer=test_chunk
            )
            print(f">>> MIC test opened at {native_rate}Hz {native_ch}ch", flush=True)

        # 3 reads (not 10) is enough to prove the device truly opens and streams
        # without error — this is a hardware sanity check, not a real listening
        # window, so there's no reason to burn ~1.8 extra seconds of pure startup
        # latency waiting for more chunks than needed to catch a broken device.
        has_audio = False
        for _ in range(3):
            data = test_stream.read(test_chunk, exception_on_overflow=False)
            max_val = max(
                abs(int.from_bytes(data[j:j+2], byteorder='little', signed=True))
                for j in range(0, min(len(data), 200), 2)
            )
            if max_val > 500:
                has_audio = True

        test_stream.stop_stream()
        test_stream.close()
        p_test.terminate()

        status = "Audio signal detected!" if has_audio else "Silent - hardware OK"
        print(f">>> MIC TEST: PASSED - {status}", flush=True)
        print("=" * 50, flush=True)
        return True

    except Exception as e:
        print(f">>> MIC TEST: FAILED - {e}", flush=True)
        print("    Fix: Windows Settings > Privacy > Microphone - allow app access", flush=True)
        print("=" * 50, flush=True)
        return False


def find_vbcable_device(p):
    """VB-Cable's recording side ("CABLE Output"), and only when this computer's sound actually plays into the cable.

    It used to take any input with "vb-audio" in its name, so a laptop that merely had VB-Cable installed got the cable's
    own "[Loopback]" entry while the interviewer played through its speakers: Replysis listened to an empty cable for the
    whole session (2026-10-21, Cirrus Logic laptop). A loopback entry is never the cable's recording side either."""
    try:
        wasapi = p.get_host_api_info_by_type(pyaudio.paWASAPI)
        out_name = str(p.get_device_info_by_index(wasapi.get('defaultOutputDevice', -1)).get('name', '')).lower()
    except Exception:
        out_name = ""
    if "cable" not in out_name:
        print(">>> VB-Cable: not used (the computer's sound plays on its own speakers, not into the cable).", flush=True)
        return None
    for i in range(p.get_device_count()):
        info = p.get_device_info_by_index(i)
        name = info['name'].lower()
        if info.get('maxInputChannels', 0) > 0 and "[loopback]" not in name and 'cable output' in name:
            print(f">>> VB-Cable found: [{i}] {info['name']}", flush=True)
            return i
    print(">>> VB-Cable NOT found.", flush=True)
    return None


def _is_capture_noise(data: bytes) -> bool:
    """True when a microphone buffer is static rather than sound.

    Measured on a real machine: every input opened through DirectSound at 16 kHz
    mono returned the same thing, the laptop's own microphone array included -
    RMS about 19,000, 15% of samples pinned at full scale, and a zero-crossing
    rate of 0.5, which is white noise. The same devices opened through MME read
    a quiet room at RMS 9 to 95. Picking a microphone by loudness chose that
    static every time, and mixed with system audio it drowned the interviewer
    too, so nothing was ever transcribed. A voice, even shouted, does not hold
    more than a few percent of samples at the rail.
    """
    try:
        n = len(data) // 2
        if n == 0:
            return False
        samples = struct.unpack_from(f'<{n}h', data)
        pinned = sum(1 for v in samples if v >= 32000 or v <= -32000)
        if pinned / n <= MIC_NOISE_PINNED_SHARE:
            return False
        # A loud voice on a hot microphone can clip too, but speech swings
        # slowly: its zero-crossing rate stays well under 0.3, where static
        # measured 0.47 to 0.5. Both have to hold, so clipped speech is kept.
        crossings = sum(1 for a, b in zip(samples, samples[1:]) if (a >= 0) != (b >= 0))
        return crossings / n > MIC_NOISE_CROSSING_RATE
    except Exception:
        return False


MIC_NOISE_PINNED_SHARE = 0.05
MIC_NOISE_CROSSING_RATE = 0.3


def _signal_level(data: bytes) -> int:
    """Return max absolute amplitude from a PCM S16LE buffer."""
    try:
        n = len(data) // 2
        if n == 0:
            return 0
        samples = struct.unpack_from(f'<{n}h', data)
        return max(abs(s) for s in samples)
    except Exception:
        return 0


def _probe_device(p, dev, timeout_sec=0.4):
    """
    Open a loopback device, read 80 ms, and report (responded, amplitude).

    The two facts are separate and only one of them was being returned. A
    device playing nothing and a device that has frozen both measure zero
    amplitude, so a caller seeing zero could not tell "correct device, nothing
    playing yet" from "this device will never return audio again". Selection
    treated them alike, and a frozen device could therefore be chosen at
    startup and then hang the moment real audio was expected, taking system
    audio down with it.

    Which is not one machine's problem. Every Windows PC carries several
    loopback devices, and the ones belonging to virtual cables and capture
    tools accept a stream and then never produce a buffer. Which of them is
    real differs on every user's machine, so the only reliable test is whether
    the device answers.

    Runs in a daemon thread so a hung device cannot block startup past
    timeout_sec.
    """
    result = {'responded': False, 'level': 0}

    def _worker():
        try:
            test_frames = max(1024, int(dev['rate'] * 0.08))   # 80 ms
            ts = p.open(format=pyaudio.paInt16,
                        channels=dev['channels'],
                        rate=dev['rate'],
                        input=True,
                        input_device_index=dev['index'],
                        frames_per_buffer=test_frames)
            data = ts.read(test_frames, exception_on_overflow=False)
            ts.stop_stream()
            ts.close()
            result['level'] = _signal_level(data)
            result['responded'] = True
        except Exception:
            pass

    t = threading.Thread(target=_worker, daemon=True)
    t.start()
    t.join(timeout=timeout_sec)
    return result['responded'], result['level']


def _test_device_signal(p, dev, timeout_sec=0.4) -> int:
    """Amplitude only, for callers that do not care whether the device answered."""
    return _probe_device(p, dev, timeout_sec)[1]


_timeout_warned = set()

# One read at a time per stream. WASAPI loopback blocks for as long as nothing is playing, which is every quiet stretch of a meeting.
# This used to give up after the timeout and immediately start ANOTHER read thread on the same stream, so every 0.2 s of silence added
# one more thread inside PortAudio on the same stream. Windows' audio library does not allow that, and the engine died with an access
# violation in AUDIOSES.DLL or heap corruption in ntdll, every minute or two, found by the overnight test on 2026-10-09. A read that
# has not come back is now waited for again on the next call instead of being replaced, so its audio is not lost either.
_inflight_reads = {}
_inflight_lock = threading.Lock()

class _NativePipeStream:
    """
    Sound captured by the Windows app itself (WASAPI, the way Zoom and Teams capture), handed over as 16 kHz
    mono s16le through a named pipe. The app follows the Windows default mic and speakers and reopens them on
    its own, so nothing here searches, probes or switches devices (2026-10-21: PortAudio failed with -9996 on
    a customer's speakers and the device search could not recover).

    Shaped like a PyAudio stream. read() behaves like a device: it waits up to one chunk for the sound and
    pads with silence, so the caller never spins and never blocks. A loopback sends nothing while nothing
    plays, which is silence, not a fault.
    """

    MAX_BUFFER = 16000 * 2 * 2            # two seconds at 16 kHz s16; older sound is dropped rather than read late

    def __init__(self, path, label):
        self.label = label
        self._buf = bytearray()
        self._cv = threading.Condition()
        self.alive = True
        self._f = open(path, "rb", buffering=0)
        threading.Thread(target=self._pump, daemon=True, name=f"native-{label}").start()

    def _pump(self):
        while True:
            try:
                chunk = self._f.read(6400)
            except Exception:
                chunk = b""
            if not chunk:
                self.alive = False
                print(f">>> NATIVE {self.label}: the app stopped sending sound.", flush=True)
                with self._cv:
                    self._cv.notify_all()
                return
            with self._cv:
                self._buf += chunk
                extra = len(self._buf) - self.MAX_BUFFER
                if extra > 0:
                    del self._buf[:extra + (extra & 1)]
                self._cv.notify_all()

    def get_read_available(self):
        with self._cv:
            return len(self._buf) // 2

    def read(self, frames, exception_on_overflow=False):
        need = frames * 2
        deadline = time.monotonic() + frames / SAMPLE_RATE
        with self._cv:
            while len(self._buf) < need and self.alive:
                left = deadline - time.monotonic()
                if left <= 0:
                    break
                self._cv.wait(left)
            take = bytes(self._buf[:need])
            del self._buf[:need]
        if len(take) < need:
            take += b"\x00" * (need - len(take))
        return take

    def stop_stream(self):
        pass

    def close(self):
        try:
            self._f.close()
        except Exception:
            pass


def _open_native(env_name, label):
    """The app's pipe for this source, or None to use the old PortAudio path. An engine started without the
    variable (an older app) behaves exactly as before."""
    path = os.environ.get(env_name, "").strip()
    if not path:
        return None
    try:
        stream = _NativePipeStream(path, label)
        print(f">>> NATIVE {label}: sound comes from the app (Windows default device, 16000Hz 1ch).", flush=True)
        return stream
    except Exception as e:
        print(f">>> NATIVE {label}: could not attach ({e}); using the old capture.", flush=True)
        return None


_native_mic = None
_native_sys = None


def _read_stream_timeout(stream, frames, timeout_sec, label):
    """Blocking-read helper with a hard timeout. PyAudio's stream.read() has no
    native timeout parameter, and on a silent WASAPI loopback it simply does not
    return until something plays. The producer loop must keep going meanwhile,
    so the read runs on a daemon thread and this waits for it up to timeout_sec,
    returning None if it has not finished. The unfinished read is KEPT and waited
    on again by the next call; a second read is never started on a stream while
    one is still inside PortAudio."""
    key = id(stream)
    with _inflight_lock:
        entry = _inflight_reads.get(key)
        if entry is None:
            result = [None]

            def _worker():
                try:
                    result[0] = stream.read(frames, exception_on_overflow=False)
                except Exception as ex:
                    result[0] = ("__ERR__", str(ex))

            t = threading.Thread(target=_worker, daemon=True)
            entry = (t, result)
            _inflight_reads[key] = entry
            t.start()
    t, result = entry
    t.join(timeout=timeout_sec)

    if t.is_alive():
        if label not in _timeout_warned:
            print(f">>> {label} waiting for audio (nothing is playing on this device yet); the read stays open and is waited "
                  f"for again, so it is not an error.", flush=True)
            _timeout_warned.add(label)
        return None

    with _inflight_lock:
        if _inflight_reads.get(key) is entry:
            del _inflight_reads[key]

    if isinstance(result[0], tuple) and result[0] and result[0][0] == "__ERR__":
        print(f">>> {label} read error: {result[0][1]}", flush=True)
        return None

    _timeout_warned.discard(label)   # audio is flowing again — allow the notice to fire again next quiet stretch
    return result[0]


def open_stream_with_timeout(p, open_kwargs, timeout_sec=6.0):
    """Open a PortAudio stream without letting one wedged device hang startup.

    A virtual input left in a bad state (an app killed mid-session, driver
    software still loading) can block p.open() indefinitely. That stranded the
    whole engine before it ever reached the transcription socket, so the app
    sat on "connecting" with no way to recover but a restart. Opening on a
    daemon thread means a stuck device is abandoned and the caller falls back,
    which downgrades the session instead of losing it.
    """
    result = {}

    def _worker():
        try:
            result["stream"] = p.open(**open_kwargs)
        except Exception as ex:            # noqa: BLE001 — reported to the caller below
            result["error"] = ex

    worker = threading.Thread(target=_worker, daemon=True)
    worker.start()
    worker.join(timeout_sec)

    if worker.is_alive():
        raise TimeoutError(f"audio device did not open within {timeout_sec:.0f}s")
    if "error" in result:
        raise result["error"]
    return result.get("stream")


def find_wasapi_loopback_device(p):
    """
    Find the WASAPI loopback device that actually carries audio.
    Populates _loopback_candidates (all devices) for hot-swap.
    Returns (device_index, native_rate, native_channels) or None.
    """
    global _loopback_candidates, _active_loopback_index, _default_loopback_index

    if not _WPATCH:
        print(">>> PyAudioWPatch not installed -- WASAPI loopback unavailable.", flush=True)
        print(">>> Run: py -m pip install PyAudioWPatch", flush=True)
        return None

    try:
        # Devices that share the mic's product family (e.g. all "SteelSeries
        # Sonar" virtual channels — Mic/Chat/Media/Aux/Gaming) run through the
        # SAME underlying audio engine as the mic capture. Confirmed by direct
        # testing: opening ANY sibling Sonar channel — even briefly, just to
        # probe it — corrupts the already-open mic stream's routing for the
        # rest of the session (mic goes silent for many seconds). Excluding
        # sibling-family devices from system-audio candidates entirely (both
        # initial selection and hot-swap) avoids ever touching them.
        # ...but only while the mic is actually open. In system-audio-only mode
        # the mic is never opened, so there is no stream to corrupt and no reason
        # to exclude anything.
        #
        # That distinction is what made Interview Auto unusable on machines where
        # the headset supplies both the microphone and the speakers, which is the
        # normal arrangement for Sonar, Voicemeeter and similar. The exclusion
        # removed the user's real output device, selection fell through to an
        # unrelated one carrying no audio, that device then hung, and system
        # audio was switched off for the session. Interview Auto listens to
        # system audio with the mic off, so the result was total silence with
        # nothing on screen to explain it.
        # Families confirmed to behave this way, by name fragment. Kept as a list
        # rather than derived from the mic's name because the failure is a
        # property of a particular driver, not of two devices happening to share
        # a brand: excluding every same-brand loopback by default would remove
        # working system audio from users whose hardware is fine, to prevent a
        # problem their hardware does not have.
        SHARED_ENGINE_FAMILIES = ("sonar",)

        mic_lower  = _mic_device_name.lower()
        mic_family = ""
        if args.mode == "both":
            for family in SHARED_ENGINE_FAMILIES:
                if family in mic_lower:
                    mic_family = family
                    break

        # Collect all loopback candidates
        candidates = []
        for lb in p.get_loopback_device_info_generator():
            _all_loopback_names.append(lb['name'])
            if mic_family and mic_family in lb['name'].lower():
                print(f">>> Loopback candidate SKIPPED (shares mic's audio engine): [{lb['index']}] {lb['name']}", flush=True)
                continue
            rate     = int(lb['defaultSampleRate'])
            channels = max(1, lb.get('maxInputChannels', 2))
            candidates.append({'index': lb['index'], 'name': lb['name'],
                                'rate': rate, 'channels': channels})
            print(f">>> Loopback candidate: [{lb['index']}] {lb['name']} ({rate}Hz {channels}ch)", flush=True)

        if not candidates:
            print(">>> No WASAPI loopback devices found (all candidates shared the mic's audio engine).", flush=True)
            return None

        _loopback_candidates = candidates  # store for hot-swap

        # Default output device name (fallback if all signal tests fail)
        wasapi_info  = p.get_host_api_info_by_type(pyaudio.paWASAPI)
        default_out  = wasapi_info.get('defaultOutputDevice', -1)
        default_name = p.get_device_info_by_index(default_out)['name'] if default_out >= 0 else ""
        if default_name:
            print(f">>> Default output: [{default_out}] {default_name}", flush=True)

        # FAST PATH (the common case): the DEFAULT OUTPUT device's own loopback IS
        # "system audio" by definition — it's where the interviewer's voice plays.
        # Match it by name and use it immediately, with NO signal-based selection.
        #
        # Do not reject it merely because a startup read times out. A loopback is
        # normally silent before the meeting starts, and several WASAPI drivers do
        # not complete a read until the first real packet arrives. Treating that as
        # a dead endpoint made the selector walk away from the actual speakers and
        # settle on the first idle virtual cable that returned zeroes. Auto mode
        # then looked healthy and transcribed nothing the interviewer said.
        #
        # The capture path already bounds every read and can recover from a device
        # that genuinely hangs. Device identity is stronger evidence here than
        # silence observed before anybody has spoken.
        for i, dev in enumerate(candidates):
            if (default_name and default_name[:25] in dev['name']
                    and 'microphone' not in dev['name'].lower()):
                _active_loopback_index  = i
                _default_loopback_index = i
                print(f">>> WASAPI loopback selected (default output): "
                      f"[{dev['index']}] {dev['name'][:45]}", flush=True)
                return (dev['index'], dev['rate'], dev['channels'])

        # Fallback (rare — no default-output loopback): probe signals to find the
        # loudest real (non-microphone) output, else the first non-mic candidate.
        SIGNAL_THRESHOLD = 50
        best_pos = 0
        best_level = 0
        first_responsive = None
        for i, dev in enumerate(candidates):
            is_mic = 'microphone' in dev['name'].lower()
            responded, level = _probe_device(p, dev, timeout_sec=0.4)
            print(f">>> Signal [{dev['index']}] {dev['name'][:50]}: "
                  f"amp={level}{'' if responded else '  (NO RESPONSE)'}", flush=True)
            if is_mic or not responded:
                continue
            if first_responsive is None:
                first_responsive = i
            if level > best_level:
                best_level = level
                best_pos   = i

        if best_level > SIGNAL_THRESHOLD:
            _active_loopback_index = best_pos
            dev = candidates[best_pos]
            print(f">>> WASAPI loopback selected (active audio): [{dev['index']}] amp={best_level}", flush=True)
            return (dev['index'], dev['rate'], dev['channels'])

        # Nothing was playing, which is normal before the meeting starts. Take the
        # first device that at least answered. A silent device that responds will
        # carry audio once there is some; one that never responds never will, and
        # picking it was how system audio died on a machine whose real speakers
        # had been excluded.
        if first_responsive is not None:
            _active_loopback_index = first_responsive
            dev = candidates[first_responsive]
            print(f">>> WASAPI loopback selected (idle but responsive): "
                  f"[{dev['index']}] {dev['name'][:45]}", flush=True)
            return (dev['index'], dev['rate'], dev['channels'])

        print(">>> No loopback device answered. System audio unavailable on this machine; "
              "the microphone still works normally.", flush=True)
        return None

    except Exception as e:
        print(f">>> WASAPI loopback probe failed: {e}", flush=True)
        return None


def _follow_the_audio(reason=""):
    """Move to a loopback that actually has sound on it, if one does.

    Returns True when a different device was opened. False means nothing else
    is making noise either, which is the normal case in a quiet room and the
    reason to stay exactly where we are.

    Only devices that ANSWER and carry signal qualify. A virtual cable that
    accepts a stream and never produces a buffer measures zero the same as a
    silent speaker, and _probe_device separates those two.
    """
    global sys_stream, _sys_native_rate, _sys_native_channels, _sys_chunk_frames
    global _active_loopback_index, _sys_use_loopback, _probe_cursor

    if _native_sys is not None:
        return False
    n = len(_loopback_candidates)
    if n <= 1:
        return False

    best_pos, best_level = None, PROBE_SIGNAL_THRESHOLD
    for _ in range(min(PROBE_BATCH, n)):
        _probe_cursor = (_probe_cursor + 1) % n
        if _probe_cursor == _active_loopback_index:
            continue
        cand = _loopback_candidates[_probe_cursor]
        if "microphone" in cand["name"].lower():
            continue
        responded, level = _probe_device(p, cand, timeout_sec=PROBE_TIMEOUT)
        if responded and level > best_level:
            best_level, best_pos = level, _probe_cursor

    if best_pos is None:
        return False

    dev      = _loopback_candidates[best_pos]
    lb_chunk = max(CHUNK_FRAMES, int(CHUNK_FRAMES * dev["rate"] / SAMPLE_RATE))
    print(f">>> SYS AUDIO found sound on [{dev['index']}] {dev['name'][:45]} "
          f"(amp={best_level}){reason}; following it.", flush=True)
    try:
        # Same deliberate non-close as the rotator below: a hung read leaves a
        # daemon thread inside the native call, and closing under it is an
        # access violation rather than a Python exception.
        sys_stream = p.open(
            format=pyaudio.paInt16,
            channels=dev["channels"],
            rate=dev["rate"],
            input=True,
            input_device_index=dev["index"],
            frames_per_buffer=lb_chunk,
        )
        _active_loopback_index = best_pos
        _sys_native_rate       = dev["rate"]
        _sys_native_channels   = dev["channels"]
        _sys_chunk_frames      = lb_chunk
        _sys_use_loopback      = True
        return True
    except Exception as e:
        print(f">>> Could not open [{dev['index']}]: {e}", flush=True)
        return False


def _follow_current_windows_default():
    """Follow a Windows default-output change made after the engine started.

    Headsets, docks and meeting apps can change the default renderer while an
    interview is already running. Silence-based probing cannot detect that in a
    quiet moment, and waiting for sound on the new endpoint loses the beginning
    of the next question. Re-resolve the WASAPI default periodically and move by
    identity, even while it is silent.

    Returns True only when a replacement stream was opened.
    """
    global sys_stream, _sys_native_rate, _sys_native_channels, _sys_chunk_frames
    global _active_loopback_index, _default_loopback_index, _sys_use_loopback
    global _last_default_output_check_at, _last_default_output_name

    if _native_sys is not None:
        return False
    now = time.monotonic()
    if now - _last_default_output_check_at < DEFAULT_OUTPUT_CHECK_SECS:
        return False
    _last_default_output_check_at = now

    try:
        wasapi_info = p.get_host_api_info_by_type(pyaudio.paWASAPI)
        default_out = wasapi_info.get('defaultOutputDevice', -1)
        default_name = (str(p.get_device_info_by_index(default_out).get('name', ''))
                        if default_out >= 0 else '')
    except Exception:
        return False

    if not default_name:
        return False

    match = None
    for i, dev in enumerate(_loopback_candidates):
        if (default_name[:25] in dev['name']
                and 'microphone' not in dev['name'].lower()):
            match = i
            break

    # The endpoint may have appeared after PortAudio enumerated its devices.
    # The normal signal follower remains the fallback; log a name change once so
    # support can distinguish that from a recogniser failure.
    if match is None:
        if default_name != _last_default_output_name:
            if any(default_name[:25] in name for name in _all_loopback_names):
                # Skipped on purpose (shares the microphone's audio engine). Not new, so no restart.
                print(f">>> Windows default output '{default_name}' is skipped on purpose; "
                      "staying on the current system audio.", flush=True)
            else:
                print(f">>> Windows default output changed to '{default_name}', but its "
                      "loopback is not available in this engine session yet.", flush=True)
            _last_default_output_name = default_name
        return False

    _last_default_output_name = default_name
    _default_loopback_index = match
    if match == _active_loopback_index:
        return False

    dev = _loopback_candidates[match]
    lb_chunk = max(CHUNK_FRAMES, int(CHUNK_FRAMES * dev['rate'] / SAMPLE_RATE))
    try:
        replacement = p.open(
            format=pyaudio.paInt16,
            channels=dev['channels'],
            rate=dev['rate'],
            input=True,
            input_device_index=dev['index'],
            frames_per_buffer=lb_chunk,
        )
    except Exception as exc:
        print(f">>> Windows default output changed, but [{dev['index']}] could not "
              f"be opened: {exc}", flush=True)
        return False

    # Do not close the old stream here. A timed-out native read can still own it
    # on a daemon worker; closing underneath that call can crash PortAudio.
    sys_stream = replacement
    _active_loopback_index = match
    _sys_native_rate = dev['rate']
    _sys_native_channels = dev['channels']
    _sys_chunk_frames = lb_chunk
    _sys_use_loopback = True
    print(f">>> SYSTEM AUDIO followed new Windows default: [{dev['index']}] "
          f"{dev['name'][:45]}", flush=True)
    return True


def _try_next_loopback():
    """
    Round-robin to the next loopback candidate when the current one is silent.

    Returns True when a replacement stream was opened, so callers deciding
    whether to give up on system audio entirely can tell the difference between
    "moved on" and "nothing left to move to".
    """
    global sys_stream, _sys_native_rate, _sys_native_channels, _sys_chunk_frames
    global _active_loopback_index, _sys_use_loopback, _default_loopback_index

    if len(_loopback_candidates) <= 1:
        return False

    # Advance to the next candidate, skipping microphone loopbacks — they are capture
    # devices, never system output, so hot-swapping onto one would silently turn
    # "system audio" into a second mic feed.
    n = len(_loopback_candidates)

    # Prefer returning to the default output over advancing to the next stranger.
    # This machine has fourteen endpoints: three VB-Cable, four SteelSeries Sonar,
    # NVIDIA Broadcast, a TV. A blind round robin that left the real speakers took
    # a long time to come back, and in a live meeting it never did.
    if (_default_loopback_index >= 0
            and _active_loopback_index != _default_loopback_index):
        _active_loopback_index = _default_loopback_index
    else:
        for _ in range(n):
            _active_loopback_index = (_active_loopback_index + 1) % n
            if 'microphone' not in _loopback_candidates[_active_loopback_index]['name'].lower():
                break

    dev      = _loopback_candidates[_active_loopback_index]
    lb_chunk = max(CHUNK_FRAMES, int(CHUNK_FRAMES * dev['rate'] / SAMPLE_RATE))

    print(f">>> HOTSWAP [{dev['index']}] {dev['name'][:45]} ({dev['rate']}Hz {dev['channels']}ch)", flush=True)
    try:
        # Deliberately NOT closing the old stream. _read_stream_timeout's worker
        # thread is a daemon thread that keeps running even after we give up
        # waiting on it (a stream.read() that hangs forever never returns, so the
        # thread never exits) — if that zombie thread is still blocked inside a
        # native Pa_ReadStream call on this exact stream when we close it, that's
        # a use-after-close race at the C level: a raw access violation, not a
        # Python exception, so try/except here cannot catch or prevent the crash.
        # A handful of leaked stream objects across a session (hot-swap is rare —
        # only after ~3.5s of continuous silence) is a far safer trade than that.
        sys_stream = p.open(
            format=pyaudio.paInt16,
            channels=dev['channels'],
            rate=dev['rate'],
            input=True,
            input_device_index=dev['index'],
            frames_per_buffer=lb_chunk,
        )
        _sys_native_rate     = dev['rate']
        _sys_native_channels = dev['channels']
        _sys_chunk_frames    = lb_chunk
        _sys_use_loopback    = True
        return True
    except Exception as e:
        print(f">>> HOTSWAP failed: {e}", flush=True)
        return False


# ── REAL-TIME TOKEN MINTING ───────────────────────────────────────────────────
# The long-lived Speechmatics API key (SM_API_KEY) authenticates fine against the
# batch/management REST APIs, but self-service real-time accounts reject it
# outright on the RT websocket ('not_authorised' on every region) — RT requires
# a short-lived JWT minted via the management API first. Confirmed against this
# account's own key: minting succeeds and returns a token scoped (via its "aud"
# claim) to the account's home region.
SM_MANAGEMENT_URL = "https://mp.speechmatics.com/v1/api_keys?type=rt"

def is_realtime_jwt(token: str) -> bool:
    """The backend's /api/v1/stt/key already mints a short-lived RT JWT server-side
    and hands THAT to the client (not the master key) — so args.key is usually
    already ready to use as-is. Only a Settings-overridden key (the user's own
    raw Speechmatics account key, a plain ~32-char string) needs minting here.
    A JWT is unmistakable: three dot-separated segments, header starting 'eyJ'."""
    parts = token.split('.')
    return len(parts) == 3 and token.startswith('eyJ')


# What the server sends as the Speechmatics key when it has no Speechmatics token but does have a Deepgram one
# (backend SttController.SPEECHMATICS_UNAVAILABLE_KEY). Never a real key.
SPEECH_KEY_UNAVAILABLE = "speech-backup-unavailable"


def _speech_key_unavailable(key: str) -> bool:
    """True when there is no usable Speechmatics key: empty, or the server's placeholder."""
    return not (key or "").strip() or (key or "").strip() == SPEECH_KEY_UNAVAILABLE


def mint_realtime_jwt(raw_key: str, ttl: int = 60) -> str:
    req = urllib.request.Request(
        SM_MANAGEMENT_URL,
        data=json.dumps({"ttl": ttl}).encode("utf-8"),
        headers={
            "Authorization": f"Bearer {raw_key}",
            "Content-Type": "application/json",
        },
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=10) as resp:
        body = json.loads(resp.read().decode("utf-8"))
    key_value = body.get("key_value", "")
    if not key_value:
        raise RuntimeError(f"no key_value in management API response: {body}")
    return key_value


# ── SPEECHMATICS IMPORT ───────────────────────────────────────────────────────
try:
    from speechmatics.models import ConnectionSettings, TranscriptionConfig, AudioSettings
    from speechmatics.client import WebsocketClient
    import speechmatics
    sm_version = getattr(speechmatics, '__version__', 'unknown')
    print(f">>> speechmatics package: OK (version={sm_version})", flush=True)
    try:
        from packaging import version
        if sm_version != 'unknown' and version.parse(sm_version) < version.parse("1.8.0"):
            print(f">>> WARNING: speechmatics version {sm_version} may be outdated.", flush=True)
            print(">>> Run: pip install --upgrade speechmatics", flush=True)
    except ImportError:
        pass
except ImportError as e:
    print(f">>> FATAL: speechmatics package missing - {e}", flush=True)
    print(">>> Fix: pip install speechmatics", flush=True)
    sys.exit(1)


# ── ARGS ──────────────────────────────────────────────────────────────────────
parser = argparse.ArgumentParser()
parser.add_argument("--device",     type=int,   default=None,
                    help="PyAudio input device index for MIC")
parser.add_argument("--sysdevice",  type=int,   default=None,
                    help="PyAudio input device index for system audio (VB-Cable). Auto-detected if not set.")
parser.add_argument("--max-delay",  type=float, default=0.7,
                    help="Speechmatics max_delay seconds, and the single largest delay between "
                         "someone finishing a sentence and reading an answer to it. The words are "
                         "held this long before they are released, so the app waits for them before "
                         "it can ask anything, and the model it then asks replies in about 0.15s. "
                         "0.7 is the LOWEST the Speechmatics RT API accepts: it rejects anything "
                         "below that with a protocol_error and refuses to connect. Was 0.85, which "
                         "spent an extra 150ms per question for accuracy that max_delay_mode "
                         "'flexible' already protects by extending at word boundaries anyway.")
parser.add_argument("--mode",       type=str,   default="both",
                    choices=["both", "system", "mic"],
                    help="'both' = system audio + mic (default). 'system' = system audio only, mic never "
                         "opened. 'mic' = microphone only, no system audio. "
                         "'mic' exists for the case where system audio cannot be captured at all: on "
                         "macOS the app falls back to it when its CoreAudio tap is refused permission, "
                         "or crashes mid-session. Removing it turned a degraded-but-working fallback "
                         "into an engine that refuses to start, which is the worst direction for a "
                         "fallback to fail in.")
parser.add_argument("--sysfifo",    type=str,   default=None,
                    help="Path to a FIFO carrying system audio as 16kHz mono s16le, used instead of "
                         "opening a loopback device. This is how macOS gets system audio at all: a "
                         "helper process is fed silence there, because it does not inherit the app's "
                         "screen-recording grant, so the app runs its own CoreAudio tap in-process "
                         "and writes the PCM here. Windows opens a WASAPI loopback directly and does "
                         "not need this. Ignored when not given.")
parser.add_argument("--device-name", type=str,  default=None,
    help="Name of the microphone to use. Authoritative when present, because "
         "Windows renumbers device indices between runs and a stored number "
         "stops meaning the device the user chose.")
parser.add_argument("--relay",      type=str,   default=None,
    help="Websocket URL to reach Speechmatics through, on a host the user's "
         "network already allows. Tried first; the direct regional endpoints "
         "remain as fallback, so a relay outage is no worse than no relay.")
parser.add_argument("--utterance-silence", type=float, default=0.8,
    help="Seconds of silence after which the recogniser reports the end of an "
         "utterance, printed as '>>> UTTERANCE END'. Set to 0 to disable. The "
         "Mac client uses this to decide a turn is over; Windows currently "
         "classifies turn-end from the transcript text and ignores the line.")
parser.add_argument("--deepgram-only", dest="deepgram_only", action="store_true",
                    help="Deepgram is the only recogniser for English: a failing connection is retried, never handed to "
                         "Speechmatics. The Windows app passes this. Without it the engine behaves as it always did, handing "
                         "over after repeated failures, which is what the Mac app relies on. Other languages are unaffected, "
                         "because Deepgram is English only here.")
parser.add_argument("--warmup",     action="store_true",
                    help="Load every module this engine uses and exit. The app runs this once at launch, in the "
                         "background, so that the first real start on a new computer does not pay for Windows "
                         "scanning and loading a hundred new files while the person is waiting for it to connect.")
parser.add_argument("--language",   type=str,   default="en",
                    help="Speechmatics transcription language code (en, hi, te, ta, es, fr, de, ...). "
                         "The engine is forced to hear ONLY this language; audio in any other language is "
                         "mapped onto the closest words in it, so this must match the interview's language.")
# Accept "-mode both" as well as "--mode both".
#
# The two apps grew apart on this. The Mac passes single-dash long options and
# argparse rejects them outright, so a shared engine would refuse to start
# there and the failure would look like the engine being broken rather than
# called differently. Normalising here costs nothing, breaks nothing that
# already worked, and means neither app has to change to use the same build.
def _accept_single_dash(argv):
    longs = {"device", "sysdevice", "max-delay", "mode", "language", "sysfifo", "key"}
    fixed = []
    for arg in argv:
        name = arg[1:].split("=", 1)[0]
        if arg.startswith("-") and not arg.startswith("--") and name in longs:
            fixed.append("-" + arg)
        else:
            fixed.append(arg)
    return fixed

# An argument this engine does not know is a newer app talking to it, not a reason to refuse to start: a usage error here
# meant no speech at all (2026-10-14). It is ignored, and said so.
args, _unknown_arguments = parser.parse_known_args(_accept_single_dash(sys.argv[1:]))
if _unknown_arguments:
    print(f">>> Ignoring arguments this engine does not know: {' '.join(_unknown_arguments)}", flush=True)

if args.warmup:
    # Everything the real run imports, so every file is opened, scanned and cached now. No audio, no network.
    try:
        import websockets  # noqa: F401
        import ssl  # noqa: F401
        import asyncio  # noqa: F401
    except Exception:
        pass
    print(">>> WARMUP OK", flush=True)
    sys.exit(0)

# Hard floor: the Speechmatics RT API rejects max_delay < 0.7 with a protocol_error
# and refuses the connection entirely. Clamp so no caller can ever break transcription
# by asking for a faster-than-allowed delay.
if args.max_delay < 0.7:
    print(f">>> max_delay {args.max_delay} is below the Speechmatics minimum; clamping to 0.7", flush=True)
    args.max_delay = 0.7

# ── PROVIDER ROUTING ──────────────────────────────────────────────────────────
# Speechmatics has no model for these languages, so they run on Sarvam AI instead.
# 2-letter code (from --language) -> Sarvam's language-code format.
SARVAM_LANG_MAP = {
    "te": "te-IN",   # Telugu   (Speechmatics does NOT support this)
    "kn": "kn-IN",   # Kannada
    "ml": "ml-IN",   # Malayalam
    "gu": "gu-IN",   # Gujarati
    "pa": "pa-IN",   # Punjabi
    "or": "od-IN",   # Odia
    "as": "as-IN",   # Assamese
}
_USE_SARVAM = args.language in SARVAM_LANG_MAP

# Read API key from environment variable (avoids exposing it in process arguments).
# The Speechmatics key is only required for the Speechmatics path — a Sarvam language
# authenticates with SARVAM_API_KEY instead, so don't hard-fail when it's absent.
# Either name. Windows sets SM_API_KEY, macOS sets SPEECHMATICS_API_KEY, and
# renaming it on one side would break the other for no reason beyond which was
# typed first.
_env_key = (os.environ.get("SM_API_KEY", "")
            or os.environ.get("SPEECHMATICS_API_KEY", "")).strip()
if not _env_key and not _USE_SARVAM:
    print(">>> FATAL: neither SM_API_KEY nor SPEECHMATICS_API_KEY is set.", flush=True)
    sys.exit(1)
args.key = _env_key


# ── PATHS ─────────────────────────────────────────────────────────────────────
SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))

# Where the app is watching, not where this platform happens to put things.
#
# LOCALAPPDATA is Windows-only, so on macOS this fell through to a temp
# directory: latest.txt, pause.flag and reset.flag would all be written to
# /var/folders/... while the app polled Application Support. The engine would
# run perfectly, the app would show an empty transcript forever, and there
# would be no error at either end. A failure invisible from both sides is worse
# than a loud one, so the app is allowed to say where it is listening.
APP_DATA = os.environ.get("APP_DATA_DIR", "").strip() or os.path.join(
    os.environ.get("LOCALAPPDATA", tempfile.gettempdir()),
    "InterviewCopilot"
)
os.makedirs(APP_DATA, exist_ok=True)

LATEST_FILE    = os.path.join(APP_DATA, "latest.txt")
# How far behind the speech service is: "<seconds behind> <unix time>". Written on every Flux message so the app,
# when the key is pressed to answer, can wait for the last words that are still on their way instead of sending
# half a question (2026-10-16: a real run lost "shortener that handles a million requests a minute").
LAG_FILE       = os.path.join(APP_DATA, "speech_lag.txt")
PAUSE_FLAG     = os.path.join(APP_DATA, "pause.flag")
RESET_FLAG     = os.path.join(APP_DATA, "reset.flag")
RECORD_FLAG    = os.path.join(APP_DATA, "record.flag")
RECORDING_ID_FILE = os.path.join(APP_DATA, "recording.id")
RECORDING_SESSION_NUMBER_FILE = os.path.join(APP_DATA, "recording_session_number.txt")
SHUTDOWN_FLAG  = os.path.join(APP_DATA, "shutdown.flag")

# The last Error message the server sent, or None.
#
# A Speechmatics Error ends the session: the server stops listening and closes
# the connection. The handler for it only printed the message, so nothing else
# in the process ever learned the session was over. Observed on a real machine:
# the server sent idle_timeout at 13:04 after an hour with no audio, the engine
# logged it and carried on, and SEVEN HOURS later the process was still alive,
# still heart-beating, still reading the microphone into a socket nobody was
# reading. The user pressed Space and waited eleven seconds while the whole
# engine was torn down and rebuilt, because the first thing that noticed was a
# person.
#
# Read in MixedStream.read below, which turns it into the same RuntimeError the
# shutdown flag raises, so it leaves through ws.run() and the reconnect loop
# that has always been there picks it up.
_ws_session_error = None


def _clear_ws_session_error():
    """Forget the last session-ending error, before opening a new connection."""
    global _ws_session_error
    _ws_session_error = None


RECORDINGS_DIR = APP_DATA

print(f">>> Script folder : {SCRIPT_DIR}", flush=True)
print(f">>> Data folder   : {APP_DATA}", flush=True)
print(">>> API key       : ********...", flush=True)

# Clear any stale shutdown flag left by a previous crash so we don't immediately exit
try:
    if os.path.exists(SHUTDOWN_FLAG):
        os.remove(SHUTDOWN_FLAG)
        print(">>> Stale shutdown.flag removed at startup.", flush=True)
except Exception:
    pass


# ── RUN TESTS ─────────────────────────────────────────────────────────────────
# The standalone mic test is skipped for a fast cold start — it added ~1s to every
# launch and only duplicated what the real mic-stream open (below) already does,
# including the native-rate fallback. Skipping it means speech right after opening
# the app is captured seconds sooner.
if args.mode == "system":
    print(">>> MODE: system-audio-only -- mic never opened.", flush=True)
elif args.mode == "mic":
    print(">>> MODE: microphone-only -- system audio never opened.", flush=True)


# ── RECORDING STATE ───────────────────────────────────────────────────────────
recording_frames = []
is_recording     = False
active_recording_id = ""
record_lock      = threading.Lock()
MAX_RECORDING_SECONDS = 90 * 60

def get_recording_id():
    try:
        with open(RECORDING_ID_FILE, "r", encoding="utf-8") as f:
            recording_id = f.read().strip()
        if len(recording_id) == 32 and recording_id.isalnum():
            return recording_id
    except Exception:
        pass
    return "unknown"


# Recordings this engine started. Only save_recording() may mark those saved,
# and only once the file is closed.
_recording_ids_started = set()
# Ids already marked, so the marker is written once, not on every audio cycle.
_recording_ids_marked = set()


def mark_recording_saved(recording_id):
    try:
        path = os.path.join(APP_DATA, f"recording_saved_{recording_id}.flag")
        with open(path, "w", encoding="utf-8") as f:
            f.write("1")
        _recording_ids_marked.add(recording_id)
    except Exception as ex:
        print(f">>> Recording completion marker error: {ex}", flush=True)


def mark_nothing_recorded(recording_id):
    """Tell the app a session ended with no audio to save.

    The app waits for this marker when a session ends, and a session can end
    before a single frame is recorded (it started muted and stayed muted), so
    without it the app sat out its full timeout. This used to call
    mark_recording_saved on every 100 ms cycle, about 36,000 writes an hour,
    and it could also mark a real recording saved while its background save
    was still writing the file. A started recording is left to save_recording.
    """
    if recording_id in _recording_ids_started or recording_id in _recording_ids_marked:
        return
    mark_recording_saved(recording_id)


def get_recording_session_number():
    try:
        with open(RECORDING_SESSION_NUMBER_FILE, "r", encoding="utf-8") as handle:
            value = int(handle.read().strip())
            return value if value > 0 else None
    except (OSError, ValueError):
        return None


def save_recording(recording_id):
    global recording_frames
    with record_lock:
        frames_to_save   = recording_frames[:]
        recording_frames = []

    wf = None
    saved = False
    try:
        if frames_to_save:
            session_number = get_recording_session_number()
            filename = (
                os.path.join(RECORDINGS_DIR, f"interview_{session_number}.wav")
                if session_number is not None
                else os.path.join(RECORDINGS_DIR, f"recording_{recording_id}.wav")
            )
            wf = wave.open(filename, 'wb')
            wf.setnchannels(1)
            wf.setsampwidth(2)
            wf.setframerate(16000)
            wf.writeframes(b''.join(frames_to_save))
            wf.close()
            wf = None
            print(f">>> Recording saved: {filename}", flush=True)
        saved = True
    except Exception as ex:
        print(f">>> Save error: {ex}", flush=True)
    finally:
        if wf is not None:
            try:
                wf.close()
            except Exception:
                pass
        if saved:
            mark_recording_saved(recording_id)
        else:
            try:
                with open(os.path.join(APP_DATA, f"recording_failed_{recording_id}.flag"), "w", encoding="utf-8") as marker:
                    marker.write("1")
            except OSError:
                pass


def stop_recording(save_synchronously):
    global is_recording
    with record_lock:
        if not is_recording:
            return False
        is_recording = False
        recording_id = active_recording_id or get_recording_id()

    print(">>> Recording stopped - saving...", flush=True)
    if save_synchronously:
        save_recording(recording_id)
    else:
        threading.Thread(target=save_recording, args=(recording_id,), daemon=True).start()
    return True


# ── PYAUDIO STREAMS ───────────────────────────────────────────────────────────
CHUNK_FRAMES = 1600   # 100 ms at 16 kHz — smaller chunks = lower end-to-end latency
CHUNK_SECONDS = 0.1   # one chunk of wall time; paces the loop when muted
SAMPLE_RATE  = 16000
MAX_RECORDING_FRAMES = MAX_RECORDING_SECONDS * SAMPLE_RATE // CHUNK_FRAMES

def write_devices_file(pa):
    """Write all input devices to devices.txt so the C# Settings window can populate its combo box."""
    try:
        lines = []
        for i in range(pa.get_device_count()):
            info = pa.get_device_info_by_index(i)
            if info.get('maxInputChannels', 0) > 0:
                lines.append(f"{i}|{info['name']}")
        if lines:
            devices_path = os.path.join(APP_DATA, "devices.txt")
            with open(devices_path, "w", encoding="utf-8") as f:
                f.write("\n".join(lines))
            print(f">>> devices.txt written ({len(lines)} devices)", flush=True)
    except Exception as ex:
        print(f">>> WARNING: Could not write devices.txt: {ex}", flush=True)


# ── STREAM-FORMAT GLOBALS — initialised here, overwritten by stream setup ────
# These MUST live before the try-block so the try-block's assignments win.
_sys_native_rate     = SAMPLE_RATE
_sys_native_channels = 1
_sys_chunk_frames    = CHUNK_FRAMES
_sys_use_loopback    = False
_loopback_candidates   = []
# Every loopback Windows listed at start, including ones skipped on purpose (they share the mic's audio engine).
# A default output in here is known, not new, so it must not be reported as a device that appeared later.
_all_loopback_names    = []
_active_loopback_index = 0
# Which candidate is the machine's default output, or -1 when unknown. The
# default output IS system audio: it is where the interviewer's voice plays.
# Silence on it means nobody is talking, so it is the one device the silence
# rotation must never walk away from.
_default_loopback_index = -1
_hang_swaps = 0   # loopbacks abandoned this session for hanging
_mic_device_name       = ""   # set once the mic device is resolved below
_mic_device_index      = None # which device index that name refers to
_silent_chunk_count    = 0
SILENCE_HOTSWAP_LIMIT  = 35
LIVE_THRESHOLD         = 400
_last_pause_state      = True   # engine starts muted; log the first observed transition too
_default_silence_noted = False  # say "staying put" once, not every 3.5s
_probe_cursor          = 0      # where the next signal sweep resumes
_last_default_output_check_at = 0.0
_last_default_output_name = ""
# Fast enough to catch a headset/dock/meeting-device switch before the next
# question, slow enough that device enumeration is negligible beside audio I/O.
DEFAULT_OUTPUT_CHECK_SECS = 2.0
# How many devices one sweep may open. Each costs PROBE_TIMEOUT, and this runs
# on the capture thread, so a full fourteen-device sweep would stall audio for
# seconds. Four keeps a sweep under a second and the cursor covers the rest.
PROBE_BATCH            = 4
PROBE_TIMEOUT          = 0.2
# Amplitude that counts as somebody actually talking, matching the startup
# selection's own threshold rather than inventing a second number.
PROBE_SIGNAL_THRESHOLD = 50
_sys_hang_count        = 0      # consecutive system-audio read hangs/errors (both mode)
SYS_HANG_DISABLE_LIMIT = 1      # a stuck loopback must never delay microphone transcription
SYS_READ_TIMEOUT_SECS  = 0.20   # system audio must never hold up the microphone

# ── A MICROPHONE THAT HEARS NOTHING ──────────────────────────────────────────
#
# The selected input can be open, healthy, and completely silent. Virtual
# devices are the usual cause and they are everywhere: SteelSeries Sonar,
# NVIDIA Broadcast, VB-Cable, Krisp, Discord. Each installs itself in front of
# the real microphone, and when its software is not running - or its input is
# muted, or it was set up for a headset that is unplugged - it hands out
# silence. Windows still lists it, still calls it default, still opens it
# without error.
#
# Measured on a real machine: the selected device peaked at 1 against a 400
# threshold while the laptop's own array peaked at 10,117. Both open. One deaf.
#
# The app could not tell that from a quiet room, so it sat there transcribing
# nothing. A user does not investigate that. They speak, get nothing, and
# uninstall - and they are right to, because from where they sit the product
# does not work.
#
# The one moment this is solvable is while they are talking: a dead device and
# a quiet room look identical at rest and completely different when there is a
# voice in the room. So after a few seconds of listening to absolute silence,
# ask every other input the only question that matters - can you hear this? -
# and move to whichever one can.
#
# Nobody is asked to open Settings. They speak, and a few seconds later words
# appear.
_mic_ever_heard        = False  # has this device produced real signal, ever
_mic_quiet_reads       = 0      # consecutive reads at effectively zero
_mic_autoswitch_attempts = 0    # searches for a working microphone so far
_mic_noise_noted       = False  # static from the current mic already reported
MIC_AUTOSWITCH_MAX_ATTEMPTS = 3   # per loss of signal; hearing a voice again resets it
_mic_dead_reads         = 0      # consecutive reads with no signal at all (not a quiet room)
_last_sys_sound_at      = 0.0    # when system audio last carried sound
_last_words_at          = 0.0    # when speech recognition last produced words
MIC_WORDS_QUIET_SECS    = 8.0    # no mic search while words arrived this recently
_mic_last_search_at     = 0.0    # when the last microphone search ran
MIC_RESEARCH_BACKOFF_SECS = 30.0 # after the first three, search again this often
MIC_DEAD_LEVEL          = 8      # a working mic in a quiet room reads 25 to 150
# "Someone is talking" was a fixed level of 400. A laptop mic array with Windows' +15 dB boost reads about 1200 in a
# quiet room (owner, 2026-12-13), so the app saw talking all the time, and every pause of 15 s looked like "speech but
# no words": the app restarted the speech engine and lost what was said during the restart ("I speak, pause, speak, and
# it does not take"). Talking is now measured against this mic's own room level: the quiet end of the last few seconds.
MIC_VOICE_MIN           = 400    # never below the old level, so quiet rooms behave exactly as before
MIC_VOICE_OVER_ROOM     = 2.5    # a voice is this many times the room level
MIC_ROOM_WINDOW         = 80     # chunks of history (about 8 s at 100 ms)
_mic_level_history      = deque(maxlen=MIC_ROOM_WINDOW)


def _mic_voice_level(history) -> int:
    """The level above which a mic chunk counts as someone talking: MIC_VOICE_MIN, or MIC_VOICE_OVER_ROOM times this
    mic's room level (the 20th percentile of recent chunks: the gaps between words, not the words), whichever is higher."""
    if len(history) < 10:
        return MIC_VOICE_MIN
    ordered = sorted(history)
    room = ordered[len(ordered) // 5]
    return max(MIC_VOICE_MIN, int(room * MIC_VOICE_OVER_ROOM))
# A mixed capture iteration is closer to 0.3-0.5s on Windows because the
# loopback read is bounded too. The old 40/100-read limits therefore became
# roughly 20/50 seconds in practice. A digitally dead virtual microphone sits
# at level 0-8 while a real quiet microphone still has an ambient floor around
# 25-150, so this faster check does not confuse a quiet room with a dead route.
MIC_DEAD_READS_BEFORE_RESEARCH = 40   # 4 seconds at 100 ms per read
MIC_QUIET_READS_BEFORE_SWITCH = 20    # 2 seconds of digital silence at startup
MIC_SIGNAL_THRESHOLD          = 400   # same figure the rest of the file uses


def _mic_needs_recovery(ever_heard, dead_reads):
    """Quiet ambient audio is not evidence of a disconnected device."""
    threshold = (MIC_DEAD_READS_BEFORE_RESEARCH if ever_heard
                 else MIC_QUIET_READS_BEFORE_SWITCH)
    return dead_reads >= threshold


_NOT_A_MIC = ("stereo mix", "what u hear", "what you hear", "wave out mix", "wave out", "cable output", "voicemeeter out")


def _real_input_devices(audio, exclude_index=None):
    """Input devices that could plausibly be a microphone.

    Loopbacks are system audio, not a voice. The Sound Mapper and the Primary
    Sound Capture Driver forward to the default device, which is the thing
    already suspected, so testing them re-asks a question that has failed.
    """
    out = []
    for i in range(audio.get_device_count()):
        try:
            info = audio.get_device_info_by_index(i)
        except Exception:
            continue
        if i == exclude_index:
            continue
        if int(info.get("maxInputChannels", 0)) <= 0:
            continue
        name = str(info.get("name", ""))
        low = name.lower()
        if "[loopback]" in low or "sound mapper" in low or "primary sound capture" in low:
            continue
        # Inputs that record the computer's own sound, never a voice. A laptop with no mic had Stereo Mix turned on
        # while trying to fix it, Windows made it the default input, and the person spoke into nothing (2026-10-22).
        if any(w in low for w in _NOT_A_MIC):
            continue
        # DirectSound inputs opened at 16 kHz mono return static on this driver
        # stack (see _is_capture_noise), so they are never offered as a switch.
        try:
            api = str(audio.get_host_api_info_by_index(info.get("hostApi", -1)).get("name", ""))
        except Exception:
            api = ""
        if "directsound" in api.lower():
            continue
        out.append((i, name))
    return out


def _input_devices_seen(audio):
    """Every input Windows listed and why it was not taken as a microphone, for the no microphone report.

    Office desktops reported "No microphone on this computer" and nobody could tell whether the computer had none or
    a real one was skipped here (owner, 2026-11-16). Device names only, cut short; the line goes in the problem report.
    """
    parts = []
    try:
        for i in range(audio.get_device_count()):
            try:
                info = audio.get_device_info_by_index(i)
            except Exception:
                continue
            if int(info.get("maxInputChannels", 0)) <= 0:
                continue
            name = str(info.get("name", ""))
            low = name.lower()
            try:
                api = str(audio.get_host_api_info_by_index(info.get("hostApi", -1)).get("name", ""))
            except Exception:
                api = ""
            if "[loopback]" in low:
                why = "loopback"
            elif "sound mapper" in low or "primary sound capture" in low:
                why = "mapper"
            elif any(w in low for w in _NOT_A_MIC):
                why = "not a mic"
            elif "directsound" in api.lower():
                why = "directsound"
            else:
                why = "mic"
            parts.append(f"{name[:40]} ({api.replace('Windows ', '')[:12]}, {why})")
    except Exception as ex:
        return f"could not list: {type(ex).__name__}"
    return "; ".join(parts) if parts else "none"


def _find_a_microphone_that_hears(audio, exclude_index, sample_secs=0.4):
    """The loudest input device that is picking up sound right now.

    Called only while the user is known to be speaking, which is what makes
    the answer meaningful. Each device is opened briefly on its own stream;
    the current one stays open throughout, so a probe that fails everywhere
    leaves the engine exactly as it was.
    """
    best = None
    for index, name in _real_input_devices(audio, exclude_index):
        try:
            probe = audio.open(format=pyaudio.paInt16, channels=1, rate=SAMPLE_RATE,
                               input=True, input_device_index=index,
                               frames_per_buffer=CHUNK_FRAMES)
        except Exception:
            continue
        try:
            peak = 0
            noisy = False
            deadline = time.time() + sample_secs
            while time.time() < deadline:
                chunk = probe.read(CHUNK_FRAMES, exception_on_overflow=False)
                if _is_capture_noise(chunk):
                    noisy = True
                    break
                peak = max(peak, _signal_level(chunk))
            if noisy:
                print(f">>> MIC probe [{index}] {name}: static, not a voice. Skipped.", flush=True)
            elif peak > MIC_SIGNAL_THRESHOLD and (best is None or peak > best[2]):
                best = (index, name, peak)
        except Exception:
            pass
        finally:
            try: probe.close()
            except Exception: pass
    return best

try:
    p = pyaudio.PyAudio()
    write_devices_file(p)

    # A computer with no microphone at all (most desktops) used to have its SPEAKER loopback picked as the
    # "microphone", because it is the only input device Windows lists there. The engine then listened to a
    # silent speaker, nothing was heard, and nothing on screen said why (India tester, 2026-10-18).
    # Interview mode only needs the computer's sound, so it carries on with that. Practice mode needs a voice:
    # it says so and waits, checking every few seconds, so plugging in earphones is all it takes.
    if args.mode in ("both", "mic") and not _real_input_devices(p):
        # "device" keeps it in the app's problem report tail (ClientErrorReporter.TechWords).
        print(f">>> INPUT device list: {_input_devices_seen(p)[:175]}", flush=True)
        if args.mode == "both":
            print(">>> NO_MICROPHONE: this computer has no microphone; listening to the computer's sound only.",
                  flush=True)
            args.mode = "system"
        else:
            print(">>> NO_MICROPHONE_WAITING: this computer has no microphone. Waiting for one to be plugged in.",
                  flush=True)
            while not _real_input_devices(p):
                time.sleep(3)
                try:
                    p.terminate()
                except Exception:
                    pass
                p = pyaudio.PyAudio()   # a fresh PortAudio is the only way to see a device added after start
            write_devices_file(p)
            print(">>> MICROPHONE CONNECTED: a microphone was plugged in; listening.", flush=True)

    # ── MIC STREAM — only opened in "both" mode ──────────────────────────────
    mic_stream = None
    if args.mode in ("both", "mic"):
        _native_mic = _open_native("REPLYSIS_MIC_PIPE", "MIC")
    if _native_mic is not None:
        mic_stream = _native_mic
        _mic_native_rate     = SAMPLE_RATE
        _mic_native_channels = 1
        _mic_chunk_frames    = CHUNK_FRAMES
        _mic_device_index    = None
        _mic_device_name     = "Windows default microphone"
        print(">>> MIC stream opened OK: Windows default microphone (from the app)", flush=True)
    elif args.mode in ("both", "mic"):
        mic_kwargs = dict(
            format=pyaudio.paInt16,
            channels=1,
            rate=SAMPLE_RATE,
            input=True,
            frames_per_buffer=CHUNK_FRAMES,
        )
        # Legacy MME passthrough devices ("Microsoft Sound Mapper - Input",
        # "Primary Sound Capture Driver") are not real capture endpoints — they
        # proxy the default device and are prone to closing mid-session, which was
        # crashing the engine into a restart loop. If one is selected, ignore it and
        # fall back to the real default input.
        _LEGACY_MME = ("microsoft sound mapper", "primary sound capture")
        chosen_device = args.device

        # A device NUMBER does not identify a device for long.
        #
        # Windows renumbers audio endpoints whenever one appears, disappears, or
        # a driver reinitialises. Measured on one machine fifteen minutes apart,
        # with nothing done deliberately in between:
        #
        #     first:   [4] Microphone Array (Intel)   [17] SteelSeries Sonar
        #     second:  [4] SteelSeries Sonar          [17] Microphone Array
        #
        # They swapped. The app stores the index, so a user who picks their
        # microphone from the list is storing a number that may point at
        # something else after a reboot, a headset unplug, or a driver update.
        # They then get silence from a device they never chose, having done
        # everything right - which is worse than never having chosen at all.
        #
        # So the NAME is authoritative when it is given, and the index is only
        # a hint used when no name matches. Exact match first, then a prefix
        # match, since Windows appends and trims decorations like "(2- ...)".
        if args.device_name:
            wanted = args.device_name.strip().lower()
            match = None
            for i in range(p.get_device_count()):
                try:
                    info = p.get_device_info_by_index(i)
                except Exception:
                    continue
                if int(info.get('maxInputChannels', 0)) <= 0:
                    continue
                nm = str(info.get('name', '')).strip().lower()
                if nm == wanted:
                    match = i
                    break
                if match is None and (nm.startswith(wanted[:24]) or wanted.startswith(nm[:24])):
                    match = i
            if match is not None:
                if match != chosen_device:
                    print(f">>> MIC resolved by name to [{match}] "
                          f"{args.device_name} (index said {chosen_device})", flush=True)
                chosen_device = match
            else:
                print(f">>> MIC named '{args.device_name}' is not present; "
                      f"falling back to the stored index.", flush=True)

        if chosen_device is not None:
            try:
                nm = p.get_device_info_by_index(chosen_device).get('name', '').lower()
                if any(k in nm for k in _LEGACY_MME):
                    print(f">>> MIC device [{chosen_device}] is a legacy passthrough "
                          f"({nm}) — using the real default input instead.", flush=True)
                    chosen_device = None
                elif "[loopback]" in nm:
                    print(f">>> MIC device [{chosen_device}] is a speaker loopback ({nm}), not a "
                          f"microphone — using a real microphone instead.", flush=True)
                    chosen_device = None
            except Exception:
                chosen_device = None

        if chosen_device is not None:
            mic_kwargs["input_device_index"] = chosen_device
            dev_name = p.get_device_info_by_index(chosen_device)['name']
            _mic_device_name = dev_name
            _mic_device_index = chosen_device
            print(f">>> MIC device [{chosen_device}]: {dev_name}", flush=True)
        else:
            # No default input device is not the same as no input device.
            #
            # get_default_input_device_info() raises when Windows has no input
            # marked as default, which happens on a machine where nothing has
            # ever been recorded - a fresh install, a desktop whose only
            # microphone is in a monitor or a webcam, a laptop where the driver
            # installed without claiming the default. The exception surfaced as
            # "FATAL: Cannot open audio stream - No Default Input Device
            # Available", the engine died, the app restarted it with backoff,
            # and it failed again for exactly the same reason, forever.
            #
            # A real user hit this on a laptop that reported two devices. There
            # were microphones. None of them was the default, and nothing looked
            # past the default to find one.
            default_index = None
            try:
                info = p.get_default_input_device_info()
                if "[loopback]" in str(info.get('name', '')).lower():
                    raise OSError("the default input is a speaker loopback, not a microphone")
                default_index = info['index']
                _mic_device_name = info.get('name', '')
                _mic_device_index = default_index
                print(f">>> MIC: using default input device ({_mic_device_name})", flush=True)
            except Exception:
                # Real hardware before the virtual passthroughs.
                #
                # "Microsoft Sound Mapper - Input" is index 0 on most machines
                # and is not a microphone: it forwards to whatever the system
                # default is. On a machine with no default - which is precisely
                # the case being handled here - it is the one device most
                # likely to fail for the same reason again. The first version
                # of this fallback picked it, which a test that forced the path
                # caught immediately.
                #
                # "Primary Sound Capture Driver" is the DirectSound equivalent
                # and has the same problem.
                VIRTUAL = ("sound mapper", "primary sound capture")

                def input_devices():
                    for i in range(p.get_device_count()):
                        try:
                            info = p.get_device_info_by_index(i)
                        except Exception:
                            continue
                        if int(info.get('maxInputChannels', 0)) > 0:
                            yield i, info

                candidates = [(i, info) for i, info in input_devices()
                              if "[loopback]" not in str(info.get('name', '')).lower()]
                real = [(i, info) for i, info in candidates
                        if not any(v in str(info.get('name', '')).lower() for v in VIRTUAL)]

                # The mapper is still better than nothing, so it stays as a last
                # resort rather than being excluded outright.
                for i, info in (real + candidates):
                    default_index = i
                    _mic_device_name = info.get('name', '')
                    _mic_device_index = i
                    mic_kwargs["input_device_index"] = i
                    print(f">>> MIC: no default input device; using [{i}] "
                          f"{_mic_device_name}", flush=True)
                    break

                if default_index is None:
                    # Genuinely no microphone. Distinct from the case above and
                    # said differently, because one is the app's problem to work
                    # around and the other is a fact about the machine that only
                    # the user can change.
                    print(">>> FATAL: NO_INPUT_DEVICE - this machine has no "
                          "microphone the app can use.", flush=True)
                    sys.exit(3)

        _mic_native_rate     = SAMPLE_RATE
        _mic_native_channels = 1
        _mic_chunk_frames    = CHUNK_FRAMES

        try:
            mic_stream = open_stream_with_timeout(p, mic_kwargs)
            print(">>> MIC stream opened OK (16kHz mono)", flush=True)
        except Exception as ex_mic1:
            print(f">>> MIC 16kHz open failed ({ex_mic1}) — attempting native device rate fallback...", flush=True)
            try:
                # Same reasoning as above: fall back to whatever input device
                # exists rather than insisting on a default that may not be set.
                if chosen_device is not None:
                    target_dev_idx = chosen_device
                elif mic_kwargs.get("input_device_index") is not None:
                    target_dev_idx = mic_kwargs["input_device_index"]
                else:
                    target_dev_idx = p.get_default_input_device_info()['index']
                dev_info = p.get_device_info_by_index(target_dev_idx)
                n_rate = int(dev_info.get('defaultSampleRate', 44100))
                n_ch   = max(1, min(int(dev_info.get('maxInputChannels', 1)), 2))
                n_chunk = max(CHUNK_FRAMES, int(CHUNK_FRAMES * n_rate / SAMPLE_RATE))

                mic_kwargs["rate"] = n_rate
                mic_kwargs["channels"] = n_ch
                mic_kwargs["frames_per_buffer"] = n_chunk
                mic_kwargs["input_device_index"] = target_dev_idx

                mic_stream = open_stream_with_timeout(p, mic_kwargs)
                _mic_native_rate     = n_rate
                _mic_native_channels = n_ch
                _mic_chunk_frames    = n_chunk
                print(f">>> MIC stream opened OK with native settings: {n_rate}Hz {n_ch}ch", flush=True)
            except Exception as ex_mic2:
                # Last resort: every other microphone entry Windows lists, each at its own rate. The same physical mic
                # appears once per audio system (MME, DirectSound, WASAPI), and when one refuses (a driver that rejects
                # shared mode, an Insider build, an app holding the WASAPI endpoint) another usually opens. Seen on a
                # Windows 26300 laptop where both tries above failed and the session had no microphone at all
                # (2026-10-21). Real devices first, the sound mapper last; loopback entries are never a microphone.
                mic_stream = None
                tried = {mic_kwargs.get("input_device_index")}
                others = []
                for i in range(p.get_device_count()):
                    try:
                        info = p.get_device_info_by_index(i)
                    except Exception:
                        continue
                    name = str(info.get('name', ''))
                    if i in tried or int(info.get('maxInputChannels', 0)) <= 0 or "[loopback]" in name.lower():
                        continue
                    mapper = any(v in name.lower() for v in ("sound mapper", "primary sound capture"))
                    others.append((1 if mapper else 0, i, info))
                for _, i, info in sorted(others, key=lambda x: (x[0], x[1])):
                    rate = int(info.get('defaultSampleRate', 44100))
                    ch = max(1, min(int(info.get('maxInputChannels', 1)), 2))
                    chunk = max(CHUNK_FRAMES, int(CHUNK_FRAMES * rate / SAMPLE_RATE))
                    try:
                        mic_stream = open_stream_with_timeout(p, dict(mic_kwargs, rate=rate, channels=ch,
                                                                      frames_per_buffer=chunk, input_device_index=i))
                    except Exception:
                        continue
                    _mic_native_rate, _mic_native_channels, _mic_chunk_frames = rate, ch, chunk
                    _mic_device_index, _mic_device_name = i, info.get('name', '')
                    print(f">>> MIC stream opened OK on another entry: [{i}] {_mic_device_name} {rate}Hz {ch}ch", flush=True)
                    break
                if mic_stream is None:
                    print(f">>> WARNING: Mic fallback failed ({ex_mic2})", flush=True)
    else:
        print(">>> MIC: skipped (system-audio-only mode)", flush=True)

    # Microphone-only means exactly that. This is the fallback for a machine
    # where system audio cannot be captured at all, so hunting for a loopback
    # device here would spend seconds probing hardware that is already known
    # not to work, and could succeed onto the wrong thing.
    if args.mode == "mic":
        sys_stream = None
        print(">>> SYSTEM AUDIO: skipped (microphone-only mode).", flush=True)

    # ── SYSTEM AUDIO FROM A FIFO (macOS) ─────────────────────────────────────────
    #
    # On macOS a helper process cannot capture system audio at all. It does not
    # inherit the app's screen-recording grant, so the OS hands it silence
    # rather than an error — measured at peak 0.000, which looks exactly like a
    # quiet room and is why this was hard to diagnose.
    #
    # So the Mac app runs its own CoreAudio tap inside the app process, writes
    # 16kHz mono s16le to a FIFO, and passes the path here. Windows opens a
    # WASAPI loopback directly and never sets this.
    #
    # Presented as something with a .read() so the rest of the engine — the
    # mixer, the hot-swap logic, the level probes — needs no knowledge of it.
    if args.mode != "mic" and not args.sysfifo:
        _native_sys = _open_native("REPLYSIS_SYS_PIPE", "SYSTEM AUDIO")
        if _native_sys is not None:
            sys_stream = _native_sys
            _sys_native_rate     = SAMPLE_RATE
            _sys_native_channels = 1
            _sys_chunk_frames    = CHUNK_FRAMES
            _sys_use_loopback    = False
            print(">>> SYSTEM AUDIO (native): the computer's sound, from the app", flush=True)

    if args.sysfifo and args.mode != "mic":
        class _FifoStream:
            """
            A PyAudio-shaped reader over a FIFO of 16kHz mono s16le.

            Two bugs have lived here, and the second was worse than the first.

            The first died when a writer closed: it shut the handle, called a
            blocking open() on a FIFO nobody was writing to, and left the closed
            handle in place when that did not return. Every later read raised on
            it. Measured on macOS at 85,895 errors in fourteen seconds.

            The fix for that introduced the second. A read on a quiet FIFO
            raises EAGAIN, and the reader answered it by manufacturing a chunk
            of silence and returning immediately — so the caller looped, and it
            produced silence as fast as the CPU allowed. Measured at 141,980
            silence chunks, 14,198 seconds of audio, in a thirty second run
            against twelve seconds of real speech: roughly 470x realtime,
            burying the speech at 400:1 and returning an empty transcript.

            That one was worse because it broke the normal path rather than the
            edge case. A session that never cycled its writer still worked under
            the first bug; under the second nothing worked at all.

            The lesson is that this has to behave like an audio device, not like
            a file. A device hands over 1600 frames every 100ms and blocks in
            between; a FIFO hands over what it has and says EAGAIN. So the
            waiting a device does for free has to be done here explicitly, and
            every path out of read() takes about one chunk duration whether it
            found audio, silence, or no writer at all.

            select() is what does the waiting: it returns the instant data
            arrives, and costs nothing while it does not.
            """

            COMPLAIN_EVERY = 5.0    # seconds between log lines, at most

            def __init__(self, path):
                self.path = path
                self._fd = None
                self._next_complain = 0.0
                self._open()

            def _open(self):
                """Attach if a writer is there. Never blocks, never raises.

                Attempted on every read that finds no handle, not on a timer. A
                throttle here cost up to half a second of audio each time the
                tap cycled, and the tap cycles on every mode switch, so that is
                the interviewer speaking rather than idle time. Opening a FIFO
                with O_NONBLOCK returns immediately whether or not a writer is
                there, so there is nothing to protect against by waiting.
                """
                try:
                    flags = os.O_RDONLY
                    if hasattr(os, "O_NONBLOCK"):
                        flags |= os.O_NONBLOCK
                    self._fd = os.open(self.path, flags)
                except Exception as e:
                    self._fd = None
                    self._complain(f"FIFO not ready ({e})")

            def _drop(self):
                """Let go of the handle, so nothing is ever read from a dead one."""
                fd, self._fd = self._fd, None
                if fd is not None:
                    try:
                        os.close(fd)
                    except Exception:
                        pass

            def _complain(self, message):
                now = time.time()
                if now < self._next_complain:
                    return
                self._next_complain = now + self.COMPLAIN_EVERY
                print(f">>> SYS FIFO: {message}", flush=True)

            @staticmethod
            def _rest(deadline):
                """Sleep out the remainder of this chunk's time, if any."""
                left = deadline - time.monotonic()
                if left > 0:
                    time.sleep(left)

            def read(self, frames, exception_on_overflow=False):
                want = frames * 2                      # s16le mono
                deadline = time.monotonic() + frames / float(SAMPLE_RATE)

                def padded(buf):
                    """One buffer's worth, silence where the audio was not."""
                    self._rest(deadline)
                    return buf + b"\x00" * (want - len(buf))

                if self._fd is None:
                    self._open()
                    if self._fd is None:
                        return padded(b"")

                buf = b""
                while len(buf) < want:
                    try:
                        chunk = os.read(self._fd, want - len(buf))
                    except BlockingIOError:
                        # A writer is attached and has nothing this instant.
                        # Wait for it, up to the rest of this chunk's time —
                        # returning immediately here is what produced silence
                        # at 470x realtime.
                        left = deadline - time.monotonic()
                        if left <= 0:
                            return padded(buf)
                        try:
                            import select
                            ready, _, _ = select.select([self._fd], [], [], left)
                        except Exception:
                            time.sleep(min(left, 0.005))
                            continue
                        if not ready:
                            return padded(buf)
                        continue
                    except Exception as e:
                        self._drop()
                        self._complain(f"read failed, will reattach ({e})")
                        return padded(buf)

                    if not chunk:
                        # Empty from a non-blocking FIFO means every writer has
                        # gone. Let the handle go and reattach on the next read.
                        self._drop()
                        self._complain("writer closed, waiting for it to return")
                        return padded(buf)

                    buf += chunk
                return buf

            def get_read_available(self):
                """Frames waiting in the FIFO right now, like PyAudio's call of the same name.

                The mixing loop asks this before every read of the computer's sound (it reads
                only what is already there, so a quiet source never delays the microphone).
                Without it the call raised, the loop's except turned that into "no audio",
                and on macOS the computer's sound never reached the recogniser in "both"
                mode: the interviewer was heard only through the microphone (Mac, 2026-11-13).
                """
                if self._fd is None:
                    self._open()
                    if self._fd is None:
                        return 0
                try:
                    import fcntl, termios, struct
                    raw = fcntl.ioctl(self._fd, termios.FIONREAD, b"\0\0\0\0")
                    return max(0, struct.unpack("i", raw)[0] // 2)
                except Exception as e:
                    self._complain(f"could not ask how much is waiting ({e})")
                    return 0

            def stop_stream(self):
                pass

            def close(self):
                self._drop()

        try:
            sys_stream = _FifoStream(args.sysfifo)
            _sys_native_rate     = SAMPLE_RATE
            _sys_native_channels = 1
            _sys_chunk_frames    = CHUNK_FRAMES
            _sys_use_loopback    = False
            print(f">>> SYSTEM AUDIO (FIFO): {args.sysfifo} 16000Hz 1ch", flush=True)
        except Exception as fifo_error:
            print(f">>> FIFO open failed ({fifo_error}) — no system audio this session.", flush=True)
            sys_stream = None

    # ── SYSTEM AUDIO STREAM ──────────────────────────────────────────────────────
    # Priority: 1) WASAPI loopback (captures default output device — no VB-Cable needed)
    #           2) Explicit --sysdevice arg  3) VB-Cable
    if args.mode == "mic":
        sys_device_index = None
    elif args.sysfifo or _native_sys is not None:
        # The FIFO above (or the app's native pipe) is the system audio. Hunting for a loopback device as
        # well would open a second source and mix the machine's own output into
        # a feed that already has it.
        sys_device_index = None
    else:
        sys_stream = None
        sys_device_index = args.sysdevice

    # 1. Try WASAPI loopback unless the user pinned an explicit device
    if args.mode != "mic" and not args.sysfifo and _native_sys is None and sys_device_index is None:
        loopback = find_wasapi_loopback_device(p)
        if loopback is not None:
            lb_idx, lb_rate, lb_ch = loopback
            # Chunk size at native rate that equals CHUNK_FRAMES at 16 kHz
            lb_chunk = max(CHUNK_FRAMES, int(CHUNK_FRAMES * lb_rate / SAMPLE_RATE))
            try:
                sys_stream = open_stream_with_timeout(p, dict(
                    format=pyaudio.paInt16,
                    channels=lb_ch,
                    rate=lb_rate,
                    input=True,
                    input_device_index=lb_idx,
                    frames_per_buffer=lb_chunk,
                ))
                dev_name = p.get_device_info_by_index(lb_idx)['name']
                print(f">>> SYSTEM AUDIO (WASAPI loopback): [{lb_idx}] {dev_name} {lb_rate}Hz {lb_ch}ch", flush=True)
                _sys_native_rate     = lb_rate
                _sys_native_channels = lb_ch
                _sys_chunk_frames    = lb_chunk
                _sys_use_loopback    = True
            except Exception as e:
                # A Cirrus Logic laptop refused its own speakers' loopback with "-9996 Invalid device" and the engine went
                # straight to a VB-Cable that carried nothing (2026-10-21). Try once more, then the other real speakers,
                # each with its own channel count and then stereo and mono, which some drivers accept instead.
                print(f">>> WASAPI loopback open failed: {e} — trying again and the other speakers.", flush=True)
                sys_stream = None
                retry = ([c for c in _loopback_candidates if c['index'] == lb_idx]
                         + [c for c in _loopback_candidates if c['index'] != lb_idx and 'cable' not in c['name'].lower()])
                for n_try, cand in enumerate(retry):
                    if n_try == 0:
                        time.sleep(0.3)
                    for ch_try in dict.fromkeys((cand['channels'], 2, 1)):
                        chunk_try = max(CHUNK_FRAMES, int(CHUNK_FRAMES * cand['rate'] / SAMPLE_RATE))
                        try:
                            sys_stream = open_stream_with_timeout(p, dict(
                                format=pyaudio.paInt16, channels=ch_try, rate=cand['rate'], input=True,
                                input_device_index=cand['index'], frames_per_buffer=chunk_try,
                            ))
                        except Exception:
                            sys_stream = None
                            continue
                        _sys_native_rate, _sys_native_channels, _sys_chunk_frames = cand['rate'], ch_try, chunk_try
                        _sys_use_loopback = True
                        _active_loopback_index = _loopback_candidates.index(cand)
                        print(f">>> SYSTEM AUDIO (WASAPI loopback, retry): [{cand['index']}] {cand['name']} "
                              f"{cand['rate']}Hz {ch_try}ch", flush=True)
                        break
                    if sys_stream is not None:
                        break
                if sys_stream is None:
                    print(">>> WASAPI loopback: no speaker could be opened — trying VB-Cable.", flush=True)

    # 2. Fall back to VB-Cable (or explicit --sysdevice)
    if sys_stream is None and args.mode != "mic":
        if sys_device_index is None:
            sys_device_index = find_vbcable_device(p)
        if sys_device_index is not None:
            try:
                sys_stream = open_stream_with_timeout(p, dict(
                    format=pyaudio.paInt16,
                    channels=1,
                    rate=SAMPLE_RATE,
                    input=True,
                    input_device_index=sys_device_index,
                    frames_per_buffer=CHUNK_FRAMES,
                ))
                sys_name = p.get_device_info_by_index(sys_device_index)['name']
                print(f">>> SYSTEM AUDIO (VB-Cable): [{sys_device_index}] {sys_name}", flush=True)
                _sys_native_rate     = SAMPLE_RATE
                _sys_native_channels = 1
                _sys_chunk_frames    = CHUNK_FRAMES
                _sys_use_loopback    = False
            except Exception as e:
                print(f">>> WARNING: Could not open system audio stream: {e}", flush=True)
                sys_stream = None
        else:
            print(">>> SYSTEM AUDIO: not available (mic only mode)", flush=True)

except Exception as e:
    print(f">>> FATAL: Cannot open audio stream - {e}", flush=True)
    try: p.terminate()
    except Exception: pass
    sys.exit(1)

SILENCE = b"\x00" * (CHUNK_FRAMES * 2)


def disable_unresponsive_system_audio(reason: str):
    """
    Give up on a stuck loopback stream, after trying the other candidates.

    One device hanging used to end system audio for the whole session, which is
    the wrong conclusion to draw from one bad device. A machine typically offers
    several loopbacks and only one of them is the speakers the meeting is
    actually playing through; the others belong to virtual cables and capture
    tools that accept a stream and then never return a buffer. Picking one of
    those and stopping meant the interviewer was never heard again, and the only
    trace was a line in a debug log the user has no reason to open.

    So the next candidate is tried first, and system audio is only abandoned
    once every one of them has failed.
    """
    global sys_stream, _hang_swaps
    if sys_stream is None:
        return

    # A timeout leaves a daemon thread inside PyAudio's native read. Closing the
    # stream under that thread can crash the interpreter, so abandon the
    # reference and let the thread finish on its own.
    sys_stream = None

    print(f">>> SYSTEM AUDIO: [{_active_loopback_index}] stopped responding — {reason}.", flush=True)

    # Each candidate gets one chance. Without the cap a machine whose loopbacks
    # all hang would rotate between them for the whole session, paying a read
    # timeout every time and never settling.
    _hang_swaps += 1
    if _hang_swaps < len(_loopback_candidates) and _try_next_loopback():
        print(">>> SYSTEM AUDIO: switched to the next output device.", flush=True)
        return

    print(">>> SYSTEM AUDIO unavailable — no output device returned audio. "
          "Running mic-only; your voice still transcribes normally.", flush=True)


# A TV or people talking in the room reach the microphone, and with the computer sound mixed into the same stream they
# landed inside the interviewer's question as random English words, and kept the question from ever ending, so Auto never
# answered (owner, 2026-10-25, a Telugu TV in the room; reproduced: no end of turn at all with TV under the question).
# While the computer plays sound (the interviewer on the call) and for a moment after, the microphone is turned down, so
# the question reaches the speech service clean and is followed by the silence that ends it. A person at the microphone
# talking clearly over the call still comes through.
CALL_SOUND_LEVEL = 400        # system audio peak that counts as the call making sound (as _last_sys_sound_at uses)
MIC_DUCK_AFTER_CALL_S = 1.5   # the quiet after the interviewer stops, which tells the speech service the turn ended
MIC_OVER_CALL_LEVEL = 9000    # a close voice at the microphone: never turned down
MIC_DUCK_GAIN = 0.1
_call_sound_at = 0.0
_duck_noted_at = 0.0


def duck_mic_for_call(mic_data: bytes, mic_amp: int, sys_amp: int, now: float = None) -> bytes:
    """The microphone, turned down while the call is making sound and for MIC_DUCK_AFTER_CALL_S after."""
    global _call_sound_at
    now = time.time() if now is None else now
    if sys_amp > CALL_SOUND_LEVEL:
        _call_sound_at = now
    if now - _call_sound_at > MIC_DUCK_AFTER_CALL_S or mic_amp >= MIC_OVER_CALL_LEVEL or not mic_data:
        return mic_data
    # Said once per stretch, and only when a voice is being turned down: the owner had to shout to be heard
    # (2026-12-13) and the log could not say whether computer sound was holding the microphone down at the time.
    global _duck_noted_at
    if mic_amp > 400 and now - _duck_noted_at > 10:
        _duck_noted_at = now
        print(f">>> MIC turned down: computer sound is playing (mic {mic_amp}, computer {sys_amp})", flush=True)
    n = len(mic_data) // 2
    samples = struct.unpack(f'<{n}h', mic_data[:n * 2])
    return struct.pack(f'<{n}h', *(int(s * MIC_DUCK_GAIN) for s in samples))


def mix_audio(mic_data: bytes, sys_data: bytes) -> bytes:
    """Preserve both sources and their duration in Practice mode.

    Loudness is not speaker identity: choosing the louder source every 100 ms
    removed syllables from the quieter speaker (or let a notification replace
    speech). Pad a short packet rather than truncate the other source's tail.
    Interview mode continues to use system audio only, without this mixer.
    """
    count = max(len(mic_data), len(sys_data)) // 2
    if not count:
        return b""
    mic_data = mic_data[:count * 2].ljust(count * 2, b"\x00")
    sys_data = sys_data[:count * 2].ljust(count * 2, b"\x00")
    if not any(sys_data):
        return mic_data
    if not any(mic_data):
        return sys_data
    fmt = f'<{count}h'
    mic_samples = struct.unpack(fmt, mic_data)
    sys_samples = struct.unpack(fmt, sys_data)
    mixed = [max(-32768, min(32767, int((m * 0.65) + (s * 0.65))))
             for m, s in zip(mic_samples, sys_samples)]
    return struct.pack(fmt, *mixed)


def resample_to_16k_mono(data: bytes, src_rate: int, src_channels: int, out_frames: int) -> bytes:
    """
    Convert PCM S16LE at src_rate/src_channels → 16000 Hz mono.
    Uses linear interpolation — no external libraries needed.
    out_frames: exact number of output samples required.
    """
    n = len(data) // 2
    samples = struct.unpack_from(f'<{n}h', data)

    # Stereo (or multi-channel) → mono
    if src_channels > 1:
        mono_count = n // src_channels
        mono = []
        for i in range(mono_count):
            chunk = samples[i * src_channels:(i + 1) * src_channels]
            mono.append(max(-32768, min(32767, sum(chunk) // src_channels)))
        samples = mono

    src_len = len(samples)
    if src_len == 0:
        return b"\x00" * (out_frames * 2)
    if src_rate == 16000:
        out = list(samples[:out_frames])
    elif src_rate > 16000 and out_frames > 0:
        # DOWNSAMPLING (e.g. 48kHz system-audio loopback -> 16kHz). Average every
        # source sample that maps to an output sample instead of point/linear picking.
        # Plain interpolation has NO anti-aliasing, so frequencies above 8kHz fold back
        # into the voice band and garble the interviewer's audio — a real accuracy hit.
        # Averaging the window acts as a low-pass filter and removes most of that aliasing.
        # Packet duration varies (especially nonblocking WASAPI reads). The
        # physical sample rates determine pitch; buffer length must not stretch
        # a short packet to a full 100 ms. Missing frames are silence.
        ratio = src_rate / 16000.0
        out = []
        for i in range(out_frames):
            start = int(i * ratio)
            end   = int((i + 1) * ratio)
            if end <= start:
                end = start + 1
            if end > src_len:
                end = src_len
            if start >= src_len:
                out.append(0)
                continue
            acc = 0
            for j in range(start, end):
                acc += samples[j]
            out.append(max(-32768, min(32767, acc // (end - start))))
    else:
        # Upsampling or equal-ish rate: linear interpolation is fine (no aliasing risk).
        ratio = src_rate / 16000.0
        out = []
        for i in range(out_frames):
            pos  = i * ratio
            i0   = int(pos)
            if i0 >= src_len:
                out.append(0)
                continue
            i1   = min(i0 + 1, src_len - 1)
            frac = pos - i0
            val  = int(samples[i0] * (1.0 - frac) + samples[i1] * frac)
            out.append(max(-32768, min(32767, val)))

    # Pad/trim to exactly out_frames
    if len(out) < out_frames:
        out += [0] * (out_frames - len(out))
    else:
        out = out[:out_frames]

    return struct.pack(f'<{out_frames}h', *out)


# (stream-format globals are initialised before the try-block above)


# ── TRANSCRIPT TEXT BUILDER ───────────────────────────────────────────────────
# Adaptive confidence filtering keeps quiet speech while removing isolated guesses.
# Quiet voices often produce uniformly lower confidence, so they use a gentler word
# floor. Clear segments use the stronger floor to prevent random background words.
CONFIDENCE_THRESHOLD       = 0.35
QUIET_CONFIDENCE_THRESHOLD = 0.18
QUIET_SEGMENT_CEILING      = 0.45
SEGMENT_CONF_FLOOR         = 0.16

def build_text_from_results(results):
    # Compute average confidence across word tokens (punctuation excluded from avg)
    word_confs = [
        res["alternatives"][0].get("confidence", 1.0)
        for res in results
        if res.get("alternatives") and res.get("type") != "punctuation"
    ]
    average_confidence = sum(word_confs) / len(word_confs) if word_confs else 1.0
    if word_confs and average_confidence < SEGMENT_CONF_FLOOR:
        avg = average_confidence
        words = [r["alternatives"][0].get("content", "") for r in results if r.get("alternatives")]
        print(f">>> DEBUG: segment DROPPED (avg confidence {avg:.2f} < {SEGMENT_CONF_FLOOR}) — words were: {words}", flush=True)
        return ""   # skip entire low-confidence segment

    # Tell the app how sure the recogniser was.
    #
    # This number is computed here and thrown away. The clients only ever see
    # surviving text, so they judge whether a transcript is real by looking at
    # its grammar - and that cannot work. The Mac session measured it: scoring
    # by function-word ratio put "Explain TCP three way handshake" at 0.20 and
    # the worst non-English garbage at 0.22. They overlap. Any threshold that
    # catches the noise also rejects a legitimate short technical question,
    # which mid-interview is far worse than the noise.
    #
    # Confidence is the signal that actually separates them, because it is
    # measuring the right thing: speech in another language transcribed as
    # English scores low precisely because the recogniser was guessing.
    #
    # Emitted for every segment so a client can hold a stricter floor for
    # ANSWERING than the engine holds for DISPLAYING. Showing a doubtful line
    # costs nothing and may be right; spending a credit answering it is a
    # decision the app should be able to make with the evidence.
    if word_confs:
        print(f">>> SEGMENT CONF: {average_confidence:.2f}", flush=True)

    word_confidence_floor = (
        QUIET_CONFIDENCE_THRESHOLD
        if average_confidence < QUIET_SEGMENT_CEILING
        else CONFIDENCE_THRESHOLD
    )

    if not results:
        print(">>> DEBUG: empty results array from Speechmatics (no words recognized yet)", flush=True)

    text = ""
    dropped_words = []
    for res in results:
        if not res.get("alternatives"):
            continue
        alt     = res["alternatives"][0]
        word    = alt["content"]
        is_punc = res.get("type") == "punctuation"
        if not is_punc and alt.get("confidence", 1.0) < word_confidence_floor:
            dropped_words.append(f"{word}({alt.get('confidence', 1.0):.2f})")
            continue   # drop low-confidence word
        if is_punc:
            text = text.rstrip() + word + " "
        else:
            text += word + " "

    if results and not text.strip() and dropped_words:
        print(f">>> DEBUG: every word this segment fell below confidence floor "
              f"({word_confidence_floor:.2f}) — dropped: {dropped_words}", flush=True)

    return text


# ── INDEPENDENT WATCHDOG THREAD ────────────────────────────────────────────────
# Runs on its own wall-clock timer, completely decoupled from MixedStream.read()'s
# call cadence (which depends on the SDK/PyAudio and may not be a steady 100ms —
# a slow-draining WASAPI loopback device, for example, could throttle it far more
# than expected). This gives ground truth on pause.flag regardless of that.
def _pause_flag_watchdog():
    last = None
    while True:
        try:
            cur = os.path.exists(PAUSE_FLAG)
            if cur != last:
                print(f">>> WATCHDOG: pause.flag {'SET' if cur else 'CLEARED'} "
                      f"(path={PAUSE_FLAG})", flush=True)
                last = cur
        except Exception as ex:
            print(f">>> WATCHDOG error: {ex}", flush=True)
        time.sleep(0.25)

threading.Thread(target=_pause_flag_watchdog, daemon=True).start()


# ══════════════════════════════════════════════════════════════════════════════
# SARVAM AI ENGINE  (for Telugu + other languages Speechmatics can't do)
# Fully independent of the Speechmatics path below — reuses only the already-open
# audio streams, the resampler, and the pause/reset/shutdown flags.
# ══════════════════════════════════════════════════════════════════════════════
_extra_vocab_cache = None


def _load_extra_vocab():
    """Interview-specific terms (company name, the role's tech stack, names/projects from
    the resume) that C# writes to vocab.txt. Feeding these to Speechmatics makes it far
    more accurate on exactly the words that matter in THIS interview instead of guessing."""
    global _extra_vocab_cache
    if _extra_vocab_cache is not None:
        return list(_extra_vocab_cache)

    terms = []
    path = os.path.join(APP_DATA, "vocab.txt")
    try:
        if os.path.exists(path):
            seen = set()
            with open(path, "r", encoding="utf-8") as f:
                for line in f:
                    w = line.strip()
                    key = w.lower()
                    if w and 1 < len(w) <= 40 and key not in seen:
                        seen.add(key)
                        terms.append({"content": w})
                    if len(terms) >= 180:   # Speechmatics caps additional_vocab size
                        break
    except Exception as e:
        print(f">>> vocab.txt load skipped: {e}", flush=True)
    finally:
        # This file contains company/project terms derived from the resume. Keep
        # them in this process for reconnects, but do not leave the plaintext
        # handoff on disk after it has been consumed.
        try:
            if os.path.exists(path):
                os.remove(path)
        except Exception as e:
            print(f">>> vocab.txt cleanup skipped: {e}", flush=True)
    _extra_vocab_cache = tuple(terms)
    if terms:
        print(f">>> Loaded {len(terms)} interview-specific vocab terms for accuracy", flush=True)
    return list(_extra_vocab_cache)


def _write_lag(seconds_behind):
    """Publishes how many seconds of sent audio the speech service has not listened to yet. Never raises."""
    try:
        tmp = LAG_FILE + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            f.write(f"{max(0.0, seconds_behind):.3f} {time.time():.3f}")
        os.replace(tmp, LAG_FILE)
    except Exception:
        pass


# ── Who spoke (trial, 2026-10-22) ─────────────────────────────────────────────
# The mic and the computer's sound are mixed into one stream for the speech service, so the words alone do not say who
# said them. The levels do: every 100 ms chunk records how loud each source was, and when a turn ends the chunks it
# covered decide. Computer sound means the interviewer (their voice comes out of the meeting app); the mic alone means
# the candidate. Sound on both (no headphones, the interviewer leaking into the mic) counts as the interviewer. The app
# answers the interviewer, and the candidate only when no interviewer has been heard (practising alone).
_SPEECH_LEVEL = 500


def _env_int(name, default, low, high):
    """A tuning number the app passes from replysis.com/app-config.json, so it can change without an update."""
    try:
        v = int(os.environ.get(name, ""))
        return v if low <= v <= high else default
    except Exception:
        return default


# Peak level a chunk must reach to count as voice for the dead-connection watchdog (room hum peaked at 400 to 630).
_WATCHDOG_VOICE_LEVEL = _env_int("REPLYSIS_WATCHDOG_VOICE_LEVEL", 2000, 300, 20000)
# Seconds of unanswered voice before the connection is called dead.
_WATCHDOG_SECONDS = _env_int("REPLYSIS_WATCHDOG_SECONDS", 0, 0, 30)
# Levels are tied to the chunk itself, not to the clock: transcripts can come back seconds late on a slow line, and a
# clock window then looked at the wrong sound (4 of 4 wrong in a test on a slow connection, 2026-10-22). The sender
# records each chunk's levels at its position in the stream, and the speech service says which stream seconds a turn
# covered, so lag cannot move the window.
_pending_levels = (0, 0)
_chunk_levels = {}                   # id(chunk) -> (mic level, computer level), for chunks not yet sent
_chunk_order = deque()


def _note_levels(mic_amp, sys_amp):
    global _pending_levels
    _pending_levels = (int(mic_amp or 0), int(sys_amp or 0))


def _tag_chunk(data):
    """Called as read() hands a chunk over: remembers that chunk's levels until the sender sends it."""
    global _pending_levels
    lv, _pending_levels = _pending_levels, (0, 0)
    if data is None or data is SILENCE:
        return
    k = id(data)
    _chunk_levels[k] = lv
    _chunk_order.append(k)
    while len(_chunk_order) > 3000:
        _chunk_levels.pop(_chunk_order.popleft(), None)


def _new_turnmap():
    return {"t": [], "lv": [], "turn_start": None}


def _turnmap_add(turnmap, at_seconds, chunk):
    turnmap["t"].append(at_seconds)
    turnmap["lv"].append(_chunk_levels.get(id(chunk), (0, 0)))
    if len(turnmap["t"]) > 6000:     # ten minutes of 100 ms chunks on one connection
        del turnmap["t"][:1000]
        del turnmap["lv"][:1000]


def _turn_source(turnmap, start_s=None, end_s=None, words=0):
    if not turnmap or not turnmap["t"]:
        return "unknown"
    if not isinstance(end_s, (int, float)):
        end_s = turnmap["t"][-1] + 0.1
    if not isinstance(start_s, (int, float)) or start_s >= end_s:
        start_s = end_s - max(1.5, min(15.0, words * 0.4))
    # A look 0.3 s before the window, as the window can start a moment after the voice. Never into the turn before: a Flux
    # turn starts where the previous one ended, so that look reached the end of the interviewer's question, and someone
    # speaking a second after it was labelled the interviewer (smoke test of 1.0.55, 2026-12-02).
    lower = start_s - 0.3
    prev_end = turnmap.get("prev_end")
    if isinstance(prev_end, (int, float)) and start_s >= prev_end - 0.05:
        lower = max(lower, prev_end)
    sys_n = mic_n = 0
    for t, (m, c) in zip(turnmap["t"], turnmap["lv"]):
        if lower <= t <= end_s + 0.1:
            if c > _SPEECH_LEVEL:
                sys_n += 1
            elif m > _SPEECH_LEVEL:
                mic_n += 1
    # Any real computer sound in the turn makes it the interviewer's: a laptop mic hears the speakers a moment late
    # (room echo), which looked like the candidate talking after every question (trial run, 2026-10-22).
    if sys_n >= 2:
        return "interviewer"
    if mic_n >= 2:
        return "candidate"
    return "interviewer" if sys_n else "unknown"


def _turn_confidence(msg):
    """Average word confidence of a Flux turn, and how many words it covers. (None, 0) when the message has none."""
    confs = []
    for w in msg.get("words") or []:
        c = w.get("confidence") if isinstance(w, dict) else None
        if isinstance(c, (int, float)):
            confs.append(float(c))
    return (sum(confs) / len(confs), len(confs)) if confs else (None, 0)


# Speech near the candidate's microphone that the recogniser could barely make out: another language spoken in the room
# (the owner talking Telugu to a friend mid-interview, 2026-11-29), a TV, people nearby. English recognition turns it
# into confident-looking nonsense on screen. Only the microphone's turns are judged: the interviewer's computer audio is
# never dropped, whatever its confidence. An environment variable, never a command line flag (see the app's comments on
# flags that older engines reject). REPLYSIS_ROOM_CONF=0 turns it off.
#
# Two levels. While an interview is going on (the interviewer was heard in the last ten minutes), microphone speech is
# never answered anyway, so unclear speech there is only clutter and is held to 0.62. Practising alone, the microphone
# IS the question, so only speech the recogniser could hardly make out at all (under 0.45) goes: a real English question
# in a strong accent or through a quiet microphone must still get through. Clear English measured 0.98 to 1.00.
ROOM_CONF_DURING_INTERVIEW = 0.62
ROOM_CONF_PRACTISING_ALONE = 0.45
INTERVIEW_RECENT_S = 600.0


def _room_conf_floor(interviewer_recent=True):
    default = ROOM_CONF_DURING_INTERVIEW if interviewer_recent else ROOM_CONF_PRACTISING_ALONE
    try:
        override = os.environ.get("REPLYSIS_ROOM_CONF")
        return float(override) if override not in (None, "") else default
    except ValueError:
        return default


LEAD_TRIM_CONF = 0.6        # a word under this at the start of a clear interviewer turn is room speech
LEAD_TRIM_REST_CONF = 0.85  # ...only when the rest of the turn is this clear


def _trim_unclear_lead(text, words):
    """Room speech the interviewer's question then joined in the same turn: the leading run of words the recogniser could
    barely make out, in front of a clearly heard question, is taken off. Measured 2026-11-29: someone talking near the
    microphone, then the question, came out as "From Cerro Lindo, Villanuelle del Segnolli patchabo What is the difference
    between a process and a thread?", one turn averaging 0.83 with the garbled run near 0.59 and the question near 1.00.
    Returns (text, words_removed). Nothing is removed unless at least two words lead the run and the rest stays clear."""
    confs = []
    for w in words or []:
        c = w.get("confidence") if isinstance(w, dict) else None
        if not isinstance(c, (int, float)):
            return text, 0
        confs.append(float(c))
    n = 0
    while n < len(confs) and confs[n] < LEAD_TRIM_CONF:
        n += 1
    rest = confs[n:]
    if n < 2 or len(rest) < 3 or sum(rest) / len(rest) < LEAD_TRIM_REST_CONF:
        return text, 0
    tokens = (text or "").split()
    if len(tokens) != len(confs):     # the text and the word list do not line up: leave it as it is
        return text, 0
    return " ".join(tokens[n:]), n


# One or two words on the microphone alone that the service could barely make out, with nothing else said: a breath, a
# chair, a voice across the room, turned into a word. The owner, sitting silent with listening on, saw words like "Two"
# appear (2026-12-14). Measured on nova-3 the same day, real short answers scored well above this, far from the mic too:
# "Yes" 0.92 to 1.00, "Two" 0.69 to 0.95, "Sure" 0.99, "No" 0.96 to 1.00. Only the microphone is judged; the computer's
# sound (the interviewer) is never dropped. REPLYSIS_LONE_WORD_CONF=0 turns it off.
LONE_WORD_CONF = 0.5


def _lone_word_floor():
    try:
        override = os.environ.get("REPLYSIS_LONE_WORD_CONF")
        return float(override) if override not in (None, "") else LONE_WORD_CONF
    except ValueError:
        return LONE_WORD_CONF


def _unclear_lone_mic_words(words, turnmap, start_s=None, duration_s=None):
    """The average confidence of a result that is one or two unclear words heard on the microphone alone, or None to keep
    it. Only called while the turn has nothing else in it yet."""
    words = [w for w in (words or []) if isinstance(w, dict)]
    confs = [float(w["confidence"]) for w in words if isinstance(w.get("confidence"), (int, float))]
    if not confs or len(confs) != len(words) or len(confs) > 2:
        return None
    avg = sum(confs) / len(confs)
    if avg >= _lone_word_floor():
        return None
    end_s = (start_s + duration_s if isinstance(start_s, (int, float)) and isinstance(duration_s, (int, float))
             else None)
    if _turn_source(turnmap, start_s, end_s, len(confs)) != "candidate":
        return None
    return avg


def _drop_room_speech(source, conf, words, final, interviewer_recent=True):
    if source != "candidate" or conf is None:
        return False
    if words < (2 if final else 4):   # a few early words are often unsure; judge a turn once it has some
        return False
    return conf < _room_conf_floor(interviewer_recent)


def _note_turn_end(turnmap, end_s):
    """Where a finished turn's audio ended, so the next turn is never judged on its sound (see _turn_source)."""
    if turnmap is not None and isinstance(end_s, (int, float)):
        turnmap["prev_end"] = end_s


def _turn_voice(speakers):
    """The voice that said most of a turn's words, from the service's voice labels; None without labels."""
    counts = {}
    for sp in speakers or []:
        if isinstance(sp, int):
            counts[sp] = counts.get(sp, 0) + 1
    return max(counts, key=counts.get) if counts else None


def _print_source(turnmap, start_s=None, end_s=None, text="", voice=None, voice_words=0):
    src = _turn_source(turnmap, start_s, end_s, len((text or '').split()))
    # Microphone turns carry the voice that spoke them and how many words that was, so two people on one mic (a phone call
    # on speaker) can be told apart by the app. A word or two is often given a passing voice number while the service
    # settles, which the app knows to discount. Older readers take the first word only.
    print(f">>> SOURCE {src}" + (f" voice={voice} words={voice_words}" if voice is not None and src == "candidate" else ""),
          flush=True)


def _write_latest(text):
    """Atomically publish the current transcript to latest.txt (same contract as the
    Speechmatics path's nested _write)."""
    global _last_words_at
    if text and text.strip():
        _last_words_at = time.time()
    try:
        tmp = LATEST_FILE + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            f.write(text)
        try:
            os.replace(tmp, LATEST_FILE)
        except OSError:
            with open(LATEST_FILE, "w", encoding="utf-8") as f:
                f.write(text)
            try:
                os.remove(tmp)
            except Exception:
                pass
    except Exception as fe:
        print(f">>> File write error: {fe}", flush=True)


def _mix_pcm16(a: bytes, b: bytes) -> bytes:
    """Average two equal-length s16le mono buffers (mic + system audio)."""
    n = min(len(a), len(b)) // 2
    if n == 0:
        return a or b
    sa = struct.unpack_from(f"<{n}h", a)
    sb = struct.unpack_from(f"<{n}h", b)
    out = [max(-32768, min(32767, (sa[i] + sb[i]) // 2)) for i in range(n)]
    return struct.pack(f"<{n}h", *out)


_sarvam_sys_hang = 0
_sarvam_sys_dead = False

def _sarvam_read_chunk() -> bytes:
    """Read one ~100ms chunk of 16kHz mono PCM from whatever streams are open,
    mixing mic + system audio and resampling as needed. Hang-safe (timeouts).
    An idle system-audio loopback (nothing playing) hangs on read; after enough
    consecutive hangs we drop it for the session so it can't throttle the mic —
    same strategy the Speechmatics path uses."""
    global _sarvam_sys_hang, _sarvam_sys_dead
    mic_data = b""
    sys_data = b""
    if mic_stream is not None:
        raw = _read_stream_timeout(mic_stream, _mic_chunk_frames, 0.5, "SARVAM-MIC")
        if raw:
            mic_data = (resample_to_16k_mono(raw, _mic_native_rate, _mic_native_channels, CHUNK_FRAMES)
                        if (_mic_native_rate != SAMPLE_RATE or _mic_native_channels != 1) else raw)
    if sys_stream is not None and not _sarvam_sys_dead:
        raw = _read_stream_timeout(sys_stream, _sys_chunk_frames, 0.2, "SARVAM-SYS")
        if raw:
            _sarvam_sys_hang = 0
            sys_data = (resample_to_16k_mono(raw, _sys_native_rate, _sys_native_channels, CHUNK_FRAMES)
                        if (_sys_native_rate != SAMPLE_RATE or _sys_native_channels != 1) else raw)
        else:
            _sarvam_sys_hang += 1
            if _sarvam_sys_hang >= 12:
                _sarvam_sys_dead = True
                print(">>> [SARVAM] system audio idle/hanging — mic only for this session "
                      "(restart to retry system audio).", flush=True)
    if mic_data and sys_data:
        return _mix_pcm16(mic_data, sys_data)
    return mic_data or sys_data


async def run_sarvam():
    """Real-time transcription via Sarvam AI's streaming WebSocket. Mirrors the
    Speechmatics path's behaviour: streams live audio, honours the mute (pause.flag)
    and reset (reset.flag) toggles, writes to latest.txt, and auto-reconnects."""
    import websockets  # transitive dep of the speechmatics SDK; imported lazily

    api_key = os.environ.get("SARVAM_API_KEY", "").strip()
    if not api_key:
        print(">>> FATAL: SARVAM_API_KEY not set — this language needs a Sarvam key. "
              "Add it in Settings.", flush=True)
        sys.exit(2)

    lang_code = SARVAM_LANG_MAP.get(args.language, "te-IN")
    qs = (f"language-code={lang_code}&model=saarika:v2.5&mode=transcribe"
          f"&sample_rate={SAMPLE_RATE}&input_audio_codec=pcm_s16le")
    url = f"wss://api.sarvam.ai/speech-to-text/ws?{qs}"
    headers = {"Api-Subscription-Key": api_key}

    print("", flush=True)
    print("===============================================", flush=True)
    print(f"   SARVAM ENGINE: READY  (language={lang_code})", flush=True)
    print("===============================================", flush=True)

    reconnect_delay = 3
    loop = asyncio.get_event_loop()

    while True:
        if os.path.exists(SHUTDOWN_FLAG):
            print(">>> Shutdown flag detected. Exiting cleanly.", flush=True)
            try:
                os.remove(SHUTDOWN_FLAG)
            except Exception:
                pass
            return
        try:
            print(f">>> [SARVAM] Connecting ({lang_code})...", flush=True)
            async with websockets.connect(url, additional_headers=headers,
                                          max_size=None, ping_interval=20) as ws:
                print(">>> STATUS: ONLINE ✓", flush=True)
                reconnect_delay = 3
                state = {"text": ""}
                stop  = asyncio.Event()

                async def sender():
                    global _last_pause_state
                    while not stop.is_set():
                        if os.path.exists(SHUTDOWN_FLAG):
                            stop.set()
                            break
                        paused = os.path.exists(PAUSE_FLAG)
                        if paused != _last_pause_state:
                            print(f">>> {'PAUSED (pause.flag set)' if paused else 'RESUMED (pause.flag cleared) - now reading real audio'}", flush=True)
                            _last_pause_state = paused
                        chunk = await loop.run_in_executor(None, _sarvam_read_chunk)
                        if paused or not chunk:
                            await asyncio.sleep(0.005)
                            continue
                        try:
                            b64 = base64.b64encode(chunk).decode("utf-8")
                            await ws.send(json.dumps({"audio": {
                                "data": b64, "sample_rate": str(SAMPLE_RATE),
                                "encoding": "audio/wav"}}))
                        except Exception:
                            stop.set()
                            break

                async def receiver():
                    async for raw in ws:
                        if stop.is_set():
                            break
                        if os.path.exists(RESET_FLAG):
                            state["text"] = ""
                            try:
                                os.remove(RESET_FLAG)
                            except Exception:
                                pass
                        if os.path.exists(PAUSE_FLAG):
                            continue
                        try:
                            m = json.loads(raw)
                        except Exception:
                            continue
                        if m.get("type") == "data":
                            seg = ((m.get("data") or {}).get("transcript") or "").strip()
                            if seg:
                                state["text"] = (state["text"] + " " + seg).strip()
                                print(f">>> [SARVAM] segment ({len(state['text'])} chars)", flush=True)
                                _write_latest(state["text"])

                try:
                    await asyncio.gather(sender(), receiver())
                finally:
                    stop.set()
        except Exception as e:
            msg = str(e)
            # A bad / expired Sarvam key rejects the handshake with HTTP 401/403. Don't
            # retry that forever in silence — exit with the auth code so the app can show
            # "Fix your Sarvam key in Settings" instead of looking frozen.
            if "401" in msg or "403" in msg or "Unauthorized" in msg or "Forbidden" in msg:
                print(">>> FATAL: Sarvam auth failed (exit 2) — check your Sarvam API key in Settings.", flush=True)
                sys.exit(2)
            print(">>> STATUS: OFFLINE", flush=True)
            print(f">>> [SARVAM] disconnected/error: {e}", flush=True)
            await asyncio.sleep(reconnect_delay)
            reconnect_delay = min(reconnect_delay * 2, 30)


# Which recognition model to ask for.
#
# "enhanced", not melia-1, and not by oversight. Melia-1 is Speechmatics'
# newest and most accurate model on paper, and it validates against a
# different schema that rejects almost everything this engine depends on:
#
#   additional_vocab        the interview's own vocabulary
#   punctuation_overrides   the sentence endings Auto uses to detect a turn
#   enable_entities         numbers and names formatted properly
#   max_delay               the latency control, tuned to its 0.7s floor
#   max_delay_mode          the flexible extension at word boundaries
#
# Requesting it was tried and took transcription down completely: every
# endpoint refused the session, on every retry, and the app could not hear
# anything at all. Better accuracy on a model that cannot be told which words
# to expect, cannot be told when a sentence ended, and cannot be tuned for
# latency is not better accuracy for this product.
#
# Revisit only alongside rebuilding turn detection and vocabulary around
# whatever melia-1 does support.
_speech_model = "enhanced"


def _downgrade_model_if_rejected(err_text: str) -> bool:
    """True when the error was the model being refused, and a downgrade happened."""
    global _speech_model
    if _speech_model != "melia-1":
        return False
    # The refusal does not mention the model by name. Melia-1 validates against
    # a different schema, so what comes back is a list of properties that are
    # suddenly not allowed: additional_vocab, punctuation_overrides,
    # enable_entities, max_delay, max_delay_mode. The first version of this
    # matched on "not_allowed" with an underscore and the API says "is not
    # allowed" with a space, so nothing matched, nothing downgraded, and every
    # endpoint refused every retry with no transcription at all.
    lowered = str(err_text).lower()
    if any(k in lowered for k in
           ("is not allowed", "oneof", "invalid input", "protocol_error",
            "operating_point", "melia", "invalid_model", "unsupported",
            "forbidden", "403")):
        _speech_model = "enhanced"
        print(">>> melia-1 unavailable on this account; using enhanced for this session.",
              flush=True)
        return True
    return False


# ══════════════════════════════════════════════════════════════════════════════
# AUDIO CAPTURE  (shared by the Deepgram and Speechmatics paths)
# ══════════════════════════════════════════════════════════════════════════════
# These lived inside main()'s reconnect loop, which suited one recogniser. They
# touch only module state, so they moved here unchanged when Deepgram needed the
# same capture: mic auto-switch, loopback hot-swap, recording and the prebuffer
# are exactly the behaviour a second copy would have drifted away from.
class MixedStream:
    _call_count = 0
    _last_heartbeat = 0.0

    def read(self, num_frames, exception_on_overflow=False):
        global is_recording, recording_frames, active_recording_id
        global _last_pause_state
        global _silent_chunk_count
        global _sys_hang_count, sys_stream
        global _default_silence_noted
        global _mic_ever_heard, _mic_quiet_reads, _mic_autoswitch_attempts, _mic_noise_noted, _mic_dead_reads, _last_sys_sound_at
        global _mic_last_search_at
        global mic_stream, _mic_device_index, _mic_device_name
        global _mic_native_rate, _mic_native_channels, _mic_chunk_frames

        _read_started = time.time()

        # The server ended the session. Raising here is what the
        # shutdown flag does a few lines down, and it leaves through
        # ws.run() into the reconnect loop, which already knows how
        # to tell a retriable drop from a bad key or a full account.
        if _ws_session_error is not None:
            raise RuntimeError(f"session ended by server: {_ws_session_error}")

        shutdown_requested = os.path.exists(SHUTDOWN_FLAG)
        recording_requested = os.path.exists(RECORD_FLAG)
        paused = os.path.exists(PAUSE_FLAG)

        # One-shot transition log, independent of mic amplitude — proves
        # whether this process actually observes the C# mute/unmute toggle.
        if paused != _last_pause_state:
            print(f">>> {'PAUSED (pause.flag set)' if paused else 'RESUMED (pause.flag cleared) - now reading real audio'}", flush=True)
            _last_pause_state = paused

        # Heartbeat, proving read() is still being called and showing the
        # live paused state. This counted calls rather than time, on the
        # assumption that a call takes ~100ms. While paused nothing blocks,
        # so the loop ran far faster and this printed thousands of lines a
        # second: one measured session reached 128 million calls and a 1.6 GB
        # log. Timed instead, so the rate no longer depends on how fast the
        # loop happens to turn.
        MixedStream._call_count += 1
        _hb_now = time.time()
        if _hb_now - MixedStream._last_heartbeat >= 5.0:
            MixedStream._last_heartbeat = _hb_now
            print(f">>> HEARTBEAT #{MixedStream._call_count}: paused={paused}", flush=True)

        if paused:
            try:
                if mic_stream:
                    # Read the same native-duration packet while muted and live.
                    # A pending read survives an unmute; using 1600 frames on a
                    # 48 kHz fallback mic returned only 33 ms as the first 100 ms.
                    _read_stream_timeout(mic_stream, _mic_chunk_frames, 0.5, "MIC-drain")
                if sys_stream:
                    # A WASAPI loopback may legitimately have no packet until
                    # the renderer plays sound. Blocking read() while muted made
                    # that normal idle state look like a hung device and rotated
                    # away from the real Windows default before the interview
                    # started. Drain only what PortAudio says is already buffered.
                    # No available frames means quiet, not broken.
                    try:
                        available = int(sys_stream.get_read_available())
                    except Exception:
                        available = 0
                    if available > 0:
                        sys_stream.read(min(available, _sys_chunk_frames),
                                        exception_on_overflow=False)
            except:
                pass
            if not recording_requested:
                if not stop_recording(shutdown_requested):
                    mark_nothing_recorded(get_recording_id())
            if shutdown_requested and not recording_requested:
                raise RuntimeError("Shutdown requested")

            # Pace the idle loop. While paused nothing here necessarily
            # blocks: if a drain read is skipped or returns at once, this
            # returns immediately and the consumer calls straight back,
            # so the loop spun as fast as the CPU allowed. Measured at
            # roughly 4,800 iterations a second against the 10 it is meant
            # to run at, holding a full core while the app sat muted, and
            # writing a 1.6 GB log. Sleeping a chunk's worth costs nothing
            # while muted, because no audio is being transcribed anyway.
            _idle_elapsed = time.time() - _read_started
            if _idle_elapsed < CHUNK_SECONDS:
                time.sleep(CHUNK_SECONDS - _idle_elapsed)
            return SILENCE

        if args.mode == "system":
            # System-audio-only: never touch the mic stream
            _follow_current_windows_default()
            if sys_stream:
                try:
                    raw = _read_stream_timeout(
                        sys_stream,
                        _sys_chunk_frames,
                        SYS_READ_TIMEOUT_SECS,
                        "SYS",
                    )
                    if raw is None:
                        raw = SILENCE
                    data = (resample_to_16k_mono(raw, _sys_native_rate, _sys_native_channels, num_frames)
                            if (_sys_native_rate != SAMPLE_RATE or _sys_native_channels != 1)
                            else raw)
                except Exception as re:
                    print(f">>> sys_stream.read error: {re}", flush=True)
                    data = SILENCE

                # Hot-swap: if this device has been silent too long, try next
                amp = _signal_level(data)
                if amp >= LIVE_THRESHOLD:
                    if _silent_chunk_count > 0:
                        print(f">>> SYS AUDIO live on [{_loopback_candidates[_active_loopback_index]['index'] if _loopback_candidates else '?'}]: amp={amp}", flush=True)
                    _silent_chunk_count = 0
                else:
                    _silent_chunk_count += 1
                    if _silent_chunk_count % 20 == 0:
                        dev_name = _loopback_candidates[_active_loopback_index]['name'][:35] if _loopback_candidates else '?'
                        print(f">>> SYS AUDIO silent {_silent_chunk_count} chunks on [{dev_name}], amp={amp}", flush=True)
                    if _silent_chunk_count >= SILENCE_HOTSWAP_LIMIT:
                        _silent_chunk_count = 0
                        # Quiet here is not proof of the wrong device: it is what
                        # a meeting sounds like between sentences. Only move if
                        # some other device actually has sound on it. Blind
                        # rotation cost a real Google Meet, and pinning to the
                        # Windows default would have pinned this machine to a
                        # virtual cable, since that is what its default is.
                        if _follow_the_audio():
                            _default_silence_noted = False
                            data = SILENCE
                        elif not _default_silence_noted:
                            _default_silence_noted = True
                            print(">>> SYS AUDIO quiet everywhere. Staying on this "
                                  "device: nothing else has sound on it either.",
                                  flush=True)
            else:
                data = SILENCE
        else:
            # Both: read mic, mix with system audio if available
            _follow_current_windows_default()
            try:
                if mic_stream:
                    mic_raw = _read_stream_timeout(mic_stream, _mic_chunk_frames, 0.5, "MIC")
                    if mic_raw is None:
                        mic_data = SILENCE
                        mic_amp = 0
                    else:
                        mic_data = (resample_to_16k_mono(mic_raw, _mic_native_rate, _mic_native_channels, num_frames)
                                    if (_mic_native_rate != SAMPLE_RATE or _mic_native_channels != 1)
                                    else mic_raw)
                        mic_amp = _signal_level(mic_data)
                        if _is_capture_noise(mic_data):
                            if not _mic_noise_noted:
                                _mic_noise_noted = True
                                print(">>> MIC is sending static, not sound. Ignoring it "
                                      "and looking for a microphone that works.", flush=True)
                            mic_data = SILENCE
                            mic_amp = 0
                            _mic_ever_heard = False
                    _mic_level_history.append(mic_amp)
                    voice_level = _mic_voice_level(_mic_level_history)
                    if mic_amp > voice_level:
                        print(f">>> MIC SIGNAL DETECTED: amp={mic_amp}", flush=True)
                        _mic_ever_heard = True
                        _mic_quiet_reads = 0
                        # A voice came through, so any earlier loss is over and a
                        # later one gets its own full set of searches.
                        _mic_autoswitch_attempts = 0
                    else:
                        _mic_quiet_reads += 1
                    _mic_dead_reads = _mic_dead_reads + 1 if mic_amp <= MIC_DEAD_LEVEL else 0

                    # Four seconds of listening to a device that
                    # has never once produced signal. The user is
                    # talking - that is what listening means here
                    # - so this is the device, not the room.
                    # Tried up to three times, each after another four
                    # quiet seconds: one probe can land in a pause between
                    # sentences and miss the working microphone entirely.
                    #
                    # A mic that worked and then produced nothing at all for ten
                    # seconds is searched for again too: a headset unplugged or a
                    # driver that stopped mid-interview used to leave the session
                    # deaf until restart. A quiet room is never "nothing at all",
                    # and the search only switches to a device that hears a
                    # voice, so a mic that is fine but gated is kept.
                    mic_lost = _mic_needs_recovery(_mic_ever_heard, _mic_dead_reads)
                    # A search holds up reading for a second or two, so it
                    # waits while the interviewer's audio is playing rather
                    # than lose their words to find the candidate's mic.
                    #
                    # After three searches it keeps trying every 30 seconds
                    # rather than stopping: a headset unplugged while the user
                    # happened to be silent for three searches would otherwise
                    # leave the rest of the interview deaf.
                    search_allowed = (_mic_autoswitch_attempts < MIC_AUTOSWITCH_MAX_ATTEMPTS
                                      or time.time() - _mic_last_search_at >= MIC_RESEARCH_BACKOFF_SECS)
                    # Never while words are arriving. On a real laptop a quiet
                    # headset mic stayed under the loudness threshold while its
                    # words were being transcribed; the search called it silent,
                    # switched to the laptop mic, and no more words came through.
                    # Words are the proof a microphone works, whatever its level.
                    if (mic_lost and search_allowed and _native_mic is None
                            and time.time() - _last_sys_sound_at > 2.0
                            and time.time() - _last_words_at > MIC_WORDS_QUIET_SECS):
                        _mic_autoswitch_attempts += 1
                        _mic_last_search_at = time.time()
                        _mic_quiet_reads = 0
                        _mic_dead_reads = 0
                        print(">>> MIC is silent; asking the other inputs "
                              "whether they can hear you.", flush=True)
                        found = _find_a_microphone_that_hears(p, _mic_device_index)
                        if found:
                            new_index, new_name, peak = found
                            try:
                                old = mic_stream
                                mic_stream = p.open(
                                    format=pyaudio.paInt16, channels=1,
                                    rate=SAMPLE_RATE, input=True,
                                    input_device_index=new_index,
                                    frames_per_buffer=CHUNK_FRAMES)
                                _mic_native_rate     = SAMPLE_RATE
                                _mic_native_channels = 1
                                _mic_chunk_frames    = CHUNK_FRAMES
                                _mic_device_index    = new_index
                                _mic_device_name     = new_name
                                _mic_noise_noted     = False
                                try: old.close()
                                except Exception: pass
                                # Named on stdout so the app can
                                # remember it and skip this next time.
                                print(f">>> MIC SWITCHED [{new_index}] {new_name} "
                                      f"(peak {peak})", flush=True)
                            except Exception as se:
                                print(f">>> MIC switch failed: {se}", flush=True)
                        elif _mic_autoswitch_attempts == MIC_AUTOSWITCH_MAX_ATTEMPTS:
                            # Every input is silent, so it is not
                            # the choice of device. Said plainly
                            # because only the user can fix it.
                            print(">>> MIC NO_AUDIO: every microphone on this "
                                  "machine is silent. It is muted, unplugged, "
                                  "or blocked by Windows privacy settings.",
                                  flush=True)

                    if mic_amp <= voice_level and MixedStream._call_count % 3 == 0:
                        # Below the 400 threshold — still show it so we can tell
                        # "quiet/no signal at all" (amp near 0) apart from
                        # "signal present but too quiet to count" (amp in the
                        # tens/hundreds).
                        print(f">>> mic ambient amp={mic_amp} (below {voice_level} threshold)", flush=True)
                else:
                    mic_data = SILENCE
            except Exception as me:
                # Counted as dead air, so a mic that another app has locked or a
                # driver that has failed leads to a search instead of silence.
                _mic_dead_reads += 1
                _mic_quiet_reads += 1
                if _mic_dead_reads % 50 == 1:
                    print(f">>> mic_stream.read error: {me}", flush=True)
                mic_data = SILENCE
            if sys_stream:
                # System audio is BEST-EFFORT here — the mic (the user's
                # voice on Space) is the primary path and must never be
                # disrupted. A silent WASAPI loopback often blocks read() until
                # Windows produces a packet. Waiting 0.5s for every 0.1s mic
                # chunk made live transcription run about five times slower.
                # Read only frames PortAudio says are already available; if
                # none are available, send the mic chunk immediately. We do
                # NOT hot-swap on silence: silence is the
                # normal case (user is speaking, nothing is playing), and
                # churning through loopback devices on silence was both
                # pointless and, on some setups, actively corrupted the mic
                # stream. Instead we only track genuine read HANGS/errors,
                # and if the chosen loopback proves unreliable we silently
                # drop system audio for the rest of the session so it can
                # never interfere with mic capture again.
                try:
                    available = int(sys_stream.get_read_available())
                    raw = (sys_stream.read(min(available, _sys_chunk_frames),
                                           exception_on_overflow=False)
                           if available > 0 else None)
                except Exception:
                    raw = None

                if raw is None:
                    data = duck_mic_for_call(mic_data, mic_amp, 0)
                else:
                    sys_data = (resample_to_16k_mono(raw, _sys_native_rate, _sys_native_channels, num_frames)
                                if (_sys_native_rate != SAMPLE_RATE or _sys_native_channels != 1)
                                else raw)
                    sys_amp = _signal_level(sys_data)
                    if sys_amp > 400:
                        _last_sys_sound_at = time.time()
                    _note_levels(mic_amp if mic_stream else 0, sys_amp)
                    data = mix_audio(duck_mic_for_call(mic_data, mic_amp, sys_amp), sys_data)
                if raw is None:
                    _note_levels(mic_amp if mic_stream else 0, 0)
            else:
                data = mic_data
                _note_levels(mic_amp if mic_stream else 0, 0)

        # Handle recording — all state changes under record_lock so
        # is_recording and recording_frames are always consistent.
        # The save thread is started AFTER releasing the lock to
        # avoid deadlock (save_recording also acquires record_lock).
        if recording_requested:
            with record_lock:
                if not is_recording:
                    is_recording = True
                    active_recording_id = get_recording_id()
                    _recording_ids_started.add(active_recording_id)
                    print(">>> Recording started", flush=True)
                if len(recording_frames) < MAX_RECORDING_FRAMES:
                    recording_frames.append(data)
        else:
            if not stop_recording(shutdown_requested):
                mark_nothing_recorded(get_recording_id())

        if shutdown_requested and not recording_requested:
            raise RuntimeError("Shutdown requested")

        # Nothing to wait on: with no microphone and no computer sound open (a laptop whose Windows audio refused every
        # device, 2026-10-22) nothing blocked above, the loop produced silence as fast as the CPU allowed (230,000
        # reads in 3 minutes) and flooded the upload until the connection stalled. A chunk takes its real duration.
        if mic_stream is None and sys_stream is None:
            spare = CHUNK_FRAMES / SAMPLE_RATE - (time.time() - _read_started)
            if spare > 0:
                time.sleep(spare)

        _tag_chunk(data)
        return data

class BufferedMixedStream:
    """Continuously drain audio while Speechmatics completes its handshake.

    The SDK deliberately waits for RecognitionStarted before asking the
    stream for a chunk. Without this buffer, speech that begins right
    after Space is pressed is discarded during the WebSocket handshake.
    Only audio captured while listening is retained, so paused sessions
    can never leak stale audio into the next question.
    """

    MAX_BUFFERED_CHUNKS = 120  # 12 seconds at the 100 ms capture cadence

    def __init__(self, source):
        self._source = source
        self._chunks = deque()
        self._condition = threading.Condition()
        self._stopped = threading.Event()
        self._capture_error = None
        self._was_paused = True
        self._thread = threading.Thread(
            target=self._capture_loop,
            name="speechmatics-audio-prebuffer",
            daemon=True,
        )
        self._thread.start()

    # Chunks are 100 ms. This was fifteen (a second and a half), and the buffer itself was thrown
    # away with every connection, so a question asked while the connection was stalling or being
    # replaced was simply lost: the owner's first spoken question in the real app test on
    # 2026-10-10 got no transcript at all. The buffer now lives across reconnects and keeps up to
    # ten seconds of audio that was recorded but not yet sent, so the question is answered a few
    # seconds late instead of never. Audio from before a gap (a laptop that slept, a long stall)
    # is still never kept: see CAPTURE_GAP_SECONDS.
    KEEP_ON_RECONNECT = 100

    # A pause of this long between two captured chunks means the computer slept or the capture
    # stalled, and everything buffered before it is stale: it is cleared rather than replayed.
    CAPTURE_GAP_SECONDS = 3.0

    def push_front(self, chunk):
        """Put back a chunk that could not be sent, so the next connection sends it first."""
        with self._condition:
            self._chunks.appendleft(chunk)
            self._put_back = getattr(self, "_put_back", 0) + 1
            self._condition.notify_all()

    def drop_stale(self):
        """Throw away audio captured while there was nobody to send it to.

        The prebuffer exists so speech during the opening handshake is not lost.
        After a drop - a laptop waking, a network blip - the same buffer holds
        every chunk recorded while disconnected, and the reconnected session
        transcribed all of it: words assembled from audio nobody could hear,
        answered as if the interviewer had just said them.
        """
        # Audio put back after a dead connection (push_front) is the question that was never answered, and it sits at
        # the front. Dropping "the oldest" threw exactly that away: a question asked across a pause got no answer
        # because its second half was put back and then dropped (trial run, 2026-10-22). It is kept; the stale audio
        # behind it is what goes.
        with self._condition:
            keep_front = min(getattr(self, "_put_back", 0), len(self._chunks))
            self._put_back = 0
            front = [self._chunks.popleft() for _ in range(keep_front)]
            dropped = max(0, len(self._chunks) - max(0, self.KEEP_ON_RECONNECT - keep_front))
            for _ in range(dropped):
                self._chunks.popleft()
            for chunk in reversed(front):
                self._chunks.appendleft(chunk)
        if dropped:
            print(f">>> Dropped {dropped * 100}ms of audio recorded while disconnected.", flush=True)
        return dropped

    def _capture_loop(self):
        last_chunk_at = time.monotonic()
        while not self._stopped.is_set():
            try:
                # The source owns all PyAudio reads and recording state,
                # preserving the existing capture behavior exactly once.
                data = self._source.read(CHUNK_FRAMES, exception_on_overflow=False)
            except Exception as ex:
                with self._condition:
                    self._capture_error = ex
                    self._condition.notify_all()
                return

            paused = os.path.exists(PAUSE_FLAG)
            captured_at = time.monotonic()
            gap = captured_at - last_chunk_at
            last_chunk_at = captured_at
            with self._condition:
                if gap > self.CAPTURE_GAP_SECONDS and self._chunks:
                    print(f">>> Capture paused for {gap:.0f}s; dropping the audio buffered before it.", flush=True)
                    self._chunks.clear()
                if paused:
                    self._chunks.clear()
                else:
                    if self._was_paused:
                        self._chunks.clear()
                        print(
                            ">>> PREBUFFER: preserving early speech while speech recognition connects",
                            flush=True,
                        )
                    if len(self._chunks) >= self.MAX_BUFFERED_CHUNKS:
                        self._chunks.popleft()
                    self._chunks.append(data)
                    self._condition.notify_all()
                self._was_paused = paused

    def read(self, num_frames, exception_on_overflow=False):
        with self._condition:
            while not self._chunks:
                if self._capture_error is not None:
                    raise RuntimeError(
                        f"audio prebuffer failed: {self._capture_error}"
                    )
                if self._stopped.is_set():
                    return b""
                self._condition.wait(timeout=0.25)
            return self._chunks.popleft()

    def read_timeout(self, timeout):
        """read() for a caller that cannot wait indefinitely: None if nothing arrived.

        read() blocks until a chunk exists, and none ever does while muted,
        because the capture loop discards audio then. The Deepgram sender runs
        this on an executor thread and has to keep turning while muted to send
        KeepAlive, so it needs a read that gives up.
        """
        deadline = time.monotonic() + timeout
        with self._condition:
            while not self._chunks:
                if self._capture_error is not None:
                    raise RuntimeError(
                        f"audio prebuffer failed: {self._capture_error}"
                    )
                remaining = deadline - time.monotonic()
                if remaining <= 0 or self._stopped.is_set():
                    return None
                self._condition.wait(timeout=remaining)
            return self._chunks.popleft()

    def close(self):
        self._stopped.set()
        with self._condition:
            self._condition.notify_all()
        # The source read has its own 0.5 s timeout, so this prevents a
        # reconnect from ever leaving a second reader on the same device.
        self._thread.join(timeout=0.75)


# ══════════════════════════════════════════════════════════════════════════════
# DEEPGRAM ENGINE  (English; first choice whenever the app passes DG_TOKEN)
# ══════════════════════════════════════════════════════════════════════════════
# Why Deepgram sits in front of Speechmatics. Measured 2026-09-15 by streaming
# the same audio, in real time, to both at once:
#
#   words on screen after being spoken    nova-3 0.14-0.17s   Speechmatics 0.35-0.37s
#   sessions running at once on the plan  nova-3 150          Speechmatics 50
#
# Accuracy matched or beat Speechmatics only with keyterms. Without them nova-3
# wrote "Kubernets", "Readys" and "Next dot j s", so the keyterm list is part of
# the reason this path exists, not a tuning extra.
#
# Speechmatics stays underneath. Anything that stops Deepgram serving the
# session (no token, token refused, no credit, over the concurrency limit, a
# network that blocks the host, repeated drops) returns "fallback" and main()
# carries on into the Speechmatics path in the same process. The worst case is
# therefore the latency the app had before, never silence.
#
# The server decides whether a token is issued at all, so unsetting
# DEEPGRAM_API_KEY there turns this path off for every installed app at once.

DEEPGRAM_URL = "wss://api.deepgram.com/v1/listen"
# Flux, Deepgram's model built for conversation: the words while someone speaks arrive about every 0.24 s instead of once a
# second, the first words at 0.5 s instead of 1.0, and it decides by itself when the speaker has finished a turn (measured on
# the same recorded questions, 2026-10-14). Same words, same custom vocabulary, mu-law works. Two differences matter: it rejects
# the KeepAlive message (and closes), and it stays open through minutes of no audio with pings alone.
DEEPGRAM_FLUX_URL = "wss://api.deepgram.com/v2/listen"
DEEPGRAM_LANGUAGES = {"en"}
_DG_TOKEN = os.environ.get("DG_TOKEN", "").strip()

# Deepgram allows about 500 tokens of keyterms per request. Measured live 2026-12-13 with nova-3: 1200 bytes of terms
# (154 terms) were accepted and 1300 refused with HTTP 400, so 900 bytes keeps a wide margin. The old 480 byte budget
# was spent on the resume's own words before any of the shared list got in: on the owner's laptop "Git and GitHub"
# came out as "guitar and guitar" and "git card", "Spring Boot" as "Springwood". See _deepgram_keyterms.
DEEPGRAM_MAX_KEYTERMS = 150
DEEPGRAM_KEYTERM_BYTES = 900
# Flux limits the NUMBER of terms, not their size: measured live 2026-12-13, 100 terms accepted (3090 bytes of long
# ones too) and 101 refused with HTTP 400. The first guess, a 640 byte budget, wasted about 16 of the 100 slots.
DEEPGRAM_FLUX_MAX_KEYTERMS = 100
DEEPGRAM_FLUX_KEYTERM_BYTES = 2400

# The same families as the Speechmatics additional_vocab list, as plain words:
# keyterms carry no sounds_like. Builtins go first because vocab.txt holds
# single resume words ("Engineer", "Gen") that would otherwise spend the budget.
_DEEPGRAM_BUILTIN_TERMS = [
    "Replysis",
    # Git was missing altogether: "Git and GitHub" came out as "guitar and guitar" (owner, 2026-12-13).
    "Git", "GitHub", "GitLab", "Bitbucket",
    "Java", "Python", "JavaScript", "TypeScript", "Golang", "Kotlin", "C#", "C++", ".NET", "Node.js",
    "React", "Angular", "Vue", "Next.js", "Spring Boot", "Hibernate", "Django", "FastAPI", "Flask",
    "SQL", "NoSQL", "MySQL", "PostgreSQL", "MongoDB", "Redis", "Kafka", "RabbitMQ", "Elasticsearch", "DynamoDB",
    "Cassandra", "Snowflake", "Databricks", "PySpark", "Spark", "Airflow",
    "AWS", "EC2", "S3", "Lambda", "Azure", "GCP", "Kubernetes", "Docker", "Terraform", "Ansible", "Jenkins", "Helm",
    "CI/CD", "DevOps", "API", "REST", "GraphQL", "gRPC", "OAuth", "JWT", "JSON", "YAML",
    "Jira", "Agile", "Scrum", "Selenium", "JUnit", "Postman", "Linux",
    "LLM", "RAG", "LangChain", "PyTorch", "TensorFlow", "Pandas", "NumPy", "Power BI", "Tableau", "Salesforce",
    "ServiceNow", "idempotent",
    "C2C", "W2", "1099", "H1B", "OPT", "CPT", "EAD",
    # Plain English words (latency, schema, relocation, hybrid, notice period...) were dropped 2026-12-13: they are heard
    # right without help and only used up the slots. Measured live on Flux with a quiet voice: "Ansible" came back as
    # "OnSQL" with the old list and right with this one.
]


def _deepgram_eligible() -> bool:
    return bool(_DG_TOKEN) and args.language in DEEPGRAM_LANGUAGES


_flux_server_errors: list = []   # times Flux answered INTERNAL_SERVER_ERROR
_flux_given_up = False            # after repeated Flux server errors this session runs on nova-3


def _deepgram_flux() -> bool:
    """True when the app asked for Flux (REPLYSIS_DEEPGRAM_MODEL=flux). Without it the engine uses nova-3 as before (the Mac).
    False for the rest of the session once Flux has failed on its own side twice in 90 s (see _note_flux_error)."""
    if _flux_given_up:
        return False
    return os.environ.get("REPLYSIS_DEEPGRAM_MODEL", "").strip().lower() == "flux"


def _note_flux_error(msg) -> None:
    """A laptop got INTERNAL_SERVER_ERROR from Flux every ~12 s for ten minutes and lost 2 to 8 s of audio each time
    (2026-10-21); nothing on our side could make Flux recover. Two such errors inside 90 s now move the session to nova-3,
    a different Deepgram model and endpoint, from the next connection on."""
    global _flux_given_up
    if "INTERNAL_SERVER_ERROR" not in str(msg) or _flux_given_up:
        return
    now = time.monotonic()
    _flux_server_errors.append(now)
    while _flux_server_errors and now - _flux_server_errors[0] > 90:
        _flux_server_errors.pop(0)
    if len(_flux_server_errors) >= 2:
        _flux_given_up = True
        print(">>> [DEEPGRAM] Flux keeps failing on its side; using nova-3 for the rest of this session.", flush=True)


def _deepgram_only() -> bool:
    """True when the app asked for Deepgram and nothing else: failures are retried, never handed to Speechmatics.

    Asked for by the environment (REPLYSIS_DEEPGRAM_ONLY=1), which an older engine ignores, or by --deepgram-only."""
    if getattr(args, "deepgram_only", False):
        return True
    return os.environ.get("REPLYSIS_DEEPGRAM_ONLY", "").strip().lower() in ("1", "true", "yes")


def _deepgram_keyterms(byte_limit=None, max_terms=None):
    # Reserve space for this candidate. Previously the generic dictionary used
    # most of the 100 slots before their company/projects were considered.
    # 40 of the candidate's own words, then the whole shared list (about 560 bytes), then the rest of theirs. With 50
    # first and a 480 byte budget a real resume used it all and Git, GitHub, Java, Spring Boot and Kafka were never sent
    # (measured: on quiet audio "Kafka" came back as "capital"; with this order it came back right).
    custom = [v["content"] for v in _load_extra_vocab()]
    terms, seen, byte_budget = [], set(), DEEPGRAM_KEYTERM_BYTES if byte_limit is None else byte_limit
    for term in custom[:40] + _DEEPGRAM_BUILTIN_TERMS + custom[40:]:
        term = term.strip()
        key = term.lower()
        if not term or key in seen:
            continue
        seen.add(key)
        # Bytes stand in for tokens. Plain English words run about three bytes a token; other scripts can be a token a
        # byte, so their bytes count double and a list of them stays well under the provider's 500-token ceiling.
        raw = term.encode("utf-8")
        cost = len(raw) + sum(1 for b in raw if b >= 0x80) + 1
        if cost > byte_budget:
            continue
        byte_budget -= cost
        terms.append(term)
        if len(terms) >= (DEEPGRAM_MAX_KEYTERMS if max_terms is None else max_terms):
            break
    return terms


def _deepgram_url(slow_line: bool = False) -> str:
    if _deepgram_flux():
        query = [
            ("model", "flux-general-en"),
            ("encoding", "mulaw" if slow_line else "linear16"),
            ("sample_rate", str(SAMPLE_RATE)),
            # An early "they have probably finished" about 0.4 s before the sure one, so Auto answers as soon as it does on
            # nova-3. If the speaker carries on, Flux says TurnResumed and the words keep coming, so nothing is cut off.
            ("eager_eot_threshold", "0.5"),
        ]
        query += [("keyterm", term) for term in _deepgram_keyterms(DEEPGRAM_FLUX_KEYTERM_BYTES, DEEPGRAM_FLUX_MAX_KEYTERMS)]
        return DEEPGRAM_FLUX_URL + "?" + urllib.parse.urlencode(query)
    query = [
        ("model", "nova-3"),
        ("language", "en"),
        # 16 bit PCM, or on a line the app has measured as slow, 8 bit mu-law at the same 16 kHz: half the bytes up the
        # line for the same words (15.6 against 31.2 KB/s, tested live on the same recorded question).
        ("encoding", "mulaw" if slow_line else "linear16"),
        ("sample_rate", str(SAMPLE_RATE)),
        ("channels", "1"),
        ("interim_results", "true"),
        ("smart_format", "true"),
        # Do not hold a spoken number/date for Smart Format's entity-completion
        # wait (up to three seconds). This can reduce number formatting, not
        # acoustic recognition; partials and normal endpointing still apply.
        ("no_delay", "true"),
        ("punctuate", "true"),
        # Finalise after 200 ms of silence rather than the 10 ms default, so a
        # short pause mid-sentence does not split a question into two finals.
        # 200, down from 300 (2026-10-01): streaming recorded questions with the engine's own settings, the time from
        # the speaker's last sound to the service saying they stopped was 557 ms at 300 and 457 ms at 200. Auto does
        # not act on a final alone (it needs a finished question and its own confirmation), so a few more finals at
        # short pauses cost nothing; 150 measured 388 ms but starts to split ordinary phrasing.
        ("endpointing", "200"),
        # Who is talking, voice by voice. The owner's real interview (2026-12-14) was a phone call on speaker: the
        # interviewer and the candidate were both on the laptop mic, so the mic-or-computer split saw one person and the
        # app answered the candidate's own words. Measured on a one-mic phone-speaker recording: 14 of 14 turns given the
        # right voice once both had spoken (two male voices too), word errors unchanged, no added delay (0.67 s against
        # 0.68 s to the end of a turn). Only nova-3: Flux has no voice labels.
        ("diarize", "true"),
    ]
    # UtteranceEnd is what ">>> UTTERANCE END" is printed from, the turn signal
    # the Mac client waits on. Deepgram will not go below 1000 ms.
    if args.utterance_silence > 0:
        query.append(("utterance_end_ms", str(max(1000, int(args.utterance_silence * 1000)))))
    query += [("keyterm", term) for term in _deepgram_keyterms()]
    return DEEPGRAM_URL + "?" + urllib.parse.urlencode(query)


# ── Weak line: the voice in half the bytes ────────────────────────────────────────────────────────────
# The speech audio alone is 32 KB/s up the line. On a mobile hotspot that uploads 20 to 90 KB/s that is most of the line, so
# anything else going up (a picture, an answer request) makes the words late and the speech connection stalls. When the app has
# measured the line as slow it writes slowline.flag; the engine then sends 8 bit mu-law (G.711), which the provider accepts
# at 16 kHz, for the same words in half the bytes. A good line never uses it.
_MULAW_TABLE = None
_SLOW_LINE_FLAG = "slowline.flag"
_SLOW_LINE_FRESH_SECONDS = 15 * 60


def _build_mulaw_table() -> bytes:
    """One byte for every possible 16 bit sample, by the standard G.711 mu-law rule."""
    bias, clip = 0x84, 32635
    table = bytearray(65536)
    for i in range(65536):
        sample = i - 32768
        sign = 0x80 if sample < 0 else 0
        magnitude = min(-sample if sample < 0 else sample, clip) + bias
        exponent, mask = 7, 0x4000
        while exponent > 0 and not (magnitude & mask):
            exponent -= 1
            mask >>= 1
        mantissa = (magnitude >> (exponent + 3)) & 0x0F
        table[i] = (~(sign | (exponent << 4) | mantissa)) & 0xFF
    return bytes(table)


def _pcm16_to_mulaw(chunk: bytes) -> bytes:
    """16 bit little endian PCM to mu-law, one byte per sample."""
    global _MULAW_TABLE
    if _MULAW_TABLE is None:
        _MULAW_TABLE = _build_mulaw_table()
    count = len(chunk) // 2
    table = _MULAW_TABLE
    return bytes([table[s + 32768] for s in struct.unpack_from(f"<{count}h", chunk)])


def _slow_line_requested() -> bool:
    """True when the app has recently measured the upload line as slow."""
    path = os.path.join(APP_DATA, _SLOW_LINE_FLAG)
    try:
        return os.path.exists(path) and (time.time() - os.path.getmtime(path)) < _SLOW_LINE_FRESH_SECONDS
    except OSError:
        return False


def _looks_like_no_network(exc) -> bool:
    """A failure that only says "could not reach anything": DNS, unreachable, timed out."""
    if isinstance(exc, (socket.gaierror, TimeoutError, asyncio.TimeoutError)):
        return True
    if isinstance(exc, OSError):
        code = getattr(exc, "winerror", None) or exc.errno
        # network down / unreachable / host unreachable / timed out, on Windows and elsewhere,
        # and the two "name not found" codes
        return code in (10050, 10051, 10065, 10060, 11001, 11002, 100, 101, 113, 110)
    return False


def _network_is_down() -> bool:
    """True when this machine cannot reach the internet at all right now.

    Different from one provider being blocked, which is what falling back exists for. A laptop
    waking from sleep, Wi-Fi switching networks, a phone tether dropping: every host fails, for a
    few seconds to a minute, and then everything works again. A real connection is tried, not
    just a name lookup, because Windows answers lookups from its cache while the network is down.
    """
    deadline = time.monotonic() + 8.0
    for host in ("eu.rt.speechmatics.com", "replysis.com", "us.rt.speechmatics.com"):
        left = deadline - time.monotonic()
        if left <= 0.5:
            break
        try:
            socket.create_connection((host, 443), timeout=min(3.0, left)).close()
            return False
        except OSError:
            continue
    return True


def _http_status(exc) -> int:
    """The HTTP status a refused websocket handshake carried, or 0."""
    response = getattr(exc, "response", None)
    code = getattr(response, "status_code", None) or getattr(exc, "status_code", None)
    try:
        return int(code or 0)
    except (TypeError, ValueError):
        return 0


# Refusals that retrying cannot clear: a bad or expired token, no credit, or
# the account at its limit of sessions running at once. Speechmatics takes over.
_DEEPGRAM_REFUSED = {401, 402, 403, 429}

# Consecutive failed connections before handing over. Two, so one dropped
# packet does not cost the faster recogniser, and a blocked host costs the user
# a few seconds rather than a minute of "connecting".
_DEEPGRAM_MAX_FAILURES = 2

# How long the first Deepgram connection is given to open, and how much more each later one gets. Four seconds is already
# many times what a healthy handshake takes (under a second), and waiting longer only delays the retry that usually works.
_DEEPGRAM_OPEN_SECONDS = 4

# A session shorter than this counts as a failed connection. Without it a server
# that accepts and then closes at once was reconnected in a tight loop forever,
# because a successful handshake reset the failure count every time.
_DEEPGRAM_HEALTHY_SECONDS = 5.0


class SendStalled(ConnectionError):
    """An audio send did not complete in time: the upload is stalled."""


class DeadConnection(ConnectionError):
    """Audio is going out and nothing at all has come back: the connection is open here and gone there."""


def _drop_replayed_words(carried, text):
    """The words of a new connection, without those it repeats from before the drop.

    Unanswered audio is sent again after a drop, so the first words back can be the last words already held. Two words at
    least, because one matching word is as likely a real repeat ("the", "so"), and a doubled word does less harm than a lost one.
    """
    return _replay_overlap(carried, text)[0]


def _replay_overlap(carried, text, least=2):
    """(new words, whether the last held word was cut off and comes back whole in them).

    A drop can cut the last word held ("url short" for "url shortener"). Then nothing matches exactly and the whole phrase came
    back twice, so the match is tried again without that word, when it starts the word that comes back in its place. The caller
    then drops the cut word, since the whole one follows, and passes least=1 from then on: the held words it compares with
    are one shorter, and every later message of that turn repeats the same overlap.
    """
    if not carried or not text:
        return text, False
    plain = lambda word: "".join(ch for ch in word if ch.isalnum()).lower()
    held = [plain(word) for word in carried.split()]
    words = text.split()
    new = [plain(word) for word in words]
    for count in range(min(len(held), len(new), 60), least - 1, -1):
        if count and held[-count:] == new[:count]:
            return " ".join(words[count:]), False
    if least < 2:
        return text, False
    cut, before = held[-1], held[:-1]
    # A word of one or two letters ("I", "a", "so") starts too many others to be called cut off.
    if len(cut) < 3:
        return text, False
    for count in range(min(len(before), len(new) - 1, 60), 0, -1):
        whole = new[count]
        if before[-count:] == new[:count] and cut and whole != cut and whole.startswith(cut):
            return " ".join(words[count:]), True
    return text, False


def _without_last_word(text):
    """The text without its last word."""
    return text.rsplit(" ", 1)[0] if " " in text.strip() else ""


# A Flux connection that sat muted goes stale. Measured 2026-10-16 against the real service from the owner's PC: a fresh
# connection heard the whole test question 5 times out of 5; after 30 to 45 s with no audio (pings only) the same question
# came back cut 3 times out of 3 ("...URL shortener that had", about half the messages), and one 45 s quiet ended in
# "keepalive ping timeout", the error in the owner's own log. After 8 to 15 s it was whole. Between interview questions the
# line is often muted for longer than that, so while muted the engine replaces the connection before it goes stale, and
# the next question always starts on one that is at most this old. No audio is sent while muted, so a fresh one costs nothing.
_FLUX_QUIET_REFRESH_SECONDS = 15.0


# How long Deepgram may say nothing while audio is being sent before the connection is called dead. It answers about once a
# second even through pure silence (measured 2026-10-13: the longest gap in ten seconds of silence was 1.08 s). The send guard
# above only notices once the socket buffers are full: in a real log that was 14 s after the connection died.
_DEEPGRAM_SILENT_SECONDS = 4.0
# Flux answers every 0.24 s while audio flows (measured; its longest healthy gap seen was 1.5 s), so 4 s of nothing is far
# past dead. 2026-10-16: a stall in the middle of a question was found 4 s late, the unanswered audio was replayed on the
# new connection too late for the key press, and the question went out with 71 of 121 characters. Found at 2 s, the
# replayed words are back before the person has finished.
_FLUX_SILENT_SECONDS = 2.0

# Right after audio starts flowing again (Start, or unmuting after a pause) the first answer has to come sooner: Deepgram's first
# message arrives about a second after the first audio, so two and a half seconds of nothing means the connection that sat idle
# has died while nobody was speaking, which a Wi-Fi that drops flows every half minute does constantly (a real log, 2026-10-13:
# connected at 05:32:17, dead by 05:32:30, the first question lost). Replaced at once, the question is re-sent.
_DEEPGRAM_FIRST_ANSWER_SECONDS = 2.5
_DEEPGRAM_FIRST_ANSWER_WINDOW = 6.0

# Consecutive line problems (stalls, silence, resets, handshake timeouts) before Deepgram is given up on. A provider that has
# answered from this machine is not blocked, so a dropped line is retried; one that has never answered may be blocked or behind
# a proxy that cuts websockets, so Speechmatics gets it sooner.
_DEEPGRAM_LINE_PROBLEMS_HEARD = 8
_DEEPGRAM_LINE_PROBLEMS_NEVER_HEARD = 3

# How much of the audio sent into a dead connection is put back for the next one.
_DEEPGRAM_REPLAY_CHUNKS = 60

# While the line is down the engine does not sit on a timer: it asks the host for a TCP connection this often, for at most this
# long, and goes the moment one is answered. A handshake is only attempted once the host can be reached.
_DEEPGRAM_REACH_EVERY = 0.5
_DEEPGRAM_REACH_UP_TO = 12.0

# A connection that died while nobody was speaking is replaced before they do. Pings go out this often and the answer is
# allowed this long; both are well inside the ten seconds Deepgram itself waits.
_DEEPGRAM_PING_EVERY = 5
_DEEPGRAM_PING_ALLOWED = 6


def _deepgram_host_reachable(timeout: float = 1.5) -> bool:
    """True when a TCP connection to the Deepgram host opens: the line is back, whatever else is wrong."""
    try:
        socket.create_connection(("api.deepgram.com", 443), timeout=timeout).close()
        return True
    except OSError:
        return False


def _is_line_problem(exc) -> bool:
    """A failure of the connection to the provider rather than of the provider: it dropped, stalled, went quiet or timed out."""
    if isinstance(exc, ConnectionError) or _looks_like_no_network(exc):
        return True
    return type(exc).__name__ in ("ConnectionClosedError", "ConnectionClosed", "InvalidMessage", "EOFError")


async def _send_with_stall_guard(ws, chunk, buffered, timeout=3.0, encode=None):
    """Send one audio chunk, or put it back and raise if the upload has stalled.

    A send that cannot complete means the network is stuck. Waiting for the speech provider to give
    up (it closes the session after ten seconds without data) and then reconnecting meant the
    question being asked in those ten seconds was lost. Noticing in three seconds, with the chunk
    returned to the buffer, lets the next connection send it first.
    """
    try:
        # The buffer always holds 16 bit PCM; only what goes up the line is converted, so a chunk put back is unchanged.
        await asyncio.wait_for(ws.send(encode(chunk) if encode else chunk), timeout)
    except asyncio.TimeoutError:
        buffered.push_front(chunk)
        raise SendStalled(f"audio upload stalled for {timeout:.0f}s")


async def run_deepgram() -> str:
    """Runs the Deepgram session loop with one audio buffer that outlives each connection."""
    holder = {"buffered": None}
    try:
        return await _run_deepgram_loop(holder)
    finally:
        if holder["buffered"] is not None:
            holder["buffered"].close()


async def _run_deepgram_loop(holder) -> str:
    """Stream to Deepgram until told to stop.

    Returns "shutdown" when the app asked the engine to exit, or "fallback" when
    Deepgram cannot serve this session and Speechmatics should take over.
    """
    import websockets  # already bundled for the Sarvam path

    buffered = None   # created on the first attempt and kept for the whole run
    headers = {"Authorization": f"Bearer {_DG_TOKEN}"}
    loop = asyncio.get_running_loop()

    print("", flush=True)
    print("===============================================", flush=True)
    print("   DEEPGRAM ENGINE: READY  (flux)" if _deepgram_flux() else "   DEEPGRAM ENGINE: READY  (nova-3)" if _deepgram_only()
          else "   DEEPGRAM ENGINE: READY  (nova-3, Speechmatics as fallback)", flush=True)
    print("===============================================", flush=True)

    failures = 0
    reconnect_delay = 1
    sessions_opened = 0   # counts across reconnects, so only the first keeps its prebuffer
    ever_heard = False    # Deepgram has answered at least once from this machine, so it is not blocked here
    line_problems = 0     # consecutive line problems, cleared by a session that was heard from and lasted
    line_trouble_until = 0.0   # the smaller voice format is used until then, whatever the app's own test said
    # Kept across reconnects: a drop in the middle of a question left only the words after it, and that tail was what got
    # answered (71 of 121 characters in a real log). Only reset.flag starts a new question.
    transcript = {"confirmed": "", "partial": "", "carried": "", "least": 2, "eager": False}

    while True:
        if os.path.exists(SHUTDOWN_FLAG):
            print(">>> Shutdown flag detected. Exiting cleanly.", flush=True)
            try:
                os.remove(SHUTDOWN_FLAG)
            except Exception:
                pass
            return "shutdown"

        online = False
        session_started = 0.0
        rx = {"last": time.monotonic(), "heard": False}   # when Deepgram last said anything on this connection
        refresh = {"due": False}   # set when a muted Flux connection is replaced before it goes stale
        sent_log = deque(maxlen=_DEEPGRAM_REPLAY_CHUNKS)   # (when, chunk) of the audio sent on this connection
        # Created once and kept across reconnects, so audio recorded while the connection was stalling
        # or being replaced is still there for the next one. (It used to be created here, per attempt,
        # and closed in the finally below: everything unsent died with each connection.)
        if buffered is None:
            buffered = BufferedMixedStream(MixedStream())
            holder["buffered"] = buffered
        try:
            # Decided at each connection, so a line that got slow (or recovered) is followed at the next one.
            slow_line = _slow_line_requested() or time.monotonic() < line_trouble_until
            url = _deepgram_url(slow_line)
            send_encoder = _pcm16_to_mulaw if slow_line else None
            if slow_line:
                print(">>> [DEEPGRAM] Weak connection: sending the voice in the smaller format.", flush=True)
            print(">>> [DEEPGRAM] Connecting...", flush=True)
            # close_timeout: a dead connection never answers the closing handshake, and the default 10 s was spent here
            # before the app was told speech had gone, while a question waited for its last words.
            async with websockets.connect(url, additional_headers=headers, max_size=None,
                                          open_timeout=_DEEPGRAM_OPEN_SECONDS + 2 * (failures + min(line_problems, 2)),
                                          ping_interval=_DEEPGRAM_PING_EVERY, ping_timeout=_DEEPGRAM_PING_ALLOWED,
                                          close_timeout=1) as ws:
                # A reconnect starts from what is being said now, not from
                # everything recorded while the connection was gone.
                if sessions_opened:
                    buffered.drop_stale()
                sessions_opened += 1
                print(">>> STATUS: ONLINE ✓", flush=True)
                online = True
                session_started = time.monotonic()
                rx["last"] = session_started
                held = f"{transcript['confirmed']} {transcript['partial']}".strip()
                transcript.update(confirmed=held, partial="", carried=held, least=2, eager=False)
                audio = {"last": 0.0, "since": 0.0}   # when audio last went out, and when this stretch of audio began
                # When speech (not silence) first went out with nothing answered since. The service may stay quiet for a
                # few seconds while only silence goes out, and that was taken for a dead connection: 6 needless reconnects
                # in a two minute test, each risking the start of the next question (2026-10-22). Only unanswered SPEECH
                # means the connection is dead.
                speech = {"unanswered_since": None}
                sent_secs = {"s": 0.0}   # seconds of voice sent on this connection; Flux counts from 0 on each connection too
                turnmap = _new_turnmap()  # each sent chunk's levels at its stream position on this connection
                turnmap["voices"] = []    # the voice label of each final word in the current turn
                # Voice numbers start again on every connection, so what the app learned about who is who starts again too.
                print(">>> VOICES NEW", flush=True)

                async def sender():
                    last_sent = time.monotonic()
                    while True:
                        chunk = await loop.run_in_executor(None, buffered.read_timeout, 0.25)
                        now = time.monotonic()
                        if chunk and not os.path.exists(PAUSE_FLAG):
                            await _send_with_stall_guard(ws, chunk, buffered, encode=send_encoder)
                            last_sent = now
                            if now - audio["last"] > 1.5:
                                audio["since"] = now
                            audio["last"] = now
                            # Voice level, not room hum: a customer's mic hummed at peaks of 400 to 630 with no words, the
                            # service rightly said nothing, and this called a healthy connection dead (2026-10-22). Speech
                            # peaks at several thousand.
                            if speech["unanswered_since"] is None and _signal_level(chunk) > _WATCHDOG_VOICE_LEVEL:
                                speech["unanswered_since"] = now
                            sent_log.append((now, chunk))
                            _turnmap_add(turnmap, sent_secs["s"], chunk)
                            sent_secs["s"] += len(chunk) / (SAMPLE_RATE * 2)   # the chunk is 16 bit mono before any encoding
                        elif (_deepgram_flux() and os.path.exists(PAUSE_FLAG)
                              and now - max(audio["last"], session_started) >= _FLUX_QUIET_REFRESH_SECONDS):
                            refresh["due"] = True   # muted long enough to go stale: hand over to a fresh connection
                            return
                        elif now - last_sent >= 4.0 and not _deepgram_flux():
                            # (Flux rejects KeepAlive and closes; it stays open on pings alone.)
                            # Muted. Deepgram closes a session after ten seconds
                            # without data, and bills audio rather than connection
                            # time, so KeepAlive holds the session for free where
                            # silence would be paid for.
                            await ws.send(json.dumps({"type": "KeepAlive"}))
                            last_sent = now

                async def watchdog():
                    """Audio is going out and nothing is coming back: the connection is dead. Nothing is expected while muted,
                    because only KeepAlive goes out then and Deepgram does not answer that."""
                    while True:
                        await asyncio.sleep(0.5)
                        now = time.monotonic()
                        if now - audio["last"] > 1.5:
                            continue
                        if speech["unanswered_since"] is None:
                            continue   # only silence has gone out since the last answer: nothing is owed
                        waited = now - max(rx["last"], audio["since"], speech["unanswered_since"])
                        # In the first seconds of a stretch of audio nothing has come back yet, and that is the moment an idle
                        # connection that died is found out: expect the first message quickly.
                        fresh = now - audio["since"] < _DEEPGRAM_FIRST_ANSWER_WINDOW and rx["last"] < audio["since"]
                        limit = _DEEPGRAM_FIRST_ANSWER_SECONDS if fresh else (
                            _FLUX_SILENT_SECONDS if _deepgram_flux() else _DEEPGRAM_SILENT_SECONDS)
                        if _WATCHDOG_SECONDS:
                            limit = max(limit, _WATCHDOG_SECONDS)
                        if waited > limit:
                            raise DeadConnection(f"nothing came back from Deepgram for {waited:.0f}s while audio was going out")

                # This connection, for the dropped-turn marker below: Flux numbers turns from 0 again on every new
                # connection, so a marker left from the last one would swallow a real turn with the same number.
                conn_token = object()

                async def receiver():
                    async for raw in ws:
                        rx["last"] = time.monotonic()
                        speech["unanswered_since"] = None
                        rx["heard"] = True
                        if isinstance(raw, bytes):
                            continue
                        try:
                            msg = json.loads(raw)
                        except Exception:
                            continue
                        kind = msg.get("type")
                        if kind == "TurnInfo":
                            # Before the pause check: the app reads this while it waits for the last words after the key press.
                            window_end = msg.get("audio_window_end")
                            if isinstance(window_end, (int, float)):
                                _write_lag(sent_secs["s"] - float(window_end))
                            # Flux. The transcript is the whole of the current turn so far. The app reads the same lines it
                            # reads from nova-3: PARTIAL while words come, FINAL and SPEECH FINAL when Flux thinks the speaker
                            # has finished (its early call), UTTERANCE END when it is sure.
                            if os.path.exists(RESET_FLAG):
                                transcript["confirmed"] = ""
                                transcript["partial"] = ""
                                transcript["carried"] = ""
                                try:
                                    os.remove(RESET_FLAG)
                                except Exception:
                                    pass
                            if os.path.exists(PAUSE_FLAG):
                                continue
                            event = msg.get("event") or ""
                            text, cut = _replay_overlap(transcript["carried"], (msg.get("transcript") or "").strip(), transcript["least"])
                            if cut:
                                transcript["confirmed"] = _without_last_word(transcript["confirmed"])
                                transcript["carried"] = _without_last_word(transcript["carried"])
                                transcript["least"] = 1

                            # Unclear speech near the microphone (see _drop_room_speech): its words are taken off the
                            # screen and the rest of that turn is ignored, so it can neither show nor be answered.
                            conf, conf_words = _turn_confidence(msg)
                            turn_id = msg.get("turn_index")
                            turn_src = _turn_source(turnmap, msg.get("audio_window_start"), msg.get("audio_window_end"),
                                                    len(text.split())) if text else "unknown"
                            dropped = transcript.get("dropped_turn")
                            if dropped is not None and dropped[0] is conn_token and dropped[1] == turn_id:
                                # The interviewer cutting in on unclear room speech joins the same Flux turn: once the
                                # computer's sound is in it, it is the interviewer's and is never dropped (independent
                                # review, 2026-11-29).
                                if turn_src == "interviewer":
                                    transcript["dropped_turn"] = None
                                else:
                                    if event == "EndOfTurn":
                                        transcript["dropped_turn"] = None
                                        transcript["eager"] = False
                                    continue
                            if text and turn_src == "interviewer":
                                text, trimmed = _trim_unclear_lead(text, msg.get("words"))
                                if trimmed and event == "EndOfTurn":
                                    print(f">>> TURN TRIMMED: {trimmed} unclear words before the interviewer's question", flush=True)
                            if event == "EndOfTurn" and turn_src == "interviewer":
                                transcript["interviewer_at"] = time.monotonic()
                            if event == "EndOfTurn" and conf is not None:
                                print(f">>> TURN CONF {conf:.2f} words={conf_words} src={turn_src}", flush=True)
                            interviewer_recent = time.monotonic() - transcript.get("interviewer_at", -1e9) < INTERVIEW_RECENT_S
                            if text and _drop_room_speech(turn_src, conf, conf_words,
                                                          final=event in ("EndOfTurn", "EagerEndOfTurn"),
                                                          interviewer_recent=interviewer_recent):
                                transcript["partial"] = ""
                                transcript["carried"] = ""
                                transcript["eager"] = False
                                transcript["dropped_turn"] = None if (event == "EndOfTurn" or turn_id is None) else (conn_token, turn_id)
                                _write_latest(transcript["confirmed"])
                                print(f">>> TURN DROPPED: unclear speech near the microphone (confidence {conf:.2f}, {conf_words} words)", flush=True)
                                continue

                            if event == "EndOfTurn":
                                if text:
                                    transcript["confirmed"] = f"{transcript['confirmed']} {text}".strip()
                                transcript["partial"] = ""
                                transcript["carried"] = ""
                                _write_latest(transcript["confirmed"])
                                turnmap["live_source"] = None
                                _print_source(turnmap, msg.get("audio_window_start"), msg.get("audio_window_end"), text)
                                _note_turn_end(turnmap, msg.get("audio_window_end"))
                                print(f">>> FINAL received ({len(transcript['confirmed'])} chars)", flush=True)
                                if not transcript.get("eager"):
                                    print(">>> SPEECH FINAL", flush=True)
                                transcript["eager"] = False
                                print(">>> UTTERANCE END", flush=True)
                                continue
                            if event == "TurnResumed":
                                transcript["eager"] = False
                            if not text and not transcript["partial"]:
                                continue
                            # Flux repeats the same words several times a second while nothing changes. Passing each repeat
                            # on looked to the app like the speaker still talking, and held a finished question for 1.75 s
                            # (scenario test, 2026-10-14). Only new words, and the early end-of-turn call, go through.
                            if text == transcript["partial"] and event != "EagerEndOfTurn":
                                continue
                            transcript["partial"] = text
                            display = f"{transcript['confirmed']} {transcript['partial']}".strip()
                            _write_latest(display)
                            if event == "EagerEndOfTurn":
                                transcript["eager"] = True
                                _print_source(turnmap, msg.get("audio_window_start"), msg.get("audio_window_end"), text)
                                print(f">>> FINAL received ({len(display)} chars)", flush=True)
                                print(">>> SPEECH FINAL", flush=True)
                            else:
                                # Who is speaking, while they speak, not only at the end: Auto can answer after 2.8 s of quiet
                                # before the turn officially ends, and then used the previous turn's label, so a candidate
                                # pausing mid-answer could be answered as if they were the interviewer (review, 2026-10-22).
                                # Printed only when it changes.
                                src = _turn_source(turnmap, msg.get("audio_window_start"), msg.get("audio_window_end"),
                                                   len(text.split()))
                                if src != turnmap.get("live_source"):
                                    turnmap["live_source"] = src
                                    print(f">>> SOURCE {src}", flush=True)
                                print(f">>> PARTIAL received ({len(display)} chars)", flush=True)
                            continue
                        if kind == "Error" and _deepgram_flux():
                            print(f">>> [DEEPGRAM] error: {str(msg)[:200]}", flush=True)
                            _note_flux_error(msg)
                            continue
                        if kind == "UtteranceEnd":
                            print(">>> UTTERANCE END", flush=True)
                            continue
                        if kind != "Results":
                            if kind == "Error" or msg.get("err_code"):
                                print(f">>> [DEEPGRAM] error: {str(msg)[:200]}", flush=True)
                            continue
                        # A reset separates this turn from the previous one.  It
                        # must not discard the message that happens to observe
                        # the flag: for a short question Deepgram may send only
                        # one Results message, so dropping it makes the entire
                        # question disappear and leaves latest.txt empty.
                        if os.path.exists(RESET_FLAG):
                            transcript["confirmed"] = ""
                            transcript["partial"] = ""
                            transcript["carried"] = ""
                            try:
                                os.remove(RESET_FLAG)
                            except Exception:
                                pass
                        if os.path.exists(PAUSE_FLAG):
                            continue

                        alternatives = (msg.get("channel") or {}).get("alternatives") or [{}]
                        text, cut = _replay_overlap(transcript["carried"], (alternatives[0].get("transcript") or "").strip(), transcript["least"])
                        # A word or two the service barely made out, alone on the microphone with nothing else said yet:
                        # never shown (see _unclear_lone_mic_words).
                        if text and not cut and not transcript["confirmed"]:
                            lone = _unclear_lone_mic_words(alternatives[0].get("words"), turnmap,
                                                           msg.get("start"), msg.get("duration"))
                            if lone is not None:
                                if msg.get("is_final"):
                                    print(f">>> DROPPED unclear words alone on the microphone "
                                          f"(confidence {lone:.2f}, {len(text.split())} words)", flush=True)
                                    transcript["carried"] = ""
                                    if transcript["partial"]:
                                        transcript["partial"] = ""
                                        _write_latest("")
                                        print(">>> PARTIAL received (0 chars)", flush=True)
                                    continue
                                text = ""
                        if cut:
                            transcript["confirmed"] = _without_last_word(transcript["confirmed"])
                            transcript["carried"] = _without_last_word(transcript["carried"])
                            transcript["least"] = 1
                        if msg.get("is_final"):
                            transcript["partial"] = ""
                            transcript["carried"] = ""
                            if not text:
                                continue
                            if not transcript["confirmed"] or turnmap["turn_start"] is None:
                                turnmap["turn_start"] = msg.get("start")
                                turnmap["voices"] = []
                            turnmap["voices"] += [w.get("speaker") for w in (alternatives[0].get("words") or [])
                                                  if isinstance(w, dict)]
                            transcript["confirmed"] = f"{transcript['confirmed']} {text}".strip()
                            label = "FINAL"
                        else:
                            if not text and not transcript["partial"]:
                                continue
                            transcript["partial"] = text
                            label = "PARTIAL"
                        display = f"{transcript['confirmed']} {transcript['partial']}".strip()
                        _write_latest(display)
                        print(f">>> {label} received ({len(display)} chars)", flush=True)
                        # Deepgram's own call that the speaker stopped (300 ms of silence,
                        # the endpointing setting above). It arrives about a second before
                        # UtteranceEnd, and Auto answering on the later signal was most of
                        # the pause between the last word and the first word of the answer.
                        # A separate line, so every older reader of this output is unaffected.
                        if label == "FINAL" and msg.get("speech_final"):
                            st, du = msg.get("start"), msg.get("duration")
                            end_s = st + du if isinstance(st, (int, float)) and isinstance(du, (int, float)) else None
                            _print_source(turnmap, turnmap["turn_start"], end_s, transcript["confirmed"],
                                          _turn_voice(turnmap.get("voices")), len(turnmap.get("voices") or []))
                            _note_turn_end(turnmap, end_s)
                            turnmap["turn_start"] = None
                            turnmap["voices"] = []
                            print(">>> SPEECH FINAL", flush=True)

                tasks = [asyncio.create_task(sender()), asyncio.create_task(receiver()), asyncio.create_task(watchdog())]
                done, pending = await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
                for task in pending:
                    task.cancel()
                for task in done:
                    if task.exception() is not None:
                        raise task.exception()
                try:
                    await ws.send(json.dumps({"type": "CloseStream"}))
                except Exception:
                    pass
            if refresh["due"]:
                # Not a drop and not a failure: the muted connection was swapped for a fresh one. Nothing is shown to the app.
                print(">>> [DEEPGRAM] Fresh connection while muted, so the next question starts on a new line.", flush=True)
                transcript.update(confirmed="", partial="", carried="", eager=False)
                continue
            print(">>> STATUS: OFFLINE", flush=True)
            lasted = time.monotonic() - session_started
            ever_heard = ever_heard or rx["heard"]
            if lasted >= _DEEPGRAM_HEALTHY_SECONDS:
                failures = 0
                reconnect_delay = 1
                if rx["heard"]:
                    line_problems = 0
                print(">>> [DEEPGRAM] Session closed by the server; reconnecting.", flush=True)
            else:
                # Closed almost as soon as it opened: out of credit mid-handshake,
                # a policy refusal, a proxy cutting websockets. Reconnecting at once
                # would spin forever, so it counts as a failed connection.
                failures += 1
                print(f">>> [DEEPGRAM] Session closed after {lasted:.1f}s.", flush=True)
                if failures >= _DEEPGRAM_MAX_FAILURES:
                    if not _deepgram_only():
                        print(f">>> [DEEPGRAM] {failures} sessions closed at once; Speechmatics takes over.",
                              flush=True)
                        return "fallback"
                    print(f">>> [DEEPGRAM] {failures} sessions closed at once; trying again.", flush=True)
                await asyncio.sleep(reconnect_delay)
                reconnect_delay = min(reconnect_delay * 2, 8)

        except Exception as e:
            if online:
                print(">>> STATUS: OFFLINE", flush=True)
            if os.path.exists(SHUTDOWN_FLAG):
                continue   # the top of the loop exits cleanly
            ever_heard = ever_heard or rx["heard"]
            # A long healthy session that finally dropped is not a failed connection.
            if online and time.monotonic() - session_started >= _DEEPGRAM_HEALTHY_SECONDS:
                failures = 0
                reconnect_delay = 1
                if rx["heard"]:
                    line_problems = 0

            status = _http_status(e)
            print(f">>> [DEEPGRAM] {'HTTP ' + str(status) if status else 'error'}: {str(e)[:200]}", flush=True)
            if status in _DEEPGRAM_REFUSED:
                if _deepgram_only():
                    # Nothing to hand over to. The app renews an expired token when it sees the 401 line below and
                    # restarts speech; until then this waits and asks again. Same literal wording as ever.
                    print(f">>> [DEEPGRAM] Refused with {status}; waiting for a new token or credit, then trying again.",
                          flush=True)
                    await asyncio.sleep(15)
                    continue
                # Keep the 401 wording literal: the desktop client watches this exact
                # line to renew an expired temporary token instead of leaving speech
                # offline for the rest of the interview.
                if status == 401:
                    print(">>> [DEEPGRAM] Refused with 401; Speechmatics takes over.", flush=True)
                else:
                    print(f">>> [DEEPGRAM] Refused with {status}; Speechmatics takes over.", flush=True)
                return "fallback"
            # The line, not the provider: it stalled, went quiet, reset, or a handshake timed out. Deepgram stays the recogniser
            # unless this keeps happening. Falling back after two (the earlier rule) put a person on the slower provider for the
            # rest of the session because of ten seconds of bad line, which is exactly when speed matters most (2026-10-13).
            if not status and _is_line_problem(e):
                line_trouble_until = time.monotonic() + _SLOW_LINE_FRESH_SECONDS
                if sent_log:
                    # What went into the dead connection was never answered. Put back what Deepgram had not yet answered
                    # (a second of margin, because its answers trail the audio), oldest first, so a question asked in that
                    # window is heard on the next connection.
                    unanswered = [chunk for (when, chunk) in sent_log if when >= rx["last"] - 1.0]
                    for chunk in reversed(unanswered):
                        buffered.push_front(chunk)
                    if unanswered:
                        print(f">>> [DEEPGRAM] Putting back {len(unanswered) * 100}ms of audio that was never answered.", flush=True)
                # The first one is tried again at once. The network probe can take eight seconds on its own, and on a laptop's
                # first start of the day that was most of a twenty second wait with nothing listening (2026-10-12, a real
                # log). From the second one on, no network at all is not a broken provider: a laptop waking from sleep failed
                # twice on DNS, was handed to the slower fallback for the rest of the session, and the fallback failed the
                # same way (2026-09-29). Wait for the network and keep trying Deepgram; nothing is counted against it.
                if line_problems >= 1 and _looks_like_no_network(e) and await loop.run_in_executor(None, _network_is_down):
                    print(">>> [DEEPGRAM] No network right now; waiting for it to come back.", flush=True)
                    await asyncio.sleep(min(reconnect_delay, 5))
                    reconnect_delay = min(reconnect_delay * 2, 5)
                    continue
                line_problems += 1
                limit = _DEEPGRAM_LINE_PROBLEMS_HEARD if ever_heard else _DEEPGRAM_LINE_PROBLEMS_NEVER_HEARD
                if line_problems >= limit and not _deepgram_only():
                    print(f">>> [DEEPGRAM] {line_problems} line problems in a row; Speechmatics takes over.", flush=True)
                    return "fallback"
                if line_problems == 1 and not ever_heard and _looks_like_no_network(e):
                    print(">>> [DEEPGRAM] First attempt did not connect in time; trying again at once.", flush=True)
                else:
                    print(">>> [DEEPGRAM] The connection dropped; staying on Deepgram and reconnecting.", flush=True)
                if line_problems > 1:
                    # Wait for the line, not for a timer: go the moment the host can be reached.
                    waited_until = time.monotonic() + _DEEPGRAM_REACH_UP_TO
                    while time.monotonic() < waited_until and not os.path.exists(SHUTDOWN_FLAG):
                        if await loop.run_in_executor(None, _deepgram_host_reachable):
                            break
                        await asyncio.sleep(_DEEPGRAM_REACH_EVERY)
                continue

            # Anything else is the provider answering badly (an HTTP error, a close it chose to send): two in a row and
            # Speechmatics takes over.
            failures += 1
            if failures >= _DEEPGRAM_MAX_FAILURES:
                if not _deepgram_only():
                    print(f">>> [DEEPGRAM] {failures} failed connections in a row; Speechmatics takes over.",
                          flush=True)
                    return "fallback"
                print(f">>> [DEEPGRAM] {failures} failed connections in a row; trying again.", flush=True)
            await asyncio.sleep(reconnect_delay)
            reconnect_delay = min(reconnect_delay * 2, 8)
        finally:
            # Left open for the next attempt. It is closed when run_deepgram returns, so a hand-over to
            # Speechmatics never leaves two readers on the device.
            pass


# ── MAIN WITH AUTO-RECONNECT ──────────────────────────────────────────────────
async def main():
    # Route Speechmatics-unsupported languages (Telugu, etc.) to Sarvam AI and skip
    # the entire Speechmatics path below.
    if _USE_SARVAM:
        await run_sarvam()
        return

    # Deepgram first for English when the app passed a token. It returns only to
    # exit or to hand over, and handing over continues straight into Speechmatics.
    if _deepgram_eligible():
        if await run_deepgram() == "shutdown":
            return
        print(">>> Speechmatics is taking over this session.", flush=True)

    print("", flush=True)
    print("===============================================", flush=True)
    print("   SPEECHMATICS ENGINE: READY", flush=True)
    if args.mode == "system":
        if sys_stream:
            print("   MODE: SYSTEM AUDIO ONLY (mic never opened)", flush=True)
        else:
            print("   MODE: SYSTEM AUDIO ONLY — but VB-Cable not found!", flush=True)
    elif sys_stream:
        print("   MODE: MIC + SYSTEM AUDIO (mixed)", flush=True)
    else:
        print("   MODE: MIC ONLY (install VB-Cable for system audio)", flush=True)
    print(f"   max_delay={args.max_delay}s  max_delay_mode=flexible  chunk={CHUNK_FRAMES}frames", flush=True)
    print("===============================================", flush=True)

    # EU listed first: Speechmatics self-service keys are region-locked to the
    # account's signup region (visible in the minted JWT's "aud" claim), and
    # rejecting on the wrong region's endpoint looks identical to a genuinely
    # bad key ("not_authorised"). Trying the account's real region first avoids
    # masking a working key behind a same-error wrong-region attempt.
    endpoints = [
        "wss://eu.rt.speechmatics.com/v2",
        "wss://us.rt.speechmatics.com/v2",
    ]

    # Our own domain first, when one is offered.
    #
    # Both addresses above are speechmatics.com, so a network that has never
    # heard of that host blocks the pair of them and the region fallback buys
    # nothing. That is not a rare configuration: it is a work laptop, campus
    # wifi, a hotel, a shop-floor machine - anywhere that permits ordinary
    # browsing and refuses hosts it does not recognise. Tried on one, the app
    # signed in, fetched credits, opened its window, and never connected a
    # microphone, with nothing on screen able to say why.
    #
    # The relay is the same protocol on a host those networks already allow,
    # since the app reached the backend on that machine perfectly well.
    #
    # The direct endpoints stay, and stay after it. If the relay is down or
    # misconfigured this falls through to exactly the behaviour it had before,
    # so adding it cannot make a working setup worse - which matters, because
    # the case it fixes is one that cannot be reproduced from a desk.
    if args.relay:
        endpoints.insert(0, args.relay)

    reconnect_delay = 3
    attempt         = 0

    while True:
        # Graceful shutdown — C# writes this flag before killing the process
        if os.path.exists(SHUTDOWN_FLAG):
            print(">>> Shutdown flag detected. Exiting cleanly.", flush=True)
            try:
                os.remove(SHUTDOWN_FLAG)
            except Exception:
                pass
            return

        attempt  += 1
        connected = False
        auth_errors = 0

        for endpoint in endpoints:
            try:
                raw_key = args.key.strip()
                if _speech_key_unavailable(raw_key):
                    # The server had no Speechmatics token to give (that provider was out) and sent its placeholder.
                    # Minting with it can only fail, and the FATAL line that followed made the app stop listening for
                    # the rest of the session with an antivirus message, even after the provider came back. Exit code 2
                    # without FATAL is the app's "fetch a fresh key and start again", paced by the app.
                    print(">>> [SPEECH] No speech key from the server right now; the app will fetch a new one.", flush=True)
                    sys.exit(2)
                if is_realtime_jwt(raw_key):
                    rt_token = raw_key   # already a short-lived RT token minted by our backend
                else:
                    try:
                        rt_token = mint_realtime_jwt(raw_key)   # raw account key (Settings override) — mint first
                    except Exception as mint_ex:
                        print(f">>> Failed to mint real-time token for {endpoint}: {mint_ex}", flush=True)
                        auth_errors += 1
                        if auth_errors >= len(endpoints):
                            print(">>> FATAL: Could not obtain a real-time auth token. Check your Speechmatics key in Settings.", flush=True)
                            sys.exit(2)
                        continue

                # Cleared per attempt, whatever kind of key. Left set, the first dropped session would make every
                # reconnect raise at once and the engine would never recover. This sat inside the branch that mints a
                # raw key, so with the server's ready-made token (the normal case) it never ran at all.
                _clear_ws_session_error()
                print(f">>>[Attempt {attempt}] Connecting to {endpoint}...", flush=True)

                # The relay reads the token from the query string, not the
                # Authorization header the SDK sets. Not a preference: a
                # websocket handshake is the one request where a client cannot
                # always add a header, and an endpoint that only works for
                # clients which can is an endpoint that will be awkward exactly
                # once and then permanently.
                url = endpoint
                if args.relay and endpoint == args.relay:
                    sep = "&" if "?" in url else "?"
                    url = f"{url}{sep}jwt={urllib.parse.quote(rt_token, safe='')}"

                settings = ConnectionSettings(
                    url        = url,
                    auth_token = rt_token,
                )

                ws = WebsocketClient(settings)

                confirmed_text = ""
                partial_text   = ""

                def handle_final(msg):
                    nonlocal confirmed_text, partial_text
                    try:
                        if os.path.exists(PAUSE_FLAG):
                            return
                        if os.path.exists(RESET_FLAG):
                            confirmed_text = ""
                            partial_text   = ""
                            try:
                                os.remove(RESET_FLAG)
                            except:
                                pass

                        segment = build_text_from_results(msg.get("results", []))
                        if not segment.strip():
                            return

                        confirmed_text += segment
                        partial_text    = ""

                        display = confirmed_text.strip()
                        print(f">>> FINAL received ({len(display)} chars)", flush=True)
                        _write(display)
                    except Exception as e:
                        print(f">>> handle_final error: {e}", flush=True)

                def handle_partial(msg):
                    nonlocal confirmed_text, partial_text
                    try:
                        if os.path.exists(PAUSE_FLAG):
                            return
                        if os.path.exists(RESET_FLAG):
                            # Clear the previous turn but keep processing this
                            # partial.  This is commonly the first (and for a
                            # short question sometimes the only) recognition
                            # result after unmuting.
                            confirmed_text = ""
                            partial_text   = ""
                            try: os.remove(RESET_FLAG)
                            except: pass

                        segment      = build_text_from_results(msg.get("results", []))
                        partial_text = segment

                        display = (confirmed_text + partial_text).strip()
                        print(f">>> PARTIAL received ({len(display)} chars)", flush=True)
                        _write(display)
                    except Exception as e:
                        print(f">>> handle_partial error: {e}", flush=True)

                def _write(text):
                    global _last_words_at
                    if text and text.strip():
                        _last_words_at = time.time()
                    try:
                        tmp = LATEST_FILE + ".tmp"
                        with open(tmp, "w", encoding="utf-8") as f:
                            f.write(text)
                        try:
                            os.replace(tmp, LATEST_FILE)
                        except OSError:
                            # C# may hold latest.txt without delete-share (old binary).
                            # Fall back to direct overwrite — C# opens with ReadWrite so this works.
                            with open(LATEST_FILE, "w", encoding="utf-8") as f:
                                f.write(text)
                            try:
                                os.remove(tmp)
                            except Exception:
                                pass
                    except Exception as fe:
                        print(f">>> File write error: {fe}", flush=True)

                ws.add_event_handler("AddTranscript",        handle_final)
                ws.add_event_handler("AddPartialTranscript", handle_partial)
                ws.add_event_handler("RecognitionStarted",
                                     lambda m: print(">>> STATUS: ONLINE ✓", flush=True))
                def _on_ws_error(e):
                    # Terminal by protocol: the server sends one Error and closes.
                    # Recording it is what lets the read loop end the session; a
                    # handler that only prints leaves the socket dead and the
                    # process alive, which is how this was found.
                    global _ws_session_error
                    _ws_session_error = e
                    print(f">>> WS ERROR: {e}", flush=True)

                ws.add_event_handler("Error", _on_ws_error)

                # The recogniser saying a turn is over.
                #
                # The Mac client decides a turn has ended from this line and
                # nothing else. Its absence did not look like a missing feature:
                # the app listened, transcribed accurately, grew a transcript
                # for minutes and never answered once - a perfectly healthy app
                # waiting for a signal that was never going to arrive.
                #
                # It is emitted for both clients rather than for the one that
                # needs it today. Windows classifies turn-end from the
                # transcript text and ignores this line, but the recogniser
                # holds the waveform and the classifier does not, so this is
                # strictly better information than what Windows currently uses.
                # Making it Mac-only would be deciding Windows must never have
                # it, which is not a decision worth taking by omission.
                ws.add_event_handler(
                    "EndOfUtterance",
                    lambda m: print(">>> UTTERANCE END", flush=True))

                # output_locale only applies to English (en-US / en-GB / ...). For any
                # other language Speechmatics rejects an English locale, so set it only
                # for en and let the chosen language pass straight through otherwise.
                _lang_extra = {"output_locale": "en-US"} if args.language == "en" else {}

                # Asking Speechmatics to send EndOfUtterance at all. Without
                # this the handler above is registered against an event the
                # server never emits, which is exactly how the Mac client came
                # to be waiting forever on a signal nobody had requested.
                # The trigger is NESTED, and the probe checks the wire.
                #
                # end_of_utterance_silence_trigger is not a field on
                # TranscriptionConfig. Only conversation_config is. Passed flat
                # the dataclass accepts the keyword without complaint and then
                # drops it before serialisation, so the setting never reaches
                # Speechmatics, the server never sends EndOfUtterance, and the
                # handler above waits on an event nobody requested.
                #
                # The previous attempt here guarded that with a try/except
                # around the constructor, which was worse than no guard at all.
                # It tested "does the constructor accept this keyword" - and the
                # constructor accepts anything. A loud TypeError on an old SDK
                # would at least have been visible; a silent no-op on a current
                # one produced an app that transcribed perfectly and never
                # answered, with nothing anywhere saying why.
                #
                # So the probe asks the only question that matters: does the
                # value survive into the serialised config that goes on the
                # wire? Anything short of that is a guess about a library.
                _utt_extra = {}
                if args.utterance_silence > 0:
                    _candidate = {"conversation_config": {
                        "end_of_utterance_silence_trigger": args.utterance_silence}}
                    try:
                        _probe = TranscriptionConfig(language="en", **_candidate)
                        _wire = json.dumps(_probe.asdict()
                                           if hasattr(_probe, "asdict")
                                           else _probe.__dict__, default=str)
                        if "end_of_utterance_silence_trigger" in _wire:
                            _utt_extra = _candidate
                        else:
                            print(">>> WARNING: end_of_utterance_silence_trigger did "
                                  "not survive into the transcription config. "
                                  "UTTERANCE END will never be sent, and any client "
                                  "waiting on it will transcribe without ever "
                                  "answering.", flush=True)
                    except Exception as e:
                        print(f">>> WARNING: could not set the utterance-end trigger "
                              f"({e}). UTTERANCE END will never be sent.", flush=True)

                conf = TranscriptionConfig(
                    language        = args.language,
                    **_lang_extra,
                    **_utt_extra,
                    operating_point = _speech_model,
                    max_delay       = args.max_delay,
                    max_delay_mode  = "flexible",
                    enable_partials = True,
                    punctuation_overrides = {
                        "permitted_marks": [".", ",", "?", "!"],
                        "sensitivity"    : 0.4,
                    },
                    enable_entities  = True,
                    disfluencies     = False,
                    # Words the recogniser is told to expect. Every entry here
                    # biases it toward hearing that word, which is why the list
                    # has to match the interview being had.
                    #
                    # It did not. It carried a previous user's analytical
                    # chemistry vocabulary, HPLC, FTIR, GMP, ALCOA, LIMS, OOS,
                    # OOT, CAPA, IQ/OQ/PQ, Waters Empower, Agilent ChemStation,
                    # alongside their employer and town. Those are not harmless
                    # extras: OOS, OOT and GC are short enough to be substituted
                    # for ordinary words, so a software candidate saying "of
                    # course" or "you use" was being nudged toward pharmaceutical
                    # acronyms they have never said in their life.
                    #
                    # Anyone who genuinely needs those terms gets them from their
                    # own resume through _load_extra_vocab, which is the right
                    # mechanism: specific to that interview, not baked in for
                    # everyone.
                    additional_vocab = [
                        {"content": "Replysis"},
                        {"content": "Speechmatics"},

                        # Languages and runtimes
                        {"content": "TypeScript"},
                        {"content": "JavaScript"},
                        {"content": "Python"},
                        {"content": "Java"},
                        {"content": "Golang",         "sounds_like": ["go lang"]},
                        {"content": "Rust"},
                        {"content": "Kotlin"},
                        {"content": "Swift"},
                        {"content": "C#",             "sounds_like": ["C sharp"]},
                        {"content": "C++",            "sounds_like": ["C plus plus"]},
                        {"content": ".NET",           "sounds_like": ["dot net"]},
                        {"content": "Node.js",        "sounds_like": ["node J S"]},

                        # Frameworks
                        {"content": "React"},
                        {"content": "Angular"},
                        {"content": "Vue"},
                        {"content": "Next.js",        "sounds_like": ["next J S"]},
                        {"content": "Spring Boot"},
                        {"content": "Hibernate"},
                        {"content": "Django"},
                        {"content": "FastAPI",        "sounds_like": ["fast A P I"]},

                        # Data
                        {"content": "SQL",            "sounds_like": ["sequel"]},
                        {"content": "NoSQL",          "sounds_like": ["no sequel"]},
                        {"content": "PostgreSQL",     "sounds_like": ["post gress SQL", "postgres"]},
                        {"content": "MongoDB",        "sounds_like": ["mongo D B"]},
                        {"content": "Redis"},
                        {"content": "Kafka"},
                        {"content": "Elasticsearch"},
                        {"content": "DynamoDB",       "sounds_like": ["dynamo D B"]},

                        # Platform and delivery
                        {"content": "AWS",            "sounds_like": ["A W S"]},
                        {"content": "Azure"},
                        {"content": "Kubernetes",     "sounds_like": ["koo ber net ees"]},
                        {"content": "Docker"},
                        {"content": "Terraform"},
                        {"content": "Jenkins"},
                        {"content": "GitHub"},
                        {"content": "Git"},
                        {"content": "CI/CD",         "sounds_like": ["C I C D"]},
                        {"content": "microservices"},
                        {"content": "serverless"},

                        # Interfaces and auth
                        {"content": "API",            "sounds_like": ["A P I"]},
                        {"content": "REST"},
                        {"content": "GraphQL",        "sounds_like": ["graph Q L"]},
                        {"content": "gRPC",           "sounds_like": ["gee R P C"]},
                        {"content": "OAuth",          "sounds_like": ["oh auth"]},
                        {"content": "JWT",            "sounds_like": ["J W T"]},
                        {"content": "webhook"},

                        # Words interviewers actually use, and that get misheard
                        {"content": "idempotent",     "sounds_like": ["eye dem po tent"]},
                        {"content": "middleware"},
                        {"content": "refactor"},
                        {"content": "scalability"},
                        {"content": "latency"},
                        {"content": "throughput"},
                        {"content": "concurrency"},
                        {"content": "asynchronous"},
                        {"content": "deprecated"},
                        {"content": "schema"},
                        {"content": "regression"},
                        {"content": "onboarding"},
                        {"content": "stakeholder"},
                        {"content": "roadmap"},

                        # How the job itself is worded.
                        #
                        # These are asked in the first two minutes of almost every
                        # US contract screen, and they were the words the engine
                        # got worst, because they are letters and numbers rather
                        # than words: "C2C" came through as "See to see" and "W2"
                        # as "w to". The candidate then heard an answer written
                        # for a question nobody asked.
                        #
                        # Every spelling a person actually says is listed, since
                        # the same term is spoken "C two C", "C to C" and "corp
                        # to corp" by three different recruiters in one week.
                        {"content": "C2C",            "sounds_like": ["see to see", "C to C", "see two see", "C two C"]},
                        {"content": "W2",             "sounds_like": ["W to", "double you two", "W two", "dubya two"]},
                        {"content": "1099",           "sounds_like": ["ten ninety nine", "one thousand ninety nine"]},
                        {"content": "corp to corp",   "sounds_like": ["corp two corp", "core to core"]},
                        {"content": "full time",      "sounds_like": ["full time"]},
                        {"content": "part time"},
                        {"content": "contract to hire", "sounds_like": ["contract two hire", "C two H"]},
                        {"content": "H1B",            "sounds_like": ["H one B", "age one bee", "H 1 B"]},
                        {"content": "OPT",            "sounds_like": ["O P T"]},
                        {"content": "CPT",            "sounds_like": ["C P T"]},
                        {"content": "EAD",            "sounds_like": ["E A D"]},
                        {"content": "green card"},
                        {"content": "visa"},
                        {"content": "notice period"},
                        {"content": "relocation"},
                        {"content": "onsite",         "sounds_like": ["on site"]},
                        {"content": "hybrid"},
                        {"content": "remote"},
                    ] + _load_extra_vocab()
                )

                audio_conf = AudioSettings(
                    encoding    = "pcm_s16le",
                    sample_rate = SAMPLE_RATE,
                    chunk_size  = CHUNK_FRAMES,
                )

                buffered_stream = BufferedMixedStream(MixedStream())
                try:
                    await ws.run(buffered_stream, conf, audio_conf)
                finally:
                    buffered_stream.close()
                connected       = True
                reconnect_delay = 3
                print(f">>> Disconnected from {endpoint} cleanly.", flush=True)
                break

            except Exception as e:
                err = str(e)
                print(f">>> ERROR on {endpoint}: {err}", flush=True)

                # Asked to stop. MixedStream raises to end the session, and that
                # arrives here looking like a failed endpoint, so the loop went on
                # to open a fresh session on the next region and then slept the
                # reconnect delay before noticing the flag. Measured: 4.6 s to
                # exit, and a second paid session opened on the way out.
                if os.path.exists(SHUTDOWN_FLAG):
                    print(">>> Shutdown flag detected. Exiting cleanly.", flush=True)
                    try:
                        os.remove(SHUTDOWN_FLAG)
                    except Exception:
                        pass
                    return

                # The newer model was refused. Drop to the older one and retry
                # immediately rather than working through the remaining endpoints
                # with a request every one of them will also refuse.
                if _downgrade_model_if_rejected(err):
                    continue

                # Auth failures: WebSocket sends {'type': 'not_authorised'} which
                # becomes "Not Authorized" in the exception message. Catch all variants.
                is_auth_error = (
                    "401" in err or
                    "not_authorised" in err.lower() or
                    "not authorized" in err.lower() or
                    err.strip().lower() in ("unauthorized", "not authorized")
                )
                if is_auth_error:
                    auth_errors += 1
                    # A key that's merely region-locked (e.g. an EU-only self-service
                    # key) gets rejected with this SAME "not_authorised" message on the
                    # wrong-region endpoint. Only treat it as a truly bad key once every
                    # endpoint has rejected it — otherwise we'd exit fatally on the first
                    # (wrong-region) endpoint and never reach the one that actually works.
                    print(f">>> Auth rejected on {endpoint} — trying next endpoint before giving up...", flush=True)
                    if auth_errors >= len(endpoints):
                        print(">>> FATAL: API key rejected on ALL endpoints. Check your Speechmatics key in Settings.", flush=True)
                        sys.exit(2)  # exit code 2 = auth failure (C# uses this to skip restart)
                    continue

                if "Audio Usage Exceeded" in err or "timelimit_exceeded" in err.lower():
                    print(">>> FATAL: AUDIO_USAGE_EXCEEDED. Speechmatics audio usage limit has been reached.", flush=True)
                    raise SystemExit(3)  # C# surfaces this as a non-retriable service-limit state.

                # A blocked contract looked like nothing at all. It is not an auth
                # failure and not a usage limit, so it fell through to "trying next
                # endpoint" and the engine retried on a doubling backoff forever
                # while the app showed "connecting":
                #
                #   'type': 'not_allowed',
                #   'reason': 'Contract blocked: Credit Balance Exhausted'
                #
                # Exiting as an auth failure is the useful thing to do, because the
                # token in hand was minted by the blocked account and will never
                # work again. That code makes the app throw the cached token away
                # and fetch a new one, which is exactly the right move: it fails
                # again while the contract is still blocked, and it recovers by
                # itself the moment billing is restored or the key is replaced.
                if ("contract blocked" in err.lower()
                        or "credit balance exhausted" in err.lower()):
                    print(">>> FATAL: SPEECHMATICS CONTRACT BLOCKED — " + err.strip()[:140], flush=True)
                    print(">>> The account has no credit. Transcription cannot run until "
                          "billing is restored or the key is replaced.", flush=True)
                    raise SystemExit(2)

                if "404" in err:
                    print(">>> 404 on this endpoint — SDK may be outdated.", flush=True)
                    print(">>> Run: pip install --upgrade speechmatics", flush=True)
                    continue

                # Anything the server refuses us on is terminal unless it is
                # named as transient. Fail closed, not open.
                #
                # This defaulted the other way and it has cost twice now. A
                # blocked contract fell through to "trying next endpoint" and
                # retried on a doubling backoff forever while the UI said
                # "connecting"; that was fixed by adding the string. Then
                # 'quota_exceeded' — hit simply by having the Mac and Windows
                # apps open at once, since the account has a concurrent session
                # limit — arrived through a different string and did exactly the
                # same thing.
                #
                # Adding strings one at a time loses that race by construction:
                # every condition nobody has met yet becomes an infinite retry
                # behind a UI that says "connecting". So the default is now
                # terminal, and the transient cases are the enumerated ones.
                #
                # Exit code 2 is deliberate for all of them. It makes the app
                # throw its cached token away and fetch a new one, which is
                # right whether the account was blocked, over quota, or the key
                # replaced — and it recovers by itself the moment the condition
                # clears, without anybody restarting anything.
                refused = ("not_allowed" in err.lower()
                           or "not allowed" in err.lower()
                           or "quota" in err.lower()
                           or "forbidden" in err.lower()
                           or "403" in err)
                if refused:
                    reason = err.strip()[:160]
                    print(f">>> FATAL: SPEECHMATICS REFUSED THE SESSION — {reason}", flush=True)
                    if "quota" in err.lower():
                        # Exit 4, not 2. A full account and a bad key were
                        # sharing one code and they need opposite responses:
                        # a key is permanent and only the user can fix it, a
                        # full account clears itself the moment another device
                        # stops. Sharing the code meant a busy account was
                        # reported as "fix your Speechmatics key", which sent
                        # somebody to check a key that was perfectly good.
                        print(">>> The account is at its limit of sessions running at once. "
                              "Another device is using it. This clears by itself when they "
                              "stop; nothing needs fixing here.", flush=True)
                        raise SystemExit(4)
                    print(">>> This is a limit or permission on the account, not a network "
                          "problem. Retrying will not clear it.", flush=True)
                    raise SystemExit(2)

                print(">>> Trying next endpoint...", flush=True)

        if not connected:
            # Say so out loud. The app latched "online" on the first success and
            # had no way to learn otherwise, so a dropped session left it
            # believing transcription still worked while the user spoke into
            # nothing and got an empty question back.
            print(">>> STATUS: OFFLINE", flush=True)
            print(f">>> All endpoints failed. Retrying in {reconnect_delay}s...", flush=True)
            await asyncio.sleep(reconnect_delay)
            reconnect_delay = min(reconnect_delay * 2, 60)


# ── ENTRY POINT ───────────────────────────────────────────────────────────────
if __name__ == "__main__":
    asyncio.run(main())
