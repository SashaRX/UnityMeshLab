<!-- page tab=texture_channel_packer order=130 -->
# Texture Packer: pack grey maps into the channels of one texture

Takes separate images (metallic, occlusion, smoothness, an opacity mask) and puts them into the red, green, blue and alpha of one texture. It writes TGA files that Unity imports with the right settings.

First time here? Take the lesson [Pack three grey maps into one texture](lessons/texture-packer.md).

## When to use it

- Your shader wants one mask with a map in each channel, and you have a file for each map.
- The opacity of leaves or a fence is a separate image and has to go into the alpha of the colour texture.
- A texture set has odd sizes or formats, and you want all of it in one size with one naming.

A channel is one of the four numbers of a pixel: R, G, B or A. A grey map needs only one of them, so four grey maps fit into one colour texture: the game loads one texture instead of four.

This tab bakes nothing. An occlusion map of your model is made in [Baking](baking.md), and textures for a new light mesh in [Remesh & Bake](remesh-bake.md).

## What you need first

- The images: PNG, JPG, TGA, PSD or TIFF. They may lie anywhere on the disk, also outside the project. They are only read.
- The layout your shader reads: which map in which channel. For the Metallic workflow of Unity's Standard and URP Lit materials it is metallic in R, occlusion in G, smoothness in A.
- An FBX of the model, if the names should follow it. Without one you type the name and the folder.

No model has to be in the scene.

## The short way

A mask out of three grey maps:

1. Open **Surface**, then **Texture Packer**.
2. Select the model's FBX in the **Project** window. **Base name** and **Folder** are filled from it.
3. In the box Mask (MRCA) drop each image on the row of its channel: R, G, B or A. The whole row takes it.
4. Look at **Reads** in each row: the channel of your image that is taken. For a grey image it must be R, G or B. In the row A the tab sees to it by itself and says "This image has no alpha: its R is read." An image that does have an alpha is read by it there. If your map is in its grey picture, set **Reads** to R.
5. A channel you have no map for: set its **Value**. It is 255 (white) at first, and white in a metallic channel makes everything metal.
6. Press **Preview** to see the texture in the box.
7. Set **Width** in the box Output.
8. Press **Save Included**. It asks before it replaces a file.

Now put the texture into the slots of your material: the tab does not touch materials. The layout above goes into the Metallic slot, and the same file into the Occlusion slot.

## Put opacity into the colour texture

1. In the box Albedo leave **RGB input** at Whole RGB image and drop the colour image on **RGB**.
2. Drop the opacity image on **A**. Without an alpha of its own it is read by its R, and the row says so. If it has one, look at **Reads**: R is the grey picture, A is its transparency.
3. Press **Preview**: a checkerboard shows through where the texture is transparent.
4. Press **Save This One**, or go on with the other textures and save all at once.

If the colour image has its own alpha, step 2 is not needed: **Alpha from RGB image** takes it.

## Convert and resize a texture set

Drop a whole image on **RGB** of Albedo, Normal or, with **RGB input** at Whole RGB image, of the mask. All three are saved at one **Width**. An image of another size is scaled whole, nothing is cropped: a wide image comes out squeezed into a square one unless you turn **Square** off.

## Go on with the next model

1. Select its FBX. The name changes, the images stay.
2. The tab warns "Images are from Crate, the name is now Barrel." Press **Clear All Slots** and drop the new images.
3. Do the images belong to this model too? Press **Keep the Images**.

## Controls

### Images

| Control | What it does |
|---|---|
| **Images** | What to drop where, and what is wrong with the images. |
| **Keep the Images** | Stands here when the name changed after you dropped the images. Press it if they are right for the new name. |
| **Clear All Slots** | Empties all three textures, to start with the next model. The files on disk stay. |
| **Read Files Again** | Reads every image from disk again. A changed file is noticed by itself when you come back to Unity, and before a save. This is for one that was missed. |

### Output

| Control | What it does |
|---|---|
| **Output** | Name, place and size of the saved files, for all three textures. |
| **Follow selected model** | Takes the name and the folder from the FBX you select, or from the one FBX a selected prefab or scene object is made from. A leading SM_ is left out. Typing a name or choosing a folder turns it off. |
| **Base name** | The files are named after it: T_ in front, the suffix behind. |
| **T_ prefix** | Puts T_ in front of the name, unless it is there already. |
| **Folder** | Where the files go. A folder of the project is written from Assets on: Assets/Props. In Assets they get the right import settings. The folder must exist. |
| **Browse…** | Chooses the folder in a window. |
| **Width** | Width of all three textures in pixels. 1024 at first. |
| **Square** | The height is the same as the width. |
| **Height** | With **Square** off: the height in pixels. |
| **Save Included** | Writes every texture with **Included** on, all together. The number is how many. |

