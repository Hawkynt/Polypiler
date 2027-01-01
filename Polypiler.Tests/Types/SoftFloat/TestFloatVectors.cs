using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Types.SoftFloat;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Types.SoftFloat;

/// <summary>
/// The Berkeley TestFloat vectors under <c>tests/fixtures/types/halfquad/testfloat</c> (#384): one
/// gzip file per function, each line <c>mode operands… result flags</c> in testfloat_gen's hex, and
/// the check of one line against the software model. A NaN result matches any NaN, as TestFloat
/// compares them by default; a conversion to an integer that is invalid only compares the flags,
/// since its value is the implementation's.
/// </summary>
internal static class TestFloatVectors {

  /// <summary>The folder of the vectors.</summary>
  public static string Folder { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "types", "halfquad", "testfloat");

  /// <summary>The functions, one file each.</summary>
  public static IEnumerable<string> Functions => Directory.EnumerateFiles(Folder, "*.tv.gz")
    .Select(path => Path.GetFileName(path)[..^".tv.gz".Length])
    .Order(StringComparer.Ordinal);

  /// <summary>The lines of a function's file.</summary>
  /// <param name="function">The function, such as <c>f16_add</c>.</param>
  /// <returns>The lines.</returns>
  public static IEnumerable<string> Lines(string function) {
    using var stream = new GZipStream(File.OpenRead(Path.Combine(Folder, function + ".tv.gz")), CompressionMode.Decompress);
    using var reader = new StreamReader(stream);
    while (reader.ReadLine() is { } line)
      if (line.Length > 0)
        yield return line;
  }

  /// <summary>The format of a TestFloat type name.</summary>
  public static BinaryFloatFormat? Format(string name) => name switch {
    "f16" => Binary16Format.Instance,
    "f32" => IeeeBinaryFamily.Binary32,
    "f64" => IeeeBinaryFamily.Binary64,
    "f128" => Binary128Format.Instance,
    _ => null
  };

  /// <summary>The bits and signedness of a TestFloat integer type name.</summary>
  private static (int Bits, bool Signed) Integer(string name) => name switch {
    "i32" => (32, true),
    "i64" => (64, true),
    "ui32" => (32, false),
    _ => (64, false)
  };

  /// <summary>The rounding mode of a testfloat_gen option; <c>none</c> for a function that does not round.</summary>
  public static RoundingMode Mode(string option) => option switch {
    "rminMag" => RoundingMode.TowardZero,
    "rmin" => RoundingMode.Down,
    "rmax" => RoundingMode.Up,
    "rnear_maxMag" => RoundingMode.NearestAway,
    _ => RoundingMode.NearestEven
  };

  private static UInt128 Hex(string text) => UInt128.Parse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static BigInteger IntegerOf(string text, (int Bits, bool Signed) type) {
    var value = (BigInteger)Hex(text);
    return type.Signed && !(value >> (type.Bits - 1)).IsZero ? value - (BigInteger.One << type.Bits) : value;
  }

  /// <summary>Checks one line of a function's file.</summary>
  /// <param name="function">The function.</param>
  /// <param name="line">The line.</param>
  /// <returns><see langword="null"/> when the model agrees, else what differs.</returns>
  public static string? Check(string function, string line) {
    var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var context = new FloatContext(Mode(fields[0]));
    var operands = fields[1..^2];
    var (expected, expectedFlags) = (fields[^2], (FloatFlags)(int)Hex(fields[^1]));

    var parts = function.Split('_');
    UInt128? bits;
    FloatFlags flags;
    BinaryFloatFormat? resultFormat;
    if (parts is [var from, "to", var to]) {
      var source = Format(from);
      resultFormat = Format(to);
      if (source is not null && resultFormat is not null) {
        var result = FloatConversions.Convert(source, Hex(operands[0]), resultFormat, context);
        (bits, flags) = (result.Bits, result.Flags);
      } else if (source is null) {
        var result = resultFormat!.FromInteger(IntegerOf(operands[0], Integer(from)), context);
        (bits, flags) = (result.Bits, result.Flags);
      } else {
        var type = Integer(to);
        var integer = source.ToInteger(Hex(operands[0]), context.Mode, out flags);
        var (min, max) = type.Signed ? (-(BigInteger.One << (type.Bits - 1)), (BigInteger.One << (type.Bits - 1)) - 1) : (BigInteger.Zero, (BigInteger.One << type.Bits) - 1);
        if (integer is null || integer < min || integer > max)
          return expectedFlags == FloatFlags.Invalid ? null : $"{line}: invalid, expected flags {expectedFlags}";
        bits = (UInt128)(integer.Value < 0 ? integer.Value + (BigInteger.One << type.Bits) : integer.Value);
        return bits == IntegerOf(expected, (type.Bits, false)) && flags == expectedFlags ? null : $"{line}: got {(BigInteger)bits.Value:X} {flags}";
      }
    } else {
      var format = Format(parts[0])!;
      resultFormat = format;
      var a = Hex(operands[0]);
      var b = operands.Length > 1 ? Hex(operands[1]) : UInt128.Zero;
      FloatResult result;
      switch (parts[1]) {
        case "add": result = format.Add(a, b, context); break;
        case "sub": result = format.Subtract(a, b, context); break;
        case "mul": result = format.Multiply(a, b, context); break;
        case "div": result = format.Divide(a, b, context); break;
        case "rem": result = format.IeeeRemainder(a, b, context); break;
        case "sqrt": result = format.SquareRoot(a, context); break;
        case "mulAdd": result = format.MultiplyAdd(a, b, Hex(operands[2]), context); break;
        default: {
          var ordering = format.Compare(a, b, out flags);
          if (parts[1] != "eq" && ordering == FloatOrdering.Unordered)
            flags |= FloatFlags.Invalid;
          var truth = parts[1] switch {
            "eq" => ordering == FloatOrdering.Equal,
            "le" => ordering is FloatOrdering.Less or FloatOrdering.Equal,
            _ => ordering == FloatOrdering.Less
          };
          return (truth ? "1" : "0") == expected && flags == expectedFlags ? null : $"{line}: got {(truth ? 1 : 0)} {flags}";
        }
      }

      (bits, flags) = (result.Bits, result.Flags);
    }

    var want = Hex(expected);
    var same = bits == want || (resultFormat!.Decode(want).IsNaN && resultFormat.Decode(bits!.Value).IsNaN);
    return same && flags == expectedFlags ? null : $"{line}: got {bits!.Value:X} {flags} ({(int)flags:X2})";
  }

}
