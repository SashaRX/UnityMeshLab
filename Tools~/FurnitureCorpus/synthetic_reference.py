"""Summarize the synthetic-reference capture: what each check raises on faces whose right UV2 is known.

`SyntheticLodReferenceCorpusTests` reduces levels from every LOD0 of the corpus, transfers
LOD0's UV2 onto them and compares each face with LOD0's own UV2 at its vertices. A face is
aligned within a quarter of a texel, shifted up to one texel and in the wrong region beyond
that. This report sums those faces per profile (`lod0`: LOD0 onto itself, `kept`: a level
whose vertices stay in place, `moved`: a level as LOD Gen makes it by default) and, for
each check of the tool, how many wrong faces it raised and how many aligned ones.

A check that raises most aligned faces catches most wrong ones too and tells nothing, so
both columns are read together. Wrong faces that no existing check raised are the ones a
new detector would be for; the plan's proposed stop rule compares their share with 10 %.
That rule is a proposal: nothing here decides or enforces it. Schema 2 also records
independent UV0 scenarios, reference controls and injected UV2 faults. Controls never
enter the transfer totals; the proposed stop rule retains only the original baseline
reduced levels. Every scenario is also reported separately with its confusion matrix.
Optional reviewed manually authored LODs use their own `manual` profile; they never
enter the generated kept/moved totals or the proposed stop-rule cohort.
"""
import argparse
import collections
import json
from pathlib import Path


PROFILES = ("lod0", "kept", "moved", "manual")
SAMPLE_KINDS = ("transfer", "reference", "injected")
COUNTS = ("faces", "measured", "aligned", "shifted", "wrongRegion", "splitReference", "foldedReference", "notFinite",
          "wrongCaughtByAny", "wrongMissedByAll", "shiftedMissedByAll", "alignedRaisedByAny")
PROPOSED_STOP_SHARE = .1


STATUSES = {"measured", "error", "complete", "excluded", "skipped"}

def share(part, whole):
    """A ratio, or None where there is nothing to take a share of."""
    return part / whole if whole else None


def dimensions(row):
    """Legacy captures are the baseline transfer, with no injected fault."""
    return (row.get("profile") or "", row.get("scenario") or "baseline",
            row.get("sampleKind") or "transfer", row.get("injection") or "none", row.get("geometry") or "unspecified")


def confusion(positive, negative, true_positive, false_positive):
    """Wrong-region is positive, aligned is negative; shifted/no-reference are neither."""
    if not 0 <= true_positive <= positive or not 0 <= false_positive <= negative:
        raise ValueError("Check tallies exceed their wrong-region or aligned denominators.")
    return dict(tp=true_positive, fn=positive - true_positive, fp=false_positive, tn=negative - false_positive,
                sensitivity=share(true_positive, positive), falsePositiveRate=share(false_positive, negative))


