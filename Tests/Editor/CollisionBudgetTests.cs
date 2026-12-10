using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A model's triangle limit over the parts of its collider: the proxies give, one step of tolerance at a
    // time, the one that gives the most for the distance it adds first; what cannot give counts as it is, and
    // a limit that cannot be met is said.
    public class CollisionBudgetTests
    {
        // Blocks in a row, the gaps a little wider than twice the tolerance: a box each, and one box for them
        // all once the tolerance is loosened by a third or so.
        static CollisionBudget.Part Row(int blocks, float scale = 1f)
        {
            var points = new List<Vector3>();
            var indices = new List<int>();
            for (int i = 0; i < blocks; i++)
                CollisionTestShapes.AddBox(points, indices, new Vector3(i * 1.4f, 0, 0) * scale, new Vector3(i * 1.4f + 1, 1, 1) * scale);
            var part = new CollisionBudget.Part { positions = points.ToArray(), indices = indices.ToArray(), settings = CollisionProxy.Settings.Default };
            part.proxy = CollisionProxy.Build(part.positions, part.indices, part.settings);
            Assert.That(part.proxy.ok, Is.True, part.proxy.error);
            Assert.That(part.proxy.triangles, Is.EqualTo(blocks * 12));
            return part;
        }

        static CollisionBudget.Part Fixed(int triangles) => new CollisionBudget.Part { triangles = triangles };

        [Test]
        public void WithinTheLimit_OrWithNoLimit_NothingIsLoosened()
        {
            foreach (int limit in new[] { 0, 72, 500 })
            {
                var parts = new[] { Row(6) };
                var made = parts[0].proxy;
                var result = CollisionBudget.Fit(limit, parts);
                Assert.That(result.before, Is.EqualTo(72));
                Assert.That(result.after, Is.EqualTo(72));
                Assert.That(result.loosened, Is.EqualTo(0));
                Assert.That(result.Over, Is.False);
                Assert.That(parts[0].proxy, Is.SameAs(made));
                Assert.That(parts[0].loosened, Is.False);
            }
        }

        [Test]
        public void OverTheLimit_AProxyIsLoosened_AndItsResultSaysHowFar()
        {
            var parts = new[] { Row(6), Fixed(30) };
            var result = CollisionBudget.Fit(60, parts);
            Assert.That(result.before, Is.EqualTo(102));
            Assert.That(result.after, Is.EqualTo(42));
            Assert.That(result.loosened, Is.EqualTo(1));
            Assert.That(result.Over, Is.False);
            Assert.That(parts[0].loosened, Is.True);
            Assert.That(parts[0].proxy.triangles, Is.EqualTo(12));
            // No further than the step that was enough.
            Assert.That(parts[0].proxy.raisedTo, Is.GreaterThan(parts[0].proxy.tolerance * 1.1f));
            Assert.That(parts[0].proxy.raisedTo, Is.LessThanOrEqualTo(parts[0].proxy.tolerance * 1.5f));
        }

        [Test]
        public void OnlyAsManyPartsAreLoosenedAsTheLimitNeeds_TheOneThatGivesMostForItsDistanceFirst()
        {
            // The same row twice, the second ten times the size: a step of its tolerance is ten times as far
            // for the same triangles, so the small one gives first, and it is enough.
            var parts = new[] { Row(6, 10f), Row(6) };
            var result = CollisionBudget.Fit(100, parts);
            Assert.That(result.before, Is.EqualTo(144));
            Assert.That(result.after, Is.EqualTo(84));
            Assert.That(result.loosened, Is.EqualTo(1));
            Assert.That(parts[0].loosened, Is.False);
            Assert.That(parts[1].loosened, Is.True);

            // A limit one part alone cannot meet takes both.
            parts = new[] { Row(6, 10f), Row(6) };
            result = CollisionBudget.Fit(30, parts);
            Assert.That(result.after, Is.EqualTo(24));
            Assert.That(result.loosened, Is.EqualTo(2));
        }

        [Test]
        public void ThePartsStepsAreKept_AndAFitUnderAnotherLimitTakesThem_ComingToWhatAFreshFitComesTo()
        {
            var first = new[] { Row(6), Fixed(30) };
            CollisionBudget.Fit(60, first);
            var steps = first[0].steps;
            Assert.That(steps, Is.Not.Null);
            Assert.That(System.Array.FindAll(steps, s => s != null), Is.Not.Empty);

            // The same part again, its steps given: nothing is built, every step is the one kept.
            var again = new[] { Row(6), Fixed(30) };
            again[0].steps = steps;
            var result = CollisionBudget.Fit(50, again);
            for (int i = 0; i < steps.Length; i++)
                if (steps[i] != null) Assert.That(again[0].steps[i], Is.SameAs(steps[i]));
            Assert.That(again[0].proxy, Is.SameAs(System.Array.Find(steps, s => s == again[0].proxy)));

            var fresh = new[] { Row(6), Fixed(30) };
            var freshResult = CollisionBudget.Fit(50, fresh);
            Assert.That(result.after, Is.EqualTo(freshResult.after));
            Assert.That(again[0].proxy.triangles, Is.EqualTo(fresh[0].proxy.triangles));
            Assert.That(again[0].proxy.raisedTo, Is.EqualTo(fresh[0].proxy.raisedTo));
        }

        [Test]
        public void ALimitThatCannotBeMet_IsSaid_AndThePartsAreAsLooseAsTheyGo()
        {
            var parts = new[] { Row(6), Fixed(30) };
            var result = CollisionBudget.Fit(20, parts);
            Assert.That(result.after, Is.EqualTo(42));
            Assert.That(result.Over, Is.True);
            Assert.That(parts[0].proxy.triangles, Is.EqualTo(12));

            // Nothing that can give: the parts stay as they were made.
            parts = new[] { Fixed(30), Fixed(40) };
            result = CollisionBudget.Fit(20, parts);
            Assert.That(result.after, Is.EqualTo(70));
            Assert.That(result.loosened, Is.EqualTo(0));
            Assert.That(result.Over, Is.True);
        }

        [Test]
        public void AProxyAlreadyRaisedByItsOwnLimit_GivesOnlyWhatIsLeft()
        {
            var part = Row(6);
            part.settings.maxTriangles = 36;
            part.proxy = CollisionProxy.Build(part.positions, part.indices, part.settings);
            Assert.That(part.proxy.raisedTo, Is.EqualTo(part.proxy.tolerance * 1.5f).Within(1e-5f));
            Assert.That(part.proxy.triangles, Is.EqualTo(12));
            var made = part.proxy;
            var parts = new[] { part, Fixed(30) };
            var result = CollisionBudget.Fit(40, parts);
            // One box already: a step further gives nothing, and the model stays over.
            Assert.That(result.after, Is.EqualTo(42));
            Assert.That(result.loosened, Is.EqualTo(0));
            Assert.That(result.Over, Is.True);
            Assert.That(parts[0].proxy, Is.SameAs(made));
        }

        [Test]
        public void AProxyMadeWithItsToleranceLoosened_IsTheOneTheLimitWouldHaveRaisedItTo()
        {
            var part = Row(6);
            var settings = part.settings;
            settings.loosen = 1.5f;
            var loosened = CollisionProxy.Build(part.positions, part.indices, settings);
            Assert.That(loosened.ok, Is.True, loosened.error);
            Assert.That(loosened.triangles, Is.EqualTo(12));
            Assert.That(loosened.tolerance, Is.EqualTo(part.proxy.tolerance));
            Assert.That(loosened.raisedTo, Is.EqualTo(loosened.tolerance * 1.5f).Within(1e-5f));
            Assert.That(loosened.overLimit, Is.False);

            // Its own limit raises on from there, but never past the most a collider is made at.
            settings.loosen = 2f;
            settings.maxTriangles = 6;
            var most = CollisionProxy.Build(part.positions, part.indices, settings);
            Assert.That(most.raisedTo, Is.EqualTo(most.tolerance * 2f).Within(1e-5f));
            Assert.That(most.overLimit, Is.True);

            settings.loosen = CollisionProxy.MaxLoosen + .5f;
            Assert.That(CollisionProxy.Build(part.positions, part.indices, settings).ok, Is.False);
        }
    }
}
