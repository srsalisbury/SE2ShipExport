# Third-party notices

This project's own code is under the MIT licence in [LICENSE](LICENSE). It includes or uses the following.

## Keen Software House's prototype toolkit (in the source and the release zip)

`SE2Core\`, and the launcher, game-finder, build and packaging scripts, come from
[Se2PrototypeHubandSkill](https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill), some of them adapted:

```text
MIT License

Copyright (c) 2026 Keen Software House s.r.o.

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

## Harmony (`0Harmony.dll`, in the release zip)

[Harmony](https://github.com/pardeike/Harmony) patches the game's methods at run time. MIT licence, text in
`0Harmony-LICENSE.txt` (`tools\` in the source). Its DLL contains
[MonoMod](https://github.com/MonoMod/MonoMod), [Mono.Cecil](https://github.com/jbevain/cecil) and
[Iced](https://github.com/icedland/iced), all MIT licence.

## BCnEncoder.NET (`BCnEncoder.dll`, in the release zip)

[BCnEncoder.NET](https://github.com/Nominom/BCnEncoder.NET) by Nominom decodes the game's compressed textures. MIT or
Unlicense; used here under the Unlicense.

## CommunityToolkit.HighPerformance (`CommunityToolkit.HighPerformance.dll`, in the release zip)

Used by BCnEncoder.NET. [.NET Community Toolkit](https://github.com/CommunityToolkit/dotnet), copyright .NET Foundation
and Contributors, MIT licence, text in `CommunityToolkit.HighPerformance-LICENSE.md` and
`CommunityToolkit.HighPerformance-ThirdPartyNotices.txt` (`tools\` in the source).

## three.js (`web\three\`, in the source, the release zip and every export's `web` folder)

[three.js](https://threejs.org) r160, copyright three.js authors, MIT licence, text in `web\three\LICENSE`.

## Build tools (not distributed)

[xUnit](https://xunit.net), Apache 2.0, for the tests. It comes from NuGet when you build.

## Space Engineers 2

The plugin runs inside the game and compiles against its DLLs, which stay in your own installation. No game files are
included here. Models it exports contain Keen Software House's content, which no licence in this project covers.
