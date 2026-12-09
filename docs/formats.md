# Parsed formats

These notes describe the layouts implemented by APTStudio and the limits of the
current parsers. They are not a complete format specification.

All multi-byte values are little-endian. `u8`, `u16`, `u32`, `u64` and `f32`
have their usual sizes. `align8(x)` means `(x + 7) & ~7`. Sizes and offsets in
object headers are byte counts unless marked as 32-byte sectors. Offsets in a
layout table are relative to the structure named by that table. A field
described as "not interpreted" is skipped or preserved, not assumed to be
padding.

## Shared object header

Resource bodies begin with a common 0x33-byte prefix. The name and link
identifiers are shared, but the remaining fields have per-type meanings.

| Offset | Type | Meaning |
|---:|---|---|
| 0x00 | u64 | object class hash |
| 0x08 | u64 | object name hash |
| 0x10 | u64 | link hash |
| 0x18 | u64 | not interpreted by the current parsers |
| 0x20 | u32 | body size; exact meaning depends on the object type |
| 0x24 | u32 | link size, info size or extra size depending on the object type |
| 0x28 | u32 | unpacked body size or stored body size depending on the object type |
| 0x2C | u32 | stored or compressed size depending on the object type |
| 0x30 | u16 | version, padding size or extra size depending on the object type |
| 0x32 | u8 | storage: `0` raw, `2` LZ4 |

LZ4 objects use an 8-byte frame prefix: `u32` unpacked size followed by `u32`
stored size. Both values must match the object header, and the LZ4 block starts
at payload offset + 8. Readers check the decoded byte count and apply the
block-format bound `unpacked <= 255 * (stored - 8) + 64` before allocating the
output buffer.

## Resource limits

Declared uncompressed bodies are capped at 256 MiB for textures and meshes, and
32 MiB for animations and skins. Animation link blocks are capped at 12 KiB.
Material bodies use `int.MaxValue` and the LZ4 bounds. LZ4 bodies additionally
require `unpacked + stored - 8 <= 512 MiB` because the stored block and decoded
body are held together. These are policy limits, not format maxima.

`IO/BodyRead.cs` is the shared physical-read protocol. For a seekable stream it
requires a non-negative offset and count, `offset <= stream.Length` and
`count <= stream.Length - offset` before allocating. A short read is reported if
the stream shrinks between validation and the read.

## DPC archive

A DPC file starts with a 64-byte ASCII banner. Trailing NUL bytes are trimmed,
and the banner must start with `v2.128.58.19 ` (the supported version plus a
space). The version string is checked as a prefix, so `v2.128.58.190` is
rejected.

The fixed header begins at 0x100.

| Offset | Type | Field |
|---:|---|---|
| 0x100 | u8 | kind: `0` RTC, `1` Normal, `2` Common |
| 0x101 | u32 | `OnePle`; read and exposed, not used for layout |
| 0x105 | u32 | block-description offset in 32-byte sectors |
| 0x109 | u32 | resource-block size in 32-byte sectors |
| 0x10D | u32 | resource-block offset in 32-byte sectors |
| 0x111 | u32 | common-map size in 32-byte sectors |
| 0x115 | u32 | common-map offset in 32-byte sectors |

A file owns its bodies when it is a Common archive or when both the resource
block offset and size are nonzero. Otherwise the file is treated as an
external-body map and its rows are not extent-checked against the map file.

### Normal and RTC maps

The block table is at `blockDescriptionOffset * 32`:

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u32 | block count, 1 to 1024 |
| +0x04 | 32 bytes each | block records |

Each block record stores the resource-map offset as a `u32` sector count at
record offset +24. A zero map offset is rejected. The resource map at
`mapOffset * 32` has:

| Offset | Type | Field |
|---:|---|---|
| +0x0000 | u32 | data-description count, at most 52 |
| +0x0004 | 36 bytes | remaining prefix; not interpreted |
| +0x0028 | 52 x 28 bytes | data-description slots; not interpreted |
| +0x05D8 | u32 | normal-row count, at most 200,000 |
| +0x05DC | 44 bytes each | normal rows |

The map prefix is 40 bytes (`0x28`). The data-description slots start at
`0x0028`; `0x05D8` is `40 + 52 * 28`. After the normal rows there are eight
bytes, then the `resources2` tail:

| Layout | Field |
|---|---|
| u32 `firstCount`, `firstCount * 16` bytes | first tail entries; skipped |
| u32 `secondCount`, `secondCount * 4` bytes | second tail entries; skipped |
| u32 `recordCount`, at most 200,000 | secondary-row count |
| `recordCount * 45` bytes | secondary rows; the first 44 bytes are parsed |

### Normal row (44 bytes)

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | name hash |
| +0x08 | u64 | class hash |
| +0x10 | u64 | link hash |
| +0x18 | u32 | body offset in 32-byte sectors |
| +0x1C | u32 | row body size in bytes (`CompressedSize` in the API) |
| +0x20 | u32 | flags; not interpreted |
| +0x24 | u32 | decompressed size; not used by the archive reader |
| +0x28 | u16 | `U2`; not interpreted |
| +0x2A | u16 | `U3`; not interpreted |

The body offset is `Offset * 32`. `CompressedSize` is the complete row extent in
bytes, including the object header. Object decoders use their own stored and
body sizes.

### Common map

A Common archive uses `mapOffset * 32` and `mapSize * 32`:

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u32 | record count, at most 200,000 |
| +0x04 | 68 bytes each | common records |

The reader requires `4 + count * 68 <= mapSize * 32`.

### Common row (68 bytes)

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | name hash |
| +0x08 | 8 bytes | not interpreted |
| +0x10 | u64 | class hash |
| +0x18 | u64 | link hash |
| +0x20 | u32 | body offset in 32-byte sectors |
| +0x24 | u32 | row body size in bytes |
| +0x28 | u32 | flags |
| +0x2C | u32 | decompressed size |
| +0x30 | u16 | `U2` |
| +0x32 | u16 | `U3` |
| +0x34 | 16 bytes | not interpreted |

### DPC limitations

- Only version `v2.128.58.19` is accepted.
- Blocks can reference the same resource-map offset. The reader parses each
  unique map once and shares its rows.
