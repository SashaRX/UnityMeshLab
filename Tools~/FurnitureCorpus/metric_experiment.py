"""Validate and compare the frozen PR906 metrics on a per-face reference capture.

The prediction inputs are only the captured check masks. Reference errors and truth
are used to score predictions, never to select a rule or its threshold. Original-gap
(O), facing-gap (F), and remainder-gap (R) keep the PR's fixed 1 + 2*gap threshold.
The legacy normalized lod0-match check is reported separately. All Boolean rules
below are fixed in advance; this script does not fit, rank, or deploy a detector.

Usage: python metric_experiment.py corpus.jsonl --out results
Exit 0: validated capture; 2: malformed/incomplete capture; 3: optional real-corpus
coverage requirement was not met. A successful capture is not a reliability claim.
"""
import argparse
import collections
import csv
import json
import math
import re
import struct
import sys
from pathlib import Path

import synthetic_reference as reference


NOT_FINITE = 1e9
METRICS = {
    "O": ("candidate:lod0-match-1-texel-gap", "faceProjectionTexels", "faceGapTexels"),
    "F": ("candidate:lod0-match-facing-gap", "faceFacingTexels", "faceFacingGapTexels"),
    "R": ("candidate:lod0-remainder-gap", "faceRemainderTexels", "faceFacingGapTexels"),
}
RULES = ("legacy-lod0-match", "O", "F", "R", "O|F", "O&F", "O|R", "O&R",
         "F|R", "F&R", "O|F|R", "O&F&R", "majority")
DISTANCES = ("faceTexels", "faceProjectionTexels", "faceGapTexels", "faceFacingTexels",
             "faceFacingGapTexels", "faceSlideTexels", "faceRemainderTexels")
TRUTH_NAMES = ("aligned", "shifted", "wrongRegion", "splitReference", "foldedReference")
STRATUM_FIELDS = ("profile", "scenario", "sampleKind", "injection", "geometry", "thinPanel",
                  "independentUv0", "truthSource", "sourceAtlasMode", "atlasSide")
IDENTITY_FIELDS = ("model", "group", "profile", "level", "scenario", "sampleKind", "injection", "sourceAtlasMode")
HASH_FIELDS = ("modelHash", "sourceMeshHash", "targetMeshHash", "caseHash", "referenceHash")
PROVENANCE_FIELDS = ("modelHash", "sourceMeshHash", "caseHash", "referenceHash", "unityVersion", "packageHead")
ATLAS_MODES = ("prepared-packed-atlas", "frozen-authored-512")
MATRIX_COUNTS = ("tp", "fp", "fn", "tn", "raised", "shiftedRaised", "noReferenceRaised")


def require(condition, message):
    """Malformed evidence is an error, never a clean or unavailable observation."""
    if not condition:
        raise ValueError(message)


def whole(value, name, minimum=0):
    require(type(value) is int and value >= minimum, name + " must be an integer >= " + str(minimum))
    return value


def distance_array(row, key, count):
    values = row.get(key)
    require(isinstance(values, list) and len(values) == count, key + " must have exactly one value per face")
    require(all(type(v) in (int, float) and math.isfinite(v) and v >= 0 for v in values),
            key + " contains a negative, nonnumeric, or nonfinite distance; use the harness sentinel")
    return values


def float32(value):
    return struct.unpack("f", struct.pack("f", value))[0]


def roundtrip_tolerance(a, b):
    # A few float32 ulps cover JsonUtility's decimal roundtrip, not a new threshold.
    return max(1e-6, max(abs(a), abs(b)) * 4 * 2**-23)


def scalar_mask_agrees(score, gap, raised):
    if score == NOT_FINITE:
        return raised, False
    try:
        threshold = float32(1.0 + float32(2.0 * float32(gap)))
        exact = float32(score) > threshold
    except (OverflowError, struct.error) as error:
        raise ValueError("Distance cannot be represented by the harness float32 type") from error
    if exact == raised:
        return True, False
    boundary = abs(score - threshold) <= roundtrip_tolerance(score, threshold)
    return boundary, boundary


