using System;

namespace Polypiler.Core.Types;

/// <summary>
/// The identity of a semantic type: its canonical spelling, such as <c>u32</c> or <c>exception</c>
/// (#133, PRD §5.3). Two types are the same exactly when their identities are equal, compared
/// ordinally; neither a size nor a language's name for a type is an identity.
/// </summary>
/// <param name="Spelling">The canonical spelling.</param>
public readonly record struct TypeId(string Spelling) {

  /// <summary>
  /// Whether a text is a canonical spelling: not empty, of lower-case ASCII letters, digits and
  /// <c>. _ &lt; &gt; ,</c> only, and starting with a letter. Spellings are exact: <c>U32</c> and
  /// <c> u32</c> are not <c>u32</c>.
  /// </summary>
  /// <param name="text">The text.</param>
  /// <returns>Whether it is a canonical spelling.</returns>
  public static bool IsSpelling(string? text) {
    if (string.IsNullOrEmpty(text) || text[0] is < 'a' or > 'z')
      return false;

    foreach (var character in text)
      if (character is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '<' or '>' or ','))
        return false;

    return true;
  }

  /// <summary>The spelling.</summary>
  /// <returns>The spelling.</returns>
  public override string ToString() => this.Spelling ?? string.Empty;

  /// <summary>Ordinal equality of the spellings.</summary>
  /// <param name="other">The other identity.</param>
  /// <returns>Whether both name the same type.</returns>
  public bool Equals(TypeId other) => string.Equals(this.Spelling, other.Spelling, StringComparison.Ordinal);

  /// <inheritdoc />
  public override int GetHashCode() => this.Spelling is null ? 0 : StringComparer.Ordinal.GetHashCode(this.Spelling);

}
