using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Polypiler.Core.IR.Strings;

/// <summary>
/// A value of a string type <c>string&lt;enc&gt;</c> as the interpreter carries it and as it crosses the
/// boundary of <see cref="IrInterpreter"/>: the encoding and the code units, never a .NET
/// <see cref="string"/>, so that no UTF-16 meaning leaks into a UTF-8 or a Latin-1 result. Two values are
/// equal when encoding and code units are.
/// </summary>
public sealed class IrText : IEquatable<IrText> {

  /// <summary>A string of an encoding.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <param name="units">The code units, each within the encoding's unit.</param>
  /// <exception cref="ArgumentException">A unit is wider than the encoding's code unit.</exception>
  public IrText(TextEncoding encoding, IEnumerable<ushort> units) {
    this.Encoding = encoding;
    this.Units = [.. units];
    if (encoding != TextEncoding.Utf16Le && this.Units.Any(unit => unit > 0xFF))
      throw new ArgumentException($"A code unit of {TextEncodings.Name(encoding)} has 8 bits.", nameof(units));
  }

  /// <summary>The well-formed string of a .NET text in an encoding, scalar by scalar.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <param name="text">The text, whose surrogates are paired.</param>
  /// <returns>The value.</returns>
  /// <exception cref="ArgumentException">The text has a lone surrogate or a scalar the encoding cannot hold.</exception>
  public static IrText Of(TextEncoding encoding, string text) {
    ArgumentNullException.ThrowIfNull(text);
    var scalars = new List<int>();
    for (var index = 0; index < text.Length; index += char.IsSurrogatePair(text, index) ? 2 : 1)
      scalars.Add(char.IsSurrogate(text[index]) && !char.IsSurrogatePair(text, index) ? -1 : char.ConvertToUtf32(text, index));

    return new(encoding, Utf.Encode(encoding, scalars));
  }

  /// <summary>The encoding.</summary>
  public TextEncoding Encoding { get; }

  /// <summary>The code units.</summary>
  public ImmutableArray<ushort> Units { get; }

  /// <summary>Whether the units are a well-formed string of the encoding.</summary>
  public bool IsWellFormed => Utf.IsWellFormed(this.Encoding, this.Units);

  /// <summary>The scalars, each ill-formed subpart as U+FFFD.</summary>
  public IEnumerable<int> Scalars => Utf.Segments(this.Encoding, this.Units).Select(segment => segment.Scalar);

  /// <inheritdoc />
  public bool Equals(IrText? other) => other is not null && this.Encoding == other.Encoding && this.Units.SequenceEqual(other.Units);

  /// <inheritdoc />
  public override bool Equals(object? obj) => this.Equals(obj as IrText);

  /// <inheritdoc />
  public override int GetHashCode() {
    var hash = new HashCode();
    hash.Add(this.Encoding);
    foreach (var unit in this.Units)
      hash.Add(unit);

    return hash.ToHashCode();
  }

  /// <summary>The encoding and the units in hexadecimal: <c>utf8[6E C3 A9]</c>.</summary>
  public override string ToString() => $"{TextEncodings.Name(this.Encoding)}[{string.Join(" ", this.Units.Select(unit => unit.ToString(this.Encoding == TextEncoding.Utf16Le ? "X4" : "X2", System.Globalization.CultureInfo.InvariantCulture)))}]";

}