def row_defaults(row):
    """Older schema-2 generated captures have explicit conservative metadata defaults."""
    value = dict(row)
    for key, default in (("scenario", "baseline"), ("sampleKind", "transfer"), ("injection", "none"),
                         ("geometry", "unspecified"), ("sourceAtlasMode", "unspecified")):
        value[key] = value.get(key) or default
    value["truthSource"] = value.get("truthSource") or ("unreviewed" if value.get("profile") == "manual" else "vertex-provenance")
    value["thinPanel"] = value.get("thinPanel", False)
    value["independentUv0"] = value.get("independentUv0", False)
    if value.get("requestedResolution") == 0 and value["sourceAtlasMode"] == "unspecified" and not any(value.get(key) for key in PROVENANCE_FIELDS):
        value["requestedResolution"] = None
    return value


def check_masks(row):
    """Reconcile every exported tally with its per-face bit; no absent check is negative."""
    checks = row.get("checks")
    require(isinstance(checks, list) and 0 < len(checks) <= 31, "checks must have 1..31 entries for the exported bit mask")
    bits = row.get("faceChecks")
    require(isinstance(bits, list) and len(bits) == row["faces"], "faceChecks must have exactly one value per face")
    require(all(type(b) is int and 0 <= b < (1 << len(checks)) for b in bits), "faceChecks contains an out-of-range bit mask")
    masks = {}
    existing = [False] * row["faces"]
    for index, check in enumerate(checks):
        name = check.get("check")
        require(isinstance(name, str) and name and name not in masks, "Duplicate or empty check name")
        require(type(check.get("existing")) is bool and type(check.get("available", True)) is bool,
                name + ": existing and available must be Boolean")
        flags = [bool(bits[f] & (1 << index)) for f in range(row["faces"])]
        available = check.get("available", True)
        counts = (sum(flags), sum(v and t == 2 for v, t in zip(flags, row["faceTruth"])),
                  sum(v and t == 1 for v, t in zip(flags, row["faceTruth"])),
                  sum(v and t == 0 for v, t in zip(flags, row["faceTruth"])))
        for key, actual in zip(("raised", "onWrongRegion", "onShifted", "onAligned"), counts):
            require(whole(check.get(key), name + "." + key) == actual, name + ": tally differs from faceChecks (" + key + ")")
        require(available or not any(flags), name + ": unavailable check has raised face bits")
        masks[name] = flags if available else None
        if available and check["existing"] and ":" not in name:
            existing = [a or b for a, b in zip(existing, flags)]
    expected = {
        "wrongCaughtByAny": sum(v and t == 2 for v, t in zip(existing, row["faceTruth"])),
        "wrongMissedByAll": sum(not v and t == 2 for v, t in zip(existing, row["faceTruth"])),
        "shiftedMissedByAll": sum(not v and t == 1 for v, t in zip(existing, row["faceTruth"])),
        "alignedRaisedByAny": sum(v and t == 0 for v, t in zip(existing, row["faceTruth"])),
    }
    for key, actual in expected.items():
        require(row.get(key) == actual, key + " differs from the union of existing available check bits")
    return masks


