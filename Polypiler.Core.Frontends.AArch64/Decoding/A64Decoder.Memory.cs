using System.Collections.Immutable;
using static Polypiler.Core.Frontends.AArch64.Decoding.A64Operand;

namespace Polypiler.Core.Frontends.AArch64.Decoding;

public sealed partial class A64Decoder {

  /// <summary>One row of the size/opc table of the single-register loads and stores (Arm ARM C4.1.88).</summary>
  /// <param name="Kind">Which of the store, load, signed load and prefetch the row is.</param>
  /// <param name="Size">The bytes accessed.</param>
  /// <param name="Is64">Whether the transfer register is an <c>X</c> register.</param>
  /// <param name="Suffix">The suffix of the mnemonic: <c>b</c>, <c>h</c>, <c>sb</c>, <c>sh</c>, <c>sw</c> or nothing.</param>
  private readonly record struct Access(char Kind, int Size, bool Is64, string Suffix);

  // size:opc of the integer loads and stores; null where it is not allocated. 'p' marks the prefetch.
  private static Access? AccessOf(uint size, uint opc) => (size, opc) switch {
    (0, 0) => new('s', 1, false, "b"),
    (0, 1) => new('l', 1, false, "b"),
    (0, 2) => new('l', 1, true, "sb"),
    (0, 3) => new('l', 1, false, "sb"),
    (1, 0) => new('s', 2, false, "h"),
    (1, 1) => new('l', 2, false, "h"),
    (1, 2) => new('l', 2, true, "sh"),
    (1, 3) => new('l', 2, false, "sh"),
    (2, 0) => new('s', 4, false, ""),
    (2, 1) => new('l', 4, false, ""),
    (2, 2) => new('l', 4, true, "sw"),
    (3, 0) => new('s', 8, true, ""),
    (3, 1) => new('l', 8, true, ""),
    (3, 2) => new('p', 8, true, ""),
    _ => null
  };

  // Arm ARM C4.1.88: loads and stores, by op0 = bits 31:28, op1 = bit 26 (V), op2 = bits 24:23, op3 = bits 21:16, op4 = bits 11:10.
  private static Decoded LoadsAndStores(uint word, ulong address) {
    if (Bit(word, 26))
      return Decoded.In("float-simd");
    return Field(word, 29, 28) switch {
      0b00 => Decoded.In("atomic"),
      // Memory tags (op0 = 1101 with op3<5> set) share op2 = 1x with the RCpc loads and stores of the other sizes.
      0b01 => !Bit(word, 24) ? Literal(word, address) : Field(word, 31, 28) == 0b1101 && Bit(word, 21) ? Decoded.In("system") : Decoded.In("atomic"),
      0b10 => Pair(word, address),
      _ => Bit(word, 24) ? UnsignedOffset(word, address) : !Bit(word, 21) ? Immediate9(word, address)
        : Field(word, 11, 10) switch { 0b00 => Decoded.In("atomic"), 0b10 => RegisterOffset(word, address), _ => Decoded.In("system") }
    };
  }

  private static Decoded Literal(uint word, ulong address) {
    var opc = Field(word, 31, 30);
    var offset = SignExtend(Field(word, 23, 5), 19) * 4;
    var target = address + (ulong)offset;
    var rt = Rd(word);
    var memory = new Memory(Memory.ProgramCounter, new Label(target), AddressMode.Literal) { Size = opc switch { 0 => 4, 2 => 4, _ => 8 } };
    return opc switch {
      0 => Make(word, address, A64Mnemonic.Ldr, false, $"ldr {Name(rt, false)}, #{offset}", [Reg(rt, false, RegisterRole.Zero), memory]),
      1 => Make(word, address, A64Mnemonic.Ldr, true, $"ldr {Name(rt, true)}, #{offset}", [Reg(rt, true, RegisterRole.Zero), memory]),
      2 => Make(word, address, A64Mnemonic.Ldrsw, true, $"ldrsw {Name(rt, true)}, #{offset}", [Reg(rt, true, RegisterRole.Zero), memory]),
      _ => Make(word, address, A64Mnemonic.Prfm, true, $"prfm {A64Tables.Prefetch(rt)}, #{offset}", [new Immediate((ulong)rt), memory])
    };
  }

  private static Decoded Pair(uint word, ulong address) {
    var opc = Field(word, 31, 30);
    var load = Bit(word, 22);
    var variant = Field(word, 24, 23);
    if (opc == 3 || opc == 1 && (variant == 0 || !load))
      return opc == 1 && variant != 0 ? Decoded.In("system") : Decoded.Unallocated; // STGP is memory tagging
    var is64 = opc == 2;
    var size = opc == 0 ? 4 : opc == 1 ? 4 : 8;
    var scale = opc == 2 ? 3 : 2;
    var offset = SignExtend(Field(word, 21, 15), 7) << scale;
    var (rt, rt2, rn) = (Rd(word), (int)Field(word, 14, 10), Rn(word));
    var mnemonic = (variant, load, opc) switch {
      (0, true, _) => A64Mnemonic.Ldnp,
      (0, false, _) => A64Mnemonic.Stnp,
      (_, true, 1) => A64Mnemonic.Ldpsw,
      (_, true, _) => A64Mnemonic.Ldp,
      _ => A64Mnemonic.Stp
    };
    var mode = variant switch { 1 => AddressMode.PostIndex, 3 => AddressMode.PreIndex, _ => AddressMode.Offset };
    var transferIs64 = is64 || mnemonic == A64Mnemonic.Ldpsw;
    var text = $"{mnemonic.ToString().ToLowerInvariant()} {Name(rt, transferIs64)}, {Name(rt2, transferIs64)}, {Address(rn, offset, mode)}";
    var memory = new Memory(rn, offset == 0 && mode == AddressMode.Offset ? null : new Immediate((ulong)offset), mode) { Size = size };
    return Make(word, address, mnemonic, transferIs64, text, [Reg(rt, transferIs64, RegisterRole.Zero), Reg(rt2, transferIs64, RegisterRole.Zero), memory]);
  }

