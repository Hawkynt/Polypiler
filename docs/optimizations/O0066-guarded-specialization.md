# O0066 — Generate guarded specializations with a valid fallback path

<!-- status: planned -->
> **Status: planned.** Not implemented yet — tracked in [#778](https://github.com/Hawkynt/Polypiler/issues/778). Once implemented it is switched off with `--disable-opt O0066`.

## What runs today

One case of it, in the JavaScript frontend (#3410): a function of the module, no member and not nested,
whose JSDoc `int32` parameters the calls of the file widen to doubles gets one copy, `f<int32>`, whose
JSDoc `int32` parameters are int32 while every other takes what the calls pass, as in `f` - a stated
`uint64` the calls pass doubles stays a double, a stated `int32[]` they pass doubles in a `float64[]`
(#3881) - and a guard, `fGuarded`, of `f`'s signature. The guard tests
`x == (double)(int)x && (x != 0 || !IsNegative(x))` for each widened parameter - no effect, no trap; a
NaN, a fraction, -0 and a value past the int32 fail it - and calls the copy where it holds and `f`
otherwise. Every call of the module calls the guard; `f` keeps its body and its signature, which a
caller from outside calls. The copy is kept only where it lowers to fewer conversions of doubles to
integers, `ToInt32`/`ToUint32` of doubles or powers of a double exponent; it computes as JavaScript does
(`i * bits` of two int32 is a whole double up to 2^62), it is dropped where another parameter or the
result would mean something else (an `Array` for a typed array), it is never copied again, and its calls go
through the guards of the functions they call.
A copy of a function by the kinds its calls pass, `f<1>`, has an int32 copy and a guard of its own,
`fGuarded<1>`; copies that come out as one function share one of each.

The copy also reads the int32 fields of an object parameter as integers of [0, 2^15 - 1] where the
function only reads them, the parameter is never assigned, nothing in the file stores, steps or deletes
them but a constructor of their class in the object it makes (a store at the key of a key loop writes
every field), no constructor of the class hands its object on (`this` passed to a call or a method of it
called, where JavaScript would read the field undefined, #3432), and the function calls no function value
(#3405). A copy that takes no parameter as int32 has the signature of `f` and is named `fBounded`. The guard tests that the parameter holds an object and each such field such an integer. `p.n - p.k` of cross.js's
`FpVecByMatrix` is then an int32, the counters it bounds are int32, and no index converts a double.

```js
/** @param {int32} at @param {int32} bits */
function pick(t, at, bits) { return t[at & 3] + t[bits & 3] * ((at * bits) % 8) + 1 / at; }
// pickGuarded(t, at, bits): at, bits int32 and not -0 ? pick<int32>(t, (int)at, (int)bits) : pick(t, at, bits)
```

Not yet: the guards of the rest of this page (typed arrays, shapes), other frontends, and a switch.

## What it does

An exported `function sum(a)` can be called with anything, yet nearly every real call passes a
`Uint8Array`. Proving that is impossible; checking it once at entry is cheap. A guarded specialization runs
the typed fast path when the check passes and the original dynamic semantics when it does not — PRD §4.6:
"guarded paths must keep a valid fallback". The fallback is what distinguishes a guard from an assumption:
no input may behave differently than before. PRD §8 P4.

## Example

### Before

```
@sum(%a: dyn) -> dyn:                 // exported; fact %a : FixedSequence(u8) [Guarded: IsUint8Array(%a)]
  ...dynamic loop: s = ToInt32(s + a[i]) ...
```

### After

```
@sum(%a: dyn) -> dyn:
entry:
  %g = Guard.IsUint8Array %a                  // effect-free
  Br %g, fast, fallback
fast:
  %r = Call.i32 @sum.fast.u8((Dyn.Unbox.seq<u8> %a))     // typed loop: Add.i32[wrap], Load.u8
  Ret.dyn (Dyn.Box.dyn %r)
fallback:
  %d = Call.dyn @sum.generic(%a)                  // the original body, unchanged
  Ret.dyn %d
```

## When it applies

(1) Every guard predicate is effect-free and cannot trap ([#80](https://github.com/Hawkynt/Polypiler/issues/80)): it must not invoke getters,
proxies, `__instancecheck__`, overloaded operators or tied `FETCH`; predicates are restricted to the
intrinsic tests the language rules register as such. (2) Stability: the property tested cannot change
during the fast version — immutable type tags (a typed array's kind, an exact built-in type) are stable;
properties of mutable contents ("all elements are integers") are stable only if the fast version contains
no instruction that can modify the object ([#114](https://github.com/Hawkynt/Polypiler/issues/114)) — otherwise no guarded version is made. (3) The
fast version is derived from the same IR under the guarded facts; whenever the guard holds, fast and
fallback are equivalent — this is the obligation the differential measurement checks. (4) The fallback is
the original body with full dynamic semantics; it is never weakened, removed or replaced by a trap.
(5) The target profile can express the fallback (has a dynamic representation for the parameter); if not,
the pass does nothing for that function. (6) Guards are evaluated in parameter order, each at most once per
call, before any effect of the function. (7) [#492](https://github.com/Hawkynt/Polypiler/issues/492) grants the version and [#155](https://github.com/Hawkynt/Polypiler/issues/155) estimates
the fast path cheaper including the guard.

## How it is proven

`effect-facts` for guard purity and stability; the equivalence of fast and fallback under the guard is inherited from the proofs of the specializing passes (O0060–O0065), whose facts are exactly the guard's conclusion. No solver, no timeout path.

## When it must not fire

- `sum([1.5, 2])`: the fallback computes `(0 + 1.5) | 0 = 1`, then `(1 + 2) | 0 = 3`; a guard that only tested `a.length` would run the byte loop.
- `sum(['a'])` is 0 in JavaScript (`'0a' | 0`); `sum([1, , 3])` is 3. Both must come from the fallback.
- A guard written as `Array.isArray(a) && a.every(Number.isInteger)` calls into user-observable machinery on proxies and costs O(n).
- Guarding "list of ints" in Python and then calling an unknown function that appends a string to the list inside the fast loop.
- Replacing the fallback by `throw new TypeError(...)`: callers that passed plain arrays used to get an answer.

## Switching it off

`--disable-opt O0066`; active at `--opt balanced` and `speed`, off at `none`, `size` and `memory`. With it off, `Guarded` facts are treated as `Dynamic`.

## Interactions with other passes

runs in phase `specialize` after [#253](https://github.com/Hawkynt/Polypiler/issues/253) and the language specializations (it invokes them on the fast clone); enables every typed optimization on exported dynamic entry points. [#254](https://github.com/Hawkynt/Polypiler/issues/254) and its siblings consume the established conditions.
