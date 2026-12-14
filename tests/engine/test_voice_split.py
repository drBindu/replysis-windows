"""Two people on one mic: the engine reports the voice that spoke each mic turn (owner's real interview, 2026-12-14, a
phone call on speaker). Runs the engine's own functions, extracted unchanged. No network, no audio."""
import ast
import contextlib
import io
import os
import unittest
import urllib.parse
from pathlib import Path
from types import SimpleNamespace

SOURCE = Path(__file__).resolve().parents[2] / "speechmatics_engine.py"
TREE = ast.parse(SOURCE.read_text(encoding="utf-8"))


def engine_scope(funcs, consts):
    scope = {"os": os, "urllib": urllib, "args": SimpleNamespace(utterance_silence=1.0), "_flux_given_up": False,
             "_load_extra_vocab": lambda: []}
    for node in TREE.body:
        if isinstance(node, ast.Assign) and any(isinstance(t, ast.Name) and t.id in consts for t in node.targets):
            exec(compile(ast.Module(body=[node], type_ignores=[]), str(SOURCE), "exec"), scope)
    for node in TREE.body:
        if isinstance(node, ast.FunctionDef) and node.name in funcs:
            exec(compile(ast.Module(body=[node], type_ignores=[]), str(SOURCE), "exec"), scope)
    return scope


class VoiceSplit(unittest.TestCase):
    def test_nova_asks_for_voice_labels_and_flux_does_not(self):
        s = engine_scope({"_deepgram_keyterms", "_deepgram_url", "_deepgram_flux"},
                         {"DEEPGRAM_URL", "DEEPGRAM_FLUX_URL", "DEEPGRAM_MAX_KEYTERMS", "DEEPGRAM_KEYTERM_BYTES",
                          "DEEPGRAM_FLUX_MAX_KEYTERMS", "DEEPGRAM_FLUX_KEYTERM_BYTES", "_DEEPGRAM_BUILTIN_TERMS", "SAMPLE_RATE"})
        os.environ.pop("REPLYSIS_DEEPGRAM_MODEL", None)
        q = urllib.parse.parse_qs(urllib.parse.urlsplit(s["_deepgram_url"]()).query)
        self.assertEqual(q["model"], ["nova-3"])
        self.assertEqual(q["diarize"], ["true"])
        os.environ["REPLYSIS_DEEPGRAM_MODEL"] = "flux"
        try:
            q = urllib.parse.parse_qs(urllib.parse.urlsplit(s["_deepgram_url"]()).query)
            self.assertNotIn("diarize", q)
        finally:
            os.environ.pop("REPLYSIS_DEEPGRAM_MODEL", None)

    def test_a_turns_voice_is_the_one_that_said_most_of_it(self):
        s = engine_scope({"_turn_voice"}, set())
        self.assertEqual(s["_turn_voice"]([1, 1, 0, 1]), 1)
        self.assertIsNone(s["_turn_voice"]([]))
        self.assertIsNone(s["_turn_voice"]([None, None]))

    def test_only_a_mic_turn_carries_its_voice(self):
        s = engine_scope({"_new_turnmap", "_turn_source", "_note_turn_end", "_print_source"}, {"_SPEECH_LEVEL"})
        lvl = s["_SPEECH_LEVEL"] + 100
        mic = s["_new_turnmap"](); mic["t"] = [0.1, 0.2, 0.3]; mic["lv"] = [(lvl, 0)] * 3
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            s["_print_source"](mic, 0.0, 0.4, "I am on H1B", 1, 4)
        self.assertEqual(out.getvalue().strip(), ">>> SOURCE candidate voice=1 words=4")
        comp = s["_new_turnmap"](); comp["t"] = [0.1, 0.2, 0.3]; comp["lv"] = [(0, lvl)] * 3
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            s["_print_source"](comp, 0.0, 0.4, "What is your visa?", 1, 4)
        self.assertEqual(out.getvalue().strip(), ">>> SOURCE interviewer")


if __name__ == "__main__":
    unittest.main()
