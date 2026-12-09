# Parsed formats

These notes describe the layouts and validation implemented by the parsers.
Corpus measurements refer to the supported Resonance build; this repository
contains no game files. An observed value or a parser limit does not by itself
establish a format rule.

All multi-byte values are little-endian. `u8`, `u16`, `u32`, `u64` and `f32`
have their usual sizes. `align8(x)` means `(x + 7) & ~7`. Sizes and offsets in
object headers are byte counts unless explicitly marked as 32-byte sectors.
Offsets in a layout table are relative to the structure named by that table.
A field described as "not interpreted" is skipped or preserved, not assumed to
be padding.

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

Class hashes and their parser constants:

| Class | Hash | Source |
|---|---|---|
| `Bitmap_Z` | `0xE9659CD1C3F3326D` | `BitmapHead.ClassHash` |
| `Mesh_Z` | `0x7703A856BA5776DD` | `MeshHead.ClassHash` |
| `Skin_Z` | `0x53E24BDB95306A09` | `SkinHead.SkinClass` |
| `Animation_Z` | `0x622C802CCCFE934F` | `AnimationHead.AnimationClass` |
| `Material_Z` | `0x310BB7F1CFC1D4FF` | `MaterialHead.MaterialClass` |
| `MaterialAnim_Z` | `0x41BB11CBB6797865` | `MaterialHead.AnimClass` |
| `Skel_Z` | `0xE79F968CBA6651AC` | `SkeletonHead.SkeletonClass` |

`AsoboHash` is CRC-64/ECMA-182 with polynomial
`0x42F0E1EBA9EA3693`, non-reflected, initial value 0, and ASCII `A`-`Z`
lowercased before hashing.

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
hashes. Declared body sizes range from 126 to 2,168 bytes (105 to 2,147 stored,
885 to 39,827 unpacked). Objects use 0 to 17 slots (maximum slot index 56)
and 137 distinct codes, up to 34 bytes before the terminator. No measured
code contains a non-printable byte or an interior NUL. Of the 235,418
objects, 873 have a nonzero reference count (maximum `uint.MaxValue`), five
have a nonzero stored mask with no nonzero slot hash, and none sets a stored
mask bit above 57. An independent byte-level check reproduced the header
arithmetic for all 235,418 objects; the decoder accepted the full set.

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
- Code bytes beyond the observed ASCII forms and mask bits 58..63 have no
  verified meaning; the parser preserves both.
- A name hash is not a unique physical identity. The 66,053 distinct material
  name hashes occur at 235,418 embedded offsets, with up to 313 occurrences of
  one hash. Consumers that use the hash as an identity collapse those bodies.
- The parser requires the code table to start immediately after the code
  string; all 235,418 embedded objects satisfy that layout. No other table
  offset was observed.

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
| 0x06, 0x15 | linear4 | 4 | neutral white for the verified all-FF 0x06 payload; otherwise none |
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

The format key is the low byte of the `u16` at 0x64. BC1, BC3, BC4, BC5,
BC6H, BC7 and R16 are decoded. A 4096x4096 BC7 image was compared byte-for-byte
with an independent decoder. The decoder supports flat, single-surface
textures up to 8192 pixels per dimension. Cube, volume and multi-surface
textures can be listed but are not decoded.

The 0x1E BC4 identification follows a gradient comparison and independent
BC4 controls. A decoded 0x1E body from the game is a coherent grayscale
surface, so it is previewable and exportable; it is not treated as base color
for model shading. BC5 has the same auxiliary restriction. The 0x21 BC6H
identification was checked by decoding the same `COMMON.DPC` 0x0021 body with
this decoder and with an independent `texture2ddecoder` BC6 decode; both
produce the same coherent image. BC6H stores linear HDR values; the 8-bit
preview applies Reinhard compression and a gamma 2.2 approximation, not the
piecewise sRGB transfer curve. That transform is a display conversion: the PNG
and preview retain neither the stored half-float values nor their original
range, so they are not evidence of stored-value fidelity. Signedness is not
established, so the unsigned format is assumed. Temporary float staging is
bounded to 16 MiB by decoding block-row strips; the full 8-bit result remains
subject to the same 8192 dimension cap as the other codecs. Only flat 0x21
bodies are previewable; the much larger cube set remains a cube-layout
limitation. As a synthetic check, setting every endpoint channel to the 10-bit
value `0x200` and every index to zero produces display value `203` after BC6H
unquantization, half-float conversion and the display transform.

