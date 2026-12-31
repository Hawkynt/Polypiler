---
name: .NET MSIL
table: formats
order: 240
dialect: ECMA-335 assemblies (`--profile msil/net10\|msil/net8`, `--output-type library\|exe`)
reads: partial
writes: partial
sources: msil
targets: msil
---

# .NET MSIL

Verified MSIL subset (#833).
The frontend reads PE32 and PE32+ IL-only assemblies directly through `PEReader`/`MetadataReader`,
decodes CIL method bodies,
builds a typed control-flow graph and lifts numeric scalars (`i8`–`u64`,
`f32`,
`f64`,
`bool`),
checked/unchecked arithmetic,
conversions,
branches,
switches,
loops,
one-dimensional arrays,
static fields,
intra-assembly static calls and recognized `Math`/`MathF`/`BitOperations`/`BitConverter` intrinsics with optional `--export` filtering (`PLY3000`–`PLY3008`).
The backend emits verifiable PE/CLI `.dll` class libraries and runnable console executables (`.dll` + `.runtimeconfig.json` via `--output-type exe`) directly with `System.Reflection.Metadata.Ecma335` for `msil/net10` and `msil/net8`,
including structs,
classes,
interfaces,
inheritance and virtual/override dispatch,
overloading,
generics (`IrGenericCompare`),
all six enum intrinsics (`HasFlag`/`ToString`/`IsDefined`/`Parse`/`GetNames`/`GetValues`),
closures/lambdas,
BCL `List<T>`/`Dictionary<K,V>`/`HashSet<T>`,
restartable iterators,
`Task<T>` async/await,
spans/bounded pointers/BMI2 bit permutations,
standard `Math`/`MathF`/`String`/`BitOperations`/`BinaryPrimitives` intrinsics,
custom exceptions/`using` scopes,
`Console.WriteLine` standard output,
invariant numeric formatting,
and ECMA-335 P/Invoke (`MethodImport`/`ModuleReference` and sequential/explicit struct layouts),
lowering unsupported intrinsics through the IR helper library and refusing unsupported constructs with `PLY3050`–`PLY3052`.
An [optional](../reference/optional-values.md) reference of any kind is the reference itself,
`null` for none (#1756).
An access through a [volatile view](../reference/views.md) is `ldelema` and `volatile. ldind`/`stind` (#2050).
The CLR oracle (#867) is what MSIL is compared with:
a harness built in the sandbox by the pinned `dotnet-sdk` calls one static method of an assembly per input image - scalars,
arrays as `seq<T>` (observed after the call when `inout`),
`Span<T>` and `ReadOnlySpan<T>` - and records the output image or the escaping exception as its trap class;
instance and generic methods,
strings and user types are refused (`PLY3092`),
a failed build or run is `PLY3090`,
and every finding of the pinned `ilverify` is `PLY3091`.
