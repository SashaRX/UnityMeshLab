"""Parser and confusion-matrix regression fixtures; these are not Unity measurements."""
import contextlib
import copy
import csv
import io
import json
from pathlib import Path
import tempfile
import unittest

import metric_experiment as experiment
import synthetic_reference


def fixture(truth=(0, 0, 2, 2, 1, 3, 4), original=(0, 1, 1, 1, 1, 1, 0),
            facing=(0, 1, 1, 0, 1, 1, 0), remainder=(0, 0, 1, 0, 0, 1, 0),
            model="cabinet.fbx", sample_kind="transfer", profile="kept", scenario="baseline", **metadata):
    """Known counterexample: facing misses one positive; remainder avoids one FP."""
    count = len(truth)
    counts = [truth.count(t) for t in range(5)]
    legacy = list(original)
    checks = []
    flags = [legacy, original, facing, remainder]
    names = ["lod0-match"] + [experiment.METRICS[c][0] for c in ("O", "F", "R")]
    for name, mask in zip(names, flags):
        checks.append(dict(check=name, existing=name == "lod0-match", available=True, raised=sum(mask),
                           onWrongRegion=sum(p and t == 2 for p, t in zip(mask, truth)),
                           onShifted=sum(p and t == 1 for p, t in zip(mask, truth)),
                           onAligned=sum(p and t == 0 for p, t in zip(mask, truth))))
    row = dict(schema=2, status="measured", model=model, group="cabinet", profile=profile, level="cabinet LOD1",
               scenario=scenario, sampleKind=sample_kind, injection="none" if sample_kind != "injected" else "offset-2-texel",
               geometry="parser-fixture", atlasSide=512, faces=count, measured=sum(counts[:3]), aligned=counts[0],
               shifted=counts[1], wrongRegion=counts[2], splitReference=counts[3], foldedReference=counts[4], notFinite=0,
               worstTexels=2.0, rmsTexels=1.0, autoTunePerfect=False, autoTuneAvailable=True,
               wrongCaughtByAny=checks[0]["onWrongRegion"], wrongMissedByAll=counts[2] - checks[0]["onWrongRegion"],
               shiftedMissedByAll=counts[1] - checks[0]["onShifted"], alignedRaisedByAny=checks[0]["onAligned"],
               faceTexels=[.1 if t == 0 else .5 if t == 1 else 2 if t == 2 else 0 for t in truth],
               faceProjectionTexels=[2 if v else 0 for v in original], faceGapTexels=[0] * count,
               faceFacingTexels=[2 if v else 0 for v in facing], faceFacingGapTexels=[0] * count,
               faceSlideTexels=[2 if f and not r else 0 for f, r in zip(facing, remainder)],
               faceRemainderTexels=[2 if v else 0 for v in remainder], faceTruth=list(truth), checks=checks,
               faceChecks=[sum((1 << k) if mask[f] else 0 for k, mask in enumerate(flags)) for f in range(count)])
    row.update(metadata)
    return row


def capture(*rows):
    return list(rows) + [dict(schema=2, status="complete", fileCount=len({r["model"] for r in rows}),
                             caseCount=sum(r["status"] == "measured" for r in rows), errorCount=0)]


def provenance(**overrides):
    """Declared test metadata, not proof of an actual Unity process or private model."""
    return dict(modelHash="a" * 64, sourceMeshHash="b" * 64, caseHash="c" * 64, referenceHash="d" * 64,
                unityVersion="6000.2.6f2", packageHead="f" * 40, sourceAtlasMode="prepared-packed-atlas",
                requestedResolution=512) | overrides


def manual_fixture(**overrides):
    settings = provenance(targetMeshHash="e" * 64, sourceAtlasMode="frozen-authored-512",
                          truthSource="reviewed-manual") | overrides
    return fixture(profile="manual", **settings)


