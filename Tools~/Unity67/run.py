"""Windows, Python 3.10+. Run with an activated Unity Editor. No changes to the checkout."""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
VERSION = "6000.7.1f1"
CONTROL = "6000.2.6f2"
PKG = "com.sasharx.unitymeshlab"
NS = "SashaRX.MeshLab.Tests."
ASM = "SashaRX.UnityMeshLab.Tests.Editor"
DEPS = {"com.unity." + k: v for k, v in {
    "test-framework": "1.6.0", "formats.fbx": "5.1.5", "burst": "1.8.26",
    "collections": "2.6.3", "pipeline": "1.2.0"}.items()}
DEPS.update({"com.unity.modules." + m: "1.0.0" for m in (
    "ai physics terrain terrainphysics imgui ui uielements jsonserialize imageconversion "
    "animation audio assetbundle unitywebrequest unitywebrequesttexture particlesystem "
    "physics2d director wind cloth").split()})

TIMING = ["UvFillDataTests.AModelDrawnBeforeItsCheckIsInIsDrawnAgain",
          "VisibilityCacheIntegrationTests.MovingAColliderDropsTheWalkingAndTheReadAfterIsAFullReadsOwn",
          "VisibilityCacheIntegrationTests.SwitchingTabsWithWorkingMeshesKeepsThePlaces",
          "VisibilityCacheIntegrationTests.TheWalkingOnDiskOutlivesADomainReload"]
COPY = ["RemeshNormalsTests.GeneratedDraftUvSurvivesAssetSerializationAndRename"]
VIS = ["Visibility" + x + "Tests" for x in (
    "NavMesh", "RoomWalkPhysics", "WalkingRead", "TurnOff", "LodParts", "CacheIntegration")] + ["FbxChannelWriteTests"]
BASE = ["SessionIdsTests.ANumberIsOneObjects", "SessionIdsTests.ADestroyedObjectKeepsItsNumber",
        "SessionIdsTests.AReferenceHasTheNumberOfItsObject", "SessionIdsTests.EachSceneHasItsNumber",
        "SessionIdsTests.AChangeNamesObjectsByTheSameNumbers", "SessionIdsTests.ZeroIsNoObject",
        "SessionIdsTests.OnlySessionIdsAsksUnityForANumber",
        "MeshLabCommandTests.APreviewChangesNothingAndItsApplyDoesWhatItShowed",
        "MeshLabCommandTests.AnObjectChangedSinceItsPreviewIsNotPrepared"]
TABLE = ["SessionIdsTests.NumbersOutliveAReload",
         "SessionIdsTests.ANumberGivenAfterTheTableWasKeptOutlivesTheReloadToo"]
NEW = ["SessionIdsLifecycleTests.ObjectAndSceneSurviveTwoReloads",
       "SessionIdsLifecycleTests.UndoRedoAndSceneCloseDoNotRedirectANumber",
       "SessionIdsLifecycleTests.PrefabUpdateNamesBothInstancesAndKeepsTheOverride",
       "SessionIdsTests.TheSameNumberCanNameAnotherObjectInAnotherSession"]
NAV = ["VisibilityNavMeshTests.ASecondBuildOfTheSameSceneTakesTheKeptDataAndGivesTheSameFloor",
       "VisibilityCacheIntegrationTests.DeletingAColliderUndoAndRedoEachGiveTheWalkingOfTheSceneAsItStands"]
GUARD = "MeshLabCommandTests.AScenePreviewRequiresThisEditorSession"
GROUPS = {"ids": ["SessionIdsTests", "SessionIdsLifecycleTests", "MeshLabCommandTests"],
          "write": ["EditorRestart.WriteBeforeRestart"], "read": ["EditorRestart.ReadAfterRestart"],
          "timing": TIMING, "visibility": VIS, "copy": COPY, "full": []}


