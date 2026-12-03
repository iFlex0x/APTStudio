# Parsed formats

These notes describe the byte layouts, variant selection and validation that
the current Core parsers implement. They are maintained against the current
source and tests in this repository; they are not a complete
reverse-engineering specification.
A field is called measured only when the repository records the corresponding
constant or observation. Values that are merely accepted by a parser are not
promoted to format facts.

All multi-byte values are little-endian. `u8`, `u16`, `u32`, `u64` and `f32`
have their usual sizes. `align8(x)` means `(x + 7) & ~7`. Sizes and offsets in
object headers are byte counts unless explicitly marked as 32-byte sectors.

## Shared object header

Resource bodies begin with a common 0x33-byte prefix. The name and link
identifiers are shared, but the remaining fields have per-type meanings.

| Offset | Type | Meaning |
|---:|---|---|
| 0x00 | u64 | object class hash |
| 0x08 | u64 | object name hash |
| 0x10 | u64 | link hash |
| 0x18 | u64 | not interpreted by the current parsers; tests write `ulong.MaxValue` |
| 0x20 | u32 | body size; exact meaning depends on the object type |
| 0x24 | u32 | link size, info size or extra size depending on the object type |
| 0x28 | u32 | unpacked body size or stored body size depending on the object type |
| 0x2C | u32 | stored/compressed size depending on the object type |
| 0x30 | u16 | version, padding size or extra size depending on the object type |
| 0x32 | u8 | storage: `0` raw, `2` LZ4 |

LZ4 objects use an 8-byte frame prefix: `u32` unpacked size followed by `u32`
stored size. Both values must match the object header, and the LZ4 block starts
at payload offset + 8. The object decoders check the decoded byte count. After
the frame and header agree, every LZ4 reader in Core applies the block-format
bound `unpacked <= 255 * (stored - 8) + 64` before allocating the output buffer
(`IO/Lz4Block.cs`). The bound follows from the LZ4 block format, where a
match-length extension byte can account for at most 255 output bytes, plus a
fixed 64-byte allowance for sequence framing and a trailing literal run. It is a
mathematical expansion limit, not a measurement of the current corpus. The
separate transient-memory rule is described under resource budgets.

## Resource budgets

`IO/BodyRead.cs` is the shared physical-read protocol for resource bodies. For a
seekable stream it requires `offset >= 0`, `count >= 0`,
`offset <= stream.Length` and `count <= stream.Length - offset` before
allocating the buffer; a non-seekable stream is rejected before allocation. The
subtraction form avoids `offset + count` overflow. A short read is still
reported when a stream shrinks between validation and the read. Callers keep
their own row and header identity checks.

The decoded-body caps below are policies measured against the installed corpus
(314 DPC archives), not format limits. Each cap applies to the declared
uncompressed body from the object header, before allocation or LZ4
decompression. A body between the observed maximum and the cap is accepted but
unverified. Texture decode also allocates RGBA pixel and output arrays, so the
body cap is not a peak-memory bound. The animation link-block cap is separate
from the animation body cap; across 64,203 measured headers the largest link
block was 7,722 bytes, and the 12 KiB cap is policy inference from that corpus,
not a format maximum.

| Type | Largest declared body/block observed | Cap |
|---|---:|---:|
| Texture | 192.00 MiB (201,326,588 B) | 256 MiB |
| Mesh | 200.72 MiB (210,470,732 B) | 256 MiB |
| Animation | 24.56 MiB (25,750,458 B) | 32 MiB |
| Animation link block | 7,722 B | 12 KiB |
| Skin | 16.69 MiB (17,496,756 B) | 32 MiB |
| Material (embedded) | 39,827 B | no corpus-derived cap; `int.MaxValue` and LZ4 bounds |

The material row is different from the other size rows. The 314-archive corpus
contains no DPC row whose class is `Material_Z`, but `MaterialScanner` finds
embedded `Material_Z` and `MaterialAnim_Z` object headers at file offsets in
the archive files. The 39,827 B maximum is the largest declared unpacked body in that
embedded set (235,418 valid objects), not a row-table class total. The
class-total table in the measured corpus records zero material rows for the
row class and is not evidence that the installation has no material objects.

LZ4 bodies additionally require `(long)unpacked + (stored - 8) <= 512 MiB`
before any allocation, because the stored block and decoded body are held
together. The 512 MiB value is policy headroom above the 256 MiB body cap, not
a measured pair statistic; the stored chain adds to the transient peak. This
transient rule is separate from the block-format expansion bound above; both
must pass.

Class hashes are listed below. All seven class labels have test vectors in
`AsoboHashTests`; the table also names the production constant that defines
each hash.

| Class | Hash | Source |
|---|---|---|
| `Bitmap_Z` | `0xE9659CD1C3F3326D` | `BitmapHead.ClassHash`, `AsoboHashTests` |
| `Mesh_Z` | `0x7703A856BA5776DD` | `MeshHead.ClassHash`, `AsoboHashTests` |
| `Skin_Z` | `0x53E24BDB95306A09` | `SkinHead.SkinClass`, `AsoboHashTests` |
| `Animation_Z` | `0x622C802CCCFE934F` | `AnimationHead.AnimationClass`, `AsoboHashTests` |
| `Material_Z` | `0x310BB7F1CFC1D4FF` | `MaterialHead.MaterialClass`, `AsoboHashTests` |
| `MaterialAnim_Z` | `0x41BB11CBB6797865` | `MaterialHead.AnimClass`, `AsoboHashTests` |
| `Skel_Z` | `0xE79F968CBA6651AC` | `SkeletonHead.SkeletonClass`, `AsoboHashTests` |

