# Exceptions

Every way an IR operation fails at run time - a trap - is the throw of an object of an exception
class, one class per trap, arranged in the same hierarchy in C# and JavaScript, so that a `catch`
clause selects the same handler in the source and in every translation.
Related: [repository README](../../README.md) · [classes](classes.md) ·
[optional values](optional-values.md) · [floating-point operations](floating-point-operations.md).

## The classes

The IR's library has the exception classes of .NET, arranged as .NET arranges them
(`IrExceptionClass`); no module declares them and every module may name them:

```text
Exception
├── ArithmeticException
│   ├── DivideByZeroException
│   └── OverflowException
├── IndexOutOfRangeException
├── NullReferenceException
├── InvalidCastException
├── InvalidOperationException
├── ArgumentException
│   └── ArgumentOutOfRangeException
├── KeyNotFoundException
├── FormatException
├── AssertionException
├── NotSupportedException
└── IoError
```

`AssertionException` is the one class .NET has none of: a failed assertion of the source, Python's
`AssertionError`. No trap throws it; a frontend throws it where the source asserts. C# nests a
`public sealed class AssertionException : System.Exception` with the three constructors in a class
that names it, JavaScript declares the error class `AssertionError extends Error`, Python raises the
built-in `AssertionError`.

An exception has a `Message` (a string) and an `InnerException` (an exception or `null`), two
read-only fields of `Exception` that its constructors write: none, the message, or the message and
the inner exception.

