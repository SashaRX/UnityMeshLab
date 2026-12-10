import contextlib
import io
import json
from pathlib import Path
import tempfile
import unittest

from synthetic_reference import main, render, summarize


def check(name, raised=0, wrong=0, shifted=0, aligned=0, existing=True):
    return dict(check=name, existing=existing, raised=raised, onWrongRegion=wrong, onShifted=shifted, onAligned=aligned)


def row(profile="kept", model="chair", group="chair", aligned=90, shifted=6, wrong=4, caught=3, raised_aligned=9,
        perfect=False, checks=None):
    """One measured case; by default 100 faces, four of them in the wrong region and one of those missed."""
    faces = aligned + shifted + wrong
    return dict(schema=1, status="measured", model=model, group=group, profile=profile, level=group + " at 1 %", error="",
                atlasSide=2048, faces=faces, measured=faces, aligned=aligned, shifted=shifted, wrongRegion=wrong,
                splitReference=0, foldedReference=0, notFinite=0, worstTexels=3.5 if wrong else .1, rmsTexels=.2,
                wrongCaughtByAny=caught, wrongMissedByAll=wrong - caught, shiftedMissedByAll=shifted, alignedRaisedByAny=raised_aligned,
                autoTunePerfect=perfect,
                checks=checks if checks is not None else [check("validator", 12, caught, 0, raised_aligned),
                                                          check("candidate:lod0-match-1-texel", 4, 4, 0, 0, existing=False)])


def capture(rows, errors=0):
    return rows + [dict(schema=1, status="complete", fileCount=1, caseCount=len(rows), errorCount=errors)]


class SyntheticReferenceTests(unittest.TestCase):
    def test_faces_and_checks_are_summed_over_the_cases_of_a_profile(self):
        summary = summarize(capture([row(), row(model="table", group="table"), row("moved"), row("lod0", wrong=0, caught=0, shifted=0)]))
        self.assertTrue(summary["complete"])
        kept = summary["profiles"]["kept"]
        self.assertEqual((kept["cases"], kept["faces"], kept["wrongRegion"], kept["wrongMissedByAll"]), (2, 200, 8, 2))
        self.assertEqual(kept["checks"]["validator"]["onWrongRegion"], 6)
        self.assertAlmostEqual(kept["checks"]["validator"]["wrongCaughtShare"], .75)
        self.assertAlmostEqual(kept["checks"]["validator"]["alignedRaisedShare"], .1)
        self.assertEqual((summary["models"], summary["sources"]), (2, 2))

    def test_the_stop_rule_reads_reduced_levels_only_and_decides_nothing(self):
        """LOD0 onto itself is the control: its faces are not part of the missed share."""
        summary = summarize(capture([row("lod0", wrong=10, caught=0), row(), row("moved", wrong=4, caught=4)]))
        self.assertEqual(summary["reduced"]["wrongRegion"], 8)
        rule = summary["proposedStopRule"]
        self.assertAlmostEqual(rule["wrongMissedShare"], 1 / 8)
        self.assertFalse(rule["decided"])
        self.assertIn("at or above", rule["reading"])
        self.assertIn("below", summarize(capture([row(wrong=20, caught=19, aligned=74)]))["proposedStopRule"]["reading"])

    def test_a_capture_without_wrong_faces_answers_nothing(self):
        """Zero missed of zero wrong must not read as the checks catching everything."""
        summary = summarize(capture([row(wrong=0, caught=0)]))
        self.assertIsNone(summary["reduced"]["wrongMissedShare"])
        self.assertIsNone(summary["reduced"]["checks"]["validator"]["wrongCaughtShare"])
        self.assertIn("says nothing", summary["proposedStopRule"]["reading"])
        self.assertIn("n/a", render(summary))

    def test_wrong_faces_in_cases_the_score_calls_perfect_are_counted(self):
        summary = summarize(capture([row(perfect=True), row(perfect=False)]))
        self.assertEqual(summary["reduced"]["wrongFacesInAutoTunePerfectCases"], 4)
        self.assertEqual(summary["reduced"]["casesNotAutoTunePerfect"], 1)

    def test_an_interrupted_or_failed_capture_is_not_complete(self):
        rows = capture([row(), row()])
        self.assertFalse(summarize(rows[:-1])["complete"])
        self.assertFalse(summarize(rows[:1] + rows[-1:])["complete"])
        failed = [row(), dict(schema=1, status="error", model="chair", group="chair", level="chair at 2 %", error="boom\nstack")]
        summary = summarize(failed + [dict(schema=1, status="complete", fileCount=1, caseCount=2, errorCount=1)])
        self.assertFalse(summary["complete"])
        self.assertEqual(summary["errors"][0]["error"], ["boom"])
        self.assertFalse(summarize(capture([row("other")]))["complete"])

    def test_left_out_levels_and_files_are_counted_not_measured(self):
        rows = [row(), dict(schema=1, status="skipped", model="chair", group="chair", level="chair at 2 %: no lighter than the level before"),
                dict(schema=1, status="excluded", model="lamp", error="No LOD0 in this FBX")]
        summary = summarize(rows + [dict(schema=1, status="complete", fileCount=2, caseCount=1, errorCount=0)])
        self.assertTrue(summary["complete"])
        self.assertEqual((summary["skippedLevels"], summary["excluded"], summary["measuredRows"]), (1, 1, 1))

    def test_the_report_is_written_and_names_no_model(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder) / "capture.jsonl"
            source.write_text("\n".join(json.dumps(r) for r in capture([row(model="secret-sofa", group="secret-sofa")])), encoding="utf-8")
            with contextlib.redirect_stdout(io.StringIO()) as printed:
                main([str(source), "--out", str(Path(folder) / "out")])
            text = (Path(folder) / "out" / "synthetic_reference.md").read_text(encoding="utf-8")
            self.assertEqual(text + "\n", printed.getvalue())
            self.assertNotIn("secret-sofa", text)
            self.assertIn("| validator | yes | 12 | 3 (75.0 %) |", text)
            self.assertIn("| candidate:lod0-match-1-texel | no |", text)
            self.assertIn("Proposed, not decided", text)
            saved = json.loads((Path(folder) / "out" / "synthetic_reference.json").read_text(encoding="utf-8"))
            self.assertEqual(saved["reduced"]["wrongMissedByAll"], 1)


if __name__ == "__main__":
    unittest.main()
