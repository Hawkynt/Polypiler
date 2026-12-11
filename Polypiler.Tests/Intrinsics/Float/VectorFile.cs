using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Intrinsics.Float;

/// <summary>
/// What a vector says about the exact result: it lies strictly between two adjacent values of the
/// format, or it is a special value compared by its bits.
/// </summary>
internal enum VectorClass {

  /// <summary>The exact result lies strictly between <see cref="VectorRecord.Low"/> and <see cref="VectorRecord.High"/>.</summary>
  Inexact,

  /// <summary>The exact result is a finite, non-zero value of the format.</summary>
  Exact,

  /// <summary>The result is a NaN; any NaN matches.</summary>
  NaN,

  /// <summary>The result is a zero of the sign the bits give.</summary>
  SignedZero,

  /// <summary>The result is an infinity of the sign the bits give.</summary>
  Infinity

}

/// <summary>
/// One record of a vector file: the operands, the correctly rounded result, and for an inexact result
/// the value next to the exact one towards zero and the position of the exact result between it and
/// its neighbour away from zero.
/// </summary>
/// <param name="Group">The class of input the generator drew it from: core, domain, special, edge, reduction or worst.</param>
/// <param name="Operands">The bits of the operands; the integer operand of <c>rootn</c> as its value.</param>
/// <param name="Result">The bits of the correctly rounded result.</param>
/// <param name="Class">Inexact, or the kind of special value.</param>
/// <param name="Low">The bits of the neighbour towards zero; 0 unless inexact.</param>
/// <param name="Fraction">The position of the exact result above <paramref name="Low"/>, in (0, 1); 0 unless inexact.</param>
/// <param name="Line">The line in the file.</param>
internal sealed record VectorRecord(string Group, ulong[] Operands, ulong Result, VectorClass Class, ulong Low, double Fraction, int Line) {

  /// <summary>The bits of the neighbour of <see cref="Low"/> away from zero; 0 unless inexact.</summary>
  public ulong High => this.Class == VectorClass.Inexact ? this.Low + 1 : 0;

  /// <summary>Whether the record is compared by its bits rather than measured: every result but an inexact one.</summary>
  public bool IsSpecial => this.Class != VectorClass.Inexact;

  /// <summary>The operands as hexadecimal numbers.</summary>
  public string Input => string.Join(", ", this.Operands.Select(operand => "0x" + operand.ToString("X", CultureInfo.InvariantCulture)));

  /// <summary>The record as a failure message shows it.</summary>
  public override string ToString() => $"line {this.Line} ({this.Group}): {this.Input}";

}

/// <summary>Thrown when a vector file cannot be used: edited by hand, empty or malformed.</summary>
internal sealed class VectorFileException(string message) : Exception(message);

/// <summary>
/// A file of reference vectors of <c>tests/vectors/float</c>, <c>&lt;function&gt;.&lt;f32|f64&gt;.txt</c>,
/// checked against <c>generate/vectors.sha256</c> before it is read: a file edited by hand is refused.
/// </summary>
internal sealed class VectorFile {

  /// <summary>The name of the checksum file, in the folder <c>generate</c> next to the vector files.</summary>
  public const string ChecksumFile = "vectors.sha256";

  private VectorFile(string name, string function, IrType format, IReadOnlyList<VectorRecord> records) {
    this.Name = name;
    this.Function = function;
    this.Format = format;
    this.Records = records;
  }

  /// <summary>The folder of the committed vector files.</summary>
  public static string Folder { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "vectors", "float");

  /// <summary>The file name, such as <c>exp.f64.txt</c>.</summary>
  public string Name { get; }

  /// <summary>The function, such as <c>exp</c>.</summary>
  public string Function { get; }

  /// <summary><see cref="IrType.F32"/> or <see cref="IrType.F64"/>.</summary>
  public IrType Format { get; }

  /// <summary>The records in file order.</summary>
  public IReadOnlyList<VectorRecord> Records { get; }

