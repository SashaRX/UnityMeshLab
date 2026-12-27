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

namespace SashaRX.MeshLab.Tests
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
            // The pages named as examples of a page's name.
            string about = CommandCatalogue.Find("guide.read").Parameters.Single(p => p.Name == "page").About;
            foreach (string page in Regex.Match(about, "as (prepare.*)[.]").Groups[1].Value.Split(new[] { ", ", " or " }, StringSplitOptions.None))
                Assert.IsTrue(File.Exists(Path.Combine(GuideLibrary.Root, "en", page + ".md")), page);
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

        [Test]
        public void ACommandIsItsIdInTheAnswer_HoweverItWasTyped()
            => Assert.AreEqual("prepare.recipes", Asked(" Prepare.Recipes ", "")["command"]);

        [TestCase("prepare.previw", "", "did you mean prepare.preview?")]
        [TestCase("prepare.preview", "{\"models\": [}", "line 1")]
        [TestCase("prepare.preview", "", "No model is named")]
        [TestCase("prepare.preview", "{\"models\": [\"Assets/There/Is/None.fbx\"]}", "There is no asset at 'Assets/There/Is/None.fbx'")]
        [TestCase("prepare.preview", "{\"models\": [\"scene:There/Is/None\"]}", "No open scene has an object")]
        [TestCase("prepare.preview", "{\"models\": [\"Assets\"], \"only\": [\"LOD\"], \"with\": [\"UV2\"]}", "give it alone")]
        [TestCase("prepare.preview", "{\"models\": [\"Assets\"], \"recipe\": \"There is none\"}", "There is no recipe")]
        [TestCase("prepare.preview", "{\"models\": [\"Assets\"], \"only\": []}", "or leave only out, which means the recipe's steps")]
        [TestCase("prepare.apply", "{\"preview\": \"../../ProjectSettings/x\"}", "There is no run")]
        [TestCase("models.find", "{\"folder\": \"Assets/There/Is/None\"}", "There is no folder")]
        [TestCase("models.find", "{\"limit\": 0}", "it takes 1 to 5000")]
        public void WhatCannotRunIsRefusedWithTheReason(string command, string arguments, string reason)
        {
            var answer = Asked(command, arguments);

            Assert.AreEqual("refused", answer["state"], Said(answer));
            Assert.IsFalse((bool)answer["ok"]);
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
            Assert.IsTrue((bool)over["ok"]);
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

            StringAssert.Contains("asked to stop", (string)JsonText.ParseObject(MeshLabAgent.Cancel(run.Id))["next"], "the stop was heard");
            CollisionGenerateJobTests.Pump(UiJob.Current);

            var over = JsonText.ParseObject(MeshLabAgent.Status(run.Id));
            Assert.AreEqual("cancelled", over["state"]);
            Assert.IsFalse((bool)over["ok"]);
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
            StringAssert.DoesNotContain("README", (string)answer["error"], "it had copied nothing");

            Directory.CreateDirectory(CommandRuns.CopiesOf(id));
            StringAssert.Contains(CommandRuns.CopiesOf(id), (string)JsonText.ParseObject(MeshLabAgent.Status(id))["error"], "the way back is told");
        }

        [Test]
        public void TheRecordAnApplyIsMadeFromAndRecentCopiesAreNotCleanedUp()
        {
            const string id = "19990101-000000-1";
            Directory.CreateDirectory(CommandRuns.Folder);
            var young = new List<string>();
            // Older by name than every run there is, and one over the number that is kept of each.
            for (int i = 0; i <= CommandRuns.RecordsKept; i++) young.Add(FormattableString.Invariant($"20000101-{i:000000}-1"));
            runs.Add(id);
            runs.AddRange(young);
            foreach (string run in young.Prepend(id)) File.WriteAllText(CommandRuns.FileOf(run), "{}");
            foreach (string run in young.Take(CommandRuns.CopiesKept + 1).Prepend(id)) Directory.CreateDirectory(CommandRuns.CopiesOf(run));
            Directory.SetLastWriteTimeUtc(CommandRuns.CopiesOf(id), DateTime.UtcNow.AddDays(-CommandRuns.CopiesKeptDays - 1));

            CommandRuns.DropOld(id);

            Assert.IsTrue(File.Exists(CommandRuns.FileOf(id)), "the preview that is being carried out");
            Assert.IsFalse(File.Exists(CommandRuns.FileOf(young[0])), "the oldest of the others goes");
            Assert.IsFalse(Directory.Exists(CommandRuns.CopiesOf(id)), "old copies past the number kept go");
            Assert.IsTrue(Directory.Exists(CommandRuns.CopiesOf(young[0])), "copies of the last days stay, however many");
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
            Assert.Less(answer.Keys.ToList().IndexOf("file"), answer.Keys.ToList().IndexOf("result_in_short"), "the file is named before what may be cut off");
        }

        [Test]
        public void AListInShortSaysHowManyItLeavesOut()
        {
            object rows = Enumerable.Range(0, PrepareAnswers.RowsInShort + 5).Select(i => (object)i).ToList();

            var cut = PrepareAnswers.Cut(new Dictionary<string, object> { ["writes"] = rows, ["also"] = new List<object> { "x" } });

            Assert.AreEqual(PrepareAnswers.RowsInShort, ((List<object>)cut["writes"]).Count);
            Assert.AreEqual(5, cut["writes_left_out"]);
            Assert.IsFalse(cut.ContainsKey("also_left_out"));

            cut = PrepareAnswers.Cut(new Dictionary<string, object> { ["meshes"] = rows, ["meshes_left_out"] = 40 });
            Assert.AreEqual(45, cut["meshes_left_out"], "those the result itself leaves out are among them");
        }

        [Test]
        public void ABatchCallThatQuitsItselfIsSeen()
        {
            Assert.IsTrue(MeshLabAgent.Quits(new[] { "Unity", "-batchmode", "-Quit" }));
            Assert.IsFalse(MeshLabAgent.Quits(new[] { "Unity", "-batchmode", "-quitTimeout", "600" }));
        }

        // ── What a preview named, held against the plan made again and against what was done ──

        static PreparePromise Promise(string subject, string message = "made", string step = "Materials", string check = "Material", string details = "")
            => new PreparePromise(step, subject, check, message, details);

        static List<string> NotKept(IEnumerable<PreparePromise> promises, bool follows, params PrepareLine[] report)
            => PreparePromise.NotKept(promises, report, follows).Select(n => $"{n.promise.subject}: {n.because}").ToList();

        static PrepareLine Line(PrepareLevel level, string subject, string message = "", string check = "Material") => new PrepareLine(level, subject, check, message);

        [Test]
        public void APlanThatSaysAnythingElseIsAnotherPlan()
        {
            var then = new[] { Promise("'A'"), Promise("'B'", "to 'Assets/B.mat'") };

            Assert.IsNull(PreparePromise.Differs(then, then.Reverse()), "the order is none of it");
            StringAssert.Contains("no longer Materials: 'B': to 'Assets/B.mat'", PreparePromise.Differs(then, new[] { then[0], Promise("'B'", "to 'Assets/Other/B.mat'") }));
            StringAssert.Contains("now also Materials: 'C'", PreparePromise.Differs(then, then.Append(Promise("'C'"))));
            Assert.IsNotNull(PreparePromise.Differs(then, then.Append(then[0])), "the same said twice is one change more");
            Assert.IsNotNull(PreparePromise.Differs(new[] { Promise("'A'", details: "scale: 1 to 2") }, new[] { Promise("'A'", details: "scale: 1 to 3") }));
            Assert.IsNull(PreparePromise.Differs(then, then.Select(p => PreparePromise.From(JsonText.ParseObject(JsonText.Write(p.Kept())))).ToList()), "as its record gives it back");
        }

        [Test]
        public void EveryPromiseIsLookedForInWhatWasDone()
        {
            var promises = new[] { Promise("'A'"), Promise("'B'") };

            CollectionAssert.IsEmpty(NotKept(promises, false, Line(PrepareLevel.Changed, "'A'"), Line(PrepareLevel.Changed, "'B'")));
            CollectionAssert.AreEqual(new[] { "'B': it is read-only" },
                NotKept(promises, false, Line(PrepareLevel.Changed, "'A'"), Line(PrepareLevel.Warning, "'B'", "it is read-only")), "one of two is not all");
            CollectionAssert.AreEqual(new[] { "'A': ", "'B': " }, NotKept(promises, false), "a change of the model's file nothing is said of was not made");
            CollectionAssert.IsEmpty(NotKept(promises, false, Line(PrepareLevel.Changed, "'A'"), Line(PrepareLevel.Changed, "'B_LOD0'")), "renamed by a step before it");
            CollectionAssert.AreEqual(new[] { "'A': 'Model': the file is locked", "'B': 'Model': the file is locked" },
                NotKept(promises, false, Line(PrepareLevel.Warning, "'Model'", "the file is locked", "Fix")), "the step's own reason, with what it is about");
            CollectionAssert.AreEqual(new[] { "'B': left in the file: a scene uses it" },
                NotKept(promises, false, Line(PrepareLevel.Changed, "'A'"), Line(PrepareLevel.Unchanged, "'B'", "left in the file: a scene uses it")), "what stayed is no warning to every step");
        }

        [Test]
        public void AMaterialsPromiseGoesWithItsSlotAndStandsWhenNoSlotWasLookedAt()
        {
            var promises = new[] { Promise("'A'"), Promise("'B'") };
            List<string> Open(params PrepareLine[] report) => NotKept(PreparePromise.OfSlots(promises, report, "'Assets/M.fbx'"), false, report);

            CollectionAssert.IsEmpty(Open(Line(PrepareLevel.Changed, "'A'")), "Fix took the slot B out of the file");
            CollectionAssert.IsEmpty(Open(Line(PrepareLevel.Unchanged, "'Assets/M.fbx'", "the model has no materials")), "and both of them");
            CollectionAssert.AreEqual(new[] { "'B': no such material" }, Open(Line(PrepareLevel.Changed, "'A'"), Line(PrepareLevel.Warning, "'B'", "no such material")));
            CollectionAssert.AreEqual(new[] { $"'A': {MaterialStep.NoneImported}", $"'B': {MaterialStep.NoneImported}" },
                Open(Line(PrepareLevel.Unchanged, "'Assets/M.fbx'", MaterialStep.NoneImported)), "the preset before it switched the materials off");
            Assert.AreEqual(2, Open(Line(PrepareLevel.Warning, "'Assets/M.fbx'", "legacy location")).Count);
        }

        [Test]
        public void AStepOnTheChangedModelIsHeldToWhatWasLeftToDo()
        {
            var meshes = Enumerable.Range(1, 5).Select(i => Promise($"'Part{i}'", step: "Colliders", check: "Collider")).ToList();
            var one = Line(PrepareLevel.Changed, "'Chair_COL'", check: "Collider");

            CollectionAssert.IsEmpty(NotKept(meshes, true, one), "the Collision step before it joined the five into one");
            CollectionAssert.IsEmpty(NotKept(meshes, true), "another target of the run made the prefab");
            Assert.AreEqual(1, NotKept(meshes, true, one, Line(PrepareLevel.Warning, "'Foot_COL'", "no volume", "Collider")).Count, "a reason speaks for one of them");
            CollectionAssert.IsEmpty(NotKept(meshes.Take(1), true, one, Line(PrepareLevel.Warning, "'Part1'", "no surface", "Surface")), "a warning of another check is not about the collider");
            CollectionAssert.IsEmpty(NotKept(meshes.Take(1), true, Line(PrepareLevel.Unchanged, "'Part1'", "has its MeshCollider", "Collider"), Line(PrepareLevel.Warning, "'Part9'", "no volume", "Collider")),
                "what was promised is there already, and the warning is about another");
            CollectionAssert.AreEqual(new[] { "'Part1': disabled" }, NotKept(meshes.Take(1), true, one, Line(PrepareLevel.Warning, "'Part1'", "disabled", "Collider")));
        }

        [Test]
        public void ALongLogIsCutInTheAnswerAndWholeInTheRecord()
        {
            var run = CommandRuns.Start("test.job", Job(r => r.StartJob(new UiJob("Test").InSlices("Working", () => Warnings(15)),
                outcome => r.Answer("done with it", null))), "");
            runs.Add(run.Id);
            if (UiJob.Current != null) CollisionGenerateJobTests.Pump(UiJob.Current);

            var answer = JsonText.ParseObject(MeshLabAgent.Status(run.Id));
            Assert.AreEqual(10, ((List<object>)answer["log"]).Count);
            // A loaded computer may add the job's own line about a slow step to the fifteen.
            var whole = (List<object>)CommandRuns.Record(run.Id)["log"];
            Assert.AreEqual(15, whole.Count(line => JsonText.Write(line).Contains("warning ")));
            Assert.AreEqual((long)whole.Count - 10, answer["log_left_out"]);
            Assert.Less(answer.Keys.ToList().IndexOf("file"), answer.Keys.ToList().IndexOf("log"), "the file is named before what may be cut off");
            StringAssert.DoesNotContain("the answer says it", Said(CommandRuns.Record(run.Id)));
        }

        static IEnumerator<float> Warnings(int count)
        {
            CommandRun.ToConsole(() => Debug.LogWarning("the answer says it"));
            for (int i = 0; i < count; i++) Debug.LogWarning($"warning {i}");
            yield return 1f;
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

            var none = Asked("prepare.apply", "{\"preview\": \"" + preview["run"] + "\", \"models\": []}");
            Assert.AreEqual("refused", none["state"], "no model named is not every model");
            StringAssert.Contains("models is an empty list: name at least one, or leave models out, which means all of the preview's.", (string)none["error"]);
            Assert.AreEqual(0, crate.GetComponentsInChildren<Collider>(true).Length);

            var applied = Asked("prepare.apply", "{\"preview\": \"" + preview["run"] + "\"}");

            Assert.AreEqual("done", applied["state"], Said(applied));
            Assert.IsTrue((bool)applied["ok"], Said(applied));
            Assert.AreEqual("applied", Rows(ResultOf(applied)["models"]).Single()["outcome"]);
            Assert.AreEqual(1, crate.GetComponentsInChildren<Collider>(true).Length);
            StringAssert.Contains("not saved", (string)applied["next"]);
        }

        // All else, including the number, still matches. Only the session differs or predates the marker.
        [TestCase(true)]
        [TestCase(false)]
        public void AScenePreviewRequiresThisEditorSession(bool legacy)
        {
            var crate = Crate("SM_CommandCrate");
            var preview = Asked("prepare.preview", "{\"models\": [\"scene:SM_CommandCrate\"], " + OnlyColliders + "}");
            Assert.AreEqual("done", preview["state"], Said(preview));
            string path = CommandRuns.FileOf((string)preview["run"]);
            var record = JsonText.ParseObject(File.ReadAllText(path));
            var kept = (Dictionary<string, object>)record["kept"];
            Assert.IsTrue(Guid.TryParseExact((string)kept["scene_session"], "N", out _));
            if (legacy) kept.Remove("scene_session");
            else kept["scene_session"] = Guid.Empty.ToString("N");
            File.WriteAllText(path, JsonText.Write(record));

            var result = Asked("prepare.apply", "{\"preview\": \"" + preview["run"] + "\"}");
            Assert.AreEqual("refused", result["state"], Said(result));
            StringAssert.Contains("editor session", (string)result["error"]);
            Assert.AreEqual(0, crate.GetComponentsInChildren<Collider>(true).Length);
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

            Assert.IsTrue((bool)applied["ok"], Said(applied));
            CollectionAssert.Contains(Rows(ResultOf(applied)["files"]).Select(f => f["file"]).ToList(), path, Said(applied));
            Assert.AreEqual(1, AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentsInChildren<Collider>(true).Length);
            string copies = (string)((Dictionary<string, object>)ResultOf(applied)["copies"])["folder"];
            Assert.AreEqual(before, File.ReadAllText(Path.Combine(copies, "files", path)), "the copy is the file as it was");
            StringAssert.Contains(path, File.ReadAllText(Path.Combine(copies, "README.txt")));
            Assert.AreEqual("written", Rows(ResultOf(applied)["files"]).Single(f => (string)f["file"] == path)["what"]);
        }

        [Test]
        public void AnotherPlanThanThePreviewsIsNotCarriedOut()
        {
            string path = CratePrefab();
            var preview = Asked("prepare.preview", "{\"models\": [\"" + path + "\"], " + OnlyColliders + "}");
            string record = CommandRuns.FileOf((string)preview["run"]);
            // As if a material, a setting or an open scene had changed what a step does since: nothing the files tell.
            var kept = JsonText.ParseObject(File.ReadAllText(record));
            Rows(Rows(((Dictionary<string, object>)kept["kept"])["targets"]).Single()["plan"]).First()["message"] = "something else";
            File.WriteAllText(record, JsonText.Write(kept));

            var applied = Asked("prepare.apply", "{\"preview\": \"" + preview["run"] + "\"}");

            Assert.AreEqual("refused", applied["state"], Said(applied));
            StringAssert.Contains("No longer Colliders", (string)applied["error"]);
            Assert.AreEqual(0, AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentsInChildren<Collider>(true).Length);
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
            StringAssert.Contains("1 model is taken by no recipe", (string)preview["summary"]);
        }

        [Test]
        public void AnApplyNamesTheModelsItsPreviewLeavesOut()
        {
            Crate("SM_CommandCrate");
            Crate("CommandCrateOfNoRecipe");
            var preview = Asked("prepare.preview", "{\"models\": [\"scene:SM_CommandCrate\", \"scene:CommandCrateOfNoRecipe\"], \"only\": [\"Colliders\"]}");
            if ((string)Rows(ResultOf(preview)["models"]).First()["outcome"] == "no_recipe") Assert.Ignore("No recipe of this project takes SM_ models.");

            var applied = Asked("prepare.apply", "{\"preview\": \"" + preview["run"] + "\"}");

            Assert.AreEqual("scene:CommandCrateOfNoRecipe", Rows(ResultOf(applied)["left_out_of_the_preview"]).Single()["model"], Said(applied));
            StringAssert.Contains("1 model of the preview left out", (string)applied["summary"]);
        }

        [Test]
        public void AnObjectWithASlashInItsNameIsFound()
        {
            Crate("SM_Crate/Half");
            Cube("Lid/Top").transform.SetParent(owned[0] is GameObject crate ? crate.transform : null, false);

            Assert.IsNotNull(CommandTargets.InScenes("SM_Crate/Half", CommandTargets.AnotherName, out _));
            Assert.AreEqual("Lid/Top", CommandTargets.InScenes("SM_Crate/Half/Lid/Top", CommandTargets.AnotherName, out string problem)?.name, problem);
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
            var size = (Dictionary<string, object>)facts["size"];
            CollectionAssert.AreEqual(new[] { 1L, 2L, 3L }, new[] { "x", "y", "z" }.Select(axis => Convert.ToInt64(size[axis])));
            Assert.IsFalse(facts.ContainsKey("first_level"));
        }

        [Test]
        public void AFileOfOneLaterLevelIsMeasuredByIt()
        {
            var crate = new GameObject("SM_CommandCrate");
            owned.Add(crate);
            Cube("SM_CommandCrate_LOD2").transform.SetParent(crate.transform, false);
            // A collider's mesh that nothing draws, as a prepared prefab has it.
            crate.AddComponent<MeshCollider>().sharedMesh = crate.GetComponentInChildren<MeshFilter>().sharedMesh;

            var facts = ResultOf(Asked("model.inspect", "{\"model\": \"scene:SM_CommandCrate\"}"));

            Assert.AreEqual(12L, facts["triangles_of_the_first_level"]);
            Assert.AreEqual(2L, facts["first_level"]);
            Assert.IsFalse((bool)Rows(facts["collision_meshes"]).Single()["convex"]);
        }

        [Test]
        public void AQuadIsTwoTriangles()
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.one, Vector3.up } };
            owned.Add(mesh);
            mesh.SetIndices(new[] { 0, 3, 2, 1 }, MeshTopology.Quads, 0);

            Assert.AreEqual(2, MeshFaces.TriangleCount(mesh));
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
                string other = Path.Combine(project, AgentSkill.Folders[0], "SKILL.md");
                File.Delete(other);
                Assert.AreEqual(AgentSkill.State.Differs, AgentSkill.StateIn(project, source), "the edited copy is what would be written over");
                Assert.IsNull(AgentSkill.Install(project, source));
                Assert.AreEqual("one\ntwo\n", File.ReadAllText(copy));
            }
            finally { Directory.Delete(project, true); }
        }
    }
}