  // Unscaled (op4 00), post-indexed (01), unprivileged (10) and pre-indexed (11) with a signed 9-bit offset.
  private static Decoded Immediate9(uint word, ulong address) {
    var variant = Field(word, 11, 10);
    if (AccessOf(Field(word, 31, 30), Field(word, 23, 22)) is not { } access || access.Kind == 'p' && variant != 0)
      return Decoded.Unallocated;
    var offset = SignExtend(Field(word, 20, 12), 9);
    var mode = variant switch { 0 => AddressMode.Unscaled, 1 => AddressMode.PostIndex, 2 => AddressMode.Unprivileged, _ => AddressMode.PreIndex };
    var name = access.Kind switch {
      'p' => "prfum",
      's' => variant switch { 0 => "stur", 2 => "sttr", _ => "str" },
      _ => variant switch { 0 => "ldur", 2 => "ldtr", _ => "ldr" }
    } + access.Suffix;
    return Single(word, address, name, access, new Memory(Rn(word), offset == 0 && mode is AddressMode.Unscaled or AddressMode.Unprivileged ? null : new Immediate((ulong)offset), mode) { Size = access.Size },
      Address(Rn(word), offset, mode));
  }

  private static Decoded UnsignedOffset(uint word, ulong address) {
    if (AccessOf(Field(word, 31, 30), Field(word, 23, 22)) is not { } access)
      return Decoded.Unallocated;
    var offset = (long)Field(word, 21, 10) * access.Size;
    var name = (access.Kind switch { 'p' => "prfm", 's' => "str", _ => "ldr" }) + access.Suffix;
    return Single(word, address, name, access, new Memory(Rn(word), offset == 0 ? null : new Immediate((ulong)offset), AddressMode.Offset) { Size = access.Size },
      Address(Rn(word), offset, AddressMode.Offset));
  }

  private static Decoded RegisterOffset(uint word, ulong address) {
    var option = (int)Field(word, 15, 13);
    if (AccessOf(Field(word, 31, 30), Field(word, 23, 22)) is not { } access || (option & 0b010) == 0)
      return Decoded.Unallocated;
    if (access.Kind == 'p' && Rd(word) >= 24)
      return Decoded.In("system"); // RPRFM, the range prefetch

    var scaled = Bit(word, 12);
    var shift = scaled ? (int)Field(word, 31, 30) : 0;
    var (rn, rm) = (Rn(word), Rm(word));
    var wide = (option & 1) == 1;
    var extend = (A64Extend)option;
    var index = new Extended(rm, extend, shift) { Bits = wide ? 64 : 32 };
    var amount = scaled ? $" #{shift}" : "";
    var suffix = extend == A64Extend.Uxtx ? (scaled ? $", lsl #{shift}" : "") : $", {A64Tables.Extend(extend)}{amount}";
    var text = $"[{Name(rn, true, true)}, {Name(rm, wide)}{suffix}]";
    var name = (access.Kind switch { 'p' => "prfm", 's' => "str", _ => "ldr" }) + access.Suffix;
    return Single(word, address, name, access, new Memory(rn, index, AddressMode.RegisterOffset) { Size = access.Size }, text);
  }

  private static Decoded Single(uint word, ulong address, string name, Access access, Memory memory, string addressText) {
    var rt = Rd(word);
    var mnemonic = System.Enum.Parse<A64Mnemonic>(name, true);
    if (access.Kind == 'p')
      return Make(word, address, mnemonic, true, $"{name} {A64Tables.Prefetch(rt)}, {addressText}", [new Immediate((ulong)rt), memory]);
    return Make(word, address, mnemonic, access.Is64, $"{name} {Name(rt, access.Is64)}, {addressText}",
      ImmutableArray.Create<A64Operand>(Reg(rt, access.Is64, RegisterRole.Zero), memory));
  }

  // [xn], [xn, #off], [xn, #off]!, [xn], #off
  private static string Address(int rn, long offset, AddressMode mode) {
    var basis = Name(rn, true, true);
    return mode switch {
      AddressMode.PreIndex => $"[{basis}, #{offset}]!",
      AddressMode.PostIndex => $"[{basis}], #{offset}",
      _ => offset == 0 ? $"[{basis}]" : $"[{basis}, #{offset}]"
    };
  }

}