The 0x0C R16 interpretation is unsigned normalized. Corpus samples form a
continuous height-like field centred near `0x7FFF`; the decoded 2048x2048
control is a coherent topographic image rather than noise. 0x11, 0x15 and
0x19 have no established channel encoding and stay unsupported. The 0x06
key is header-eligible for base color, but decoding succeeds only when every
byte of the **selected mip's stored slice** is `0xFF`; the decoder then returns
opaque white. This is the measured neutral diffuse use (25,352 slot-0
references in the full material census; 21,624 in the mesh-declared subset
below). A nonuniform selected mip is a linear image whose channel order is not
established, so it stays unsupported instead of being painted with a guessed
order.

### Measured corpus coverage

The following inventory was read from the installed Resonance 1.3.0.0 corpus
on 2026-12-08 with `AssetCatalog` and `MaterialDecoder`. Counts are logical
bitmap rows and distinct physical bodies (`body archive + body offset`).
`Header eligible` is `TextureDecoder.CanDecodeMip0`; `Base eligible` is
`TextureDecoder.CanUseAsBaseColor`. These are header predicates, not proof
that every body decodes: payload checks, the 0x06 all-FF rule, LZ4 framing,
and resource limits are applied later. A logical row can carry the same
physical body under several names.

| Low key | Raw keys | Rows | Bodies | Header eligible | Base eligible | Note |
|---:|---|---:|---:|---:|---:|---|
| 0x06 | 0006, 0206 | 647 | 98 | 647 | 647 | Only the all-FF 4x4 neutral payload is accepted |
| 0x0C | 000C | 628 | 336 | 628 | 0 | R16 unsigned normalized scalar |
| 0x11 | 0011, 0211 | 561 | 219 | 0 | 0 | linear8, channel encoding not established |
| 0x15 | 0015 | 14 | 1 | 0 | 0 | linear4, channel encoding not established |
| 0x19 | 0219 | 6 | 1 | 0 | 0 | linear16, channel encoding not established |
| 0x13 | FF13 | 8,104 | 4,248 | 0 | 0 | volume layout not decoded |
| 0x16 | FF16 | 2,026 | 1,062 | 0 | 0 | volume layout not decoded |
| 0x1B | 001B, 021B | 43,417 | 6,255 | 43,379 | 43,417 | BC1; 38 non-flat or multi-surface rows are not previewed |
| 0x1D | 001D, 021D | 61,780 | 11,203 | 61,761 | 61,780 | BC3; 19 non-flat or multi-surface rows are not previewed |
| 0x1E | 001E, FF1E | 9,166 | 2,983 | 9,164 | 0 | BC4-class auxiliary data; 2 multi-surface rows are not previewed |
| 0x20 | 0020, 0220 | 1,123 | 155 | 1,123 | 0 | BC5-class auxiliary data |
| 0x21 | 0021, 0221 | 5,519 | 2,824 | 60 | 0 | BC6H; 5,459 cube rows are not previewed |
| 0x23 | 0023, 0223 | 1,113 | 567 | 1,037 | 1,113 | BC7; 76 volume rows are not previewed |

The scan covered 134,104 logical rows and 29,952 physical bodies. Cube rows
total 5,489, volume rows 10,215, and multi-surface rows 5,509. The raw key is a
16-bit field; the observed high-byte groups are `0x02xx` and `0xFFxx`. The low
byte selects the established family/codec and passes the current chain checks;
no separate meaning for the high byte is established. No unknown low-byte
identifier was observed; unsupported coverage is the known 0x11/0x15/0x19,
volume and non-flat families, not an unidentified codec.

A separate physical-body decode census distinguishes header eligibility from
successful decoding: 21,583 bodies were header-eligible, 21,574 decoded, and 9
failed. The failures were five `0x0006` and four `0x0206` bodies whose selected
mip was not the all-FF neutral pattern. The 0x0211 linear8 group has 129
physical bodies and zero header-eligible entries; it is not a hidden codec.

The model-declared material join used the counted link-block name arrays from
every physical `Mesh_Z` body. It found 58,779 distinct declared material names
and 224,197 material occurrences. All 224,197 occurrences have slot 0. The
slot-0 references use only `0x06` (21,624), `0x1B` (148,489), `0x1D` (1),
`0x23` (117), `0x21D` (53,928) and `0x223` (38); each is base-color-eligible
under the header rules above and the reported slot-0 draws additionally
completed decode. The unsupported auxiliary keys occur in other filled slots
(`0x1E` 34,092; `0x20` 2,634; `0x21` 128; `0x11` 463; `0x0211` 976; `0x19` 5;
plus the remaining raw variants), which confirms that a slot-0-only preview
cannot claim complete material coverage. 916 slot references name several raw
format keys for one texture hash; the occurrence-level selection rule remains
required.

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
| +0x1C | u32 | not interpreted |
| +0x20 | f32 | not interpreted |
| +0x24 | f32 | not interpreted |

