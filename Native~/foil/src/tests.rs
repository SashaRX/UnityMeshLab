use super::*;
use std::ptr;

const DEFAULTS: Options = Options { margin_px: 8, resolution: 2048, stretch_limit: 0.0, flags: 0 };

fn cube() -> (Vec<f32>, Vec<u32>) {
    let positions = vec![
        0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 1.0, 1.0, 0.0, 0.0, 1.0, 0.0, //
        0.0, 0.0, 1.0, 1.0, 0.0, 1.0, 1.0, 1.0, 1.0, 0.0, 1.0, 1.0,
    ];
    let indices = vec![
        0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, //
        1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
    ];
    (positions, indices)
}

/// Closed latitude / longitude sphere with shared pole and seam vertices.
fn sphere(rings: u32, segments: u32, radius: f32) -> (Vec<f32>, Vec<u32>) {
    let mut positions = vec![0.0, radius, 0.0];
    for ring in 1..rings {
        let polar = std::f32::consts::PI * ring as f32 / rings as f32;
        for segment in 0..segments {
            let azimuth = std::f32::consts::TAU * segment as f32 / segments as f32;
            positions.extend_from_slice(&[
                radius * polar.sin() * azimuth.cos(),
                radius * polar.cos(),
                radius * polar.sin() * azimuth.sin(),
            ]);
        }
    }
    positions.extend_from_slice(&[0.0, -radius, 0.0]);
    let last = 1 + (rings - 1) * segments;
    let at = |ring: u32, segment: u32| 1 + (ring - 1) * segments + segment % segments;
    let mut indices = Vec::new();
    for segment in 0..segments {
        indices.extend_from_slice(&[0, at(1, segment + 1), at(1, segment)]);
        indices.extend_from_slice(&[last, at(rings - 1, segment), at(rings - 1, segment + 1)]);
    }
    for ring in 1..rings - 1 {
        for segment in 0..segments {
            let (a, b) = (at(ring, segment), at(ring, segment + 1));
            let (c, d) = (at(ring + 1, segment), at(ring + 1, segment + 1));
            indices.extend_from_slice(&[a, b, d, a, d, c]);
        }
    }
    (positions, indices)
}

/// Every triangle as its own three vertices, the way an unwelded export arrives.
fn unwelded(positions: &[f32], indices: &[u32]) -> (Vec<f32>, Vec<u32>) {
    let mut split = Vec::with_capacity(indices.len() * 3);
    for &index in indices {
        split.extend_from_slice(&positions[index as usize * 3..index as usize * 3 + 3]);
    }
    (split, (0..indices.len() as u32).collect())
}

fn uv_area(result: &Unwrapped, face: usize) -> f32 {
    let uv = |corner: usize| {
        let index = result.corner_uvs[face * 3 + corner] as usize;
        (result.uvs[index * 2], result.uvs[index * 2 + 1])
    };
    let (a, b, c) = (uv(0), uv(1), uv(2));
    0.5 * ((b.0 - a.0) * (c.1 - a.1) - (c.0 - a.0) * (b.1 - a.1))
}

fn assert_usable_atlas(result: &Unwrapped, indices: &[u32]) {
    assert_eq!(result.corner_uvs.len(), indices.len(), "one UV index per input corner");
    assert_eq!(result.uvs.len() % 2, 0);
    assert!(result.chart_count >= 1);
    let uv_count = (result.uvs.len() / 2) as u32;
    assert!(result.corner_uvs.iter().all(|&index| index < uv_count));
    assert!(result.uvs.iter().all(|value| value.is_finite() && (0.0..=1.0).contains(value)));
    let total: f32 = (0..indices.len() / 3).map(|face| uv_area(result, face).abs()).sum();
    assert!(total > 0.01 && total <= 1.0 + 1e-4, "atlas covers {total} of the unit square");
    assert_no_overlap(result, indices.len() / 3);
}

