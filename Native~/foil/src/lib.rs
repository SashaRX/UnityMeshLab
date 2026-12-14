//! C ABI bridge between Unity Mesh Lab and the foil UV unwrapper.
//!
//! Mirrors the handle / copy / destroy shape of the remesh bridge
//! (`meshLabUnwrap`, `meshLabUnwrapCopy`, `meshLabRemeshDestroy`):
//!
//! 1. `meshLabFoilUnwrap` runs the unwrap and returns a handle plus the output sizes.
//! 2. `meshLabFoilCopy` copies the result into buffers the caller allocated.
//! 3. `meshLabFoilMessage` returns the reason when a call reports an error.
//! 4. `meshLabFoilDestroy` frees the handle.
//!
//! foil is young code, so nothing it does may take the Unity editor down: every
//! entry point catches panics and reports them as `ERR_PANIC`, and the output is
//! checked before the caller ever sees it.
//!
//! Output layout: `uv_count` UV pairs, and one UV index per input corner
//! (`index_count` of them, in input face order). The input vertex of a corner is
//! still `indices[corner]`, so the caller builds split vertices from the pair
//! (input vertex, UV index).

#![allow(non_snake_case)]
#![allow(clippy::missing_safety_doc)]

use std::ffi::c_void;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::slice;

use foil_core::{unwrap_and_pack, MeshInput, UnwrapConfig};

/// Bumped whenever a signature or the output layout changes. `FoilNative.cs` checks it.
pub const ABI_VERSION: i32 = 1;

pub const OK: i32 = 0;
/// A null pointer, a size that is not a whole number of triangles, or an index out of range.
pub const ERR_ARGUMENT: i32 = 1;
/// foil refused the mesh; the message says why.
pub const ERR_REJECTED: i32 = 2;
/// foil panicked; the message carries the panic text.
pub const ERR_PANIC: i32 = 3;
/// foil returned something that is not a usable atlas (wrong counts, NaN, UVs outside 0..1).
pub const ERR_OUTPUT: i32 = 4;

/// Use foil's faster, coarser seam search.
pub const FLAG_FAST: u32 = 1;

/// UVs may leave the unit square by this much from float rounding before the
/// result is refused; anything inside the tolerance is clamped.
const UV_RANGE_TOLERANCE: f64 = 1e-6;

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Options {
    /// Gap between islands in texels of `resolution`; 0 keeps foil's default.
    pub margin_px: u32,
    /// Texture side the atlas is meant for; below 64 keeps foil's default.
    pub resolution: u32,
    /// foil's stretch limit (`sd_limit`); values not above 1 keep foil's default.
    pub stretch_limit: f32,
    pub flags: u32,
}

#[derive(Debug, Default, Clone, PartialEq)]
pub struct Unwrapped {
    /// `u, v` pairs inside 0..1.
    pub uvs: Vec<f32>,
    /// One UV index per input corner, in input face order.
    pub corner_uvs: Vec<u32>,
    pub chart_count: u32,
}

#[derive(Debug, Clone, PartialEq)]
pub struct Failure {
    pub code: i32,
    pub message: String,
}

fn failure(code: i32, message: impl Into<String>) -> Failure {
    Failure { code, message: message.into() }
}

fn panic_text(payload: Box<dyn std::any::Any + Send>) -> String {
    if let Some(text) = payload.downcast_ref::<&str>() {
        (*text).to_string()
    } else if let Some(text) = payload.downcast_ref::<String>() {
        text.clone()
    } else {
        "no panic message".to_string()
    }
}

/// Runs `work` and turns a panic into `ERR_PANIC`.
fn guarded<T>(work: impl FnOnce() -> Result<T, Failure>) -> Result<T, Failure> {
    match catch_unwind(AssertUnwindSafe(work)) {
        Ok(outcome) => outcome,
        Err(payload) => Err(failure(ERR_PANIC, format!("foil panicked: {}", panic_text(payload)))),
    }
}

/// Safe core of the bridge: `positions` is `x, y, z` per vertex, `indices` three per triangle.
pub fn unwrap(positions: &[f32], indices: &[u32], options: &Options) -> Result<Unwrapped, Failure> {
    guarded(|| unwrap_unguarded(positions, indices, options))
}