Positions are three `f32` values at vertex offset +0, +4 and +8. For stride 32
or 36, UVs are two half-precision floats at +20 and +22, and a signed byte
triple at +16, +17 and +18 is a shading-normal direction after dividing by 127.
The measured raw length is 0.987..1.000 across the controls, so the direction is
normalized before lighting rather than assumed unit length. The
signed byte triple at +12..14 is also a direction candidate but is nearly perpendicular
to most measured face normals; it is a tangent candidate, not a second normal.
No tangent handedness or universal front-face convention is established. For
the measured controls all three stored normals are opposite the triangle cross
on 96.6-100% of non-degenerate triangles (corner-level agreement is higher), so
the preview keeps two-sided fill and does not use
winding for culling or a front-face rule. An index set is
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
project the full indexed surface. For split skin binding it also checks the
12-byte fixup following the group table for each draw: the first two `i32`
fields both select the same-index vertex and index set. The third field is
not used. Only when all selectors corroborate the draw ranges does the
surface expose per-set vertex counts for binding to skin weight blocks.
Mesh thumbnails call `MeshBodyLoader.ReadThumbnailGeometry`, which projects every
measured index set through `ReadSkinProjection`/`ToSurface`; the geometry-only
`MeshBodyLoader.Read` path still uses `ToGeometry` and rejects multiple sets.
The CLI `mesh` command groups rows by physical occurrence, decodes each distinct
body once and reports bounds through `ToSurface`, so a multi-index-set body is
not rejected solely because its bounds need the full indexed surface.

### Mesh link block

The material link block at 0x33 has a 16-byte prefix:

| Offset | Type | Field |
|---:|---|---|
| +0x00 | u64 | leading material/name hash |
| +0x08 | u32 | marker; must be 8 |
| +0x0C | u32 | counted name count, 2 to 64 including the leading name |

Names start at 0x43. The reader takes `count + 1` `u64` values: a leading
hash, `count - 1` material names, and a final hash that repeats the leading
hash. All 42,470 measured local mesh rows (37,815 archive-qualified body
offsets) had marker 8, a count from 2 to 64, the repeated hash and space for the
table. The cap of 64 is the largest observed count. If the prefix, count or
terminator does not match, the mesh remains usable without material names.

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
itself damaged may still be considered for the compact variant. The compact
path is covered by synthetic inputs; the streamed layout is the primary
measured path.

Preview renders are inspection views, not a reproduction of the game's shader.
Where the existing resolver establishes a material dependency, it samples slot
0. A 235,418-occurrence material census measured slot 0 as `sDiffuse` on
235,413 occurrences; slot 13 (`sNormalRoughMetal`) is filled on 81.81% and slot
2 (`sBlendMask`) on 28.66%, but no other layer is sampled. The material table
has 58 slots; only slot 0 is decoded and painted. Slot names are the inherited
editor table; the measurements use slot indices. Format keys `0x1E` (measured
BC4-class) and `0x20` (measured BC5-class) were not observed in slot 0; they
appear in auxiliary layers such as slot 2, 3, 8, 23, 27-30 and 48 and are not
base color. Alpha is present in some slot-0 bodies, including measured
punch-hole coverage on `CODE_HAIR`, `CODE_HAIR_HQ`, `CODE_SPEEDTREE_LEAF` and
`CODE_FOLIAGE_TREE`, but no cutoff, blending or decal rule is established; the
preview therefore forces opaque RGB and applies no alpha test.

`CODE_CORNEA` is a confirmed transparent overlay, not an opaque white surface.
On skin `1A7085B8653C17DB` part 6 (`173579AE0D870E51`) draw 0 is `CODE_EYE`
with slot 0 `9FFED3071A920898`; draw 1 is `CODE_CORNEA` with slot 0 the
verified 4x4 neutral white bitmap. Painting draw 1 opaque covers the iris. The
preview omits that draw and reports it as transparent. This is a per-material
policy for one measured code, not a general transparency model; other alpha,
blend and decal behavior remains unapplied.

`CODE_EMISSIVE_RANDOM_BLEND_EROSION` is the other measured effect overlay.
All 20 material occurrences use one slot pattern: neutral white slot 0 plus
emissive and custom masks and no base-color texture. On Sophia part 5
(`309C6252D0E5BABA`) the mesh repeats the body coverage and paints long white
sleeves over the real underdress and skin. The preview omits this code as a
transparent/effect draw; the draw stays in the surface and is counted in the
transparent diagnostic. This is a code-level policy supported by the complete
slot pattern, not a character-specific exclusion.

