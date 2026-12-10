// The collision generator on real models, outside Unity: the package's own code (built by
// Tools~/compile_check.py) on OBJ files, one result OBJ per model and method. See README.md.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using SashaRX.UnityMeshLab;
using static System.FormattableString;

namespace Bench
{
    static class Program
    {
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "test")
                return new NUnitLite.AutoRun(typeof(Program).Assembly).Execute(args.Skip(1).ToArray());
            if (args.Length < 3)
            {
                Console.Error.WriteLine("usage: <models dir> <out dir> <method[,method]> [name filter]\n       test [NUnitLite options]\nmethods: auto, apart, budget, compound, proxy, wrap, hull, primitive, shapes, simplified, convex");
                return 2;
            }
            string models = args[0], output = args[1];
            var methods = args[2].Split(',');
            string only = args.Length > 3 ? args[3] : null;
            Directory.CreateDirectory(output);
            // The models of this run, for metrics.py: what other runs left in the folder is not measured with them.
            var taken = new List<string>();
            foreach (var file in Directory.GetFiles(models, "*.obj").OrderBy(f => f, StringComparer.Ordinal))
            {
                string model = Path.GetFileNameWithoutExtension(file);
                if (only != null && !model.Contains(only)) continue;
                // What an earlier run into this folder left of the model is not this run's: a model that is
                // not read, has no source or makes nothing is then measured as nothing.
                foreach (var kind in Kinds) File.Delete(Path.Combine(output, model + "." + kind + ".obj"));
                List<Group> all;
                // A file that cannot be read is named and the run goes on.
                try { all = Obj.Load(file); }
                catch (Exception e) when (e is FormatException || e is IOException || e is IndexOutOfRangeException)
                {
                    Console.WriteLine($"{model}\tnot read\t{e.Message}");
                    continue;
                }
                var sources = Obj.Sources(all);
                if (sources.Count == 0) continue;
                Obj.Save(Path.Combine(output, model + ".source.obj"), sources);
                taken.Add(model);
                var hand = all.Where(g => Obj.IsCollision(g.name)).ToList();
                if (hand.Count > 0) Obj.Save(Path.Combine(output, model + ".hand.obj"), hand);
                modelSize = Size(sources.SelectMany(g => g.positions));
                foreach (var method in methods)
                {
                    var made = new List<Group>();
                    var notes = new List<string>();
                    var watch = Stopwatch.StartNew();
                    budgetParts = method == "budget" ? new List<CollisionBudget.Part>() : null;
                    budgetNames = method == "budget" ? new List<string>() : null;
                    if (budgetParts == null && Environment.GetEnvironmentVariable("PARTS_PARALLEL") == "1")
                    {
                        // The parts side by side as the tab builds them (its Parallel.ForEach), each in its own list,
                        // put back in their order.
                        var parts = new List<Group>[sources.Count];
                        var said = new string[sources.Count];
                        System.Threading.Tasks.Parallel.For(0, sources.Count,
                            new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, i =>
                            {
                                parts[i] = new List<Group>();
                                try { said[i] = Run(method, sources[i], parts[i]); }
                                catch (Exception e) { said[i] = "EXCEPTION " + e.GetType().Name + ": " + e.Message.Split('\n')[0]; }
                            });
                        for (int i = 0; i < sources.Count; i++) { made.AddRange(parts[i]); notes.Add(said[i]); }
                    }
                    else
                    foreach (var source in sources)
                    {
                        try { notes.Add(Run(method, source, made)); }
                        catch (Exception e) { notes.Add("EXCEPTION " + e.GetType().Name + ": " + e.Message.Split('\n')[0]); }
                    }
                    if (budgetParts != null)
                    {
                        // What the parts said is per part; the model's line is the limit's.
                        notes.Clear();
                        notes.Add(FitModel(made));
                        budgetParts = null;
                        budgetNames = null;
                    }
                    watch.Stop();
                    if (made.Count > 0) Obj.Save(Path.Combine(output, model + "." + method + ".obj"), made);
                    Console.WriteLine($"{model}\t{method}\t{watch.ElapsedMilliseconds} ms\tpieces={made.Count}\ttriangles={made.Sum(g => g.indices.Length / 3)}\t{string.Join(" ", notes.Where(n => n.Length > 0))}");
                }
            }
            File.WriteAllLines(Path.Combine(output, "models.txt"), taken);
            return 0;
        }

        // Every file a run writes for a model: its source, its hand-made collider, a result per method.
        static readonly string[] Kinds = { "source", "hand", "auto", "apart", "budget", "compound", "proxy", "wrap", "hull", "primitive", "shapes", "simplified", "convex" };

        // The size of the model whose sources are being run: a part's share of it is what Auto reads.
        static float modelSize;

        static float Setting(string name, float fallback) =>
            Environment.GetEnvironmentVariable(name) is string text ? float.Parse(text, CultureInfo.InvariantCulture) : fallback;

        // The diagonal of the points' bounds.
        static float Size(IEnumerable<UnityEngine.Vector3> points)
        {
            var min = new UnityEngine.Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var max = -min;
            foreach (var point in points)
            {
                min = UnityEngine.Vector3.Min(min, point);
                max = UnityEngine.Vector3.Max(max, point);
            }
            return max.x < min.x ? 0 : (max - min).magnitude;
        }

        // The model's parts as its triangle limit takes them (method budget): a proxy with what it was made of,
        // any other part with its triangles. Null while another method runs.
        static List<CollisionBudget.Part> budgetParts;
        static List<string> budgetNames;

        static string Auto(string name, UnityEngine.Vector3[] positions, int[] indices, List<Group> made)
        {
            var row = CollisionPlan.Defaults;
            row.tolerance = Setting("TOLERANCE", row.tolerance);
            row.minDetail = Setting("MIN_DETAIL", row.minDetail);
            row.maxShapes = (int)Setting("MAX_SHAPES", row.maxShapes);
            var target = Environment.GetEnvironmentVariable("TARGET") == "dynamic" ? CollisionPlan.Target.Dynamic : CollisionPlan.Target.Static;
            var facts = new CollisionPlan.Facts { lods = 1, hullAir = -1, sizeShare = modelSize > 0 ? Size(positions) / modelSize : 1 };
            CollisionConvex.Result hull = null;
            if (facts.sizeShare >= row.minDetail)
            {
                hull = CollisionConvex.Build(positions, indices, CollisionPlan.Shape(row, CollisionPlan.Method.Hull));
                if (hull.ok && hull.diagonal > 0) facts.hullAir = hull.air / hull.diagonal;
            }
            var decision = CollisionPlan.Decide(row, target, facts);
            string said = Invariant($"[{decision.method} share={facts.sizeShare:P0} hullAir={facts.hullAir:P1}]");
            if (decision.method == CollisionPlan.Method.None) return said;
            if (decision.method == CollisionPlan.Method.Hull)
            {
                if (hull == null || !hull.ok) return "ERROR " + (hull?.error ?? "no hull");
                made.Add(new Group { name = name + "_" + hull.kind.ToString().ToLowerInvariant(), positions = hull.positions, indices = hull.indices });
                budgetParts?.Add(new CollisionBudget.Part { triangles = hull.triangles });
                budgetNames?.Add(name);
                return said;
            }
            if (decision.method == CollisionPlan.Method.Compound)
            {
                var compound = CollisionCompound.Build(positions, indices, CollisionPlan.Compound(row));
                if (!compound.ok) return "ERROR " + compound.error;
                int n = 0;
                foreach (var shape in compound.shapes)
                {
                    made.Add(new Group { name = name + (shape.kind == CollisionShapes.Kind.Box ? "_box" : "_hull") + n++, positions = shape.positions, indices = shape.indices });
                    budgetParts?.Add(new CollisionBudget.Part { triangles = shape.indices.Length / 3 });
                    budgetNames?.Add(name);
                }
                return said + $"[shapes={compound.shapes.Count} of {compound.elements} elements joinedAt={compound.joinedAt / compound.tolerance:F1}x]";
            }
            var proxy = CollisionProxy.Build(positions, indices, CollisionPlan.Proxy(row));
            if (!proxy.ok) return "ERROR " + proxy.error;
            if (budgetParts != null)
            {
                // Kept for the model's limit, which may loosen it: added to the result once the limit is read.
                budgetParts.Add(new CollisionBudget.Part { positions = positions, indices = indices, settings = CollisionPlan.Proxy(row), proxy = proxy });
                budgetNames.Add(name);
                return said;
            }
            made.Add(new Group { name = name + "_proxy", positions = proxy.positions, indices = proxy.indices });
            return said;
        }

        // The model's triangle limit over the parts Auto made: MODEL_TRIANGLES, or MODEL_SHARE of what the
        // parts came to without one. The proxies, loosened or not, go into the result here.
        static string FitModel(List<Group> made)
        {
            int before = budgetParts.Sum(part => part.Triangles);
            int limit = Environment.GetEnvironmentVariable("MODEL_SHARE") != null
                ? Math.Max(1, (int)Math.Round(before * Setting("MODEL_SHARE", 1)))
                : (int)Setting("MODEL_TRIANGLES", 0);
            var result = CollisionBudget.Fit(limit, budgetParts, most: Setting("MODEL_LOOSEN", CollisionBudget.MostLoosen));
            float raised = 1;
            for (int i = 0; i < budgetParts.Count; i++)
            {
                var part = budgetParts[i];
                if (part.proxy == null) continue;
                made.Add(new Group { name = budgetNames[i] + "_proxy", positions = part.proxy.positions, indices = part.proxy.indices });
                raised = Math.Max(raised, part.proxy.raisedTo / part.proxy.tolerance);
            }
            return Invariant($"[limit={result.limit} before={result.before} after={result.after} parts={budgetParts.Count} loosened={result.loosened} raised={raised:F2}x{(result.Over ? " OVER" : "")}]");
        }

        static string Run(string method, Group source, List<Group> made)
        {
            switch (method)
            {
                case "auto":
                    // The plan's Auto on each source mesh as a part of its own, with no hand-made mesh counted:
                    // none for a part under the detail, its hull where a convex shape follows it, else a proxy
                    // (TARGET=dynamic: a compound, at most MAX_SHAPES convex shapes of its elements).
                    return Auto(source.name, source.positions, source.indices, made);
                case "budget":
                    // Auto on each source mesh (APART=1: on each of its elements), the proxies kept for the model's limit.
                    if (Environment.GetEnvironmentVariable("APART") == "1") goto case "apart";
                    return Auto(source.name, source.positions, source.indices, made);
                case "apart":
                {
                    // Auto with a mesh's elements apart: each element a part of its own (TARGET=dynamic: a hull per element).
                    var found = CollisionElements.Find(source.positions, source.indices);
                    int before = made.Count, none = 0, flat = 0, failed = 0;
                    for (int e = 0; e < found.count; e++)
                    {
                        // Faces without area are no part of their own, as in the tab.
                        if (!found.HasSurface(e)) { flat++; continue; }
                        CollisionElements.Take(source.positions, source.indices, found, e, out var points, out var faces);
                        string said = Auto(source.name + "_e" + e, points, faces, made);
                        if (said.StartsWith("ERROR", StringComparison.Ordinal)) failed++;
                        else if (said.StartsWith("[None", StringComparison.Ordinal)) none++;
                    }
                    return $"[elements={found.count} made={made.Count - before} none={none} noArea={flat}{(failed > 0 ? " FAILED=" + failed : "")}]";
                }
                case "compound":
                {
                    // Convex shapes of the mesh's whole elements, joined down to a limit: nothing cut.
                    var settings = CollisionCompound.Settings.Default;
                    settings.tolerance = Setting("TOLERANCE", settings.tolerance);
                    settings.maxShapes = (int)Setting("MAX_SHAPES", settings.maxShapes);
                    settings.minDetail = Setting("MIN_DETAIL", settings.minDetail);
                    settings.maxVertices = (int)Setting("MAX_VERTICES", settings.maxVertices);
                    var result = CollisionCompound.Build(source.positions, source.indices, settings);
                    if (!result.ok) return "ERROR " + result.error;
                    int n = 0;
                    foreach (var shape in result.shapes)
                        made.Add(new Group { name = source.name + (shape.kind == CollisionShapes.Kind.Box ? "_box" : "_hull") + n++, positions = shape.positions, indices = shape.indices });
                    return $"[elements={result.elements} absorbed={result.absorbed} leftOut={result.leftOut} boxes={result.boxes} hulls={result.hulls} joinedAt={result.joinedAt / result.tolerance:F1}x]";
                }
                case "shapes":
                {
                    var settings = CollisionShapes.Settings.Default;
                    settings.tolerance = Setting("TOLERANCE", settings.tolerance);
                    settings.maxShapes = (int)Setting("MAX_SHAPES", settings.maxShapes);
                    settings.minDetail = Setting("MIN_DETAIL", settings.minDetail);
                    var result = CollisionShapes.Build(source.positions, source.indices, settings);
                    if (!result.ok) return "ERROR " + result.error;
                    int n = 0;
                    foreach (var shape in result.shapes)
                        made.Add(new Group { name = source.name + (shape.kind == CollisionShapes.Kind.Box ? "_box" : "_hull") + n++, positions = shape.positions, indices = shape.indices });
                    return $"[elements={result.elements} pieces={result.pieces} absorbed={result.absorbed} leftOut={result.leftOut} boxes={result.boxes} hulls={result.hulls} joinedAt={result.joinedAt / result.tolerance:F1}x]";
                }
                case "proxy":
                {
                    var settings = CollisionProxy.Settings.Default;
                    settings.tolerance = Setting("TOLERANCE", settings.tolerance);
                    settings.maxTriangles = (int)Setting("MAX_TRIANGLES", settings.maxTriangles);
                    settings.minDetail = Setting("MIN_DETAIL", settings.minDetail);
                    var result = CollisionProxy.Build(source.positions, source.indices, settings);
                    if (!result.ok) return "ERROR " + result.error;
                    made.Add(new Group { name = source.name + "_proxy", positions = result.positions, indices = result.indices });
                    return $"[elements={result.elements} boxes={result.boxes} hulls={result.hulls} surfaces={result.surfaces} absorbed={result.absorbed} leftOut={result.leftOut} raised={result.raisedTo / result.tolerance:F1}x{(result.overLimit ? " OVER" : "")}]";
                }
                case "wrap":
                {
                    var settings = CollisionWrap.Settings.Default;
                    settings.resolution = (int)Setting("RESOLUTION", settings.resolution);
                    settings.tolerance = Setting("TOLERANCE", settings.tolerance);
                    settings.minDetail = Setting("MIN_DETAIL", settings.minDetail);
                    var result = CollisionWrap.Build(source.positions, source.indices, settings);
                    if (!result.ok) return "ERROR " + result.error;
                    made.Add(new Group { name = source.name + "_wrap", positions = result.positions, indices = result.indices });
                    return $"[voxels={result.voxelTriangles} pieces={result.pieces} leftOut={result.leftOut}]";
                }
                case "hull":
                case "primitive":
                {
                    // One convex shape per source mesh: its hull (a box where one follows it), or the closest primitive.
                    var settings = CollisionConvex.Settings.Default;
                    settings.want = method == "hull" ? CollisionConvex.Want.Hull : CollisionConvex.Want.Primitive;
                    settings.tolerance = Setting("TOLERANCE", settings.tolerance);
                    settings.maxVertices = (int)Setting("MAX_VERTICES", settings.maxVertices);
                    var result = CollisionConvex.Build(source.positions, source.indices, settings);
                    if (!result.ok) return "ERROR " + result.error;
                    made.Add(new Group { name = source.name + "_" + result.kind.ToString().ToLowerInvariant(), positions = result.positions, indices = result.indices });
                    return $"[{result.kind} air={result.air / result.diagonal:P1}]";
                }
                case "simplified":
                {
                    // The Collision tab's starting values.
                    var settings = new CollisionSimplifier.Settings
                    {
                        targetTriangles = CollisionSimplifier.DefaultTriangles, maxError = CollisionSimplifier.BudgetMaxError,
                        featureAngle = CollisionSimplifier.DefaultFeatureAngle, openMeshes = CollisionMeshBuilder.OpenMeshes.CloseHoles,
                    };
                    settings.targetTriangles = (int)Setting("TRIANGLES", settings.targetTriangles);
                    settings.maxError = Setting("MAX_ERROR", settings.maxError);
                    settings.featureAngle = Setting("FEATURE_ANGLE", settings.featureAngle);
                    var result = CollisionSimplifier.Simplify(source.positions, source.indices, settings);
                    if (!result.ok) return "ERROR " + result.error;
                    made.Add(new Group { name = source.name + "_simplified", positions = result.positions, indices = result.indices });
                    return $"[{result.sourceTriangles} -> {result.indices.Length / 3}]";
                }
                case "convex":
                {
                    // The Collision tab's starting values (the Structural preset, openings over 0.2 kept).
                    var settings = CollisionMeshBuilder.ConvexDecompSettings.Structural;
                    settings.maxClosedGap = .2f;
                    settings.openMeshes = CollisionMeshBuilder.OpenMeshes.CloseHoles;
                    var result = CollisionMeshBuilder.Decompose(source.name, source.positions, source.indices, settings);
                    if (!result.ok) return "ERROR " + result.error;
                    foreach (var piece in result.pieces) made.Add(new Group { name = piece.name, positions = piece.positions, indices = piece.indices });
                    return $"[coacd={result.coacdParts} vhacd={result.vhacdParts} groups={result.partGroupCount} joined={result.mergedPartGroups}]";
                }
                default: throw new ArgumentException("unknown method " + method);
            }
        }
    }
}
