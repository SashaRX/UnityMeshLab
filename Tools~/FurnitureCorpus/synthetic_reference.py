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
That rule is a proposal: nothing here decides or enforces it.
"""
import argparse
import collections
import json
from pathlib import Path


PROFILES = ("lod0", "kept", "moved")
COUNTS = ("faces", "measured", "aligned", "shifted", "wrongRegion", "splitReference", "foldedReference", "notFinite",
          "wrongCaughtByAny", "wrongMissedByAll", "shiftedMissedByAll", "alignedRaisedByAny")
PROPOSED_STOP_SHARE = .1


def share(part, whole):
    """A ratio, or None where there is nothing to take a share of."""
    return part / whole if whole else None


def totals(rows):
    """Face counts and per-check tallies summed over measured rows."""
    total = dict.fromkeys(COUNTS, 0) | {"cases": len(rows), "casesWithWrongFaces": 0, "worstTexels": 0.0,
                                         "casesNotAutoTunePerfect": 0, "wrongFacesInAutoTunePerfectCases": 0}
    checks = collections.OrderedDict()
    for row in rows:
        for key in COUNTS:
            total[key] += row[key]
        total["casesWithWrongFaces"] += row["wrongRegion"] > 0
        total["worstTexels"] = max(total["worstTexels"], row["worstTexels"])
        total["casesNotAutoTunePerfect"] += not row["autoTunePerfect"]
        if row["autoTunePerfect"]:
            total["wrongFacesInAutoTunePerfectCases"] += row["wrongRegion"]
        for check in row.get("checks") or []:
            tally = checks.setdefault(check["check"], dict(existing=check["existing"], raised=0, onWrongRegion=0, onShifted=0, onAligned=0))
            for key in ("raised", "onWrongRegion", "onShifted", "onAligned"):
                tally[key] += check[key]
    for tally in checks.values():
        tally["wrongCaughtShare"] = share(tally["onWrongRegion"], total["wrongRegion"])
        tally["shiftedRaisedShare"] = share(tally["onShifted"], total["shifted"])
        tally["alignedRaisedShare"] = share(tally["onAligned"], total["aligned"])
    total["wrongMissedShare"] = share(total["wrongMissedByAll"], total["wrongRegion"])
    total["alignedRaisedShare"] = share(total["alignedRaisedByAny"], total["aligned"])
    total["checks"] = checks
    return total


def summarize(rows):
    """Check the capture is whole, then sum each profile and the two reduced profiles together."""
    measured = [r for r in rows if r["status"] == "measured"]
    errors = [r for r in rows if r["status"] == "error"]
    terminal = [r for r in rows if r["status"] == "complete"]
    case_rows = len(measured) + sum(1 for r in errors if r.get("level"))
    complete = (len(terminal) == 1 and rows[-1] is terminal[0] and terminal[0]["errorCount"] == len(errors)
                and terminal[0]["caseCount"] == case_rows and not errors)
    unknown = sorted({r.get("profile") or "" for r in measured} - set(PROFILES))
    summary = dict(
        complete=complete and not unknown, schema=sorted({r["schema"] for r in rows}),
        files=terminal[0]["fileCount"] if len(terminal) == 1 else None,
        models=len({r["model"] for r in measured}), sources=len({(r["model"], r["group"]) for r in measured}),
        measuredRows=len(measured), errorRows=len(errors), unknownProfiles=unknown,
        excluded=sum(r["status"] == "excluded" for r in rows), skippedLevels=sum(r["status"] == "skipped" for r in rows),
        atlasSides=sorted({r["atlasSide"] for r in measured}),
        profiles={profile: totals([r for r in measured if r.get("profile") == profile]) for profile in PROFILES},
        reduced=totals([r for r in measured if r.get("profile") in ("kept", "moved")]),
        errors=[dict(model=r.get("model"), group=r.get("group"), level=r.get("level"), error=(r.get("error") or "").splitlines()[:1]) for r in errors])
    reduced = summary["reduced"]
    summary["proposedStopRule"] = dict(
        share=PROPOSED_STOP_SHARE, decided=False, wrongMissedShare=reduced["wrongMissedShare"],
        reading="no wrong-region faces: the capture says nothing about what the checks miss" if not reduced["wrongRegion"]
        else "missed share is below the proposed bound" if reduced["wrongMissedShare"] < PROPOSED_STOP_SHARE
        else "missed share is at or above the proposed bound")
    return summary


def percent(value):
    return "n/a" if value is None else f"{value * 100:.1f} %"


def render(summary):
    """The summary as text that names no model and can be posted."""
    lines = ["# Synthetic reference: what the checks raise", ""]
    lines.append(f"Capture complete: {'yes' if summary['complete'] else 'NO'}; files {summary['files']}, "
                 f"LOD0 meshes measured {summary['sources']}, rows {summary['measuredRows']}, errors {summary['errorRows']}, "
                 f"excluded files {summary['excluded']}, levels left out as no lighter {summary['skippedLevels']}; "
                 f"atlas sides {', '.join(map(str, summary['atlasSides'])) or 'n/a'}.")
    lines += ["", "## Faces against the reference", "",
              "| Profile | Cases | Faces | Aligned | Shifted | Wrong region | No reference | Worst, texels | Cases with wrong faces |",
              "|---|---:|---:|---:|---:|---:|---:|---:|---:|"]
    for name in PROFILES:
        t = summary["profiles"][name]
        lines.append(f"| {name} | {t['cases']} | {t['faces']} | {t['aligned']} | {t['shifted']} | {t['wrongRegion']} "
                     f"| {t['splitReference'] + t['foldedReference']} | {t['worstTexels']:.3g} | {t['casesWithWrongFaces']} |")
    for title, t in [("LOD0 onto itself", summary["profiles"]["lod0"]), ("Reduced levels (kept and moved)", summary["reduced"]),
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
                  f"Cases the auto-tune score does not call perfect: {t['casesNotAutoTunePerfect']} of {t['cases']}; "
                  f"wrong-region faces in cases it calls perfect: {t['wrongFacesInAutoTunePerfectCases']}.", "",
                  "| Check | In the tool today | Raised | Of wrong-region faces | Of shifted faces | Of aligned faces |",
                  "|---|---|---:|---:|---:|---:|"]
        for name, c in t["checks"].items():
            lines.append(f"| {name} | {'yes' if c['existing'] else 'no'} | {c['raised']} | {c['onWrongRegion']} ({percent(c['wrongCaughtShare'])}) "
                         f"| {c['onShifted']} ({percent(c['shiftedRaisedShare'])}) | {c['onAligned']} ({percent(c['alignedRaisedShare'])}) |")
    rule = summary["proposedStopRule"]
    lines += ["", "## The proposed stop rule", "",
              f"Proposed, not decided: below {percent(rule['share'])} of wrong-region faces missed by all existing checks, no network is trained. "
              f"On the reduced levels of this capture: {percent(rule['wrongMissedShare'])} ({rule['reading']}).", ""]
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