def totals(rows):
    """Sum faces first, then compute rates over the rows on which each check was available."""
    total = dict.fromkeys(COUNTS, 0) | {"cases": len(rows), "casesWithWrongFaces": 0, "worstTexels": 0.0,
                                      "casesNotAutoTunePerfect": 0, "wrongFacesInAutoTunePerfectCases": 0,
                                      "autoTuneAvailableCases": 0, "autoTuneUnavailableCases": 0}
    checks = collections.OrderedDict()
    for row in rows:
        for key in COUNTS:
            total[key] += row[key]
        total["casesWithWrongFaces"] += row["wrongRegion"] > 0
        total["worstTexels"] = max(total["worstTexels"], row["worstTexels"])
        if row.get("autoTuneAvailable", True):
            total["autoTuneAvailableCases"] += 1
            total["casesNotAutoTunePerfect"] += not row["autoTunePerfect"]
            if row["autoTunePerfect"]:
                total["wrongFacesInAutoTunePerfectCases"] += row["wrongRegion"]
        else:
            total["autoTuneUnavailableCases"] += 1
        seen = set()
        for check in row.get("checks") or []:
            name = check["check"]
            if name in seen:
                raise ValueError("Duplicate check in one measured row: " + name)
            seen.add(name)
            tally = checks.setdefault(name, dict(existing=check["existing"], raised=0, onWrongRegion=0, onShifted=0, onAligned=0,
                                                availableCases=0, availableWrongRegion=0, availableAligned=0, availableShifted=0))
            if tally["existing"] != check["existing"]:
                raise ValueError("A check cannot change whether it exists in the tool: " + name)
            if not check.get("available", True):
                continue
            confusion(row["wrongRegion"], row["aligned"], check["onWrongRegion"], check["onAligned"])
            tally["availableCases"] += 1
            for available, count in (("availableWrongRegion", "wrongRegion"), ("availableAligned", "aligned"), ("availableShifted", "shifted")):
                tally[available] += row[count]
            for key in ("raised", "onWrongRegion", "onShifted", "onAligned"):
                tally[key] += check[key]
    for tally in checks.values():
        tally["unavailableCases"] = len(rows) - tally["availableCases"]
        tally["coverageShare"] = share(tally["availableCases"], len(rows))
        tally.update(confusion(tally["availableWrongRegion"], tally["availableAligned"], tally["onWrongRegion"], tally["onAligned"]))
        tally["wrongCaughtShare"] = tally["sensitivity"]
        tally["shiftedRaisedShare"] = share(tally["onShifted"], tally["availableShifted"])
        tally["alignedRaisedShare"] = tally["falsePositiveRate"]
    total["wrongMissedShare"] = share(total["wrongMissedByAll"], total["wrongRegion"])
    total["alignedRaisedShare"] = share(total["alignedRaisedByAny"], total["aligned"])
    total["anyExisting"] = confusion(total["wrongRegion"], total["aligned"], total["wrongCaughtByAny"], total["alignedRaisedByAny"])
    total["checks"] = checks
    return total


def summarize(rows):
    """Keep transfer, reference and injected samples apart, including the baseline stop-rule cohort."""
    measured = [r for r in rows if r["status"] == "measured"]
    errors = [r for r in rows if r["status"] == "error"]
    terminal = [r for r in rows if r["status"] == "complete"]
    # A status the summary does not know was never counted: such a capture is not complete.
    unknown_statuses = sorted({r["status"] for r in rows} - STATUSES)
    case_rows = len(measured) + sum(1 for r in errors if r.get("level"))
    # Every file leaves at least one row that names it: a measurement, an exclusion or an error.
    files_seen = len({r["model"] for r in rows if r["status"] != "complete" and r.get("model")})
    complete = (len(terminal) == 1 and rows[-1] is terminal[0] and terminal[0]["errorCount"] == len(errors)
                and terminal[0]["caseCount"] == case_rows and terminal[0]["fileCount"] == files_seen
                and bool(measured) and not errors and not unknown_statuses)
    unknown = sorted({r.get("profile") or "" for r in measured} - set(PROFILES))
    unknown_kinds = sorted({dimensions(r)[2] for r in measured} - set(SAMPLE_KINDS))
    transfer = [r for r in measured if dimensions(r)[2] == "transfer"]
    baseline_reduced = [r for r in transfer if dimensions(r)[0] in ("kept", "moved") and dimensions(r)[1] == "baseline"]
    grouped = collections.defaultdict(list)
    for row in measured:
        grouped[dimensions(row)].append(row)
    summary = dict(
        complete=complete and not unknown and not unknown_kinds, schema=sorted({r["schema"] for r in rows}),
        files=terminal[0]["fileCount"] if len(terminal) == 1 else None,
        filesSeen=files_seen,
        models=len({r["model"] for r in measured}), sources=len({(r["model"], r["group"]) for r in measured}),
        measuredRows=len(measured), errorRows=len(errors), unknownStatuses=unknown_statuses, unknownProfiles=unknown, unknownSampleKinds=unknown_kinds,
        excluded=sum(r["status"] == "excluded" for r in rows), skippedLevels=sum(r["status"] == "skipped" for r in rows),
        atlasSides=sorted({r["atlasSide"] for r in measured}),
        profiles={profile: totals([r for r in transfer if r.get("profile") == profile]) for profile in PROFILES},
        reduced=totals([r for r in transfer if r.get("profile") in ("kept", "moved")]),
        baselineReduced=totals(baseline_reduced),
        sampleKinds={kind: totals([r for r in measured if dimensions(r)[2] == kind]) for kind in SAMPLE_KINDS},
        strata=[dict(profile=key[0], scenario=key[1], sampleKind=key[2], injection=key[3], geometry=key[4], totals=totals(grouped[key]))
                for key in sorted(grouped)],
        errors=[dict(model=r.get("model"), group=r.get("group"), level=r.get("level"), error=((r.get("error") or "").splitlines() or [""])[0]) for r in errors])
    reduced = summary["baselineReduced"]
    summary["proposedStopRule"] = dict(
        share=PROPOSED_STOP_SHARE, decided=False, cohort="baseline transfer, kept and moved", cases=reduced["cases"],
        wrongMissedShare=reduced["wrongMissedShare"],
        reading="no wrong-region faces: the capture says nothing about what the checks miss" if not reduced["wrongRegion"]
        else "missed share is below the proposed bound" if reduced["wrongMissedShare"] < PROPOSED_STOP_SHARE
        else "missed share is at or above the proposed bound")
    return summary


