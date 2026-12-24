// UnityCliCommandsTests.cs — Mesh Lab's commands in the Unity CLI's list (Editor/UnityCli) say what the catalogue says: every
// command under its name, every argument with its default, what changes files marked so. That assembly is there only in a
// project with com.unity.pipeline, so it is read by its attributes and never named; without the package these are ignored.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class UnityCliCommandsTests
    {
        const string AssemblyName = "SashaRX.UnityMeshLab.UnityCli.Editor";

        // The CLI's own: how long a call waits, and the consent a program has to say it has.
        static readonly string[] ofTheCli = { "timeout", "confirm" };
        // Commands about a run, which MeshLabAgent has as Status and Cancel.
        static readonly string[] aboutARun = { "status", "wait", "cancel" };

        sealed class Declared
        {
            internal string name, group, description, effect;
            internal Dictionary<string, (ParameterInfo parameter, string about, bool required)> arguments;
        }

        static object Named(CustomAttributeData attribute, string name) => attribute.NamedArguments.Where(a => a.MemberName == name).Select(a => a.TypedValue.Value).FirstOrDefault();

        static List<Declared> All()
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == AssemblyName);
            if (assembly == null) Assert.Ignore("com.unity.pipeline is not in this project: Editor/UnityCli is not compiled.");
            var found = new List<Declared>();
            foreach (var method in assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)))
            {
                var attribute = method.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.Name == "CliGroupCommandAttribute");
                if (attribute == null) continue;
                var effect = attribute.NamedArguments.First(a => a.MemberName == "Effect").TypedValue;
                found.Add(new Declared
                {
                    group = (string)attribute.ConstructorArguments[0].Value,
                    description = (string)attribute.ConstructorArguments[1].Value,
                    name = (string)Named(attribute, "Name"),
                    effect = Enum.GetName(effect.ArgumentType, effect.Value),
                    arguments = method.GetParameters().Select(p => (p, given: p.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.Name == "CliArgAttribute")))
                        .Where(p => p.given != null)
                        .ToDictionary(p => (string)p.given.ConstructorArguments[0].Value,
                            p => (p.p, (string)p.given.ConstructorArguments[1].Value, Named(p.given, "Required") is true)),
                });
            }
            return found;
        }

        static string NameOf(MeshLabCommand command) => command.Id == CommandCatalogue.HelpId ? "describe" : command.Id.Replace('.', '_');

        [Test]
        public void EveryCommandOfTheCatalogueIsInTheUnityCli_AndNoOther()
        {
            var all = All();
            CollectionAssert.AreEquivalent(CommandCatalogue.All.Select(NameOf).Concat(aboutARun), all.Select(c => c.name));
            foreach (var command in all)
            {
                Assert.AreEqual("meshlab", command.group, command.name);
                Assert.Greater(command.description.Length, 30, command.name);
            }
        }

        [Test]
        public void ItsArgumentsAreTheCataloguesWithTheirDefaults()
        {
            var all = All().ToDictionary(c => c.name);
            foreach (var command in CommandCatalogue.All)
            {
                var declared = all[NameOf(command)];
                CollectionAssert.AreEquivalent(command.Parameters.Select(p => p.Name), declared.arguments.Keys.Except(ofTheCli), command.Id);
                foreach (var parameter in command.Parameters)
                {
                    string which = $"{command.Id} {parameter.Name}";
                    var (given, about, required) = declared.arguments[parameter.Name];
                    Assert.Greater(about.Length, 5, which);
                    Assert.AreEqual(parameter.Required, required, which);
                    Assert.AreEqual(TypeOf(parameter.Value), given.ParameterType, which);
                    Assert.AreEqual(!parameter.Required, given.HasDefaultValue, which);
                    if (given.HasDefaultValue) Assert.AreEqual(parameter.Default ?? Nothing(parameter.Value), Plain(given.DefaultValue), which);
                }
            }
        }

        [Test]
        public void WhatChangesFilesIsMarkedAndAsksForConsent_AndWhatTakesTimeHasATimeout()
        {
            var all = All().ToDictionary(c => c.name);
            foreach (var command in CommandCatalogue.All)
            {
                var declared = all[NameOf(command)];
                Assert.AreEqual(command.Effect == CommandEffect.ReadOnly, declared.effect == "ReadOnly", command.Id);
                Assert.AreEqual(command.Effect == CommandEffect.WritesFiles, declared.effect == "Destructive", command.Id);
                Assert.AreEqual(command.Effect == CommandEffect.WritesFiles, declared.arguments.ContainsKey("confirm"), command.Id);
                Assert.AreEqual(command.TakesTime, declared.arguments.ContainsKey("timeout"), command.Id);
            }
            Assert.IsFalse((bool)all["prepare_apply"].arguments["confirm"].parameter.DefaultValue);
        }

        static Type TypeOf(CommandValue value) => value == CommandValue.Flag ? typeof(bool) : value == CommandValue.Whole ? typeof(int) : typeof(string);

        // What stands for "not given" where a command line has no other word for it (FlatArguments leaves it out).
        static object Nothing(CommandValue value) => value == CommandValue.Whole ? (object)0L : "";

        static object Plain(object value) => value is int whole ? (long)whole : value;

        [TestCase("", null)]
        [TestCase("  ", null)]
        [TestCase(";", new string[0])]
        [TestCase("[]", new string[0])]
        [TestCase("Assets/A.fbx", new[] { "Assets/A.fbx" })]
        [TestCase("Assets/A, B.fbx; scene:Props/SM_C ;", new[] { "Assets/A, B.fbx", "scene:Props/SM_C" })]
        [TestCase("[\"Assets/A;B.fbx\", \"LOD\"]", new[] { "Assets/A;B.fbx", "LOD" })]
        [TestCase("[Old] Chair", new[] { "[Old] Chair" })]
        public void AListComesInOneValue(string value, string[] texts)
        {
            var given = JsonText.ParseObject(new FlatArguments().Texts("models", value).Json);
            Assert.AreEqual(texts != null, given.ContainsKey("models"));
            if (texts != null) CollectionAssert.AreEqual(texts, (List<object>)given["models"]);
        }

        [Test]
        public void AnAnswerSaysWhatToDoNextInTheCallersWords()
        {
            var line = new CommandWay { Name = id => id.Replace('.', '_'), Call = (id, arguments) => $"unity {id} {arguments}", Status = run => $"wait {run}", Cancel = run => $"cancel {run}", HowToRun = new[] { "by unity" } };
            StringAssert.EndsWith("unity help {\"command\": \"prepare_preview\"} tells what it takes.", CommandRuns.Start("prepare.preview", "{\"model\": \"Assets/A.fbx\"}", line).Error);
            StringAssert.Contains("did you mean prepare_preview?", CommandRuns.Start("prepare.prevew", "", line).Error);
            StringAssert.Contains("did you mean prepare.preview?", CommandRuns.Start("prepare.prevew", "").Error);

            foreach (var command in CommandCatalogue.All)
                StringAssert.DoesNotContain("MeshLabAgent", JsonText.Write(CommandCatalogue.Described(command, line)), command.Id);
            var help = JsonText.Write(CommandRuns.Answer(CommandRuns.Start(CommandCatalogue.HelpId, "", line)));
            StringAssert.Contains("by unity", help);
            StringAssert.DoesNotContain("MeshLabAgent", help);
        }

        [TestCase("model.inspect", "{\"model\": \"Assets/prepare.preview.fbx\"}", "There is no asset at 'Assets/prepare.preview.fbx': models_find lists the models.")]
        [TestCase("model.validate", "{\"models\": [\"Assets/models.find.fbx\"]}", "There is no asset at 'Assets/models.find.fbx': models_find lists the models.")]
        [TestCase("prepare.apply", "{\"preview\": \"none\"}", "There is no run 'none': make a preview first (prepare_preview) and give its run.")]
        [TestCase("guide.read", "{\"page\": \"prepare.apply\"}", "The guide has no page 'prepare.apply'")]
        [TestCase("guide.read", "{\"page\": \"prepare.apply\"}", "Without a page, guide_read lists them.")]
        public void AnErrorNamesCommandsInTheCallersWords_AndWhatTheCallerNamedAsItStands(string command, string arguments, string said)
        {
            var line = new CommandWay { Name = id => id.Replace('.', '_'), Call = (id, given) => id, Status = run => run, Cancel = run => run, HowToRun = new string[0] };
            StringAssert.Contains(said, CommandRuns.Start(command, arguments, line).Error);
        }

        [Test]
        public void WhatSaysNothingIsLeftOut_AndAZeroIsANumber()
        {
            var given = JsonText.ParseObject(new FlatArguments().Text("recipe", " ").Text("name", " SM_* ").Whole("lod_count", null).Whole("limit", 0).Flag("selection", false).Json);
            CollectionAssert.AreEquivalent(new[] { "name", "limit", "selection" }, given.Keys);
            Assert.AreEqual("SM_*", given["name"]);
            Assert.AreEqual(0L, given["limit"]);
        }
    }
}