`AsoboHash` is CRC-64/ECMA-182 with polynomial
`0x42F0E1EBA9EA3693`, non-reflected, initial value 0, and ASCII `A`-`Z`
lowercased before hashing. The class hash tests use `bitmap_z`, `mesh_z`,
`skin_z`, `animation_z`, `material_z`, `materialanim_z` and `skel_z`.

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

The sector size is 32. A file owns its bodies when it is a Common archive or
when both the resource-block offset and size are nonzero. Otherwise the file is
treated as an external-body map and its rows are not extent-checked against the
map file.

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
| +0x0004 | 36 bytes | remaining prefix; not interpreted by the map reader |
| +0x0028 | 52 x 28 bytes | data-description slots; not interpreted by the map reader |
| +0x05D8 | u32 | normal-row count, at most 200,000 |
| +0x05DC | 44 bytes each | normal rows |

The map prefix is 40 bytes (`0x28`): the `u32` count plus 36 uninterpreted
bytes. The data-description slots start at `0x0028`. The offsets `0x05D8` and
`0x05DC` are `40 + 52 * 28` and the following four bytes. After the rows there
are eight bytes, then the `resources2` tail:

| Layout | Field |
|---|---|
| u32 `firstCount`, `firstCount * 16` bytes | first tail entries; skipped |
| u32 `secondCount`, `secondCount * 4` bytes | second tail entries; skipped |
| u32 `recordCount`, at most 200,000 | secondary-row count |
| `recordCount * 45` bytes | secondary rows; the first 44 bytes are parsed and the last byte is unused |

### Normal row (44 bytes)

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | name hash |
| +0x08 | u64 | class hash |
| +0x10 | u64 | link hash |
| +0x18 | u32 | body offset in 32-byte sectors |
| +0x1C | u32 | row body size in bytes (`CompressedSize` in the API) |
| +0x20 | u32 | flags; not interpreted here |
| +0x24 | u32 | decompressed size; not used by the archive reader |
| +0x28 | u16 | `U2`; not interpreted here |
| +0x2A | u16 | `U3`; not interpreted here |

The body offset is `Offset * 32`. The field is named `CompressedSize` in the
`DpcEntry` API, but for a resource row it is the complete row extent in bytes,
including the object header. Object decoders use their own stored/body sizes.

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
  unique map once and shares its rows, so repeated map references do not
  duplicate entries.
- The aggregate rows read from unique maps are bounded by
  `fileLength / 44 + fileLength / 45`, the number of primary plus secondary rows
  whose tables could fit in a file of that length. A block whose row table or
  secondary-record count would exceed that budget is rejected before the table
  is read. The per-block limit of 200,000 rows and the 1,024-block limit still
  apply.
- The parser does not verify that the resource-block offset/size describe the
  actual row bodies; it uses them only to decide whether the file owns bodies.
- `DpcArchive.Open` accepts a cancellation token. The normal, common and
  `resources2` readers check it at block and 4,096-row chunk boundaries and
  before materializing a row table. Cancellation is not converted into a parse
  failure.
- External rows are resolved through `COMMON.DPC`; see
  `AssetCatalog` and the `BodyLocation` contract. A local archive with a zero
  resource-block offset or size is treated as external even if it contains a
  body.
- The `U2` and `U3` fields are not interpreted. The first and second
  `resources2` tail tables are skipped, but the secondary rows are parsed and
  used by the scanners.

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

A raw payload is the unpacked material body. An LZ4 payload is the 8-byte
frame prefix plus the LZ4 block, and the frame sizes must match
`unpackedSize`/`storedSize`.

If `infoSize >= 8`, the first eight bytes at 0x33 are the material signature.
The current parser reads it but does not use it for validation. For smaller
info sizes the signature is reported as zero.

The parser prechecks the material body at 0x36C bytes, and the code/table
relationship below makes the smallest valid body 0x36D for a one-byte code:

| Offset | Type | Field |
|---:|---|---|
| +0x130 | u32 | version; only `5` is accepted |
| +0x18C | u32 | code length including the terminating NUL; 1 to 256 |
| +0x190 | bytes | length-delimited material code; final byte must be NUL |
| +0x190 + codeLength | u64 | slot bitmap mask |
| +0x198 + codeLength | u32 | reference count; read but not validated |
| +0x19C + codeLength | 58 x u64 | slot texture hashes |

The code field is selected by its explicit length, not by scanning for the
first NUL. Interior NUL bytes and bytes above 0x7F are accepted.
`MaterialData.Code` is the ASCII projection (high bytes appear as `?`);
`MaterialData.CodeBytes` retains the exact bytes before the terminator.

DPC row tables contain no `Material_Z` rows in the installed 314-archive
corpus, but embedded material objects do occur. `MaterialScanner` finds
235,418 valid embedded objects: 224,239 `Material_Z` and 11,179
`MaterialAnim_Z`, all version 5, all LZ4 storage and 66,053 distinct name
hashes. `MaterialDecoder` accepts all 235,418 with zero failures. The
retained aggregate measurement is declared body size 126 to 2,168 bytes
(stored size 105 to 2,147), unpacked body 885 to 39,827 bytes, slot count
0 to 17 (maximum slot index 56), 137
distinct codes, and maximum code length 34 bytes before the terminator. No measured
code contains a non-printable byte or an interior NUL. Of the 235,418
objects, 873 have a nonzero reference count (maximum `uint.MaxValue`), five
have a nonzero stored mask with no nonzero slot hash, and none sets a stored
mask bit above 57. These observations make the preservation rules above
measured policy for this corpus, not a format guarantee. An independent
raw-byte probe validated the header arithmetic of all 235,418 objects and
reproduced the header and body fields of one sampled object; the production
decoder accepted the full set.

