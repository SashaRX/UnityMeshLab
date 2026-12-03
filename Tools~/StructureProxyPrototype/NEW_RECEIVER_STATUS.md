# Patch, receiver and geometry-only union extension

This is a separate offline prototype extension. The original 17 topology/section modules and the four files in `analysis-extension-freeze.json` remain byte unchanged. No Unity/C# integration, whole-building generator, automatic portal discovery, unwrap, render or bake is claimed.

## Modes and immutable source

- The original cleanup/network API remains attribute-preserving and conservative. It does not enable these analyses implicitly.
- `patch_contact_graph.build_patch_contact_graph` retains separate finite planar patches. Unique reciprocal positive-length contacts record signed dihedral, convexity, normals, source face/halfedge IDs, channel conflict and unknown status. A UV/material/normal seam does not erase physical contact, and does not become permission to weld.
- `band_recognizer.recognize_bands` is a restricted read-only recognizer. It requires an explicit up/host frame, height/depth/lateral windows, minimum common span, shallow profile, allowed normal sequence and continuous finite host-interface support. Branches, double sheets, gaps, posts, tiny trim and unrelated roof orientations fail closed. Full-span support is default; exact source-covered lateral restriction is separately opt-in.
- `bake_abstraction.build_new_receivers` requires `AbstractionMode.NEW_GEOMETRY_FOR_BAKE`. It preserves the complete donor and creates separate geometry-only receiver candidates. It cannot be called in strict mode. Receivers have no fabricated UVs/materials and always require unwrap/bake.
- `receiver_overlap_audit.audit_receiver_overlap` is read-only. It partitions actual finite overlap into cells and records source multiplicity, ordering, material and affine UV/normal map agreement. Coincident distinct donors remain distinct.
- `receiver_union.assemble_new_receiver_union` requires `ReceiverUnionMode.NEW_GEOMETRY_FINITE_UNION` and a SHA-bound audit. It recomputes the audit, checks full finite support and envelope on both inputs, then creates a separate union candidate. Output is deliberately single-covered; source multiplicity is retained as provenance, not preserved in output geometry. It does not select a UV/material/normal winner.

The source file is `tests/fixtures/source-with-seams-v2.npz`, SHA256 `baf3464bc353ad1a8a6143ed9d73df6a84539bf27c876ca123ffd96826d6a60c`. Its original indexed geometry matches baseline RAW SHA256 `641fcd972d12688faf1e9705c3705b07e52392f3b74d35697a37945641185c9a` exactly. It contains 19,096 imported vertices and 14,224 source triangles. UV0 and imported normal streams are present for all vertices; capture recalculated none. Imported means the Unity stream existed, not proof of DCC authorship. UV2 is unknown on 128 vertices / 64 faces from 32 built-in owners. Required presence masks fail closed; zeros are not continuity evidence. Seven real effective renderer material GUID identities replace the former geometry-only all-zero placeholder. Source provenance and all channels stay on the complete immutable donor.

`ChannelRoles` explicitly declares which fields are provenance, which corner channels are required, and their presence masks. No owner ID or field name is an algorithmic selector. Face/owner labels are never treated as source connectivity. University independent QA demonstrated 1,348 actual-index components versus 74 legacy fan components on the same 4,279 faces; no legacy fan connectivity is adopted here.

## Actual reviewed Office analysis

The explicit frames/regions in `tests/fixtures/cornice-analysis-regions.json` are reviewed input, not semantic auto-discovery or a model whitelist inside algorithms.

Original geometry-only full-span audit: no band admitted. Three upper strips contain real triangular end cuts, not numerical noise. Enabling exact restricted lateral cores finds four geometric groups:

- Plane 2: patches 58/60, span 7.32135009765625 m.
- Plane 6: patches 63/66, span 7.312896728515625 m, and 87/89, span 7.422210693359375 m.
- Plane 7: patches 75/77, span 5.2225341796875 m.

Every admitted core has 100% finite source strip and interface coverage. No end fill is introduced. With real required UV0/UV2/imported-normal/material channels, only 78 of the old 1,059 planar chart bridges remain eligible and **zero strict attribute-preserving bands pass**. Physical contacts at seams remain visible in the graph. This is why the new-geometry mode is separate, not a relaxed cleanup rule.

Detailed old and rich-channel reports are under `validation/patch-bands-r1`, `patch-bands-core-r1`, and `patch-bands-seams-r1`.

## Receiver replay and normal qualification

`validation/new-receivers-r3/summary.json` records the corrected fresh rich-source replay: four separate receivers, eight triangles total. Each full donor snapshot roundtrips with identical geometry, index, attribute, label and lineage digest.

Per-source-face qualification checks geometric normal angle (explicit 5 degree cap), projected-area degeneracy and required channel availability. Forty front-facing source faces are geometrically qualified but remain bake pending. Forty-four faces are rejected for these receiver cores: 42 are perpendicular (90 degrees), while two front-facing faces have zero clipped/projected area at the core boundary. Perpendicular faces must remain structural geometry or receive separate receivers; zero-area boundary faces are not positive-area donors to this core. Merely projecting to a line or lying inside a depth budget does not qualify them. Imported corner normal angles are reported separately and never claimed to have been recalculated.

The complete source fold depth is 0.11053466796875 m. Minimax placement departs at most 0.055267333984375 m from that fold, against explicit normal budget 0.07144091502601078 m. Host-relative receiver offsets are about 0.29205 to 0.34485 m, with separate explicit cap 0.7144091502601079 m. These numbers are geometric bounds, not bake safety.

