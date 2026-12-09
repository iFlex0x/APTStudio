# Model export Core API

`AptStudio.Core.Export.GlbExporter` writes glTF 2.0 binary models. The caller
resolves sources with the existing Core readers and passes the resulting parts,
materials and optional skeleton. The writer does not decode textures or choose
game assets itself.

## Types

```csharp
public enum ModelExportMode
{
    GeometryOnly,
    Textured,
    Rigged,
    RiggedTextured,
}

public sealed record GlbMaterial(
    string Name,
    byte[]? BaseColorPng = null,
    Vector4? BaseColorFactor = null,
    bool Transparent = false,
    bool DoubleSided = true,
    bool IsResolved = true,
    byte[]? NormalPng = null,
    byte[]? MetallicRoughnessPng = null,
    byte[]? OcclusionPng = null,
    byte[]? EmissivePng = null,
    float MetallicFactor = 0f,
    float RoughnessFactor = 1f,
    float NormalScale = 1f,
    float OcclusionStrength = 1f,
    Vector3? EmissiveFactor = null,
    string? AlphaMode = null,
    float? AlphaCutoff = null,
    bool Omit = false);

public sealed record GlbPart(
    string Name,
    MeshSurface Surface,
    IReadOnlyList<GlbMaterial> Materials,
    SkinWeightBuffer? Weights = null,
    IReadOnlyList<Vector4>? VertexColors = null,
    IReadOnlySet<int>? OmittedDraws = null);

public sealed record GlbSkeleton(
    string Name,
    IReadOnlyList<SkeletonBone> Bones,
    IReadOnlyList<Matrix4x4> BindInverses,
    IReadOnlyList<int> SlotToBone);

public sealed record ModelExportProgress(string Phase, int Completed, int Total);

public sealed record ModelExportPolicy(
    bool IncludeAuxiliary = false,
    bool ExportTextures = false);

public sealed record GlbExportResult(
    ModelExportMode Mode,
    int Parts,
    int Draws,
    int Vertices,
    int Triangles,
    int Materials,
    int Textures,
    int Joints,
    long Bytes,
    bool IsComplete,
    IReadOnlyList<string> Diagnostics);

public static GlbExportResult GlbExporter.Write(
    IReadOnlyList<GlbPart> parts,
    GlbSkeleton? skeleton,
    ModelExportMode mode,
    OutputDestination destination,
    IProgress<ModelExportProgress>? progress = null,
    CancellationToken cancellationToken = default,
    Func<IDisposable?>? beforeMove = null);
```

## Mode semantics

| Mode | Geometry and normals | UVs and materials | Skin and joints | Required dependency |
|---|---|---|---|---|
| `GeometryOnly` | yes | no | no | none beyond geometry |
| `Textured` | yes | yes | no | resolved materials/textures for complete output |
| `Rigged` | yes | no | yes | authoritative skeleton and weights |
| `RiggedTextured` | yes | yes | yes | authoritative skeleton, weights and resolved materials |

`GeometryOnly` and `Textured` ignore any supplied weights or skeleton. `Rigged`
and `RiggedTextured` throw `InvalidDataException` when the skeleton is null or a
part has no weights. They never replace a failed rig with a static export.
`GlbMaterial.IsResolved = false` writes a neutral fallback and marks the result
incomplete.

`GlbPart.VertexColors` is written as the custom `_APT_VERTEX_COLOR` attribute
when any stored byte is not the all-`FF` sentinel. It is preserved for external
inspection but never used as automatic base color. The exporter also generates
`TANGENT` from positions, normals and UVs in textured modes; the packed fourth
tangent byte is not used for handedness.