The slot table has 58 entries. A nonzero hash sets the corresponding bit in
the computed bitset; the stored mask must contain every computed bit. The
stored mask is a full 64-bit field: bits 58..63 and set bits whose slot hash is
zero are retained in `Mask` but are not exposed as slots. A nonzero hash whose
bit is clear is rejected as internally inconsistent. The reference count is
read and preserved but not validated. No retained evidence establishes a
stricter reserved-bit, high-byte or mask/slot bijection policy. The slot names
are in `MaterialSlotRoles`; parsing only uses the slot index.

Variant conditions:

- Both `Material_Z` and `MaterialAnim_Z` use the same header and body parser.
  `MaterialData.IsAnimation` reports the animation class.
- Raw and LZ4 storage are accepted; other storage values are rejected.

Known limitations:

- The meaning of the 0x18 header field and the reference count is not
  established here.
- Slot hashes are treated as opaque `u64` identifiers; the repository does not
  prove they are Asobo name hashes.
- The corpus measurement is aggregate; no game body is retained. Code byte
  validity beyond the 137 observed ASCII codes, mask bits 58..63 (never set
  in this corpus) and the reference-count meaning remain unknown data that
  the parser preserves rather than proves.
- A name hash is not a unique physical identity. The 66,053 distinct material
  name hashes occur at 235,418 embedded offsets, with up to 313 occurrences of
  one hash. Consumers that use the hash as an identity collapse those bodies.
- The parser requires the code table to start immediately after the code
  string; all 235,418 embedded objects satisfy that layout, but no variant
  with a different table offset has been observed or tested.

## Bitmaps

The bitmap header is 0x78 bytes. The link header is always 63 bytes for the
measured rows, so the payload starts at `align8(0x33 + 63) = 0x78`. Bytes not
listed in the table are not interpreted.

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
| +0x4C | u32 | surface count is `value >> 8`; the low byte is not interpreted |
| +0x51 | u32 | stored size: bytes in the mip chain, excluding the four-byte body trailer |
| +0x61 | u8 | mip count minus one; mip count is at most 32 |
| +0x64 | u16 | format key; only the low byte is used |
| +0x68 | 16 bytes | not interpreted by the header parser |

The width and height are read as a low byte plus a 16-bit high word, which is
equivalent to a 24-bit little-endian value at 0x41 and 0x45.

`bodySize` is `storedSize + 4` for both storage modes. For raw storage the
decision is that four trailing bytes exist after the stored chain; the current
texture decoder reads only `storedSize` bytes. For LZ4 storage the compressed
payload is the 8-byte frame prefix plus the block, and `compressedSize` includes
both. The frame decompressed size is `bodySize`; the decoder uses the first
`storedSize` bytes of the result. The meaning of the extra four bytes is not
established.

For known format families, the parser computes the mip chain from the format
unit size and requires `chain * surfaces == storedSize`. Linear families use
`width * height * unitBytes`; block families use
`ceil(width / 4) * ceil(height / 4) * unitBytes`, halving dimensions for each
mip with a minimum of one. Unknown families are not chain-checked. Flat and
cube kinds require a positive height and reject volume formats; the volume kind
does not perform the height or chain check.

### Texture format keys

| Key | Family | Unit bytes | Preview codec |
|---:|---|---:|---|
| 0x06, 0x15 | linear4 | 4 | none |
| 0x0C | linear2 | 2 | none |
| 0x11 | linear8 | 8 | none |
| 0x19 | linear16 | 16 | none |
| 0x13, 0x16 | volume | 0 | none |
| 0x1B | block8 | 8 | BC1 |
| 0x1D | block16 | 16 | BC3 |
| 0x1E | block8 | 8 | none |
| 0x20, 0x21 | block16 | 16 | none |
| 0x23 | block16 | 16 | BC7 |

The format key is the low byte of the `u16` at 0x64. BC1, BC3 and BC7 are the
only codecs decoded. BC1 and BC3 use synthetic block fixtures. The BC7 test
uses a committed synthetic mip chain and the exact RGBA hashes retained in the
test; the external decoder comparison log originally named by the test is not
present in this checkout, so the repository records no real-game visual
verification for any codec. The decoder supports flat, single-surface textures
up to 8192 pixels per dimension. Cube textures, volume textures and
multi-surface textures are listed but not decoded.

## Meshes

The mesh header is 0x40 bytes. The link block starts at 0x33 and overlaps the
fixed header read; the payload starts at `align8(0x33 + extra + linkSize)`.
The version selects `extra`:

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
| +0x2C | u32 | compressed size; includes the 8-byte LZ4 frame |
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
| +0x1C | u32 | not interpreted; tests use `0xFFFF0020` |
| +0x20 | f32 | not interpreted; tests use `1.0` |
| +0x24 | f32 | not interpreted; tests use `1.0` |

