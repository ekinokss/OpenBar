# Third-party notices

OpenBar is an independent project. It is not affiliated with or endorsed
by WidBar, Microsoft, or OpenCode. Components below are governed by their
own licenses; this file collects the required notices for source and binary
distribution. It is a technical notice inventory, not legal advice or a legal
clearance.

## WidBar widget template

This project was created from the structure of the official WidBar standalone
widget template:

- Source: https://github.com/andelby/widbar-widget-template
- Copyright (c) 2026 Andrea Del Bello
- License: MIT

The template's project files, packaging layout, `App.xaml`, `Program.cs`,
`app.manifest`, publish profiles, and csproj plugin pattern were adapted for
OpenBar. (The template's placeholder tile artwork has since been fully
replaced by project-generated brand assets; see `docs/IDENTITY.md`.) The MIT
notice follows.

```text
MIT License

Copyright (c) 2026 Andrea Del Bello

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

## WidBar.SDK 2.3.0

`WidBar.SDK` 2.3.0 (https://www.nuget.org/packages/WidBar.SDK/2.3.0) is
consumed as a NuGet dependency and its assemblies are included in built
packages. The package is distributed under the MIT License; the notice
follows.

```text
MIT License

Copyright (c) 2026 WidBar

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

## Microsoft Windows App SDK 2.6.4

`Microsoft.WindowsAppSDK` 2.6.4 is **not** MIT-licensed. The NuGet binaries
are governed by the Microsoft Software License Terms shipped in each package
(`license.txt`); the license and notice texts are carried inside the package
under `Notices\Microsoft.WindowsAppSDK.license.txt` and
`Notices\Microsoft.WindowsAppSDK.NOTICE.txt`. Redistribution of the packaged
distributable code is permitted under Section 3 of those terms, including:

> Any files that are binplaced with your application by the WindowsAppSDK
> NuGet package are, by definition, permitted to be redistributed. (§3a(i))

subject to the distributor requirements in §3b — adding significant primary
functionality; requiring distributors and external end users to agree to
terms that protect the code and Microsoft at least as much as the license;
and indemnifying Microsoft — and the restrictions in §3c (no implied
Microsoft endorsement; no source-disclosure relicensing of Microsoft code)
and §4c (Microsoft/supplier notices in the software must not be removed,
minimized, blocked, or modified).