The 0x06 neutral bitmap is still decoded and its white pixels are available.
A draw whose slot 0 is the verified all-FF neutral bitmap is reported as
`neutral white`. On a skin part, a control-mask value in the stride-32
`R8G8B8A8_UNORM` attribute at `+28..31` is the measured auxiliary-overlay
pattern: the material has no base-color texture and the mesh overlaps the
ordinary character. The preview omits that draw and reports it as auxiliary;
the ordinary character and its real textures remain. This is a structural
heuristic (neutral-white slot 0 plus a measured control-mask shape), not an
exclusion of every neutral-white mesh and not proof of auxiliarity. Arbitrary
vertex colors and the all-FF sentinel are kept. Standalone meshes keep every
draw, including the neutral-white COMMON control, because the rule was sampled
in the context of composite skins.

The `+28..31` bytes are preserved as an original mesh attribute under the
application attribute name `_APT_VERTEX_COLOR` when auxiliary geometry is
exported. They are not used as automatic base color. A 010 template calls them
`COLOR` as `R8G8B8A8_UNORM`, while the standalone Mesh_Z importer records the
all-`FF` sentinel for ordinary stride-32 vertices. The field's use as final
albedo is not established, and the saturated red/blue gradients in the
auxiliary meshes are not applied as surface color. Stride 36 uses `+28` for a
second UV pair and has no color field in the measured layout.

Geometry is drawn two-sided. Unposed mesh, thumbnail and bind-pose skin shading uses the
stored +16..18 normals when every projected stream carries them and falls back
to face normals otherwise; the posed preview receives deformed positions
without transformed normals and therefore uses face normals. A raw bitmap needs
only the chosen mip read. Model previews prefer the largest stored mip at or
below 512. When the chain has no such mip, the smallest decoded source that
fits a 16 MiB RGBA allocation is box-downscaled to 512; a source above that
bound is reported as policy-limited, not as an unsupported format. The model
preview keeps at most 32 MiB of decoded images per composite and reports every
texture it had to drop. A 16 MiB decoded-body budget applies to LZ4 because that
storage requires expanding the whole chain; raw chains bypass it because only
the selected mip is read.

### glTF/GLB export

`exportmodel` writes binary glTF 2.0. One skin part becomes one glTF mesh, and
each `MeshDraw` becomes one primitive, so part boundaries and draw material
assignments survive export. The four modes are `geometry` (positions, normals
and indexed triangles), `textured` (adds UVs, materials, textures and tangents),
`rigged` (adds joints and weights) and `rigged-textured` (all attributes).
Positions and stored normals are exported in every mode; first UVs, tangents and
materials are exported only in textured modes. Normals are normalized because
the stored signed-byte values are not unit length. Tangents are generated from
positions, normals and UVs; the fourth packed tangent byte is not trusted for
handedness. Second UVs and morphs are not exported. A standalone mesh uses a
unique skin-part packet sequence for multi-draw material order; incompatible
bindings are reported as ambiguous. Rigged modes never substitute a static pose
for a missing skeleton.

No axis or scale conversion is applied. The measured game geometry is Y-up,
which is the glTF convention; Blender's importer converts that to its Z-up
scene. Stored units are preserved. Triangle
winding is reversed from `(a,b,c)` to `(a,c,b)` because measured game faces wind
clockwise relative to the stored normals. On Sophia, 387,610 of 388,069
measurable faces opposed their vertex normals before correction and only 593
remained opposed after it; the residual cases have internally inconsistent
stored normals, not a second global convention.

### Material bindings

Textured exports resolve every populated material slot, not only slot 0.

| glTF input | Source | Evidence |
|---|---|---|
| base color | slot 0 `sDiffuse`, full-resolution PNG | verified base-color slot |
| normal | slot 3 `sNormal` when present, otherwise derived from slot 13 | slot 3 is a direct normal map; BC5 Z is reconstructed |
| metallic-roughness | derived from slot 13 `sNormalRoughMetal` | LinteX conversion: R metal, B rough; glTF uses G rough, B metal |
| occlusion | slot 38 `sOcclusion` when present | named occlusion slot; R channel drives glTF occlusion |
| emissive | slot 15 `sEmissive` when unambiguous | named emissive slot |
| opacity | slot 7 `sOpacity` / slot 41 `sAlphaBlendMask`, or slot-0 alpha for measured alpha families | explicit slot or measured hair/foliage/cornea codes |

The slot-13 packed mapping is taken from LinteX's `_make_surface_maps`
conversion (read-only reference; no code copied): R = metalness, G = normal X,
B = roughness, A = normal Y. Decoded character samples agree with that split
(G/A near 0.5 on flat surfaces, B varying as roughness, R low). The normal map is
reconstructed as `R=G`, `G=A`, `B=sqrt(1-X^2-Y^2)`, and the metallic-roughness
map as `G=B`, `B=R`. The normal Y direction follows that reference and Blender
visual comparison, not an independent game-frame oracle; it remains an
assumption at the renderer level. The textures are embedded at full resolution
and deduplicated by content. Materials whose code is `CODE_SSS*`, `CODE_SKIN*`,
`CODE_EYE` or `CODE_CORNEA` set `metallicFactor = 0`; other materials use the
stored metalness channel. `doubleSided` remains true.