- Aggregate rows from unique maps are bounded by
  `fileLength / 44 + fileLength / 45`, the number of primary plus secondary rows
  whose tables could fit in the file. The per-block limit of 200,000 rows and
  the 1,024-block limit also apply.
- The parser does not verify that the resource-block offset and size describe
  the actual row bodies; they only decide whether the file owns bodies.
- `DpcArchive.Open` accepts a cancellation token. Readers check it at block and
  4,096-row boundaries and before materializing a row table.
- External rows are resolved through `COMMON.DPC`. A local archive with a zero
  resource-block offset or size is treated as external even if it contains a
  body.
- `U2` and `U3` are not interpreted. The first and second `resources2` tail
  tables are skipped; secondary rows are parsed and used by the scanners.

## Materials

The material header is 0x33 bytes.

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | class: `Material_Z` or `MaterialAnim_Z` |
| +0x08 | u64 | name hash |
| +0x10 | u64 | link hash |
| +0x18 | u64 | not interpreted |
| +0x20 | u32 | body size |
| +0x24 | u32 | info size |
| +0x28 | u32 | unpacked size |
| +0x2C | u32 | stored size |
| +0x30 | u16 | padding size |
| +0x32 | u8 | storage: `0` raw, `2` LZ4 |

The body relationship is:

    bodySize = infoSize + paddingSize + payloadSize
    payloadSize = storage == raw ? unpackedSize : storedSize
    payloadOffset = 0x33 + infoSize + paddingSize

A raw payload is the unpacked material body. An LZ4 payload is the 8-byte frame
prefix plus the LZ4 block, and the frame sizes must match
`unpackedSize`/`storedSize`.

If `infoSize >= 8`, the first eight bytes at 0x33 are the material signature.
The parser reads it but does not use it for validation. For smaller info sizes
the signature is reported as zero.

The parser prechecks the body at 0x36C. The smallest valid body is 0x36D for a
one-byte code:

| Offset | Type | Field |
|---:|---|---|
| +0x130 | u32 | version; only `5` is accepted |
| +0x18C | u32 | code length including the terminating NUL; 1 to 256 |
| +0x190 | bytes | length-delimited material code; final byte must be NUL |
| +0x190 + codeLength | u64 | slot bitmap mask |
| +0x198 + codeLength | u32 | reference count; read but not validated |
| +0x19C + codeLength | 58 x u64 | slot texture hashes |

The code field uses its explicit length, not a scan for the first NUL. Interior
NUL bytes and bytes above 0x7F are accepted. `MaterialData.Code` is the ASCII
projection; `MaterialData.CodeBytes` retains the exact bytes before the
terminator.

The slot table has 58 entries. A nonzero hash sets the corresponding bit in the
computed mask; the stored mask must contain every computed bit. Bits 58 to 63
and set bits whose slot hash is zero are retained in `Mask` but are not exposed
as slots. A nonzero hash whose bit is clear is rejected as internally
inconsistent. Slot names are in `MaterialSlotRoles`; parsing uses the slot
index.

`Material_Z` and `MaterialAnim_Z` share the header and body parser.
`MaterialData.IsAnimation` reports the animation class. Raw and LZ4 storage are
accepted; other values are rejected.

Known limitations:

- The meaning of the 0x18 header field and the reference count is not
  established.
- Slot hashes are opaque `u64` identifiers; they are not proved to be Asobo
  name hashes.
- Code bytes beyond observed ASCII forms and mask bits 58 to 63 have no
  established meaning; the parser preserves both.
- A name hash is not a unique physical identity. Several material bodies can
  share one name hash.
- The code table is required to start immediately after the code string.

## Bitmaps

The bitmap header is 0x78 bytes. The link header is 63 bytes for the supported
files, so the payload starts at `align8(0x33 + 63) = 0x78`. Bytes not listed are
not interpreted.

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | class `Bitmap_Z` |
| +0x08 | u64 | name hash |
| +0x10 | u64 | link hash |
| +0x24 | u32 | link size; must be 63 |
| +0x28 | u32 | body size; must be `storedSize + 4` |
| +0x2C | u32 | compressed size |
| +0x30 | u16 | version; only `6` is accepted |
| +0x32 | u8 | storage: `0` raw, `2` LZ4 |
| +0x3F | u8 | kind: `0` flat, `1` volume, `2` cube |
| +0x41 | 3 bytes | width, 24-bit little-endian |
| +0x45 | 3 bytes | height, 24-bit little-endian |
| +0x48 | u32 | not interpreted |
| +0x4C | u32 | surface count is `value >> 8` |
| +0x51 | u32 | stored size in the mip chain, excluding the four-byte trailer |
| +0x61 | u8 | mip count minus one; at most 32 mips |
| +0x64 | u16 | format key; only the low byte is used |
| +0x68 | 16 bytes | not interpreted by the header parser |

The width and height are read as a low byte plus a 16-bit high word, which is
equivalent to a 24-bit little-endian value at 0x41 and 0x45.

`bodySize` is `storedSize + 4` for both storage modes. For raw storage the
decoder reads only `storedSize` bytes. For LZ4 storage the compressed payload is
the 8-byte frame prefix plus the block, and `compressedSize` includes both. The
frame decompressed size is `bodySize`; the decoder uses the first `storedSize`
bytes of the result. The meaning of the extra four bytes is not established.

For known format families, the parser computes the mip chain from the format
unit size and requires `chain * surfaces == storedSize`. Linear families use
`width * height * unitBytes`; block families use
`ceil(width / 4) * ceil(height / 4) * unitBytes`, halving dimensions for each
mip with a minimum of one. Unknown families are not chain-checked. Flat and cube
kinds require a positive height and reject volume formats.

### Texture format keys

| Key | Family | Unit bytes | Preview |
|---:|---|---:|---|
| 0x06, 0x15 | linear4 | 4 | neutral white for the all-FF 0x06 payload; otherwise none |
| 0x0C | linear2 | 2 | R16 unsigned normalized; 8-bit preview, 16-bit sidecar |
| 0x11 | linear8 | 8 | none; channel encoding not established |
| 0x19 | linear16 | 16 | none; channel encoding not established |
| 0x13, 0x16 | volume | 0 | none; volume layout is not decoded |
| 0x1B | block8 | 8 | BC1 |
| 0x1D | block16 | 16 | BC3 |
| 0x1E | block8 | 8 | BC4 single channel, displayed as luminance |
| 0x20 | block16 | 16 | BC5 two channel, displayed as R/G |
| 0x21 | block16 | 16 | BC6H unsigned HDR, tone-mapped for display |
| 0x23 | block16 | 16 | BC7 |

