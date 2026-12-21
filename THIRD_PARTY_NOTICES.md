# Third-party notices

JBLControl includes material derived from the following projects.

## openjbl

https://github.com/NiceDayZc/openjbl

Used for: protocol analysis of the JBL Portable app, and the model catalog and EQ preset data that
`scripts/generate-catalog.py` converts into `Sources/JBLControlKit/Catalog+Generated.swift`.

```
MIT License

Copyright (c) 2026 OpenJBL contributors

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

## jbl-charge5

https://github.com/hudsonbrendon/jbl-charge5

Used for: documentation of the BLE control service and speaker-info tokens. No code is included.

```
MIT License

Copyright (c) 2026 Hudson Brendon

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

## Windows release components

The Windows downloads (`JBLControl-win-*-setup.exe` and `.zip`) are self-contained builds, so they also
redistribute these components, unmodified. Their full license texts are installed in the `licenses` folder
next to `JBLControl.exe`, and the installer asks users to accept them.

- **Microsoft Windows App SDK** (WinUI 3, windowing, runtime): Microsoft Software License Terms for the
  Windows App SDK, which permit redistributing the files the SDK's NuGet packages place with an app.
  https://github.com/microsoft/WindowsAppSDK
- **Microsoft .NET runtime**: Microsoft Software License Terms for the Microsoft .NET Library (the terms of
  Microsoft's .NET builds; the source is MIT-licensed), with the third-party notices that ship with .NET.
  https://github.com/dotnet/runtime
- **.NET Community Toolkit** (CommunityToolkit.Mvvm): MIT License, Copyright (c) .NET Foundation and
  Contributors. https://github.com/CommunityToolkit/dotnet

## Linux release components

The Linux downloads (`JBLControl-linux-*.tar.gz`) are self-contained builds, so they also redistribute these
components, unmodified:

- **Microsoft .NET runtime**: as above. https://github.com/dotnet/runtime
- **Avalonia** (UI framework, Fluent theme, X11 and freedesktop support): MIT License, Copyright (c) The
  Avalonia Project. https://github.com/AvaloniaUI/Avalonia
- **SkiaSharp** and **HarfBuzzSharp** (drawing and text shaping, with their native Skia and HarfBuzz
  libraries): MIT License, Copyright (c) .NET Foundation and Contributors; Skia: BSD 3-Clause, Copyright
  (c) Google Inc.; HarfBuzz: Old MIT License. https://github.com/mono/SkiaSharp
- **Inter** font (via Avalonia.Fonts.Inter, used when no system font is found): SIL Open Font License 1.1,
  Copyright (c) The Inter Project Authors. https://github.com/rsms/inter
- **Tmds.DBus.Protocol** (D-Bus, to talk to BlueZ and the desktop): MIT License, Copyright (c) Tom
  Deseyn. https://github.com/tmds/Tmds.DBus
- **.NET Community Toolkit**: as above.
