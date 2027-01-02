using System;
using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>The kinds of PowerBASIC's values.</summary>
internal enum PbKind {
  Integer,
  Long,
  Quad,
  Byte,
  Word,
  Dword,
  Single,
  Double,
  Ext,
  /// <summary><c>FIX</c> (<c>@</c>): a decimal held in an <c>i64</c> scaled by ten to the power of <c>pbvFixDigits</c>.</summary>
  Fix,
  /// <summary><c>BCD</c> (<c>@@</c>): ten bytes that hold an <c>EXT</c>, as PB-Compiler's build holds them.</summary>
  Bcd,
  String,
  Fixed,
  Asciiz,
  Record
}

/// <summary>
/// A record of a <c>TYPE</c>: its fields by name and in order. The IR's structs hold no strings, and a
/// <c>TYPE</c> mostly holds fixed-length ones; so a variable of a record is one variable per field, and an
/// array of records one array per field, which copies as a value does.
/// </summary>
internal sealed class PbRecord(string name) {

  public string Name { get; } = name;

  public Dictionary<string, PbType> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);

  public List<(string Name, PbType Type)> Ordered { get; } = [];

  /// <summary>The array fields by name: each element of one is a field of its own, named like <c>v(1)</c>, among the others in order.</summary>
  public Dictionary<string, PbArrayField> Arrays { get; } = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The type of a <c>UNION</c>: a fixed-length string of its bytes that knows its fields, <see langword="null"/> for a <c>TYPE</c>.</summary>
  public PbType? Union { get; set; }

  /// <summary>The byte each field starts at: 0 for a field of a <c>UNION</c>, its place among the elements for an element of an array field.</summary>
  public Dictionary<string, int> Offsets { get; } = new(StringComparer.OrdinalIgnoreCase);

}

/// <summary>An array field of a record: its element type, its constant bounds, and the names of the fields of its elements, the first subscript fastest.</summary>
internal sealed record PbArrayField(PbType Element, IReadOnlyList<(long Lower, long Upper)> Bounds, IReadOnlyList<string> Elements);

/// <summary>
/// A PowerBASIC type and the IR type that holds it. A variable's type holds its kind in the IR type of
/// the kind (<c>INTEGER</c> an <c>i16</c>, <c>SINGLE</c> an <c>f32</c>); an intermediate value may be
/// held wider, as the x87 holds it: a <c>SINGLE</c> computed in an <c>f64</c>, an integer sum in an
/// <c>i32</c> or <c>i64</c>. <c>EXT</c> is held in an <c>f64</c> (the IR has no 80-bit type for it here).
/// </summary>
internal sealed record PbType(PbKind Kind, IrType Ir) {

  public static PbType Integer { get; } = new(PbKind.Integer, IrType.I16);
  public static PbType Long { get; } = new(PbKind.Long, IrType.I32);
  public static PbType Quad { get; } = new(PbKind.Quad, IrType.I64);
  public static PbType Byte { get; } = new(PbKind.Byte, IrType.U8);
  public static PbType Word { get; } = new(PbKind.Word, IrType.U16);
  public static PbType Dword { get; } = new(PbKind.Dword, IrType.U32);
  public static PbType Single { get; } = new(PbKind.Single, IrType.F32);
  public static PbType Double { get; } = new(PbKind.Double, IrType.F64);
  public static PbType Ext { get; } = new(PbKind.Ext, IrType.F64);
  public static PbType Fix { get; } = new(PbKind.Fix, IrType.I64);
  public static PbType Bcd { get; } = new(PbKind.Bcd, IrType.F64);
  public static PbType String { get; } = new(PbKind.String, IrType.String);

  /// <summary>A <c>SINGLE</c> value computed in double precision, as the x87 keeps it until it is stored.</summary>
  public static PbType WideSingle { get; } = new(PbKind.Single, IrType.F64);

  /// <summary>A fixed-length string of <paramref name="length"/> characters.</summary>
  public static PbType Fixed(int length) => new(PbKind.Fixed, IrType.String) { Length = length };

  /// <summary>An <c>ASCIIZ * n</c> string: the characters before its first NUL, at most <paramref name="length"/> - 1 of them, in <paramref name="length"/> bytes of a record.</summary>
  public static PbType Asciiz(int length) => new(PbKind.Asciiz, IrType.String) { Length = length };

  /// <summary>A record of a <c>TYPE</c>.</summary>
  public static PbType Of(PbRecord record) => new(PbKind.Record, IrType.Void) { Record = record };

  /// <summary>
  /// The real type PowerBASIC gives an integer sum, difference or product, whose value the x87 holds in full:
  /// <c>SINGLE</c> of two operands of two bytes, <c>DOUBLE</c> of wider ones. It decides how <c>PRINT</c> and
  /// <c>STR$</c> show the value; <see langword="null"/> for any other value.
  /// </summary>
  public PbKind? Shown { get; init; }

