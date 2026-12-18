# Third-party notices for Tired's AI Monitor

Tired's AI Monitor is licensed under the GNU General Public License version 3 (see `LICENSE`). It ships with the
open-source components listed below, each under its own licence. All of these licences are compatible with GPLv3.
Their authors keep their copyright; nothing here changes their terms.

This file has four parts:

1. [Included in the release](#1-included-in-the-release): the components inside the release folder, with their
   licence texts.
2. [Downloaded only when you ask (not included)](#2-downloaded-only-when-you-ask-not-included)
3. [Separate programs (not included)](#3-separate-programs-not-included)
4. [Other](#4-other)

## 1. Included in the release

Versions are the ones in the current release build. Copyright lines are quoted as each project states them in its
package metadata or licence file.

| Component | Version | Authors / copyright (as stated by the project) | Licence (SPDX) | Project |
|---|---|---|---|---|
| Markdig | 1.6.0 | Alexandre Mutel | BSD-2-Clause | https://github.com/xoofx/markdig |
| Jint | 4.18.2 | Sebastien Ros | BSD-2-Clause | https://github.com/sebastienros/jint |
| Acornima (used by Jint) | 1.9.1 | Adam Simon | BSD-3-Clause | https://github.com/adams85/acornima |
| Microsoft.Data.Sqlite.Core | 10.0.0 | © Microsoft Corporation. All rights reserved. | MIT | https://github.com/dotnet/efcore |
| SQLitePCLRaw.bundle_winsqlite3, SQLitePCLRaw.core, SQLitePCLRaw.provider.winsqlite3 (ships as `SQLitePCLRaw.batteries_v2.dll`, `SQLitePCLRaw.core.dll`, `SQLitePCLRaw.provider.winsqlite3.dll`) | 2.1.11 | Eric Sink; Copyright 2014-2024 SourceGear, LLC | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| System.Security.Cryptography.ProtectedData | 10.0.0 | © Microsoft Corporation. All rights reserved. | MIT | https://github.com/dotnet/runtime |
| Microsoft.Playwright (.NET) | 1.65.2 | © Microsoft Corporation. All rights reserved. | MIT | https://github.com/microsoft/playwright-dotnet |
| Playwright driver (playwright-core, in `.playwright\package`) | 1.65.2 | Portions Copyright (c) Microsoft Corporation. Portions Copyright 2017 Google Inc. | Apache-2.0 | https://github.com/microsoft/playwright |
| Node.js runtime (in `.playwright\node`, used by the Playwright driver) | 26.14.0 | Copyright Node.js contributors. All rights reserved. | MIT, plus the licences of its bundled parts | https://nodejs.org |
| SmartReader | 0.11.1 | Gabriele Tomassetti; copyright Strumenta | Apache-2.0 | https://github.com/strumenta/SmartReader |
| AngleSharp (used by SmartReader) | 1.5.2 | AngleSharp; Copyright 2013-2026, AngleSharp. | MIT | https://github.com/AngleSharp/AngleSharp |
| Microsoft.Bcl.AsyncInterfaces | 6.0.0 | Copyright (c) .NET Foundation and Contributors | MIT | https://github.com/dotnet/runtime |

Notes:

- SQLitePCLRaw uses the SQLite engine that comes with Windows (`winsqlite3.dll`, public domain). SQLite itself is not
  shipped.
- System.Security.Cryptography.ProtectedData is referenced by the app. In the current .NET 10 build its code comes from
  the .NET runtime on your PC, so no separate DLL appears in the release folder; it is listed here in case a future
  build includes it.
- The .NET 10 runtime and WPF (Microsoft, MIT) are not shipped; the app uses the copy installed on your PC.
- **Playwright driver:** its own `LICENSE`, `NOTICE` and `ThirdPartyNotices.txt` ship unchanged in
  `.playwright\package`. Its `ThirdPartyNotices.txt` points to the sidecar files in `.playwright\package\lib`
  (`utilsBundle.js.LICENSE`, `serverRegistry.js.LICENSE`, `webp_codec.LICENSE`), which list every npm package bundled
  into the driver with its full licence text (MIT, ISC, BSD and others). Those files also ship unchanged.
- **Node.js:** its full `LICENSE` ships unchanged in `.playwright\node`. It covers Node.js itself (MIT) and the parts
  Node.js bundles, each under its own licence (for example OpenSSL under Apache-2.0, ICU under the Unicode licence, V8,
  libuv, zlib, npm and others).

### MIT License

Used by: Microsoft.Data.Sqlite.Core, System.Security.Cryptography.ProtectedData, Microsoft.Playwright (.NET),
AngleSharp, Microsoft.Bcl.AsyncInterfaces, and Node.js (core).

Copyright lines:

- Microsoft.Data.Sqlite.Core: © Microsoft Corporation. All rights reserved.
- System.Security.Cryptography.ProtectedData: © Microsoft Corporation. All rights reserved.
- Microsoft.Playwright (.NET): © Microsoft Corporation. All rights reserved.
- AngleSharp: Copyright 2013-2026, AngleSharp.
- Microsoft.Bcl.AsyncInterfaces: Copyright (c) .NET Foundation and Contributors. All rights reserved.
- Node.js: Copyright Node.js contributors. All rights reserved. (Full text with its bundled parts in
  `.playwright\node\LICENSE`.)

```
The MIT License (MIT)

Copyright (c) <copyright holders listed above>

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
```

### BSD 2-Clause License

Used by: Markdig, Jint.

Copyright lines:

- Markdig: Copyright (c) Alexandre Mutel
- Jint: Copyright (c) Sebastien Ros

```
BSD 2-Clause License

Copyright (c) <copyright holders listed above>
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### BSD 3-Clause License

Used by: Acornima.

Copyright line: Copyright (c) Adam Simon

```
BSD 3-Clause License

Copyright (c) Adam Simon
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its
   contributors may be used to endorse or promote products derived from
   this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### Apache License 2.0

Used by: SQLitePCLRaw (bundle_winsqlite3, core, provider.winsqlite3), SmartReader, and the Playwright driver
(playwright-core).

Copyright lines:

- SQLitePCLRaw: Copyright 2014-2024 SourceGear, LLC
- SmartReader: Copyright (c) Strumenta
- Playwright driver: Portions Copyright (c) Microsoft Corporation. Portions Copyright 2017 Google Inc.

NOTICE files: of these, only the Playwright driver ships a NOTICE file. Its content, reproduced unchanged (the
original also ships in `.playwright\package\NOTICE`):

```
Playwright
Copyright (c) Microsoft Corporation

This software contains code derived from the Puppeteer project (https://github.com/puppeteer/puppeteer),
available under the Apache 2.0 license (https://github.com/puppeteer/puppeteer/blob/master/LICENSE).
```

SQLitePCLRaw 2.1.11 and SmartReader 0.11.1 ship no NOTICE file in their packages.

Full licence text:

```
                                 Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS
```

## 2. Downloaded only when you ask (not included)

The release does not contain any of these. The app downloads them only when you choose to, from the publisher's own
site, and each stays under its own licence.

| What | When it is downloaded | Licence |
|---|---|---|
| Chromium headless shell (Playwright's build, Chrome Headless Shell 159.0.8154.6) | `--install-web-browser`, from Playwright's download server (CDN) | BSD-3-Clause for Chromium, plus the mixed licences of its third-party parts |
| llama.cpp b13335 (CUDA 13 and Vulkan builds), Shootout engine | Shootout downloads, from the ggml-org/llama.cpp GitHub releases | MIT |
| NVIDIA CUDA runtime (`cudart-llama-bin-win-cuda-13.5-x64.zip`, fetched together with the CUDA build of llama.cpp) | Shootout downloads, from the llama.cpp GitHub release | Proprietary, under NVIDIA's own licence. A download you choose; never bundled in the release |
| Ollama 0.40.22 portable zip, Shootout engine | Shootout downloads, from the ollama/ollama GitHub releases | MIT for Ollama; the zip also carries NVIDIA and AMD GPU runtime libraries under their own licences |
| Basalt v0.7.3, Shootout engine | Shootout downloads, from its GitHub releases | MIT (as stated by the project); needs the CUDA 13 toolkit, which you install yourself from NVIDIA under NVIDIA's licence |
| Shootout models: Qwen3 4B, Qwen3 30B-A3B Instruct 2507, Qwen4 35B-A3B (three builds), gpt-oss 20B, Mistral Small 3.2 24B | Shootout downloads, from Hugging Face | Apache-2.0 |
| Shootout model: Gemma 3 12B | Shootout downloads, from Hugging Face | Gemma Terms of Use (free, including commercial use, with Google's use restrictions; not an open-source licence) |

The full list, with sizes, checksums and licences, is in `data\shootout\shootout-catalog.json` and is shown in the app
before anything is downloaded.

## 3. Separate programs (not included)

The app can talk to these programs if you install them yourself. They are not part of the release and run as separate
programs, each under its own licence.

| Program | Licence |
|---|---|
| SearXNG (web search on your PC) | AGPL-3.0 |
| SwarmUI | MIT |
| ComfyUI | GPL-3.0 |
| Automatic1111 / Forge | AGPL-3.0 |
| Strata | its own licence (see its publisher) |
| Ollama | MIT (its download carries NVIDIA/AMD GPU libraries under their own licences) |
| LM Studio | its own licence (see its publisher) |
| llama.cpp | MIT |
| opencode | MIT |
| NVIDIA driver, including NVML (`nvml.dll`, loaded at run time from the driver) | Proprietary, NVIDIA's licence |

## 4. Other

- **Benchmark prompts:** the benchmark texts are excerpts of Jane Austen's *Pride and Prejudice* (1813), which is in
  the public domain. The text was taken from Project Gutenberg.
- **Fonts:** Bahnschrift, Segoe UI and Consolas are Windows' own fonts. The app uses them by name; they are not
  included.
- **App icon:** own work, drawn in code by `tools/make_icon.py` (part of this project, GPLv3).
