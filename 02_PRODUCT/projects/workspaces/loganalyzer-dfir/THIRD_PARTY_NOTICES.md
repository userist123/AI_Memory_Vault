# Third-party notices

LogAnalyzer contains the third-party components listed below, each used unmodified. The lists cover what is inside the installed
package, also what a library brings with it: the .NET runtime, the NuGet packages, the native libraries and fonts inside them, and the
Rust standard library inside `LogAnalyzer.Motor.exe`. The build stops when a component from the inventory of the package (the file
`<edition>.cdx.json`, CycloneDX, with the hash of every component) has no row here or has another version.

Licence texts: those that several components share are at the end of this file. The files that components bring in their own packages are
in the folder `third-party-licenses` next to this file, one folder for each component; a text identical to one already there is not repeated.

## .NET runtime

| Component | Version | Copyright | License | Used for |
|---|---|---|---|---|
| `Microsoft.NETCore.App.Runtime.win-x64` | 10.0.16 | © .NET Foundation and Contributors | MIT, see the exceptions below | .NET runtime inside the executable |
| `Microsoft.WindowsDesktop.App.Runtime.win-x64` | 10.0.16 | © .NET Foundation and Contributors | MIT, see the exceptions below | Windows desktop runtime (WPF) |
| `Microsoft.NETCore.App.Host.win-x64` | 10.0.16 | © .NET Foundation and Contributors | MIT, see the exceptions below | Native part of the single-file executable |

