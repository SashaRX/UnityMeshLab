# Building, checking and testing Mesh Lab

For whoever changes the code. What the package does is in the [guide](../Guide/en/README.md); the rules of the code are in `AGENTS.md` and `CLAUDE.md` at the repository's root, those of the interface in [UI_GUIDELINES](UI_GUIDELINES.md), and which folder holds what in [ARCHITECTURE](ARCHITECTURE.md).

## Working on it

Clone the repository into a Unity project's `Packages/` folder. Unity then compiles it as a local package:

```bash
cd YourProject/Packages
git clone https://github.com/SashaRX/UnityMeshLab.git com.sasharx.unitymeshlab
```

The branch `upm` is what users install: main without the documentation (but for the guide), the tools, the native sources and the tests. CI makes it from every change on main; `Tools~/upm_package.sh` lists what goes into it. A new file at the root of the repository has to be put into one of its two lists.

## Checks without Unity

```bash
python3 Tools~/compile_check.py                              # C# of the package and the tests, with and without the FBX exporter
python3 Tools~/check_undeclared_identifiers.py Editor Tests  # names that exist nowhere
python3 Tools~/check_tool_dependencies.py                    # tabs that reach into each other
python3 Tools~/check_main_thread.py                          # calls that hold Unity's main thread
python3 Tools~/check_guide.py                                # the guide's labels against the interface
node --test Tools~/sonar-pr-check.test.mjs                   # the SonarQube scripts
```

The compile check needs the .NET SDK; it fetches Unity's reference assemblies by itself.

## Tests in Unity

The tests are EditMode tests. To run them in a project, list the package in its `Packages/manifest.json`, then open **Window > General > Test Runner**:

```json
"testables": ["com.sasharx.unitymeshlab"]
```

`Tools~/run-editmode-tests.ps1` runs them from the command line; how CI does it is in [EDITMODE_CI](Tests/EDITMODE_CI.md).

## Continuous integration

| Workflow | What it does |
|---|---|
| Unity Package Checks | `.meta` files, `package.json`, the checks above |
| Unity Tests | The EditMode suite in shards on self-hosted runners, for every pull request and main |
| SonarQube, Sonar Autofix, Sonar Backlog Report | Static analysis: the findings of a pull request on the lines it changed; a fix proposed for them; a report of what is open on main |
| Build Native Libraries | Builds and tests `Native~/` on Windows, Linux and macOS and commits the binaries |
| Auto Version Bump | A patch version for each push to main that changes the package |
| UPM Branch | Publishes `upm` |
| Release | A GitHub release from a `v*` tag and the changelog |

## Native libraries

Prebuilt libraries are in the repository. To build them:

```bash
cmake -S Native~ -B build -DCMAKE_BUILD_TYPE=Release -DMESHLAB_BUILD_TESTS=ON
cmake --build build --config Release
ctest --test-dir build -C Release
```

The build copies its libraries into `Plugins/`; `-DMESHLAB_COPY_PLUGINS=OFF` keeps it from that. It needs CMake 3.20 and a C++17 compiler. xatlas and V-HACD are in `Native~/third_party/`; meshoptimizer, CoACD and Embree are downloaded at pinned commits (`-DMESHLAB_RAYS=OFF` leaves Embree out).

The Rust library is separate and needs Rust 1.80 or newer:

```bash
cd Native~/foil
cargo test --release --locked
cargo build --release --locked
```