Positions are three `f32` values at vertex offset +0, +4 and +8. For stride 32
or 36, UVs are two half-precision floats at +20 and +22. An index set is
associated with the stream of the same index. `MeshData.ToSurface`
concatenates every index set with that stream and requires at least as many
streams as index sets; streams with no same-index set are not part of the
indexed surface. The main mesh inspector uses that surface path:
`MeshBodyLoader.ReadSurface` -> `MeshDecoder.ReadSurface` ->
`MeshInspector.SetMesh(surface.Geometry)`. `MeshData.ToGeometry` projects one
indexed submesh: it reads the first stream and first index set, and extra
streams that are not referenced by that set do not contribute. If the mesh has
more than one index set, `ToGeometry` throws `NotSupportedException` because a
single `MeshGeometry` cannot represent the full projection. `ToSurface` can
project the full indexed surface for preview, but it is not a drop-in
replacement for skin binding: `SkinDeformer.Create` requires the geometry
vertex count to equal the skin part's vertex count, so a skin caller must select
the intended set explicitly and verify that mapping. A corrupt single-set mesh
still throws `InvalidDataException`.
`MeshBodyLoader.Read` uses `ToGeometry` for mesh thumbnails and the skin mesh
resolver, not for the main mesh inspector.

### Mesh link block

The material link block at 0x33 has a 16-byte prefix:

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | leading material/name hash |
| +0x08 | u32 | marker; must be 8 |
| +0x0C | u32 | counted name count, 2 to 64 including the leading name |

Names start at 0x43. The reader takes `count + 1` `u64` values: a leading
hash, `count - 1` material names, and a final hash that repeats the leading
hash. A 2026-12-03 pass over the current install found 42,470 local mesh rows
at 37,815 archive-qualified body offsets. The whole corpus also contains
37,516 distinct raw sector offsets; archive identity matters because sector
offsets repeat between files. Every row had marker 8, a count from 2 to 64, a
terminator that repeated the leading hash and enough link extent for the
table; no count above 64 was observed. The parser's 64 limit is therefore the
measured corpus maximum, not a proven format maximum. The source comment's
37,815 is reproduced when bodies are archive-qualified. If the prefix, count
or repeated terminator does not
match, the mesh is still usable but material names are empty; this is a
deliberate fallback, not an error path.

### Compact fallback

The streamed variant is selected when the measured first-stream header is
present: a stream count of 1 to 8 at `+0x14`, a nonzero first vertex count at
`+0x18`, a first stride of 32 or 36 at `+0x1C`, and first-stream data that fits
the payload. A payload with that header is always parsed as streamed; a validation
failure inside it is reported as a streamed-variant error and is not
reinterpreted as the compact variant. If the header is absent, `MeshData` tries the compact layout whose
vertex count is at +0x00, positions start at +0x04 with a 12-byte stride, and
an index descriptor is found immediately before the final group table. If the
compact shape matches but its indices are invalid, the compact parser's
`InvalidDataException` is reported; otherwise a payload that matches neither
layout is retried as streamed so its precise validation error is reported. This
selection is structural, not a checksum: a payload whose first-stream header is
itself damaged may still be considered for the compact variant. No retained
corpus measures that ambiguity. The compact path is a heuristic fallback for a
variant observed in tests; it is not a general layout guarantee. The streamed
layout remains the primary measured path.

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
| +0x32 | u8 | storage; only `2` (LZ4) is measured |

The payload starts at `0x33 + linkSize + extra`, where `extra` is 3 for
version 3 and 11 for version 11. The payload begins with `u32` unpacked size
and `u32` stored size, which must match the header; the LZ4 block follows.
Readers bound the header, link block, frame and complete payload by the DPC
row's `CompressedSize` and by the physical stream length before reading or
allocating.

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
| +0x08 | 4 bytes | flags `02 01 20 00` (the `u32` value `0x00200102`) |
| +0x0C | u64 | stream hash |
| +0x14 | data | vertex data |

When the expected mesh vertex count is known, the first block with that count
wins. When it is unknown, the block must also have a valid packet table. The
part cursor advances past the vertex data.

Before the vertex block, the parser looks for a packet table ending at
`block - 4`. For `n` from 1 to 64 it tests a start at `block - 8 - n * 16`:

| Packet layout | Field |
|---|---|
| i32 at start | packet count; must equal `n` |
| `n * 16` bytes at start + 4 | packet records |
| i32 at record + 12 | must be zero for every record |
| u64 at start + 4 | first material signature |

The table occupies `4 + n * 16` bytes from `start` to `block - 4`: a `u32`
count followed by `n` records. A `u32` marker `1` sits at `block - 4`
immediately before the vertex block. The material signatures are read as `u64`
values at `packetOffset + i * 16`, where `packetOffset` is `start + 4`.

Vertex weights are read according to the stride:

| Stride | Indices | Weights |
|---:|---|---|
| 12 | one `u32` at +0 | none |
| 16 | four `u16` at +0, +2, +4, +6 | four `u16` at +8, +10, +12, +14 |
| 32 | eight `u16` at +0 through +14 | eight `u16` at +16 through +30 |

The bone table is found by scanning backward from the body end for a count
(1 to 4000) at `bodyLength - 4 - count * 12`. Each 12-byte record is `u64`
name and `i32` slot. Names must be nonzero and slots must be unique and in
`0..4095`. The scan stops at the first count that produces a valid table; a
tail that happens to resemble a smaller table can be ambiguous.

Known limitations:

- Part, packet and bone discovery are pattern-based. They are measured against
  the current corpus, not a declared table schema. That corpus is not in this
  repository; the statement comes from source comments and prior measurements,
  not a fresh reproduction here.
