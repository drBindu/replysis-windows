"""Who spoke a turn: the computer's sound means the interviewer, the microphone alone means the candidate.

Found in the smoke test of the 1.0.55 build (2026-12-02): someone speaking about a second after the interviewer's question
was sometimes labelled the interviewer, so Auto took their words as the rest of the question and redid the answer with
them in it. A Flux turn's audio window starts where the previous turn's ended, and the engine looks 0.3 s before the
window's start; that look back reached into the end of the interviewer's question. With two 100 ms chunks of it there,
the person after the question became the interviewer.

Runs the engine's own functions, extracted unchanged from speechmatics_engine.py. No network, no audio."""
import ast
import unittest
from pathlib import Path

SOURCE = Path(__file__).resolve().parents[2] / "speechmatics_engine.py"
TREE = ast.parse(SOURCE.read_text(encoding="utf-8"))
FUNCS = {"_new_turnmap", "_turn_source", "_note_turn_end"}
CONSTS = {"_SPEECH_LEVEL"}


def engine_scope():
    scope = {}
    for node in TREE.body:
        if isinstance(node, ast.Assign) and any(isinstance(t, ast.Name) and t.id in CONSTS for t in node.targets):
            exec(compile(ast.Module(body=[node], type_ignores=[]), str(SOURCE), "exec"), scope)
    for node in TREE.body:
        if isinstance(node, ast.FunctionDef) and node.name in FUNCS:
            exec(compile(ast.Module(body=[node], type_ignores=[]), str(SOURCE), "exec"), scope)
    return scope


E = engine_scope()
LOUD, QUIET = 3000, 0


def stream(*spans):
    """100 ms chunks from 40.0 s to 50.0 s; each span is (from_s, to_s, mic_level, computer_level)."""
    tm = E["_new_turnmap"]()
    for i in range(400, 500):
        t = round(i / 10, 1)
        mic = sys_ = QUIET
        for a, b, m, c in spans:
            if a <= t <= b:
                mic, sys_ = max(mic, m), max(sys_, c)
        tm["t"].append(t)
        tm["lv"].append((mic, sys_))
    return tm


# The real case, in the engine's own stream seconds: the interviewer's question on the computer up to 44.9 s, its turn
# window 42.32 to 45.12; the room voice on the microphone only from 46.3 s, its turn window 45.12 to 49.20.
QUESTION = (43.7, 44.9, LOUD, LOUD)       # the interviewer is heard on the computer (and through the mic, no headphones)
ROOM = (46.3, 48.3, LOUD, QUIET)


class TurnSource(unittest.TestCase):
    def test_the_interviewer_is_the_interviewer(self):
        tm = stream(QUESTION)
        self.assertEqual(E["_turn_source"](tm, 42.32, 45.12, 3), "interviewer")

    def test_the_microphone_alone_is_the_candidate(self):
        tm = stream(ROOM)
        self.assertEqual(E["_turn_source"](tm, 45.12, 49.20, 6), "candidate")

    def test_speech_just_after_the_question_is_not_the_interviewer(self):
        tm = stream(QUESTION, ROOM)
        E["_note_turn_end"](tm, 45.12)          # the question's turn ended there
        # Two chunks of the question (44.8, 44.9) fall in the 0.3 s look back before 45.12.
        self.assertEqual(E["_turn_source"](tm, 45.12, 49.20, 6), "candidate")

    def test_the_question_itself_is_still_judged_on_its_own_window(self):
        tm = stream(QUESTION, ROOM)
        E["_note_turn_end"](tm, 45.12)
        self.assertEqual(E["_turn_source"](tm, 42.32, 45.12, 3), "interviewer")

    def test_the_first_turn_still_looks_back(self):
        # No turn before it: computer sound just before the window still counts (the window can start late).
        tm = stream((44.8, 45.0, QUIET, LOUD), (45.2, 46.0, LOUD, QUIET))
        self.assertEqual(E["_turn_source"](tm, 45.12, 46.0, 4), "interviewer")

    def test_the_interviewer_talking_over_the_candidate_is_still_the_interviewer(self):
        tm = stream(QUESTION, ROOM, (47.0, 47.5, QUIET, LOUD))
        E["_note_turn_end"](tm, 45.12)
        self.assertEqual(E["_turn_source"](tm, 45.12, 49.20, 6), "interviewer")

    def test_an_unreadable_end_changes_nothing(self):
        tm = stream(QUESTION, ROOM)
        E["_note_turn_end"](tm, None)
        self.assertEqual(E["_turn_source"](tm, 42.32, 45.12, 3), "interviewer")


if __name__ == "__main__":
    unittest.main()
