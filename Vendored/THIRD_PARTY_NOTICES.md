# Third-party notices — Vendored

The folders here are third-party source kept verbatim in its upstream formatting, so that the next
upstream release applies cleanly. Nothing in them is restyled or edited.

## doctest

- **Folder:** `Vendored/doctest` (`doctest.h`, `LICENSE.txt`)
- **Version:** 2.5.3 (`tooling/toolchains.lock`, key `doctest`)
- **Source:** <https://github.com/doctest/doctest> (tag `v2.5.3`, commit `2d0a9359a60c51affe2a9bebb1be1dca47868151`), file `doctest/doctest.h`
- **SHA-256 of `doctest.h`:** `cfd518a3ef90f67e1f3ba514df23fb3627437de1a2feeba78cf5062a40021421`
- **Used for:** the test executables of generated C++ packages, which `CppRunner.RunTests` builds
  and runs (#412); no part of it is compiled into a Polypiler assembly
- Licence: MIT

```
The MIT License (MIT)

Copyright (c) 2016-2023 Viktor Kirilov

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
