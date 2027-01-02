---
name: Rust
table: languages
order: 60
dialect: Frontend: 2024 edition; the overflow mode of `--overflow-checks panic` (debug) or `wrap` (release), else the `overflow-checks` of the Cargo profile (`--cargo-profile`, default `dev`) in the `Cargo.toml` above the source, else panic. Backend, by `--profile`: `rust2018` (Rust 1.31), `rust2021` (Rust 1.56), `rust2024` (Rust 1.85, the default); `--rust-version` raises the MSRV; `--trap-policy panic` (default) or `result`; `--allow-unsafe` admits the one unsafe lowering
reads: partial
writes: partial
sources: rust
targets: rust
---

# Rust

Frontend:
free functions over `i8`…`i64`,
`u8`…`u64`,
`isize`/`usize` (64-bit),
`f32`,
`f64`,
`bool`,
with literals of every base and suffix,
the operators,
`as` casts (float to integer saturating),
`MIN`/`MAX`/`BITS`,
the `wrapping_*`,
`checked_*` (consumed by `unwrap`,
`expect`,
`unwrap_or`,
`is_some`,
`is_none`),
`overflowing_*` (`.0`,
`.1`,
tuple `let`) and `saturating_*` methods,
`abs`,
`signum`,
`pow`,
`abs_diff`,
`min`,
`max`,
`clamp`,
`div_euclid`,
`rem_euclid`,
rotations,
byte and bit reversal,
bit counts,
float `abs`,
`sqrt`,
`to_bits`,
`from_bits`,
`is_nan`;
`let`,
shadowing,
`const`,
blocks,
`if`,
`match` (literal,
range,
or,
tuple,
binding and guard patterns,
exhaustiveness checked),
`while`,
`loop` with `break` value,
`for` over integer ranges with `rev()`/`step_by()` in either order,
labelled `break`/`continue` and blocks,
calls and recursion,
`pub` as the exported surface;
fixed arrays,
`&[T]`/`&mut [T]` slices and `Vec<T>` of numbers,
`bool`,
tuples and structs (indexing,
ranges,
`len`,
`iter`,
`iter_mut`,
`chunks_exact`,
`split_at`,
`copy_from_slice`,
`fill`,
`swap`,
`push`,
`pop`,
`vec!`),
shared and `&mut` references (aliased places,
`&mut` parameters copied in and out),
tuples,
structs and tuple structs with inherent methods and associated constants,
field-less enums with discriminants,
`Option` and `Result` with `?`,
`if let`,
`while let` and destructuring patterns,
`match` on constants as a switch;
closures (inlined,
`move` included) and iterator chains (`map`,
`filter`,
`enumerate`,
`zip`,
`rev`,
`step_by`,
`copied` into `sum`,
`product`,
`count`,
`fold`,
`any`,
`all`,
`for_each`,
`collect` into `Vec`,
maps and sets),
function pointers;
modules inline and in files,
`use` trees,
re-exports,
`#[test]` functions and `#[cfg(test)]` modules.
`String`,
`&str` and `char` with Rust's UTF-8 byte lengths,
offsets and slicing panics computed over the IR's UTF-16 strings,
`chars`,
`bytes`,
`split`,
`trim`,
`find`,
`parse` of integers,
`to_string` and `format!` of integers,
`bool`,
`char` and text;
traits of the crate's types with provided methods,
supertraits and static dispatch,
trait objects (`&dyn T`,
`Box<dyn T>`,
`Rc<dyn T>`) dispatched through the IR's interfaces,
generic functions,
structs,
impls,
methods and traits monomorphised per type arguments with standard and crate bounds and `T::Output` results (a public generic function exported as the instances the crate makes),
the operator traits and `PartialEq` on the crate's types;
`HashMap`,
`BTreeMap`,
`HashSet`,
`BTreeSet` with `insert`,
`get`,
`remove`,
`contains`,
indexing and `entry().or_insert()`,
never iterated.
Parsed by a parser generated from The Rust Reference's grammar (`rust.pgram`,
ADR 1000) and typed by the frontend itself,
use after move (E0382) and a second live `&mut` of a place (E0499) checked;
refusals PLY1500–PLY1546 name the construct (`&mut dyn T`,
generic enums,
enums with data,
smart pointers,
iterating a map).
See [the Rust frontend](../architecture/RUST-FRONTEND.md).
Backend:
a Cargo package - `Cargo.toml` without dependencies,
`src/lib.rs` with `#![forbid(unsafe_code)]` (`#![deny(unsafe_code)]` where `--allow-unsafe` let in the one unsafe spelling function) and the lints the code needs allowed,
a parameter or a local the finished code never reads named with `_` or left out,
no statement for an empty `if` on a condition that neither acts nor traps, type tests included (#4265),
`src/<module>.rs` - every integer type,
`src/lib.rs` with `#![forbid(unsafe_code)]` and the lints the code needs allowed,
`src/<module>.rs`,
a file per module of a Rust source crate (`src/util/bits.rs`,
`use crate::…`,
its tests as `#[test]`) - every integer type,
`f32`,
`f64` and `bool`;
the arbitrary-precision integer (a Python `int` no fixed width holds) as `PlyBigInt`,
a struct of the crate converted from num-bigint,
with every operation and conversion of the IR,
also as a field (`RefCell<PlyBigInt>`),
an element of an array or a list (`Vec<PlyBigInt>`) and a global made on first use (`LazyLock<Mutex<PlyBigInt>>`),
also where only a conversion passes through it (`BigInt.asUintN(64, BigInt(x))`);
the [dynamic type](../reference/variants.md) as `PlyVariant`,
an enum of the kinds the module uses (numbers,
truth values,
strings,
`PlyBigInt`,
`Null`,
`Undefined`),
in variables,
parameters,
results and arrays;
the arithmetic with its contract in every build mode (`wrapping_add`,
`checked_add(…).expect("IntegerOverflow")`,
`saturating_add`,
masked `wrapping_shl`),
the division and its traps,
every conversion,
the intrinsics Rust has a method for (the IR helper library and the portable floating-point implementations for the others,
chosen by the MSRV);
functions,
calls,
recursion;
arrays by ownership - `&[T]`/`&mut [T]` parameters,
`Vec<T>` for arrays the code makes,
`static` tables,
borrowed results with their lifetime,
element loops `for &x in data`,
a row a loop over a list writes as a `mut` copy where nothing reads the list after the loop,
parallel loops `for (&s, d) in src.iter().zip(dst.iter_mut())`,
a vector moved where the source never names it again,
copies (`copy_from_slice`,
`copy_within` inside one array,
a source read through a field's cell with the cell's borrow bound first),
`split_at_mut`,
a written view whose positions read its array with the positions bound first (`subarray(n, n + 4)`),
fills and endian access checked before they touch a byte,
pointers as positions in a region known statically (a pinned array or view,
a `stackalloc`,
the address of a local,
a pointer parameter with its slice) with no raw pointer,
overlay views read as safe copies through `from_le_bytes`/`to_le_bytes`,
a written one only under `--allow-unsafe` as one audited `unsafe` block that passes Miri,
one array passed twice to a writing callee through a copy of the callee with the parameters merged;
structs of numbers with their derives and the IR's equality,
`#[repr(C)]` for a sequential `[StructLayout]` (explicit offsets,
a packing or a size refused with `PLY1584`),
structs holding arrays with `Vec` fields,
moved at their last read;
a second variable of an array or a list borrowing it (`let r = &mut v;`) where the source is read again only after;
a second variable given an array that neither writes while both hold it a shared borrow (`let b: &[u8] = &a;`) where it is declared with it and kept by nothing,
else a copy of its own (`vpacked = vbar.clone();`);
strings as UTF-16 code units (`Vec<u16>`/`&[u16]`) with their searches,
splits,
trims and joins;
enums as newtypes with their text and parse,
an enum the module only ever gives a member's value as `#[repr(u8)] pub enum` with `impl TryFrom<u8>` and `match` over its variants;
numbers as text both ways;
single-owner classes as plain structs with `&self`/`&mut self` methods,
borrowed where passed and moved where returned,
other classes as `Rc` of a struct with a `Cell`/`RefCell` per field (array fields included),
`Option<Rc<T>>` where a nullness analysis finds null possible;
interfaces and class hierarchies as traits with `Rc<dyn Trait>` values,
virtual calls,
a method that hands its object on called directly with the caller's own (Simpira's test vectors, #3167),
`is`/`as`/casts,
a constructor's argument that may be null elsewhere given as `Some` by a maker whose callers never pass null;
a constructor that throws as a `new` that gives a `Result`;
an array,
an object,
a string or a number beside a throw (`box ?? throw new ArgumentNullException(nameof(box))`, #4959),
after which a value tested for null is no `Option`;
a variable a `try` and its clauses give its first value as the value of the `try` (#4963);
a value of an interface or a class in a variable or a result of one it extends (#4944);
generic methods as Rust generics with the bounds their bodies need (`fn max<T: Ord + Copy>`,
`where` clauses),
an instantiation a bound would give another meaning - a float under `Ord`/`Eq` - kept per instantiation;
generic classes of single-owner objects as generic structs (`pub struct Ring<T>`,
`impl<T: Default + Copy> Ring<T>`,
`Ring::<i64>::new(3)`),
other generic classes per instantiation;
static fields as atomics;
spans as slices;
`if`/`else if`,
`while`,
`loop` with `break value`,
`for i in a..b` and `a..=b` (to the type's maximum,
`0..=255u8`),
reductions as iterator folds (`.fold(0u32, |acc, x| acc.wrapping_add(x))`),
`match` with or-patterns and ranges,
labelled blocks from Rust 1.65;
traps as panics named after the IR trap,
or with `--trap-policy result` as errors - every function a trap can leave returning a `Result` with the crate's `Error` enum in `src/error.rs` or the module's exceptions,
every trap an explicit check,
a catch clause seeing a trap,
what would still panic refused with `PLY1552` (ADR 0008);
optional `#[test]` functions;
lambdas as `Rc<dyn Fn>` closures (a captured variable that is assigned shared in an `Rc<Cell<T>>`,
an optional value in an `Rc<Cell<Option<T>>>`,
a string only closures called where they are made read copied into them,
a local function a nested `fn`,
the object of a method a clone of its `Rc`),
function values held in fields and taking or giving arrays (`Vec<T>`) and lists;
optional values as `Option<T>`,
arrays the module tests for null as `Option<&[T]>`/`Option<Vec<T>>`,
written ones as `Option<&mut [T]>`;
a list that may be null as `Option<Rc<RefCell<Vec<T>>>>`,
fields whose Rust names meet told apart by the class that declares them;
lists of arrays that may hold null as `Option<Vec<T>>` elements,
lists of optional numbers as `Vec<Option<T>>` and of string arrays as `Vec<Vec<Vec<u16>>>`,
an array of a shared list written in place,
and an array of a list written through a function or a loop over the list,
which walks the list by index so that the write reaches it;
globals whose first value the module computes as statics of that value (`[1, 4, 7, 10]`),
also when the initializer fills an array or builds a list;
`process.stdout.write` and `console.error` as `print!`/`eprint!`,
`Math.random`,
`performance.now` and `Date.now` as SplitMix64 in an atomic static,
an `Instant` taken once and `SystemTime` - the standard library alone,
each from the Rust that has it (`AtomicU64` 1.34,
`OnceLock` 1.70) (#2584);
numbers as text in any radix through `ply_radix_digits`;
a local naming a field that may be null as the guard of its `Option`;
a local naming a field's array that the function touches otherwise read as the field where each use stands,
also the array of an object a field holds (`this.perm.words`),
also across a call that makes another object of the class or runs a closure where nothing that call may run replaces the field;
arguments that read the array a call writes bound before the call;
a statement inside an expression that does not run first in its statement as the call of a closure made where it stands,
which may capture an array nothing writes and whose array it makes is a new one;
a variable that names a row of a list of arrays read as the row where each use stands,
the list's slot bound before a store into it;
a loop over a local list of fields whose rows it writes (Blowfish's and bcrypt's S-boxes) as one copy per field,
a list of variables' arrays put into an array as copies where no list of its type writes,
walks or pops its rows (DarkCrypt-DFC's round keys, #3161),
each row the field itself;
JavaScript's `includes` as `contains`/`any`;
module state with no atomic form (arrays,
strings,
floats) behind a `Mutex` (Rust 1.63,
`LazyLock` 1.80),
a table only ever read lent to functions and fields as a copy out of its lock;
an inherited method that hands its object on (`CreateInstance`) taking the `Rc` of each type;
module state of objects,
collections and function values in a `thread_local!` with a public reader (`pub fn algorithms()`),
the module's initializer - a JavaScript file's top level - run once at the first use of its state;
lists,
maps and sets a field,
a global or another collection holds as `Rc<RefCell<Vec<T>>>`,
lists of objects and of arrays;
strings,
array fields and optional fields that may be null as `Option`,
and arrays of strings the module stores null in or tests an element of for it as `Vec<Option<Vec<u16>>>` where none is joined, split or held in a collection;
a method of a struct that passes its object on with `self: Rc<Self>`;
the Cipher checksum files `adler`,
`check-digit` and `isbn`,
the block cipher `rijndael`,
the modes `gcm` and `ige`,
the generator `mersenne-twister`,
the hashes `sha3`,
`sha256` and `sm3` and the compressors `lzma`,
`lz4`,
`lzf`,
`lzjb`,
`huffman`,
`snappy`,
`bcm` and `tunstall`,
the ciphers `tea`,
`xtea` and `diamond2`,
the hash `haval` and the codes `cortex` and `kerdock` among others pass every known-answer test;
an array a constructor keeps in a field,
used by its caller after the construction,
is used through the field (`o.field[i] = v`),
and a slice of the caller's array is a new one,
one whose caller writes it after in any other way is refused rather than copied,
as is one two fields keep (`p.k2 = p.k1`) that is written while both hold it,
or a field and a variable (`p.k1 = a; a[1] = 50;`) where the variable cannot be read as the field from there on,
unless no object the module makes runs the keeping setter where the caller calls it or nothing that runs reads the field (`chc`);
a catch of every exception around code that may trap as `std::panic::catch_unwind`,
one that reads the exception with the panic made the exception thrown, or that of its trap's class and message,
and a test of the class of the exception in its clause (`is_arithmetic_exception`, #4717);
a table a function makes at load in a `LazyLock`;
a property of a trait as its getter `name` and its setter `set_name`;
ECMA-262's `parseInt` as the helper `ply_parse_int_ecma`,
its `Number(text)` as `ply_parse_number_ecma`,
its `toFixed` as `ply_fixed_ecma` (a tie away from zero,
the shortest text from 1e21 on);
a parameter given a new array where nothing that may hold the caller's array is written as a borrowed slice the function copies;
one written and given back where every caller takes the result back into the variable it passes, the array's only holder, as the vector moved in and out;
a collection parameter a function changes and gives back as a `Vec<T>` moved in and out;
a copy of a global array (`slice()`) taken under its lock,
a list that names a global array and whose rows are only read,
a field given a choice of one,
a table a function returns whose callers only read it,
also where the tables are filled by a function only the module's start calls, or one that gives the same when it runs again (#4830);
variables that hand an array parameter, other array parameters of its type and new arrays back and forth (a merge sort's source and target) as positions in a local list;
the array a getter gives back from a field or a list element as a copy that nothing writes;
a field's array taken out (`std::mem::take`) where the field is replaced,
its guard dropped before the field is written,
another field's array or a part of a value copied where it is written;
local lambdas over arrays that never escape lifted to functions of the module;
a parameter that may be null handed back as the `Option` of its borrow;
a row of a list lent to a callee that writes it (`ply_list_row_mut`),
a row of a list a list holds written in place,
also a row a method picks of a field's list;
lists as `Vec<T>`,
`Dictionary`/`HashSet` as vectors of slots in .NET's enumeration order,
JavaScript's `Map`/`Set` as such vectors in the order of insertion,
a deletion taking its entry out,
the LINQ loops legalization writes;
a local naming a field's array as the borrow of its cell;
exceptions of the module's classes as `Rc<PlyError>` propagated through `Result` and `?`;
lazy sequences (`yield`,
generators,
the LINQ chains legalization keeps lazy) as `Iterator` state machines - a struct of the state and the variables kept across a `yield`,
`try`/`finally` around a `yield` run on `Drop`,
sequence parameters as generics or `impl Iterator`,
arrays and strings an iterator takes borrowed,
iterator methods of a class - other lazy forms refused with `PLY1558` naming them.
Pointers,
exceptions of the module's classes as `Rc<PlyError>` propagated through `Result` and `?`.
Pointers compared across two arrays,
lazy sequences (`yield`),
JavaScript's insertion-ordered maps and other forms are refused with `PLY1550` naming them,
a written overlay view without `--allow-unsafe` with `PLY1567`,
aliasing that safe Rust cannot borrow with `PLY1566`,
`try`/`catch`/`finally` with every way out of a `try` (an exception,
a `return`,
a `break`,
a `continue`) passing its `finally`,
`using` cleanup scopes,
zero-dependency `async fn`/`.await` tasks (`Task.FromResult`/`Task.WhenAll`),
standard output (`println!`),
and `extern "C"` / Rust 2024 `unsafe extern "C"` native FFI (recorded in the unsafe ledger with `#![deny(unsafe_code)]`),
and a filter behind a `finally` run first as .NET does;
catching a trap under the panic policy,
a filter that may trap or that a called function's `finally` would run after,
and other exception regions with `PLY1560` naming why.
An [optional](../reference/optional-values.md) array,
string or function value is the `Option` its nullable reference already is,
an optional list an `Option<Rc<RefCell<Vec<T>>>>` that shares the list (#1756).
[The Rust backend](../architecture/RUST-BACKEND.md).
An access through a [volatile view](../reference/views.md) is `core::ptr::read_volatile`/`write_volatile` in the spelling functions `ply_volatile_get`/`ply_volatile_set`,
listed in the unsafe ledger,
with `--allow-unsafe` (#2048).
A view handed to a function that writes the view it takes is `&mut [T]` (#2861);
a table of BigInts the module computes once and reads by element a `Vec` made on first use (#3162);
the comparator of a typed array's `sort()` owns a copy of the list it orders by (#3164);
an array a constructor keeps at its last use,
read before in an earlier argument of the same call,
is given away (#3170).
A row of a list read twice in one bounds-checked expression is bound where it is read (#3159);
a row of a shared list written by a call that reads another row of it,
at a position that cannot meet,
takes a copy of that row first,
and a row of one is filled in place (#3160);
a list copied once at the top of a function counts only what follows,
its rows of values too (#3166);
a view of a field whose positions read the field has them bound first (#3170);
what an operand of a call reads of an array, a list, a map or a view another operand lends to be written is bound first,
`let length = l.len() as i32; push(&mut l, length)`, in the order the source evaluates it (#3599, #4272);
a call given a view and the array it is of, one of which it writes, is refused with `PLY1550` (#4844);
a variable that only names a module-level array the function writes is that global (#3182);
a map holds objects of the module's classes (#3188).
An `f64` expression of integers converted to an integer or compared is computed in `i32` or `i64`,
as are the `f64` variables only such expressions write and,
through an integer copy,
a function of such results called with them (O0030).