A known alpha family (`CODE_HAIR*`, `CODE_FOLIAGE*`, `CODE_SPEEDTREE*`,
`CODE_DIFFUSE_OPACITY_MASK`, `CODE_GLASS*`, `CODE_CORNEA`) uses `alphaMode =
BLEND` with the stored slot-0 alpha, or a slot 7/41 opacity map composited into
the base-color PNG. The measured eyebrow and eyelash materials use
`CODE_DIFFUSE`, a control-mask `+28..31` surface and a non-opaque base texture;
those are exported with `BLEND`. A measured lash card can carry its own
`CODE_DIFFUSE` record without the control mask while sharing the same slot-0
base-color body as a control-mask eyebrow/eyelash draw in the same skin. That
shared texture is treated as the established alpha family and exported with
`BLEND`; unrelated diffuse materials stay opaque. Other materials stay opaque
even when their BC3 alpha channel is nonzero, because no general cutoff or
blend rule is established.

The measured cloth-fringe draws (`B68C7A6EED17345F` and `422FE617F6E0C4F6`)
use `CODE_SSS` material `072AEFEEEC238DAA` with the 1024x1024 slot-0 atlas
`7D59AC131867FF0D`; the atlas alpha is the only mask (77% zero, no slot 7/41).
A Blender control with the slot-0 alpha connected and `BLEND` produces the
individual strands instead of opaque cards. The material code does not
establish that alpha behavior, and no independent mask or tint input was
found. The exporter therefore leaves this fringe opaque and records the
limitation rather than adding a general `CODE_SSS` alpha rule.

Auxiliary effect overlays are omitted from the visible-model skin export. The
measured pattern is neutral-white slot 0 plus a control-mask `+28..31` attribute:
a mid-gray RGB, two near-zero channels, a fixed 128 or near-white channel, or one
dominant near-white channel. Arbitrary per-vertex colors do not match, so an
ordinary neutral-white part with arbitrary color data stays in the visible
model. The measured `CODE_EMISSIVE_RANDOM_BLEND_EROSION` effect geometry is
also omitted by its established code; on Theseus it is the light shirt-shaped
overlay at `part_24_0x5E46DAA1B282CDE6` with material
`0xC9B3E820E6BE94D3`. Standalone mesh exports do not apply this filter. A 120-skin sample
(1,217 parts) flagged 64 control-mask parts; the
same sample kept 120 sentinel-white parts and 10 white parts with arbitrary
colors. On Sophia the rule removes parts 04, 05, 21, 23, 68 and 71 but keeps the
underlying character, eyes, cornea and real fabric parts. Every omitted part is
reported. `--include-auxiliary` exports the complete source geometry, including
those parts with weights, textures and `_APT_VERTEX_COLOR`; it applies to
geometry-only and textured modes alike. An included effect overlay is not forced
invisible: it keeps its base color, emissive/auxiliary textures and
normal/roughness maps where they resolve. The ordinary preview hides these
overlays by the same structural rule.

`--textures` writes a sibling `<model>_textures` folder with the associated
slot textures of exported draws, including slots with no standard glTF
binding. Use `--include-auxiliary` to collect the omitted overlays' slots.
Files are named by material hash, slot index, binding, texture hash and a short
physical-body tag. Repeated references with identical PNG output are written
once; later manifest rows reuse that file and say `shared decoded body`. This
keeps different contextual bodies distinct before output deduplication. Full mip-0 channel data is
written for every decoded format: BC1/BC3 keep all four decoded channels, BC4
uses 8-bit single-channel grayscale PNG, R16 preserves its 16-bit grayscale
samples, and BC5 keeps R/G. `textures.txt` records the slot, binding, hash,
dimension, raw format key and notes. Ambiguous, missing or unsupported bodies
are listed explicitly rather than silently omitted. BC6H is the only lossy
sidecar conversion: only the existing tone-mapped 8-bit display form is
available, and the manifest says the HDR values are not preserved. R16 sidecars
keep all 16 bits; only their on-screen preview is 8-bit.

The measured eye-cover draw is `CODE_CORNEA` on Theseus and Sophia. One
measured skin (`0F886A71C91D62F6`, part `3F3A86A6EC1480A0`) stores the same
neutral-white 4x4 slot-0 and 32x32 normal pair as `CODE_DIFFUSE` beside a
`CODE_EYE` draw. The ordinary export keeps that primitive and its weights but
publishes `alphaMode = BLEND` with factor alpha 0 and no surface maps, so the
decoded iris and sclera remain visible. `--include-auxiliary` retains the
documented faint white approximation (0.1) with the associated maps for
complete inspection. The cornea geometry, primitive, weights and textures are
preserved in that complete path.