/// No point of the unit square lies strictly inside two faces' UVs: sampled on a grid, an edge
/// or corner two faces share is not inside either (a margin keeps it out of the test).
fn assert_no_overlap(result: &Unwrapped, faces: usize) {
    const GRID: usize = 512;
    const MARGIN: f32 = 1e-6;
    let mut owner = vec![usize::MAX; GRID * GRID];
    for face in 0..faces {
        let uv = |corner: usize| {
            let index = result.corner_uvs[face * 3 + corner] as usize;
            (result.uvs[index * 2], result.uvs[index * 2 + 1])
        };
        let (a, b, c) = (uv(0), uv(1), uv(2));
        let area = (b.0 - a.0) * (c.1 - a.1) - (c.0 - a.0) * (b.1 - a.1);
        if area.abs() < 1e-12 {
            continue;
        }
        let edge = |p: (f32, f32), q: (f32, f32), x: f32, y: f32| ((q.0 - p.0) * (y - p.1) - (q.1 - p.1) * (x - p.0)) / area;
        let cell = |v: f32| ((v * GRID as f32) as usize).min(GRID - 1);
        let (x0, x1) = (cell(a.0.min(b.0).min(c.0)), cell(a.0.max(b.0).max(c.0)));
        let (y0, y1) = (cell(a.1.min(b.1).min(c.1)), cell(a.1.max(b.1).max(c.1)));
        for y in y0..=y1 {
            for x in x0..=x1 {
                let (px, py) = ((x as f32 + 0.5) / GRID as f32, (y as f32 + 0.5) / GRID as f32);
                let inside = edge(a, b, px, py) > MARGIN && edge(b, c, px, py) > MARGIN && edge(c, a, px, py) > MARGIN;
                if !inside {
                    continue;
                }
                let slot = &mut owner[y * GRID + x];
                assert!(*slot == usize::MAX, "faces {} and {face} overlap in UV space at ({px}, {py})", *slot);
                *slot = face;
            }
        }
    }
}

#[test]
fn cube_gets_a_usable_atlas() {
    let (positions, indices) = cube();
    let result = unwrap(&positions, &indices, &DEFAULTS).expect("cube unwraps");
    assert_usable_atlas(&result, &indices);
    for face in 0..indices.len() / 3 {
        assert!(uv_area(&result, face).abs() > 1e-6, "face {face} collapsed in UV space");
    }
}

#[test]
fn sphere_gets_a_usable_atlas() {
    let (positions, indices) = sphere(16, 24, 0.005);
    let result = unwrap(&positions, &indices, &DEFAULTS).expect("sphere unwraps");
    assert_usable_atlas(&result, &indices);
}

#[test]
fn unwelded_input_keeps_face_order_and_welds_into_few_charts() {
    let (welded_positions, welded_indices) = cube();
    let (positions, indices) = unwelded(&welded_positions, &welded_indices);
    let result = unwrap(&positions, &indices, &DEFAULTS).expect("unwelded cube unwraps");
    assert_usable_atlas(&result, &indices);
    assert!(result.chart_count < 12, "{} charts: coincident vertices were not welded", result.chart_count);
    // Face order and corner order: each cube face is a right triangle whose hypotenuse is opposite one corner. A face
    // read in another order, or a corner mapped to another face's UV, puts the longest UV edge opposite another corner.
    let longest_opposite = |length: &dyn Fn(usize, usize) -> f32| {
        (0..3).max_by(|&a, &b| length((a + 1) % 3, (a + 2) % 3).total_cmp(&length((b + 1) % 3, (b + 2) % 3))).unwrap()
    };
    for face in 0..indices.len() / 3 {
        let corner = |c: usize| indices[face * 3 + c] as usize;
        let edge_3d = |a: usize, b: usize| {
            (0..3).map(|k| positions[corner(a) * 3 + k] - positions[corner(b) * 3 + k]).map(|d| d * d).sum::<f32>()
        };
        let uv = |c: usize| {
            let index = result.corner_uvs[face * 3 + c] as usize;
            (result.uvs[index * 2], result.uvs[index * 2 + 1])
        };
        let edge_uv = |a: usize, b: usize| {
            let (p, q) = (uv(a), uv(b));
            (p.0 - q.0).powi(2) + (p.1 - q.1).powi(2)
        };
        assert_eq!(longest_opposite(&edge_uv), longest_opposite(&edge_3d), "face {face}: its corners' UVs are not its own");
    }
}

#[test]
fn same_input_gives_the_same_output() {
    let (positions, indices) = sphere(12, 16, 1.0);
    let first = unwrap(&positions, &indices, &DEFAULTS).expect("first run");
    let second = unwrap(&positions, &indices, &DEFAULTS).expect("second run");
    assert_eq!(first, second);
}

#[test]
fn fast_flag_still_gives_a_usable_atlas() {
    let (positions, indices) = sphere(12, 16, 1.0);
    let options = Options { flags: FLAG_FAST, ..DEFAULTS };
    assert_usable_atlas(&unwrap(&positions, &indices, &options).expect("fast run"), &indices);
}

#[test]
fn bad_sizes_and_indices_are_argument_errors() {
    let (positions, indices) = cube();
    assert_eq!(unwrap(&positions[..7], &indices, &DEFAULTS).unwrap_err().code, ERR_ARGUMENT);
    assert_eq!(unwrap(&positions, &indices[..5], &DEFAULTS).unwrap_err().code, ERR_ARGUMENT);
    assert_eq!(unwrap(&[], &indices, &DEFAULTS).unwrap_err().code, ERR_ARGUMENT);
    let mut out_of_range = indices.clone();
    out_of_range[4] = 8;
    let error = unwrap(&positions, &out_of_range, &DEFAULTS).unwrap_err();
    assert_eq!(error.code, ERR_ARGUMENT);
    assert!(error.message.contains("corner 4"), "{}", error.message);
}

