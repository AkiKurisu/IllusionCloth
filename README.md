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
- **Keeps pleats.** Folds spring back to their creases after a swing.
- **Pins at run time.** Pull a fold into place and leave it there while the character keeps moving.
- **Paints weights live.** Brush how freely each part moves and see the result on the running cloth.

![Pinning a fold and painting weights in the playground](Documentations/images/playground.webp)

# Requirements

- Unity 6000.7
- Direct3D 12 or Vulkan with compute shaders
- [Ceres](https://github.com/AkiKurisu/Ceres) 1.3.0 or later for the weight painting window (optional)

# Install

Open **Window → Package Manager**, choose **Install package from git URL** and enter:

```
https://github.com/AkiKurisu/IllusionCloth.git?path=/Packages/com.kurisu.illusion-cloth
```

See the [integration guide](Documentations/integration.md) to add cloth to your own character, pin it or open the painter in your project.

# Try the playground

1. Open this repository in Unity.
2. Choose **Tools → Illusion Cloth → Open Interactive Playground** and enter Play Mode.
3. Pick a motion for the character, or switch to another scene.
4. Drag the skirt to pull it. Hold **Shift** as you let go to pin it.
5. Choose **Paint weights** and brush on the garment while it moves.

# Limitations

Deep bends and overlapping body parts can still leave some intersections.

# Credits

The garment in the banner and the comparison is from **Freelancer604**. Those assets are not included in this repository.

The playground character and its motions are from the [Universal Animation Library](https://quaternius.itch.io/universal-animation-library) by **Quaternius** (CC0).

# License

[Apache License 2.0](LICENSE)