`KHR_materials_transmission` was tested on the same cornea. Blender imported
transmission weight 1 and IOR 1.376 with refraction enabled, but EEVEE rendered
it as dark glass unless the scene enabled raytracing; Cycles was clear. It is
therefore not used for ordinary exports, which must stay clear without renderer
setup. This remains a visual approximation, not the game shader. Slot 22
`sWetnessAO` and slot 24 `sMetalRoughAO` lack established channel orders and
remain sidecar inputs. Ambiguous emissive or wetness candidates are reported
without forcing a binding.

Rigged export uses the skeleton bone order as the joint order. Joint nodes carry
the bind-local transform, the skin stores inverse bind matrices, and
`JOINTS_0/WEIGHTS_0` plus `JOINTS_1/WEIGHTS_1` preserve up to eight influences.
Duplicate palette slots are combined, weights are normalized, and a rigid
stride-12 vertex exports one influence at weight 1. Rigged export refuses a
skin without an authoritative skeleton; request a static mode to export its
bind pose.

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

Before the vertex block, the parser looks for a simple packet table ending at
`block - 4`. For `n` from 1 to 64 it tests a start at `block - 8 - n * 16`:

| Packet layout | Field |
|---|---|
| i32 at start | packet count; must equal `n` |
| `n * 16` bytes at start + 4 | simple packet records |
| i32 at record + 12 | must be zero for every record |
| u64 at start + 4 | first material signature |

The simple table occupies `4 + n * 16` bytes from `start` to `block - 4`.
The `u32` at `block - 4` is `1` for the single-block layout. In the four
measured split skin parts it is two or three, equal to the number of
consecutive weight blocks and indexed mesh streams. Their packet field at
record `+8` selects the draw's buffer. The parser checks packet count and these
selectors against the exact split mesh surface. The `u64` at record `+0` is a
material signature. If the signatures uniquely identify the mesh's declared
materials and cover those declarations, a material may occur in several split
draws. A matching draw count alone is insufficient, and a failed packet check
leaves the split part shaded.

A second measured layout has variable-size records. Its packet structure
was compared with a `Skin_Z.bt` template:

| Variable packet | Field |
|---|---|
| +0x00 | u64 material signature |
| +0x08 | u32 draw-buffer selector |
| +0x0C | u32 morph count |
| +0x10 | morph records |

Each morph record is `u64` hash, `u32` unknown, `u32` unknown, `u32`
name length including the NUL, the name bytes, and a `u64` secondary hash.
For a multi-draw part whose simple table failed, the parser scans a 1 MiB
window for a `u32` equal to the draw count, walks the morph records, and
accepts only when the walk ends exactly at `block - 4`. On a split part the
`+8` selector must equal that draw's index set. Single-draw morph tables are
left unparsed because they cannot change draw order. The 1 MiB window is a
policy bound, not a format maximum. Nine such tables occur in
`P_SOPHIA.DPC` skin `1A7085B8653C17DB`, with 1 to 216 `CM_*`/`BS_*` morph
names; every signature matched a declared material and every walk ended at
the weight header. No variable table has been observed on a split mesh.

Split blocks must match the corresponding indexed stream vertex counts and
repeat the primary weight header's stride, flags and stream hash. Weight
records are concatenated in the same order as the projected vertices, skipping
the later block headers. Parsing the next part resumes after the final block.
The measured split shapes use strides 12 and 16. Auxiliary mesh streams and
morph semantics are not established.

`MeshData.ToSkinShape` exposes the indexed vertex total, draw count, per-draw
index sets and split counts without projecting positions or UVs. CLI
`skins`/`skin` and skin thumbnails use this counted shape.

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

- Part, packet and bone discovery are pattern-based. Measured matches do not
  establish a declared table schema.
- The stride-12 layout exposes one rigid bone index; the bytes at +4 through
  +11 are not interpreted.
- Variable-size packets are accepted only for multi-draw parts and only when
  the record walk ends exactly at the weight header. The morph record's
  unknown fields and secondary hash are not interpreted. The 1 MiB table
  window is policy, not a measured maximum.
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
  `1e-7` and `6e-8` in both orders. A measurement across all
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
| +0x11C | i32 | parent index, `-1` or `0..count-1` |
| +0x120 | i32 | next sibling index, `-1` or `0..count-1` |
| +0x124 | i32 | previous sibling index, `-1` or `0..count-1` |