  /// <summary>The committed file of a function in a format.</summary>
  /// <param name="function">The function, such as <c>sin</c>.</param>
  /// <param name="format"><see cref="IrType.F32"/> or <see cref="IrType.F64"/>.</param>
  /// <returns>The checked file.</returns>
  public static VectorFile Of(string function, IrType format) => Load(Path.Combine(Folder, $"{function}.{format}.txt"));

  /// <summary>Reads a vector file after checking it against the checksums of its folder.</summary>
  /// <param name="path">The file.</param>
  /// <returns>The file.</returns>
  /// <exception cref="VectorFileException">The checksum does not match, the file has no records, or a line is malformed.</exception>
  public static VectorFile Load(string path) {
    var name = Path.GetFileName(path);
    var parts = name.Split('.');
    if (parts.Length != 3 || parts[2] != "txt" || parts[1] is not ("f32" or "f64"))
      throw new VectorFileException($"'{name}' is not named <function>.<f32|f64>.txt");

    var format = parts[1] == "f64" ? IrType.F64 : IrType.F32;
    var bytes = File.ReadAllBytes(path);
    if (!Convert.ToHexStringLower(SHA256.HashData(bytes)).Equals(Checksum(path, name), StringComparison.Ordinal))
      throw new VectorFileException($"{ChecksumFile} mismatch for {name}");

    var records = Parse(System.Text.Encoding.UTF8.GetString(bytes), parts[0] == "rootn", name);
    if (records.Count == 0)
      throw new VectorFileException($"no vectors in {name}");

    return new(name, parts[0], format, records);
  }

  /// <summary>The checksum <c>generate/vectors.sha256</c> records for a file, or an empty string.</summary>
  private static string Checksum(string path, string name) {
    var list = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "generate", ChecksumFile);
    if (!File.Exists(list))
      return string.Empty;

    foreach (var line in File.ReadLines(list)) {
      var separator = line.IndexOf("  ", StringComparison.Ordinal);
      if (separator > 0 && line[(separator + 2)..] == "./" + name)
        return line[..separator];
    }

    return string.Empty;
  }

  private static List<VectorRecord> Parse(string text, bool integer, string name) {
    var records = new List<VectorRecord>();
    var number = 0;
    foreach (var raw in text.Split('\n')) {
      ++number;
      var line = raw.TrimEnd('\r');
      if (line.Length == 0 || line.StartsWith('#'))
        continue;

      var fields = line.Split(' ');
      var kind = Array.FindIndex(fields, field => field is "exact" or "nan" or "inexact");
      if (kind < 3 || (fields[kind] == "inexact" ? fields.Length != kind + 3 : fields.Length != kind + 1))
        throw new VectorFileException($"{name} line {number}: not '<class> <operands> <result> exact|nan|inexact [<lo> <frac>]'");

      var operands = fields[1..(kind - 1)].Select((field, index) => integer && index == 1 ? (ulong)long.Parse(field, CultureInfo.InvariantCulture) : Hex(field)).ToArray();
      var result = Hex(fields[kind - 1]);
      var inexact = fields[kind] == "inexact";
      records.Add(new(
        fields[0],
        operands,
        result,
        inexact ? VectorClass.Inexact : fields[kind] == "nan" ? VectorClass.NaN : Special(name.Contains(".f64.", StringComparison.Ordinal) ? IrType.F64 : IrType.F32, result),
        inexact ? Hex(fields[kind + 1]) : 0,
        inexact ? double.Parse(fields[kind + 2], CultureInfo.InvariantCulture) : 0,
        number));
    }

    return records;
  }

  /// <summary>The class of an exact result: a zero, an infinity, or a finite value.</summary>
  private static VectorClass Special(IrType format, ulong bits) {
    var magnitude = bits & ~UlpHarness.SignBit(format);
    return magnitude == 0 ? VectorClass.SignedZero : magnitude == UlpHarness.InfinityBits(format) ? VectorClass.Infinity : VectorClass.Exact;
  }

  private static ulong Hex(string text) => ulong.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

}