The upstream Windows App SDK *source* is MIT-licensed
(https://github.com/microsoft/windowsappsdk); that upstream license does not
replace the packaged binary terms. Microsoft and its suppliers retain all
rights in their components; nothing in OpenBar's own license relicenses
Microsoft code, and no trademarks may be used to suggest Microsoft
endorsement.

OpenBar builds against the targeted `Microsoft.WindowsAppSDK.WinUI` 2.6.4 and
`Microsoft.WindowsAppSDK.Runtime` 2.6.4 packages, with the unused
`Microsoft.WindowsAppSDK.AI`, `.ML`, `.Search`, `.Widgets`, `.DWrite`,
`Microsoft.Windows.AI.MachineLearning` 2.4.89 and `System.Numerics.Tensors`
9.0.0 packages excluded from the application payload through
`ExcludeAssets="all"` (plus publish-time negative content assertions). The
trimmed package therefore distributes the Windows App SDK WinUI/Windows App
Runtime binplaced files but **no** Windows ML, ONNX Runtime, DirectML, Search,
Windows Widgets, DWrite or Tensors binaries. `Notices\Microsoft.WindowsAppSDK.ML.license.txt`
and `Notices\Microsoft.Windows.AI.MachineLearning.ThirdPartyNotices.txt` are
retained for completeness only; no binaries governed by them are shipped.

## Microsoft WebView2 1.0.3719.77

`Microsoft.Web.WebView2` 1.0.3719.77 (loader and Core libraries; the Evergreen
runtime itself is provided by the OS/Edge and is not shipped) is distributed
under the BSD 3-Clause License. This project does not call WebView2 APIs
directly; the components ship as part of the WinUI/Windows App SDK closure.
The package license and notice files are carried verbatim inside binary
packages under `Notices\`; the license text is:

```text
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

The package `NOTICE.txt` additionally covers two embedded components under
BSD 3-Clause — Antlr3.Runtime 3.5.2-rc1 and StringTemplate4 4.0.9-rc1
(both © 2011 The ANTLR Project) — reproduced verbatim in the carried
`Notices\Microsoft.Web.WebView2.NOTICE.txt` file.

## Windows SDK projection and C#/WinRT

`Microsoft.Windows.SDK.NET.dll` (Windows SDK for .NET projection) and
`WinRT.Runtime.dll` (C#/WinRT runtime, FileVersion `2.2.0.48161`, assembly
`WinRT.Runtime` 2.2.0.0, ProductVersion
`2.2.0.48161+8649ee3eeb2445ca2a36d80d878ef60b96a6c65d`) come from the
`Microsoft.Windows.SDK.NET.Ref` 10.0.19041.57 targeting pack used by the
build and are redistributed under the Microsoft Windows SDK terms, not under
the project MIT license. The Windows SDK license text is carried as
`Notices\Microsoft.Windows.SDK.License.txt`.

The C#/WinRT runtime source (https://github.com/microsoft/CsWinRT) is
separately MIT-licensed; the shipped `WinRT.Runtime.dll` is listed in the
Windows SDK REDIST set, so the Windows SDK terms are retained for the binary
while the distinct upstream C#/WinRT MIT attribution is carried verbatim as
`Notices\CsWinRT.LICENSE.txt`. That notice file was retrieved from the
`microsoft/CsWinRT` `LICENSE` at commit
`8649ee3eeb2445ca2a36d80d878ef60b96a6c65d` (the commit embedded in the
shipped assembly's ProductVersion; raw file SHA-256
`9906940F61B1F0B533FA7D99BAF55178B2808FBE113EA51DFBFAD8572CCD5F2B`).
The distinct C#/WinRT attribution text is:

```text
MIT License

Copyright (c) Microsoft Corporation.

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
SOFTWARE
```

## .NET runtime and libraries

OpenBar 0.2.2.0 is a self-contained .NET 10.0.16 build (runtime pack
`Microsoft.NETCore.App.Runtime` 10.0.16, current .NET 10 LTS patch). The
.NET Windows distribution is **mixed-licensed**, not all MIT:

- Most .NET runtime files are under the MIT License; the runtime pack's MIT
  license text is carried as `Notices\Microsoft.NETCore.App.LICENSE.TXT` and
  the full `THIRD-PARTY-NOTICES.TXT` is carried as
  `Notices\Microsoft.NETCore.App.ThirdPartyNotices.TXT`.
- `coreclr.dll`, `Microsoft.DiaSymReader.Native.amd64.dll` (arm64 variant on
  ARM64), WPF native files and single-file runtime hosts are under the
  Microsoft .NET Library License; that text is carried as
  `Notices\Microsoft.NET.LibraryLicense.txt`. The exact .NET 10.0.16
  distribution text contains no unmodified-code indemnity exception.
- The MIT license notice for the .NET Foundation and Contributors (`© .NET
  Foundation and Contributors`, MIT) is reproduced below; the full
  third-party notices are in the carried `THIRD-PARTY-NOTICES.TXT`.

```text
The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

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

## Licensing mapping summary (technical input, not legal clearance)

| Component | Version | In the Store package | License treatment |
| --- | --- | --- | --- |
| Windows App SDK (WinUI / Windows App Runtime binplaced files) | 2.6.4 | Yes — WinUI, base/foundation/interactive-experiences projections and native runtime files | Microsoft Software License Terms (Windows App SDK); redistribution requires significant primary functionality, protective end-user terms and publisher indemnity to Microsoft. |
| Windows App Runtime / VCLibs | 2.6.4 / 14.0.x | Framework package dependencies only | Supplied by the Microsoft Store/Windows; not distributed inside the MSIX. |
| .NET runtime | 10.0.16 | Yes — self-contained runtime files (`OpenBar.Widget\`) | Mixed MIT and Microsoft .NET Library License for `coreclr`, DiaSymReader and runtime hosts; exact 10.0.16 texts carried. |
| Windows SDK projection | 10.0.19041.57 | Yes — `Microsoft.Windows.SDK.NET.dll`, `WinRT.Runtime.dll` | Microsoft Windows SDK License (text carried); distinct C#/WinRT MIT notice carried as `Notices\CsWinRT.LICENSE.txt`. |
| WebView2 SDK/loader | 1.0.3719.77 | Yes — `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.Core.Projection.dll` and `WebView2Loader.dll` only (no `.winmd` ships), as a WinUI dependency | BSD 3-Clause; license and notice carried. The WebView2 Runtime is a Windows/system component and is not included. |
| Windows App SDK AI / ML / Search / Widgets / DWrite; Windows ML; System.Numerics.Tensors | 2.6.4 / 2.4.89 / 9.0.0 | **No** — excluded from the payload | Notices retained for completeness only (`Microsoft.WindowsAppSDK.ML.license.txt`, `Microsoft.Windows.AI.MachineLearning.ThirdPartyNotices.txt`); no binaries shipped. |
| OpenBar, WidBar.SDK | 0.2.2 / 2.3.0 | Yes | MIT (project `LICENSE.txt` and `ThirdPartyNotices.md`). |

The trimmed package reduces redistributed Microsoft binaries (no ONNX
Runtime, DirectML, Windows ML, Search, Widgets, DWrite or Tensors payloads),
but it still redistributes Windows App SDK, WebView2, Windows SDK projection
and .NET runtime binaries. Those terms therefore still apply; trimming is
not a legal clearance.

## Fonts and glyphs (not redistributed)

No fonts are bundled with this project. Icons are rendered with operating
system fonts referenced by family name only — notably "Segoe MDL2 Assets"
and "Segoe UI Symbol" — which remain Microsoft's property and are never
copied into this repository or its packages. The activity spinner uses
Unicode braille frames rendered as text; the frame sequence follows the
same convention as OpenCode's terminal spinner (OpenCode is MIT-licensed,
© 2025 the OpenCode contributors).

## Test-only dependencies (not shipped)

The test project additionally uses xUnit (Apache License 2.0 © .NET
Foundation), Microsoft.NET.Test.Sdk and related test-platform packages
(MIT), and Newtonsoft.Json 13.0.1 (MIT, © James Newton-King). These are
restore-time/development dependencies only and are not included in built
OpenBar packages.

## Build tools (not redistributed)

MSBuild, the Windows SDK (including `makeappx.exe`, `makepri.exe` and
`signtool.exe`), and Microsoft.Windows.SDK.BuildTools are used at build
time under their own proprietary SDK terms. They are never shipped in
OpenBar packages.