def percent(value):
    return "n/a" if value is None else f"{value * 100:.1f} %"


def matrix_lines(total):
    """One matrix per available check; a missing check is unavailable, never a negative."""
    lines = ["| Check | In the tool today | Available cases | TP | FN | FP | TN | Sensitivity | False-positive rate |",
             "|---|---|---:|---:|---:|---:|---:|---:|---:|"]
    any_check = total["anyExisting"]
    lines.append(f"| any existing available check | yes | {total['cases']}/{total['cases']} | {any_check['tp']} | {any_check['fn']} "
                 f"| {any_check['fp']} | {any_check['tn']} | {percent(any_check['sensitivity'])} | {percent(any_check['falsePositiveRate'])} |")
    for name, check in total["checks"].items():
        lines.append(f"| {name} | {'yes' if check['existing'] else 'no'} | {check['availableCases']}/{total['cases']} "
                     f"| {check['tp']} | {check['fn']} | {check['fp']} | {check['tn']} "
                     f"| {percent(check['sensitivity'])} | {percent(check['falsePositiveRate'])} |")
    return lines


def render_strata(summary):
    """Keep each independent UV0 scenario and each UV2 control visible."""
    lines = ["", "## Samples and denominators", "",
             "Transfer rows measure the algorithm. Reference rows measure unchanged correct UV2; injected rows measure controlled faults. "
             "Controls are excluded from the transfer profile totals and from the proposed stop rule.", "",
             "| Sample kind | Cases | Faces | Aligned | Shifted | Wrong region | No reference |",
             "|---|---:|---:|---:|---:|---:|---:|"]
    for kind, total in summary["sampleKinds"].items():
        lines.append(f"| {kind} | {total['cases']} | {total['faces']} | {total['aligned']} | {total['shifted']} "
                     f"| {total['wrongRegion']} | {total['splitReference'] + total['foldedReference']} |")
    lines += ["", "## Sensitivity and false positives by scenario", "",
              "Positive = wrong-region face (> 1 texel); negative = aligned face (≤ 0.25 texel). "
              "Shifted faces and faces without a usable reference are excluded from both denominators. "
              "Rates divide summed face counts, not averaged case rates. Zero denominators are n/a. "
              "Each check uses only rows where it is present and available; unavailable diagnostics are not counted as clean. "
              "The union contains only existing available checks, so its inventory can differ between transfer and control rows. "
              "Candidate checks never enter that union."]
    for stratum in summary["strata"]:
        total = stratum["totals"]
        labels = [stratum[key].replace("\n", " ") for key in ("geometry", "profile", "scenario", "sampleKind", "injection")]
        lines += ["", "### " + " / ".join(labels), "",
                  f"Cases {total['cases']}; aligned {total['aligned']}; shifted {total['shifted']}; wrong region {total['wrongRegion']}; "
                  f"split reference {total['splitReference']}; folded reference {total['foldedReference']}; non-finite {total['notFinite']}.", ""]
        lines += matrix_lines(total)
    return lines


