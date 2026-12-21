# The Kotlin frontend

**Status:** implemented for the first verified subset ([#424](https://github.com/Hawkynt/Polypiler/issues/424),
[#421](https://github.com/Hawkynt/Polypiler/issues/421), [#423](https://github.com/Hawkynt/Polypiler/issues/423),
part of [#422](https://github.com/Hawkynt/Polypiler/issues/422)), objects and the `kotlin.math` functions
([#2337](https://github.com/Hawkynt/Polypiler/issues/2337)) and final classes with companions
([#2338](https://github.com/Hawkynt/Polypiler/issues/2338)), enum classes, data classes and destructuring
([#2347](https://github.com/Hawkynt/Polypiler/issues/2347)) nullable types ([#2363](https://github.com/Hawkynt/Polypiler/issues/2363)), collections ([#2364](https://github.com/Hawkynt/Polypiler/issues/2364)), lambdas ([#2365](https://github.com/Hawkynt/Polypiler/issues/2365)), callable references ([#2366](https://github.com/Hawkynt/Polypiler/issues/2366)) interfaces and inheritance ([#2367](https://github.com/Hawkynt/Polypiler/issues/2367)) destructuring `for` loops ([#2541](https://github.com/Hawkynt/Polypiler/issues/2541)) inferred result types and local functions ([#2542](https://github.com/Hawkynt/Polypiler/issues/2542)) `vararg` parameters ([#2543](https://github.com/Hawkynt/Polypiler/issues/2543)) and generic functions ([#2545](https://github.com/Hawkynt/Polypiler/issues/2545)); exceptions ([#425](https://github.com/Hawkynt/Polypiler/issues/425)) are refused. Related: [Kotlin backend](KOTLIN-BACKEND.md) ·
[IR](IR.md) · [exceptions](../reference/exceptions.md#kotlin).

`polypiler translate <file>.kt --from kotlin --to <language> --output <directory>` imports one Kotlin file for the
JVM into one module named after the file (`deinterlacer.kt` is `Deinterlacer`). Where a class of the file has the
file's name, the module takes the name of Kotlin's file facade (`RefreshPeriod.kt` is `RefreshPeriodKt`). Each
`--kotlin-with <file>` adds a file of the package whose declarations the file uses; all of them become the one
module (#2364).

```mermaid
flowchart LR
  Source[".kt file"] --> Lexer["KotlinLexer"]
  Lexer --> Parser["KotlinParser<br/>precedence, newline rules"]
  Parser -->|"syntax error"| Syntax["PLY1600"]
  Parser --> Lower["KotlinLowerer<br/>signatures, then bodies"]
  Lower -->|"outside the subset"| Refuse["PLY1601 … PLY1640"]
  Lower --> Verify["IrVerifier"]
  Verify --> Module["IR module"]
```

## Parsing

The parser is generated from `Syntax/kotlin.pgram` ([ADR 1000](../adr/1000-grammar-described-frontends.md),
#1643): the Kotlin language specification's (kotlinlang.org/spec, "Syntax and grammar") productions for
the imported subset - the precedence from postfix down to disjunction, `when`, lambdas with `label@`,
modifiers and annotations - with actions building the AST directly. The hand-written half
(`KotlinParser.cs`) is the token source `KotlinLexer` (identifiers, backticked names, integer literals
in decimal, hexadecimal and binary with underscores and the suffixes `u`, `U`, `L`, floating-point
literals with an exponent and `f`, characters, strings with templates and escapes, raw strings, nested
block comments), the line state the newline rules read precomputed per token position - a line break
ends a statement unless it cannot end there, means nothing inside parentheses and brackets, and may
stand before `.`, `?.`, `?:`, `&&`, `||` and `else` - the predicates of the decisions the grammar makes
on the first token or two, and the messages. The specification's own ANTLR grammar (Apache-2.0) was not
taken into the product: it needs a parser runtime, and a parser of the subset keeps the import free of a
JVM, as the Rust frontend is; it served as the naming source of the rules. The pinned `kotlinc` is the
oracle the tests compare with, and the trees and refusals the hand-written parser recorded as goldens
before the migration are the specification the generated one reads against.

## Lowering

`KotlinLowerer` lowers in passes - the objects and classes first, then their fields, then the signatures
of every function, method and constructor, so that a function may call one declared after it, then the
properties and the bodies - with Kotlin's meaning:

| Kotlin | IR |
| --- | --- |
| `Byte` … `Long`, `UByte` … `ULong`, `Float`, `Double`, `Boolean`, `String` | `i8` … `i64`, `u8` … `u64`, `f32`, `f64`, `bool`, `str` |
| `Char` | the `u16` of its code unit; `c.code`, `Char(n)`, `n.toChar()`, `c + n` (a `Char`), `c - d` (an `Int`), comparisons on the widened codes |
| `IntArray`, `ByteArray`, `ShortArray`, `LongArray`, `FloatArray`, `DoubleArray`, `CharArray` | arrays of the element type; `BooleanArray` and the unsigned arrays are refused |
| an integer literal | typed by its suffix, else by the expected integer type it fits, else `Int`, else `Long` - Kotlin's rule; a negative literal is folded |
| `+ - * / %` | on the type Kotlin's operator gives (`Byte + Byte` is an `Int`, `Int + Long` a `Long`, `Int + Double` a `Double`); `/` and `%` of a signed type by anything but a constant other than 0 and -1 call `kotlin_divide_i32` / `kotlin_remainder_i32` of the module, which give the smallest value divided by -1 (and 0 as its remainder) where the IR's division traps; a zero divisor traps in both |
| `shl` `shr` `ushr`, `and` `or` `xor`, `inv()` | `Int`, `Long`, `UInt`, `ULong` directly (the IR masks the count as Kotlin does); `UByte`/`UShort` bit functions on 32 bits and narrowed; `and`, `or`, `xor` of Booleans evaluate both operands |
| `toInt()` and its siblings | `Wrap` between integers; from floating point `Saturate` to 32 and 64 bits, to `Byte`/`Short` through `Int`, which wraps after it saturated |
| `countOneBits`, `countLeadingZeroBits`, `countTrailingZeroBits`, `rotateLeft`, `rotateRight`, `minOf`, `maxOf`, `coerceIn`, `coerceAtLeast`, `coerceAtMost`, `abs`, `absoluteValue`, `sqrt`, `floor`, `ceil`, `round`, `truncate`, `isNaN`, `isInfinite`, `isFinite`, `toRawBits`, `fromBits`, `MIN_VALUE`, `MAX_VALUE`, `SIZE_BITS`, `SIZE_BYTES`, `NaN`, the infinities | the IR operations; `abs` of `Int.MIN_VALUE` is `AbsWrap`, the value itself |
| `if`, `when` | statements and values; a value of branches with statements is assigned in each branch; `when` with a subject of constant integer conditions and no jump an IR switch, otherwise a chain of `if`s; `in a..b` and `!in` as range tests |
| `while`, `do`-`while` | the same; a condition that needs statements is tested at the top of an endless loop |
| `for (x in a..b)`, `until`, `..<`, `downTo`, `step`, `indices`, arrays, strings | an IR `for` over a counter that never steps past the last element, so that a range ending at `Int.MAX_VALUE` ends; the bounds and the step evaluated once; a step that is not positive throws `IllegalArgumentException` |
| `break@label`, `continue@label` | a flag of the target loop and a `break`; after every inner loop the flags are tested |
| `repeat(n) { … }`, `require`, `check`, `error`, `throw` of the standard exceptions | a counted loop, a test that throws `IllegalArgumentException` or `IllegalStateException` (the IR's `ArgumentException`, `InvalidOperationException`), the throw |
| top-level `fun` | a function, public unless `private`; an expression body the return of its value; defaults filled at the calls, lowered where their function is declared with the earlier parameters bound to the call's values; overloads named by their parameter types |
| `fun f(a: Int) = a + 1`, no declared result type | the type of the expression, found by lowering it aside in a function of its own the first time a call or the function itself needs it, so the order of the declarations does not matter; a function whose expression needs its own result, directly or through others, is PLY1630, as kotlinc refuses it |
| `fun inner(…)` inside a function | a private function of the module named `outer_inner`, whose parameters after its own are the values of the enclosing function it reads (and those the local functions it calls read); a call passes them as they are when it is made, which is what Kotlin's local function reads, a `var` included; it may call itself and the local functions declared before it. One that assigns a `var` of its function, a local extension and one in a member of a class are PLY1630 |
| `fun f(vararg v: Int)`, `f(1, 2)`, `f(*a)`, `f(0, *a, 9)` | a parameter of the array of its elements (`IntArray` of `Int`, `Array<String>` of `String`); a call gathers the positional arguments from its place on, or the one named after it, into a new array, none into an empty one; a spread copies its array, so the callee never writes the caller's; every part is evaluated in the order it stands before the array is filled. Parameters after it take named arguments. A vararg of class, nullable or other elements, a spread into a vararg of strings (the IR makes no string array of a computed length) and a spread of anything but an array of the parameter's type are refused (PLY1640, PLY1630) |
| `fun <T> f(x: T?, y: T): T`, `f(a, 1)`, `f<Long>(x, 2L)` | one function of the module for each tuple of type arguments a call needs, named after them (`f_i32`), made at the first such call with each type parameter standing for its argument and lowered there; the type arguments are given or inferred from the arguments (`T` the whole type, `T?` the value of an optional, `List<T>` the element), a lambda taking what the others give; a bound is read and not checked, as kotlinc has checked it. Refused with PLY1640: a generic function of a class or an object, a generic extension or local function, one with a `vararg`, an overload of one, a type argument that no argument gives or that two give differently (#2545) |
| named arguments `f(b = 1, a = g())`, trailing commas | the arguments matched to the parameters by name, after positional ones in their places; evaluated in the order they stand in - where that is not the order of the parameters, or a default reads another parameter, each into a temporary first (#2346) |
| `const val`, `val` of constants or of an array of constants nothing writes or passes on | a constant of the module, a table |
| any other top-level `val`, `var` | a global |
| `IntArray(n) { i -> … }` | a new array and a loop before the statement |
| `object O { … }`, a nested object | a sealed class of the IR (`Outer_Inner` for a nested one) whose properties are static fields and whose functions static methods; `O.x`, `O.f()`, `O.x = …` and `O.x += …` reach them, a private member only from inside |
| the object named as the file (`object LoadBudget` in `LoadBudget.kt`) | the module itself: its constants, globals and functions are the module's |
| `class C(val a: Int, var b: Int = 1, c: Int) { … }` | a sealed class of the IR: a `val`/`var` parameter and a property with an initializer a field (read-only for `val`, private for `private`) with its property, a plain parameter only seen by the initializers; one constructor that stores the parameters, then runs the initializers and `init` blocks in the order they stand in |
| `val p: T get() = …`, `var p … private set` | a getter method with its property; a setter only the class may call, reached from outside the class it is refused |
| member functions, `this`, `C(…)`, `x.f()`, `x.p`, `x.p = …`, `x.p++` | instance methods with overloads, the receiver, `new`, method calls, field loads and stores |
| `companion object { … }` | the static members of its class, reached as `C.x`, `C.f()` or by their names inside the class |
| `===`, `!==`, and `==`, `!=` of a class without `equals` | reference equality |
| `enum class E(val k: Int = 0) { A(1), B(k = 2), C; fun f() … ; companion object { … } }` | an IR enum of `i32` whose values are the ordinals; a constructor `val` a function of the entry that answers the value each entry gives it (by position, by name or by default), a constant or computed from constants alone (`"a" + "b"`, `16f / 9f`, `null`; an integer division only by a constant other than zero, #2544), member functions functions with the entry as their first parameter (#2347) |
| `E.A`, `E.entries`, `E.values()`, `E.valueOf(s)`, `.name`, `.ordinal`, `"$e"` | the enum value, an array of every entry, a lookup by name that throws `IllegalArgumentException` for an unknown one, the entry's name, its ordinal, its name in text |
| `enum class E(val k: Int) { A(1); val v: Boolean get() = this == A; val w = k * 2; val s get() = "$k" }` | a function of the entry for each `val` of the body, which every read calls: a getter's expression or block, or an initializer over the entry's constructor properties and constants, its type declared or inferred; a `var`, an extension property, an initializer that calls a function or makes a lambda, and a getter beside an initializer are refused (#2544) |
| `==`, `<`, `>=` of entries, `when (e) { E.A -> … }` | ordinals compared; a `when` that names every entry needs no `else` |
| `data class P(val x: Int, var y: Double) { … }` | a class as above with `componentN()`, `copy(…)` (named arguments, each defaulting to the property) and `==`/`!=` over the constructor's properties: `Double`/`Float` as `equals` compares them (NaN equals NaN, -0.0 differs from 0.0), strings by their characters, entries by ordinal, data classes by their own equality, other classes and arrays by identity |
| `T?` of a number, `Boolean`, `Char`, `String`, an array, a class or an enum; `null` | the IR's optional type of `T` (#2363), `IrNone` |
| a nullable value where its value is needed: an operand, a receiver, an argument of a parameter that is not nullable, a condition | the value it holds (`IrUnwrap`): kotlinc compiled the source, so a smart cast proved it holds one there |
| `x == null`, `x != null`, `==` of nullable values | a test for none; two nones are equal, a none differs from a value, two values compare as their type does; both operands are evaluated, left first |
| `x?.p`, `x?.f(…)`, chains | the receiver bound once; none where it holds none, else the access as a nullable value; the arguments evaluated only where it holds one |
| `a ?: b`, `?: throw`, `?: return`, `?: break`, `?: continue` | `IrCoalesce` (the fallback evaluated only for none); a jump tests the value before the statement and jumps |
| `x!!` | the value, or the throw of a `NullPointerException` |
| `"$x"` of a nullable value | `null` for none, else the value's text |
| `val (a, b) = p`, `var (_, b) = p` | a temporary and `component1()`, `component2()` … of a data class; `_` skips its component |
| `List<T>`, `MutableList<T>`, `ArrayList<T>`, `Collection<T>`, `Iterable<T>` | the IR's list of `T` (#2364); `listOf`, `mutableListOf`, `arrayListOf`, `emptyList`, `ArrayList()`, `ArrayList(n)` with a constant capacity and `ArrayList(c)` a new list, the element type from the type arguments, the expected type or the first element |
| `Set<T>`, `MutableSet<T>`, `LinkedHashSet<T>`; `Map<K, V>`, `MutableMap<K, V>`, `LinkedHashMap<K, V>` | the IR's set and map in the order of insertion, as `setOf` and `mapOf` make them; `setOf(…)` and `mapOf(k to v, …)` call a function of the module that fills a new one from lists of the elements, so that they are one expression, a later key replacing the value of an earlier equal one; a key or an element of a set must compare as the IR does: integers, truth values, strings, entries and objects that are no data class. `HashMap` and `HashSet` enumerate in the JVM's hash order and are refused, as are elements of nullable types and of `Char` |
| `size`, `isEmpty()`, `isNotEmpty()`, `lastIndex`, `l[i]`, `get`, `getOrNull`, `first()`, `last()`, `firstOrNull()`, `lastOrNull()`, `indexOf`, `contains`, `x in c` | the count, the element - an index outside the list throws `IndexOutOfBoundsException` through a function of the module, not the IR's own trap of an argument - and `NoSuchElementException` for `first()` of an empty list; a search compares by Kotlin's `equals`, by a loop of the module where the IR's equality differs (floating point, data classes) |
| `add`, `+=`, `-=` of a `val`, `l[i] = v`, `l[i] += v`, `set`, `removeAt`, `remove`, `clear`, `m[k] = v`, `put`, `m[k]`, `getValue`, `getOrDefault`, `containsKey`, `toList()`, `toMutableList()`, `toSet()` | the IR's operations; `m[k]` is a nullable value, `getValue` of an absent key throws `NoSuchElementException`; `+=` of a `var` collection, which Kotlin makes a new collection, is refused |
| `for (x in c)`, `for (k in m.keys)`, `for (v in m.values)` | the IR's loop over the collection in its order; a change of a list in the body, or a new key of a map or a set, throws at the next step as the JVM's `ConcurrentModificationException` does (the JVM also throws after a removal from a map or a set, and a list's last pass after a removal ends without one: the IR does neither) |
| `for ((a, b) in c)`, `for ((i, x) in xs.withIndex())`, `for ((k, v) in m)` | over a collection, the loop of one hidden variable whose body starts with `val (a, b) = variable`, so each name is its iteration's `val`; over `withIndex()` of a list, an array or a string, a counted loop over the indices of a copy of the receiver taken before the loop, as Kotlin iterates the object it called `withIndex()` on; over a map, the IR's loop over its entries with a key and a value variable, in the map's order. `_` skips a component; more names than components is PLY1630, `withIndex()` of a set or a map PLY1610 |
| `{ (a, b), c -> … }` | a lambda whose destructured parameter has a hidden name and whose body starts with `val (a, b) = parameter`; the types come from the function type the lambda is given for, as for any lambda parameter |
| `==` of collections, `"$c"`, `c.toString()` | contents compared as Kotlin does: lists element by element, sets and maps whatever their order; the text `[a, b]` and `{k=v}` |
| `Pair<A, B>`, `Triple<A, B, C>`, `a to b`, `Pair(a, b)` | a data class of the module for each combination of types (`Pair_Int_Float`), with `first`, `second`, `third`, destructuring, equality and the text `(a, b)` |
| several files, `polypiler translate A.kt --kotlin-with B.kt --kotlin-with C.kt` | one module, named after the first file, of the declarations of all of them, as if they were one file; a diagnostic names the file it is in |
| `(A, B) -> R`, `() -> Unit`, `((A) -> R)?` | the IR's function type of the parameters and the result, `Unit` a result of nothing (#2365); a nullable one the optional of it |
| `{ a, b -> … }`, `{ it … }`, `{ _ -> … }`, `{ x: Int -> … }`, `f(x) { … }`, `f { … }` | an `IrLambda` where it is a value - stored, passed to a function of the module, returned - capturing the variables it uses by reference, so that a `var` it changes changes for the function; its last expression is its result |
| `f(x)`, `f.invoke(x)`, `f?.invoke(x)`, `g(1)(2)`, a property of a function type called in its class | `IrInvoke` of the value, the callee evaluated first |
| `return@label v`, `label@{ … }` | the return from the lambda of the label: from an `IrLambda` its return, from an inlined one its result and the end of its pass; a plain `return` returns from the enclosing function only where the lambda is inlined |
| `forEach`, `forEachIndexed`, `map`, `mapIndexed`, `mapNotNull`, `filter`, `filterNot`, `filterIndexed`, `any`, `all`, `none`, `count`, `sumOf`, `first`, `last`, `firstOrNull`, `lastOrNull`, `indexOfFirst`, `indexOfLast`, `maxOf`, `minOf`, `maxByOrNull`, `minByOrNull`, `fold`, `joinToString` with a lambda, on a list, a set, an array, a string or a range | a loop over the source with the lambda inlined into it, as kotlinc inlines them: `any`, `all`, `none`, `first…` and `indexOfFirst` stop at the first decision, `first { }` and `maxOf { }` throw `NoSuchElementException` where nothing matches, `sumOf` sums in the type of the lambda's result (`Int`, `Long`, `Double`), and a `break` or `continue` in the lambda leaves the loop the call stands in |
| `x.let { }`, `x.also { }`, `x.takeIf { }`, `x.takeUnless { }`, `x?.let { }` | the receiver evaluated once and the lambda inlined with it as `it`; the lambda's statements run only where `x?.` holds a value |
| `::f`, `Owner::f`, `::C`, `::p`, `C::f`, `C::p`, `c::f`, `c::p`, `this::f` | the lambda that calls the target with its parameters - an unbound reference takes the receiver first, a bound one reads a variable its receiver is evaluated into where the reference stands - so that it is a value where a lambda is one and inlined into the functions of the library where a lambda is; an overloaded target is the one of the function type expected |
| `C::class.simpleName`, `x::class.simpleName` | the class's name as a constant: a class of the subset is final, so the name is known where the code is compiled; the value before `::class` is evaluated |
| `interface I { val p: T; fun f(): R; fun g() = … }`, `interface J : I`, `sealed interface`, `fun interface` | an interface of the IR whose members are abstract methods - a property an abstract getter; a default body is a function of the module taking the receiver first, which the method of a class that does not override the member calls |
| `open class`, `abstract class`, `sealed class`, `class C(…) : B(…), I`, `override`, `final override`, `abstract fun`, `open fun` | a class of the IR with its base class and interfaces: the constructor calls the base class's with the supertype's arguments first; a function is virtual where a derived class may override it, an override replaces the base class's method and implements the interfaces' of its name and parameters; a property that overrides one of an interface has a getter that implements it |
| `super.f()`, `super<I>.f()`, `super.p` | the method of the supertype whatever overrides it; of an interface's member its default body |
| `x is T`, `x !is T`, `x as T`, `x as? T`, `x as T?`, `is T ->` | a type test (false for `null`, true for a nullable type), a cast that traps as `ClassCastException`, and a test that gives `null` instead; a variable the condition of an `if`, an `&&`/`\|\|`, a `when` branch or an `if (x !is T) return` proved to be a `T` is cast where a member of `T` is reached or a `T` is expected |
| `when (x) { is A -> …; is B -> … }` over a sealed class or interface | a chain of type tests whose last branch is the one left: kotlinc proved it exhaustive |
| `try { … } catch (e: E) { … } finally { … }`, as a statement and as a value | an `IrTry` (#2368) with a catch for each library class of the IR that the clauses select, deepest first, so that the first clause that matches the JVM's class runs: `Exception`, `RuntimeException` and `Throwable` select every class, `IllegalArgumentException` `ArgumentException` and `FormatException` but not `ArgumentOutOfRangeException`, `IndexOutOfBoundsException` both bounds classes, `IllegalStateException` `InvalidOperationException`, `UnsupportedOperationException` `NotSupportedException`, `NoSuchElementException` `KeyNotFoundException`; a class no clause selects is rethrown. A `try` that is a value is a lambda invoked where it stands, whose branches return their last expressions |
| `e.message` | the message of the IR's exception; a trap of the IR has the .NET message, where the JVM's is its own or none |
| `runCatching { … }` with `.getOrNull()`, `.getOrDefault(v)`, `.getOrElse { … }`, `.isSuccess`, `.isFailure`, or alone as a statement | the `try` it stands for, catching every exception, without the `Result` value itself |
| `fun R.f(…)`, `fun R?.f(…)`, `val R.p get() = …`, in the file or in an object; `x.f()`, `x.p`, `this`, the members of `R` and the other extensions by their names | a function of the module that takes the receiver first (#2368); a member of the receiver's class wins over an extension of the same name, and an extension of a supertype or of `R?` serves where no exact one is declared; extensions of `String`, `Int`, `List<T>` and the other library types the frontend knows |
| `object : I { … }`, `object : B(args) { … }`, as a value, an argument or a result | a class of the module (`f_object1`) derived from the supertypes, whose constructor takes the `val`s and parameters of the function the object reads, and a new instance of it where the expression stands; the private members of the object or class around it that it reads are the module's (`internal`), as Kotlin lets the object read them |
| `a[i, j]`, `a[i] = v`, `a[i, j] += v`, `a[i]++` of a class with `operator fun get`/`set` | a call of its `get` with the indices, of its `set` with the indices and the value (#2388); a compound assignment and a step evaluate the receiver and the indices once, then call `get`, the operator and `set`, the postfix step giving the element's value before it |
| `a + b`, `a - b`, `a * b`, `a / b`, `a % b`, `-a`, `+a`, `!a`, `a++`, `--a` of a class | a call of its `plus`, `minus`, `times`, `div`, `rem`, `unaryMinus`, `unaryPlus`, `not`, `inc`, `dec`; a step assigns the result of `inc` or `dec` to the variable and gives the value before or after |
| `a += b` and the other compound assignments of a class | its `plusAssign` … called once where the class has one, else `a = a + b` |
| `a < b`, `<=`, `>`, `>=` of a class; `x in a`, `x !in a`; `a(x)` | `a.compareTo(b)` compared with 0; `a.contains(x)`, the value tested first; `a.invoke(x)` |
| `a && b`, `a \|\| b` whose `b` needs statements | `b`'s statements run only where `a` does not decide |
| `kotlin.math`: `PI`, `E`, `pow`, `exp`, `expm1`, `ln`, `ln1p`, `log10`, `log2`, `sin` … `tanh`, `asin`, `acos`, `atan`, `cbrt`, `hypot`, `atan2`, `min`, `max`, `roundToInt`, `roundToLong` | the IR's operations in `f64`, a `Float` widened and narrowed back; `min`/`max` order -0 before +0 and keep NaN as the JVM does; `roundToInt`/`roundToLong` round half up and saturate, and a NaN throws `IllegalArgumentException` |
| `coerceIn` of integers with bounds out of order | throws `IllegalArgumentException`, as Kotlin does; bounds that are constants in order need no test |
| annotations | `@JvmStatic`, `@JvmField`, `@JvmOverloads`, `@JvmName`, `@Suppress`, `@Deprecated` and `@Volatile` pass, as they change nothing a program computes in the single-threaded IR; `@Synchronized` passes with the warning [PLY1641](../errors/PLY1641.md) that its lock is dropped (#2361; the IR monitor of #2362 will carry it); `@file:` annotations belong to the file, any other annotation to the declaration after it; any other is refused |
| string templates, `+` with a string, `println` | concatenation of the text of each value: integers in decimal, truth values `true`/`false`, characters their code unit; a floating-point number's text is the JVM's, which the IR has no operation of, and is refused |

## Refusals

| Code | Family |
| --- | --- |
| [PLY1600](../errors/PLY1600.md) | a syntax error, and syntax outside the subset: two `vararg` parameters of one function (kotlinc refuses them as well), `super`, a `try` with neither a `catch` nor a `finally`, a `when` subject that declares a variable, a type test in `when`, function types with a receiver (`Int.() -> Unit`) |
| [PLY1601](../errors/PLY1601.md) | an operator or conversion Kotlin does not have (signed with unsigned, a narrowing compound assignment), `as`, `is`, `!!` |
| [PLY1610](../errors/PLY1610.md) | control flow outside the subset: a missing `else` of a value, a function that can reach its end without a return, a jump without its loop, a loop over anything but a range, an array, a string or a collection, a loop over the entries of a map with one variable, `withIndex()` of anything but a list, an array or a string, a jump out of a `finally` block, a `try` whose every branch throws where no type is expected |
| [PLY1620](../errors/PLY1620.md) | arrays, strings and collections: unsigned and Boolean arrays, the members not listed above, several indices of anything but a class with an `operator fun get`, `+=` of a `var` collection, the indexed assignment of a set, the text of a floating-point number |
| [PLY1630](../errors/PLY1630.md) | functions and names: undeclared names and functions, a named argument of no parameter, given twice, before a positional one out of its place or of a function of the library, a recursion through an expression body without a declared result type (kotlinc refuses it as well), a local function that assigns a `var` of its function, a spread argument of a parameter that is no vararg or of an array of another type, a local extension function or one in a member of a class, a destructuring with more names than its value has components, a lambda whose parameter types are not known, a plain `return` inside a lambda that is a value, `run`/`apply` (their lambda sees the receiver as `this`), a `val` reassigned, `super` outside a class or naming no single supertype, a function without a body outside an interface or an abstract class, a reference to nothing declared, to a member of a library type (`Int::plus`, `String::length`) or to an overload the expected type does not choose, an operator call of a function not marked `operator`, of a class without the operator function or with overloads of it by parameter type, a `compareTo` that gives no `Int`, an extension declared twice, an extension property with a setter or of a `var`, an extension with an expression body whose result type the frontend does not infer |
| [PLY1640](../errors/PLY1640.md) | declared types: a generic function outside the file or not inferred (#2545), a `vararg` parameter of elements other than scalars and strings, a spread into a vararg of strings, enum entries with a body, an enum without entries, a `var` of an enum, an enum `val` whose initializer calls a function or with both a getter and an initializer, a data class without a constructor property or with a plain parameter, destructuring of anything but a data class, type aliases, generic classes and interfaces, delegation with `by`, a supertype the module does not declare, a final class derived from, open and abstract properties and a `var` that overrides one, a class that leaves an abstract member unimplemented, an abstract class constructed, secondary constructors, custom setters, an object used as a value or a type, annotations that change what a program computes (`@Inject`, `@Throws` …), class literals beyond `simpleName` (`C::class`, `::class.java`), `null` where its type is not known or not nullable, the elvis operator of two different nullable types, a `catch` of a class of the module, of a nullable or generic type or of a class the frontend does not know, an extension member of a class or an interface, an `object` expression without a supertype, whose supertypes are all outside the subset, that reads a `var` of its function (which Kotlin shares with it) or a member of the class around it, or that is the value of a property of the file or of an object (the IR initializes those statically) |
| [PLY1641](../errors/PLY1641.md) | a warning, the import goes on: the lock of `@Synchronized` is dropped, as the IR has no monitor yet |

## Verification

The fixtures of `tests/fixtures/kotlin` (scalars, control flow, arrays, functions and kernels - CRC-32,
FNV-1a, Adler-32, xorshift, an integer square root, a deinterlacing kernel) are compiled by the pinned
`kotlinc` and run on every call of `KotlinFixture.Cases`; the outcomes are recorded in
`*.recorded.txt` (`POLYPILER_RECORD=1`). The unit tests hold the interpreter against the recording
(`KotlinFrontendTests`), the acceptance tests of the Kotlin/Java layer hold `kotlinc`, the Kotlin the
backend writes from the imported IR and the C# the C# backend writes from it against it
(`KotlinFrontendDifferentialTests`); the fixtures with classes skip the Kotlin backend, which does not
emit classes yet.

Real code is held the same way: the files of MediaDroyd the frontend translates (`LoadBudget`,
`LoudnessCurve`, `FrameStep`, `RefreshPeriod`, `Ewa`, `FramePacer`, `PicturePlacement`, `SubtitleLook`,
`ReadBackDemand`, `YuvMatrix` of the player, `PresentQueue`, `PlaybackState`, `VideoFormat` of the engine,
`WallMode` of the library; the corpus fixture
`mediadroid.kotlin.player`) are each compiled by `kotlinc` together with a driver of
`tests/fixtures/kotlin/corpus`, and the outcomes recorded in `tests/fixtures/kotlin/corpus/golden`. The
corpus layer holds the interpreter and the C# backend against the recordings (`KotlinCorpusTests`); the
recorder, which needs the corpus and `kotlinc` both, runs by hand.
