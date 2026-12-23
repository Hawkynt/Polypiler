using System;
using System.Diagnostics.CodeAnalysis;

namespace Polypiler.Catalog.Naming;

/// <summary>The four forms of a <see cref="Selector"/>.</summary>
public enum SelectorForm {

  /// <summary><c>a.b.c</c>: the entry of that ID, else every entry below the namespace <c>a.b.c</c>.</summary>
  Name,

  /// <summary><c>a.b.*</c>: the entries exactly one segment below <c>a.b</c>.</summary>
  Children,

  /// <summary><c>a.b.**</c>: every entry below <c>a.b</c>, at any depth.</summary>
  Descendants,

  /// <summary><c>*</c>: every entry.</summary>
  All

}

/// <summary>
/// What a user names to take part of the catalogue (#601): <c>selector = id | id ".*" | id ".**" | "*"</c>, where
/// <c>id</c> is 1 to <see cref="AlgorithmId.MaxSegments"/> segments of <see cref="AlgorithmId"/>'s grammar, at most
/// <see cref="AlgorithmId.MaxLength"/> characters. Nothing is lower-cased or trimmed: <c>A.b</c> is not a selector.
/// </summary>
public readonly record struct Selector {

  private readonly string? _text;
  private readonly string? _path;

  private Selector(string text, string path, SelectorForm form) {
    this._text = text;
    this._path = path;
    this.Form = form;
  }

  /// <summary>The selector as written; empty for the default value.</summary>
  public string Text => this._text ?? "";

  /// <summary>The ID or namespace it names, without the wildcard; empty for <c>*</c>.</summary>
  public string Path => this._path ?? "";

  /// <summary>The form.</summary>
  public SelectorForm Form { get; }

  /// <summary>Reads a selector.</summary>
  /// <param name="text">The text.</param>
  /// <param name="selector">The selector, or the default value.</param>
  /// <returns>Whether the text follows the grammar.</returns>
  public static bool TryParse([NotNullWhen(true)] string? text, out Selector selector) => TryParse(text, out selector, out _);

  /// <summary>Reads a selector and says why a text is not one.</summary>
  /// <param name="text">The text.</param>
  /// <param name="selector">The selector, or the default value.</param>
  /// <param name="reason">Why the text is no selector, or <see langword="null"/>.</param>
  /// <returns>Whether the text follows the grammar.</returns>
  public static bool TryParse([NotNullWhen(true)] string? text, out Selector selector, [NotNullWhen(false)] out string? reason) {
    selector = default;
    reason = Problem(text, out var path, out var form);
    if (reason is not null)
      return false;

    selector = new(text!, path, form);
    return true;
  }

  /// <inheritdoc/>
  public override string ToString() => this.Text;

  private static string? Problem(string? text, out string path, out SelectorForm form) {
    path = "";
    form = SelectorForm.All;
    if (string.IsNullOrEmpty(text))
      return "it is empty";
    if (text == "*")
      return null;
    if (text.Length > AlgorithmId.MaxLength)
      return $"it is longer than {AlgorithmId.MaxLength} characters";

    (path, form) = text.EndsWith(".**", StringComparison.Ordinal) ? (text[..^3], SelectorForm.Descendants)
      : text.EndsWith(".*", StringComparison.Ordinal) ? (text[..^2], SelectorForm.Children)
      : (text, SelectorForm.Name);
    var segments = path.Split('.');
    if (segments.Length > AlgorithmId.MaxSegments)
      return $"it has more than {AlgorithmId.MaxSegments} segments";

    for (var index = 0; index < segments.Length; ++index) {
      var segment = segments[index];
      if (segment.Length == 0)
        return $"segment {index + 1} is empty";
      if (segment.Contains('*'))
        return "'*' stands alone or ends the selector as '.*' or '.**'";
      if (segment[0] is < 'a' or > 'z' || segment.AsSpan(1).ContainsAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789-"))
        return $"segment '{segment}' is not a lower-case letter followed by lower-case letters, digits and '-'";
    }

    return null;
  }

}
