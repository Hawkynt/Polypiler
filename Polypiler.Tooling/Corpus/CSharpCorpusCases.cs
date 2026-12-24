using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Verification.Generators;

namespace Polypiler.Tooling.Corpus;

/// <summary>A call every program makes.</summary>
/// <param name="Method">The method.</param>
/// <param name="Arguments">Its arguments as the case file writes them: hexadecimal bytes, <c>-</c> for none, and decimal numbers.</param>
/// <param name="Vector">The published value the call has, or <see langword="null"/> for a generated input.</param>
public sealed record CSharpCorpusCase(string Method, IReadOnlyList<string> Arguments, CSharpCorpusVector? Vector) {

  /// <summary>The line of the case file.</summary>
  public string Line => string.Join(' ', [this.Method, .. this.Arguments]);

  /// <summary>The call as a message names it, a long argument cut.</summary>
  public string Shown => $"{this.Method}({string.Join(", ", this.Arguments.Select(argument => argument.Length <= 40 ? argument : $"{argument[..32]}… {argument.Length / 2} bytes"))})";

}

/// <summary>
/// The inputs of an entry (#2886): the published ones, then generated ones that are the same on every
/// run and machine - byte sequences around the lengths where block, word and modulus loops change
/// course, and the edges of every integer type.
/// </summary>
public static class CSharpCorpusCases {

  /// <summary>How many values of an integer type wider than a byte a method is given.</summary>
  public const int Patterns = 64;

  private const ulong Seed = 2886;

  /// <summary>5552 is the longest run Adler-32 may add up before its sums need the modulus.</summary>
  private static readonly int[] _lengths = [0, 1, 2, 3, 4, 7, 8, 9, 15, 16, 17, 31, 32, 33, 63, 64, 65, 255, 256, 257, 1024, 5551, 5552, 5553, 65536];

  /// <summary>The lengths of the sequences of <c>0xFF</c>, which make every sum as large as it gets.</summary>
  private static readonly int[] _full = [1, 256, 5552, 5553, 65536];

  /// <summary>The cases of the methods of an entry, a method's published values first.</summary>
  /// <param name="entry">The entry.</param>
  /// <param name="methods">The signatures of its methods, in the order of the entry.</param>
  /// <exception cref="CorpusException">A published value does not fit its method (<c>PLY0026</c>).</exception>
  public static IReadOnlyList<CSharpCorpusCase> Of(CSharpCorpusEntry entry, IReadOnlyList<CSharpCorpusSignature> methods) {
    ArgumentNullException.ThrowIfNull(entry);
    ArgumentNullException.ThrowIfNull(methods);
    var cases = new List<CSharpCorpusCase>();
    foreach (var (method, signature) in entry.Methods.Zip(methods)) {
      cases.AddRange(method.Vectors.Select(vector => Published(entry, signature, vector)));
      var values = signature.Parameters.Select((type, index) => Values(type, Seed + (ulong)index)).ToList();
      for (var index = 0; index < values.Select(list => list.Count).DefaultIfEmpty(1).Max(); ++index)
        cases.Add(new(signature.Name, [.. values.Select(list => list[index % list.Count])], null));
    }

    return cases;
  }

  /// <summary>A number as the entry list writes it: decimal, or hexadecimal after <c>0x</c>; <see langword="null"/> for anything else.</summary>
  /// <param name="text">The text.</param>
  public static BigInteger? Number(string text) {
    ArgumentNullException.ThrowIfNull(text);
    return text.StartsWith("0x", StringComparison.Ordinal)
      ? BigInteger.TryParse("0" + text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hexadecimal) && text.Length > 2 ? hexadecimal : null
      : BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;
  }

  private static CSharpCorpusCase Published(CSharpCorpusEntry entry, CSharpCorpusSignature signature, CSharpCorpusVector vector) {
    CorpusException Problem(string reason) => CSharpCorpusList.Problem($"entry '{entry.Id}': a vector of {signature.Name} {reason}");

    if (vector.Arguments.Count != signature.Parameters.Count)
      throw Problem($"has {vector.Arguments.Count} arguments, the method takes {signature.Parameters.Count}");
    if (Number(vector.Expected) is null)
      throw Problem($"expects '{vector.Expected}', which is no number");

    var arguments = signature.Parameters.Zip(vector.Arguments, (type, text) => Argument(type, text) ?? throw Problem($"gives '{text}' for {type}")).ToList();
    return new(signature.Name, arguments, vector);
  }

  private static string? Argument(string type, string text) {
    if (type == CSharpCorpusSource.Span)
      return text.Length % 2 != 0 || !text.All(char.IsAsciiHexDigit) ? null : Bytes(Convert.FromHexString(text));

    var (bits, signed) = CSharpCorpusSource.Integers[type];
    var limit = BigInteger.One << (signed ? bits - 1 : bits);
    return Number(text) is { } number && number < limit && number >= (signed ? -limit : 0) ? number.ToString(CultureInfo.InvariantCulture) : null;
  }

  private static List<string> Values(string type, ulong seed) {
    if (type == CSharpCorpusSource.Span) {
      var random = new SeededRandom(seed);
      return [
        .. _lengths.Select(length => Bytes([.. Enumerable.Range(0, length).Select(_ => (byte)random.NextBits(8))])),
        .. _full.Select(length => Bytes([.. Enumerable.Repeat(byte.MaxValue, length)]))
      ];
    }

    var (bits, signed) = CSharpCorpusSource.Integers[type];
    var patterns = bits == 8 ? Enumerable.Range(0, 256).Select(value => (ulong)value) : BitPatterns.Sequence(bits, seed).Take(Patterns);
    return [.. patterns.Select(pattern => signed ? BitPatterns.AsSigned(pattern, bits).ToString(CultureInfo.InvariantCulture) : pattern.ToString(CultureInfo.InvariantCulture))];
  }

  private static string Bytes(byte[] data) => data.Length == 0 ? "-" : Convert.ToHexStringLower(data);

}