def validate_row(raw):
    row = row_defaults(raw)
    faces = whole(row.get("faces"), "faces", 1)
    require(row.get("schema") == 2, "Only schema-2 per-face captures are supported")
    require(row.get("profile") in reference.PROFILES, "Unknown profile")
    require(row["sampleKind"] in reference.SAMPLE_KINDS, "Unknown sample kind")
    for key in ("model", "group", "level", "scenario", "geometry"):
        require(isinstance(row.get(key), str) and bool(row[key]), key + " must be nonempty")
    require(type(row["thinPanel"]) is bool and type(row["independentUv0"]) is bool, "Corpus tags must be Boolean")
    for key in HASH_FIELDS:
        if row.get(key):
            require(isinstance(row[key], str) and re.fullmatch(r"[0-9a-fA-F]{64}", row[key]), key + " must be a SHA256 hex string")
    if row.get("packageHead"):
        require(isinstance(row["packageHead"], str) and re.fullmatch(r"[0-9a-fA-F]{40}", row["packageHead"]), "packageHead must be a full commit SHA")
    whole(row.get("atlasSide"), "atlasSide", 1)
    if row.get("requestedResolution") is not None:
        whole(row["requestedResolution"], "requestedResolution", 1)
    if row["sourceAtlasMode"] in ATLAS_MODES:
        require(row.get("requestedResolution") == 512, "The fixed experiment requestedResolution must be 512")
    if row["profile"] == "manual":
        require(row["truthSource"] == "reviewed-manual", "Manual LOD needs reviewed-manual truth; unreviewed pairs must be skipped")
        require(all(row.get(key) for key in HASH_FIELDS), "Manual LOD requires frozen model, source, target, case and reference hashes")
        require(row["sourceAtlasMode"] == "frozen-authored-512" and row["atlasSide"] == 512,
                "Manual LOD must use the reviewed frozen-authored-512 atlas")
    else:
        require(row["truthSource"] == "vertex-provenance", "Generated LOD requires independent vertex-provenance truth")
    truth = row.get("faceTruth")
    require(isinstance(truth, list) and len(truth) == faces, "faceTruth must have exactly one value per face")
    require(all(type(t) is int and 0 <= t < len(TRUTH_NAMES) for t in truth), "Unknown face truth label")
    counts = collections.Counter(truth)
    for index, key in enumerate(TRUTH_NAMES):
        require(whole(row.get(key), key) == counts[index], key + " differs from faceTruth")
    require(whole(row.get("measured"), "measured") == sum(counts[t] for t in (0, 1, 2)), "measured differs from faceTruth")
    for key in DISTANCES:
        distance_array(row, key, faces)
    for t, score in zip(truth, row["faceTexels"]):
        if t in (3, 4):
            continue
        expected = 0 if score <= .25 else 1 if score <= 1 else 2
        limit = .25 if (t, expected) in ((0, 1), (1, 0)) else 1
        require(t == expected or abs(score - limit) <= roundtrip_tolerance(score, limit),
                "faceTruth disagrees with reference error outside export rounding tolerance")
    require(whole(row.get("notFinite"), "notFinite") == sum(t == 2 and e == NOT_FINITE for t, e in zip(truth, row["faceTexels"])),
            "notFinite differs from the reference-error sentinel count")
    # JsonUtility can write an unset array as []; a transfer has no injection mask.
    if row.get("faceInjected") == [] and row["sampleKind"] == "transfer" and not row.get("injectedFaces", 0):
        row["faceInjected"] = None
    if row.get("faceInjected") is not None:
        flags = row["faceInjected"]
        require(isinstance(flags, list) and len(flags) == faces and all(type(v) is bool for v in flags), "Invalid faceInjected array")
        require(row.get("injectedFaces") == sum(flags), "injectedFaces differs from faceInjected")
    masks = check_masks(row)
    rounded = 0
    for code, (name, score_key, gap_key) in METRICS.items():
        require(name in masks and masks[name] is not None, name + " is missing or unavailable; cannot compare all three metrics")
        for score, gap, flag in zip(row[score_key], row[gap_key], masks[name]):
            agrees, at_boundary = scalar_mask_agrees(score, gap, flag)
            require(agrees, name + " disagrees with its per-face distance/gap")
            rounded += at_boundary
    for facing, remainder in zip(row["faceFacingTexels"], row["faceRemainderTexels"]):
        require(remainder <= facing + roundtrip_tolerance(remainder, facing), "Remainder exceeds facing distance")
    facing = masks[METRICS["F"][0]]
    remainder = masks[METRICS["R"][0]]
    require(not any(r and not f for r, f in zip(remainder, facing)), "Remainder raises a face that facing does not: inconsistent capture")
    return row, masks, rounded


