# Light Probes: how others place them, and what Mesh Lab takes

Research of 2026-12-16, made after the Level_Plan report of that day (11 197
probes, 1 002 s). What each solution does is from its own documentation or
paper, read on that day. What Mesh Lab took from it is marked **done**,
**open** or **not taken**, as the code stands on 2026-12-23
([LIGHT_PROBES](LIGHT_PROBES.md) says how it works).

## What was read

| Solution | How it places probes | Source |
|---|---|---|
| Unity's manual, Light Probe Groups | By hand. Probes where the light changes; a dense cluster along a wall and a buffer of two probes on each side of it against leaking; a set in the dark between two lit places; direct light kept out of the probes (Mixed lights) against ringing | [Troubleshooting Light Probes](https://docs.unity.com/en-us/engine/6000.7/manual/lighting-overview/direct-and-indirect-lighting/light-probes/troubleshooting) |
| Unity Adaptive Probe Volumes | A regular grid in bricks of 4 × 4 × 4 probes, spaced 1, 3, 9 or 27 m by the density of the geometry; no probe is moved by hand. A probe that sees backfaces is invalid and takes its neighbours' light (dilation); a probe in a wall is moved out for the bake (virtual offset); leaks are cut per pixel by rendering layer masks (interior / exterior) and by sampling biases | [Concept](https://docs.unity.com/en-us/engine/6000.0/manual/lighting-overview/lighting/probevolumes/concept), [Light leaks](https://docs.unity.com/en-us/engine/6000.7/manual/lighting-overview/lighting/probevolumes/fixissues/troubleshoot-light-leaks) |
| Magic Light Probes (asset) | A volume filled on a grid (0.4 m in detail, 5 m over a level), then culled in passes: above a height, inside or too near geometry, out of every light's range, then kept at geometry intersections and edges, shading borders, contrast areas and near lights; probes of equal intensity and equal colour are merged. Needs its component on each light for the light-aware passes. The author recommends placing interiors by hand | [Main component](https://motiongamesstudio.gitbook.io/magic-light-probes/system-components-1/main-component.md), [Recommendations](https://motiongamesstudio.gitbook.io/magic-light-probes/getting-started-1/recomendations-to-use.md) |
| Wang, Khiat, Kry, Nowrouzezahrai 2019 | Probes on the skeleton (medial axis) of the free space, then moved by gradient descent to cover the geometry; about half the error of a regular grid at the same count | [Fast Non-uniform Radiance Probe Placement and Tracing](https://cs.mcgill.ca/~ywang411/ProjectPage/radiancei3d2019.md.html) |
| Octree probes for DDGI (Lund, 2024) | An octree refined where a probe's rays hit geometry; 9 261 grid probes down to 30 to 80 in its scenes; a child may land inside geometry, left as future work | [Thesis](https://lup.lub.lu.se/luur/download?func=downloadFile&recordOId=9168568&fileOId=9168570) |
| Rooms from geometry | Cells and portals by a watershed over the distance to geometry (Haumont 2003); rooms from walls, ceilings and openings with an energy over wall overlap, a separator kept only where a wall covers 20 % of it (Ambruş 2017) | [Volumetric cell-and-portal generation](https://diglib.eg.org/handle/10.2312/8755), [Room segmentation](https://people.csail.mit.edu/sclaici/pdf/ambrusclaici2017room.pdf) |

## What they agree on

1. **Density follows the change of light, not the geometry's detail.** Every
   solution starts dense and removes what predicts the same light (Magic Light
   Probes' equal-intensity and equal-colour passes, APV's coarser bricks in
   empty space). None puts a probe at a window, a door or a piece of furniture
   because it is one.
2. **A wall is handled as a wall, on both of its sides.** Unity's two probes on
   each side, APV's masks: light must not be interpolated through it.
3. **A probe in or near geometry is a defect.** All of them cull or move it.
4. **A room is an enclosure by walls.** The room papers measure how much of a
   separator a wall covers; none takes "a roof and something within 12 m".

## What Mesh Lab takes

* **Done.** One measure for every placement (`ProbeQuality`:
  the player's places and the objects lit by the probes, light from behind a
  wall, probes in colliders, pairs too close): point 2 and 3 as numbers.
* **Done.** A room is closed along its edge (`ProbeRoomFinder.IsRoom`,
  at most 30 % of it open to the street) and is not the inside of one object:
  point 4. Fixed glass is a wall and gets no probes: point 1.
* **Done in part: no probe because a thing is there.** Corners and furniture are
  now read from the shape of the air and weighed by how much the light changes
  there (`ProbeRoomStructure`, `ProbeStructurePlacement`). Doors and windows
  still get their pairs because they are openings (on Level_Plan 426 probes
  stood at windows on the day of this survey). By point 1 they should stay only
  where taking one out changes the light at a use point.
* **Open: a ruined room.** A room with holes in its roof fails "sees less than
  35 % of the sky" (`ProbeOutdoorSettings.RoomSky`). By point 4 the test is the
  walls along its edge, with the sky only telling a yard from a room; needs
  measurements on Level_Plan.
* **Done: after a bake, merge by light.** Magic Light Probes merges probes of
  equal light before a bake by its own estimate; Mesh Lab has the baked values
  (`ProbeBakedPrediction.TakeOut`, `ProbeBakedRefine`), offered as buttons of
  the step after a bake.
* **Not taken: a regular grid with per-pixel masks (APV).** It needs the
  project's render pipeline to sample it; the game uses Light Probe Groups.
* **Not taken: skeleton placement.** It serves ray-traced radiance probes that
  must see all geometry; a Light Probe Group must surround the places where
  objects stand, which the player's places already give.
