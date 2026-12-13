# Third-Party Notices

This file records third-party packages and notice obligations MediaMatch has
identified. It does not grant rights, replace upstream license text, or treat
MIT as a license for third-party dependencies.

## First-party license

The maintainer selected the MIT License for first-party MediaMatch code and
documentation. The authoritative text is [LICENSE](LICENSE). The package license
expression and About/site/package declarations align to MIT for first-party
metadata. This does not license dependency, vendor, asset, or provider content.

## Direct runtime packages in the Windows application

The following are direct package references with exact resolved versions and
locally verifiable NuGet `.nuspec` metadata. License expressions and upstream
project URLs are retained; they are attribution references, not relicensing.

| Package | Version | Declared license | Source and license reference |
|---|---:|---|---|
| CommunityToolkit.Mvvm | 8.4.2 | MIT | [source](https://github.com/CommunityToolkit/dotnet) / [license](https://licenses.nuget.org/MIT) |
| Microsoft.Extensions.Hosting | 11.0.1 | MIT | [source](https://dot.net/) / [license](https://licenses.nuget.org/MIT) |
| Microsoft.Windows.SDK.BuildTools | 10.0.28000.1721 | See upstream license | [project](https://aka.ms/WinSDKProjectURL) / [license](https://aka.ms/WinSDKLicenseURL) |
| Microsoft.WindowsAppSDK | 1.8.260416003 | See package `license.txt` | [source](https://github.com/microsoft/windowsappsdk) / [package license](https://aka.ms/deprecateLicenseUrl) |
| OpenTelemetry.Extensions.Hosting | 1.15.3 | Apache-2.0 | [source](https://opentelemetry.io/) / [license](https://licenses.nuget.org/Apache-2.0) |
| OpenTelemetry.Instrumentation.Http | 1.15.1 | Apache-2.0 | [source](https://opentelemetry.io/) / [license](https://licenses.nuget.org/Apache-2.0) |
| OpenTelemetry.Instrumentation.Runtime | 1.15.1 | Apache-2.0 | [source](https://opentelemetry.io/) / [license](https://licenses.nuget.org/Apache-2.0) |
| Serilog.Extensions.Hosting | 11.0.1 | Apache-2.0 | [source](https://github.com/serilog/serilog/tree/main/src/Serilog.Extensions.Hosting) / [license](https://licenses.nuget.org/Apache-2.0) |
| Serilog.Sinks.Debug | 3.0.0 | Apache-2.0 | [source](https://github.com/serilog/serilog-sinks-debug) / [license](https://licenses.nuget.org/Apache-2.0) |
| Serilog.Sinks.File | 7.0.0 | Apache-2.0 | [source](https://github.com/serilog/serilog-sinks-file) / [license](https://licenses.nuget.org/Apache-2.0) |
| Velopack | 1.2.0 | MIT | [source](https://github.com/velopack/velopack) / [license](https://licenses.nuget.org/MIT) |

## Exact redistributed source files

The following files are copied verbatim from the resolved NuGet packages. They
are license and notice source files, not URL-only summaries.

| Exact file | Source package | SHA-256 |
|---|---|---|
| [CommunityToolkit.Mvvm-8.4.2-License.md](THIRD_PARTY_LICENSES/CommunityToolkit.Mvvm-8.4.2-License.md) | CommunityToolkit.Mvvm 8.4.2 | `651997EF19DBB9ECB8DD660DBC86444A65AF21F18CFE08DAA69BF201CD5CFDFC` |
| [CommunityToolkit.Mvvm-8.4.2-ThirdPartyNotices.txt](THIRD_PARTY_LICENSES/CommunityToolkit.Mvvm-8.4.2-ThirdPartyNotices.txt) | CommunityToolkit.Mvvm 8.4.2 | `7774F8B0AB66BFB47EC154CE24A2D6D574FEBC44A74D940B8A037D1C56756163` |
| [Microsoft.WindowsAppSDK-1.8.260416003-license.txt](THIRD_PARTY_LICENSES/Microsoft.WindowsAppSDK-1.8.260416003-license.txt) | Microsoft.WindowsAppSDK 1.8.260416003 | `5B11E6347756E40FE0274BC08C97F89201B94F0D50181A09A00F1F4740840501` |
| [Microsoft.WindowsAppSDK-1.8.260416003-NOTICE.txt](THIRD_PARTY_LICENSES/Microsoft.WindowsAppSDK-1.8.260416003-NOTICE.txt) | Microsoft.WindowsAppSDK 1.8.260416003 | `E25393C0D340A1821827B093FA4DBBFCCCD8FEB7BF769E7FA773E3955CD5314B` |
| [OpenTelemetry-1.15.3-LICENSE.TXT](THIRD_PARTY_LICENSES/OpenTelemetry-1.15.3-LICENSE.TXT) | OpenTelemetry 1.15.3 | `1EB85FC97224598DAD1852B5D6483BBCF0AA8608790DCC657A5A2A761AE9C8C6` |
| [OpenTelemetry-1.15.3-THIRD-PARTY-NOTICES.TXT](THIRD_PARTY_LICENSES/OpenTelemetry-1.15.3-THIRD-PARTY-NOTICES.TXT) | OpenTelemetry 1.15.3 | `3E8336CB4AB3AD8ECD2433C871648DF7DA03A2A7D62311896B25A0226A309FD3` |
| [OpenTelemetry.Api-1.15.3-LICENSE.TXT](THIRD_PARTY_LICENSES/OpenTelemetry.Api-1.15.3-LICENSE.TXT) | OpenTelemetry.Api 1.15.3 | `1EB85FC97224598DAD1852B5D6483BBCF0AA8608790DCC657A5A2A761AE9C8C6` |
| [OpenTelemetry.Api-1.15.3-THIRD-PARTY-NOTICES.TXT](THIRD_PARTY_LICENSES/OpenTelemetry.Api-1.15.3-THIRD-PARTY-NOTICES.TXT) | OpenTelemetry.Api 1.15.3 | `3E8336CB4AB3AD8ECD2433C871648DF7DA03A2A7D62311896B25A0226A309FD3` |

## MIT License text

Copyright notices are retained per package where they are present in NuGet
package metadata or source files. The following MIT terms apply to MIT-licensed
redistributable package code:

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

The package-specific copyright holders include .NET Foundation and Contributors
(CommunityToolkit.Mvvm), Microsoft (Microsoft Extensions and ProtectedData),
Velopack Ltd. (Velopack), and .NET Foundation and Contributors (OpenTelemetry
third-party notice where explicitly recorded).

## BSD-2-Clause text

The Scriban 7.2.3 package declares BSD-2-Clause. Redistribute the following terms
with its copyright holder Alexandre Mutel:

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

## Apache License 2.0 text

Apache-2.0 packages include OpenTelemetry 1.15.3 and its API, Serilog and Serilog
extensions/sinks/enrichers, and any resolved transitive packages that declare
Apache-2.0. Their applicable copyright and NOTICE terms are retained in NuGet
package metadata and in the exact package files listed above where supplied.

Apache License
Version 2.0, January 2004
http://www.apache.org/licenses/

TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

1. Definitions.

"License" shall mean the terms and conditions for use, reproduction, and
distribution as defined by Sections 1 through 9 of this document.

"Licensor" shall mean the copyright owner or entity authorized by the copyright
owner that is granting the License.

"Legal Entity" shall mean the union of the acting entity and all other entities
that control, are controlled by, or are under common control with that entity.

"You" (or "Your") shall mean an individual or Legal Entity exercising
permissions granted by this License.

"Source" form shall mean the preferred form for making modifications, including
but not limited to software source code, documentation source, and
configuration files.

"Object" form shall mean any form resulting from mechanical transformation or
translation of a Source form, including but not limited to compiled object code,
generated documentation, and conversions to other media types.

"Work" shall mean the work of authorship, whether in Source or Object form,
made available under the License, as indicated by a copyright notice that is
included in or attached to the work.

"Derivative Works" shall mean any work, whether in Source or Object form, that
is based on (or derived from) the Work and for which the editorial revisions,
annotations, elaborations, or other modifications represent, as a whole, an
original work of authorship.

"Contribution" shall mean any work of authorship, including the original
version of the Work and any modifications or additions to that Work or
Derivative Works thereof, that is intentionally submitted to Licensor for
inclusion in the Work.

"Contributor" shall mean Licensor and any individual or Legal Entity on behalf
of whom a Contribution has been received by Licensor and subsequently
incorporated within the Work.

2. Grant of Copyright License.

Subject to the terms and conditions of this License, each Contributor hereby
grants to You a perpetual, worldwide, non-exclusive, no-charge, royalty-free,
irrevocable copyright license to reproduce, prepare Derivative Works of,
publicly display, publicly perform, sublicense, and distribute the Work and
such Derivative Works in Source or Object form.

3. Grant of Patent License.

Subject to the terms and conditions of this License, each Contributor hereby
grants to You a perpetual, worldwide, non-exclusive, no-charge, royalty-free,
irrevocable (except as stated in this section) patent license to make, have
made, use, offer to sell, sell, import, and otherwise transfer the Work.

4. Redistribution.

You may reproduce and distribute copies of the Work or Derivative Works thereof
in any medium, with or without modifications, and in Source or Object form,
provided that You meet the following conditions:

(a) You must give any other recipients of the Work or Derivative Works a copy
of this License; and

(b) You must cause any modified files to carry prominent notices stating that
You changed the files; and

(c) You must retain, in the Source form of any Derivative Works that You
distribute, all copyright, patent, trademark, and attribution notices from the
Source form of the Work, excluding those notices that do not pertain to any
part of the Derivative Works; and

(d) If the Work includes a "NOTICE" text file as part of its distribution, then
any Derivative Works that You distribute must include a readable copy of the
attribution notices contained within such NOTICE file, excluding those notices
that do not pertain to any part of the Derivative Works, in at least one of the
following places: within a NOTICE text file distributed as part of the
Derivative Works; within the Source form or documentation, if provided along
with the Derivative Works; or, within a display generated by the Derivative
Works, if and wherever such third-party notices normally appear.

You may add Your own copyright statement to Your modifications and may provide
additional or different license terms and conditions for use, reproduction, or
distribution of Your modifications, or for any such Derivative Works as a whole,
provided Your use, reproduction, and distribution of the Work otherwise complies
with the conditions stated in this License.

5. Submission of Contributions.

Unless You explicitly state otherwise, any Contribution intentionally submitted
for inclusion in the Work by You to the Licensor shall be under the terms and
conditions of this License, without any additional terms or conditions.

6. Trademarks.

This License does not grant permission to use the trade names, trademarks,
service marks, or product names of the Licensor, except as required for
reasonable and customary use in describing the origin of the Work and
reproducing the content of the NOTICE file.

7. Disclaimer of Warranty.

Unless required by applicable law or agreed to in writing, Licensor provides
the Work (and each Contributor provides its Contributions) on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied,
including, without limitation, any warranties or conditions of TITLE,
NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A PARTICULAR PURPOSE.

8. Limitation of Liability.

In no event and under no legal theory, whether in tort (including negligence),
contract, or otherwise, unless required by applicable law (such as deliberate
and grossly negligent acts) or agreed to in writing, shall any Contributor be
liable to You for damages, including any direct, indirect, special, incidental,
or consequential damages of any character arising as a result of this License
or out of the use or inability to use the Work.

9. Accepting Warranty or Additional Liability.

While redistributing the Work or Derivative Works thereof, You may choose to
offer, and charge a fee for, acceptance of support, warranty, indemnity, or
other liability obligations and/or rights consistent with this License.

END OF TERMS AND CONDITIONS

APPENDIX: How to apply the Apache License to your work.

To apply the Apache License to your work, attach the following boilerplate
notice, with the fields enclosed by brackets "[]" replaced with your own
identifying information:

Copyright [yyyy] [name of copyright owner]

Licensed under the Apache License, Version 2.0 (the "License");
you may not use this file except in compliance with the License.
You may obtain a copy of the License at

http://www.apache.org/licenses/LICENSE-2.0

Unless required by applicable law or agreed to in writing, software
distributed under the License is distributed on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
See the License for the specific language governing permissions
and limitations under the License.

Direct application and infrastructure dependencies also include Scriban 7.2.3
(BSD-2-Clause), `System.IO.Hashing` 11.0.1 (MIT),
`Microsoft.Extensions.Caching.Memory` 11.0.1 (MIT),
`Microsoft.Extensions.Http` 11.0.1 (MIT),
OpenTelemetry 1.15.3 and OpenTelemetry.Api 1.15.3 (Apache-2.0),
Serilog 4.2.0 and Serilog sink/enriching packages (Apache-2.0), and
`System.Security.Cryptography.ProtectedData` 11.0.1 (MIT). Their upstream project
and license URLs are available from the corresponding NuGet package metadata.

## Packaging obligations

- Preview.2 includes the MIT `LICENSE.txt`, but the repository has not yet
  verified a complete third-party notice bundle in the installed payload.
- WindowsAppSDK package metadata requires its own `license.txt` and `NOTICE.txt`;
  the Windows SDK Build Tools license is separate and has no SPDX expression in
  the resolved `.nuspec`.
- Apache-2.0 dependencies require the applicable upstream license and
  `NOTICE`/attribution terms to be retained. MIT and BSD dependencies require
  their copyright and permission notices where redistributed.
- Uno/WinUI, fonts, icons, images, provider assets, and build-tool content require
  package/source-level rights review before a public cross-platform or GUI claim.
- Existing third-party notices must be retained; no package may be presented as
  MIT licensed merely because MediaMatch is MIT licensed.

## First-party and repository asset inventory

The following repository assets have commit provenance, but no third-party
source/license instrument is recorded in the repository for them:

| Asset | Repository provenance | Rights status |
|---|---|---|
| `site/assets/media-match-logo.jpg` | Added in commit `a35fcf8ee035cf527ff8debed0d2bb284602ad9a` as branded site content | Source and third-party reuse rights not documented; no authorization asserted |
| `site/assets/media-match-mark.png` | Added in commit `a35fcf8ee035cf527ff8debed0d2bb284602ad9a` as branded site content | Source and third-party reuse rights not documented; no authorization asserted |
| `src/MediaMatch.App/Assets/MediaMatch_Logo.png` | Added in commit `968b2707ea8fe29c3dfaee8012ea197a721e68d3` | Commit records a branded logo; no third-party source/license instrument or font-source record is documented |
| `src/MediaMatch.App/Assets/AppIcon.ico` and Square/Store/Wide/Splash variants | Generated from `MediaMatch_Logo.png` in commit `0718ac88d42c20fc70da58513ef0def3e8755a96` | Traceable as repository-generated derivatives, but the underlying logo rights remain unverified |

The repository does not record a third-party font, stock image, or icon license
for the branded assets above. They must not be described as licensed or
public-domain assets until their source and terms are established.

## Clean-room boundary

The implementation must not claim or imply reuse, relicensing, or authorization
of third-party source or assets. If rights to an asset cannot be established,
the precise source and license terms must be recorded instead of presenting it
as authorized MediaMatch content.
