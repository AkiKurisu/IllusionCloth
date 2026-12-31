# Cloth Profile

| Field | Value |
|---|---|
| Version | 0.4.0 |
| Status | Living |
| Date | 2026-12-31 |

A profile describes one source surface independently of the wearer. A host selects the garment, state and surface. The package checks that the selected surface can consume the profile before fitting it.

## Surface identity

- A profile covers every original vertex, including separate indices at seams. Its vertex count and ordered triangle fingerprint must match the source mesh. Equal names, vertex counts or bounds alone are insufficient.
- The fingerprint is SHA-256 of the flattened triangle indices in drawing order, each encoded as a little-endian signed 32-bit integer. Vertex positions, poses and materials are excluded. This checks index layout, not garment identity or geometric equivalence.
- Reject an incompatible layout before proxy generation. Never resize a map, silently transfer it to another layout or infer that two surfaces are interchangeable from their shape.

## Authored data

All numeric values are finite. Material responses are relative to the solver's 60 Hz reference interval. They describe correction strength, not a number of iterations.

| Scope | Quantity | Meaning |
|---|---|---|
| Surface | Stretch response | Greater than zero and at most one. Applies to structural links. |
| Surface | Bend response | Zero to one. Sets how strongly the cloth returns to its fitted folds across shared edges. Higher values hold pleats more firmly and make the cloth swing less. Zero disables the response. |
| Source vertex | Freedom | Zero to one. Zero follows skinning. Positive values allow simulation and set the display blend. |
| Source vertex | Friction | Nonnegative tangential contact coefficient. |
| Source vertex | Decay | Nonnegative velocity decay rate in inverse seconds. |
| Source vertex | Contact gap | Distance in metres, nonnegative and strictly below the contact query radius. Applies to the particle and the reconstructed surface. |

A profile is an immutable snapshot. A fitted instance retains its own data. Changing authoring inputs or resetting one wearer must not alter another wearer. A fit needs movable particles after reduction. Attached garments retain their pinned boundary. Unattached surfaces can fall freely.

## Instance boundary

- Sample particle friction, decay and gap at the surviving source vertex. Preserve the individual display freedom and gap for every original vertex, including vertices removed from the proxy. Seam welding retains the more restrictive freedom.
- Refit with the wearer's neutral skinned positions and body surface. The profile contains no rest positions, fitted lengths, body indices, actor identity, solver buffers, velocities, time, gravity or performance budget.
- Reusing the profile on a differently sized wearer preserves the authored channels but recomputes the proxy geometry and rest lengths. A pose reset retains the fitted graph.

## Weight painter

- The package offers a run-time painter that edits a copy of a profile. It never changes the source mesh, the original profile or a running fit by itself. The host supplies the garment, applies previews and decides where a saved profile goes.
- Paint freedom, friction, decay and contact gap separately, with an adjustable radius, strength and target value. Stretch and bend apply to the whole surface. Show the source mesh in a still pose, coloured by the current channel, with the value under the pointer. The view can orbit, pan, zoom and reset, and the brush can pick up a value from the surface.
- A brush spreads along the connected surface from the picked point, so it does not reach the back of a fold. Matching copies at a seam change together. Leaving the canvas interrupts the stroke, and returning does not fill the gap.
- One continuous stroke is one undo step. Undo, redo and restoring the opening profile are available until the painter closes.
- A preview reaches only the edited garment. Turning it off compares against the opening profile. Cancelling, or losing the garment, restores that profile. Replacing a stored profile needs confirmation, and a failed save keeps the edits.
- The painting model and canvas have no dependency outside the engine. The window needs the optional Ceres framework and is absent without it. Installing the package without Ceres must not produce errors or warnings.