  /// <summary>Whether storing the value into a narrower integer raises error 6 when it does not fit: a product of <c>LONG</c>s under <c>$ERROR OVERFLOW</c>.</summary>
  public bool Traps { get; init; }

  /// <summary>The length of a fixed-length string, or the bytes of an <c>ASCIIZ</c> one.</summary>
  public int Length { get; init; }

  /// <summary>The record of a <c>TYPE</c>.</summary>
  public PbRecord? Record { get; init; }

  /// <summary>The <c>UNION</c> whose bytes a fixed-length string of this type holds, <see langword="null"/> for any other type.</summary>
  public PbRecord? Overlaid { get; init; }

  public bool IsInteger => this.Kind <= PbKind.Dword;

  public bool IsFloat => this.Kind is PbKind.Single or PbKind.Double or PbKind.Ext or PbKind.Bcd;

  public bool IsNumeric => this.IsInteger || this.IsFloat || this.Kind == PbKind.Fix;

  public bool IsString => this.Kind is PbKind.String or PbKind.Fixed or PbKind.Asciiz;

  /// <summary>Whether the string has a size of its own, which a variable passed by reference does not take on: <c>STRING * n</c> and <c>ASCIIZ * n</c>.</summary>
  public bool IsSized => this.Kind is PbKind.Fixed or PbKind.Asciiz;

  /// <summary>The type as a variable holds it: a wide intermediate in the IR type of its kind.</summary>
  public PbType Stored => this.Kind switch {
    PbKind.Integer => Integer,
    PbKind.Long => Long,
    PbKind.Quad => Quad,
    PbKind.Byte => Byte,
    PbKind.Word => Word,
    PbKind.Dword => Dword,
    PbKind.Single => Single,
    PbKind.Double => Double,
    PbKind.Ext => Ext,
    PbKind.Fix => Fix,
    PbKind.Bcd => Bcd,
    _ => this
  };

  /// <summary>The suffix that names the kind, which keys a variable among those of the same name.</summary>
  public string Suffix => this.Kind switch {
    PbKind.Integer => "%",
    PbKind.Long => "&",
    PbKind.Quad => "&&",
    PbKind.Byte => "?",
    PbKind.Word => "??",
    PbKind.Dword => "???",
    PbKind.Single => "!",
    PbKind.Double => "#",
    PbKind.Ext => "##",
    PbKind.Fix => "@",
    PbKind.Bcd => "@@",
    PbKind.String or PbKind.Fixed or PbKind.Asciiz => "$",
    _ => "." + this.Record!.Name
  };

  /// <summary>The type a suffix declares, or <see langword="null"/> for none; <c>@</c> for <c>FIX</c> and <c>@@</c> for <c>BCD</c>.</summary>
  public static PbType? OfSuffix(string suffix) => suffix switch {
    "%" => Integer,
    "&" => Long,
    "&&" => Quad,
    "?" => Byte,
    "??" => Word,
    "???" => Dword,
    "!" => Single,
    "#" => Double,
    "##" => Ext,
    "@" => Fix,
    "@@" => Bcd,
    "$" => String,
    _ => null
  };

  /// <summary>The type a keyword after <c>AS</c> names, or <see langword="null"/>.</summary>
  public static PbType? OfKeyword(string name) => name.ToUpperInvariant() switch {
    "INTEGER" => Integer,
    "LONG" => Long,
    "QUAD" => Quad,
    "BYTE" => Byte,
    "WORD" => Word,
    "DWORD" => Dword,
    "SINGLE" => Single,
    "DOUBLE" => Double,
    "EXT" => Ext,
    "FIX" => Fix,
    "BCD" => Bcd,
    "STRING" or "FLEX" => String,
    _ => null
  };

  /// <summary>The type a <c>DEFtype</c> statement names.</summary>
  public static PbType OfDefType(string statement) => statement switch {
    "DEFINT" => Integer,
    "DEFLNG" => Long,
    "DEFQUD" => Quad,
    "DEFBYT" => Byte,
    "DEFWRD" => Word,
    "DEFDWD" => Dword,
    "DEFDBL" => Double,
    "DEFEXT" => Ext,
    "DEFFIX" => Fix,
    "DEFBCD" => Bcd,
    "DEFSTR" or "DEFFLX" => String,
    _ => Single
  };

  public override string ToString() => this.Kind switch {
    PbKind.Fixed => this.Overlaid is { } union ? union.Name : $"STRING * {this.Length}",
    PbKind.Asciiz => $"ASCIIZ * {this.Length}",
    PbKind.Record => this.Record!.Name is var name && name.StartsWith(PbLowerer.NullableStem, StringComparison.Ordinal) ? name[PbLowerer.NullableStem.Length..] + "?" : name,
    _ => this.Kind.ToString().ToUpperInvariant()
  };

}
