# Version gates

The package's minimum is Unity 6 (`"unity": "6000.0"` in `package.json`). An API that Unity 6.0 has needs no gate: no `#if UNITY_2021_2_OR_NEWER`, no `#else` for an older editor, no `Experimental` namespace.

## When a gate is needed

| Case | Gate |
|---|---|
| An API newer than 6000.0 | `#if UNITY_6000_2_OR_NEWER` (the version that has it), with an `#else` that works on 6000.0 or says in the log what is missing |
| An API of an optional package or module | the asmdef's `versionDefines`, see below |
| An API that Unity 6 has and the licence-free compile lacks | a shim in `SHIMS` of `Tools~/compile_check.py`, see below |
| The id of an object or a scene | none of your own: `Editor/Core/SessionIds.cs` holds the one gate, see below |

There is no `_OR_NEWER` symbol for a patch release. CI runs the tests on `6000.2.6f2`, not on the minimum: an API that is newer than 6000.0 and has no gate passes there and fails for a user on 6000.0.

## Ids of objects and scenes

Unity 6.4 names an object by a 64-bit `EntityId` and a scene by a `SceneHandle`; later versions refuse the calls that take or give an `int` (`GetInstanceID`, `InstanceIDToObject`, `instanceId` of a change event, `scene.handle` as a number) with an error. `SessionIds` passes Unity's own number through up to 6.3 and numbers objects and scenes itself from 6.4 on. The rest of the package knows only its `int`; `SessionIdsTests.OnlySessionIdsAsksUnityForANumber` fails on such a call elsewhere. CI does not compile the half for 6.4 and newer: after a change there, run the tests in such an editor.

## The licence-free compile

`Tools~/compile_check.py` compiles the package against reference assemblies of Unity 2021.1, the newest there are on NuGet, and defines no `UNITY_x_y_OR_NEWER` symbol. An API those assemblies lack is bridged in one of two ways:

- A line in the script's `SHIMS`: the call is replaced in the copied sources. This is the usual way. The list says for each entry why it is there.
- `#if UNITY_2022_2_OR_NEWER` around a few lines that are not worth a shim (`Editor/Mesh/MeshStructureConsumers.cs`). The check then skips these lines, so only a real Unity compiles them. This is the one reason for an old gate; it is no support for an old Unity.

## `versionDefines` of this package

| Symbol | Set when | Compiled by CI |
|---|---|---|
| `LIGHTMAP_UV_TOOL_FBX_EXPORTER` | com.unity.formats.fbx is present | yes, with and without |
| `MESHLAB_AI_MODULE` | the module com.unity.modules.ai is present | no |
| `MESHLAB_BURST`, `MESHLAB_COLLECTIONS` | com.unity.burst 1.8 and com.unity.collections 2.1 or newer (`Editor/Burst/` only) | no |
| `MESHLAB_UNITY_CLI` | com.unity.pipeline 1.0.0 or newer (`Editor/UnityCli/` only) | yes: against a stub, and against the package on the runners |

Code behind the AI module, Burst and Collections symbols is compiled neither by the licence-free check nor by the test project of the runners, which has none of these packages. After a change there, open the package in a project that has them, or run `Tools~/run-visibility-navmesh-tests.ps1` for the NavMesh half.

An expression in `versionDefines` is a bare version ("this or newer"), an interval (`[1.7,2.4.1)`), or empty (any version). `versionDefines` sets a symbol when the condition holds. `defineConstraints` leaves the whole assembly out unless every symbol listed is set.

## Further reading

- `migration-and-refactor-planner/SKILL.md`: raising the minimum version.
- `_shared/anti-patterns.md`