The format key is the low byte of the `u16` at 0x64. BC1, BC3, BC4, BC5, BC6H,
BC7 and R16 are decoded. The decoder supports flat, single-surface textures up
to 8192 pixels per dimension. Cube, volume and multi-surface textures can be
listed but are not decoded.

BC4 and BC5 are treated as auxiliary data, not base color. BC6H stores linear
HDR values; the 8-bit preview applies Reinhard compression and a gamma 2.2
approximation. That conversion does not preserve the stored half-float values
or their range. Signedness has not been established, so the unsigned format is
assumed. R16 is unsigned normalized and displayed as a height-like scalar.

The 0x06 key is header-eligible for base color, but decoding succeeds only when
every byte of the selected mip's stored slice is `0xFF`; the decoder then
returns opaque white. A nonuniform 0x06 mip is a linear image whose channel
order is not established, so it stays unsupported. The 0x11, 0x15 and 0x19
keys have no established channel encoding.

## Meshes

The mesh header is 0x40 bytes. The link block starts at 0x33 and overlaps the
fixed header read; the payload starts at `align8(0x33 + extra + linkSize)`. The
version selects `extra`:

| Version | Extra bytes |
|---:|---:|
| 1, 3, 5, 7 | 0 |
| 9 | 4 |
| 11, 13, 15 | 8 |

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | class `Mesh_Z` |
| +0x08 | u64 | name hash |
| +0x10 | u64 | link hash |
| +0x24 | u32 | link size |
| +0x28 | u32 | body size (unpacked payload) |
| +0x2C | u32 | compressed size, including the 8-byte LZ4 frame |
| +0x30 | u16 | version |
| +0x32 | u8 | storage: `0` raw, `2` LZ4 |

The body size must be nonzero. Raw storage rejects a nonzero compressed size;
LZ4 requires a compressed size greater than 8. The row extent must end exactly
at `payloadOffset + (LZ4 ? compressedSize : bodySize)`, and the body name hash
must match the DPC row.

### Streamed payload

The payload starts with a stream count at +0x14. The first stream descriptor is
at +0x18; each descriptor is 20 bytes and is followed by its vertex data:

| Descriptor offset | Type | Field |
|---:|---|---|
| +0x00 | u32 | vertex count, at least 1 |
| +0x04 | u32 | vertex stride, 12 to 256; stream 0 must be 32 or 36 |
| +0x08 | u16 | flags |
| +0x0A | 2 bytes | not interpreted |
| +0x0C | u64 | stream hash |

After all streams there is a `u32` index-set count (1 to 8). Each index-set
descriptor is 16 bytes and is followed by its index data:

| Descriptor offset | Type | Field |
|---:|---|---|
| +0x00 | u32 | index count; nonzero and a multiple of 3 |
| +0x04 | u16 | flags |
| +0x06 | u16 | index format: `0` = u16, `8` = u32 |
| +0x08 | u64 | index-set hash |

After all index data there is a group table: `u32` zero header, `u32` group
count (1 to 64), then 40-byte group records:

| Record offset | Type | Field |
|---:|---|---|
| +0x00 | u32 | flags |
| +0x04 | u32 | not interpreted |
| +0x08 | u32 | vertex count |
| +0x0C | u32 | index offset; must equal the cumulative index count |
| +0x10 | u32 | face count; each face is one triangle |
| +0x14 | u32 | vertex offset; must equal the cumulative vertex count |
| +0x18 | u32 | not interpreted |
| +0x1C | u32 | not interpreted |
| +0x20 | f32 | not interpreted |
| +0x24 | f32 | not interpreted |

Positions are three `f32` values at vertex offset +0, +4 and +8. For stride 32
or 36, UVs are two half-precision floats at +20 and +22, and a signed byte
triple at +16, +17 and +18 is a shading-normal direction after dividing by 127.
Stored normals are normalized before lighting. The signed byte triple at
+12..14 is a possible tangent; it is not used as a second normal. No tangent
handedness or universal front-face convention has been established, so preview
uses two-sided fill and does not cull by winding.

An index set is associated with the stream of the same index.
`MeshData.ToSurface` concatenates every index set with that stream and requires
at least as many streams as index sets. `MeshData.ToGeometry` projects one
indexed submesh: it reads the first stream and first index set. If the mesh has
more than one index set, `ToGeometry` throws `NotSupportedException` because a
single `MeshGeometry` cannot represent the full projection.

For split skin binding, `ToSurface` checks the 12-byte fixup following the group
table for each draw: the first two `i32` fields must select the same-index
vertex and index set. The third field is not used. Only when all selectors
corroborate the draw ranges does the surface expose per-set vertex counts for
binding to skin weight blocks.

### Mesh link block

The material link block at 0x33 has a 16-byte prefix:

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | leading material or name hash |
| +0x08 | u32 | marker; must be 8 |
| +0x0C | u32 | counted name count, 2 to 64 including the leading name |

Names start at 0x43. The reader takes `count + 1` `u64` values: a leading hash,
`count - 1` material names, and a final hash that repeats the leading hash. If
the prefix, count or terminator does not match, the mesh remains usable without
material names.

### Compact fallback

The streamed variant is selected when the first-stream header is present: a
stream count of 1 to 8 at +0x14, a nonzero first vertex count at +0x18, a first
stride of 32 or 36 at +0x1C, and first-stream data that fits the payload. A
payload with that header is always parsed as streamed; a validation failure
inside it is reported and is not reinterpreted as compact.

If the header is absent, `MeshData` tries the compact layout whose vertex count
is at +0x00, positions start at +0x04 with a 12-byte stride, and an index
descriptor is found immediately before the final group table. If the compact
shape matches but its indices are invalid, that error is reported; otherwise a
payload that matches neither layout is retried as streamed so its validation
error is reported. The streamed layout is the primary path.

Preview renders are inspection views, not reproductions of the game shader.
Where the resolver establishes a material dependency, it samples slot 0. Other
layers are not sampled. Alpha in some slot-0 bodies is not applied because no
cutoff, blending or decal rule has been established; the preview forces opaque
RGB.

