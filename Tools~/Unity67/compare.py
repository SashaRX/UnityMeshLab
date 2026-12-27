"""Compare the same full EditMode suite in two output directories. Preserve duplicate test names."""
import argparse
from collections import Counter
import json
from pathlib import Path
import sys
from run import inspect_xml


def read(path):
    if path.is_file():
        result = inspect_xml(path)
        return result, ["Standalone XML: editor version, environment and exit unknown"]
    data = json.loads((path / "full/audit.json").read_text(encoding="utf-8"))
    return data, data["issues"]


def compare(a, b):
    def counts(report, status=None):
        return Counter(name for name, result in report["cases"] if not status or status == result)
    old, new = counts(a, "Failed"), counts(b, "Failed")
    fewer = old - new
    more = new - old
    return {"failed_both": old & new, "additional_failures": more, "fewer_failures": fewer,
            "now_passed": fewer & (counts(b, "Passed") - counts(a, "Passed")),
            "missing_cases": counts(a) - counts(b), "added_cases": counts(b) - counts(a),
            "new_skips": counts(b, "Skipped") - counts(a, "Skipped"),
            "new_inconclusive": counts(b, "Inconclusive") - counts(a, "Inconclusive")}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("before", type=Path)
    parser.add_argument("after", type=Path)
    args = parser.parse_args()
    old, old_notes = read(args.before)
    new, new_notes = read(args.after)
    diff = compare(old, new)
    print(json.dumps(dict(before_notes=old_notes, after_notes=new_notes, **diff), ensure_ascii=False, indent=2))
    sys.exit(int(bool(new_notes or diff["missing_cases"] or diff["additional_failures"])))
