"""Offline contract checks only. All inputs are synthetic, including the exit codes."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
import xml.etree.ElementTree as ET
from compare import compare
import run


class Contracts(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.xml = self.root / "tests.xml"
        self.doc = ET.Element("test-run", result="Passed", total="1", passed="1", failed="0", skipped="0", inconclusive="0")
        self.case = ET.SubElement(self.doc, "test-case", fullname=run.NS + "Example", result="Passed")

    def audit(self, expected=("Example",)):
        ET.ElementTree(self.doc).write(self.xml)
        return run.inspect_xml(self.xml, expected)

    def test_pass(self):
        self.assertFalse(self.audit()["issues"])

    def test_missing_and_multiplicity(self):
        self.assertTrue(self.audit(["Absent"])["issues"])
        self.assertTrue(self.audit(["Example", "Example"])["issues"])

    def test_required_skip(self):
        self.case.set("result", "Skipped")
        ET.SubElement(self.doc, "test-case", fullname="other", result="Passed")
        self.doc.attrib.update(result="Skipped:Ignored", skipped="1", total="2")
        self.assertTrue(self.audit()["issues"])

    def test_suite_failure(self):
        ET.SubElement(self.doc, "test-suite", result="Failed", site="TearDown", fullname="suite")
        self.assertTrue(self.audit()["issues"])

    def test_incomplete(self):
        self.doc.set("total", "2")
        self.assertTrue(self.audit()["issues"])
        self.xml.write_text("<test-run>")
        with self.assertRaises(ET.ParseError):
            run.inspect_xml(self.xml, [])

    def test_empty_or_short_full(self):
        self.doc.remove(self.case)
        self.doc.attrib.update(total="0", passed="0")
        self.assertTrue(self.audit([])["issues"])
        self.assertTrue(run.inspect_xml(self.xml, [], full=True)["issues"])

    def test_environment(self):
        folder = self.root
        (folder / "unity.log").write_text("Initialize engine version: 6000.7.1f1 (example)\nVersion: Direct3D 11.0 [level 11.1]")
        (folder / "assemblies.txt").write_text(run.ASM + ".dll\nSashaRX.UnityMeshLab.Burst.Editor.dll")
        lock = {k: {"version": v} for k, v in run.DEPS.items()}
        run.save(folder / "packages-lock.json", {"dependencies": lock})
        def check(code=0, ignored=False):
            return run.evidence(folder, run.VERSION, code, ignored)
        self.assertFalse(check())
        self.assertTrue(check(-1073741819, True))
        self.assertTrue(check(2))
        self.assertFalse(check(2, True))
        self.assertTrue(run.evidence(folder, run.CONTROL, 0))
        (folder / "unity.log").write_text("Initialize engine version: 6000.7.1f1\nVersion: Direct3D 12")
        self.assertIn("D3D11 unconfirmed", check())
        (folder / "assemblies.txt").write_text(run.ASM + ".dll")
        self.assertTrue(any("Burst" in x for x in check()))
        del lock["com.unity.modules.ai"]
        run.save(folder / "packages-lock.json", {"dependencies": lock})
        self.assertTrue(any("modules.ai" in x for x in check()))

    def test_compare(self):
        diff = compare({"cases": [["a","Failed"], ["a","Passed"], ["b","Failed"], ["c","Failed"]]},
                       {"cases": [["a","Passed"], ["b","Skipped"], ["c","Passed"]]})
        self.assertEqual({"a":1}, diff["missing_cases"])
        self.assertEqual({"c":1}, diff["now_passed"])

    def test_project(self):
        source = self.root / "source"
        for name in ("Editor","Tests/Editor","Plugins","Shaders","Documentation~/Guide"):
            (source / name).mkdir(parents=True)
        run.save(source / "package.json", {"name":run.PKG})
        for restart in (True,False):
            project = self.root / str(restart)
            run.make_project(source, project, run.VERSION, restart)
            manifest = json.loads((project / "Packages/manifest.json").read_text())
            self.assertIn(run.PKG, manifest["testables"])
            self.assertEqual(restart, (project / "Packages" / run.PKG / "Tests/Editor/EditorRestart.cs").exists())
            self.assertFalse((source / "Tests/Editor/EditorRestart.cs").exists())


if __name__ == "__main__":
    unittest.main()