- The stride-12 layout exposes one rigid bone index; the bytes at +4 through
  +11 are not interpreted.
- Packet records whose "sync/morph" counts are nonzero are not measured; only
  zero counts are accepted.
- `SkinHead` accepts versions 3 and 11 only, and only LZ4 storage.

### Implementation validation policy

These rules are not additional format fields; they guard the current decoder
and renderer against invalid or unrepresentable input:

- A bind matrix must be finite and affine within `1e-3` before inversion, and
  its inverse must be finite and not all-zero. Both `bind * inverse` and
  `inverse * bind` must be finite with a dimensionless identity residual at
  most `1e-3`. A near-singular or numerically ill-conditioned bind can yield a
  finite but useless inverse; it is rejected as "not a proper inverse" instead
  of producing NaN or distorted geometry. Parser acceptance is not a guarantee
  that the bind is numerically usable: a parser-accepted finite affine bind
  whose inverse does not reproduce identity in either order is outside the
  supported skinning domain. A bind-scaled tolerance would let a `1e19` bind
  accept a zero or garbage inverse with residual about `1`; valid
  `1e19,1e19,1` and no-translation `1e-30,1e10,1e10` binds have residuals about
  `1e-7` and `6e-8` in both orders. A 2026-12-03 re-measurement across all
  1,678 skeleton hits and 232,858 bones found a maximum single-precision
  residual of `6.3e-6` for `bind * inverse` and `9.2e-6` for
  `inverse * bind` (double-precision affine inverse residual at most
  `4.5e-16`), so the guard rejects none of the measured skeletons. The same
  pass found 153 bones with nonuniform scale, zero bones with shear and zero
  with a reflected basis; scale lengths range `0.064` to `160.7`. Absolute
  pose replacement preserves those per-axis scales and rejects
  shear/reflection, which the measured corpus does not contain.
- A pose rotation must be finite with squared length within `1 +/- 1e-3` of
  one. The margin is a chosen API-domain bound, not a format fact. A value
  inside the margin is passed unnormalized to `Matrix4x4.CreateFromQuaternion`,
  which bounds length distortion for unit input vectors to about `2e-3`.
  Values outside the margin are rejected. No silent normalization is applied.
- Absolute-pose replacement computes each bind-local row length in double.
  Zero, non-finite, subnormal, and above-single-range lengths are rejected;
  normal finite lengths such as `1e-30` or `1.9e19` are supported.
- Computed local, world and skin matrices must be finite. No magnitude cap is
  applied to a finite result. Every skinned position must have three finite
  components after weight normalization.
- Rejections use `InvalidDataException` and name the skeleton or skin hash and
  the bone, part or vertex. Real corpus matrix and output magnitudes have not
  been measured here.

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
| +0x30 | u16 | version; only `1` is measured |
| +0x32 | u8 | storage; only `2` (LZ4) is measured |

The payload starts at `0x33 + linkSize + 1`. It begins with the 8-byte LZ4
frame prefix and then the block.

The unpacked body starts with an `i32` bone count (1 to 4096), followed by
296-byte records:

| Record offset | Type | Field |
|---:|---|---|
| +0x0C4 | u64 | bone name hash; must be nonzero |
| +0x0CC | u64 | owner hash; must equal the skeleton name hash |
| +0x0D4 | 16 x f32 | 4x4 bind matrix, row-major; translation is at +0x104 |
| +0x120 | i32 | parent index, `-1` or `0..count-1` |
| +0x124 | i32 | first-child index, `-1` or `0..count-1` |

All 16 matrix elements are checked with `float.IsFinite`; non-finite values
are rejected. The fourth matrix column must be `(0,0,0,1)` within `1e-3` in
the stored row-major layout. Absolute pose replacement treats a bind local as
a row-vector `S * R` transform: the rotation is replaced while the per-axis
scale and translation are kept. Sheared or reflected bases are rejected.

Parent indices are range-checked and parent cycles, including self-parent, are
rejected at parse time by an iterative `O(count)` walk. Multiple roots remain
legal. The first-child field is not checked for reciprocity because its
semantics are not independently verified; it is exposed as stored. A
2026-12-03 pass over 136,765 first-child links found every one reciprocal with
the referenced bone's parent index. That is a corpus observation about the
current skeletons, not a proven format rule, so the parser still does not use
the field as an authority.
`SkinDeformer.BuildPose` independently guards parent cycles for directly
constructed `SkeletonData`.

The rest of each record and the tail after the last record are not
interpreted. The scanner finds skeletons by searching non-Common archives for
the class bytes `AC 51 66 BA 8C 96 9F E7` and validating the total extent.

Known limitations:

- Hierarchy shape beyond parent acyclicity is not validated. In particular,
  first-child values may disagree with parent links.
- The first-child semantics are not independently verified. Reciprocity held
  for all 136,765 measured links, but the field is still exposed as stored
  and is not used to build the hierarchy.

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
the 8-byte frame prefix and require a stored size greater than 8. The link
block starts at 0x33; if it is at least 16 bytes, the `f32` at +12 is the link
duration. Readers bound the header, link block, payload and LZ4 frame by the
DPC row's `CompressedSize` and the physical stream length before reading or
allocating.

The last 14 bytes of the unpacked body are the footer:

| Footer offset | Type | Field |
|---:|---|---|
| +0x00 | u32 | packed bit count |
| +0x04 | f32 | duration |
| +0x08 | u32 | key count |
| +0x0C | u16 | flags |

