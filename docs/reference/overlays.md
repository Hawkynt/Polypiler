# Overlays and bit casts

Type punning reads the bytes of one type as another: a float's bits through a C `union`, a byte buffer
viewed as `u32[]`, BASIC's `UNION`, `MemoryMarshal.Cast`, `std::bit_cast`. The IR keeps the value form
apart from the memory form (#375): a bit cast is a pure operation on a value, which never blocks an
optimization, while an overlay union and a reinterpreted pointer alias the same bytes.
Related: [repository README](../../README.md) · [views](views.md) · [pointers](pointers.md) ·
[value records](records.md) · [closed tagged unions](unions.md), which are another thing.

## The model

- **Bit cast.** `IrIntrinsicOp.BitCast` takes a number or a truth value and gives a value of another
  such type with the same bits. The two types take the same bits in storage, a `bool` taking 8;
  otherwise the verifier reports `PLY0159`, "'BitCast' from f64 (64 bits) to u32 (32 bits): widths
  differ". Every bit stays, the payload of a NaN and a signalling NaN included: `BitCast` to `u32` of
  `1.0f` is `0x3F800000`, to `f32` of `0xC0000000` is `-2.0`, to `u64` of `-0.0` is
  `0x8000000000000000`. A bit cast never traps.
- **Invalid patterns.** A `bool` is 0 or 1, a BCD byte (`u8'Bcd`) has two nibbles from 0 to 9. A bit
  cast to such a type is `BitCastValidated`, which traps with `InvalidCast` for a pattern that is no
  value: `BitCastValidated` to `u8'Bcd` of `0x1A` traps. `BitCast` to one is `PLY0161`, "'BitCast' to
  u8'Bcd needs [validate …]: not every bit pattern is a u8'Bcd".
- **Overlay union.** A struct whose `IrStructType.Overlay` is set (`IrOverlay`) is a union: every field
  starts at its first byte. A field is a number, or an array of a fixed count of numbers (`Counts`)
  held in the union's own bytes. The union's size is the one it states, or that of its largest field
  rounded up to its largest alignment: `{ b: u8, w: u32, q: u64 }` takes 8 bytes. A field that takes
  more bytes than the stated size is `PLY0160`, "overlay of u32 at offset 0 exceeds the 2 bytes of
  'W'". A field of type `bool`, `u8'Bcd` or a pointer is `PLY0161`: the IR has no pointer-to-integer
  cast yet (#123), and a union is no way around it.
- **Reading another field.** A union is made by its default, all bytes 0; making one with
  `IrStructNew` is ill-typed (`PLY0100`). A store to a field writes its bytes, every other byte stays;
  a read of a field reads the bytes stored last, in the union's byte order (`IrByteOrder`), which the
  frontend takes from its profile or the source's explicit order. After storing `0x11223344` to `word`
  of `{ word: u32, bytes: u8[4] }`, `bytes` is `44 33 22 11` in a little-endian union and
  `11 22 33 44` in a big-endian one. An array stored to an array field has the field's count, or the
  store traps with `ArgumentOutOfRange`. Copying a union copies its bytes; two unions are equal when
  their bytes are.
- **Reinterpreted pointer.** `IrIntrinsicOp.PointerReinterpret` reads the bytes a pointer points at as
  another number type. It is checked where `PointerCast` is not: a null pointer traps with
  `NullReference`, and a pointer that is not aligned to the new element's size, or whose element would
  not lie in its region with all its bytes, traps with `InvalidCast`. A `u8*` at byte 1 of a region
  aligned to 4 traps when it is reinterpreted as `u32*`; at byte `n - 4` of an `n`-byte region it is
  read, at `n - 3` it traps. Nothing is rounded down.
- **Reinterpreted view.** The view form is the existing `Reinterpret` of [views](views.md): a view of
  10 bytes as `u32` has 2 elements, the remainder dropped as `MemoryMarshal.Cast` drops it.
- **Aliasing.** `IrModule.Aliasing` records whether the source language allowed reading the bytes of one
  type as another: `Bytes` (C#, Rust, JavaScript, BASIC) or `StrictC`, C's effective-type rule (ISO C
  6.5 paragraph 7). Under `StrictC` a `PointerLoad` or `PointerStore` through a `PointerCast` or
  `PointerReinterpret` from an element of another type is `PLY0161`, "overlay read of u32 through f32 is
  not allowed under aliasing(strict-c)", unless one side is a byte or the two are integers of one width.
  The attribute is no licence to assume that two pointers do not alias; that is an analysis decision.

## Module format

An overlay union's byte order, stated size and counts, and a module's `StrictC`, travel in a trailing
table of the module format (marker `0xF8`) and the aliasing rule in another (`0xF7`), each written
only when a module has it; a module without them reads as before.

## Backends

Every backend refuses a module with a bit cast, a checked reinterpretation or an overlay union, naming
the functions and unions: none has a target form yet (`memcpy`, `std::bit_cast`, an explicit-layout
struct, a `DataView`). The interpreter is the reference; the `gcc` twins under
`tests/fixtures/ir/overlay/` pun with `memcpy`, the defined way, and with
`scalar_storage_order("big-endian")` for the big-endian union.
