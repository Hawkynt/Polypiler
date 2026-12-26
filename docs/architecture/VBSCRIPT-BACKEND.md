# The VBScript backend

**Status:** implemented for the VBScript 5.8 subset of the README support matrix
([#1133](https://github.com/Hawkynt/Polypiler/issues/1133)), with arrays shared by two holders
copied only where no run can tell ([#1772](https://github.com/Hawkynt/Polypiler/issues/1772)), also through a
collection or a field passed to an array parameter ([#1784](https://github.com/Hawkynt/Polypiler/issues/1784)),
and arrays that are aliased and changed shared through a holder ([#1785](https://github.com/Hawkynt/Polypiler/issues/1785)), also in a list or a map ([#1799](https://github.com/Hawkynt/Polypiler/issues/1799)),
checked by Microsoft's cscript and by Wine's. Related: [VBScript frontend](VBSCRIPT-FRONTEND.md).

The backend (`Polypiler.Core.Backends.VBScript`) writes a verified IR module as a standalone VBScript
5.8 script for Windows Script Host. The README support matrix lists what it emits. This page covers
the parts where VBScript's semantics differ from the IR's.

```mermaid
flowchart LR
  IR[IR module] --> L[Legalize: float and integer library helpers]
  L --> S[Shared arrays: classes of places, aliased and changed]
  S --> A[Array copies: the ones no run can tell from sharing]
  A --> W[Writer: .vbs text]
  W --> C[Check: refusals PLY2650-2652]
  W --> O[cscript oracle]
```

## An array two holders share

In the IR an array is a reference: two variables given one array hold the same array, and a change
through one is seen through the other. VBScript copies an array when it assigns it, returns it from a
function or stores it in a field. A plain `b = a` would therefore lose the sharing silently. Take
`var b = a; b[0] = 7; return a[0];`: the IR computes 7 and the script returned 0 (#1772).

The backend writes a VBScript array where no run can tell a copy from sharing, shares the arrays that
are aliased and changed through a holder object (see [Shared arrays](#shared-arrays)), and refuses the
remaining copies with `PLY2650`. The message names the array and the place it was assigned to, for
example `the array a assigned to b, which VBScript would copy where the IR shares it`
(`Writing/VBScriptEmitter.ArrayCopies.cs`).

The copies it checks are a declaration or assignment of a local, a store into a field, a global
initialized with another global's array, and a return. The value checked is a local, a global or a
field that holds an array, or a conditional between such values. The IR has no arrays of arrays, a
constant table is never a value, and a global array is never assigned. That leaves no other form.

An array that an expression makes (`ply_new_arr`, `Array(...)`, a call's result) has one owner, so it
is assigned as it is. The same holds for a copy whose source is a local of the function that is no
parameter and that no lambda captures, if the copy is either:

- **a move.** The block wrote the source earlier and reads it only between that write and the copy.
  After the copy, nothing reaches the array through the source. In a loop, each pass copies an array
  that the same pass has just made.
- **a reading copy into a local that no lambda captures.** Only the later statements of the same block
  read the target, and they only index it or take its length. They also only index or measure the
  source until the block gives the source another array. So neither the target nor the source changes
  the array while the copy is read.

A return hands over a local of the function that no lambda captures, because nothing reaches that
local after the return. A return of a parameter, a field, a global or a captured local is refused:
the caller would get a copy that the other holder does not see.

These rules are deliberately narrow and refuse some copies that no run could observe. They let
through the temporaries that the frontends and the legalization make, such as the array a `ReDim
Preserve` builds or the one a `For Each` walks. The VBScript fixtures translate as before. An array
parameter is still `ByRef`, which shares the caller's variable.

## An array in a collection, and a field passed to an array parameter

VBScript makes three more copies of an array (#1784):

- **A collection stores and lends copies.** A list or a map (`ply_List`, `ply_Map`) stores a copy of
  the array it is given, and `l(0)` gives back another copy.
- **A field passed `ByRef` is a temporary.** `F(o.items)` passes a copy, so the callee's element
  stores are lost. Wine's cscript confirms this.

An array of a collection that no run sees change is the same array to every run, and is stored and
lent as a VBScript array: one an expression makes, a local moved in, an element only indexed and
measured (`l(0)(1)`, `UBound(l(0))`), the element of a `For Each` that is only read, an element passed
to a parameter the callee only reads. Every other array of a list or a map is shared (#1799, below):
the elements of each type of list and map form one place, joined with every place an array moves to
or from. A field passed to a parameter of a function of the module is shared the same way (#1785).

What cannot share stays refused with `PLY2650`: a set, which keeps its arrays as keys; an array of a
collection that reaches a function value or another place that keeps a form of its own; and a field
passed to a function value, which VBScript passes as a temporary (`the array the field Items passed
to the parameter p of W` where the callee is not known).

## Shared arrays

An array that two places hold and one of them changes is shared through an object (#1785,
`Writing/VBScriptEmitter.SharedArrays.cs`). Before any function is written, the backend joins the
places an array moves between into classes: a local, a parameter, a global, a field of a class and
the result of a function. A declaration, an assignment, a field store, a return and an argument each
join their two places; a call chosen at run time joins the parameters and results of every method it
may run. The elements of each type of list and map are one more place: an array put into the collection joins it, and so does a place given an array the collection lends. A class is shared when both of these hold:

- **a copy into one of its places a run could tell from sharing**, by the rules above: `var b = a`
  where `a` is read later, a field given to a local, a parameter returned, a field passed to a
  parameter the callee changes, an array a local keeps put into a collection, an array a collection
  lends changed or given on;
- **an element of one of its arrays is stored**: `b[0] = 7`, `b[i]++`, `Array.Fill`, `Array.Copy`
  into it, or a pass to a function value or a parameter outside the class, which VBScript passes
  `ByRef`.

Every place of a shared class holds a `ply_Arr`, whose field `a` is the VBScript array, and is given
on with `Set`. Elements go through `At` and `Put`, which check the index as `ply_chk_idx` does, the
length through `Length`, and an array a class does not hold yet - one an expression makes - is wrapped
by `ply_share`. A shared parameter is `ByVal`, since the holder is a reference already. Reading a
shared array where VBScript wants an array, such as an argument of a helper, gives `holder.a`, a copy
that lives only as long as the read; an intrinsic that changes the array writes the copy back.

```vb
Set a = ply_share(ply_new_arr(2, 0))
Set b = a
Call b.Put(0, 7)
F = a.At(0)
```

Every other array stays a VBScript array: one that is aliased but never changed, since a copy no one
changes is the same array to every run, and one that is changed but never aliased. The fixtures and
goldens translate as before.

Some places keep a form of their own and join no class: a local a lambda captures, a parameter of a
lambda or of a function used as a value, a field of a structure, the element of a loop over a set or a
sequence, the result of an iterator or of an async function, an element of a set. A shared array
copied into one of them is refused with `PLY2650`, for example `the shared array b passed to a
function value`. A list or a map of a shared class stores the holder itself, so `l(0)` is the array
every place of the class sees.

## An optional of an array

An optional of an array is the array itself, or `Null` for none (#1756), so a place of an optional
array keeps a VBScript array of its own and joins no class: a local, a parameter, a global, a field
of a class and a function result of that type. Wrapping an array (`Some(a)`), unwrapping it (`o!`) and
`??` hand over a copy, which the backend checks by the rules for a plain array above (#1798):

- `o = Some(a)` after the block made `a` is a move and is written, as is `b = o!` that moves `o` on.
  A copy that is only indexed and measured afterwards, through `o!` too, is written. So is the return
  of `Some(a)` for an owned local `a`, and a parameter that only indexes and measures what it is
  given.
- `o = Some(a)` where `a` is read later is refused as `the array a assigned to o`, `b = o!` as `the
  array o assigned to b`, and `b = p ?? a` names each side. Returning `Some(p)`, `p!` or `p ?? a` for
  a parameter `p` is refused as `the array p assigned to the result`.
- An optional passed to a parameter that changes the array, or `o!` and `??` passed to one, is
  refused as `the array a passed to the parameter p of W`. The optional parameter is `ByVal`, and
  the unwrap is a temporary.
- The optional of a shared array is refused, and so is `p ?? a` for a shared `a`: `the shared array a
  assigned to b`.

`o!(i) = v` and `o!(i)++` store into `o` itself, after the unwrap's check for `Null`, since the unwrap
gives a copy. A store through the unwrap of anything but a local or a global is refused.

Sharing an optional array through a holder, as #1785 shares a plain one, is not done: an optional
place would have to hold a `ply_Arr` or `Nothing`.

## A variant that holds an array

Every VBScript array is a `Variant` already, so a variant of the IR's tag `Sequence` (#1839) is the
array itself: `IrVariantOf(Sequence, a)` writes `a`, and its payload writes the variant. Where the
frontend has not tested the tag, the payload is read after `If Not IsArray(...)`, which raises the
invalid cast. The payload of a local or a global is read where it lies, since a copy into a
temporary would take the stores into its elements.

VBScript's `VarType` of an array is 8204, which the IR does not know. In a module that makes a
`Sequence` variant, the tag is read through `ply_vtag`, which gives 257 for an array and `VarType`
otherwise. Other modules keep `VarType`.

The IR shares the array of a variant; VBScript copies it on every assignment. The frontend writes
the copies VBScript makes as copies in the IR, so the places that still share are the ones a
procedure is handed. A variant parameter whose array the procedure stores into, and which it never
gives another value, is `ByRef`: the caller's variable sees the stores, as it does in the source.

```vb
Sub SetFirst(ByRef a)
  If Not IsArray(a) Then Err.Raise vbObjectError + 1006, "InvalidCastException", "Specified cast is not valid."
  a(0) = CInt(9)
End Sub
```

## Evaluation order

The IR runs the operands of a node once each, from left to right
([#3396](https://github.com/Hawkynt/Polypiler/issues/3396)). A VBScript text does not always:

- **An index is written twice**, into `ply_chk_idx(a, i)` and into `a(i)`, and so are the operands of a
  few text operations (`Substring` without a length).
- **Part of an expression becomes statements** before the one it stands in: a step, a conditional, a
  check for `Nothing`. A text to its left runs after them.
- **VBScript reads a variable late.** In `F(g, Bump())` and in `g = Bump()` it reads the global `g`
  after `Bump` has changed it; Microsoft's and Wine's cscript agree.

Before it writes a node, the backend therefore evaluates an operand into a variable of its own where
one of these would show (`Writing/VBScriptEmitter.EvaluationOrder.cs`): a call written twice, a call
with statements to its right, and a read that an operand to its right changes.

```vb
ply_e1 = Next_v()
Call ply_chk_idx(a, ply_e1)
a(ply_e1) = 1
```

The value of a store is evaluated before its index is checked, as in .NET. A function that only
computes, one that stores into nothing but its own locals and calls only such functions, disturbs
nothing. An operand nothing disturbs is written where it stands. An array is held only where a call
gives it, as a copy of a variable's array would take the stores into it.

## Names that differ by case alone

VBScript ignores case, so `limit` and `LIMIT` are one name
([#3387](https://github.com/Hawkynt/Polypiler/issues/3387), `Writing/VBScriptEmitter.Names.cs`):

- **Members.** A member is found by name when the script runs, so it has the same name in every class
  that has it. A field avoids the fields of its base classes. A method avoids the fields and methods
  of its base classes, the fields of the classes derived from its own, and the methods of the
  interfaces those implement; a method of an interface avoids the fields of every class that
  implements it. A field `result` beside a method `Result` leaves the field its name, and the method
  is `Result_2`. A method that implements members of several names answers to each.
- **Locals.** A local avoids the functions, constants and globals its function uses: in
  `const limit = LIMIT` the local is `limit_2`. It keeps its name beside any other.

## An array an operation changes

VBScript passes a variable `ByRef`, and anything else - `o.items`, the cell of a captured variable, the
buffer of a viewed one - as a temporary. An operation that changes an array (`Array.Fill`,
`Array.Clear`, the target of `Array.Copy`, a store of a number's bytes) on such an array therefore
goes through a variable that is written back afterwards ([#3381](https://github.com/Hawkynt/Polypiler/issues/3381)):

```vb
ply_a1 = ply_o1.Items
Call ply_arr_fill(ply_a1, 4)
ply_o1.Items = ply_a1
```

The array of a conditional, `Array.Fill(c ? a : b, v)`, is a copy too, so the arrays it chooses
between are shared.

A view of an array gives the array a buffer of its own (`ply_buf_wrap`), and the variable joins no
class of shared arrays. A view made only to be filled, `a.AsSpan(1, 2).Fill(v)` or `a.fill(v)` of
JavaScript, needs neither: `Call ply_arr_fill_part(a, 1, 2, v)` checks the part and fills the array in
place, and the fill counts as a store, so an array filled and held twice is shared. A count of `Null`
is the rest of the array. The IR checks the part before it evaluates the value, so where the value is
more than a constant or a variable, `ply_part_len` checks it first.

## Integers past 2^53

VBScript has no integer of 64 bits: its `Long` has 32 and a `Double` holds integers up to 2^53 exactly.
`bigint` ([#3499](https://github.com/Hawkynt/Polypiler/issues/3499)), `i64` and `u64`
([#3504](https://github.com/Hawkynt/Polypiler/issues/3504)) therefore share one form
(`VBScriptEmitter.BigIntegers.cs`, `VBScriptBigHelpers.cs`):

| Magnitude | Form |
| --- | --- |
| at most 2^53 - 1 | a number |
| beyond it | an array: the sign 1 or -1, then limbs of 24 bits from the lowest, the last not 0; 2^64 - 1 is `Array(1, 16777215, 16777215, 65535)` |

One value has one form, and `IsArray` tells the two apart. VBScript copies an array on assignment, so a
value needs no `Set` and no copy rule. The product of two limbs and their carries fits a `Double`.

| IR | VBScript |
| --- | --- |
| a constant past 2^53 - 1 | a variable of the script, set once at the start of `ply_init` |
| `+`, `-`, `*` | `ply_big_add`, `ply_big_sub`, `ply_big_mul`: the operator of `Double` where its result is exact, else limbs |
| `Divide`, `Remainder` | `ply_big_div`, `ply_big_rem`, truncating (Knuth, algorithm D) |
| `And`, `Or`, `Xor`, `Not` | `ply_big_and`, `ply_big_or`, `ply_big_xor` on the infinite two's complement; `-1 - x` |
| `<<`, `>>` | `ply_big_shl`, `ply_big_shr`; the count of a 64-bit shift `And 63` |
| comparisons | `ply_big_cmp(a, b) < 0` |
| wrapping to 64 bits | `ply_i64`, `ply_u64` around the operation |
| the checked operators and trapping conversions | `ply_big_fit64` for 64 bits, `OverflowException` outside the type |
| rotations of 64 bits | `ply_big_rotl64` on the halves of 32 bits |
| to `f64` | `ply_big_dbl`, to nearest, ties to even; past the largest `Double` VBScript's own overflow, error 6 |
| from floating point to 64 bits | `ply_big_f2l`, saturating or trapping |
| text | `ply_big_text(x, 10)`, every digit; `CStr` writes an exponent from 10^15 on |
| `switch` on 64 bits | `Select Case` on the digits |
| a search in a list | `ply_big_index`, which compares values |

A load or store of 8 bytes at once (`LoadLittle` of `u64`) is refused with `PLY2652`. A map or a set keyed
by 64-bit integers takes keys up to 2^53 - 1; a larger one raises cscript's type mismatch, error 13.

## The bits of a floating-point number

VBScript has no cast between a number and its bits
([#3550](https://github.com/Hawkynt/Polypiler/issues/3550)), which the portable logarithms,
exponentials and powers of the IR library need. `VBScriptFloatBitHelpers.cs` takes the exponent and the
significand apart. `Log` only estimates the exponent, and the significand corrects it; every other step
is a product or a quotient with a power of two, and exact.

| IR | VBScript |
| --- | --- |
| `FloatBits` of `f64`, of `f32` | `ply_f64_bits(x)`, a 64-bit integer in the form above; `ply_f32_bits(x)`, a `Long` |
| `BitsFloat` to `f64`, to `f32` | `ply_bits_f64(b)`, `ply_bits_f32(b)` |

| Number | What the script does |
| --- | --- |
| a NaN pattern | raises `OverflowException`, as every NaN does |
| an infinity | its number is the largest `Double` of its sign. The 64 bits of that are the largest `Double`'s; the 32 bits are the infinity's, since every number from 2^128 on is one |
| -0 | keeps its sign bit under Microsoft's cscript, which writes it `-0`; Wine's does not tell it from 0 |

## Text

| IR | VBScript |
| --- | --- |
| `RegexTest(s, p, f)` ([#3379](https://github.com/Hawkynt/Polypiler/issues/3379)) | `ply_rx1.Test(s)`, one `RegExp` of the script for each pattern and flags, made at the start of `ply_init`. The pattern is .NET's form of it, which writes every set of characters out, with `$` for `\z`; so nothing depends on VBScript's `\s`, `.` or `IgnoreCase`, and without `MultiLine` its `$` is the end of the text alone |
| `ParseIntEcma(s, r)` ([#3380](https://github.com/Hawkynt/Polypiler/issues/3380)) | `ply_parse_int(s, r, False)`, the radix 0 for none. Digits are summed in a `Double` up to 2^53; past it the radixes 2, 4, 8, 10, 16 and 32 give the nearest `Double` from an exact integer in limbs of 24 bits, and any other sums runs of digits as V8 does (BSD-3-Clause, `NumberTextOperations`) |
| `ToInt32` or `ToUint32` of it | the same with `True`: a NaN is 0 there |
| `StrTrim`, `StrTrimStart`, `StrTrimEnd` of `(s, set)` ([#3388](https://github.com/Hawkynt/Polypiler/issues/3388)) | `ply_str_trim(s, 0, ecma)`, with 1 for the start and 2 for the end alone; `ecma` is `True` for the white space of ECMA-262, which holds U+FEFF, and `False` for .NET's, which holds U+0085. VBScript's own `Trim` takes off U+0020 alone |

VBScript has no NaN. Where `parseInt` gives one - no digit, or a radix outside 2 to 36 - the script
raises `OverflowException`, as a checked conversion of the NaN to an integer does, and never goes on
with a wrong number: `isNaN(parseInt(s))` stops there. A number past the largest `Double` is
VBScript's own overflow, error 6.

A NaN written in the source is `ply_nan()`, which raises the same error where it is reached
([#3389](https://github.com/Hawkynt/Polypiler/issues/3389)); one in a constant of the module is refused
with `PLY2650`, since the script would stop before it began. JavaScript reads a NaN where an array has
no element, `c ? a[i] : NaN` in the IR, and mostly turns it into an ordinary value at once; the script
writes that value: 0 under `ToInt32` and `ToUint32`, and for a comparison with a constant or a variable
`c ? a[i] < b : False`, with `True` for `<>`. An infinity is the largest `Double` of its
sign, `1.7976931348623157E+308`: every other number compares with it as with the infinity, which is
what a search for a minimum needs. Arithmetic on it and its text are those of that number
([#3557](https://github.com/Hawkynt/Polypiler/issues/3557)).
