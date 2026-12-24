# RayCompare (experiment, not for main)

Embree against what could replace it, on the same triangles and rays: tinybvh, the Burst kernels of today, a four-wide kernel
of our own, `TriangleBvh` in C#. tinybvh is not in the repository: clone github.com/jbikker/tinybvh (1.9.2 was measured) beside it.

```bash
sh 'Tools~/RayCompare/Backends/build.sh' <tinybvh folder> /tmp/rays
cp Plugins/x86_64/libmeshlab-rays.so /tmp/rays/
dotnet build 'Tools~/RayCompare' -c Release -o /tmp/rays/cmp
/tmp/rays/cmp/Compare speed   level04 /tmp/rays /tmp/rays/libmeshlab-rays.so   # level12, model, or a tinybvh testdata .bin
/tmp/rays/cmp/Compare answers level04 /tmp/rays /tmp/rays/libmeshlab-rays.so
```

`Backends/burst_port.cpp` is a C++ copy of the Burst kernels, a stand-in: Burst runs only in Unity. There
`Tests/Editor/RayBackendBench.cs` measures it, with the four-wide kernel (`Editor/Burst/WideRays.cs`). On this branch the Unity
Tests workflow runs that fixture alone (`Tools~/editmode_shards.py`).
