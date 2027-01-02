# The Rust backend

**Status:** implemented for scalar code ([#461](https://github.com/Hawkynt/Polypiler/issues/461),
[#458](https://github.com/Hawkynt/Polypiler/issues/458), [#459](https://github.com/Hawkynt/Polypiler/issues/459));
arrays and slices, structs, enums, classes, interfaces and module state since
[#460](https://github.com/Hawkynt/Polypiler/issues/460) and [#462](https://github.com/Hawkynt/Polypiler/issues/462);
closures, function values, optional values, module state behind a `Mutex`, lists, maps and sets and
exceptions as `Result` since phase 2; lazy sequences as `Iterator` state machines since
[#1391](https://github.com/Hawkynt/Polypiler/issues/1391); shared collections, module state of objects, the module's initializer and
strings that may be null since [#1422](https://github.com/Hawkynt/Polypiler/issues/1422), which runs the Cipher framework. The runner that builds
and executes the output is [#468](https://github.com/Hawkynt/Polypiler/issues/468).
Related: [backends](BACKENDS.md) · [pipeline](PIPELINE.md) · [exceptions](../reference/exceptions.md) ·
[integer operations](../reference/integer-operations.md).

`polypiler translate <file> --from <csharp|javascript|python|rust> --to rust --output <dir>` writes a Cargo package:

| File | What it holds |
| --- | --- |
| `Cargo.toml` | `[package]` with `name` (the module's name in `snake_case`), `version = "0.1.0"`, the `edition` and, from Rust 1.56, `rust-version`; no dependencies |
| `src/lib.rs` | the header (`//!`: profile, helper licences, floating-point record, caveats, notices, the unsafe ledger), `#![forbid(unsafe_code)]` (`#![deny(unsafe_code)]` where the one unsafe lowering is used, see [Unsafe code](#unsafe-code)), the lints the code needs allowed, `pub mod <module>;` |
| `src/<module>.rs` | the constants, the spelling functions and helpers, the functions; a `#[cfg(test)] mod tests` when tests are asked for |
| `src/<placed>.rs` | the functions `RustEmitOptions.Modules` places in a module of their own, `src/util/bits.rs` for `util::bits` (see [Modules](#modules)) |

The backend builds a Rust syntax tree from the IR (`Polypiler.Core.Backends.Rust/Syntax/RustSyntax.cs`),
runs the target passes over it - helper inlining (O0500), removal of what nothing names (O0501) -
and prints it with `RustPrinter`, which writes what `rustfmt` writes in its default configuration.
Among the layout rules taken from rustfmt 1.99.0, its output the oracle of each test (#2897): the condition of an `if` or a
`while` has the whole line and puts the brace on the next one where ` {` does not fit after it; an `if` as the value of a
`let` goes on the next line where that saves more than one line; an operand of one column and an operator of one keep the
last operand on their line, `i < KEY_SIZES` and its chain below (`rewrite_pairs_one_line`); and a method chain as the one
argument of a callee of four columns or more overflows only with all its links on one line, the last one's arguments broken
from there (`force_one_line_chain`), where a narrower callee, `Ok(`, takes any one argument broken inside
(`combine_arg_with_callee`); the links after a root of several lines that is a call, an array, a struct or a block stand at
the root's indentation (`is_block_expr`), after a path or an expression in parentheses one step in, after an indexing as its
index says, not what it indexes.
An array of one element keeps it on the line wherever the line holds it, only several elements are held to the array width;
the one element of `vec![...]` too wide for the line stands on a line of its own unless it is a call that overflows; the value
and the count of a `vec![value; count]` broken over lines keep the width left where the repeat opened, and the repeat goes on
the next line where its count does not fit there or where that saves more than one line; a cast of an operand of several
lines measures its last line from the cast's column and goes on a line of its own where ` as T` does not fit.; every operand of
an operator and the root of a chain keep what follows the whole in their width, the `;` of a `let` or the `,` of an argument
(`flatten`, `format_root`); the one call of a `vec![...]` too wide for a call's arguments opens as a nested call does;
short elements fill a line by the columns their characters take, two of a wide one and none of a combining mark
(`unicode_str_width`); so do the arguments of a function's or a method's call too wide for its line where every one is simple
(a literal, a path of one segment, or a borrow, a prefix operator, a cast, a field, a `?` or an index of such) and none is wider
than a short element (`is_every_expr_simple`, #4092); a `vec![...]` of several elements, an `if` or a `match` that is the one
argument of a call that must take several lines opens on the call's line, its elements or blocks below (#4092); a value whose first line would pass the width after the head of a `let` goes on the next line
where that line holds it (`choose_rhs`); a `vec![value; count]` as the argument of a call too wide for one goes over
several lines, its count within a call's width less an indentation; a method chain that ends in `?` has two columns less
than its length; a full range, `x(..)[..]`, stays on its target's line where its brackets fit, one or two columns past
the width, as rustfmt writes `..` without measuring it (`rewrite_index`), and a chain with a line past the width fails as
rustfmt's `wrap_str` fails it, so the value of a `let` that holds one goes below its `=` (#4191, asymmetric/hawk.js).
`RustSyntaxReader` reads every generated file back into the tree for the parse-back sweep;
`RustSyntaxRewriter` walks and rewrites it; `RustLiveness` finds the values a function stores and
never reads.

```mermaid
flowchart LR
  IR["Legalized IR<br/>(library helpers bound in)"] --> Build["RustEmitter<br/>tree of the crate"]
  Build --> Passes["O0500 inlining<br/>O0501 removal"]
  Passes --> Lints["allowed lints<br/>of the shapes found"]
  Lints --> Print["RustPrinter<br/>rustfmt layout"]
  Print --> Crate["Cargo.toml, src/lib.rs,<br/>src/&lt;module&gt;.rs"]
  Crate --> Runner["RustRunner<br/>cargo build, test, fmt, clippy, driver"]
```

## Profiles

`--profile` names the edition, `--rust-version` raises the minimum supported Rust version (MSRV)
above the release that stabilized it, and `--trap-policy panic|result` says what a trap is
([the trap policy](#the-trap-policy-result)):

| Profile | Edition | MSRV by default |
| --- | --- | --- |
| `rust2018` | 2018 | 1.31 |
| `rust2021` | 2021 | 1.56 |
| `rust2024` (default) | 2024 | 1.85 |

`--allow-unsafe` sets the profile's `allowUnsafe` (off by default), which admits the one lowering that needs
unsafe code, a written overlay view ([Unsafe code](#unsafe-code)); the header's profile line says so.

The edition decides the keywords (`async`, `await`, `dyn`, `try` from 2018, `gen` from 2024), which a
name escapes as a raw identifier (`r#gen`). A method of the source named as a method every `Rc` of an object has
through a trait of the prelude or a derive - `clone`, `clone_from`, `clone_into`, `to_owned`, `as_ref`, `borrow`,
`borrow_mut`, `into`, `try_into`, `type_id`, `eq`, `ne` - keeps its name and is called by its path, `Shake256::clone(&base)`:
`base.clone()` would find `Rc::clone` before the object's own method and share the object where the source copies it
(the SHAKE256 sponge of asymmetric/hawk.js, #3223). So is `drop`, where `h.drop()` would find `Rc`'s destructor and
rustc refuses it (E0040, #4175); a plain struct has none and keeps `h.drop()`, a free function `drop` its name. The MSRV decides the rows of `RustCapabilities`:

| Row | Since | Without it |
| --- | --- | --- |
| `SystemTime` since `UNIX_EPOCH` (the host's wall clock, `WallClock`, #2584) | 1.8 | (every profile has it) |
| `checked_abs`, `wrapping_abs` | 1.13 | the helper of the library |
| `to_bits`, `from_bits` | 1.20 | refused (`PLY1550`) |
| `TryFrom` (checked narrowing) | 1.34 | the spelling function `ply_i2i_trap_<from>_<to>`, a range test through `i128` |
| `AtomicU64` in a `static` (the state of the host's draw, `Random`, #2584) | 1.34 | `Math.random` is refused (`PLY1550`, 'Host') |
| `copysign` | 1.35 | the portable implementation |
| `reverse_bits` | 1.37 | the helper of the library |
| `matches` | 1.42 | the number of a dynamic value's kind, `v.tag() == 5` |
| `is_subnormal` | 1.53 | the portable implementation |
| `rust-version` key of `Cargo.toml` | 1.56 | left out |
| a `const` first value of a static of each thread (`const_thread_local`) | 1.59 | `thread_local!` without `const { }`, checked at each use |
| `Mutex::new` in a `static` (`const_mutex_new`) | 1.63 | a global that has no atomic form is refused (`PLY1550`) |
| labelled blocks (`label_break_value`) | 1.65 | a `continue` in a `do`-`while` and a `break` inside a switch section are refused (`PLY1550`) |
| `OnceLock` (the start of the host's monotonic clock, `MonotonicClock`, #2584) | 1.70 | `performance.now` is refused (`PLY1550`, 'Host') |
| `round_ties_even` | 1.77 | the helper `RoundEven` of the library |
| `LazyLock` | 1.80 | a global whose first value Rust cannot make in a constant (a string that is not empty) is refused |

The host operations of JavaScript's `Math.random`, `performance.now` and `Date.now` (#2584) are helpers of the
standard library alone, no crate: `ply_random()` is SplitMix64 (the constants of Vigna's public-domain
`splitmix64.c`) over `static PLY_RANDOM_STATE: AtomicU64`, seeded on the first draw from the random keys of
`RandomState` and advanced with a compare-and-swap, so threads never draw the same state; its top 53 bits
divided by 2^53 are the `f64` in [0, 1). `ply_monotonic_clock()` is the nanoseconds since the `Instant`
`static PLY_MONOTONIC_START: OnceLock<Instant>` takes on the first reading, `ply_wall_clock()` the
nanoseconds of `SystemTime::now()` since `UNIX_EPOCH`, negative before it.

## Lowering

| IR | Rust |
| --- | --- |
| `Add`, `Subtract`, `Multiply` of integers | `a.wrapping_add(b)`, `wrapping_sub`, `wrapping_mul` - never a bare `+`, whose meaning depends on `overflow-checks` |
| `AddChecked`, `SubtractChecked`, `MultiplyChecked`; `NegateChecked` | `a.checked_add(b).expect("IntegerOverflow")`; `a.checked_neg().expect("IntegerOverflow")` |
| `AddOverflows`, `SubOverflows`, `MulOverflows` | `a.checked_add(b).is_none()`, `checked_sub`, `checked_mul` at every width |
| `Divide`, `Remainder` of integers | `ply_div_<t>(a, b)`, `ply_rem_<t>(a, b)`: `panic!("DivideByZero")` on 0, then `checked_div`/`checked_rem` with `IntegerOverflow`; `a / 7` where the divisor is a constant other than 0 and -1 |
| `ShiftLeft`, `ShiftRight`, `ShiftRightLogical` | `a.wrapping_shl(n as u32)`, `wrapping_shr`, which mask the count as the IR does; a logical shift of a signed value `(a as u32).wrapping_shr(n as u32) as i32` |
| `Negate`, `BitNot`, `LogicalNot` | `a.wrapping_neg()` (`-a` for floating point), `!a`, `!c` - a negated comparison of integers turned around (`a >= b`) |
| arithmetic and comparisons of floating point | the operators; a compound assignment where clippy's `assign_op_pattern` asks, also where the variable or the element is the right operand of `+` or `*` and the other operand has no effect (`lo[0] = a + b + lo[0]` as `lo[0] += a + b`, #4092) |
| `And` with every bit of the operand's width set | the other operand, as clippy's `identity_op` asks (`OpCodes.ToQWord`'s `x & 0xFFFFFFFFFFFFFFFFn` on a `u64`, #4092); a mask short of the width stays |
| conversions between integers | `i64::from(a)` where every value fits (a literal in it, also in the arms of an `if`, carries its type: `u64::from(if c { 1u32 } else { 0u32 })`), `a as u8` wrapping, `u8::try_from(a).expect("IntegerOverflow")` trapping |
| conversions to and from floating point | `a as f64`, `f64::from(a)` for `f32` to `f64`, `a as i32` saturating (Rust's `as`), `ply_f2i_trap_<t>(a)` trapping; ECMA-262's wrapping `ToInt32`/`ToUint32` (4294967301.0 to 5) the spelling function `ply_rs_f2i_wrap_i32(a)`, `(x.trunc() % 4294967296.0) as i64 as i32`, the IR library's `ToInt32` in Rust's casts (#461) |
| intrinsics with a method | `rotate_left`, `count_ones`, `leading_zeros`, `trailing_zeros`, `leading_ones` and `trailing_ones` (Rust 1.46), `swap_bytes`, `reverse_bits` (also `swap_bytes().reverse_bits()` for `ReverseBitsInBytes`), `is_power_of_two`, `min`, `max`, `saturating_*`, `checked_abs`, `wrapping_abs`, `sqrt`, `floor`, `ceil`, `trunc`, `round`, `round_ties_even`, `abs`, `mul_add`, `copysign`, `is_nan`, `is_infinite`, `is_finite`, `is_sign_negative`, `is_normal`, `is_subnormal`, `to_bits`, `from_bits` |
| every other intrinsic | the helper of the IR library (`IntegerLibrary`, `MinimumDouble`, `SignOf`, `RoundHalfUp`, `Clamp`, …) or the portable floating-point implementation, copied into the module |
| `if`, `while`, `do`-`while`, `for` | `if`/`else if`, `while c` (`loop` for `while true`), `loop { …; if !c { break; } }`, a `while` whose step precedes every `continue`; a counted loop `for i in a..b` where its counter and bound allow |
| `switch` | `match` with or-patterns and ranges of three or more consecutive labels, `_` last; one section an `if`; a `break` inside a section leaves `'s<n>: { match … }` |
| `return` | the tail of the function, `return v;` elsewhere |
| a value assigned in every branch | `let x = if c { a } else { b };` (clippy's `needless_late_init`) |
| a throw of a library exception | `panic!("<IrTrap>")` |
| an exception of a class of the module | `Rc<PlyError>` - `pub struct PlyError { pub class: usize, pub message: Vec<u16>, pub inner: Option<Rc<PlyError>> }`, the class a number whose bases `PLY_ERROR_BASES` lists; made by `ply_error(class, message, inner)` from what its constructors hand down to `Exception`'s; `Message`, `InnerException` its fields; see [Exceptions](#exceptions) |
| `try`/`catch` | the body a labelled block that gives the exception - `let error: Rc<PlyError> = 't0: { … break 't0 e … };`, or `let outcome: Result<(), Rc<PlyError>>` where the body may complete - the clauses an `if` chain, `ply_is(error.class, 12) && filter`, the exception going on where none takes it |
| a function that lets an exception out | `Result<T, Rc<PlyError>>`: `return Err(e)`, `return Ok(v)`, its calls `f(x)?`, inside a `try` body `match f(x) { Ok(value) => value, Err(error) => break 't0 error }`; a public one panics with the class's name, `ply_unhandled(&e)` |
| `try`/`finally` around a body that always returns and throws nothing | `let value = 'f0: { … break 'f0 v; };`, the `finally`, then `value` |
| a read-only table | `static NAME: [u32; N] = […];`, read as `NAME[i as usize]`, borrowed as `&NAME` |
| an array parameter | `&[T]`, or `&mut [T]` where the function or a callee writes it (#460) |
| a whole copy of an array lent to a parameter the callee only reads, `instance.Feed(Array.from(block))` | the array itself, `feed(block)`, where it is a variable the function owns or borrows that no field, no shared list and no other argument of the call reaches and that is never null (clippy's `unnecessary_to_owned`, #4092); a copy the callee writes stays one |
| a copy only read where it is made: a part of a string or an array appended to another one, `o += s[i]`; an array copied to be joined; a list of elements handed to a call | the slice, `o.extend_from_slice(&s[ply_range(i, 1, s.len())])`; the array, `parts.join(&sep)`; the borrowed list, `add_key(&msg, &[a, b])` (clippy's `unnecessary_to_owned` and `needless_borrow`, #4814); a string appended to itself, and an array the separator may write, keep the copy |
| a choice by the comparison of two integer literals, `slice`'s default start `0 < 0 ? .. : ..` | the branch it takes, where both are one expression without a call of a function (clippy's `eq_op`, #4814) |
| an array the function makes | `Vec<T>`: `vec![0; n]` (`usize::try_from(n).expect("IntegerOverflow")` for a signed length), `vec![a, b]`, `Vec::new()`; a temporary one only read is an array `[a, b]` |
| an array result | `Vec<T>`, or the borrow of its parameters, `fn f<'a>(a: &'a [T], b: &'a [T]) -> &'a [T]`, exclusive where a caller writes through it |
| `a[i]`, `a[i] = v`, `a.Length` | `a[i as usize]` with Rust's own bounds panic as the trap, `a[i as usize] = v` (an index with an effect bound first, since Rust evaluates the value before the place), `a.len() as i32` |
| a counted loop over an array that only reads its elements | `for &x in data` (`&v` for a vector, `.iter()` for an exclusive borrow) |
| `Array.Copy`, `Fill`, `Clear` | `ply_copy`, `ply_copy_within` (one array), each range checked by `ply_range` first; `a.fill(v)` |
| a swap of two elements through a variable | `a.swap(i, j)` where the indices can neither panic nor change anything |
| `LoadLittle`/`LoadBig`, `StoreLittle`/`StoreBig` | `u32::from_le_bytes(d[ply_range(i, 4, d.len())].try_into().expect("4 bytes"))`; `let at = ply_range(…); d[at].copy_from_slice(&v.to_le_bytes());` |
| one array passed twice to a call that writes one of them, one variable or one field of one place, a field of a field too (`this.enc(this.state, this.state)`, `mix(this.inner.state, this.inner.state)`, #2630) | a copy of the callee with the two parameters merged, `<callee>_aliased<i><j>`, where the callee assigns neither and, for a field, reaches no field of that name otherwise; otherwise `PLY1566`. Two fields, a field and a variable, the field of two objects or of a call's result are no one array and keep both parameters |
| an argument that reads an element of an array its call may write (`addTo(x, i, x[j])`, `this.cut(this.value(this.deck[n]))`) | the argument evaluated into a `let` before the call, with every argument before it that is not pure, so the borrow of the read ends before the call writes the cell; only for scalar arguments |
| a block that declares a variable naming a field's array (`{ const c1 = this.ckey1; ... }`) | a Rust block, so the field's borrow ends with the block |
| a struct of numbers | `#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)] pub struct Name { pub field: T }`; with a floating-point field `impl PartialEq` of the IR's equality (a NaN equals a NaN) instead of the derived one (#462) |
| a struct with a `[StructLayout]` | `#[repr(C)]` for a sequential layout; explicit field offsets (overlapping ones an untagged union), a packing or a size of its own refused with `PLY1584`, naming the struct and the layout (#462) |
| a struct holding an array (#1393) | `#[derive(Clone, Debug)] pub struct Grid { pub cells: Vec<u8> }`, no `Copy`, no `Default`; moved where its variable is read for the last time, `let r = &mut g.cells;` for a variable naming the field's array; copied while the variable lives on, or given an array a variable still holds, refused (`a struct holding an array copied while its variable lives on`, `an array a struct field shares with a variable`) |
| `StructNew`, `StructDefault`, a field read or written | `Name { a, b: x }`, `Name::default()`, `p.x`, `p.x = v;` (`let mut` for the variable, a parameter rebound) |
| a string | its UTF-16 code units: `Vec<u16>` owned, `&[u16]` as a parameter; a literal `ply_utf16("text")`, a constant `static NAME: &str` |
| string operations | `len`, indexing, `==`, `starts_with`, `ends_with`, `repeat`, `cmp`, `[a, b].concat()`, `parts.join(sep)`, `push`/`extend_from_slice` for `s += …`; the helpers of `Helpers/Strings.cs` for searching, replacing, splitting, trimming and padding |
| an enum | a newtype over its underlying integer, `#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, PartialOrd, Ord, Hash)] pub struct Color(pub u8);` with a constant per member and `From` both ways - open as a C# enum is, so any value of the integer is one of it; the bitwise operators on `.0`; its text and parse through `ply_enum_text`/`ply_enum_parse` over the statics `COLOR_VALUES`/`COLOR_NAMES` |
| an enum the module only ever gives a member's value (#462) | `#[repr(u8)] #[derive(Clone, Copy, Debug, Default, PartialEq, Eq, PartialOrd, Ord, Hash)] pub enum Op { #[default] Add = 1, Sub = 5, Mul = 6 }` with `impl TryFrom<u8> for Op` (a `match` over the declared values, `Err(value)` for any other) and `impl From<Op> for u8`; a member `Op::Sub`, its integer `op as u8`, a switch a `match` over the variants without `_` where every variant has an arm. Closed are an enum without flags whose members are distinct and ascending, that no integer is converted to, no bitwise operator or parse makes, no public function takes or gives, no constant names but by a member, and - without a member of value zero, which is the `#[default]`, else the first - no new array, default struct or class field holds by default. No `transmute`, no `unsafe` |
| numbers as text | integers by `to_string`; floating-point numbers by the shortest digits of `{:e}` laid out as .NET or ECMA-262 does (`ply_layout`); `F<n>` by `{:.n}`; radix digits by `{:x}`, `{:o}`, `{:b}`; .NET's `Parse` by `ply_parse_integer`, `ply_parse_f64` |
| a field of a class nothing reads or writes | left out of the struct: it keeps its default for good, which no one can tell from no field, and Rust would warn about it as dead code (a field only written goes through its cell, which Rust counts as a use) |
| a class (#462) | `#[derive(Default)] pub struct Name { count: Cell<i32>, name: RefCell<Vec<u16>>, items: RefCell<Vec<T>>, next: RefCell<Option<Rc<Other>>> }` - a value in a `Cell`, anything else in a `RefCell` - and its objects `Rc<Name>`; see [Objects](#objects) |
| a single-owner class (#1393) | `#[derive(Default)] pub struct Xorshift32 { state: u32 }` - a value as itself, an array a `Vec<T>`, a field nothing reads left out - `pub fn new(seed: u32) -> Self { let mut this = Self::default(); this.init(seed); this }`, methods with `&self`, or `&mut self` where they write the object; parameters `&Name`/`&mut Name`, arguments `&x`/`&mut x`, a result the local moved out; see [Objects](#objects) |
| `new T(..)`, a constructor | `Name::new(..) -> Rc<Self>`: `Rc::new(Self::default())` (`Rc::new(Self)` without fields), then the constructor's body, `init`, on it; an array or an object the maker's callers never give null but the constructor may take as null (a derived class's `super(null)`, block/baseking.js, #2867) passed as `Some(..)`, a borrowed object cloned into it |
| a method, a property accessor | a method of the `impl`: `&self`, or `self: &Rc<Self>` where it passes the object on - a closure that captures the object owns `Rc::clone(self)`; called `o.next()` |
| a field of an object | `o.count.get()`, `o.count.set(v)`; `o.name.borrow().clone()`; `*o.next.borrow_mut() = v` after the value is bound; an array field `o.items.borrow()[i]`, `o.items.borrow_mut()[i] = v` (index and value bound first) |
| a variable that names a field's array, `var s = this._s;` | the field's cell borrowed for as long as the variable lives, `let mut s = self.s.borrow_mut();` where the function writes through it, `self.s.borrow()` where it only reads; indexed, measured and iterated through the guard, passed on as `&mut s[..]`; only where nothing in the function touches the field after it - no other read or write, no call that may reach the field (a fixed point over the calls), no other array given to the variable - since a second borrow would panic where .NET runs on. Where the function does touch the field otherwise but never gives it another array, itself or through what it calls (#2478) - a constructor's stores into the object it makes not counted, a call of a function value counted as storing what any closure, named function or bound method of the module stores, so a call that makes another object of the class or absorbs through a callback leaves the field alone (#2670) - the variable - or an operand the IR binds to the field - is the field, its cell borrowed where each use stands: `self.s.borrow_mut()[0] = 1;`. So is one of a plain struct's field that the function touches before the variable's last use, and each of two variables of one field in one statement, `this.n[c] = this.n[c + 4] = v` (#2516); the object's variable may be given another object before the variable is declared, never while it lives. The object may be one a chain of fields holds, `this.perm.words` of aead/gimli24.js, read where each use stands too, where no field on the chain is stored while the variable lives, by the function or by what it calls (#2900); one of such an object's arrays is read as the field even where nothing else touches it, and where a call may store a field on the chain - `decipher3.key = k3` of modes/ede.js, whose key setter replaces `_keyParts` - it is a copy, `let k1: Vec<u8> = self._key_parts.borrow()…k1.borrow().to_vec();`, where neither the variable nor the field's array is ever written, nor any field the variable's array is given to, itself or through a call; given back, or to another variable, a list or a closure, it is refused, and one that may be null is copied where it is an array (#3286) |
| the array of one of two objects, `(c ? a.k : b.k)[i]`, as a property sibling classes declare is read too (#3556) | an element, the length, a store and a step in the branches, `if c { a.k.borrow()[i] } else { b.k.borrow()[i] }`, as a borrow made in a branch ends with it (E0716); lent to a reader or given to a variable, a copy; refused where a callee writes it, or, of a choice by the class of the object, where an element of a field may be written while the variable lives |
| a variable that names an element of a list of arrays, `var row = rows[i];` - the JavaScript frontend binds one before every store into such an element (#2484) | the element itself where each use stands, `rows[ply_list_index(i, rows.len())]`, wherever it stays the one the variable names: the list and the position made of variables nothing assigns while it lives, constants, fields nothing stores, globals no call may write and elements of number arrays and lists nothing writes; also a row of a list a list holds, `roundKeys[round][0]` of block/unicorn-a.js, whose inner list - shared, and null where the outer list was made with holes - is borrowed for each use, where nothing changes a list of the outer list's type while the variable lives, nor changes a list of the inner list's type but by adding to its end, and no call there may write everything, by what it does itself (#2852); such a row is written only where its list alone holds it: every row put into a list of that type is new and named no more, and every row read from one is read where it stands, by a function that only reads it, or through a variable no write of a row meets; otherwise refused, 'a row of a list in a list, written while another place may hold it', as a copy would miss the write; the list named there only to read an element or its count and reached by no call - a local list given to functions and direct methods that only count it or read its rows, also through further calls, counts as read (#2563); a row of a field's list likewise, where the methods it is handed to only read rows of the list, `const fb = this.feedback(k)` of stream/tsc-4.js (#2625). A store into, or a step of, an element of such an array binds the list's slot first, `let at = ply_list_index(i, rows.len()); rows[at][j] = v;`, the list `let mut` where the function writes its arrays |
| an array a constructor or a method keeps in a field from its parameter, `this.data = data` (#2631) | a copy of the caller's, `*self.data.borrow_mut() = data.to_vec();`, only where every caller gives the array away - a new one, a call's result, a copy a view makes (`v.slice(0, n)` of a typed array, #3904), its variable at the last read, also where the same call reads it before in an argument that runs first (`new HawkKeyPair(EncodePrivate(.., pub), pub)`, #3170, also through a list made of it, or of a list copy of it, whose rows the function only reads, `Shake([pub], n)`; one that keeps the array or hands it back, `new K(id(pub), pub)`, stays refused) - or nobody writes it after: neither the caller's variable after the call, nor the field. A caller that declared the array in the block of `const o = new C(..., a)`, where the constructor stores the parameter as one of its own statements and nothing else stores the field, uses the array through the field after the construction, `o.field[i] = v` (#2838, compression/repair.js), when neither variable is assigned again or captured. A call that selects its method by its object counts only where a class the module makes objects of - of the receiver's class or derived from it, and of the ones the receiver's variable, a factory function or a factory method can give - runs the keeping method for that slot; a field no function that may run reads keeps nothing anybody sees (#2856, hash/chc.js). An element of a local list of arrays, `pk[0]`, counts as given away where the function writes no array of that list after the call - through an element, a variable given one, or a call that writes it - and names the list only to read its elements (#3807, asymmetric/sike.js). A part of an array, `key.slice(0, n)`, is a new one, and a view only copied out of writes nothing of the array it views (#3286, modes/ede.js, modes/eee.js). An array the caller gives to a second place as well, `p.k3 = a` after `new Parts(a, b, c)`, or names by a second variable, is a copy in each only where nobody writes it after (#3747). Otherwise refused, 'an array a field keeps that its caller writes after' or 'an array two places keep that is written after': .NET shares the one array, which a copy would part |
| a parameter a variable holds with a new array, written and given back, `excluded = PpmdModelH._exclude(table, excluded)` of compression/ppmd.js (#3165) | the vector moved in and out, `fn exclude(table: .., excluded: Option<Vec<bool>>) -> Option<Vec<bool>>`, where every call gives its result back to the variable of its own it passes, `excluded = exclude(&table, excluded);`, names it in no other argument and stands in no closure, and the parameter is never assigned; the variable is the only holder of its array - it is given null, new arrays and such calls alone, and neither the caller nor the function gives the array to another variable, a field, a collection or a closure - and a `try` that holds the call declares it too; otherwise `PLY1550`, 'the parameter .. and a new array in one variable' |
| an array two fields keep, `p.k2 = p.k1;` or `p.k1 = a; p.k2 = a;`, of one object or of two (#4716) | a copy in each, `p.k2 = p.k1.clone();`, where nobody writes the array while both hold it. Otherwise refused, 'an array two places keep that is written after': a write through either field or the variable, in what follows, in a function that is called or, where the object outlives the function, anywhere in the module. The sharing ends where one of the two is given another array, `this.prev = this.cur; this.cur = [..];` or an exchange. What a constructor, or a method only constructors call, writes into the object it makes counts for that object alone: a table it fills is complete before another object takes it (block/twofish.js) |
| variables that hand an array parameter and new arrays back and forth, a merge sort's `src` and `dst` (#2540), also between two parameters, `stableSortByRankPairs(sa, scratch, ...)` of compression/bzip2.js (#3163) | each the position of its array, `let mut src_at: i32 = 0;`: 0 the parameter, -1 the other parameter it is given, `n` the `n`th new array of a local list `p_slots`, which stands only where there is one; a read, a write, a step and the length go to the array the position names, `if dst_at == 0 { p[k] = v; } else { q[k] = v; }`, and `src !== sa` compares positions, with two parameters only where every call gives them two arrays (two variables of new arrays, a new array and a parameter) and the function writes through the variables; one array as both, a field, an element and a method keep the refusal of the identity |
| a variable whose array the function gives to a field, `this.Lr = Lr;`, and uses after (#2484, #4730) | the field from there to the variable's last use, `self.lr.borrow_mut()…[i] = v`, so that writes through the variable reach the array the field holds; where the field, the variable or its object is given another value before, the variable keeps a copy, and a write one of the two misses is refused, 'an array two places keep that is written after' (`if (c) p.k1 = a; a[1] = v;`). A plain struct's field stays a copy where neither side is written after |
| a list a spread binds where it is first read, `Pack(...Hex("9E3779B9"))` of block/tea.js (#2625) | the variable assigned once, then each element read through it, `{ t0 = hex(..); t0.borrow()[ply_list_index(0, t0.borrow().len())] }`, never a block whose value moves the list out of the variable |
| the bounds check of a read of a field's array, `(t = this.keyWords).length > i ? t[i] : NaN` of block/xtea.js (#2625) | the field read where each use stands, as the variable of an operand bound to it is (#2478), where the variable lives in that one statement and nothing there gives the field another array |
| the bounds check of a row read twice in one expression, `(rows[i >>> 1][i & 1] & 0xf) \| (rows[i >>> 1][(i + 1) & 1] & 0xf) << 4` of aead/photon-beetle.js (#3159) | the first row bound before the statement, the second where it is read, `({ t3 = rows[ply_list_index(..)].clone(); &t3 }).len()`, its variable lent for the length and the element |
| a call made for its change alone of a function that gives back the collection it is given on every path, `tail.reverse();` of compression/ans.js (#2625) | the variable given the result, `tail = reverse0(tail);`: the function takes the vector by value and hands it back, so the variable is read again after the call without a copy |
| a collection given to another variable and given another value before it is read again, the rotation `swap = src; src = dst; dst = swap;` of compression/tunstall.js (#2625) | moved, `let swap = src; src = dst; dst = swap;`: the paths decide the last read of a variable wherever its statement is known, a loop around them included |
| a list given to a variable while another still holds it, `let kmaterial = k; if (odd) kmaterial = kswapped;` of block/kalyna.js or `const source = inverse ? a : b;` of modes/ffx.js (#2669) | a copy, `let mut kmaterial: Vec<PlyBigInt> = k.clone();`, where the function changes neither list, hands neither to a callee that takes it, captures neither in a closure, and the elements are values, BigInts or strings; a copy taken once at the top of the body counts only what follows it, and rows of values copy as well where every place a row of either list reaches - a variable, a loop, another list, a function of the module - only reads it (`let mut prev: Vec<Vec<i32>> = base.clone();`, compression/zstd.js, #3166); otherwise `PLY1550` as before |
| a call that lends an array, a list, a map, a view or the guard of a cell to be written and reads it in an operand after that, `Array.Copy(a, r, r.Length)`, `Put(l, l.Count)` (#3599, #4272) | the operand bound first, `let length = r.len() as i32; ply_copy(&a, 0, &mut r, 0, length);` (`RustBorrowOrder`): rustc refuses the borrow while the exclusive one is held (E0502, E0499), and the guard of a cell would panic. Operands that may trap or have an effect keep their order; a view that may trap before an operand that may is taken once for its check, `let _ = ply_view_from_mut(&mut r, 1);`. A view and the array it is of, one of them written, is refused (#4844), and a copy within a field's array is `ply_copy_within` |
| a variable given a value that borrows what it holds, `node = node.left`, `temp = [SBOX[temp[1]], ..]` of a shared list (#2625) | the value bound first, `let next = ply_non_null(&node).left.borrow().clone(); node = next;`: the borrow of the field or of the vector would live to the end of the statement that assigns the variable (E0506) |
| a field's array handed back from an object the function makes and keeps to itself (#2625), `const found = new Found(); this.search(found); return found.best;` | taken out of the field, `found.best.borrow_mut().take()`, where nothing reads the field after; read again, a copy |
| a field's array a method gives back, `r() { return this.keep; }` (#4086, #4119) | a copy of the field's vector, `self.keep.borrow().clone()`, where no caller writes the result. A direct call on a variable whose result is written - `d.r()[1] = 9`, `d.r().fill(x)`, `const l = d.r(); l[1] = 9` - runs for its effects alone, and the field is read where the result was, `c_r_effects(&d); d.keep.borrow_mut()[at] = 9;`, so the write reaches it: a variant of the method that gives back nothing, so no copy of the vector is made to be dropped, or no call at all of a getter that only gives the field back; where the position or the value calls or steps something, a result lent to a function that writes it, or one a caller gives back in turn, the write would miss the field, and is refused |
| a reference that may be null | `Option<Rc<Name>>` where the nullness analysis cannot rule null out; a member through it `ply_non_null(&o)`, which panics with `NullReference` |
| `ReferenceEquals`, `==` of a record, `is null` | `Rc::ptr_eq(&a, &b)` (the addresses `a.as_ref().map(Rc::as_ptr)` where one may be null); `a == b` of the derived `PartialEq`; `o.is_none()`, `false` of a reference that never is null |
| an interface, a class something derives from | a trait, its values `Rc<dyn Trait>`; see [Objects](#objects) |
| a virtual or interface call | `Trait::method(&*o, ..)` of the trait of the method's slot |
| `is T`, `as T`, `(T)` | `o.is_t()`, `Rc::clone(&o).into_t()`, `….into_t().expect("InvalidCast")` of the trait `PlyObject`; `ply_cast` keeps a null; a class a function gives out as one of its traits, with public members of its own, has its conversion too, so that whoever holds the trait object reaches them (#2487) |
| a generic method (#1394) | one Rust generic function, `pub fn max<T: Ord + Copy>(a: T, b: T) -> T`, where its template does nothing with a value of a parameter but hold, pass, store and load it in an array of it (`Copy`), make its default (`T::default()`, `Default`), compare it with `Equals` (`a == b`, `Eq`) and test the sign of `CompareTo` (`a >= b`, `Ord`); bounds inline for one parameter with at most two, else a `where` clause; a call names the type arguments where Rust cannot infer them, `def::<i32>()`. See [Generic methods](#generic-methods) |
| a generic class (#1421) | one Rust generic struct, `pub struct Ring<T> { items: Vec<T>, count: i32 }` with `impl<T: Default + Copy> Ring<T>`, where its objects are single-owner and its members do with a value of a parameter only what a generic method may; callers name the instantiation, `Ring<i64>`, `Ring::<i64>::new(3)`. See [Generic classes](#generic-classes) |
| an instantiation the generic function or struct does not take, any other generic class | one function or struct per instantiation the module uses (`max_f64`, `BoxF64`, `RingI64`); `IEquatable`/`IComparable` at the instantiated type, a floating-point one by `ply_same_value_f64`, `ply_compare_f64` |
| a private global array of numbers or truth values nothing writes or keeps (#4935, #3038) | a plain static, `static STEPS: [i32; 3] = [7, 16, 23];`, read `STEPS[i as usize]` and lent `&STEPS`, a choice of two `if first { &A } else { &B }` (#3117), its length the constant; where its elements are listed or computed ahead and every use in the module reads it: an element, the length, the source of a copy, a view that cannot write or is only copied, an argument of a function that only reads its parameter. A variable that only names it is the table. It needs no `Mutex`, so no profile refuses it, and does not run the module's start. A table that is stepped, stored into, kept by a field or a list, given to a variable with other values or exported keeps the form of the globals below |
| a choice that stands as a statement, `_ = i > 2 ? Next(8) : 0` (#2964) | `if i > 2 { next(8); }`, a branch that neither acts nor traps left out |
| a global (static field) | `static NAME: AtomicI32 = AtomicI32::new(0);` read and written with `Ordering::Relaxed`, `++` as `fetch_add` - process-wide as .NET's static fields are |
| a global that has no atomic form: an array, a string, a floating-point number, an enum | a static behind a `Mutex`: `static BUCKETS: Mutex<[u32; 4]> = Mutex::new([0; 4]);` (an array is the fixed array it always is), `static TEXT: Mutex<Vec<u16>> = Mutex::new(Vec::new());`, `static MODE: Mutex<Color> = Mutex::new(Color::GREEN);` (an enum as itself, `Color(0)` or its variant of value zero where it has no first value, which keeps a closed enum without such a member open), a first value made at run time in a `LazyLock` - a string, a table of BigInts the module computes from calls that read and write nothing and reads only by element and length (block/hpc.js's `Perma`, `LazyLock<Mutex<Vec<PlyBigInt>>>`, elements cloned out, #3162), or an array a function makes that the module cannot compute ahead (`CM_SQUASH_TABLE = buildSquashTable()` with `Math.exp`, `LazyLock<Mutex<Vec<i16>>>`, #2622) where the call is handed constants and tables nothing writes and writes only arrays its functions make or are handed new, so that its first use gives what the module's start gives; accessed through `ply_with(&BUCKETS, \|buckets\| buckets[i])`, which holds the lock for that one access and takes a poisoned one over, every operand that may take a lock (a call, another such global) evaluated into a binding first; the length of an array is its constant. Not `thread_local!`, which would give each thread a global of its own; a table nothing writes assigned whole, a copy, `ply_with(&TABLE, \|table\| table.to_vec())`; a table handed on counts as written by any store, step, fill or writable view into an array of its type, a row of a list among them (#2609), but not by a writable view only copied into a new array, the slice a function takes, nor where a variable it is assigned to is only read, nor where the module's start fills the table it makes, by stores, in a loop or not, or a whole fill, or a part of another table copied in (`KD = [E[64], E[65]]`, `PAD.fill(0)`, `LOW = STREAM.slice(0, 3)`), reading nothing of it but its elements and its length, before anything runs that may take the table as a whole (#2668, #2713, #2811). A function only the start calls, itself or through another such function, is a part of the start, `BuildFieldTables();` of asymmetric/rainbow.js (#4830); a public one only where it takes nothing, nothing else stores into the tables it fills, and it reads a table only behind its last store into it, so that running it again changes nothing. A table a function returns, `return WHIP_5;` of asymmetric/mayo.js, is only read where every call of the function only reads the result (#4830); a global filled whole, `BUF.fill(0)`, is filled under its lock, a value that may take a lock evaluated before; a copy into a global, the slice a module's start copies into its global, runs under the global's lock with its source and positions bound first, a source that is a table under a lock of its own copied out of it first, `ply_with(&HEAD, \|head\| ply_copy(source, from, head, to, length))` |
| a variable that only names a module-level array, `const b = kB, c = kC;` of asymmetric/cross.js's `KeccakF` (#3182) | the global wherever the variable stands, read and written under its lock, where the function writes the global through it, another such variable or the global itself, the variable is declared with it, never given another value nor captured, and nothing in the module gives the global another array |
| a global of an object, a collection or a function value (#1422) | a static of each thread, `thread_local! { static ALGORITHMS: RefCell<Rc<RefCell<Vec<Rc<dyn Algorithm>>>>> = RefCell::new(…); }` (an object `RefCell<Option<Rc<T>>>`, `const { RefCell::new(None) }` from Rust 1.59): an `Rc` is no `Send`, so no `static` of the process may hold one, and each thread has module state of its own where .NET has one for the process; read `ALGORITHMS.with(\|algorithms\| algorithms.borrow().clone())`, written `*name.borrow_mut() = v` after the value; a public reader per such global, `pub fn algorithms() -> Vec<Rc<dyn Algorithm>>`, a copy of a collection's elements or the value |
| the module's initializer (a JavaScript file's top level) | `fn ply_load()`, which runs it once per thread through `PLY_LOADED`, called first by every function that reads or writes module state and by the readers - as .NET runs a static constructor before the state is first used; the flag is set before the initializer runs, so module state it touches itself does not run it again. An initializer that lets an exception out is refused |
| a collection a field, a global, another collection or array, an optional or a function signature names (a shared collection, #1422) | `Rc<RefCell<Vec<T>>>` - every holder reads and changes the one collection, as .NET's references do; `Rc::new(RefCell::new(vec![a, b]))`, a variable cloned as its `Rc` where a place takes it, a parameter by value; `c.borrow().len()`, `c.borrow()[ply_list_index(i, c.borrow().len())].clone()`, `c.borrow_mut().push(v)` with every operand that may read a collection bound before the exclusive borrow, the position of a removal or an insertion among them, `let at = ply_list_index(i, c.borrow().len()); c.borrow_mut().remove(at);` (#2503); a collection a call or an operation gives, read, stored into, inserted into or removed from at a position, bound once first, `let list = d.r();`, so the bounds check does not run the call again (#4083); a loop over it holds `c.borrow()`, so a change through another holder panics where .NET traps. A collection only variables hold stays the vector one variable owns |
| a list of objects, of arrays, of shared collections | `Vec<Rc<T>>` (`Vec<Option<Rc<T>>>` where the module puts a value that may be null into a list of the type), `Vec<Vec<T>>` (`Vec<Vec<Vec<u16>>>` of string rows, the key grid of classical/playfair.js, #2812), `Vec<Rc<RefCell<…>>>`; an element cloned out, an array element read in place, `perm.borrow()[ply_list_index(i, len)][d]`; a row of a shared list a call gives, tested for null or lent, through `ply_list_row(&d.r().borrow(), i)`, which evaluates the list once (#4120); a row of a local list lent to a function that writes it with its position bound first, `{ let at = ply_list_index(j, t.len()); &mut t[at] }` (#2520); a new list filled right after its declaration made of its elements, `vec![a, b]` (clippy's `vec_init_then_push`), an object of a trait converted, `Thing::new(1) as Rc<dyn Base>` |
| a helper's `collect()` inlined (O0500) where its result is indexed or a method's receiver, `DIGITS.substring(i, i + 2)` of block/frog.js (#2625) | the collected type named, `.collect::<Vec<u16>>()[..]`, as `&collect()` already is |
| a new array a closure declares and writes, the copy of `new Uint8Array(list)` handed on (#2625) | `let mut t: Vec<u8> = vec![0; n];` inside the closure, whose statements the array analysis of the function does not see |
| a field's array (#2549) | a variable given it and read while the field is replaced takes it out, `let old = std::mem::take(&mut self.keys);` - also where a direct call of a method replaces it first, a setter whose first touch of the field, itself or through what it calls, is a store of a value that does not touch it (#4081, asymmetric/dilithium.js Verify); a guard of it dropped after its last use, before the field is written (`drop(source);`); a variable given another field's array or a part of a value that is written and read no more holds a copy (`x = out.a.clone();`); a field stepped as a value, `this.buffer[this.pos++]`, stepped where it stands (`let v1 = self.pos; self.pos = v1 + 1.0;`), so it touches no other field (#2563); an element of a shared object's array field stepped as a statement, `++this.counts[s]`, read in a statement of its own before the cell is borrowed to write it (`let old = self.counts.borrow()[s as usize]; self.counts.borrow_mut()[s as usize] = old.wrapping_add(1);`) (#3325); a field's array saved and the field given a value made of it reads the variable there, `self.a = (&saved_a[..]).to_vec();`, so the variable takes the array out (#2563); a call of a function value while a variable names the field's array reaches what the module's function values may - its lambdas' bodies, the functions and methods it makes values, every method of a slot it binds - so the variable keeps the field where none of them touches it, as the absorbers of aead/gimli24.js (12 of 12) and block/xtea.js (2 of 2) (#3013) |
| an array that may be null handed back or lent (#2551) | a parameter handed back returns the `Option` of its borrow with the parameter's lifetime; the `Option` a call makes lent with `as_deref()`; a row of a list lent to a callee that writes it, `ply_list_row_mut(&mut rows.borrow_mut(), i)`, its position read once the list is borrowed; an element of a row of a shared list of shared lists written in place |
| a row a method picks of a field's list (#2563) | an accessor whose body is numeric declarations and `return this.rows[index]` inlined where its result is declared, so the row is lent from the list that holds it; a row of a shared list lent where the call stands alone: a statement, a member call, or the assignment of a scalar of locals, constants and arithmetic |
| a row of a shared list written by a call that reads another row of it, `copyWord(T[i], T[i - 1])` of aead/tiaoxin.js (#3160) | the row read copied first, `let row = ..clone();`, then the written row lent by `ply_list_row_mut` as for any row (#2551), only where the two positions cannot meet - two other constants, or one variable with two offsets that holds only whole numbers - and the callee only reads the copied row, `Some(&row)` to a parameter that may be null; a fill of a row, `this.T6[4].fill(0)`, `ply_list_row_mut(&mut t6.borrow_mut(), 4).fill(0)`, where neither the position nor the value reads a list or calls anything and the list holds no null; otherwise `PLY1550` |
| an array added to a list and written afterwards through its variable, `rows.push(cells); cells[0] = 1;` (#2497) | the push moved after the variable's last use in its block, `cells[0] = 1; rows.push(cells);`, the vector moved rather than copied, where nothing between reads the list or leaves the block, the function has no exception handler, the list is no parameter and is named only by operations of collections or as the result; otherwise the list takes a copy, and a copy whose variable is written afterwards (before it names another array) is refused, `an array a collection holds written afterwards through its variable` |
| a string that may be null (#1422): a variable, parameter, result or field the module gives null or a value that may be, or tests for null | `Option<Vec<u16>>` (a field `RefCell<Option<Vec<u16>>>`, null until a constructor writes it), `x.is_none()`; used as a string `ply_non_null(&x)`, which panics with `NullReference`; `string.Equals` and `===` null-safe, `a.as_deref() == b.as_deref()`; a string that is never null given to it `Some(…)` |
| an array of strings whose elements may be null (#3317): the module stores null in an array of its type, makes one with null in it, or tests an element of one for it, `this.keys[i] = null` and `this.keys[slot] !== null` of compression/ppmd.js | `Vec<Option<Vec<u16>>>` for every array of strings of the module but a constant table; a string stored `Some(…)`, null `None`, an element tested in place `keys[i].is_some()`, compared `keys[i].as_deref() == Some(key)`, copied as its `Option`, used as a string `ply_non_null(&keys[i])`, which panics with `NullReference`; `new Array(n)`, the empty strings of a list, copied out `.map(Some)`; where an array of strings of the module is global, stands in a collection, an array, a view or a function value, comes of `split` or is taken as a whole by an operation such as `join`, every one keeps its strings as they are and a null stored traps with `NullReference` |
| an array field the module gives null or tests for null, an optional value field | `RefCell<Option<Vec<T>>>`, read through `ply_non_null(&o.f.borrow())`; `Cell<Option<i32>>` |
| a choice of a field's array and another one in a variable, `t.e != null ? t.e : []`, or a variable given the field's array after another one, `let ad = []; if (this._ad) ad = this._ad;` (#2517) | a copy of the field's, as a read of the whole field is - only where neither array is written, which .NET shares |
| new arrays returned on two paths, `if (n <= 0) { const empty = []; return empty; } … return out;` (#2517) | two vectors that leave the function one after the other, neither held by the other; `mut` only where the vector itself is written |
| a throw of a new library exception that is no trap, with nothing in the function to catch it, under `panic` | `panic!("Exception")`, named after its class as an unhandled exception of the module's classes is (`ply_unhandled`) and as the verification reads a panic back; an argument that may have an effect (a call) evaluated first, `let _message = …;`; `ply_thrown("Exception", e)` where a clause of the module reads what it unwinds to (#3222) |
| a throw of the call of a function whose body is only `return new E(..)` of a library exception, called nowhere but as such a throw and only with plain arguments (variables, constants, their text and concatenations) | the throw of `new E(..)` with the arguments in place of the parameters; the function is not written, an exported one neither, since no Rust signature gives an exception out - the crate's header names it as a caveat (#3798, asymmetric/diffie-hellman.js) |
| a view (`Span<T>`, `ReadOnlySpan<T>`) | a slice, `&[T]`, `&mut [T]` where the function writes it (also through a view made of it, or by handing it to a function of the module that writes the view it takes, directly or through further calls, #2861); `AsSpan(start, length)` `ply_view(a, start, length)`, which panics with `ArgumentOutOfRange` outside the source; a written view whose positions read its array, the clamp of `b.subarray(n, n + 4)` against `b.length`, binds them first, `{ let start = ...; let length = ...; ply_view_mut(&mut b, start, length) }` (#2845); a view of a field's array whose positions read the field, `this.buffer.fill(0, this.position)`, has them bound before the statement borrows the field's cell (`let position1 = ...;`, asymmetric/hawk.js, #3170), also where they call functions of the module that change nothing, the clamps of doubles among them, but not where a choice, `&&`, `||` or `??` may skip them; `Length` `s.len() as i32`; a view of a new array of a known length borrows an array, `&mut [0u8; 3]` |
| a memory (`Memory<T>`, `ReadOnlyMemory<T>`, a view JavaScript keeps in a field) that nothing writes, nor the array it is of once it is made (#4920): the field `root` and the optional locals of asymmetric/cross.js | an array of its own, which no reader can tell from the view: a field or variable `Vec<T>`, a parameter `&[T]`, an optional one `Option<Vec<T>>`; made by a copy of the part, `ply_view_from(&a, 1).to_vec()`, or the array itself where it is made right there or a function gives a new one. Only where the whole module shows it: the array is a constant table, one made there, one only a variable of the function holds and nothing writes afterwards (the next round of a loop included), or a parameter whose memory ends with the call; and every constructor stores the field before anything reads it, as a field nothing was stored into is an empty memory. One memory that is none of these keeps every memory of the module refused |
| a view behind a test that throws, `s = a == null ? throw new E() : view(a)` (#4920, `Unpack` of asymmetric/cross.js) | the test with the exception as a statement before, then the view: `if a.is_none() { panic!(…) } let s = …;`, whichever branch throws |
| a counted loop from 0 to the shorter of two arrays, `Min(a.Length, b.Length)` directly or in the variables Rust's `zip` lowers to, that uses the counter only to read and write the two arrays' elements (#460) | `for (&s, d) in src.iter().zip(dst.iter_mut()) { *d = …; }`: `iter()` for an array only read, `iter_mut()` for one written, `_` for one not touched; `zip` stops at the shorter side as the bound does, the bound's variables are left out; any other loop keeps its index, `data[i as usize]`, which clippy's `needless_range_loop` does not flag |
| a loop of passes from one constant to another that ends each pass by swapping two array variables, `const swap = from; from = to; to = swap;` - a parameter's array and a new one, the `Hadamard` of asymmetric/hqc.js (#3904) | two passes a round, the second with the variables exchanged and no swap, an odd last pass after the loop with its counter a constant, and what follows the loop reading each variable by the other's name; no variable is given another array, so the parameter is a `&mut [T]` its variable borrows and the new array a vector of its own. A count the function is given, a new array each pass, a pass that may leave early or a closure that names a swapped variable keeps the loop and with it the refusal 'the parameter … and a new array in one variable' |
| `x = y` of two array variables outside every loop, where `y` holds a vector the function made and nothing after names `y` | a move, `let mut b = a;` - one owner after the other, not two owners of one shared array |
| `x = y` of two array variables that are only read while both hold the array, `vPacked = vBar;` after `vBar` is filled in a round of asymmetric/cross.js's `Sign`, until the next round gives `vBar` a new one (#3183) | a shared borrow, `let b: &[u8] = &a;`, where the second is declared with the array, given no other, and neither is written, given another array or handed to anything that keeps it while the borrow lives; otherwise a copy, `vpacked = vbar.clone();`, which nothing tells apart, where no statement writes either while both may hold it - nor hands it to a callee that writes it - on any path, around loops and through `break` and `continue`, and where an array once kept by a list, a field, an element or a callee that keeps it is never written again through any variable that holds it nor through what keeps it (`kept[0][0] = 4`, `x.v[0] = 4`, a method or a callee that does), and no `break` or `continue` leaves a `try` while both hold it; cross.js copies because `vPacked` owns another array on the other path and is kept by `vBarAll`, which outlives `vBar`; a closure that captures one, a view of one, a pointer into one, or a value of them the walk cannot follow keeps `one array shared by the variables ...`; `mut` only where the variable itself is written |
| `ViewCopy` (`CopyTo`) | `ply_view_mut(target, 0, source.len() as i32).copy_from_slice(source)`, `ArgumentOutOfRange` for a shorter target before anything is copied, a source that is made bound first - and before it the borrow of a cell it reads through, `let guard = this.nonce.borrow(); let source = ply_non_null(&guard);` (aead/orange.js, #2866); between two parts of one variable both parts checked by `ply_view`, then `a.copy_within(s..s + n, d)`, as the IR's `memmove` |
| two views that split one variable at a position, `l = a[0..m]` and `r = a[m..]`, one of them written | `let (l, r) = a.split_at_mut(ply_view(a, 0, m).len());` |
| a pointer (#1331): `Pin` of an array or view variable, `StackAlloc`, `AddressOf`, a pointer parameter | its position in a region known statically, an `i64`: a pin indexes the variable (`let mut p: i64 = 0;`, a pin of one element checked by `ply_pointer`), a `stackalloc` or a pin of a new array an array of its own (`let mut s_memory = [0i64; 2];`, a vector for a length known at run time), the address of a local the local itself, a pointer parameter its slice and its position (`fn sum_of(p_region: &[i32], p: i64, n: i32)`, `&mut` where it or a callee writes through it) |
| `PointerAdd`, `PointerDifference`, the comparisons | `p.wrapping_add(i64::from(n))`, scaled from the pointer's elements to the region's (`.wrapping_mul(4)` for a `u32*` over bytes); `q.wrapping_sub(p)` (divided by the width); `q < p` of positions in one region; `== null` the emptiness of a whole pin (`data.is_empty()`), a constant of any other region |
| `PointerLoad`, `PointerStore` | `data[p as usize]`, or `data[ply_pointer(p, 1, data.len(), true).start]` where an empty region is the null pointer (`NullReference`); a wider number over bytes `u32::from_le_bytes(d[ply_pointer(p, 4, d.len(), true)].try_into().expect("4 bytes"))`, stored by `copy_from_slice(&value.to_le_bytes())` after the place is bound - the lowest byte first on every host, as the IR has it; an element of the same width `to_bits`, `from_bits`, `as`; through the address of a local the local, `d = f64::from_bits(…)` |
| `Reinterpret` (`MemoryMarshal.Cast`, `AsBytes`) only read | a copy taken where it is made, as the IR allows: `&ply_overlay_u8_u32(source)`, built from `chunks_exact` and `from_le_bytes`, or `to_le_bytes` per element; only of memory the function never writes |
| `Reinterpret` written | `PLY1567` unless `allowUnsafe`; then, as bytes only, `ply_rs_overlay_bytes_mut_<t>(&mut a)`, the one unsafe block ([Unsafe code](#unsafe-code)) |
| a function type `fn(A, B) -> R` | `Rc<dyn Fn(A, B) -> R>`; `Option<Rc<dyn Fn(A, B) -> R>>` for a signature the module writes `null` of, makes an array of or holds in a field (`None` until the constructor sets it); an array a function value takes or gives is a `Vec<T>` of its own, a copy where it is given, which no function value writes; a list the shared `Rc<RefCell<Vec<T>>>`; see [Function values](#function-values) |
| a lambda | `Rc::new(move \|a: A, b: B\| body)`, what it captures bound first in a block around it (a list only read by a closure that ends with the call it is made for, the comparator of a typed array's `sort()`, copied in, #3164) (`{ let f = Rc::clone(&f); move \|v: i32\| f(v) }`), `move` only where it captures |
| a local lambda over arrays that never escapes (#2550) | lifted to a function of the module before emission, what it captures passed as parameters, so an array it takes or writes is a borrow (`fn lambda_mix(state: &mut [u32], k: u32)`) and no `Rc<dyn Fn>` is made |
| an inner function declaration, which JavaScript hoists, and lambdas that call each other (#3823) | lifted the same way: a declaration declared with no value and given its closure once is a lambda its variable holds; a lambda another lifted lambda only calls is lifted too, the caller given what it captures and passing it on (`run_lambda1(v, &mut calls_box, &mut log, &mut n_box, scale)`); the arguments come first, then the captures, so an argument that changes a capture is seen; lambdas calling each other round, or lent as values, stay closures |
| a row a function only reads names once, `const sbox = octetTables[k];` (#3823) | the list given to that function counts as only read, so a row of it the caller writes is still written in place |
| a copy into a whole row of a shared list, `octets[k].set(rawSeed)` (#3823) | the source bound, then the position, and the list borrowed exclusive for the copy alone: `ply_view_mut(&mut rows.borrow_mut()[at], 0, source.len() as i32).copy_from_slice(source)`; a source that names the list or calls stays refused |
| a local function that captures nothing but such functions | a `fn` at the start of the function's body, called by its name, recursion included; `Rc::new(f)` where it is a value |
| a variable a closure captures and someone assigns after its declaration | `let c = Rc::new(Cell::new(0i32));`, read `c.get()`, written `c.set(v)`, the closure's own `Rc::clone(&c)` |
| a statement inside an expression that does not run first in its statement, `(i++, 0)` under `?:`, an assignment under `&&` (#2481) | the call of a closure made where it stands, `Rc::new({ let i = Rc::clone(&i); move \|\| { i.set(i.get() + 1.0); 0 } })()`, as C# and JavaScript write it; one that runs first is statements in front of its statement |
| `f(a, b)` of a function value | `f(a, b)`; `ply_non_null(&f)(a, b)` of a nullable one, the arguments bound first where they are more than variables and constants |
| a method group, a bound method | `Rc::new(square)`, `Rc::new(Name::twice)`; `{ let receiver = s.clone().expect("NullReference"); Rc::new(move \|v1: i32\| receiver.apply(v1)) }`, the object evaluated when the value is made |
| `f == null`, `f != null` | `f.is_none()`, `f.is_some()`; `false`, `true` of a type that never holds null |
| an optional value `T?` of a value type | `Option<T>`: `Some(v)`, `None`, `x.is_none()`/`x.is_some()`; the value a lifted operator has tested `x.unwrap_or_default()`, which cannot differ from it, an untested `.Value` `ply_value(&x)`, which panics with `MissingValue` (a function, which clippy's `unnecessary_unwrap` does not flag after a test) |
| `a ?? b` | `a.unwrap_or(b)` of a variable or a constant, `a.unwrap_or_else(\|\| f(c))` of a fallback that does something, evaluated only when needed; `or`, `or_else` where the result stays optional |
| an assignment inside an expression (`IrBind`: an operand evaluated once, `x ??= v`) | an assignment before the statement where everything evaluated before it has no effect, `let t0: Option<i32> = next(c);`, also when both branches of a choice begin with it; otherwise a block `{ q = Some(4); q.unwrap_or_default() }` in place |
| an array the module tests for null or gives null | `Option<&[T]>` as a parameter (read only), `Option<&mut [T]>` as one the function writes, lent to a function that only reads it `a.as_deref()`, `Option<Vec<T>>` as a local or a result; `None`, `Some(&v)`, `v.as_deref()`, `a.map(<[T]>::to_vec)` where a place takes it; used as an array `ply_non_null(&a).len()`, `*ply_non_null(&a)` |
| a list | `Vec<T>` of values and strings, `Vec<Option<T>>` of optional numbers read without a clone (the `decoded` list of ecc/lt-codes.js, #2812): `push`, `insert`, `remove`, `pop`, `clear`, `contains`, `len() as i32`; an index checked by `ply_list_index` (`ply_list_insert_index` for an insertion), which panics with `ArgumentOutOfRange` as .NET throws; `IndexOf` `iter().position(…).map_or(-1, …)`, a NaN found by `ply_same_value`; `ToArray` and `new List<T>(array)` copies, the copy of an array written out the list of its elements where a row may be null, `&[Some(digest.to_vec())]` (#4920); a list made of arrays another place keeps - a field's, a variable's read again - holds copies only where its rows are only read, else 'a list of arrays other places hold, whose rows are written' (#2614) - one given where its rows cannot be followed, an element of an array as the round keys of block/darkcrypt-dfc.js (#3161), only where every list of its type in the module gives its rows by index alone, never walked, popped or copied into an array, and each such row is only read; a local list of fields of `this` that one loop from zero to its length (`sBoxes.length` or the constant) writes the rows of, as block/blowfish.js and kdf/bcrypt.js fill their S-boxes, is one copy of the loop's body per field, each row the field where it is used (`self.s_box1[i as usize] = left`), where nothing after the list stores one of the fields and no call may - a call of a function value counts as one that may - and the body neither breaks, continues nor makes a lambda (#2891); a variable of a plain struct's field is the field where each use stands also where a call takes the struct as a whole while the variable lives, if no call replaces the field (#2891) |
| a map, a set (.NET's `Dictionary`, `HashSet`) | a vector of slots, `Vec<Result<(K, V), u32>>`, `Vec<Result<T, u32>>`: an entry `Ok`, a slot a removal freed `Err(n)`, the n-th freed, which the next new key takes - so that a loop meets the keys in the order of .NET's slots (`ply_slot_insert`, `ply_slot_stamp`); `ply_map_put`, `ply_map_add` (`DuplicateKey`), `ply_map_try_add`, `ply_map_get` (`KeyNotFound` where it is no `TryGetValue`), `ply_map_find`, `ply_map_remove`, `ply_set_add`, `ply_set_find`, `ply_set_remove`; a key of an integer, a truth value, an enum or a string compared by `==` - linear, which keeps the order exact; a value of a number, a string or an object of the module's classes, its `Rc` (`Vec<Result<(Vec<u16>, Rc<Pair>), u32>>`, the key cache of asymmetric/rabin.js, #3188), whose `TryGetValue` gives `ply_map_get(..)`, flattened where the map holds null (its values are `Option<Rc<Pair>>` then) |
| a map, a set in the order of insertion (JavaScript's `Map`, `Set`) | the same vector of slots, which never holds a freed one: `ply_map_delete` and `ply_set_delete` take the entry out with `Vec::remove`, so the others keep their order and a key added again comes last, as in JavaScript (#2788) |
| a loop over a list, a map or a set | `for entry in list.iter()`, `map.iter().flatten()` (which skips the freed slots), the element, key or value copied into the loop's variable; a row the body writes through its variable - an element stored, or the row given to a function that writes it - walks the list by index, `&mut rows[at]`, so the write reaches the list (modes/xts.js clearing its tweaks, #2785); a row given another array first stays a copy of its own; any other row the body writes is `let mut row = entry.clone();` where the list is a local nothing reads after the loop (#2863), else 'a row a loop over its list writes, which the list keeps': the write would miss the list |
| a list, a map or a set passed on | `&[T]` where the callee only reads it, `&mut Vec<T>` where it changes it (a fixed point over the calls); a new one - made, or given by a function or a method, an override of a trait's among them (#2491) - is moved where a variable or a result takes it and borrowed where a callee takes it; one a function or a method only ever called directly gives back - on every path, or on one while the others give values that do not name it, `if (data.length === 0) return data;` (#2536, #2613) - `Vec<T>` by value, which the caller moves in where it never names its list again |
| a loop whose first pass always returns | an `if` (clippy's `never_loop`) |
| an iterator function (`yield`) | `#[derive(Clone)] pub struct Up { state: u32, n: i32, i: i32 }`, `impl Iterator for Up { type Item = i32; fn next(&mut self) -> Option<i32> { … } }`, `fn up(n: i32) -> Up { Up { state: 0, n, i: 0 } }` - the struct in its first state is the sequence, a clone a new enumeration; see [Lazy sequences](#lazy-sequences) |
| `yield v`, `yield break`, the end of the body | `self.state = 2; return Some(v);`; `self.state = 3; return None;` - `Some(v)`, `None` as the value of an arm where no arm goes on (clippy's `never_loop`) |
| a loop over a sequence or `yield from` inside an iterator, where it suspends | a field `cursor0: Option<Up>`, `self.cursor0 = Some(up(self.n));`, then `let v = match self.cursor0.as_mut().and_then(Iterator::next) { Some(value) => value, None => { self.state = 4; continue; } };` |
| `try`/`finally` around a `yield` | the `finally` where the body leaves the `try`; `impl Drop` runs it at the states where it is pending, innermost first |
| a sequence parameter | `impl Iterator<Item = T> + Clone`; of an iterator a generic of its struct, `fn take<S: Iterator<Item = i32> + Clone>(source: S, count: i32) -> Take<S>` |
| an array or a string an iterator takes | borrowed for the struct's lifetime: `fn evens(a: &[i32]) -> Evens<'_>`, `fn pairs<'a>(a: &'a [i32], b: &'a [i32]) -> Pairs<'a>` |
| an iterator method of a class | the struct keeps the object, `counter: Rc<Counter>`; the method takes `self: &Rc<Self>` and makes it with `Rc::clone(self)` |
| a loop over a sequence, a sequence passed or held | `for v in up(3)`, `if let Some(v) = up(3).next()` where the first pass always leaves; `sum(s.clone())`, `let s = up(2);`; an array as a sequence `a.iter().copied()` |
| a loop without a condition left only by `break`s of it, right before the `return` of a scalar (#458) | the value of that return, each `break` carrying it: `loop { if p >= x { break p; } p = p.wrapping_shl(1); }` as the function's tail |
| a counted loop `i <= c` to a constant below the type's maximum; a loop over an inclusive range as the Rust frontend imports it - a flag that the range is done, the counter moved on modulo its width after the flag is set (#458) | `for i in 0..=100i32`, `for _ in 0..=255u8`, `for i in start..=end` - Rust's `RangeInclusive`, which ends at the type's maximum without overflowing; `i <= n` of a variable stays a `while`, since at the maximum the source's loop never ends |
| a reduction: a binding made right before an element loop whose only statement combines it with a value of the element by `wrapping_add`, `wrapping_mul`, `^`, `\|` or `&` (#459) | an iterator fold, `data.iter().map(\|&b\| u32::from(b)).fold(0u32, \|acc, x\| acc.wrapping_add(x))`, the map left out for the element itself - never `sum` or `product`, whose overflow follows the build mode; not where the value names the binding, can leave the function (`?`) or the start is computed |
| `c ? true : x`, `c ? false : x`, `c ? x : true`, `c ? x : false` of truth values | `c \|\| x`, `!c && x`, `!c \|\| x`, `c && x`, which evaluate the same way; `!(a && b)` as `!a \|\| !b` |
| the arbitrary-precision integer `bigint` (#1390) | `PlyBigInt`, a struct of the crate (see [Arbitrary-precision integers](#arbitrary-precision-integers)); a parameter or a result by value, a variable whose value a place takes `x.clone()`, a returned one moved; a field of a class `RefCell<PlyBigInt>`, zero until set, read as `self.f.borrow().clone()` where a place takes it and `&self.f.borrow()` where an operation borrows it; an array of them `Vec<PlyBigInt>` (#2496), new ones `ply_big(0)`, an element a place takes `w[i].clone()` and one an operation borrows `&w[i]` in place, in a variable, a field or a list of arrays (`Vec<Vec<PlyBigInt>>`); a list of them `Vec<PlyBigInt>`, an element cloned out; a global `LazyLock<Mutex<PlyBigInt>>` (#2502, Rust 1.80), its first value made on first use where it reads and writes nothing (`ply_big_shift(&ply_big(1), 63)`) or reads only globals nothing assigns whose own first values read nothing (`P_MINUS_2 = P - 2n` of asymmetric/x25519.js, #2625), else 'a global with a computed first value', read `ply_with(&G, \|g\| g.clone())`; a store of an operation on the place it replaces never a compound assignment, `t[1] = ply_big_and(&t[1], …)` |
| the dynamic type `variant` (#4757) | `#[derive(Clone, Debug, PartialEq)] pub enum PlyVariant { Empty, Null, F64(f64), String(Vec<u16>) }`, the kinds the module makes, reads or compares a tag with, `Empty` and `Null` always; a parameter that is only read `&PlyVariant`, one that is assigned or belongs to a function used as a value or a method by value; a variable whose value a place takes `v.clone()`, a returned one moved; new elements and a variable read before it is given a value `PlyVariant::Empty`. `IrVariantOf(F64, x)` is `PlyVariant::F64(x)`, a comparison of the tag `matches!(v, PlyVariant::F64(_))`, the tag elsewhere `v.tag()`, a payload `v.as_f64().expect("InvalidCast")`, `?` under the trap policy `result`, a string or a BigInt borrowed from the value. A kind nothing in the module makes is never there: its comparison is a constant, and the branch and the functions only it called go - JavaScript's `===` asks for arrays, maps, objects and functions in every module; a kind the backend writes stays where an export or a field takes a value of the type. Where the module makes one of a string that may be null, `String(Option<Vec<u16>>)`, except of a string tested there, `s == null ? Null : String(s)`. Refused by name: the tags `Object`, `Decimal`, `Sequence`, `Map` and `Function` where the module makes or reads one, a part of an array of them copied |
| a `bigint` constant | `ply_big(5)`, an `i128` literal, up to 2^127 - 1 either side; beyond, its digits `ply_big_parse("…")` |
| `Add`, `Subtract`, `Multiply`, `Divide`, `Remainder`, `And`, `Or`, `Xor` of `bigint` | `ply_big_add(&a, &b)`, `ply_big_sub`, `ply_big_mul`, `ply_big_div`, `ply_big_rem` (truncating, `panic!("DivideByZero")` on 0), `ply_big_and`, `ply_big_or`, `ply_big_xor` (on the infinite two's complement); an operand that is no variable borrowed in place, `&ply_big_add(&a, &b)` |
| `Negate`, `BitNot` of `bigint` | `ply_big_neg(&a)`, `ply_big_not(&a)` (`-a - 1`) |
| `ShiftLeft`, `ShiftRight` of `bigint` by an `i32` | `ply_big_shift(&a, i64::from(n))`, `ply_big_shift(&a, -i64::from(n))`, a constant count its literal: never masked, a right shift rounding down, a negative count shifting the other way |
| comparisons of `bigint` | `a < b`, `a == b`: the derived `PartialEq` and the `Ord` of the struct, on the variables in place |
| a conversion to `bigint` | `ply_big(i128::from(x))` of an integer, a constant its literal; `ply_big_of_f64(x)` of `f64` (`f64::from(x)` of `f32`), truncating, `IntegerOverflow` on a NaN or an infinity |
| a conversion of `bigint` to a fixed width, to `f64` | wrapping `ply_big_low(&a) as i32` (the low 64 bits of the two's complement), trapping `ply_big_fit(&a, -2147483648, 2147483647) as i32`; `ply_big_to_f64(&a)`, the nearest number, an infinity beyond the largest |

## Generic methods

The IR holds no type parameter: a generic method is one function per list of type arguments the
module uses, and, from the C# frontend, a template - the body with the parameters standing as types
of their own (`IrGenericTemplate`). The backend writes a template as one generic function where every
operation on a value of a parameter has a Rust bound of the meaning .NET gives it, and lets that
function take the place of every instantiation whose type arguments the bounds admit
(`Emit/GenericDefinitions.cs`):

| Operation on a value of `T` | Rust | Bound | Admitted type arguments |
| --- | --- | --- | --- |
| held, passed, returned, stored in or loaded from `T[]` | `a: T`, `&[T]`, `&mut [T]` | `Copy` | every scalar |
| `default(T)`, `new T()` | `T::default()` | `Default` | every scalar |
| `a.Equals(b)` | `a == b` | `Eq` | integers, `bool` |
| `a.CompareTo(b)` against `0` | `a >= b`; `0 < a.CompareTo(b)` as `a > b` | `Ord` | integers, `bool` |

`Ord` and `Eq` rather than `PartialOrd` and `PartialEq` keep a float out of the generic function, also
for a caller of the crate: .NET orders a NaN below every number and lets `Equals` find a NaN, which
`<` and `==` of `f64` do not. An instantiation stays a function of its own, written as before, where:

- a type argument is not admitted: a floating-point number under `Ord`/`Eq` (`max_f64` beside `max`),
  a class, a struct, a string;
- the template does anything else with a value of a parameter: uses the value of `CompareTo` itself
  (the difference of two narrow integers in .NET), compares it with another number than zero, calls
  another generic method with it, captures it in a lambda, holds a string or a collection - and also
  fixed-width arithmetic on `T`, which the C# frontend does not import (generic math);
- an array that may be null is passed to it (`Option<&[i32]>`).

The template is written through the ordinary emitter, instantiated with one integer type per
parameter that no value of the body has (`u64`, `i64`, … the first free ones), so that the analyses of
arrays, mutability and names run on it unchanged; the stand-in is spelled as the parameter, its
constant - a default - as `T::default()`. A template whose body uses all eight integer types stays per
instantiation. An instantiation is replaced only where it is the template instantiated with its own
arguments, as the C# backend checks before it writes a definition back. The Rust frontend records no
template of the generics it monomorphises, so a Rust source round-trips per instantiation.

## Generic classes

A generic class is one class per instantiation in the IR too, and each instantiation's origin carries
the template of the class (`IrGenericClassTemplate`): the class with its parameters standing as types
of their own and one template per function of its members, which the C# frontend lowers once more
from the source. The backend writes it as one generic struct (`Emit/GenericClasses.cs`):

```rust
#[derive(Default)]
pub struct Ring<T> {
    items: Vec<T>,
    count: i32,
}

impl<T: Default + Copy> Ring<T> {
    pub fn push(&mut self, value: T) { /* … */ }
}

fn longs() -> Ring<i64> {
    let mut ring: Ring<i64> = Ring::<i64>::new(3);
    // …
}
```

The bounds are those of [Generic methods](#generic-methods), and `Default` always, which the struct's
derived default and a new array of a parameter (`vec![T::default(); n]`) need; the struct itself
carries none. The class is declared from the template with the first free integer types as stand-ins
(`IrGenerics.Declare`) and written through the ordinary emitter, its functions spelled with the
parameters; a static member is called as `Ring::<i64>::size()` from outside and `Self::size()` within.
It is written only where

- every field is a scalar, a parameter or an array of either, and every parameter is the type of a
  field the struct keeps (a field only written is left out, and an unused parameter is E0392);
- every member takes and gives scalars and parameters besides its object - an array only as a
  field - and does with a value of a parameter what a generic method may, or calls another member;
- its objects are single-owner (plain structs) and the objects of an instantiation it takes the
  place of are too, with the same fields kept and the same members writing their object;
- no other type of the module is named as the struct would be.

An instantiation stays a struct of its own where a type argument does not have the bounds with the
meaning .NET gives them - a floating-point number under `Eq` or `Ord` (`BoxF64` beside `Box<T>`), a
class - or where its functions are not the template instantiated with its arguments. A class the C#
frontend cannot state with its parameters (a parameter concatenated to a string) has no template, and
a class of shared objects (`Rc` of cells) none the backend writes; both stay one struct per
instantiation (`CellI32`, `RingI64`).

## Modules

`RustEmitOptions.Modules` places functions, by IR name, in modules of the crate (#459), each given as
its path from the crate root: `util` is the file `src/util.rs`, `util::bits` the file
`src/util/bits.rs`, each declared by its parent (`src/lib.rs` for a module below the root; a parent
without functions of its own is a file of declarations), `pub mod` where it or a module below it has a
public item, else `mod`, sorted by name. A function named after its module's path, as the Rust
frontend names them (`util_bits_mix`), is called by the rest of its name there (`mix`), unless another
function of the crate has that name. Everything else - functions placed nowhere, helpers and spelling
functions, constants, globals, types, the tests - stays in the IR module's file, or in `src/lib.rs`
itself where the IR module is the crate root (`RustEmitOptions.CrateRoot`, and always for a module
named `lib` or `main`, whose file would be the root's or a program's); a function that names a type of
the crate stays there too, since a type's fields and methods are private to its module. Each file names
what it uses of another with one `use crate::<module>::<item>;` per item, sorted, and only what its code
uses; an item another file uses is `pub(crate)` at least. `RustEmitOptions.TestFunctions` makes
functions `#[test]` functions of the `#[cfg(test)] mod tests`, which has `use super::*;` where it uses
what its file declares or imports and `use` lines of its own for the rest. Emission is reproducible: the
same module and options give the same files. A module below the root named `lib` or `main` is refused
with `PLY1550`.

`polypiler translate <crate>/src/lib.rs --from rust --to rust` passes the source crate's layout through:
the Rust frontend reports the module of every free function outside the root (`ImportResult.Modules`)
and the crate's tests, and the crate is written back with one file per source module, its root in
`src/lib.rs`, its tests as `#[test]` functions, and the package named after the folder of
`src/lib.rs`. A Rust source of one file and every source of another language stay one module.

## Objects

A class instance has an identity: every variable that holds it reads and writes one object. Safe Rust
has two forms for that, and the backend picks by what the module does with the class:

- **One owner at a time** - an object created, passed on by move or borrowed, never stored twice,
  with no array field that may be null (#2517) - is a plain struct with an `impl` block (#1393): `pub struct Xorshift32 { state: u32 }`,
  `pub fn new(seed: u32) -> Self`, `pub fn next(&mut self) -> u32`.
- **Shared** - an object two variables may hold, a collection or module state holds, or that may be null - is an `Rc<Name>`, its fields
  each in a `Cell` (a value) or a `RefCell` (a string, an array, another object). A cell per field
  rather than one `RefCell<Name>` around the whole object: a `RefCell` borrow lives to the end of the
  statement that takes it, so a method that writes the object while an expression of its caller still
  holds a borrow would panic where .NET runs on; a `Cell` is never borrowed, and a `RefCell` field is
  borrowed for one access, the value of a store bound first. No `unsafe`.

The ownership analysis (`Emit/ObjectOwnership.cs`, on the module as `ObjectLowering` leaves it) finds
the single-owner classes. A class of the module is single-owner when it is no library or exception
class, not abstract, no record, in no hierarchy and implements no interface; every field it keeps is a
value or an array of values; no field, global or compound type (an array, a list, an optional, a
function) names it; every variable of it is declared with and only assigned a fresh object - `new` or
the result of a function of the module - and is read only as the object of a field read or write, as
an argument of a call of the module (once per call), or returned (a local, moved out); the nullness
analysis finds none of its variables or results null; and no iterator keeps one in its state. A
mutation analysis, a fixed point over the calls, marks the variables and parameters whose object a
function writes - a field stored, an array of a field written (directly, through a variable naming it,
or by a callee), or passed where the callee writes its parameter: those take `&mut`, the others `&`.
In the prototype's `classes` family Adler32 and Rc4 are plain, Counter (aliased and compared), Range (a
record) and `null` keep the shared form.

A struct of the IR that holds an array owns a `Vec` and is moved, never copied: where its variable is
read for the last time (`Emit/Moves.cs`: no path from the read reads the variable again before it is
given a new value; a loop it outlives, a `try` or a lambda counts as a later read) the value moves,
elsewhere it is refused, since the IR shares the array between the copies and a clone would not. A
second variable declared with an array or a list (`var r = v;`) borrows it, `let r = &mut v;`, where
nothing names the source from that declaration to the second variable's last read and the source is
read again afterwards; otherwise it is a move, or refused where both live.

A hierarchy is flattened into traits. Every interface and every class something derives from is a
trait; a value of it is an `Rc<dyn Trait>`. A class with objects of its own is a struct with every field
of its lineage (`AnimalObject` where `Animal` names the trait). A trait of a class has an accessor per
field the class declares (`field_x`) and a method per slot it opens, with the class's body as its
default; each struct implements every trait of its lineage and interfaces, overriding the slots whose
method for it is another. The methods themselves are functions of the module that take the object as a
reference, generic over the trait of their class (`fn shape_twice<T: Shape + ?Sized>(this: &T)`), so that
a base call (`base.M()`) calls the base's function. A test or a conversion to a type goes through the
trait `PlyObject` every trait extends: `is_t(&self)` and `into_t(self: Rc<Self>) -> Option<…>` per type
the module tests for or converts to, each struct answering for itself - no `Any`, no trait upcasting,
which Rust 1.85 has not. An `Rc` of a struct becomes the `Rc<dyn Trait>` of its base class or interface by
itself; an `Option` of one that may be null does not, and is mapped where it goes to a variable, a
parameter, a field or a result of the base's type: `b.clone().map(|o| o as Rc<dyn A>)`. A clone of a
never-null one is cast, `Rc::clone(&b) as Rc<dyn A>`, since Rust would infer the clone's own type as `dyn A`.

A method of a struct no class derives from that passes its object on - stores it, returns it, gives it
to a constructor (`new AdlerInstance(this)`) - takes the object's `Rc`, `this: &Rc<AdlerAlgorithm>`, and the
slot of its trait takes `self: Rc<Self>`, which a `dyn` trait dispatches on (#1422): `algorithm.create_instance(false)`
moves a clone of the `Rc` in. The nullness of the methods of one slot is one: where one returns null or takes
null as a parameter, every method of the slot does, as the trait has one signature. A struct's `Rc` given where
the trait object of a base is taken and nothing around it says the type - `Rc::clone(&x)`, an element of `vec!` -
is converted, `Rc::clone(&x) as Rc<dyn Algorithm>`; one that may be null `x.map(\|o\| o as Rc<dyn Algorithm>)`.
A method of a class something derives from that passes its object on, and that only the methods of the
types reach (#2475), takes the `Rc` of a type of its own, `this: &Rc<T>` with `T: Base + 'static`, and hands it on
as `Rc::<T>::clone(this)`, which the `Rc<dyn Base>` of the place takes. Its slot is required of the trait, whose
`Self` may be unsized, and every struct's implementation calls it with its own `Rc`, `base_make(&self)`. One that a
function calls directly takes the `Rc` too where every such call is a maker's or gives the caller's own object from a
function that takes such an `Rc` itself (#3167): `super.make()`, or the constructor of `permutation/simpira-v2.js`'s
algorithm that computes its test vectors through `CreateInstance(this)`, `alg_ctor(&this, size)` from the maker.
One called directly with another object is still refused: that object may be any of the trait's.

## Function values

A function value is shared: two variables, an array element and a closure may all hold one, so its
form is an `Rc<dyn Fn(..)>`, cloned where a place takes it (`Rc::clone(&f)`, `f.clone()` of an
`Option`), passed and returned by value. Its signature decides whether it may be `null`: the module
writes `null` of a function type or makes an array of it, whose elements start as `null`, and every
value of that type is then an `Option`, called through `ply_non_null`.

A closure captures variables, not values (`IrLambda`). The backend sorts the variables the closures of
a function capture:

- a variable assigned after its declaration - by the function, by a closure, by a step, a loop's
  counter - is one place: `Rc<Cell<T>>`, the function and every closure holding the same `Rc`. Only a
  value (a number, a truth value, an enum, a struct of numbers) or an optional value, which starts at
  `None` when it is declared without one (#2907), is shared so. Another type assigned and captured is
  copied when only closures called where they are made capture it and none of them assigns it - the
  closure the frontend makes of `s.charAt(i++)` runs before anything after it can assign `s` (#2901) -
  and is refused otherwise;
- every other variable has one value from its declaration on, which the closure copies: a value by
  `move`, a function value or an object by cloning its `Rc`, a string by a copy, an array nothing
  writes by a copy of its own - only where the closure is the argument of a call whose callee does
  nothing with it but call it, or is called where it is made (the branch of a conditional that needs
  statements, block/magma.js's key schedule, #2870), so that no one can write the array while the
  copy lives; one that may be null stays an `Option`. An array written before the closure is
  made is copied the same way, where nothing writes it while the closure lives - neither the closure,
  nor the statement that holds it (the array a sort orders), nor anything after it or in a loop around
  it - and the callee only calls the closure or passes it on to a callee that does (#4135, the
  comparator of asymmetric/ntru.js and asymmetric/classic-mceliece.js); a shared list is captured by
  its `Rc` there (the copy a typed array's sort makes, compression/lzwl.js). Any other captured array
  is refused. An array
  a closure called where it is made gives back is a new one where the closure makes every array it
  returns (a getter's `this._key ? new Uint8Array(this._key) : null`, aead/gift-cofb.js, #2872). A variable declared in a loop's body is a new one each pass, as `let`
  in Rust is;
- a local function that captures nothing but such functions is a `fn` item at the start of the body.

A closure is `'static`: it borrows nothing, so it may be stored and returned. The object of a method
(`self`), which a closure would borrow, is refused as a capture.

## Lazy sequences

An iterator function produces its values on demand, and so does its Rust form: a struct holding a
state number, the function's parameters and the variables it keeps from one `yield` to the next,
implementing `Iterator`. `next` resumes in the state the struct stopped in - a `loop` over
`match self.state` - and runs on to the next `yield`, which sets the state it resumes in and returns
`Some(v)`, or to the end, which returns `None`. The body is cut into states as the JavaScript
backend's ES5 state machine cuts it (`docs/reference/sequences.md`): a statement that suspends, ends
the sequence or jumps out of itself becomes jumps between states (`self.state = n; continue;`), every
other statement is written as it is inside the arm of its state. A state that only goes on to another
is merged into the one before it, a jump through an empty state goes to its target, and a state that
only ends the sequence is left out.

A variable named in more than one state is a field of the struct, starting at the zero of its type
(`0`, `false`, `Vec::new()`, `None`, `T::default()`); any other one is a `let` inside its arm. A
loop over a sequence that suspends keeps a cursor field, `Option<S>`, set when the loop starts and
dropped when it ends. A sequence is restartable: the struct in its first state is the sequence, so
every enumeration of a variable is a clone of it (`s.clone()`), and a single-pass sequence (a
JavaScript generator object) named once is moved.

A `finally` block around a `yield` runs where the body leaves the `try` - at its end, before a
`yield break` or a jump out of it - and, when the consumer drops the iterator while it is suspended
inside, from the struct's `impl Drop`, which runs the blocks pending at that state innermost first
and drops the cursors inside them before. A `break` out of a loop over the sequence drops the
iterator at the end of the loop, as .NET's `foreach` disposes it.

What stays refused is named with `PLY1558`: an iterator of a class with a hierarchy, one that takes a
collection, writes an array it takes or assigns a string it takes, a variable kept across a `yield`
that is an array, a collection or a sequence or has no first value (an object that is never null),
a closure capturing a variable kept across a `yield`, a `switch` or a loop over a collection that
suspends, a jump out of a `try` with a catch clause or out of a `finally` inside an iterator, a
recursive iterator (its struct would hold itself), a sequence an iterator keeps that borrows an
array of its own, an array or a string a sequence borrows that is written while a variable holds the
sequence or used in the loop over it, a sequence variable assigned again, a single-pass sequence
enumerated twice, and an iterator that lets an exception of the module out.

## Arbitrary-precision integers

The IR's `bigint` (`IrBigInts`: Python's `int` where no fixed width is proven) has no type in Rust's
standard library. The representation follows rung 1 of the code-integration ladder of
[AGENTS.md](../../AGENTS.md#sourcing-an-implementation), **convert**: `PlyBigInt`, a sign and the
magnitude's 32-bit digits, least significant first, in safe Rust, its algorithms converted from
[num-bigint](https://github.com/rust-num/num-bigint) 0.5.1 (MIT OR Apache-2.0, used under MIT;
`Helpers/THIRD-PARTY-NOTICE.num-bigint.txt`): the addition and subtraction with carry and borrow, the
schoolbook multiplication, Knuth's algorithm D for the division, the shifts, the two's complement of
the bitwise operators digit by digit, the decimal digits of a constant. `Helpers/BigInts.cs` holds each
function as Rust source, read into the syntax tree when a crate calls it, with the functions it calls -
a crate carries only those - and `src/lib.rs` names num-bigint, its authors and its licence in its header.
Whatever brings the type into a crate - a variable of it, or only a helper, as a number cut to 64 bits
through it (`BigInt.asUintN(64, BigInt(x))` of OpCodes.Unpack64BE) - brings the struct, its order and
`ply_big_compare`, the helper the order calls, with it (#2882).

num-bigint is not a dependency of the crate, nor vendored as a crate:

- the runner and CI build offline (`CARGO_NET_OFFLINE`, `cargo --offline`) with no registry cache, and a
  generated crate has no dependencies, so that it builds wherever its toolchain is;
- num-bigint 0.5 needs Rust 1.60 and its dependencies more; `rust2018` promises Rust 1.31 and `rust2021`
  1.56. The converted helpers name nothing of the standard library newer than 1.31 (`i128`, `to_bits`,
  `trim_start_matches`, `then_with`), which `RustBigIntTests` checks with clippy's `incompatible_msrv` at
  `msrv = "1.31.0"`, so no profile needs a capability row for them;
- the IR needs a fraction of the crate: no radix conversion but decimal digits, no Karatsuba or
  Burnikel-Ziegler, no `num-traits`. The conversion reads as Rust of the crate's own and passes
  `cargo fmt --check` and clippy with `-D warnings`.

Each operation is a function that borrows its operands and gives a new value, so a variable is never
moved by an operation; a value a place takes - an argument, a binding, an assignment - is the
variable's clone, a returned variable is moved. A comparison is the operator of the struct's order. The
traps are the IR's: a division or remainder by zero panics with `DivideByZero`, a trapping narrowing and
a NaN or an infinity made an integer with `IntegerOverflow`, in every build mode, since no helper uses
an operator whose meaning depends on `overflow-checks`.

## Exceptions

A trap - an overflow, a division by zero, an index outside an array - is a panic, as it is wherever
no handler stands; no exception object is made for it. An exception of a class of the module, thrown
with `throw`, is a value instead, which the functions between the throw and the handler hand back as a
`Result`, so a catch clause sees it in safe Rust. Under the default trap policy `panic` the two never
meet: a catch clause of a class a trap belongs to (`Exception`, `InvalidOperationException`, …) stands only around a body that cannot trap,
which the backend proves of every statement and call in it, and a throw of a class of the library
remains a trap - unless a catch clause of its class or a base stands around it in the same function,
where it is an exception like the module's own (`exceptions/order`).
A clause that catches every exception (`catch (e)` of JavaScript, `catch (Exception)` without a filter),
alone around a body that may trap, unwinds the panic instead (#2626):
`std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| ..))` runs the body, the handler runs on `Err` -
`.unwrap_or(v)` where it only returns a value, a `match` where the body returns on some paths, `if .. .is_err()`
where on none. A body that breaks or continues the loop around the `try` (#2625, compression/golomb-bitstream.js)
gives back how the closure ended, `return 1` for a `break`, `return 2` for a `continue`, `0` at its end, and the
loop does that after it: `match std::panic::catch_unwind(..) { Ok(1) => break, Ok(2) => continue, Ok(_) => {} Err(_) => handler }`;
a labelled jump out of nested loops is a flag and an unlabelled break by then. A body that names the clause's local,
both jumps out of the loop and returns, stands inside another `try`, makes or calls a closure, throws, yields or
gives a variable declared outside its first value stays `PLY1560`.
Such a clause that names its local, `catch (e) { throw new Error('failed: ' + e.message); }` of
compression/zstd.js, around a body that may trap and throw both (#3222), sees both as the exception: the body
runs in the closure as a body of a `try` does, giving `Ok(Some(v))` where it returns, `Ok(None)` at its end and
`Err(error)` where it throws, and a panic it raises becomes the exception of its trap's class with the trap's
message, `run.unwrap_or_else(|payload| Err(ply_unwound(payload)))`: `ply_unwound` reads the panic's text, finds the
trap of the IR it stands for in the table `PLY_TRAPS` (the class and message the interpreter gives,
`("IndexOutOfRange", 4, "index out of range")`), and makes an `Exception` with the text of any other.
A throw that panics in a module with such a clause, in a function or a closure the body calls, keeps its exception for
the clause: `ply_thrown("Exception", e)` puts it into `PLY_THROWN`, a static of each thread, and panics with the name
and the message, `Exception: bad block`; `ply_unwound` takes it back where the panic has that text. A variable the body
returns that the clause or a later statement uses is copied out of the closure, `return Ok(o.clone())`.

A `try` with a `finally` (#1414) is a labelled block every way out of which leaves the block first, so
that the `finally` runs, and is made after it: an exception, a `return`, a `break` or `continue` of a
loop around the `try`. A body left one way only gives what leaves as the block's value -
`let value = 'f0: { …; break 'f0 v; … };`, the `finally`, `return value` - and one left several ways,
or one that may also complete, sets a variable for each way before it leaves and the ways are made
after the `finally` in turn:

```rust
let mut returned = None;
'f0: {
    if k > 0 {
        returned = Some(s.wrapping_mul(2));
        break 'f0;
    }
    s = -1;
}
s = s.wrapping_add(100);
if let Some(value) = returned {
    return value;
}
```

`thrown = Some(e)` hands an exception on as the innermost handler or `try` around takes it, a `return`
passes every `finally` around it, a jump is numbered (`jumped = 1`) and made as the `break` or
`continue` it was. Catch clauses and a `finally` on one `try` are the catch clauses inside that block. A
`finally` that throws replaces the way out; what that way carried is still evaluated
(`let _ = ply_error(…)`). A jump out of a `try` with catch clauses only names its loop, since Rust
refuses an unlabelled `break` across the labelled block of the body (E0695).

.NET runs the filters of the handlers before the `finally` blocks between the throw and the handler
(two passes); a `Result` runs those blocks first. Where a clause has a filter and a `finally` stands in
the body of its `try`, the clause is therefore chosen where the exception is thrown, before any
`finally` runs, and the exception leaves with the number of the clause:
`let selected = if ply_is(thrown.class, 7) && log(&ply_utf16("W")) { 0 } else { 1 }; (thrown, selected)`,
the handler then a chain over `selected` (`exceptions/order` gives "W,F,C" as .NET). A filter stays
refused with `PLY1560` where it may trap (.NET takes an exception in a filter for `false`), where a
handler inside the body has a `finally` inside its own body (the exception would reach the filter only
after that `finally`), and around a call of a function that may run a `finally` while the exception
leaves it - the filter of a caller's handler across functions. An exception in a closure and a public
function that lets an exception out and is called inside the module are refused with `PLY1560` too,
which names why. Reading or writing module state behind a lock traps in no way here: its lock is
poisoned only by a panic while it was held, which no handler sees.

A trap is a panic whose message is the name of the IR trap - `IntegerOverflow`, `DivideByZero`,
`ArgumentOutOfRange`, … - in every build mode; the verification reads it back with `RustTraps`
([exceptions](../reference/exceptions.md#rust)).

### The trap policy `result`

`--trap-policy result` ([ADR 0008](../adr/0008-rust-trap-policy.md); `panic` is the default and writes
what the paragraphs above say) makes a trap an error value instead. Every function a trap, a throw or a
call can leave returns `Result<T, E>`, found as a fixed point: the crate is built again with the
functions that let an error out declared fallible until no new one does, so a function nothing can
leave keeps its plain type, exports included. Every trap is an explicit check: `checked_add(b).ok_or(Error::IntegerOverflow)?`,
`T::try_from(x).map_err(|_| Error::IntegerOverflow)?`, `*a.get(i).ok_or(Error::IndexOutOfRange)?` (and
`get_mut` for a store), `x.as_ref().ok_or(Error::NullReference)?`; the spelling functions of the
division and the checked conversions return a `Result` themselves (`if b == 0 { return Err(Error::DivideByZero); }`).
Inside a `try` body the check is a `match` whose empty arm leaves the body, `None => break 't0 ply_trap(4)`.

A module without exception classes and catch clauses gets `src/error.rs`, `pub use error::Error;` in
`src/lib.rs`: `#[repr(u16)] pub enum Error` with a variant per trap the crate produces, named after the
IR trap, with the stable codes `DivideByZero = 1`, `IntegerOverflow = 2`, `IndexOutOfRange = 3` and the
other traps from 4, `Display` printing the name, `std::error::Error` implemented. A module with
exceptions keeps `Rc<PlyError>`: a trap is the exception of its class with the default message
(`ply_trap(class)`), so a `catch (OverflowException)` or `catch (ArithmeticException)` sees it - which lifts
the `PLY1560` refusal of catching a trap - and a throw of a library exception is an exception too.
`Display` of an exception prints its trap's name, or its class's name. A generated test of a fallible
function asserts `assert_eq!(f(1, 0), Err(Error::DivideByZero));`.

The helpers of strings and collections that trap have a form of their own under `result` (#1415,
`Helpers/Strings.Results.cs`), which gives the trap as its value instead of panicking: a helper of one
trap returns an `Option` (`ply_list_index(i, n) -> Option<usize>`, `ply_list_insert_index`, `ply_map_add`,
`ply_cast`, `ply_index_of`, `ply_last_index_of`, `ply_position`, `ply_replace`, the views `ply_view` and
`ply_view_from` with their `_mut` forms, `ply_float_text`, `ply_parse_f64`, `ply_parse_f32`), checked at
the call as every other trap is, `l[ply_list_index(i, l.len()).ok_or(Error::ArgumentOutOfRange)?]`; a
helper of two is generic over the error and takes the error of each trap as an argument (`ply_enum_parse`:
`UnknownName` and `IntegerOverflow`; `ply_parse_integer`: `InvalidFormat` and `IntegerOverflow`), its
`Result` handed on as a fallible call's is, `ply_parse_integer(s, lo, hi, Error::InvalidFormat, Error::IntegerOverflow)?`. `ply_split` and
`ply_replace_first` search from the start, where no trap can happen, and keep their plain results.
`ply_value` and `ply_non_null` are never called under `result` (the value is checked in place). A
helper whose body hands an error on with `?` is never inlined (O0500), since the `?` would then leave
its caller. Under `panic` the helpers are the panicking ones above.

What would still panic is refused with `PLY1552`, naming it: a call of a helper that panics and has no
form for `result`, a trap inside a closure (a helper's included: `Rc<dyn Fn>` cannot hand an error on),
a step of an element of module state behind a lock, and a type of the module named `Error`. The exception regions of `PLY1560`
other than catching a trap - a filter that may trap or that a `finally` in a function called would
run after - stay refused under both policies.

## Unsafe code

A crate holds no `unsafe` and forbids it, with one exception (#460): a written overlay view - a view of the
bytes of another view, written through - must share its source's memory, which safe Rust cannot borrow at two
element types. Without `allowUnsafe` it is refused with `PLY1567`. With it, the overlay is the spelling function

```rust
#[allow(unsafe_code)]
#[cfg(target_endian = "little")]
fn ply_rs_overlay_bytes_mut_u32(p: &mut [u32]) -> &mut [u8] {
    // SAFETY: the bytes of `p` are u32 elements, which have no padding and no invalid bit pattern, and
    // u8 has alignment 1; the result borrows `p` exclusively for its lifetime and covers exactly its bytes.
    unsafe {
        core::slice::from_raw_parts_mut(p.as_mut_ptr().cast::<u8>(), core::mem::size_of_val(p))
    }
}
```

the root says `#![deny(unsafe_code)]` instead of `forbid`, and the header lists the use - the helper, the
function and the lowering row - as `RustEmitter.UnsafeLedger` does. Only bytes are written so: a view of wider
numbers over bytes would be misaligned. The native byte order is the IR's only on a little-endian target, so
the function exists only there and a big-endian build fails instead of computing something else. A crate with
unsafe code passes Miri (`cargo +<rust-miri> miri test`) in the Rust layer of CI. The audit: no crate written
without `allowUnsafe` holds the token `unsafe`, and every unsafe block has its `SAFETY:` comment.

## Refused

What the backend does not write yet is refused with `PLY1550`, naming the construct: pointers compared or
subtracted across two regions (their order is no value, and safe Rust has no address), arithmetic on the
address of a local or the address passed on, a pointer given pointers into two regions, a pin of a view that
is made or of an array that may be null, a wider pointer into memory that is not bytes, an overlay view of
memory the function writes, a written overlay of other numbers than bytes, a copy between a view variable
and its own array, a view made on the stack, a memory that is written or whose array is written after it is made
(`the type memory<u8>`, #3181), an optional value of a type that
is no value, an array that may be null and is written (`an array that may be null and is written`) or
is a borrowed result, a map or a set of
objects or with floating-point keys, a collection changed in a loop over it, a collection only variables hold
held by two of them or passed on where no variable holds it, an array a shared list holds written in place, a variable that names a field's array where the function touches the field otherwise and gives it
another array while it lives, or gives the array away whole, a function value that takes or gives more than values, other function values, arrays and shared lists,
one that writes the array it is given, two function values
compared with each other, an array a closure captures that is
written while the closure lives, or a variable other than a value that is assigned, collections (`Collection`), `using`, a global
array without a first value of a known length or used as a whole (passed on, iterated as a slice) unless it is a
table nothing writes, a global function value without a first value, a module initializer that lets an exception out, a record with a floating-point field,
a method that passes on the object of a hierarchy; an array safe Rust cannot own (written and shared by two variables while both live, or a parameter and a new
array in one written variable), a struct with a field that is neither a value nor an array of values, a struct holding an array copied while its
variable lives on or given an array a variable still holds. A struct layout without a safe form - explicit field offsets, a packing, a size of
its own - is `PLY1584`. One array passed to a call
twice where it is written and the callee swaps its parameters is `PLY1566`; a written overlay view without
`allowUnsafe` `PLY1567`. A lazy sequence outside the form of
[Lazy sequences](#lazy-sequences) is `PLY1558`, naming the construct. Two exported functions
whose Rust names are the same are `PLY1574`, except those whose names differ only in case, `fFunc` and `FFunc`, which keep the names of the source under `#[allow(non_snake_case)]` (#2563); a `bigint` anywhere but a parameter, a result, a variable, a field, a
global, an element of an array or a list or an operand - an element of a map or a set, a variable a closure captures - is
refused by that place's own rule (`a closure that captures a variable of the type bigint`); an exception region outside the form of
[Exceptions](#exceptions) `PLY1560`, naming why.

## Lints

`src/lib.rs` allows exactly the lints the module has a shape for, from a closed list:
`unused_assignments` (a value of the source stored and never read, found by `RustLiveness`),
`unused_comparisons`, `clippy::absurd_extreme_comparisons`, `clippy::approx_constant`,
`clippy::almost_swapped` (the source's `let a = b; b = a;`), `clippy::empty_loop`, `clippy::eq_op`, `clippy::erasing_op`, `clippy::identity_op`,
`clippy::manual_clamp` and `clippy::min_max` (a minimum and a maximum whose bounds may be out of
order, where `clamp` would panic), `clippy::manual_range_contains`, `clippy::neg_cmp_op_on_partial_ord`
and `clippy::nonminimal_bool` (a negated ordering of floating-point numbers), `clippy::too_many_arguments`,
`clippy::type_complexity` (a function value that takes or gives another one, a field, a global or a binding of a shared collection
of objects whose score passes clippy's 250 - types the source named in one word, `List<Algorithm>`),
`clippy::manual_find` (a search the source wrote as a loop that returns `Some(i)`, then `None`),
`clippy::unnecessary_literal_unwrap` (an optional value made of a value and then read, as the source has it),
`clippy::manual_swap` (two variables, or elements of two arrays, swapped through a third, as `std::mem::swap` lowers),
`clippy::reversed_empty_ranges` (a loop over a range of constants the source wrote empty, `5..=3u8`),
`clippy::should_implement_trait` (a public method named as a standard trait's, `next`, `add`: the name is the source's).
No group is ever allowed. Every other lint is avoided by the shape the backend writes: a binding the
finished function never reads (`unused_variables`, #2880) is decided on the tree after the target passes
(`RustUnusedBindings`), so that what the emitter left out, the message of a panic, counts as unread - a
parameter takes a leading `_`, which keeps its position, its type and every caller, and a local named
only in its `let` and in plain stores goes, a stored value that may do something kept as `let _ = v;`
(a literal, a variable, a field read or a clone of one goes with it), while anything else that names
it, a string or a pattern too, keeps it. Before that, `RustLintShapes` (#2897) rewrites what the lowerings leave in a shape clippy flags: a minimum or maximum of two integer literals is folded (`unnecessary_min_or_max`), an `else if` with the same block as the `if` joins the conditions with `||` (`if_same_then_else`), an `if` with an empty body and no `else` keeps only a call in its condition (`needless_if`), a statement `&x;` or `&mut x.fill(0);` loses the borrow (`unused_must_use`, `unnecessary_operation`), `(&a).to_vec()` and `(&a).len()` read the value itself (`needless_borrow`), `.to_vec().to_vec()` copies once (`unnecessary_to_owned`) and a copied slice handed to a function as `&a[r].to_vec()` is lent as `&a[r]`, a copied view `&ply_view(..).to_vec()` as the view (`unnecessary_to_owned`), unless another argument lends the same variable to be written, whose copy the call needs; the minimum of a type's largest value and anything, `i32::MAX.min(n)` of a slice's default end, is that thing, the maximum of an unsigned zero too (`unnecessary_min_or_max`), in parentheses where it binds looser than what is around it and kept where it is a literal or a choice, which take their type from the bound; a slice dereferenced for a view, `ply_view(*ply_non_null(&key), ..)`, is lent as the reference (`explicit_auto_deref`); `if x.is_none() { return None; }` is `f()?;` of a call that makes the option, `x.as_ref()?;` of a place or a cell's guard (`question_mark`); a field accessor of a hierarchy trait drops the field's leading underscores, `field_key` for `_key`, not `field__key` (`non_snake_case`), unless another field of the class trims to the same name; a variable given its own value, also through a constant condition, `value = value !== undefined ? value : 0` of a value never undefined, is no store, so a parameter is not rebound as `let mut` (`self_assignment`, an IR pass before emission, `SelfAssignments`); a method of a trait that takes `self: Rc<Self>` lends a function of a class without a trait `&self`, which Rust derefs, rather than `&*self` (`explicit_auto_deref`); a loop whose
first pass always leaves it is a block (labelled where a `break` leaves it early, `never_loop`), an empty
option handed on is `?` (`question_mark`), a struct literal in a condition is parenthesized.

## Verification

- `RustScalarEmitTests`, `RustControlEmitTests`, `RustPackageEmitTests`, `RustSyntaxTests`,
  `RustProfileTests`: the emitted text per row, the printer's layout rules, the parse-back sweep over
  every prototype fixture and every Rust fixture in both overflow modes.
- `RustPrinterLayoutTests`, `RustEmitEdgeTests`, `RustTargetPassTests`, `RustReaderAndAnalysisTests`:
  the printer, the emitter, the target passes, the reader and the liveness analysis on the forms the
  fixtures do not reach, rule by rule; the layout rules of #2897 at their boundaries, on and either side, as rustfmt
  1.99.0 writes them.
- `ZipAndViewEmitTests`, `PointerEmitTests`, `OverlayEmitTests`: parallel loops, moves, view copies, `split_at_mut`,
  pointers and overlay views, their forms, refusals and the unsafe audit over every prototype fixture.
- `UnusedBindingEmitTests`, `RustUnusedBindingTests`: parameters and locals nothing reads, the stores kept for what
  they do, and a crate clean under clippy with `-D warnings` and rustfmt.
- `LintShapeEmitTests`: every rewrite of `RustLintShapes` and its near miss, the folds of mismatched suffixes refused,
  a mutable borrow kept, a call kept from an empty `if`, the accessor name and its collision, a variable given itself
  through constant conditions and the stores kept beside it; `SharedStateEmitTests` the `Rc` lent as it is;
  `RustLintShapeTests` (acceptance) builds and runs the shapes a careless rewrite breaks: a copy the call writes the
  original of, a null test behind a cell, an operand in parentheses.
- `KeptMemoryEmitTests`, `RustKeptMemoryTests` (layer `rust`): memories nothing writes as arrays, every way one is written and refused,
  the constructors that leave one empty, views behind an exception.
- `MemoryEmitTests`, `TypeEmitTests`, `ObjectEmitTests`, `ClosureEmitTests`, `OptionalEmitTests`, `StateEmitTests`, `CollectionEmitTests`, `FieldAliasEmitTests`, `ExceptionEmitTests`, `IteratorEmitTests`: arrays, ownership and aliasing, structs, classes, traits, module state, function values, optional values and arrays that may be null, lazy sequences, their forms and refusals.
- `SharedStateEmitTests` (#1422): shared collections, module state of each thread and its readers, the initializer run
  once, strings, array fields and optional fields that may be null, methods that pass their object on, upcasts,
  the throw of a library exception, the refusals and the `const_thread_local` row by profile.
- `BigIntEmitTests`: the form of every operation and conversion of `bigint`, the boundaries of a
  constant's `i128` literal, the helpers a crate carries and their origin, the refusals.
- `RustBigIntTests` (layer `rust`): every operation and conversion of `BigIntCases` - zero, the signs,
  2^63 and 2^64 on both sides, 2^1100 + 1, every shift count from -64 to 200 - against .NET's
  `BigInteger`, every public function of the Python fixtures the backend writes against CPython's
  recording, Python's `2**100 + 1`, each with overflow checks on and off through a driver that builds a
  `PlyBigInt` from its fields; the crate formatted and clippy-clean in `rust2018` and `rust2024`, and at
  `msrv = "1.31.0"`.
- `VariantEmitTests` and `RustVariantTests` (layer `rust`): the forms of the dynamic type and its refusals; every kind made,
  asked and read as every other, in every place, against the interpreter under both trap policies; the crates formatted and
  clippy-clean in every edition.
- `RustDifferentialTests` (layer `rust`): every prototype fixture - all 24 since #460 - is built by the
  pinned toolchain and called on every case of `PrototypeCases`, with overflow checks on and off; every
  outcome, the final contents of every array argument included, equals the C# compiler's and the
  interpreter's.
- `RustFamilyDifferentialTests` (layer `rust`): the fixtures of the families the backend writes - bits,
  records, strings, enums, numbers as text, classes, dispatch, generics, function values and closures,
  optional values, a field's array named by a local (classes/Rc4), module state (each sequence of calls in one process, as one load of the class in
  .NET), collections and the LINQ shapes legalization writes as loops (collections/WordFrequency,
  sequences/ByteMedian, and the functions of collections/Collections the backend writes, which a test
  lists), the iterator functions and LINQ chains of sequences/Iterators and sequences/Pipelines the
  backend writes (a test lists them), exceptions of the module's classes (exceptions/Classes), the floating-point view of bytes, the
  pointers (pointers/Fnv1aPointer and every function of pointers/Pointers but the two that compare pointers
  into two arrays, their traps against the interpreter) and the views (the functions of spans/Spans the
  backend writes) - against .NET in both overflow modes.
- `RustUnsafeAuditTests` (layer `rust`): the crate of a written overlay under `allowUnsafe` builds, passes
  clippy and `cargo fmt --check`, its test gives the value the bytes say, and it passes Miri on the `rust-miri`
  nightly (ignored, naming the toolchain, where it is not installed); no crate without `allowUnsafe` needs Miri.
- `RustRoundTripTests` (layer `rust`): every Rust fixture - all fifteen since `objects` (#1422) - imported by the Rust frontend
  in each overflow mode, comes back as a crate that is built with overflow checks on and off; every
  outcome is what rustc recorded for the original in the mode of the import.
- `RustSingleOwnerTests` and `be-rs-single-owner.feature` (layer `rust`, #1393): Xorshift32 as a plain struct
  gives Marsaglia's 723471715 and 2497366906 for the seed 2463534242 as .NET does with overflow checks on and
  off, an object two variables hold stays an `Rc` and computes the same, the uses that keep a class shared,
  and the crates of `types`, `edges` and `reassign` clean under clippy and rustfmt in both import modes.
- `RustClosedEnumTests` (layer `rust`, #462): a closed enum computes what .NET computes in both overflow
  modes, and an integration test of the crate holds `Op::try_from` to the declared values and to `Err` for
  one between, below and above them.
- `RustBackendScenarioTests` (layer `rust`): the scenarios of the issues with their hand-checked
  values, clippy with `-D warnings` and `cargo fmt --check` on the crates, the generated tests passing
  and a mutated one failing; the loops with a value, the inclusive counted loops and the reductions
  against the C# compiler's build, the inclusive ranges of Rust (to 255u8, over all of i8, empty)
  against `rustc` in both import modes, the wrapping conversion from floating point against the IR
  library's `ToInt32`, the saturating addition, and the crate of the modules `util` and `hash`, each
  with overflow checks on and off.
- `RustIteratorScenarioTests` (layer `rust`): an infinite counter taken 5 items runs its body 5 times;
  finally blocks around yields run as in .NET on every way out (traced through a global), iterators
  over borrowed arrays and strings, generic sequence parameters and loops that suspend give the C#
  compiler's values in both overflow modes; the crates and the written part of the `sequences`
  family pass clippy with `-D warnings` and `cargo fmt --check`.

The runner (`Polypiler.Core.Verification/Runners`): `RustRunner` builds (`cargo build`), tests
(`cargo test`), format-checks (`cargo fmt --check`), lints (`cargo clippy -- -D warnings`) and calls
exports through a generated driver (`RustDriverGenerator`) on input images - scalars, and `seq<T>` and
`utf16` as vectors borrowed by the call, an `inout` one exclusively and written back after the result,
`opt<T>` as an `Option` after its presence byte (`opt<seq<T>>` passed as `a.as_deref()`) - with `RustBuildOptions`
(`OverflowChecks`, `DebugAssertions`, `OptLevel`) that have no defaults. Diagnostics: `PLY1591` the
compiler rejected the input, `PLY1592` the driver died, `PLY1595` a protocol error such as a signature
that does not fit the declaration.

## Cipher known-answer tests

`polypiler-tooling cipher kat --targets rust` ([#1365](https://github.com/Hawkynt/Polypiler/issues/1365))
translates a Cipher algorithm file with `--to rust` into `crate/`, writes a test crate beside it
(`Cargo.toml` depending on the translation, `tests/kat.rs` with one `#[test]` per checkable vector)
and runs `cargo test --offline`. Rust has no reflection, so `KatRustCrate` reads the translated files
back with `RustSyntaxReader` and writes every call and every input as a literal of the type the
translation declares, through the syntax tree and `RustPrinter`. Bytes longer than 64 KiB are no
literal: they go to `tests/data/<SHA-256>.bin` and the test reads them with `include_bytes!`, since
rustc runs past the time a run allows on an array literal of `hash/kangaroo.js`'s 24 MB input (#3654).
A translation is reached through:

| What the vector does | What the crate must have |
| --- | --- |
| look the algorithm up by name | a `pub fn algorithms()` without parameters giving `Vec<Rc<dyn Algorithm>>` (or `Vec<Rc<Struct>>`) - the reader of the framework's registry - each with an accessor `field_name` giving `&RefCell<Vec<u16>>`, `&RefCell<Option<Vec<u16>>>`, `Vec<u16>` or `&[u16]` |
| `CreateInstance(isInverse)` | a method `create_instance` of the algorithm's type or of a trait it has, giving `Rc<dyn Instance>`, also in an `Option` or a `Result` |
| call a method, `Feed`, `Result` | a method of the instance's type or of a trait it has, named in `snake_case`, with as many parameters; `result` giving a vector, slice or array of numbers, or of `Option`s of numbers - a list the source fills from `null`s, `ecc/luby-transform-enhanced.js` (3 of 3), where an empty element fails its vector as no byte at its index (#2984) |
| set a property | an accessor `field_<name>` giving `&Cell<T>` or `&RefCell<T>`, else the class's public field `iv1` of that type (#2563) |

Where the crate lacks the registry or the name, the file counts as translated and nothing runs; where
it lacks what one vector needs, that vector's test fails with the reason. A failing comparison names
the first differing byte, a panic of the translation its message, a crate that does not compile the
compiler's first error. Since #1422 the framework's registry, metadata and instances translate: `checksum/adler.js`
(11 of 11), `checksum/check-digit.js` (12 of 12) and `checksum/isbn.js` (6 of 6) pass every checked vector, their
crates clean under `cargo clippy -- -D warnings` (`CipherKatRustTests`, layer `rust`).
A crate that passes every vector is then checked on the translation alone by `cargo clippy -- -D warnings` (JSON
messages) and `cargo fmt --check`; a finding adds to its line the count and the first of each, `7 / 7 pass; clippy: 2 findings,
first clippy::needless_borrow at sha3.rs:40; fmt: 1 hunk, first at sha3.rs:12`, each lint at a line once, Cargo's summaries
left out; a clean crate's line stays `7 / 7 pass` (#2897).
A step whose value is an instance of a registered algorithm (`{"t":"instance"}`, the cipher of a mode) is
made with `create_instance` and converted to the concrete class the step's parameter takes (`into_c()`); a step the
trait lacks is called on that class (#2563). A public field of a class is a `pub` field of its struct, as in the source; a private one stays private. An instance `create_instance` gives as its struct, not as a trait object - `Rc<SipHashInstance>` of `hash/siphash.js` - is of that class alone: a property is set through its own field and a step it lacks is refused by name, never tried on another class `PlyObject` converts to (#2671); `hash/siphash.js` (7 of 7) and `aead/oribatida.js` (10 of 10) pass.
