# Packed bit fields

C bit fields, register maps and protocol headers keep several small integers in one storage unit. The IR has
them as packed records and as loads and stores of a field of a unit (#377); the value-level forms are the bit
operations it already had.
Related: [repository README](../../README.md) · [integer and bit operations](integer-operations.md) ·
[pointers](pointers.md) · [value records](records.md) · [overlays and bit casts](overlays.md).

## The model

- **Packed record.** A struct whose `IrStructType.Packing` is set (`IrPacking`) keeps its fields in storage
  units of one unsigned type, `u8`, `u16`, `u32` or `u64`. Each field has a placement (`IrBitPlacement`): the
  unit, counted from 0, the offset of its first bit and its width. The bit order says where offset 0 is:
  `Lsb0` at the least significant bit, as C lays bit fields out on System V targets, `Msb0` at the most
  significant, as register maps number their bits. `mode` (3 bits at offset 0) and `level` (5 bits at offset
  3) of the byte `0xB5` are 5 and 22 in `Lsb0`, 5 and 21 in `Msb0`.
- **Fields.** A field is an integer type with no logical tag, its width 1 to the bits of its type; a signed
  field sign-extends, so `i4` at offset 4 of `0xF0` reads -1 and `u4` reads 15. A field lies within its unit
  and shares no bit with another; a field never spans two units. A width of 0 or above the bits of the
  field's type is `PLY0163`, "bit field width 9 is outside 1..8"; a field that reaches past its unit is
  `PLY0162`, "bit field 'x' (6 bits at offset 4) does not fit its 8-bit unit", and so is "bit fields 'a' and
  'b' overlap".
- **Values.** A packed record is made by its default, every unit 0; making one with `IrStructNew` is
  ill-typed (`PLY0100`). A field store changes the field's bits of its unit and no other, keeping the lowest
  bits of the value; a field load reads them.
- **Through a pointer.** `PackedLoad(p, offset, width)` reads a field of the unit a pointer to an unsigned
  integer points at, `PackedStore(p, value, offset, width)` writes one (`fit=wrap`), and
  `PackedStoreChecked` traps with an integer overflow for a value the field cannot hold exactly (`fit=trap`):
  9 into a 3-bit field stores 1, or traps. The offset counts from the least significant bit
  (`IrPacking.LsbOffset` turns an `Msb0` placement into it); offset and width are constants, checked as a
  record's are. A store reads the unit once and writes it once, so through a volatile pointer it is one
  volatile read and one volatile write. A null pointer traps with `NullReference`, a unit outside the region
  as any pointer load does.
- **On a value.** `ExtractBits`, `ExtractBitsSigned` and `InsertBits` of [integer and bit
  operations](integer-operations.md) are the pure forms of the same reads and writes on a unit held in a
  variable. A device register is reached through foreign functions whose models trace `Device.Read` and
  `Device.Write`; a field store to it is the read, `InsertBits` and the write of the whole register.

## The C layout rule

`IrPackedFields.LayOutC(unit, widths)` places bit fields of one declared type as gcc does for x86-64 (System
V AMD64 ABI 3.1.2): in declaration order from the least significant bit, a field that does not fit the rest of
its unit starts the next one, and an unnamed field of width 0 closes the unit. `tests/fixtures/ir/packed/bits.c`
holds it against gcc for units of 8, 16, 32 and 64 bits; `msb0.py` holds the `Msb0` order against python for
10 000 random units and placements.

## Module format and backends

The packing of each packed record travels in a trailing table of the module format (marker `0xF6`), written
only when a module has one. Every backend refuses packed records and packed loads and stores, naming the
functions and records: none has a target form yet.