Schema `structure-proxy.receiver-batch.v1` binds full donor snapshot and each receiver NPZ/report hash. Schema `structure-proxy.new-receiver.v1` records frame, envelope, exact source/core IDs, finite proof, per-face qualified/pending/rejected map, retained seams and pending render/bake flags. Writes use a new directory and refuse overwrite. No source asset or earlier diagnostic is modified.

## Exact overlap and optional union

The two plane-6 receivers overlap on a 0.00390625 m lateral interval and finite height extent, area 0.00028630346059799194 m2. Their receiver planes coincide exactly at host-frame depth 0.2920474858754005 m. Qualified source sets are disjoint: overlap faces 13501/13502 and 13601/13602 lie at exactly the same source depth 0.3473148198597755 m. The three arrangement cells have one source triangle per receiver, hence two distinct coincident donors. There is no front/back winner.

The affine maps on those finite cells disagree: UV0 maximum difference 0.0842443143488999, UV2 0.4732333772232677. Imported normal interpolation differs by at most 2.66e-16, and material identity is the same. UV/material attribution is **blocked**, even though a geometry-only union is eligible.

`validation/receiver-union-r2` contains the corrected separately requested union candidate, not a replacement for the receivers or approved model. It has six triangles, exact finite union area 1.0798587134922855 m2, zero symmetric difference, zero output overlap excess and zero receiver-plane adjustment. The extra triangles preserve the small unequal end heights; a bbox/hull rectangle would fabricate coverage. NPZ SHA256 is `720da61fbb8bc1d26db920d17a4f74f85839a1d012c406edc93274533b48e4a5`.

Schema `structure-proxy.receiver-overlap-audit.v1` binds donor content, both receiver meshes and both reports, explicit channel roles/tolerances, finite cells and affine-map differences. Canonical hash uses sorted finite JSON. The union API refuses a tampered contract even when the caller recomputes its hash: it replays the evidence independently. Different/crossing source depth, receiver-plane mismatch, incomplete support, unexpected within-receiver multiplicity, unsupported ends and exceeded envelopes are rejected. This restricted union supports only a single connected polygon without holes.

Schema `structure-proxy.new-receiver-union.v1` retains both source sets, per-output-face finite source alternatives and the full audit. It deliberately removes duplicate receiver coverage. All UV/material choices, view-dependent occlusion checks, material assets, unwrap and bake remain pending. No source UVs/indices are changed or transferred.

## Reproduce

From any directory, use the absolute script paths or set PYTHONPATH to this package's `src` directory. These fixture scripts are separate from the unchanged frozen CLI:

```powershell
python replay_receiver_candidates.py NEW_RECEIVER_DIRECTORY
python replay_receiver_union.py BATCH_FOLDER NEW_UNION_DIRECTORY --batch-contract-sha256 EXACT_BATCH_CONTRACT_HASH --receivers 0 1
python -m unittest discover -s tests -p 'test_*.py' -v
```

The union CLI validates the batch JSON hash, donor NPZ hash, both receiver NPZ hashes and both report hashes, then rechecks inputs after output. The complete donor snapshot accompanies the union candidate. Module hashes accompany outputs. Existing output directories are refused.

## Verification and remaining boundary

158 package tests pass in the corrected fresh run (`validation/tests-new-receiver-extension-r2.log`), including nine new API-boundary regressions. All 29 independent adversarial guard tests also pass in an author-run check without editing those tests (`validation/independent-guards-29-after-fix-r2.log`). Independent reviewer rerun remains required. Python compileall passes. The frozen 17-module release and four-file analysis extension hashes are unchanged. Runtime package imports do not read `_results~`; copied fixtures and explicitly provided inputs are sufficient.

Approved Office r31/201 is preserved separately in `tests/fixtures/office-approved-visual-r31-201.npz`, SHA256 `8dffbd438e93eb4bffc0cc1fd35dbe0d7dcf54ffab6243d22b2dda628fa66435`. `approved-visual-reference.json` records its original scope. It is the approved visual benchmark only, not bake/UV or generator acceptance. New receiver/union outputs never silently replace it.

Whole-host reconstruction is still not admitted. The old strict-index probe's 201 triangles were a different, rejected extraction, unrelated to the now-approved r31/201 shape. The remaining generator work includes explicit upstream source/network/ledger contracts, complete supported contours and ends, structural retention of perpendicular surfaces, deterministic donor-attribution resolution, and independent view/real-bake validation. No universal building solver or triangle budget is claimed.


## Correction after independent API review

The r1 extension freeze was NOT admitted after independent review found two P1 API-boundary defects. Its exact module/script/test bytes are preserved under `frozen-releases/receiver-extension-r1`; the old manifest and original validation outputs are not overwritten.

The r2 correction checks each receiver against its own declared host frame using actual world geometry. Coplanarity, oriented normal, maximum absolute host offset and source departure are not borrowed from the other receiver's frame. A right receiver at 99.8 m from its own host now fails its 0.5 m cap even when it shares the left receiver's world plane.

Caller-supplied planar analysis is a proposed subset, not proof. All finite bridge geometry, reciprocal boundary multiplicity and current channel-role constraints are independently recalculated. Both forged links and an honest cache produced under weaker channel roles fail when they are not admitted by the current contract. The original analysis4 API itself is unchanged.

The independent Office geometry oracle passed, but this does not erase the API defects or replace the corrected nomination's new tests/review. The revised classification is 40 qualified/pending source faces, 42 perpendicular rejected faces, and 2 front-facing zero-area boundary faces.


Corrected nomination: `receiver-extension-freeze-r2.json`. Four receiver NPZ files are byte-identical to the prior replay. The union's full geometry/channel/lineage digest and oriented world triangles are unchanged; its NPZ hash changes because its bound audit provenance now includes each input's own frame checks. Original r1 files and reports remain available. This corrected freeze is pending independent reviewer rerun, not an automatic admission claim.