#[test]
fn non_finite_position_is_rejected_with_foils_reason() {
    let (mut positions, indices) = cube();
    positions[5] = f32::NAN;
    let error = unwrap(&positions, &indices, &DEFAULTS).unwrap_err();
    assert_eq!(error.code, ERR_REJECTED);
    assert!(error.message.contains("Vertex 1"), "{}", error.message);
}

#[test]
fn a_panic_becomes_an_error_code() {
    let error = guarded::<()>(|| panic!("packer index out of range")).unwrap_err();
    assert_eq!(error.code, ERR_PANIC);
    assert!(error.message.contains("packer index out of range"), "{}", error.message);
}

#[test]
fn c_entry_points_round_trip() {
    let (positions, indices) = cube();
    let expected = unwrap(&positions, &indices, &DEFAULTS).expect("cube unwraps");
    let mut handle = ptr::null_mut();
    let (mut uv_count, mut chart_count) = (0u32, 0u32);
    unsafe {
        assert_eq!(meshLabFoilVersion(), ABI_VERSION);
        let code = meshLabFoilUnwrap(
            positions.as_ptr(), 8, indices.as_ptr(), indices.len() as u32,
            DEFAULTS.margin_px, DEFAULTS.resolution, DEFAULTS.stretch_limit, DEFAULTS.flags,
            &mut handle, &mut uv_count, &mut chart_count,
        );
        assert_eq!(code, OK);
        assert!(!handle.is_null());
        assert_eq!(uv_count as usize * 2, expected.uvs.len());
        assert_eq!(chart_count, expected.chart_count);
        assert_eq!(meshLabFoilMessage(handle, ptr::null_mut(), 0), 0);

        let mut uvs = vec![0f32; uv_count as usize * 2];
        let mut corner_uvs = vec![0u32; indices.len()];
        // Wrong sizes are refused instead of writing past a buffer.
        assert_eq!(meshLabFoilCopy(handle, uvs.as_mut_ptr(), uv_count + 1, corner_uvs.as_mut_ptr(), indices.len() as u32), ERR_ARGUMENT);
        assert_eq!(meshLabFoilCopy(handle, uvs.as_mut_ptr(), uv_count, corner_uvs.as_mut_ptr(), indices.len() as u32), OK);
        assert_eq!(uvs, expected.uvs);
        assert_eq!(corner_uvs, expected.corner_uvs);
        meshLabFoilDestroy(handle);
        meshLabFoilDestroy(ptr::null_mut());
    }
}

#[test]
fn c_entry_point_reports_the_reason_through_the_handle() {
    let (positions, mut indices) = cube();
    indices[0] = 99;
    let mut handle = ptr::null_mut();
    let (mut uv_count, mut chart_count) = (7u32, 7u32);
    unsafe {
        let code = meshLabFoilUnwrap(
            positions.as_ptr(), 8, indices.as_ptr(), indices.len() as u32, 8, 2048, 0.0, 0,
            &mut handle, &mut uv_count, &mut chart_count,
        );
        assert_eq!(code, ERR_ARGUMENT);
        assert_eq!((uv_count, chart_count), (0, 0));
        let length = meshLabFoilMessage(handle, ptr::null_mut(), 0);
        let mut buffer = vec![0u8; length as usize];
        assert_eq!(meshLabFoilMessage(handle, buffer.as_mut_ptr(), length), length);
        assert!(String::from_utf8(buffer).unwrap().contains("vertex 99"));
        // A short buffer gets a prefix and the full length is still reported.
        let mut short = [0u8; 4];
        assert_eq!(meshLabFoilMessage(handle, short.as_mut_ptr(), 4), length);
        assert_eq!(&short, b"corn");
        // The failed handle copies nothing and answers with the unwrap's code, even for the sizes it reported.
        let (mut uvs, mut corner_uvs) = ([0f32; 2], [0u32; 1]);
        assert_eq!(meshLabFoilCopy(handle, uvs.as_mut_ptr(), 0, corner_uvs.as_mut_ptr(), 0), ERR_ARGUMENT);
        meshLabFoilDestroy(handle);

        assert_eq!(
            meshLabFoilUnwrap(ptr::null(), 8, indices.as_ptr(), 36, 8, 2048, 0.0, 0, &mut handle, &mut uv_count, &mut chart_count),
            ERR_ARGUMENT
        );
        meshLabFoilDestroy(handle);
        assert_eq!(
            meshLabFoilUnwrap(positions.as_ptr(), 8, indices.as_ptr(), 36, 8, 2048, 0.0, 0, ptr::null_mut(), &mut uv_count, &mut chart_count),
            ERR_ARGUMENT
        );
    }
}
