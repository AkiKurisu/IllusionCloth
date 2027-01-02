# Add Illusion Cloth to a character

1. Create a `ClothProfile` with one sample per source vertex. Reuse it across wearers with the same vertex and triangle order.
2. Fit the neutral world-space mesh in metres with `XpbdFitter.Fit`. Supply the body triangles and any explicit joins between panels.
3. Create `XpbdPlayback` with the solver shader. Call `Reset(skin, body)` at startup and after discontinuous motion. Call `Advance` once per frame with the current positions and elapsed game time.
4. Publish with `XpbdPublisher` after skinning and before rendering. Use a raw 40-byte position, normal and tangent stream and the inverse of the unscaled root pose. Dispose the publisher and playback on detach.

Use `XpbdSchedule.Realtime` for animated characters. For asynchronous fitting, `XpbdFitCache.Prepare` returns a disposable request. Create a separate playback per wearer from the completed fit.

`XpbdSchedule.SmallSteps` is the slower schedule of the verification fixtures. The constructor that accepts iterations and a response limit runs the two-substep reference schedule.

Open **Window → Analysis → Illusion Cloth Timings** in Play Mode. The frame totals combine measured passes without adding nested work twice. Expand a garment to inspect its fit, simulation load and GPU buffers. Instance times cover simulation and reconstruction, not skinning or shared publication. **Ready** includes queue and activation time. **Reset** clears the timing history without restarting the cloth.

## Example

Positions are in world space, in metres. The garment and body meshes need **Read/Write** enabled.

Fit the garment once, in a neutral pose:

```csharp
// One sample per source vertex. Freedom 0 follows the skin, 1 is fully simulated.
var profile = new ClothProfile(mesh, samples);
var pattern = XpbdFitter.Fit(mesh, wornPositions, profile, bodyTriangles, targetNodes: 350, spacing: .025f);

playback = new XpbdPlayback(solverShader, pattern, bodyPositions, Physics.gravity, XpbdSchedule.Realtime);
publisher = new XpbdPublisher(publishShader, mesh, playback.World, pattern.Particles.Length);

garment.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
playback.Reset(garmentPositions, bodyPositions);
```

Advance it once per frame, with the current skinned positions:

```csharp
playback.Advance(garmentPositions, bodyPositions, Time.deltaTime);
```

Hold the cloth at run time by naming a garment vertex and a world-space target. Pass the whole list again whenever a target moves:

```csharp
pins.Add(new ClothPin(vertex, target));
playback.SetPins(pins.ToArray());
```

Blow on it with a world-space push in m/s², a gust amount and a crosswise flutter. Pass `default` for still air:

```csharp
playback.SetWind(new ClothWind(Vector3.right * 2f, gust: .5f, flutter: .6f));
```

Publish before rendering, from `RenderPipelineManager.beginContextRendering`:

```csharp
var root = garment.rootBone;
publisher.Publish(context, garment, Matrix4x4.TRS(root.position, root.rotation, Vector3.one).inverse);
```

Call `Reset` again after a teleport or a jump in the animation. Dispose the publisher and the playback when the garment is removed.

## Paint weights at run time

The painter window needs [Ceres](https://github.com/AkiKurisu/Ceres) 1.3.0 or later. Without it the `Illusion.Cloth.Painter` assembly is left out and the rest of the package works as usual.

1. Implement `IClothPaintTarget` for your garment. `Preview` fits and applies a profile to the running cloth, and `Save` also stores it.
2. Open the window with the `ClothPainter` asset from the package's `Runtime/Painter/Assets` folder and a `PanelSettings` asset of your own.
3. Call `Update` every frame, and dispose the painter once `Active` turns false.

```csharp
painter = new ClothPainter(painterResources, panelSettings, target);
```

To show the painter inside a window of your own, pass a container element instead of the panel settings. Your window then supplies the title and a way back, and `Update` takes the scale of your panel.

```csharp
painter = new ClothPainter(painterResources, container, target);
```

Skip your own mouse and keyboard input while `BlocksPointer` or `BlocksKeyboard` returns true. `PlaygroundPaintTarget` in this repository is a small complete example.

To build a different window, use `ClothPaintDocument` for brushes and undo and `ClothPaintViewport` for drawing and picking. Neither needs Ceres.

## Shaders

The solver and publish shaders are `ClothXpbd.compute` and `XpbdPublish.compute` in the package's `Shaders/Xpbd` folder.
