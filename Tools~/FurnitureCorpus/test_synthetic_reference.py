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
                checks=checks if checks is not None else [check("validator", caught + raised_aligned, caught, 0, raised_aligned),
                                                          check("candidate:lod0-match-1-texel", wrong, wrong, 0, 0, existing=False)])


def capture(rows, errors=0):
    """The rows with the terminal row a whole run writes after them."""
    return rows + [dict(schema=1, status="complete", fileCount=len({r["model"] for r in rows}), caseCount=len(rows), errorCount=errors)]


def sample(kind="transfer", scenario="baseline", injection="none", geometry="unspecified", **kwargs):
    return row(**kwargs) | dict(schema=2, sampleKind=kind, scenario=scenario, injection=injection, geometry=geometry)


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
        self.assertEqual(summary["errors"][0]["error"], "boom")
        odd = [row(), dict(schema=1, status="later", model="chair")]
        summary = summarize(odd + [dict(schema=1, status="complete", fileCount=1, caseCount=1, errorCount=0)])
        self.assertFalse(summary["complete"], "a status the summary does not know was never counted")
        self.assertEqual(summary["unknownStatuses"], ["later"])
        self.assertFalse(summarize(capture([row("other")]))["complete"])

    def test_a_capture_that_lost_a_file_or_measured_nothing_is_not_complete(self):
        """The terminal row's file count is checked against the files the rows name."""
        excluded = dict(schema=1, status="excluded", model="lamp", error="No LOD0 in this FBX")
        end = dict(schema=1, status="complete", fileCount=2, caseCount=1, errorCount=0)
        self.assertTrue(summarize([row(), excluded, end])["complete"])
        lost = summarize([row(), end])
        self.assertFalse(lost["complete"])
        self.assertEqual((lost["files"], lost["filesSeen"]), (2, 1))
        nothing = summarize([excluded, dict(schema=1, status="complete", fileCount=1, caseCount=0, errorCount=0)])
        self.assertFalse(nothing["complete"])
        self.assertIn("Capture complete: NO", render(nothing))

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

    def test_matrix_is_weighted_by_faces_not_by_cases(self):
        rows = [sample(wrong=1, caught=1, aligned=9, raised_aligned=0, shifted=2),
                sample(wrong=99, caught=0, aligned=1, raised_aligned=1, shifted=0)]
        summary = summarize(capture(rows))
        matrix = summary["strata"][0]["totals"]["checks"]["validator"]
        self.assertEqual((matrix["tp"], matrix["fn"], matrix["fp"], matrix["tn"]), (1, 99, 1, 9))
        self.assertAlmostEqual(matrix["sensitivity"], .01)
        self.assertAlmostEqual(matrix["falsePositiveRate"], .1)
        self.assertEqual(matrix["availableShifted"], 2)

    def test_reference_and_injected_rows_never_change_transfer_rates_or_stop_rule(self):
        baseline = sample(wrong=4, caught=3)
        transformed = sample(scenario="uv0-offset", wrong=20, caught=0)
        control = sample(kind="reference", wrong=0, caught=0)
        injected = sample(kind="injected", injection="offset-2-texel", wrong=100, caught=100)
        summary = summarize(capture([baseline, transformed, control, injected]))
        self.assertEqual(summary["profiles"]["kept"]["cases"], 2)
        self.assertEqual(summary["reduced"]["wrongRegion"], 24)
        self.assertEqual(summary["sampleKinds"]["reference"]["cases"], 1)
        self.assertEqual(summary["sampleKinds"]["injected"]["wrongRegion"], 100)
        self.assertEqual(summary["baselineReduced"]["wrongRegion"], 4)
        self.assertEqual(summary["proposedStopRule"]["wrongMissedShare"], .25)
        self.assertEqual(summary["proposedStopRule"]["cases"], 1)

    def test_each_profile_scenario_kind_and_injection_has_its_own_stratum(self):
        rows = [sample(), sample(profile="moved"), sample(scenario="uv0-mirror"), sample(kind="reference"),
                sample(kind="injected", injection="shift"), sample(kind="injected", injection="collapse")]
        summary = summarize(capture(rows))
        expected = {(r["profile"], r["scenario"], r["sampleKind"], r["injection"]) for r in rows}
        actual = {(s["profile"], s["scenario"], s["sampleKind"], s["injection"]) for s in summary["strata"]}
        self.assertEqual(actual, expected)
        self.assertTrue(all(s["totals"]["cases"] == 1 for s in summary["strata"]))

    def test_geometry_families_remain_separate_without_exposing_model_names(self):
        rows = [sample(kind="reference", geometry="sheet", model="private-model-one", wrong=0, caught=0, raised_aligned=0),
                sample(kind="reference", geometry="thin-strip", model="private-model-two", wrong=0, caught=0, raised_aligned=2),
                sample(kind="reference", geometry="mirrored-reference", model="private-model-three", wrong=0, caught=0, raised_aligned=90),
                sample(geometry="custom-geometry", wrong=4, caught=3)]
        summary = summarize(capture(rows))
        families = {stratum["geometry"]: stratum["totals"] for stratum in summary["strata"]}
        self.assertEqual(set(families), {"sheet", "thin-strip", "mirrored-reference", "custom-geometry"})
        self.assertEqual([families[name]["anyExisting"]["fp"] for name in ("sheet", "thin-strip", "mirrored-reference")], [0, 2, 90])
        self.assertEqual(summary["proposedStopRule"]["wrongMissedShare"], .25)
        report = render(summary)
        self.assertIn("### thin-strip / kept / baseline / reference / none", report)
        self.assertNotIn("private-model", report)

    def test_unavailable_or_missing_checks_do_not_add_negative_observations(self):
        available = sample(wrong=2, caught=1, aligned=4, raised_aligned=1,
                           checks=[check("shell-status", 2, 1, 0, 1)])
        unavailable = sample(kind="reference", wrong=8, caught=0, aligned=16, raised_aligned=0,
                             checks=[check("shell-status") | dict(available=False)])
        missing = sample(wrong=20, caught=0, aligned=40, raised_aligned=0, checks=[])
        # Deliberately pool kinds here to check the helper's coverage arithmetic independently.
        from synthetic_reference import totals
        tally = totals([available, unavailable, missing])["checks"]["shell-status"]
        self.assertEqual((tally["availableCases"], tally["unavailableCases"]), (1, 2))
        self.assertEqual((tally["availableWrongRegion"], tally["availableAligned"]), (2, 4))
        self.assertEqual((tally["tp"], tally["fn"], tally["fp"], tally["tn"]), (1, 1, 1, 3))
        self.assertEqual(tally["sensitivity"], .5)
        self.assertEqual(tally["falsePositiveRate"], .25)

    def test_unavailable_diagnostics_and_zero_denominators_are_na(self):
        control = sample(kind="reference", wrong=0, caught=0, aligned=0, raised_aligned=0, shifted=3,
                         checks=[check("shell-status") | dict(available=False)])
        control["autoTuneAvailable"] = False
        summary = summarize(capture([control]))
        total = summary["strata"][0]["totals"]
        tally = total["checks"]["shell-status"]
        self.assertIsNone(tally["sensitivity"])
        self.assertIsNone(tally["falsePositiveRate"])
        self.assertIsNone(total["anyExisting"]["sensitivity"])
        self.assertEqual((total["autoTuneAvailableCases"], total["autoTuneUnavailableCases"]), (0, 1))
        self.assertEqual(total["casesNotAutoTunePerfect"], 0)
        self.assertIn("| shell-status | yes | 0/1 | 0 | 0 | 0 | 0 | n/a | n/a |", render(summary))

    def test_candidate_checks_and_reference_exclusions_do_not_inflate_any_existing(self):
        value = sample(wrong=4, caught=0, aligned=8, raised_aligned=0, shifted=2,
                       checks=[check("candidate:only", raised=12, wrong=4, aligned=8, existing=False)])
        value.update(splitReference=3, foldedReference=5, faces=22)
        summary = summarize(capture([value]))
        total = summary["strata"][0]["totals"]
        self.assertEqual(total["anyExisting"], dict(tp=0, fn=4, fp=0, tn=8, sensitivity=0, falsePositiveRate=0))
        candidate = total["checks"]["candidate:only"]
        self.assertEqual((candidate["tp"], candidate["fp"]), (4, 8))
        self.assertEqual(total["measured"], 14)
        self.assertIn("split reference 3; folded reference 5", render(summary))

    def test_legacy_capture_defaults_are_explicit_and_preserve_existing_counts(self):
        summary = summarize(capture([row()]))
        stratum = summary["strata"][0]
        self.assertEqual((stratum["profile"], stratum["scenario"], stratum["sampleKind"], stratum["injection"]),
                         ("kept", "baseline", "transfer", "none"))
        self.assertEqual(stratum["geometry"], "unspecified")
        self.assertEqual(stratum["totals"], summary["reduced"])
        self.assertEqual(stratum["totals"]["checks"]["validator"]["availableCases"], 1)
        self.assertEqual(stratum["totals"]["autoTuneAvailableCases"], 1)

    def test_unknown_sample_kind_cannot_be_reported_as_a_complete_transfer(self):
        summary = summarize(capture([sample(kind="typo")]))
        self.assertFalse(summary["complete"])
        self.assertEqual(summary["unknownSampleKinds"], ["typo"])
        self.assertEqual(summary["reduced"]["cases"], 0)

    def test_duplicate_or_inconsistent_check_metadata_is_rejected(self):
        from synthetic_reference import totals
        with self.assertRaisesRegex(ValueError, "Duplicate check"):
            totals([row(checks=[check("validator"), check("validator")])])
        with self.assertRaisesRegex(ValueError, "cannot change"):
            totals([row(checks=[check("validator")]), row(checks=[check("validator", existing=False)])])
        with self.assertRaisesRegex(ValueError, "denominators"):
            totals([row(wrong=1, caught=1, checks=[check("validator", wrong=2)])])


if __name__ == "__main__":
    unittest.main()
