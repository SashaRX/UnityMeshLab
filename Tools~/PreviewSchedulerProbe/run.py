#!/usr/bin/env python3
"""Build exact production scheduling sources under .NET 10 with explicit Unity boundary shims.

No Unity runtime, renderers, native memory, editor frames, or DESKTOP-SASHA are
measured. The three scale cases measure real host managed allocation/retention
while the production PreviewWork snapshot/worker queue executes.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from datetime import datetime, timezone


HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
COMMON = ["Editor/Framework/PreviewWork.cs", "Editor/Core/Ui/UiDestroyLater.cs"]
CANDIDATE_ONLY = ["Editor/Core/Ui/UiPreviewScheduler.cs"]


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def run_logged(command, log_path, *, cwd=None, env=None, timeout=120):
    print("Running:", " ".join(str(value) for value in command), flush=True)
    with log_path.open("w", encoding="utf-8") as log:
        log.write(json.dumps({"command": [str(x) for x in command], "cwd": str(cwd) if cwd else None}) + "\n")
        log.flush()
        completed = subprocess.run(command, cwd=cwd, env=env, stdout=log, stderr=subprocess.STDOUT, timeout=timeout)
    if completed.returncode:
        raise RuntimeError(f"Exit {completed.returncode}: see {log_path}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", default=shutil.which("dotnet"), help=".NET 10 SDK executable")
    parser.add_argument("--out", type=Path, default=ROOT.parent / "evidence" / "host-probe")
    parser.add_argument("--baseline-ref", default="312c3a03fd6acd83428cd7df1f8e683494312d2c")
    args = parser.parse_args()
    if not args.dotnet:
        parser.error("Supply --dotnet with a .NET 10 SDK executable.")
    output = args.out.resolve()
    output.mkdir(parents=True, exist_ok=True)
    baseline_sha = subprocess.check_output(["git", "rev-parse", args.baseline_ref], cwd=ROOT, text=True).strip()
    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1",
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true")
    manifest = {
        "schemaVersion": 1, "baselineSha": baseline_sha,
        "capturedUtc": datetime.now(timezone.utc).isoformat(),
        "scope": "Host-only .NET 10; actual production scheduling sources; Unity API boundary shims",
        "sources": {}, "harness": {},
    }
    for name in ["Program.cs", "UnityBoundaryShims.cs", "PreviewSchedulerProbe.csproj.template", "run.py"]:
        manifest["harness"][name] = sha256((HERE / name).read_bytes())
    reports = []
    for variant in ["baseline", "candidate"]:
        build = output / "build" / variant
        source_dir = build / "Sources"
        source_dir.mkdir(parents=True, exist_ok=True)
        for previous in source_dir.glob("*.cs"):
            previous.unlink()
        for name in ["Program.cs", "UnityBoundaryShims.cs"]:
            shutil.copy2(HERE / name, build / name)
        shutil.copy2(HERE / "PreviewSchedulerProbe.csproj.template", build / "PreviewSchedulerProbe.csproj")
        (build / "NuGet.Config").write_text(
            '<?xml version="1.0" encoding="utf-8"?>\n<configuration><packageSources><clear /></packageSources></configuration>\n',
            encoding="utf-8")
        manifest["sources"][variant] = {}
        for path in COMMON + (CANDIDATE_ONLY if variant == "candidate" else []):
            data = subprocess.check_output(["git", "show", f"{baseline_sha}:{path}"], cwd=ROOT) if variant == "baseline" else (ROOT / path).read_bytes()
            (source_dir / Path(path).name).write_bytes(data)
            manifest["sources"][variant][path] = {"sha256": sha256(data), "bytes": len(data)}
        (output / "source-manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
        project = build / "PreviewSchedulerProbe.csproj"
        run_logged([args.dotnet, "build", str(project), "-m:1", "--disable-build-servers", "--configuration", "Release",
                    "-nologo", "-v:minimal", f"-p:ProbeVariant={variant}"], output / f"build-{variant}.log", cwd=build, env=env)
        executable = build / "bin" / "Release" / "net10.0" / "PreviewSchedulerProbe.dll"
        for count in [8000, 12000, 20000]:
            report = output / f"{variant}-{count}.json"
            run_logged([args.dotnet, str(executable), "--case", "scale", "--count", str(count), "--out", str(report)],
                       output / f"{variant}-{count}.log", cwd=build, env=env, timeout=45)
            reports.append(json.loads(report.read_text(encoding="utf-8")))
        report = output / f"{variant}-lifecycle.json"
        run_logged([args.dotnet, str(executable), "--case", "lifecycle", "--out", str(report)],
                   output / f"{variant}-lifecycle.log", cwd=build, env=env, timeout=60)
        reports.append(json.loads(report.read_text(encoding="utf-8")))
    scale = [report for report in reports if report["scenario"] == "scale"]
    summary = {
        "schemaVersion": 1, "status": "completed", "baselineSha": baseline_sha,
        "scope": manifest["scope"],
        "limitations": [
            "Request counts are not renderer counts; no Unity meshes or renderers were created.",
            "Managed-byte and GC counters come from .NET 10 on this host, not Unity Mono or DESKTOP-SASHA.",
            "ProfilerMarker, editor events, and Unity object destruction are explicit boundary shims.",
            "Retained-byte samples force host GC and must not be treated as non-invasive Unity GC profiling.",
            "The fake-clock budget checks validate cooperative scheduling logic, not real Unity frame ceilings.",
        ],
        "scale": [{"variant": report["variant"], **report["result"]} for report in scale],
        "lifecycle": [{"variant": report["variant"], "checks": report["checks"]} for report in reports if report["scenario"] == "lifecycle"],
    }
    (output / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"summary": str(output / "summary.json"), "status": "completed", "scaleCases": len(scale)}, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
