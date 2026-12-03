# Generic source-profile admission and replacement assembly

This optional offline stage follows `profile_inventory.py`; it does not replace the frozen profile CLI, old results, source scenes, or the approved Office geometry.

## What is new

`profile_admission.py` turns a uniquely screened source group into a regular `structure-proxy.profile-component.v1` contract. It reconstructs the complete convex equal-size ring chain and finite cells, resolves a radial parameter seam from the first source ring, and runs exact self-intersection tests. It derives all positive-length exterior contacts against every supplied source face rather than consuming a hand-selected contact list. Point-only, area/ambiguous and lower-dimensional contacts are rejected under the existing v1 contract; they are not silently discarded.

The radial seam is a deterministic lexicographic first-ring vertex convention, not a semantic selector or an owner/coordinate whitelist. Symmetric profiles have no unique rotation-equivariant radial gauge. Extraction is covered by transform and ordering tests, but equal-cost simplification ties are not claimed to produce bit-identical triangulation under arbitrary rotated floating-point input.

`assemble_profile_replacements` accepts disjoint source face scopes and independently reruns source extraction, exact source-contact support, full-source reference and receiver scans, complete parameter-surface distance/normal limits, literal receiver source-knot identity, and self-intersection checks. A final combined-receiver audit rejects all inter-replacement contacts without a joint contract. Every unreplaced source triangle remains literal geometry, in original order and with original indices.

The assembly is explicitly geometry-only. Input material, UV and shading channels are preserved on the immutable source/donors but are not fabricated on replacement faces. The output does not repair the original source topology or certify the rest of the building. Parameter coordinates are not texture UVs. No Unity import, unwrap, lightmap, texture transfer or bake approval is claimed.

## Reproduce

From this package directory:

```powershell
$env:PYTHONPATH = (Resolve-Path src).Path
python -m unittest discover -s tests -p 'test_*.py' -v
$inventoryHash = (Get-FileHash validation/profile-inventory-20261111-r3/inventory.json -Algorithm SHA256).Hash.ToLower()
python replay_profile_admission.py --source tests/fixtures/profile-extension/full-source.bin --source-sha256 ceb0aa47d3ddb1d5b99c624061ee3fbc81d0d528b839e746f0bea3922f2c5fc4 --inventory validation/profile-inventory-20261111-r3/inventory.json --inventory-sha256 $inventoryHash --output NEW_OUTPUT_DIRECTORY --shape-budget-m 0.025 --normal-limit-degrees 75
python render_profile_admission.py NEW_OUTPUT_DIRECTORY
```

All output roots and mesh/report files refuse overwrite. Each candidate has the existing CLI contract, donor, receiver NPZ/OBJ/JSON, completion receipt, and exact input hashes. Rejected groups retain concrete diagnostics. The original source and inventory hashes are rechecked after the run.

The **25 mm shape limit is this diagnostic run's explicit parameter**, matching a previous single-profile replay tier. It is not a measured error, source-contract requirement or user visual approval. The normal-angle ceiling is 75 degrees. Actual per-profile and maximum measured bounds must be read from the result reports. Every same-height ledge knot and open-end boundary knot is protected.

## Evidence and current limits

The final report for this work is in `validation/profile-admission-20261111-r2/README.md`. That directory contains the hardened assembly revalidation, source/replacement comparison renders and the aggregate test log. `profile-admission-20261111-r1` preserves the initial complete source-wide discovery/admission replay and each individual CLI bundle. The r2 assembly rechecks these hash-bound candidate inputs under the hardened literal-source-knot gate; it does not overwrite r1.

The independent review identified a public-API assembly check missing from the first version: a supplied receiver could move a source knot within its shape budget while reusing an old report. A regression test demonstrates the refusal after the literal parameter-to-source-knot check. The generated r1 candidates themselves did not move source knots. Only the revalidated r2 assembly is the final nominated assembly.

This is a narrow profile contribution to a much larger source building. Savings from the replaced subset and from the complete assembly are reported separately. It is not a 5,000-triangle solution, a new structural shell or a large whole-building HLOD reduction.