`CODE_CORNEA` is a transparent overlay, not an opaque white surface. Painting it
opaque covers the iris, so the preview omits the draw and reports it as
transparent. This is a per-material policy for one code, not a general
transparency model.

`CODE_EMISSIVE_RANDOM_BLEND_EROSION` uses a neutral-white slot 0 plus emissive
and custom masks with no base-color texture. The preview omits this code as an
effect draw. This is a code-level policy, not a character-specific exclusion.

A draw whose slot 0 is the all-FF neutral bitmap is reported as neutral white.
On a skin part, a control-mask value in the stride-32 `R8G8B8A8_UNORM`
attribute at `+28..31` is the auxiliary-overlay pattern: the material has no
base-color texture and the mesh overlaps the ordinary character. The preview
omits that draw and reports it as auxiliary. This is a structural heuristic,
not an exclusion of every neutral-white mesh and not proof of auxiliarity.
Arbitrary vertex colors and the all-FF sentinel are kept. Standalone meshes keep
every draw because the rule applies to composite skins.

The `+28..31` bytes are preserved as `_APT_VERTEX_COLOR` when auxiliary geometry
is exported. They are not used as automatic base color. Stride 36 uses `+28` for
a second UV pair and has no color field.

Geometry is drawn two-sided. Unposed mesh, thumbnail and bind-pose skin shading
uses stored +16..18 normals when every projected stream carries them and falls
back to face normals otherwise. The posed preview receives deformed positions
without transformed normals and uses face normals.

Model previews prefer the largest stored mip at or below 512 pixels. When the
chain has no such mip, the smallest decoded source that fits a 16 MiB RGBA
allocation is box-downscaled to 512. A source above that bound is reported as
policy-limited. The model preview keeps at most 32 MiB of decoded images per
composite and reports every texture it drops. A 16 MiB decoded-body budget
applies to LZ4 because that storage expands the whole chain; raw chains bypass
it because only the selected mip is read.

### glTF/GLB export

`exportmodel` writes binary glTF 2.0. One skin part becomes one glTF mesh, and
each `MeshDraw` becomes one primitive, so part boundaries and draw material
assignments survive export. The four modes are `geometry` (positions, normals
and indexed triangles), `textured` (adds UVs, materials, textures and tangents),
`rigged` (adds joints and weights) and `rigged-textured` (all attributes).

Positions and stored normals are exported in every mode; first UVs, tangents and
materials are exported only in textured modes. Normals are normalized. Tangents
are generated from positions, normals and UVs; the fourth packed tangent byte is
not used for handedness. Second UVs and morphs are not exported.

No axis or scale conversion is applied. The game geometry is Y-up, which is the
glTF convention. Stored units are preserved. Triangle winding is reversed from
`(a,b,c)` to `(a,c,b)` because game faces wind clockwise relative to the stored
normals. Preview and export therefore agree on visible front faces without
culling.

### Material bindings

Textured exports resolve every populated material slot, not only slot 0.

| glTF input | Source | Rule |
|---|---|---|
| base color | slot 0 `sDiffuse`, full-resolution PNG | base-color slot |
| normal | slot 3 `sNormal` when present, otherwise derived from slot 13 | BC5 Z is reconstructed |
| metallic-roughness | derived from slot 13 `sNormalRoughMetal` | R metal, G normal X, B roughness, A normal Y |
| occlusion | slot 38 `sOcclusion` when present | R channel |
| emissive | slot 15 `sEmissive` when unambiguous | named emissive slot |
| opacity | slot 7 `sOpacity`, slot 41 `sAlphaBlendMask`, or slot-0 alpha | explicit slot or known alpha family |

Slot 13 packs R = metalness, G = normal X, B = roughness and A = normal Y. The
normal map is reconstructed as `R=G`, `G=A`, `B=sqrt(1-X^2-Y^2)`, and the
metallic-roughness map as `G=B`, `B=R`. The normal Y direction follows the
reference layout and remains an assumption at renderer level. Textures are
embedded at full resolution and deduplicated by content. Materials whose code
is `CODE_SSS*`, `CODE_SKIN*`, `CODE_EYE` or `CODE_CORNEA` set
`metallicFactor = 0`; other materials use the stored metalness channel.
`doubleSided` remains true.

Known alpha families (`CODE_HAIR*`, `CODE_FOLIAGE*`, `CODE_SPEEDTREE*`,
`CODE_DIFFUSE_OPACITY_MASK`, `CODE_GLASS*`, `CODE_CORNEA`) use `alphaMode =
BLEND` with slot-0 alpha, or a slot 7/41 opacity map composited into the base
color. Eyebrow and eyelash materials use `CODE_DIFFUSE`, a control-mask
`+28..31` surface and a non-opaque base texture; these are exported with
`BLEND`. A lash card can share the same slot-0 base-color body as a
control-mask eyebrow or eyelash draw and is treated as the same alpha family.
Other diffuse materials stay opaque even when their BC3 alpha is nonzero,
because no general cutoff or blend rule is established.

Cloth-fringe draws use a `CODE_SSS` material whose slot-0 atlas alpha is the only
mask. A Blender control with that alpha connected and `BLEND` produces separate
strands, but the material code does not establish the behavior. The exporter
leaves this fringe opaque and reports the limitation.

Auxiliary effect overlays are omitted from the visible-model skin export. The
pattern is neutral-white slot 0 plus a control-mask `+28..31` attribute:
mid-gray RGB, two near-zero channels, a fixed 128 or near-white channel, or one
dominant near-white channel. Arbitrary per-vertex colors do not match, so an
ordinary neutral-white part with arbitrary color data stays in the visible
model. `CODE_EMISSIVE_RANDOM_BLEND_EROSION` is also omitted by code. Standalone
mesh exports do not apply this filter. Every omitted part is reported.

`--include-auxiliary` exports the complete source geometry, including those
parts with weights, textures and `_APT_VERTEX_COLOR`; it applies to
geometry-only and textured modes. An included effect overlay is not forced
invisible: it keeps its base color, emissive and auxiliary textures, and
normal/roughness maps where they resolve.