A non-finite footer duration is replaced by the validated link duration
before classification; if the link block has no finite, nonnegative duration,
parsing fails. After that fallback, the body is treated as packed when
`packedBits > 0` and neither `duration < 0` nor `keyCount == uint.MaxValue`.
A negative footer duration or `keyCount == uint.MaxValue` selects the
frame-table encoding and falls back to the link duration (zero when
unavailable); a zero packed-bit count with a valid footer duration remains the
frame-table encoding and keeps the footer duration.

### Packed encoding

The packed stream is placed immediately before the footer, at
`bodyLength - 14 - ceil(packedBits / 8)`. The parser scans for a bone table in
the bytes before the stream (or before the footer when the stream cannot be
located):

- A candidate is a `u32` count (1 to 4096) followed by `count` 12-byte records.
- Each record is a `u64` name hash and a `u32` bit offset. Offsets must be
  nondecreasing and less than `packedBits`; the `u32` at candidate + 12 must be
  zero.
- The candidate with the largest count wins. Each bone's bit length is the next
  offset minus its offset; the final length is `packedBits - offset`.

A bone with bit length 142 is treated as a base block: the reader takes one
quaternion from the first 48 bits and treats it as constant across the clip.
For other bones:

    groups = ceil(keyCount / 32)
    frames = keyCount - groups + 1
    valueBits = bitLength - 48 * groups - 94
    slots = 3 * (keyCount - groups)
    componentBits = valueBits / slots

`componentBits` must be in `2..24` and `valueBits` must be divisible by
`slots`. The current reader takes the first three 16-bit values as x, y and z;
each subsequent frame adds a signed-magnitude delta per component, accumulated
as 64-bit integers. A current-reader 2026-12-03 pass over all 60,012 packed
bodies counted 3,972,934 animated bone records (bit length greater than 142).
Of those, 3,390,017 (85.3%) have
`valueBits = bitLength - 48 * groups - 94` greater than or equal to zero and
divisible by `3 * (keyCount - groups)`; the remaining 582,917 (14.7%) do not
divide exactly and are skipped by the reader. Among the divisible records the
component width `valueBits / slots` spans 2 to 17 bits (median 12, p95 15).
The retained 2026-11-29 probe reports 3,390,017 in both its total and
divisible fields, which matches the divisible subset rather than the full
animated-record count; its source head is an ancestor of the current HEAD, so
it is not the current-reader denominator. Its `bits=2/12/15/17` line is a
min/median/p95/max summary, not an exhaustive width set. The
3-fields-per-frame stride is the best-supported structural part of the model,
not a proven universal law. The 57 no-readable body occurrences (8 distinct
name hashes) are a separate mixed set: most have all but one record shorter
than the 48-bit base and one further
unreadable record (a divisibility remainder or a negative value-bit count),
and three have only divisibility remainders (for example 21 keys in one group
with remainder 5). A divisibility remainder therefore remains a real per-body
rejection path.

The current reader converts the unsigned 16-bit components with:

    cx = x * 2 / 65535 - 1
    cy = y * 2 / 65535 - 1
    cz = z * 2 / 65535 - 1
    squared = cx * cx + cy * cy + cz * cz
    w = sqrt(max(0, 1 - squared))

That unsigned model is contradicted by the corpus: 0 of 60,012 packed bodies
were accepted by the current reader. Raw `(0, 1024, 65528)` gives a
squared length of `2.938` under `/65535` but `0.000977` when read as signed
16-bit at `/32768`. Signed `/32768` is partial evidence only: it maps about
87.7% of measured base blocks and 84.1% of measured animated bases inside the
sphere, but 12-17% of real bases still exceed it. It is not a verified
replacement encoding and must not be presented as a playback fix.

The reader rejects a base or frame whose squared length exceeds `1 + 2e-4`, a
chosen grid-rounding margin. Loosening that tolerance is not a fix: in the
measured signed-MSB model, fewer than 0.1% of frame failures lie near the
bound, and most of those failures exceed the sphere by more than 2x. A larger
tolerance would accept mathematically invalid xyz triples. The 94-bit trailer
at the end of an animated block is not interpreted.

The per-frame squared-length check bounds every accepted component, so a
24-bit delta cannot wrap a 64-bit accumulator before the next frame is
rejected; the wider type is structural hardening, not an observed overflow
fix. Group base/reset semantics remain unverified: only one 48-bit base is
decoded, and deltas accumulate continuously across group boundaries.
Multi-group output is inferred, not confirmed by a golden sample or reference
codec.

Packed rotation playback is **unsupported for the shipped encoding**.
Headers, footer metadata and bone/clip indexes remain readable, but
the clip inspector and skin pose view report that status instead of enabling
playback. The correct three-parameter rotation representation is not
established; do not infer it from this layout.

### Frame-table encoding

The parser scans a window of at most 4096 bytes in four-byte steps and
considers at most 16 candidate `u32` counts (1 to 200,000) whose following
`u16` frame values fit before the footer. The maximum value must be within 2 of
`duration * 60`; the parser reports the entry count and how many entries equal
that maximum. That 60 Hz relationship is an inferred timing rule, not an
independent format fact. Frame-table bodies are metadata-only in the current
UI; playback is not implemented.

### Table discovery limits

