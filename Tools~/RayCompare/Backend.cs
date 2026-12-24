// Backend.cs — one way to answer the queries: a library with the meshlab-rays batch entries, or TriangleBvh in C#.
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using SashaRX.UnityMeshLab;
using UnityEngine;

struct Ray { public Vector3 o, d; public float max; }
struct Hit { public int triangle; public float t, u, v; }
struct Near { public int triangle; public float distSq; public Vector3 point; }

abstract unsafe class Backend {
    public string name;
    public abstract void Build(Vector3[] v, int[] t, TriangleBvh tree);
    public abstract void Occluded(Ray* r, int n, byte* a);
    public abstract void Intersect(Ray* r, int n, Hit* a);
    public abstract void Nearest(Vector3* p, float* max, int n, Near* a);
    public abstract void Free();

    // Blocks of 1,024 queries, on one thread or on several.
    static void Blocks(int n, int threads, Action<int, int> run) {
        const int Block = 1024;
        int blocks = (n + Block - 1) / Block;
        if (threads == 1) { for (int b = 0; b < blocks; b++) run(b * Block, Math.Min(Block, n - b * Block)); return; }
        Parallel.For(0, blocks, new ParallelOptions { MaxDegreeOfParallelism = threads }, b => run(b * Block, Math.Min(Block, n - b * Block)));
    }
    public void Occluded(Ray[] r, byte[] a, int threads) => Blocks(r.Length, threads, (s, n) => { fixed (Ray* pr = r) fixed (byte* pa = a) Occluded(pr + s, n, pa + s); });
    public void Intersect(Ray[] r, Hit[] a, int threads) => Blocks(r.Length, threads, (s, n) => { fixed (Ray* pr = r) fixed (Hit* pa = a) Intersect(pr + s, n, pa + s); });
    public void Nearest(Vector3[] p, float[] max, Near[] a, int threads) => Blocks(p.Length, threads, (s, n) => { fixed (Vector3* pp = p) fixed (float* pm = max) fixed (Near* pa = a) Nearest(pp + s, pm + s, n, pa + s); });
}

sealed unsafe class Library : Backend {
    readonly delegate* unmanaged<Vector3*, int, int*, int, IntPtr> create;
    readonly delegate* unmanaged<void*, int*, Vector3*, int*, int, int, IntPtr> fromTree;
    readonly delegate* unmanaged<IntPtr, void> destroy;
    readonly delegate* unmanaged<IntPtr, Ray*, int, byte*, int> occluded;
    readonly delegate* unmanaged<IntPtr, Ray*, int, Hit*, int> intersect;
    readonly delegate* unmanaged<IntPtr, Vector3*, float*, int, Near*, int> nearest;
    IntPtr scene;
    // What a scene over the managed tree points into.
    GCHandle[] pins = Array.Empty<GCHandle>();

    public Library(string name, string path) {
        this.name = name;
        IntPtr lib = NativeLibrary.Load(path);
        IntPtr Entry(string e) => NativeLibrary.TryGetExport(lib, "meshLabRays" + e, out var p) ? p : IntPtr.Zero;
        create = (delegate* unmanaged<Vector3*, int, int*, int, IntPtr>)Entry("Create");
        fromTree = (delegate* unmanaged<void*, int*, Vector3*, int*, int, int, IntPtr>)Entry("CreateFromTree");
        destroy = (delegate* unmanaged<IntPtr, void>)Entry("Destroy");
        occluded = (delegate* unmanaged<IntPtr, Ray*, int, byte*, int>)Entry("Occluded");
        intersect = (delegate* unmanaged<IntPtr, Ray*, int, Hit*, int>)Entry("Intersect");
        nearest = (delegate* unmanaged<IntPtr, Vector3*, float*, int, Near*, int>)Entry("Nearest");
    }
    public bool OverTree => fromTree != null;
    public override void Build(Vector3[] v, int[] t, TriangleBvh tree) {
        if (create != null) { fixed (Vector3* pv = v) fixed (int* pt = t) scene = create(pv, v.Length, pt, t.Length / 3); }
        else {
            pins = new[] { GCHandle.Alloc(tree.Nodes, GCHandleType.Pinned), GCHandle.Alloc(tree.TriangleOrder, GCHandleType.Pinned),
                GCHandle.Alloc(v, GCHandleType.Pinned), GCHandle.Alloc(t, GCHandleType.Pinned) };
            scene = fromTree((void*)pins[0].AddrOfPinnedObject(), (int*)pins[1].AddrOfPinnedObject(), (Vector3*)pins[2].AddrOfPinnedObject(),
                (int*)pins[3].AddrOfPinnedObject(), t.Length / 3, tree.PathNodes);
        }
        if (scene == IntPtr.Zero) throw new InvalidOperationException(name + ": no scene");
    }
    public override void Occluded(Ray* r, int n, byte* a) => occluded(scene, r, n, a);
    public override void Intersect(Ray* r, int n, Hit* a) => intersect(scene, r, n, a);
    public override void Nearest(Vector3* p, float* max, int n, Near* a) => nearest(scene, p, max, n, a);
    public override void Free() {
        if (scene != IntPtr.Zero) destroy(scene);
        scene = IntPtr.Zero;
        foreach (var pin in pins) pin.Free();
        pins = Array.Empty<GCHandle>();
    }
}

sealed unsafe class Managed : Backend {
    TriangleBvh tree;
    public Managed() { name = "C# (.NET 8)"; }
    public override void Build(Vector3[] v, int[] t, TriangleBvh made) => tree = made;
    public override void Occluded(Ray* r, int n, byte* a) { for (int i = 0; i < n; i++) a[i] = tree.Occluded(r[i].o, r[i].d, r[i].max) ? (byte)1 : (byte)0; }
    public override void Intersect(Ray* r, int n, Hit* a) {
        for (int i = 0; i < n; i++) {
            var h = tree.Raycast(r[i].o, r[i].d, r[i].max);
            a[i] = new Hit { triangle = h.triangleIndex, t = h.t, u = h.barycentric.y, v = h.barycentric.z };
        }
    }
    public override void Nearest(Vector3* p, float* max, int n, Near* a) {
        for (int i = 0; i < n; i++) {
            var h = tree.FindNearest(p[i], max[i]);
            a[i] = new Near { triangle = h.triangleIndex, distSq = h.distSq, point = h.point };
        }
    }
    public override void Free() => tree = null;
}