fn unwrap_unguarded(positions: &[f32], indices: &[u32], options: &Options) -> Result<Unwrapped, Failure> {
    if positions.is_empty() || positions.len() % 3 != 0 {
        return Err(failure(ERR_ARGUMENT, "positions must hold three floats per vertex"));
    }
    if indices.is_empty() || indices.len() % 3 != 0 {
        return Err(failure(ERR_ARGUMENT, "indices must hold three entries per triangle"));
    }
    let vertex_count = positions.len() / 3;
    if let Some(corner) = indices.iter().position(|&index| index as usize >= vertex_count) {
        return Err(failure(
            ERR_ARGUMENT,
            format!("corner {corner} references vertex {} outside 0..{vertex_count}", indices[corner]),
        ));
    }

    let input = MeshInput {
        positions: positions
            .chunks_exact(3)
            .map(|p| [p[0] as f64, p[1] as f64, p[2] as f64])
            .collect(),
        faces: indices
            .chunks_exact(3)
            .map(|f| [f[0] as usize, f[1] as usize, f[2] as usize])
            .collect(),
        forced_seams: Vec::new(),
        face_groups: Vec::new(),
    };
    let mut config = UnwrapConfig::default();
    if options.margin_px > 0 {
        config.margin_px = options.margin_px as usize;
    }
    if options.resolution >= 64 {
        config.resolution = options.resolution as usize;
    }
    if options.stretch_limit > 1.0 && options.stretch_limit.is_finite() {
        config.sd_limit = options.stretch_limit as f64;
    }
    config.fast_mode = options.flags & FLAG_FAST != 0;

    let (output, stats) = unwrap_and_pack(&input, &config).map_err(|message| failure(ERR_REJECTED, message))?;

    let face_count = input.faces.len();
    if output.face_uvs.len() != face_count {
        return Err(failure(
            ERR_OUTPUT,
            format!("foil returned {} faces for {face_count} input faces", output.face_uvs.len()),
        ));
    }
    if output.uvs.is_empty() || output.uvs.len() > u32::MAX as usize {
        return Err(failure(ERR_OUTPUT, format!("foil returned {} UVs", output.uvs.len())));
    }
    let mut uvs = Vec::with_capacity(output.uvs.len() * 2);
    for (uv_index, uv) in output.uvs.iter().enumerate() {
        for &coordinate in uv {
            let inside = (-UV_RANGE_TOLERANCE..=1.0 + UV_RANGE_TOLERANCE).contains(&coordinate);
            if !coordinate.is_finite() || !inside {
                return Err(failure(
                    ERR_OUTPUT,
                    format!("foil returned UV {uv_index} = ({}, {}) outside the unit square", uv[0], uv[1]),
                ));
            }
            uvs.push(coordinate.clamp(0.0, 1.0) as f32);
        }
    }
    let mut corner_uvs = Vec::with_capacity(face_count * 3);
    for (face_index, face) in output.face_uvs.iter().enumerate() {
        for &uv_index in face {
            if uv_index >= output.uvs.len() {
                return Err(failure(
                    ERR_OUTPUT,
                    format!("foil face {face_index} references UV {uv_index} outside 0..{}", output.uvs.len()),
                ));
            }
            corner_uvs.push(uv_index as u32);
        }
    }
    Ok(Unwrapped {
        uvs,
        corner_uvs,
        chart_count: stats.chart_count.min(u32::MAX as usize) as u32,
    })
}

/// What a handle points at: the result on success, the reason otherwise.
struct Session {
    /// The unwrap's own code: a failed unwrap's handle copies nothing and answers with it.
    code: i32,
    result: Unwrapped,
    message: String,
}

#[no_mangle]
pub extern "C" fn meshLabFoilVersion() -> i32 {
    ABI_VERSION
}