def predictions(masks):
    """No truth or reference argument is accepted here."""
    original, facing, remainder = (masks[METRICS[c][0]] for c in ("O", "F", "R"))
    result = {"legacy-lod0-match": masks.get("lod0-match"), "O": original, "F": facing, "R": remainder}
    for a, b in (("O", "F"), ("O", "R"), ("F", "R")):
        result[a + "|" + b] = [x or y for x, y in zip(result[a], result[b])]
        result[a + "&" + b] = [x and y for x, y in zip(result[a], result[b])]
    result["O|F|R"] = [o or f or r for o, f, r in zip(original, facing, remainder)]
    result["O&F&R"] = [o and f and r for o, f, r in zip(original, facing, remainder)]
    result["majority"] = [int(o) + int(f) + int(r) >= 2 for o, f, r in zip(original, facing, remainder)]
    return result


def score_row(row, flags):
    if flags is None:
        return None
    truth = row["faceTruth"]
    tp = sum(p and t == 2 for p, t in zip(flags, truth))
    fp = sum(p and t == 0 for p, t in zip(flags, truth))
    return reference.confusion(row["wrongRegion"], row["aligned"], tp, fp) | dict(
        raised=sum(flags), shiftedRaised=sum(p and t == 1 for p, t in zip(flags, truth)),
        noReferenceRaised=sum(p and t in (3, 4) for p, t in zip(flags, truth)))


def matrix_totals(cases):
    result = {}
    for rule in RULES:
        available = [case["matrices"][rule] for case in cases if case["matrices"][rule] is not None]
        counts = {key: sum(value[key] for value in available) for key in MATRIX_COUNTS}
        result[rule] = counts | reference.confusion(counts["tp"] + counts["fn"], counts["fp"] + counts["tn"], counts["tp"], counts["fp"]) | dict(
            availableCases=len(available), unavailableCases=len(cases) - len(available))
    return result


def group_cases(cases, fields):
    grouped = collections.defaultdict(list)
    for case in cases:
        grouped[tuple(case.get(field) for field in fields)].append(case)
    return [dict(zip(fields, key)) | cohort_summary(grouped[key]) for key in sorted(grouped, key=lambda k: tuple(str(v) for v in k))]


def pattern_summary(cases):
    counts = {format(n, "03b"): {key: 0 for key in ("positive", "negative", "shifted", "noReference")} for n in range(8)}
    for case in cases:
        for pattern, tally in case["patterns"].items():
            for key in tally:
                counts[pattern][key] += tally[key]
    ambiguous = [pattern for pattern, count in counts.items() if count["positive"] and count["negative"]]
    return dict(patternOrder="OFR", cells=counts, ambiguousPatterns=ambiguous,
                minimumPossibleErrorsUsingOnlyTheseBooleans=sum(min(c["positive"], c["negative"]) for c in counts.values()),
                interpretation="Optimistic in-sample lower bound for any deterministic Boolean rule of O,F,R; not a fitted classifier or a bound on continuous-feature detectors.")


def cohort_summary(cases):
    return dict(cases=len(cases), faces=sum(c["faces"] for c in cases), aligned=sum(c["aligned"] for c in cases),
                shifted=sum(c["shifted"] for c in cases), wrongRegion=sum(c["wrongRegion"] for c in cases),
                noReference=sum(c["splitReference"] + c["foldedReference"] for c in cases),
                matrices=matrix_totals(cases), patterns=pattern_summary(cases))


def macro_rates(model_summaries):
    result = {}
    for rule in RULES:
        recalls = [m["matrices"][rule]["sensitivity"] for m in model_summaries if m["matrices"][rule]["sensitivity"] is not None]
        false_positives = [m["matrices"][rule]["falsePositiveRate"] for m in model_summaries if m["matrices"][rule]["falsePositiveRate"] is not None]
        result[rule] = dict(sensitivity=sum(recalls) / len(recalls) if recalls else None,
                            falsePositiveRate=sum(false_positives) / len(false_positives) if false_positives else None,
                            modelsWithPositives=len(recalls), modelsWithNegatives=len(false_positives))
    return result