def render(summary):
    """The summary as text that names no model and can be posted."""
    lines = ["# Synthetic reference: what the checks raise", ""]
    lines.append(f"Capture complete: {'yes' if summary['complete'] else 'NO'}; files {summary['files']}, "
                 f"LOD0 meshes measured {summary['sources']}, rows {summary['measuredRows']}, errors {summary['errorRows']}, "
                 f"excluded files {summary['excluded']}, skipped rows {summary['skippedLevels']}; "
                 f"atlas sides {', '.join(map(str, summary['atlasSides'])) or 'n/a'}.")
    lines += ["", "## Transferred faces against the reference", "",
              "| Profile | Cases | Faces | Aligned | Shifted | Wrong region | No reference | Worst, texels | Cases with wrong faces |",
              "|---|---:|---:|---:|---:|---:|---:|---:|---:|"]
    for name in PROFILES:
        t = summary["profiles"][name]
        lines.append(f"| {name} | {t['cases']} | {t['faces']} | {t['aligned']} | {t['shifted']} | {t['wrongRegion']} "
                     f"| {t['splitReference'] + t['foldedReference']} | {t['worstTexels']:.3g} | {t['casesWithWrongFaces']} |")
    for title, t in [("Source topology (lod0), transfer samples", summary["profiles"]["lod0"]), ("Reduced levels (kept and moved), transfer samples", summary["reduced"]),
                     ("Reduced levels, vertices kept", summary["profiles"]["kept"]),
                     ("Reduced levels, vertices moved", summary["profiles"]["moved"])]:
        lines += ["", f"## {title}", ""]
        if not t["cases"]:
            lines.append("No measured rows.")
            continue
        lines += [f"Wrong-region faces: {t['wrongRegion']}; raised by at least one existing check: {t['wrongCaughtByAny']}; "
                  f"missed by all: {t['wrongMissedByAll']} ({percent(t['wrongMissedShare'])}). "
                  f"Aligned faces raised by at least one existing check: {t['alignedRaisedByAny']} of {t['aligned']} ({percent(t['alignedRaisedShare'])}). "
                  f"Shifted faces no existing check raised: {t['shiftedMissedByAll']} of {t['shifted']}. "
                  f"Cases the auto-tune score does not call perfect: {t['casesNotAutoTunePerfect']} of {t['autoTuneAvailableCases']} available "
                  f"({t['autoTuneUnavailableCases']} unavailable); "
                  f"wrong-region faces in cases it calls perfect: {t['wrongFacesInAutoTunePerfectCases']}.", "",
                  "| Check | In the tool today | Raised | Of wrong-region faces | Of shifted faces | Of aligned faces |",
                  "|---|---|---:|---:|---:|---:|"]
        for name, c in t["checks"].items():
            lines.append(f"| {name} | {'yes' if c['existing'] else 'no'} | {c['raised']} | {c['onWrongRegion']} ({percent(c['wrongCaughtShare'])}) "
                         f"| {c['onShifted']} ({percent(c['shiftedRaisedShare'])}) | {c['onAligned']} ({percent(c['alignedRaisedShare'])}) |")
    lines += render_strata(summary)
    rule = summary["proposedStopRule"]
    lines += ["", "## The proposed stop rule", "",
              f"Proposed, not decided: below {percent(rule['share'])} of wrong-region faces missed by all existing checks, no network is trained. "
              f"Cohort: {rule['cohort']}, {rule['cases']} cases. On those baseline reduced levels: "
              f"{percent(rule['wrongMissedShare'])} ({rule['reading']}).", ""]
    return "\n".join(lines)


def main(argv=None):
    """Write synthetic_reference.json and synthetic_reference.md for one capture."""
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("capture", type=Path)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args(argv)
    rows = [json.loads(line) for line in args.capture.read_text(encoding="utf-8-sig").splitlines() if line.strip()]
    summary = summarize(rows)
    args.out.mkdir(parents=True, exist_ok=True)
    (args.out / "synthetic_reference.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    text = render(summary)
    (args.out / "synthetic_reference.md").write_text(text, encoding="utf-8")
    print(text)


if __name__ == "__main__":
    main()
