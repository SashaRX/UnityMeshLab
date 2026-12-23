<!-- lesson tab=texture_channel_packer order=130 minutes=5 -->
# Pack three grey maps into one texture

You will put separate grey images into the channels of one mask texture, see what a channel without an image gets, and check the result. You need two or three images, for example a metallic, an occlusion and a smoothness map. For a try any grey PNG will do. Your images are only read, and nothing is written until you press a save button.

## Open the tab
<!-- step tab=texture_channel_packer done=tab stay=yes -->

Press **Surface** in the first row of tabs, then **Texture Packer**. The settings are on the left. Beside them are three boxes, one for each texture it can make: **Albedo**, **Mask (MRCA)** and **Normal**. In a narrow window they stand under the settings.

## Give it a name and a place
<!-- step tab=texture_channel_packer target="Output > Base name" done=next -->

Select an FBX in the **Project** window. **Base name** and **Folder** are filled from it: the new texture will lie beside the model and carry its name. **Follow selected model** has to be ticked: it goes off when you type a name or choose a folder.

No model at hand? Type a name and choose a folder with **Browse…**.

## Find the mask
<!-- step tab=texture_channel_packer target="Mask (MRCA)" done=next -->

This box has a row for each channel: **R**, **G**, **B** and **A**. MRCA in the name is only the ending of the file, and **Suffix** changes it: it does not say what goes where. Which map goes where is up to your shader. For the Metallic workflow of Unity's Standard and URP Lit materials it is:

- R: metallic
- G: occlusion
- A: smoothness

**Holds** is a note for yourself, such as Metallic. It changes nothing in the texture.

## Drop the images
<!-- step tab=texture_channel_packer target="Mask (MRCA) > R > Reads" done=visible stay=yes -->

Drag the metallic map from the **Project** window or from a folder on the disk, and let it go anywhere on the row **R**. Do the same with occlusion on **G** and smoothness on **A**. Or press **Choose…** in the row and pick the file.

A small picture and the size appear in each row. **Included** has turned itself on. A row you have no image for stays empty.

## Check what each row reads
<!-- step tab=texture_channel_packer target="Mask (MRCA) > A > Reads" done=next -->

**Reads** says which channel of your image is taken. In a grey image R, G and B are the same, so any of them is right.

Look at the row **A**. It would read A, the transparency of the image, but a grey map mostly has none, and the channel would be white all over. So the tab has changed it to R and says "This image has no alpha: its R is read."

Does it still say A? Then your image has an alpha. If the map is in the grey picture, set **Reads** to R.

No image in **A**? Look at **Reads** in the row **R**; A keeps its **Value**.

## What an empty channel gets
<!-- step tab=texture_channel_packer target="Mask (MRCA) > Value" done=next -->

A row without an image has a **Value** instead: the whole channel gets it. It is 255, white, at first.

B is not used in this layout, so leave it. If you had no metallic map, you would set R to 0: at 255 the whole model would be metal.

## Look at the result
<!-- step tab=texture_channel_packer target="Mask (MRCA) > Preview" done=press stay=yes -->

Press **Preview**. The box shows the packed texture in small. It looks strange, and that is right: metallic shows as red, occlusion as green, and blue is full everywhere, because B has no image. Where smoothness, the alpha, is dark, it is see-through.

## Choose the size
<!-- step tab=texture_channel_packer target="Output > Width" done=next -->

All three textures get this size. Your images may have others: each is scaled whole. With **Square** on the height follows the width.

The preview goes when you change the size: press **Preview** again.

## Learn how to save
<!-- step tab=texture_channel_packer target="Save Included" done=next -->

**Save Included** writes every texture with **Included** on as a TGA file into **Folder**. In Assets it also gets the right import settings. If such a file is there already, the tab asks before it replaces it, and Ctrl+Z does not bring the old one back.

This was a try? Press **Clear All Slots** instead: it empties every row, and your images stay on the disk.

## Where next
<!-- step tab=texture_channel_packer done=next -->

- A saved mask does nothing by itself: drag it into the slots of your material. In the layout of this lesson the same file goes into Metallic and into Occlusion.
- No occlusion map yet? [Baking](../baking.md) makes one from the model.
- The page [Texture Packer](../texture-packer.md) tells how to put opacity into a colour texture, and what to do when a map comes out white.