def coverage(cases, rows):
    real = [case for case in cases if has_provenance(case)]
    groups = {
        "realFurniture": real,
        "independentUv0": [c for c in real if c["independentUv0"] or c["scenario"].startswith("uv0-")],
        "thinPanelModels": [c for c in real if c["thinPanel"]],
        "reviewedManualLods": [c for c in real if c["profile"] == "manual" and c["truthSource"] == "reviewed-manual"],
    }
    result = {}
    for name, cohort in groups.items():
        transfers = [c for c in cohort if c["sampleKind"] == "transfer"]
        result[name] = dict(cases=len(cohort), models=len({c["modelHash"] for c in cohort}),
                            transferCases=len(transfers), transferPositiveFaces=sum(c["wrongRegion"] for c in transfers),
                            transferNegativeFaces=sum(c["aligned"] for c in transfers),
                            controlPositiveFaces=sum(c["wrongRegion"] for c in cohort if c["sampleKind"] == "injected"),
                            referenceNegativeFaces=sum(c["aligned"] for c in cohort if c["sampleKind"] == "reference"))
    present = all(value["transferCases"] > 0 for value in result.values())
    labelled = all(value["transferPositiveFaces"] > 0 and value["transferNegativeFaces"] > 0 for value in result.values())
    skipped = [dict(model=r.get("model"), group=r.get("group"), level=r.get("level"), reason=r.get("error"))
               for r in rows if r.get("status") == "skipped" and r.get("profile") == "manual"]
    return dict(requiredStrataPresent=present, realTransferOperatingPointsEvaluable=present and labelled,
                strata=result, unreviewedOrSkippedManual=skipped,
                thinPanelInterpretation="Manually tagged model cohort; the tag does not assert that every face is a thin panel.",
                generalizationProven=False, heldOutFamilyEvaluation=False)


def has_provenance(case):
    return all(case.get(key) for key in PROVENANCE_FIELDS) and case.get("sourceAtlasMode") in ATLAS_MODES


