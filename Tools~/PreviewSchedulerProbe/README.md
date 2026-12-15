# Preview scheduler host probe

This probe compiles the **actual** `PreviewWork.cs` and `UiDestroyLater.cs` from
the checked PR head and from the working candidate. The candidate also compiles
`UiPreviewScheduler.cs`. Only Unity API boundaries are replaced by the explicitly
named `UnityBoundaryShims.cs`. No NuGet packages or network access are required;
the .NET 10 SDK and its installed reference pack are sufficient.

Run from any directory:

```sh
python3 Tools~/PreviewSchedulerProbe/run.py --dotnet /path/to/dotnet --out /absolute/path/to/evidence/host-probe
```

The launcher snapshots and hashes every compiled production source, builds each
variant with one MSBuild worker, and runs each case in a separate process. Outputs
include `summary.json`, the source manifest, individual JSON observations, build
logs and commands, and the exact copied inputs.

## What it establishes

The 8,000 / 12,000 / 20,000-request cases capture a 4 KiB managed snapshot before
each real `Task.Run`. Workers wait on a cancellation-aware gate. The host thread
pool is limited to four workers so the baseline does not start thousands of
blocked OS threads. This limit does **not** limit snapshot preparation, which is
performed by the production main-thread scheduler.

The baseline is expected to fail the four-snapshot residency assertion. The
candidate must reserve a slot before capture, keep completed results in their
slots until publication, share the cap across generic result types, and cancel
and drain without stale publication. Additional checks exercise failure, reentry,
cancellation, reuse, and the common budget with a deterministic clock.

## What it does not establish

These are host-side **.NET managed-memory and scheduling** measurements. Request
counts are not renderer counts. The probe creates no Unity meshes, does not run
the Unity engine, does not measure native memory or editor frames, and does not
execute on DESKTOP-SASHA. `GetTotalMemory(true)` forces host collections at the
retained-byte sample boundaries. Fake-clock budget checks demonstrate scheduling
logic, not a real 8 ms frame ceiling. Use `PreviewMemoryReplay.cs` and its Unity
launcher for renderer-level memory, GC, graphical preview, and frame evidence.
