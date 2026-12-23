# Audit of the PB-Compiler LLVM emitter

What `Hawkynt/PB-Compiler` emits when it writes textual LLVM IR, read at the pinned commit and checked
with the real LLVM tools. It is the inventory PRD §26.5 L0 asks for before
[FMT-LLVM-SPEC (#69)](https://github.com/Hawkynt/Polypiler/issues/69) specifies the LLVM contracts and
[FMT-LLVM-EXPORT-LL (#852)](https://github.com/Hawkynt/Polypiler/issues/852) carries the emitter over.
It describes; it changes nothing in PB-Compiler.

## Pin and tools

| What | Value |
| --- | --- |
| Repository | `Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e` (LGPL-3.0-or-later) |
| Audited file | `PowerBasic.Compiler/Ir/LlvmEmitter.cs`, 451 lines; cited below as `LlvmEmitter.cs:<line>` |
| Other files cited | `PowerBasic.Compiler/Ir/EmitDeclinedException.cs`, `PowerBasic.Compiler/Ir/IrType.cs`, `PowerBasic.Compiler/Ir/IrConstant.cs`, `PowerBasic.Compiler/Ir/IrFNeg.cs`, `pbc/Driver.cs`, `PowerBasic.Compiler.Tests/Ir/LlvmEmitterTests.cs`, `PowerBasic.Compiler.Tests/Cli/EmitLlvmTests.cs`, `PowerBasic.Compiler.Tests/Ir/EmitterNeverThrowsTests.cs` |
| `pbc` | built from the pin with .NET SDK 10.0.116 (`dotnet build pbc/pbc.csproj -c Release`) |
| LLVM | 23.1.3 (`llvm-as`, `opt`, `llc` and `llvm-config` of the official release archive all report 23.1.3), the `llvm` key of `tooling/toolchains.lock` |
| Characterization | `tests/fixtures/formats/llvm/pb/characterization.yaml`, checked by `Polypiler.Tests.Acceptance/Formats/Llvm/PbEmitterCharacterizationTests.cs` |

Two kinds of evidence back the rows. **Code** is the cited line at the pin. **Run** is the output of
`pbc --emit-llvm` over the 615 `.BAS` files under `tests/` at the pin, each run in its own folder on
its bare file name and fed to `llvm-as` and `opt -passes=verify -disable-output`, and the accepted
ones to `llc -O2`:

| Outcome | Modules |
| --- | --- |
| `pbc --emit-llvm` exits 0 and prints a module | 595 |
| `pbc` declines (exit 1): binder errors 13 (pb36 programs under the default dialect, `NOINLINE` modules, `THIS`), far pointer 5, inline assembly the lowering rejects 2 | 20 |
| `llvm-as` and `opt -passes=verify` accept the module | 595 of 595 |
| `llvm-as` and `opt` reject the module | 0 of 595 |
| `llc -O2` lowers an accepted module to x86-64 | 595 of 595 |

The audit before this one, at `0d73acbea185a2597357d53f7ce9acb44758ba76` (330 lines, 213 programs),
found 31 modules that LLVM rejected for findings F1 and F2; PB-Compiler has fixed both since.

`lli` was not run: the modules declare `rt_*` entries of PB-Compiler's runtime and define none of
them, so they cannot run on their own. A construct marked "not in the corpus" was not emitted by any
of the 595 modules, so only its code is cited.

## 1. IR construct to emitted LLVM text

| Construct | Emitted text | Source | Evidence |
| --- | --- | --- | --- |
| Module header | `; ModuleID = '<name>'`, then `target triple = "<triple>"` only when a triple is passed; never `target datalayout` | `LlvmEmitter.cs:54-58` | Run: every module; `pbc` passes `x86_64-unknown-linux-gnu` (`Driver.cs:598`) |
| Byte global (`Bytes`) | `@name = private constant [N x i8] c"..."` | `LlvmEmitter.cs:60-62` | Run: `MINI.BAS`, `DATAREAD.BAS` |
| Integer global (`IntegerValues`) | `@name = private constant [N x iB] [iB v, ...]`, each value wrapped to the type; an invalid initializer is declined | `LlvmEmitter.cs:63-64`, `LlvmEmitter.cs:98-111` | Code; not in the corpus |
| Floating global (`FloatingValues`) | `@name = private constant [N x float\|double] [float 0x..., ...]`; anything but binary32/binary64 with a matching count is a `BackendInvariantException` | `LlvmEmitter.cs:65-66`, `LlvmEmitter.cs:113-127` | Code; not in the corpus |
| Extended global (`ExtendedValues`) | `@name = private constant [N x x86_fp80] [x86_fp80 0xK..., ...]`; an invalid initializer is declined | `LlvmEmitter.cs:67-68`, `LlvmEmitter.cs:85-96` | Code; not in the corpus |
| Typed global | `@name = global T zeroinitializer`, `[N x T]` when `Count > 1`; default (external) linkage | `LlvmEmitter.cs:69-72` | Run: `MINI.BAS` (`@g.tCount = global i16 zeroinitializer`) |
| Function | `define`/`declare`, return type, `@name`, typed parameters; unnamed parameters get `%<slot>` | `LlvmEmitter.cs:143-148`, `LlvmEmitter.cs:191-195` | Run: `ARITH.BAS` (`declare void @rt_print_single(x86_fp80 %0)`) |
| Variadic function | `, ...` or `...` after the parameters | `LlvmEmitter.cs:149-150` | Run: `DIFF02.BAS` (`@rt_str_concat_n`) |
| `"reciprocal-estimates"` function attribute | `divf`, `divd`, `sqrtf`, `sqrtd`, comma-separated, for an `fdiv` with `arcp` and `ninf`, and the square-root forms where `1/sqrt` also allows `contract` and `afn` | `LlvmEmitter.cs:155-156`, `LlvmEmitter.cs:296-333` | Code; not in the corpus |
| Basic block | `<label>:`, the label made unique and quoted where LLVM cannot read it bare | `LlvmEmitter.cs:158-159`, `LlvmEmitter.cs:184-189` | Run: `NARROW.BAS` (`%"division by zero.ok7"`) |
| Value names | every block, parameter and non-void instruction named before emission: its own `Name`, a repeated one with the first free `.1`, `.2`, ... suffix, quoted unless it matches `[-a-zA-Z$._][-a-zA-Z$._0-9]*`, else `%<slot>` | `LlvmEmitter.cs:174-217` | Run: `AFFINE.BAS` (`%j.1 = phi i16`); `NARROW.BAS` |
| `IrCast` with `FPToSIRound`/`FPToUIRound` | two lines: `%rint.N = call T @llvm.rint.fB(T x)`, the name made unique, then `fptosi`/`fptoui T %rint.N to iM`; no `declare` for the intrinsic | `LlvmEmitter.cs:236-242` | Run: `DATAREAD.BAS` (`%rint.60 = call double @llvm.rint.f64`), `DIFF05.BAS` (`fptoui x86_fp80 %rint.3 to i8`) |
| `IrFNeg` | `fneg` with fast-math flags, then type and operand; the IR allows IEEE 32, 64 and 80 bits (`IrFNeg.cs:9-13`) | `LlvmEmitter.cs:245` | Run: `DIFF121.BAS` (`fneg float %43`), `DIFF14.BAS`, `DIFF32.BAS`, `EXTABS.BAS` |
| `IrBinary` on floats | `fadd`/`fsub`/`fmul`/`fdiv` with fast-math flags, then type and operands | `LlvmEmitter.cs:246` | Run: `DIFF110.BAS` (`fmul reassoc nnan ninf nsz double`) |
| `IrBinary` on integers | `add sub mul sdiv udiv srem urem and or xor shl lshr ashr`, type, operands; no `nsw`/`nuw`/`exact` | `LlvmEmitter.cs:247`, `LlvmEmitter.cs:426-433` | Run: every module with arithmetic |
| `IrCmp` on floats | `fcmp` with fast-math flags and `oeq one olt ole ogt oge` | `LlvmEmitter.cs:248`, `LlvmEmitter.cs:439-440` | Run: `DIFF35.BAS` (`fcmp nnan ninf nsz ole`) |
| `IrCmp` on integers | `icmp eq ne slt sle sgt sge ult ule ugt uge` | `LlvmEmitter.cs:249`, `LlvmEmitter.cs:436-438` | Run: `NARROW.BAS` (`icmp sle i16`) |
| `IrCast` | `trunc zext sext fptosi fptoui sitofp uitofp fptrunc fpext inttoptr ptrtoint bitcast`, `<op> T x to U` | `LlvmEmitter.cs:250`, `LlvmEmitter.cs:444-450` | Run: `DIFF56.BAS` (`ptrtoint ptr %g to i16`) |
| `IrAlloca` | `alloca T`, or `alloca T, i32 N` when `Count > 1`; no `align` | `LlvmEmitter.cs:251` | Run: `ARRAY.BAS` (`alloca i16, i32 12`) |
| `IrLoad` | `load T, ptr p, align A`, `A` 1 unless the alignment analysis proves more (table 4) | `LlvmEmitter.cs:254`, `LlvmEmitter.cs:135-136` | Run: all 4759 loads and stores of the 595 modules end in `align 1` |
| `IrStore` | `store T v, ptr p, align A`, as `IrLoad` | `LlvmEmitter.cs:255` | Run: as `IrLoad` |
| `IrGep` | `getelementptr E, ptr base, iN offset`, `E` the element type or `i8` when it has none | `LlvmEmitter.cs:256` | Run: `ARRAY.BAS` (`getelementptr i8, ptr %grid, i32 6` and `getelementptr ptr, ptr %names, i32 1`) |
| `IrPhi` | `phi T [ v, %label ], ...` | `LlvmEmitter.cs:257`, `LlvmEmitter.cs:335-336` | Run: `DIFF03.BAS` |
| `IrSelect` | `select i1 c, T a, T b` | `LlvmEmitter.cs:258` | Run: `DIFF08.BAS` |
| `IrCall` | `call` with fast-math flags, the result type, or the whole function type for a variadic callee, then typed arguments | `LlvmEmitter.cs:261`, `LlvmEmitter.cs:338-351` | Run: `DIFF02.BAS` (`call ptr (i32, ...) @rt_str_concat_n`) |
| `IrRet` | `ret T v` or `ret void` | `LlvmEmitter.cs:262` | Run: every module |
| `IrBr` | `br label %L` | `LlvmEmitter.cs:263`, `LlvmEmitter.cs:223-227` | Run: every module with a loop |
| `IrCondBr` | `br i1 c, label %T, label %F` | `LlvmEmitter.cs:264` | Run: `NARROW.BAS` |
| `IrSwitch` | `switch iN c, label %D [ iN v, label %L ... ]` | `LlvmEmitter.cs:265`, `LlvmEmitter.cs:353-356` | Run: `DIFF19.BAS` |
| `IrIndirectBr` | `indirectbr ptr a, [ label %L, ... ]` | `LlvmEmitter.cs:266` | Run: `DIFF11.BAS` (`indirectbr ptr %8, [ label %lbl.SubOne, ... ]`), accepted by `llvm-as` and `opt` |
| `IrUnreachable` | `unreachable` | `LlvmEmitter.cs:267` | Run: `DATAREAD.BAS` |
| Any other instruction (`IrInlineAsm`, `IrFarPtr`) | declined, see table 2 | `LlvmEmitter.cs:268` | Run: `DIFF114.BAS` (far pointer) |
| `Ref`: `IrConstantWideInt` | the decimal value of its bit pattern (128, 256 or 512 bits, `IrConstant.cs:25-31`) | `LlvmEmitter.cs:359` | Code; not in the corpus |
| `Ref`: `IrConstantInt` | the decimal value | `LlvmEmitter.cs:360` | Run: every module |
| `Ref`: `IrConstantFloat` of x87 80-bit type | `0xK` and 20 hex digits | `LlvmEmitter.cs:361` | Run: `ARITH.BAS` (`x86_fp80 0xK4000C000000000000000`) |
| `Ref`: `IrConstantFloat` of 32 or 64 bits | `0x` and the 16 hex digits of the binary64 pattern; a binary32 constant is rounded to binary32 when it is built (`IrConstant.cs:59`), so the pattern is exact | `LlvmEmitter.cs:362`, `LlvmEmitter.cs:421-422` | Run: `DIFF35.BAS` (`fcmp ... float %n, 0x3FF0000000000000`) |
| `Ref`: `IrNullPtr` | `null` | `LlvmEmitter.cs:363` | Run: `DIFF12.BAS` (`store ptr null, ptr %t, align 1`) |
| `Ref`: `IrUndef` | `undef` | `LlvmEmitter.cs:364` | Code; not in the corpus |
| `Ref`: `IrBlockAddress` | `blockaddress(@function, %label)` | `LlvmEmitter.cs:367-369` | Run: `DIFF105.BAS` (`rt_resume_mark`), `DIFF121.BAS` (`rt_onerr_arm`) |
| `Ref`: `IrFarEntry` | declined, see table 2 | `LlvmEmitter.cs:374-376` | Run: `GOTODW.BAS` of the characterization |
| `Ref`: `IrGlobalValue` | `@name` | `LlvmEmitter.cs:377` | Run: every module |
| `Ref`: any other value | the name `AssignNames` gave it, else a `BackendInvariantException` | `LlvmEmitter.cs:383-385` | Code |
| Mnemonic fallbacks | the enum member's name in lower case; unreachable for `IrBinaryOp` and `IrCmpPred`, whose members all have a case | `LlvmEmitter.cs:432`, `LlvmEmitter.cs:441`, `LlvmEmitter.cs:449` | Code |
| Byte escapes | printable ASCII except `"` and `\` verbatim, everything else `\XX` in upper-case hex; used for string constants and quoted names alike | `LlvmEmitter.cs:410-418` | Run: `DATAREAD.BAS` (`c"\02\0042..."`) |

## 2. Declined constructs

A decline is an `EmitDeclinedException`; `TryEmit` turns it into a `null` module and the message
(`LlvmEmitter.cs:37-45`), and `pbc` prints `pbc: --emit-llvm: <message> - outside what this back end
renders (see docs/BACKENDS.md)` and exits 1 (`Driver.cs:596-603`).

| Construct | Message | Source | Evidence |
| --- | --- | --- | --- |
| An instruction without a case | `LLVM emission: ` and the description of `EmitDeclinedException.For` | `LlvmEmitter.cs:268`, `EmitDeclinedException.cs:30-39` | Run: see the next two rows |
| `IrInlineAsm` (a `!` statement the lifter left as assembly) | `an inline assembly block (a `!` statement), which is x86-16 machine code by definition` | `EmitDeclinedException.cs:34` | Run: the `inline-asm` case of `EmitterNeverThrowsTests.cs:321` |
| `IrFarPtr` (segmented PEEK/POKE, `DIM ... AT`) | `a far (segment:offset) pointer - ... - which has no portable pointer form` | `EmitDeclinedException.cs:35-36` | Run: `DIFF114.BAS`, `DIFF125.BAS`, `DIFF126.BAS`, `DIFF17.BAS`, `idioms/MEMORY.BAS` |
| Any other instruction type | `the IR instruction <Type>, which this back end has no case for` | `EmitDeclinedException.cs:38` | Code |
| `IrIndirectBr` description | `a computed branch (GOTO DWORD / GOSUB DWORD, through a CODEPTR32 address)` is never produced by this emitter, which has a case for `IrIndirectBr` | `EmitDeclinedException.cs:37`, `LlvmEmitter.cs:266` | Code |
| Far entry thunk (`IrFarEntry`) | `LLVM emission: the far entry thunk of '<target>' - a real-mode adapter between a far call and a near return, which has no body to emit here` | `LlvmEmitter.cs:374-376` | Run: `GOTODW.BAS` (`GOTO DWORD` to `CODEPTR32(S6)`), exit 1, empty standard output |
| Microsoft Binary Format value | `LLVM emission: a value in Microsoft Binary Format (<type>), which has no LLVM type - it has to be converted to IEEE with MbfToFP before emission` | `LlvmEmitter.cs:400-402` | Code; not in the corpus |
| Integer or extended global with an invalid initializer | `LLVM emission: invalid typed initializer for '<name>'`, `LLVM emission: invalid extended initializer for '<name>'` | `LlvmEmitter.cs:99-100`, `LlvmEmitter.cs:86-87` | Code; not in the corpus |
| Not a decline: floating initializer of the wrong shape | `BackendInvariantException` (a compiler bug, not a refusal) | `LlvmEmitter.cs:114-116` | Code |
| Not a decline: branch target or block address of a block without a function | `BackendInvariantException` | `LlvmEmitter.cs:223-227`, `LlvmEmitter.cs:367-369` | Run: `Emit_GivenABranchToABlockOfNoFunction_ThenRaisesABackendInvariant` (`LlvmEmitterTests.cs:303`) |
| Not a decline: operand named by no one | `BackendInvariantException` | `LlvmEmitter.cs:383-385` | Code |

The `GOTO DWORD` program of `EmitLlvmTests.cs:51-57` is declined by the emitter's `IrFarEntry` case;
its comment (`EmitLlvmTests.cs:43-48`) explains it by the lowering's indirect branch, which the run
does not show: the run prints the far-entry message.

## 3. Type and ABI coverage

| Type or property | Emitted | Source | Evidence |
| --- | --- | --- | --- |
| `IrTypeKind.Void` | `void` | `LlvmEmitter.cs:398` | Run: every module |
| `IrTypeKind.Int` | `i<bits>` whatever the signedness; the IR has `i1` to `i512` (`IrType.cs:67-83`) | `LlvmEmitter.cs:399` | Run: `i1`, `i8`, `i16`, `i32` in the corpus; `i128` to `i512` in `LlvmAs_GivenPackedAndWideIntegerOperations_ThenAcceptsTheModule` (`LlvmEmitterTests.cs:99`) |
| `IrTypeKind.Float`, IEEE 32 | `float` | `LlvmEmitter.cs:403` | Run: `DIFF120.BAS` |
| `IrTypeKind.Float`, IEEE 64 | `double` | `LlvmEmitter.cs:403` | Run: `DIFF120.BAS` |
| `IrTypeKind.Float`, x87 80 | `x86_fp80` | `LlvmEmitter.cs:403` | Run: `ARITH.BAS` |
| `IrTypeKind.Float`, other widths | `fp<bits>`, which is no LLVM type (finding F9) | `LlvmEmitter.cs:403` | Run: `llvm-as` rejects `define fp16 @f()` with "expected type"; not in the corpus |
| `IrTypeKind.Float`, MBF | declined (table 2) | `LlvmEmitter.cs:400-402` | Code |
| `IrTypeKind.Vector` | `<N x T>` of its lane type; the IR allows integer lanes of 8 to 64 bits and IEEE lanes of 32 and 64 bits, 64 to 512 bits in all (`IrType.cs:144-152`) | `LlvmEmitter.cs:404` | Run: `LlvmAs_GivenPackedAndWideIntegerOperations_ThenAcceptsTheModule` (`LlvmEmitterTests.cs:99`); not in the corpus |
| `IrTypeKind.Ptr` | `ptr`; the address space is dropped, although `IrType.ToString` prints `ptr addrspace(N)` (`IrType.cs:203`) | `LlvmEmitter.cs:405` | Run: no `addrspace` in any module |
| Any other kind | `void`; unreachable, `IrTypeKind` has five members (`IrType.cs:8-19`) | `LlvmEmitter.cs:406` | Code |
| Intrinsic suffix | `f<bits>` (`llvm.rint.f80`) | `LlvmEmitter.cs:395` | Run: `MINI.BAS` |
| Not emitted: `target datalayout` | never written | `LlvmEmitter.cs:54-58` | Run: no module has one |
| Not emitted: calling conventions | no `ccc`/`fastcc`/... on any `define`, `declare` or `call` | `LlvmEmitter.cs:143`, `LlvmEmitter.cs:261` | Run: none in any module |
| Not emitted: parameter and function attributes | no `nounwind`, `noundef`, `nonnull`, `#N` groups; the only attribute is `"reciprocal-estimates"` | `LlvmEmitter.cs:143-156` | Run: no `#` attribute group in any module |
| Not emitted: visibility and preemption | no `dso_local`, `hidden`, `protected` | `LlvmEmitter.cs:61`, `LlvmEmitter.cs:70`, `LlvmEmitter.cs:143` | Run: none in any module |
| Not emitted: linkage other than `private constant` and default | functions and typed globals take LLVM's default `external` | `LlvmEmitter.cs:61`, `LlvmEmitter.cs:70`, `LlvmEmitter.cs:143` | Run: `MINI.BAS` |
| Alignment | loads and stores `align 1` unless the alignment analysis raises it; allocas and globals none | `LlvmEmitter.cs:135-140`, `LlvmEmitter.cs:251-255` | Run: 4759 of 4759 accesses `align 1` |

## 4. Semantics notes

| Rule | What the code does | Source | Evidence |
| --- | --- | --- | --- |
| Access alignment | byte alignment by default, because packed UDT members may start at any byte; on a triple with linear pointer addresses (`x86_64`, `i386` to `i686`) an `IrAlignmentAnalysis` of the function may raise it where a dominating guard proves the exact pointer aligned, capped at 2^29 | `LlvmEmitter.cs:132-140`, `LlvmEmitter.cs:252-255` | Run: no guard of the kind in the corpus; 4759 of 4759 accesses `align 1`, 152 of them in `MINI.BAS` and 27 in `ARRAY.BAS` |
| Unique names | labels are named first, from the blocks alone, so a block address into another function spells the label that function defines; values and labels share one set of names per function | `LlvmEmitter.cs:167-189`, `LlvmEmitter.cs:219-227` | Run: `AFFINE.BAS`; `Emit_GivenABlockAddressIntoAnotherFunction_ThenTheLabelIsTheOneThatFunctionDefines` (`LlvmEmitterTests.cs:287`) |
| Quoted names | a name LLVM cannot read bare, or one starting with a digit, is quoted with `"`, `\` and non-printable bytes escaped | `LlvmEmitter.cs:207-217` | Run: `NARROW.BAS`, `DIFF32.BAS` |
| Rounding conversion | `FPToSIRound`/`FPToUIRound` call `llvm.rint` (round by the current mode, ties to even) before `fptosi`/`fptoui`, which truncate | `LlvmEmitter.cs:230-242` | Run: `MINI.BAS`, `DIFF05.BAS` (`fptoui x86_fp80 %rint.3 to i8`) |
| Undeclared intrinsic | `llvm.rint.*` is called without a `declare`; LLVM 23.1.3 accepts it. The other intrinsics (`llvm.sqrt`, `llvm.pow`, `llvm.memcpy`, ...) are IR functions of the module and are declared | `LlvmEmitter.cs:240` | Run: 87 modules call `llvm.rint` and none declares it; 42 modules declare the other intrinsics |
| Fast-math flags | all seven flags set is spelled `fast`, else `reassoc nnan ninf nsz arcp contract afn` in that order | `LlvmEmitter.cs:273-289` | Run: `reassoc nnan ninf nsz` (`DIFF110.BAS`) and `nnan ninf nsz` (`DIFF35.BAS`) accepted; `fast` not in the corpus |
| Fast-math on calls and negations | `call` and `fneg` carry the flags of the instruction | `LlvmEmitter.cs:245`, `LlvmEmitter.cs:261` | Code |
| `"reciprocal-estimates"` | asked for per function only where an `fdiv` already allows `arcp` and `ninf`, and `sqrtf`/`sqrtd` where it divides 1 by an `llvm.sqrt` call that allows `contract`, `afn` and `ninf`; the flags stay the legality gate | `LlvmEmitter.cs:291-333` | Code; not in the corpus |
| Variadic call typing | a call to a variadic callee spells the callee's function type | `LlvmEmitter.cs:259-261`, `LlvmEmitter.cs:341-351` | Run: `DIFF02.BAS` |
| `blockaddress` | the address of an `ON ERROR` handler; its function is never optimized, so the block stays intact | `LlvmEmitter.cs:365-369` | Run: 19 accepted modules |
| `indirectbr` | the targets are all labels of the same function | `LlvmEmitter.cs:266` | Run: `DIFF11.BAS`, accepted |
| `undef` | rendered for `IrUndef`; an unnamed operand is never rendered as `undef`, it raises a `BackendInvariantException` | `LlvmEmitter.cs:364`, `LlvmEmitter.cs:378-385` | Code |
| Float constants | binary32/64 as the 64-bit pattern of the value, x87 as `0xK`; bit-exact | `LlvmEmitter.cs:361-362`, `LlvmEmitter.cs:420-422` | Run: `ARITH.BAS` |
| Signedness | on the instruction (`sdiv`/`udiv`, `slt`/`ult`, `sext`/`zext`, `fptosi`/`fptoui`), never on the type | `LlvmEmitter.cs:388-399` | Run: every module |
| Module name | `; ModuleID` is the source path exactly as given to `pbc` | `LlvmEmitter.cs:54` | Run: the modules of the run name the bare file name they were given |

## 5. Test inventory

Run at the pin with LLVM 23.1.3 on the path: `dotnet test PowerBasic.Compiler.Tests -c Release --filter
"FullyQualifiedName~LlvmEmitterTests|FullyQualifiedName~EmitLlvmTests|FullyQualifiedName~EmitterNeverThrowsTests"`,
37 test cases of 30 methods, 37 passed. The tool tests call `Assert.Ignore` when the tool cannot be
started (`LlvmEmitterTests.cs:380-389`); here every tool was present and every test ran.

| Test | Asserts | LLVM tool | Result | Source |
| --- | --- | --- | --- | --- |
| `Emit_AddFunction_UsesLlvmSpelling` | the exact text of a two-argument `add` function | none | passed | `LlvmEmitterTests.cs:28` |
| `Emit_FloatTypes_UseLlvmNames` | `float`, `double` and `fpext` spelling | none | passed | `LlvmEmitterTests.cs:46` |
| `Emit_Gep_UsesGetElementPtrI8Form` | `getelementptr i8, ptr %p, i32 4` | none | passed | `LlvmEmitterTests.cs:58` |
| `Emit_LoadAndStoreWithoutAlignmentFacts_UseConservativeByteAlignment` | `align 1` on a load and a store | none | passed | `LlvmEmitterTests.cs:68` |
| `LlvmAs_AcceptsTheEmittedModule` | `llvm-as` exits 0 for a lowered and optimized loop | `llvm-as` | passed | `LlvmEmitterTests.cs:84` |
| `LlvmAs_GivenPackedAndWideIntegerOperations_ThenAcceptsTheModule` | vectors and `i128` to `i512` arithmetic assemble, four widths | `llvm-as` | passed | `LlvmEmitterTests.cs:99` |
| `Llc_LowersTheEmittedModuleToNativeX8664` | `llc -filetype=asm` exits 0 | `llc` | passed | `LlvmEmitterTests.cs:119` |
| `Emit_GivenTwoValuesWithOneName_ThenEachGetsItsOwnLocalName` | a repeated name takes `.1` | none | passed | `LlvmEmitterTests.cs:150` |
| `Emit_GivenTheSuffixedNameIsTakenToo_ThenTheNextFreeSuffixIsUsed` | the next free suffix | none | passed | `LlvmEmitterTests.cs:161` |
| `Emit_GivenAValueNamedLikeABlock_ThenTheLabelKeepsItsNameAndTheValueMoves` | labels are named first | none | passed | `LlvmEmitterTests.cs:180` |
| `Emit_GivenTwoBlocksWithOneLabel_ThenEachBlockGetsItsOwnLabel` | unique labels | none | passed | `LlvmEmitterTests.cs:200` |
| `Emit_GivenALabelWithASpace_ThenItIsQuotedWhereDefinedAndWhereUsed` | quoted label at definition and use | none | passed | `LlvmEmitterTests.cs:236` |
| `Emit_ValueName_IsSpelledTheWayLlvmReadsIt` | a space, a leading digit, `"` and `\` quoted; every bare character left bare (four cases) | none | passed | `LlvmEmitterTests.cs:250` |
| `Emit_GivenAnEmptyName_ThenTheValueIsNumberedLikeAnUnnamedOne` | an empty name takes a slot number | none | passed | `LlvmEmitterTests.cs:265` |
| `Emit_GivenABlockAddressOfASpacedLabel_ThenTheAddressNamesTheQuotedLabel` | `blockaddress` of a quoted label | none | passed | `LlvmEmitterTests.cs:276` |
| `Emit_GivenABlockAddressIntoAnotherFunction_ThenTheLabelIsTheOneThatFunctionDefines` | the label of the other function | none | passed | `LlvmEmitterTests.cs:287` |
| `Emit_GivenABranchToABlockOfNoFunction_ThenRaisesABackendInvariant` | `BackendInvariantException` | none | passed | `LlvmEmitterTests.cs:303` |
| `LlvmAs_AcceptsRepeatedNamesAndSpacedLabels` | `llvm-as` reads the fixed naming | `llvm-as` | passed | `LlvmEmitterTests.cs:311` |
| `LlvmAs_AcceptsTheCorpusProgramOnceEmitted` | `DIFF36.BAS` and `NARROW.BAS`, the programs of F1 and F2, assemble | `llvm-as` | passed | `LlvmEmitterTests.cs:329` |
| `LlvmAs_AcceptsEveryCorpusModuleTheEmitterRenders` | every rendered corpus module assembles, more than 50 render (`Slow`) | `llvm-as` | passed | `LlvmEmitterTests.cs:344` |
| `EmitLlvm_ForASupportedProgram_PrintsOptimizedLlvmModule` | exit 0, `define void @main()`, `target triple`, a `phi i16`, `sq` inlined away | none | passed | `EmitLlvmTests.cs:23` |
| `EmitLlvm_ForAnUnsupportedProgram_FailsWithADiagnostic` | `GOTO DWORD` program: exit 1, stderr names `--emit-llvm` | none | passed | `EmitLlvmTests.cs:51` |
| `EmitC_GivenNonBinary64MbfLiteral_ThenDeclinesWithoutThrowing` | the C emitter declines an MBF literal | none | passed | `EmitterNeverThrowsTests.cs:41` |
| `Corpus_WhenEmittedAsCAndLlvm_ThenNothingThrows` | no `tests/*.BAS` makes either emitter throw | none | passed | `EmitterNeverThrowsTests.cs:90` |
| `Corpus_WhenEmittedAsCAndLlvm_ThenTheEmittersRenderedRealPrograms` | more than 50 corpus programs render per emitter | none | passed | `EmitterNeverThrowsTests.cs:115` |
| `GeneratedVariations_WhenEmittedAsCAndLlvm_ThenNothingThrows` | generated bodies in pb36, pb35, qb45 never throw | none | passed | `EmitterNeverThrowsTests.cs:231` |
| `GeneratedVariations_WhenEmitted_ThenEveryBodyBindsAndMostReachTheEmitters` | every generated body binds, more than half render | none | passed | `EmitterNeverThrowsTests.cs:264` |
| `EmitC_GivenDynamicPrintUsing_ThenOptimizationDeterminesWhetherItRenders` | the C emitter and `PRINT USING`, two cases | none | passed | `EmitterNeverThrowsTests.cs:335` |
| `FormerlyRaisingShapes_WhenEmitted_ThenTheyDeclineNamingTheConstruct` | far pointer and inline assembly decline by name under `--emit-llvm` | none | passed | `EmitterNeverThrowsTests.cs:359` |

Every rendered corpus module now goes through `llvm-as` (`LlvmEmitterTests.cs:344`), which is what
the earlier audit missed. No test runs `opt -passes=verify`, `llc` on the corpus, a `.bc` round trip
or a module's execution.

## 6. Findings

Gaps against PRD §26.3 and defects the run showed. Upstream defects are for `Hawkynt/PB-Compiler`;
the Polypiler issue named is the one whose copy or specification must not inherit them. A finding
PB-Compiler has fixed keeps its number and says so.

| # | Finding | Source | Evidence | Closed by |
| --- | --- | --- | --- | --- |
| F1 | Fixed upstream. Value names were not made unique within a function, so two `FOR i%` loops both wrote `%i` and the module did not assemble; a repeated name now takes the first free `.1`, `.2`, ... suffix | `LlvmEmitter.cs:174-205` | Run: 0 of 595 modules rejected; `AFFINE.BAS` (`%j.1`); `DIFF36.BAS` of the characterization assembles | upstream (fixed); [#852](https://github.com/Hawkynt/Polypiler/issues/852) carries the rule over |
| F2 | Fixed upstream. Block labels were written verbatim, so a label with a space (`division by zero.ok7`) broke the module; such a label is now quoted where it is defined and where it is used | `LlvmEmitter.cs:207-217` | Run: `NARROW.BAS` of the characterization (`%"division by zero.ok7"`) assembles | upstream (fixed); [#852](https://github.com/Hawkynt/Polypiler/issues/852) carries the rule over |
| F3 | No `target datalayout`; PRD §26.3 requires one, and the doc comment says a datalayout header is written | `LlvmEmitter.cs:47-58` | Run: no module has one | [#69](https://github.com/Hawkynt/Polypiler/issues/69), [#852](https://github.com/Hawkynt/Polypiler/issues/852) |
| F4 | The target triple is fixed to `x86_64-unknown-linux-gnu` by the driver; the CLI has no option to choose one | `Driver.cs:598` | Run: every module; `pbc --help` lists no triple option (`Driver.cs:1056-1110`) | [#69](https://github.com/Hawkynt/Polypiler/issues/69), [#852](https://github.com/Hawkynt/Polypiler/issues/852) |
| F5 | No calling convention, visibility (`dso_local`), parameter or function attributes; PRD §26.3 requires calling convention, symbol visibility and ABI attributes | `LlvmEmitter.cs:143-156`, `LlvmEmitter.cs:261` | Run: none in any module | [#69](https://github.com/Hawkynt/Polypiler/issues/69) |
| F6 | The pointer address space is dropped (`ptr` for every space); PRD §26.3 requires it | `LlvmEmitter.cs:405` | Code: `IrType.cs:203` prints `addrspace(N)`, the emitter does not | [#69](https://github.com/Hawkynt/Polypiler/issues/69) |
| F7 | MBF values are declined, not legalized; PRD §26.3 asks for explicit legalization or a capability diagnostic | `LlvmEmitter.cs:400-402` | Code | [#69](https://github.com/Hawkynt/Polypiler/issues/69) |
| F8 | A typed global that is not zero-initialized and carries no initializer values is written `@g = global T` with no initializer, which is no valid LLVM | `LlvmEmitter.cs:69-72` | Run: `llvm-as` rejects `@x = global i16` ("expected value token"); not in the corpus | [#852](https://github.com/Hawkynt/Polypiler/issues/852) |
| F9 | A float width other than 32, 64 or 80 is spelled `fp<bits>`, which is no LLVM type | `LlvmEmitter.cs:403` | Run: `llvm-as` rejects `fp16` ("expected type"); not in the corpus | [#852](https://github.com/Hawkynt/Polypiler/issues/852) |
| F10 | `llvm.rint` is called without a `declare`; accepted by LLVM 23.1.3, so the module depends on the reader declaring intrinsics implicitly | `LlvmEmitter.cs:240` | Run: 87 modules call it, none declares it, all pass `llvm-as` 23.1.3 | [#69](https://github.com/Hawkynt/Polypiler/issues/69) (version policy) |
| F11 | `pbc --version` prints the build's informational version: `pbc 0.1.0` for a build from a source tree, the commit only when the build passes `-p:SourceRevisionId` or comes from a git checkout, so the `pb-compiler` probe of `tooling/toolchains.lock` still needs the wrapper of `tooling/ci/basic/install.sh` | `Driver.cs:164-166`, `Driver.cs:1045-1054` | Run: `pbc --version` of a build from `git archive` of the pin | [#47](https://github.com/Hawkynt/Polypiler/issues/47) follow-up |
| F12 | The emitter tests run `llvm-as` on every rendered corpus module, but `llc` on one small program only, and nothing runs `opt`, native execution or a `.bc` round trip; PRD §26.3 asks for all of them on every emitted module | `LlvmEmitterTests.cs:118-127`, `LlvmEmitterTests.cs:344-366` | Run: table 5 | [#851](https://github.com/Hawkynt/Polypiler/issues/851), [#859](https://github.com/Hawkynt/Polypiler/issues/859) |
| F13 | The comment of the `GOTO DWORD` test explains the decline by the lowering's indirect branch; the emitter declines it, on the far entry thunk | `EmitLlvmTests.cs:43-48`, `LlvmEmitter.cs:374-376` | Run: `GOTODW.BAS` | upstream (documentation) |
