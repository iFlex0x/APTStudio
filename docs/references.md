# Technical references

## DPC container comparison

The DPC header, map and resource structure was cross-checked against bff.
The [retained reference snapshot](https://github.com/widberg/bff/tree/27d1a4e4521365b5ff2f62ed0eb8c2ecbeb57f63)
contains `bff/src/bigfile/v2_128_52_19_pc/header.rs` and `mod.rs`. It documents
similar Asobo BigFile versions but does not map `v2.128.58.19`. The comparison
is structural; the layouts in
[Parsed formats](formats.md#dpc-archive) describe the supported game build.
No bff source is included or adapted.

## Mesh, skin and material research

[LinteX's DPC extractor and Noesis importer](https://reshax.com/files/file/2803-resonance-a-plague-tale-legacy-dpc-extractor-noesis-script/)
and [Amr Shaheen's APT_DPC_Tool](https://github.com/amrshaheen61/APT_DPC_Tool)
were used to cross-check archive and resource layouts. The older
[ZounaBinaryTemplates](https://github.com/ZounaModding/ZounaBinaryTemplates)
templates by 0x5abe and contributors provide Ratatouille and Requiem
comparisons. Separate Resonance mesh and skin templates of unconfirmed
authorship suggested split mesh selectors and variable-length skin packets.
APTStudio checks those structures against the game data. The owner-supplied
LinteX files are `ResonanceAPlagueTaleLegacy_DPC_Extractor.py` (32,591 bytes,
SHA-256 `48B21712505A99CD75560AC99B445632700A21E16CAC74AC4DA6FCC9A0C0BBED`)
and `fmt_ResonanceAPlagueTaleLegacy_apti_mesh.py` (100,724 bytes, SHA-256
`AB3AC7CC1753763DD4736F59E03A60BCF6DE4A4EC37A54BB613E757A3306D058`). The
importer identifies itself as v0.8o for Resonance: A Plague Tale Legacy. It was
read statically; Noesis was not available for execution against the corpus.
Its slot order heuristic, first-texture diffuse selection and hardcoded
multi-group permutation were not copied. The
[ZounaBlender](https://github.com/ZounaModding/ZounaBlender) animation reader
provided an older-format comparison; its channel records differ from
Resonance's packed and frame-table layouts. These references are not bundled
or used as implementation code.

The material slot order and binding names agree with the material table in
the Resonance 1.3.0.0 executable. Authoring labels are display text; slot 8
is displayed as `UVDestTex` while the executable uses `UVDistTex`.

The BC6H decode cross-check used
[texture2ddecoder](https://github.com/K0lb3/texture2ddecoder) (MIT wrapper;
its BCn decoder derives from Perfare/AssetStudio, MIT) as an independent
reader. No code was incorporated.

## Attribution

[Third-party notices](../THIRD-PARTY-NOTICES.md) lists dependencies, copyright
and license sources. Package versions and content hashes are pinned by the
`packages.lock.json` file in each application project.
