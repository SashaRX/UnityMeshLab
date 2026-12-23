using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // An open space is too large for the interiors' 5 cm voxels: it is read as columns, each with the places a player can stand
    // at (a floor and the free height over it), found by rays through the colliders that stop the player.
    internal sealed class ProbeOutdoorSettings
    {
        // Side of a column. One ray per column: an obstacle thinner than this can be missed.
        public float ColumnSize = .5f;
        public float PoseHeight = 1.7f;
        public float StepHeight = .4f;
        // The player climbs onto a ledge up to this height over where it stands (a vault: a truck's bed, a container's floor, a
        // crate), when the top is level within ClimbSlope and the body passes over the edge; 0: no climbing, steps alone.
        // The game's vault takes a level top only (no roof's pitch, no ramp).
        public float ClimbHeight = 2.1f;
        public float ClimbSlope = 1f;
        // How far ahead the top may be: the vault reaches past a lip no one stands on (a truck's bed that sticks out under a
        // container's door) to the floor beyond. Columns of ColumnSize up to this distance.
        public float ClimbReach = 1f;
        // Steepest ground the player stands on, degrees from the horizontal.
        public float MaxSlope = 45f;
        // A NavMesh triangle marks the floor of its column within this height of it.
        public float NavMeshReach = 1f;
        // Without a NavMesh the ground is told from roofs by walking: the floors a player gets between by steps form pieces,
        // and a piece smaller than this share of the largest (a roof no stairs lead to, the top of a kiosk) is not reached.
        // 0: every place with room to stand counts.
        public float GroundShare = .1f;
        // A walkable piece other than the ground whose lowest point stands more than this over the ground around it is a roof,
        // the top of a wall or of an invisible level bound: no probes there. 0: any height.
        public float MaxRaisedFloor = 6f;
        // Without a baked NavMesh one is built for the player (ProbeNavMeshCapture.Build): its body's radius. Thin, so the
        // ground along a wall is in; off: the ground is told from roofs by walking alone (GroundShare).
        public float AgentRadius = .2f;
        public bool BuildNavMesh = true;
        public long MaxColumns = 4_000_000;

        // Every place gets a probe low over the ground and one above it (ProbeOutdoorPlacement). No probe of the open ground
        // is further than this from the next one of its level; the open ground between the places where the light changes
        // gets no more.
        public float MaxSpacing = 12f;
        public float LowHeight = .5f;
        public float HighHeight = 2.5f;
        public float MinClearance = .15f;
        // The two probes of a node closer than this (under a low ceiling) are one probe.
        public float MinLayerGap = .5f;
        // Neighbouring floors further apart in height than this are two levels (a bridge over a road, the top of a wall by
        // a ramp): each level gets its own probes.
        public float LevelGap = 2f;
        // Where the light changes (the edge of what is overhead, the ways into the rooms): metres between the probes along
        // it, on each side. 0: the light's changes are not looked for, the open ground gets MaxSpacing alone.
        public float EdgeSpacing = 6f;
        // With EdgeSpacing 0 (the probes chosen by the error): under what is overhead, along its edge, probes this far apart,
        // on the covered side alone. A canopy, a gazebo or an arcade is a volume of its own light, and the error's places
        // under a small one are too few to ask for probes there. 0: none.
        public float CoverEdgeSpacing;
        // What is overhead within this height shades the place under it: a canopy, an arcade, a balcony, a bridge. Higher
        // things (a tall facade's cornice, a crane) shade softly and are left to the open ground's probes.
        public float CoverHeight = 8f;
        // Cover in specks is no shade of its own (a lamp's head, the gaps of a tree's crown, a wire): a covered piece smaller
        // than this, in square metres, or narrower than three columns counts as under the sky, and a piece of sky that small
        // within cover as covered. 0: every speck counts.
        public float MinCoverArea = 6f;
        // The sun's shadow in specks is no shadow of its own (a pole's, a wire's): a piece smaller than this, in square metres,
        // or narrower than three columns counts as sun, and a fleck of sun that small within a shadow as shadow. Smaller than
        // cover's: a low thing's shadow (a barricade's, a car's) is dark all through and a volume of its own, a lamp's head
        // overhead is not. 0: every speck counts.
        public float MinShadowArea = 2f;
        // A place in a room's box with nothing over it up to this height is under the open sky, the open space's.
        public float OpenSkyHeight = 50f;
        // The sun: the direction towards it (zero: no sun is looked at) and its size in degrees (a light's Baked Shadow Angle).
        // Where its shadow begins is a change of the light like the edge of what is overhead; the edge goes through the middle
        // of the penumbra, read by rays over the sun's disc. ProbeRun sets them from the scene's main directional light when its
        // light is baked into the probes.
        public Vector3 SunDirection;
        public float SunAngle;
        // Use an enabled BakeryDirectLight for the single-sun shadow model when available.
        public bool BakeryLightSources;
        // Rays to the sun start this high over the ground (between the two probes of a place) and look this far.
        public float SunHeight = 1.5f;
        public float SunReach = 300f;
        // The scene's geometry is read this far past the region towards the sun, for what throws its shadow in.
        public float SunFetch = 120f;

        // The check, as for the rooms (ProbeLayout.MeasureAt): points over the open ground every MeasureStep metres on the
        // world's multiples, MeasureHeight over it (where a player's body takes its light), measured against these probes and
        // the rooms' around them. Is each inside the probes' tetrahedra, and how much of its light comes from probes behind a
        // wall?
        public float MeasureStep = 2f;
        public float MeasureHeight = 1f;
        // Pairs added in one round, no two closer than RepairSpacing.
        public float RepairSpacing = 3f;

        // The choice by the error the player would see (ProbeOutdoorOptimizer). A place fails when the blend of its probes is
        // off from the true light by more than SunTolerance in the sun seen (over BodyRadius around it) or SkyTolerance in the
        // sky seen (SkyRays rays up to SkyReach), when probes behind a wall weigh more than LeakTolerance in it, or when it is
        // outside the probes. Off: the probes where the light changes (ProbeOutdoorPlacement) and the check's repairs.
        public bool Optimize = true;
        // The tab's Glass separates light: clear glass passes the light of the probes behind it.
        public bool GlassIsolates = true;
        public float SunTolerance = .25f;
        public float SkyTolerance = .15f;
        public float LeakTolerance = .1f;
        public float BodyRadius = .5f;
        public int SkyRays = 24;
        public float SkyReach = 60f;
        // The scene's geometry is read this far around the region, for the sky's rays.
        public float SkyFetch = 30f;
        // Rounds stop when this share of the places or less fails, at MaxProbes (0: no budget), when a round fixes fewer than
        // MinGainPerProbe places for each probe it adds, or after MaxRounds. With a budget the target is no place failing: the
        // budget is spent where it still gains.
        public float TargetBadShare = .08f;
        public int MaxProbes;
        public float MinGainPerProbe = .1f;
        public int MaxRounds = 30;
        public int PairsPerRound = 150;
        // A pair of a round stands at least this far (across, on its level) from the pairs of the rounds before it: a place
        // still failing beside one (by a car's or a skip's shadow, which no probe at LowHeight and HighHeight sees whole)
        // gets no pile of pairs half a metre apart, one more each round. 0: none.
        public float RoundSpacing = 1.5f;
        // A support against light from behind a wall stands at least this far (across, on its level, nothing between the two)
        // from a support there already, while the place takes less than HeavyLeak of its light through the wall: along a
        // plinth or a fence each place by the wall asked for its own, a row of pairs half a metre apart (Level_Plan,
        // 2026-12-17). A place that takes most of its light through the wall, or through a slab, gets its support all the
        // same. 0: none held off.
        public float SupportSpacing;
        // A leak past this weight is fixed (the referee's probe, the rooms' isolation under the structure placement); one under
        // it is measured, reported and left to the blend. A quarter of the light from behind a wall already shows; less
        // hides in the blend (SashaRX, 2026-12-22: 0.5 left ~580 places of Level_Plan between .25 and .5 unfixed).
        public float HeavyLeak = .25f;
        // A failing place gets a pair of a round only when its error is this many times its tolerance (the sun's, the sky's or
        // the light from behind a wall, whichever is worst): probes stand where the light's structure is (corners, the
        // shadow's outline, what is overhead), and a place a little off between them is left to their blend. On Level_Plan
        // (2026-12-17) the check's own pairs were 1 791 of the open space's 4 242 probes, half of them for an error under
        // twice the tolerance. A place outside the probes, or with light through a slab, gets its pair all the same.
        // 1: every failing place.
        public float RepairFrom = 1f;
        // A place failing by the sun's error gets its pairs on both sides of the nearest edge of the sun's shadow within this.
        // 0: at the place itself, which fixed more places per probe on the police station's street (11.6 % failing with 2 852
        // probes against 18 % with 3 012).
        public float SunEdgeReach;
        // After the rounds, passes over the tetrahedra's edges (ProbeBakedPrediction's gaps on the sun the probes see): an edge
        // at least SunGapLength long from a probe the others predict badly to one the sun's shadow sets apart, its middle over
        // the ground the player reaches, no wall across it, gets a pair where the shadow crosses it, SunGapSide each way along it.
        // The error's places, MeasureStep apart, pass a blend within a body's width of a shadow's edge, and leave the edges
        // across it 3 to 7 m long; on Level_Plan the share of the player's points with the sun off by over .25 went from 18 % to
        // 13 % in two passes (a pair at the middle of the edge or a probe on the crossing did less). One by default: on Level_Plan,
        // after the same rooms, one pass came to 3 054 open-ground probes against two passes' 3 359, and the rooms' places
        // leaking light to 328 of 16 893 against 338. 0: none; none with a budget.
        // Before the rounds, pairs along the edge of the sun's shadow (ProbeShadowEdges): a probe on each side of the edge,
        // ShadowEdgeSide off it, low and over the player's head, each at the edge as it stands at that height; the corners of
        // the shadow's outline first, ShadowCornerSpacing apart, the straight runs ShadowEdgeSpacing apart. The error's places
        // alone leave the edge to chance: on Level_Plan (16.12) no probe stood for the edge, 1 256 stood at failing places
        // scattered beside it. 0: none (the tab turns it on).
        public float ShadowEdgeSpacing;
        public float ShadowCornerSpacing = 3f;
        // The shadow's outline is straightened to a polygon that stands no further than this from its edge: the polygon's
        // vertices are the shadow's corners. Under it the steps of the columns along a slanting edge would be corners.
        public float ShadowOutlineTolerance = .75f;
        public float ShadowEdgeSide = .75f;
        // Under a sun with a size a side's probe stands past the penumbra, looked for this far off the edge. 0: ShadowEdgeSide
        // off the edge whatever the sun's size.
        public float ShadowPenumbraReach = 3f;
        public int SunGapRounds = 1;
        public float SunGapLength = 3f;
        public float SunGapSide = .8f;
        // A crossing of the sun's shadow within this (across, on its level) of one a pass put a pair by before gets none: the
        // pairs of neighbouring edges are not piled by a car's or a skip's shadow. 0: no limit.
        public float SunGapSpacing = .75f;
        // Then probes no place needs are taken out (PruneRounds rounds), and probes closer than DuplicateDistance are one.
        public bool Prune = true;
        public int PruneRounds = 4;
        // With a budget (MaxProbes): the rounds may add this share over it, and the probes the places lean on least are taken
        // out after; then again, BudgetCycles times, while a cycle ends with fewer places failing.
        public float BudgetHeadroom = .25f;
        public int BudgetCycles = 3;
        // Units taken out together stand PruneSpacing apart; a failing place that fails worse by PruneWorsen is harmed too;
        // after PrunePutBacks put-backs a round that still harms is put back whole.
        public float PruneSpacing = 6f;
        public float PruneWorsen = .1f;
        public int PrunePutBacks = 3;
        // Last, when every probe is placed: units closer than MergeDistance across (on one level), put for different places,
        // become one at their middle when no place fails for it (as the clean-up decides), MergeRounds times. 0: no merging.
        // On the police replica at 2 %: 1.25 took out 657 of 4 660 probes, the piles 79 → 3, the sun's error 15.2 → 15.1 %.
        public float MergeDistance = 1.25f;
        public int MergeRounds = 3;
        // The last step, over the whole set (the rooms' probes and the open space's): points round every probe of the rooms
        // that take light through a wall or a slab from a probe on its far side get a support on their own side, one for each
        // probe that lights them so, while the budget lasts and no place that passed fails for it (ProbeOutdoorOptimizer.Compose).
        public bool Compose = true;
        // The rounds end when no probe behind a wall is left to try (ProbeSupportQueue); this only guards against a loop
        // that would not end. On Level_Plan they end after 22.
        public int ComposeRounds = 64;
        // A support goes back when a place that failed already fails worse for it by this much of its score (a whole
        // tolerance: the leak by LeakTolerance, the sun by SunTolerance, the sky by SkyTolerance). PruneWorsen, a tenth of
        // one, would take back nearly every support: a support moves the light of the failing places round it a little.
        public float ComposeWorsen = 1f;
        // Objects lit by the probes more than UsersBelow under the lowest place of the ground or UsersAbove over the highest
        // are not the player's (a model parked out of sight): left out.
        public float UsersBelow = 10f;
        public float UsersAbove = 40f;
        public float DuplicateDistance = .25f;
        // The places' kinds (ProbeOutdoorSurface.Classify): a storey; a room's walls within RoomReach in RoomWalls of eight
        // directions, RoomEyeHeight up; a wall at least a storey tall and RoomWallWidth wide and no plant (PlantWords in its
        // path); the ground around within RaisedReach, out to RaisedFarReach where all within RaisedReach is as high.
        public float Storey = 2.5f;
        public float RoomReach = 12f;
        public int RoomWalls = 6;
        public float RoomEyeHeight = 1.5f;
        public float RoomWallWidth = 3f;
        public float RaisedReach = 15f;
        public float RaisedFarReach = 60f;
        // A room sees less of the sky than this (SkyRays rays up to SkyReach from RoomEyeHeight): walls on most sides and a
        // roof with open sides that let the sky in are a covered street.
        public float RoomSky = .35f;
        // A place under an object of its own (no part of the shell) at least ObjectHeight tall and no wider than ObjectWidth
        // across its shorter side is inside that object (a bus, a trailer, a container), which is no room
        // (ProbeRoomFinderSettings.OneObjectShare).
        public float ObjectWidth = 3.2f;
        public float ObjectHeight = 1.5f;
        public string[] PlantWords = { "leaf", "leaves", "tree", "foliage", "bush", "grass", "ivy", "pine", "birch", "crown" };
        // A sparse shell over the level's outer bounds: along the region's sides low over the lowest ground and EnvelopeMargin
        // over the highest place the player reaches, and over the top. Whatever moves anywhere in the level's volume (a jump, a
        // thrown thing, debris) is then inside the probes, not lit by the hull's extrapolation. Its spacing grows with the
        // distance from the player's places: EnvelopeSpacing over them, EnvelopeGrowth more for each metre away, at most
        // EnvelopeFarSpacing.
        public bool Envelope = true;
        // The objects lit by the probes (dynamic ones, and static ones that take their GI from the probes) are checked too,
        // on or off the NavMesh: each inside the probes, a probe added by one that is not.
        public bool CheckProbeUsers = true;
        public float EnvelopeSpacing = 12f;
        public float EnvelopeFarSpacing = 48f;
        public float EnvelopeGrowth = .5f;
        public float EnvelopeMargin = 4f;
        // A place a model stands on gives its probes to the nearest free place within this.
        public float PlaceReach = 1f;
        // The open ground within this of a wall that keeps a room's light in: its capsule centres are held by every step of the
        // open space as the rooms' are (ProbeOutdoorOptimizer.StreetChecks). 0: none.
        public float StreetGuardReach = 3f;
        // The corners of the walls round the ground the player reaches get their own probes (ProbeOutdoorPlacement.Corners):
        // an outer corner one at the turn and one on each face CornerReach before it, an inner corner one in it, each
        // CornerOffset off the faces. A face shorter than MinCornerFace, or with less room than two columns in front of it,
        // makes no corner (a seam, a gap between two modules, a pilaster). With Corners the check also puts the probes of a
        // place that takes light from behind a wall on its side of that wall (ProbeOutdoorOptimizer.Support).
        public bool Corners = true;
        public float CornerOffset = .75f;
        public float CornerReach = 2f;
        public float MinCornerFace = 1.5f;
        // Also the corners of walls that stand aslant to the world's axes, read from the walls' outline (ProbeWallCorners).
        public bool OutlineCorners;
        // The air over the places is read in layers with the light of each cell and joined into volumes of one light
        // (ProbeAirField) for the run's author to look at, also where the probes are placed by the rounds. With
        // StructurePlacement they are read in any case: the probes come from them.
        public bool AirLayers;
        // The probes are read from the structure of the air (ProbeStructurePlacement): the vertices of its volumes of one
        // light and of its outline, one selection by weight, the last pass; the rounds, the clean-up and the passes across the
        // sun's shadow are not run. Off: the placement by the check's rounds.
        public bool StructurePlacement;
        public ProbeStructurePlacementSettings Structure = new ProbeStructurePlacementSettings();
        // Also the corners of what stands on the open ground and is no wall (ProbeObjectCorners): a van, a container, a
        // stall. An object counts from ObjectMinSide across its narrow side and ObjectMinHeight tall up to ObjectMaxSide
        // across; its places stand ObjectCornerOffset off both faces of a corner, on the ground within ObjectFootGap of
        // its foot, and only where the object itself is met within ObjectCornerDepth of its box's corner (a tree's box has
        // air there).
        public bool ObjectCorners;
        public float ObjectMinSide = 1.2f;
        public float ObjectMinHeight = 1.2f;
        public float ObjectMaxSide = 12f;
        public float ObjectCornerOffset = .5f;
        public float ObjectFootGap = .6f;
        public float ObjectCornerDepth = .5f;

        // After the whole set's measure, the final pass over it (ProbeFinalPass): a probe closer than 0.6 m to another of
        // another part of the set, in sight, is merged into it, a probe in a collider is moved out, and whatever makes a place
        // that passed fail is taken back.
        public bool FinalPass = true;

        public ProbeOutdoorSettings Copy() => (ProbeOutdoorSettings)MemberwiseClone();
    }

    internal struct ProbeOutdoorSpan
    {
        public float floor;
        // Underside of whatever is over the floor; infinity under the sky.
        public float ceiling;
        public Vector3 normal;
        // A room's place: how far its foot stands over the floor the player walks beside it, the top of a thing (ProbeRoomFloors).
        public float raised;
        public bool reachable;
        // Reached by climbing onto a ledge, or walked to from one; then the floor the climb started from.
        public bool climbed;
        public float climbBase;
        // Inside a room the interior calculation covers: walked through, given no probes here.
        public bool interior;
        // Outside, one step from a roofed place inside a room with nothing in the way: a doorstep.
        public bool entrance;
        // Something is overhead (MarkCover): a roof, a canopy, a bridge, a crown.
        public bool covered;
        // Out from under cover, in the sun's shadow (MarkSun); false where the sun is not looked at.
        public bool shaded;
        // In the sun's shadow at the low probes' height (MarkSun, where probes go along the shadow): every place `shaded`, a
        // tall thing's shadow a little further out, and the shadow of a low thing (a barricade, a car, a fence), which at a
        // body's height is none.
        public bool shadedLow;
        // What kind of place it is (Classify): the street, under cover, a room by its walls, raised ground, a roof.
        public ProbePlaceKind kind;
    }

    // The kinds of the places of the open space, read from the geometry (Classify), the Hierarchy's rooms only a hint.
    internal enum ProbePlaceKind : byte
    {
        // Under the sky, at the ground's level.
        Street,
        // Something overhead, open at the sides: a canopy, an arcade, a bridge.
        CoveredStreet,
        // Something overhead and walls on most sides: a room, filed under a zone or not.
        Room,
        // Under the sky, a storey over the ground around, not on a building: a terrace, stairs, an embankment.
        RaisedStreet,
        // Under the sky, a storey over the ground around and on a building.
        Roof,
    }

    internal sealed class ProbeOutdoorSurface
    {
        // Rays skip this much under a hit, so a surface is not hit twice.
        private const float Skip = .001f;
        private const int MaxHitsPerColumn = 64;

        public ProbeBox Region { get; private set; }
        public float ColumnSize { get; private set; }
        public int SizeX { get; private set; }
        public int SizeZ { get; private set; }
        // Spans of column i are Spans[Start[i]] .. Spans[Start[i + 1] - 1], top first.
        public int[] Start { get; private set; }
        public ProbeOutdoorSpan[] Spans { get; private set; }
        // False when no NavMesh triangle marked a floor: every floor then counts as reachable.
        public bool Seeded { get; private set; }
        public int ReachableCount { get; private set; }
        // Of them, floors reached by climbing onto a ledge higher than a step (ProbeOutdoorSettings.ClimbHeight).
        public int ClimbedCount { get; private set; }
        public List<string> Notes { get; } = new List<string>();
        // Points walked round the corners of the walls a metre off their faces (ProbeOutdoorPlacement.Place): the check
        // measures them with the places, so a probe a corner needs is not taken out and a corner that fails gets probes.
        public List<(Vector3 point, int span)> CornerPoints { get; } = new List<(Vector3 point, int span)>();

        private float _originX, _originZ;
        private IReadOnlyList<ProbeTurnedBox> _excluded, _volume;
        // How many times a NavMesh triangle was found over a column of the region; zero is no NavMesh here.
        private int _navMeshColumns;
        // Floors under the NavMesh's unwalkable part (ProbeNavMeshCapture.Unwalkable): no walk goes in, none is reachable.
        private bool[] _blocked;

        public int ColumnCount => SizeX * SizeZ;

        // Columns stand on the world's multiples of the column size, so two regions side by side read the same places.
        public Vector3 ColumnCenter(int column) => new Vector3(_originX + column % SizeX * ColumnSize, 0f, _originZ + column / SizeX * ColumnSize);

        public int ColumnAt(Vector3 point)
        {
            int x = Mathf.RoundToInt((point.x - _originX) / ColumnSize);
            int z = Mathf.RoundToInt((point.z - _originZ) / ColumnSize);
            return x < 0 || z < 0 || x >= SizeX || z >= SizeZ ? -1 : z * SizeX + x;
        }

        // The span of the point's column the point stands in (its floor under it, its ceiling over it); -1 when it is in none.
        public int SpanHolding(Vector3 point)
        {
            int column = ColumnAt(point);
            if (column < 0)
                return -1;
            for (int i = Start[column]; i < Start[column + 1]; i++)
                if (Spans[i].floor <= point.y && point.y < Spans[i].ceiling)
                    return i;
            return -1;
        }

        // The span of the point's column whose floor is nearest to the point's height.
        public int SpanAt(Vector3 point, float reach)
        {
            int column = ColumnAt(point);
            if (column < 0)
                return -1;
            int best = -1;
            float bestDistance = reach;
            for (int i = Start[column]; i < Start[column + 1]; i++)
            {
                float distance = Mathf.Abs(Spans[i].floor - point.y);
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }
            return best;
        }

        // colliders: what stops the player. navMesh: the walkable surface as its author baked it (may be empty).
        // interiors: boxes of the rooms calculated as interiors.
        // excluded: the boxes of Exclude areas among the interiors: they stay closed when nothing is over them.
        public static ProbeOutdoorSurface Build(ProbeGeometryIndex colliders, ProbeBox region, IReadOnlyList<ProbeTriangle> navMesh,
            IReadOnlyList<ProbeTurnedBox> interiors, ProbeOutdoorSettings settings, CancellationToken cancel, IReadOnlyList<ProbeTurnedBox> excluded = null, IReadOnlyList<ProbeTurnedBox> volume = null)
        {
            float size = settings.ColumnSize;
            var surface = new ProbeOutdoorSurface { Region = region, ColumnSize = size, _excluded = excluded, _volume = volume };
            surface._originX = Mathf.Ceil(region.min.x / size) * size;
            surface._originZ = Mathf.Ceil(region.min.z / size) * size;
            // Counted as doubles first: a region too large for an int of columns must be refused, not wrapped.
            double sizeX = Math.Max(0.0, Math.Floor(((double)region.max.x - surface._originX) / size) + 1.0);
            double sizeZ = Math.Max(0.0, Math.Floor(((double)region.max.z - surface._originZ) / size) + 1.0);
            if (sizeX * sizeZ > settings.MaxColumns)
                throw new InvalidOperationException($"The region takes {sizeX * sizeZ:0} columns, over the limit of {settings.MaxColumns}: make it smaller or the columns larger.");
            surface.SizeX = (int)sizeX;
            surface.SizeZ = (int)sizeZ;

            surface.Cast(colliders, interiors, settings, cancel);
            surface.Reach(colliders, navMesh, settings, cancel);
            surface.MarkEntrances(colliders, settings, cancel);
            return surface;
        }

        // A room's air as a surface, for the rooms' structure placement (ProbeRoomStructure): in the voxel grid's own frame (the
        // world's for a grid along its axes, else turned with the room, so the columns run along its walls), the columns over the
        // grid's box on the multiples of the column size, each read up through the grid; a run of the player's reachable cells is
        // a place, its floor at the run's foot, its ceiling at the first blocked cell over it (the grid's top where none is). A
        // room's place is covered and no interior: its light is read as the open ground's is, the sun through a window a volume
        // of its own. On a worker.
        internal static ProbeOutdoorSurface FromSpace(ProbeSpaceAnalysis space, float columnSize, CancellationToken cancel)
        {
            var grid = space.Grid;
            var size = new Vector3(grid.SizeX, grid.SizeY, grid.SizeZ) * grid.CellSize;
            var region = new ProbeBox(grid.Origin, grid.Origin + size);
            var surface = new ProbeOutdoorSurface { Region = region, ColumnSize = columnSize, Seeded = true };
            surface._originX = Mathf.Ceil(region.min.x / columnSize) * columnSize;
            surface._originZ = Mathf.Ceil(region.min.z / columnSize) * columnSize;
            surface.SizeX = Mathf.Max(0, Mathf.FloorToInt((region.max.x - surface._originX) / columnSize) + 1);
            surface.SizeZ = Mathf.Max(0, Mathf.FloorToInt((region.max.z - surface._originZ) / columnSize) + 1);
            var start = new int[surface.ColumnCount + 1];
            var spans = new List<ProbeOutdoorSpan>();
            var column = new List<ProbeOutdoorSpan>();
            var stood = new List<bool>();
            var walked = new List<bool>();
            for (int c = 0; c < surface.ColumnCount; c++)
            {
                if (c % surface.SizeX == 0)
                    cancel.ThrowIfCancellationRequested();
                start[c] = spans.Count;
                RoomColumn(space, region.min.y, surface.ColumnCenter(c), column, stood);
                // Top first, as the open ground's columns.
                for (int i = column.Count - 1; i >= 0; i--)
                {
                    spans.Add(column[i]);
                    walked.Add(stood[i]);
                }
            }
            start[surface.ColumnCount] = spans.Count;
            surface.Start = start;
            surface.Spans = spans.ToArray();
            surface.ReachableCount = spans.Count;
            ProbeRoomFloors.Mark(space, surface, walked, cancel);
            return surface;
        }

        // The places of one column of a room's grid (`at` in the grid's frame), lowest first: each run of reachable cells, up to
        // the first blocked cell. stood: whether the player stands at each one's foot, within a step over it.
        private static void RoomColumn(ProbeSpaceAnalysis space, float bottom, Vector3 at, List<ProbeOutdoorSpan> column, List<bool> stood)
        {
            column.Clear();
            stood.Clear();
            var grid = space.Grid;
            float step = grid.CellSize;
            int levels = grid.SizeY;
            bool CellAt(int level, out int index)
            {
                var local = new Vector3(at.x, bottom + (level + .5f) * step, at.z);
                return grid.TryCell(grid.Aligned ? local : grid.Rotation * local, out index);
            }
            bool below = false;
            for (int k = 0; k < levels; k++)
            {
                bool reach = CellAt(k, out int index) && space.Has(index, ProbeCellStates.Reachable);
                if (!reach || below)
                {
                    below = reach;
                    continue;
                }
                below = true;
                int top = k + 1;
                bool stands = space.Has(index, ProbeCellStates.ReachableStanding);
                while (top < levels && CellAt(top, out int above) && !space.Blocked(above))
                {
                    stands |= (top - k) * step <= ProbeRoomFloors.Step && space.Has(above, ProbeCellStates.ReachableStanding);
                    top++;
                }
                stood.Add(stands);
                column.Add(new ProbeOutdoorSpan
                {
                    floor = bottom + k * step, ceiling = bottom + top * step, normal = Vector3.up, reachable = true, covered = true, kind = ProbePlaceKind.Room,
                });
            }
        }

        // A place in a room's box with nothing over it, no collider and nothing seen up to OpenSkyHeight, is under the open sky:
        // a roof or a courtyard filed as a room, which the room's calculation gives no probes. It is the open space's.
        private void OpenUnderTheSky(ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            int opened = 0;
            for (int column = 0; column < ColumnCount; column++)
            {
                if (column % SizeX == 0)
                    cancel.ThrowIfCancellationRequested();
                var center = ColumnCenter(column);
                for (int i = Start[column]; i < Start[column + 1]; i++)
                {
                    if (!Spans[i].interior || !Spans[i].reachable || !float.IsPositiveInfinity(Spans[i].ceiling))
                        continue;
                    center.y = Spans[i].floor + .2f;
                    if (InExcluded(center))
                        continue;
                    if (geometry != null && geometry.Ray(center, Vector3.up, settings.OpenSkyHeight, out _))
                        continue;
                    Spans[i].interior = false;
                    opened++;
                }
            }
            if (opened > 0)
                Notes.Add($"Places in rooms' boxes with nothing over them (roofs, courtyards filed as rooms) taken as open space: {opened * ColumnSize * ColumnSize:0} m².");
        }

        // A place in the box of a room calculated in this run (`calculated`) is the room's only where the room put probes:
        // `roomProbes` are the rooms' probes, those calculated now and those the draft keeps. A place there with no room probe
        // within RoomProbeReach is one the room's calculation left (a found room's box over a passage its calculation never
        // reached, a landing it took no probe in: Level_Plan's arch through Building_D_Ruins, Area_3_4_RoofMidLanding), and is
        // the open space's. One decision per place: what the rooms leave, the open space takes. A room not calculated now
        // keeps its box for its own calculation. On a worker, before MarkCover.
        public const float RoomProbeReach = 4f;

        public int OpenWithoutRoomProbes(IEnumerable<Vector3> roomProbes, IReadOnlyList<ProbeTurnedBox> calculated, CancellationToken cancel)
        {
            if (calculated == null || calculated.Count == 0)
                return 0;
            var near = new ProbeOutdoorOptimizer.SpatialSet(roomProbes ?? Enumerable.Empty<Vector3>(), RoomProbeReach, cancel);
            int opened = 0;
            for (int column = 0; column < ColumnCount; column++)
            {
                if (column % SizeX == 0)
                    cancel.ThrowIfCancellationRequested();
                var center = ColumnCenter(column);
                for (int i = Start[column]; i < Start[column + 1]; i++)
                {
                    if (!Spans[i].interior || !Spans[i].reachable)
                        continue;
                    center.y = Spans[i].floor + 1f;
                    if (InExcluded(center) || near.Near(center) || !calculated.Any(box => box.Contains(center)))
                        continue;
                    Spans[i].interior = false;
                    opened++;
                }
            }
            if (opened > 0)
                Notes.Add($"Places in rooms' boxes with no room probe within {RoomProbeReach:0} m (a room not calculated, a passage its calculation did not reach) "
                    + $"taken as open space: {opened * ColumnSize * ColumnSize:0} m².");
            return opened;
        }

        // The ground around the places is worked out for blocks of this many metres (Classify).
        private const float GroundBlock = 4f;

        // Whether a point lies in an Exclude area's box: no probe goes there.
        public bool InExcluded(Vector3 point) => Inside(_excluded, point) || (_volume != null && _volume.Count > 0 && !Inside(_volume, point));

        // Whether a point stands in an Exclude area alone, whatever the calculation's volume: a room's place is measured
        // wherever its room is, but no probe goes into an area its author excluded.
        public bool InExcludedArea(Vector3 point) => Inside(_excluded, point);

        // The kinds of the open places (ProbePlaceKind). The surface must have its cover marked. Walls are what stops the light
        // by its geometry: what the Hierarchy files as architecture, and any static object at least a storey tall and wider than
        // RoomWallWidth that is no plant (sources as the geometry's triangles name them; null: every triangle). A room has
        // walls within RoomReach in at least RoomWalls of eight directions, RoomEyeHeight up. Raised: another walkable floor a
        // storey under it, or a storey over the ground around (the low quarter of the lowest floors within RaisedReach, so a
        // pit beside a plaza does not raise the plaza, reaching out to RaisedFarReach across a broad roof). A roof stands on
        // a structure a storey tall.
        public void Classify(ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            var wall = Walls(sources, settings);
            var columnOf = ColumnOfSpans();
            var groundAt = GroundAround(LowestFloors(), settings, cancel);
            var around = new Vector3[8];
            for (int k = 0; k < 8; k++)
                around[k] = new Vector3(Mathf.Cos(k * Mathf.PI / 4f), 0f, Mathf.Sin(k * Mathf.PI / 4f));
            int[] cover = null;
            var objects = new Dictionary<(string group, int x, int y, int z), int>();
            for (int i = 0; i < Spans.Length; i++)
            {
                if ((i & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (!Open(Spans[i]))
                    continue;
                Spans[i].kind = KindOf(i, columnOf[i], geometry, sources, wall, groundAt, around, settings);
                if (Spans[i].kind == ProbePlaceKind.Room && geometry != null && sources != null)
                {
                    cover ??= Enumerable.Repeat(-1, Spans.Length).ToArray();
                    cover[i] = CoverObject(i, columnOf[i], geometry, sources, objects, settings);
                }
            }
            _roomCover = cover;
        }

        // Per span read as inside a room, the object it stands in (CoverObject) as a number of its own, -1: none; null when
        // no place is a room's or the geometry's sources are not known.
        private int[] _roomCover;

        // The object a room's place is under, when it stands in that object's own box and the object is no part of the shell,
        // at least ObjectHeight tall and no wider than ObjectWidth across its shorter side (a bus, a trailer, a container, by
        // its box in its own axes, however it is turned): its number in `objects`, by its group and its box's centre. -1: under the shell, under
        // something wider (a hall's roof, a tent), or under a thin slab (a ceiling's module).
        private int CoverObject(int span, int column, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources,
            Dictionary<(string group, int x, int y, int z), int> objects,
            ProbeOutdoorSettings settings)
        {
            var place = Spans[span];
            var center = ColumnCenter(column);
            var eye = new Vector3(center.x, place.floor + Mathf.Min(settings.RoomEyeHeight, Mathf.Max(.3f, (place.ceiling - place.floor) * .5f)), center.z);
            if (!geometry.Ray(eye, Vector3.up, settings.SkyReach, out var hit) || hit.source < 0 || hit.source >= sources.Count)
                return -1;
            var source = sources[hit.source];
            if (source.architecture || source.kind == ProbeGeometryClass.Architecture || string.IsNullOrEmpty(source.group))
                return -1;
            var extents = source.groupExtents;
            if (extents.y * 2f < settings.ObjectHeight || Mathf.Min(extents.x, extents.z) * 2f > settings.ObjectWidth)
                return -1;
            var local = Quaternion.Inverse(source.groupRotation) * (eye - source.groupCenter);
            if (Mathf.Abs(local.x) > extents.x || Mathf.Abs(local.z) > extents.z || Mathf.Abs(local.y) > extents.y)
                return -1;
            // By the group and where its box stands: two objects of one name (two buses of one prefab) are two.
            var key = (source.group, BitConverter.SingleToInt32Bits(source.groupCenter.x), BitConverter.SingleToInt32Bits(source.groupCenter.y),
                BitConverter.SingleToInt32Bits(source.groupCenter.z));
            if (!objects.TryGetValue(key, out int number))
            {
                number = objects.Count;
                objects.Add(key, number);
            }
            return number;
        }

        private ProbePlaceKind KindOf(int span, int column, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeSourceFilter wall,
            Func<int, float> groundAt, Vector3[] around, ProbeOutdoorSettings settings)
        {
            var place = Spans[span];
            var center = ColumnCenter(column);
            if (place.covered)
            {
                if (geometry == null)
                    return ProbePlaceKind.CoveredStreet;
                var eye = new Vector3(center.x, place.floor + Mathf.Min(settings.RoomEyeHeight, Mathf.Max(.3f, (place.ceiling - place.floor) * .5f)), center.z);
                int walls = around.Count(direction => geometry.Ray(eye, direction, settings.RoomReach, out _, wall));
                if (walls < settings.RoomWalls)
                    return ProbePlaceKind.CoveredStreet;
                var sky = _skyRays ?? (_skyRays = ProbeOutdoorOptimizer.SkyRays(Mathf.Max(4, settings.SkyRays)));
                float open = sky.Count(direction => !geometry.Ray(eye, direction, settings.SkyReach, out _)) / (float)sky.Length;
                return open < settings.RoomSky ? ProbePlaceKind.Room : ProbePlaceKind.CoveredStreet;
            }
            // A floor under it raises it only when that floor is the ground's (a passage under a deck), not a pit's or an
            // underpass's below the ground around.
            float ground = groundAt(column);
            bool raised = place.floor - ground >= settings.Storey || HasFloorUnder(span, column, settings.Storey, ground - settings.Storey * .5f);
            if (!raised)
                return ProbePlaceKind.Street;
            return OnBuilding(new Vector3(center.x, place.floor + .2f, center.z), geometry, sources, wall, settings) ? ProbePlaceKind.Roof : ProbePlaceKind.RaisedStreet;
        }

        private static ProbeSourceFilter Walls(IReadOnlyList<ProbeGeometrySource> sources, ProbeOutdoorSettings settings)
        {
            if (sources == null)
                return null;
            var wall = new bool[sources.Count];
            for (int s = 0; s < sources.Count; s++)
            {
                var source = sources[s];
                if (source.kind == ProbeGeometryClass.Architecture)
                {
                    wall[s] = true;
                    continue;
                }
                string path = (source.path ?? "").ToLowerInvariant();
                wall[s] = !source.moves && source.kind != ProbeGeometryClass.Glass && source.groupExtents.y * 2f >= settings.Storey
                    && Mathf.Max(source.groupExtents.x, source.groupExtents.z) * 2f >= settings.RoomWallWidth && !settings.PlantWords.Any(path.Contains);
            }
            return new ProbeSourceFilter(source => source >= 0 && source < wall.Length && wall[source]);
        }

        private Vector3[] _skyRays;

        // Another walkable floor a storey or more under the place and not under `atLeast`.
        private bool HasFloorUnder(int span, int column, float storey, float atLeast)
        {
            for (int i = Start[column]; i < Start[column + 1]; i++)
                if (i != span && Open(Spans[i]) && Spans[i].floor <= Spans[span].floor - storey && Spans[i].floor >= atLeast)
                    return true;
            return false;
        }

        // The lowest open floor of each column (infinity: none); a room's floor (a basement) is no ground.
        private float[] LowestFloors()
        {
            var lowest = new float[ColumnCount];
            for (int column = 0; column < ColumnCount; column++)
            {
                lowest[column] = float.PositiveInfinity;
                for (int i = Start[column]; i < Start[column + 1]; i++)
                    if (Open(Spans[i]))
                        lowest[column] = Mathf.Min(lowest[column], Spans[i].floor);
            }
            return lowest;
        }

        // The ground around each column, worked out once for each block of GroundBlock metres: the low quarter of the blocks'
        // lowest floors within RaisedReach. Where that is no lower than the block itself (the middle of a broad roof, a wide
        // plaza) the reach doubles, up to RaisedFarReach, so a roof wider than RaisedReach still finds the street around it.
        private Func<int, float> GroundAround(float[] lowest, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            int per = Mathf.Max(1, Mathf.RoundToInt(GroundBlock / ColumnSize));
            int blocksX = (SizeX + per - 1) / per, blocksZ = (SizeZ + per - 1) / per;
            float block = per * ColumnSize;
            // Each block's ground: the median of its columns' lowest floors, so a ramp's sliver in it does not pull it down.
            var columns = new List<float>[blocksX * blocksZ];
            for (int column = 0; column < ColumnCount; column++)
            {
                if (float.IsPositiveInfinity(lowest[column]))
                    continue;
                int b = column / SizeX / per * blocksX + column % SizeX / per;
                (columns[b] ?? (columns[b] = new List<float>())).Add(lowest[column]);
            }
            var low = new float[blocksX * blocksZ];
            for (int b = 0; b < low.Length; b++)
            {
                if (columns[b] == null)
                {
                    low[b] = float.PositiveInfinity;
                    continue;
                }
                columns[b].Sort();
                low[b] = columns[b][columns[b].Count / 2];
            }
            var ground = new float[low.Length];
            var floors = new List<float>();
            for (int b = 0; b < low.Length; b++)
            {
                if ((b & 0xFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (float.IsPositiveInfinity(low[b]))
                    continue;
                float reach = settings.RaisedReach, found;
                while (true)
                {
                    found = LowQuarter(low, blocksX, blocksZ, b, reach / block, floors);
                    // A reach of zero or less never grows by doubling: one look, as at the far reach.
                    if (low[b] - found >= settings.Storey || found < low[b] - .5f || reach >= settings.RaisedFarReach || !(reach > 0f))
                        break;
                    reach = Mathf.Min(reach * 2f, settings.RaisedFarReach);
                }
                ground[b] = found;
            }
            return column => ground[column / SizeX / per * blocksX + column % SizeX / per];
        }

        // The low quarter of the blocks' lowest floors within a radius of a block (in blocks).
        private static float LowQuarter(float[] low, int blocksX, int blocksZ, int block, float radius, List<float> floors)
        {
            int reach = Mathf.CeilToInt(radius), bx = block % blocksX, bz = block / blocksX;
            floors.Clear();
            for (int dz = -reach; dz <= reach; dz++)
                for (int dx = -reach; dx <= reach; dx++)
                {
                    int x = bx + dx, z = bz + dz;
                    if (x < 0 || z < 0 || x >= blocksX || z >= blocksZ || dx * dx + dz * dz > radius * radius || float.IsPositiveInfinity(low[z * blocksX + x]))
                        continue;
                    floors.Add(low[z * blocksX + x]);
                }
            floors.Sort();
            return floors[floors.Count / 4];
        }

        // Whether what a place stands on is a structure a storey tall: a building's top.
        private static bool OnBuilding(Vector3 from, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeSourceFilter wall,
            ProbeOutdoorSettings settings)
        {
            if (geometry == null || !geometry.Ray(from, Vector3.down, .6f, out var hit, wall))
                return false;
            return sources == null || hit.source >= 0 && hit.source < sources.Count && sources[hit.source].groupExtents.y * 2f >= settings.Storey;
        }

        // Whether probes can go on a place: reachable and outside the rooms.
        public static bool Open(ProbeOutdoorSpan span) => span.reachable && !span.interior;

        // Per span, the sides (ProbeRoomCell.walled) where a wall thinner than a column stands between it and the next column's
        // floors (MarkRoomWalls); null until marked.
        private byte[] _roomWalls;

        // For each open place Classify read as inside a room, the sides a wall closes towards the next column, as Reach reads a
        // wall: two rooms on either side of a thin wall stand in neighbouring columns at one height. The colliders that stop the
        // player.
        public void MarkRoomWalls(ProbeGeometryIndex colliders, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            var walls = new byte[Spans.Length];
            var opens = new byte[Spans.Length];
            var columnOf = ColumnOfSpans();
            for (int i = 0; i < Spans.Length; i++)
            {
                if ((i & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (!Open(Spans[i]) || Spans[i].kind != ProbePlaceKind.Room)
                    continue;
                int column = columnOf[i], x = column % SizeX, z = column / SizeX;
                byte closed = 0;
                if (x < SizeX - 1 && WalledTowards(colliders, i, column, column + 1, settings)) closed |= ProbeRoomCell.WallPlusX;
                if (x > 0 && WalledTowards(colliders, i, column, column - 1, settings)) closed |= ProbeRoomCell.WallMinusX;
                if (z < SizeZ - 1 && WalledTowards(colliders, i, column, column + SizeX, settings)) closed |= ProbeRoomCell.WallPlusZ;
                if (z > 0 && WalledTowards(colliders, i, column, column - SizeX, settings)) closed |= ProbeRoomCell.WallMinusZ;
                walls[i] = closed;
                byte open = 0;
                if (x < SizeX - 1 && OpenTowards(colliders, i, column, column + 1, settings)) open |= ProbeRoomCell.WallPlusX;
                if (x > 0 && OpenTowards(colliders, i, column, column - 1, settings)) open |= ProbeRoomCell.WallMinusX;
                if (z < SizeZ - 1 && OpenTowards(colliders, i, column, column + SizeX, settings)) open |= ProbeRoomCell.WallPlusZ;
                if (z > 0 && OpenTowards(colliders, i, column, column - SizeX, settings)) open |= ProbeRoomCell.WallMinusZ;
                opens[i] = open;
            }
            _roomWalls = walls;
            _roomOpen = opens;
        }

        // Per span, the sides (ProbeRoomCell.open) where the player steps out of the room to a place of no room; null until
        // MarkRoomWalls.
        private byte[] _roomOpen;

        // Whether the next column has a place that is no room's a step from this one, with no wall between: the room stands
        // open to the street there.
        private bool OpenTowards(ProbeGeometryIndex colliders, int from, int fromColumn, int column, ProbeOutdoorSettings settings)
        {
            Vector3 start = ColumnCenter(fromColumn), end = ColumnCenter(column);
            start.y = Spans[from].floor;
            for (int i = Start[column]; i < Start[column + 1]; i++)
            {
                var b = Spans[i];
                if (!Open(b) || b.kind == ProbePlaceKind.Room || !IsStep(Spans[from], b, end.x - start.x, end.z - start.z, settings))
                    continue;
                end.y = b.floor;
                if (!Walled(colliders, start, end, settings))
                    return true;
            }
            return false;
        }

        // Whether every room floor of the next column a step from this one has a wall between (none: nothing is closed).
        private bool WalledTowards(ProbeGeometryIndex colliders, int from, int fromColumn, int column, ProbeOutdoorSettings settings)
        {
            Vector3 start = ColumnCenter(fromColumn), end = ColumnCenter(column);
            start.y = Spans[from].floor;
            bool any = false;
            for (int i = Start[column]; i < Start[column + 1]; i++)
            {
                var b = Spans[i];
                if (!Open(b) || b.kind != ProbePlaceKind.Room || !IsStep(Spans[from], b, end.x - start.x, end.z - start.z, settings))
                    continue;
                any = true;
                end.y = b.floor;
                if (!Walled(colliders, start, end, settings))
                    return false;
            }
            return any;
        }

        // The open places Classify read as inside a room, for ProbeRoomFinder: origin is the centre of the column (0, 0).
        public List<ProbeRoomCell> RoomCells(out Vector3 origin)
        {
            var cells = new List<ProbeRoomCell>();
            origin = default;
            if (SizeX == 0 || SizeZ == 0)
                return cells;
            origin = ColumnCenter(0);
            var columnOf = ColumnOfSpans();
            for (int i = 0; i < Spans.Length; i++)
            {
                if (!Open(Spans[i]) || Spans[i].kind != ProbePlaceKind.Room) continue;
                int column = columnOf[i];
                var normal = Spans[i].normal;
                float riseX = normal.y > 1e-4f ? -normal.x / normal.y * ColumnSize : 0f, riseZ = normal.y > 1e-4f ? -normal.z / normal.y * ColumnSize : 0f;
                cells.Add(new ProbeRoomCell(column % SizeX, column / SizeX, Spans[i].floor, Spans[i].ceiling, _roomWalls != null ? _roomWalls[i] : (byte)0,
                    riseX, riseZ, _roomOpen != null ? _roomOpen[i] : (byte)0, _roomCover != null ? _roomCover[i] : -1));
            }
            return cells;
        }

        // The light a place is in: under cover, in the sun's shadow, or in the open sun (or under an open sky the sun is not
        // looked at for). Two places of different sides have different light.
        public static int Side(ProbeOutdoorSpan span) => span.covered ? 1 : span.shaded ? 2 : 0;

        // Which mark a speck filter works on.
        private enum Mark { Cover, Shadow, LowShadow }

        private bool Get(int span, Mark mark) => mark == Mark.Cover ? Spans[span].covered : mark == Mark.Shadow ? Spans[span].shaded : Spans[span].shadedLow;

        private void Set(int span, Mark mark, bool value)
        {
            if (mark == Mark.Cover) Spans[span].covered = value;
            else if (mark == Mark.Shadow) Spans[span].shaded = value;
            else Spans[span].shadedLow = value;
        }

        // A place the speck filter of a mark takes in: open, and for the sun's shadow not under cover.
        private bool Counted(int span, Mark mark) => Open(Spans[span]) && (mark == Mark.Cover || !Spans[span].covered);

        // The open place of a column nearest in height to `floor`, within `gap`; -1 when there is none.
        public int OpenAtLevel(int column, float floor, float gap)
        {
            int best = -1;
            float bestRise = gap;
            for (int i = Start[column]; i < Start[column + 1]; i++)
            {
                float rise = Mathf.Abs(Spans[i].floor - floor);
                if (Open(Spans[i]) && rise <= bestRise)
                {
                    bestRise = rise;
                    best = i;
                }
            }
            return best;
        }

        // The open places of the four neighbouring columns at the level of `span`, -1 where a column has none (or the region
        // ends there).
        public void Neighbours(int span, int column, float gap, int[] next)
        {
            int x = column % SizeX, z = column / SizeX;
            float floor = Spans[span].floor;
            next[0] = x > 0 ? OpenAtLevel(column - 1, floor, gap) : -1;
            next[1] = x < SizeX - 1 ? OpenAtLevel(column + 1, floor, gap) : -1;
            next[2] = z > 0 ? OpenAtLevel(column - SizeX, floor, gap) : -1;
            next[3] = z < SizeZ - 1 ? OpenAtLevel(column + SizeX, floor, gap) : -1;
        }

        private bool OnRim(int column)
        {
            int x = column % SizeX, z = column / SizeX;
            return x == 0 || z == 0 || x == SizeX - 1 || z == SizeZ - 1;
        }

        // The points the open space is measured at: one column in each square of MeasureStep metres on the world's multiples,
        // picked by a hash of the square (so the points, and the probes the check adds at them, stand in no rows), over each
        // open place of it, MeasureHeight up or half way to what is overhead; a surface so narrow that no square's column
        // falls on it gets every open place. With the place each stands over.
        public List<(Vector3 point, int span)> MeasurePoints(ProbeOutdoorSettings settings)
        {
            int step = Mathf.Max(1, Mathf.RoundToInt(settings.MeasureStep / ColumnSize));
            // By square: the hashed column when it has open places, else the first column of the square that has any (a strip
            // narrower than a square is measured too).
            var chosen = new Dictionary<(int, int), (int column, bool hashed)>();
            for (int column = 0; column < ColumnCount; column++)
            {
                if (!HasOpen(column))
                    continue;
                var center = ColumnCenter(column);
                int x = Mathf.RoundToInt(center.x / ColumnSize), z = Mathf.RoundToInt(center.z / ColumnSize);
                var key = (FloorDiv(x, step), FloorDiv(z, step));
                uint square = Hash(key.Item1, key.Item2);
                bool hashed = Modulo(x, step) == (int)(square % (uint)step) && Modulo(z, step) == (int)(square / (uint)step % (uint)step);
                if (!chosen.TryGetValue(key, out var have) || hashed && !have.hashed)
                    chosen[key] = (column, hashed);
            }
            var points = new List<(Vector3, int)>();
            foreach (int column in chosen.Values.Select(entry => entry.column).OrderBy(column => column))
            {
                var center = ColumnCenter(column);
                for (int i = Start[column]; i < Start[column + 1]; i++)
                {
                    if (!Open(Spans[i]))
                        continue;
                    center.y = Spans[i].floor + Mathf.Min(settings.MeasureHeight, (Spans[i].ceiling - Spans[i].floor) * .5f);
                    points.Add((center, i));
                }
            }
            return points;
        }

        private bool HasOpen(int column)
        {
            for (int i = Start[column]; i < Start[column + 1]; i++)
                if (Open(Spans[i]))
                    return true;
            return false;
        }

        private static int Modulo(int value, int step) => (value % step + step) % step;

        private static int FloorDiv(int value, int step) => (value - Modulo(value, step)) / step;

        private static uint Hash(int x, int z)
        {
            unchecked
            {
                uint h = (uint)x * 73856093u ^ (uint)z * 19349663u;
                h ^= h >> 16;
                h *= 0x7FEB352Du;
                h ^= h >> 15;
                h *= 0x846CA68Bu;
                return h ^ (h >> 16);
            }
        }

        public int[] ColumnOfSpans()
        {
            var columnOf = new int[Spans.Length];
            for (int column = 0; column < ColumnCount; column++)
                for (int i = Start[column]; i < Start[column + 1]; i++)
                    columnOf[i] = column;
            return columnOf;
        }

        // Marks what has something overhead: anything seen (geometry) straight up within the cover height; with no geometry, the
        // colliders' own ceiling. A collider nothing is seen of (a level's invisible perimeter box, a blocker over a street) keeps
        // no light out, so with the geometry given it covers nothing. Only where probes can go: reachable and outside the rooms.
        // Cover in specks is then taken as sky, and sky in specks within cover as covered (MinCoverArea).
        public void MarkCover(ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            OpenUnderTheSky(geometry, settings, cancel);
            for (int column = 0; column < ColumnCount; column++)
            {
                if (column % SizeX == 0)
                    cancel.ThrowIfCancellationRequested();
                var center = ColumnCenter(column);
                for (int i = Start[column]; i < Start[column + 1]; i++)
                {
                    if (!Spans[i].reachable || Spans[i].interior)
                        continue;
                    center.y = Spans[i].floor + .2f;
                    Spans[i].covered = geometry != null
                        ? geometry.Ray(center, Vector3.up, settings.CoverHeight, out _)
                        : Spans[i].ceiling - Spans[i].floor <= settings.CoverHeight;
                }
            }
            int least = Mathf.CeilToInt(settings.MinCoverArea / (ColumnSize * ColumnSize));
            if (least <= 1)
                return;
            var columnOf = ColumnOfSpans();
            int specks = FlipSpecks(columnOf, Mark.Cover, true, least, settings.LevelGap, cancel);
            int holes = FlipSpecks(columnOf, Mark.Cover, false, least, settings.LevelGap, cancel);
            if (specks + holes > 0)
                Notes.Add($"Cover in specks (a lamp, a wire, the gaps of a crown) smaller than {settings.MinCoverArea:0.#} m² or narrower than "
                    + $"{ColumnSize * 3f:0.#} m: {specks} pieces taken as sky, {holes} pieces of sky within cover taken as covered.");
        }

        // Marks the places out from under cover that the sun does not reach: from SunHeight over the ground, rays over the sun's
        // disc (one when it has no size); in the shadow when most are stopped. The scene's geometry stops them (null: nothing
        // is marked; where probes go along the shadow, ShadowEdgeSpacing, also from the low probes' height, `shadedLow`); of
        // them only what the baked sun's shadow holds: what casts shadows and is baked into the lighting (sources
        // as the geometry's triangles name them; null: every triangle). A shadow in specks (a pole's, a wire's) is taken as sun,
        // and sun in specks within a shadow (through a crown) as shadow, like cover. False when there is no sun to look at.
        public bool MarkSun(ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            if (geometry == null || settings.SunDirection.sqrMagnitude < 1e-6f)
                return false;
            var rays = SunRays(settings.SunDirection.normalized, settings.SunAngle);
            ProbeSourceFilter casts = null;
            if (sources != null)
                casts = new ProbeSourceFilter(source => source >= 0 && source < sources.Count && sources[source].castsShadows && !sources[source].moves);
            // Lower down too where probes go along the shadow: a low thing's shadow does not reach a body's height.
            bool lowToo = settings.ShadowEdgeSpacing > 0f;
            for (int column = 0; column < ColumnCount; column++)
            {
                if (column % SizeX == 0)
                    cancel.ThrowIfCancellationRequested();
                var center = ColumnCenter(column);
                for (int i = Start[column]; i < Start[column + 1]; i++)
                {
                    if (!Open(Spans[i]) || Spans[i].covered)
                        continue;
                    float room = Mathf.Max(.1f, Spans[i].ceiling - Spans[i].floor - .1f);
                    Spans[i].shaded = InShadow(center, Spans[i].floor + Mathf.Min(settings.SunHeight, room));
                    // A place in the shadow at a body's height is in it lower down too.
                    Spans[i].shadedLow = lowToo && (Spans[i].shaded || InShadow(center, Spans[i].floor + Mathf.Min(settings.LowHeight, room)));
                }
            }
            int least = Mathf.CeilToInt(settings.MinShadowArea / (ColumnSize * ColumnSize));
            if (least > 1)
            {
                var columnOf = ColumnOfSpans();
                int specks = FlipSpecks(columnOf, Mark.Shadow, true, least, settings.LevelGap, cancel);
                int flecks = FlipSpecks(columnOf, Mark.Shadow, false, least, settings.LevelGap, cancel);
                if (lowToo)
                {
                    // What the specks' rule made shadow at a body's height is shadow lower down too.
                    for (int i = 0; i < Spans.Length; i++)
                        Spans[i].shadedLow |= Spans[i].shaded;
                    FlipSpecks(columnOf, Mark.LowShadow, true, least, settings.LevelGap, cancel);
                    FlipSpecks(columnOf, Mark.LowShadow, false, least, settings.LevelGap, cancel);
                }
                if (specks + flecks > 0)
                    Notes.Add($"The sun's shadow in specks (a pole, a wire) smaller than {settings.MinShadowArea:0.#} m² or narrower than {ColumnSize * 3f:0.#} m: {specks} pieces taken as sun, {flecks} flecks of sun within a shadow taken as shadow.");
            }
            return true;

            bool InShadow(Vector3 at, float height)
            {
                var center = new Vector3(at.x, height, at.z);
                return rays.Count(ray => geometry.Ray(center, ray, settings.SunReach, out _, casts)) * 2 > rays.Length;
            }
        }

        // The rays to the sun: its middle and, for a sun with a size, four points on the rim of its disc.
        internal static Vector3[] SunRays(Vector3 toSun, float angle)
        {
            if (angle <= .01f)
                return new[] { toSun };
            var side = Vector3.Cross(toSun, Mathf.Abs(toSun.y) < .99f ? Vector3.up : Vector3.right).normalized;
            var up = Vector3.Cross(side, toSun);
            float radius = Mathf.Tan(angle * .5f * Mathf.Deg2Rad);
            return new[] { toSun, (toSun + side * radius).normalized, (toSun - side * radius).normalized, (toSun + up * radius).normalized, (toSun - up * radius).normalized };
        }

        // The pieces of counted places with a mark as given, joined over neighbours of a level, that are smaller than `least`
        // places, or (for the mark set) have no place all of whose neighbours are in the piece, change sides. The pieces changed.
        private int FlipSpecks(int[] columnOf, Mark mark, bool covered, int least, float gap, CancellationToken cancel)
        {
            var seen = new bool[Spans.Length];
            var piece = new List<int>();
            int flipped = 0;
            for (int first = 0; first < Spans.Length; first++)
            {
                if ((first & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (seen[first] || !Counted(first, mark) || Get(first, mark) != covered)
                    continue;
                bool core = Piece(columnOf, first, mark, covered, gap, seen, piece, out bool reachesRim);
                // Cover keeps a piece wide and large enough; sky changes only in a small piece the cover holds all round, not
                // one that runs out to the region's rim.
                bool keep = covered ? piece.Count >= least && core : piece.Count >= least || reachesRim;
                if (keep)
                    continue;
                foreach (int span in piece)
                    Set(span, mark, !covered);
                flipped++;
            }
            return flipped;
        }

        // The piece `first` is in, into `piece`; whether one of its places has all four neighbours in it, and whether it has a
        // place in a column on the region's rim.
        private bool Piece(int[] columnOf, int first, Mark mark, bool covered, float gap, bool[] seen, List<int> piece, out bool reachesRim)
        {
            reachesRim = false;
            var queue = new Queue<int>();
            var next = new int[4];
            piece.Clear();
            seen[first] = true;
            queue.Enqueue(first);
            bool core = false;
            while (queue.Count > 0)
            {
                int span = queue.Dequeue();
                piece.Add(span);
                reachesRim |= OnRim(columnOf[span]);
                Neighbours(span, columnOf[span], gap, next);
                int inside = 0;
                foreach (int other in next.Where(other => other >= 0 && Counted(other, mark) && Get(other, mark) == covered))
                {
                    inside++;
                    if (seen[other])
                        continue;
                    seen[other] = true;
                    queue.Enqueue(other);
                }
                core |= inside == 4;
            }
            return core;
        }

        // A doorstep: a reachable place outside the rooms with a step to a reachable, roofed place inside one. The roof tells a
        // room from open ground that merely lies in a room's box.
        private void MarkEntrances(ProbeGeometryIndex colliders, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            for (int column = 0; column < ColumnCount; column++)
            {
                if (column % SizeX == 0)
                    cancel.ThrowIfCancellationRequested();
                int x = column % SizeX, z = column / SizeX;
                for (int i = Start[column]; i < Start[column + 1]; i++)
                {
                    if (!Spans[i].reachable || Spans[i].interior)
                        continue;
                    Spans[i].entrance = (x > 0 && Enters(colliders, i, column, column - 1, settings))
                        || (x < SizeX - 1 && Enters(colliders, i, column, column + 1, settings))
                        || (z > 0 && Enters(colliders, i, column, column - SizeX, settings))
                        || (z < SizeZ - 1 && Enters(colliders, i, column, column + SizeX, settings));
                }
            }
        }

        private bool Enters(ProbeGeometryIndex colliders, int from, int fromColumn, int column, ProbeOutdoorSettings settings)
        {
            Vector3 start = ColumnCenter(fromColumn), end = ColumnCenter(column);
            start.y = Spans[from].floor;
            for (int i = Start[column]; i < Start[column + 1]; i++)
            {
                var b = Spans[i];
                if (!b.interior || !b.reachable || float.IsPositiveInfinity(b.ceiling) || !IsStep(Spans[from], b, end.x - start.x, end.z - start.z, settings))
                    continue;
                end.y = b.floor;
                if (!Walled(colliders, start, end, settings))
                    return true;
            }
            return false;
        }

        // The height between two neighbouring floors may differ from where the slope of either leads by the step height.
        private static bool IsStep(ProbeOutdoorSpan a, ProbeOutdoorSpan b, float dx, float dz, ProbeOutdoorSettings settings)
        {
            float rise = b.floor - a.floor;
            float bySlopeA = -(a.normal.x * dx + a.normal.z * dz) / a.normal.y, bySlopeB = -(b.normal.x * dx + b.normal.z * dz) / b.normal.y;
            return Mathf.Min(Mathf.Abs(rise - bySlopeA), Mathf.Abs(rise - bySlopeB)) <= settings.StepHeight;
        }

        // A ledge over the floor higher than a step and no higher than ClimbHeight, its top level, and room over the floor
        // for the body to rise to it.
        private static bool IsClimb(ProbeOutdoorSpan a, ProbeOutdoorSpan b, ProbeOutdoorSettings settings)
        {
            float rise = b.floor - a.floor;
            return rise > settings.StepHeight && rise <= settings.ClimbHeight && b.normal.y >= Mathf.Cos(settings.ClimbSlope * Mathf.Deg2Rad)
                && a.ceiling - b.floor >= settings.PoseHeight;
        }

        private void Cast(ProbeGeometryIndex colliders, IReadOnlyList<ProbeTurnedBox> interiors, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            float minUp = Mathf.Cos(settings.MaxSlope * Mathf.Deg2Rad) - 1e-4f;
            float top = Region.max.y + 1f, bottom = Region.min.y - 1f;
            var spans = new List<ProbeOutdoorSpan>();
            Start = new int[ColumnCount + 1];
            for (int column = 0; column < ColumnCount; column++)
            {
                if (column % SizeX == 0)
                    cancel.ThrowIfCancellationRequested();
                Start[column] = spans.Count;
                var center = ColumnCenter(column);
                float from = top, ceiling = float.PositiveInfinity;
                for (int hits = 0; hits < MaxHitsPerColumn && from > bottom; hits++)
                {
                    if (!colliders.Ray(new Vector3(center.x, from, center.z), Vector3.down, from - bottom, out var hit))
                        break;
                    float y = hit.point.y;
                    if (hit.normal.y >= minUp && ceiling - y >= settings.PoseHeight && !OnAFace(colliders, center, y, ceiling, settings))
                        spans.Add(new ProbeOutdoorSpan { floor = y, ceiling = ceiling, normal = hit.normal, interior = Inside(interiors, new Vector3(center.x, y + .1f, center.z)) });
                    ceiling = y;
                    from = y - Skip;
                }
            }
            Start[ColumnCount] = spans.Count;
            Spans = spans.ToArray();
        }

        // A column's ray in the plane of a face (a wall standing on the grid's line, two walls' faces meeting there) or down a
        // crack between two of them goes past the walls' sides, which a ray in their plane does not hit, to the floor under
        // them. No body stands there: a floor whose column passes within FaceSlack of a surface at the body's middle is none.
        private const float FaceSlack = .02f;

        private static bool OnAFace(ProbeGeometryIndex colliders, Vector3 center, float floor, float ceiling, ProbeOutdoorSettings settings) =>
            colliders.Nearest(new Vector3(center.x, floor + Mathf.Min(settings.PoseHeight, ceiling - floor) * .5f, center.z), FaceSlack, out _);

        private static bool Inside(IReadOnlyList<ProbeTurnedBox> boxes, Vector3 point)
        {
            if (boxes == null)
                return false;
            for (int i = 0; i < boxes.Count; i++)
                if (boxes[i].Contains(point))
                    return true;
            return false;
        }

        private void Reach(ProbeGeometryIndex colliders, IReadOnlyList<ProbeTriangle> navMesh, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            var queue = new Queue<int>();
            _blocked = new bool[Spans.Length];
            if (navMesh != null)
            {
                foreach (var triangle in navMesh.Where(triangle => triangle.source == ProbeNavMeshCapture.Unwalkable))
                    Block(triangle, settings.NavMeshReach);
                int blocked = _blocked.Count(flag => flag);
                if (blocked > 0)
                    Notes.Add($"The NavMesh's unwalkable part keeps {blocked:N0} places out: no walk goes into it.");
                foreach (var triangle in navMesh.Where(triangle => triangle.source != ProbeNavMeshCapture.Unwalkable))
                    Seed(triangle, settings.NavMeshReach, queue);
            }
            cancel.ThrowIfCancellationRequested();

            // A NavMesh that is there but marks no floor (far over or under the colliders) is not the same as none: nothing is
            // reachable then, and the note says why.
            // A triangle handed in by its box alone may lie wholly outside the region: only one over a column counts.
            Seeded = _navMeshColumns > 0;
            if (Seeded && queue.Count == 0)
                Notes.Add("The NavMesh of the region lies on no floor found by the colliders: nothing counts as reachable.");
            var columnOf = new int[Spans.Length];
            for (int column = 0; column < ColumnCount; column++)
                for (int i = Start[column]; i < Start[column + 1]; i++)
                    columnOf[i] = column;

            if (!Seeded)
            {
                ReachByWalking(colliders, columnOf, settings, cancel);
                return;
            }

            ReachableCount = queue.Count;
            Flood(colliders, columnOf, queue, null, 0, settings, cancel);
            if (ClimbedCount > 0)
                Notes.Add($"Reached by climbing onto a ledge {settings.StepHeight:0.##}–{settings.ClimbHeight:0.##} m high (a truck's bed, a container, a crate) "
                    + $"and what is walked to from there: {ClimbedCount:N0} places.");
        }

        // Spreads from the floors in the queue to every floor a player steps to from them; piece (may be null) takes `id` for
        // each floor reached. The number of floors gone through.
        private int Flood(ProbeGeometryIndex colliders, int[] columnOf, Queue<int> queue, int[] piece, int id, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            int count = 0;
            while (queue.Count > 0)
            {
                if ((++count & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                int span = queue.Dequeue();
                if (piece != null)
                    piece[span] = id;
                int column = columnOf[span], x = column % SizeX, z = column / SizeX;
                if (x > 0) Spread(colliders, span, column, column - 1, settings, queue);
                if (x < SizeX - 1) Spread(colliders, span, column, column + 1, settings, queue);
                if (z > 0) Spread(colliders, span, column, column - SizeX, settings, queue);
                if (z < SizeZ - 1) Spread(colliders, span, column, column + SizeX, settings, queue);
                if (settings.ClimbHeight > 0f && !_walkOnly)
                    for (int ahead = 2; ahead * ColumnSize <= settings.ClimbReach + 1e-4f; ahead++)
                    {
                        if (x >= ahead) Spread(colliders, span, column, column - ahead, settings, queue, climbOnly: true);
                        if (x < SizeX - ahead) Spread(colliders, span, column, column + ahead, settings, queue, climbOnly: true);
                        if (z >= ahead) Spread(colliders, span, column, column - ahead * SizeX, settings, queue, climbOnly: true);
                        if (z < SizeZ - ahead) Spread(colliders, span, column, column + ahead * SizeX, settings, queue, climbOnly: true);
                    }
            }
            return count;
        }

        // While set, Flood and Spread take steps alone: the pieces of ReachByWalking are what a walk joins, a climb being one way.
        private bool _walkOnly;

        // No NavMesh: the floors joined by steps are pieces, and the ground is the largest of them with every piece of at least
        // GroundShare of it. What is left out is a roof, the top of a thing, a ledge: floors no walk leads to, but those climbed
        // onto from the ground (a climb goes up only, so the pieces are found by walking and the climbs made from the ground after).
        private void ReachByWalking(ProbeGeometryIndex colliders, int[] columnOf, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            if (settings.GroundShare <= 0f)
            {
                for (int i = 0; i < Spans.Length; i++)
                    Spans[i].reachable = !_blocked[i];
                ReachableCount = Spans.Count(span => span.reachable);
                if (Spans.Length > 0)
                    Notes.Add("No NavMesh in the region: every place with room to stand counts as reachable, roofs included.");
                return;
            }

            // A NavMesh point past the region's rim may have marked a floor without counting as the region's NavMesh.
            for (int i = 0; i < Spans.Length; i++)
                Spans[i].reachable = false;
            var piece = new int[Spans.Length];
            var sizes = new List<int>();
            var queue = new Queue<int>();
            _walkOnly = true;
            try
            {
                for (int first = 0; first < Spans.Length; first++)
                {
                    if (Spans[first].reachable || _blocked[first])
                        continue;
                    Spans[first].reachable = true;
                    queue.Enqueue(first);
                    sizes.Add(Flood(colliders, columnOf, queue, piece, sizes.Count, settings, cancel));
                }
            }
            finally
            {
                _walkOnly = false;
            }
            if (sizes.Count == 0)
                return;

            int largest = 0;
            foreach (int size in sizes)
                largest = Mathf.Max(largest, size);
            float least = largest * Mathf.Min(1f, settings.GroundShare);
            int leftPieces = 0, leftPlaces = 0;
            foreach (int size in sizes)
                if (size < least) leftPieces++;
            ReachableCount = 0;
            for (int i = 0; i < Spans.Length; i++)
            {
                Spans[i].reachable = !_blocked[i] && sizes[piece[i]] >= least;
                if (!Spans[i].reachable) continue;
                ReachableCount++;
                queue.Enqueue(i);
            }
            // The ledges climbed onto from the ground, and what is walked to from them.
            if (settings.ClimbHeight > 0f)
                Flood(colliders, columnOf, queue, null, 0, settings, cancel);
            queue.Clear();
            for (int i = 0; i < Spans.Length; i++)
                if (!_blocked[i] && !Spans[i].reachable) leftPlaces++;
            Notes.Add("No NavMesh in the region: the ground is what a player walks over without a break, the largest such piece and every piece of at least "
                + $"{settings.GroundShare:P0} of it. Left out as roofs, tops of things and ledges: {leftPieces} pieces, {leftPlaces} places.");
        }

        // Marks the floors under a NavMesh triangle, by the columns whose centre it covers.
        private void Seed(ProbeTriangle triangle, float reach, Queue<int> queue)
        {
            var box = triangle.Bounds;
            int x0 = Mathf.Max(0, Mathf.CeilToInt((box.min.x - _originX) / ColumnSize)), x1 = Mathf.Min(SizeX - 1, Mathf.FloorToInt((box.max.x - _originX) / ColumnSize));
            int z0 = Mathf.Max(0, Mathf.CeilToInt((box.min.z - _originZ) / ColumnSize)), z1 = Mathf.Min(SizeZ - 1, Mathf.FloorToInt((box.max.z - _originZ) / ColumnSize));
            float area = Cross(triangle.b - triangle.a, triangle.c - triangle.a);
            if (Mathf.Abs(area) < 1e-9f)
                return;
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    var p = new Vector3(_originX + x * ColumnSize, 0f, _originZ + z * ColumnSize);
                    float u = Cross(triangle.b - p, triangle.c - p) / area, v = Cross(triangle.c - p, triangle.a - p) / area, w = 1f - u - v;
                    if (u < 0f || v < 0f || w < 0f)
                        continue;
                    _navMeshColumns++;
                    p.y = triangle.a.y * u + triangle.b.y * v + triangle.c.y * w;
                    SeedAt(p, reach, queue);
                }
            // A triangle narrower than a column may cover no centre: the columns under its corners and its middle are marked too.
            SeedAt(triangle.a, reach, queue);
            SeedAt(triangle.b, reach, queue);
            SeedAt(triangle.c, reach, queue);
            SeedAt(triangle.Center, reach, queue);
        }

        private void SeedAt(Vector3 point, float reach, Queue<int> queue)
        {
            // The rim columns take points up to half a column past the region: those are not the region's NavMesh.
            if (ColumnAt(point) >= 0 && Region.ContainsXZ(point))
                _navMeshColumns++;
            int span = SpanAt(point, reach);
            // The unwalkable part wins over any walkable triangle on it, a NavMesh built from the colliders included.
            if (span < 0 || Spans[span].reachable || _blocked[span])
                return;
            Spans[span].reachable = true;
            queue.Enqueue(span);
        }

        // Marks the floors under an unwalkable NavMesh triangle: the columns whose centre it covers, and those along its edges
        // and under its middle, so a sliver narrower than a column that covers no centre is closed too.
        private void Block(ProbeTriangle triangle, float reach)
        {
            var box = triangle.Bounds;
            int x0 = Mathf.Max(0, Mathf.CeilToInt((box.min.x - _originX) / ColumnSize)), x1 = Mathf.Min(SizeX - 1, Mathf.FloorToInt((box.max.x - _originX) / ColumnSize));
            int z0 = Mathf.Max(0, Mathf.CeilToInt((box.min.z - _originZ) / ColumnSize)), z1 = Mathf.Min(SizeZ - 1, Mathf.FloorToInt((box.max.z - _originZ) / ColumnSize));
            float area = Cross(triangle.b - triangle.a, triangle.c - triangle.a);
            if (Mathf.Abs(area) < 1e-9f)
                return;
            void BlockAt(Vector3 point)
            {
                int span = SpanAt(point, reach);
                if (span >= 0)
                    _blocked[span] = true;
            }
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    var p = new Vector3(_originX + x * ColumnSize, 0f, _originZ + z * ColumnSize);
                    float u = Cross(triangle.b - p, triangle.c - p) / area, v = Cross(triangle.c - p, triangle.a - p) / area, w = 1f - u - v;
                    if (u < 0f || v < 0f || w < 0f)
                        continue;
                    p.y = triangle.a.y * u + triangle.b.y * v + triangle.c.y * w;
                    BlockAt(p);
                }
            foreach (var (from, to) in new[] { (triangle.a, triangle.b), (triangle.b, triangle.c), (triangle.c, triangle.a) })
            {
                int steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(from, to) / (ColumnSize * .5f)));
                for (int i = 0; i <= steps; i++)
                    BlockAt(Vector3.Lerp(from, to, (float)i / steps));
            }
            BlockAt(triangle.Center);
        }

        // A wall, a fence or a railing thinner than a column stands between two columns' rays. It is looked for in the slab the
        // player's body sweeps on the step, from what is stepped over up to the head: by rays along the step at several heights
        // (what stands upright) and by rays down through the slab between the columns (a bar lying across).
        private const int WallRays = 4, BarRays = 3;

        private static bool Walled(ProbeGeometryIndex colliders, Vector3 from, Vector3 to, ProbeOutdoorSettings settings)
        {
            var step = to - from;
            float length = step.magnitude;
            var direction = step / length;
            float low = settings.StepHeight + .05f, high = Mathf.Max(low, settings.PoseHeight - .1f);
            for (int i = 0; i < WallRays; i++)
                if (colliders.Ray(from + Vector3.up * Mathf.Lerp(low, high, i / (WallRays - 1f)), direction, length, out _))
                    return true;
            for (int i = 1; i <= BarRays; i++)
                if (colliders.Ray(Vector3.Lerp(from, to, i / (BarRays + 1f)) + Vector3.up * high, Vector3.down, high - low, out _))
                    return true;
            return false;
        }

        private static float Cross(Vector3 a, Vector3 b) => a.z * b.x - a.x * b.z;

        // A step from one floor to the next column's: the height may differ from where the slope of either floor leads by the
        // step height, and nothing may stand in the way. Each floor has room to stand by itself; what hangs between the two
        // is found by the upper ray of Walled, which follows the slope.
        // climbOnly: a column further than the next, reached by a climb alone (ClimbReach).
        private void Spread(ProbeGeometryIndex colliders, int from, int fromColumn, int column, ProbeOutdoorSettings settings, Queue<int> queue,
            bool climbOnly = false)
        {
            var a = Spans[from];
            Vector3 start = ColumnCenter(fromColumn), end = ColumnCenter(column);
            float dx = end.x - start.x, dz = end.z - start.z;
            for (int i = Start[column]; i < Start[column + 1]; i++)
            {
                var b = Spans[i];
                if (b.reachable)
                    continue;
                bool step = !climbOnly && IsStep(a, b, dx, dz, settings);
                if (!step && (_walkOnly || !IsClimb(a, b, settings)))
                    continue;
                // The NavMesh's unwalkable part is no walk's. A floor in it higher than a step over where the climb began is still
                // climbed onto, and walked over from there: a bot's graph does not vault (a container's floor on a truck's bed).
                float climbBase = a.climbed ? a.climbBase : a.floor;
                bool climbing = !step || a.climbed;
                if (_blocked[i] && !(climbing && b.floor - climbBase > settings.StepHeight))
                    continue;
                // A climb: the body goes over the edge at the top's height, so the way is looked at from there.
                start.y = step ? a.floor : b.floor;
                end.y = b.floor;
                if (Walled(colliders, start, end, settings))
                    continue;
                Spans[i].reachable = true;
                ReachableCount++;
                if (climbing)
                {
                    Spans[i].climbed = true;
                    Spans[i].climbBase = climbBase;
                    ClimbedCount++;
                }
                queue.Enqueue(i);
            }
        }
    }
}