All 16 matrix elements are checked with `float.IsFinite`; non-finite values
are rejected. The fourth matrix column must be `(0,0,0,1)` within `1e-3` in
the stored row-major layout. Absolute pose replacement treats a bind local as
a row-vector `S * R` transform: the rotation is replaced while the per-axis
scale and translation are kept. Sheared or reflected bases are rejected.

Parent indices are range-checked and parent cycles, including self-parent, are
rejected at parse time by an iterative `O(count)` walk. Multiple roots remain
legal. The `+0x120/+0x124` fields are reciprocal next/previous sibling links.
They are range-checked but are not parent links, so the parent-before-child
ordering rule does not apply: a next-sibling value normally points forward.
A 474-bone control had 473 non-root bones with parent values below their own
index, and all 333 nonempty sibling links were reciprocal; the retained Noesis
importer also reads `+0x11C` as parent. The parser exposes the sibling fields
as stored but does not use them to build the hierarchy.
`SkinDeformer.BuildPose` independently guards parent cycles for directly
constructed `SkeletonData`.

The rest of each record and the tail after the last record are not
interpreted. The scanner finds skeletons by searching non-Common archives for
the class bytes `AC 51 66 BA 8C 96 9F E7` and validating the total extent.

Known limitations:

- Hierarchy shape beyond parent acyclicity is not validated. In particular,
  sibling links may disagree with parent links.
- The sibling fields are exposed as stored. Reciprocity held for all 333 links
  in the 474-bone control, but they are not used to build the hierarchy.
- Root-zero skins have no explicit skeleton authority. A probe of
  `001E81247A279CBA` found its 9 palette names match 219 distinct full
  skeleton palettes, so name overlap cannot select one; the UI keeps the
  no-skeleton outcome.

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

A verified packed body contains three counted arrays followed by the fixed
fourteen-byte footer:

    u32 nodeCount
    nodeCount * { u64 nameHash, u32 bitOffset }
    u32 floatCount
    floatCount * f32
    u32 wordCount
    wordCount * u64
    footer (14 bytes)

`wordCount * 8` bytes are stored even when `packedBits` ends on a qword
boundary; one trailing zero qword is allowed and measured. Bit zero is the byte
immediately after the stored word count. For counted bodies the `00 04` bytes
are part of the first node's translation descriptor. The fallback position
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

The measured packed rotation uses `W = 16`, `B` in 2..17, and resets all three
components from the new base at keys 0, 32, 64, ... . Each delta is a
`(B-1)`-bit magnitude followed by one sign bit; sign 0 adds and sign 1
subtracts. The base is unsigned offset-binary and the builder uses
`c = 2v/(2^W-1) - 1`, `w = sqrt(abs(1 - x*x - y*y - z*z))` with binary32
intermediates and no runtime normalization. The preview normalizes at the
`SkinDeformer` boundary; that is an API policy, not runtime semantics.
One-bit rotation components are unverified and unsupported. A counted node
using that width is reported as unreadable; other readable nodes remain
available as a partial diagnostic clip.

Keys are `0..keyCount-1`. The sample timebase is 30 Hz unless footer flag
`0x100` is set, then 60 Hz. The runtime selects the key at or before the time
and interpolates toward the next key; it clamps at the final key. No
`groups - 1` tail is omitted. Translation and scale use the counted float pool:
a static scalar index reads three floats, and a dynamic vector uses an origin
and extent with `origin + extent * u/(2^B-1)`. The optional output `+0x30`
reference adds translation and multiplies scale; rotation bypasses it. These
translation and scale semantics are research-established from the sampler; the
APTStudio preview does not apply translation, scale or root motion.

The counted-layout reader tests every fully valid bone candidate, largest first,
and accepts a layout only when the node table, float pool and stored word array
join the footer with no bytes unaccounted for. In the measured 60,012-body packed
corpus every body resolves one exact join and decodes completely. A body with
multiple exact joins keeps the
selected table and `Ambiguous` evidence but publishes no verified layout; the
measured corpus has zero such bodies. A counted layout with any unreadable node
is reported as partial, not complete; the measured corpus has zero partial
accepted bodies. Decode correspondence was measured on six exact occurrences
(7,057 comparisons, 0 missing bones or keys, 0 invalid indices, median 0 degrees,
maximum 0.056 degrees). That sample does not compare every corpus clip, and the
six 30 Hz controls do not independently validate 60 Hz playback.

Counted clips use the verified key grid in the diagnostic preview: frame `f` is
at `f / keyRate`, the loop span is `keyCount / keyRate`, and the final key is
held for one full interval before wrapping. That endpoint hold is a preview
policy rather than native interpolation. Legacy inferred clips use duration
mapping. Pose application remains unverified: replacing
bind-local rotation leaves substantial stretch, and a relative application
`bindLocalR * sampled` reduces it but is not established. The ordinary Desktop
inspector disables animated deformation and presents clip metadata plus the bind
pose; decoded rotations remain diagnostic output, not supported animation
playback.

