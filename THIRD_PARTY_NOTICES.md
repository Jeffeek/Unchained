# Third-Party Notices

Unchained uses or bundles the following third-party components.
Each component retains its own license and copyright.

---

## FreeType2

**License:** FreeType License (FTL) — https://freetype.org/license.html  
**Source:** https://freetype.org

> Portions of this software are copyright © The FreeType Project (www.freetype.org).
> All rights reserved.

The FTL is a BSD-style license. Redistribution in binary form requires the above
attribution to appear in your product documentation.

---

## FreeTypeSharp

**License:** MIT — https://opensource.org/licenses/MIT  
**Copyright:** Copyright (c) Ryan Cheung and FreeTypeSharp contributors  
**Source:** https://github.com/ryancheung/FreeTypeSharp

FreeTypeSharp provides the managed FreeType2 bindings and bundles the native FreeType2
binaries for Windows, macOS, and linux-x64. The linux-arm64 binary is supplied separately
by `Unchained.Drawing.Runtimes`.

---

## HarfBuzzSharp

**License:** MIT — https://opensource.org/licenses/MIT  
**Copyright (wrapper):** Copyright (c) 2015–2016 Xamarin, Inc.; Copyright (c) 2017–2018 Microsoft Corporation  
**Copyright (HarfBuzz):** Copyright © 2010–2022 The HarfBuzz Project Authors  
**Source:** https://github.com/mono/SkiaSharp (wrapper); https://harfbuzz.github.io

---

## JpegLibrary

**License:** MIT — https://opensource.org/licenses/MIT  
**Copyright:** Copyright (c) 2019–2021 yigolden  
**Source:** https://github.com/yigolden/JpegLibrary

---

## PDFium

**License:** BSD 3-Clause and Apache License 2.0 — https://pdfium.googlesource.com/pdfium/+/refs/heads/main/LICENSE  
**Copyright:** Copyright 2014 The PDFium Authors  
**Source:** https://pdfium.googlesource.com/pdfium/

