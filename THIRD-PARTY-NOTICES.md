# Third-party notices

APTStudio restores its dependencies from NuGet; the packages and their source
are not vendored here.

## Ww2Ogg.Core

Wwise packed Vorbis WEM files are converted with
[Ww2Ogg.Core](https://github.com/coconutbird/ww2ogg-core) 1.0.0, a .NET port of
[ww2ogg](https://github.com/hcs64/ww2ogg) by Adam Gashlin (hcs), which includes
helpers derived from the Xiph.org Foundation's Tremor implementation.
`Ww2Ogg.Core.dll` embeds the standard and aoTuV 6.03 packed codebook files
distributed with [ww2ogg 0.24](https://www.hcs64.com/files/ww2ogg024.zip).
Include the notice below when redistributing that assembly. The
[upstream license](https://github.com/coconutbird/ww2ogg-core/blob/7634f09b42dd03ef4e41106da698574c2889f12b/LICENSE)
at the package revision follows.

BSD 3-Clause License

Copyright (c) 2002, Xiph.org Foundation
Copyright (c) 2009-2016, Adam Gashlin (hcs)
Copyright (c) 2025, ww2ogg-netcore contributors

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

- Redistributions of source code must retain the above copyright notice,
  this list of conditions and the following disclaimer.
- Redistributions in binary form must reproduce the above copyright notice,
  this list of conditions and the following disclaimer in the documentation
  and/or other materials provided with the distribution.
- Neither the name of the Xiph.org Foundation nor the names of its
  contributors may be used to endorse or promote products derived from this
  software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED. IN NO EVENT SHALL THE FOUNDATION OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

## MIT notices

| Component | Use | Copyright and source |
|---|---|---|
| [BCnEncoder.Net](https://github.com/Nominom/BCnEncoder.NET) 2.3.0 | BC texture decoding; APTStudio uses the MIT option | Copyright 2020 Nomi Lakkala ([LICENSE-MIT](https://github.com/Nominom/BCnEncoder.NET/blob/74eda8a330759d81e6307f19aefc547e40687825/LICENSE-MIT)) |
| [CommunityToolkit.HighPerformance](https://github.com/CommunityToolkit/dotnet) 8.4.0 | Dependency of BCnEncoder.Net | (c) .NET Foundation and Contributors. All rights reserved. (package `License.md` and `.nuspec`) |
| [K4os.Compression.LZ4](https://github.com/MiloszKrajewski/K4os.Compression.LZ4) 1.3.8 | LZ4 decompression | Copyright (c) 2017 Milosz Krajewski ([LICENSE](https://github.com/MiloszKrajewski/K4os.Compression.LZ4/blob/f5a25b7d72e2e41550fe20662597169ff11c3b60/LICENSE)) |
| [NVorbis](https://github.com/NVorbis/NVorbis) 0.10.5 | Ogg Vorbis decoding in Desktop; also a Ww2Ogg.Core dependency | Copyright (c) 2020 Andrew Ward (package `LICENSE`) |
| [bff](docs/references.md#dpc-container-comparison) | DPC format reference only; no bff code included or adapted | Copyright (c) 2023 widberg ([LICENSE](https://github.com/widberg/bff/blob/27d1a4e4521365b5ff2f62ed0eb8c2ecbeb57f63/LICENSE)) |

Retain `License.md` and `ThirdPartyNotices.txt` from the
CommunityToolkit.HighPerformance package when redistributing the assembly.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