`--textures` writes a sibling `<model>_textures` folder with the associated slot
textures of exported draws, including slots with no standard glTF binding. Use
`--include-auxiliary` to collect the omitted overlays' slots. Files are named by
material hash, slot index, binding, texture hash and a short physical-body tag.
Repeated references with identical PNG output are written once; later manifest
rows reuse that file and say `shared decoded body`. Full mip-0 channel data is
written for every decoded format: BC1/BC3 keep all four channels, BC4 uses
8-bit grayscale PNG, R16 preserves 16-bit grayscale samples, and BC5 keeps R/G.
`textures.txt` records the slot, binding, hash, dimension, raw format key and
notes. Ambiguous, missing or unsupported bodies are listed explicitly. BC6H is
the only lossy sidecar conversion because only the tone-mapped 8-bit display form
is available; the manifest says the HDR values are not preserved.

The eye-cover draw is `CODE_CORNEA`, or a neutral-white `CODE_DIFFUSE` beside a
`CODE_EYE` draw. The ordinary export keeps the primitive and weights but
publishes `alphaMode = BLEND` with factor alpha 0 and no surface maps, so the
decoded iris and sclera remain visible. `--include-auxiliary` retains the faint
white approximation (0.1) with the associated maps for complete inspection.

`KHR_materials_transmission` was tested on the cornea. Blender imported
transmission weight 1 and IOR 1.376 with refraction enabled, but EEVEE rendered
it as dark glass unless the scene enabled raytracing; Cycles was clear. It is
not used for ordinary exports, which stay clear without renderer setup. This is
a visual approximation, not the game shader. Slot 22 `sWetnessAO` and slot 24
`sMetalRoughAO` lack established channel orders and remain sidecar inputs.
Ambiguous emissive or wetness matches are reported without forcing a binding.

Rigged export uses the skeleton bone order as the joint order. Joint nodes carry
the bind-local transform, the skin stores inverse bind matrices, and
`JOINTS_0/WEIGHTS_0` plus `JOINTS_1/WEIGHTS_1` preserve up to eight influences.
Duplicate palette slots are combined, weights are normalized, and a rigid
stride-12 vertex exports one influence at weight 1. Rigged export refuses a skin
without a confirmed skeleton; request a static mode to export its bind
pose.

## Skins

The skin header is 0x33 bytes.

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | class `Skin_Z` |
| +0x08 | u64 | name hash |
| +0x10 | u64 | link hash |
| +0x24 | u32 | link size |
| +0x28 | u32 | unpacked body size |
| +0x2C | u32 | stored size, including the 8-byte LZ4 frame |
| +0x30 | u16 | version: `3` or `11` |
| +0x32 | u8 | storage; only `2` (LZ4) is accepted |

The payload starts at `0x33 + linkSize + extra`, where `extra` is 3 for version
3 and 11 for version 11. The payload begins with `u32` unpacked size and `u32`
stored size, which must match the header; the LZ4 block follows. Readers bound
the header, link block, frame and complete payload by the DPC row's
`CompressedSize` and by the physical stream length.

The skin link block at 0x33 has:

| Offset | Type | Field |
|---:|---|---|
| +0x08 | u32 | kind; must be `6` |
| +0x0C | u32 | entry count, at most 4096 |
| +0x10 | `count * u64` | link entries |
| +0x10 + count * 8 | u64 | skeleton root; must be zero or the first link entry |

The link size must be between 0x18 and 0x1000 and must fit in the row.

The unpacked body begins with:

| Offset | Type | Field |
|---:|---|---|
| +0x00 | i32 | mesh count, 1 to 1000 |
| +0x04 | `meshCount * u64` | mesh links |
| +0x04 + meshCount * 8 | i32 | part count, 1 to 1000 and at most the mesh count |

Each part is found by scanning forward for the four-byte vertex flags
`02 01 20 00` at `block + 8`. The recognized block prefix is:

| Block offset | Type | Field |
|---:|---|---|
| +0x00 | i32 | vertex count, 1 to 500,000 |
| +0x04 | i32 | stride: `12`, `16` or `32` |
| +0x08 | 4 bytes | flags `02 01 20 00` (`0x00200102`) |
| +0x0C | u64 | stream hash |
| +0x14 | data | vertex data |

When the expected mesh vertex count is known, the first block with that count
wins. When it is unknown, the block must also have a valid packet table. The
part cursor advances past the vertex data.

Before the vertex block, the parser looks for a simple packet table ending at
`block - 4`. For `n` from 1 to 64 it tests a start at `block - 8 - n * 16`:

| Packet layout | Field |
|---|---|
| i32 at start | packet count; must equal `n` |
| `n * 16` bytes at start + 4 | simple packet records |
| i32 at record + 12 | must be zero for every record |
| u64 at start + 4 | first material signature |

The simple table occupies `4 + n * 16` bytes. The `u32` at `block - 4` is `1`
for the single-block layout. In split skin parts it is two or three, equal to
the number of consecutive weight blocks and indexed mesh streams. The packet
field at record `+8` selects the draw's buffer. The parser checks packet count
and selectors against the exact split mesh surface. The `u64` at record `+0` is
a material signature. If the signatures uniquely identify the mesh's declared
materials and cover those declarations, a material may occur in several split
draws. A failed packet check leaves the split part shaded.

A second layout has variable-size records:

| Variable packet | Field |
|---|---|
| +0x00 | u64 material signature |
| +0x08 | u32 draw-buffer selector |
| +0x0C | u32 morph count |
| +0x10 | morph records |

Each morph record is `u64` hash, `u32` unknown, `u32` unknown, `u32` name length
including the NUL, the name bytes, and a `u64` secondary hash. For a multi-draw
part whose simple table failed, the parser scans a 1 MiB window for a `u32`
equal to the draw count, walks the morph records, and accepts only when the walk
ends exactly at `block - 4`. On a split part the `+8` selector must equal that
draw's index set. Single-draw morph tables are left unparsed because they cannot
change draw order. The 1 MiB window is a policy bound, not a format maximum.

Split blocks must match the corresponding indexed stream vertex counts and
repeat the primary weight header's stride, flags and stream hash. Weight records
are concatenated in the same order as the projected vertices, skipping later
block headers. Parsing the next part resumes after the final block. Auxiliary
mesh streams and morph semantics are not established.

Vertex weights are read according to stride:

| Stride | Indices | Weights |
|---:|---|---|
| 12 | one `u32` at +0 | none |
| 16 | four `u16` at +0, +2, +4, +6 | four `u16` at +8, +10, +12, +14 |
| 32 | eight `u16` at +0 through +14 | eight `u16` at +16 through +30 |

