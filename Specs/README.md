# IllusionCloth Specifications

| Field | Value |
|---|---|
| Version | 0.9.0 |
| Status | Living |
| Date | 2026-12-31 |

XPBD is the selected solver for garment motion. The standalone verification project and the runtime package have different responsibilities.

| Specification | Owns |
|---|---|
| [XPBD verification](xpbd-verification.md) | Motion baseline, CPU and GPU replay, controlled comparisons, numerical and visual acceptance. |
| [Cloth profile](cloth-profile.md) | Source surface compatibility, authored material channels, the weight painter and the boundary between a profile and a fitted instance. |
| [Runtime cloth simulation](cloth-simulation.md) | Live XPBD fitting, collision inputs, rendering, timing, the standalone URP playground and standard fixtures. |

## Conventions

- Use one English file per topic, named in kebab case.
- Specify ownership, externally observable behavior and verification criteria. Keep example commands in tool guides, measured results in research and tuned settings in the corresponding baseline.
