# O0005 — Remove instructions whose results and effects are unobservable

<!-- status: implemented (prototype) -->
> **Status: implemented (prototype).** `O0005DeadCode` runs among the passes over the legalized module ([#1353](https://github.com/Hawkynt/Polypiler/issues/1353)), over the library functions and every function a helper was inlined into, and removes the library functions nothing calls any more. Removal on SSA with effect summaries is its target state. Switched off with `--disable-opt O0005`.

## What it does

- A choice on a constant keeps the branch it takes - in a block of its own where the branch declares a
  variable, whose scope must not grow - and a loop whose condition is false from the start goes.
- Every statement after a return, a throw, a break or a continue in its block goes.
- A variable nothing reads goes with its declaration and its assignments, where their values may go
  unevaluated; an empty block, and an empty choice on such a value, goes.
- A store into a variable its block declares goes where no later statement of the block reads it - the
  last value of a counter an unrolled loop leaves - and so does the declaration no later statement
  names, even where a variable of the same name in another block is read.
- A nested block that declares nothing is spliced into the block around it.
- A call whose value nothing uses goes where the effect summary of its function (`IrEffects`,
  [#1361](https://github.com/Hawkynt/Polypiler/issues/1361)) says it writes nothing, cannot trap and
  ends - `Sq(x);` with `static int Sq(int x) => x * x` -, and so does such a call in a value that may
  go unevaluated, `int t = Sq(x);` with `t` unread. A variable an expression binds keeps its
  declaration, read or not.
- A function legalization copied in from the libraries that nothing calls any more - everything it did
  was inlined - goes, and with it its entry in `IrModule.Implementations`; its licence notice stays.
  One the first value of a global calls is called ([#4910](https://github.com/Hawkynt/Polypiler/issues/4910)).
- The Go backend decides choices, `&&`, `||`, `!` and comparisons on constants, and loops that are false from the start, in
  every function of the program, not only where a helper was inlined
  ([#3113](https://github.com/Hawkynt/Polypiler/issues/3113)). A global whose first value it decides is a new one,
  which every read and assignment then names; in a module whose classes have static fields the first values stay
  ([#3294](https://github.com/Hawkynt/Polypiler/issues/3294)). A choice between constant texts that is compared with one,
  `typeof name !== "string"`, is the condition of the choice, and what the left side of `&&` or `||` has answered is not asked
  on its right ([#4034](https://github.com/Hawkynt/Polypiler/issues/4034)): `name == nil || *name == ""` for
  `!name || typeof name !== "string"`. It must not fire where a side calls or stores, nor drop a left side that may trap.
- The C++ backend does the same in every function and closure of the program, the first values of globals
  aside, and then runs the whole of O0005 over every function that holds no block value: what the conditions leave
  empty or unread goes too ([#3451](https://github.com/Hawkynt/Polypiler/issues/3451)). A comparison the types of
  its integers decide is a constant as well, `n < 0` of a `u32`; what its operands do besides is done in front of the
  branch ([#4267](https://github.com/Hawkynt/Polypiler/issues/4267)). An assignment of a variable to itself, what
  `x = x !== undefined ? x : 0` leaves of a number, goes with them, and a constant of the module the C++ does not name
  is not declared ([#4422](https://github.com/Hawkynt/Polypiler/issues/4422)).

## Example

A 64-bit big-endian load for `net2.0`, after inlining, propagation and unrolling.

### Before

With `--disable-opt O0005`:

```csharp
int index = 0;
bool little = false;
int index2 = 0;
int size = 8;
if (0 > (a.Length - 8)) {
  throw new global::System.IndexOutOfRangeException("index out of range");
}
ulong value = 0;
{
  {
    value = (ulong)a[0];
  }
  ...
  int offset = 8;
}
return value;
```

### After

```csharp
if (0 > (a.Length - 8)) {
  throw new global::System.IndexOutOfRangeException("index out of range");
}
ulong value = 0;
value = (ulong)a[0];
value = (value << 8) | (ulong)a[1];
...
return value;
```

## When it must not fire

- `int t = a / b;` with `t` unread: the division may trap, so the declaration stays.
- An assignment of a call to an unread variable, or a call standing as a statement, where the
  function writes something, may trap (`10 / x`) or may not end (recursion, a loop without a proven
  bound): the call has an effect.
- The call of another constructor a constructor begins with, `: base()` or `: this()`, stays also where
  that constructor does nothing ([#3455](https://github.com/Hawkynt/Polypiler/issues/3455)): it says how
  the object is made.
- A parameter, or a variable a lambda names, is never removed.
- A store into a variable declared outside its block - the loop around it may read it in the next pass -
  or one a later statement of the block reads, and a store before the declaration of its name in the block.
- A function of the program nothing calls: the prototype removes only what the libraries put in.

## Switching it off

`--disable-opt O0005`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

After [O0001](O0001-constant-folding.md), whose folded conditions it decides; the target pass
[O0501](O0501-target-unused-declaration-removal.md) removes what the target passes leave unused.

## How it is proven

`IrPassTests` checks the branch of a constant choice with and without a declaration, a false loop, the
statements after a return, an unread variable with a value that may trap and one without, a store
nothing reads before its block ends and the stores that may be read, and the library function nothing
calls; `DecidedConditionTests` the conditions of the Go backend and `CppDecidedConditionTests` those of the C++ backend; `EffectPassTests` the unused calls of a function that reads, that is pure, that traps, that
recurses and that writes, the constructor a constructor begins with, and the variable a binding keeps; `HelperEquivalenceTests` checks every
helper after all passes.
