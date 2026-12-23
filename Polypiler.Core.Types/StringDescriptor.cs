using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;

namespace Polypiler.Core.Types;

/// <summary>
/// A string type of the registry (#379): an immutable sequence of code units of an encoding,
/// <c>string&lt;utf8&gt;</c>, and, when its units need not be well formed (a C# string may hold a lone
/// surrogate), <c>string&lt;utf16le,unvalidated&gt;</c> - the registry's spelling of the IR's
/// <c>string&lt;utf16le&gt;[unvalidated]</c>, since a spelling has no brackets. <c>bytes</c> is no string.
/// </summary>
/// <param name="Encoding">The encoding: one of <see cref="Encodings"/>.</param>
/// <param name="Validated">Whether every value is well formed in the encoding.</param>
public sealed record StringDescriptor(string Encoding, bool Validated) {

  /// <summary>The parameter of a string type that names its encoding.</summary>
  public const string EncodingParameter = "encoding";

  /// <summary>The parameter of a string type that says whether its values are well formed: <c>true</c> or <c>false</c>.</summary>
  public const string ValidatedParameter = "validated";

  private const string Unvalidated = ",unvalidated";

  /// <summary>The encodings and the bits of their code units; others arrive with the transcoding of #899.</summary>
  private static readonly ImmutableDictionary<string, int> _units = ImmutableDictionary.CreateRange(StringComparer.Ordinal, new KeyValuePair<string, int>[] {
    new("ascii", 8), new("latin1", 8), new("utf8", 8), new("utf16le", 16)
  });

  /// <summary>The built-in encodings.</summary>
  public static IReadOnlyList<string> Encodings { get; } = ["ascii", "latin1", "utf8", "utf16le"];

  /// <summary>The bits of a code unit.</summary>
  /// <exception cref="InvalidOperationException">The encoding is none of <see cref="Encodings"/>.</exception>
  public int CodeUnitBits => _units.TryGetValue(this.Encoding, out var bits) ? bits : throw new InvalidOperationException($"'{this.Encoding}' is no encoding of a string.");

  /// <summary>The spelling: <c>string&lt;utf8&gt;</c> or <c>string&lt;utf16le,unvalidated&gt;</c>.</summary>
  public string Spelling => $"string<{this.Encoding}{(this.Validated ? "" : Unvalidated)}>";

  /// <summary>The string type a spelling names, or <see langword="null"/> when it names none.</summary>
  /// <param name="spelling">The spelling, exactly as <see cref="Spelling"/> writes it.</param>
  /// <returns>The descriptor, or <see langword="null"/>.</returns>
  public static StringDescriptor? Parse(string? spelling) {
    if (spelling is null || !spelling.StartsWith("string<", StringComparison.Ordinal) || !spelling.EndsWith('>'))
      return null;

    var inner = spelling["string<".Length..^1];
    var validated = !inner.EndsWith(Unvalidated, StringComparison.Ordinal);
    var encoding = validated ? inner : inner[..^Unvalidated.Length];
    return _units.ContainsKey(encoding) ? new(encoding, validated) : null;
  }

  /// <summary>
  /// What the bits of the type mean: the family <see cref="TypeFamily.EncodedText"/>, no fixed storage
  /// (a string has the length of its value), the alignment of a code unit, a byte order the encoding
  /// fixes, opaque to every operation but its own.
  /// </summary>
  /// <returns>The descriptor of the registry.</returns>
  public TypeDescriptor ToTypeDescriptor() => new(
    new(this.Spelling),
    TypeFamily.EncodedText,
    0,
    this.CodeUnitBits,
    false,
    ComputeClass.Opaque,
    ImmutableDictionary<string, string>.Empty
      .Add(EncodingParameter, this.Encoding)
      .Add(ValidatedParameter, this.Validated ? "true" : "false"));

  /// <summary>The string type of a descriptor of the registry, or <see langword="null"/> when it is none.</summary>
  /// <param name="descriptor">The descriptor.</param>
  /// <returns>The string type, or <see langword="null"/>.</returns>
  public static StringDescriptor? Of(TypeDescriptor descriptor) {
    ArgumentNullException.ThrowIfNull(descriptor);
    return descriptor.Family == TypeFamily.EncodedText ? Parse(descriptor.Id.Spelling) : null;
  }

  /// <inheritdoc />
  public override string ToString() => this.Spelling;

}

/// <summary>The family of the string types, <c>string&lt;enc&gt;</c> and <c>string&lt;enc,unvalidated&gt;</c> for every encoding of <see cref="StringDescriptor.Encodings"/>.</summary>
public sealed class StringFamily : ITypeFamilyParser {

  /// <summary>The one instance.</summary>
  public static StringFamily Instance { get; } = new();

  private StringFamily() { }

  /// <inheritdoc />
  public string Pattern => "string<enc>, string<enc,unvalidated>";

  /// <inheritdoc />
  public TypeDescriptor? Parse(string spelling) => StringDescriptor.Parse(spelling)?.ToTypeDescriptor();

}