Used by `Unchained.Pdf.Rendering` through PDFiumCore (Apache License 2.0, https://github.com/Dtronix/PDFiumCore)
with the native binaries of https://github.com/bblanchon/pdfium-binaries.

---

## Unicode Character Database

**License:** Unicode License v3 — https://www.unicode.org/license.txt  
**Copyright:** Copyright © 1991–2026 Unicode, Inc.  
**Source:** https://www.unicode.org/Public/3.2-Update/ and https://www.unicode.org/Public/UCD/latest/ucd/

`Unchained.Pdf` contains the normalization data of Unicode 3.2 in a compact form, for passwords (RFC 4013), and the
bidirectional classes and brackets of Unicode 18.0 in a compact form, for the text of form fields (UAX #9).

---

## Adobe CMap Resources

**License:** BSD 3-Clause — https://github.com/adobe-type-tools/cmap-resources/blob/master/LICENSE.md  
**Copyright:** Copyright 1990-2023 Adobe. All rights reserved.  
**Source:** https://github.com/adobe-type-tools/cmap-resources and https://github.com/adobe-type-tools/mapping-resources-pdf

`Unchained.Pdf` contains the predefined CMaps of ISO 32000-1 and the CID to Unicode tables in a compact form.

> Redistribution and use in source and binary forms, with or without modification, are permitted provided that the
> following conditions are met:
>
> Redistributions of source code must retain the above copyright notice, this list of conditions and the following
> disclaimer.
>
> Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following
> disclaimer in the documentation and/or other materials provided with the distribution.
>
> Neither the name of Adobe nor the names of its contributors may be used to endorse or promote products derived from
> this software without specific prior written permission.
>
> THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES,
> INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
> DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
> SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
> SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY,
> WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
> OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

---

## Noto Sans CJK

**License:** SIL Open Font License 1.1 — https://openfontlicense.org  
**Copyright:** © 2014-2021 Adobe (http://www.adobe.com/). Noto is a trademark of Google Inc.  
**Source:** https://github.com/notofonts/noto-cjk (release Sans2.004, `Sans/OTC/NotoSansCJK-Regular.ttc`, unmodified)

`Unchained.Drawing.Text` bundles the font. PDF rendering uses it for Chinese, Japanese and Korean text in fonts that
are not embedded.

> This Font Software is licensed under the SIL Open Font License,
> Version 1.1.
>
> This license is copied below, and is also available with a FAQ at:
> http://scripts.sil.org/OFL
>
> -----------------------------------------------------------
> SIL OPEN FONT LICENSE Version 1.1 - 26 February 2007
> -----------------------------------------------------------
>
> PREAMBLE
> The goals of the Open Font License (OFL) are to stimulate worldwide
> development of collaborative font projects, to support the font
> creation efforts of academic and linguistic communities, and to
> provide a free and open framework in which fonts may be shared and
> improved in partnership with others.
>
> The OFL allows the licensed fonts to be used, studied, modified and
> redistributed freely as long as they are not sold by themselves. The
> fonts, including any derivative works, can be bundled, embedded,
> redistributed and/or sold with any software provided that any reserved
> names are not used by derivative works. The fonts and derivatives,
> however, cannot be released under any other type of license. The
> requirement for fonts to remain under this license does not apply to
> any document created using the fonts or their derivatives.
>
> DEFINITIONS
> "Font Software" refers to the set of files released by the Copyright
> Holder(s) under this license and clearly marked as such. This may
> include source files, build scripts and documentation.
>
> "Reserved Font Name" refers to any names specified as such after the
> copyright statement(s).
>
> "Original Version" refers to the collection of Font Software
> components as distributed by the Copyright Holder(s).
>
> "Modified Version" refers to any derivative made by adding to,
> deleting, or substituting -- in part or in whole -- any of the
> components of the Original Version, by changing formats or by porting
> the Font Software to a new environment.
>
> "Author" refers to any designer, engineer, programmer, technical
> writer or other person who contributed to the Font Software.
>
> PERMISSION & CONDITIONS
> Permission is hereby granted, free of charge, to any person obtaining
> a copy of the Font Software, to use, study, copy, merge, embed,
> modify, redistribute, and sell modified and unmodified copies of the
> Font Software, subject to the following conditions:
>
> 1) Neither the Font Software nor any of its individual components, in
> Original or Modified Versions, may be sold by itself.
>
> 2) Original or Modified Versions of the Font Software may be bundled,
> redistributed and/or sold with any software, provided that each copy
> contains the above copyright notice and this license. These can be
> included either as stand-alone text files, human-readable headers or
> in the appropriate machine-readable metadata fields within text or
> binary files as long as those fields can be easily viewed by the user.
>
> 3) No Modified Version of the Font Software may use the Reserved Font
> Name(s) unless explicit written permission is granted by the
> corresponding Copyright Holder. This restriction only applies to the
> primary font name as presented to the users.
>
> 4) The name(s) of the Copyright Holder(s) or the Author(s) of the Font
> Software shall not be used to promote, endorse or advertise any
> Modified Version, except to acknowledge the contribution(s) of the
> Copyright Holder(s) and the Author(s) or with their explicit written
> permission.
>
> 5) The Font Software, modified or unmodified, in part or in whole,
> must be distributed entirely under this license, and must not be
> distributed under any other license. The requirement for fonts to
> remain under this license does not apply to any document created using
> the Font Software.
>
> TERMINATION
> This license becomes null and void if any of the above conditions are
> not met.
>
> DISCLAIMER
> THE FONT SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
> EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO ANY WARRANTIES OF
> MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT
> OF COPYRIGHT, PATENT, TRADEMARK, OR OTHER RIGHT. IN NO EVENT SHALL THE
> COPYRIGHT HOLDER BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
> INCLUDING ANY GENERAL, SPECIAL, INDIRECT, INCIDENTAL, OR CONSEQUENTIAL
> DAMAGES, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
> FROM, OUT OF THE USE OR INABILITY TO USE THE FONT SOFTWARE OR FROM
> OTHER DEALINGS IN THE FONT SOFTWARE.