`IoError` is the host-neutral error of a host operation that failed ([ADR 0010](../adr/0010-ir-host-layer.md),
#1760). Besides the message it has two read-only fields: `Kind`, the `i32` of an `IrIoErrorKind` (0
`Other`, 1 `NotFound`, 2 `PermissionDenied`, 3 `AlreadyExists`, 4 `IsADirectory`, 5 `NotADirectory`,
6 `InvalidData`, 7 `ValueTooLarge`, 8 `InvalidArgument`), and `Path`, the path it concerns or `null`. An `IoError` a module makes itself has
no path and the kind `Other`, or with the constructor `IoError..ctor(str,i32)`
(`IrExceptionClass.IoErrorOfKind`, #1851) the kind it names: a decode that fails is no operation of
the host and fails with `InvalidData`, and a year beyond C's `int` in Python's `time` is glibc's
`EOVERFLOW`, `ValueTooLarge`, and a sleep past the monotonic clock's limit is Linux's `EINVAL`,
`InvalidArgument` (#2069). C# constructs it as `new IoError(message, kind)`, JavaScript
as `new IoError(message, kind)`, Go as `&plyFileError{kind: kind, err: errors.New(message)}` (#4583); every other backend refuses a module that makes one of a kind or
reads its `Kind` or `Path`: "an IoError of a kind cannot be expressed in …: it has no file system". The IR knows no language's names for it: each language's semantics
table maps the kind onto its own classes. C# nests `public sealed class IoError :
System.IO.IOException` with the public fields `Kind` and `Path`; JavaScript declares the error class
`IoError extends Error` with `kind` and `path`. The backends map their platform's errors onto it: C#
`FileNotFoundException` and `DirectoryNotFoundException` are `NotFound` and
`UnauthorizedAccessException` is `PermissionDenied`; node's `ENOENT`, `EACCES` or `EPERM`, `EEXIST`,
`EISDIR` and `ENOTDIR` are the kinds of their names. A directory and a file in the place of a
directory are found before the platform is asked, so every platform tells them apart alike.
`NotSupportedException` is .NET's own class, `System.NotSupportedException`, the generated
`NotSupportedError extends Error` in JavaScript.

## Traps

Every `IrTrap` is the throw of an object of its class. The interpreter's `IrTrapException` carries
that object (`IrException.Exception`, its class in `IrException.Class`). The table is read by the
tests: a trap without a row fails them, so a trap a later change introduces adds its row here.

| IR class (trap) | C# throws | C# message | JavaScript class | extends | JavaScript message |
| --- | --- | --- | --- | --- | --- |
| `DivideByZeroException` (`DivideByZero`) | `System.DivideByZeroException` | Attempted to divide by zero. | `DivideByZeroError` | `ArithmeticError` | divide by zero |
| `OverflowException` (`IntegerOverflow`) | `System.OverflowException` | Arithmetic operation resulted in an overflow. | `OverflowError` | `ArithmeticError` | integer overflow |
| `ArithmeticException` (`InvalidOperation`) | `System.ArithmeticException` | Function does not accept floating point Not-a-Number values. | `ArithmeticError` | `RangeError` | invalid operation |
| `IndexOutOfRangeException` (`IndexOutOfRange`) | `System.IndexOutOfRangeException` | Index was outside the bounds of the array. | `IndexOutOfRangeError` | `RangeError` | index out of range |
| `ArgumentOutOfRangeException` (`ArgumentOutOfRange`) | `System.ArgumentOutOfRangeException` | the parameter name, as .NET formats it | `ArgumentOutOfRangeError` | `RangeError` | argument out of range |
| `NullReferenceException` (`NullReference`) | `System.NullReferenceException` | Object reference not set to an instance of an object. | `TypeError` (native) | — | the engine's text |
| `InvalidCastException` (`InvalidCast`) | `System.InvalidCastException` | Unable to cast object of type 'A' to type 'B'. | `InvalidCastError` | `TypeError` | invalid cast |
| `InvalidOperationException` (`MissingValue`) | `System.InvalidOperationException` | Nullable object must have a value. | `InvalidOperationError` | `Error` | missing value |
| `InvalidOperationException` (`CollectionModified`) | `System.InvalidOperationException` | Collection was modified; enumeration operation may not execute. | `InvalidOperationError` | `Error` | collection modified |
| `KeyNotFoundException` (`KeyNotFound`) | `System.Collections.Generic.KeyNotFoundException` | The given key 'k' was not present in the dictionary. | `KeyNotFoundError` | `Error` | key not found |
| `ArgumentException` (`DuplicateKey`) | `System.ArgumentException` | An item with the same key has already been added. Key: k | `ArgumentError` | `Error` | duplicate key |
| `ArgumentException` (`UnknownName`) | `System.ArgumentException` | Requested value 'x' was not found. | `ArgumentError` | `Error` | unknown name |
| `FormatException` (`InvalidFormat`) | `System.FormatException` | The input string 'x' was not in a correct format. | `FormatError` | `RangeError` | invalid format |
| `InvalidOperationException` (`FileClosed`) | `System.InvalidOperationException` | Cannot access a closed file. | `InvalidOperationError` | `Error` | file closed |
| `NotSupportedException` (`UnsupportedOperation`) | `System.NotSupportedException` | Stream does not support reading. | `NotSupportedError` | `Error` | unsupported operation |

- **C#.** Where .NET reports the IR's `IndexOutOfRange` as an `ArgumentException`, the backend checks
  first and throws `System.IndexOutOfRangeException` itself (#2600): `ArrayCopy` is the helper
  `ArrayCopy` (both ranges inside their arrays, else the throw, then `Array.Copy`) and `StrSubstring`
  the helpers `CheckedSubstring` and `CheckedSubstringFrom` (the range inside the string, then `String.Substring`),
  in every profile, where `Array.Copy` would throw an `ArgumentException` or an
  `ArgumentOutOfRangeException` and `Substring` an `ArgumentOutOfRangeException`.
- **JavaScript.** A generated class is declared in a module only where it is used, with the classes
  of its chain. A class keeps `RangeError` in its chain where the code generated before these classes
  threw a `RangeError`, so a caller testing `instanceof RangeError` still catches it; for that reason
  `ArgumentOutOfRangeError` extends `RangeError`, not the generated `ArgumentError` (which extends
  `Error`). From ECMAScript 2015 a class is `class X extends Base { constructor(m) { super(m);
  this.name = "X"; } }`; at ECMAScript 5 it is a constructor function that sets `name`, `message` and
  the `stack` of a native error of its root, with `X.prototype = Object.create(Base.prototype)` and
  `X.prototype.constructor = X`. Both give `String(e)` `"X: message"`.
- **`NullReferenceException`** is the engine's own `TypeError`: in code generated from typed IR only a
  member access on `null` raises one, and a check before every access would cost every program.
- **Messages of traps are no part of the cross-language contract**: a trap is compared by its class,
  each language keeps its own text. The interpreter's message is the JavaScript text.
- **`RoundDigits`** with digits outside 0…15 (0…6 for `f32`) traps with `ArgumentOutOfRange`, because
  .NET throws `ArgumentOutOfRangeException` there.

### Python

The **backend** raises the Python class of the trap's class: a built-in exception where one has
exactly the IR's meaning, and otherwise a class the module declares - only where it uses it - that
derives from the built-in exception of the nearest meaning, so that a caller still sees a
`ValueError` or a `TypeError` and an `except` clause selects what the IR's catch clause selects. A
trap is compared by its class, as everywhere; the message is the trap's own text where the backend
raises it (`missing value` and `collection modified` tell the two traps of `RuntimeError` apart),
and Python's own where Python raises (`//` and `%` by zero, an index past the end of a list, an
absent key of a `dict`).

| IR class (trap) | Python raises | derives from |
| --- | --- | --- |
| `DivideByZeroException` (`DivideByZero`) | `ZeroDivisionError` | `ArithmeticError` |
| `OverflowException` (`IntegerOverflow`) | `OverflowError` | `ArithmeticError` |
| `ArithmeticException` (`InvalidOperation`) | `ArithmeticError` | `Exception` |
| `IndexOutOfRangeException` (`IndexOutOfRange`) | `IndexError` (a negative index is checked first: Python would count it from the end) | `LookupError` |
| `ArgumentException` (`DuplicateKey`, `UnknownName`) | `ValueError` | `Exception` |
| `ArgumentOutOfRangeException` (`ArgumentOutOfRange`) | `ArgumentOutOfRangeError`, declared | `ValueError` |
| `FormatException` (`InvalidFormat`) | `FormatError`, declared | `ValueError` |
| `NullReferenceException` (`NullReference`) | `AttributeError`, or the `TypeError` Python raises for a member of `None` | `Exception` |
| `InvalidCastException` (`InvalidCast`) | `InvalidCastError`, declared | `TypeError` |
| `InvalidOperationException` (`MissingValue`, `CollectionModified`) | `RuntimeError` | `Exception` |
| `KeyNotFoundException` (`KeyNotFound`) | `KeyError` | `LookupError` |
| `AssertionException` | `AssertionError` | `Exception` |
| `Exception` | `Exception` | `BaseException` |

A class of the module that derives from an exception class is a Python class that derives from the
Python class of its base; its constructor passes the message to `super().__init__`, and the message
.NET gives where the source gives none - "Exception of type 'X' was thrown." with the name of the
object's class for `Exception`, the library class's own text otherwise. `Message` is the first
argument of the exception (`_ply_message`), `InnerException` its `__cause__`.

**Handling** (#448). `IrThrow` is `raise e`, `IrRethrow` a bare `raise`, `IrThrowExpression` the
call of `_ply_throw(e)`. `IrTry` is `try:` with `finally:` for its finally block, which Python runs on
every way out - the end, `break`, `continue`, `return` and an exception - as the IR does. Its catch
clauses are `except` clauses in order, `except Class as e:` where the clause binds the exception:
the Python classes above keep the hierarchy of the IR's library classes, so Python's first matching
clause is the IR's. Where a clause has a filter, catches `NullReferenceException` (two Python
classes, one of which an `InvalidCastError` extends) or `ArgumentException` (a `ValueError` that is no
`FormatError`), the clauses are one `except Exception as e:`
whose body tests them in order with `isinstance` and the filters and raises again what none selects.
A filter then runs after the finally blocks inside the try; a filter for which that can make a
difference (`IrExceptionFilter.MayRunLate`) is refused with `PLY1851` ("the exception filter … runs
before finally blocks"), as in JavaScript. `IrUsing` is its lowering: the resource bound, then
`try:` the body `finally:` `if r is not None: r.dispose()`.

The **frontend** (#453) imports `raise E`, `raise E("message")`, `raise e` of an exception, bare
`raise` in a handler, and `try` with `except E`, `except (A, B) as e`, bare `except`, `else` and
`finally`. A built-in exception is the class of the IR's library that stands for it; the few the
library has not are classes the module declares beside them, derived from the class Python derives
them from, so that a handler matches as in Python. A class of the module derived from one of them
(`class MyError(ValueError): pass`) is a class derived from that class. `str(e)` is the message.

| Python | IR class | handler of it also catches |
| --- | --- | --- |
| `Exception`, `BaseException` | `Exception` | every exception |
| `ArithmeticError` | `ArithmeticException` | `ZeroDivisionError`, `OverflowError` |
| `ZeroDivisionError` | `DivideByZeroException` | |
| `OverflowError` | `OverflowException` | |
| `ValueError` | `ArgumentException` | `UnicodeEncodeError`, user classes derived from it |
| `TypeError` | `InvalidCastException` | |
| `IndexError` | `IndexOutOfRangeException` | |
| `KeyError` | `KeyNotFoundException` | |
| `AssertionError` | `AssertionException` | |
| `RuntimeError` | `InvalidOperationException` | `NotImplementedError` |
| `LookupError` | declared, derived from `Exception` | `IndexError` and `KeyError` (one catch clause each) |
| `NotImplementedError` | declared, derived from `InvalidOperationException` | |
| `UnicodeEncodeError` | declared, derived from `ArgumentException` | |
| `AttributeError` | declared, derived from `Exception` | |
| `ImportError` | declared, derived from `Exception` | `ModuleNotFoundError` |
| `ModuleNotFoundError` | declared, derived from `ImportError` (#1859) | |
| `struct.error` | declared `error`, derived from `Exception` | |

A declared class records the built-in it stands for (`IrClassType.Builtin`, #2016). The Python backend
writes that built-in in place of a class of its own: `raise struct.error(…)` and `except struct.error`,
`LookupError` as Python's own. `UnicodeEncodeError` records none: Python's takes five arguments and no
message, so the module written back declares a class of that name. The other backends write the declared class, `StructError` for
`struct.error`, a name every target accepts.

The clauses of a `try` are the `except` clauses in source order, one catch clause per class a tuple
names. `else` runs after the body under a flag the body's last statement sets, outside the
protected block, so that the handlers do not catch what it raises; `finally` is the `finally` of a
`try` around both. `raise E from C` raises `E` after evaluating `C`, which is not kept. `return`,
`break` and `continue` in a `finally` block, `with` and `except*` are refused (`PLY1843`), and so is a `yield` inside a `try` with handlers, which the IR has
no form for.

An operation that fails raises the exception CPython raises, as the class of the IR that stands for
it, with CPython's message:

| Python raises | IR class | where |
| --- | --- | --- |
| `ZeroDivisionError` | `DivideByZeroException` | `/`, `//`, `%`, `divmod` by zero, `0.0` to a negative power |
| `OverflowError` | `OverflowException` | an `int` too large for a `float` or a left shift beyond 2**31 - 1 bits, `int()`/`round()` of an infinity, a float power that overflows |
| `ValueError` | `ArgumentException` | a negative shift count, `int()`/`round()` of a NaN, a zero step of `range`, a negative power of an `int` whose sign was not known |
| `AssertionError` | `AssertionException` | a failing `assert` |
| `IndexError` | `IndexOutOfRangeException` | an index outside a list, bytes, a str or a table after a negative one is counted from the end; `pop()` of an empty list |
| `ValueError` | `ArgumentException` | a zero step of a slice, a byte outside 0 to 255 stored into a `bytearray` or made into `bytes`, `chr` outside 0 to 0x10FFFF, `min`/`max` of an empty sequence, `E(v)` of a value no member has, `math.sqrt` of a negative number |
| `TypeError` | `InvalidCastException` | arithmetic on `None`, `ord` of a str that is not one code point |
| `AttributeError` | declared | an attribute of `None` |
| `UnicodeEncodeError` | declared | `str.encode` of a lone surrogate |
| `struct.error` | declared | `struct.unpack` of a buffer of the wrong length, `struct.pack` of an integer outside its field |
| `OverflowError` | `OverflowException` | `int.to_bytes` of a value that does not fit, `struct.pack('f', …)` of a float a binary32 cannot hold |
| a `complex` result | `ArithmeticException` | a negative float to a fractional power (`py-complex-power`) |

### Go

Go has no exception classes: a failure is a run-time panic or an `error` value. The **backend** writes every trap as a panic and leaves the ones Go raises
itself to Go; a panic is compared by its message, without the `runtime error: ` of Go's own:

| IR class (trap) | Go panics with |
| --- | --- |
| `DivideByZeroException` (`DivideByZero`) | Go's own `integer divide by zero` of `/` and `%`; `division by zero` of `math/big` for an integer of any size |
| `OverflowException` (`IntegerOverflow`) | `"integer overflow"`: the checked arithmetic, negation and conversions and the signed division of `MinInt` by -1 (`polyrt.go`), and Go's own `makeslice: len out of range` of a negative length. An index checked to be an `i32` is left to Go's own test, `index out of range`, where the module does not ask for a class of the library ([indexes](../architecture/GO-BACKEND.md#indexes), #3461) |
| `IndexOutOfRangeException` (`IndexOutOfRange`) | Go's own `index out of range [i] with length n` |
| `ArgumentOutOfRangeException` (`ArgumentOutOfRange`) of a list's index | Go's own `index out of range` or `slice bounds out of range`, which does not tell a list from an array |
| `ArgumentOutOfRangeException` (`ArgumentOutOfRange`) of a [view](views.md) | `"argument out of range"`: a part, a copy or an endian access outside it (`polyrt.go`) |
| `ArithmeticException` (`InvalidOperation`) | `"invalid operation"`: the sign of a NaN (`plySign`) |
| `NullReferenceException` (`NullReference`) | Go's own `invalid memory address or nil pointer dereference`; `"null reference"` of the length or a view of a `null` array, `index out of range` of an element of one |
| `InvalidCastException` (`InvalidCast`) | Go's own `interface conversion` error of a type assertion, `"invalid cast"` of the checked accessor of a union of scalars ([unions](unions.md)) and of a cast to a derived class ([classes](classes.md)) |
| a thrown library exception | its message, `panic("…")`; in a module that asks for a class of the library an error type of its class, `panic(plyFormatException("…"))` (#3212) |
| a thrown exception of a class the module declares | the object, `panic(NewCoded("…"))`, whose method `Error` gives the message (#2960) |
| none | `"half of a surrogate pair"`: a string that Go, whose strings hold UTF-8, cannot hold (#2994) |
| none | `"identity of two empty arrays"`: two arrays without elements that a caller or a function of Go's library gives, which Go cannot tell apart (#3001) |

A `try` (#3032) runs its body in a function literal and recovers the panic as an `error`, `finally` is a `defer`
([Go backend](../architecture/GO-BACKEND.md#exceptions)). A clause takes any exception, or those of a class
the module declares (#2960), which is an error type of its own, `err.(*Coded)`. One for
another class of the library (#3212) takes its error type and the traps whose texts above are of the class; where a body may index
arrays and lists, whose panics have one text, a clause that takes only one of them is `PLY2160`. Error results are #693.

The **frontend** imports `panic(s)` of a string as the throw of an `Exception` with the message `s`,
Go's `integer divide by zero` as `DivideByZero`, an index outside a slice as `IndexOutOfRange`, the
panic `negative shift amount` of a shift by a negative count as an `ArithmeticException` with that
message, and `make` of a length outside 32 bits as `IntegerOverflow`. Go's `MinInt / -1`, which wraps,
traps nowhere.

## Handling

The IR has `IrTry(Body, Catches, Finally)` with clauses `IrCatch(Class, Local?, Filter?, Body)`,
`IrThrow(e)`, `IrRethrow` (only inside a catch clause) and `IrThrowExpression(T, e)` where a value
stands. `IrThrow` states the semantics once for every implementation:

- The clauses are tested in order; a clause selects an exception that is an object of its class and
  whose filter, if any, is true. A filter runs in the first pass, **before** any `finally` block
  between the throw and the handler (ECMA-335 Partition I, 12.4.2); a filter that throws is false.
- `finally` runs on every way out - the end, `break`, `continue`, `return` (whose value is computed
  before it runs) and an exception. An exception thrown in `finally` replaces the one in flight.
  Nothing jumps out of a `finally` block (C# has no form for it: CS0157), which the verifier checks.
- `throw;` rethrows the caught object unchanged; `throw null` traps with `NullReference`.
- A class of a module derives from any library class; the library constructors are none, the message,
  and the message and the inner exception. Without a message `Exception` words one for the class of
  the object - "Exception of type 'X' was thrown." - and every other library class gives its own.

The interpreter tests the clauses in a .NET exception filter, which gives the CLR's two passes.

## Frontends

- **C#:** `try`, `catch`, `catch (T)`, `catch (T e)`, `when` filters, `finally`, `throw e`, `throw;`,
  throw expressions (`x ?? throw …`, `c ? v : throw …`) and `=> throw …` as any body, classes deriving from `Exception` or a class
  of the table with the constructors `()`, `(string)`, `(string, Exception)`, `Message` and
  `InnerException`. The guards of `ArgumentOutOfRangeException` (#2923) - `ThrowIfNegative`, `ThrowIfZero`,
  `ThrowIfNegativeOrZero`, `ThrowIfEqual`, `ThrowIfNotEqual`, `ThrowIfGreaterThan`, `ThrowIfLessThan` and
  their `OrEqual` forms - on integers and `char` are the check they make and the throw; the parameter name
  and .NET's message are not kept, as for a trap. On floating-point numbers they are refused: .NET's
  `CompareTo` orders NaN and `IsNegative` holds for -0.0.
  `ArgumentNullException.ThrowIfNull` and `throw new ArgumentNullException()` or `(paramName)` (#2957), as a
  statement or behind `??`, throw a class the module declares, derived from `ArgumentException`, with .NET's
  message: `Value cannot be null. (Parameter 'data')`. A guard of a value that is never `null` - a number, a
  struct, a `static readonly` table - leaves only what evaluating the value does. The class has no other use:
  methods of .NET throw it where the IR traps with `NullReference`, so a `catch`, a type test, a variable or a
  derived class of it, which would miss those, is refused by name.
  The constructors that name a parameter (#3039) - `ArgumentException(message, paramName[, inner])`,
  `ArgumentOutOfRangeException(paramName[, message])`, `(paramName, actualValue, message)` and, thrown,
  `ArgumentNullException(paramName, message)` - put the name and the value into the message as .NET does:
  `Bad. (Parameter 'level')`, then on a line of its own `Actual value was 12.` The line break is `\n`
  everywhere, where .NET takes the one of the platform. The parameter name has to be a constant and the
  message must not be nullable; `ParamName` and `ActualValue` cannot be read. The C# backend still writes the
  message of an `ArgumentOutOfRangeException` as its parameter name (#3040).
  `System.IO.InvalidDataException` and `System.IO.EndOfStreamException`, which no operation of the IR throws,
  are classes the module declares (#2913, #3934): sealed, derived from `Exception`, with those of their three constructors the
  source calls and .NET's text for one made without a message. The module then carries the caveat
  **`cs-exception-class`**: a caller outside it that catches the class of .NET does not catch the
  module's, one that catches `System.Exception` does. A module that sorts by a comparison of the source carries
  **`cs-sort`** (#3937): what the comparison throws leaves the sort as it is, where .NET wraps it in an
  `InvalidOperationException`. Any other library exception class - `IOException`,
  the base class of `EndOfStreamException` in .NET, and the others derived from it among them, since a host operation throws `IoError` -
  and any other member of an exception are refused by name (`PLY1002`).
- **JavaScript:** `try`, `catch (e)`, `catch`, `finally`, `throw`, classes that `extend Error`, `RangeError` or `TypeError` with
  `super(m)` and `super(m, { cause })`, such a class without a constructor down to `Error`, whose implicit
  `constructor(...args) { super(...args); }` hands `new E()`, `new E(m)` and `new E(m, { cause })` on as
  `super` would, through every class between (#3677), `new Error(m)`, `new Error(m, { cause })`, `new RangeError(…)` and `new TypeError(…)`
  of the same arguments, each the library exception its class stands for (#2499), `e.message`,
  `e.cause`, the name of an error (#3703) - `e.name`, `String(e)`, `e.toString()`, a template hole and
  `'…' + e` give node's `name: message`, the name alone for an empty message and the message alone for an
  empty name; `this.name = '…'` and `e.name = '…'` are a field of the topmost class over the native one, which starts
  as that one's name, where the file may see the name (a read of it, the text of a caught error, or a throw no `try`
  catches when the name is not the class's own), and are dropped elsewhere; an error no store names has the name of node's
  class (#4717): the native class its own one extends, or for a caught error a type test of the classes that stand for one,
  `RangeError` for `ArithmeticException`, `IndexOutOfRangeException` and `ArgumentOutOfRangeException`, `TypeError` for
  `NullReferenceException`, `InvalidOperationException` (an absent value read) and `InvalidCastException`, `SyntaxError` for
  `FormatException` (`BigInt('q')`), `Error` for every other, with only the tests of classes the module can throw; the name is
  refused (`PLY1102`) in a file that may throw an error of node's the IR has no class for, the `ReferenceError` of a global nothing
  defines or the `QuotaExceededError` of `crypto.getRandomValues`; a class with the field has its text as its own (`IrClassType.Text`), which C# writes as `ToString`,
  the text .NET prints for an unhandled exception, and the JVM backend as `toString()`, which `java` prints for one (#4396); Rust (#3764), Perl (#3765) and Python (#3766) print their
  own uncaught text as before; `console.log(e)` stays refused, as node writes the stack -, and `instanceof` a class of the file, `Error` (every exception), `RangeError` (the
  arithmetic family: besides one the source throws, only a `BigInt` division by zero and an invalid
  array length raise it) and `TypeError` (`NullReferenceException`: besides one the source throws, in a
  typed import only a member access on `null` raises it). An error made without a message has the
  empty message, as in JavaScript, not the text of the library.
  A catch catches every exception into its binding and keeps the tests of its block as type tests;
  `throw e` of a binding that is never assigned is the rethrow. `return`, `break` and `continue`
  leaving a `finally` block, `instanceof` another native error and `new` of one are refused
  (`PLY1102`). A thrown value that is not an `Error` is accepted only where
  nothing observes it - a catch without a binding or with one it never reads - and is then the throw
  of an `Error`; where a catch reads it or it can leave the function it is refused with `PLY1107`
  ("a thrown value that is not an Error reaches {place}, which observes it"). A string that leaves
  the function - `throw 'Result() not implemented'` of a base class the Cipher framework leaves to
  its derived ones (#1365) - is an `Error` whose message is the string, with the caveat
  **`js-throw-string`**: JavaScript's caller receives the string itself.
- **Python:** see [Python](#python) under Traps: the exceptions of the frontend and of the backend are
  one table each there.

- **Rust:** see [Rust](#rust), which covers both directions.
- **Kotlin:** see [Kotlin](#kotlin), which covers both directions.

## Forms per profile

| Construct | C# below 6 (`net2.0`, `net3.5`) | C# 6 (`net4.6`) | C# 7 and later |
| --- | --- | --- | --- |
| `try`/`catch`/`finally`/`throw`/`throw;`, classes, `InnerException` | native | native | native |
| filter `when (c)` | one `catch (global::System.Exception caught)` whose block tests the clauses in order (`T e = caught as T; if (e != null && c) … else throw;`) where the filter may run late; otherwise `PLY1053` | native | native |
| throw expression | helper `static T Throw<T>(global::System.Exception e) { throw e; }` | helper | native |

| Construct | ES5 | ES2015, ES2017 | ES2020 | ES2022 |
| --- | --- | --- | --- | --- |
| class of an exception | constructor function setting `message`, `stack`, `name` on an `Object.create` chain | `class X extends Base` with `super(m)`, several constructors as branches of one | same | same, `super(m, { cause })` from `Error` |
| inner exception | `this.cause = inner` | `this.cause = inner` | same | native `{ cause }` |
| catch clauses | one `catch (e)` testing `if (e instanceof A) … else if (e instanceof B) … else throw e;` in source order | same | same | same |
| catch without binding | `catch ($e)` | same | `catch { … }` (ECMAScript 2019) | same |
| filter | joined to the `instanceof` test where it may run late; otherwise `PLY1152` | same | same | same |
| `throw;` | `throw e;` of the binding | same | same | same |
| throw expression | helper `$throw(e)` | same | same | same |

A test for `NullReferenceException` is `e instanceof TypeError && !(e instanceof InvalidCastError)` in
a module that casts, `e instanceof TypeError` otherwise; one for `ArgumentException` also takes the
`ArgumentOutOfRangeError`, which extends `RangeError`. The inner exception is read as
`$cause(e)` - `null` where an error has no `cause`.

**The filter rule** (`IrExceptionFilter.MayRunLate`): a target without exception filters - C# below 6,
JavaScript at every level - can only catch first and test after, when the `finally` blocks inside the
try have already run. That gives the same result exactly when the filter has no effect, cannot trap
and reads no variable such a `finally` block writes; the clauses after it are still tried, since one
catch block tests them all in order. Any other filter is refused with "the exception filter … runs
before finally blocks; it cannot be expressed in profile '{profile}'" - `PLY1053` in C#, `PLY1152` in
JavaScript. The emulation that would catch and rethrow runs the `finally` block first ("F,W,C" in node
where .NET logs "W,F,C"), which is why it is never written.

## Resource scopes

`IrUsing(Resource, Initializer, Dispose, Body)` is C#'s `using` (ECMA-334, the using statement):
the initializer is evaluated and bound to the resource, a read-only local; the body runs; on every way
out of it - the end, `break`, `continue`, `return` (whose value is computed before) and an exception -
`Dispose()` is called through the interface of cleanup unless the resource is `null`. It is exactly
`IrUsing.Lowered()`, `{ r = e; try { body } finally { if (r != null) r.Dispose(); } }`, which the
interpreter runs, so the rules of `finally` above hold: an exception thrown by `Dispose` replaces the
one leaving the body. Several resources are scopes nested in the order they are acquired, so they are
disposed in the reverse order; when two `Dispose` calls throw, both run and the outer one's exception
leaves. The interface of cleanup is `IrDisposable`: an interface the module declares with
`IsDisposable` set and the one method `Dispose()`, which the verifier checks, as it checks that the
resource implements it and that nothing assigns the resource.

| Construct | C# 2 - 7.3 (`net2.0` … `net4.8`, `netstandard2.0`) | C# 8 and later (`netstandard2.1`, `netcoreapp3.1`, `net8.0`, `net10.0`) |
| --- | --- | --- |
| using statement, several declarators, stacked statements | native, one `using (…)` per resource, stacked where a scope holds only the next | same |
| using declaration | `using (…) { rest of the block }` | native `using var r = …;` (row `using declaration`, C# 8; CS8370 at 7.3) |
| `IDisposable` | `global::System.IDisposable`; the module declares no interface of its own | same |

| Construct | ES5 (with or without typed arrays) | ES2015, ES2017, ES2020, ES2022 |
| --- | --- | --- |
| one resource | `var r = e; try { … } finally { if (r != null) r.Dispose(); }` | `const r = e; try { … } finally { if (r != null) r.Dispose(); }` |
| several resources | nested `try … finally`, the first acquired outermost | same |
| resource class | constructor function with `Dispose` on the prototype | `class` with a `Dispose` method |

No JavaScript level a profile targets has Explicit Resource Management, so `try`/`finally`
(ECMAScript 3) is the only form; the `const`/`var` choice is the row `const`.

Go writes a scope as a deferred call, `r := NewReader(n)` and `defer r.Dispose()`, of the function where nothing
follows the scope, otherwise of a function literal ([Go backend](../architecture/GO-BACKEND.md#exceptions), #3653).

- **C# frontend:** `using (T r = e) S`, `using (T a = e1, b = e2) S`, `using (e) S` (the value held in
  a hidden local, so assigning the variable `e` names inside `S` changes nothing), stacked statements,
  `using var r = e;` and `using T r = e;` (the scope is the rest of the block), over classes of the
  file that implement `System.IDisposable`, with `Dispose` public or an explicit implementation, and
  over references of the type `IDisposable`. `await using` ("'await using' is not supported yet"), a
  resource of a struct type, a `ref struct` with a pattern-based `Dispose`, a resource of a library
  class and a finalizer are refused with `PLY1002`.
- **JavaScript frontend:** a `try … finally` that disposes is an `IrTry` and stays one, also in C#
  (recovering `using` from it is O0257). A `using` or `await using` declaration is the parser's syntax
  error (`PLY1100`), a `[Symbol.dispose]` or `[Symbol.asyncDispose]` method of a class `PLY1102`.

## C++

C++ throws an exception as a value and a handler names it by a reference (#4095). An exception class of the module is a
class with its base class, its fields and its constructors: `Above` over `Exception` derives from `std::runtime_error`,
one over a library class from the class of `std` the backend throws for that one. A class that only hands its message on
is written in the header alone.

| IR | C++ |
| --- | --- |
| `catch Above e` | `catch (const Above& e)`; without `const` where the handler writes a field |
| a parameter of an exception class | `const Above& e` |
| `e is Below`, `((Below)e).Extra` | `dynamic_cast<const Below*>(&e) != nullptr`, `dynamic_cast<const Below&>(e).extra` |
| the throw of what the handler has caught | `throw;` |
| a variable, a result | a value: `Above e = Above("m", 3);`; another name of an exception that a handler or a parameter names is a reference, `const Above& k = e;` |

An assignment copies an exception, while the IR has two names of one object. The backend therefore refuses with
`PLY1450`, each by name: an exception kept where its class is not known (a copy of it as its base class would lose the
rest), a write to one that has two names, `null` for an exception, a container or a field that holds one, a closure over
the exception of a handler, and a method, a static field, an interface or a container among the members of an exception
class. An inner exception that nobody reads is left out with its parameters; one that is read is refused. An
optional may be given a new exception and be tested for one; what it holds cannot be worked with.

The classes of `std` are fewer than those of the IR and derive from each other in another way, so that `std::out_of_range`
is thrown for three library classes and `std::logic_error` is above most others (#4139). A library class a clause, a test
or a cast asks for is therefore a class of the module, `class KeyNotFoundException : public std::out_of_range`, which the
operations throw as well; the caller of the module still catches the class of `std`. A module that asks for none has none.
A number read or written outside of a view is then an `ArgumentOutOfRangeException`, by `ply_load_view` and `ply_store_view`, and an
element outside of it an `IndexOutOfRangeException` (#4694).
`OverflowException`, `DivideByZeroException` and `InvalidCastException` have a class of `std` each and keep it.

| IR | C++ |
| --- | --- |
| `catch InvalidOperationException` | `catch (const InvalidOperationException&)` |
| `catch ArithmeticException`, `catch ArgumentException`, whose library classes derive from other classes of `std` | `catch (const std::exception& e)` that tests for each and throws on what is none; a parameter is `const std::exception& e` |
| a filter in front of a clause that may take the same exception | one `catch (const std::exception& ply_caught1)` that tries the clauses in their order, `if (const auto* e = dynamic_cast<const Below*>(&ply_caught1); e != nullptr && e->code > 3)`, and ends in `else { throw; }` |
| any other filter | `if (!filter) throw;` at the start of the handler |

A filter runs after the `finally` blocks inside the `try`, not before them as in .NET.

A `finally` block and the `Dispose` of a `using` are run by a guard, a variable whose destructor runs them on every way
out. A destructor must not throw while an exception unwinds the stack, or the program ends (#4171). Where the block may
throw, a handler therefore runs it, and its exception takes the place of the caught one:

```cpp
auto ply_guard1 = ply_finally_throwing([&]() { last(n); });
try {
  body(n);
  return s;
} catch (...) {
  ply_guard1.run();
  throw;
}
```

A block that only computes, makes an empty container, assigns variables and fields of an object known to be there, and calls functions that do no
more than that keeps `ply_finally` alone. Where the block throws behind a `return`, clang leaks the memory of the result,
a string or a container (seen with 23.1.7, not with g++); the exception and all values are right.

## Perl

**Backend.** An exception of a library class is the text `Kind: message` perl dies with, one kind per class:
`DivideByZero` (perl's own `Illegal division by zero` too), `Overflow`, `ArithmeticException`, `IndexOutOfRange`,
`NullReference`, `InvalidCast`, `InvalidOperation`, `ContractViolation` for `ArgumentException`, `ArgumentOutOfRange`,
`KeyNotFound`, `InvalidFormat`, `Assertion`, `NotSupportedException`, `IoError`, and `User` for `Exception` itself. A
handler of `ArithmeticException` takes `DivideByZero` and `Overflow`, one of `ArgumentException` takes
`ArgumentOutOfRange`, and no other class takes another's kind (#4258).

An exception class of the module is a package of its own (#4096, #4558): a blessed hash in every object model, with the
`kind` of the library class it derives from, its `message` and its fields. Its constructor runs, its methods are called
as those of any class, and a handler of it asks `UNIVERSAL::isa`, so that it takes the classes derived from it as well;
a handler of its library class finds the kind. A constructor that gives no message leaves .NET's ("Exception of type 'X' was thrown.",
or the library class's own). The text of a library class has no room for an inner exception: where the module reads one, an
exception made with one is a hash as well, and that of a text is `undef`.

**The runner** ([#440](https://github.com/Hawkynt/Polypiler/issues/440), `PerlTrapTable`) classifies what
a sub died with: perl's own `Illegal division by zero` and `Illegal modulus zero` are `divide-by-zero`,
its own `Can't use an undefined value as …` is `null`;
a message that starts with a canonical kind and a colon is that kind's class (`Overflow` `overflow`,
`IndexOutOfRange` `bounds`, `NullReference` `null`, `ContractViolation` and `ArgumentOutOfRange` `invalid-argument`,
`Unreachable` `unreachable`); an exception object is `other:` and its class (`ref($@)`); every other
message `other:` and the message without its location and non-word characters. The native name is the
first line of the message without the ` at <file> line <n>.` perl appends, as in
`!divide-by-zero Illegal division by zero`.

**The backend** writes a trap as `die "<Kind>: …\n"` and reads the kind back in a handler. A null array needs no test of its own
(#4339): `@{$a}` read for its elements or their number dies with perl's `Can't use an undefined value as an ARRAY reference`, which a
handler takes for `NullReference`. So an index is checked against the number of elements, `$i < @{$a} && $i >= 0`, not against
`$#{$a}`, which makes an empty array of `undef`. Where perl would go on with `undef` - the length and the other operations of a
string, a loop over an array - and a null of the module may arrive, the value is `($s // die "NullReference: null string\n")`.

## Rust

**Frontend.** A Rust panic has no type and no handler in the imported subset; it becomes the throw of the class of
its kind: an arithmetic overflow, a shift amount out of range, `MIN / -1` and `MIN % -1`
`OverflowException`; a zero divisor `DivideByZeroException`; an index or a range outside a slice, an
array or a `Vec` `IndexOutOfRangeException`; `unwrap()` of a `None` or an `Err`, `expect("msg")`,
`step_by(0)`, `assert!` and its relatives, `panic!`, `todo!`, `unimplemented!`, `unreachable!` and
unequal lengths of `copy_from_slice`, a byte range of text off a char boundary, past its end or reversed
and `to_digit` with a radix above 36 `InvalidOperationException` with Rust's message; indexing a map by
an absent key the IR's `KeyNotFound` trap; `clamp` with `min > max` the `Clamp` trap (`ArithmeticException`). The class is compared with rustc's panic, the message is not
([the Rust frontend](../architecture/RUST-FRONTEND.md)).

**Backend.** A trap is a panic whose message is the name of the IR trap, in every build mode, and a
crate has no handler for it. The verification classifies the panic by its first line (`RustTraps`),
which also reads the messages of Rust's own panics. An exception of a class of the module is an
object, `Rc<PlyError>` (its class as a number, its message, its inner exception), handed back as the
`Err` of a `Result` by every function between the throw and the handler; see
[the Rust backend](../architecture/RUST-BACKEND.md#exceptions).

| IR trap | Rust | Message |
| --- | --- | --- |
| `IntegerOverflow` | `checked_add(…).expect(…)`, `checked_neg`, `checked_abs`, `T::try_from(…).expect(…)`, `ply_f2i_trap_<t>`, `checked_div`/`checked_rem` of `MIN / -1` | `IntegerOverflow` (a `try_from` adds `: TryFromIntError(())`) |
| `DivideByZero` | `ply_div_<t>`, `ply_rem_<t>` | `DivideByZero` |
| any trap a library helper throws | `panic!("<trap>")` for the throw of a library exception | the trap's name; for a class several traps share, the first of them (`InvalidOperationException` is `MissingValue`, `ArgumentException` `DuplicateKey`) |

| IR | Rust |
| --- | --- |
| `throw new X(…)` of a class of the module | `break 't0 e` inside a `try` body, `return Err(e)` from a function that propagates, `ply_unhandled(&e)` - a panic with the class's name - from a public one |
| `catch (X e) when (f)` | `if ply_is(error.class, <X>) && f { … }`, the next clause in the `else`, the exception going on after the last |
| `throw;` | the caught exception going on, `Rc::clone(&error)` |
| `e.Message`, `e.InnerException` | `e.message.clone()`, `e.inner.clone()` |
| `throw new InvalidOperationException(…)` with a clause of its class around it in the function | an exception like the module's own, `ply_error(7, …)`; without one a trap |
| `try { … } finally { … }`, with or without catch clauses | the body a labelled block every way out of which leaves it first - `thrown = Some(e)`, `returned = Some(v)`, `jumped = 1`, or the block's value where it is left one way only - then the `finally`, then the way out made |
| `catch (X) when (f)` with a `finally` between it and the throw | the clause chosen at the throw, before the `finally`: `(e, selected)` leaves, the handler a chain over `selected` |

Under the default trap policy `panic` a catch clause of a class a trap belongs to stands only around
code that cannot trap, since a trap is a panic no clause sees; catching a trap (`exceptions/Traps`) is
refused with `PLY1560`. A filter with a `finally` between it and the throw runs first, as .NET runs it
(`exceptions/order` gives "W,F,C" under both policies). Under both policies a filter that may trap, one
behind a handler whose own body holds a `finally`, and one around a call of a function that may run a
`finally` while the exception leaves it are refused with `PLY1560`, each naming why. Rust's own messages (`attempt to divide by zero`,
`index out of bounds`, `called Option::unwrap() on a None value`, …) map to the traps their class
stands for.

**The trap policy `result`** (`--trap-policy result`, [ADR 0008](../adr/0008-rust-trap-policy.md)) makes
every trap an error value, so that nothing panics and a catch clause sees a trap. Every function a trap
can leave returns a `Result`; a function nothing can leave keeps its type.

| IR trap | Rust under `result`, module without exceptions | Rust under `result`, module with exceptions |
| --- | --- | --- |
| `IntegerOverflow` | `a.checked_add(b).ok_or(Error::IntegerOverflow)?`, `T::try_from(x).map_err(\|_\| Error::IntegerOverflow)?` | the same with `ok_or_else(\|\| ply_trap(3))?`, an `OverflowException` |
| `DivideByZero` | `if b == 0 { return Err(Error::DivideByZero); }` in `ply_div_<t>`, called with `?` | `ply_trap(2)`, a `DivideByZeroException` |
| `IndexOutOfRange` | `*a.get(i).ok_or(Error::IndexOutOfRange)?`, `get_mut` for a store | `ply_trap(4)`, an `IndexOutOfRangeException` |
| `NullReference`, `MissingValue`, `InvalidCast` | `x.as_ref().ok_or(Error::NullReference)?`, `o.ok_or(Error::MissingValue)?` | the exception of the trap's class |
| inside a `try` body | - | `match x { Some(value) => value, None => break 't0 ply_trap(4) }` |
| throw of a library exception | `return Err(Error::<its trap>)` | the exception with its message, as a throw of the module's own |

`Error` is `#[repr(u16)] pub enum Error` in `src/error.rs`, re-exported from `src/lib.rs`, with the codes
`DivideByZero = 1`, `IntegerOverflow = 2`, `IndexOutOfRange = 3` and the other traps from 4, and
`Display` printing the trap's name. A helper of strings and collections that traps (a list's index, an
enum's or a number's parse, a cast, a view) gives the trap as its value there and the call checks it
(`ply_list_index(i, n).ok_or(Error::ArgumentOutOfRange)?`). A call of a helper that panics and has no such
form, a trap inside a closure, a step of locked module state and a type named `Error` are refused with
`PLY1552`.

## JVM bytecode

**Backend.** A library exception is the class of the JDK of the nearest meaning, and a trap is what the
JVM or the JDK throws for it. Several classes of the IR share one of the JDK; a module whose handlers
tell them apart has classes of its own for them, so that a handler takes what it takes in .NET.

| IR class (trap) | JVM class | in a module that names |
| --- | --- | --- |
| `ArithmeticException` | `ArithmeticException` | |
| `DivideByZeroException` | `ArithmeticException` | |
| | `<Module>$DivideByZeroException`, an `ArithmeticException` | `DivideByZeroException` |
| `OverflowException` | `ArithmeticException` | |
| | `<Module>$OverflowException`, an `ArithmeticException` | `OverflowException` |
| `IndexOutOfRangeException` | `IndexOutOfBoundsException`, of which those of an array and a string derive | |
| `NullReferenceException` | `NullPointerException` | |
| `InvalidCastException` | `ClassCastException` | |
| `InvalidOperationException` | `IllegalStateException`; a changed collection throws `ConcurrentModificationException` | |
| | `IllegalStateException` for a changed collection too | `InvalidOperationException` |
| `ArgumentException` | `IllegalArgumentException` | |
| `ArgumentOutOfRangeException` | `IllegalArgumentException`, and `IndexOutOfBoundsException` for an index outside a list | |
| | `<Module>$ArgumentOutOfRangeException`, an `IllegalArgumentException` | the class, `ArgumentException` or `IndexOutOfRangeException` |
| `KeyNotFoundException` | `NoSuchElementException` | |
| `FormatException` | `NumberFormatException`, an `IllegalArgumentException` | |
| | `<Module>$FormatException`, a `RuntimeException` | `ArgumentException` |
| `AssertionException` | `RuntimeException` | |
| | `<Module>$AssertionException`, a `RuntimeException` | `AssertionException` |
| `NotSupportedException` | `UnsupportedOperationException` | |
| `IoError` | `java.io.IOException` | |
| `Exception` | `Exception` | |

A module **names** a class where a catch clause, a type test or a cast has it
([#3086](https://github.com/Hawkynt/Polypiler/issues/3086),
[#3094](https://github.com/Hawkynt/Polypiler/issues/3094)). In every other module nothing can see the
difference, and the classes of the JDK stay. Where the class is the module's own:

- An access of an `ArrayList`, `Math.addExact` and its siblings and `BigInteger.intValueExact` and its
  siblings go through a static method that translates the exception and keeps the message of the JDK; the
  check itself is made once, as before.
- The divisor of an integer division or remainder is checked before it (`$divisor`), unless it is a
  constant other than zero: the `ArithmeticException` of `idiv` does not say what failed, since HotSpot
  leaves the message out of a preallocated one.

## Kotlin

**Backend** ([the Kotlin backend](../architecture/KOTLIN-BACKEND.md)). A trap is the throw of the JVM
exception of its class; where the JVM has no class of the IR's meaning the file declares one, only where
it throws it, deriving from the JVM class of the nearest meaning, so that a caller still catches an
`ArithmeticException` or an `IllegalArgumentException`. A trap is compared by its class, as everywhere;
the only messages the comparison reads are those of `ArithmeticException`, which the JVM throws for a
division by zero and `Math.*Exact` for an overflow.

| IR class (trap) | Kotlin throws | Message where the backend throws |
| --- | --- | --- |
| `DivideByZeroException` (`DivideByZero`) | the JVM's own `ArithmeticException("/ by zero")` of `/` and `%`; a throw of the class a declared `DivideByZeroException : ArithmeticException` | - |
| `OverflowException` (`IntegerOverflow`) | `ArithmeticException("integer overflow")` of a helper, `ArithmeticException("integer overflow"/"long overflow")` of `Math.addExact` and its siblings; a throw of the class a declared `OverflowException : ArithmeticException` | integer overflow |
| `ArithmeticException` (`InvalidOperation`) | `ArithmeticException` with .NET's message | Function does not accept floating point Not-a-Number values. |
| `IndexOutOfRangeException` (`IndexOutOfRange`) | the JVM's `ArrayIndexOutOfBoundsException` and `StringIndexOutOfBoundsException`; `IndexOutOfBoundsException` of the copy helper and of a throw | index out of range |
| an array created with a negative length (`IntegerOverflow`) | the JVM's `NegativeArraySizeException` | - |
| `NullReferenceException` (`NullReference`) | `NullPointerException` | - |
| `InvalidCastException` (`InvalidCast`) | `ClassCastException` | - |
| `InvalidOperationException` (`MissingValue`, `CollectionModified`) | `IllegalStateException`; the JVM's `ConcurrentModificationException` | missing value, collection modified |
| `KeyNotFoundException` (`KeyNotFound`) | `NoSuchElementException` | - |
| `ArgumentException` (`DuplicateKey`, `UnknownName`) | `IllegalArgumentException` | duplicate key, unknown name |
| `ArgumentOutOfRangeException` (`ArgumentOutOfRange`) | a declared `ArgumentOutOfRangeException : IllegalArgumentException` | - |
| `FormatException` (`InvalidFormat`) | a declared `FormatException : RuntimeException` | - |
| `AssertionException` | a declared `AssertionException : RuntimeException` | - |
| `Exception` | `Exception` (`java.lang.Exception`, which every exception above derives from) | - |

A JVM that throws a preallocated exception from compiled code (HotSpot's `OmitStackTraceInFastThrow`)
leaves out the message of its implicit `ArithmeticException`, which only a division by zero raises:
an `ArithmeticException` without a message is a division by zero.

**The runner** ([#426](https://github.com/Hawkynt/Polypiler/issues/426), `KotlinTrapTable`) classifies by the
issue's table: `ArithmeticException` with the message `/ by zero` (or none) `divide-by-zero`, otherwise
`overflow`; `ArrayIndexOutOfBoundsException`, `IndexOutOfBoundsException`, `StringIndexOutOfBoundsException`
and `NegativeArraySizeException` `bounds`; `NullPointerException` `null`; `IllegalArgumentException`
`invalid-argument`; `NoWhenBranchMatchedException` and `IllegalStateException` `unreachable` for the message
`unreachable`; every other `Throwable` `other:` and its simple name.

**Frontend** ([the Kotlin frontend](../architecture/KOTLIN-FRONTEND.md)). `throw` of `Exception`,
`RuntimeException`, `ArithmeticException`, `IllegalArgumentException`, `IllegalStateException`,
`UnsupportedOperationException`, `IndexOutOfBoundsException`, `ArrayIndexOutOfBoundsException`,
`NullPointerException`, `ClassCastException`, `NoSuchElementException`, `NumberFormatException`,
`IOException`, `java.io.FileNotFoundException` and `java.io.EOFException` is
the throw of the library class of the same meaning (`IllegalStateException` is
`InvalidOperationException`, `UnsupportedOperationException` `NotSupportedException`, the three of
`java.io` an `IoError`, of the kind `NotFound` for `FileNotFoundException` and `Other` else, with
"I/O error occurred." where no message is given, #2720); `require` throws
`ArgumentException` with "Failed requirement.", `check` and `error` `InvalidOperationException`. Kotlin's
own arithmetic needs no exception the IR's does not: the smallest value divided by -1 wraps, through a
function of the module.

`try`/`catch`/`finally` (#2368) is an `IrTry` with one catch for each library class the clauses select,
deepest first, so the first clause whose JVM class matches runs:

| Kotlin catches | IR classes selected |
| --- | --- |
| `Throwable` | every class |
| `Exception` | every class but the two errors of an initializer (#3968) |
| `RuntimeException` | every class but those and `IoError` (#2720) |
| `Error`, `LinkageError`, `ExceptionInInitializerError`, `NoClassDefFoundError` | the errors of an initializer, where an object of the program may raise them; refused elsewhere (#3968) |
| `IOException` | `IoError` (#2720) |
| `FileNotFoundException` | `IoError` of the kind `NotFound`, `IsADirectory` or `PermissionDenied`, the kinds `FileInputStream`, `FileOutputStream` and `File.readText` throw it for (#2720, #2745) |
| `ArithmeticException` | `ArithmeticException` (a division by zero, an overflow) |
| `IllegalArgumentException` | `ArgumentException`, `FormatException`, not `ArgumentOutOfRangeException` |
| `NumberFormatException` | `FormatException` |
| `IllegalStateException` | `InvalidOperationException` |
| `UnsupportedOperationException` | `NotSupportedException` |
| `IndexOutOfBoundsException` | `IndexOutOfRangeException`, `ArgumentOutOfRangeException` |
| `NullPointerException` | `NullReferenceException` |
| `ClassCastException` | `InvalidCastException` |
| `NoSuchElementException` | `KeyNotFoundException` |

An exception that leaves the initializer of an object or a companion (#3968) is the `cause` of an
`ExceptionInInitializerError`, and every later use of the object throws a `NoClassDefFoundError` with the JVM's message
(`Could not initialize class p.q.Outer$C`). Both are classes of the module, which has them where an initializer may throw
and the program has a `catch` or a `runCatching`; in a program without either the exception keeps its class. Three things
differ from the JVM: the `NoClassDefFoundError` has no `cause`, where the JVM's names the first exception and its thread,
that of a class whose superclass failed names the superclass, and an array property is made where the module is loaded, so
an element that throws does so there. An exception in an initializer of the file is not wrapped.

`e.cause` is the IR exception's inner exception. `e::class.simpleName` is the JVM's name of the class the exception has.
An index outside, an `IoError` and a plain `Exception` stand for several classes of the JVM each: their name throws an
`UnsupportedOperationException` that says so.

`java.nio.ByteBuffer` (#2726) throws `ArgumentException` with the JDK's message for a capacity, a
position or a limit outside, `IndexOutOfRangeException` for an index or a range outside, and the IR's
`Exception` without a message where a relative get or put runs past the limit, as the JDK's
`BufferUnderflowException` and `BufferOverflowException` of no message do.

The .NET type each Kotlin exception arrives as in C#, from `throw` and from the operations that fail,
is the table "Exceptions as .NET types" of [the Kotlin frontend](../architecture/KOTLIN-FRONTEND.md)
(#2600). A class no clause selects is rethrown; a `catch` of a class of the module, of a nullable or a generic
type is refused (PLY1640), as is a jump out of a `finally` (PLY1610). `runCatching { … }` followed by
`getOrNull`, `getOrDefault`, `getOrElse`, `isSuccess` or `isFailure` is the `try` it stands for.
`e.message` is the IR exception's message: for a trap of the IR that is .NET's text, where the JVM has
its own (`/ by zero`) or none, and an exception thrown without a message has .NET's default text where
Kotlin's `message` is `null`.

## Java

**The runner** ([#713](https://github.com/Hawkynt/Polypiler/issues/713), `JavaTraps`) runs a static method
of a Java unit through a generated driver (`JavaRunner`, `JavaDriverGenerator`) and classifies what it
throws by the issue's table, the first row whose class is the exception's or one of its bases:

| Java throws | Trap class |
| --- | --- |
| `ArithmeticException` with the message `/ by zero` | `divide-by-zero` |
| `ArithmeticException` with any other message (`integer overflow`, `long overflow`) | `overflow` |
| `ArrayIndexOutOfBoundsException`, `StringIndexOutOfBoundsException`, `IndexOutOfBoundsException` | `bounds` |
| `NullPointerException` | `null` |
| `IllegalArgumentException` (and so `NumberFormatException`), `NegativeArraySizeException` | `invalid-argument` |
| every other `Throwable` | `other:` and its simple name |

The driver prints the simple name as the native name: `!divide-by-zero ArithmeticException`. It runs
the JVM with `-XX:-OmitStackTraceInFastThrow`, so an implicit exception of compiled code keeps its
message and the first two rows tell a division by zero from an overflow by it, unlike the Kotlin
runner, which has to read a missing message as a division by zero. A `null` result or `inout` array
where the signature has no `opt` is `result-type`, with the native name `null`.

## TypeScript

**The runner** ([#747](https://github.com/Hawkynt/Polypiler/issues/747), `TypeScriptTraps`) classifies
what a function threw by its constructor name and message: `RangeError` with the message
`Division by zero` (a `bigint` division) `divide-by-zero`; a `RangeError` for an invalid array, typed
array or array buffer length `invalid-argument`; a `RangeError` that names bounds or an offset
(`DataView` reads past the end, `set` with an offset past the end) `bounds`; every other error
`other:` and its constructor name, so a class of the program's own stays itself; a thrown value that
is no `Error` `other:` and its `typeof`. The driver prints the constructor name as the native name,
as in `!invalid-argument RangeError`.

## Visual Basic

Classic Visual Basic (VB6 / VBA) has no exception objects: an error is a number in `Err.Number`, raised
by an operation or by `Err.Raise`, handled by the `On Error` statement in force
([classic backend](../architecture/VISUALBASIC-BACKEND.md), [classic frontend](../architecture/VISUALBASIC-FRONTEND.md)).
Both directions use one table:

| IR class (trap) | Visual Basic run-time error |
| --- | --- |
| `DivideByZeroException` (`DivideByZero`) | 11 Division by zero |
| `OverflowException` (`IntegerOverflow`) | 6 Overflow |
| `IndexOutOfRangeException` (`IndexOutOfRange`) | 9 Subscript out of range |
| `InvalidCastException` (`InvalidCast`) | 13 Type mismatch |
| `NullReferenceException` (`NullReference`) | 91 Object variable not set |
| `ArgumentException`, `ArgumentOutOfRangeException` (`ArgumentOutOfRange`) | 5 Invalid procedure call or argument |
| `ArithmeticException` (`InvalidOperation`) and any other class | 5 |

- **Backend.** A trap is the error Visual Basic's own operation raises, or `Err.Raise` of its number in
  a helper; `throw new E()` of a library class is `Err.Raise`; a try is `On Error GoTo` whose handler
  takes the number and resumes at a dispatch over the catch clauses (`ArithmeticException` selects 6 and
  11, `Exception` every number), raising the number again where none selects it; `throw;` raises it
  again. A catch clause that reads the exception or has a filter, a `finally`, and a class no number
  stands for are refused with `PLY2655`/`PLY2657`.
- **Frontend.** `On Error GoTo` with its handler at the end of the procedure is a try with one catch
  clause per class of the table, each setting `Err.Number`; `On Error Resume Next` and a handler that
  ends with `Resume Next` are a try around every following statement; `Err.Raise` and `Error` of 5, 6,
  9, 11, 13 or 91 throw the class of the number; any other number is refused with `PLY2646`.

### Visual Basic .NET

Visual Basic .NET has the exceptions of .NET: the frontend and the backend of the `vbnet` profiles map
`Try`/`Catch … When`/`Finally`, `Throw` and `Throw` alone to the IR one to one, the classes being
.NET's own ([backend](../architecture/VISUALBASIC-BACKEND.md#visual-basic-net),
[frontend](../architecture/VISUALBASIC-FRONTEND.md#visual-basic-net)). An integer overflow is an
`OverflowException` unless integer checks are removed; `\` and `Mod` by zero a `DivideByZeroException`.
The dialect also keeps `Err`: `ErrProbe.vb` records, on the compiler and runtime of `dotnet-sdk`, the
table of the dialect `vbnet` ([`spec/languages/visualbasic/vbnet-errors.yaml`](../../spec/languages/visualbasic/vbnet-errors.yaml)):

| Exception | `Err.Number` |
| --- | --- |
| `DivideByZeroException` | 11 |
| `OverflowException` | 6 |
| `IndexOutOfRangeException` | 9 |
| `InvalidCastException` | 13 |
| `NullReferenceException` | 91 |
| any other, such as `InvalidOperationException` | 5 |
| `Err.Raise(n)` | n |

`Err` keeps its number after a later statement that succeeds and after the procedure that set it
returns; `Err.Clear`, `Resume Next` and an executed `On Error` clear it; a `Catch` sets it to the
number of the exception caught and clears it where it ends. Under `Resume Next` an error in the
condition of an `If` or a `Do While` goes on inside it, one in the value of a `Select Case` after
`End Select`; `Resume` outside a handler is error 20. The frontend lowers `On Error`, `Resume` and
`Err.Number`/`Clear`/`Raise` to the IR's exceptions as a state machine with this table
([frontend](../architecture/VISUALBASIC-FRONTEND.md#jumps-and-unstructured-error-handling)); the
backend writes the IR's try and catch, not `On Error`.

## C++

**The runner** ([#412](https://github.com/Hawkynt/Polypiler/issues/412), `CppTrapTable`) runs every call
on `gcc` and `clang`, each in a `sanitize` build (`-fsanitize=address,undefined,float-cast-overflow
-fno-sanitize-recover=all`) and a `release` build (`-O2`). An uncaught exception is caught by the
generated driver in this order, so that a derived type takes the class of its first listed base; the
native name is the demangled dynamic type.

| Exception | Trap class | Driver line (example) |
| --- | --- | --- |
| `std::out_of_range` or a type derived from it | `bounds` | `!bounds std::out_of_range` |
| `std::invalid_argument`, `std::length_error` | `invalid-argument` | `!invalid-argument std::invalid_argument` |
| `std::domain_error` | `divide-by-zero` | `!divide-by-zero std::domain_error` |
| `std::overflow_error`, `std::underflow_error` | `overflow` | `!overflow std::overflow_error` |
| any other type derived from `std::exception` | `other` | `!other:std::runtime_error std::runtime_error` |
| any other type | `other` | `!other:UnknownException UnknownException` |

A sanitizer report, `ply_trap <code>` or a signal ends the driver instead. The runner reads the class of
the call that was running from standard error and the exit status, first match wins, and restarts the
driver on the remaining calls; a death before the first call or after the last is `PLY1492`.

| Evidence | Native name | Trap class |
| --- | --- | --- |
| `ply_trap <code>` | the kind the package's status table gives the code | `DivideByZero` `divide-by-zero`, `Overflow` `overflow`, `IndexOutOfRange` `bounds`, `NullReference` `null`, `Unreachable` `unreachable`, `ContractViolation` `invalid-argument`, any other `other` |
| `runtime error: signed integer overflow`, `negation of`, `division of` … `cannot be represented`, … `is outside the range of representable values` | `UndefinedBehaviour` | `overflow` |
| `runtime error: division by zero` | `UndefinedBehaviour` | `divide-by-zero` |
| `runtime error: shift exponent` …, `left shift of` … | `UndefinedBehaviour` | `invalid-shift` |
| `runtime error: index` … `out of bounds` | `UndefinedBehaviour` | `bounds` |
| `runtime error:` … `null pointer` | `UndefinedBehaviour` | `null` |
| `runtime error: execution reached` … | `UndefinedBehaviour` | `unreachable` |
| any other `runtime error:` | `UndefinedBehaviour` | `other` |
| `ERROR: AddressSanitizer: SEGV` on the zero page | `MemoryError` | `null` |
| any other `ERROR: AddressSanitizer:` report | `MemoryError` | `bounds` |
| `SIGABRT` without any of the above, such as `std::terminate` | `Abort` | `other` |
| any other signal | `Signal` | `other` |

The outcomes returned are those of `gcc`/`sanitize`; every other build must agree on every call
(`PLY1496`) except one that build answers with `UndefinedBehaviour` or `MemoryError`, which the other
builds may answer with anything. A runner that does not allow undefined behaviour, as a backend's does,
fails such a call with `PLY1497`.

## Known differences

- Visual Basic raises error 6 or 11 for a floating-point operation whose IEEE 754 result is an infinity
  or a NaN; the IR gives the value. The classic frontend checks every floating-point result (error 6, 11
  for a zero divisor, 6 for 0/0); the classic backend writes Visual Basic's own operations, so a module
  translated to Visual Basic traps there where the IR does not. VBA clears `Err` when a procedure ends;
  the frontend does not model that clearing.

- .NET names a class in a namespace with it in the default message ("Exception of type 'N.X' was
  thrown."); the IR's class has no namespace, and neither has the generated C#.
- In JavaScript a class derived from a class of the file that derives from `Exception` and calls a
  parameterless constructor chain is named in the default message after the nearest class of the
  file with that constructor, not after the class of the object.
- `InvalidOperation` stands for more than the sign of a NaN: also an integer helper's argument outside
its range (C#: the helper throws `ArithmeticException`), `Clamp` with its bounds the wrong way round
  and `ReplaceAll` with an empty needle. .NET throws `ArgumentException` for the last two, where the
  IR and JavaScript throw the class of `InvalidOperation`; a `catch (ArgumentException)` around them
  is not translated faithfully yet.
- The message of a trap the IR raises itself - `ZeroDivisionError` of `//` on integers, an
  `OverflowError` beyond 64 bits - is the IR's text in an imported Python module, not CPython's; a
  handler that reads `str(e)` of one sees the IR's text.
- ES5 constructor functions on `Object.create(Error.prototype)` are no exception classes of the
  JavaScript import yet; only `class … extends Error` is.
