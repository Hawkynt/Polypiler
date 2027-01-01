namespace Polypiler.Core.Types;

/// <summary>
/// A family of types the registry resolves by pattern rather than by listing its instances, such as
/// <c>u&lt;N&gt;</c>: it makes the descriptor of a spelling only when the spelling is asked for.
/// </summary>
public interface ITypeFamilyParser {

  /// <summary>The pattern of the family's spellings, for people: <c>u&lt;N&gt;, i&lt;N&gt;</c>.</summary>
  string Pattern { get; }

  /// <summary>The descriptor a spelling names, or <see langword="null"/> when the spelling is none of the family's.</summary>
  /// <param name="spelling">The spelling, exactly as given.</param>
  /// <returns>The descriptor, whose identity is the spelling, or <see langword="null"/>.</returns>
  TypeDescriptor? Parse(string spelling);

}
