<!-- lesson tab=vertex_color_baking order=100 minutes=5 -->
# Bake soft shadows into a prop

You will bake ambient occlusion, the soft shadow in corners and gaps, into the vertex colours of a model, see it in the Scene view and adjust it. Take a crate, a chair or another prop with some depth. No file changes until you press a save button, and the lesson does not ask you to.

## Open the tab
<!-- step tab=vertex_color_baking done=tab -->

Press **Surface** in the first row of tabs, then **Baking** in the second. The tab takes a model in the scene and writes shading or colours into it.

## Show it a model
<!-- step tab=vertex_color_baking done=model -->

1. If the scene has no model, drag an FBX file into it from the **Project** window.
2. Click the model in the **Hierarchy**.

The tab still says "No model selected"? Then the object is only a parent of several meshes. Click one mesh under it for this lesson. For all of them at once there is **Hierarchy Mode**.

## Choose what to bake
<!-- step tab=vertex_color_baking target="AO" done=next -->

There are two rows of buttons. The first says where the result goes: press **Vertices**, into the points of the mesh. The second says what it is: press **AO**.

**Textures** would make an image instead. It needs good UVs and a place in the material, so it is not for the first try.

## Look at where it is stored
<!-- step tab=vertex_color_baking target="Bake > Target" done=next -->

A vertex colour has four numbers: R, G, B and A. The result goes into one of them, at first R. The shader of your model has to read the same one.

Unity's own Lit and Standard materials do not read vertex colours at all. For real work, ask whoever wrote the shader which channel it takes. For this lesson leave it as it is: the preview shows the result under any material.

## Look at the radius
<!-- step tab=vertex_color_baking target="Bake > Radius" done=next -->

A surface darkens what is nearer to it than this. The tab set it to a fifth of the model's size, a good start.

Too large, and the whole model turns grey. Too small, and only the tightest corners get dark.

## Bake
<!-- step tab=vertex_color_baking target="Bake Vertex AO" done=finish -->

Press **Bake Vertex AO**. The strip at the bottom of the window shows the progress and **Cancel**. A small prop takes a moment.

## See the result
<!-- step tab=vertex_color_baking target="Show and Apply > Show on Model" done=next -->

Look at Unity's Scene view, not at the view inside this window. The model stands there in grey: white is open, black is closed in. Your materials are not gone, this is a preview. **Show on Model** turns it off and on.

The lower part is dark because **Ground Plane** counts a floor under the model. For a lamp on a ceiling you would turn it off and bake again.

Is a large flat side one even tone? The value lives in the points, and that side has only its corners.

## Adjust it
<!-- step tab=vertex_color_baking target="Adjust > Contrast" done=next -->

Move **Contrast** and **Brightness** and watch the model. This works at once, without a new bake. **Smooth Along Surface** takes away spots. **Reset** puts everything back.

## Learn how to save
<!-- step tab=vertex_color_baking target="Overwrite FBX" done=next -->

So far the result is only in this window. It is lost when you close the window, press Play or compile a script.

- **Overwrite FBX** writes it into the model's own file, as the preview shows it. A window asks first. Ctrl+Z does not bring the old file back.
- **Export New FBX** writes a new file and leaves the old one.
- **Apply (Not Saved)** only puts it into the meshes in memory, to see it under your own materials.

This was a try: press **Clear** in the box Show and Apply to drop the result.

## Where next
<!-- step tab=vertex_color_baking done=next -->

- To paint masks and colours with layers, or to save a model in several colours, press **Vertices**, then **Colours**. The page **Baking** has examples.
- To get an occlusion map for an ordinary material, press **Textures**, then **AO**. **Texture Packer** then puts it into one texture with other masks.
- For a whole room, turn on **Hierarchy Mode**.