Bone-table discovery is an inferred heuristic scan, not a pointer-driven format
fact. The outer scan advances two bytes at a time and considers a `u32` count
(1 to 4096) followed by that many 12-byte records. Inner record validation is
capped at 262,144 attempted records per body (64 full 4,096-record tables). When
that cap is exhausted, discovery stops, publishes no bones and reports
`ScanExhausted = true`; it does not retain the best table seen so far.
`BoneTable` carries the selected offset, selected count, number of fully valid
candidates and an ambiguity flag. Equal largest counts keep the earliest
candidate. `Found = false` with `ScanExhausted = false`
(`AnimationTableDiscovery.None`) means no table was selected and the scan was
not exhausted; it is not proof that no table exists. The inspection cap does not
bound the outer offset scan or reconstruction of the selected table; those stay
linear in the body length on the normal decoder path.

Frame-table discovery scans at most 4,096 bytes in four-byte steps and considers
at most 16 candidate counts (1 to 200,000). The maximum `u16` value must be
within 2 of `duration * 60`; that 60 Hz relation is inferred. Discovery keeps
the first matching candidate, counts later matches, and reports
`Ambiguous = true` when more than one match was seen. The 16-candidate cap can
stop the scan after a match was found; that match is provisional and
`ScanExhausted = true` records that later offsets were not examined. Frame-table
counts and discovery evidence are metadata only; they do not establish a
verified table or playback support.

All discovery evidence is byte-derived, but the table location, selection rule
and format role remain inferred. A selected table is not verified format truth.
Synthetic boundary fixtures establish the policy behavior, not compatibility
with every shipped body.

A 2026-12-03 catalog pass over the current install parses 64,203 distinct
animation bodies: 60,012 packed and 4,191 frame-table. Bone-table discovery
selected a candidate for every packed body; 102 bodies (0.17%) had more than
one candidate tied on the winning record count, and no bone scan exhausted
the 262,144-record budget. The selected tables had 1 to 507 records (median
92). Thirty packed bodies repeat a bone name within the selected table; the
clip binding keeps the first track for that name. Frame-table discovery found
a candidate in 4,183 of the 4,191 frame-table bodies; 3,634 of those matches
were ambiguous (more than one candidate matched the 60 Hz rule) and 831 scans
stopped at the 16-candidate cap with `ScanExhausted` set. These rates are the
measured behavior of the heuristic, not a verified table identity. The eight
frame-table bodies without a match show zero frame entries and no discovery
status text in the inspector; that is a no-table result, not a successful
empty animation.

Known limitations:

- Packed rotation playback is unsupported for the shipped encoding. The packed
  model is contradicted by the corpus and no replacement representation is
  established.
- The bone-table and frame-table scans are heuristics; multiple plausible
  candidates are resolved by count and shape, not a declared table pointer.
- The packed group reset convention is not implemented or independently
  verified. The accumulator runs across all `keyCount - groups` frames.
- The 94-bit block trailer and the exact meaning of the extra header bytes are
  not established.

## Audio

### AKPK pack

An audio pack starts with a 0x1C-byte header:

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u32 | magic `0x4B504B41` (`AKPK`) |
| +0x04 | u32 | header size; counts from byte 4, sections still start at 0x1C |
| +0x08 | u32 | version; only `1` is measured |
| +0x0C | u32 | language-section size |
| +0x10 | u32 | bank-section size |
| +0x14 | u32 | sound-section size |

The three sections follow the fixed header in that order. Section-relative
offsets are used inside the language section. All 27 measured packs satisfy
`headerSize + 4 == 0x1C + languageSize + bankSize + soundSize`; the field counts
from the size field itself. The parser requires `headerSize >= 0x18`
(`0x1C - 4`, the zero-section form) and `headerSize + 4 >= sectionsEnd` in
widened 64-bit arithmetic, keeps the existing file-length bound, and does not
require exact equality because padding has not been shown to be invalid. The
header field never relocates the sections.

Tables are streamed; a whole section is never allocated for row parsing. Each
table reads its 4-byte count, checks `count` and `4 + count * rowSize` against
the section size, then reads rows in bounded 4,096-row chunks. The language
table reads only its count and 8-byte rows, then reads each name in a bounded
UTF-16 window of at most 4,096 bytes. That window is a resource bound, not a
measured format maximum. `AudioPack.Read` accepts a cancellation token and
checks it at the entry, before each section, per row chunk, per bank and per bank
chunk.

Language section:

| Layout | Field |
|---|---|
| i32 count, 0 to 64 | language count |
| `count * 8` bytes | `u32` string offset, `u32` language id |
| strings | UTF-16LE, NUL-terminated, offset relative to the section start |

String offsets must be even and point to a NUL terminator inside the section;
duplicate language ids are rejected.

Bank section:

| Layout | Field |
|---|---|
| i32 count, 0 to 1,000,000 | bank count |
| `count * 20` bytes | `u32` id, `u32` block size, `u32` size, `u32` offset sectors, `u32` language id |

The bank byte offset is `offsetSectors * blockSize`. The sector product is
widened to 64 bits and rejected if it could exceed `long.MaxValue` before the
multiplication; the bank size is then checked against the remaining file bytes
by subtraction. Repeated bank ids are valid under distinct language ids:
`VO_STRUCTURE.PC.PCK` contains one id across languages 1 through 5. A bank
occurrence is therefore `(id, language id)`, and only a repeated pair is
rejected, before any media parsing.