class MetricExperimentTests(unittest.TestCase):
    def test_fixed_candidates_and_exact_matrices(self):
        report, _ = experiment.analyze(capture(fixture()))
        matrices = report["sampleKinds"]["transfer"]["matrices"]
        for name, expected in (("O", (2, 1, 0, 1)), ("F", (1, 1, 1, 1)), ("R", (1, 0, 1, 2)),
                               ("O|R", (2, 1, 0, 1)), ("O&R", (1, 0, 1, 2)), ("majority", (1, 1, 1, 1))):
            self.assertEqual(tuple(matrices[name][key] for key in ("tp", "fp", "fn", "tn")), expected, name)
        self.assertEqual(matrices["F"], matrices["F|R"])
        self.assertEqual(matrices["R"], matrices["F&R"])
        redundancy = report["redundancy"]
        self.assertEqual(redundancy["facesChecked"], 7)
        self.assertTrue(redundancy["remainderIsSubsetOfFacing"] and redundancy["facingOrRemainderEqualsFacing"]
                        and redundancy["facingAndRemainderEqualsRemainder"])
        self.assertFalse(report["thresholdFitting"])
        self.assertFalse(report["neuralNetworkUsed"])

    def test_shifted_and_unusable_reference_are_never_negative(self):
        report, _ = experiment.analyze(capture(fixture()))
        cohort = report["sampleKinds"]["transfer"]
        self.assertEqual((cohort["faces"], cohort["shifted"], cohort["noReference"]), (7, 1, 2))
        original = cohort["matrices"]["O"]
        self.assertEqual(sum(original[key] for key in ("tp", "fp", "fn", "tn")), 4)
        self.assertEqual((original["shiftedRaised"], original["noReferenceRaised"]), (1, 1))

    def test_reference_and_injected_controls_do_not_change_transfer_results(self):
        report, _ = experiment.analyze(capture(fixture(), fixture(sample_kind="reference"), fixture(sample_kind="injected")))
        self.assertEqual(report["sampleKinds"]["transfer"]["cases"], 1)
        self.assertEqual(report["sampleKinds"]["reference"]["cases"], 1)
        self.assertEqual(report["sampleKinds"]["injected"]["cases"], 1)
        self.assertEqual(report["redundancy"]["facesChecked"], 21)
        self.assertEqual(report["legacySummary"]["proposedStopRule"]["cases"], 1)

    def test_controls_cannot_change_frozen_input_or_reference_hash(self):
        original = fixture(caseHash="a" * 64, referenceHash="b" * 64)
        control = fixture(sample_kind="reference", caseHash="a" * 64, referenceHash="b" * 64)
        experiment.analyze(capture(original, control))
        for key in ("caseHash", "referenceHash"):
            bad = copy.deepcopy(control)
            bad[key] = "c" * 64
            with self.assertRaisesRegex(ValueError, "frozen case inputs"):
                experiment.analyze(capture(original, bad))

    def test_predictions_cannot_read_oracle_truth(self):
        first = fixture()
        second = fixture(truth=(2, 2, 0, 0, 1, 3, 4))
        a, av = experiment.analyze(capture(first))
        b, bv = experiment.analyze(capture(second))
        self.assertEqual(av[0][1], bv[0][1])
        self.assertNotEqual(a["sampleKinds"]["transfer"]["matrices"]["O"], b["sampleKinds"]["transfer"]["matrices"]["O"])

    def test_boolean_ambiguity_is_an_in_sample_limit(self):
        a = fixture(truth=(0, 2), original=(1, 1), facing=(1, 1), remainder=(0, 0))
        report, _ = experiment.analyze(capture(a))
        patterns = report["sampleKinds"]["transfer"]["patterns"]
        self.assertEqual(patterns["ambiguousPatterns"], ["110"])
        self.assertEqual(patterns["minimumPossibleErrorsUsingOnlyTheseBooleans"], 1)
        self.assertIn("in-sample", patterns["interpretation"])

    def test_zero_denominators_are_na(self):
        value = fixture(truth=(1, 3), original=(1, 0), facing=(1, 0), remainder=(0, 0))
        report, _ = experiment.analyze(capture(value))
        metrics = report["sampleKinds"]["transfer"]["matrices"]["O"]
        self.assertIsNone(metrics["sensitivity"])
        self.assertIsNone(metrics["falsePositiveRate"])
        self.assertIn("n/a", experiment.render(report))

    def test_missing_metric_fails_instead_of_silently_becoming_negative(self):
        value = fixture()
        value["checks"][-1]["check"] = "unexpected:metric"
        with self.assertRaisesRegex(ValueError, "missing or unavailable"):
            experiment.analyze(capture(value))
        value = fixture()
        del value["faceRemainderTexels"]
        with self.assertRaisesRegex(ValueError, "one value per face"):
            experiment.analyze(capture(value))

    def test_unavailable_legacy_check_does_not_create_negative_observations(self):
        value = fixture()
        value["checks"][0].update(available=False, raised=0, onWrongRegion=0, onShifted=0, onAligned=0)
        value["faceChecks"] = [bits & ~1 for bits in value["faceChecks"]]
        value.update(wrongCaughtByAny=0, wrongMissedByAll=2, shiftedMissedByAll=1, alignedRaisedByAny=0)
        report, _ = experiment.analyze(capture(value))
        legacy = report["sampleKinds"]["transfer"]["matrices"]["legacy-lod0-match"]
        self.assertEqual((legacy["availableCases"], legacy["unavailableCases"], legacy["tn"]), (0, 1, 0))
        self.assertIsNone(legacy["falsePositiveRate"])

    def test_tally_and_bit_mutations_fail(self):
        for mutation in ("tally", "bit", "union", "unknown-bit", "truth-count"):
            with self.subTest(mutation=mutation):
                value = fixture()
                if mutation == "tally":
                    value["checks"][1]["raised"] += 1
                elif mutation == "bit":
                    value["faceChecks"][0] ^= 2
                elif mutation == "union":
                    value["alignedRaisedByAny"] = 0
                elif mutation == "unknown-bit":
                    value["faceChecks"][0] = 1 << 5
                else:
                    value["aligned"] -= 1
                with self.assertRaises(ValueError):
                    experiment.analyze(capture(value))

    def test_invalid_arrays_and_truth_values_fail(self):
        for mutation in ("short", "nan", "negative", "infinity", "truth", "bool-distance"):
            with self.subTest(mutation=mutation):
                value = fixture()
                if mutation == "short":
                    value["faceFacingTexels"].pop()
                elif mutation == "truth":
                    value["faceTruth"][0] = 5
                else:
                    value["faceFacingTexels"][0] = {"nan": float("nan"), "negative": -1, "infinity": float("inf"), "bool-distance": True}[mutation]
                with self.assertRaises(ValueError):
                    experiment.analyze(capture(value))

    def test_truth_cannot_disagree_with_reference_error(self):
        value = fixture()
        value["faceTexels"][0] = 10
        with self.assertRaisesRegex(ValueError, "faceTruth disagrees"):
            experiment.analyze(capture(value))

    def test_sentinel_has_explicit_no_surface_alarm(self):
        value = fixture(truth=(2,), original=(1,), facing=(1,), remainder=(1,))
        for name in ("faceTexels", "faceProjectionTexels", "faceFacingTexels", "faceRemainderTexels"):
            value[name] = [experiment.NOT_FINITE]
        value["notFinite"] = 1
        report, _ = experiment.analyze(capture(value))
        self.assertEqual(report["sampleKinds"]["transfer"]["matrices"]["R"]["tp"], 1)

    def test_empty_unset_injection_array_is_only_valid_for_transfer(self):
        value = fixture(faceInjected=[], injectedFaces=0)
        _, validated = experiment.analyze(capture(value))
        self.assertIsNone(validated[0][0]["faceInjected"])
        value["sampleKind"] = "injected"
        with self.assertRaisesRegex(ValueError, "faceInjected"):
            experiment.analyze(capture(value))

    def test_boundary_roundtrip_is_allowed_but_material_distance_error_is_not(self):
        value = fixture(truth=(2,), original=(1,), facing=(1,), remainder=(1,))
        value["faceProjectionTexels"] = [1]
        report, _ = experiment.analyze(capture(value))
        self.assertEqual(report["scalarBoundaryRoundtrips"], 1)
        value["faceProjectionTexels"] = [.99]
        with self.assertRaisesRegex(ValueError, "distance/gap"):
            experiment.analyze(capture(value))

    def test_remainder_subset_violation_fails(self):
        value = fixture(truth=(2,), original=(1,), facing=(0,), remainder=(1,))
        with self.assertRaisesRegex(ValueError, "Remainder exceeds"):
            experiment.analyze(capture(value))

    def test_interrupted_duplicate_or_terminal_mismatch_fails(self):
        rows = capture(fixture())
        for bad in (rows[:-1], rows + rows[-1:], capture(fixture(), fixture()), rows[-1:] + rows[:-1]):
            with self.assertRaises(ValueError):
                experiment.analyze(bad)
        rows[-1]["caseCount"] = 3
        with self.assertRaises(ValueError):
            experiment.analyze(rows)

    def test_manual_lods_stay_separate_and_need_reviewed_truth(self):
        manual = manual_fixture()
        report, _ = experiment.analyze(capture(fixture(**provenance()), manual))
        self.assertEqual(report["legacySummary"]["profiles"]["manual"]["cases"], 1)
        self.assertEqual(report["legacySummary"]["reduced"]["cases"], 1)
        self.assertEqual(report["legacySummary"]["proposedStopRule"]["cases"], 1)
        manual["truthSource"] = "nearest-facing-projection"
        with self.assertRaisesRegex(ValueError, "reviewed-manual"):
            experiment.analyze(capture(manual))

    def test_skipped_manual_lods_have_inventory_but_no_matrices(self):
        skipped = dict(schema=2, status="skipped", model="manual.fbx", group="cabinet", level="LOD1", profile="manual",
                       truthSource="unreviewed", error="Independent reference not reviewed")
        report, _ = experiment.analyze(capture(fixture(), skipped))
        self.assertEqual(report["cases"], 1)
        self.assertEqual(len(report["coverage"]["unreviewedOrSkippedManual"]), 1)
        self.assertFalse(report["coverage"]["requiredStrataPresent"])

    def test_required_strata_need_real_hash_and_manual_positive_support_is_visible(self):
        generated = fixture(**provenance(thinPanel=True, scenario="uv0-offset"))
        manual = manual_fixture(truth=(0,), original=(0,), facing=(0,), remainder=(0,))
        report, _ = experiment.analyze(capture(generated, manual))
        self.assertTrue(report["coverage"]["requiredStrataPresent"])
        self.assertFalse(report["coverage"]["realTransferOperatingPointsEvaluable"])
        self.assertFalse(report["coverage"]["generalizationProven"])

    def test_partial_provenance_does_not_count_as_verified_real_corpus(self):
        report, _ = experiment.analyze(capture(fixture(modelHash="a" * 64)))
        self.assertFalse(report["provenanceComplete"])
        self.assertEqual(report["coverage"]["strata"]["realFurniture"]["cases"], 0)

    def test_metadata_free_capture_with_default_csharp_fields_stays_supported(self):
        value = fixture(requestedResolution=0, packageHead="", unityVersion="", modelHash="", sourceAtlasMode="")
        report, _ = experiment.analyze(capture(value))
        self.assertTrue(report["captureComplete"])
        self.assertFalse(report["provenanceComplete"])
        value["truthSource"] = "nearest-facing-projection"
        with self.assertRaisesRegex(ValueError, "vertex-provenance"):
            experiment.analyze(capture(value))

    def test_manual_requires_frozen_hashes_and_matching_atlas(self):
        for key in experiment.HASH_FIELDS:
            value = manual_fixture()
            del value[key]
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "requires frozen"):
                experiment.analyze(capture(value))
        for changed in ({"sourceAtlasMode": "prepared-packed-atlas"}, {"atlasSide": 2048}):
            with self.assertRaisesRegex(ValueError, "frozen-authored-512"):
                experiment.analyze(capture(manual_fixture(**changed)))

    def test_same_model_path_cannot_change_hash_between_scenarios(self):
        first = fixture(**provenance())
        second = fixture(**provenance(scenario="uv0-offset", modelHash="0" * 64))
        with self.assertRaisesRegex(ValueError, "conflicting FBX hashes"):
            experiment.analyze(capture(first, second))

    def test_unity_and_head_cannot_mix_across_appended_captures(self):
        first = fixture(**provenance())
        for field, changed in (("unityVersion", "6000.3.0f1"), ("packageHead", "0" * 40), ("unityVersion", "")):
            second = fixture(model="another.fbx", **provenance(**{field: changed}))
            with self.subTest(field=field, changed=changed), self.assertRaisesRegex(ValueError, "Capture mixes"):
                experiment.analyze(capture(first, second))

    def test_mixed_atlas_scales_get_separate_strata_tables_and_macro_rates(self):
        first = fixture(**provenance())
        second = fixture(model="large-atlas.fbx", **provenance(atlasSide=2048))
        report, _ = experiment.analyze(capture(first, second))
        self.assertIsNone(report["modelMacroRates"])
        self.assertEqual([a["atlasSide"] for a in report["atlasCohorts"]], [512, 2048])
        self.assertEqual({s["atlasSide"] for s in report["strata"]}, {512, 2048})
        self.assertIn("metric atlas side 512", experiment.render(report))
        self.assertIn("metric atlas side 2048", experiment.render(report))

    def test_frozen_and_repacked_atlases_remain_separate_even_at_same_resolution(self):
        report, _ = experiment.analyze(capture(fixture(**provenance()), manual_fixture()))
        self.assertEqual(report["atlasSides"], [512])
        self.assertIsNone(report["modelMacroRates"])
        self.assertEqual({c["sourceAtlasMode"] for c in report["atlasCohorts"]}, {"prepared-packed-atlas", "frozen-authored-512"})
        self.assertTrue(all(c["sampleKinds"]["transfer"]["cases"] == 1 for c in report["atlasCohorts"]))

    def test_macro_rates_do_not_average_cases_or_double_count_hash_aliases(self):
        a = fixture(model="one.fbx", modelHash="a" * 64, truth=(0, 2), original=(1, 1), facing=(1, 1), remainder=(0, 0))
        b = fixture(model="two.fbx", modelHash="b" * 64, truth=(0, 2, 2, 2), original=(0, 0, 0, 0), facing=(0, 0, 0, 0), remainder=(0, 0, 0, 0))
        alias = copy.deepcopy(a)
        alias["model"] = "one-copy.fbx"
        report, _ = experiment.analyze(capture(a, b, alias))
        macro = report["modelMacroRates"]["transfer"]["O"]
        self.assertEqual((macro["modelsWithPositives"], macro["modelsWithNegatives"]), (2, 2))
        self.assertEqual((macro["sensitivity"], macro["falsePositiveRate"]), (.5, .5))
        self.assertEqual(report["sampleKinds"]["transfer"]["matrices"]["O"]["sensitivity"], .4)

    def test_cli_writes_face_rows_strata_and_returns_nonzero_for_invalid_capture(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder) / "capture.jsonl"
            out = Path(folder) / "out"
            source.write_text("\n".join(json.dumps(r) for r in capture(fixture())), encoding="utf-8")
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(experiment.main([str(source), "--out", str(out)]), 0)
                self.assertEqual(experiment.main([str(source), "--out", str(out), "--require-real-coverage"]), 3)
            saved = json.loads((out / "metric_experiment.json").read_text(encoding="utf-8"))
            self.assertTrue(saved["captureComplete"])
            with (out / "faces.csv").open(encoding="utf-8", newline="") as stream:
                faces = list(csv.DictReader(stream))
            self.assertEqual(len(faces), 7)
            self.assertEqual(faces[0]["truth"], "aligned")
            self.assertEqual(faces[0]["O"], "False")
            self.assertEqual(faces[4]["labelled"], "False")
            source.write_text("{}", encoding="utf-8")
            with contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(experiment.main([str(source), "--out", str(out)]), 2)


if __name__ == "__main__":
    unittest.main()
