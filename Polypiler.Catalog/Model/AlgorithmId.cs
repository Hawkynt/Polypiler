using System;
using System.Collections.Immutable;

namespace Polypiler.Catalog;

/// <summary>
/// The stable identity of an algorithm in the catalogue (#291): 2 to 8 segments joined by <c>.</c>, each a lower-case
/// letter followed by lower-case letters, digits and <c>-</c>, at most 128 characters in all. IDs compare ordinally.
/// </summary>
public readonly record struct AlgorithmId : IComparable<AlgorithmId> {

  /// <summary>The fewest segments an ID has.</summary>
  public const int MinSegments = 2;

  /// <summary>The most segments an ID has.</summary>
  public const int MaxSegments = 8;

  /// <summary>The most characters an ID has.</summary>
  public const int MaxLength = 128;

  private static readonly System.Buffers.SearchValues<char> _tail = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-");

  private readonly string? _value;

  private AlgorithmId(string value) => this._value = value;

  /// <summary>The ID as written, <c>checksum.adler32</c>; empty for the default value.</summary>
  public string Value => this._value ?? "";

  /// <summary>The segments.</summary>
  public ImmutableArray<string> Segments => this._value is null ? [] : [.. this._value.Split('.')];

  /// <summary>The last segment, <c>adler32</c>.</summary>
  public string Name => this.Value[(this.Value.LastIndexOf('.') + 1)..];

  /// <summary>Every segment but the last, <c>checksum</c>.</summary>
  public string Category => this.Value.LastIndexOf('.') is var dot and >= 0 ? this.Value[..dot] : "";

  /// <summary>Reads an ID.</summary>
  /// <param name="text">The text.</param>
  /// <param name="id">The ID, or the default value when the text is none.</param>
  /// <returns>Whether the text follows the grammar.</returns>
  public static bool TryParse(string? text, out AlgorithmId id) {
    id = default;
    if (text is null || text.Length > MaxLength)
      return false;

    var segments = text.Split('.');
    if (segments.Length is < MinSegments or > MaxSegments)
      return false;
    foreach (var segment in segments)
      if (segment.Length == 0 || segment[0] is < 'a' or > 'z' || segment.AsSpan(1).ContainsAnyExcept(_tail))
        return false;

    id = new(text);
    return true;
  }

  /// <summary>Reads an ID that must follow the grammar.</summary>
  /// <param name="text">The text.</param>
  /// <returns>The ID.</returns>
  /// <exception cref="FormatException">The text does not follow the grammar.</exception>
  public static AlgorithmId Parse(string text)
    => TryParse(text, out var id) ? id : throw new FormatException($"'{text}' is no algorithm ID: 2 to 8 segments of [a-z][a-z0-9-]* joined by '.', at most {MaxLength} characters");

  /// <inheritdoc/>
  public int CompareTo(AlgorithmId other) => string.CompareOrdinal(this.Value, other.Value);

  /// <inheritdoc/>
  public bool Equals(AlgorithmId other) => string.Equals(this.Value, other.Value, StringComparison.Ordinal);

  /// <inheritdoc/>
  public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(this.Value);

  /// <inheritdoc/>
  public override string ToString() => this.Value;

}
