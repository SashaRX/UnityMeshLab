// PrepareChoice.cs — what a caller sets on the recipes for one run: another recipe than the one that fits, steps added or
// left out, how many LODs, which kind of collision. The recipes stay as they are: a run takes a copy with the choice in it,
// and the same arguments give the same copy again, which is how an Apply finds its preview's chain.

using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal sealed class PrepareChoice
    {
        /// <summary>The recipe a new project starts with, whatever the project made of its own.</summary>
        internal const string BuiltIn = "built-in";

        const string LeftOut = "left out of this run";

        PrepareRecipe recipe;
        IReadOnlyList<string> only, with, without;
        int? lodCount;
        string kind;

        internal static CommandParameter[] Parameters => new[]
        {
            CommandParameter.Text("recipe", $"The recipe for all of them, by its name (prepare.recipes), also for models it does not fit; {BuiltIn}: the one every project starts with. Left out: each model's own."),
            CommandParameter.Texts("only", "Only these steps, on whatever the recipe says.").OneOf(PrepareRecipe.StepNames),
            CommandParameter.Texts("with", "These steps too, though the recipe has them off.").OneOf(PrepareRecipe.StepNames),
            CommandParameter.Texts("without", "The recipe's steps but these.").OneOf(PrepareRecipe.StepNames),
            CommandParameter.Whole("lod_count", "How many levels the LOD step makes after the model itself; the recipe's number when left out.", 1, 4),
            CommandParameter.Text("collision_kind", "What the Collision step takes the model for, when no collision settings are saved with it; the recipe's when left out.").OneOf(CollisionPresets.Kinds),
        };

        internal static PrepareChoice Of(CommandArguments arguments)
        {
            var choice = new PrepareChoice
            {
                only = arguments.SomeTexts("only", "the recipe's steps"),
                with = arguments.Texts("with"),
                without = arguments.Texts("without"),
                lodCount = arguments.Whole("lod_count"),
                kind = arguments.Text("collision_kind"),
            };
            if (choice.only.Count > 0 && (choice.with.Count > 0 || choice.without.Count > 0))
                throw new CommandRefusedException("only names all the steps of the run: give it alone, or with and without instead.");
            var both = choice.with.Intersect(choice.without).ToList();
            if (both.Count > 0) throw new CommandRefusedException($"{string.Join(", ", both)}: in with and in without.");
            string name = arguments.Text("recipe");
            if (!string.IsNullOrWhiteSpace(name)) choice.recipe = Named(name.Trim());
            return choice;
        }

        static PrepareRecipe Named(string name)
        {
            if (string.Equals(name, BuiltIn, System.StringComparison.OrdinalIgnoreCase)) return PrepareRecipe.StaticMeshes();
            var recipes = MeshLabProjectSettings.Instance.recipes.Where(r => r != null).ToList();
            var found = recipes.Where(r => string.Equals(r.name, name, System.StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 1) return found[0];
            throw new CommandRefusedException(found.Count > 1
                ? $"{found.Count} recipes are named '{name}': which is meant is not clear. A person gives them different names in Project Settings > Mesh Lab > Prepare: Recipes."
                : $"There is no recipe '{name}': there are {string.Join(", ", recipes.Select(r => r.name).Append(BuiltIn))}.");
        }

        /// <summary>The chain of this run for <paramref name="target"/>: its recipe's with the choice in it.</summary>
        internal PrepareChain Chain(PrepareTarget target)
        {
            var chain = recipe == null ? PrepareRunner.Chain(target) : new PrepareChain(recipe, $"Recipe '{recipe.name}': named for this run", recipe.Steps());
            if (chain.Recipe == null) return chain;
            var on = only.Count > 0 ? only : with;
            var copy = chain.Recipe.Copy();
            foreach (string step in on) copy.Turn(step, true);
            if (lodCount.HasValue) copy.lodCount = lodCount.Value;
            if (!string.IsNullOrEmpty(kind)) copy.collisionKind = kind;
            var off = only.Count > 0 ? PrepareRecipe.StepNames.Except(only).ToList() : without.ToList();
            return new PrepareChain(copy, chain.Match, copy.Steps()).Without(off, LeftOut);
        }
    }
}