def analyze(rows):
    require(isinstance(rows, list) and rows, "Empty capture")
    try:
        legacy = reference.summarize(rows)
    except (KeyError, TypeError, ValueError) as error:
        raise ValueError("Invalid synthetic-reference capture: " + str(error)) from error
    require(legacy["complete"], "Capture is incomplete, has errors, has unknown rows, or its terminal inventory disagrees")
    cases = []
    seen = set()
    control_inputs = {}
    model_hashes = {}
    validated = []
    rounded = 0
    redundancy_faces = 0
    subset = or_equal = and_equal = True
    for raw in rows:
        if raw["status"] != "measured":
            continue
        try:
            row, masks, boundary = validate_row(raw)
        except (KeyError, TypeError, ValueError) as error:
            raise ValueError(str(raw.get("model")) + " / " + str(raw.get("level")) + ": " + str(error)) from error
        identity = tuple(row.get(key) for key in IDENTITY_FIELDS)
        require(identity not in seen, "Duplicate measured case: " + repr(identity))
        seen.add(identity)
        if row["model"] in model_hashes:
            require(model_hashes[row["model"]] == row.get("modelHash"), "The same model path has conflicting FBX hashes")
        else:
            model_hashes[row["model"]] = row.get("modelHash")
        control_key = tuple(row.get(key) for key in IDENTITY_FIELDS if key not in ("sampleKind", "injection"))
        input_signature = tuple(row.get(key) for key in HASH_FIELDS + ("atlasSide", "faces"))
        if control_key in control_inputs:
            require(control_inputs[control_key] == input_signature,
                    "Transfer/reference/injected samples disagree about the frozen case inputs: " + repr(control_key))
        else:
            control_inputs[control_key] = input_signature
        prediction = predictions(masks)
        # Counted from the masks of every face, not assumed: validate_row refuses a capture
        # where R raises a face F does not, and these say so in the report from the data.
        redundancy_faces += len(prediction["F"])
        subset = subset and not any(r and not f for r, f in zip(prediction["R"], prediction["F"]))
        or_equal = or_equal and prediction["F|R"] == prediction["F"]
        and_equal = and_equal and prediction["F&R"] == prediction["R"]
        patterns = {format(n, "03b"): {key: 0 for key in ("positive", "negative", "shifted", "noReference")} for n in range(8)}
        for f, t in enumerate(row["faceTruth"]):
            pattern = "".join("1" if prediction[c][f] else "0" for c in ("O", "F", "R"))
            label = "positive" if t == 2 else "negative" if t == 0 else "shifted" if t == 1 else "noReference"
            patterns[pattern][label] += 1
        fields = set(IDENTITY_FIELDS + STRATUM_FIELDS + HASH_FIELDS + ("family", "unityVersion", "packageHead", "requestedResolution", "faces") + TRUTH_NAMES)
        case = {key: row.get(key) for key in fields}
        case["modelKey"] = row.get("modelHash") or row["model"]
        case["family"] = row.get("family") or case["modelKey"]
        case["matrices"] = {rule: score_row(row, prediction[rule]) for rule in RULES}
        case["patterns"] = patterns
        cases.append(case)
        validated.append((row, prediction))
        rounded += boundary
    for key in ("unityVersion", "packageHead"):
        values = {case.get(key) for case in cases if case.get(key)}
        require(len(values) <= 1, "Capture mixes different " + key + " values")
        require(not values or all(case.get(key) for case in cases), "Capture mixes missing and recorded " + key + " metadata")
    samples = {kind: [c for c in cases if c["sampleKind"] == kind] for kind in reference.SAMPLE_KINDS}
    models = {kind: group_cases(cohort, ("modelKey", "atlasSide", "sourceAtlasMode")) for kind, cohort in samples.items()}
    atlas_sides = sorted({c["atlasSide"] for c in cases})
    atlas_groups = sorted({(c["atlasSide"], c["sourceAtlasMode"]) for c in cases})
    atlas_cohorts = []
    for side, mode in atlas_groups:
        at_side = {kind: [c for c in cohort if c["atlasSide"] == side and c["sourceAtlasMode"] == mode] for kind, cohort in samples.items()}
        atlas_cohorts.append(dict(atlasSide=side, sourceAtlasMode=mode, sampleKinds={kind: cohort_summary(cohort) for kind, cohort in at_side.items()},
                                 modelMacroRates={kind: macro_rates(group_cases(cohort, ("modelKey",))) for kind, cohort in at_side.items()}))
    report = dict(schema=1, captureComplete=True, cases=len(cases), files=legacy["files"],
                  provenanceComplete=all(has_provenance(c) for c in cases),
                  sourceHeadValues=sorted({c["packageHead"] for c in cases if c.get("packageHead")}),
                  unityVersions=sorted({c["unityVersion"] for c in cases if c.get("unityVersion")}),
                  atlasSides=atlas_sides, atlasCohorts=atlas_cohorts,
                  poolingNote="Pooled counts across metric scales or source-atlas modes are descriptive only; compare operating points within atlasCohorts/strata. Pooled macro rates are unavailable across different scales/modes.",
                  thresholds=dict(baseTexels=1, gapFactor=2, alignedTexels=.25, wrongRegionAboveTexels=1),
                  rules=list(RULES), scalarBoundaryRoundtrips=rounded,
                  candidateChecks={code: values[0] for code, values in METRICS.items()},
                  fixedRulesOnly=True, thresholdFitting=False, neuralNetworkUsed=False,
                  sampleKinds={kind: cohort_summary(cohort) for kind, cohort in samples.items()},
                  strata=group_cases(cases, STRATUM_FIELDS), models=models,
                  families={kind: group_cases(cohort, ("family", "atlasSide", "sourceAtlasMode")) for kind, cohort in samples.items()},
                  modelMacroRates={kind: macro_rates(cohort) for kind, cohort in models.items()} if len(atlas_groups) == 1 else None,
                  casesDetail=cases, coverage=coverage(cases, rows),
                  redundancy=dict(remainderIsSubsetOfFacing=subset, facingOrRemainderEqualsFacing=or_equal,
                                  facingAndRemainderEqualsRemainder=and_equal, facesChecked=redundancy_faces,
                                  explanation="R <= F numerically and both use the same facing gap; verified for every exported face. OR cannot regain R's recall without F's false positives, AND cannot improve R's recall."),
                  legacySummary=legacy)
    return report, validated