### Frame-table encoding

The parser scans a window of at most 4096 bytes in four-byte steps and
considers at most 16 candidate `u32` counts (1 to 200,000) whose following
`u16` frame values fit before the footer. The maximum value must be within 2 of
`duration * 60`; the parser reports the entry count and how many entries equal
that maximum. That 60 Hz relationship is an inferred timing rule, not an
independent format fact. The count of entries at the maximum frame is not a
verified track or key count; the UI/CLI calls it "entries at max frame".
Frame-table bodies are metadata-only in the current UI; playback is not
implemented.

### Table discovery limits

Bone-table discovery is an inferred heuristic scan, not a pointer-driven format
fact. The outer scan advances two bytes at a time and considers a `u32` count
(1 to 4096) followed by that many 12-byte records. Inner record validation is
capped at 262,144 attempted records per body (64 full 4,096-record tables); the
same budget bounds the summed record counts of the candidates later tested for a
counted join. When that cap is exhausted, discovery stops, publishes no bones and
reports `ScanExhausted = true`; the narrower legacy fallback is not run. Every
fully valid candidate found in a non-exhausted scan is tested, largest first, and
a candidate is accepted only when its node table, float pool and word array join
the footer. If at least one candidate joins, the largest join is retained as
table evidence; more than one join sets `Ambiguous` and publishes no verified
packed layout. If no candidate joins, the legacy inferred path scans from the
prior stream origin and fails closed on its own exhaustion. `BoneTable` carries
the selected offset, selected count, number of fully valid candidates and an
ambiguity flag. When no counted layout joins and candidates tie on the largest
record count, the earliest is kept. `Found = false` with `ScanExhausted = false`
(`AnimationTableDiscovery.None`) means no table was selected and the scan was
not exhausted; it is not proof that no table exists. The inspection cap does not
bound the outer offset scan or reconstruction of the selected table; those stay
linear in the body length on the normal decoder path.

Frame-table discovery keeps the first matching candidate, counts later matches,
and sets `Ambiguous` when more than one was seen. Reaching the 16-candidate cap
after a match makes that match provisional and sets `ScanExhausted`; the counts
and evidence remain metadata only.

All discovery evidence is byte-derived, but the table location, selection rule
and format role remain inferred. A selected table is not verified format truth.
Synthetic boundary fixtures establish the policy behavior, not compatibility
with every shipped body.

Four frame-table controls with footer `0 / -1 / 0xFFFFFFFF` had link durations
116.16667, 5.33333, 2.33333 and 4.9 seconds and inferred table sizes 3,147,
94, 940 and 5. All four satisfied the 60 Hz maximum rule.

Among 64,203 distinct animation bodies, 60,012 were packed and 4,191 were
frame-table. Selected packed tables had 1 to 507 records (median 92), with
no bone scan exhausting its budget. Thirty packed bodies repeat a bone name;
the clip binding uses the first track for that name. Frame-table discovery
found a candidate in 4,183 bodies, with 3,634 ambiguous results and 831 scans
stopping at the 16-candidate cap. The eight measured misses show zero frame
entries and no discovery status. An exhausted scan is reported as such even if
it finds no candidate. These counts describe a heuristic, not verified
frame-table identities.

Known limitations:

- Packed rotation **decode** is verified for the counted subrecord: width,
  32-key group resets, sign-magnitude deltas, the 30 Hz grid established by the
  measured controls and the final-key clamp. Skinned playback is not supported.
  The engine rest/reference transform, relative versus absolute pose
  application, translation/root-motion application and authoritative
  animation-rig occurrence remain unverified.
- The counted selector publishes no verified layout when a body has multiple
  exact joins. No such body occurs in the measured corpus, so the ambiguity path
  is covered synthetically rather than corpus-observed. Bodies with no join still
  use the legacy inferred path; the measured corpus has none. The 94-bit trailer
  and the exact meaning of extra prefix bytes remain unestablished for the
  retained legacy path.
- The 60 Hz selection follows footer flag `0x100`, but the six 30 Hz controls do
  not independently validate 60 Hz playback. The sampler comparison covers six
  exact occurrences, not every corpus clip.
- Frame-table playback is not implemented. The seven leading channels, six-byte
  rotation codec, node mapping and node-local replacement are verified; later
  channels, trailer fields, rig selection and the final retarget path remain
  unproven.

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
rows and budget. The bank work budget requires the 64-bit sum of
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
produce one entry per media row. Failed extents are remembered; duplicate
rows count as unreadable without rescanning. Unique extents are charged against a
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
- The caller extent must fit the current stream length. The RIFF size field
  is not validated; the caller extent is authoritative and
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
