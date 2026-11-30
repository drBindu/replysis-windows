"""Unclear speech near the microphone is dropped; the interviewer's computer audio never is (owner, 2026-11-29: Telugu to a
friend mid-interview showed up as English words)."""
import ast
import os
from pathlib import Path
import unittest

source = Path(__file__).resolve().parents[2] / "speechmatics_engine.py"
tree = ast.parse(source.read_text(encoding="utf-8-sig"))
wanted = {"_turn_confidence", "_room_conf_floor", "_drop_room_speech", "_trim_unclear_lead"}
constants = {"ROOM_CONF_DURING_INTERVIEW", "ROOM_CONF_PRACTISING_ALONE", "INTERVIEW_RECENT_S", "LEAD_TRIM_CONF", "LEAD_TRIM_REST_CONF"}
scope = {"os": os}
exec(compile(ast.Module(body=[n for n in tree.body
                             if (isinstance(n, ast.FunctionDef) and n.name in wanted)
                             or (isinstance(n, ast.Assign) and any(getattr(t, "id", "") in constants for t in n.targets))],
                        type_ignores=[]), str(source), "exec"), scope)
conf_of, drop = scope["_turn_confidence"], scope["_drop_room_speech"]


def msg(*confs):
    return {"words": [{"word": f"w{i}", "confidence": c} for i, c in enumerate(confs)]}


class UnclearRoomSpeech(unittest.TestCase):
    def setUp(self):
        os.environ.pop("REPLYSIS_ROOM_CONF", None)

    def test_confidence_is_the_average_of_the_words(self):
        c, n = conf_of(msg(0.9, 0.7, 0.8))
        self.assertAlmostEqual(c, 0.8)
        self.assertEqual(n, 3)
        self.assertEqual(conf_of({"transcript": "no words"}), (None, 0))

    def test_unclear_microphone_speech_is_dropped(self):
        self.assertTrue(drop("candidate", 0.35, 6, final=True))
        self.assertTrue(drop("candidate", 0.35, 6, final=False))

    def test_the_interviewer_is_never_dropped(self):
        self.assertFalse(drop("interviewer", 0.2, 10, final=True))
        self.assertFalse(drop("unknown", 0.2, 10, final=True))

    def test_clear_microphone_speech_stays(self):
        self.assertFalse(drop("candidate", 0.9, 6, final=True))

    def test_a_few_early_words_are_not_judged_yet(self):
        self.assertFalse(drop("candidate", 0.3, 3, final=False))
        self.assertFalse(drop("candidate", 0.3, 1, final=True))

    def test_practising_alone_only_the_hardly_heard_goes(self):
        # Alone, the microphone is the question: a real question in a strong accent (0.55) still gets through.
        self.assertFalse(drop("candidate", 0.55, 6, final=True, interviewer_recent=False))
        self.assertTrue(drop("candidate", 0.30, 6, final=True, interviewer_recent=False))
        # During an interview the same 0.55 is clutter on screen, never a question.
        self.assertTrue(drop("candidate", 0.55, 6, final=True, interviewer_recent=True))

    def test_room_speech_in_front_of_the_question_is_trimmed(self):
        trim = scope["_trim_unclear_lead"]
        text = "From Cerro Lindo, patchabo What is the difference between a process and a thread?"
        confs = [0.5, 0.4, 0.55, 0.45] + [0.99] * 10
        words = [{"word": t, "confidence": c} for t, c in zip(text.split(), confs)]
        self.assertEqual(trim(text, words), ("What is the difference between a process and a thread?", 4))

    def test_a_clear_question_is_left_alone(self):
        trim = scope["_trim_unclear_lead"]
        text = "What is the difference between a process and a thread?"
        words = [{"word": t, "confidence": 0.98} for t in text.split()]
        self.assertEqual(trim(text, words), (text, 0))
        # One unsure first word (a name, a mumble) is not enough to cut anything.
        words[0]["confidence"] = 0.3
        self.assertEqual(trim(text, words), (text, 0))

    def test_an_unclear_whole_turn_is_not_trimmed_to_nothing(self):
        trim = scope["_trim_unclear_lead"]
        text = "one two three four five"
        words = [{"word": t, "confidence": 0.4} for t in text.split()]
        self.assertEqual(trim(text, words), (text, 0))

    def test_it_can_be_turned_off(self):
        os.environ["REPLYSIS_ROOM_CONF"] = "0"
        self.assertFalse(drop("candidate", 0.1, 8, final=True))

    def test_no_confidence_means_no_judgement(self):
        self.assertFalse(drop("candidate", None, 8, final=True))


if __name__ == "__main__":
    unittest.main()