def table(matrices):
    lines = ["| Rule | TP | FP | FN | TN | Recall | FPR | Available cases |",
             "|---|---:|---:|---:|---:|---:|---:|---:|"]
    for rule in RULES:
        value = matrices[rule]
        lines.append(f"| {rule.replace('|', ' OR ')} | {value['tp']} | {value['fp']} | {value['fn']} | {value['tn']} | "
                     f"{reference.percent(value['sensitivity'])} | {reference.percent(value['falsePositiveRate'])} | {value['availableCases']} |")
    return lines


def render(report):
    lines = ["# PR906: fixed metrics on the furniture reference corpus", "",
             f"Capture complete: yes. Files {report['files']}; cases {report['cases']}; metric atlas sides {report['atlasSides']}.", "",
             "O = original gap; F = facing gap; R = remainder gap. Legacy lod0-match uses the pre-existing normalized match. "
             "O/F/R keep the PR threshold of 1 + 2 × their gap in texels. All combinations were fixed before reading this capture.", "",
             "Positive = reference error > 1 texel; negative = error ≤ 0.25 texel. Shifted, split-reference and folded-reference "
             "faces are reported separately and excluded from TP/FP/FN/TN. Unavailable legacy checks have no observations. "
             "Truth never enters a prediction. Reference and injected controls never change actual-transfer rates.", ""]
    for atlas in report["atlasCohorts"]:
        for kind in reference.SAMPLE_KINDS:
            cohort = atlas["sampleKinds"][kind]
            lines += [f"## {kind}, metric atlas side {atlas['atlasSide']}, {atlas['sourceAtlasMode']}", "", f"Cases {cohort['cases']}; faces {cohort['faces']}; positive {cohort['wrongRegion']}; negative {cohort['aligned']}; "
                      f"shifted {cohort['shifted']}; no reference {cohort['noReference']}.", ""]
            lines += table(cohort["matrices"])
            patterns = cohort["patterns"]
            lines += ["", f"Ambiguous O/F/R alarm patterns: {', '.join(patterns['ambiguousPatterns']) or 'none'}. "
                      f"Any deterministic rule using only these three booleans makes at least {patterns['minimumPossibleErrorsUsingOnlyTheseBooleans']} "
                      "classification errors on these same labelled faces. This is an optimistic in-sample information limit, not validation on new models.", ""]
    lines += ["## What combinations can establish", "", report["redundancy"]["explanation"], "",
              "Remainder being small does not prove that a UV2 slide was intended. A wrong transfer that follows changed UV0 can have the "
              "same alarm pattern as valid simplification. These experiments can support a deterministic review policy, but cannot certify "
              "semantic correctness from that pattern alone. Continuous metrics or additional geometric/provenance evidence remain separate hypotheses.", "",
              "## Coverage and limits", "", "| Cohort | Models | Transfer cases | Transfer positives | Transfer negatives | Injected positives | Reference negatives |",
              "|---|---:|---:|---:|---:|---:|---:|"]
    for name, value in report["coverage"]["strata"].items():
        lines.append(f"| {name} | {value['models']} | {value['transferCases']} | {value['transferPositiveFaces']} | {value['transferNegativeFaces']} | "
                     f"{value['controlPositiveFaces']} | {value['referenceNegativeFaces']} |")
    lines += ["", f"Required strata present: {report['coverage']['requiredStrataPresent']}. "
              f"Each real-transfer operating point has both positive and negative faces: {report['coverage']['realTransferOperatingPointsEvaluable']}.", "",
              report["coverage"]["thinPanelInterpretation"], "", report["poolingNote"], "",
              "Macro rates in the JSON give each source model equal weight; micro matrices sum faces. LODs, controls and faces from one "
              "model are correlated and are not independent validation samples. No confidence interval or held-out family claim is made. "
              "Freeze any future selection/threshold change before evaluating disjoint model families; set recall/FPR acceptance targets before that evaluation.", "",
              "A complete capture or a zero denominator does not prove a reliable detector. No production algorithm or neural model is changed. "
              "matrices.csv retains all requested strata; cases.csv names every case; faces.csv preserves truth, metrics and flags for review.", ""]
    return "\n".join(lines)


