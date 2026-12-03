# Host extension: deliberately not admitted

Current update: the separate finite patch/contact and new-receiver extension is documented in [NEW_RECEIVER_STATUS.md](NEW_RECEIVER_STATUS.md). Rich source channels are now available and strict attribute guards remain intact. Four source-covered new receiver cores and an explicit finite union are implemented, but whole-host reconstruction remains unsupported. The historical 201-face strict-index probe below is NOT the separately approved r31/201 visual reference.

The 17-module topology/section release in `package-freeze.json` is unchanged and tested. The nominated host producer is separately QA-qualified as a limited geometric prototype, not final user acceptance. Its r28 source recipe uses exact coordinate grouping for geometric support recognition and globally deduplicates output vertices. Neither operation is accepted here as proof of indexed topology.

## Actual-indexed-source probe: rejected

`src/structure_proxy/_host_geometry_probe.py` is an isolated, **unqualified diagnostic core**, not a public generator stage or CLI default. It uses actual RAW face indices and returns construction triangles without globally welding output. It is not imported by the package API. Its partial empty projected components are ignored rather than passed as NaN bounds into a polygon.

The probe produces 201 faces, not the nominated r28 218. Compared with r28:

- Plane 2 selects 48 rather than 160 host source faces, loses 81.450285675 m² and adds 9.157671297 m² of projected host domain.
- Planes 6 and 7 select 40 rather than 96 each and each lose approximately 17.9618 m².
- Broad legacy upper contact components disappear. The retained base face IDs remain identical.

These are real changes, not a triangle-indexing-only difference. The 201-face output is **not promoted**, not called r28, and not a fallback for missing connectivity evidence. Details: `validation/host-indexed-difference.json` and `validation/host-indexed-probe.json`.

## New opt-in SOURCE ANALYSIS graph

`structure_proxy.analysis_adjacency.analyze_chart_boundaries(source)` creates only an auxiliary face graph. It does not modify or weld source positions, indices, materials, UVs or other channels. It is never enabled implicitly by cleanup, network, or strict source topology.

An auxiliary link requires:

1. Exactly two geometrically matching full source halfedges, both actual indexed boundary edges. More than two geometric uses or non-boundary incidence is ambiguous and refused.
2. Reciprocal directions and positive length, not point-only contact or a partial interval extension.
3. Same-oriented coplanar face support within the tight documented tolerances.
4. Equal supplied materials and continuous supplied face/vertex/corner attributes at the matching edge.
5. Exact original face/local-edge IDs and the immutable source content hash. Source file SHA256 is retained when available.

Coordinates locate candidates, never establish membership by themselves. No source seam is removed. Missing UV/material/normal channels remain **not validated**; unknown NPZ channels still fail the existing typed loader.

Nine tests were written first and now pass: split adjacent charts, double sheets, ambiguous multiplicity, point contact, opposite/noncoplanar normals, UV/material conflicts, missing-channel reporting, changed-source binding and eligible-subset isolation.

## Real source analysis before any regeneration

`validation/source-analysis-adjacency.json` records every admitted/rejected link. `validation/source-analysis-comparison.json` compares source support patches against strict indices and legacy r28, without generating a candidate.

- 1,059 links admitted.
- 4,514 rejected: 4,492 lack same-oriented coplanar support, 22 have ambiguous geometric multiplicity or incidence.
- The auxiliary graph restores exactly the legacy wall source selections: 160 faces on plane 2 and 96 on each of planes 6/7. No extra or missing wall host source faces.
- Legacy cornice/contact bands remain split into smaller planar groups because their old connectivity crosses noncoplanar faces. They are **not silently reconnected**.
- The original RAW-only snapshot omitted channels. A later verified rich capture supplies real UV/material/normal data and changes strict graph admission; see the current update above. Source arrays and hashes remain unchanged.

## Remaining admission blocker

Historical blocker at this probe freeze: broad noncoplanar upper-band recognition needed a separate, source-backed geometric analysis rule. This has since been implemented in the limited explicit extension above, without promoting the host probe. Same-plane auxiliary adjacency is insufficient, and endpoint coincidence alone cannot authorize the broader links. Any future output sewing must use the existing finite contact contract independently. No host generation adapter is admitted until this analysis rule, finite support proof, hash-bound source/network/ledger contract, geometry comparison, owner invariance and view QA pass.

The nominated r28 itself has known trade-offs: three tiny new single-sided corner samples (~0.00685 m² summed across views), source roof-envelope maximum deviation ~0.06161 m against its explicit coarse ~0.07144 m budget, and open-rear donor visibility. These are not bake certification. Complex/multi-volume roofs must still fail the separate convex-roof eligibility gate.
