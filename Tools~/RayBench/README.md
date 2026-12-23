# RayBench

`TriangleRays` on the `meshlab-rays` plugin (Embree) against `TriangleRays` on `TriangleBvh`, outside Unity, on the
package's own `Editor/Core/TriangleBvh.cs` and `Editor/Core/TriangleRays.cs` (`Shim.cs` stands in for the few UnityEngine
types they use). Results and what they mean: `Documentation~/Dev/Native/EMBREE_RAYS.md`.

Linux (the library built by `Native~`'s CMake, or taken from `Plugins/x86_64/`):

```bash
cmake -S 'Native~' -B /tmp/native -DCMAKE_BUILD_TYPE=Release -DMESHLAB_COPY_PLUGINS=OFF
cmake --build /tmp/native -j --target meshlab-rays
dotnet build 'Tools~/RayBench' -c Release -o /tmp/raybench
cp /tmp/native/libmeshlab-rays.so /tmp/raybench/   # or Plugins/x86_64/libmeshlab-rays.so
/tmp/raybench/RayBench
```

Windows: the same with `meshlab-rays.dll` beside `RayBench.exe`. The program prints one markdown table: build times, then
occlusion, closest hit and nearest point on one thread and on every thread, and how many answers differ.