/// Unwraps and packs one triangle mesh.
///
/// `out_handle` always receives a handle when it is not null, also on error, so
/// the caller can read the message; free it with `meshLabFoilDestroy`.
#[no_mangle]
pub unsafe extern "C" fn meshLabFoilUnwrap(
    positions: *const f32,
    vertex_count: u32,
    indices: *const u32,
    index_count: u32,
    margin_px: u32,
    resolution: u32,
    stretch_limit: f32,
    flags: u32,
    out_handle: *mut *mut c_void,
    out_uv_count: *mut u32,
    out_chart_count: *mut u32,
) -> i32 {
    if out_handle.is_null() || out_uv_count.is_null() || out_chart_count.is_null() {
        return ERR_ARGUMENT;
    }
    let outcome = guarded(|| {
        if positions.is_null() || indices.is_null() {
            return Err(failure(ERR_ARGUMENT, "positions and indices must not be null"));
        }
        // SAFETY: the caller passes `vertex_count * 3` floats and `index_count` indices.
        let positions = unsafe { slice::from_raw_parts(positions, vertex_count as usize * 3) };
        let indices = unsafe { slice::from_raw_parts(indices, index_count as usize) };
        unwrap_unguarded(positions, indices, &Options { margin_px, resolution, stretch_limit, flags })
    });
    let (code, session) = match outcome {
        Ok(result) => (OK, Session { code: OK, result, message: String::new() }),
        Err(error) => (error.code, Session { code: error.code, result: Unwrapped::default(), message: error.message }),
    };
    // SAFETY: the three out pointers were checked above.
    unsafe {
        *out_uv_count = (session.result.uvs.len() / 2) as u32;
        *out_chart_count = session.result.chart_count;
        *out_handle = Box::into_raw(Box::new(session)) as *mut c_void;
    }
    code
}

/// Copies the result: `uv_count * 2` floats and `index_count` UV indices.
/// The counts must be the ones `meshLabFoilUnwrap` reported.
#[no_mangle]
pub unsafe extern "C" fn meshLabFoilCopy(
    handle: *const c_void,
    uvs: *mut f32,
    uv_count: u32,
    corner_uvs: *mut u32,
    index_count: u32,
) -> i32 {
    if handle.is_null() || uvs.is_null() || corner_uvs.is_null() {
        return ERR_ARGUMENT;
    }
    // SAFETY: a non-null handle came from `meshLabFoilUnwrap` and is not yet destroyed.
    let session = unsafe { &*(handle as *const Session) };
    if session.code != OK {
        return session.code;
    }
    if session.result.uvs.len() != uv_count as usize * 2 || session.result.corner_uvs.len() != index_count as usize {
        return ERR_ARGUMENT;
    }
    // SAFETY: the caller's buffers hold the sizes checked above.
    unsafe {
        slice::from_raw_parts_mut(uvs, session.result.uvs.len()).copy_from_slice(&session.result.uvs);
        slice::from_raw_parts_mut(corner_uvs, session.result.corner_uvs.len()).copy_from_slice(&session.result.corner_uvs);
    }
    OK
}

/// Copies up to `capacity` bytes of the UTF-8 error message and returns its full length.
#[no_mangle]
pub unsafe extern "C" fn meshLabFoilMessage(handle: *const c_void, buffer: *mut u8, capacity: u32) -> u32 {
    if handle.is_null() {
        return 0;
    }
    // SAFETY: see `meshLabFoilCopy`.
    let session = unsafe { &*(handle as *const Session) };
    let bytes = session.message.as_bytes();
    if !buffer.is_null() {
        let count = bytes.len().min(capacity as usize);
        // SAFETY: the caller's buffer holds `capacity` bytes.
        unsafe { slice::from_raw_parts_mut(buffer, count).copy_from_slice(&bytes[..count]) };
    }
    bytes.len().min(u32::MAX as usize) as u32
}

#[no_mangle]
pub unsafe extern "C" fn meshLabFoilDestroy(handle: *mut c_void) {
    if !handle.is_null() {
        // SAFETY: the handle came from `Box::into_raw` in `meshLabFoilUnwrap`.
        drop(unsafe { Box::from_raw(handle as *mut Session) });
    }
}

#[cfg(test)]
mod tests;