### The three textures

| Control | What it does |
|---|---|
| **Albedo** | The colour texture, with opacity in A if you need it. Imported as colour. |
| **Mask (MRCA)** | Grey maps, one in each channel. MRCA in the name is only the ending of the file, and **Suffix** changes it: it does not say what goes where. Imported without colour correction, so the shader gets the numbers as they are. |
| **Normal** | The normal map. It takes a whole image and is imported as a normal map. |

### In each texture

| Control | What it does |
|---|---|
| **Included** | **Save Included** writes this texture. It comes on when you drop an image and goes off when you take out the last one. |
| **Suffix** | The end of the file's name. The full name stands under it. It changes only the name, not the way the file is imported. |
| **RGB input** | Whole RGB image: one file gives red, green and blue. Separate R / G / B: a file for each. Not in Normal. |
| **RGB** | The image for all three colour channels. |
| **R**, **G**, **B** | The image for this one channel. |
| **A** | The image for alpha. It goes before the alpha of the RGB image. Not in Normal. |
| **Alpha from RGB image** | The alpha of the RGB image is used. In Normal, off makes the alpha white. |
| **Reads** | Which channel of the dropped image is taken. For a grey picture R, G and B are the same. A is its transparency: white all over if it has none. So the row A changes to R by itself for an image without an alpha, and back to A for the next one that has it. An R, G or B you choose there stays for the next images too. |
| **Value** | A channel without an image has this value everywhere: 0 is black, 255 is white. |
| **Holds** | A note for yourself, such as Metallic. It changes no texture. |
| **Choose…** | Chooses the image in a file window instead of dropping it. |
| **×** | Empties the slot. |
| **Preview** | Builds the texture small and shows it here. Any change to the images or their settings takes the picture away: press it again. |
| **Save This One** | Writes this texture alone, included or not. |

## What is saved and where

- One TGA for each texture, 32 bits with alpha, in **Folder**. A name looks like T_Crate_MRCA.tga.
- A save asks before it replaces files. Ctrl+Z does not bring the old ones back. Materials that use a replaced texture keep it and show the new picture.
- The files of one save are written all together or not at all. After **Cancel** the old ones are as they were: "Cancelled: no file was changed."
- In Assets the textures are imported with the settings of their kind. Outside Assets you get only the file.
- Your images are never changed and never copied into the project.
- The slots, names and settings come back when you open the project again. A result that was not saved does not exist: **Preview** is only a picture.

## If something is off

- Everything is glossy, or the alpha is white all over. The row A reads the alpha of a grey image that has none. It says so in yellow: "This image has no alpha: the channel is white." Set **Reads** to R. The tab does it by itself only for an image you have just put in; a row kept from an earlier session stays as it was.
- The whole model is metal. The metallic channel has no image, and its **Value** is 255. Set it to 0.
- Shiny and dull are the wrong way round. Your map is roughness and the shader wants smoothness, its opposite. The tab does not invert: do it in your image editor.
- "Mask (MRCA) has no image: drop one or untick Included." The texture is included but empty.
- "Select an FBX: Cube is not made from one." **Follow selected model** is on and the selected object comes from no FBX. The name stays as it was. Select an FBX, or type the name.
- "Select the FBX: Street is made from several models." The tab cannot tell which one you mean. Click the file in the **Project** window.
- "The output folder is not there: choose another one." Folders are not made for you. Press **Browse…**.
- "Unity ignores this output folder; choose an importable folder". Its name starts with a dot or ends with ~.
- "Normal would be saved as T_Crate_Albedo.tga like another texture: choose another suffix." Two textures have the same **Suffix**.
- "Albedo would replace one of its own images: choose another name or folder." One of your images has the name and the place of the result.
- "Could not be read" in a slot. Hold the pointer over it for the reason. For a PSD it is often "PSD has no saved composite. Save with Maximize Compatibility enabled in Photoshop." Or save it as a PNG.
- "Not read yet: press Read Files Again." in a slot. The reading was cancelled before this image. Press that button.
- You painted on an image, and its row still shows the old one. Press **Read Files Again**, then **Preview**.

## Good to know

- Not read: BMP, EXR, PSB, a TGA with a palette, PSD and TIFF in CMYK, Lab or indexed colour. Save them as PNG.
- The result has 8 bits a channel, also from 16-bit images.
- An image may be up to 16,384 pixels a side.
- The green channel of a normal map stays as it is. If the map was made for another program and its bumps look like dents, invert that channel in your image editor.
- When you change **RGB input**, the images of the other way stay in their slots and come back with it. They are not saved meanwhile.