The bone table is found by scanning backward from the body end for a count (1 to
4000) at `bodyLength - 4 - count * 12`. Each 12-byte record is `u64` name and
`i32` slot. Names must be nonzero and slots must be unique and in `0..4095`. The
scan stops at the first count that produces a valid table; a tail that resembles
a smaller table can be ambiguous.

Known limitations:

- Part, packet and bone discovery are pattern-based. A match does not establish
  a declared table schema.
- The stride-12 layout exposes one rigid bone index; the bytes at +4 through
  +11 are not interpreted.
- Variable-size packets are accepted only for multi-draw parts and only when
  the record walk ends exactly at the weight header. The morph record's unknown
  fields and secondary hash are not interpreted.
- `SkinHead` accepts versions 3 and 11 only, and only LZ4 storage.

## Skeletons

The skeleton header is 0x33 bytes.

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | class `Skel_Z` |
| +0x08 | u64 | name hash; must be nonzero |
| +0x10 | u64 | link hash |
| +0x24 | u32 | link size, at most 256 |
| +0x28 | u32 | unpacked body size, 1 to 64 MiB |
| +0x2C | u32 | stored size, greater than 8 and at most `bodySize + bodySize / 255 + 16` |
| +0x30 | u16 | version; only `1` is accepted |
| +0x32 | u8 | storage; only `2` (LZ4) is accepted |

The payload starts at `0x33 + linkSize + 1`. It begins with the 8-byte LZ4 frame
prefix and then the block.

The unpacked body starts with an `i32` bone count (1 to 4096), followed by
296-byte records:

| Record offset | Type | Field |
|---:|---|---|
| +0x0C4 | u64 | bone name hash; must be nonzero |
| +0x0CC | u64 | owner hash; must equal the skeleton name hash |
| +0x0D4 | 16 x f32 | 4x4 bind matrix, row-major; translation is at +0x104 |
| +0x11C | i32 | parent index, `-1` or `0..count-1` |
| +0x120 | i32 | next sibling index, `-1` or `0..count-1` |
| +0x124 | i32 | previous sibling index, `-1` or `0..count-1` |

All 16 matrix elements must be finite. The fourth matrix column must be
`(0,0,0,1)` within `1e-3` in the stored row-major layout. Absolute pose
replacement treats a bind local as a row-vector `S * R` transform: the rotation
is replaced while per-axis scale and translation are kept. Sheared or reflected
bases are rejected.

Parent indices are range-checked and parent cycles, including self-parent, are
rejected by an iterative `O(count)` walk. Multiple roots are legal. The
`+0x120/+0x124` fields are reciprocal next and previous sibling links. They are
range-checked but are not parent links, so next-sibling values normally point
forward. The parser exposes the sibling fields as stored but does not use them
to build the hierarchy. `SkinDeformer.BuildPose` independently guards parent
cycles for directly constructed `SkeletonData`.

The rest of each record and the tail after the last record are not interpreted.
The scanner finds skeletons by searching non-Common archives for the class bytes
`AC 51 66 BA 8C 96 9F E7` and validating the total extent.

Bind matrices must be finite and affine within `1e-3` before inversion, and the
inverse must be finite and not all-zero. Both `bind * inverse` and
`inverse * bind` must have a dimensionless identity residual of at most `1e-3`.
A pose rotation must be finite with squared length within `1e-3` of one. Values
inside that margin are passed unnormalized to
`Matrix4x4.CreateFromQuaternion`; values outside are rejected. Computed local,
world and skin matrices must be finite. Rejections use `InvalidDataException`
and name the skeleton or skin hash and the bone, part or vertex.

Known limitations:

- Hierarchy shape beyond parent acyclicity is not validated. Sibling links may
  disagree with parent links.
- The sibling fields are exposed as stored and are not used to build the
  hierarchy.
- Root-zero skins have no explicit skeleton authority. Name overlap alone
  cannot select a skeleton.

## Animations

The animation header is 0x33 bytes.

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | class `Animation_Z` |
| +0x08 | u64 | name hash |
| +0x10 | u64 | link hash |
| +0x24 | u32 | link size |
| +0x28 | u32 | unpacked body size |
| +0x2C | u32 | stored size |
| +0x30 | u16 | extra size, at most 15 |
| +0x32 | u8 | storage: `0` raw, `2` LZ4 |

The payload starts at `0x33 + linkSize + extraSize`. LZ4 payloads start with
the 8-byte frame prefix and require a stored size greater than 8. The link block
starts at 0x33; if it is at least 16 bytes, the `f32` at +12 is the link
duration. Readers bound the header, link block, payload and LZ4 frame by the DPC
row's `CompressedSize` and the physical stream length.

The last 14 bytes of the unpacked body are the footer:

| Footer offset | Type | Field |
|---:|---|---|
| +0x00 | u32 | packed bit count |
| +0x04 | f32 | duration |
| +0x08 | u32 | key count |
| +0x0C | u16 | flags |

A non-finite footer duration is replaced by the validated link duration before
classification; if the link block has no finite, nonnegative duration, parsing
fails. After that fallback, the body is treated as packed when `packedBits > 0`
and neither `duration < 0` nor `keyCount == uint.MaxValue`. A negative footer
duration or `keyCount == uint.MaxValue` selects the frame-table encoding and
falls back to the link duration (zero when unavailable). A zero packed-bit count
with a valid footer duration remains frame-table and keeps the footer duration.

### Packed encoding

A packed body contains three counted arrays followed by the fixed 14-byte
footer:

    u32 nodeCount
    nodeCount * { u64 nameHash, u32 bitOffset }
    u32 floatCount
    floatCount * f32
    u32 wordCount
    wordCount * u64
    footer (14 bytes)

`wordCount * 8` bytes are stored even when `packedBits` ends on a qword
boundary; one trailing zero qword is allowed. Bit zero is the byte immediately
after the stored word count. For counted bodies the `00 04` bytes are part of
the first node's translation descriptor. The fallback position
`bodyLength - 14 - ceil(packedBits / 8)` applies only to mixed-prefix bodies
without a counted join; their layout is inferred.