---

## Adobe Core 14 Font Metrics

**Copyright:** Copyright (c) 1985, 1987, 1989, 1990, 1991, 1992, 1993, 1997 Adobe Systems Incorporated. All Rights Reserved.  
**Source:** `resources/afm` of https://github.com/apache/pdfbox

The advance widths of the standard 14 fonts in `Unchained.Pdf` come from these files, whose terms say:

> This file and the 14 PostScript(R) AFM files it accompanies may be used, copied, and distributed for any
> purpose and without charge, with or without modification, provided that all copyright notices are retained.

---

## Liberation Fonts

**License:** SIL Open Font License 1.1 — https://openfontlicense.org  
**Copyright:** Digitized data copyright (c) 2010 Google Corporation; Copyright (c) 2012 Red Hat, Inc.  
**Source:** https://github.com/liberationfonts/liberation-fonts (version 2.1.5, unmodified)

`Unchained.Drawing.Text` bundles the fonts. PDF rendering uses them as substitutes for Helvetica, Times and Courier.

> Digitized data copyright (c) 2010 Google Corporation
> 	with Reserved Font Arimo, Tinos and Cousine.
> Copyright (c) 2012 Red Hat, Inc.
> 	with Reserved Font Name Liberation.
>
> This Font Software is licensed under the SIL Open Font License,
> Version 1.1.
>
> This license is copied below, and is also available with a FAQ at:
> http://scripts.sil.org/OFL
>
> SIL OPEN FONT LICENSE Version 1.1 - 26 February 2007
>
> PREAMBLE The goals of the Open Font License (OFL) are to stimulate
> worldwide development of collaborative font projects, to support the font
> creation efforts of academic and linguistic communities, and to provide
> a free and open framework in which fonts may be shared and improved in
> partnership with others.
>
> The OFL allows the licensed fonts to be used, studied, modified and
> redistributed freely as long as they are not sold by themselves.
> The fonts, including any derivative works, can be bundled, embedded,
> redistributed and/or sold with any software provided that any reserved
> names are not used by derivative works.  The fonts and derivatives,
> however, cannot be released under any other type of license.  The
> requirement for fonts to remain under this license does not apply to
> any document created using the fonts or their derivatives.
>
>
>
> DEFINITIONS
> "Font Software" refers to the set of files released by the Copyright
> Holder(s) under this license and clearly marked as such.
> This may include source files, build scripts and documentation.
>
> "Reserved Font Name" refers to any names specified as such after the
> copyright statement(s).
>
> "Original Version" refers to the collection of Font Software components
> as distributed by the Copyright Holder(s).
>
> "Modified Version" refers to any derivative made by adding to, deleting,
> or substituting ? in part or in whole ?
> any of the components of the Original Version, by changing formats or
> by porting the Font Software to a new environment.
>
> "Author" refers to any designer, engineer, programmer, technical writer
> or other person who contributed to the Font Software.
>
>
> PERMISSION & CONDITIONS
>
> Permission is hereby granted, free of charge, to any person obtaining a
> copy of the Font Software, to use, study, copy, merge, embed, modify,
> redistribute, and sell modified and unmodified copies of the Font
> Software, subject to the following conditions:
>
> 1) Neither the Font Software nor any of its individual components,in
>    Original or Modified Versions, may be sold by itself.
>
> 2) Original or Modified Versions of the Font Software may be bundled,
>    redistributed and/or sold with any software, provided that each copy
>    contains the above copyright notice and this license. These can be
>    included either as stand-alone text files, human-readable headers or
>    in the appropriate machine-readable metadata fields within text or
>    binary files as long as those fields can be easily viewed by the user.
>
> 3) No Modified Version of the Font Software may use the Reserved Font
>    Name(s) unless explicit written permission is granted by the
>    corresponding Copyright Holder. This restriction only applies to the
>    primary font name as presented to the users.
>
> 4) The name(s) of the Copyright Holder(s) or the Author(s) of the Font
>    Software shall not be used to promote, endorse or advertise any
>    Modified Version, except to acknowledge the contribution(s) of the
>    Copyright Holder(s) and the Author(s) or with their explicit written
>    permission.
>
> 5) The Font Software, modified or unmodified, in part or in whole, must
>    be distributed entirely under this license, and must not be distributed
>    under any other license. The requirement for fonts to remain under
>    this license does not apply to any document created using the Font
>    Software.
>
>
>
> TERMINATION
> This license becomes null and void if any of the above conditions are not met.
>
>
>
> DISCLAIMER
> THE FONT SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
> EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO ANY WARRANTIES OF
> MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT
> OF COPYRIGHT, PATENT, TRADEMARK, OR OTHER RIGHT.  IN NO EVENT SHALL THE
> COPYRIGHT HOLDER BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
> INCLUDING ANY GENERAL, SPECIAL, INDIRECT, INCIDENTAL, OR CONSEQUENTIAL
> DAMAGES, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
> FROM, OUT OF THE USE OR INABILITY TO USE THE FONT SOFTWARE OR FROM OTHER
> DEALINGS IN THE FONT SOFTWARE.

