# ADR 0601 — I3 interop priorities from the pinned corpus, and how COM would run in CI

Area: interop

| | |
| --- | --- |
| Status | accepted |
| Index | [decision records](README.md) |
| Date | 2026-12-11 |
| Issue | [#643](https://github.com/Hawkynt/Polypiler/issues/643) (`IOP-SPIKE-I3`), for the epic [#638](https://github.com/Hawkynt/Polypiler/issues/638) and its sub-issues [#639](https://github.com/Hawkynt/Polypiler/issues/639), [#640](https://github.com/Hawkynt/Polypiler/issues/640), [#641](https://github.com/Hawkynt/Polypiler/issues/641), [#642](https://github.com/Hawkynt/Polypiler/issues/642), [#644](https://github.com/Hawkynt/Polypiler/issues/644), [#645](https://github.com/Hawkynt/Polypiler/issues/645) |
| Requirements | [PRD §33.1](../prd/09-interop-acceptance-and-execution.md#s33) I3 "prioritized by real corpus requirements"; [PRD §29](../prd/08-interop-and-language-semantics.md#s29) |
| Evidence | [`evidence/0601/survey`](evidence/0601/survey) (script, extraction, every hit in `hits.tsv`); [`evidence/0601/com`](evidence/0601/com) (the COM prototype and its run under Wine) |

## Question

Which of callbacks, C varargs, run-time library loading, COM/Automation, rich Automation types and x87
by-value passing occur in the pinned upstream sources — and for COM: where would interface descriptions
come from, and which independent oracle can execute a COM server in CI?

## Decision

1. **Order of the I3 sub-issues:** callbacks (#640) first, run-time library loading (#642) second —
   both stay in P4. C varargs (#644), x87 by-value bridges (#645) and the Automation types (#639) are
   **deferred to P5**: the pinned corpus calls no foreign function through any of them.
2. **COM (#641) is closed as not planned**, and COM stays unsupported in the capability report (it has
   no entry today and gets none). The only COM in the corpus is one Windows-only test oracle of
   PNGCrushCS, which no fixture translates. The answers below stay recorded for whoever reopens it.
3. **If COM is reopened, its oracle is an in-process server run under Wine** (option 2 of #643): a COM
   server and driver built for x86-64 Windows ran under Wine 11.22 on Linux, through `DllGetClassObject`
   without any registry entry, with every HRESULT and reference count as COM specifies (below). A
   Windows runner (option 3) is the second leg, not the only one.
4. **If COM is reopened, interface descriptions come from C headers through the C importer** (source C):
   the `CINTERFACE` vtable structs that `widl` and MIDL write, read with #319's importer from the
   mingw-w64 headers (ZPL-2.1, public domain in part) or from Wine's IDL (LGPL-2.1-or-later). A
   hand-written binding manifest (source A) stays the fallback for an interface no header describes;
   type libraries (source B) are not read.
5. **Follow-ups drafted:** the C# emission of callbacks and of run-time loading, which #640 and #642
   leave "to follow-up issues after #643" — both justified by CompressionWorkbench's FUSE and Dokan code.

## Survey

[`survey.py`](evidence/0601/survey/survey.py) runs language-aware patterns over the source files of each
pin ([`extract.sh`](evidence/0601/survey/extract.sh)): C# attributes and APIs (`[DllImport]`,
`[LibraryImport]`, `static extern`, `[UnmanagedFunctionPointer]`, `delegate* unmanaged`,
`GetFunctionPointerForDelegate`, `__arglist`, `NativeLibrary.*`, `[ComImport]`, `CoCreateInstance`,
`UnmanagedType.BStr|SafeArray|…`), PowerBASIC (`DECLARE … LIB`, `CODEPTR`, `CALL DWORD`, `NEWCOM`,
`OBJECT CALL`, `AS VARIANT`, `BYVAL … AS EXT`), Kotlin/Java (`external fun`, `native`, `System.load*`),
C/C++ (`JNIEXPORT`, `extern "C"`, `va_list`, `...)`, `dlopen`, `LoadLibrary`, `long double`, `BSTR`,
`VARIANT`), Python (`ctypes`, `CFUNCTYPE`) and JavaScript (`ActiveXObject`, `ffi`). Comment lines are
skipped. Every hit, with its path and line, is in [`hits.tsv`](evidence/0601/survey/hits.tsv) (280 lines);
each was read and classified by hand.

Pins: `Hawkynt/PB-Compiler@0d73acbea185a2597357d53f7ce9acb44758ba76`,
`Hawkynt/Hawkynt.github.io@b3a8a8e92cbca83475986391c3cac56f0b185d29`,
`Hawkynt/MediaDroid@7f8b6b995cbe54a6afb290a900748393bf01e272`,
`Hawkynt/CompressionWorkbench@21e609396e8fceb80e49185cc34cab7bce7f6483`,
`Hawkynt/PNGCrushCS@9d8117695e12457bf0c1158d1fc6ebccc53acc45`.

| Feature | Occurrences (lines / files) | Where, at the pins | Foreign use a translation meets |
| --- | --- | --- | --- |
| Foreign declarations | 210 / 21 | CompressionWorkbench `Compression.Mounting.Fuse/LibFuseNative.cs` (22 `[DllImport]` of libfuse, cdecl), tests `CodecProof/WindowsCompression.cs` (ntdll), `Ntfs/ReferenceVectors/WofPayloadGenerator.cs`, `Rar/Conformance/tools/mkinputs.py` (`ctypes`); PNGCrushCS `Crush.Viewer/WindowCapture.cs` (user32/gdi32), `Hawkynt.ImageTransformUI/ReduceColorsWindow.cs`, two tests; MediaDroid's JNI surface: `NativeInterpolation.kt`, `LibAss.kt`, `NativeNetworks.kt` (`external fun`) with `native/jni/*.cpp` (`JNIEXPORT`), `tools/ffmpeg`; PB-Compiler one test (`DosBoxRunner.cs`, user32) | yes — P/Invoke is #1332 (closed); JNI is not an I3 feature |
| Callbacks | 22 / 2 product, 3 / 1 tool | CompressionWorkbench `Compression.Mounting.Fuse/FuseNativeSession.cs`: 20 `[UnmanagedFunctionPointer(Cdecl)]` delegates placed in libfuse's low-level operations struct through `Marshal.GetFunctionPointerForDelegate` (line 250); MediaDroid `native/ass/overlay.cpp:21,85`, a C++ function given to libass as its message callback (`ass_set_message_cb`); `tools/ffmpeg/mediadroid/jni/mediadroid_demux.cc` calls back into Java (JNI) | **yes, product code** |
| Run-time library loading | 9 / 5 product, 1 / 1 test | CompressionWorkbench `Compression.Mounting.Dokan/DokanRuntimeProbe.cs:40,78,79` (`NativeLibrary.TryLoad`, `TryGetExport`, `GetDelegateForFunctionPointer<VersionProcedure>`, a `Winapi` delegate) and `Compression.Mounting.Fuse/FuseRuntimeProbe.cs:25`; MediaDroid `System.loadLibrary`/`System.load` (JNI libraries) in three Kotlin files | **yes, product code** |
| C varargs | 1 / 1 product, 5 / 3 oracle runtime | PB-Compiler's own C runtime *defines* variadic functions (`runtime/pbc_rt.c:67` `rt_str_concat_n`, `runtime/pbc_parallel.c:31` `rt_parallel_for`); MediaDroid's libass callback takes a `va_list` (`overlay.cpp:21`) | **no foreign call to a variadic function**; a `va_list` parameter is out of #644's scope |
| COM | 7 / 1 test, 1 / 1 vendored | PNGCrushCS `Tests/Hawkynt.FileFormats.Images.Tests/StructuredStorageOracle.cs`: `IStorage` and `IEnumSTATSTG` as `[ComImport]` interfaces over ole32's structured storage, a Windows-only test oracle (`IsAvailable => OperatingSystem.IsWindows()`); Hawkynt.github.io `GrabList/external/jquery-1.11.1.min.js` (vendored jQuery's `ActiveXObject` fallback for old Internet Explorer) | **no** — a test oracle and a vendored library |
| Automation types (BSTR, VARIANT, SAFEARRAY) | 0 | — | no |
| x87 by-value | 21 / 2 oracle runtime | PB-Compiler `runtime/pbc_rt.c` and `runtime/pbc_rt.h` pass `long double` by value between the compiler's generated C and its runtime (`rt_print_ext`, `rt_str_from_ext`, …) — inside the oracle toolchain, never across a foreign boundary of a corpus program; the PowerBASIC sources use `EXT` (`tests/idioms/ARRAYS2.BAS`) without any `DECLARE … LIB` | no |

No PowerBASIC source at the pin declares a library routine (`DECLARE … LIB`: 0), uses `CODEPTR` or a COM
object (`NEWCOM`, `OBJECT CALL`: 0). The only Python foreign use is a test-input generator of CompressionWorkbench
(`Compression.Tests/Rar/Conformance/tools/mkinputs.py:2,24`, `ctypes.WinDLL("kernel32")`).

## COM, if it is ever needed

### Oracle: an in-process server under Wine — ran

[`evidence/0601/com`](evidence/0601/com): `server.c` is a COM server with one class and one interface
(`ICalc`: `Add(i32, i32, out i32)`, `Greet(BSTR, out BSTR)`, `Scale(f64, out f64)`), `client.c` the driver
that loads it with `LoadLibraryA`, takes `DllGetClassObject` and `DllCanUnloadNow` by `GetProcAddress`,
and logs every HRESULT and reference count. The COM binary contract is written out by hand
([`com_abi.h`](evidence/0601/com/com_abi.h)): no Windows SDK header, no CRT. [`build.sh`](evidence/0601/com/build.sh)
builds both with **clang 23.1.5 and lld-link** (`--target=x86_64-pc-windows-msvc`, import libraries from
`.def` files by `llvm-dlltool`) — mingw-w64 is not installed on the development host and not a key of
`tooling/toolchains.lock`, while `clang` and `lld` are; the PE files and the calling contract are the same
either way. Under **Wine 11.22** (`WINEDEBUG=-all`, a fresh prefix, no registration):

| Step | Result |
| --- | --- |
| `DllGetClassObject` with an unknown CLSID | `0x80040111` `CLASS_E_CLASSNOTAVAILABLE` |
| `DllGetClassObject` | `S_OK` |
| `CreateInstance` with an outer object | `0x80040110` `CLASS_E_NOAGGREGATION` |
| `CreateInstance` | `S_OK` (reference count 1) |
| `QueryInterface(IClassFactory)` on `ICalc` | `0x80004002` `E_NOINTERFACE` |
| `QueryInterface(IUnknown)`, `AddRef` | `S_OK`; count 3 |
| `Add(0x7FFFFFFF, 1)` | `S_OK`, −2147483648 (wraps) |
| `Scale(3.0)` (a double by value) | `S_OK`, 7.5 |
| `Greet("COM")` through Wine's `oleaut32` `SysAllocString`/`SysStringLen` | `S_OK`, "Hello, COM", length 10 |
| `DllCanUnloadNow` while the object lives | `S_FALSE` |
| `Release`, `Release`, `Release` | 2, 1, 0 — the object is freed on the last |
| `DllCanUnloadNow` afterwards | `S_OK` |

Run time: 4.5 s per run with the prefix in place, 53 s for the first run that creates the prefix.
The full log is [`run.wine-11.22.txt`](evidence/0601/com/run.wine-11.22.txt). Wine is independent of
Polypiler and of Windows; a Windows runner running the same two files is the second leg and needs
nothing else. Not run here: the Windows leg (no Windows host), and a 32-bit (`i386`, `stdcall`) build.

### Interface descriptions

| Source | Format reference | Reader and its licence | Effort | Verdict |
| --- | --- | --- | --- | --- |
| A. Hand-written binding manifest (IID, ordered methods, signatures) | our own schema | none needed | one file per interface, written and reviewed by hand; slot order is the error that nothing catches | fallback only |
| B. Type libraries (`.tlb`, resources of a DLL) | the MSFT and SLTG formats have no normative public specification; Microsoft documents only the `ITypeLib`/`ITypeInfo` API | Wine's `dlls/oleaut32/typelib.c` and `typelib.h` (LGPL-2.1-or-later, rung 1 for this repository's LGPL-3.0-or-later; read at `wine-mirror/wine@d5fc2b8f6306fa5f82a9c4a1f1c77255e3defd3a`), or `LoadTypeLib` run under Wine as an oracle | a binary format reader of our own, verified against Wine | rejected |
| C. C headers through the C importer | the `CINTERFACE` branch that `widl` and MIDL write: one `…Vtbl` struct of function pointers per interface, slots in order, IIDs as `DEFINE_GUID` | #319's C importer, no new reader. Headers: mingw-w64's (`mingw-w64/mingw-w64@6bbf64ca2c67b4571e8bd46024f6cdfe2f9c4875`, `COPYING`: ZPL-2.1 "with exception of certain parts … Public Domain, BSD, or LGPL"; `mingw-w64-headers/include/oaidl.h` is "Autogenerated by WIDL 11.22"), Wine's IDL (LGPL-2.1-or-later); the Windows SDK's headers are not used (Microsoft's licence) | reuses the C path | **chosen** |

## What follows

- #641: closed as not planned with a link here; #639, #644 and #645 move to the milestone P5 and stay
  drafts; #640 and #642 keep P4, in that order. The epic #638 lists the order.
- Follow-up drafts: the C# emission of callbacks (#640's "C# emission → follow-up issues after #643"), with
  CompressionWorkbench's FUSE operations struct as its corpus case, and the C# emission of run-time
  loading (#642's), with the Dokan and FUSE probes.
- JNI (MediaDroid's Kotlin `external fun`, 31 lines, and its `JNIEXPORT` side) is a foreign surface the
  survey found that is not an I3 feature; it is noted here and not drafted.