Two aggregate budgets bound a pack. The media budget is the existing 1,000,000
row ceiling reused pack-wide across the sound table and every bank DIDX table;
the measured corpus peaks at 63,505 media rows, about 16x headroom. Before a
table is materialized, its requested row count is compared with the remaining
pack budget and rejected with an error naming the table, requested rows, used
rows and budget. The bank work budget requires the saturating 64-bit sum of
`bank.Size` to be at most the file length; it is a structural work bound rather
than a format field, satisfied by all 27 measured packs, and checked before any
bank body is scanned.

Sound/media section:

| Layout | Field |
|---|---|
| i32 count, 0 to 1,000,000 | media count |
| `count * 20` bytes | `u32` id, `u32` block size, `u32` size, `u32` offset sectors, `u32` language id |

The media byte offset is `offsetSectors * blockSize`, checked with the same
widened sector rule. The sound-section table and each bank's DIDX table feed
the same media list and the same pack-wide media budget; the bank-section table
supplies the bank records used to locate DIDX and DATA, not media rows. Media
rows with a zero size or an extent outside the file are rejected with
subtraction bounds. Once a pack's tables are accepted, a WEM body whose RIFF
structure fails validation or cannot be read is isolated: the catalog keeps the
pack's healthy media and records one bounded failure naming the first bad item.
The catalog caches successful and non-RIFF WEM results per pack by exact
`(offset, size)` extent, so duplicate references reuse one scan and still
produce one entry per media row. A duplicate whose read failed is not cached
and is scanned and charged again. Unique extents are charged against a
cumulative per-pack scan budget equal to the pack file length. When the next
unique extent would exceed it, scanning stops, entries built so far are kept,
and one failure records the pack, scanned bytes, pack length and uninspected
row count. This budget failure can coexist with the separate aggregate
diagnostic for unreadable items.

Bank bodies are scanned as chunks: a four-character tag, a `u32` size, and that
many bytes, with no padding in the scan loop. The scan is bounded by the bank
extent and checks the cancellation token each iteration. `DIDX` and `DATA` are
retained. DIDX size must be a multiple of 12; each row is `u32` id, `u32` offset
within DATA, `u32` size. The media offset is DATA start + row offset, and the
extent must fit DATA and the file.

Known limitations:

- The parser trusts the section sizes and count fields after bounding them; it
  does not verify that all bank bodies are covered or that chunk order is
  canonical.
- A malformed bank without both DIDX and DATA yields no media from that bank
  rather than a structural failure.
- The bank work and media budgets are policies derived from the corpus, not
  published format fields. A build with legitimate overlapping or aliased bank
  extents could exceed the work budget.

### WEM

A WEM is a RIFF/WAVE stream: 12-byte `RIFF`/`WAVE` header, then chunks of
four-character tag, `u32` size, and data. Odd-sized chunk bodies are followed
by one padding byte. The chunk walk has no fixed chunk-count cap: each
iteration advances at least eight bytes, so it is bounded by the caller extent.
`WemInfo.TryRead` takes a cancellation token and checks it per chunk.

- `fmt ` must be at least 16 bytes. It reads `u16` format tag, `u16` channels
  and `u32` sample rate; if the chunk is at least 28 bytes it also reads the
  `u32` sample count at +24.
- Zero channels and a zero sample rate are rejected. For Vorbis (format tag
  `0xFFFF`) channels above 255 are rejected, the Vorbis format width; the cap is
  not applied to other codecs.
- `LIST` with `adtl` form is scanned for `labl`; a label longer than five bytes
  is read as UTF-8 from +12 with a `length - 4` byte count. Exporter labels of
  the form `v<digits/dots>` are ignored.
- The scan stops at `data` after a format chunk has been seen, or when fewer
  than eight bytes remain. If no `fmt ` was seen it reports that no measured fmt
  chunk was found, without claiming a chunk-count limit.
- A body that does not start with `RIFF`/`WAVE` returns no WEM metadata. This
  is how plugin objects in `SHARED_MEDIA` are skipped.
- The RIFF size field is not validated; the caller extent is authoritative and
  stale sizes are tolerated. `MUS_STRUCTURE.PC.PCK` carries oversized RIFF sizes
  in the sampled corpus, so this tolerance is measured behavior.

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
  independently verified for non-Vorbis tags.
- Later `LIST` chunks are retried only while no cue has been found; the label
  heuristic is not a full cue parser.
- The RIFF size field is not checked against the caller extent, so a truncated
  or stale size does not change which bytes are read.

## Recorded sample identifiers

The repository does not contain game assets or a sample corpus. The class
hashes above are pinned by independent CRC-64 expected values in
`AsoboHashTests`. The following asset identifiers are recorded in current tests
and documentation; they are regression identifiers, not independently
re-measured evidence in this tree.

| Identifier | Value | Recorded in |
|---|---|---|
| texture example | `0x6B6CD7B43802AB3F` | `README.md` CLI example |
| HugTorso mesh | `0x38433B86B7A98701` | `ModelTexturesTests` |
| HugTorso material | `0x131C76995DBA2E52` | `ModelTexturesTests` |
| HugTorso packet | `0xDE496FBA31FC38CC` | `ModelTexturesTests` |
| HugTorso texture | `0xDA337B683BD46F87` | `ModelTexturesTests` |
| HugTorso skin | `0x84316AA817823056` | `ModelTexturesTests` |

Format research was cross-checked against bff by widberg; see
`THIRD-PARTY-NOTICES.md`. Nothing in these notes should be read as a claim that
every listed asset is previewable or exportable. The supported behavior is the
one described by the current README and source.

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
