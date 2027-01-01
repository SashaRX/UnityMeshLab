<!-- page tab=diagnostics order=160 -->
# Diagnostics: measure Mesh Lab and report a fault

Writes a UV2 run to files so that the developer can run it again, compares settings and methods of UV2 Transfer, writes reports on models and filters the log. It is made for the work on Mesh Lab itself: you do not need it to prepare models.

The tab shows only while **Show Debug UI** is on: [Project Settings](settings.md), the part Debug. It stands in a group of its own, **Developer**, and has no lesson.

## When to use it

- UV2 Transfer gave a wrong result on your model, and you want to send the developer everything needed to see it again.
- You want to know which settings of UV2 Transfer suit a model best, by trying many of them in one go.
- You want numbers and UV pictures of the meshes of a model, to compare before and after.
- The Console is full of Mesh Lab's messages, and you want only some of them.

## What you need first

- **Show Debug UI** on. Without it the tab is not shown, and the items of **Tools > Mesh Lab > Diagnostics** and **Assets > Create > Mesh Lab > Sweep Test Suite** are grey.
- For a capture: a model shown in Mesh Lab, as for [UV2 Transfer](uv2-transfer.md).
- For a sweep: a model with a LODGroup shown in Mesh Lab, and a test suite.
- For a benchmark: a test suite with models in its Cases.

## The short way: send a wrong UV2 result

1. Show the model in Mesh Lab and set [UV2 Transfer](uv2-transfer.md) as you had it when the result was wrong.
2. Open **Developer**, then **Diagnostics**.
3. Press **Run UV2 Transfer and Capture It**. The tab UV2 Transfer opens and runs with its own settings.
4. Come back to Diagnostics. Under the buttons stands what the capture came to, with **Show File**.
5. Send the whole folder of the capture with your report.

A run you start in UV2 Transfer yourself is captured the same way with **Capture the next UV2 run** ticked first.

## Try many settings on one model

1. Press **New Suite**, or choose a suite you have in **Test suite**. A suite is a file of the project: click it and edit it in the **Inspector**.
2. Show the model in Mesh Lab.
3. Press **Run Sweep on the Model in Mesh Lab**. The number on the button is how many runs the suite asks for.
4. The sweep goes on when you leave the tab. Its progress and Cancel are at the bottom of the window.
5. When it is over, press **Show File**: a page compares the runs.

The settings of UV2 Transfer are put back at the end. The lightmap UVs of the last run stay on the model and are not saved: **Discard New UV2** in UV2 Transfer drops them and puts the import settings back.

## Controls

### Transfer capture

| Control | What it does |
|---|---|
| **Transfer capture** | A UV2 run written to files with everything that goes into it, so that it can be run again elsewhere. |
| **Run UV2 Transfer and Capture It** | Runs UV2 Transfer on the model in Mesh Lab, with the settings of its tab, and writes a capture of the run. |
| **Capture the next UV2 run** | The next run of UV2 Transfer, started in its own tab, writes a capture. It goes off again once it has. |
| **Capture the Model As It Is Now** | Writes the model's meshes in memory to files. No run is in such a capture, so it cannot be replayed. |
| **Replay Last Capture (Twice)** | Runs the transfers of the last capture again, twice, and compares the lightmap UVs with the captured ones. The scene does not change. |
| **Replay a Capture File…** | The same with a manifest.json you choose, from another project or computer. |
| **Compare Transfer Methods on Last Capture** | Runs every way of transferring UV2 on the last capture and writes how good and how fast each one was. |
| **Compare Transfer Methods on Test Meshes** | The same on simple meshes made for it. It needs no capture. |

### Sweep and benchmark

| Control | What it does |
|---|---|
| **Sweep and benchmark** | UV2 Transfer run with many settings or on many models, to compare. The UVs it makes are not saved into a model. |
| **Test suite** | The settings to try and the models to try them on: a file of the project, edited in the Inspector. |
| **New Suite** | Makes a test suite in the folder selected in the **Project** window, with 24 runs to start from. |
| **Run Sweep on the Model in Mesh Lab** | Runs UV2 Transfer on the shown model once for each combination of the suite's settings and writes a page that compares them. |
| **Run Benchmark on the Suite's Models** | Puts each model of the suite in the scene for a moment and runs every technique the suite names on it. The scene stays as it is. |
| **Rebuild a Report…** | Makes the comparison page again from the files of a run that Unity did not live to finish. From a folder with the runs of several models it takes one model, the one with the most files of one run (no more than 5 minutes between them); the line under the buttons names it. |

### Reports

| Control | What it does |
|---|---|
| **Reports** | Measurements of models, written to files. |
| **Probe the LODs of the Model in Mesh Lab** | For each face of the detailed LODs: the place on the simplest LOD it would take its lightmap UV from, and how well it fits. Needs two LODs or more. |
| **Export FBX Metrics of the Hierarchy Selection** | Numbers and UV pictures of each mesh of the LODGroup selected in the **Hierarchy**. |
| **Export FBX Metrics of the Project Selection** | The same for the FBX files selected in the **Project** window. |
| **Open the Reports Folder** | Opens the folder that holds every capture, sweep, benchmark and report. |
| **Show File** | Stands under a result: opens the folder with it. |

### Log

| Control | What it does |
|---|---|
| **Log** | What Mesh Lab writes to the Console. |
| **Level** | How much is written. The same setting as Log at the top right of the window. |
| **Show All Categories** | Stands here while a category is off: turns every one on again. |

Under **Level** stands a tick for each category of messages. Hold the pointer over one to read what it holds. A category that is off hides its errors too, and the tab says how many are hidden.

## What is saved and where

- Everything goes into the folder BenchmarkReports beside Assets: captures, sweeps, benchmarks and reports. It lies outside Assets, so Unity does not import it.
- This tab changes nothing in the model. The save buttons at the bottom write what the other tabs changed in it.
- A sweep and a benchmark switch Mesh Compression, Optimize Mesh and Weld Vertices off in the import settings of the models they run on, as every UV2 run does. A benchmark puts them back at the end, but for a model shown in Mesh Lab.
- The chosen test suite is remembered.

## If something is off

- "Select a model in the Hierarchy." Nothing is shown in Mesh Lab. Click the model in the **Hierarchy**.
- "Select a model with a LOD group in the Hierarchy." A sweep needs a LODGroup. [LOD Gen](lod-gen.md) makes one.
- "Choose a test suite, or make one with New Suite." **Test suite** is empty.
- "The suite has no valid settings to try." Open the suite in the **Inspector**: the line over the button says what is wrong with it.
- "Add models to the suite's Cases in the Inspector." A benchmark runs on the suite's own models, not on the one shown.
- "There are no reports yet." Nothing was written so far, so there is no folder to open.
- A model keeps its import settings off after a sweep or a benchmark. Open [UV2 Transfer](uv2-transfer.md) and press **Put Import Settings Back** on Check & Save.
- An error you expect does not show in the Console. A category may be off: press **Show All Categories**.

## Good to know

- The same commands stand in the menu **Tools > Mesh Lab > Diagnostics**. What they came to shows in this tab too.
- A sweep and a benchmark go on when you open another tab. Only one long job runs at a time, so their buttons are grey while another tab works.
- If the model changes while a sweep runs, the sweep stops and says so.
