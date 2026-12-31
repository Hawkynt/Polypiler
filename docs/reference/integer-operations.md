# Integer and bit operations

The intrinsic operations of the IR that hashes, ciphers, checksums and codecs are built from. Each is
defined on every integer type it lists, with the meaning `IntegerOperations` in `Polypiler.Core.IR`
gives it; the interpreter calls that class, and both backends reproduce it in every target profile.
Related: [repository README](../../README.md) · [IR and analysis](../architecture/IR.md).

## Conventions

- **Widths.** `all` is `i8`, `u8`, `i16`, `u16`, `i32`, `u32`, `i64`, `u64`; `unsigned` is the four
  unsigned types; `multibyte` is the types of 16, 32 and 64 bits; `bytes` is `multibyte` with `f32` and
  `f64`, which an endian access reads and writes as their IEEE 754 binary32 and binary64 encoding.
- **Bit pattern.** A signed value is counted, rotated, swapped and masked as its two's complement.
- **Counts and positions** are `i32`. A rotate takes its count modulo the width, a negative one
  included; every other count, position, start or length outside its range traps.
- **Positions of single bits** have two contracts. The strict one is the operation itself: a
  position outside 0 to width-1 traps, and a constant one is refused by the verifier (`PLY0100`), as
  is a constant field start or length outside 0 to the width, a constant field that reaches past it and
  a constant truth table outside 0 to 255. The masked one is the position `And(n, width - 1)`, an index
  of any integer type converted to `i32` first: it is inside every width, never traps, and the C#
  backend writes it as the shift and the mask itself.
- **Traps** are the four the IR has: *invalid operation* for a field, position, mask width or clamp
  bound outside its range; *index out of range* for an endian access, before anything is written;
  *divide by zero* and *integer overflow* where the division operator of the IR has them. No
  operation adds a trap kind.

## The operations

| Family | Operation | Arguments → result | Widths | Definition and edge cases |
| --- | --- | --- | --- | --- |
| Rotate | `RotateLeft`, `RotateRight` | `(T, i32) → T` | all | count modulo the width, negative counts included |
| Counts | `PopCount` | `T → i32` | all | set bits of the pattern |
| | `LeadingZeroCount`, `TrailingZeroCount` | `T → i32` | all | the width for 0 |
| | `Log2` | `T → i32` | all | position of the highest set bit of the pattern; 0 for 0 |
| | `Parity` | `T → i32` | all | 1 for an odd number of set bits, else 0 |
| | `LeadingOneCount`, `TrailingOneCount` | `T → i32` | all | the zero counts of the complement: the width for all ones, 0 for 0 |
| | — | | | every count lies in 0 to the width; the contracts state it as the range fact `[0, 64]` |
| Reordering | `ByteSwap` | `T → T` | all | an 8-bit value is itself |
| | `BitReverse` | `T → T` | all | the lowest bit becomes the highest |
| | `ReverseBitsInBytes` | `T → T` | all | the bits of each byte reversed, the bytes in place: bit `i` moves to `8·(i / 8) + 7 - i % 8`; `BitReverse` is `ByteSwap` of it |
| Powers of two | `IsPow2` | `T → bool` | all | false for 0 and for every negative value |
| | `RoundUpPow2` | `T → T` | all | smallest power of two not below the pattern, modulo 2^width: 0 for 0, 0 where it is 2^width, the smallest value of a signed type for 2^(width-1) |
| Roots | `ISqrt` | `T → T` | unsigned | the largest `r` with `r * r ≤ x`, at most 2^(width/2) - 1; a helper in every target (digit by digit in base 4) |
| Wide multiply | `BigMul` | `(i32, i32) → i64`, `(u32, u32) → u64` | — | exact |
| | `MulHigh` | `(T, T) → T` | all | upper half of the product in twice the width, signed or unsigned as `T` |
| Division | `DivFloor`, `ModFloor` | `(T, T) → T` | all | quotient rounded down; remainder with the sign of the divisor |
| | `DivEuclid`, `ModEuclid` | `(T, T) → T` | all | remainder from 0 to the magnitude of the divisor |
| | — | | | all four trap on a zero divisor and on the smallest value divided by -1, like `Divide` and `Remainder` |
| Bounds | `Min`, `Max` | `(T, T) → T` | all | |
| | `Clamp` | `(T, T, T) → T` | all | low above high traps (invalid operation) |
| | `Abs` | `T → T` | all | traps on the smallest signed value; an unsigned value is itself |
| | `AbsWrap` | `T → T` | all | the smallest signed value is itself |
| | `Sign` | `T → i32` | all | -1, 0, 1; 0 or 1 for an unsigned value |
| Saturating | `AddSaturate`, `SubSaturate`, `MulSaturate` | `(T, T) → T` | all | the exact result clamped to the range of `T` |
| Carry | `AddCarry`, `SubBorrow` | `(T, T, bool) → T` | unsigned | low word of `a + b + carry`, `a - b - borrow` |
| | `CarryOut`, `BorrowOut` | `(T, T, bool) → bool` | unsigned | whether that sum reaches 2^width, that difference is negative |
| Overflow test | `AddOverflows`, `SubOverflows`, `MulOverflows` | `(T, T) → bool` | all | whether the exact result is outside `T`; never traps |
| Bit fields | `ExtractBits` | `(T, start, length) → T` | all | the field at the bottom, zeros above; length 0 gives 0; a field outside the width traps |
| | `ExtractBitsSigned` | `(T, start, length) → T` | all | the field sign-extended from its top bit, bit `length - 1`; length 0 gives 0 |
| | `InsertBits` | `(T, field, start, length) → T` | all | the field replaced by the lowest bits of `field` |
| | `TestBit` | `(T, position) → bool` | all | a position outside 0 to width-1 traps |
| | `SetBit`, `ClearBit`, `ToggleBit` | `(T, position) → T` | all | as `TestBit` |
| Boolean | `Nand`, `Nor`, `Xnor` | `(T, T) → T` | all | `~(a & b)`, `~(a \| b)`, `~(a ^ b)` |
| | `AndNot`, `OrNot` | `(T, T) → T` | all | `a & ~b`, `a \| ~b`: the second operand is complemented, not the first as in x86's `ANDN` |
| | `Implies` | `(T, T) → T` | all | `~a \| b` |
| | `BitSelect` | `(mask, T, T) → T` | all | `(mask & a) \| (~mask & b)` |
| | `Majority` | `(T, T, T) → T` | all | each bit set in at least two operands |
| | `TernaryLogic` | `(T, T, T, table) → T` | all | bit `i` is bit `a_i·4 + b_i·2 + c_i` of the `i32` table, as `VPTERNLOG` reads it; a table outside 0 to 255 traps |
| Masks | `LowMask` | `count → T` | all | the type of the node fixes the width; `LowMask(width)` is all ones; outside 0 to the width traps |
| | `IsolateLowestSet` | `T → T` | all | `x & -x` |
| | `ClearLowestSet` | `T → T` | all | `x & (x - 1)` |
| | `MaskToLowestSet` | `T → T` | all | `x ^ (x - 1)`; all ones for 0 |
| | `SignExtend`, `ZeroExtend` | `(T, bits) → T` | all | the lowest `bits` bits extended by their top bit or by zeros; `bits` outside 1 to the width traps |
| Endian access | `LoadLittle`, `LoadBig` | `(u8[], index) → T` | bytes | a byte outside the array traps; a number is the `f32` or `f64` with the bits read, never converted through another format |
| | `StoreLittle`, `StoreBig` | `(u8[], index, T) → void` | bytes | traps before anything is written; a number is written as its encoding |
| Bit permutation | `ParallelBitExtract` | `(T, mask) → T` | all | the bits at the ones of the mask, packed to the bottom in their order (x86 `PEXT`); signedness ignored |
| | `ParallelBitDeposit` | `(T, mask) → T` | all | the lowest bits spread to the ones of the mask, zeros elsewhere (x86 `PDEP`) |
| | `ByteShuffle` | `(T table, T indices, group) → T` | `u64` | `PSHUFB`: result byte `i` is 0 where bit 7 of index byte `i` is set, else table byte `base + (index mod group)` of the group of `group` bytes holding `i`; bytes count from the least significant; a group outside 8, 16, 32, 64 or not dividing the bytes traps |
| Interleave | `Interleave` | `(T a, T b, g) → 2T` | `u8`, `u16`, `u32` | group `2j` of the result is group `j` (bits `j·g` to `j·g+g−1`) of `a`, group `2j+1` that of `b`: `a` gives the even, lower groups; `g = 1` is the Morton code, `g` = the width `b·2^w + a`; a `g` that does not divide the width traps, and the contract wants it a constant (`PLY0255`) |
| | `Deinterleave` | `(T x, g) → T` | `u16`, `u32`, `u64` | the inverse, its two halves packed because the IR has no tuples: the even groups (`Even`) in the lower half, the odd ones (`Odd`) in the upper half; `g` divides half the width |
| | `PairwiseInterleave`, `PairwiseDeinterleave` | `(T, T) → 2T`, `T → T` | as above | the same with `g = 2` |
| CRC | `CrcUpdate` (`Crc.Update`) | `(T crc, T poly, bool reflected, u8[], index, count) → T` | unsigned | the register after `count` bytes from the index, one bit at a time; `poly` in normal form without its top bit, also when reflected; no initial value or final XOR; a span outside the array traps before any byte is read, a polynomial of 0 traps as an invalid operation |

