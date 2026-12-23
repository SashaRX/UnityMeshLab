// MeshLabCommandTests.cs — Mesh Lab's commands for AI agents and scripts: the catalogue holds what a caller is told of
// each, arguments are held against what a command takes, a run is refused before anything happens, goes on as a job
// with its record, shows no dialog, and an Apply carries out its preview and nothing else.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class MeshLabCommandTests
    {
        const string Folder = "Assets/__MeshLabCommandTests";
        readonly List<Object> owned = new List<Object>();
        readonly List<string> runs = new List<string>();

        [TearDown]
        public void Cleanup()
        {
            if (UiJob.Current != null)
            {
                UiJob.Current.Cancel();
                CollisionGenerateJobTests.Pump(UiJob.Current);
            }
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
            foreach (string run in runs)
            {
                File.Delete(CommandRuns.FileOf(run));
                if (Directory.Exists(CommandRuns.CopiesOf(run))) Directory.Delete(CommandRuns.CopiesOf(run), true);
            }
            runs.Clear();
        }

        // A command as an agent runs it: asked, then asked after until it is over.
        Dictionary<string, object> Asked(string command, string arguments = "")
        {
            var answer = JsonText.ParseObject(MeshLabAgent.Run(command, arguments));
            if (answer.TryGetValue("run", out object run)) runs.Add((string)run);
            if ((string)answer["state"] != "running") return answer;
            CollisionGenerateJobTests.Pump(UiJob.Current);
            return JsonText.ParseObject(MeshLabAgent.Status((string)run));
        }

        static Dictionary<string, object> ResultOf(Dictionary<string, object> answer) => (Dictionary<string, object>)answer["result"];
        static List<Dictionary<string, object>> Rows(object list) => ((List<object>)list).Cast<Dictionary<string, object>>().ToList();
        static string Said(Dictionary<string, object> answer) => JsonText.Write(answer);

        // ── What a caller is told ──

        [Test]
        public void EveryCommandSaysWhatACallerHasToKnow()
        {
            var ids = CommandCatalogue.All.Select(c => c.Id).ToList();
            CollectionAssert.AllItemsAreUnique(ids);
            foreach (var command in CommandCatalogue.All)
            {
                StringAssert.IsMatch(@"^[a-z]+(\.[a-z]+)?$", command.Id);
                Assert.Greater(command.About.Length, 30, command.Id);
                Assert.Greater(command.Gives.Length, 10, command.Id + " says what comes back");
                Assert.AreEqual(command.Effect != CommandEffect.ReadOnly, command.Changes.Length > 0, command.Id + " says what it changes exactly when it changes something");
                foreach (var parameter in command.Parameters)
                {
                    StringAssert.IsMatch("^[a-z]+(_[a-z]+)*$", parameter.Name, command.Id);
                    Assert.Greater(parameter.About.Length, 10, $"{command.Id} {parameter.Name}");
                    Assert.IsFalse(parameter.Required && parameter.Default != null, $"{command.Id} {parameter.Name}: a default of what is always given");
                }
                CollectionAssert.AllItemsAreUnique(command.Parameters.Select(p => p.Name).ToList(), command.Id);
            }
        }

        [Test]
        public void EveryExampleIsACallThatIsTaken()
        {
            foreach (var command in CommandCatalogue.All.Where(c => c.Example != null))
            {
                var problems = new List<string>();
                CommandArguments.Take(command, JsonText.ParseObject(command.Example), problems);
                CollectionAssert.IsEmpty(problems, command.Id);
            }
        }

        [Test]
        public void ADefaultIsWhatTheArgumentWouldRead()
        {
            foreach (var command in CommandCatalogue.All)
            {
                var problems = new List<string>();
                var given = command.Parameters.Where(p => p.Default != null).ToDictionary(p => p.Name, p => p.Default);
                var arguments = CommandArguments.Take(command, given, problems);
                Assert.IsFalse(problems.Any(p => given.Keys.Any(k => p.StartsWith(k + " is ") || p.StartsWith(k + " has "))), command.Id + ": " + string.Join("; ", problems));
                foreach (var parameter in command.Parameters.Where(p => p.Value == CommandValue.Whole && p.Default != null))
                    Assert.IsNotNull(arguments.Whole(parameter.Name), $"{command.Id} {parameter.Name}");
            }
        }

        [Test]
        public void TheOnlyCommandThatWritesFilesIsApply()
            => CollectionAssert.AreEqual(new[] { PrepareCommands.ApplyId }, CommandCatalogue.All.Where(c => c.Effect == CommandEffect.WritesFiles).Select(c => c.Id));

        [Test]
        public void HelpNamesEveryCommandAndEveryJobOfTheWindow()
        {
            var help = ResultOf(Asked(""));

            CollectionAssert.AreEqual(CommandCatalogue.All.Select(c => c.Id), Rows(help["commands"]).Select(c => c["command"]));
            var jobs = Rows(help["jobs_of_the_window"]);
            var tabs = HubTabGroups.All.Where(g => g.Id != "home" && g.Id != "developer").SelectMany(g => g.Tabs).Select(t => t.ToolId).ToList();
            CollectionAssert.AreEqual(tabs, jobs.Select(j => j["tab"]));
            Assert.AreEqual(5, jobs.Count(j => !((string)j["by_command"]).StartsWith("no", StringComparison.Ordinal)), "the tabs a command does a part of are named by the tabs' own ids");
        }

        [Test]
        public void HelpOfACommandGivesItsSchema()
        {
            var help = ResultOf(Asked("help", "{\"command\": \"prepare.preview\"}"));
            var schema = (Dictionary<string, object>)help["arguments"];
            var properties = (Dictionary<string, object>)schema["properties"];

            Assert.AreEqual("array", ((Dictionary<string, object>)properties["models"])["type"]);
            var steps = (Dictionary<string, object>)((Dictionary<string, object>)properties["with"])["items"];
            CollectionAssert.AreEqual(PrepareRecipe.StepNames, (List<object>)steps["enum"]);
            Assert.AreEqual(4L, ((Dictionary<string, object>)properties["lod_count"])["maximum"]);
            Assert.AreEqual("read_only", help["effect"]);
        }

        [Test]
        public void TheStepNamesAreTheChains()
            => CollectionAssert.AreEqual(PrepareRecipe.StaticMeshes().Steps().Select(s => s.Name), PrepareRecipe.StepNames);

        [Test]
        public void TheInstructionsAndTheGuideNameCommandsThereAre()
        {
            if (AgentSkill.Source == null) Assert.Ignore("This copy of the package has no guide.");
            var ids = new HashSet<string>(CommandCatalogue.All.Select(c => c.Id));
            string root = GuideLibrary.Root;
            foreach (string file in new[] { AgentSkill.Source, Path.Combine(root, "en", "agents.md"), Path.Combine(root, "ru", "agents.md") })
            {
                string text = File.ReadAllText(file);
                foreach (Match match in Regex.Matches(text, @"(?:`|\*\*|"")((?:editor|guide|window|models?|prepare)\.[a-z]+)(?:`|\*\*|"")"))
                    if (!match.Groups[1].Value.EndsWith(".md", StringComparison.Ordinal)) Assert.IsTrue(ids.Contains(match.Groups[1].Value), $"{Path.GetFileName(file)}: {match.Groups[1].Value}");
            }
            foreach (string page in new[] { "en", "ru" }.Select(l => File.ReadAllText(Path.Combine(root, l, "agents.md"))))
                foreach (string id in ids) StringAssert.Contains($"| **{id}** |", page);
        }

        [Test]
        public void EveryGuidePageACommandNamesIsThere()
        {
            if (GuideLibrary.Root == null) Assert.Ignore("This copy of the package has no guide.");
            foreach (var command in CommandCatalogue.All.Where(c => c.Guide != null))
                foreach (string language in new[] { "en", "ru" })
                    Assert.IsTrue(File.Exists(Path.Combine(GuideLibrary.Root, language, command.Guide + ".md")), $"{command.Id}: {language}/{command.Guide}");
        }

        // ── Arguments ──

        static MeshLabCommand Taking(params CommandParameter[] parameters) => new MeshLabCommand("test.take", "", CommandEffect.ReadOnly, run => run.Answer("", null), parameters);

        static CommandArguments Take(string json, out List<string> problems)
        {
            problems = new List<string>();
            return CommandArguments.Take(Taking(CommandParameter.Texts("models", "The models."), CommandParameter.Flag("copies", "Copies.", true),
                CommandParameter.Whole("lod_count", "Levels.", 1, 4), CommandParameter.Text("kind", "Kind.").OneOf(new[] { "Static Prop", "Rubble" }),
                CommandParameter.Text("tab", "The tab.").Needed()), JsonText.ParseObject(json), problems);
        }

        [Test]
        public void ArgumentsAreReadAndTheRestTakesItsDefault()
        {
            var arguments = Take("{\"models\": \"Assets/A.fbx\", \"lod_count\": 2.0, \"kind\": \"rubble\", \"tab\": \"x\"}", out var problems);

            CollectionAssert.IsEmpty(problems);
            CollectionAssert.AreEqual(new[] { "Assets/A.fbx" }, arguments.Texts("models"), "one text is a list of one");
            Assert.AreEqual(2, arguments.Whole("lod_count"));
            Assert.AreEqual("Rubble", arguments.Text("kind"), "a word as the choices write it");
            Assert.IsTrue(arguments.Flag("copies"));
            Assert.IsFalse(arguments.Has("copies"));
        }

        [Test]
        public void EverythingWrongIsSaidAtOnceWithWhatWouldBeRight()
        {
            Take("{\"model\": [\"a\"], \"copies\": \"no\", \"lod_count\": 7, \"kind\": \"Chair\"}", out var problems);

            string said = string.Join("\n", problems);
            Assert.AreEqual(5, problems.Count, said);
            StringAssert.Contains("did you mean models?", said);
            StringAssert.Contains("copies is a string: it takes true or false", said);
            StringAssert.Contains("lod_count is 7: it takes 1 to 4", said);
            StringAssert.Contains("it takes Static Prop, Rubble", said);
            StringAssert.Contains("tab is missing", said);
        }

        // ── A run ──

        [TestCase("prepare.previw", "", "did you mean prepare.preview?")]
        [TestCase("prepare.preview", "{\"models\": [}", "line 1")]
        [TestCase("prepare.preview", "", "No model is named")]
        [TestCase("prepare.preview", "{\"models\": [\"Assets/There/Is/None.fbx\"]}", "There is no asset at 'Assets/There/Is/None.fbx'")]
        [TestCase("prepare.preview", "{\"models\": [\"scene:There/Is/None\"]}", "No open scene has an object")]
        [TestCase("prepare.preview", "{\"models\": [\"Assets\"], \"only\": [\"LOD\"], \"with\": [\"UV2\"]}", "give it alone")]
        [TestCase("prepare.preview", "{\"models\": [\"Assets\"], \"recipe\": \"There is none\"}", "There is no recipe")]
        [TestCase("prepare.apply", "{\"preview\": \"../../ProjectSettings/x\"}", "There is no run")]
        [TestCase("models.find", "{\"folder\": \"Assets/There/Is/None\"}", "There is no folder")]
        public void WhatCannotRunIsRefusedWithTheReason(string command, string arguments, string reason)
        {
            var answer = Asked(command, arguments);

            Assert.AreEqual("refused", answer["state"], Said(answer));
            Assert.AreEqual(false, answer["ok"]);
            StringAssert.Contains(reason, (string)answer["error"]);
            Assert.IsNull(UiJob.Current, "nothing was started");
        }

        static MeshLabCommand Job(Action<CommandRun> run) => new MeshLabCommand("test.job", "", CommandEffect.ReadOnly, run) { TakesTime = true };

        static IEnumerator<float> Frames(int frames, Action last = null)
        {
            for (int i = 0; i < frames; i++)
            {
                UiJob.RestOfFrame();
                System.Threading.Thread.Sleep(5);
                yield return (float)i / frames;
            }
            last?.Invoke();
        }

        [Test]
        public void ALongRunGivesItsCallBackAndIsAskedAfterUntilItIsOver()
        {
            var run = CommandRuns.Start("test.job", Job(r => r.StartJob(new UiJob("Test").InSlices("Working", () => Frames(40)),
                outcome => r.Answer("done with it", new Dictionary<string, object> { ["n"] = 1 }))), "");
            runs.Add(run.Id);

            Assert.AreEqual(CommandState.Running, run.State);
            var asked = JsonText.ParseObject(MeshLabAgent.Status());
            Assert.AreEqual(run.Id, asked["run"]);
            Assert.AreEqual("running", asked["state"]);
            Assert.AreEqual("Working", ((Dictionary<string, object>)asked["progress"])["phase"]);
            Assert.AreEqual("done", Asked("help")["state"], "a command that answers at once is not in the way");
            StringAssert.Contains(run.Id, (string)Asked("models.find")["error"], "another that takes time waits, and is told for which");

            CollisionGenerateJobTests.Pump(UiJob.Current);

            var over = JsonText.ParseObject(MeshLabAgent.Status(run.Id));
            Assert.AreEqual("done", over["state"]);
            Assert.AreEqual(true, over["ok"]);
            Assert.AreEqual(1L, ResultOf(over)["n"]);
            Assert.AreEqual("done with it", CommandRuns.Record(run.Id)["summary"], "its record outlives it");
            Assert.IsNull(CommandRuns.Current);
        }

        [Test]
        public void ACancelledRunSaysSoWithWhatItHadDone()
        {
            var run = CommandRuns.Start("test.job", Job(r => r.StartJob(new UiJob("Test").InSlices("Working", () => Frames(1000)),
                outcome => r.Answer("came half way", null, ok: outcome == UiJobOutcome.Done))), "");
            runs.Add(run.Id);

            MeshLabAgent.Cancel(run.Id);
            CollisionGenerateJobTests.Pump(UiJob.Current);

            var over = JsonText.ParseObject(MeshLabAgent.Status(run.Id));
            Assert.AreEqual("cancelled", over["state"]);
            Assert.AreEqual(false, over["ok"]);
            Assert.AreEqual("came half way", over["summary"]);
        }

        [Test]
        public void AQuestionIsAnsweredWithCancelAndTold()
        {
            bool agreed = true, told = false;
            int chosen = -1;
            string file = null;
            var run = CommandRuns.Start("test.job", Job(r => r.StartJob(new UiJob("Test").InSlices("Asking", () => Frames(1, () =>
            {
                agreed = UiDialogs.Ask("Overwrite the file?", "It is there already.", "Overwrite", "Cancel");
                told = UiDialogs.Ask("Saved", "The file is saved.", "OK");
                chosen = UiDialogs.Choose("Which?", "One of them.", "First", "Cancel", "Second");
                file = UiDialogs.SaveFile("Save", "", "a", "fbx");
            })), outcome => r.Answer("", null))), "");
            runs.Add(run.Id);
            if (!run.Over) CollisionGenerateJobTests.Pump(UiJob.Current);

            Assert.IsFalse(agreed);
            Assert.IsTrue(told, "a message has only its OK");
            Assert.AreEqual(1, chosen);
            Assert.AreEqual("", file);
            string questions = JsonText.Write(JsonText.ParseObject(MeshLabAgent.Status(run.Id))["questions"]);
            StringAssert.Contains("Overwrite the file?", questions);
            StringAssert.Contains("Which?", questions);
        }

        [Test]
        public void ARunTheEditorLeftUnfinishedSaysSo()
        {
            const string id = "20000101-000000-1";
            runs.Add(id);
            Directory.CreateDirectory(CommandRuns.Folder);
            File.WriteAllText(CommandRuns.FileOf(id), "{\"ok\": false, \"state\": \"running\", \"command\": \"prepare.apply\", \"progress\": {\"phase\": \"x\"}}");

            var answer = JsonText.ParseObject(MeshLabAgent.Status(id));

            Assert.AreEqual("failed", answer["state"]);
            StringAssert.Contains("it did not end", (string)answer["error"]);
            Assert.IsFalse(answer.ContainsKey("progress"));
        }

        [Test]
        public void ALongResultIsInTheFileAndInShortInTheAnswer()
        {
            string text = new string('x', CommandRuns.AnswerLength + 1);
            var run = CommandRuns.Start("test.long", Taking(), "");
            var longer = CommandRuns.Start("test.long", new MeshLabCommand("test.long", "", CommandEffect.ReadOnly, r => r.Answer("", text, brief: () => "x")), "");
            runs.Add(longer.Id);

            var answer = CommandRuns.Answer(longer);

            Assert.AreEqual(CommandState.Done, run.State);
            Assert.IsFalse(answer.ContainsKey("result"));
            Assert.AreEqual("x", answer["result_in_short"]);
            Assert.AreEqual(text, JsonText.ParseObject(File.ReadAllText((string)answer["file"]))["result"]);
        }

        // ── Prepare ──

        // A crate with the collision mesh a modeller gave it, and no collider yet.
        GameObject Crate(string name)
        {
            var crate = Cube(name);
            owned.Add(crate);
            Cube(name + "_COL").transform.SetParent(crate.transform, false);
            return crate;
        }

        static GameObject Cube(string name)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = name;
            Object.DestroyImmediate(cube.GetComponent<Collider>());
            return cube;
        }

        const string OnlyColliders = "\"recipe\": \"built-in\", \"only\": [\"Colliders\"]";

        [Test]
        public void APreviewChangesNothingAndItsApplyDoesWhatItShowed()
        {
            var crate = Crate("SM_CommandCrate");

            var preview = Asked("prepare.preview", "{\"models\": [\"scene:SM_CommandCrate\"], " + OnlyColliders + "}");

            Assert.AreEqual("done", preview["state"], Said(preview));
            var model = Rows(ResultOf(preview)["models"]).Single();
            Assert.AreEqual("would_change", model["outcome"], Said(preview));
            Assert.AreEqual("scene:SM_CommandCrate", model["model"]);
            Assert.AreEqual("left out of this run", ((Dictionary<string, object>)model["left_out"])["Prefab"]);
            Assert.AreEqual(0, crate.GetComponentsInChildren<Collider>(true).Length, "a preview changes nothing");
            StringAssert.Contains((string)preview["run"], (string)preview["next"]);

            var applied = Asked("prepare.apply", "{\"preview\": \"" + preview["run"] + "\"}");

            Assert.AreEqual("done", applied["state"], Said(applied));
            Assert.AreEqual(true, applied["ok"], Said(applied));
            Assert.AreEqual("applied", Rows(ResultOf(applied)["models"]).Single()["outcome"]);
            Assert.AreEqual(1, crate.GetComponentsInChildren<Collider>(true).Length);
            StringAssert.Contains("not saved", (string)applied["next"]);
        }

        [Test]
        public void AnObjectChangedSinceItsPreviewIsNotPrepared()
        {
            var crate = Crate("SM_CommandCrate");
            var preview = Asked("prepare.preview", "{\"models\": [\"scene:SM_CommandCrate\"], " + OnlyColliders + "}");
            Undo.RecordObject(crate.transform, "Move");
            crate.transform.localScale = Vector3.one * 2f;
            Undo.FlushUndoRecordObjects();

            var applied = Asked("prepare.apply", "{\"preview\": \"" + preview["run"] + "\"}");

            Assert.AreEqual("refused", applied["state"], Said(applied));
            StringAssert.Contains("changed since the preview", (string)applied["error"]);
            Assert.AreEqual(0, crate.GetComponentsInChildren<Collider>(true).Length);
        }

        [Test]
        public void TwoObjectsOfOnePathAreNotGuessedBetween()
        {
            Crate("SM_CommandCrate");
            Crate("SM_CommandCrate");

            var answer = Asked("prepare.preview", "{\"models\": [\"scene:SM_CommandCrate\"], " + OnlyColliders + "}");

            Assert.AreEqual("refused", answer["state"]);
            StringAssert.Contains("2 objects", (string)answer["error"]);
        }

        string CratePrefab()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", Path.GetFileName(Folder));
            string path = Folder + "/SM_CommandCrate.prefab";
            PrefabUtility.SaveAsPrefabAsset(Crate("SM_CommandCrate"), path);
            return path;
        }

        [Test]
        public void AFileIsNamedCopiedAndToldWhenItIsWritten()
        {
            string path = CratePrefab();
            string before = File.ReadAllText(path);

            var preview = Asked("prepare.preview", "{\"models\": [\"" + path + "\"], " + OnlyColliders + "}");
            CollectionAssert.AreEqual(new[] { path }, Rows(ResultOf(preview)["writes"]).Select(f => f["file"]), Said(preview));
            Assert.AreEqual(before, File.ReadAllText(path), "a preview writes nothing");

            var applied = Asked("prepare.apply", "{\"preview\": \"" + preview["run"] + "\"}");

            Assert.AreEqual(true, applied["ok"], Said(applied));
            CollectionAssert.Contains(Rows(ResultOf(applied)["files"]).Select(f => f["file"]).ToList(), path, Said(applied));
            Assert.AreEqual(1, AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentsInChildren<Collider>(true).Length);
            string copies = (string)((Dictionary<string, object>)ResultOf(applied)["copies"])["folder"];
            Assert.AreEqual(before, File.ReadAllText(Path.Combine(copies, "files", path)), "the copy is the file as it was");
            StringAssert.Contains(path, File.ReadAllText(Path.Combine(copies, "README.txt")));
        }

        [Test]
        public void AFileWrittenSinceItsPreviewStopsTheApply()
        {
            string path = CratePrefab();
            var preview = Asked("prepare.preview", "{\"models\": [\"" + path + "\"], " + OnlyColliders + "}");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

            var applied = Asked("prepare.apply", "{\"preview\": \"" + preview["run"] + "\"}");

            Assert.AreEqual("refused", applied["state"], Said(applied));
            Assert.AreEqual(0, AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentsInChildren<Collider>(true).Length);
        }

        [Test]
        public void AModelNoRecipeTakesIsTold()
        {
            Crate("CommandCrateOfNoRecipe");

            var preview = Asked("prepare.preview", "{\"models\": [\"scene:CommandCrateOfNoRecipe\"]}");

            Assert.AreEqual("no_recipe", Rows(ResultOf(preview)["models"]).Single()["outcome"], Said(preview));
            Assert.IsFalse(preview.ContainsKey("next") && ((string)preview["next"]).Contains("prepare.apply"), "there is nothing to apply");
        }

        [Test]
        public void AnInspectedModelSaysWhatItIsMadeOf()
        {
            Crate("SM_CommandCrate").transform.localScale = new Vector3(1f, 2f, 3f);

            var facts = ResultOf(Asked("model.inspect", "{\"model\": \"scene:SM_CommandCrate\"}"));

            Assert.AreEqual(12L, facts["triangles_of_the_first_level"]);
            var mesh = Rows(facts["meshes"]).Single();
            Assert.AreEqual("(root)", mesh["node"]);
            Assert.AreEqual(24L, mesh["vertices"]);
            Assert.AreEqual("SM_CommandCrate_COL", Rows(facts["collision_meshes"]).Single()["node"], "a collision mesh is no part of what is drawn");
            CollectionAssert.AreEqual(new object[] { 1L, 2L, 3L }, ((List<object>)facts["size"]).Select(n => Convert.ToInt64(n)));
        }

        // ── The instructions ──

        [Test]
        public void TheInstructionsArePutIntoTheProjectAndAnEditedCopyIsSeen()
        {
            string project = Path.Combine(Path.GetTempPath(), "MeshLabAgentSkill-" + Guid.NewGuid().ToString("N"));
            string source = Path.Combine(project, "source.md");
            Directory.CreateDirectory(project);
            try
            {
                File.WriteAllText(source, "one\ntwo\n");
                Assert.AreEqual(AgentSkill.State.Missing, AgentSkill.StateIn(project, source));
                Assert.IsNull(AgentSkill.Install(project, source));
                Assert.AreEqual(AgentSkill.State.Current, AgentSkill.StateIn(project, source));
                string copy = Path.Combine(project, AgentSkill.Folders[1], "SKILL.md");
                File.WriteAllText(copy, "one\r\ntwo\r\n");
                Assert.AreEqual(AgentSkill.State.Current, AgentSkill.StateIn(project, source), "other line ends are no edit");
                File.WriteAllText(copy, "one\ntwo\nthree\n");
                Assert.AreEqual(AgentSkill.State.Differs, AgentSkill.StateIn(project, source));
                Assert.IsNull(AgentSkill.Install(project, source));
                Assert.AreEqual("one\ntwo\n", File.ReadAllText(copy));
            }
            finally { Directory.Delete(project, true); }
        }
    }
}