---

## JBig2Decoder.NETStandard

**License:** MIT — https://opensource.org/licenses/MIT  
**Copyright:** Copyright nicholsab 2024  
**Source:** https://github.com/nicholasab/JBig2Decoder

---

## CoreJ2K

**License:** BSD 3-Clause — https://opensource.org/licenses/BSD-3-Clause  
**Copyright:** Copyright (c) 2024–2026 Sjofn LLC  
**Source:** https://github.com/Efferent-Health/fo-dicom.Codecs

This package includes software originally developed under the JPEG 2000 standard (ISO/IEC 15444).
The following notice from the original JJ2000 5.1 implementation must be preserved:

> This software module was originally developed by Raphaël Grosbois and Diego Santa Cruz
> (Swiss Federal Institute of Technology-EPFL); Joel Askelöf (Ericsson Radio Systems AB);
> and Bertrand Berthelot, David Bouchard, Félix Henry, Gerard Mozelle and Patrice Onno
> (Canon Research Centre France S.A) in the course of development of the JPEG2000 standard.
>
> Copyright (c) 1999/2000 JJ2000 Partners.

---

## Markdig

**License:** BSD 2-Clause — https://opensource.org/licenses/BSD-2-Clause  
**Copyright:** Copyright (c) Alexandre Mutel  
**Source:** https://github.com/xoofx/markdig

---

## System.Security.Cryptography.Pkcs

**License:** MIT — https://opensource.org/licenses/MIT  
**Copyright:** Copyright (c) .NET Foundation and Contributors  
**Source:** https://github.com/dotnet/runtime

---

## DocumentFormat.OpenXml

**License:** MIT — https://opensource.org/licenses/MIT  
**Copyright:** Copyright (c) Microsoft Corporation and the .NET Foundation  
**Source:** https://github.com/dotnet/Open-XML-SDK

Used by `Unchained.Ooxml` (and transitively by `Unchained.Pptx`) for OPC package
read/write of OOXML documents.

---

## DejaVu Fonts

**License:** Bitstream Vera Fonts Copyright — https://dejavu-fonts.github.io/License.html  
**Copyright:** Copyright (c) 2003 Bitstream, Inc. All Rights Reserved.  
DejaVu changes are in the public domain. Some glyphs © Tavmjong Bah.  
**Source:** https://dejavu-fonts.github.io

Redistribution of DejaVu fonts in binary form (embedded in software) is permitted
under the Bitstream Vera license. The fonts may not be sold as standalone products.

---

## Noto Sans

**License:** SIL Open Font License 1.1 — https://scripts.sil.org/OFL  
**Copyright:** Copyright 2022 The Noto Project Authors (https://github.com/notofonts)  
**Source:** https://fonts.google.com/noto

The SIL Open Font License permits embedding in software products.
The font may not be sold by itself. A copy of the OFL is available at the URL above.