Each node starts at its `u32` bit offset and contains three adjacent channel
descriptors in translation, rotation, scale order:

    u5 mode (B), u5 width (W)
    if W == 0 and B <= 1: u32 float-pool index; no inline samples
    if W == 0 and B > 1:  u32 origin, u32 extent; K absolute B-bit triples
    if W > 0 and B <= 1:  3 W-bit static fields
    if W > 0 and B > 1:  G=ceil(K/32) groups of
                         3 W-bit bases + 3*(groupKeys-1) B-bit deltas

The packed rotation uses `W = 16`, `B` in 2..17, and resets all three
components from the new base at keys 0, 32, 64, and so on. Each delta is a
`(B-1)`-bit magnitude followed by one sign bit; sign 0 adds and sign 1
subtracts. The base is unsigned offset-binary and the builder uses
`c = 2v/(2^W-1) - 1`, `w = sqrt(abs(1 - x*x - y*y - z*z))` with binary32
intermediates and no runtime normalization. The preview normalizes at the
`SkinDeformer` boundary. One-bit rotation components are unsupported; a counted
node using that width is reported as unreadable while other readable nodes
remain available as a partial clip.

Keys are `0..keyCount-1`. The sample timebase is 30 Hz unless footer flag
`0x100` is set, then 60 Hz. The runtime selects the key at or before the time
and interpolates toward the next key; it clamps at the final key. Translation
and scale use the counted float pool: a static scalar index reads three floats,
and a dynamic vector uses an origin and extent with
`origin + extent * u/(2^B-1)`. The optional output `+0x30` reference adds
translation and multiplies scale; rotation bypasses it. APTStudio does not apply
translation, scale or root motion.

The counted-layout reader tests every fully valid bone table, largest first,
and accepts a layout only when the node table, float pool and stored word array
join the footer with no bytes unaccounted for. A body with multiple exact joins
keeps the selected table and ambiguity flag but publishes no verified
layout. A counted layout with any unreadable node is reported as partial, not
complete.

Counted clips use the key grid in the diagnostic preview: frame `f` is at
`f / keyRate`, the loop span is `keyCount / keyRate`, and the final key is held
for one full interval before wrapping. That endpoint hold is a preview policy,
not native interpolation. Legacy inferred clips use duration mapping. Pose
application is not established: replacing bind-local rotation leaves substantial
stretch, and a relative application `bindLocalR * sampled` reduces it but is not
established. The desktop inspector disables animated deformation and presents
clip metadata plus the bind pose; decoded rotations remain diagnostic output.

### Frame-table encoding

The parser scans a window of at most 4096 bytes in four-byte steps and considers
at most 16 possible `u32` counts (1 to 200,000) whose following `u16` frame
values fit before the footer. The maximum value must be within 2 of
`duration * 60`; the parser reports the entry count and how many entries equal
that maximum. That 60 Hz relationship is an inferred timing rule, not an
independent format fact. The count of entries at the maximum frame is not a
verified track or key count. Frame-table bodies are metadata-only; playback is
not implemented.

### Table discovery limits

Bone-table discovery is an inferred heuristic scan, not a pointer-driven format
fact. The outer scan advances two bytes at a time and considers a `u32` count (1
to 4096) followed by that many 12-byte records. Inner record validation is
capped at 262,144 attempted records per body (64 full 4,096-record tables); the
same budget bounds the summed record counts of possible tables later tested for a
counted join. When that cap is exhausted, discovery stops, publishes no bones
and reports `ScanExhausted = true`; the narrower legacy fallback is not run.
Every fully valid table found in a non-exhausted scan is tested, largest
first, and a table is accepted only when its node table, float pool and word
array join the footer. If at least one table joins, the largest join is
retained as table data; more than one join sets `Ambiguous` and publishes no
verified packed layout. If no table joins, the legacy inferred path scans
from the prior stream origin and fails closed on its own exhaustion.

`BoneTable` carries the selected offset, selected count, number of fully valid
candidates and an ambiguity flag. When no counted layout joins and candidates
tie on the largest record count, the earliest is kept. `Found = false` with
`ScanExhausted = false` means no table was selected and the scan was not
exhausted; it is not proof that no table exists. The inspection cap does not
bound the outer offset scan or reconstruction of the selected table.

Frame-table discovery keeps the first matching table, counts later matches,
and sets `Ambiguous` when more than one was seen. Reaching the 16-table cap
after a match makes that match provisional and sets `ScanExhausted`; the counts
remain metadata only.

All discovery data is derived from body bytes, but the table location, selection
rule and format role remain inferred. A selected table is not verified format
truth.

Known limitations:

- Packed rotation decoding is confirmed for the counted subrecord: width,
  32-key group resets, sign-magnitude deltas, the 30 Hz grid and the final-key
  clamp. Skinned playback is not supported. The engine rest transform, relative
  versus absolute pose application, translation/root-motion application and
  animation-rig occurrence remain unestablished.
- The counted selector publishes no packed layout when a body has multiple
  exact joins. Bodies with no join use the legacy inferred path.
- The 60 Hz selection follows footer flag `0x100`, but 60 Hz playback has not
  been independently validated.
- Frame-table playback is not implemented. Later channels, trailer fields, rig
  selection and the final retarget path remain unproven.

## Audio

### AKPK pack

An audio pack starts with a 0x1C-byte header:

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u32 | magic `0x4B504B41` (`AKPK`) |
| +0x04 | u32 | header size; counts from byte 4, sections start at 0x1C |
| +0x08 | u32 | version; only `1` is accepted |
| +0x0C | u32 | language-section size |
| +0x10 | u32 | bank-section size |
| +0x14 | u32 | sound-section size |

The three sections follow the fixed header in that order. Section-relative
offsets are used inside the language section. The parser requires
`headerSize >= 0x18` and `headerSize + 4 >= sectionsEnd` in 64-bit arithmetic,
keeps the file-length bound, and does not require exact equality because padding
has not been shown to be invalid. The header field never relocates the sections.

Tables are streamed; a whole section is never allocated for row parsing. Each
table reads its 4-byte count, checks `count` and `4 + count * rowSize` against
the section size, then reads rows in bounded 4,096-row chunks. The language
table reads only its count and 8-byte rows, then reads each name in a bounded
UTF-16 window of at most 4,096 bytes. `AudioPack.Read` accepts a cancellation
token and checks it at entry, before each section, per row chunk, per bank and
per bank chunk.

Language section:

