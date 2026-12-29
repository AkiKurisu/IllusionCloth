# XPBD Verification

| Field | Value |
|---|---|
| Version | 1.0.1 |
| Status | Living |
| Date | 2026-12-27 |

XPBD is the selected method for garment motion. This contract covers the independent CPU reference and the standalone replay of the package GPU solver on a fitted garment. Replay measures numerical agreement, not live integration, automatic garment fitting or player performance.

## What counts as a match

| Question | Reference | Evidence |
|---|---|---|
| Does the garment keep moving when support recedes? | The accepted single-iteration XPBD material and the visual reference from the same take | Synchronized motion at normal speed and slow playback, relative lift, separation, return and settling |
| Does the compute port preserve the solve? | Independent CPU XPBD with the calibrated multi-iteration material | Same inputs, matching step counts, per-sample particle and garment positions, pin drift and repeatability |
| What fails during contact? | The measured boundary geometry | Independent intersections, penetration depth, strain, folds and seam motion, reported separately for moving and held poses |

A single-iteration match cannot verify multiplier accumulation. A lower intersection count is neither a requirement for numerical parity nor evidence of better motion. A replay that reproduces a collision error does not validate that contact.

## Inputs and state

- Use one fitted graph, material maps, rest geometry, collision topology and initial zero-velocity drape. Declare the fitting source, units, time scale, gravity, pre-roll and boundary sequence. Initial fitting may come from a host. Subsequent inputs are kinematic boundaries, not a sequence of reference solutions.
- Keep each solver's evolving state independent. Never prescribe motion from named joints, garment-specific offsets or animation cues. Shared contact or reconstruction is a controlled comparison, not an independent rollout.
- Preserve projection order, freedom weights, attachment bounds, damping and self-separation. Calibrate compliance once at the reference interval. Accumulate each constraint's multiplier within a substep and reset it at the next substep. An optional material cap limits response before calibration without regrouping constraints or modifying rest lengths.
- Use relative tangential motion at moving contacts. Carry corrected particle positions and contact-aware velocities into the next prediction. Reconstruct the visible mesh separately. A display-only correction must not steer particles.
- The compute device owns prediction, projection, separation, moving-surface contact, velocity and reconstruction. The host may prepare static topology and supply the sampled motion and schedule. Concurrent projections must have disjoint writes and preserve the order of dependent operations. Readback is for measurement only.

## Reproducible comparison

- Exercise a generated cloth panel with a withdrawing support. Check the turning point, motion after separation, return and settling. Include a coupled multi-iteration case. For a PBD control, hold graph, motion, material calibration, contact policy and schedule constant.
- Replay both implementations on the same boundary stream. Include the initial sample and distinguish pre-roll, motion and hold. Compare the underlying particles and reconstructed vertices before quantization. When comparing different topologies, use shared source identities or report final-surface observations only.
- Reject a changed input, missing step, non-finite position, unexpected reset or solver substitution. Repeat from a fresh state. Report position and step differences, worst sample and vertex, and fixed-point drift. Exact byte equality is specific to the tested configuration, not a guarantee across runtimes or hardware.
- Treat a new material, projection order, precision, schedule or contact policy as a separate run. Declare the calibration motion and apply the same settings to held-out motions. Record substeps and iterations separately. Keep the locked run reproducible and never replace its inputs with another take.

## Motion and contact evidence

- Compare continuous movement and held poses on one clock. Fix the measurement points from the rest shape. Measure motion relative to the same reference frame and track the supporting surface independently of solver output. Use non-intersecting intervals to judge separation by unsigned distance.
- Provide synchronized recordings, frame controls and measurements. Keep measured meshes distinct from render shading and from solver proxies. A held pose alone cannot establish motion quality.
- Inspect the final surface after skin blending. Separate active, mixed and fully pinned faces, including excluded body regions as separate diagnostics. Count intersecting samples separately from triangle pairs. Report vertex depths, sampled edge and face depths, and the sign convention for open or seam-split surfaces. Interior samples are lower bounds, not a proof that the surface is clear.
- Distinguish the solver's collision subset from the full body, render seam separation from source correction, and residual motion from instantaneous acceleration. Never infer visible clipping solely from geometric counts or throughput from synchronous verification.
