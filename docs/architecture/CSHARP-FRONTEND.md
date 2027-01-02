# The C# frontend

**Status:** implemented for the prototype subset, with the value, object and control-flow
families described below. This is an implementation guide, not a claim that arbitrary C# projects
can be imported. Related: [C# backend](CSHARP-BACKEND.md) ·
[JavaScript frontend](JAVASCRIPT-FRONTEND.md) · [pipeline](PIPELINE.md).

`Polypiler.Core.Frontends.CSharp` uses Roslyn to bind C# source and lowers the supported constructs
into the typed, structured IR. For example, save this as `Example.cs`:

```csharp
public static class Example {
  public static uint Twice(uint x) => unchecked(x * 2u);
}
```

```sh
polypiler translate Example.cs --from csharp --to javascript --output generated
```

The default JavaScript target writes `generated/Example.mjs`; `Twice(21)` returns `42`.
The output also includes `polypiler.manifest.json`. A successful translation records generation;
it does not by itself prove that a runtime compiled or executed the output.

## Pipeline and project

```mermaid
flowchart LR
  Source["C# source files"] --> Roslyn["Roslyn parsing and compilation"]
  Roslyn --> Bind["SemanticModel / BoundModel"]
  Bind --> Declare["Host class, types, constants,<br/>globals and foreign declarations"]
  Declare --> Lower["Lowering and generic instantiation"]
  Lower --> IR["IrModule"]
  IR --> Verify["CLI: verifier, optimization,<br/>target legalization"]
```

| Source | Responsibility |
| --- | --- |
| [CSharpFrontend.cs](../../Polypiler.Core.Frontends.CSharp/CSharpFrontend.cs) | `Import`, Roslyn references, compiler diagnostics and the source list |
| [Lowering.cs](../../Polypiler.Core.Frontends.CSharp/Lowering.cs) | The module, declarations, method bodies, expressions and type mapping |
| [Globals/PartOrder.cs](../../Polypiler.Core.Frontends.CSharp/Globals/PartOrder.cs) | Static initializers whose value depends on the order of the files |
| [Library/SourceFiles.cs](../../Polypiler.Core.Frontends.CSharp/Library/SourceFiles.cs) | The files of an import as a set, and the implicit usings of the SDK |
| [Lowering.StaticClasses.cs](../../Polypiler.Core.Frontends.CSharp/Lowering.StaticClasses.cs) | The static classes of the files, the host among them and the names of the others' members |
| [Lowering.NestedTypes.cs](../../Polypiler.Core.Frontends.CSharp/Objects/Lowering.NestedTypes.cs) | Types nested in a class: their names, where they stand and what they use of the classes around them |
| [Lowering.ObjectArrays.cs](../../Polypiler.Core.Frontends.CSharp/Collections/Lowering.ObjectArrays.cs) | Arrays of objects of the source, and the arrays of a derived class that are refused as one |
| [Lowering.LooseMethods.cs](../../Polypiler.Core.Frontends.CSharp/References/Lowering.LooseMethods.cs) | Methods of a class with parameters by reference that the source calls, as functions of the module |
| [Lowering.NullReceivers.cs](../../Polypiler.Core.Frontends.CSharp/References/Lowering.NullReceivers.cs) | Where such a function, called on an object that may be `null`, tests for it |
| [Lowering.ClassParts.cs](../../Polypiler.Core.Frontends.CSharp/Objects/Lowering.ClassParts.cs) | Classes declared in several `partial` parts: their members, bases and modifiers together |
| [Lowering.TypeModules.cs](../../Polypiler.Core.Frontends.CSharp/Lowering.TypeModules.cs) | Files that declare types and no static class: the name of the module and what of it is public |
| [Integer/](../../Polypiler.Core.Frontends.CSharp/Integer/) | Symbol-based mapping of integer and bit APIs |
| [Records/](../../Polypiler.Core.Frontends.CSharp/Records/), [Objects/](../../Polypiler.Core.Frontends.CSharp/Objects/) | Value records, classes and their declarations and bodies |
| [Functions/](../../Polypiler.Core.Frontends.CSharp/Functions/), [Generics/](../../Polypiler.Core.Frontends.CSharp/Generics/) | Function values, captures and generic specialization |
| [Globals/](../../Polypiler.Core.Frontends.CSharp/Globals/), [Interop/](../../Polypiler.Core.Frontends.CSharp/Interop/) | Module initialization and foreign function declarations |
| [Sequences/](../../Polypiler.Core.Frontends.CSharp/Sequences/), [String/](../../Polypiler.Core.Frontends.CSharp/String/) | Iterators, LINQ, strings and number/text conversion |
| [Globals/Lowering.Properties.cs](../../Polypiler.Core.Frontends.CSharp/Globals/Lowering.Properties.cs) | Static properties: constants, tables among them, functions and state |
| [Globals/Lowering.ShownArrays.cs](../../Polypiler.Core.Frontends.CSharp/Globals/Lowering.ShownArrays.cs), [Globals/Lowering.StructConstants.cs](../../Polypiler.Core.Frontends.CSharp/Globals/Lowering.StructConstants.cs) | Public tables a function gives, and named constants of struct types, computed at import |
| [Projects/](../../Polypiler.Core.Frontends.CSharp/Projects/) | A `.csproj` read as data: properties, conditions, globs, references; the assemblies of .NET a source is compiled with |
| [Entries/](../../Polypiler.Core.Frontends.CSharp/Entries/) | What the types and members an import is asked for need of the files, and the uses of packages |
| [Lowering.Chains.cs](../../Polypiler.Core.Frontends.CSharp/Lowering.Chains.cs) | Assignments whose value is used |
| [Jumps/](../../Polypiler.Core.Frontends.CSharp/Jumps/) | `goto`, and the `break` and `continue` that leave more than one construct of the IR |
| [Views/](../../Polypiler.Core.Frontends.CSharp/Views/), [Pointers/](../../Polypiler.Core.Frontends.CSharp/Pointers/) | Bounded views and unsafe source operations |

## Parsing, binding and the import boundary

`CSharpFrontend.Import(path, source)` imports one file; the overloads taking a list of
`CSharpSource` compile several together. Their order says nothing: they are sorted by path, ordinal,
with `\` and `/` as one character, so the module is the same byte for byte. No file, or one path
twice, is refused with `PLY1004`; a file without a declaration is ignored. A `global using` of any
file holds for all, and `CSharpImportOptions.ImplicitUsings` adds the seven the .NET 10 SDK writes
for `Microsoft.NET.Sdk`; `translate` does both, for several files or a folder
([docs/cli/translate.md](../cli/translate.md)). `CSharpProject.Read` reads a `.csproj` without MSBuild and
gives its files and `CSharpImportOptions`; `CSharpImportOptions.Entries` names types and members, and
`Entries/` blanks out every declaration they do not need before the files are compiled, so that what stays
keeps its place. `CSharpFunctions` lists the members with code and imports any of them alone in the same way,
for [`polypiler check`](../cli/check.md). An error is at the path, line and column of its own file. The files hold static classes, each in one part or several,
beside or nested in one another, and supporting types, whose classes may have several parts too, beside or inside them and one another, or types alone. Namespaces and `using` directives are resolved by Roslyn.

The host class is the one the first entry names, else the first static class that is public, with every class around it, or the first
where none is. The module is named after it and its members keep their names. A field or method of
any other static class is named after its class as well, `Tables_Crc`, with `_2`, `_3` and so on where
the source has that name, and is public in the module where it and its class are public. A static class
inside a class that holds objects is named so too and is never the host. The fields
of the other classes are initialised before the host's, in source order; an initializer that reads a
field initialised after it is refused, as is a native function outside the host.

C# leaves the order of the parts of a type open. A static initializer that needs a static field or
automatic property which a part in another file initialises - by its name, or through a method, an
object or a class it uses - has one value for one order of the files and another for the other, so
it is refused by name (`Globals/PartOrder.cs`, #4568), a `static readonly` field with a constant
value included. A `const`, a function that is only kept, and parts of one file are as before.

Files without a static class make a module of their classes, records, structs, interfaces and enums.
It is named after the first public type, or the first where none is public, followed by `Module`:
`Rc4.cs` with the class `Rc4` makes `Rc4Module`, with `_2`, `_3` and so on where the source has that
name. The name of the type alone would make the C# output rename the type, as its functions stand in
a static class of the module's name. Where the source has every type `internal`, they are public in
the module, but for private ones inside others, as nothing could be reached from outside otherwise; their members keep their visibility.
Files that declare no such type are refused, and so are files that hold nothing but types whose form
a use decides, such as a generic class: `a file of types that take their form from a use`.

Parsing uses `LanguageVersion.Latest` of the Roslyn package shipped with the frontend. The
documented source dialect is C# 14 on .NET 10; the target's `--profile` does not select the source
language version. The compilation uses the running process's core-library metadata, the collections
and the assemblies of .NET whose namespace or types a source names (`Projects/PlatformReferences.cs`,
#5031): LINQ, and those of types the import refuses, such as `BigInteger`, `Regex` or `SHA256`. Such a type is
`PLY1002` where it is used, and what does not need it is translated with `--entry`. The release keeps each of these assemblies
whole (`TrimmerRootAssembly` in `Polypiler.Cli.csproj`). It is not a project build: it does not restore a `.csproj`, load
arbitrary project references or run source generators. The missing generated implementation of a
supported `[LibraryImport]` declaration is handled explicitly by the importer; that of a `[GeneratedRegex]`
method is no error of the source either, and `Regex` is refused by name.

Roslyn resolves symbols and rejects invalid source before subset lowering. API maps use the bound
method or type, rather than accepting a user-defined method because its name resembles a BCL API.
`ImportLibrary` is a separate entry point for Polypiler's own helpers: its named intrinsic stubs
become IR operations instead of imported functions.

## Values and constructs

| Source family | Representation and detailed contract |
| --- | --- |
| `sbyte` through `ulong`, `char`, `bool` | Fixed-width IR integers, `u16'Char` for `char` (a `u16` kept apart from `ushort`, [ADR 0011](../adr/0011-logical-type-tags.md)), and `bool`; [integer operations](../reference/integer-operations.md) |
| `float`, `double` | `f32` and `f64`, with explicit conversions and binary32 rounding; [floating-point operations](../reference/floating-point-operations.md) |
| Numeric arrays and supported array operations | Typed arrays with explicit indexing, copy and fill behavior |
| `a[i]` and `new T[n]` with a `long` or `ulong` | The index or length as an `int`. Where the form of the expression shows that it fits, it is converted; any other index is held at 2147483647, which no array reaches, so that it traps with `IndexOutOfRangeException` as in .NET (a `ulong` from 2^63 with `OverflowException`), and any other length is a checked conversion. In a table of several dimensions and behind `&` they are refused |
| `x[^n]` of an array, a view, a list or a string | The element at the length less `n` (`Sequences/Lowering.FromEnd.cs`, #3143), read or written. `x` is a variable, or a field or an element reached from one; where the element is written, anything else is evaluated in front of the statement. A read from what a call returns, `F()[^1]`, and an `n` that may change `x` are refused by name |
| `Array.Copy(s, t, n)`, `Array.Clear(a, i, n)`, `Array.Fill(a, v, i, n)`, `Buffer.BlockCopy` | `ArrayCopy` from index 0, and `ViewFill` of the view of the part (`Collections/Lowering.ArrayParts.cs`, #3144). `Buffer.BlockCopy` counts bytes: it is an `ArrayCopy` between two `byte[]` or two `sbyte[]` and refused for any other pair. 64-bit lengths, copies that convert and whole rows are refused |
| `Array.Reverse(a)`, `Array.Reverse(a, i, n)`, `list.Reverse()`, `span.Reverse()` | As a statement, a loop whose two positions walk towards each other and swap (`Collections/Lowering.Reversals.cs`, #3932). The array, the list or the span is evaluated once; a part is a view of an array of numbers, and one that ends behind the array traps with `ArgumentOutOfRange`, where .NET throws `ArgumentException`. Refused: an array of arrays, `list.Reverse(i, n)`, the list a `foreach` around the call walks, and the step of a `for` |
| `MemoryStream` that only collects output | `list<u8>` wherever it is held (`Collections/Lowering.ByteBuffers.cs`, #3055, #3948). No supported member moves the position, so a write appends. `Flush`, `Dispose` and `Close` are nothing; the caveat `cs-disposed-stream` records a stream disposed while something else may hold it, a write to which throws `ObjectDisposedException` in .NET. |
| `Stream`, and a `MemoryStream` that is read, moved, made from an array or `null` | classes the module declares (`Streams/StreamClasses.cs`, #3950): one array in memory with a length and a position, with the members the source uses ([streams](../reference/streams.md#streams-of-a-c-source)). The caveat `cs-memory-stream` records it. Classes derived from `Stream`, asynchronous members, readers and writers over one and files are refused |
| `DateTime`, `TimeSpan` | structs the module declares (`Library/Time.cs`, converted from the .NET runtime, #4206), with the members the source uses ([records](../reference/records.md#times-and-durations-of-c)). The source is compiled against .NET first, then again with the file beside it; where that does not compile, it uses what the structs do not have - a clock, a time zone, a calendar, a text - and is refused as a use of `System.DateTime`. The caveat `cs-date-time` records it. The streams come into the module the same way (`Library/DeclaredSource.cs`) |
| `ArrayPool<T>.Shared.Rent(n)`, `.Return(a)` | `new T[n]` of numbers or truth values, and nothing (`Collections/Lowering.RentedArrays.cs`, #3930). The contract of the pool asks for at least `n` elements of any content, so a program that keeps to it computes the same; the caveat `cs-rented-array` records that the array of .NET may be longer and hold what was left in it. A negative `n` throws `ArgumentOutOfRangeException` in front of the statement. A `finally` with nothing left in it is left out, and so is its `try` where nothing is caught. A pool in a variable, other element types and `Return` of more than a variable or a field are refused |
| `Array.Resize(ref a, n)` | Where the length differs, a new array, an `ArrayCopy` of the elements kept and a store into the place (`Collections/Lowering.ArrayResize.cs`, #3591); the same length keeps the array. `a` is a variable, a parameter passed by reference, a field or a row, of numbers or `char`. `null` becomes a new array: the test for it is left out where the source shows that the array is there (`Collections/ArrayPresence.cs`), as its length is read before on every way to the call or every write of the variable, or of the field no other code can write, makes an array. A size that may be negative is checked. Arrays of anything else, static fields, named arguments, the step of a `for`, and a size that calls or assigns behind the field of another object are refused by name |
| `bool[]` | An array of truth values wherever an array of numbers may stand (#3194). `Array.Fill(a, v)` and `Array.Clear(a)` are a loop of stores (`Collections/Lowering.TruthArrays.cs`), as the IR fills and copies numbers only; `Array.Copy`, `CopyTo`, `Buffer.BlockCopy`, a fill or a clear of a part are refused |
| A span or a memory of an array that may be `null` | The view of `a ?? []` (`Views/Lowering.NullArrays.cs`, #4427). `Optional/Nullness.cs` follows the arrays as it follows the strings; an array that is kept in an element, a tuple or a collection makes whatever is read from one a candidate, and so does a parameter `T[]?` of a public method. A public parameter stated as `T[]` is taken to be there |
| `Span<bool>`, `ReadOnlySpan<bool>` | The `bool[]` it is the whole of (`Views/Lowering.TruthSpans.cs`, #3874): `stackalloc`, a new array, a collection expression, another such span. `Length`, `IsEmpty`, the indexer, `foreach`, `Fill`, `Clear` and `CopyTo` as statements are supported. A part of one, a span of an array something else holds, `default`, the other members and one in the signature of a function the module exports are refused |
| `IReadOnlyList<T>`, `IReadOnlyCollection<T>`, `IList<T>` | The `List<T>` they are given (`Collections/Lowering.ListInterfaces.cs`, #4049); a new array becomes a list, and `AsReadOnly()` is the list itself. The caveat `cs-list-interface` records that a caller passes a list and can change one it is given. An array something else holds, a set and a list of another element type are refused |
| `c ? new A() : new B()`, `switch` expressions of objects of several classes | A returned choice is an `if` with a return in each branch; anywhere else the first branch goes through a variable of the common type (`Objects/Lowering.ObjectChoices.cs`, #3964) |
| `a & b`, `a \| b`, `a ^ b` of truth values, `ok &= x == y` | Both operands are evaluated (`Lowering.TruthOperators.cs`, #3195). `^` is `!=`. `&` and `\|` are `&&` and `\|\|` where the right operand neither traps nor does anything, or with the operands exchanged where that holds of the left one and the right one cannot change it; otherwise the operation on 1 and 0. Operands of the type `bool?` are refused |
| `T[][]` of any depth over numbers, truth values or strings | Arrays whose elements are references to rows. An array is made with its rows, or `new T[n][]` is given all of them before one can be read: by a `for` over the rows, upwards or downwards, and stores at constant indices, on every path through the statements behind it; for a field or an auto-property in every constructor (`Collections/RowFill.cs`, #3122, #4343). The count of the loop may name fields and properties nothing writes behind the constructor, and a row may be such an array itself, `a[i] = new T[m][]`. Any other `new T[n][]`, whose missing rows .NET fills with `null`, and `Array.Fill`, `Array.Clear` and `Array.Copy` on whole rows are refused |
| `(T[])a.Clone()`, `a.Clone() as T[]`, also of a choice between two arrays | A new array with the elements: of numbers `ViewToArray` of the whole array, the copy each target has; of others that of `Enumerable.ToArray`, whose rows are shared (`Collections/Lowering.ArrayClones.cs`, #3916). The call without the cast, a cast to another type and arrays of several dimensions are refused |
| `Array.Sort(a)`, `Array.Sort(a, index, length)`, `list.Sort()` of integers; `Array.Sort` and `list.Sort` by a `Comparison<T>`, itself or in `Comparer<T>.Create(…)`, of any elements an array of the module may hold | A call of the introspective sort of .NET, whose C# source (`Library/Sorting.cs`, converted from the runtime, MIT) is compiled beside a source that sorts and lowered once per element type (`Collections/Lowering.Sorts.cs`, #3937): elements that compare as equal end where .NET 10 leaves them. A comparison that traps leaves the sort with its own trap, where .NET wraps it in an `InvalidOperationException`; the caveat `cs-sort` records that. The default order of anything but integers, named arguments, any other `IComparer<T>`, `Array.Sort(keys, items)`, a comparison that throws or names the list it sorts, and the list a `foreach` walks are refused |
| `foreach` over an array, a string or a span | A counted loop over it. Where the body, or a local function or a lambda expression, may give the variable it is read from another value, a variable of its own holds what the loop walks (#4051), and so for a field of a cursor (#4446). `foreach (ref var x in span)` and `ref readonly` make no variable: `x` is the element at the index of the pass, so a write reaches the span (#4442) |
| `f(new C { P = v })`, an object initializer inside an expression | The object is made in a temporary in front of the statement and its entries are stored one after the other (`Objects/Lowering.ObjectInitializers.cs`, #4079), by the rule of the steps in front of a statement: only where C# always makes it, and behind nothing that could trap or that it could change. A `readonly` field of `this` counts as unchanged by any call. Refused elsewhere, behind `?:`, `&&` and `\|\|` for one |
| `ref var p = ref a[i]`, `ref readonly var p = ref a[i]` | No variable: `p` is the element `a[i]` wherever it is read, written, stepped or passed by reference (`References/Lowering.ReferenceLocals.cs`, #4222). `a` is an array or a span of numbers, truth values or an enum. Both `a` and `i` are evaluated once, into a variable where something may write them while `p` is in scope. The index is checked at the declaration, by a read of its own unless the next statement reads the element first. Refused: `p = ref …`, a reference to anything but such an element, and an element of a span passed by reference (#3873) |
| `ref var r = ref MemoryMarshal.GetArrayDataReference(a)`, `Unsafe.Add(ref r, i)`, `Unsafe.Subtract(ref r, i)`, `Unsafe.ReadUnaligned<T>(ref r)`, `Unsafe.WriteUnaligned(ref r, v)` | `r` is the element `a[0]`, `Unsafe.Add(ref r, i)` the element `a[i]`, to be read, written, stepped, passed by reference or named by another `ref` variable; the unaligned accesses are `LoadLittle` and `StoreLittle` in an array of bytes (`References/Lowering.ArrayOrigins.cs`, #4281). Every access is checked as one of the array: where .NET leaves the array, which has no defined behavior, the module traps, and so does the first access to an array that is `null`. An offset is an integer, or one converted to `nint` or `nuint` where it stands. Refused: a reference into a span, whose array may go on behind its end; `Unsafe.Add(ref a[i], n)`, of which .NET checks `i` alone; a field walked this way; `Unsafe` on pointers and vectors |
| `static void Copy(ref byte d, …)` with `Unsafe.Add(ref d, i)` in it, called with `ref Unsafe.Add(ref r, n)` | the array `d` and behind it the index `d_index`, for a function no other module calls; without the index where every call gives the start of an array (`References/Lowering.WalkedParameters.cs`, #4295). A parameter handed on to such a one is one itself. Refused: a call that gives a variable, a field, `ref a[i]` or an element of a span; public functions |
| `Unsafe.WriteUnaligned(ref d, Unsafe.ReadUnaligned<Vector128<byte>>(ref s))`, `Unsafe.CopyBlock`, `Unsafe.InitBlock` and their `Unaligned` forms | `ArrayCopy` of the size of the vector or of the count, all read before any is written, and `ViewFill` (`References/Lowering.UnsafeBlocks.cs`, #4318). .NET copies a vector wider than the registers of its machine in halves, so blocks of 32 or 64 bytes that overlap may differ from it there. Refused: a vector in a variable or calculated with |
| `BitConverter.IsLittleEndian` | `true`; what it keeps from running is left out, as for `Vector128.IsHardwareAccelerated` (`Hardware/ScalarPaths.cs`, #4318) |
| `x is { Length: > 3, … }`, `x is not { … }`, `x is { }` | `x` is not `null`, where its type has it, and then the tests of the members from left to right; `x` is evaluated once (`Patterns/Lowering.PropertyPatterns.cs`, #4317). Of arrays, texts, lists, spans, objects and structs; a member takes the patterns on scalars, `null` and property patterns. Refused: another type than that of `x` in the pattern, `{ A.B: 1 }`, arms of a `switch`, dictionaries, computed properties of structs |
| `x is { } v`, `x is T v` with the type of `x` without its `null`, `x is { M: p } v` | the same test of `v`, assigned `x` where it is tested; `v` is declared at the start of the function and holds the `null` too: C# lets it be read only where the pattern matched, so a read of a nullable value is the value it holds (`Patterns/Lowering.NamedPatterns.cs`, #4524). Such a variable that is written, and one of a loop that a function in it keeps, are refused by name |
| `null` of the type string, `o?.Name`, a string field nothing gives a text at first | `IrNull` of `str`, stored in every constructor that leaves the field alone. `Optional/Nullness.cs` follows the strings of all files once, before a body is lowered: joined where a `null` may arrive, a string is `s ?? ""`; where none can, nothing is added; where a `null` would go to a place that takes none, a list or `StartsWith`, the module is refused ([details](../reference/optional-values.md#c-strings-that-may-be-null), #4346) |
| `scoped` before a parameter | Nothing: only the C# compiler reads it (#3915) |
| `"RIFF"u8` as a value, `"…"u8.ToArray()` | One constant table of the module per text (`Utf8_RIFF`, #3128), viewed where it is used; the copy is a new array, and as the value of a `static readonly` field a table by the rules for a list of constants |
| `Convert.FromHexString(s)`, `Convert.FromBase64String(s)` | Of a constant text the bytes, as a list of constants: a `static readonly` field of one is a constant table (`String/Lowering.TextDecoders.cs`, #3134). A `static` method of the source that only hands its parameter on, `Hex("0A1B")`, is read as the call it stands for. Of any other text a call of a private function of the module that decodes it and throws `FormatException` with the message of .NET. The overloads that take a span are refused |
| `Encoding.ASCII`, `Latin1`, `UTF8`, `Unicode`, `BigEndianUnicode`: `GetString` of an array, a part of one or a span, `GetBytes(s)`, `GetByteCount(s)` | A call of a private function of the module, one per encoding in use, that replaces ill-formed input as .NET 10 does: `?` in ASCII, U+FFFD per maximal subpart in UTF-8 and per unpaired unit in UTF-16 (`String/Lowering.Encodings.cs`, #4076). `GetBytes` of a constant text is a list of constants, as `Convert.FromHexString` of one is. A `null` array traps with a null reference where .NET throws `ArgumentNullException`. `Latin1.GetBytes` of any other text, which .NET maps to similar characters, other encodings and the overloads on pointers, `char[]` and given buffers are refused |
| `Convert.ToInt32(s, 2)`, `Convert.ToInt64(s, 8)`, `Convert.ToUInt64(s, 16)` and the other integers of 8 to 64 bits, of a constant base 2, 8 or 16 | A call of a private function of the module, one per type and base, that reads the digits as the bits of the value and throws what .NET throws, with its message (`String/Lowering.RadixParsers.cs`, #3173). Base 10, a base that is no constant and the overloads without one are refused |
| `BitConverter.GetBytes(v)`, `BitConverter.TryWriteBytes(s, v)` | A call of a private function of the module, one per type of the value, that makes the array, or that tests the length of the span, gives `false` where it is too short, and stores (`Integer/Lowering.ByteWriters.cs`, #3156). As a statement on a span that is long enough by its form - `a.AsSpan(i, 4)`, `s[4..8]`, `s.Slice(i, 4)`, a local array of a constant length or the rest of one - it is the endian store of `BinaryPrimitives.Write…` alone. `Half`, `Int128` and `UInt128` are refused |
| `static` properties of a static class that are constants: `=> 5`, `{ get; } = 5`, `ReadOnlySpan<T> => [1, 2]`, `=> "…"u8` | A constant of the module. A table that is only indexed, measured or enumerated is a constant table and read without a view; one that is sliced, copied, passed or kept is an array of the module, made once and never written. A property that computes its value, has a setter or gives an array is refused |
| `struct`, `readonly struct`, record structs | IR value records and value copies, their methods and computed properties functions of the module, `Rect_Right` (`Records/Lowering.StructMembers.cs`, #3217), their automatic properties fields (`Records/Lowering.StructProperties.cs`, #3218), a constructor that computes a function `Range_Create` (`Records/Lowering.StructMakers.cs`, #3953), operators and conversions functions (`Records/Lowering.StructOperators.cs`, #3954). A read-only struct with a text, an object or a collection is a class (`Records/Lowering.HeldStructs.cs`, #4417); [records](../reference/records.md#c-frontend) |
| `ref struct`, and a `struct` that writes itself or is passed by reference where every use could be one of a `ref struct` | A variable per field, and functions that take the fields they use (`Records/Lowering.Cursors.cs`, #3552, #3914; `Records/Lowering.StackedStructs.cs`, #3988); [cursors](../reference/records.md#cursors-on-the-stack) |
| `ref S s`, `out S s`, `in S s` of a struct | A parameter of the struct with its mode; `s.F = v` is an `IrFieldStore` into the `IrRefLoad`. An `out` struct is given as a whole in front of each write of a field (`References/Lowering.GivenStructs.cs`, #4475) |
| Value tuples of numbers, truth values, enums, structs, tuples and arrays of numbers | One struct of the module per list of element types; a deconstruction is a store per element; [tuples](../reference/records.md#value-tuples-of-c) |
| `params T[]` (#4113) | A parameter of an array type; the arguments a call lists for it are a new array of the call (`Functions/Lowering.Arguments.cs`) |
| Value tuples with a text, an object or a collection (#4108) | An object of a sealed class per list of element types (`Records/Lowering.HeldTuples.cs`); what would tell it from a value, a comparison or a default value, is refused |
| `static readonly` tables of tuples of constants that are only read | A constant table per element that is read, an entry with a text the object of its tuple (#4480), [module state](../reference/module-state.md) |
| Supported classes, record classes and interfaces | IR object identity, constructors, members and dispatch, indexers as methods `GetItem` and `SetItem` (`Objects/Lowering.Indexers.cs`, #3955), records with fields the IR does not compare as classes with a function that does (`Records/Lowering.OwnEquality.cs`, #4406); [classes](../reference/classes.md) |
| Nullable values and null-aware operators | Explicit optional operations; [optional values](../reference/optional-values.md) |
| Enums | Named integer types and their operations; [enums](../reference/enums.md) |
| `is`, `switch` expressions and pattern labels on scalars and on tuples written there | Comparisons in the order of the source; [patterns](#patterns) |
| `goto` forward, `goto case`, `goto default` | `break`, `continue`, flags and tests of the value; [jumps](#jumps) |
| Delegates, lambdas and local functions | Function references and closures; [functions and closures](../reference/functions-and-closures.md) |
| Generic methods and supported generic types | Closed instantiations, not open generic IR; [generics](../reference/generics.md) |
| `List`, `Dictionary`, `HashSet` operations | Typed collections with their equality and enumeration contracts; [collections](../reference/collections.md) |
| Iterators and supported LINQ chains | Lazy sequences and explicit sequence operations; [sequences](../reference/sequences.md), [sequence operations](../reference/sequence-operations.md) |
| Restricted `async`/`await` | The order-insensitive subset, not arbitrary task scheduling; [async functions](../reference/async.md) |
| Strings and number/text APIs | UTF-16 units and mapped ordinal/formatting operations; [strings](../reference/string-operations.md), [number text](../reference/number-text.md) |
| Static fields | Constants, read-only tables or module state with checked initialization; [module state](../reference/module-state.md) |
| `Span`, memory, unsafe pointers | Bounded regions and views, not unrestricted native addresses; [views](../reference/views.md), [pointers](../reference/pointers.md) |
| P/Invoke declarations | Explicit foreign functions and marshalling contracts; [foreign calls](../reference/foreign-calls.md) |

The body is structured IR: blocks, conditions, loops, switches, returns, exceptions and resource
scopes. It is not a typed SSA graph with phis. Each family above has restrictions; its reference
page describes the accepted forms and counterexamples.

## Patterns

`is`, `switch` expressions and the labels of `switch` statements take constant, relational, `not`, `and`,
`or` and parenthesized patterns on integers, `char`, enums of the file, `float`, `double`, `bool` and
`string` (constants only), with `when` clauses on arms and labels.

```csharp
static int Window(int level) => level switch { 1 => 32, 2 or 3 => 64, >= 4 and < 9 => 128, _ => throw new ArgumentException("level") };
```

- The operand is evaluated once and first. It is copied to a temporary only where it is more than a variable and
  more than one test reads it, or where a `when` clause may write the variable.
- A `switch` expression becomes a chain of conditional expressions whose last arm has no test. The compiler decides whether the
  arms cover every value (`CS8509`, `CS8524`, `CS8846`, also where the source suppresses them); an expression that leaves
  some out, for which .NET throws `SwitchExpressionException`, is refused.
- `(x, y) switch { (0, > 1) => …, _ => … }`, also in `is` and a `switch` statement, makes no tuple: a pattern is the tests of its
  parts, joined with `&&` (`Patterns/Lowering.TuplePatterns.cs`, #3917). C# evaluates every part once before the first test, so
  one that does something, may trap or may change is evaluated into a variable in front of the statement; where none can stand
  there, as behind `&&`, it is refused, and so is a variable another part changes.
- `not > c` stays the negation of the comparison, which a NaN tells from `<= c`.
- `x is A or B`, `x is not (A or B)` and `x is A and not B` with the names of classes and interfaces, as in
  `catch (Exception e) when (e is FormatException or OverflowException)`, are the type tests they are, from left to right
  (`Patterns/Lowering.TypePatterns.cs`, #4818). The object is evaluated once; `null` is of no class. Only `is` takes them.
- Refused by name (`PLY1002`): type patterns on scalars, in `switch` and beside patterns of other kinds, declaration, `var`, property and list patterns inside these forms, positional ones on
  anything but a tuple written there, a NaN,
  `null` beside other patterns, patterns on a nullable value, an operand with work of its own that no pattern reads, and an
  argument of `base(…)` or `this(…)` that would need a temporary.

## Jumps

The IR has no `goto`. A jump forward and a jump to another section of a `switch` become structured statements (#3234).

```csharp
switch (tail.Length) {
  case 3: k = (uint)tail[2] << 16; goto case 2;   // if (v == 3)
  case 2: k ^= (uint)tail[1] << 8; goto case 1;   // if (v >= 2)
  case 1: k ^= tail[0]; break;                    // always
}
```

- Sections that go to each other are one section of the IR, each part behind a test of the value, which is read once. It is
  copied to a temporary only where a section may write the variable it is in.
- A label right behind a loop or a `switch` is reached by leaving it, a label at the end of the body of a loop (`next: ;`) by
  `continue`. A jump out of several loops sets a flag, tested behind each loop it leaves.
- For any other label the statements a jump may skip stand in a loop of one pass, `do { … } while (false)`, which the jump
  leaves; a `break` or `continue` of the source inside it keeps its statement by a flag.
- A variable that skipped statements declare and that statements behind the label name is declared in front of them. One
  declared without a value beside a `goto` starts with the default of its type, since a flag hides from the compiler of the
  target that it is assigned; of a span, a collection or a delegate it is refused.
- Refused by name (`PLY1002`): a `goto` backwards or to a label in another section of a `switch`, a `goto case` that is not the end of its section, sections that go to each
  other in a circle, a variable a skipped expression declares (`out var x`, a pattern) that is named behind the label, and a
  label in a block with a local function that is a closure.

## Semantic rules

Roslyn's bound types determine promotion, signedness, overload selection for mapped APIs and
conversions. Ordinary runtime integer arithmetic wraps by default. `checked` and `unchecked`
override that context, and the library API's `checkedByDefault` argument supplies a compilation
default. Checked runtime operations become trapping IR operations; an overflowing constant
expression is a source diagnostic. A backend preserves those operations independently of its
consumer's overflow settings.

The importer keeps evaluation order and models traps, `try`/`catch`/`finally` and disposal in the
IR. The [exception reference](../reference/exceptions.md) gives their cross-language mapping.
`System.IO.InvalidDataException`, `System.IO.EndOfStreamException` and `System.ArgumentNullException`, the
last only where the source throws it, become classes the module declares, which the caveat `cs-exception-class` records.
The `ThrowIf…` guards of `ArgumentOutOfRangeException` on integers and
`ArgumentNullException.ThrowIfNull` are lowered to the check and the throw.
An assignment to a discard, `_ = f()`, evaluates its value where that has an effect or may trap, and is
nothing where it does not, as in `_ = unused;`.
Unsafe source is parsed with `allowUnsafe`, but only the bounded pointer forms described in the
pointer reference lower successfully.

An assignment, simple or compound, is a value in a chain and, of a variable, in any expression. `a[i] = a[i + 1] = v` becomes one
store after the other from the inside out: the value is computed once, and the object, the array and
the index of an outer target are copied to a temporary only where the right side could change them or
where evaluating them may trap. `while ((c = Next()) != 0)` assigns the variable inside the condition.
`while ((v >>= 1) != 0)` is the same with the value `v >> 1`.
An assignment to anything else inside a larger expression, `if ((this._count += 64) >= size)`, is a store in
front of the statement, or at the end of the body of a `do`, and its value what was stored. It is taken where C#
evaluates it always, once, and behind nothing that could trap or that it changes (#3859). Refused by kind are the
others - `c && (a[0] = 2) > 1`, `a[i] + (this._n += 1)`, one in the condition of a `for`, in a `do` one to
anything but a number in a field of `this` or behind a reference - and a discard in a chain. The steps
`node.Count++` and `--list[i]` follow the same rules.

`(a, b) = (b, a)` evaluates the arrays, the objects and the indices of its targets, then the right side, then
stores from the left; what a store in between could change waits in a temporary, so a swap of two
variables takes one. Neither a literal on the right side nor `var (a, b) = (x, y)` makes a struct.

Number/text conversions without a provider use invariant culture in the imported module, rather
than the caller's thread culture. The caveat `cs-invariant-culture` records this difference. A
translation must not be advertised as preserving culture-dependent formatting without that
qualification.

## Refusals and diagnostics

| Code | Meaning |
| --- | --- |
| `PLY1000` | A Roslyn compiler error, including the original compiler code and source location; exit 4 |
| `PLY1002` | Valid C# outside the supported subset; exit 3 |
| `PLY1003` | An overflowing constant expression (`CS0220` or `CS0221`); exit 4 |

A call of the IR passes one argument per parameter, in parameter order. A named argument goes to the
place of its parameter, and an argument the call leaves out is the constant of the declaration the
compiler bound: for a virtual method, the one the static type of the receiver declares. This holds for
methods, constructors with `this(…)` and `base(…)`, delegates and local functions. `IrFunction.Defaults`
keeps the constants, so that C# output has the optional parameters again. A default is a number, a
truth value, a `char`, an enum member or a string, or `null` for a nullable value, an object, an array,
a string or a delegate; any other, one beside an attribute such as `[CallerLineNumber]`, and named arguments
that would change the order of effects are refused. A span or a memory whose default is `default` is an
empty view where a call leaves it out (#3174). That is no constant `IrFunction.Defaults` could hold, so C#
output has no default for that parameter and those before it: a caller in another file gives them.

Methods of a static class may share a name. A call or a method group reaches the overload the
compiler bound, and every overload is a function of its own: the first public one, or the first
where none is public, keeps the name, and any other is named after its parameters as well -
`Decode(int)` beside `Decode(byte)` is `Decode_i32`, one that takes `ref int` `Decode_ref_i32`, one
without parameters `Decode_void`, with `_2`, `_3` and so on where the source has that name. C#
output gives a public overload the name of the source again (`IrFunction.OverloadOf`) where C# binds
each call to it whatever the arguments look like: the overloads take different numbers of arguments,
or one takes a number where the other takes an array, a span or a string. `byte` and `int` are not
told apart, since the constant 5 is written alike for both, and `G(int a)` is not told apart from
`G(int a, int b = 5)`, since a call may leave `b` out. Overloads of which one is generic, native or an
intrinsic are refused.

A primary constructor of a class, `class State(byte[] data, int size)`, is a constructor of that class:
it calls the constructor of the base class, `: Base(size)`, and runs the initializers. A parameter that a
method or an accessor uses is kept in a private field of its name - `data2` where a base class or a
derived class has a member `data` - which is `readonly` unless a member writes it; one that only
initializers use, or `nameof` names, is no field. Refused by name are a parameter written in an
initializer or in an argument of the base class, and a lambda in an initializer over a parameter that a member
writes. A primary constructor of a struct becomes [a function](../reference/records.md#constructors-that-compute). In a derived class an initializer may read parameters where
its value cannot trap, because C# runs it before the constructor of the base class and the IR after it.

`ref`, `out` and `in` parameters are imported on methods of the static classes, on private and internal
methods of other classes that are not generic, and on local functions that use nothing of the function around them only
([storage references](../reference/storage-references.md)), a `params` array but no other `params` parameter,
and a default value not on a lambda or a positional record class. A static constructor that shows when it runs, unsupported static
property, unknown BCL call or unsupported type is not silently omitted. Family-specific diagnostics are
listed in the [error catalogue](../errors/README.md).

For example, a host method taking `params ReadOnlySpan<int> x` is valid C# but receives `PLY1002`; a source that fails
Roslyn binding receives `PLY1000` instead. Neither result produces a usable imported module.

## Verification

[Frontend unit tests](../../Polypiler.Tests/Frontends/CSharp/) exercise the importer, partial-class
input, API mappings and refusals. Shared construct tests cover the reference-page families.
[Prototype acceptance tests](../../Polypiler.Tests.Acceptance/Prototype/) compile the C# original,
interpret the imported module and execute emitted output, using the fixtures in
[`tests/fixtures/prototype`](../../tests/fixtures/prototype/). Profile tests also check older
target syntax and runtime capabilities; see the [C# backend](CSHARP-BACKEND.md#verification).