| Layout | Field |
|---|---|
| i32 count, 0 to 64 | language count |
| `count * 8` bytes | `u32` string offset, `u32` language id |
| strings | UTF-16LE, NUL-terminated, offset relative to section start |

String offsets must be even and point to a NUL terminator inside the section;
duplicate language ids are rejected.

Bank section:

| Layout | Field |
|---|---|
| i32 count, 0 to 1,000,000 | bank count |
| `count * 20` bytes | `u32` id, `u32` block size, `u32` size, `u32` offset sectors, `u32` language id |

The bank byte offset is `offsetSectors * blockSize`. The sector product is
widened to 64 bits and rejected if it could exceed `long.MaxValue`; the bank
size is then checked against the remaining file bytes. Repeated bank ids are
valid under distinct language ids. A bank occurrence is `(id, language id)`, and
only a repeated pair is rejected.

Two aggregate budgets bound a pack. The media budget is a 1,000,000-row ceiling
reused pack-wide across the sound table and every bank DIDX table. Before a
table is materialized, its requested row count is compared with the remaining
pack budget and rejected with an error naming the table, requested rows, used
rows and budget. The bank work budget requires the 64-bit sum of `bank.Size` to
be at most the file length.

Sound/media section:

| Layout | Field |
|---|---|
| i32 count, 0 to 1,000,000 | media count |
| `count * 20` bytes | `u32` id, `u32` block size, `u32` size, `u32` offset sectors, `u32` language id |

The media byte offset is `offsetSectors * blockSize`, checked with the same
widened sector rule. The sound-section table and each bank's DIDX table feed the
same media list and pack-wide media budget; the bank-section table supplies bank
records used to locate DIDX and DATA. Media rows with a zero size or an extent
outside the file are rejected.

A WEM body whose RIFF structure fails validation or cannot be read is isolated:
the catalog keeps the pack's healthy media and records one bounded failure
naming the first bad item. Successful and non-RIFF WEM results are cached per
pack by exact `(offset, size)` extent. Unique extents are charged against a
cumulative per-pack scan budget equal to the pack file length. When the next
unique extent would exceed it, scanning stops, entries built so far are kept,
and one failure records the pack, scanned bytes, pack length and uninspected
row count.

Bank bodies are scanned as chunks: a four-character tag, a `u32` size, and that
many bytes, with no padding in the scan loop. The scan is bounded by the bank
extent and checks cancellation each iteration. `DIDX` and `DATA` are retained.
DIDX size must be a multiple of 12; each row is `u32` id, `u32` offset within
DATA, `u32` size. The media offset is DATA start + row offset, and the extent
must fit DATA and the file.

Known limitations:

- The parser trusts section sizes and count fields after bounding them; it does
  not verify that all bank bodies are covered or that chunk order is canonical.
- A malformed bank without both DIDX and DATA yields no media from that bank
  rather than a structural failure.
- The bank work and media budgets are policy limits, not published format
  fields.

### WEM

A WEM is a RIFF/WAVE stream: 12-byte `RIFF`/`WAVE` header, then chunks of
four-character tag, `u32` size, and data. Odd-sized chunk bodies have one padding
byte. The chunk walk has no fixed chunk-count cap: each iteration advances at
least eight bytes, so it is bounded by the caller extent. `WemInfo.TryRead`
takes a cancellation token and checks it per chunk.

- `fmt ` must be at least 16 bytes. It reads `u16` format tag, `u16` channels and
  `u32` sample rate; if the chunk is at least 28 bytes it also reads the `u32`
  sample count at +24.
- Zero channels and a zero sample rate are rejected. For Vorbis (format tag
  `0xFFFF`) channels above 255 are rejected; the cap is not applied to other
  codecs.
- `LIST` with `adtl` form is scanned for `labl`; a label longer than five bytes
  is read as UTF-8 from +12 with a `length - 4` byte count. Exporter labels of
  the form `v<digits/dots>` are ignored.
- The scan stops at `data` after a format chunk has been seen, or when fewer
  than eight bytes remain.
- A body that does not start with `RIFF`/`WAVE` returns no WEM metadata. This is
  how plugin objects in `SHARED_MEDIA` are skipped.
- The caller extent must fit the current stream length. The RIFF size field is
  not validated; the caller extent controls and stale sizes are
  tolerated.

Codec tags:

| Tag | Codec |
|---:|---|
| 0x0001 | PCM |
| 0x0002 | ADPCM |
| 0x0166 | XMA2 |
| 0xFFFF | Vorbis |

Known limitations:

- Sample count is available only when the `fmt ` chunk is at least 28 bytes,
  and it is read from `fmt +24` for every codec; that position is not
  confirmed for non-Vorbis tags.
- Later `LIST` chunks are retried only while no cue has been found; the label
  heuristic is not a full cue parser.
- The RIFF size field is not checked against the caller extent, so a truncated
  or stale size does not change which bytes are read.

## Source map

| Area | Source |
|---|---|
| DPC | `src/AptStudio.Core/Containers/DpcArchive.cs`, `DpcHeader.cs`, `DpcEntry.cs` |
| Object hashes | `src/AptStudio.Core/Assets/AsoboHash.cs`, `AssetClass.cs` |
| Materials | `src/AptStudio.Core/Materials/MaterialHead.cs`, `MaterialData.cs`, `MaterialDecoder.cs`, `MaterialSlotRoles.cs` |
| Bitmaps | `src/AptStudio.Core/Textures/BitmapHead.cs`, `TextureFormat.cs`, `TextureDecoder.cs`, `TextureScanner.cs` |
| Meshes | `src/AptStudio.Core/Meshes/MeshHead.cs`, `MeshData.cs`, `MeshDecoder.cs` |
| Skins | `src/AptStudio.Core/Skins/SkinHead.cs`, `SkinData.cs`, `SkinDecoder.cs`, `SkinBinding.cs` |
| Skeletons | `src/AptStudio.Core/Skeletons/SkeletonHead.cs`, `SkeletonData.cs`, `SkeletonDecoder.cs`, `SkeletonScanner.cs` |
| Animations | `src/AptStudio.Core/Animations/AnimationHead.cs`, `AnimationData.cs`, `AnimationClip.cs`, `AnimationDecoder.cs` |
| Audio | `src/AptStudio.Core/Audio/AudioPack.cs`, `WemInfo.cs` |
