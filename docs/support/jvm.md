---
name: JVM bytecode
table: formats
order: 250
dialect: JVMS class files (major 50+) and JAR archives (`--profile jvm/21\|jvm/17\|jvm/8`, `--package-format jar\|class`)
reads: partial
writes: partial
sources: jvm
targets: jvm
---

# JVM bytecode

Verified JVM bytecode subset (#831).
The frontend parses JVMS Chapter 4 `.class` files and `.jar` archives without external dependencies,
decodes opcodes,
validates constant pools and stack maps,
and lifts static methods over `byte`/`short`/`char`/`int`/`long`/`float`/`double`/`boolean`,
arrays,
static fields (an array as its listed constants or as the call of a method that only makes it;
set in another way it is refused with `PLY3104`, #2982),
structured control flow (`if`,
loops,
`tableswitch`/`lookupswitch`),
`try`/`catch`/`finally` handlers and `Math`/`Integer`/`Long`/`Float`/`Double` intrinsics with optional `--export` filtering (`PLY3100`–`PLY3108`).
The backend emits verifier-clean (`java -Xverify:all`) `.class` files and deterministic `.jar` archives (`META-INF/MANIFEST.MF`,
optional `Main-Class`) targeting `jvm/21` (65.0),
`jvm/17` (61.0) or `jvm/8` (52.0),
including value structs/records,
classes,
interfaces,
inheritance and virtual/override/interface dispatch,
overloading,
generics (`IrGenericCompare`),
all six enum intrinsics (`HasFlag`/`ToString`/`IsDefined`/`Parse`/`GetNames`/`GetValues`),
closures/lambdas, which keep the variable of their pass of a loop and of their entry of a catch clause (#4405),
statements inside an expression in place,
without a closure (#2953),
parameters passed by `ref`,
`out` and `in` as [an array and an index](../reference/storage-references.md#frontends-and-backends) (#3104), a span as an object that holds it (#4476),
a local span over new memory as the array itself (#3736),
a view that may be null as [a reference to its class](../architecture/BACKENDS.md#views-in-the-jvm-backend) (#4110, #4256),
the text a source gives the objects of a class, as Kotlin's data classes and errors with a name have one, as its `toString()` (#4396),
`java.util` collections,
a list of numbers as [a growing primitive array](../reference/collections.md#jvm-backend) without boxes (#3054),
loops that visit what their body adds to the list,
map or set they walk and skip what it removes (#3078),
a .NET dictionary or hash set walked in the order of its slots,
where a key takes that of a removed one (#3076),
a loop of .NET that throws after every change of its list,
a write of an element among them (#3077),
handlers that tell an index outside a list from one outside an array and from any other `ArgumentException` (#3086),
and a division by zero,
an overflow,
a changed collection and a format error apart (#3094),
iterators and generators that run [only as far as their consumer asks](../reference/sequences.md#jvm-backend) (#4400),
`CompletableFuture` async/await,
spans whose accesses are [short methods of their class](../architecture/BACKENDS.md#views-in-the-jvm-backend) (#3279),
bounded pointers and BMI2 bit permutations,
standard `java.lang.Math`/`String` intrinsics (including Java 8 `fma` fallback),
custom exceptions/`using` scopes,
`System.out.println` standard output,
numeric formatting,
a double's text,
`toFixed` (#2967) and `parseInt` [as ECMA-262 has them](../reference/number-text.md#jvm-backend),
the texts of floating-point numbers,
fixed digits and numbers read from text as .NET has them,
`Number(s)` and `parseFloat` (#4600),
rounding to a number of digits in every mode of .NET,
the text Visual Basic gives a number (#4881),
values whose kind is known only when the program runs [as an `Object`](../reference/variants.md#in-the-backends) (#4881),
the test of a [regular expression](../reference/string-operations.md#regular-expressions) (#2894),
the digits of an integer [in a radix](../reference/number-text.md#jvm-backend),
every [string operation](../reference/string-operations.md#jvm-backend) of the IR (#2927),
the [host operations](../adr/0010-ir-host-layer.md) of the process,
the clock and random numbers (#2937:
both output streams,
the exit status,
environment variables,
the platform,
`Math.random`,
`SecureRandom`,
the clocks,
the zone's offset and a sleep;
not the files,
the program's arguments and its path),
and `ACC_NATIVE` JNI declarations,
decoding constant tables of integers from 32 elements on from string constants,
so that a table of any size loads and the frontend reads it back (#2969),
the constant arrays in the first value of a variable too,
with a method of its own for any other large first value (#3184),
joining a text over the 65,535 bytes of a constant once,
in a class of its own (#3029),
writing a jump over more than 32,767 bytes with `goto_w` (#2988),
reading and writing the 2,
4 or 8 bytes of a value in a byte array [in one access](../reference/integer-operations.md#jvm) of a `VarHandle` from `jvm/17` on,
which the frontend reads back (#3062),
computing `StackMapTable` frames directly and refusing unsupported constructs with `PLY3150`–`PLY3152`.
An [arbitrary-precision integer](../reference/integer-operations.md#the-arbitrary-precision-integer) is `java.math.BigInteger`,
its constants `static final` fields (#2919).
An [optional](../reference/optional-values.md) reference of any kind is the reference itself,
`null` for none (#1756).
An access through a [volatile view](../reference/views.md) is `VarHandle.getVolatile`/`setVolatile` from `jvm/17` on,
refused on `jvm/8` (#2049).
A [closed union](../reference/unions.md) is a sealed interface of one record per member from `jvm/17`,
an abstract class of final subclasses for `jvm/8`,
and the record of a shape a final class (#1602).
The JVM oracle (#843) is what JVM bytecode is compared with:
a harness compiled in the sandbox by the pinned `jdk` runs under `java -Xverify:all`,
calls one static method per input image - the eight primitive types and their arrays as `seq<T>` (observed after the call when `inout`,
`null` as an absent `opt<seq<T>>`) - and records the output image or the escaping Throwable as its trap class;
instance and generic methods,
objects,
strings and multi-dimensional arrays are refused (`PLY3191`),
a class the verifier rejects is `PLY3192`,
and `javap -v` listings decode the same class files independently.
