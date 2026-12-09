# Technical references

## DPC container

The DPC header, map and resource-table structure was compared with
[bff](https://github.com/widberg/bff/tree/27d1a4e4521365b5ff2f62ed0eb8c2ecbeb57f63),
particularly `bff/src/bigfile/v2_128_52_19_pc/header.rs` and `mod.rs`. That
snapshot describes similar Asobo BigFile versions but does not map
`v2.128.58.19`. The layouts in [format notes](formats.md#dpc-archive) describe
the supported game build. No bff source code is included or adapted.

## Materials, meshes and skins

The material slot order and binding names come from the material table in the
Resonance 1.3.0.0 executable. Slot indices and hashes are checked against
material bodies. Authoring labels are display text: slot 8 is displayed as
`UVDestTex`, while the executable uses `UVDistTex`.

LinteX's [DPC extractor and Noesis importer](https://reshax.com/files/file/2803-resonance-a-plague-tale-legacy-dpc-extractor-noesis-script/)
document the slot 13 packed channel layout used by APTStudio: R = metalness,
G = normal X, B = roughness, A = normal Y. No LinteX code is included or
adapted. Archive and resource layouts were also compared with
[Amr Shaheen's APT_DPC_Tool](https://github.com/amrshaheen61/APT_DPC_Tool).

The [ZounaBinaryTemplates](https://github.com/ZounaModding/ZounaBinaryTemplates)
provide Ratatouille and Requiem comparisons. The
[ZounaBlender](https://github.com/ZounaModding/ZounaBlender) animation reader
provided an older-format comparison; its channel records differ from the
Resonance packed and frame-table layouts. No code from these projects is
included or adapted.

## Texture decoding

BC6H decoding was checked against
[texture2ddecoder](https://github.com/K0lb3/texture2ddecoder), an MIT-licensed
wrapper whose BCn decoder derives from Perfare/AssetStudio. No code was
incorporated.

## Attribution

[Third-party notices](../THIRD-PARTY-NOTICES.md) lists dependencies, copyright
and license sources. Package versions and content hashes are pinned by the
`packages.lock.json` file in each application project.
