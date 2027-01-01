using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helpers of the views (#2950). A view is a Go slice, whose own operations are no exact form of the
/// IR's: a slice expression reaches up to the capacity and not the length, <c>copy</c> moves what fits,
/// <c>==</c> on elements tells a NaN from a NaN. One helper per element type, as the others are; each is
/// small enough for Go to inline.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The text of the panic of the trap of an argument out of range.</summary>
  public const string ArgumentOutOfRange = "argument out of range";

  /// <summary>The name of the helper of the part of a slice from a start on, to its end or of a length.</summary>
  public static string Slice(IrType element, bool toEnd) => (toEnd ? "plySliceFrom" : "plySlice") + Title(element);

  /// <summary>The name of the helper that copies a slice to the start of another, which panics or says so where that one is shorter.</summary>
  public static string Copy(IrType element, bool attempt) => (attempt ? "plyTryCopy" : "plyCopy") + Title(element);

  /// <summary>The name of the helper that stores a value in every element of a slice.</summary>
  public static string Fill(IrType element) => "plyFill" + Title(element);

  /// <summary>The name of the helper that compares two slices, a NaN equal to a NaN.</summary>
  public static string SlicesEqual(IrType element) => "plySlicesEqual" + Title(element);

  /// <summary>The name of the helper that reads the bytes of a slice as elements of another type, the lowest first.</summary>
  public static string Reinterpret(IrType from, IrType to) => "plyView" + Title(from) + "As" + Title(to);

  /// <summary>The name of the helper that loads an unsigned integer from a slice of bytes.</summary>
  public static string Load(IrType type, bool little) => "plyLoad" + (little ? "Little" : "Big") + Title(type);

  /// <summary>The name of the helper that stores an unsigned integer into a slice of bytes.</summary>
  public static string Store(IrType type, bool little) => "plyStore" + (little ? "Little" : "Big") + Title(type);

  /// <summary>The texts by name, made when the first is asked for: the element types are a field of another file of the class.</summary>
  private static readonly Lazy<Dictionary<string, string>> _views = new(() => Views().ToDictionary(helper => helper.Name, helper => helper.Text, StringComparer.Ordinal));

  private static IEnumerable<(string Name, string Text)> Views() {
    IrType[] elements = [.. Integers, IrType.F32, IrType.F64];
    foreach (var element in elements) {
      var t = GoName(element);
      yield return Helper(Slice(element, true), $"v []{t}, start int", $"[]{t}", ["if start < 0 || start > len(v) {", Outside, "}", "return v[start:]"]);
      yield return Helper(Slice(element, false), $"v []{t}, start, n int", $"[]{t}", ["if start < 0 || n < 0 || n > len(v)-start {", Outside, "}", "return v[start:start+n]"]);
      yield return Helper(Copy(element, false), $"source, target []{t}", "", ["if len(source) > len(target) {", Outside, "}", "copy(target, source)"]);
      yield return Helper(Copy(element, true), $"source, target []{t}", "bool", ["if len(source) > len(target) {", "\treturn false", "}", "copy(target, source)", "return true"]);
      yield return Helper(Fill(element), $"v []{t}, x {t}", "", ["for i := range v {", "\tv[i] = x", "}"]);
      yield return Helper(SlicesEqual(element), $"a, b []{t}", "bool", Equal(element));
      foreach (var to in elements.Where(to => to != element))
        yield return Helper(Reinterpret(element, to), $"v []{t}", $"[]{GoName(to)}", Reinterpreted(element, to));
    }

    foreach (var type in Integers.Where(type => type is { IsSigned: false, Size: > 1 }))
      foreach (var little in new[] { true, false }) {
        var t = GoName(type);
        var order = little ? "LittleEndian" : "BigEndian";
        string[] test = [$"if i < 0 || i > len(v)-{type.Size} {{", Outside, "}"];
        yield return Helper(Load(type, little), "v []uint8, i int", t, [.. test, $"return binary.{order}.{Title(type)}(v[i:])"]);
        yield return Helper(Store(type, little), $"v []uint8, i int, x {t}", "", [.. test, $"binary.{order}.Put{Title(type)}(v[i:], x)"]);
      }
  }

  private static string Outside => $"\tpanic(\"{ArgumentOutOfRange}\")";

  private static (string Name, string Text) Helper(string name, string parameters, string result, IEnumerable<string> lines)
    => (name, Body(name, parameters, result, lines));

  /// <summary>The comparison of two slices; Go compares the bytes of two strings at once and makes no copy for it.</summary>
  private static IEnumerable<string> Equal(IrType element) {
    if (element == IrType.U8)
      return ["return string(a) == string(b)"];

    return [
      "if len(a) != len(b) {", "\treturn false", "}",
      "for i, x := range a {",
      element.IsFloat ? "\tif y := b[i]; x != y && (x == x || y == y) {" : "\tif x != b[i] {",
      "\t\treturn false", "\t}", "}", "return true"
    ];
  }

  /// <summary>The elements of a slice as bytes, the lowest first, and these as elements of another type: a copy, the same on every host.</summary>
  private static IEnumerable<string> Reinterpreted(IrType from, IrType to) {
    var bytes = "v";
    if (from != IrType.U8) {
      bytes = "b";
      yield return $"b := make([]uint8, len(v){Times(from)})";
      yield return "for i, x := range v {";
      yield return from.Size == 1 ? "\tb[i] = uint8(x)" : $"\tbinary.LittleEndian.PutUint{8 * from.Size}(b[i{Times(from)}:], {Pattern(from, "x")})";
      yield return "}";
    }

    if (to == IrType.U8) {
      yield return $"return {bytes}";
      yield break;
    }

    yield return $"r := make([]{GoName(to)}, len({bytes}){(to.Size == 1 ? "" : "/" + to.Size)})";
    yield return "for i := range r {";
    yield return "\tr[i] = " + (to.Size == 1 ? $"{GoName(to)}({bytes}[i])" : OfPattern(to, $"binary.LittleEndian.Uint{8 * to.Size}({bytes}[i{Times(to)}:])"));
    yield return "}";
    yield return "return r";
  }

  private static string Times(IrType type) => type.Size == 1 ? "" : "*" + type.Size;

  /// <summary>The bits of a value as the unsigned integer of its width.</summary>
  private static string Pattern(IrType type, string value) => type switch {
    { IsFloat: true } => $"math.Float{8 * type.Size}bits({value})",
    { IsSigned: true } => $"uint{type.Bits}({value})",
    _ => value
  };

  /// <summary>The value of a type that has the bits of an unsigned integer.</summary>
  private static string OfPattern(IrType type, string bits) => type switch {
    { IsFloat: true } => $"math.Float{8 * type.Size}frombits({bits})",
    { IsSigned: true } => $"{GoName(type)}({bits})",
    _ => bits
  };

}
