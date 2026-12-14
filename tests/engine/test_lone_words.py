"""Silence with listening on showed stray words like "Two" (owner, 2026-12-14): one or two words the service barely made
out, alone on the microphone, are not shown. Runs the engine's own functions, extracted unchanged. No network, no audio."""
import ast
import os
import unittest
from pathlib import Path

SOURCE = Path(__file__).resolve().parents[2] / "speechmatics_engine.py"
TREE = ast.parse(SOURCE.read_text(encoding="utf-8"))


def engine_scope(funcs, consts):
    scope = {"os": os}
    for node in TREE.body:
        if isinstance(node, ast.Assign) and any(isinstance(t, ast.Name) and t.id in consts for t in node.targets):
            exec(compile(ast.Module(body=[node], type_ignores=[]), str(SOURCE), "exec"), scope)
    for node in TREE.body:
        if isinstance(node, ast.FunctionDef) and node.name in funcs:
            exec(compile(ast.Module(body=[node], type_ignores=[]), str(SOURCE), "exec"), scope)
    return scope


S = engine_scope({"_unclear_lone_mic_words", "_lone_word_floor", "_turn_source"}, {"LONE_WORD_CONF", "_SPEECH_LEVEL"})
F = S["_unclear_lone_mic_words"]


def turnmap(mic, computer, seconds=3.0):
    """100 ms pieces from 0 s, every piece at these (mic, computer) levels."""
    n = int(seconds * 10)
    return {"t": [i / 10 for i in range(n)], "lv": [(mic, computer)] * n, "turn_start": None}


def words(*confs):
    return [{"word": f"w{i}", "confidence": c} for i, c in enumerate(confs)]


MIC = turnmap(3000, 0)
CALL = turnmap(0, 3000)


class LoneWords(unittest.TestCase):
    def setUp(self):
        os.environ.pop("REPLYSIS_LONE_WORD_CONF", None)

    def test_an_unclear_word_alone_on_the_mic_is_dropped(self):
        self.assertAlmostEqual(F(words(0.31), MIC, 1.0, 0.4), 0.31)
        self.assertIsNotNone(F(words(0.42, 0.38), MIC, 1.0, 0.6))

    def test_real_short_answers_measured_on_nova3_are_kept(self):
        # "Two" from far away scored 0.69, "Yes" 0.92, a quiet "No" 0.96 (2026-12-14).
        for c in (0.69, 0.92, 0.96, 1.0, 0.5):
            self.assertIsNone(F(words(c), MIC, 1.0, 0.4), c)

    def test_the_interviewer_is_never_dropped(self):
        self.assertIsNone(F(words(0.2), CALL, 1.0, 0.4))

    def test_three_words_or_more_are_left_to_the_other_rules(self):
        self.assertIsNone(F(words(0.2, 0.2, 0.2), MIC, 1.0, 0.8))

    def test_words_without_a_confidence_are_kept(self):
        self.assertIsNone(F([{"word": "two"}], MIC, 1.0, 0.4))
        self.assertIsNone(F([], MIC, 1.0, 0.4))

    def test_turned_off_with_zero(self):
        os.environ["REPLYSIS_LONE_WORD_CONF"] = "0"
        try:
            self.assertIsNone(F(words(0.1), MIC, 1.0, 0.4))
        finally:
            os.environ.pop("REPLYSIS_LONE_WORD_CONF", None)


if __name__ == "__main__":
    unittest.main()
