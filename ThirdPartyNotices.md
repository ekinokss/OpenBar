# Third-party notices

Agent Pulse is an independent project. It is not affiliated with or endorsed
by WidBar, Microsoft, or OpenCode. Components below are governed by their
own licenses; this file collects the required notices for source and binary
distribution.

## WidBar widget template

This project was created from the structure of the official WidBar standalone
widget template:

- Source: https://github.com/andelby/widbar-widget-template
- Copyright (c) 2026 Andrea Del Bello
- License: MIT

The template's project files, packaging layout, `App.xaml`, `Program.cs`,
`app.manifest`, publish profiles, and csproj plugin pattern were adapted for
Agent Pulse. (The template's placeholder tile artwork has since been fully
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

## Microsoft Windows App SDK 2.6.4 (and Windows ML)

`Microsoft.WindowsAppSDK` 2.6.4, its subpackages, and
`Microsoft.Windows.AI.MachineLearning` 2.4.89 are **not** MIT-licensed. The
NuGet binaries are governed by the Microsoft Software License Terms shipped
in each package (`license.txt`). Redistribution of the packaged
distributable code is permitted under Section 3 of those terms, including:

> Any files that are binplaced with your application by the WindowsAppSDK
> NuGet package are, by definition, permitted to be redistributed. (§3a(i))

subject to the distributor requirements in §3b — adding significant primary
functionality; requiring distributors and external end users to agree to
terms that protect the code and Microsoft at least as much as the license;
and indemnifying Microsoft — and the restrictions in §3c (no implied
Microsoft endorsement; no source-disclosure relicensing of Microsoft code)
and §4c (Microsoft/supplier notices in the software must not be removed,
minimized, blocked, or modified). The Windows ML packages add §1d for
third-party materials (including the ONNX Runtime components they bundle),
under their own licenses.

The upstream Windows App SDK *source* is MIT-licensed
(https://github.com/microsoft/windowsappsdk); that upstream license does not
replace the packaged binary terms. Microsoft and its suppliers retain all
rights in their components; nothing in Agent Pulse's own license relicenses
Microsoft code, and no trademarks may be used to suggest Microsoft
endorsement.

`Microsoft.Windows.SDK.NET.dll` (shipped from the Windows SDK .NET ref pack)
is likewise governed by the Microsoft Windows SDK terms, not by MIT.

For binary recipients, the complete license texts and notice files are
carried inside the package under `Notices\` (WindowsAppSDK and ML license
files, the WindowsAppSDK `NOTICE.txt`, and the Windows ML
`ThirdPartyNotices.txt`), copied verbatim from the packages listed in the
build (Microsoft.WindowsAppSDK 2.6.4,
Microsoft.Windows.AI.MachineLearning 2.4.89); the nuget.org copies are the
provenance origin. Binary packages also carry this project's own `LICENSE`;
a separate binary terms document is not yet included (its adoption is
pending maintainer approval). The project MIT license applies to
project-authored source code and does not relicense Microsoft components.

## Microsoft.Web.WebView2 1.0.3719.77

`Microsoft.Web.WebView2` 1.0.3719.77 (loader and Core libraries; the
Evergreen runtime itself is provided by the OS/Edge and is not shipped) is
distributed under the BSD 3-Clause License. This project does not call
WebView2 APIs directly; the components ship as part of the WindowsAppSDK
closure. The package license and notice files are carried verbatim inside
binary packages under `Notices\`; the license text is:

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

## .NET runtime and libraries

The self-contained .NET runtime pack (version 8.0.33, as shipped) and the
MIT-licensed .NET Foundation libraries consumed by this project
(`System.Numerics.Tensors` 9.0.0) are distributed under the MIT License
(© .NET Foundation and Contributors). The runtime pack's full
`THIRD-PARTY-NOTICES.TXT` is carried inside binary packages as
`Notices\Microsoft.NETCore.App.ThirdPartyNotices.TXT`;
its license text is:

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
Agent Pulse packages.

## Build tools (not redistributed)

MSBuild, the Windows SDK (including `makeappx.exe` and `signtool.exe`), and
Microsoft.Windows.SDK.BuildTools are used at build time under their own
proprietary SDK terms. They are never shipped in Agent Pulse packages.