`GlbMaterial` carries standard normal, metallic-roughness, occlusion and
emissive inputs. `Omit = true` suppresses that draw without writing a primitive;
`GlbPart.OmittedDraws` provides the same draw-level suppression without requiring
materials. `ModelAssetExporter` applies the auxiliary classification per draw in
all four modes, so a mixed part keeps its ordinary draws. `--include-auxiliary`
keeps the classified overlays for complete source geometry. A transparent
overlay keeps its primitive and weights but uses a factor alpha and no
base-color PNG when the stored slot 0 is the neutral white bitmap. Material
names are descriptive; the writer deduplicates materials by their complete
exported content, not by name. `ModelAssetExporter` derives slot-13 normals and
metallic-roughness maps using the LinteX reference channel split, supported by
decoded samples. Slot 3 is used as a direct normal map when present. The
[format notes](formats.md#material-bindings) describe the normal-Y assumption,
the invisible ordinary eye cover and the measured cloth-fringe limitation.

A `GlbSkeleton` uses skeleton bone order as the glTF joint order. `BindInverses`
is indexed by the same order and `SlotToBone` maps a skin palette slot to a
skeleton bone index. The writer emits joint-local bind matrices and inverse bind
matrices, normalizes weights, combines duplicate palette slots, and writes up to
eight influences as `JOINTS_0/WEIGHTS_0` plus `JOINTS_1/WEIGHTS_1`.

## Progress and cancellation

`progress` receives `"parts"` with one completed part at a time and then
`"writing"` before the GLB is built and committed. It is called synchronously on
the calling thread; the API is not asynchronous. `cancellationToken` is checked
before each part and inside the atomic publication path. Cancellation before the
final commit leaves the destination unchanged; cancellation after the final
commit cannot undo an already published file.
`beforeMove` can grant a caller-owned commit permit just before each rename.
The protected write releases the permit after the move attempt. The GLB and
each associated texture, including `textures.txt`, use the same protocol. If
cancellation or a refused publication authority occurs after the GLB or some
sidecars have committed, the result keeps the committed file, reports the number
of published sidecars and marks the export incomplete; it does not claim the GLB
was unwritten. A refused sidecar permit stops further sidecar attempts even when
the linked cancellation token has not been signaled.

## Errors and completeness

- `InvalidDataException`: malformed geometry, a missing rig dependency for a
  rigged mode, or a mode/part mismatch. No destination is published.
- `AtomicFileCollisionException`: destination exists without overwrite.
- `IOException` / `UnauthorizedAccessException`: source read or output failure.
  Existing destinations are preserved by the atomic writer.
- `GlbExportResult.Diagnostics`: exporter-level skips and unresolved materials.
- `GlbExportResult.IsComplete`: false when a part is skipped or a material is
  unresolved. The caller should also treat source catalog, occurrence and
  texture-resolution diagnostics as incomplete and report them alongside the
  result. A partial export must not be presented as a complete character.

`OutputDestination` must be created through `OutputDestination.Create`, which
rejects destinations inside the game folder and verifies the destination path
again at commit.

## Catalog integration

Desktop and CLI call `ModelAssetExporter.Write` for one model at a time. Pass
the selected catalog row for one exact occurrence, or all rows for the same
class and name hash for an unqualified lookup. The exporter accepts the client's
existing mesh, material, skin link and skeleton indexes. The result carries
source diagnostics and completeness alongside the GLB counts; a missing `File`
means no GLB was written.

1. Resolve the exact mesh or skin occurrence with the existing catalog and
   occurrence readers.
2. Resolve draw materials with `ModelDependencyResolver`. For a standalone
   multi-draw mesh, use a unique authoritative skin-part packet sequence before
   accepting a material order. Check the material bindings in every logical
   skin occurrence, including aliases that share a physical skin body.
3. Resolve every populated slot with `ModelDependencyResolver.Resolve(...,
   includeAllSlots: true)`. Build slot-0 base color at mip 0; derive normal and
   metallic-roughness from slot 13 and use slot 3 as a direct normal when
   present. Bind slot 15 emissive, slot 38 occlusion and slot 7/41 opacity only
   from their established semantics. Preserve `MeshSurface.Colors` as
   `_APT_VERTEX_COLOR`, not base color.
4. For a skin, classify each draw by its selected slot-0 neutral bitmap and its
   `+28..31` control-mask attribute. The draw is omitted from the visible model
   only when both match; ordinary draws in the same part remain. The measured
   `CODE_EMISSIVE_RANDOM_BLEND_EROSION` effect geometry is also omitted from the
   visible model by its established code. Arbitrary vertex colors and the
   all-`FF` sentinel are not filtered, and standalone mesh exports do not apply
   this filter. `ModelExportPolicy.IncludeAuxiliary` switches to the complete
   source geometry, including geometry-only mode, and every omission is
   reported. On a control-mask surface, a `CODE_DIFFUSE` material with a
   non-opaque base texture is treated as a measured eyebrow/eyelash alpha
   material and exported with `BLEND`. A sibling lash card without the mask is
   included when it shares the same slot-0 base-color body; other diffuse
   materials stay opaque. A `CODE_CORNEA` draw, or the measured neutral-white
   `CODE_DIFFUSE` eye cover beside a `CODE_EYE` draw, stays in the ordinary
   export with alpha 0 and no surface maps so the iris and sclera remain
   visible. `--include-auxiliary` retains the documented faint cornea
   approximation and its maps for complete inspection. The GLB already embeds
   its supported material textures. If `ExportTextures`
   is set, **Save separate material texture files** additionally writes the
   full-resolution slot textures for exported draws and `textures.txt` into the
   sibling `_textures` folder after the GLB commits; filenames include a physical
   body tag, identical PNG output is written once, and ambiguous, missing and
   unsupported slots are reported.
5. For rigged modes, resolve the skeleton with `SkeletonBodyResolver`, build the
   deformer with `SkinDeformer.Create`, and pass `BindInverses`, `SlotToBone`
   and each part's `SkinWeightBuffer`. A standalone mesh is rigged only when a
   unique skin-part binding supplies both the skeleton and the weights. The
   selected body must belong to the accepted physical occurrence set, and
   skin-link discovery must be complete. Compare skeleton roots and weight
   buffers; conflicting bindings are ambiguous.
6. Call `GlbExporter.Write` once per requested model and surface
   `Diagnostics`, `IsComplete` and the report counts to the Desktop export UI.
