"""A pause must not look like talking on a noisy mic (owner, 2026-12-13): the Intel mic array read about 1200 in a quiet
room, over the old fixed 400, so every 15 s pause looked like "speech but no words" and the app restarted the engine."""
import ast
from collections import deque
from pathlib import Path
import unittest

source = Path(__file__).resolve().parents[2] / "speechmatics_engine.py"
tree = ast.parse(source.read_text(encoding="utf-8-sig"))
names = {"MIC_VOICE_MIN", "MIC_VOICE_OVER_ROOM", "MIC_ROOM_WINDOW"}
scope = {"deque": deque}
exec(compile(ast.Module(body=[n for n in tree.body
                             if (isinstance(n, ast.Assign) and any(getattr(t, "id", "") in names for t in n.targets))
                             or (isinstance(n, ast.FunctionDef) and n.name == "_mic_voice_level")],
                        type_ignores=[]), str(source), "exec"), scope)
level = scope["_mic_voice_level"]


class MicVoiceLevel(unittest.TestCase):
    def test_noisy_room_is_not_talking(self):
        room = deque([1150, 1200, 1250, 1190, 1210] * 16, maxlen=80)   # the owner's Intel mic, nobody talking
        self.assertGreater(level(room), 1250)

    def test_voice_over_a_noisy_room_still_counts(self):
        mixed = deque(([1200] * 6 + [6000, 9000, 4000, 7000]) * 8, maxlen=80)   # talking, with gaps between words
        self.assertLess(level(mixed), 4000)

    def test_quiet_room_behaves_as_before(self):
        self.assertEqual(level(deque([120, 150, 90] * 20, maxlen=80)), 400)
        self.assertEqual(level(deque([300] * 5, maxlen=80)), 400)   # too little history yet


if __name__ == "__main__":
    unittest.main()
