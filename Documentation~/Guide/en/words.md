<!-- page order=5 -->
# Words used in Mesh Lab

What the words on the tabs mean, in a line or two each. Look here when a page or a tooltip uses one you do not know.

## The model and its files

- **FBX**: the file a 3D editor (Blender, Maya, 3ds Max) saves a model to. Unity imports it; Mesh Lab can write into it.
- **Mesh**: the surface of an object: points joined into triangles. A model can have several.
- **Vertex**: a point of a mesh. It holds a position, a normal, UVs and, if there are any, a colour.
- **Triangle, polygon**: Unity shows triangles. An FBX can hold polygons with more corners; they are split into triangles at import.
- **Node**: an object in the hierarchy of a model: the root, a part, an empty.
- **Element**: a piece of a mesh that touches the rest nowhere, for example one bolt in a mesh of twenty bolts. The tab Collision calls it a piece.
- **Pivot**: the point an object turns and scales around. It is where the move handle stands in the Scene view.
- **Submesh, material slot**: the part of a mesh that wears one material. Each slot costs a draw call.
- **Prefab**: an object saved as a file, to be placed many times. A **variant** is a prefab built on another one, or on a model. An **instance** is one placed copy.
- **Importer**: Unity's settings of how a file is read. They stand in the Inspector when the file is selected in Project.
- **Sidecar**: a small file beside the FBX, with its name and `_uv2data` at the end. Mesh Lab keeps there what is not written into the FBX: lightmap UVs with Sidecar UV2 Mode on, collision, the settings of a model. Keep it in version control together with the FBX.
- **Canvas**: the picture in the middle of the Mesh Lab window. It shows the model, or its UVs laid flat.

## LOD

- **LOD** (level of detail): a simpler copy of a model, shown when the model is small on the screen. LOD0 is the full model, LOD1 is simpler, and so on.
- **LODGroup**: the Unity component that holds the levels and switches between them. The tab LOD Setup makes one and says when each level is shown.
- **Source level**: the level the others are made from, usually LOD0. The window marks it with (S).
- **Screen height**: how much of the screen's height the model takes. A LODGroup switches levels by it.

## UV and lightmaps

- **UV**: a flat map of the surface. It says which place of a texture each place of the model shows.
- **UV island**: a piece of that map in which everything hangs together. Other programs call it a shell or a chart.
- **Seam**: an edge where the map is cut, so its two sides lie in different places of the texture.
- **Lightmap**: a texture with light calculated in advance (baked). Static objects use it.
- **Lightmap UV**: a second map, made for the lightmap. On it no two places of the surface may share a spot, or they would share their light.
- **UV0, UV1, UV2**: the numbers of the sets. Unity counts from zero in one place and from one in another: the lightmap set is **UV1** in shaders and on the buttons over the canvas, and **UV2** in scripts (`mesh.uv2`), in the tab UV2 Transfer and in the step UV2 of Prepare. It is the same set. The first line of UV2 Transfer gives both names: "UV2, UV1 in the canvas".
- **Atlas**: one texture shared by many islands or many objects.
- **Padding**: the empty space between islands. Too little of it, and light bleeds from one island to the next.
- **Texel density**: how many pixels of a texture lie on a metre of the surface. When it differs between parts, one part looks sharper than another.
- **Overlap**: two places of the surface on the same spot of the map. Fine for textures that repeat, a fault in a lightmap UV.

## Surface

- **Normal**: the direction a point of the surface faces. Light is calculated from it, so normals decide whether an edge looks sharp or smooth.
- **Tangent**: a second direction at a point; normal maps need it.
- **Normal map**: a texture that bends normals, so a simple surface looks detailed.
- **Vertex colour**: a colour kept in the points of the mesh, without a texture. Shaders read it as a mask: dirt, wetness, wind.
- **Channel**: one of the numbers in a colour: R, G, B or A. Each can hold a mask of its own.
- **Ambient occlusion (AO)**: how much a place is closed in by what stands around it. Corners and cracks are darker.
- **Baking**: calculating something slow once and keeping the result in a texture or in the mesh.
- **High poly, low poly**: a detailed model and the simple one that gets its details as textures.

## Collision

- **Collider**: the shape physics sees instead of the drawn mesh.
- **Collision mesh**: a simple mesh made for a collider. Its name ends in `_COL`.
- **Convex**: without dents: a straight line between any two points of the shape stays inside it. A moving object (with a Rigidbody) can only use convex colliders or boxes, spheres and capsules.
- **Hull**: the tightest convex shape around something, as if it were wrapped in stretched film.
- **Primitive**: a box, a sphere or a capsule: the cheapest colliders.

## The scene

- **Light probe**: a point in the air where baked light is stored. Moving objects take their light from the probes around them.
- **Light Probe Group**: the Unity component that holds the probes.
- **NavMesh**: where characters can walk, calculated by Unity from the level.
- **Static**: a mark on an object that never moves. Unity bakes light only onto static objects.
- **Occlusion**: one object hiding another, or light not getting to a place.
