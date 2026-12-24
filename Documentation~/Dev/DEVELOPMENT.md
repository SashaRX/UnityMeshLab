# Building, checking and testing Mesh Lab

For whoever changes the code. What the package does is in the [guide](../Guide/en/README.md); the rules of the code are in `AGENTS.md` and `CLAUDE.md` at the repository's root, those of the interface in [UI_GUIDELINES](UI_GUIDELINES.md), and which folder holds what in [ARCHITECTURE](ARCHITECTURE.md).

## Working on it

Clone the repository into the `Packages/` folder of a Unity 6 project. Unity then compiles it as an embedded package, installs the FBX Exporter that `package.json` asks for, and compiles again after each edit:

```bash
cd YourProject/Packages
git clone https://github.com/SashaRX/UnityMeshLab.git com.sasharx.unitymeshlab
cd com.sasharx.unitymeshlab
```

The branch `upm` is what users install: main without the documentation (but for the guide), the tools, the native sources and the tests. CI makes it from every change on main; `Tools~/upm_package.sh` lists what goes into it. A new file at the root of the repository has to be put into one of its two lists.

## Checks without Unity

```bash
python3 Tools~/compile_check.py                              # C# of the package and the tests, with and without the FBX exporter
python3 Tools~/check_undeclared_identifiers.py Editor Tests  # names that exist nowhere
python3 Tools~/check_tool_dependencies.py                    # tabs that reach into each other
python3 Tools~/check_main_thread.py                          # calls that hold Unity's main thread
python3 Tools~/check_guide.py                                # the guide's labels against the interface, both languages alike
node --test Tools~/sonar-*.test.mjs                          # the SonarQube scripts
bash Tools~/upm_package.sh                                   # the committed files that go into upm, and their size
python3 Tools~/store_package.py --check                      # the package for the Asset Store against the store's rules
```

The compile check needs the .NET SDK (CI has 8); it takes Unity's reference assemblies from NuGet by itself. It does not compile the code behind `MESHLAB_BURST`, `MESHLAB_COLLECTIONS` and `MESHLAB_AI_MODULE`: open the package in a project with Burst, Collections and the AI module for that.

## Tests in Unity

The tests are EditMode tests, in **Window > General > Test Runner**. A clone in `Packages/` shows them there by itself. Where the package is installed from the git URL, take main (the URL without `#upm`, which has no tests) and list the package in `Packages/manifest.json`:

```json
"testables": ["com.sasharx.unitymeshlab"]
```

`Tools~/run-editmode-tests.ps1` runs them from the command line. It needs `-Root`, `-TemplateProject`, `-UnityPath` and `-Output`: the whole command is in [EDITMODE_CI, By hand on Windows](Tests/EDITMODE_CI.md#by-hand-on-windows), with how CI does it.

To take real models through the whole chain (Prepare, UV2, LODs, the save into the FBX, collision), use **Tools ▸ Mesh Lab ▸ Diagnostics ▸ Smoke Run**: **Run Selected Models** takes what is selected in the Project window, **Run the List** the models named in `ProjectSettings/MeshLabSmokeModels.txt`. It works on copies under `Assets/MeshLabSmoke` and writes, per model and stage, the time, the holds of the main thread, the errors and the quality of the UV2 into `Library/MeshLab/Smoke/`. The items of that menu need Project Settings ▸ Mesh Lab ▸ Debug ▸ **Show Debug UI**; the batch command is at the head of `Editor/Diagnostics/SmokeRun.cs`.

## Continuous integration

| Workflow | What it does |
|---|---|
| Unity Package Checks | `.meta` files, `package.json`, the checks above but the last, the tests of two benches in `Tools~/` |
| Unity Tests | The EditMode suite in shards on self-hosted runners, for main and every pull request from a branch of this repository. A fork's pull request does not get them: run them [by hand](Tests/EDITMODE_CI.md#by-hand-on-windows) and say so in it |
| SonarQube, Sonar Autofix, Sonar Backlog Report | Static analysis: the findings of a pull request on the lines it changed; a fix for them pushed to its branch; by hand, a report of what is open on main |
| Build Native Libraries | Builds and tests `Native~/` on Windows, Linux and macOS; after a push, commits the binaries to the pushed branch |
| Auto Version Bump | A patch version for each push to main that touches `Editor/`, `Plugins/`, `Native~/` or `Shaders/` |
| UPM Branch | Publishes `upm`; on a pull request, runs `upm_package.sh` and `store_package.py --check` |
| Release | A GitHub release from a `v*` tag and the changelog |

## The package for the Asset Store

```bash
python3 Tools~/store_package.py --out ../store
```

This makes the folder `com.sasharx.unitymeshlab` from the last commit: the package of `upm` without the Embree library, whose licence (Apache-2.0) the store's guidelines name among those they refuse, without the two READMEs, and with the notices as `Third-Party Notices.txt`. Without Embree the rays are cast in C# or Burst, as on macOS, and Fast Ray Queries is not in the settings. The script stops at a library that is not in the notices or whose licence it does not know to pass, and ends with what is left to settle before a submission.

Try the folder in a project's `Packages/` first; from there Unity's Asset Store Publishing Tools upload it.

## Native libraries

Prebuilt libraries are in `Plugins/`, and CI builds and commits them after a push that changes `Native~/`: do not commit your own. To build them for a try:

```bash
cmake -S Native~ -B build -DCMAKE_BUILD_TYPE=Release -DMESHLAB_BUILD_TESTS=ON
cmake --build build --config Release
ctest --test-dir build -C Release
```

The build copies its libraries over those in `Plugins/`; `-DMESHLAB_COPY_PLUGINS=OFF` keeps it from that. Close Unity first: on Windows it holds a library it has loaded.

It needs Git, CMake 3.20 (3.24 on Linux with Embree) and a compiler with C++20. On Linux use GCC 13, as CI does: GCC 15 fails to link Embree. xatlas and V-HACD are in `Native~/third_party/`; meshoptimizer, CoACD and Embree are downloaded at pinned commits. One file of meshoptimizer, `remesher.cpp`, is a changed copy in `Native~/third_party/meshoptimizer/` that takes the place of the downloaded one: carry the change over when the commit is moved. CoACD is built without two parts, its `sobol.cpp` (GNU LGPL) and the CDT library (MPL-2.0): `Native~/src/coacd/` answers their calls with code of ours. When the commit is moved, see that CoACD asks nothing new of them. `-DMESHLAB_RAYS=OFF` leaves out Embree and `meshlab-rays`, which is so on macOS by default.

The Rust library, `meshlab_foil`, is separate and needs Rust 1.80 or newer. Its build copies nothing: put the library from `target/release/` into `Plugins/x86_64/` or `Plugins/macOS/` to try it.

```bash
cd Native~/foil
cargo test --release --locked
cargo build --release --locked
```