Microsoft states (https://github.com/dotnet/core/blob/main/license-information-windows.md) that these Windows binaries are not under MIT:

- .NET Library License (https://dotnet.microsoft.com/dotnet_library_license.htm): the .NET runtime included in a single-file executable,
  `PresentationNative_cor3.dll`, `vcruntime140_cor3.dll`, `wpfgfx_cor3.dll`;
- Windows SDK License (https://learn.microsoft.com/legal/windows-sdk/license): `D3DCompiler_47_cor3.dll`.

Notices of the third-party code inside .NET itself: `third-party-licenses/Microsoft.NETCore.App.Runtime.win-x64/THIRD-PARTY-NOTICES.TXT`.

## NuGet packages

| Component | Version | Copyright | License | Used for |
|---|---|---|---|---|
| `CommunityToolkit.Mvvm` | 8.4.2 | © .NET Foundation and Contributors | MIT | MVVM helpers of the WPF application |
| `DiscUtils.Core` | 0.16.13 | © 2008-2011 Kenneth Bell, © 2014 Quamotion | MIT | Used by DiscUtils.Registry |
| `DiscUtils.Registry` | 0.16.13 | © 2008-2011 Kenneth Bell, © 2014 Quamotion | MIT | Reading offline registry hives |
| `DiscUtils.Streams` | 0.16.13 | © 2008-2011 Kenneth Bell, © 2014 Quamotion | MIT | Used by DiscUtils.Registry |
| `Microsoft.Data.Sqlite.Core` | 10.0.16 | © Microsoft Corporation | MIT | SQLite data access |
| `Microsoft.Extensions.DependencyInjection` | 10.0.10 | © Microsoft Corporation | MIT | Application composition |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | 10.0.10 | © Microsoft Corporation | MIT | Application composition |
| `Microsoft.Win32.Registry.AccessControl` | 5.0.0 | © Microsoft Corporation | MIT | Used by DiscUtils.Registry |
| `QuestPDF` | 2026.7.2 | Marcin Ziąbek, QuestPDF contributors | **QuestPDF Community License** (dual-licensed: Community / Professional / Enterprise; not an OSI licence), see below | PDF reports |
| `Registry` | 2026.5.0 | © 2015 Eric Zimmerman | MIT | Recovery of deleted keys and values in offline registry hives |
| `Serilog` | 4.3.1 | © Serilog Contributors | Apache-2.0 | Logging abstraction required by Registry (no sinks are used) |
| `SQLite3MC.PCLRaw.bundle` | 2.8.0 | © 2023-2026 Ulrich Telle, et al. | MIT | Encrypted local database |
| `SQLite3MC.PCLRaw.lib` | 2.8.0 | © 2023-2026 Ulrich Telle, et al. | MIT; the native library inside it: next table | Encrypted local database |
| `SQLite3MC.PCLRaw.provider` | 2.8.0 | © 2023-2026 Ulrich Telle, et al. | MIT | Encrypted local database |
| `SQLitePCLRaw.core` | 3.0.2 | © 2014-2025 SourceGear, LLC | Apache-2.0 | Encrypted local database |
| `System.CodeDom` | 10.0.10 | © Microsoft Corporation | MIT | Used by System.Management |
| `System.Diagnostics.EventLog` | 10.0.10 | © Microsoft Corporation | MIT | Windows event log access |
| `System.DirectoryServices` | 10.0.9 | © Microsoft Corporation | MIT | Directory queries (editions Rețea and Internet) |
| `System.IO.Hashing` | 9.0.0 | © Microsoft Corporation | MIT | Non-cryptographic checksums |
| `System.Management` | 10.0.10 | © Microsoft Corporation | MIT | WMI queries |
| `System.Security.Cryptography.ProtectedData` | 10.0.10 | © Microsoft Corporation | MIT | DPAPI protection of local secrets |
| `YamlDotNet` | 18.1.2 | © 2008-2014 Antoine Aubry and contributors | MIT | Reading YAML rule files |

Projects: https://github.com/CommunityToolkit/dotnet, https://github.com/DiscUtils/DiscUtils, https://github.com/EricZimmerman/Registry
(tag 2026.5.0), https://github.com/serilog/serilog (tag v4.3.1), https://github.com/ericsink/SQLitePCL.raw,
https://github.com/utelle/SQLite3MultipleCiphers-NuGet,
https://github.com/aaubry/YamlDotNet, https://www.questpdf.com/, https://dot.net/ (Microsoft packages).

## Native libraries and fonts inside those packages

| Component | Version | File | Copyright | License |
|---|---|---|---|---|
| `SQLite3 Multiple Ciphers` | 2.8.0 | `sqlite3mc.dll` | © 2006-2026 Ulrich Telle, © 2026 Markus Trossbach (part of the AES code) | MIT |
| `SQLite` | 3.54.1 | `sqlite3mc.dll` | the authors disclaim copyright | public domain |
| `Botan` (AES code) | copy inside the library | `sqlite3mc.dll` | © 1999-2026 The Botan Authors, © 2010, 2016, 2019 Jack Lloyd | BSD-2-Clause, text below |
| SHA-2 code of Olivier Gay | copy inside the library | `sqlite3mc.dll` | © 2005, 2007 Olivier Gay | BSD-3-Clause, text below |
| `libsodium` (ChaCha20 and Poly1305 code) | copy inside the library | `sqlite3mc.dll` | © 2013-2026 Frank Denis | ISC, text below |
| `libaegis` | 0.10.7 | `sqlite3mc.dll` | © 2023-2026 Frank Denis | MIT |
| `Argon2`, `Ascon`, `fastpbkdf2` | copies inside the library | `sqlite3mc.dll` | Daniel Dinu, Dmitry Khovratovich, Jean-Philippe Aumasson, Samuel Neves; the Ascon team; Joseph Birr-Pixton | CC0-1.0 (for `Argon2`, the first of its two licences) |
| Rijndael, MD5 and SHA-1 code, code of `sqleet`, mathematical functions | copies inside the library | `sqlite3mc.dll` | Szymon Stefanek, Vincent Rijmen; Alexander Peslyak; Steve Reid; the sqleet project; Liam Healy | public domain |
| `Skia` | milestone 150 | `QuestPdfSkia.dll` | © 2011 Google Inc. | BSD-3-Clause |
| `HarfBuzz`, `expat`, `libgrapheme`, `libpng`, `libwebp`, `wuffs`, `zlib` | as built by QuestPDF | `QuestPdfSkia.dll` | in the files of the folder named below | MIT, ISC, libpng, BSD-3-Clause, Apache-2.0, zlib |
| `libjpeg-turbo` | 3.1.0 | `QuestPdfSkia.dll` | © 1991-2024 The libjpeg-turbo Project and many others | IJG and BSD-3-Clause |
| `FreeType` | as built by QuestPDF | `QuestPdfSkia.dll` | © The FreeType Project (www.freetype.org) | FreeType License |
| `qpdf` | 12.3.2 | `qpdf.dll` | © 2005-2021 Jay Berkenbilt, © 2022-2026 Jay Berkenbilt and Manfred Holger | Apache-2.0 |
| `zlib` | 1.3.2 | `qpdf.dll` | © 1995-2026 Jean-loup Gailly and Mark Adler | zlib |
| `sphlib` (SHA-2 code of qpdf) | 3.0 | `qpdf.dll` | © 2007-2011 Projet RNRT SAPHIR | MIT |
| `winpthreads` (MinGW-w64) | as built by QuestPDF | `qpdf.dll` | © 2011 mingw-w64 project, © 2010 Lockless Inc. | MIT and BSD-3-Clause, text below |
| `Lato` fonts | as in QuestPDF | `LatoFont` | © 2010-2014 tyPoland Lukasz Dziedzic, Reserved Font Name "Lato" | SIL Open Font License 1.1 |

Licence files that QuestPDF gives for its native parts: `third-party-licenses/QuestPDF/ExternalDependencyLicenses`; for the fonts:
`third-party-licenses/QuestPDF/LatoFont/OFL.txt`. This software is based in part on the work of the Independent JPEG Group and on the work
of the FreeType Team.

### QuestPDF: licence condition

QuestPDF 2026.7.2 ships its licence as `LICENSE.md` inside the package (License Selection Guide version 3.0, effective 6 July 2026); here it
is `third-party-licenses/QuestPDF/LICENSE.txt`. Use under the free **Community License** is allowed only when the user meets its eligibility
terms, among them: an organisation with annual gross revenue under USD 1,000,000 in its most recently completed fiscal year (consolidated),
an individual under the same threshold, a charitable or academic institution, or an OSI-licensed open-source project. The same text states
that **public-sector entities and government agencies (other than academic institutions) and publicly traded companies are not eligible for
the Community License, regardless of revenue**. Community use therefore requires an eligibility check (revenue terms and the kind of
organisation that deploys LogAnalyzer) before production use; otherwise a Professional or Enterprise licence is needed
(https://www.questpdf.com/pricing).

## Rust standard library, inside `LogAnalyzer.Motor.exe`

The program that reads Windows event logs is part of LogAnalyzer and uses no third-party crate. The Rust compiler links its standard library
into it, with the code that library contains itself. Where a licence gives a choice (MIT OR Apache-2.0), MIT is used.

| Component | Version | Copyright | License |
|---|---|---|---|
| `rust-std` (core, alloc, std, std_detect, panic_abort, unwind) | 1.97.0 | © The Rust Project Contributors | MIT OR Apache-2.0 |
| `backtrace` | copy inside std | © 2014 Alex Crichton, © The Rust Project Developers | MIT OR Apache-2.0 |
| `cfg-if` | 1.0.4 | © 2014 Alex Crichton | MIT OR Apache-2.0 |
| `hashbrown` | 0.17.1 | © 2016 Amanieu d'Antras | MIT OR Apache-2.0 |
| `rustc-demangle` | 0.1.27 | © 2014 Alex Crichton | MIT OR Apache-2.0 |
| `crossbeam-channel` (std::sync::mpmc) | copy inside std | © 2019 The Crossbeam Project Developers | MIT OR Apache-2.0 |
| `compiler_builtins` | 0.1.160 | © 2009-2016 the contributors listed in CREDITS.TXT of LLVM compiler-rt | MIT AND Apache-2.0 WITH LLVM-exception |
| `libm` | inside compiler_builtins | © 2018 Jorge Aparicio, © 2005-2020 Rich Felker, et al., and those listed below | MIT |
| Unicode character tables (unicode_data.rs) | copy inside core | © 1991-2024 Unicode, Inc. | Unicode-3.0 |

Source: https://github.com/rust-lang/rust (tag 1.97.0). The Microsoft C runtime is linked statically into the same program, as distributable
code of the Microsoft build tools with which it is built.

## Data inside the program

### MITRE ATT&CK

The technique identifiers, names and tactic names are those of MITRE ATT&CK®.
© 2026 The MITRE Corporation. This work is reproduced and distributed with the permission of The MITRE Corporation.
Terms of use: https://attack.mitre.org/resources/legal-and-branding/terms-of-use/

### Windows Security event list

The event list in the folder `Categories` comes from the project Windows-Security-Event-ID-Helper
(https://github.com/qbrusa/Windows-Security-Event-ID-Helper), under the MIT License (text below):
Copyright (c) 2023 Quentin BRUSA. The event titles and audit setting names in it are Microsoft's.

### LOLDrivers

The list of drivers known as vulnerable or malicious (`known_drivers.json`, inside the program) is made from the entries of the project LOLDrivers
(https://github.com/magicsword-io/LOLDrivers), commit `59c904e1c3f7b6cc4bc600e96950f980a91bd8c5` of 18 December 2026, under the Apache License 2.0
(text below). Changed: only the file name, the kind, the mark "verified" and the SHA-1 and SHA-256 of each driver are taken, by
`eng/data/New-KnownDrivers.py`; the kind of the 18 entries in the table `CORRECTIONS` of that script, whose own description says something else than
their category, is ours, and the finding says so; no driver is in the package. The project has no NOTICE file and its licence names no copyright holder.

### LOLRMM

The list of remote access programs recognised by file name (`remote_access_names.json`, inside the program) is made from the entries of the project LOLRMM
(https://github.com/magicsword-io/LOLRMM), commit `080b33950dfcbb52fcbcc107d3db60cd392326f0` of 20 December 2026, under the Apache License 2.0
(text below). Changed: only the name of the tool and some of its file names are taken, by `eng/data/New-RemoteAccessNames.py`, which leaves out common
names and programs with another purpose; the choice of the names in its table `CHOSEN` and the mark "known from attacks" of its table `ATTACKS` are ours.
The project has no NOTICE file and its licence names no copyright holder.

## Build and test only, not in the package

Microsoft.NET.ILLink.Tasks 10.0.16 (MIT, © Microsoft Corporation), Microsoft.NET.Test.Sdk 17.14.1 (MIT, © Microsoft Corporation), xunit 2.9.3 and
xunit.runner.visualstudio 2.8.2 (Apache-2.0, Copyright (C) .NET Foundation).

---

# Licence texts

## MIT License

For every component marked MIT above, together with its copyright notice from the tables.

```text
Permission is hereby granted, free of charge, to any
person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the
Software without restriction, including without
limitation the rights to use, copy, modify, merge,
publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software
is furnished to do so, subject to the following
conditions:

The above copyright notice and this permission notice
shall be included in all copies or substantial portions
of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF
ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED
TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A
PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT
SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY
CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR
IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
DEALINGS IN THE SOFTWARE.
```

## SHA-2 code inside `sqlite3mc.dll`: BSD-3-Clause

```text
Copyright (C) 2005, 2007 Olivier Gay
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions
are met:
1. Redistributions of source code must retain the above copyright
   notice, this list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright
   notice, this list of conditions and the following disclaimer in the
   documentation and/or other materials provided with the distribution.
3. Neither the name of the project nor the names of its contributors
   may be used to endorse or promote products derived from this software
   without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE PROJECT AND CONTRIBUTORS ``AS IS'' AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED.  IN NO EVENT SHALL THE PROJECT OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS
OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION)
HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT
LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY
OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF
SUCH DAMAGE.
```

## Botan, inside `sqlite3mc.dll`: BSD-2-Clause

```text
Copyright (C) 1999-2026 The Botan Authors
Copyright (C) 2010, 2016, 2019 Jack Lloyd (aes_vperm.cpp)
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice,
   this list of conditions, and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright
   notice, this list of conditions, and the following disclaimer in the
   documentation and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE
LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR
CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF
SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
POSSIBILITY OF SUCH DAMAGE.
```

## libsodium, inside `sqlite3mc.dll`: ISC License

```text
ISC License

Copyright (c) 2013-2026
Frank Denis <j at pureftpd dot org>

Permission to use, copy, modify, and/or distribute this software for any
purpose with or without fee is hereby granted, provided that the above
copyright notice and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN
ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF
OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.
```

## winpthreads: the part derived from the library of Lockless Inc.

```text
(C) 2010 Lockless Inc.
All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:


 * Redistributions of source code must retain the above copyright notice,
   this list of conditions and the following disclaimer.
 * Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.
 * Neither the name of Lockless Inc. nor the names of its contributors may be
   used to endorse or promote products derived from this software without
   specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AN
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED.
IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT,
INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING,
BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF
LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE
OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED
OF THE POSSIBILITY OF SUCH DAMAGE.
```

## libm: copyright notices

```text
    Copyright (c) 2018 Jorge Aparicio

Portions of this software are derived from third-party works licensed under
terms compatible with the above MIT license:

* musl libc https://www.musl-libc.org/. This library contains the following
  copyright:

      Copyright © 2005-2020 Rich Felker, et al.

* The CORE-MATH project https://core-math.gitlabpages.inria.fr/. CORE-MATH
  routines are available under the MIT license on a per-file basis.

The musl libc COPYRIGHT file also includes the following notice relevant to
math portions of the library:

Much of the math library code (src/math/* and src/complex/*) is
Copyright © 1993,2004 Sun Microsystems or
Copyright © 2003-2011 David Schultz or
Copyright © 2003-2009 Steven G. Kargl or
Copyright © 2003-2009 Bruce D. Evans or
Copyright © 2008 Stephen L. Moshier or
Copyright © 2017-2018 Arm Limited
and labelled as such in comments in the individual source files. All
have been licensed under extremely permissive terms.

Copyright notices are retained in src/* files where relevant.
```

## Unicode License V3

```text
UNICODE LICENSE V3

COPYRIGHT AND PERMISSION NOTICE

Copyright © 1991-2024 Unicode, Inc.

NOTICE TO USER: Carefully read the following legal agreement. BY
DOWNLOADING, INSTALLING, COPYING OR OTHERWISE USING DATA FILES, AND/OR
SOFTWARE, YOU UNEQUIVOCALLY ACCEPT, AND AGREE TO BE BOUND BY, ALL OF THE
TERMS AND CONDITIONS OF THIS AGREEMENT. IF YOU DO NOT AGREE, DO NOT
DOWNLOAD, INSTALL, COPY, DISTRIBUTE OR USE THE DATA FILES OR SOFTWARE.

Permission is hereby granted, free of charge, to any person obtaining a
copy of data files and any associated documentation (the "Data Files") or
software and any associated documentation (the "Software") to deal in the
Data Files or Software without restriction, including without limitation
the rights to use, copy, modify, merge, publish, distribute, and/or sell
copies of the Data Files or Software, and to permit persons to whom the
Data Files or Software are furnished to do so, provided that either (a)
this copyright and permission notice appear with all copies of the Data
Files or Software, or (b) this copyright and permission notice appear in
associated Documentation.

THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF ANY
KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT OF
THIRD PARTY RIGHTS.

IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS INCLUDED IN THIS NOTICE
BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT OR CONSEQUENTIAL DAMAGES,
OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS,
WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION,
ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THE DATA
FILES OR SOFTWARE.

Except as contained in this notice, the name of a copyright holder shall
not be used in advertising or otherwise to promote the sale, use or other
dealings in these Data Files or Software without prior written
authorization of the copyright holder.
```

## Apache License 2.0

For Serilog, `SQLitePCLRaw.core`, qpdf and `compiler_builtins`, and for the data of LOLDrivers and LOLRMM.

```text
Apache License
Version 2.0, January 2004
http://www.apache.org/licenses/

TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

1. Definitions.

"License" shall mean the terms and conditions for use, reproduction, and distribution as defined by Sections 1 through 9 of this document.

"Licensor" shall mean the copyright owner or entity authorized by the copyright owner that is granting the License.

"Legal Entity" shall mean the union of the acting entity and all other entities that control, are controlled by, or are under common control with that entity. For the purposes of this definition, "control" means (i) the power, direct or indirect, to cause the direction or management of such entity, whether by contract or otherwise, or (ii) ownership of fifty percent (50%) or more of the outstanding shares, or (iii) beneficial ownership of such entity.

"You" (or "Your") shall mean an individual or Legal Entity exercising permissions granted by this License.

"Source" form shall mean the preferred form for making modifications, including but not limited to software source code, documentation source, and configuration files.

"Object" form shall mean any form resulting from mechanical transformation or translation of a Source form, including but not limited to compiled object code, generated documentation, and conversions to other media types.

"Work" shall mean the work of authorship, whether in Source or Object form, made available under the License, as indicated by a copyright notice that is included in or attached to the work (an example is provided in the Appendix below).

"Derivative Works" shall mean any work, whether in Source or Object form, that is based on (or derived from) the Work and for which the editorial revisions, annotations, elaborations, or other modifications represent, as a whole, an original work of authorship. For the purposes of this License, Derivative Works shall not include works that remain separable from, or merely link (or bind by name) to the interfaces of, the Work and Derivative Works thereof.

"Contribution" shall mean any work of authorship, including the original version of the Work and any modifications or additions to that Work or Derivative Works thereof, that is intentionally submitted to Licensor for inclusion in the Work by the copyright owner or by an individual or Legal Entity authorized to submit on behalf of the copyright owner. For the purposes of this definition, "submitted" means any form of electronic, verbal, or written communication sent to the Licensor or its representatives, including but not limited to communication on electronic mailing lists, source code control systems, and issue tracking systems that are managed by, or on behalf of, the Licensor for the purpose of discussing and improving the Work, but excluding communication that is conspicuously marked or otherwise designated in writing by the copyright owner as "Not a Contribution."

"Contributor" shall mean Licensor and any individual or Legal Entity on behalf of whom a Contribution has been received by Licensor and subsequently incorporated within the Work.

2. Grant of Copyright License. Subject to the terms and conditions of this License, each Contributor hereby grants to You a perpetual, worldwide, non-exclusive, no-charge, royalty-free, irrevocable copyright license to reproduce, prepare Derivative Works of, publicly display, publicly perform, sublicense, and distribute the Work and such Derivative Works in Source or Object form.

3. Grant of Patent License. Subject to the terms and conditions of this License, each Contributor hereby grants to You a perpetual, worldwide, non-exclusive, no-charge, royalty-free, irrevocable (except as stated in this section) patent license to make, have made, use, offer to sell, sell, import, and otherwise transfer the Work, where such license applies only to those patent claims licensable by such Contributor that are necessarily infringed by their Contribution(s) alone or by combination of their Contribution(s) with the Work to which such Contribution(s) was submitted. If You institute patent litigation against any entity (including a cross-claim or counterclaim in a lawsuit) alleging that the Work or a Contribution incorporated within the Work constitutes direct or contributory patent infringement, then any patent licenses granted to You under this License for that Work shall terminate as of the date such litigation is filed.

4. Redistribution. You may reproduce and distribute copies of the Work or Derivative Works thereof in any medium, with or without modifications, and in Source or Object form, provided that You meet the following conditions:

     (a) You must give any other recipients of the Work or Derivative Works a copy of this License; and

     (b) You must cause any modified files to carry prominent notices stating that You changed the files; and

     (c) You must retain, in the Source form of any Derivative Works that You distribute, all copyright, patent, trademark, and attribution notices from the Source form of the Work, excluding those notices that do not pertain to any part of the Derivative Works; and

     (d) If the Work includes a "NOTICE" text file as part of its distribution, then any Derivative Works that You distribute must include a readable copy of the attribution notices contained within such NOTICE file, excluding those notices that do not pertain to any part of the Derivative Works, in at least one of the following places: within a NOTICE text file distributed as part of the Derivative Works; within the Source form or documentation, if provided along with the Derivative Works; or, within a display generated by the Derivative Works, if and wherever such third-party notices normally appear. The contents of the NOTICE file are for informational purposes only and do not modify the License. You may add Your own attribution notices within Derivative Works that You distribute, alongside or as an addendum to the NOTICE text from the Work, provided that such additional attribution notices cannot be construed as modifying the License.

     You may add Your own copyright statement to Your modifications and may provide additional or different license terms and conditions for use, reproduction, or distribution of Your modifications, or for any such Derivative Works as a whole, provided Your use, reproduction, and distribution of the Work otherwise complies with the conditions stated in this License.

5. Submission of Contributions. Unless You explicitly state otherwise, any Contribution intentionally submitted for inclusion in the Work by You to the Licensor shall be under the terms and conditions of this License, without any additional terms or conditions. Notwithstanding the above, nothing herein shall supersede or modify the terms of any separate license agreement you may have executed with Licensor regarding such Contributions.

6. Trademarks. This License does not grant permission to use the trade names, trademarks, service marks, or product names of the Licensor, except as required for reasonable and customary use in describing the origin of the Work and reproducing the content of the NOTICE file.

7. Disclaimer of Warranty. Unless required by applicable law or agreed to in writing, Licensor provides the Work (and each Contributor provides its Contributions) on an "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied, including, without limitation, any warranties or conditions of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A PARTICULAR PURPOSE. You are solely responsible for determining the appropriateness of using or redistributing the Work and assume any risks associated with Your exercise of permissions under this License.

8. Limitation of Liability. In no event and under no legal theory, whether in tort (including negligence), contract, or otherwise, unless required by applicable law (such as deliberate and grossly negligent acts) or agreed to in writing, shall any Contributor be liable to You for damages, including any direct, indirect, special, incidental, or consequential damages of any character arising as a result of this License or out of the use or inability to use the Work (including but not limited to damages for loss of goodwill, work stoppage, computer failure or malfunction, or any and all other commercial damages or losses), even if such Contributor has been advised of the possibility of such damages.

9. Accepting Warranty or Additional Liability. While redistributing the Work or Derivative Works thereof, You may choose to offer, and charge a fee for, acceptance of support, warranty, indemnity, or other liability obligations and/or rights consistent with this License. However, in accepting such obligations, You may act only on Your own behalf and on Your sole responsibility, not on behalf of any other Contributor, and only if You agree to indemnify, defend, and hold each Contributor harmless for any liability incurred by, or claims asserted against, such Contributor by reason of your accepting any such warranty or additional liability.

END OF TERMS AND CONDITIONS

APPENDIX: How to apply the Apache License to your work.

To apply the Apache License to your work, attach the following boilerplate notice, with the fields enclosed by brackets "[]" replaced with your own identifying information. (Don't include the brackets!)  The text should be enclosed in the appropriate comment syntax for the file format. We also recommend that a file or class name and description of purpose be included on the same "printed page" as the copyright notice for easier identification within third-party archives.

Copyright [yyyy] [name of copyright owner]

Licensed under the Apache License, Version 2.0 (the "License");
you may not use this file except in compliance with the License.
You may obtain a copy of the License at

http://www.apache.org/licenses/LICENSE-2.0

Unless required by applicable law or agreed to in writing, software
distributed under the License is distributed on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
See the License for the specific language governing permissions and
limitations under the License.
```

### LLVM exception to the Apache License 2.0

For `compiler_builtins`.

```text
As an exception, if, as a result of your compiling your source code, portions
of this Software are embedded into an Object form of such source code, you
may redistribute such embedded portions in such Object form without complying
with the conditions of Sections 4(a), 4(b) and 4(d) of the License.

In addition, if you combine or link compiled forms of this Software with
software that is licensed under the GPLv2 ("Combined Software") and if a
court of competent jurisdiction determines that the patent provision (Section
3), the indemnity provision (Section 9) or other Section of the License
conflicts with the conditions of the GPLv2, you may retroactively and
prospectively choose to deem waived or otherwise exclude such Section(s) of
the License, but only in their entirety and only with respect to the Combined
Software.
```