def save(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")


def plan(version, baseline):
    ids = BASE.copy()
    if version == VERSION:
        ids += TABLE + ["SessionIdsTests.ANumberOfAnEarlierSessionIsNobodys"]
        if not baseline:
            ids += NEW
    if not baseline:
        ids.extend([GUARD, GUARD])
    return {"ids": ids, "timing": TIMING, "copy": COPY, "visibility": NAV,
            "full": ids + TIMING + COPY + NAV, "write": GROUPS["write"], "read": GROUPS["read"]}


def make_project(root, project, version, restart):
    package = project / "Packages" / PKG
    package.mkdir(parents=True)
    for d in ("Assets", "ProjectSettings"):
        (project / d).mkdir()
    (project / "ProjectSettings/ProjectVersion.txt").write_text("m_EditorVersion: " + version + "\n")
    for d in ("Editor", "Tests", "Plugins", "Shaders", "Runtime", "Documentation~/Guide"):
        if not (root / d).exists() and d == "Runtime":
            continue
        shutil.copytree(root / d, package / d)
        if (root / (d + ".meta")).exists():
            shutil.copyfile(root / (d + ".meta"), package / (d + ".meta"))
    shutil.copyfile(root / "package.json", package / "package.json")
    if restart:
        shutil.copyfile(HERE / "EditorRestart.cs", package / "Tests/Editor/EditorRestart.cs")
    save(project / "Packages/manifest.json", {"dependencies": DEPS, "testables": [PKG]})


def inspect_xml(path, required, fixtures=(), full=False):
    doc = ET.parse(path).getroot()
    if doc.tag != "test-run":
        raise ValueError("Not NUnit test-run")
    cases = list(doc.iter("test-case"))
    counts = Counter(c.get("result") for c in cases)
    names = [c.get("fullname", "") for c in cases]
    issues = []
    if not counts["Passed"] or len(cases) != int(doc.get("total", "-1")):
        issues.append("Missing, empty or incomplete result")
    if doc.get("result", "").split(":")[0] not in ("Passed", "Skipped", "Inconclusive"):
        issues.append("Unexpected run result " + str(doc.get("result")))
    for status in ("Passed", "Failed", "Skipped", "Inconclusive"):
        if counts[status] != int(doc.get(status.lower(), "-1")):
            issues.append("Inconsistent count: " + status)
    bad = [x for x in doc.iter("test-suite") if x.get("result") == "Failed" and x.get("site") != "Child"]
    if counts["Failed"] or bad or set(counts) - {"Passed", "Skipped", "Inconclusive"}:
        issues.append("Failed case, suite or unknown status")
    if fixtures:
        for fixture in ("VisibilityNavMeshTests", "VisibilityRoomWalkPhysicsTests",
                        "VisibilityWalkingReadTests", "VisibilityCacheIntegrationTests"):
            if any(c.get("fullname", "").startswith(NS + fixture + ".") and c.get("result") != "Passed"
                   for c in cases):
                issues.append("Non-passing NavMesh or cache test: " + fixture)
    if full and len(cases) < 8000:
        issues.append("Unexpectedly small suite for the audited revision")
    if int(doc.get("testcasecount", "0")) > len(cases) and full:
        issues.append("Full run omitted discovered tests")
    for fixture in fixtures:
        if not any(n.startswith(NS + fixture + ".") for n in names):
            issues.append("Missing fixture " + fixture)
    for name, number in Counter(required).items():
        found = [c for c in cases if c.get("fullname", "").split("(")[0] == NS + name]
        if len(found) != number or any(c.get("result") != "Passed" for c in found):
            issues.append("Missing, duplicate or non-passing required case: " + name)
    details = [{"name": c.get("fullname"), "result": c.get("result"),
                "message": c.findtext("failure/message") or c.findtext("reason/message"),
                "stack": c.findtext("failure/stack-trace")}
               for c in cases + bad if c.get("result") != "Passed"]
    ignored = doc.get("result") == "Skipped:Ignored" or (
        doc.get("result") == "Skipped" and doc.get("label") == "Ignored")
    return {"counts": dict(counts), "issues": issues, "non_passed": details, "ignored": ignored,
            "cases": sorted([[c.get("fullname", ""), c.get("result", "")] for c in cases]),
            "failed_names": sorted(c.get("fullname", "") for c in cases if c.get("result") == "Failed")}


def evidence(folder, version, code, ignored=False):
    issues = []
    log = (folder / "unity.log").read_text(encoding="utf-8-sig", errors="replace")
    if not re.search(r"Initialize engine version:\s*" + re.escape(version) + r"\b", log):
        issues.append("Editor version unconfirmed")
    if not re.search(r"(?mi)^\s*Version:\s+Direct3D\s+11\b", log):
        issues.append("D3D11 unconfirmed")
    if code != 0 and not (code == 2 and ignored):
        issues.append("Nonzero exit or timeout: " + str(code))
    dependencies = json.loads((folder / "packages-lock.json").read_text(encoding="utf-8-sig"))["dependencies"]
    for name, pin in DEPS.items():
        if dependencies.get(name, {}).get("version") != pin:
            issues.append("Dependency mismatch: " + name)
    assemblies = (folder / "assemblies.txt").read_text().splitlines()
    for name in (ASM, "SashaRX.UnityMeshLab.Burst.Editor"):
        if name + ".dll" not in assemblies:
            issues.append("Missing assembly: " + name)
    return issues


def launch(args, group, project, folder):
    folder.mkdir()
    crashes = folder / "crashes"
    crashes.mkdir()
    cmd = [str(args.unity), "-batchmode", "-force-d3d11", "-disableManagedDebugger",
           "-projectPath", str(project), "-runTests", "-testPlatform", "EditMode",
           "-assemblyNames", ASM, "-testResults", str(folder / "tests.xml"),
           "-logFile", str(folder / "unity.log"), "-crash-report-folder", str(crashes)]
    selectors = GROUPS[group]
    if group == "ids" and (args.baseline or args.version == CONTROL):
        selectors = [x for x in selectors if x != "SessionIdsLifecycleTests"]
    if selectors:
        cmd += ["-testFilter", ";".join(NS + x for x in selectors)]
    save(folder / "args.json", cmd)
    try:
        code = subprocess.run(cmd, timeout=args.timeout, check=False).returncode
    except subprocess.TimeoutExpired:
        code = "timeout"
    info = {"exit": code, "issues": []}
    for name in ("manifest.json", "packages-lock.json"):
        src = project / "Packages" / name
        if src.exists():
            shutil.copyfile(src, folder / name)
    dlls = sorted(p.name for p in (project / "Library/ScriptAssemblies").glob("*.dll"))
    (folder / "assemblies.txt").write_text("\n".join(dlls))
    try:
        info.update(inspect_xml(folder / "tests.xml", plan(args.version, args.baseline)[group],
                                VIS if group in ("visibility", "full") else (), group == "full"))
    except (ValueError, OSError, ET.ParseError) as exc:
        info["issues"].append("XML: " + str(exc))
    try:
        info["issues"].extend(evidence(folder, args.version, code, info.get("ignored", False)))
    except (ValueError, OSError, KeyError) as exc:
        info["issues"].append("Environment: " + str(exc))
    if any(crashes.iterdir()):
        info["issues"].append("Crash artifacts present")
    save(folder / "audit.json", info)
    print(group, info.get("counts", {}), info["issues"], flush=True)
    return info


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=HERE.parents[1])
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--version", choices=[VERSION, CONTROL], default=VERSION)
    parser.add_argument("--unity", type=Path)
    parser.add_argument("--timeout", type=int, default=5400)
    parser.add_argument("--baseline", action="store_true", help="unmodified main, no new tests expected")
    parser.add_argument("--only", nargs="+", choices=["ids", "restart", "timing", "visibility", "copy", "full"])
    args = parser.parse_args()
    root, out = args.root.resolve(), args.out.resolve()
    args.unity = args.unity or Path("C:/Program Files/Unity/Hub/Editor") / args.version / "Editor/Unity.exe"
    if sys.platform != "win32" or not args.unity.is_file():
        parser.error("An activated Windows Unity.exe is required")
    if out.is_relative_to(root) or out.exists() or args.timeout <= 0:
        parser.error("Use a new output path outside the checkout and a positive timeout")
    if json.loads((root / "package.json").read_text(encoding="utf-8-sig"))["name"] != PKG:
        parser.error("Wrong package")
    if (root / "Tests/Editor/SessionIdsLifecycleTests.cs").exists() == args.baseline:
        parser.error("Use --baseline only for unmodified main")
    groups = args.only or (["ids"] + ([] if args.baseline else ["restart"]) + ["timing", "visibility", "copy", "full"])
    if (args.baseline and "restart" in groups) or len(set(groups)) != len(groups):
        parser.error("Restart requires the patch. Do not repeat groups in one output.")
    if Path(tempfile.gettempdir()).resolve().is_relative_to(root):
        parser.error("The checkout must not be the system temp folder")
    for name in ("xatlas-unity", "meshlab-rays", "meshlab_foil"):
        dll = root / "Plugins/x86_64" / (name + ".dll")
        with dll.open("rb") as f:
            if f.read(2) != b"MZ":
                parser.error("Missing Windows plugin or LFS pointer: " + name)
    out.mkdir(parents=True)
    git = shutil.which("git")
    head = subprocess.run([git, "rev-parse", "HEAD"], cwd=root, capture_output=True, text=True).stdout.strip() if git else ""
    hashes = {p.relative_to(root).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest()
              for d in ("Editor", "Tests", "Plugins", "Shaders", "Runtime") for p in (root / d).rglob("*")
              if p.is_file() and p.suffix in (".cs", ".asmdef", ".dll", ".shader", ".compute", ".meta")}
    for p in (root / "package.json", HERE / "run.py", HERE / "EditorRestart.cs"):
        hashes[p.name] = hashlib.sha256(p.read_bytes()).hexdigest()
    save(out / "source.json", {"git": head, "version": args.version, "baseline": args.baseline,
                               "groups": groups, "sha256": hashes})
    status = {}
    for group in groups:
        print("Starting", group, flush=True)
        with tempfile.TemporaryDirectory(prefix="ML67-") as tmp:
            project = Path(tmp).resolve() / "Project"
            make_project(root, project, args.version, group == "restart")
            for phase in (["write", "read"] if group == "restart" else [group]):
                result = launch(args, phase, project, out / phase)
                status[phase] = result["issues"]
                if phase == "write" and result["issues"]:
                    status["read"] = ["Blocked by failed write"]
                    break
            save(out / "status.json", status)
    return int(any(status.values()))


if __name__ == "__main__":
    sys.exit(main())
