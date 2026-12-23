# Texture Packer

How the Texture Packer tab reads textures from anywhere on disk and writes TGA files into the project without holding the editor
and without losing a file. The panel, its texts and its settings are in `Editor/Textures/TextureChannelPackerPanel.cs`.

## Reading a source

- **Hover and drop never touch the disk.** A look at a network path can block the editor for seconds. A drop only takes the
  path and shows the slot as loading; the load finds out what is wrong with the file.
- **One load per file, two decoders at most** (`TexturePackingLoad`). Slots with the same file share its load. A slot that is
  cleared or replaced cancels a load nobody else uses, so an old result cannot come back into it.
- **TGA, PSD and TIFF** are decoded on a worker from a stream (`TexturePackingImage`, `TexturePackingPsd`,
  `TexturePackingTiff`). Sizes in the header are checked before a buffer is made. PSD and TIFF stop at 64 megapixels.
- **PNG and JPEG** go through `UnityWebRequestTexture` with a `file://` address: Unity decodes them off the main thread, without
  mipmaps. The pixels are copied 4 MiB a step where the texture is RGBA32, and in steps of 2 ms where it is not.
- **A file that changes while it is read is refused.** On Windows the file is held open for reading and its identity is
  compared; elsewhere its contents are hashed before and after.

What the decoders take. A file they refuse can be saved again as an RGB PNG or as a plain TIFF.

| Format | Read | Refused |
|---|---|---|
| TGA | Raw or RLE; 24 or 32 bits, or 8-bit grey; up to 16,384 pixels a side | Palettes |
| PSD | The merged image saved in the file, RGB or grey, with its alpha; 8, 16 or 32 bits; raw, RLE or ZIP | CMYK, Lab and indexed colour, PSB; a file without a merged image: Photoshop writes one only with **Maximize Compatibility** on |
| TIFF | The first image, RGB or grey, with at most one alpha; strips or tiles; 8 or 16 bits or 32-bit float; raw, PackBits, LZW or Deflate; up to 16,384 pixels a side | CMYK and palettes, BigTIFF, JPEG inside a TIFF, prediction on float data, reversed bit order |
| PNG, JPEG | What Unity reads | |
| BMP, EXR and others | | Always |

Everything becomes 8 bits a channel: 16 bits are reduced, floats are clamped to 0..1. Unsaved edits of a PSD's layers are not
in its merged image.

## Building the output

`TexturePackingImage.Compose` scales every source over its whole area with bilinear sampling of the stored bytes: no gamma
conversion, no crop, no new normalisation of normals. From 262,144 pixels on, the rows run in parallel on at most four workers. The
outputs are made one after another, so that several large buffers are never held together. The preview is the same function at
256 pixels at most.

## Writing

`TexturePackingFiles` writes in this order:

1. Hash the outputs that exist, then ask whether to overwrite them.
2. Write each result beside its target as `.meshlab-texture-<guid>.tmp`. Unity does not import names that start with a dot.
3. Compare the existing outputs with the hashes. Size and time are not enough: a program can keep both. A file that has appeared
   or changed since the question stops the save; the next save asks again.
4. Swap all files in within one asset editing scope, with auto refresh held.
5. Check on a worker what was displaced. On a mismatch, or when a later file fails, the earlier ones are put back. A backup stays on
   disk when somebody has edited the output in between.
6. Import one output per editor update (`TexturePackingImports`). This queue goes on when the window closes, and it is
   emptied before scripts reload or the editor quits: a file already in the project must get its import settings.

The `.meta` file is never touched, so an overwritten texture keeps its GUID. Unity's own import of a large texture still holds the
editor; it cannot be split.

Import settings: Albedo is sRGB with *Alpha Is Transparency*, MRCA is linear, Normal is a normal map. All have Max Size 8192 and
Non-Power of 2 set to None.

## Traps with files

- `File.Replace` can fail after it has moved the original to the backup name. The original is then put back by hand.
- On FAT and exFAT a file's index can change with a rename. Across our own renames such a file is held only to its volume.
- Whether two names are one file depends on the folder, not on the system: macOS volumes and single Windows folders can go either
  way. `ComparisonForDirectory` tries it with a file.
- Symbolic links and junctions are resolved before an output is compared with the sources and with `Assets`.
- A replaced hard link is cut off from its other names; those keep the old contents.
- Unity ignores folders such as `Textures~`. They are refused before the export and not found out by a missing importer.

## The tab

`Editor/Tools/TextureChannelPackerTool.cs` keeps the panel while a load or a save is running behind another tab, and lets go of
it and its textures when nothing runs. Closing the window cancels, but not once files are swapped in. Settings are written to
the project's editor preferences.

`TextureChannelPackerWindow` is the tab's old window of its own. It has no menu item and stays only so that a saved
layout which holds it opens the tab with the old settings. They are written right before the tab reads them: the hub saves a
tab's own settings whenever it loses focus, and a save in between once wrote the defaults over them.

Tests: `TextureChannelPackerTests`, `TexturePackingFormatIntegrationTests`, `TexturePackingLoadReviewTests`,
`TexturePackingPsdTests`, `TexturePackingTiffTests`.
