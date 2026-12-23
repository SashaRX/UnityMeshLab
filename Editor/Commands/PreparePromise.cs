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
        /// Which of one step's <paramref name="promises"/> its report after the Apply does not show as made, each with the
        /// report's own reason (null: it gives none). A change is known again by its subject and its check; one whose subject
        /// has another name by then (the steps before it changed the model) by another change of the same check.
        /// </summary>
        internal static List<(PreparePromise promise, string because)> NotKept(IEnumerable<PreparePromise> promises, IReadOnlyList<PrepareLine> report, bool made)
        {
            var changes = made ? report.Where(l => l.level == PrepareLevel.Changed).ToList() : new List<PrepareLine>();
            var warnings = report.Where(l => l.level >= PrepareLevel.Warning).OrderByDescending(l => l.level).ToList();
            var open = promises.Where(p => !Taken(changes, l => l.subject == p.subject && l.check == p.check)).ToList();
            var notKept = new List<(PreparePromise, string)>();
            foreach (var promise in open)
            {
                string own = Said(warnings, l => l.subject == promise.subject);
                if (own == null && Taken(changes, l => l.check == promise.check)) continue;
                notKept.Add((promise, own ?? Said(warnings, l => l.check == promise.check) ?? Said(warnings, _ => true)));
            }
            return notKept;
        }

        static string Said(List<PrepareLine> warnings, Func<PrepareLine, bool> which) => warnings.Where(which).Select(l => l.message).FirstOrDefault();

        static bool Taken(List<PrepareLine> lines, Predicate<PrepareLine> which)
        {
            int at = lines.FindIndex(which);
            if (at < 0) return false;
            lines.RemoveAt(at);
            return true;
        }
    }
}
