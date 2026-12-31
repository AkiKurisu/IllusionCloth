<div align="center">

<img src="Documentations/images/banner.png" alt="Illusion Cloth">

Real-time GPU cloth simulation for animated characters in Unity.

</div>

Illusion Cloth simulates skirts and other garments with extended position-based dynamics (XPBD). It solves the cloth against the moving body on the GPU and writes the result back to the original skinned mesh.

![The same motion with Illusion Cloth off and on](Documentations/images/comparison.webp)

*The same animation with Illusion Cloth off (left) and on (right).*

# Highlights

- **Collides with the body itself.** The cloth rests on the animated body mesh, so a raised leg lifts the skirt. You don't place capsules by hand.
- **Fits each wearer.** One authored profile works on characters of different sizes.
- **Keeps your mesh and materials.** Shadows and ray tracing see the same simulated surface.
- **Handles layered garments.** Panels, ribbons and trims can move together, while slits stay open.

# Requirements

- Unity 6000.7
- Direct3D 12 or Vulkan with compute shaders

# Install

Open **Window → Package Manager**, choose **Install package from git URL** and enter:

```
https://github.com/AkiKurisu/IllusionCloth.git?path=/Packages/com.kurisu.illusion-cloth
```

See the [integration guide](Documentations/integration.md) to add cloth to your own character.

# Try the playground

1. Open this repository in Unity.
2. Choose **Tools → Illusion Cloth → Open Interactive Playground** and enter Play Mode.
3. Press **1–6** to switch scenes, and drag the fabric with the left mouse button.

# Limitations

Deep bends and overlapping body parts can still leave some intersections.

# Credits

The garment shown in the images is from **Freelancer604**. The assets in the images are not included in this repository.

# License

[Apache License 2.0](LICENSE)
