# Python frontend

**Status:** implemented for the subsets of [#452](https://github.com/Hawkynt/Polypiler/issues/452),
[#449](https://github.com/Hawkynt/Polypiler/issues/449), [#450](https://github.com/Hawkynt/Polypiler/issues/450),
[#451](https://github.com/Hawkynt/Polypiler/issues/451) and [#453](https://github.com/Hawkynt/Polypiler/issues/453),
stage 2 of the [pipeline](PIPELINE.md); the epic is [#442](https://github.com/Hawkynt/Polypiler/issues/442).
Related: [exceptions](../reference/exceptions.md) · [frontends, backends and targets](TARGETS.md).

`polypiler translate f.py --from python --to csharp|javascript|python` imports a Python 3 module, and
the modules of the import it imports, into the typed IR. The frontend lives in
`Polypiler.Core.Frontends.Python`.

```mermaid
flowchart LR
  Source["f.py and the modules it imports"] --> Lexer["PyLexer<br/>(CPython's tokenizer)"]
  Lexer -- "tokens, one at a time" --> Parser["PyParser<br/>(generated from python.gram, both passes)"]
  Parser -- "tree in ast's shape" --> Checks["PyFuture, PyCompileCheck<br/>(symbol table, code generator)"]
  Checks --> Collect["Collector, ClassCollector<br/>ScopeResolver"]
  Collect --> Check["SubsetCheck"]
  Check --> Evaluate["ModuleEvaluation<br/>(the module's statements, once)"]
  Evaluate --> Assigned["DefiniteAssignment"]
  Assigned --> Types["TypeInference"]
  Types --> Declare["ClassDeclarations"]
  Declare --> Lowering["FunctionLowering<br/>PythonHelpers"]
  Lowering --> IR["IrModule"]
```

The issues describe an import into `dyn` values that a later specialization types (#494, #780). The
repository's IR is typed and has no `dyn`, so this frontend types every value itself, from hints and
from the values that reach it; where it cannot, it refuses with a diagnostic that names the
construct. The behaviour and test contracts of the issues hold; their IR form is the typed one.

## Parsing

The frontend tokenizes, parses and checks the source itself, as CPython 3.14 does; no interpreter is
started and nothing is imported or run. CPython is only the oracle of the Python layer.

- **Source** (`Syntax/PySource`): a source given as text is taken as decoded, as `ast.parse(str)` takes
  it; one given as bytes (`PythonFrontend.Check(path, byte[])`) honours the UTF-8 BOM and the encoding
  declaration of PEP 263 on one of the first two lines, and is refused as CPython refuses it where the
  declaration conflicts with the BOM or a byte does not decode. Every `\r\n` and `\r` is a `\n`. An
  encoding the frontend has no decoder for gives no verdict at all.
- **Tokens** (`Syntax/PyLexer`, converted from `Parser/lexer/lexer.c`): the UTF-8 bytes, INDENT and
  DEDENT with the tab consistency check, implicit and explicit line joining, names with PEP 3131
  (XID_Start and XID_Continue, NFKC, `Syntax/PyUnicode` with the tables of the Unicode Character
  Database 16.0 that CPython 3.14 carries), numbers with `_`, imaginary literals, every string prefix,
  f-strings and t-strings as token streams (PEP 701, PEP 750), and every tokenizer error with CPython's
  message. The parser asks for one token at a time, so that `from __future__ import barry_as_FLUFL`
  changes what follows, as it does in CPython.
- **Grammar** (`Syntax/python.pgram`, generated into `Syntax/PyParser.g.cs` by `polypiler-tooling
  grammar generate`, [ADR 1000](../adr/1000-grammar-described-frontends.md)): CPython 3.14.8's
  `Grammar/python.gram` itself, rule for rule and alternative for alternative, with its actions written
  in C#; only the start rules other than `file` and the alternatives that need a `TYPE_COMMENT` token
  are left out. The generated parser backtracks, memoizes the rules the grammar marks, grows the
  left-recursive ones by seed growing at their leaders, honours the cuts and forced tokens, and counts
  every rule call against CPython's `MAXSTACK` of 6000, as the parser CPython generates from the same
  grammar does. A first pass decides whether the source parses; where it does not, a second pass with
  the `invalid_*` rules finds CPython's message, and the tokenizer's errors in the rest of the source
  take priority as they do in CPython (`Syntax/PyParser.cs`, the hand-written half of the class). The
  actions of `Parser/action_helpers.c` (`Syntax/PyParser.Actions.cs`) build the tree: string
  concatenation, f-string and t-string assembly with their debug texts, argument shapes, contexts. A
  new CPython release is a change of `python.pgram` and a rebuild: the parser is generated from it
  when the frontend compiles. Literals are decoded as `Parser/string_parser.c` decodes them, `\N{...}` included;
  an integer literal has any size up to the 4300 digits of `sys.get_int_max_str_digits()`.
- **Versions**: `PythonImportOptions.Version` (`--python-version 3.N`, from 3.8 to 3.14, the default)
  accepts and refuses what `ast.parse(feature_version=(3, N))` does: `match` from 3.10, `except*`
  from 3.11, `type` and type parameter lists from 3.12, type parameter defaults from 3.13, t-strings
  and `except A, B:` from 3.14.
- **Compile-time checks** (`Syntax/PyFuture`, `Syntax/PyCompileCheck`, converted from `Python/future.c`,
  `Python/symtable.c` and `Python/codegen.c`): what `compile(source, path, "exec")` raises after the
  parser - `__future__` features, the symbol table's errors (`global` and `nonlocal` misuse and
  resolution, duplicate parameters, `__debug__`, `import *` outside the module, `await`, `async for` and
  `async with` outside an async function, assignment expressions in comprehensions, annotation and
  type-parameter scopes) and the code generator's (`return`, `yield` and `yield from` outside a function,
  `break` and `continue` outside a loop or in `except*`, starred assignment targets, repeated keyword
  arguments, unreachable and conflicting `match` patterns, static nesting, a surrogate in a docstring).

The tree (`Ast/PyNode`) has CPython's `ast` classes, field names and ranges (`lineno`, `col_offset`,
`end_lineno`, `end_col_offset` in bytes, and the columns in characters the diagnostics carry);
`PythonFrontend.Check` returns the parse and compile verdicts and the tree as one line of text in the
form the Python layer's oracle writes CPython's. Every refusal is `PLY1800` (exit code 4),
`<CPython's exception class>: <CPython's message>` at CPython's position.

**Evidence.** The layer test `PythonSyntaxOracleTests` holds the frontend to the pinned CPython on the
syntax cases of `tests/fixtures/python/syntax` (the versioned constructs, the trees, and snippets of
CPython's own tests with every kind of error), on every Python fixture of the repository, on every `.py`
file of CPython's `Lib/` and `Lib/test/` at every version of the frontend, and on every string of
`Lib/test/` taken as a source: the verdicts agree, the trees are `ast.dump`-equal with every position,
and the messages are CPython's.

## The module graph

`Collector` reads the statements of the module: imports, `def`s, `class`es and module-level
assignments; a docstring, `from __future__ import` and the block under `if __name__ == "__main__":`
are left out (the block's calls only type parameters), anything else is `PLY1810`. An import names a module of the standard library the call
map knows (`math`, `struct`, `dataclasses`, `enum`, `typing`, `collections.abc`), or a module of the
import: `import m`, `import m as n`, `from m import f, C, X`, relative imports and packages with
`__init__.py`. `PythonImportOptions.Modules` locates a module by its name; without it the module is a
file beside the source (`a/b.py` for `a.b`, `a/b/__init__.py` for a package), parsed the same way.
Modules that import each other, star imports and anything else are `PLY1833`.

A module-level `try` that imports (#1753) is decided here, as CPython runs it where the modules
outside the import are missing: the statements of its body are collected up to the first import that
fails, then those of the first handler that catches the failure, or the whole body and its `else`
where none fails. An import fails when its module is neither a file the locator finds nor a module of
the call map (`ModuleNotFoundError`), or when a module of the import has no function, class or name it
imports (`ImportError`, which `except ModuleNotFoundError` does not catch). The statements not taken
are neither checked nor translated, and a module whose handler ran for a module outside the import
carries the caveat `py-import-fallback`, naming those modules: CPython takes the body where such a
module exists, a C accelerator for instance. A handler of another exception, a bare `except`,
`except … as e` and `finally` are `PLY1810`, naming the shape. Inside a function (#1859), an import
whose module is outside the import in the same sense becomes the raise CPython makes when it runs,
`raise ModuleNotFoundError("No module named 'm'")`, naming the first package that is missing. The
statements after it in its block cannot run and are left out. The function's handlers then catch it
as any exception, and the module carries `py-import-fallback`. An import inside a function that
succeeds is still `PLY1833`. All the modules become
one IR module; the functions of another module are named after it (`helper_twice`), and only the
public functions of the module the import started from are its exports, or those its `__all__` names.

`ModuleEvaluation` runs the module's own statements the way an import runs them: once, in source
order, before any function is called. Each module-level name takes the value of each assignment in
turn - the functions see the last one - and a parameter's default is the value its expression has
where the `def` stands. The value of an expression is worked out by lowering it as a function would and
running the IR in the interpreter; the source is never run. What the statements may hold is constant:
numbers, strings, bytes, tuples, and lists of ints, floats or enum members built by displays or
comprehensions, which become global arrays nothing writes. A tuple that holds a str or a reference is
a display of constants there, such as `('m', 3)` (#2107). A module-level call of a function or a
class of the module outside the value of an assignment to one name, an object, and a statement that
raises at import are `PLY1810`. A default of a
built-in call such as `abs(-3)`, or of an enum member by its value such as `E(2)`, is evaluated once.
A default that calls a function or a class of the module, of a function, a method or a dataclass
field, is a variable of the module of its own (#2018). The module's initializer gives it its value
once, in the order the defs run, and every call without the argument reads it, so a list or an object
made there is shared by those calls as CPython shares it. Such a default is refused with `PLY1810`
in three cases:

- it belongs to a nested function, whose def runs each time the enclosing function runs (#1380);
- the code it calls reads or writes a variable of the module, because the initializer runs after
  every variable has its first value and not where the def stands;
- its value is a tuple, which no variable of the module holds.

A default that raises when the module is imported is refused as such a statement is.

A module-level `if` whose condition has the same truth wherever the module runs is decided when the
module is read (#2039): `True`, `False`, an int literal, `typing.TYPE_CHECKING` (false, imported
from `typing` or read as `typing.TYPE_CHECKING`), `__debug__` (true, as the subset runs `assert`) and
`not` of one. The branch CPython takes stands at module level; the other is never read, so an import
only a type checker needs is never loaded.

Any other condition, such as `sys.platform == 'win32'` or a test of a value the module computes, is
true or false only where the program runs. The initializer evaluates the conditions of the `if` and
its `elif`s once, at import, into a variable of the module that holds the number of the branch taken,
and runs the assignments of that branch only, in their order; a nested `if` is chosen the same way
inside its branch, one of a constant condition is the branch it takes; a name a branch leaves alone keeps the
value it had before the `if`. Every `def` of a branch is a function of its own, and the name it
defines is a function of the module that calls the one of the branch taken with its arguments, so it
is called, passed and read as any function. A parameter or a result every branch annotates alike
keeps the annotation; the others are typed by the import's calls and the branches' results, a variant
where the branches return values of several types. Refused by name with `PLY1810`: a branch that
imports, defines a class or holds another statement than a `def`, an assignment of one name, a
docstring, `pass` or a nested `if`; a name some path leaves unbound,
whose read raises `NameError`; a name the module binds otherwise, by an import, a `def` or a class;
a name the branches assign that the module bound before by a tuple, a chain or `+=`; a def one
branch makes twice; defs of one name with other parameter names. Refused with `PLY1830`: a def of a
branch with defaults, keyword-only or positional-only parameters, a decorator, or `yield`.

A module-level `del` of names (#2076), such as `del _helper` or `del re, _names` once the module is
built, emits nothing. Each name must be bound where the `del` runs: a function, a class, an import,
a constant or a module variable. A second `del` and a `del` of an unbound name are CPython's
`NameError` at import and refused with `PLY1810`. A deleted name is no name of the module after the
import, so it is no export. Code that ran before the `del` keeps what it made, so a constant computed
by a deleted helper keeps its value. A name bound again after its `del` is a new binding from there.
Everything that would read the name after the `del` is refused with `PLY1810` naming the reader:
- a later module-level statement, up to the one that binds the name again;
- a function or method of the module, unless it binds the name itself or belongs to a function or
  class that is deleted too;
- another module of the import, through `from m import name` or `m.name`;
- `__all__`;
- a `global` declaration of the name.
CPython raises `NameError`, `AttributeError` or `ImportError` in those places. `del x[i]`,
`del obj.attr` and a `del` inside a module-level `if`, `try` or `for` stay refused.

A module-level name whose value calls a function or a class of the module, such as `TABLE = build()`
or `CACHE = Cache()`, is a variable of the module the same initializer gives its value, in source
order beside the defaults (#2028). Its type is the join of every value the module gives it, and a
later value that reads it, `LIMIT = TABLE[3]`, is given its value there too. Such a name is refused
with `PLY1810` where CPython would differ or no variable can hold it:

- the value calls a function or a class defined only after the statement, directly or through what
  it calls, which raises `NameError` in CPython;
- the code it calls reads or writes a variable given its value later, or a name functions assign
  through `global`;
- it is assigned by `+=`, by a chained or a tuple target, or holds a tuple;
- its value raises when the module is imported.

A module-level dict, and a list of other elements than ints, floats and members of an enum, such as
`NAMES = {'a': 1}`, `WORDS = 'a b'.split()` or `SEEN = {}`, is such a variable too (#2057), whatever
makes it: a display, a comprehension or a call. Every function reads and changes that one object, so
`ALIAS = NAMES` and a change through either name are CPython's. Its type joins its value with what
functions store in it, `SEEN[k] = 1`; the elements of a display of several scalar types are variants,
`[1, 'two', 3.0]` a `list[variant]`. A module of such tables and no function stays refused.

A module-level name that holds a function value (#2066) - a function of the module, a lambda or a
choice of them, `HANDLER = add` - is such a variable too, as is one that functions rebind through
`global` (`current = add`, then `current = sub` in a function): its type, the function type joined
over every value it holds, is known only once the functions are typed, so the initializer gives it its
value. A call `HANDLER(n, 1)` reads the variable when it runs and calls what it holds; a call of a
module name of another type is `PLY1802`.

A module-level value calls the str methods of the semantics table (`upper`, `lower`, `casefold`)
as a function does: the import evaluates it with those helpers and their case tables (#2121).

`X.__doc__` of a function, a class or a field of a named tuple is known when the module is
imported (#2082). `X` is a function or class of the module, `C.field` of a `NamedTuple` or
`collections.namedtuple` class, or a function or class of another module of the import
(`m.f`, `from m import f`).
- **Default values.** Without an assignment, `X.__doc__` is CPython's own value:
  - the docstring, its indentation removed as CPython 3.13 compiles it (`_PyCompile_CleanDoc`; the
    text as written under `--python-version` 3.12 and before);
  - `None` where there is none;
  - `'P(x, y)'` for a named tuple (a class derived from `namedtuple` keeps its own docstring or `None`);
  - `'Alias for field number 0'` for a field.
- **Assignments.** A module-level `X.__doc__ = value` for an `X` of the module makes a name of the
  module of its own, which the import evaluates as any. A name of the module bound once to a str
  literal reads as that literal there, so `_T.format(...)` is a format of a constant template. A
  `None` value is the constant `None` wherever it is read.
- **Reads.** A read at module level takes the value in force at its statement. A read in a function
  takes the value after the import, since the function runs after it. A name the function binds
  itself, such as a parameter called `g`, is not the module's `g`.
- **Refused by name.** A value of a type other than str or `None` (`PLY1810`). An assignment to
  another module's function or to anything else (`PLY1810`). A read of the `__doc__` CPython
  generates for a dataclass or an enum without a docstring, or of a function or class of another
  module that the module assigns itself (`PLY1833`).

A name functions assign through `global` is a global variable of the IR: a number, a truth value or a str,
or a variant where functions assign it values of several of these types (#1985). One that starts as
`None` is an optional of what functions assign it, a variant where they assign several types or
nothing but `None` (#2011): `_instance = None` with `if _instance is None: _instance = compute()`
computes once. `str()`, `repr()` and the f-string of an optional number or str write `None` or the
value's own text.

## Types

The IR is typed, so the frontend gives every value a static type:

| Python | IR |
| --- | --- |
| `bool`, `int`, `float` | `bool`, `i64`, `f64` |
| `str` | `str`, read by code point (a pair of surrogates is one) |
| `bytes`, `bytearray` | `u8[]`; a `bytes` is never written |
| `list[T]` | `list<T>`, a reference with an identity |
| `tuple[A, B]` of numbers, bytes, enum members and such tuples, a number or `bool` also `\| None` (#1972) | a read-only struct |
| `tuple[A, B]` holding anything else (#2107): a str, an object, a list, dict or set, an optional value, a variant | a class of read-only fields, one per position |
| `tuple[T, ...]`, a tuple of any length whose items have one type (#780) | a `list<T>` nothing writes |
| a class of the module | a class, sealed unless a class of the module derives from it; `T \| None` of it a reference that may be `null` |
| an `Enum` or `IntEnum` | an enum of `i64` |
| `T \| None`, `Optional[T]` of a number or tuple | `T?` |
| a generator | a single-pass `seq<T>` (#1327) |
| a `range` | a `list<bigint>` of its start, stop and step that nothing writes; iterated anew by every loop (#1870), its `len`, index, slice and `in` computed from the three (#780) |
| a place a `list[int]` and a `range` both reach, `list[int] \| range` | an object of a sealed class of the kind it holds and the list or range itself, set once (#2170) |
| the iterator `iter(x)` makes, `iter[T]` | `cursor<T>` (#1870) |
| a module-level list of numbers | a global `T[]` nothing writes |
| a module-level dict, or list of other elements | a global `map<K, V>` or `list<T>` the initializer assigns |

- A **parameter** has the type of its hint - `int`, `float`, `bool`, `str`, `bytes`, `bytearray`,
  `list[T]`, `tuple[...]`, `Optional[T]`, `T | None`, `Iterator[T]`, a class or an enum, also as a
  string forward reference. A union of two or more of `None`, `bool`, `int`, `float` and `str` -
  `int | str`, `Union[int, float, str]`, `Optional[Union[int, str]]`, `int | str | None` - is a
  variant (#2128), for a parameter, a result, an annotated local and a dataclass field alike. So is
  `int | float`: the value keeps its own type, so `str(1)` stays `'1'`. A union with a container or a
  class is refused (`PLY1801`). A parameter without a hint has the type of its default and of the
  arguments the import's calls pass it; where nothing types it at all, it is a variant (#1985), as is
  every place it reaches.
  The calls under `if __name__ == "__main__":` count too (#1738): the block is not translated, but
  `adler32(b"abc")` there makes `data` a `bytes`. A name the block assigns is no module variable, so
  an argument that reads one passes nothing. A parameter nothing else types is a `float` when its uses
  prove it (#1742). Every read must be an operand of `+ - * / // % **`, past a unary sign, whose partner
  is a float whatever the arguments are: a float literal, `float(...)`, a parameter hinted `float`, an
  arithmetic operation with such an operand, or a local every assignment of which is one. Python
  converts an `int` operand to `float` there, correctly rounded, so `0.30*r` computes the same for
  `r = 1` as for `r = 1.0`, and CPython's `colorsys.rgb_to_yiq` translates without a hint. A comparison
  proves nothing, since it compares an `int` and a `float` exactly. Neither does another such
  parameter, since `a * b` of two ints is exact. Nor does `max(r, g, b)`, which keeps an `int` an `int`.
  Where nothing proves a float, the parameter is a variant.
- A **local**, an **attribute** of a plain class and a **result** have the type of the values that
  reach them - a hint on them is recorded, not trusted, except that it completes a value that tells
  nothing itself: `x: list[int] = []`, `x: Optional[int] = None`. An empty list takes its element
  type from what is appended or stored. The rules run to a fixed point.
- A type and `None` join to an optional of it. A name, a parameter, a result, a generator's
  elements, an attribute of a plain class or a module variable of values of several of `None`,
  `bool`, `int`, `float` and `str` (or an optional number) is a **variant** (#1594, #1985, see
  below), two number types included: `x = True` and later `x = 5` keeps `True` a bool, `total = 0`
  and later `total += 0.5` keeps `0` an int until then (#2010). A conditional expression and
  `and`/`or` give one operand as it stands the same way: `n > 2 and n * 2` is `False` or an `int`.
  A number is still converted to a wider one where a hint or a container holds that type
  (`py-number-widened`): an `int` passed to a parameter hinted `float`; a
  list of `int` and a list of `float` join to nothing (`PLY1803`), and so does a variant where one
  type is held, an element of a list for one.
- A **list of optionals** - hinted `list[int | None]` or `list[Optional[float]]`, or a display such as
  `[n, None]` or `['a', None]` - holds its items as variants, as no collection of the IR holds an
  optional (#2139): its items are read, written, iterated, compared with `None` and passed back as
  optionals as CPython has them. Such a hint on a local is trusted over a display of values a
  variant holds, so `xs: list[int | None] = [n]` can later take `None`. A list of an optional tuple,
  which no variant holds, is `PLY1820`.
- Every hint is recorded as a **source contract** in `PythonImportResult.Contracts`.

### `int` is exact

Python's `int` is unbounded, and so is the IR's `bigint` (#494), which every `int` is imported as:
literals of any size, `+ - *`, unary `-`, `& | ^ ~` on the infinite two's complement and the
comparisons exact; `//` and `%` floor division from truncating division; `<<` and `>>` by any count;
`/`, `int()`, `round()`, `math.isqrt`, `math.gcd`, `sum`, `range` and `enumerate` and the conversion
to `float` with CPython's results and exceptions. Nothing wraps around and nothing overflows.

The IR keeps a `bigint` in a variable, an argument, a result, a list, a value of a map and a sequence,
but not in a field, a struct, an optional, an array, a key of a map or an element of a set. An `int`
kept in an attribute, a tuple, an `int | None`, a module table, a module variable, a key of a dict or
an element of a set - and one used as an index, a count or an argument of the byte and
`struct` operations - is therefore an `i64` there (`PyTypes.Held`): reading it back gives the exact
`int` again, and storing one outside -2**63 .. 2**63 - 1 raises `OverflowError` (`py-int-held-64`).

Which `int` fits a fixed width is no guess of the import: [O0062](../optimizations/O0062-python-int-specialization.md)
narrows a variable, an expression or a result to `i32`, `u32`, `i64` or `u64` where its masks and
ranges prove that exact, so a masked hash such as `(h * 0x100000001B3) & 0xFFFFFFFFFFFFFFFF` computes
natively. #452 imports every value as `dyn`; the repository imports a typed value and leaves only the
width of an `int` to that specialization.

The protocols of the data model - subscription, slices, `len`, iteration, `in` and attribute access - are
resolved while the frontend lowers: each calls the one special method the inferred type has. That is
[O0063](../optimizations/O0063-python-protocol-specialization.md), a required specialization; with
`--disable-opt O0063` the frontend refuses the first such operation with PLY1824, whatever the target,
because it has no dynamic form of it (`PythonImportOptions.ResolveProtocols`).

## Operations

| Python | IR |
| --- | --- |
| `+ - *` on `int` | `Add`, `Subtract`, `Multiply` of `bigint`, exact |
| `+ - *` with a `float` | the operation on `f64`, the `int` or `bool` converted |
| `/` | always a `float`: of two `int` the correctly rounded quotient (`PyTrueDivideInt`: the quotient brought to 55 bits by shifting, a sticky bit, the subnormals rounded at 2^-1074, `OverflowError` beyond the largest float), of floats `PyTrueDivideFloat`; `ZeroDivisionError` |
| `//`, `%` on `int` | by a positive power of two `>>` and `&` (floor semantics for every sign); otherwise `PyFloorDivideInt`, `PyModuloInt` from the truncating `Divide` and `Remainder`; `ZeroDivisionError` |
| `//`, `%` on `float` | `PyFloorDivideFloat`, `PyModuloFloat`: the exact `fmod` moved by the divisor where the signs differ, the quotient brought to the nearest integer; `ZeroDivisionError` |
| `**`, `pow(a, b)` | `PyPowerInt` for an `int` exponent that is a non-negative constant or of unknown sign (`py-int-power-sign`), `PyPowerFloat` for a negative constant one and for floats: `ZeroDivisionError` for `0.0` to a negative power, `OverflowError`, and `ArithmeticError` where CPython gives a complex (`py-complex-power`) |
| `<<`, `>>` | a constant count the IR's `ShiftLeft`, `ShiftRight`; otherwise `PyShiftLeft`, `PyShiftRight`: `ValueError` for a negative count, `OverflowError` for a left shift beyond 2^31 - 1 bits |
| `&`, `\|`, `^`, `~` | `And`, `Or`, `Xor`, `BitNot` on the infinite two's complement; of two `bool`s a `bool` |
| `< <= > >= == !=` | of numbers the comparison, an `int` with a `float` exactly; of strs and bytes their contents; of lists and tuples element by element, tuples of one type also ordered by their first items that differ (a float among them refused, as a NaN orders neither way); of dicts the same keys with `==` values, of sets the same elements, in any order; of objects the class's `__eq__`, else identity; of two optional objects of one class or two optional numbers of a tuple `None` equal only to `None`; an optional against another type refused (`PLY1802`) |
| `is`, `is not` | `None` against an optional, identity of objects and bytes, members of an enum by value; lists, numbers and strs refused (`PLY1820`, `PLY1802`) |
| `in`, `not in` | a substring of a str; an element of a list, tuple, table or bytes by Python's `==` from the start (`py-float-identity`); a key of a dict, an element of a set (`MapContainsKey`, `SetContains`) |
| `and`, `or`, `not`, `x if c else y` | the short-circuit operators, a choice that gives an operand, the truth of the value (zero, empty and `None` are false) |
| `x := e` | `IrBind`: the value assigned to the variable of the function and given |
| `int()`, `round()`, `float()`, `bool()`, `abs()` | `PyIntOfFloat` (toward zero, exact; `ValueError` for NaN, `OverflowError` for an infinity), `RoundEven` then `PyIntOfFloat`, `PyFloatOfInt` (`OverflowError` beyond the largest float; also where an `int` meets a `float`), the truth, `PyAbsInt` or `Abs` |
| `divmod(a, b)` | only as `q, r = divmod(a, b)`: both computed before either name is assigned |
| arithmetic on an optional | the value, `TypeError` where it is `None` |

The error messages are those of CPython 3.14, the pinned toolchain: `division by zero` for every
`/`, `//` and `%` by zero, `zero to a negative power` for `0.0 ** -1`.

A value of several types (#1594) is the IR's variant: `None`, `bool`, `int` (the `bigint` tag),
`float` and `str` boxed with their tags. Its arithmetic and bitwise operators, comparisons, `is`,
`==`, negations, truth, `str()`, `repr()`, `int()`, `float()` and `bool()` call the helpers of Python's own
semantics table, `PythonFrontend.Semantics` (`PyHelpers`), which raise `TypeError` where CPython
does. The module names the table (`IrModule.DynamicSemantics`), so the shared framework types every
variant the program proves: an operation of known operands becomes typed IR, a local of two to four
types a union where the backend writes one, and what stays a variant is counted by
`translate --type-report`. `isinstance(v, T)` of a variant held in a name, `T` one of `int`, `bool`,
`float`, `str`, `list` and `tuple`, tests the kind of the value it holds (#2128). A method whose name only one kind of a variant has
(#2133) - a method of `str` such as `upper`, `split` or `startswith`, `to_bytes` of an `int` or `bool` -
tests the kind of the value too: it raises CPython's `AttributeError: '<type>' object has no attribute
'<name>'` for another kind and is the typed call of that kind otherwise, so `if isinstance(v, str):
return v.upper()` runs as written without a narrowed type. `count` and `index`, which `str` shares with
`list` and `tuple`, stay `PLY1820`. `in` with a variant, a variant where one type is held and a container
of values of several types are refused (`PLY1802`, `PLY1803`). The table and how it is held to
CPython are described under [semantics tables](../reference/variants.md#semantics-tables).

## Sequences

- **Indexing** `a[i]` counts a negative index from the end and raises `IndexError` outside the
  sequence; `a[i] = v` and `a[i] op= v` evaluate the sequence and the index once. A store into a
  `bytearray` raises `ValueError` outside 0 to 255.
- **Slices** `a[i:j:k]` of lists, strs, bytes and tables clamp their bounds as `slice.indices` does and
  never raise, except `ValueError` for a zero step; the result is new. A slice of a tuple whose
  bounds and step are constants (#780) is a new tuple of the items at the positions
  `slice.indices` gives for its known length (`t[1:]`, `t[::-1]`, `t[-2:]`), the tuple evaluated
  once; a step of zero raises `ValueError` (`slice step cannot be zero`) when the slice runs. With
  bounds known only when it runs, a tuple whose items have one type becomes a tuple of any length;
  one of items of several types is `PLY1821` (`its bounds are not known at compile time`).
- A **tuple of any length** whose items have one type, `tuple[T, ...]` (#780), comes from that hint,
  from `tuple(x)` of any iterable (a list, a range, a generator, a str) and from such a slice; a
  tuple of a known length whose items have its type joins it. It reads as a tuple: `len`, an index
  from either end (`IndexError: tuple index out of range`), slices that are tuples again,
  iteration, `in`, its truth, `==` (also against a tuple of a known length), `min`, `max`,
  `sorted`, `sum`, and `str`/`repr` as `(1, 2)`, `(1,)` and `()`. `a, b = t` checks its length
  when it runs: `ValueError: not enough values to unpack (expected 2, got 1)` or `too many values
  to unpack (expected 2, got 3)`. It never passes for a list - a list where one is declared, a
  name both reach, `append` and a store into it are refused - and a starred target stays refused. Slice assignment and deletion are `PLY1821`.
- **`+` and `*`** make new sequences; `[[0] * w] * h` repeats the same row, a comprehension makes
  distinct ones. `b = a` aliases, `a[:]`, `list(a)` and `a.copy()` copy.
- **Methods**: `append`, `pop()` (`IndexError` when empty), `extend` (of the elements the argument has
  when the call starts, so `a.extend(a)` doubles), `copy`; `str.encode()` to UTF-8
  (`UnicodeEncodeError` for a lone surrogate); `b.decode(encoding, errors)` of bytes or a bytearray
  and `str(b, encoding, errors)` (#1854, `PythonHelpers.Decode.cs`), each argument by position or by
  name. Only a constant encoding is accepted. It may be UTF-8, ASCII or Latin-1 under any alias of
  CPython's `encodings.aliases`, compared as `codecs.lookup` normalizes it. The handler must also be
  a constant: `strict`, `replace` or `ignore`. UTF-8 is read as CPython's decoder reads it. An
  invalid start byte, an invalid continuation (surrogates, overlong forms and values beyond U+10FFFF
  among them) and a sequence the end cuts off are each one invalid part. `strict` raises
  `UnicodeDecodeError` with CPython's message, for example "'utf-8' codec can't decode byte 0xff in
  position 0: invalid start byte". `replace` puts one U+FFFD in its place, and `ignore` leaves it
  out. Any other encoding or handler is `PLY1822`, as is either one given as a variable.
  The list methods of #1831 are helpers of
  `PythonHelpers.Lists.cs` that do what CPython's `listobject.c` does: `insert(i, x)` with `i` from
  the end where it is negative and held to 0 .. `len`; `index(x[, start[, end]])` with the bounds
  clamped as a slice's (`ValueError: list.index(x): x not in list`); `count(x)`; `remove(x)`
  (`ValueError: list.remove(x): x not in list`); `clear()`; `reverse()`; `pop(i)` from the end where
  negative (`IndexError`: `pop from empty list`, `pop index out of range`); `sort(key=…,
  reverse=…)` as `sorted` of the list written back in place, stable, the key a lambda or a function
  of the module (a built-in such as `len` stays `PLY1832`, as for `sorted`). Elements are compared by
  Python's `==` from the first, the length read anew at every step; a position is an `int` or a
  `bool`, and one beyond 64 bits raises `OverflowError` (`py-int-held-64`). Other arguments, keywords
  and methods are `PLY1820` (lists) or `PLY1822` (strings).
- **`str` methods** (`PythonHelpers.Strings.cs`), each a helper that computes what CPython 3.14 does
  over code points: `sep.join(xs)` of a `list[str]`, a tuple display of strs, or any other iterable of
  `str` or of variants - a generator expression, a generator, `map`, `filter`, `iter`, `reversed`, a
  `str` - collected into a list first as CPython's `PySequence_Fast` does, a variant that holds no
  `str` raising `TypeError('sequence item <i>: expected str instance, <type> found')` (#2135); a set
  stays refused for its hash order and a tuple value of strs for the tuple; `split` and `rsplit`
  by a separator (`ValueError` for an empty one) or, without one or with `None`, at CPython's white
  space (`str.isspace`, U+001C to U+001F included), with `maxsplit` positional or by keyword, the
  arguments evaluated in the order they are written; `replace(old, new[, count])` (an empty `old`
  inserts around every code point); `strip`, `lstrip` and `rstrip` of white space or of the code
  points of a str; `startswith` and `endswith` of a str or a tuple display of strs, with `start` and
  `end` clamped as slices clamp them (`None` is no bound; a start past the end matches nothing, not
  even `''`). `find` and `rfind` (#1824, `PythonHelpers.StrSearch.cs`) give the code-point position
  of the first or last `sub` wholly within `s[start:end]`, -1 where there is none, the bounds clamped
  the same way; `splitlines([keepends])` splits at Python's line boundaries (`\n`, `\r`, `\r\n`,
  `\v`, `\f`, U+001C to U+001E, U+0085, U+2028, U+2029); `removeprefix` and `removesuffix`;
  `ljust`, `rjust` and `center` to a width of code points with a fill character of one code point
  (`TypeError` otherwise), `center` putting the odd one on the left as CPython does; `zfill` after a
  leading sign. `lower`, `upper` and `casefold` (#1835, `PyHelpers.Case.cs`) map each code point
  as CPython 3.14 does, by tables generated from the Unicode Character Database 16.0.0 it carries
  (`Syntax/Unicode/casing.txt.gz`): the full mapping of `SpecialCasing.txt` without a condition,
  else the simple one of `UnicodeData.txt`, and for `casefold` the folding of status C or F of
  `CaseFolding.txt`, else the code point itself; `lower` turns a capital sigma into the final form
  where a cased letter precedes it and none follows, case-ignorable code points skipped, as
  CPython's `_PyUnicode_FinalSigma` decides. An end-to-end test compares the tables with what
  CPython maps every code point to. `partition` and `rpartition` (`ValueError` for an empty separator) are taken apart
  where they are called, by `a, sep, b = s.partition(x)` or a constant index. A wrong argument count or type or a keyword CPython
  refuses, each of which raises `TypeError`, a constant that raises `ValueError` or `TypeError` when
  the call is made, and `replace(count=)`, which CPython takes from 3.13, are `PLY1802`; the methods of
  `bytes` stay `PLY1822`.
- **Values as text** (#1747): `str(x)`, `repr(x)` and f-strings of an `int`, a `bool`, a `float`, a
  `str`, `None` and a value of several of them give CPython's text through the helpers of the
  semantics table. An `int` is written in decimal (a constant at import, a fixed-width one by the
  IR's own conversion); a `float` in the shortest digits that read back as it, positional for a
  decimal exponent from -4 to 15 and `d.ddde±XX` beyond, with `.0`, `inf`, `-inf`, `nan` and `-0.0`
  as CPython has them; the `repr` of a `str` quotes and escapes as `unicode_repr` does, a code point
  `str.isprintable` refuses as `\xhh`, `\uhhhh` or `\Uhhhhhhhh` by a table of the Unicode Character
  Database 16.0.0 (`PlyPyNonPrintable`, a constant of the module that reads it). An f-string joins
  its parts in the order they are written, each field `str` or with `!r` (and the `=` of a
  self-documenting field) `repr`. A list is its `repr` either way, as CPython's `list_repr` builds
  it: `[`, the `repr` of each item joined by `, `, `]`, through a `PyReprList_<type>` helper per list
  type, nested lists by the helper of theirs (#2134); a list of items without such a `repr` is refused
  as that item's `repr` is. `!a`, `ascii()`, t-strings and the text of a tuple, a dict, bytes, an
  enum member or an object stay `PLY1822`.
- **Format specs** (#1750): `format(x)`, `format(x, spec)`, an f-string field with a spec (nested
  fields in it included, `f'{x:>{w}.{p}f}'`) and `str.format` on a constant template give CPython's
  text of an `int`, a `bool`, a `float`, a `str` and a value of several of them. The spec is read at
  run time by `PlyPySpec`, a conversion of `parse_internal_render_format_spec`, with its `ValueError`
  messages; `PlyPyFormatInt`, `PlyPyFormatFloat`, `PlyPyFormatStr` and `PlyPyFormatBool` lay the
  number out as `calc_number_widths` and `fill_number` do, grouped by `,` or `_` (every four digits
  for `b o x X`), the fraction too (3.14). The digits of a float at a precision are those of
  `_Py_dg_dtoa`: the exact binary value scaled by a power of ten with `BigInt` operations and rounded
  half to even, so `format(0.125, '.2f')` is `0.12` where ECMA-262's `toFixed` gives `0.13`. Width
  and precision count code points. A template is parsed at import as `unicode_format.h` parses it -
  `{}`, `{0}`, `{name}`, `!s`, `!r`, a spec with nested fields, `{{` and `}}` - and its arguments are
  evaluated once each, in order, the unused ones too; a template CPython refuses (mixing `{}` and
  `{0}`, an index past the arguments, a missing keyword, an unmatched brace, an unknown conversion)
  is refused with `PLY1802` naming the exception it raises. A spec CPython refuses raises its
  `ValueError` at run time, constant or not. The type `n` reads the locale and raises
  `RuntimeError` instead; `None` with a non-empty spec, attribute and item fields (`{0.x}`,
  `{0[1]}`), `!a`, a template that is not a constant and `%` formatting are refused.
- **`for`** over a list reads the length again before every pass, as CPython's list iterator does;
  over a str it takes its code points, over `enumerate`, `zip` of two sequences and `reversed` an
  index loop of the same kind, over a generator or an enum class their values.
- **Built-ins**: `len` (code points of a str), `list`, `tuple`, `bytes`, `bytearray`, `sorted` with
  `key=` and `reverse=` (a stable merge sort by Python's `<`, every key computed once; `py-sort-nan`),
  `reversed`, `sum` of integers (a sum of floats is refused: CPython 3.12 adds them with compensation),
  `min` and `max` with `key=` and `default=` (the first of equal keys; `ValueError` when empty), `any`,
  `all`, `ord`, `chr`.
- **`iter` and `next`** (#1870). `iter(x)` of anything a `for` iterates is the IR's cursor, and
  `iter(it)` of one is the iterator itself.
  - `next(it)` gives the next value, or raises `StopIteration`, a class the module declares
    (derived from `Exception`). `next(it, default)` gives the default at the end, where the default
    has the iterator's element type.
  - A `for` and the built-ins over an iterator take the values still ahead. A `for` that breaks
    leaves the iterator after the last value it took, as CPython does.
  - `next` also steps a generator, `map`, `filter`, `zip`, `enumerate` and `reversed` directly.
  - `next` of anything else is `PLY1802`, and so is a default of another type. A `range` is its own
    type, iterable but no iterator, so `next` of one is refused wherever a name, a parameter or a
    result holds it, where CPython raises `TypeError`.
- A **`range` as a value** (#780) - held in a name, passed, returned, sliced - is its start, stop and
  step, exact at any size, and its operations compute from them as CPython's `rangeobject.c` does:
  `len(r)` (`OverflowError` beyond `sys.maxsize`), `r[i]` from either end (`IndexError`:
  `range object index out of range`), `r[i:j:k]` a new range with the bounds clamped as
  `slice.indices` clamps them (`ValueError`: `slice step cannot be zero`) and `x in r` of an `int` or a
  `bool` by its bounds and step, not by iterating. `str`, `repr`, f-strings and `print` write it as
  `range(0, 3)` (the step only where it is not 1); `==` compares two ranges as sequences
  (`range(0) == range(2, 2)`, as CPython's `range_equals`), and a range equals no list or tuple.
  `list`, `sum`, `sorted`, `min`, `max` and `extend` take its values; it is true when it has one. A `for` directly over
  `range(...)` stays the counted loop. A range never passes for a list, and a range where a
  `list[int]` parameter is declared stays `PLY1803`. `in` of a float, a store into a range,
  `tuple(r)` (#2170), `+`, `*` and `<` (which raise `TypeError`) and an index or slice bound of
  another type are `PLY1820` and `PLY1802`.
- A **sequence union** (#2170, step 1): a name, an unannotated parameter or a return that a list of
  `int` reaches at one place and a range at another holds `list[int] | range`, a closed union (ADR 0300
  level 5), not a variant: the kind of what it holds and the list or range itself, so a write to the
  list through another name stays seen. `len`, `s[i]` (with the `IndexError` text of the one it
  holds), `for`, comprehensions, `in` and `not in` of an `int` and truth read whichever it is, as
  CPython reads it; an empty `[]` it receives is a `list[int]`. A write through it (`append`, a store
  into an element), a slice, a list of another element type and the rest of the sequence operations
  are `PLY1820`, `PLY1821` and `PLY1803` until the next steps of #2170.
- **Comprehensions and generator expressions** are pipelines of the sequence operations of #1329: the
  first iterable evaluated in the enclosing scope, a `Where` per `if`, a `SelectMany` per further
  `for`, a `Select` of the element - pulled element by element in the order Python's nested loops run;
  `[...]` collects them with `ToList`, `any`/`all` stop at the deciding element. The variables of a
  comprehension are its own.
- **Bytes and layouts**: `int.from_bytes` and `int.to_bytes` with a constant byte order (`"big"` where
  none is named), `struct.pack`, `unpack`, `unpack_from` and `calcsize` of a constant format of explicit
  byte order (`<`, `>`, `!`) with the letters `x B b H h I i L l Q q f d ?` and counts, on the IR's
  endian loads and stores; `struct.error` for a buffer of the wrong length or a value outside its
  field. A native format, another letter or a format that is no constant is `PLY1823`.

## Dicts and sets

A `dict[K, V]` is the IR's map in the order of insertion (`IrType.Map(K, V, MapOrder.Insertion)`), the
order Python 3.7 and later iterate a dict in; a `set[K]` is the IR's set
(`IrType.Set(K, MapOrder.Insertion)`). Both are references: `b = a` aliases, `dict(a)`, `set(a)` and
`.copy()` copy. A key and an element of a set are an `int` (held as an `i64`, `py-int-held-64`), a
`bool`, a `str`, or an object of a plain class without `__eq__`, which Python hashes by its identity; a
value is anything a list holds but an optional. An `int` and a `bool` key are one key, as in Python:
inserting a key present keeps the key and replaces the value.

- **Displays and constructions**: `{k: v, …}`, `{e, …}`, `dict()`, `set()`, `dict(d)`, `set(s)`,
  `set(iterable)`, `dict(k=v, …)` and `dict(d, k=v, …)` (#2058: keys of `str`, the mapping and every value
  evaluated first, then each keyword put after the mapping's keys; values of several scalar types are
  variants; a mapping of other keys or values is refused), dict and set comprehensions (the key evaluated
  before the value). An empty one takes
  its types from a hint, from the place it goes to or from what is stored into it (`d[k] = v`,
  `s.add(x)`); one nothing tells is `PLY1801`.
- **Operations**: `d[k]` (`KeyError` where missing), `d[k] = v`, `d[k] op= v`, `del d[k]` (`KeyError`),
  `k in d`, `len`, the truth of an empty one, `d.get(k)` (an optional, of a value type an optional
  holds), `d.get(k, default)`, `d.pop(k)` (`KeyError`), `d.pop(k, default)`, `d.clear()`, `d.copy()`,
  `d.setdefault(k, default)` and `d.update(other)` of a dict of the same types (#1848: each pair stored
  in `other`'s order, `d.update(d)` changing nothing); `s.add`, `s.remove` (`KeyError`), `s.discard`,
  `x in s`, `s.clear()`, `s.copy()`, `s.update(*iterables)` (#1848: every argument evaluated before the
  first is inserted, as CPython does, elements of the set's type); `==` and `!=` of two of one type.
- **Iteration of a dict**: `for k in d`, `d.keys()`, `d.values()`, `d.items()` - in a `for`, a
  comprehension or a built-in such as `list`, `sorted`, `sum`, `min`, `max`, `any`, `all` and
  `enumerate` - walk the map live in insertion order (`PyDict_keys`, `PyDict_values`, `PyDict_items`).
  As CPython's iterator does, a dict whose size changed raises `RuntimeError` at the next step or after
  the last one, and a key removed and inserted again raises it when the walk meets it a second time; a
  value replaced is no change, and a `break` before the next step raises nothing. `for k, v in
  d.items()` and a comprehension `… for k, v in d.items()` read each value at its step, so keys and
  values of any type are taken apart; other uses of `items()` make a tuple of the pair (#2107).
- **A set has no order Python defines** - it iterates in the order of the hash - so a set is iterated
  only where no order can change the result: `sorted(s)`, `min(s)` and `max(s)` without a key of ints,
  bools and strs, `sum(s)` of integers, `any(s)` and `all(s)` of numbers and strs, `len`, `in`, `==`.
  `for x in s`, `list(s)`, a comprehension over a set, and `sorted`, `min` or `max` with a key are
  `PLY1842`, naming the iteration.
- **Refused** with `PLY1842`, naming the construct: a key of a `float` (Python tells two NaNs apart by
  identity, the IR does not), of a tuple or of an object a dataclass compares by its fields; a value
  that is an optional; `**` and `*` in a display; a view (`d.keys()` and its kin) kept as a value;
  `d.get(k)` of values no optional holds (a default works); `setdefault` without a default, `update`
  of pairs, of keywords or of a dict of other types, `popitem`,
  `fromkeys`, `set.pop` (arbitrary in Python), `union`, `intersection`, `difference`,
  `symmetric_difference`, `issubset`, `issuperset`, `isdisjoint` and the operators `| & - ^` of sets;
  `dict` of anything but a dict; a dict or set at module level (`PLY1810`), as a default
  (`PLY1834`) or as an attribute (`PLY1840`).
- **`frozenset`** (#1861) is the same set of the IR, of the type `frozenset[K]`, which is a type of its
  own: a set never stands for a frozenset, nor the other way round. `frozenset()`, `frozenset(s)` and
  `frozenset(iterable)` make one as `set` does, and the hint `frozenset[K]` (or `FrozenSet[K]`) takes
  the elements a set takes. Everything a set does without changing itself works on it: `in`, `len`,
  truth, the order-free built-ins above, `copy()`, `set(fs)`, and `==` with a set or a frozenset of the
  same elements. `isinstance(x, set)` and `isinstance(x, frozenset)` are answered by the static type.
  Every method that changes a set (`add`, `remove`, `discard`, `pop`, `clear`, `update` and the
  `*_update` methods) is `PLY1842`, as a frozenset has no such attribute. A frozenset as a key or an
  element, and a frozenset at module level, stay refused as a set does.

## Classes

- A **plain class** without bases, or of `object` alone, has the attributes `__init__` assigns to its receiver; a
  **`@dataclass`** (with `frozen`, `eq`, `slots`, `repr`) the annotated fields with their defaults, a
  constructor made from them that binds keyword arguments, and a field-wise `__eq__` unless `eq=False`;
  a **`NamedTuple`** is a frozen dataclass that is also a tuple (#2099): its text is
  `P(x=1, y='b')`, `len` its count of fields, a constant index (from the end too) reads a field, and
  `a, b = p` takes it apart. `p._replace(b=v, a=w)` calls a method made for each set of keywords
  the module uses; a keyword that names no field raises CPython's `TypeError`. `P._fields` is the
  tuple of the names of its fields, through the class or an object (#2109). `P._make([a, b])` and
  `P._make((a, b))` of a display call a method made for that many values, each of the type of its
  field (`TypeError` for a count that differs); where every field has one type, `P._make(xs)` also
  takes any list of it. `_asdict()` gives the dict of the fields, `p[i]` takes any `int`
  (`IndexError` past either end) and `p` iterates, where the fields share one type or each is one of
  `None`, `bool`, `int`, `float` and `str`: the item is then their join, the variant where they
  differ (#2109). Where no field is a variant, `p == (1, 'b')` compares it with a tuple. Where every
  field is an `int` or a `bool`, `hash(p)` is the hash of that tuple. These members are written as
  methods of the class, and a `__repr__` or `__hash__` the class defines wins. The following are
  refused by name: a method named `_replace`, `_make`, `_asdict`, `_fields`, `__new__` or `__init__`
  (CPython raises `AttributeError`), `_replace` with `**` or by position or of a named tuple declared
  in another module of the import, `_make` of a list that is no display over fields of several
  types, and `hash(p)` where a field is a str, a float, an object or a variant (CPython hashes a str
  differently in every run). Over fields of an object type mixed with others, `_asdict`, a
  non-constant index and iteration stay refused.
  **`collections.namedtuple`** (#2081), assigned to a name of the module (`P = namedtuple('P', 'x y')`,
  `collections.namedtuple`, an alias of either) or as the one base of a class (`class R(namedtuple('R',
  'url fragment')): ...`, its methods kept, a docstring and `__slots__ = ()` dropped), is the
  `NamedTuple` class it declares, with the record protocol above. Its field names are a str split
  on commas and spaces or a list or tuple of strs, `defaults=` a list or tuple for the rightmost
  fields. The fields take the types the import's calls give them. A first pass declares the class
  as a plain one whose `__init__` takes the fields without hints, so the fixpoint types them as any
  parameter (ADR 0300). The second declares the `NamedTuple` with those types. The checks of
  `namedtuple` refuse with CPython's messages: an invalid identifier, a keyword, a field starting
  with `_`, a duplicate, more defaults than fields. Also refused by name: `rename=True`, `module=`,
  a typename or field names that are not constant, a typename other than the name it is bound to,
  and a namedtuple anywhere else (in a function, a decorated class).
  A field of several types or none (#2120) is a variant field: one the calls give values of
  several types, or one no call gives a value. So is a field of a `NamedTuple` or a dataclass
  hinted with a union of several of `None`, `bool`, `int`, `float` and `str` (`int | str`,
  `Union[int, str]`, `Optional[int | str]`). Such a field holds the value boxed, `None` included.
  Its text, equality (the semantics table's `==`, so `P(1) == P(True)`), unpacking, a constant
  index, `_replace`, `_make` of a display, `_asdict`, any index and iteration work as for any
  field; `hash` stays refused over it. A union with any
  other type stays refused by its hint. `@staticmethod`, `@property` and the methods `__eq__`,
  `__len__`, `__getitem__`, `__setitem__` are what `==`, `len`, `obj[i]`, `obj[i] = v` and
  `obj[i] += v` call, `__enter__` and `__exit__` what `with` calls. An attribute of a class holds a
  number, a str, bytes, a list, a tuple, an enum member or an object (#1759, #2107); a list stored
  is the list given, shared as in CPython, and a dataclass compares str and list fields by value. An
  optional str or list, a dict or a set in an attribute is refused.
- **Single inheritance** (#1933): a plain class may derive from one plain class of the module, to any
  depth, or of another module of the import (#1955), named `B` of `from m import B` (or `as C`) or `m.B`
  of `import m` (or `as x`, or `from pkg import m`); an exception class likewise from an exception class
  of another module. A class imported from another module of the import is bound as one of the module's
  own: it is constructed, raised, caught (`except B`, `except m.B`), tested by `isinstance(x, B)` or
  `isinstance(x, m.B)` and its methods called as `B.m(self)` there. A hierarchy may run over several
  modules; `m.B.m(self)` and a class reached through a module-level alias stay refused. Its objects have the attributes of its bases and those its own `__init__` adds; an attribute
  assigned in both is the base's and has one type. A method a subclass redefines is virtual in the class
  that first defines it and an override below, so a call through an object of the base - also from the
  base's own methods and from `__init__` - runs the method of the object's class; an override takes and
  gives the types of the method it redefines (`PLY1840` otherwise), and a parameter without a hint
  takes what reaches either. A class without `__init__` takes its nearest base's. An object is made as
  Python makes it: constructed with every attribute unset, then the `__init__` its class has is called
  on it, so a method `__init__` calls is the override. `super().m(…)` and `super().__init__(…)`, in an
  instance method, call the nearest base's method past the overrides (`super().__init__()` where no base
  has one does nothing); `B.m(self, …)` calls `B`'s method on the object, past the overrides only where
  it is the one `super()` would reach. A class attribute, one name bound to a number, truth value or str
  literal in the class body, is read through the class as that constant and through an object as the
  value of the object's class, which a subclass may shadow with one of the same type; assigning it, an
  object attribute of its name and a method of its name are refused. An object of a class where its
  base is expected - a parameter, a result, a variable, the elements of a list or dict display, a
  conditional - is one of the base; `isinstance(x, B)` tests the class, `type(x)` gives the object's.
- **Special methods** (#1946), inherited and redefined in subclasses like any method: `__str__` and
  `__repr__` give `str()`, `repr()`, `print` and f-string fields (`str` is `__repr__` for a class
  without `__str__`; the default `repr`, which shows where an object lies, is refused). The rich
  comparisons `__eq__`, `__ne__`, `__lt__`, `__le__`, `__gt__` and `__ge__` run as the data model runs
  them: the left operand's method, then the right's reflected one (`<` is `>` of the right), the right
  first where its class is a proper subclass of the left's, each declining with `NotImplemented`;
  when both decline `==` is identity, `!=` its negation and an ordering raises `TypeError` with
  CPython's message. `!=` without `__ne__` negates `__eq__`. A comparison returns a `bool` or
  `NotImplemented` - typed as an optional truth value - and its other operand, hinted `object` or not
  at all, is an object of the hierarchy. `sorted`, `list.sort` and `min` use `<`, `max` `>`; a list
  search or comparison tests identity before `==`, as `PyObject_RichCompareBool` does. `hash()` is
  `__hash__`'s result, kept where an `i64` holds it (`-1` becoming `-2`) and else hashed as an
  `int`; of an `int`, a `bool` and a tuple of them it is CPython's (modulo 2**61 - 1, and the
  xxHash-based `tuplehash`); a class with `__eq__` but no `__hash__`, an object without `__hash__`
  and a `str`, hashed with a per-run key, are refused. Truth is `__bool__`, else `__len__() != 0`,
  else true. `in` is `__contains__`, else a search of what `__iter__` gives. `__iter__` - a generator
  or a method returning `iter(...)` of a list, tuple, str or iterator - serves `for`, comprehensions,
  `list()`, `sum`, `sorted`, `min`, `max`, `any` and `all`. A function returning an iterator becomes an
  IR iterator function, which runs at the first element where CPython runs it at the call; so it is
  only `return iter(x)` (a docstring aside) of a parameter or of an attribute of the receiver that no
  code but an `__init__` assigns, which is the same object at both times. Statements before the
  return - a `print`, a counter - an `x` read from other state, and any other iterator returned, a
  generator expression or `reversed()`, are refused (`PLY1813`).
- An **`Enum`** or **`IntEnum`** of integer literals is an IR enum: `E.A`, `.value`, `.name`, `E(v)`
  (`ValueError` for a value no member has), iteration in definition order and `match` on members. A
  member of a plain `Enum` equals only itself; an `IntEnum` member is also its integer.
- **`None`**: a function that returns a value on some paths and falls off its end on others returns an
  optional; an attribute of `None` raises `AttributeError`.
- Several bases (#762), a base of the standard library or a built-in type, a
  dataclass with a base or as one, `super()` with arguments or outside an instance method, the
  `@classmethod`, metaclasses, operator methods such as `__add__` and `__call__`, iteration through
  `__getitem__` alone, special methods assigned in the class body,
  class attributes that are no literal, `field(default_factory=...)` and nested classes are `PLY1840`, naming the issue
  that imports them; generics `PLY1841`; attributes created outside
  `__init__`, `setattr` and its kin `PLY1844`.

## Exceptions

`raise E`, `raise E("message")`, `raise e`, bare `raise` in a handler, and `try` with `except E`,
`except (A, B) as e`, bare `except`, `else` and `finally`. A built-in exception is the class of the
IR's library that stands for it - `ValueError` is `ArgumentException`, `ArithmeticError` is
`ArithmeticException`, the base of `ZeroDivisionError` and `OverflowError` as in Python, a failing
`assert` raises `AssertionException` - and `LookupError`, `NotImplementedError`, `UnicodeEncodeError`,
`AttributeError`, `ImportError`, `ModuleNotFoundError` and `struct.error` are classes the module
declares beside them, derived from the class Python derives them from (#1859). A class of these is
declared before the variable of a handler that names it. Each but `UnicodeEncodeError` records the
built-in it stands for (`IrClassType.Builtin`, #2016), so that the Python backend writes Python's own;
Python's `UnicodeEncodeError` takes five arguments and no message, so the module written back keeps a
class of that name. `struct.error` is caught and raised by the attribute of the module `struct`, also
imported under another name, or by `error` imported from it.
`class MyError(ValueError): pass` derives from that class.
`except LookupError` also catches the library's `IndexError` and `KeyError`, which do not derive from
the declared class. So the variable of `except LookupError as e` is an `Exception`, the nearest class
that holds all three (#1893), and `isinstance(e, LookupError)` still tests every class the handler
catches.
[Exceptions](../reference/exceptions.md#python) has the table. `else` runs under a flag the body's last
statement sets, outside the protected block; `finally` wraps both. The `str` of a `KeyError` of one
argument is that argument's `repr`, as CPython's `KeyError.__str__` gives it, whatever type holds the
exception later. A missing key of `d[k]`, `del d[k]`, `d.pop(k)` and `s.remove(x)` raises a `KeyError`
of the key, an `int`, `bool` or `str`, so `str(e)` is its `repr` there too (#1893). A key that is an
object keeps a message of its own, as its `repr` would name its address.

CPython unbinds the name of `except … as e` where the clause ends, so a function reuses `e` in handlers
of unrelated classes. Where only such clauses bind a name, and nothing but their own bodies reads it,
each clause binds a variable of its own, of the class it catches (#1957). `except SystemExit as e`
reads `e.code` beside `except Exception as e` in the same `try`. A name the function also assigns or
deletes, one a nested function, lambda, comprehension or class reads, or one a clause inside another
clause binds again keeps one variable for the function. Its handlers' classes join to the nearest
exception class both derive from (#2116), so `except Missing as e` beside `except ValueError as e`
holds an `Exception`; classes with none in common are refused with `PLY1803`. The name is unbound
after every handler that binds it, also where the function bound it before the `try`, and a read
there is refused with `PLY1811` as CPython raises `UnboundLocalError` (#2125).

An exception goes where one of its base exception class is held, as an object of a plain class does
(#2116): `describe(e: OSError)` takes the `FileNotFoundError` a failed `open` raised, or a
`class MyOs(OSError)`, and `isinstance(e, FileNotFoundError)` inside it is still true. A function
annotated `-> ValueError` returns a `MyErr(ValueError)`. A base where a class below it is held
(`Exception` into a `ValueError` parameter) stays `PLY1803`. A class derived from `OSError` is a C#
class derived from the `IoError` helper, which is open to subclasses.

`with` (#1758) inside a function, over a context manager class of the module - a class with
`__enter__` and `__exit__`, called in the statement or held in a name - is expanded before scopes and
types are read (`Resolution/WithExpansion`) into PEP 343's statements: the manager in a variable,
`__enter__` called and its result bound to the target, then `try`/`finally` around a `try` whose
handler of `BaseException` calls `__exit__` with the exception and raises it again unless the result
is true, the `finally` calling `__exit__(None, None, None)` on every other way out - the end of the
block, `return`, `break`, `continue` - under a flag that keeps it to one call. Several items nest in
their order. `__exit__` is given the exception for its type and its traceback too: they are `None`
exactly when the exception is, and a test against `None` is all the import lets them see; its
parameters are typed `BaseException | None` by those calls. `__exit__(self, *args)` whose `args` is
never read takes those three parameters instead. An `__exit__` that returns nothing never suppresses.
A file of `open()` is the one manager of the library: its `__exit__` closes it and never suppresses, so
the expansion raises the exception again without a test and what the block assigns is bound after the
`with`. Any other manager of a library (locks, `contextlib`), a target other than a name and a `with`
at module level are refused with `PLY1843` or `PLY1810`, naming the `with`; a `yield` inside one is
lowered as one inside a `try` with `except` (#1883). A function whose end a suppressed exception reaches returns `None`
there, as CPython does.

The OS exceptions (#1761) are the IR's error of the host, `IoError` (ADR 0010): `OSError`, with
`IOError` and `EnvironmentError` the same class, is `IoError`; `FileNotFoundError`, `PermissionError`,
`FileExistsError`, `IsADirectoryError` and `NotADirectoryError` are `IoError` of one kind each, and
`UnicodeDecodeError` is `IoError` of invalid data, made with `IoErrorOfKind` (#1851). As in Python,
`except OSError` does not select it. In an import that decodes (`decode`, `str(b, encoding)` or
`open`), `except ValueError` and `isinstance(e, ValueError)` select it as well (#1854), and the
variable of that handler is an `Exception`. `isinstance` against an OS exception tests the kind as
its handler does. `e.errno` is the number POSIX gives the kind (`ENOENT` 2, `EACCES` 13, `EEXIST` 17, `EISDIR`
21, `ENOTDIR` 20; 0 for an error the host does not classify), `e.filename` the path, `e.strerror` the
platform's message. `str(e)` (also of an optional error), `repr(e)`, `print(e)` and f-strings give CPython's text (#2097, #2083): `[Errno 2] No such
file or directory: 'x'` and `FileNotFoundError(2, 'No such file or directory')` for an error of the
host, the bare argument and `PermissionError('denied')` for one the program raises. A subclass the
program raises, `FileNotFoundError('x')`, is of its kind, so its handler selects it. An OS error made
with a number and a text, `OSError(22, 'bad')`, stays refused (`PLY1843`). A `try` one of whose handlers selects a kind is lowered as Python's handlers are:
one clause that catches every exception and tests each handler in its order - its class, then the
kind - raising again what none selects, after the `finally` blocks inside the `try` have run.

`raise E from C` (#1828) makes `E`, then `C`, and raises `E`. The cause shows only in a traceback
and in `__cause__`, which the import does not take, so it is evaluated for what it does and not kept:
`None`, a class of exception, an exception made of a message, a value of an exception or an optional
one, or a call that gives `None`. A cause of any other type - CPython raises `TypeError` for it - is
`PLY1843`, naming the type, and so is a class that is no exception.

`except*`, exception classes with members, and `return`, `break` or `continue` in a `finally` are
`PLY1843`.

## Files

`open(file, mode='r', encoding=None, newline=None)` (#1761), positional or by keyword, is the IR's open of
the host (ADR 0010): the modes `r`, `w`, `a` and `x`, each with `b` or `t`; the encodings `utf-8`,
`utf-8-sig`, `latin-1`, `ascii` and `utf-16` by any of the aliases CPython's codec registry has for
them, `utf-8` where the call names none - never the locale (ADR 0010 item 4); the newlines `None`,
`''`, `'\n'`, `'\r\n'` and `'\r'`. The mode, the encoding and the newline must be constants (`PLY1802`).
What CPython refuses of them raises where CPython raises it: `ValueError` for a mode it does not
read and for an encoding or a newline given to a binary file before the file is opened; `ValueError`
for another newline and `LookupError` for a name no codec has after it, the file created or emptied
as its mode says and closed again. Another codec of CPython (`cp1252`, `utf-32`, …), a mode with `+`
and `buffering`, `errors`, `closefd` and `opener` are `PLY1833`.

A file object is a class of the module (`Model/PyFiles`) around the IR's open file, a text one of
`str` and a binary one of `bytes`, that also keeps whether it was closed and whether its mode reads
or writes: `read()`, `readline()`, `readlines()`, `write(s)` (the count of code points or bytes
written), `close()` (again does nothing), `closed`, `for line in f` (a line at a time, each with its
end) and `with open(…) as f`. A read or a write of a closed file raises `ValueError` ("I/O operation
on closed file."), a read of a file opened for writing and the other way round `io.UnsupportedOperation`,
an `OSError`, as CPython raises them. `os.path.exists` and `os.remove` (also `from os import path`
and `from os import remove`) are the IR's. Any other method, a size given to `read`, `seek`, `tell`
and the other functions of `os` are `PLY1833`, naming the call.

## The clock

`time` (#2068) reads the IR's clock (#2067). C# and JavaScript run it on every profile; every other
backend refuses the clock.

- `time.time()`, `time.monotonic()` and `time.perf_counter()` are `float` seconds: the nanoseconds as
  a `float`, divided by 1e9, as CPython divides them. `time.time_ns()`, `time.monotonic_ns()` and
  `time.perf_counter_ns()` are the nanoseconds as an `int`. `perf_counter` is the monotonic clock, as
  on CPython for Linux. JavaScript's wall clock counts milliseconds.
- `time.sleep(secs)` takes an `int`, a `bool` or a `float` and checks it as CPython 3.14's `pytime.c`
  does, in this order:
  - a NaN is `ValueError('Invalid value NaN (not a number)')`;
  - nanoseconds beyond the 64 bits of `PyTime_t`, infinities included, are
    `OverflowError('timestamp out of range for C PyTime_t')`;
  - a negative length is `ValueError('sleep length must be non-negative')`, after rounding away from
    zero (`_PyTime_ROUND_TIMEOUT`), so -1e-10 is negative and 1e-10 sleeps one nanosecond;
  - a deadline, the monotonic clock plus the length saturated at the 64 bits, that reaches their
    maximum is `OSError(22, 'Invalid argument')`, as Linux's `clock_nanosleep` rejects it, so
    `time.sleep(9223372036)` raises once the clock is past 0.854775807 s.
- A keyword, a wrong count of arguments, and an argument of another type raise `TypeError` in
  CPython, and the import refuses them with `PLY1802`.

### The calendar

`time.gmtime`, `localtime`, `mktime`, `asctime`, `ctime`, `strftime` and `struct_time` (#2069) compute
the calendar in the IR over the clock and the host's offset from UTC (`LocalOffset`, #2067), and read
the type record of the host's zone, its DST flag and abbreviation, by `LocalIsDst` and
`LocalAbbreviation` (#2077). The reference is CPython 3.14 on Linux with glibc 2.44; on other
platforms a run takes the platform's offsets and names, and what only glibc answers is refused.

- A `struct_time` is its nine fields and `tm_gmtoff`. `gmtime` and `localtime` take no argument,
  `None`, an `int` or a `float` (floored, `ValueError` for a NaN, `OverflowError` for a timestamp
  beyond `time_t`, and glibc's `OSError` of errno 75, 'Value too large for defined data type', for a year
  beyond C's `int`; a year past `INT_MAX` wraps as CPython's `tm_year + 1900` does); `struct_time` takes a tuple
  of nine. Indexing,
  `len`, the `tm_*` attributes and `str()` read it; `tm_gmtoff` and `tm_zone` of a `struct_time` made
  from a tuple are `None`.
- `localtime`'s offset comes from the host's zone rules. Before 1677 it is the offset of the earliest
  instant, after 2262 that of the first year from 2040 with the same leap-ness and weekday of
  1 January. `tm_isdst` and `tm_zone` are the flag and abbreviation of the zone's type in force, as
  the zone file has them: Dublin's winter GMT is daylight time (`tm_isdst` 1) and its summer IST
  standard, Moscow after March 2011 is MSK at both offsets. `str()` and `repr()` of a local time
  carry the flag. A `struct_time` made of a tuple keeps the flag it was given.
  The offset of local mean time, before a zone's first change (Berlin before 1893: 3208 seconds), is
  whole minutes in C# and JavaScript (3240 and 3180), as .NET and `Date` read it; glibc, which
  CPython reads, and the interpreter keep the seconds.
- `asctime`, `ctime` and `strftime` check a tuple as CPython's `gettmarg` and `checktm` do, with their
  messages. `strftime` takes a constant format of `%a %A %b %B %d %H %I %j %m %M %p %S %U %w %W %y %Y
  %z %Z %%` in the C locale; the other directives are `PLY1833`. `%Z` is the zone's abbreviation for
  no time or a local time, and `GMT` for `gmtime`'s; of a time tuple glibc writes `tzname[tm_isdst]`,
  which each call of `localtime` sets again, and that is `PLY1833`.
- `mktime` takes a tuple or `struct_time` of any `tm_isdst` and searches for the instant as glibc
  2.44 does (its `mktime.c`, converted, with its `ranged_convert`), its offset cache a global of the
  program: a repeated hour gives the offset the previous call found, as on glibc, and no instant is
  `OverflowError('mktime argument out of range')`. A skipped hour is settled by the zone's DST flags
  of the probes (#2077), so Europe/Dublin, Africa/Casablanca and Europe/Moscow in 2011 give glibc's
  side of the gap. A flag of 0 or 1 that the time found does not have takes the offset of the nearest
  time that has it, probed a week at a time up to about seven years either side; where none has it,
  an hour of daylight time is assumed (UTC: `tm_isdst` 1 is an hour earlier). JavaScript has no zone
  record, neither `Date` nor `Intl` gives glibc's flag, so it refuses `mktime` by name (`it has no
  zone record`); #2142 tracks giving it back for the times outside a gap.

- `time.tzname[0]` and `[1]` (also `[-1]` and `[-2]`), `daylight`, `timezone` and `altzone` are
  computed at each read as CPython's `init_timezone` computes them at import: from the zone's types
  in force on 1 January and 1 July of the clock's year (as an average year of 365.25 days rounds it),
  swapped where January keeps the daylight time, as in Sydney. `tzname` as a value, or indexed by
  anything else, is `PLY1833`: no tuple of str is held.
- JavaScript refuses the zone record by name (`it has no zone record`): `tm_isdst` and `tm_zone` of a
  local time, `str()` of one, `%Z`, `mktime`, `tzname`, `daylight`, `timezone` and `altzone`.

## The host process

`sys` and `print()` (#1740) are the IR's host process (ADR 0010), so a translation of them runs where
the target has standard output: C# and JavaScript on node; every other backend refuses the host.

- `print(*objects, sep=' ', end='\n', file=None, flush=False)` writes the `str` of each object, as
  `str()` gives it, joined by `sep` and ended by `end` (each a `str` or `None`), to standard output, to
  `sys.stderr` or to a text file of `open()`; `flush` is a constant and nothing to do, as the streams of
  a translation are written as they are called. A starred argument is a `list[str]` and alone.
- `sys.stdout.write(s)` and `sys.stderr.write(s)` write the `str` as it is and give its count of
  code points; their `flush()` does nothing. `from sys import stdout, stderr` binds them too.
- `sys.argv` is a list made once, when the module starts: the name of the source file, then the
  arguments the host gives the program, each kept whole. What the program does to it lasts.
- `sys.platform` is `linux`, `win32` or `darwin` by the host, the IR's `other` elsewhere, where CPython
  names the system itself; `sys.maxsize` is 2**63 - 1, a 64-bit CPython's.
- `hasattr(m, 'name')` and `getattr(m, 'name'[, default])` of a module by a constant name (#2052)
  answer as CPython 3.14 does. A module of the import has the names it binds. One of the standard
  library has those `Model/Attributes/attributes.txt` lists per platform, generated by `generate.py`
  from typeshed's stubs with CPython 3.14 as the oracle of linux. An attribute every platform has is
  `True` and its read, one no platform has is `False` and the default; one only some have is a test of
  the host's platform where the program runs, so `getattr` of it is refused. A translation runs as a
  script, so what only the interactive interpreter sets (`sys.last_exc`, `sys.ps1`) is on no platform.
  An attribute whose presence depends on how CPython was built (`sys.gettotalrefcount`), a
  `getattr` with no default of an attribute that is absent, a default that is not a constant, a module
  of the standard library for another `--python-version`, and any other receiver or name are refused.
- `sys.version_info` is `(3, minor, 0)` of the version the source is written for
  (`--python-version`); compared with a tuple of `int` constants, `sys.version_info >= (3, 8)`, it is a
  constant of the import.
- `sys.exit(code)` raises `SystemExit`, which derives from `BaseException` only: `except SystemExit`,
  `except BaseException` and a bare `except` catch it, `except Exception` passes it on - an import that
  can raise it (a module imports `sys` or names `SystemExit`) tests each such handler for it, after the
  `finally` blocks inside the `try`, as Python's handlers run. `e.code` is the `int` or `None` the exit
  was given; `str(e)` is its text, empty for `sys.exit()` and `sys.exit(None)`. The class keeps the
  `str` of `sys.exit("message")` as well, so that whoever runs the program can end it as CPython's
  interpreter ends a script: the status of the `int`, 0 for `None`, 1 after writing the `str` and a line
  end to standard error. A translation has no entry of its own: the tests give the fixture's module one
  that does so (`PythonSysFixtureTests.Entry`).
- `str()` of an optional `int`, `float`, `bool` or `str` is `None` or the text of the value.
- `os.name`, `os.sep`, `os.pathsep`, `os.altsep`, `os.linesep` and `os.devnull` (#1931) belong to
  the platform the program runs on, not the one that translated it: each is read from the host's
  platform where the program reads it - `nt`, `\`, `;`, `/`, `\r\n` and `nul` on Windows, `posix`, `/`,
  `:`, `None`, `\n` and `/dev/null` everywhere else - and never folded into a constant, so one
  translation answers on both. `os.curdir` and `os.pardir` are `.` and `..`. Imported from `os` they
  are the same.
- The environment is the host's: `os.environ[k]` (`KeyError` of the name where it is not set),
  `os.environ.get(k)` and `os.getenv(k)` (an optional `str`), either with a `str` default (a `str`),
  `k in os.environ` and `not in`, of a `str` name; `from os import environ, getenv` binds them too.
  `os.environ` written, deleted from, iterated or held as a value is `PLY1832`. `os.fspath(p)` of a
  `str` or `bytes` is `p`.
- `sys.path`, `sys.modules`, `sys.flags`, `sys._getframe`, `sys.settrace`, `sys.audit`, `sys.monitoring`,
  `sys.stdin`, `sys.version` and the other members of the interpreter are `PLY1833`, naming the member;
  `sys.stdout` taken as a value is `PLY1832`.

## Functions and modules

- **Parameters**: positional, keyword, positional-only (`/`) and keyword-only (`*`), with defaults.
  A call binds positional arguments, then keyword ones, then the defaults, as Python does; the
  arguments are evaluated in the order written - where that is not the order of the parameters, every
  argument that could tell is held in a temporary first. An argument that does not bind, `*args` and
  `**kwargs` are `PLY1830`; a default of a mutable type (`[]`, `bytearray()`, an object) `PLY1834`.
- **Nested functions** are lambdas over the variables they share with the functions they stand in:
  one storage location for both, so a later assignment is seen and `nonlocal` writes back, as Python's
  cells do. A nested function may read a variable of its function only where that variable is assigned
  on every path to its `def` (`PLY1811`), and is defined once, outside loops and conditionals
  (`PLY1830`).
- **Lambdas** and functions of the import are values as `key=` of `sorted`, `min` and `max`, as
  the function of `map` and `filter`, passed to a callback parameter, and - since #2059 - wherever a
  value goes: held by a local, returned, kept in a list or a dict, captured by a nested function and
  called through what holds it (`op = add if n > 0 else sub`, `make(3)(n)`, `ops['+'](a, b)`). The
  type is the function type of the callbacks, so two functions of one signature join and a variable
  assigned both is typed by both; a call through any expression of a function type passes its
  arguments' types to every function and lambda that can reach it. A returned nested function or
  lambda is a closure with an environment of its own per call, as Python's cells are. A call of a
  value of another type is `PLY1802`. A lambda value may have defaults, `*args` and `**kwargs` (#2065):
  its defaults are evaluated once, where it is made, and held by it, so each lambda of
  `[lambda x, k=k: x + k for k in range(3)]` keeps its own. A call through the value may leave out a
  parameter with a default, give it by position or by keyword, give more values by position to its
  `*args` (a `tuple[T, ...]` of the joined types) and more keywords to its `**kwargs` (a `dict[str, V]`).
  The function type records which parameters have defaults and the call passes the bits of those it
  gave, so the lambda the place holds fills the others from its own defaults. A call CPython answers
  with `TypeError` (too many arguments, a keyword no parameter takes, one given twice, one left out
  without a default) is refused by name, as are positional-only and keyword-only lambda parameters. A generator function of the module is such a value too (#2064):
  its type's result is the iterator it yields, so `g = gen if n > 2 else evens` or `[gen, evens]` joins
  two generators of one element type, and a call through it gives the iterator a direct call gives; a
  nested generator function, lifted to the module (#1883), is one as well. A lambda with defaults,
  `*args` or `**kwargs`, and a call through a module constant or `global` stay `PLY1832`.
- **Callback parameters** (#1911): a parameter a function only calls, or passes on where another
  function takes a callback, takes the name of a function of the import, of the module, nested in the
  caller or imported, by position or by keyword. Its type is a function type (`PyKind.Function`): the
  parameters' types, the result, and the functions that reach it. Two functions of one signature join;
  any other pair is `PLY1803`. A call through the parameter passes its arguments' types to every
  function that can reach it, as a direct call does, so an unannotated function passed in is typed by
  the calls made through the parameter. `Callable[[A, B], R]` from `typing` or `collections.abc` gives
  the signature as a hint. The lowering passes an `IrFunctionRef`, or the local of a nested function,
  and calls through the parameter with `IrInvoke`. A callback parameter that is compared, or kept in
  a tuple or a typed list, refuses the function passed to it with `PLY1832`, as do generators passed
  to a function of the module, a function as a default or as a module value. A call through the parameter with keyword arguments or the wrong number of them
  is `PLY1830`.
- **Lambdas, built-ins and bound methods as callbacks** (#1920): a lambda with plain parameters
  passed to a callback parameter is one more function that reaches it - the function type lists its
  lambdas beside its functions, the calls through the parameter type its parameters, and the lowering
  makes it an `IrLambda`, whose body is a statement where it gives `None`. `CallbackExpansion` runs
  after `WithExpansion` and rewrites a built-in or a bound method passed where a function is taken -
  as `key=` of `sorted`, `min`, `max` and `list.sort`, to `map` and `filter`, to a parameter of a
  function of the module that calls it with one count of positional arguments - into the lambda
  that calls it: `key=len` is `key=lambda value: len(value)`, `each(out.append, xs)` is
  `each(lambda value: out.append(value), xs)`. That is the same function only where the name read
  cannot change before the call, so a built-in qualifies where the module binds its name nowhere,
  and a bound method where its receiver is a parameter never assigned, or a local assigned once,
  that nothing declares `global` or `nonlocal`. A lambda with defaults, `*args` or `**kwargs`, a
  shadowed built-in, a receiver bound again or reached by an attribute path, and any of them passed
  where no callback is taken stay `PLY1832`; a lambda passed to a callback nothing calls leaves
  the parameter's type unknown, `PLY1801`.
- **Aliases** (#1899): CPython's local-alias idiom - `append = out.append`, `_len = len`,
  `sq = square` - is expanded before the scopes are resolved (`AliasExpansion`). The variable must be
  bound once, in a block before the statements that call it, read only as a callee, and unknown to the
  functions nested in the function. Each call through it then calls what it names, and the assignment
  goes. A receiver is read again at the call only when no call can rebind it: a parameter the function
  never assigns, a local bound once before the alias, neither seen by a nested function, or a name of the
  module or a built-in that no function binds or declares `global` and the module binds once at most - a
  module (`root = math.isqrt`), a class (`twice = Util.twice`), a type (`decode = int.from_bytes`). Any
  other receiver - a closure variable another function rebinds through `nonlocal`, an attribute path
  such as `self.items`, a local bound again - is kept in a variable new to the module where the alias
  stands, as Python binds it there. A receiver that may be None is refused (`PLY1802`): CPython raises
  its `AttributeError` where the alias is made, the translation would raise it at the call. A copied
  name must be a function of the module or a built-in that no function binds or declares `global` and
  the module binds once at most. An alias that is returned, passed, assigned twice, read in a nested
  function or copied from any other name stays a function value, `PLY1832`.
- **`type(x)`** (#1927): read where the static type of `x` answers it. `type(x).__name__` and
  `__qualname__` are the name of the class; `type(x) is C`, `is not`, `==`, `!=`, `in (C, D)` and
  `not in` test the class against classes named, a built-in one or one of the import; the text,
  `<class 'int'>` or `<class 'module.C'>`, is what `str()`, `repr()`, `format()` and f-strings
  write; `type(self)(…)` makes a new object of a class of the module. A value of a built-in
  type, an enum member and an object of a class without subclasses have one class, and the answer is
  a constant; an exception caught by a class with subclasses in the import is tested against each of
  them, the deepest first (`IrTypeTest`). The operand is evaluated once, where `type(x)` stands, and
  an `if` whose test the types answer false leaves its body out. The class held, returned or
  compared with another class, the three-argument form, other attributes of the class, a caught
  built-in exception (which can be of any of its built-in subclasses), an optional and a new object
  of anything but one class of the module stay refused.
- **Generators**: a function with `yield` or `yield from` is an iterator function of #1327 - its
  body runs when the sequence is enumerated, a bare `return` anywhere in it ends the sequence (#1973),
  and a `for` that leaves early closes it. A `yield` inside
  a `try` with `except` or inside a `with` is lowered by
  [`IteratorTries`](../reference/sequences.md#a-yield-inside-a-try-with-handlers) (#1883), for the
  interpreter, C# and JavaScript. It stays `PLY1832` in a `finally` block, in a `match`, in a loop over a dict, and
  wherever the try has a handler it cannot rebuild. A nested generator becomes a function of the module
  whose first parameters are the variables it captures, and the nested name holds a lambda that calls
  it. That keeps CPython's meaning only when those values cannot change after the `def`. So a nested
  generator is `PLY1832` when it assigns a variable of the function around it, captures a variable of
  a function further out, captures a variable assigned after the `def`, or calls a function nested
  beside it. `send`, `throw` and `close` of a generator are outside the subset.
- **The call map**: the built-ins above and `math.sqrt`, `isqrt`, `floor`, `ceil`, `trunc`, `fabs`,
  `copysign`, `gcd`, `isnan`, `isinf`, `isfinite`, `pi`, `e`, `tau`, `inf`, `nan`, each by the name its
  import binds; `math.sqrt` of a negative number raises `ValueError`, `math.floor` of a NaN `ValueError`
  and of an infinity `OverflowError`. A module that rebinds a built-in's name calls its own function.

## Diagnostics

| Code | Meaning |
| --- | --- |
| `PLY1800` | CPython refuses the source: a tokenizer, parser or compile-time error, with its class and message |
| `PLY1801` | a type that is not known, or a hint the import does not know |
| `PLY1802` | an expression outside the subset |
| `PLY1803` | values of types no type of the import holds both of |
| `PLY1804` | reserved: an integer literal beyond 64 bits, which the import no longer refuses |
| `PLY1810` | a statement outside the subset, a module-level statement that runs code |
| `PLY1811` | a local that may be unbound |
| `PLY1812` | a match pattern outside literals, enum members, alternatives, captures, `_` and guards |
| `PLY1813` | a `for` over something that is no sequence |
| `PLY1820` | a sequence operation outside the subset |
| `PLY1821` | a slice that is no value |
| `PLY1822` | a string operation outside the subset |
| `PLY1823` | a `struct` format or byte order outside the portable subset |
| `PLY1830` | a feature of functions outside the subset |
| `PLY1832` | a function value that escapes, a generator or a coroutine outside the subset |
| `PLY1833` | a name neither part of the import nor in the call map |
| `PLY1834` | a mutable default |
| `PLY1840` | a class feature outside dataclasses, simple final classes and enums |
| `PLY1841` | a generic declaration |
| `PLY1842` | a `dict` or `set` operation outside the subset: a key that is no int, bool, str or plain object, an optional value, the iteration of a set where its order counts, a view kept as a value, a method other than those of [Dicts and sets](#dicts-and-sets), a change to a `frozenset` |
| `PLY1843` | an exception construct outside the subset |
| `PLY1844` | an attribute created dynamically |

## Known differences

Beside `py-number-widened`, `py-int-power-sign` and `py-complex-power`:

- `py-int-held-64`: an `int` kept in an attribute, a tuple, an optional, a module table or variable,
  a key of a dict or an element of a set, or used as an index or a count, is 64 bits wide there; one
  beyond raises `OverflowError` - also where a key beyond 64 bits is only looked up, which Python
  answers with `KeyError` or `False`.

- `py-float-identity`: CPython finds the very same NaN object equal to itself inside a list, a tuple,
  `in` and the list methods `index`, `count` and `remove`; the import compares by value, so a NaN is
  never equal.
- `py-sort-nan`: floats sorted with a NaN among them may come out in another order than timsort's.
- `py-str-surrogates`: a str is held as UTF-16, so a lone high surrogate followed by a lone low one,
  made with `chr`, is one code point where Python has two.
- The OS exceptions are told apart by the kind of the IR's error: an `OSError` the program raises
  itself is of no kind, so a handler of a subclass does not select it, nor does `isinstance`; its
  `e.strerror` is its text where CPython's is `None`; an import that cannot decode cannot raise `UnicodeDecodeError`, so only
  an import that decodes treats it as a `ValueError` - in a handler and in `isinstance`, which tests
  the kind of the error as a handler does (#1854); and `e.errno` is 0, not `None`, for an
  error the host does not classify, `io.UnsupportedOperation` among them. Opening a directory raises
  `IsADirectoryError` on every system, where CPython on Windows raises `PermissionError`.
- `sys`: `e.code` of `sys.exit("message")` is `None`, not the message, and of `sys.exit(True)` 1, not
  `True`; `sys.argv[0]` is the name of the source file, where CPython has the path the script was
  started by; `sys.version_info` has no release level, and its micro version is 0.

## Tests

The fixtures `tests/fixtures/prototype/python/{scalars,control,functions,memory,types,modules}.py`
(`modules` imports `helpers_lib`) are run by CPython through `oracle.py` on calls of their own -
the boundary values of each operation, random operands (seed 1800), every branch of every construct -
and the outcomes are recorded under `recorded/`. The unit tests hold the interpreter and the C#
emitted from the IR to the recordings, the acceptance tests the JavaScript emitted from the IR and run
by node, and the round trip the Python the backend writes from the IR, run by CPython; the tests of
the Python layer hold the recordings to CPython again. `MemoryLoweringTests`, `TypeLoweringTests` and
`ModuleLoweringTests` hold the scenarios and test designs of #451, #453 and #450 and every refusal.

The tokenizer, parser and compile-time checks are held by `PythonSyntaxTests` to the cases of
`tests/fixtures/python/syntax` - `versions.jsonl` and `errors.jsonl` (written for this repository,
one source per rule, error and boundary), `trees.jsonl` and `cpython-tests.jsonl` (snippets of
CPython's `Lib/test`, PSF-2.0); every expected verdict and tree is the one CPython 3.14 produces -
and by the Python layer's
`PythonSyntaxOracleTests` to the pinned CPython, as described under [Parsing](#parsing).
