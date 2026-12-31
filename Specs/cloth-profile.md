# Cloth Profile

| Field | Value |
|---|---|
| Version | 0.3.0 |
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