def write_reports(out, report, validated):
    out.mkdir(parents=True, exist_ok=True)
    (out / "metric_experiment.json").write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    (out / "metric_experiment.md").write_text(render(report), encoding="utf-8")
    matrix_fields = list(STRATUM_FIELDS) + ["rule", "tp", "fp", "fn", "tn", "sensitivity", "falsePositiveRate", "availableCases", "unavailableCases"]
    with (out / "matrices.csv").open("w", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=matrix_fields, extrasaction="ignore")
        writer.writeheader()
        for stratum in report["strata"]:
            for rule, matrix in stratum["matrices"].items():
                writer.writerow({key: stratum[key] for key in STRATUM_FIELDS} | matrix | dict(rule=rule))
    identity_fields = list(dict.fromkeys(IDENTITY_FIELDS + HASH_FIELDS + ("family", "thinPanel", "independentUv0", "truthSource", "atlasSide", "requestedResolution")))
    with (out / "cases.csv").open("w", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=identity_fields + ["rule"] + list(MATRIX_COUNTS) + ["sensitivity", "falsePositiveRate", "available"], extrasaction="ignore")
        writer.writeheader()
        for case in report["casesDetail"]:
            for rule, matrix in case["matrices"].items():
                writer.writerow(case | (matrix or {}) | dict(rule=rule, available=matrix is not None))
    with (out / "faces.csv").open("w", encoding="utf-8", newline="") as stream:
        fields = identity_fields + ["face", "truth", "labelled", "injected"] + list(DISTANCES) + list(RULES)
        writer = csv.DictWriter(stream, fieldnames=fields, extrasaction="ignore")
        writer.writeheader()
        for row, prediction in validated:
            identity = {key: row.get(key) for key in identity_fields}
            injected = row.get("faceInjected")
            for face, truth in enumerate(row["faceTruth"]):
                writer.writerow(identity | dict(face=face, truth=TRUTH_NAMES[truth], labelled=truth in (0, 2),
                                                injected=injected[face] if injected is not None else None)
                                | {key: row[key][face] for key in DISTANCES}
                                | {key: flags[face] if flags is not None else None for key, flags in prediction.items()})


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("capture", type=Path)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--require-real-coverage", action="store_true",
                        help="Exit 3 unless real furniture, independent UV0, thin-panel models and reviewed manual transfer cohorts are present")
    args = parser.parse_args(argv)
    try:
        rows = [json.loads(line) for line in args.capture.read_text(encoding="utf-8-sig").splitlines() if line.strip()]
        report, validated = analyze(rows)
        write_reports(args.out, report, validated)
    except (OSError, ValueError, TypeError, KeyError) as error:
        print("Metric experiment invalid: " + str(error), file=sys.stderr)
        return 2
    print(f"Validated {report['cases']} cases; required strata present: {report['coverage']['requiredStrataPresent']}; "
          "reliability is not certified.")
    return 3 if args.require_real_coverage and not report["coverage"]["requiredStrataPresent"] else 0


if __name__ == "__main__":
    sys.exit(main())
