// PreparePromise.cs — what a Prepare preview said it would change in a model, line by line, as its record keeps it. An Apply
// is held against it twice: before anything is written, a plan made again must say the same (a material, a scene or a
// setting a model does not name may have changed what a step does), and after it every line must have come true. A step
// that could not make what its plan said leaves a warning and the run goes on: here that line is found, with the reason.
//
// Lines in, lines out: no Unity object, so all of it is tested on plain data.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    /// <summary>One change a step's plan named.</summary>
    internal sealed class PreparePromise
    {
        internal readonly string step, subject, check, message, details;

        internal PreparePromise(string step, string subject, string check, string message, string details = "")
        {
            this.step = step;
            this.subject = subject;
            this.check = check;
            this.message = message;
            this.details = details;
        }

        /// <summary>The changes the plan of a model names.</summary>
        internal static List<PreparePromise> Of(PrepareResult plan)
            => plan.Steps.SelectMany(s => s.Report.Lines.Where(l => l.level == PrepareLevel.Changed)
                .Select(l => new PreparePromise(s.Step.Name, l.subject, l.check, l.message, string.Join("\n", l.details)))).ToList();

        internal Dictionary<string, object> Kept() => new Dictionary<string, object>
        {
            [nameof(step)] = step, [nameof(subject)] = subject, [nameof(check)] = check, [nameof(message)] = message, [nameof(details)] = details,
        };

        internal static PreparePromise From(Dictionary<string, object> kept)
            => new PreparePromise((string)kept[nameof(step)], (string)kept[nameof(subject)], (string)kept[nameof(check)], (string)kept[nameof(message)], (string)kept[nameof(details)]);

        /// <summary>The change in words: the step, what it is about and what happens to it.</summary>
        internal string Words => $"{step}: {subject}: {message}";

        string Whole => string.Join("\n", step, subject, check, message, details);

        /// <summary>The first change that only one of the two plans names, in words; null when both say the same, in whatever order.</summary>
        internal static string Differs(IEnumerable<PreparePromise> then, IEnumerable<PreparePromise> now)
        {
            var before = then.ToList();
            var after = now.ToList();
            return OnlyIn(before, after) is PreparePromise gone ? $"no longer {gone.Words}"
                : OnlyIn(after, before) is PreparePromise come ? $"now also {come.Words}" : null;
        }

        static PreparePromise OnlyIn(IEnumerable<PreparePromise> these, IEnumerable<PreparePromise> those)
        {
            var left = those.GroupBy(p => p.Whole).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            return these.FirstOrDefault(p =>
            {
                left.TryGetValue(p.Whole, out int count);
                left[p.Whole] = count - 1;
                return count <= 0;
            });
        }

        /// <summary>
        /// Which of one step's <paramref name="promises"/> its report after the Apply (the step ran) does not show as made,
        /// each with the report's own reason (null: it gives none). A change is known again by its subject and its check; one
        /// whose subject has another name by then (the steps before it changed the model) by another change of the same check.
        /// With <paramref name="follows"/>, a step that works on the changed model (Colliders, Prefab) and says nothing of a
        /// promise or finds it there already had nothing left to do for it: five meshes that were to collide have one collision mesh by
        /// then, and the prefab prepared before the model it is made from has the model's colliders.
        /// </summary>
        internal static List<(PreparePromise promise, string because)> NotKept(IEnumerable<PreparePromise> promises, IReadOnlyList<PrepareLine> report, bool follows = false)
        {
            var changes = report.Where(l => l.level == PrepareLevel.Changed).ToList();
            var warnings = report.Where(l => l.level >= PrepareLevel.Warning).OrderByDescending(l => l.level).ToList();
            // "Left in the file: ...": a change that was not made is no warning to every step.
            var stayed = report.Where(l => l.level == PrepareLevel.Unchanged).ToList();
            var open = promises.Where(p => Taken(changes, l => Same(l, p)) == null).ToList();
            var notKept = new List<(PreparePromise, string)>();
            foreach (var promise in open)
            {
                string because = Taken(warnings, l => Same(l, promise));
                if (because == null && Taken(changes, l => l.check == promise.check) != null) continue;
                string stays = Taken(stayed, l => Same(l, promise));
                // In the model's file what stays was not changed; on the object it is what was promised, there already.
                if (follows && because == null && stays != null) continue;
                because ??= stays;
                if (follows)
                {
                    // Each reason speaks for one promise: the others of the check were not needed any more.
                    because ??= Taken(warnings, l => l.check == promise.check);
                    if (because == null) continue;
                }
                notKept.Add((promise, because ?? Said(warnings, l => l.check == promise.check) ?? Said(warnings, l => l.subject == promise.subject)
                    // Of the step as a whole, or of something else: it says what it is about.
                    ?? warnings.Select(l => $"{l.subject}: {l.message}").FirstOrDefault() ?? Said(stayed, l => l.message == MaterialStep.NoneImported)));
            }
            return notKept;
        }

        /// <summary>
        /// Those of the step Materials' <paramref name="promises"/> that are still to be kept. Every slot the model has gets a line
        /// of its own in the step's report: one with none left the file with what Fix took out. When the step looked at no slot,
        /// its line on the <paramref name="model"/> says why, and every promise stands.
        /// </summary>
        internal static IEnumerable<PreparePromise> OfSlots(IEnumerable<PreparePromise> promises, IReadOnlyList<PrepareLine> report, string model)
            => report.Any(l => l.subject == model && (l.level >= PrepareLevel.Warning || l.message == MaterialStep.NoneImported))
                ? promises : promises.Where(p => report.Any(l => l.subject == p.subject));

        static bool Same(PrepareLine line, PreparePromise promise) => line.subject == promise.subject && line.check == promise.check;

        static string Said(List<PrepareLine> lines, Func<PrepareLine, bool> which) => lines.Where(which).Select(l => l.message).FirstOrDefault();

        // The message of the first such line, which then speaks for nothing else; null when there is none.
        static string Taken(List<PrepareLine> lines, Predicate<PrepareLine> which)
        {
            int at = lines.FindIndex(which);
            if (at < 0) return null;
            string message = lines[at].message ?? "";
            lines.RemoveAt(at);
            return message;
        }
    }
}