Truncating division and its remainder are the `Divide` and `Remainder` operators of the IR.

## C# frontend

`CSharpIntegerApi` in `Polypiler.Core.Frontends.CSharp` is the table the frontend reads: each member
with the constructs of the IR it becomes. An overload the IR does not define the operation on, and a
member of these types the table does not list (`BitOperations.Crc32C`), is refused by name with
`PLY1002`.

| Member | IR | Edges |
| --- | --- | --- |
| `BitOperations.RotateLeft`/`RotateRight`, `T.RotateLeft`/`RotateRight` | `RotateLeft`, `RotateRight` | |
| `BitOperations.PopCount`/`LeadingZeroCount`/`TrailingZeroCount`/`Log2`, the same of `T` | the count, converted to the result type of the member | `T.Log2` of a negative signed value traps as an integer overflow; .NET throws `ArgumentOutOfRangeException` |
| `BitOperations.IsPow2`, `T.IsPow2`, `BitOperations.RoundUpToPowerOf2` | `IsPow2`, `RoundUpPow2` | |
| `BinaryPrimitives.ReverseEndianness` | `ByteSwap` | |
| `Math.BigMul(int, int)`, `Math.BigMul(uint, uint)` | `BigMul` | |
| `Math.BigMul(a, b, out low)` of 64 bits | `MulHigh`, `Multiply` | only in a statement, the out argument a local |
| `Math.DivRem(a, b, out r)`, `Math.DivRem(a, b)`, `T.DivRem(a, b)` | `Divide`, `Remainder` | only in a statement, deconstructed into locals; traps where the division does |
| `Math.Clamp`, `T.Clamp` | `Clamp` | crossed bounds trap as an invalid operation; .NET throws `ArgumentException` |
| `T.Min`, `T.Max`, `T.Abs`, `T.Sign` | `Min`, `Max`, `Abs`, `Sign` | |
| `T.CreateSaturating` | `Clamp` and `Convert`, or a saturating `Convert` of a floating-point number | |
| `T.CreateTruncating`, `T.CreateChecked` | `Convert`, wrapping or trapping | `CreateTruncating` of a floating-point number is refused |
| `BinaryPrimitives.Read…LittleEndian`/`BigEndian` | `LoadLittle`, `LoadBig` | the bytes a `byte[]`, `array.AsSpan()`, `array.AsSpan(index)` or `array.AsSpan(index, size)` with the size of the value as a constant, or any other span of bytes, which is a [view](views.md) read from its start: a value outside it traps with `ArgumentOutOfRange` |
| `BinaryPrimitives.Write…LittleEndian`/`BigEndian` | `StoreLittle`, `StoreBig` | as the reads. .NET checks the span before it evaluates the value: where the value can trap or has an effect, the check of `array.AsSpan(index)` stands in front of the store, unless the array is a local of a constant length that a constant index lies in; a store that needs the check is refused as the step of a `for` (#3075). An array that ends inside the value traps with `IndexOutOfRange`; .NET throws `ArgumentOutOfRangeException` |
| `BitConverter.ToInt16` … `ToUInt64` | `LoadLittle` | little-endian, as on every supported host |
| `BinaryPrimitives.Read`/`Write` `Single`/`Double` `LittleEndian`/`BigEndian` | `LoadLittle`, `LoadBig`, `StoreLittle`, `StoreBig` of `f32`, `f64` | as the integer ones |
| `BitConverter.ToSingle(byte[], int)`, `ToDouble(byte[], int)` | `LoadLittle` of `f32`, `f64` | the overloads on a span are refused |
| `BitConverter.GetBytes(v)`, `TryWriteBytes(span, v)` of `bool`, `char`, the integers of 16 to 64 bits, `float` and `double` | `StoreLittle` | little-endian; in a private function of the module that makes the array, or gives `false` where the span is too short; a statement on a span that is long enough by its form is the store alone (#3156) |
| `Bmi2.ParallelBitExtract`/`ParallelBitDeposit`, the same of `Bmi2.X64` | `ParallelBitExtract`, `ParallelBitDeposit` | computed on every processor, where .NET throws `PlatformNotSupportedException` without BMI2 |

`T` is each of `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`; `T.Abs` exists for the
signed ones. A file that uses `AsSpan` needs `using System;`, as the frontend compiles it without global
usings. `Half` and `BinaryPrimitives.ReadHalf…` stay refused: the IR has no binary16.

## JavaScript frontend

`JavaScriptIntegerApi` in `Polypiler.Core.Frontends.JavaScript` lists what the JavaScript frontend maps.
A spelled-out idiom such as `(x << n) | (x >>> (32 - n))` is no member; recognising it is a later pass's.

| Member | IR | Edges |
| --- | --- | --- |
| `Math.clz32` | `LeadingZeroCount` | of `ToUint32` of the argument |
| `Math.imul` | `Multiply` | of `ToInt32` of both arguments |
| `Math.abs` | `AbsWrap`, converted to the unsigned type of the width | on a proven integer: the magnitude of the smallest `int32` is the `uint32` 2147483648 |
| `Math.min`, `Math.max` | `Min`, `Max` | on proven integers, in the smallest type that holds them all |
| `Math.sign` | `Sign` | on a proven integer, as an `int32` |
| `BigInt.asUintN(n, x)`, `BigInt.asIntN(n, x)` | `ZeroExtend`, `SignExtend` | `n` a literal from 1 to 64; 64 is the cut to `uint64` or `int64` itself |
| `DataView` `getInt8`, `getUint8`, `setInt8`, `setUint8` | an element of the array | the view a `const` of `new DataView(bytes.buffer)` or `new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength)` of a `Uint8Array` of the function |
| `DataView` `get`/`set` `Int16` … `BigUint64` | `LoadLittle`, `LoadBig`, `StoreLittle`, `StoreBig` | as above, at a proven integer index; the byte order a literal, big-endian when it is missing; also of `new DataView(v.buffer, v.byteOffset, v.byteLength)` of a [view](views.md) `v`, the loads and stores then on the view |
| `DataView` `getFloat32`, `getFloat64` | `LoadLittle`, `LoadBig` of `f32`, `f64` | as above; the binary32 number read is a double exactly (ECMA-262 `RawBytesToNumeric`) |
| `DataView` `setFloat32`, `setFloat64` | `Convert` to `f32` and `StoreLittle`, `StoreBig`; `StoreLittle`, `StoreBig` of `f64` | as above; the value a number, which `setFloat32` rounds to binary32, to the nearest with ties to even (`NumericToRawBytes`) |
| Typed arrays over `new ArrayBuffer(n)` (#2926) | a `Uint8Array` is the bytes; an element of any other is `LoadLittle` and `StoreLittle` of its width at the index times the width, one byte an element of the array; `length` is the bytes by the width | a `const` of `new ArrayBuffer(n)` that only `new DataView` and `new` of typed arrays over all of it read, in the function that makes it; the views a `const` or used at once, `new Float64Array(buffer)[0] = v`, for their elements and length only; little-endian, the byte order of every host the targets run on; an index whose byte position leaves the int32 traps, a buffer whose length is no multiple of the width throws as the RangeError or, where the length is a literal, is refused, and a `Uint8Array` over a buffer is not compared by identity; a part of the buffer, a view handed on and a compound assignment of an element are refused |

The types the frontend proves around these operations (#1365):

| Construct | Type | Edges |
| --- | --- | --- |
| `(a / b) \| 0`, `(a % b) \| 0`, `>>> 0` of two 32-bit integers (#1367) | the operand type, `Divide` or `Remainder` | a divisor that is no constant other than 0 and -1 is tested first: 0 for 0, the negated dividend modulo 2^32 (or 0) for a signed -1, as JavaScript's double gives; see [import differences](import-differences.md) |
| `a % b` of two integers that are never negative (#1375) | the integer type that holds both, `Remainder` of it | a divisor 0, a NaN in JavaScript, traps: caveat `js-div-zero`; a dividend that may be negative stays a remainder of doubles |
| a parameter JSDoc states as an integer of up to 32 bits that the function reads only under `ToInt32` or `ToUint32` (#1384), or tests alone in an `if`, a `while`, a `do` or a `for` (#2384) | the stated type; a narrower one of a function only the file calls the 32-bit integer of its signedness | an argument of the other 32-bit integer is wrapped into it, which leaves the low 32 bits the coercions see and is zero where the argument is; a double is cut to the integer `ToInt32` or `ToUint32` makes of it only where the function never tests the parameter, as 0.5 is true where 0 is not; a parameter read without a coercion keeps its contract |
| JSDoc `T[]` of numbers (#1374) | an `Array`, a list or a typed array of `T`, as the calls of the file pass it; an `Array` where the function tests `Array.isArray` of it; `ArrayBuffer.isView(x)` is true of a typed array and false of an `Array` or a list, and an `if` whose test such a check, `Array.isArray` or `typeof` decides for the copy's types lowers only the branch taken (#2373); a list where the array grows after it passed through a setter, a method's argument or result, a field or a parameter (#2372) | calls of both kinds pass an `Array` of `T` that refuses what tells the two apart (#2344), and a store of a value `T` does not hold through it is `PLY1105`; `Uint8Array` and the other typed arrays stay typed arrays; where nothing decides, its JavaScript translation takes an `Array` as well (#1404), though a store of a value that is no element wraps as into a typed array |
| `a + b`, `a - b`, `a * b` of integers, `Math.min`, `Math.max`, `Math.abs` of such, the rounding of `a / d` by a positive literal, stored or passed where JSDoc states an integer type of up to 32 bits (#1416) | the stated type, the value converted with `Convert` that traps | the sum is computed as the double JavaScript computes, past 2^53 as well, so a value inside the stated type is the one node keeps; outside it the translation traps with 'integer overflow' where node keeps the value: caveat `js-stated-integer`. The place is a parameter, a field or a local with `/** @type {T} */`, and the elements of a stated `T[]`; `++` and `--` of such a local, as statements or inside an expression, are `x += 1` and `x -= 1`, checked the same way (#2394), where a local without JSDoc is the double node steps. A result keeps its own type whatever `@returns` states: an uncoerced sum is the double node returns (`f(2147483647, 1)` is 2147483648). A value that may have a fraction stays a double, which a field or a local keep as the double it is, as before, and a parameter checks (#2339, next row). An integer of a wider range - `uint32` into `uint8`, `int32` into `int16` - or of the other signedness - `int32` into `uint32`, `uint32` into `int32` - is checked the same way and keeps the stated place what JSDoc states, a pushed value of a stated list among them (#2340, #2384): a value the stated type holds is the number node keeps, any other traps with 'integer overflow'. A parameter whose function reads it only under `ToInt32` or `ToUint32` - a prologue `x &= 31` or `x = x >>> 0` counts, and so does a sum or difference under them, `(a + b) >>> 0` - sees only the low 32 bits of what it is passed, so it takes any 32-bit integer wrapped and a double, whole or not, as `ToInt32` or `ToUint32` makes it, as node does. One of which no value fits, a literal past the range, is `PLY1102` |
| the counter of `for (let i = s; i < b; i++)`, also `<=`, `++i`, and `>` or `>=` with `i--` or `--i`, whose start and bound are integers of 32 bits and that nothing but the update writes (#2398) | `i32`, the step an `Add` or `Subtract` that wraps | the test holds before every step, so the step stays inside the range; an inclusive bound at the largest (counting up) or the smallest (counting down) int32, a counter the body, a closure in it or another declaration of the `var` writes, a test of another variable or against the direction of the step, and a loop that declares two variables keep the double |
| a Number that may have a fraction - a quotient, a square root, a binary32 - passed where a parameter states an integer type of up to 32 bits (#2339) | the stated type, the value through `PlyJsInteger` (`f64 → f64`), then converted with the overflow check | a stated contract checked where the value enters (ADR 0300, Contextual): an integer of the type is the value node passes; a fraction or a NaN raises a `RangeError`, the IR's `ArithmeticException`, where node keeps it; outside the type 'integer overflow': caveat `js-stated-fraction`. A parameter its function reads only under `ToInt32` or `ToUint32` takes `ToInt32`/`ToUint32` of the double instead, which is all the function sees of it, with no check and no caveat |
| a `BigInt` nothing bounds: JSDoc `{BigInt}`/`{bigint}`, an operator outside `BigInt.asIntN`/`asUintN`, a literal past 64 bits, `BigInt(x)` of a double (#2383) | `bigint`, [the arbitrary-precision integer](#the-arbitrary-precision-integer); `bigint[]` an `Array` of them; a field of a class may hold one, a 128-bit generator state (#2389) | under a wrapper `>>`, `/`, `%` and a shift by a count that is no literal are computed exactly and cut; `BigInt(x)` of a fraction raises the `RangeError` node raises; a BigInt where JSDoc states `int64`/`uint64` traps outside the type (`js-stated-integer`), and one passed to a stated integer parameter the function only hands to `BigInt(…)` is that integer; `slice()` of an array of them copies it, its views are `PLY1102`, as are `**` and a BigInt mixed with a Number, which node throws a `TypeError` for |
| an arithmetic or bitwise operator - `+`, `-`, `*`, `/`, `%`, `**`, `&`, `\|`, `^`, `<<`, `>>`, `>>>` - between a `BigInt` and a Number literal, `1n + 1` or `x * 3` of a BigInt `x` (#2755) | both operands in order, then the throw of the `TypeError` 'Cannot mix BigInt and other types, use explicit conversions', the IR's `NullReferenceException` | node throws that `TypeError` (ECMA-262 §13.15.3, ApplyStringOrNumericBinaryOperator); nothing converts silently. An inferred Number beside a `BigInt` stays refused as '+ on bigint and number', and so does a parameter JSDoc states as `int64` or `uint64` that is a `BigInt` only because nothing decides it, or only such a `BigInt` is passed: a caller from outside may pass a Number; a comparison of the two, which JavaScript defines, is not imported yet |
| JSDoc `int64` or `uint64` of a field or a parameter (#1401) | a Number of the type the values that reach it give - a double unless they are proven 32-bit integers - where only Numbers reach it; a `BigInt` of the stated type where only BigInts do or nothing decides (an exported parameter no call of the file passes) | Numbers and BigInts both reaching it are `PLY1105`; `>>>` of the `BigInt` stays refused, as node throws a `TypeError`; a Number above 2^53 keeps the precision of node's doubles |

`new DataView(bytes.buffer)` is read as the view of the bytes of `bytes`, which it is unless the array is
part of a larger buffer. A form outside the table - a byte order that is no literal, a view that is not
`const`, `getFloat16` and `setFloat16` - is refused with `PLY1102`.


## Forms per profile

### C#

One row of `CSharpCapabilities` per operation and width. Where the base library has the operation,
the row names its first profile and calls it from there on; before it, and for every operation no
framework has, the class gets a private C# 2 helper on the 64 bits of the pattern, only when it calls
it. A form that C# writes with its own operators exists in every profile.

| Operation | Library form | First profile | Elsewhere |
| --- | --- | --- | --- |
| `RotateLeft`/`Right` `u32`, `u64` (and `i32`, `i64` on the pattern) | `BitOperations.RotateLeft` | netcoreapp3.1 | helper |
| `RotateLeft`/`Right` of 8 and 16 bits | `byte.RotateLeft`, `short.RotateLeft`, … | net8.0 | helper |
| Counts of every width, `Parity` | `BitOperations.PopCount`/`LeadingZeroCount`/`TrailingZeroCount`/`Log2` on the pattern | netcoreapp3.1 | helper |
| `LeadingOneCount`, `TrailingOneCount` | `BitOperations.LeadingZeroCount`/`TrailingZeroCount` of the complement, a narrow pattern shifted to the top first | netcoreapp3.1 | helper |
| `Nand`, `Nor`, `Xnor`, `AndNot`, `OrNot`, `Implies` | C#'s operators, the result cast to the type | net2.0 | — |
| `ByteSwap` | `BinaryPrimitives.ReverseEndianness` | netstandard2.1 | helper |
| `IsPow2`, `RoundUpPow2` | `BitOperations.IsPow2`, `RoundUpToPowerOf2` | net8.0 | helper |
| `BigMul` `i32` / `u32` | `Math.BigMul` | net2.0 / net10.0 | — / helper |
| `MulHigh` up to 32 bits | the product in the next wider type, shifted | net2.0 | — |
| `MulHigh` of 64 bits | `Math.BigMul(a, b, out _)` | net8.0 | helper (four partial products) |
| `Min`, `Max`, `Abs` and `Sign` of a signed type | `Math.Min`, `Math.Max`, `Math.Abs`, `Math.Sign` | net2.0 | — |
| `Abs`, `AbsWrap`, `Sign` of an unsigned type | the value, a comparison | net2.0 | — |
| `AddCarry`, `SubBorrow`; `CarryOut`, `BorrowOut` up to 32 bits | 64-bit arithmetic | net2.0 | — |
| unsigned overflow tests up to 32 bits, `SubOverflows` of `u64` | 64-bit arithmetic, a comparison | net2.0 | — |
| `LoadLittle`, `LoadBig` | `BinaryPrimitives.Read…LittleEndian`/`BigEndian` on a `ReadOnlySpan<byte>` | netstandard2.1 | helper |
| `LoadLittle`, `LoadBig` of `f32`, `f64` | `BinaryPrimitives.ReadSingle…`/`ReadDouble…` on a `ReadOnlySpan<byte>` | net8.0 | the integer load of the width and its bit cast: `BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32…)` from netstandard2.1, the `Int32BitsToSingle` helper over the load helper before; `Int64BitsToDouble` likewise |
| `StoreLittle`, `StoreBig` of `f32`, `f64` | — | — | the store helper of the integer of the width, of `BitConverter.SingleToInt32Bits` (a helper before netstandard2.1) or `DoubleToInt64Bits` |
| `BitReverse`, `ReverseBitsInBytes`, `BitSelect`, `Majority`, `TernaryLogic`, `ExtractBitsSigned`, the floor and Euclidean divisions, `Clamp`, signed `AbsWrap`, saturation, the 64-bit carries, the remaining overflow tests, bit fields, masks, stores, `ParallelBitExtract`, `ParallelBitDeposit`, `ByteShuffle`, `CrcUpdate`, the interleaves | — | — | helper in every profile; an interleave of a constant `g` is the deposits or extracts under the masks of its groups |

`Math.Clamp` is not used: it throws `ArgumentException` for crossed bounds, where the IR traps with
an invalid operation (`ArithmeticException` in generated C#). A store is a helper in every profile:
the span of `BinaryPrimitives.Write…` would check the range before the value is evaluated, where the
IR evaluates every argument first. `Bmi2.ParallelBitExtract` and `ParallelBitDeposit` are not used
either: they exist only on x86 with BMI2 and throw `PlatformNotSupportedException` elsewhere. Their
helpers are the parallel-suffix method of *Hacker's Delight* §7-4 and §7-5 written out step by step,
with no loop, branch or table that depends on the value or the mask; the CRC helper works bit by bit,
without a table, so it serves every polynomial.

Where the arguments cannot make an operation trap, the operators of the language say it as cheaply as
the idiom a recognition rule found (`CSharpCapability.Total`): `TestBit`, `SetBit`, `ClearBit` and
`ToggleBit` at a position that is a constant inside the width or masked to it are the shift and the
mask, `SignExtend` by a constant count is the shift pair of the signed type, and `Clamp` between
constant bounds in order is `Math.Min(Math.Max(x, lo), hi)`. The helpers for a byte swap, a bit
reversal and a load before .NET Standard 2.1 are written out without loops.

A row can be written as other operations of the IR where the profile lacks it
(`CSharpCapability.Rewrite`): a load of a floating-point number is the load of the integer of its
width under `BitsFloat`, a store the store of `FloatBits` of the number. The rows of those operations
then decide the form of the profile, and `Check` asks for them. Nothing reads the byte order of the host.

### JavaScript

An integer of up to 32 bits is a number; a helper told the width returns the bits of the result and
the call cuts them to the type. A 64-bit integer is a `BigInt` from ES2020 on and a pair `{ hi, lo }`
below; every 64-bit helper has a body for each. The library forms:

| Operation | Form | Profiles |
| --- | --- | --- |
| `LeadingZeroCount`, `Log2` of every width up to 32 bits | `Math.clz32` on the pattern (helper `$clz32` below ES2015) | all |
| `AbsWrap` up to 32 bits | `Math.abs` cut to the type | all |
| `Min`, `Max` up to 32 bits | `Math.min`, `Math.max` | all |
| `Sign` up to 32 bits | `Math.sign` (helper `$sign` below ES2015) | all |
| `MulHigh` up to 16 bits | `Math.floor` of the exact product over 2^width | all |
| carries, saturation and overflow tests up to 32 bits | the exact arithmetic of numbers | all |
| every 64-bit operation | the arithmetic of `BigInt`, cut with `BigInt.asIntN`/`asUintN` | es2020, es2022 |
| every 64-bit operation | a helper on the pair of halves, built on the software arithmetic of the backend | es5, es2015, es2017 |

Everything else is a helper (`$rotln`, `$bswap`, `$brev`, `$rup2`, `$mulhi`, `$divf`, `$clamp`,
`$sat`, `$outside`, `$extract`, `$insert`, `$lowmask`, `$blsi`, `$sext`, `$load`, `$store`, … and
their 64-bit forms), declared only when a module calls it. `$bswap`, `$load` and `$store` of up to 32
bits are written out byte by byte, so that they cost no more than the shifts and byte accesses a
recognition rule replaced by them.

A floating-point number in the bytes:

| Operation | es5 without `--typed-arrays` | es5 `--typed-arrays`, es2015 … es2022 |
| --- | --- | --- |
| `LoadLittle`, `LoadBig` of `f32` | `$float32($load(a, i, 4, little) \| 0)` | `$loadf32(a, i, little)` |
| `LoadLittle`, `LoadBig` of `f64` | `$float64($load64(a, i, little))` | `$loadf64(a, i, little)` |
| `StoreLittle`, `StoreBig` of `f32` | `$store(a, i, $bits32(v), 4, little)` | `$storef32(a, i, v, little)` |
| `StoreLittle`, `StoreBig` of `f64` | `$store64(a, i, $bits64(v), little)` | `$storef64(a, i, v, little)` |

The helpers on a `DataView` check the whole range first (`RangeError("index out of range")`), then
call `getFloat32`, `getFloat64`, `setFloat32` or `setFloat64` of `new DataView(a.buffer, a.byteOffset,
a.byteLength)`; the capability rows `.getFloat32` … `.setFloat64` decide between the columns. Without
typed arrays the bit casts take a number apart by arithmetic; no profile without them writes a `DataView`.

A stored NaN is compared by class, not by its bytes ([ADR 0005](../adr/0005-floating-point-tolerance.md)):
`double.NaN` is `fff8000000000000` in .NET and `NaN` is `7ff8000000000000` in V8, a binary32 signalling
NaN read by `getFloat32` comes back quieted (`7fa00000` → `7fe00000`), and the bit casts of plain ES5 write
the canonical quiet NaN. Every other value, the zeros and the subnormals among them, is compared bit for bit.

### Rust

Every integer type is the Rust type of its width and signedness. The operations Rust has a method of
the IR's meaning for are written as that method, in every profile; every other one is the helper of
the library, copied into the module (see [the Rust backend](../architecture/RUST-BACKEND.md)):

| Operation | Form | Profiles |
| --- | --- | --- |
| `RotateLeft`, `RotateRight` | `a.rotate_left(n as u32)` - Rust takes the count modulo the width, which a negative count as `u32` keeps | all |
| `PopCount`, `LeadingZeroCount`, `TrailingZeroCount` | `count_ones`, `leading_zeros`, `trailing_zeros`, cast to `i32` | all |
| `ByteSwap`, `BitReverse` | `swap_bytes`, `reverse_bits` | all (`reverse_bits` from Rust 1.37) |
| `ReverseBitsInBytes` | `a.swap_bytes().reverse_bits()` | from Rust 1.37 |
| `LeadingOneCount`, `TrailingOneCount` | `leading_ones`, `trailing_ones`, cast to `i32` | from Rust 1.46 |
| `IsPow2` of an unsigned type | `is_power_of_two` | all |
| `Min`, `Max` | `Ord::min`, `Ord::max` | all |
| `AddSaturate`, `SubSaturate`, `MulSaturate` | `saturating_add`, `saturating_sub`, `saturating_mul` | all |
| `Abs`, `AbsWrap` of a signed type | `checked_abs().expect("IntegerOverflow")`, `wrapping_abs` | all |
| every other operation | the helper of `IntegerLibrary` | all |

### JVM

`LoadLittle`, `LoadBig`, `StoreLittle` and `StoreBig` are one access to the whole word (#3062):

| Profile | Form |
| --- | --- |
| `jvm/17`, `jvm/21` | `get([BI)T` and `set([BIT)V` of a `static final VarHandle` per width and byte order, made in the class initializer with `MethodHandles.byteArrayViewVarHandle(short[].class` / `int[].class` / `long[].class, ByteOrder.LITTLE_ENDIAN` / `BIG_ENDIAN)`; `f32` and `f64` through the integer of their width, so that a NaN keeps its bits |
| `jvm/8` | a static method of the module, `$get_le_I([BI)I` and its like: the single bytes behind a check of the range, as Java 8 has no `VarHandle` |

A word that does not lie inside its array throws an `IndexOutOfBoundsException` before anything is written.
The JVM frontend reads `get` and `set` of such a handle back, for `char`, `float` and `double` too, when the
field is `static final` and set before the first jump of the class initializer; it refuses every other use of a
`VarHandle` (`PLY3104`, `PLY3105`).

## How it is tested

- A bit-by-bit reference in the test project - a ripple-carry adder, a shift-and-add multiplier, a
  restoring divider, comparisons from the top bit down - that shares no code with `IntegerOperations`.
- The 362 signatures, listed from this page rather than from the implementation: every boundary
  combination of their arguments and 1000 random tuples each (seed 2026), 467 274 calls.
- The interpreter, all nine C# profiles (built for their own reference assemblies, run without and
  with overflow checking) and seven JavaScript profiles in `node` (ES5 plain and with typed arrays,
  ES5 as a script, ES2015, ES2017, ES2020, ES2022): 0 mismatches against the reference.
- Every row of the C# table compiles in its first profile and not in the one before.
- Every member of both frontend tables has uses; each is imported into the constructs its entry names, and
  the interpreter computes on the edges of the operands what .NET computes for the C# source and what node
  computes for the JavaScript source.
- The one counts, the Boolean functions, the signed field and the reversal of the bits in each byte
  (#95, #96, #97, #104) are in the same tables and runs, and built by `rustc` at Rust 1.31 (helpers)
  and 1.85 (methods); every 8- and 16-bit value of the one counts and the reversal, every 8-bit pair
  of the two-input functions and all 256 truth tables on the canonical operands are compared
  exhaustively.
- The fixtures of `tests/fixtures/prototype/bits` - SipHash-2-4, xxHash32, CRC-16/ARC and one file per
  family - have their published vectors in every profile of both backends.
- The eight float accesses (load and store, both orders, `f32` and `f64`) against .NET's
  `BinaryPrimitives` on every index of the boundaries of a 12-byte buffer, every class of value and 1000
  random bit patterns each (seed 2026), 8 672 calls: the interpreter, the four distinct texts of the nine
  C# profiles built without and with overflow checking, and all sixteen JavaScript profiles in `node`,
  0 mismatches; the stored NaNs (11 per JavaScript profile, 26 without typed arrays) by class. The
  fixtures `float/FloatView.cs` and `js/FloatView.js`, a WAV reader among their methods, give in every
  profile of both backends what the C# fixture gives on .NET.

## The arbitrary-precision integer

`bigint` (`IrType.BigInt`, #494) is an exact integer of any magnitude, the type a Python `int` is
imported as, and a JavaScript `BigInt` that nothing bounds (#2383). Its constant is `IrBigConst`. `+`, `-`, `*` and negation are exact; `Divide` and
`Remainder` truncate as on the fixed widths and trap on a zero divisor only (a frontend with floor
division builds it from them); `&`, `|`, `^` and the complement work on the infinite two's complement,
so `-1 & 0xFF` is 255; `<<` and `>>` take an unmasked `i32` count, `>>` floors, and a negative count
shifts the other way. A conversion to a fixed width wraps (modulo 2^width) or traps outside the type;
from one it is exact; to `f64` it rounds to nearest, ties to even, an infinity beyond the largest
finite number; from a float it truncates and traps for a NaN and an infinity. There is no conversion
to `f32`, which would round twice.

| Target | Form |
| --- | --- |
| C# `net4.6` and later | `System.Numerics.BigInteger`; to `double` the helper `BigToDouble`, because .NET's cast cuts the bits it does not keep |
| C# `net2.0`, `net3.5` | none: `PLY1053` |
| Visual Basic .NET, .NET Framework 4 and later | `System.Numerics.BigInteger` (#3280), a constant past 64 bits a `Private ReadOnly` field of the module; to `Double` the helper `PlyBigToDouble`; `PLY2656` on .NET Framework 2.0 and 3.5 |
| C++, every profile | the value type `PlyBigInt` (#3239), a sign and 32-bit digits, allocated only where a result needs room for more than 288 bits (#3255), with the operators of C++'s own integers, converted from num-bigint (MIT); a parameter is `const PlyBigInt&` unless the function assigns it or a call may replace the place its argument is read from (#3350); a constant is one of the source file, `/` and `%` throw `std::domain_error` for a zero divisor, `fit<T>()` and `of_double` `std::overflow_error` |
| VBScript 5.8 | a number up to 2^53 - 1, beyond it an array of the sign and limbs of 24 bits (#3499), the form of `i64` and `u64` as well (#3504); see [the VBScript backend](../architecture/VBSCRIPT-BACKEND.md#integers-past-253) |
| JavaScript ES2020 and later | `BigInt`; division through `$udiv64`/`$urem64`, a trapping conversion through `$bigfit` |
| JavaScript below ES2020 | none: `PLY1152` |
| JVM bytecode, every profile | `java.math.BigInteger` (#2919), a constant a `static final` field of the module's class; the helpers `$bigOfU64` and `$bigToU64`, because it has no unsigned 64-bit conversion (a word from 2^63 on is made of its eight bytes, #3485), and `$bigOfDouble`, which traps for a NaN and an infinity with `ArithmeticException` |
| Python, every profile | `int`, with helpers for the truncating division, shifts by a count of any sign and the conversions to and from `float` |

[O0062](../optimizations/O0062-python-int-specialization.md) narrows it to a fixed width wherever masks
and ranges prove that exact.

### Words of 64 bits in C++

The C++ backend continues O0062 over the whole module
([#3626](https://github.com/Hawkynt/Polypiler/issues/3626)). A variable, an array of the function's own, and a
parameter or a result of a function that only the module calls are `std::uint64_t` when every value lies in
`[0, 2^64)`, or when every read needs the low 64 bits alone. What is computed of them uses the operators of C++,
and `x >> n | x << 64 - n` is `std::rotr`. A private or internal field, one named with an underscore, a global and
such a method are held the same way, and the module calls a private copy `<name>Words` of an exported function
([#3748](https://github.com/Hawkynt/Polypiler/issues/3748)). An array or a list of words that goes through these
places is a `std::vector<std::uint64_t>` ([#4006](https://github.com/Hawkynt/Polypiler/issues/4006)). [O0062](../optimizations/O0062-python-int-specialization.md) has the
rules and the cases that stay `PlyBigInt`.

### Words of 64 bits on the JVM

O0062 stays inside one function. The JVM backend goes on where it stops
([#3224](https://github.com/Hawkynt/Polypiler/issues/3224)), for hashes that compute with BigInt under a mask
of 64 bits: a variable, and a parameter or a result of a function that only the module calls, is a `long` when
every value it gets lies in `[0, 2^64)`.

A variable or such a parameter is also a `long` when it gets other values but no read can tell
([#3357](https://github.com/Hawkynt/Polypiler/issues/3357)): each read either gives a word at that place or needs the
low 64 bits alone. In `ToQWord(z * C)`, whose first step is `value & M`, the product is one `lmul`.

A function that others than the module can call too, because the file exports it or uses it as a value, keeps its
signature. The calls inside the module go to a private copy of it, `<name>$word`, whose parameters and result can be a
`long` ([#3400](https://github.com/Hawkynt/Polypiler/issues/3400)): `SplitMix64Mix(BigInteger)` stays for callers of
the class, and the generator itself calls `SplitMix64Mix$word(long)`. There is a copy only of a function of at most
200 nodes, and only where it saves an arbitrary-precision integer: a call hands it a word that was just computed, or
it makes fewer of them than the function.

A method has such a copy too ([#3558](https://github.com/Hawkynt/Polypiler/issues/3558)): `_sipRound(BigInteger[])` of
`hash/siphash` stays, and the class itself calls `_sipRound$word(SipHashInstance, long[])`, a function of the module that
takes the object first. The calls that go there are those of a static method, and those on the object the caller itself
was called on, or on one it made (a `new`, or a variable that never holds anything else,
[#4225](https://github.com/Hawkynt/Polypiler/issues/4225)), neither of which is ever `null`, of a method no class of the module overrides. A Java class that extends the
translated one and overrides such a method is therefore not asked by the calls inside of it. A method that calls the one
it overrides has no copy, and neither has a constructor.

- A function that is one expression of its parameters, such as `xor(a, b)`, is written where it is called.
- The range of every expression is found in the order the function runs. A loop whose number of passes is known
  is followed pass by pass, up to 256 of them and 1,024 in all loops of a function: eight times `value << 8n | next` is
  a word, nine times is none. A loop that may end at every test, as `i < Math.min(seed.length, 8)`, and that writes a
  variable of BigInt is followed for 17 tests ([#3592](https://github.com/Hawkynt/Polypiler/issues/3592)): one over at
  most 16 bytes is at its end then.
- `+`, `-`, `*`, `&`, `|`, `^`, the complement, the negation and `<<` by 0 to 63 are computed modulo 2^64 where
  a mask or a conversion keeps the low bits alone. `>>`, `/`, `%` and comparisons need operands that are words.
- The count of a shift may be any `int` ([#3882](https://github.com/Hawkynt/Polypiler/issues/3882)): in
  `cut(s0 ^ (s0 >> BigInt(LBH)))` of `block/hpc`, where nothing bounds `LBH`, a word is shifted as a `long` for a count of
  0 to 63, to the other side for one of -63 to -1, as BigInt does it, and is 0 for any other one. The class gets a small
  method for that, `$shiftLeft` or `$shiftRight`. To the left that holds for the low 64 bits of any number, if the count
  is known not to be negative.
- `x >> k` needs the low 64 bits of `x` alone where nothing above them is wanted
  ([#3713](https://github.com/Hawkynt/Polypiler/issues/3713)): in `(x >> k) & 0xffn` for `k` up to 56, in a conversion to
  32 bits for `k` up to 32. The count must be known to stay below that, as `8 * (7 - i)` in a loop over 8 bytes does. The
  arithmetic, the shifts, the choices and the values behind an assignment between the shift and the mask hand on how
  many bits are wanted. `S64$word` of
  `block/darkcrypt-e2`, which takes its argument apart into bytes, is called with a `long`.
- A variable that is read by one of those, by a conversion to text or to a `double`, or by a place outside of the
  function, and that may be no word there, stays a `BigInteger`, and so does what is assigned to it.
- The value of an assignment that is used where it stands, as in `b = rot(b, 46, a += b)`, is read as the variable
  behind the assignment is ([#3723](https://github.com/Hawkynt/Polypiler/issues/3723)): under a mask or as a parameter that
  is a `long` its low 64 bits are enough, and `a` is a `long`. As a part of a number that is two `long` it is a `BigInteger`.
- An array or a list of which every element is a word is a `long[]`, or a list of `long`, when only variables of the
  module's functions, parameters of functions only the module calls and results of such functions hold it
  ([#3420](https://github.com/Hawkynt/Polypiler/issues/3420)). Places between which the program carries a reference
  are one group; one element that may be no word takes the group back. A function of at most 500 nodes that takes such
  an array has a copy as above: `swapMask64$word` of `hash/kupyna` takes its list as one of `long`.
- A field of BigInt that is no part of the interface of its class is a `long` when every number the module puts there is a
  word ([#3577](https://github.com/Hawkynt/Polypiler/issues/3577)): one that is private or internal in the source, or
  whose name begins with an underscore, as `_wState` of `random/romuquad`. Fields of one name are one, whatever class has
  them. Java code that reads such a field gets the 64 bits of the word, from 2^63 on a negative `long`.
- The number such a field has is followed from a store on, as that of a variable
  ([#3607](https://github.com/Hawkynt/Polypiler/issues/3607)): `_state` of `random/splitmix64`, which takes the bytes of
  its seed one after the other, is a word after each of the eight. It is forgotten where other code may write a field of
  that name: at a store into it through another object, at a call that writes it or of which nobody knows what it does,
  in a handler and behind a `finally`, and around each element of a collection.
- Such a field that also gets numbers which are no words is a `long` too when no read can tell, as a variable is
  ([#3611](https://github.com/Hawkynt/Polypiler/issues/3611)): the state of `random/xoshiro256plus`, which shifts `_s1`
  to the left without a mask, stores the low 64 bits. One read of the whole number, in whatever class, takes the field
  back, and with it those it is assigned from. Java code that reads the field gets the low 64 bits; one that the module
  writes and never reads stays a `BigInteger`.
- A number of which more than the low 64 bits are wanted, but no more than 128, is two `long`
  ([#3629](https://github.com/Hawkynt/Polypiler/issues/3629)): in `cut(a * b >> 64n)` the high half of the product of two
  words is `MulHighUnsigned64`, and `const p = a * b`, read as `cut(p)` and `cut(p >> 64n)`, is the variables `p$low` and
  `p$high`. `+`, `-`, `*`, `&`, `|`, `^`, the complement, the negation and `<<` are computed modulo 2^128, which the low 64
  bits of `x >> k` for `k` up to 64 are a part of whatever `x` is; for a larger `k`, and for a `>>` inside of `x`, the number
  shifted must be known to lie in `[0, 2^128)`. Every part has to be a word, a signed `long`, a constant or such a variable.
  One read of the whole number takes the variable back. Arrays and what a closure computes are never two `long`.
- `===`, `!==`, `<`, `<=`, `>` and `>=` of two such numbers, or of one and a word, a constant or a field, compare the high
  words, and the low ones where those are the same ([#3866](https://github.com/Hawkynt/Polypiler/issues/3866)). Both numbers
  have to be known to lie in `[0, 2^128)`; any other comparison reads the whole numbers.
- Such a number stays two `long` across the calls inside of the module
  ([#3645](https://github.com/Hawkynt/Polypiler/issues/3645)). The copy `<name>$word` takes a parameter of 128 bits as
  `<parameter>$low` and `<parameter>$high`, as `_permute` of `random/pcg` does, where every call gives it a pair. The JVM
  returns one value, so a function whose results lie in `[0, 2^128)` and are no words, as `_lcgStep` of
  `random/pcg64-dxsm`, is written where it is called, if it is only declarations and one `return` and has at most 60
  nodes; any other one gives a `BigInteger`. A field that stays a `BigInteger`, a public one for instance, is split into
  its two words where a pair is computed with it.
- A field of BigInt whose name is in capitals, as `MASK_128` of `random/pcg64-dxsm`, is taken for a constant
  ([#3645](https://github.com/Hawkynt/Polypiler/issues/3645)) where only the constructors write it, all end with the same
  constant in it, and nothing can read it before: the methods of the object use the number. The Java field stays, but these
  methods no longer read it, so a number Java code puts there changes nothing for them.
- An internal field that is read that way is two fields ([#3630](https://github.com/Hawkynt/Polypiler/issues/3630)):
  `_state` of `random/lehmer64` is `_state$low` and `_state$high`, both `public long`, which hold the number modulo 2^128.
  Every number the module stores there has to be computed as such a pair, and the object has to be in a variable, as
  `this` is, but where the low 64 bits are enough. What a field holds is known as the range of all numbers the module
  puts there, a word at least ([#3866](https://github.com/Hawkynt/Polypiler/issues/3866)): the components of
  `random/lfsr258` go up to 93 bits, and shifted to the left they still are below 2^128. A range that has grown eight
  times goes on in large steps.
  The field stays one `BigInteger` where a class cannot be declared anew (see the next point), where a closure needs more
  than its low 64 bits, and where a field `<name>$low` or `<name>$high` exists already.
- A global of the module that nothing writes and whose first value is a constant of BigInt, as the mask of 128 bits
  `MASK_128`, is written where it is read; the Java field stays, but the code no longer reads it. A sum, a difference, `&`,
  `|` or `<<` of constants, as `(1n << 128n) - 1n`, is a constant itself up to 256 bits.
- An array or a list of BigInt in such a field is a place of a group as one in a variable is
  ([#3588](https://github.com/Hawkynt/Polypiler/issues/3588)): `_state` of `random/xorshift1024star` is a `long[]`, and
  Java code that reads it gets the array itself. A method without a copy that gives the array away, a closure that uses
  it, or an array a caller gave keeps the whole group on `BigInteger`; so do the fields of a struct or a record and the
  field behind a property. The classes that name such a class are declared anew with it; where a struct, an interface or
  a generic instantiation names it, its fields stay.
- Other fields, globals and the parameters and results of exported functions and methods keep their
  `BigInteger` and `BigInteger[]`, because callers of the generated classes see them. What the module stores is known for each field and global by
  itself: a counter that goes over 64 bits says nothing of the state beside it. An array in a closure, in another
  collection or given to a method without a copy is not followed; what the module stores into any of those has to be a word
  everywhere, or nothing read back from them is taken as one.
- The conversion to `long` checks each number read from a field, a global or an array that is not followed, so one that
  a caller has put there and that is no word gives an `ArithmeticException`, not a wrong result. What a caller gives an
  exported function in an array is taken as any number, and gives the result it always gave.

`JvmWords.cs` rewrites the module, `JvmWords.Pairs.cs` computes in two `long`, `JvmWords.Copies.cs` makes the copies,
`JvmWordFields.cs` finds the fields that are a `long`, `JvmWords.Classes.cs` declares the classes anew whose fields hold
arrays of `long` or are two, `JvmWordFacts.cs` holds what is known of the module, and `JvmWordWalk.cs` walks over a function.
