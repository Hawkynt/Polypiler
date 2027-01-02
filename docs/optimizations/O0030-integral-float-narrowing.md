# O0030 — Narrow f64 values proven integral to integer types

<!-- status: implemented (prototype) -->
> **Status: implemented (prototype), the expression trees, the webs of variables, the calls and the constant fields.** `IrIntegralFloats` (shared IR) computes an integral `f64` expression tree converted to an integer or compared as integers ([#2603](https://github.com/Hawkynt/Polypiler/issues/2603)), makes the `f64` variables of a function that only integral trees write integers, and gives a function of integral results an integer copy for the calls that pass integral trees ([#264](https://github.com/Hawkynt/Polypiler/issues/264)), and knows the ranges of the counters of loops, exact quotients and ECMA-262's `ToInt32` ([#2672](https://github.com/Hawkynt/Polypiler/issues/2672)). The legalizations of Python (with Python's integers) and of C#, Rust, Perl ([#2673](https://github.com/Hawkynt/Polypiler/issues/2673)), the JVM ([#3018](https://github.com/Hawkynt/Polypiler/issues/3018)) and C++ ([#3480](https://github.com/Hawkynt/Polypiler/issues/3480)), all five with `i64`: the 32-bit or 64-bit integer that holds each interval, run it, C#, Rust, the JVM and C++ once more over the library helpers their legalizations add. Switched off with `--disable-opt O0030`, off at `--opt none`.

## What runs today

A conversion of an `f64` expression to an integer, `ToInt32` and `ToUint32` among them, or a
comparison of two `f64` expressions, is computed with integers when it is an integral tree. Its
leaves are integers of at most 32 bits made floats, or constants without a fraction. Its nodes are
`+`, `-`, `*`, negation, a remainder whose divisor interval excludes 0, and a division by a constant
integer that divides every value of the dividend. Interval arithmetic must keep every value of the tree, partial results
included, inside `±2^53`. Python computes the tree with its own integers, which need no mask; the IR
function takes `i64` as well. The remainder of doubles has the sign of the dividend, as the IR's integer
remainder does. The one thing integers lose is the sign of a zero, and it is never seen: the tree is
only converted to an integer or compared. The conversion keeps its contract. A conversion whose value
range always fits the type, a saturation or `ToInt32`, converts alike under every contract: with
machine integers it becomes a wrap, which costs nothing, with Python's integers a check, one
comparison where a wrap costs a mask (`((x & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000`). Any other
saturation stays a float's; any other `ToInt32` or `ToUint32` is a wrap.

```python
# before: darkcrypt-iraqi's index j * 16 + col, where j and col are integers
_ply_f2i_trap(float(j) * 16.0 + float(col), -2147483648, 2147483647)
# after
_ply_checked(j * 16 + col, -2147483648, 2147483647)
```

The tree is left as it is when:

- a range reaches 2^53;
- a constant has a fraction, or is infinite or NaN;
- it contains a division by anything other than a constant that leaves no remainder;
- a remainder's divisor may be 0;
- a leaf is a 64-bit integer other than a loop counter of known range, an `f32` or an `f64` variable
  outside the webs below;
- it is a leaf alone, unless it is an integer made a float and converted back to a type that holds it
  (which is the integer itself) or compared with another such leaf;
- its result stays a float.

### The webs of variables

An `f64` variable that only its declaration and its assignments write, each with an integral tree,
holds the integers of the interval those values give one another. The intervals are found to a fixed
point; a variable still growing after 16 rounds, or one with a value that is no integral tree, leaves
the web and the rest settle again. So does a variable read where no integral tree takes it: every read
must reach, through `+`, `-`, `*`, a remainder, a negation or a choice, a conversion to an integer, a
comparison with another integral tree, or the value of a variable of the web. A read as a float would
gain nothing and cost a conversion; it would also see the sign of a zero, which the integers lose. A
variable of the web becomes an integer: Python's integer, or with `i64` the `i32` or `i64` holding its
interval, under its own name, or where the function has that integer variable already - Keccak's
lane index `i = 2 * x` beside the `i32` counter `i` of another loop - under the name with the first number
from 2 up that the function has nowhere, `i2` ([#3344](https://github.com/Hawkynt/Polypiler/issues/3344)). Each read becomes the integer made a float, each write the integer of its tree, and the trees
that read it know its interval. A variable stepped, bound, passed by reference, captured by a lambda,
iterated over, taken the address of or bound anew each iteration stays a float.

```python
# before: p = (a * 5) % 17, then p = (p + 1) % 17 in a loop, and (int)(p * 2 + 1)
p: float = _ply_fmod(5.0 * float(a), 17.0)
# after: p in [-16, 16]
p: int = _ply_big_rem(5 * a, 17)
```

### The calls

The integers lose the sign of a zero, which a call may see. `-0.0` comes of a constant `-0.0`, a
negation of what may be zero, a product of what may be zero with what may be negative or of what may
be `-0.0`, a remainder of a dividend that may be negative, and a sum of two negative zeros.

A function returning `f64`, whose `f64` parameters it never writes, gains a copy that takes and returns
integers when every result is an integral tree. A method qualifies only if it is not virtual and does
not read its receiver. The calls of the function whose `f64` arguments are integral trees call the
copy, and the copy's parameters hold the union of those arguments' intervals. A method call on the
caller's own receiver qualifies too, the receiver being dropped. The function itself stays for every
other caller, the public signature included. The function is left without a copy when it names itself,
is referenced or called otherwise than directly, or reads a parameter that may be `-0.0` where the sign
is seen. A copy whose result may be `-0.0` is called only where the sign is unseen.

```python
# before: panama's a(i) = a[((i)*13+16) % 17], with JavaScript's numbers
self.a[_ply_index(_ply_f2i_trap(self.a_index(float(i) + 9.0), -2147483648, 2147483647))]
# after
self.a[_ply_index(((_panama_core__a_index_integral(i + 9) & 0xFFFFFFFF) ^ 0x80000000) - 0x80000000)]

def _panama_core__a_index_integral(i: int) -> int:
    return _ply_big_rem(i * 13 + 16, 17)
```

A call whose argument is the float result of another call is proven on that argument as written, so it
keeps the float function.

### Loop counters and exact quotients

An integer variable that only constants and the steps of its loops write has a range of its own,
which the leaves made of it take instead of their type's. A step is `i = i + c`, `i = c + i`,
`i = i - c` with `c > 0`, `i++` or `i--`, and it is either the last statement of a `while` or a
statement of the step of a `for`. Its loop's condition compares the variable with a bound (`<`,
`<=`, `>`, `>=`, either side): a constant, or any value of the variable's type. The step must be the
loop's only write of the variable. The values then run from the least constant written to the bound
plus the step (going up), or from the bound minus the step to the largest constant (going down). A
JavaScript `for (let i = 0; i < 17; i++)` is such a loop, declared anew in each block that has one.
The range stays its type's when the steps go both ways, when the last value could wrap, or when the
variable is written anywhere else, stepped inside an expression, captured by a lambda, iterated
over, bound, passed by reference or taken the address of.

A division is a node when its divisor is a constant integer other than 0 that divides every value of
the dividend. Each tree is a multiple of a known number: a constant of itself, a sum of what both
operands share, a product of both, a remainder or quotient by a constant of what it keeps. A product
of `x` and `x ± k`, for an odd `k`, is even, as one of two numbers next to each other is. So
`pos * (pos + 1) / 2` is integral and `x * 3 / 2` is not. A quotient may be `-0.0` where its dividend
may be, or, by a negative divisor, where the dividend may be zero.

A variable of a web passed as it is to a call of a function or a method of the module may be an integer
too, when it cannot be `-0.0` and the callee gains an integer copy: the call becomes one of the copy. Where
the callee gains none, or is no function of the module, the variable stays a float, for it would only be
made a float again at the call; the lowering runs again without the callees that gained no copy, so a
second lowering of its result finds nothing more to do.

```python
# before: panama's pi step, for (let i = 0; i < 17; i++)
pos: float = _ply_fmod(5.0 * float(i), 17.0)
rotation: float = _ply_fmod(_ply_fdiv(pos * (pos + 1.0), 2.0), 32.0)
_t28: float = self.a_index(pos)
_t29: int = _rot_l32(gamma, _ply_to_int32(rotation))
# after: i in [0, 17], so pos in [0, 16] is never -0.0
pos: int = _ply_big_rem(5 * i, 17)
rotation: int = _ply_big_rem(_ply_big_div(pos * (pos + 1), 2), 32)
_t28: int = _panama_core__a_index_integral(pos)
_t29: int = _rot_l32(gamma, _ply_checked(rotation, -2147483648, 2147483647))
```

panama's 12 KATs on Python take 6.44 s of CPU before and 5.65 s after (the least of six runs).

`IrIntegralFloatsTests` compares the interpreter on the floats and on both integer forms over the
edges of `i32` and `u32`, the webs, the copies and the negative zeros included. In the Cipher corpus, darkcrypt-iraqi's KATs take 7.8 s of CPU before and
5.3 s after. In panama, the index function's integer copy replaces the float function at 14 calls.

### Counters a condition bounds

A step such as `i += 2` grows without end when nobody looks at the condition of its loop. `FloatCounters`
(`Polypiler.Core.Optimize/Target`, [#3593](https://github.com/Hawkynt/Polypiler/issues/3593)) looks: it follows the
statements of a function, keeps the interval of each variable at each point and narrows it by the comparisons in the
branch they choose. An `f64` variable whose every write is bounded, and that a conversion to an integer reads, becomes
an `i32` or an `i64`. It is for every backend with integers of 32 and 64 bits; C++ and the JVM run it in front of
`IntegralFloatNarrowing`; both are switched off as O0030. A counter of 64 bits steps in `i64` even where its
condition shows an `i32`, so that a loop still ends with the step of its counter.

```text
let i: f64 = f64(n) - 1.0; while (i >= 0.0) { …; i = i - 1.0 }        before
let i: i64 = i64(n) - 1;   while (i >= 0)   { …; i = i - 1 }          after
```

`Math.min` and `Math.max` of whole numbers are whole ([#3701](https://github.com/Hawkynt/Polypiler/issues/3701)): the
smaller of two integers bounds the counter below it, and is itself an integer where a counter it is compared with is one.
Of a number that may be a fraction, `-0` or `NaN` it stays the minimum of doubles.

```text
let limit: f64 = min(f64(n), f64(m) - f64(at)); while (i < limit) { …; i = i + 1.0 }                        before
let limit: i64 = min(i64(n), i64(m) - i64(at)); while (i < limit) { …; i = i + 1 }                          after
```

A variable that no conversion reads is an integer too when it is only compared with whole numbers, or copied to one of
its kind ([#3905](https://github.com/Hawkynt/Polypiler/issues/3905)): the bound of a search, or a counter of passes. It must
not cost a conversion: one that is read as a double anywhere, or takes a value computed as one, stays a double.

```text
let start: f64 = max(0.0, f64(n) - 3.0); while (f64(k) >= start) { … }                                      before
let start: i64 = max(0, i64(n) - 3);     while (i64(k) >= start) { … }                                      after
```

An access that did not trap bounds its index like a condition ([#3907](https://github.com/Hawkynt/Polypiler/issues/3907)):
behind `data[p + 15]` the position is at most 2^31 - 17, so a step of 16 leaves an `i32`, though the loop only counts what
is left. So does a conversion that traps. An access on one way of a branch, inside a `try`, or one that gives a value for
an index outside the array, bounds nothing behind it.

```text
let p: f64 = 0.0; while (left > 16.0) { … data[trap i32(p + 15.0)] …; p = p + 16.0; left = left - 16.0 }     before
let p: i32 = 0;   while (left > 16)   { … data[p + 15] …;             p = p + 16;   left = left - 16 }       after
```

The passes of a loop bound what each of them adds to ([#3951](https://github.com/Hawkynt/Polypiler/issues/3951)). The walk
keeps what the pass at hand has added to every variable the loop steps. One that begins at 2^31 - 1 at most, loses 16 or
more in each pass and is above 16 behind the test allows 2^27 - 2 passes in front of the last one, so another one that
begins at 0 and gains 16 a pass stays an `i32`, though no access or condition names it. The ways through a pass join,
`continue` among them, and an inner loop adds to the outer pass what its own passes add. A pass that may take
nothing away, a variable written in another way, inside a `try` or by a sum that may wrap or be rounded, counts nothing.

```text
let p: f64 = 0.0; while (left > 16) { … inside(p + f64(i)) ? data[…] : 0 …; p = p + 16.0; left = left - 16 }   before
let p: i32 = 0;   while (left > 16) { … inside(p + i) ? data[…] : 0 …;      p = p + 16;   left = left - 16 }   after
```

The integer has the name of the double. Where the function has an integer of that name, as of two loops over `i`, it is
`i2` ([#3956](https://github.com/Hawkynt/Polypiler/issues/3956)).

### Whole numbers across calls

A backend may ask `FloatCounters` to follow the calls of the module as well
([#3957](https://github.com/Hawkynt/Polypiler/issues/3957), `FloatCounters.Calls.cs`); the JVM does. It follows the functions
that nothing but a call in the body of a function names: not a public one, a member of a class, one with defaults, a
function value, or one a lambda, the initial value of a global or a library calls. A parameter of such a function holds what
the calls that run pass, a result what the returns give. Both are found together, from nothing to a fixed point over the
module, so a recursion that counts down is bounded by its first call; what is behind a call that never returns never runs.

A parameter or result that is an `f64` becomes an integer under the rules for a variable: every value is a whole number
below 2^53, and a conversion or a comparison reads it, on either side of a call or behind further ones. One that is only
compared stays an `f64` where an argument is computed as a double or the integer would be made a double again. One caller
that passes a fraction, a `NaN` or a `-0` keeps the double for all. A result that has to stay an `f64`, such as a remainder
that may be `-0`, asks nothing of the parameters it is computed from: `IrIntegralFloats` may still copy the whole function
with integers. A module that takes more than 2,000,000 visits is lowered function by function.

```text
fn sum(a, n: f64) { …; while (f64(i) < n) … }    sum(t, f64(length(t)) - 1.0)      before
fn sum(a, n: i32) { …; while (i < n) … }         sum(t, length(t) - 1)             after
```

The backend may name fields that nobody but the module writes as well
([#3987](https://github.com/Hawkynt/Polypiler/issues/3987), `FloatCounters.Fields.cs`). A field holds a zero, as in a new
object, or what the stores of the module write, whichever object they write to; the fixed point finds these values with
those of the calls. The field keeps its type. Where the module converts or compares the `f64` it reads, it computes with the
integer that is. A store in a lambda, or a reference to the field, leaves it as it was.

An interval also knows a number that divides its values: 16, 24 and 32 are multiples of 8, and a position that starts at 0
and goes in steps of 4 is one of 4. So the quotient by a constant above zero is whole where the constant divides that number.

```text
self.RATE_WORDS = f64(config.RATE_BYTES) / 4.0      // 0, 4, 6 or 8
while (f64(i) < self.RATE_WORDS / 2.0)              before
while (i < i32(self.RATE_WORDS) / 2)                after
```

### On the JVM

`JvmEmitter.Legalize` runs the pass with `i64`, before the floats are legalized and once more over the helpers of
the library, so that a second legalization changes nothing. An index whose range is proven is converted by `l2i`;
any other by `Math.toIntExact`, which throws the `ArithmeticException` of the check on the double. What may show
the sign of a zero, has a fraction or may reach 2^53 stays a `double`.

```text
// sha256.js, block[i * 4] in the loop for (let i = 0; i < 16; i++), before
iload_3; i2d; ldc2_w 4.0d; dmul; dstore 39
dload 39; invokestatic Double.isNaN; ifne trap
dload 39; ldc2_w -2.147483649E9d; dcmpg; ifle trap
dload 39; ldc2_w 2.147483648E9d; dcmpl; ifge trap; goto ok
ok: dload 39; d2i; baload
// after
iload_3; i2l; ldc2_w 4l; lmul; l2i; baload
```

The block function of `hash/sha256.js` does 134 MB/s of CPU time after and 74 MB/s before (jdk 27, the best of 12
rounds of 100,000 blocks).

In front of it runs `FloatCounters`, which reads conditions ([#3198](https://github.com/Hawkynt/Polypiler/issues/3198),
[#3598](https://github.com/Hawkynt/Polypiler/issues/3598)). It follows the statements of a function and keeps the
interval of each variable at each point. A comparison narrows the variables on both sides of it in the branch it
chooses, through `v + c`, `v - c` and conversions that keep the value. The interval at the head of a loop is a fixed
point: a bound that grows goes to 2^31 - 1, a little above 2^31, 2^40 and then none, and is narrowed as far as another
pass confirms. Behind an exception nothing is known of what the statements in front of it wrote. An `f64` variable whose
every write is bounded, and that a conversion to an integer reads, becomes an `int` or a `long`; a read a test keeps
below 2^31 is an `int` again. A variable a closure captures stays a `double`, as does a position only the number of
passes bounds and a value that may be `-0`.

```text
// while (p < s.length && t < 1000) { t = (t * 7 + (s[p] | 0)) | 0; p += 2; }, the read of s[p], before
aload_1; arraylength; dload_3; d2i; invokestatic Integer.compareUnsigned; ifle; dload_3; d2i; i2d; dload_3; dcmpl; ifne; aload_1; dload_3; d2i; iaload
// after: p is a long, since it may pass the largest int by one
aload_1; arraylength; lload_3; l2i; invokestatic Integer.compareUnsigned; ifle; aload_1; lload_3; l2i; iaload
```

In front of that pass, a call of a function whose whole body returns its one `f64` parameter converted to an integer,
such as `function ToUint32(value) { return value >>> 0; }`, is that conversion
([#3460](https://github.com/Hawkynt/Polypiler/issues/3460), `JvmConversionCalls.cs`), so that both passes see that the sum
it is given, or the variable that holds the sum, is converted. The argument has to be a tree of integers of at most 32 bits,
whole constants and variables that stays below 2^53. Every other call stays, among them one of a product a double rounds.

```text
// ToUint32(a + b) of two unsigned words, before
iload_0; i2l; ldc2_w 4294967295l; land; l2d; iload_1; i2l; ldc2_w 4294967295l; land; l2d; dadd; invokestatic ToUint32
// after
iload_0; iload_1; iadd
```

An element that may be out of bounds is `undefined` in JavaScript and a NaN in a sum: `(a + k[i]) | 0` converts
`a + (inside ? k[i] : NaN)`. `ToInt32` and `ToUint32` give 0 for a NaN, and `+`, `-`, `*`, a negation and a remainder of one
are one, so between those two passes such a conversion becomes `ToInt32(a + (inside ? k[i] : (m := 0))) & m`, with an `m` that
is -1 in front of the statement ([#3463](https://github.com/Hawkynt/Polypiler/issues/3463), `JvmMissingElements.cs`). No operand
is evaluated at another place, so the order of effects and traps stays. An element converted without a sum is
`inside ? k[i] : 0`. The tree has to be one of whole numbers below 2^53 as above. A NaN that is no side of a choice, a
conversion that traps or saturates, the body of a lambda and a sum handed to a base constructor stay as they are.

```text
// ToUint32(i + K[i]), before
iload_1; i2d; …; ifle; getstatic K; iload_1; iaload; i2l; ldc2_w 4294967295l; land; l2d; goto; ldc2_w NaNd; dadd; invokestatic ToUint32
// after
iconst_m1; istore_2; iload_1; …; ifle; getstatic K; iload_1; iaload; goto; iconst_0; …; istore_2; …; iadd; iload_2; iand
```

Java code may give a public method any number, so its signature stays. The calls inside the module go to a copy of it,
`<name>$whole`, where that takes or gives an integer in place of a `double`
([#3957](https://github.com/Hawkynt/Polypiler/issues/3957), `JvmWholeCopies.cs`). A static method has one, and one that no
class overrides, called on the caller's own object or on one the caller made: `new Finder(n).at(p)`, or a variable that every
declaration gives a `new` and nothing else writes ([#4225](https://github.com/Hawkynt/Polypiler/issues/4225)). Any other object
may be `null`, which java checks where it calls the method itself. Where the calls on objects others made give a method fractions, its copy is there for
the calls of the class itself alone. A constructor, a method that calls its base class and a
function of more than 500 nodes have none. What a public method calls with numbers of others has a copy too, so that those numbers do not
reach the calls of the module.

```text
// sundae-gift: the calls of sundaeGiftAeadMac inside the module, before
i2d; invokestatic sundaeGiftAeadMac:(LGIFT128KeySchedule;[B[BI[BD)V
// after
i2l; invokestatic sundaeGiftAeadMac$whole:(LGIFT128KeySchedule;[B[BI[BJ)V
```

The fields it follows ([#3987](https://github.com/Hawkynt/Polypiler/issues/3987)) are those of classes that are private or
read-only, and those whose names are words in capitals, as JavaScript marks a constant. The class file has them as public
fields of the type they had; Java code that writes another number to one of them gets the whole part of it where the module
expects an integer. A name with a single capital letter, such as `X`, may be a coordinate and is not followed, nor is a
property or a field of a record.

It also follows the fields of a class of which the module only ever sees objects it has made itself
([#4244](https://github.com/Hawkynt/Polypiler/issues/4244), `JvmOwnObjects.cs`), such as the match a finder returns:
`const m = finder.find(p); p += m.length;`. Java code gets such an object only when the module is done with it, so what it
writes there is never read. No field, global, array, lambda or generator holds one, no public function and no method takes
one, and the class has no base, no derived class, no interface, no property and no instance method. What a `new` passes to a
constructor that stores it as it is counts as stored, and what a function only others call puts into an object it only
returns does not: that number goes back to them.

```text
// xpress: the call of findMatch in compressChunk, before
invokevirtual HashChainMatchFinder.findMatch:(Lxpress$ByteList;DIII)LXpressMatch;
// after
invokestatic findMatch$whole:(LHashChainMatchFinder;Lxpress$ByteList;IIII)LXpressMatch;
```

## What it does

JavaScript numerics arrive as doubles. [#255](https://github.com/Hawkynt/Polypiler/issues/255) types single operations whose operands are proven
integers, but a loop-carried accumulator — `a = (a + data[i]) % 65521` in Adler-32 — is one web of `f64`
values joined by a phi: unless the whole web changes type together it stays floating point, and so does
everything computed from it. The same happens to C# or Python code that keeps counters in `double`, and to
typed IL that reaches the frontend already as `f64`. An IEEE double represents every integer of magnitude
below 2^53 exactly, so within that range integer arithmetic is the same arithmetic — if the range is
proven. PRD §4.4 (semantic type vs execution width), §4.8 (operation/type narrowing), §8 P2.

## Example

### Before

```
// facts: %byte : u8; %a in [0, 65520] integral (loop invariant proven by range analysis)
head:
  %a  = Phi.f64 [pre: 1.0], [body: %a2]
  ...
body:
  %bf = IntToFloat.f64 %byte
  %t  = Add.f64 %a, %bf
  %a2 = FRem.f64 %t, 65521.0
  Br head
exit:
  %r  = FloatToInt.i32[wrap] %a
```

### After

```
head:
  %a  = Phi.u32 [pre: 1], [body: %a2]
  ...
body:
  %bz = ZExt.u32 %byte
  %t  = Add.u32[wrap] %a, %bz                  // range [0, 65775]: no wrap possible
  %a2 = URem.u32 %t, 65521
  Br head
exit:
  %r  = BitCast.i32 %a                         // value below 2^31: same number
```

### In Go

`GoEmitter.Legalize` runs the pass with `i64`, before the floats are legalized and once more over the
helpers of the library ([#3097](https://github.com/Hawkynt/Polypiler/issues/3097)). The backend writes a
sum, difference or product of 64 bits that is wrapped to 32 on 32 bits, as Go's arithmetic wraps.

```go
// sha256.js, the message schedule, before
w[t] = add32(t9, add32(w[plyFloatToInt32Checked(float64(t)-7.0)], s1))
// after
w[t] = add32(t6, add32(w[t-7], s1))
```

`GoFloatCounters` runs in front of it ([#3121](https://github.com/Hawkynt/Polypiler/issues/3121)) and makes the
`f64` counters of loops integers, which the webs above give up because their steps grow without end. In the loop,
up to its step, the condition narrows the interval of the counter; so does the left side of `&&` for the right
one. A step by a constant moves what the condition says ([#3538](https://github.com/Hawkynt/Polypiler/issues/3538)):
behind `n++`, `n <= 7` is `n <= 8`, and in a statement whose expressions step `n` twice it is `n <= 9`. Any other write
ends it, as do a write in a block or a block value of the statement and a step in the condition of an inner loop. A
counter that may be `-0`, that a closure captures, or whose bound has no interval stays a float. A comparison the
intervals decide is its answer.

A position moved by steps in a loop that bounds another variable is an integer too
([#3135](https://github.com/Hawkynt/Polypiler/issues/3135)): `keyIndex++` in `for (let round = 0; round < 24; round++)`.
A loop whose counter goes towards its bound by a constant in every pass, and is written nowhere else in it, runs a
known number of times at most. Every step counts as often as the product of the passes of the loops between it and
the declaration of its variable; the sum must stay inside `±2^53`. A `while` with `continue`, a `do`, a counter
that may wrap around or that a closure sees, and a step in the condition of a loop bound nothing. A position no
conversion to an integer reads stays a float. One that is read through a copy is an integer, and so is the copy
([#3538](https://github.com/Hawkynt/Polypiler/issues/3538)): `t = p; p++; a[t]`, also where an expression makes it,
`a[t = p++]`.

The condition may be one of a sum ([#4219](https://github.com/Hawkynt/Polypiler/issues/4219)): `pos + rate <= n` is
`pos <= n - rate`, `n - pos >= rate` is `pos <= n - rate`. The step bounds the position from below, so the `rate` must not
be negative: an integer variable that only declarations and assignments write holds one of the values written, followed
through three such variables. A parameter, a field and a variable that is stepped or referred to may hold any value of
their type; a position stepped by one of these is an integer only where the pass checks it. What the checks at the end
of both arms of an `if` have in common holds behind it.

```go
// spook.js, before
for float64(len(ad))-offset >= float64(rate) {
	t := (*state)[i]
	(*state)[i] = t ^ ad[plyFloatToInt32Checked(offset+float64(i))]
// after
for int64(len(ad))-offset >= int64(rate) {
	(*state)[i] ^= ad[offset+int64(i)]
```

It may begin at a constant of the module, or at a global that no function writes, steps or refers to and no caller of
the package can write: that is its number, computed from its initializer (numbers, other such globals, `+ - * / %`,
`Math.floor`, `Math.trunc`). A tree of such numbers converted to an integer is written as the integer.

A variable that is an integer from the start has an interval too
([#4367](https://github.com/Hawkynt/Polypiler/issues/4367)), found the same way, and keeps its type: `f64(i) * 65536`
with `i` counted in an `i32` from 0 is no more negative than with `i` counted in an `f64`. An integer wraps around where a
double goes on, so a variable that a step may take out of its type is not known, and a condition outlives a step
only on the side the wrapped number falls on: `i <= k` is `i <= k + 1` behind `i++`, `i >= 0` is nothing.

```go
// twofish.js, before
k := rOUNDSUBKEYS // float64
t5 := k
k++
x2 = x2 ^ (t0 + t1 + t.GSubKeys[plyFloatToInt32Checked(t5)])
// after
var k int32 = 8
t3 := k
k++
x2 = x2 ^ (t0 + t1 + t.GSubKeys[t3])
```

A remainder of whole numbers whose divisor lies above zero is a whole number as well
([#3539](https://github.com/Hawkynt/Polypiler/issues/3539)), `(num + 2) % 4` for `math.Mod(num+2.0, 4.0)`. Its interval
is `[0, divisor - 1]`, or less where the dividend is, so that an index that goes round, `p = (p + 1) % 72`, settles. The
remainder of a dividend that may be negative may be `-0`: a variable written with it stays a float.

A sum is `-0` only where both operands may be, a difference only where the left one may be and the right one may be `+0`
([#4169](https://github.com/Hawkynt/Polypiler/issues/4169)). So what brings a number into a range is an integer:

```go
// misty1.js, before
r1 := fIWhole(int32(a1), eK[plyFloatToInt32Checked(8.0+Mod8(float64(k)+5.0))])
// after, with return int32((x%8 + 8) % 8) in the copy
r1 := fIWhole(int32(a1), eK[8+mod8Whole(k+5)])
```

A key repeated by its length, `key[i % key.length]`, has a divisor that may be 0
([#4168](https://github.com/Hawkynt/Polypiler/issues/4168)). In an index Go tests itself
([#3461](https://github.com/Hawkynt/Polypiler/issues/3461)) that does no harm: the conversion of the NaN panicked, now
the division does.

```go
// enrupt.js, before
mx := e.calculateEnRUPTMX(z, y, sum, (*k)[plyFloatToInt32Checked(math.Mod(float64(p), float64(keyLen)))], p, uint32(e2))
// after
mx := e.calculateEnRUPTMX(z, y, sum, (*k)[p%keyLen], p, uint32(e2))
```

Anywhere else the divisor must be shown to be above 0, by its interval or by a test in front of the statement
(`GoKnownBounds`, so O0008 has to run too), and nothing may see the sign of a zero: the remainder is converted to an
integer, compared with a whole number, or its dividend is never negative. The operands are integers of at most 32 bits
and their sums, differences and products below 2^53, computed with 64 bits where 32 need not hold a part. It does not
fire on a divisor that may be 0 or negative, on an operand that is an `f64` variable, in a module that asks for a class
of the library, which tells the panics apart, nor on the index of an element whose value has an effect.

So is a minimum, a maximum or a choice of whole numbers ([#3910](https://github.com/Hawkynt/Polypiler/issues/3910)), and the floor, ceiling or
truncation of one. A quotient by a positive whole constant is one when it is rounded: `x / 4` for the floor and the
truncation, `(x + 3) / 4` for the ceiling, as long as `x` is not negative and below 2^52. Integers cut towards zero, so
of a dividend that may be negative only the floor by a power of two is taken, as a shift. A saturation of a whole number
the type may not hold is a minimum and a maximum of the integer. An `f64` compared with an integer is wanted as an
integer like one converted to it.

```go
// darkcrypt-rc6-512.js, before
c := max(float64(1.0), math.Floor(float64(d.KeySize)/4.0))
iterations := 3.0 * max(c, tABLESIZE)
for k := float64(0.0); k < iterations; k += 1.0 {
// after
c := max(int32(1), d.KeySize>>2)
iterations := 3 * max(c, 44)
for k := int32(0); k < iterations; k++ {
```

A bound need not be a whole number to bound one ([#3909](https://github.com/Hawkynt/Polypiler/issues/3909)): `i < q` with `q` between two whole
numbers says that `i` is below the higher one. The range of a bound is that of its sums, quotients by positive
constants, minima, maxima, roundings, choices and variables, up to three variables deep; a minimum is bounded from above
by either side alone. A bound that is NaN makes its comparison false, so what it says never applies. `i < n / 4` of whole
numbers is `i * 4 < n`, which a double answers alike while both stay below 2^52.

Where no condition bounds a variable, a check may ([#3908](https://github.com/Hawkynt/Polypiler/issues/3908)): behind a conversion of `v + c` that
traps outside its type, `v + c` lies in the type. A statement tells that of the conversions it always runs, not of those
behind `&&` or in a choice, a closure or a block value, and of the variables it does not write; the condition of an `if`
tells it to both branches. It holds up to a write of the variable, and in the step of a `for` whose body nothing
continues. The variable has 64 bits, since its step may pass the largest `i32` by one, where the next check traps as
before. No check is dropped for what another one says.

```go
// spook.js, before
for i2 := float64(0.0); i2 < remaining; i2 += 1.0 {
	t2 := (*state)[plyFloatToInt32Checked(i2)]
// after
for i2 := int64(0); float64(i2) < remaining; i2++ {
	t2 := (*state)[i2]
```

What is left are positions nothing in the program bounds: a decompressor reads until its data says stop. They are bounded
by time ([#3919](https://github.com/Hawkynt/Polypiler/issues/3919)). **This is an assumption, the only one of this kind here:** no program runs one step of a
variable more than 2^49 times, which at a step a nanosecond is six days and a half. A position that begins with whole
numbers near 0 and steps by at most 15 in all is below 2^53 until then, so that the `i64` and the double are the same
number. It is the last resort, behind conditions, passes and checks, and never gives an `i32`. Such a variable
is an integer only where something reads it as one or compares it with one: being stepped is no reason, since a counter that is only
added to a float would be converted in every pass. A step by an `i32` nothing is known of would reach 2^53 in 2^22
passes, so it stays a float.

```go
// suffix-tree.js, before
t6 := uint32((*data)[plyFloatToInt32Checked(pos)])
t7 := uint32((*data)[plyFloatToInt32Checked(pos+1.0)])
t10 := uint32((*data)[plyFloatToInt32Checked(pos+2.0)])
offset := pack32LE(t6, t7, t10, uint32((*data)[plyFloatToInt32Checked(pos+3.0)]))
pos += 4.0
// after
offset := binary.LittleEndian.Uint32((*data)[pos:])
pos += 4
```

An `f64` parameter is such a variable too, which the calls of the module write
([#3519](https://github.com/Hawkynt/Polypiler/issues/3519)). Its interval is the union of those of its arguments, found
to a fixed point over the calls; one that still grows after 16 rounds is given up. It becomes an integer where the
function converts it, itself or in a tree of whole numbers, passes it to a parameter that becomes one, or bounds a counter with it.

```go
// before
func ReadWord(b []uint8, off float64) uint32 { … b[plyFloatToInt32Checked(off+1.0)] … }
// after: beside it, called with every offset that is a whole number
func readWordWhole(b []uint8, off int64) uint32 { … b[off+1] … }
```

A public function keeps its signature and gains a copy; a private one gives way to the copy where every call passes
whole numbers. A private method is changed itself, and only where nothing but direct calls with whole numbers name it.
A call that passes a fraction, a number of unknown range or what may be `-0` calls the function as it was, and so does
one inside a closure. Virtual methods, accessors, constructors, helpers of the libraries and functions that may return a
fraction, which the calls above have, are left alone.

An `f64` result is followed the same way ([#3560](https://github.com/Hawkynt/Polypiler/issues/3560)): its interval is the
union of those of the values the function returns, to the same fixed point. It becomes an integer where a call of the
function is converted to an integer, itself or in a tree of whole numbers, or is written to a variable that is one. One
`return` of a fraction, of `NaN`, of what may be `-0` or of a number of unknown range keeps the `f64`. A result that stands
on a parameter, `x % 8`, holds for the calls that pass a whole number; any other call is one of the function as it was.

```go
// darkcrypt-ixchel.js, before
func Sbox(idx uint32) float64 { return float64((*sBOX)[int32(idx)&8191]) }
ebp = Sbox(esi + uint32(plyToInt32(ebp)))
ebp = float64(uint32(plyToInt32(ebp)) << 16)
// after: Sbox stays beside the copy
func sboxWhole(idx uint32) int32 { return int32((*sBOX)[int32(idx)&8191]) }
ebp = int64(sboxWhole(esi + uint32(ebp)))
ebp = int64(uint32(ebp) << 16)
```

With that a variable needs no loop to be an integer: one whose values are all whole numbers is one where a conversion to
an integer reads it. A mask with a constant that is not negative bounds its value, `x & 255` is in `[0, 255]`.

JavaScript reads `undefined` outside an array, so the frontend writes a test in front of a read that may be:
`length > u32(sat(i)) && f64(sat(i)) == i`. Of whole numbers that is `i < length && i >= 0`
([#3142](https://github.com/Hawkynt/Polypiler/issues/3142)), without `i >= 0` where the interval starts at 0. The
condition of an `if` or `? :` bounds the variables it compares in the branch it chooses, as a loop's does in its body:
a test of `i + 2` bounds `i` to `[-2, length - 2)`. The bound ends at a write of the variable, and is not used in a
loop, a `try` or a `switch` that writes it. An index of 64 bits proven to fit an `i32` is Go's index as it is.

```go
// kmac.js, before
if t3 > uint32(plyFloatToInt32Sat(float64(int32(i))+2.0)) && int64(plyFloatToInt32Sat(float64(int32(i))+2.0)) == i+2 {
	t4 = data[plyFloatToInt32Sat(float64(int32(i))+2.0)]
}
// after
if i+2 < int64(len(data)) {
	t4 = data[i+2]
}
```

```go
// Hex8ToBytes of the Cipher files, before
for i := float64(0.0); i < float64(plyUTF16Len(hexString)); i += 2.0 {
// after: i in [0, 2^31]
for i := int64(0); i < int64(plyUTF16Len(hexString)); i += 2 {
```

A function that only converts the number it is given, `function ToUint32(value) { return value >>> 0; }`, hides the
conversion from the sum handed to it. `GoConversionCalls` writes the conversion in the place of the call
([#3242](https://github.com/Hawkynt/Polypiler/issues/3242)) where the argument is an operator on whole numbers, or an integer
made a float, and no value of it reaches `2^53`. The function has one parameter, an `f64`, and returns it converted to an
integer, cut by constants at most. A call with a product a double may round, a fraction or a variable alone stays a call.

```go
// xtea.js, before
v0 = toUint32(float64(v0) + float64(xor32(…)))
// after
v0 = v0 + xor32(…)
```

A function that cuts a number to a byte, `const r = Math.trunc(v) % 256; return r < 0 ? r + 256 : r`, does nothing to a number
that is a byte. `GoUnchangedCalls` reads the body of a function that makes an `f64` of one number with the whole numbers the type of the argument
holds ([#3260](https://github.com/Hawkynt/Polypiler/issues/3260)); where every path they can take returns the argument
itself, the call is the argument. It follows variables, branches the interval decides, roundings, `%` by a constant, `min`
and `max`. A loop, a condition the interval leaves open, a number of 32 bits given to the function above and an `f64` of
unknown value keep the call.

```go
// BlockAbsorber in sha256.js, before
t[t2] = plyFloatToUint8Checked(byte_(float64(data[plyFloatToInt32Checked(offset+i)])))
// after
t[t2] = data[plyFloatToInt32Checked(offset+i)]
```

A million blocks of `hash/sha256.js` take 0.60 s of CPU time after and 1.12 s before (go1.27.4, the best of 7 runs).

JavaScript reads `undefined` outside an array: a NaN as a number, 0 as a word. `GoMissingWords` puts the test of the index in
front of the sum the element is added in ([#3579](https://github.com/Hawkynt/Polypiler/issues/3579)). A NaN goes through
`+ - * / %`, negation, floor and truncation, so the word is 0 wherever the element is missing, and what is left behind the test
is a sum of integers. What stands beside the element must be free of traps and effects, since it no longer runs where the element
is missing.

```go
// encryptBlock in darkcrypt-newtea.js, before
var t float64 = math.Float64frombits(0xFFF8000000000000)
if len(k) > 0 {
	t = float64(k[0])
}
v0 = v0 + (toUint32(float64(v1<<6)+t) ^ (v2 + sum) ^ toUint32(float64(v3>>9)+t2))
// after
var t uint32
if len(k) > 0 {
	t = v1<<6 + k[0]
}
v0 = v0 + (t ^ (v2 + sum) ^ t2)
```

What is left is asked from the other side ([#3605](https://github.com/Hawkynt/Polypiler/issues/3605)): `ToInt32` and `ToUint32` read
a number modulo 2^32, so `ToInt32(ToUint32(x)) = ToInt32(x)` for every `x`, NaN and the infinities included. `GoWordNumbers`
holds a number in a 32-bit integer where every read of it is a word, whatever is written to it, or where every value written is
an integer of one type, whatever reads it. It takes variables, parameters and results, and the elements of arrays and lists; all
that may be one array is one. It begins with all of them and gives up what does not hold until the rest holds together.

```go
// encryptBlock in darkcrypt-rc2.js, before
r := []float64{float64(pack16LE(…)), …}
mixWhole(r, k, j) // t = uint32(plyToInt32(r[0])); …; r[0] = float64(Rotl16(…))
Mash(r, k)
// after
r := []int32{pack16LE(…), …}
mixWhole(r, k, j) // t = uint32(r[0]); …; r[0] = int32(Rotl16(…))
mashWords(r, k)
```

The ECMA-262 text of a number asks for an integer as an index does ([#4025](https://github.com/Hawkynt/Polypiler/issues/4025)):
below `2^53` a whole number is its digits, and `-0` is `0`, so nothing the integer loses is seen. `GoWholeTexts` puts a
conversion around the number of each such text, runs `IrIntegralFloats`, and takes back the conversions that are still ones
of an `f64`: a fraction, a parameter, a variable that grows without a bound. .NET's text writes `-0` and is left alone.

```go
// before
description = "Test vector #" + plyFormatEcma(float64(index)+1.0)
// after
description = "Test vector #" + strconv.FormatInt(int64(index)+1, 10)
```

A remainder by a variable or a field that may be 0 is compared with a whole number by integers too
([#4035](https://github.com/Hawkynt/Polypiler/issues/4035)): by 0 it is NaN, which equals nothing. `GoWholeRemainders` runs in front
of the rest, reads the divisor twice, and takes a dividend that may trap into a variable first; a
constant of the module that is not 0 is not tested. It must not fire on a
remainder that is an index, whose trap would be another one, on an order, nor on an operand that is an `f64`.

```go
// before
if math.Mod(float64(len(*k.InputBuffer)), float64(k.BlockSize)) != 0.0 {
// after
length := int32(len(*k.InputBuffer))
if k.BlockSize == 0 || length%k.BlockSize != 0 {
```

A field of a class is an integer too ([#4059](https://github.com/Hawkynt/Polypiler/issues/4059)) where no caller of the
package can name it and every value the module writes to it is a whole number below `2^53` and never `-0`. `GoWholeFields`
runs in front of `GoFloatCounters`; the block a hash of Cipher fills was

```go
take := min(float64(blockSize)-b.pending, float64(total)-offset)
for i := float64(0.0); i < take; i += 1.0 {
	t := plyFloatToInt32Checked(b.pending + i)
	b.held[t] = data[plyFloatToInt32Checked(offset+i)]
}
```

and is

```go
take := min(blockSize-b.pending, total-offset)
for i := int32(0); i < take; i++ {
	b.held[b.pending+i] = data[offset+i]
}
```

The values are found from below, over all functions of the module, until nothing grows. Beside the least and the greatest
value of a place the pass keeps how places compare: from `take = min(size - p, total - offset)` follow `take + p <= size` and
`take + offset <= total`, so that `p + take` and `offset + take` stay in their types. `p <= size` holds of every object as long
as nothing but the constructor writes `size` and every write of `p` keeps it. A write through one variable is one to every
object of the class; a call takes away what is known of the fields it may write, and a method called for its effect leaves what
its fields hold at each of its ends. The field stays an `f64` where

- a caller of the package can write it, or read it: `BlockSize` of a public class may be set to any number;
- nothing bounds a step: a total, `length += take`, or a position compared with `===` alone;
- a value may be a fraction, `-0` or a NaN, or the reference to the field is handed on.

### In C++

`CppEmitter.Legalize` runs the pass with `i64` behind the conditions that are constants, and once more over the helpers
of the library ([#3480](https://github.com/Hawkynt/Polypiler/issues/3480)). C++ leaves the overflow of a signed integer
undefined, so `CppWideRanges` takes the range of a sum, a difference or a product of 64 bits from the types of its leaves
and its constants. Where every partial result fits, it has the operators of the signed type; where a leaf is itself of 64
bits it is computed in `std::uint64_t`, as before. A sum of `std::uint32_t` cut to 32 bits is one of
`std::uint32_t`. Two integers of at most 32 bits compare without a detour through 64. A comparison the ranges decide
is its answer, and so is one of an integer with itself, what `p !== p` becomes: g++ warns of it.

```cpp
// sha256.js, the message schedule, before
ply_at(w, ply_float_to_int<std::int32_t, true>(static_cast<double>(t) - 7.0))
// after
ply_at(w, static_cast<std::int32_t>(t - 7LL))
```

The block function of `hash/sha256.js` does 68 MB/s of CPU time after and 37 MB/s before (g++ 16, `-O2`, the best of three
runs of 25 rounds of 40,000 blocks, on a machine with other work).

In front of it runs `FloatCounters` ([#3492](https://github.com/Hawkynt/Polypiler/issues/3492)). A signed step is `++i`
or `i += 2LL` where the condition leaves room for it: the bound is a constant, a sum of 64 bits of known range, or any
number of its type. Any other step wraps around as before (`ply_pre_inc(i)`).

Two rewritings run in front of both. `CppConversionCalls` writes the conversion in the place of a call of a function that
only converts its number, `function ToUint32(value) { return value >>> 0; }`
([#3868](https://github.com/Hawkynt/Polypiler/issues/3868)), by the rules of [Go](#in-go); an argument that is an integer
of at most 32 bits or a whole constant is that word at once, and a function nothing calls any more is not written.
`CppMissingWords` puts the test of an index in front of the sum its element is added in
([#3869](https://github.com/Hawkynt/Polypiler/issues/3869)), since the word of a NaN is 0.

```cpp
// darkcrypt-xtea-tw.js, before
v0 = to_uint32(static_cast<double>(v0) + static_cast<double>(static_cast<std::uint32_t>(held_1) ^ to_uint32(static_cast<double>(sum)
  + ((held_2 > static_cast<std::uint32_t>(t5 = static_cast<std::int32_t>(sum) & 3)) ? static_cast<double>(ply_at(k, t5)) : std::numeric_limits<double>::quiet_NaN()))));
sum = to_uint32(static_cast<double>(sum) + static_cast<double>(ply_c_delta));
// after
v0 += held_1 ^ static_cast<std::int32_t>((held_2 > static_cast<std::uint32_t>(t5 = static_cast<std::int32_t>(sum) & 3)) ? (sum + ply_at(k, t5)) : 0u);
sum += ply_c_delta;
```

A product a double may round, `ToUint32(a * b)` of two words, stays a call, and so does a fraction.

Behind those two runs `CppWholeNumbers` ([#3883](https://github.com/Hawkynt/Polypiler/issues/3883)), which follows variables
through the steps of loops that something else bounds, and parameters and results through the calls of the module, by the
rules of [Go](#in-go). The conditions that are constants are looked for again behind it, since an interval decides some of
them. A global whose number took the place of its last read is not written, and neither is a function or a global that only
a branch switched off named: g++ reports each of them.

```cpp
// darkcrypt-gtea21.js, before
static double sbox(std::uint32_t row, std::uint32_t col) { return static_cast<double>(ply_at(ply_deref(ply_g_sbox), …)); }
double b0 = sbox(r0, (w >> 24) & 255u);
return (((ply_float_to_int<std::uint32_t, true>(b0) << 24) | …
// after
static std::int32_t sbox_whole(std::uint32_t row, std::uint32_t col) { return static_cast<std::int32_t>(ply_at(ply_deref(ply_g_sbox), …)); }
std::int32_t b0 = sbox_whole(r0, (w >> 24) & 255u);
return (((static_cast<std::uint32_t>(b0) << 24) | …
```

What is left is asked from the other side as in Go ([#4264](https://github.com/Hawkynt/Polypiler/issues/4264)): `CppWordNumbers`
holds a number in 32 bits where every read of it is a word, or every value written to it is an integer of one type. Three
things differ from Go. A sum, a difference or a product of integers is a whole number by the ranges of its variables
(`CppWholeTrees`): `j * 8` below `j < 8` is one, a product with a factor below zero is not, since it may be `-0`. A parameter
whose function keeps its signature is converted once where the function begins, if that saves conversions; a constructor and
the code of a library begin as they did. And a number is weighed with those it is written to and from, so that one conversion
more at the end of a chain does not keep the chain. `CppFrameCopies` makes another copy, `compress_words_frames`, for the
calls that give such a copy an array of the frame while another call gives it one of the heap.
A field is followed too where nobody but the module names it ([#4292](https://github.com/Hawkynt/Polypiler/issues/4292)): it
is private or internal, or its name begins with an underscore, it is behind no property, and no closure reads or writes it.
`this._state = (this._state ^ (this._state << 13)) >>> 0` is `this->state ^= this->state << 13;`; `this.length` stays a `double`.

```cpp
// blake3.js, the mixing function, before
static void g_frames(std::array<double, 16>& state, …) {
  ply_at(state, a) = static_cast<double>(static_cast<std::uint32_t>(ply_to_int32(ply_at(state, a))) + (static_cast<std::uint32_t>(ply_to_int32(ply_at(state, b))) + mx));
  ply_at(state, d) = static_cast<double>(std::rotr(static_cast<std::uint32_t>(ply_to_int32(ply_at(state, d))) ^ static_cast<std::uint32_t>(ply_to_int32(ply_at(state, a))), 16));
// after
static void g_words(std::array<std::uint32_t, 16>& state, …) {
  ply_at(state, a) += ply_at(state, b) + mx;
  ply_at(state, d) = std::rotr(ply_at(state, d) ^ ply_at(state, a), 16);
```

The array or the list of a variable of the module is followed as that of a field is ([#4840](https://github.com/Hawkynt/Polypiler/issues/4840)):
it is not exported, no static field of a class, and no closure reads or writes it. The first values are walked as the
statements of a function, so that a function only they call returns integers as well. A table that is read as a fraction, or
one with a fraction in it that is compared, stays one of `double`.

```cpp
// mantis.js, the S-box of a round, before
constexpr std::array<double, 16> ply_g_sbox = {12.0, 10.0, 13.0, 3.0, 14.0, 11.0, 15.0, 7.0, …};
result[i] = ply_at(sbox, ply_float_to_int<std::int32_t, true>(nibbles[i]));
// after
constexpr std::array<std::int32_t, 16> ply_g_sbox = {12, 10, 13, 3, 14, 11, 15, 7, …};
result[i] = ply_at(sbox, nibbles[i]);
```

The numbers of all rows of a list of lists are one ([#4842](https://github.com/Hawkynt/Polypiler/issues/4842)): a row that is put
into the list, or read from it, has its type. Round keys are written so, `keys.push(next(keys[r], r))`. A row in a map or in
a field of another object, one a closure reads and one a loop over the rows names keep `double` in all of them.

```cpp
// before
std::vector<std::shared_ptr<std::vector<double>>> keys = …;
t ^ ply_to_int32(ply_at(*keys[r], i))
// after
std::vector<std::shared_ptr<std::vector<std::uint32_t>>> keys = …;
t ^ ply_at(*keys[r], i)
```

The elements of a copy are numbers of their own ([#4351](https://github.com/Hawkynt/Polypiler/issues/4351)): `[...s]`, a list made of
an array and an array made of a list write each element of the one to the other, so that `s` may hold words where the copy is
kept as numbers, and a copy may hold words of an array a caller gives. Where the two types differ a private function
`converted0` copies and converts, which counts as a conversion in a loop; a copy that only words are read of takes `ToInt32` or
`ToUint32` of any number. The function a frontend writes for `[...bytes]` gives each call the type it asks for. A slice and a
copy of a new array have the type of their source. Views that are made where they are used are followed: `s.fill(0)`, a slice,
the parts of `[...a, ...b]`. A loop that appends all of the words to a list of doubles is one `insert`.

```cpp
// gost.js, a step of Kuznyechik, before
void l_transformation(const std::shared_ptr<std::vector<double>>& state) { …
  x = static_cast<double>(static_cast<std::uint32_t>(ply_to_int32(x)) ^ this->gf_multiply(static_cast<std::uint32_t>(ply_to_int32(ply_at(*state, i))), …));
… round_keys->push_back(std::make_shared<std::vector<double>>(left->begin(), left->end()));
// after
void l_transformation(const std::shared_ptr<std::vector<std::uint32_t>>& state) { …
  x ^= this->gf_multiply(ply_at(*state, i), …);
… round_keys->push_back(converted1(left));
```

A copy that is read as a fraction keeps its doubles, and so does an array that is kept itself, `kept.push(s)`.

A counter below a bound of type `double` is bounded by the time as in Go ([#4315](https://github.com/Hawkynt/Polypiler/issues/4315)):
`CppWholeNumbers` runs once more behind the conditions, the passes and the checks, and takes one call to run a statement at
most 2^48 times, three days at one a nanosecond. Go takes twice as many; with 2^48 a step of 16, the block of most
ciphers, stays below 2^53, one of 32 does not. All loops around a statement share that time. The variable has 64 bits, and
is an integer only where something reads it as one.

That run reads the 64-bit variables the passes in front of it have made as well ([#4887](https://github.com/Hawkynt/Polypiler/issues/4887)):
the position of a compressor is an integer in its loop already, and the function it is passed to takes one too. Its interval is found as that of a
`double` is, every partial result inside ±2^53, so that nothing wraps. Where none is found, a variable `FloatCounters` made is
still any whole number inside ±2^53 (`CppExactLocals`); of an integer of any other origin nothing is known. A condition bounds a
variable a constant is added to or taken from, too: `pos + 3 < n` is `pos < n - 3`, but not in 32 bits, where the sum may wrap.

```cpp
// snappy.js, before
std::uint32_t h = this->hash4(input, static_cast<double>(pos));
std::uint32_t SnappyInstance::hash4(const std::vector<std::uint8_t>& input, double pos) {
  std::uint32_t val = pack32_le(static_cast<std::uint32_t>(ply_at(input, ply_float_to_int<std::int32_t, true>(pos))), …);
// after
std::uint32_t h = this->hash4(input, pos);
std::uint32_t SnappyInstance::hash4(const std::vector<std::uint8_t>& input, std::int64_t pos) {
  std::uint32_t val = ply_load_endian<std::uint32_t, true>(input, pos);
```

In C++ two variables of one name are two ([#4846](https://github.com/Hawkynt/Polypiler/issues/4846)). The IR knows a
variable by its name and its type, so a `for (let i = …)` from an unknown number would keep every other `i` of the function
a `double`. `CppScopedVariables` gives each declaration a name of its own in front of the passes of O0030 and takes it back
behind them, unless two of one type are in scope together by then. A variable a closure or a reference names is left alone.

```cpp
// rijndael.js, the key schedule: a loop from nk follows, before
for (double i_3 = 0.0; i_3 < nk; ++i_3) {
  double offset_2 = i_3 * 4.0;
  std::uint32_t t6 = pack32_be(static_cast<std::uint32_t>(ply_at(key_copy, ply_float_to_int<std::int32_t, true>(offset_2))), …);
// after
for (std::int64_t i = 0LL; static_cast<double>(i) < nk; ply_pre_inc(i)) {
  std::int64_t offset = static_cast<std::int64_t>(static_cast<std::uint64_t>(i) * 4ULL);
  std::uint32_t t6 = ply_load_endian<std::uint32_t, false>(key_copy, offset);
```

In C++ the position of a block is an integer ([#4864](https://github.com/Hawkynt/Polypiler/issues/4864)),
`for (let i = 0; i < data.length; i += size)` with `data.slice(i, i + size)`. The step is a variable of 32 bits, which may be
below zero, and times 2^48 that is beyond 2^53. But then the loop never ends by its condition, and a comparison with an integer
of 32 bits and a bound of a slice do not tell the numbers below -2^31 apart. So `CppBlockPositions` makes a position that nothing
else reads an `i64`, and the slices of the module take their bounds with 64 bits and clamp them to the list. Above nothing
overflows, as a pass begins below the length. Decision: a loop that goes the other way is taken to end, by an exception or a
`return`, before the position is below -2^63; with a step of -2^15 that are the 2^48 passes of #4315, with one of -2^31 it is
2^32 of them. A position that is an index, is divided or goes into `Math.min` stays a `double`.

```cpp
// aria.js, before
double i = 0.0;
while (i < static_cast<double>(static_cast<std::int32_t>(this->input_buffer->size()))) {
  std::span<const std::uint8_t> block = slice0_view(*this->input_buffer, ply_float_to_int<std::int32_t, false>(i), ply_float_to_int<std::int32_t, false>(i + static_cast<double>(block_size)));
  …
  i += static_cast<double>(block_size);
}
// after
for (std::int64_t i = 0LL; i < static_cast<std::int32_t>(this->input_buffer->size()); i += block_size) {
  std::span<const std::uint8_t> block = slice0_view(*this->input_buffer, i, i + block_size);
  …
}
```

A remainder of whole numbers is one of integers where it is converted to an integer or compared
([#4316](https://github.com/Hawkynt/Polypiler/issues/4316), by the rules of `GoIntegerRemainders`), as neither sees the
sign of a `-0`. A divisor that may be 0 makes a NaN: as an index that throws, and `ply_rem` throws as well, though
`std::domain_error` for `std::overflow_error`, so that a module that asks for a library class of exceptions keeps the
conversion. `a % b !== 0` is `(b == 0) || ((a % b) != 0)`. In C++ `a` and `b` may read fields and lengths of objects known not
to be `null` there ([#4460](https://github.com/Hawkynt/Polypiler/issues/4460)), `this.data.length % this.size !== 0` behind a line
that has read the length; of any other object the read may throw, ahead of the test. Read by `ToInt32` the NaN is 0, for which `IrIntegralFloats` has a
choice already.

Read as a double it is one of integers too, where no divisor in the tree may be 0 and the tree may not be `-0`
([#4506](https://github.com/Hawkynt/Polypiler/issues/4506)): `r[i] = i % 251` divides integers and converts the result once. `-0`
comes of a dividend that may be below zero, of a product with a factor that may be, and of the constant; `(n % 8) + 1` is
never `-0`, `n % 8` and `(n % 8) * -3` stay doubles. `floor(a / b)` and `trunc(a / b)` are `a / b` of integers for `a >= 0` and
`b > 0`, also in a variable: below 2^53 the quotient is at least `1 / b` under the next whole number, more than half the distance
of two doubles, so it is not rounded up to it. For `a < 0` the integers would round towards zero, and `floor` stays. The magnitude of
a number from 0 on is the number, so that JavaScript's test `hex.length % 2 ? …` compares integers.

```cpp
// serpent.js, the S-box of a round, before
double sbox_num = std::fmod((3.0 - std::fmod(static_cast<double>(round), 4.0)) + (std::fmod(std::floor(static_cast<double>(round) / 4.0), 2.0) * 4.0), 8.0);
// after
std::int32_t sbox_num = ((3 - (round % 4)) + (((round / 4) % 2) * 4)) % 8;
```

A remainder kept in a variable is an integer where nothing tells its `-0` from 0
([#4331](https://github.com/Hawkynt/Polypiler/issues/4331)). `CppZeroSigns` follows every read: a comparison and a conversion
to an integer do not, `+`, `-`, `*`, `%`, a negation, `floor`, `trunc` and a choice hand it on to what reads them, and so does a
write to another `f64` variable; a division, a call, a field, an element, a `return` and a closure see it. Behind
`p = p % 64` it is known that `-64 < p < 64`, so that `p -= 32` stays in 32 bits. A copy that returns an array it also returns
to others has another one for the frames, `rotl64_whole_frames`.

```cpp
// keyak.js, the rotation of a 64-bit word in two halves, before
double positions_0 = static_cast<double>(positions);
positions_0 = std::fmod(positions_0, 64.0);
if (positions_0 < 32.0) {
  lane = {((low << (ply_to_int32(positions_0) & 31)) | (high >> (ply_to_int32(32.0 - positions_0) & 31))), …};
// after
std::int32_t positions_0 = positions;
positions_0 = positions_0 % 64;
if (positions_0 < 32) {
  lane = {((low << (positions_0 & 31)) | (high >> (static_cast<std::int32_t>(32u - static_cast<std::uint32_t>(positions_0)) & 31))), …};
```

It stays a `double` where the sign is asked for, `1 / r < 0` behind `r = n % 8`, and where the divisor may be 0.

In C++ the result of a function is followed the same way ([#4458](https://github.com/Hawkynt/Polypiler/issues/4458)): it may be
`-0` and an integer where every call of it ends in a conversion to an integer, a comparison or a value nobody reads, itself
or through the results of other functions. What a caller of the package, a function value or a closure gets is seen, and
the copy the calls of the module take is looked at by itself. `trunc` and `floor` of a whole number are that number, and a
choice between two is one of both; what its condition says of a variable holds in the one, the opposite in the other.

```cpp
// sm3.js and 57 more hashes, before
static double byte(std::int32_t value) {
  double reduced = std::fmod(std::trunc(static_cast<double>(value)), 256.0);
  return (reduced < 0.0) ? (reduced + 256.0) : reduced;
}
// after
static std::int32_t byte(std::int32_t value) {
  std::int32_t reduced = value % 256;
  return (reduced < 0) ? static_cast<std::int32_t>(static_cast<std::uint32_t>(reduced) + 256u) : reduced;
}
```

`1 / byte(n) < 0` keeps the `double`, and so does `trunc` of a number that need not be whole.

```cpp
// groestl.js, the mixing of a column, before
for (double col = 0.0; col < this->cols; ++col) {
  … ply_at(column, ply_float_to_int<std::int32_t, true>(std::fmod(static_cast<double>(row_2) + static_cast<double>(k), static_cast<double>(ply_c_rows))))
// after
for (std::int64_t col = 0LL; static_cast<double>(col) < this->cols; ply_pre_inc(col)) {
  … column[(row_2 + k) % ply_c_rows]
```

A field that counts what a block holds is an `i32` as well ([#4468](https://github.com/Hawkynt/Polypiler/issues/4468)):
`CppFillCounts` proves `0 <= count <= size` for a field of type `f64` nobody but the module names. The size is a constant or an
`i32` field the constructors alone write, once and behind a test that leaves out negative numbers; the count gets 0, a
constant within, or `count + take` with `take = min(size - count, rest)` and a rest that is whole and not negative. What
`CppWholeNumbers` knows beside it: the smaller and the larger of whole numbers are whole, `x - y` is not negative as long as
`y < x` holds, and `y + t` is at most `x` as long as `t <= x - y` does. A write of either side ends that.

```cpp
// BlockAbsorber of 58 hashes, before
double take = ply_fmin(static_cast<double>(block_size) - this->pending, static_cast<double>(total) - offset);
for (double i = 0.0; i < take; ++i) {
  … ply_at(*data, ply_float_to_int<std::int32_t, true>(offset + i))
// after, the sums wrapped by casts to std::uint32_t left out here
std::int32_t take = std::min<std::int32_t>(block_size - this->pending, total - offset);
for (std::int32_t i = 0; i < take; ++i) {
  … ply_at(*data, offset + i)
```

The input may be a list as well ([#4497](https://github.com/Hawkynt/Polypiler/issues/4497)), as in HMAC, PBKDF2 and scrypt: the
shared summaries take an operation on a list for a write of every place, `CppCallEffects` for one of its elements alone, and
looks through what is called. Between `take` and `count + take` nothing may write the count.

A size that may be negative, a count that is stepped, and one a closure writes are no such count, nor is one a call
or a function value may write between the two.

A field that is stepped is bounded by time, as a position in a variable is
([#4599](https://github.com/Hawkynt/Polypiler/issues/4599)). `CppWholeFields` looks at every store in the module: a whole
number of at most 32 bits, another such field, or one of these with a constant of at most 16 added or subtracted. All
fields and variables together get no farther from zero than 2^32 + 16 * 2^48, which is below 2^53, so each is a
`std::int64_t`. Only a field that is stepped and that the module reads as an integer somewhere becomes one.

```cpp
// before
return ply_at(this->buffer, ply_float_to_int<std::int32_t, true>(this->buffer_pos++));
// after
return ply_at(this->buffer, ply_post_inc(this->buffer_pos));
```

A field that is halved, given a parameter, a product, a fraction or `-0`, or stepped by 17 stays a `double`, and so does
one a caller of the module can name, who may give it any number.

A `bigint` made of a whole number is made of the integer ([#4487](https://github.com/Hawkynt/Polypiler/issues/4487)), and a
number made of at most 32 bits of a wide integer is an integer of 32 bits
([#4488](https://github.com/Hawkynt/Polypiler/issues/4488)). `CppWholeNumbers` runs once in front of the words of
[O0062](O0062-python-int-specialization.md), so that a count of a shift has the bounds they need; `CppIntegerTests` drops the
test for a fraction, which no integer has; `CppMaskedNumbers` reads the bits from the masks, the shifts and the types.

```cpp
// hpc.js, a subkey of a round, before
std::uint64_t kk = ply_at(kx, ply_float_to_int<std::int32_t, true>(to_num(static_cast<std::uint64_t>(
  ((t_2 + PlyBigInt::of_double(ply_js_integer(3.0 * static_cast<double>(ri))).low()) + 1ULL) & 255ULL)))).low();
// after
std::uint64_t kk = ply_at(kx, static_cast<std::int32_t>(((t_2 + static_cast<std::uint64_t>(3 * ri)) + 1ULL) & 255ULL)).low();
```

`BigInt(n / 4)` keeps the test, which throws for `n = 1`, and so does a number that may grow without a bound.

Variables and arrays a `bigint` is made of are integers too ([#4751](https://github.com/Hawkynt/Polypiler/issues/4751)): `CppWordNumbers`
takes the test for a fraction for a read of an integer, which passes it as it is. What is a `bigint` only between two
conversions is none: `PlyBigInt(b0).fit<std::uint64_t>()` of a `std::uint64_t` is `b0`.

```cpp
// kalyna.js, the bytes of a round key, before
std::array<double, 16> odd_bytes{};
word |= PlyBigInt::of_double(ply_js_integer(odd_bytes[(i_4 * 8) + j_2])).low() << (j_2 * 8);
// after
std::array<std::int32_t, 16> odd_bytes{};
word |= static_cast<std::uint64_t>(odd_bytes[(i_4 * 8) + j_2]) << (j_2 * 8);
```

`Number(x & 0x1FFFFFFFFn)` has 33 bits and stays a `double`.

A position is an `i32` where its loop leaves it no larger value ([#4489](https://github.com/Hawkynt/Polypiler/issues/4489)): `CppWholeNumbers`
takes the narrower of what the types say and the range `CppWholeTrees` finds, so `at = i * 8` with `i < 8` is
`std::int32_t at = i * 8;`. With `i < 268435458` it passes the last `i32` and stays an `i64`.

What the emitter knows of the variables goes further ([#3612](https://github.com/Hawkynt/Polypiler/issues/3612)):
`CppProvenRanges` asks `RangeAnalysis` for the state at every statement, and where the exact result is an `i32`, a sum,
a difference or a product of 32 bits has the operator of `std::int32_t`, a conversion from 64 bits loses its test and is
computed in 32 where every partial result fits, and a shift count below the width loses its mask. Conditions of loops,
lambdas and functions that hand out a reference to an integer variable stay as they were.

```cpp
// ascon.js and gascon.js, two indexes, before
ply_at(*bytes, static_cast<std::int32_t>(static_cast<std::uint32_t>(base) + 1u))
ply_at(this->perm->b, static_cast<std::int32_t>(24LL + i))
// after
ply_at(*bytes, base + 1)
ply_at(this->perm->b, 24 + i)
```

This is for the reader: g++ drops such casts and tests itself, and the vectors of six Cipher files take the same number of
instructions before and after, within 0.03 % (callgrind, g++ 16, `-O2`).

```cpp
// speck.js, the key schedule, before
for (double i = 0.0; i < (static_cast<double>(this->rounds) - 1.0); ++i) {
  double idx = std::fmod(i, 3.0);
  ply_at(l, ply_float_to_int<std::int32_t, true>(idx)) = std::rotr(ply_at(l, ply_float_to_int<std::int32_t, true>(idx)), this->alpha & 31);
// after
for (std::int32_t i = 0; i < (this->rounds - 1LL); ++i) {
  std::int32_t idx = ply_rem<std::int32_t>(i, 3);
  ply_at(l, idx) = std::rotr(ply_at(l, idx), this->alpha & 31);
```

## When it applies

A web is narrowed as a whole or not at all. Conditions, with `p` = 53 for `f64`, 24 for `f32`:
(1) **Integrality** — every definition in the web is an integer-valued literal, an `IntToFloat` of an
integer, a `Floor`/`Trunc`/`Round` result, or one of the listed operations on web members; the float-domain
fact from [#88](https://github.com/Hawkynt/Polypiler/issues/88) must say *integral*, `Unknown` blocks the web. (2) **Range** — [#94](https://github.com/Hawkynt/Polypiler/issues/94) proves
for every member an interval inside `[−(2^p − 1), 2^p − 1]`, and for every `Add`, `Sub`, `Mul` the exact
mathematical result lies in that interval too, so the float operation rounded nothing. (3) **Target type** —
the union of all member ranges fits one integer type of at most 64 bits; unsigned if all are non-negative.
(4) **No special values** — NaN and ±∞ are excluded by (1) and (2). `FRem` and division require the divisor
range to exclude 0 (a zero divisor yields NaN in floats and a trap in integers). (5) **Negative zero** — a
member that could be `−0.0` (the product of a negative value and zero, a negated zero, `FRem` of a negative
dividend with zero result) blocks the web if any user can distinguish it: division by the value,
`CopySign`, `FloatBits`, formatting, or an escape as `f64`. Users that are comparisons, additions,
`FloatToInt`, or other web members cannot distinguish it. (6) **Division** — `Div` is not a web operation;
only `Floor(Div a, b)`/`Trunc(Div a, b)` with integral operands map to floor/truncating integer division.
(7) **Boundaries** — a member used outside the web as `f64` gets `IntToFloat` (exact by (2)); a member
stored to memory or passed to a call as `f64` keeps that type at the boundary — the public signature never
changes. (8) `FloatToInt.<t>[wrap]` of a member becomes the integer wrap conversion to `<t>`; `[sat]` and
`[trap]` policies become the corresponding integer range conversion. (9) [#155](https://github.com/Hawkynt/Polypiler/issues/155) prefers the integer
web including boundary conversions.

## How it is proven

`range-facts+smt-bitvector`: the per-operation lemma is proven once by [#71](https://github.com/Hawkynt/Polypiler/issues/71) for `f32` (10 s budget) and checked for `f64` against exact rational arithmetic in the test; each web then needs only its range facts. If the lemma proof times out the pass registers no rule (a `not applied (proof)` remark with the detail `proof work limit`).

## When it must not fire

- `9007199254740992.0 + 1.0` is `9007199254740992.0` in `f64`; as integers it is 9007199254740993. A range that reaches 2^53 must block the web.
- `94906267.0 × 94906267.0` rounds to 9007199515875288; the integer product is 9007199515875289.
- `7.0 / 2.0` is 3.5: plain `Div` is never an integer operation.
- `−5.0 × 0.0` is `−0.0`; `1.0 / (−0.0)` is −∞ while the integer 0 gives +∞ after conversion (or a trap as integer division).
- `FRem.f64 %x, 0.0` is NaN and the loop continues; `URem %x, 0` traps.
- A web member returned from an exported function as `f64`: the signature stays `f64`, only the internal computation narrows.

## Switching it off

`--disable-opt O0030`; active at `--opt balanced`, `speed`, `size` and `memory`, off at `--opt none`.

## Interactions with other passes

runs in phase `specialize` after [#253](https://github.com/Hawkynt/Polypiler/issues/253) and the language specializations have produced typed `f64` code and after range analysis; before [#161](https://github.com/Hawkynt/Polypiler/issues/161), [#165](https://github.com/Hawkynt/Polypiler/issues/165), [#502](https://github.com/Hawkynt/Polypiler/issues/502) and the recognition re-sweep it requests (`RequestSweep(Recognize)` of [#157](https://github.com/Hawkynt/Polypiler/issues/157)) so integer idioms such as modular reductions and rotates are recognized.
