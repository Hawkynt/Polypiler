using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Tests.Architecture;

/// <summary>
/// Finds the attribute arguments of C# sources whose string holds an unpaired surrogate (#3824). An attribute
/// stores its strings as UTF-8 (ECMA-335 II.23.3, SerString), which cannot hold one, so the test would run
/// with U+FFFD instead of what its source shows.
/// </summary>
internal static partial class AttributeText {

  /// <summary>A constant string of the sources: the type it is in, its name and its value.</summary>
  private sealed record Constant(string Type, string Name, ExpressionSyntax Value);

  /// <summary>An escape of a surrogate, in each of the forms C# has.</summary>
  [GeneratedRegex(@"\\(?:u|x|U0000)[dD][89a-fA-F][0-9a-fA-F]{2}")]
  private static partial Regex SurrogateEscape();

  /// <summary>Checks sources, given by path and text.</summary>
  /// <returns>One line per attribute argument at fault: its path, its line and what to do.</returns>
  public static IReadOnlyList<string> Problems(IReadOnlyList<(string Path, string Text)> sources) {
    var suspects = sources.Where(source => SurrogateEscape().IsMatch(source.Text) || HasUnpaired(source.Text)).ToHashSet();
    var roots = new Dictionary<string, SyntaxNode>(StringComparer.Ordinal);
    var constants = new List<Constant>();
    var names = new HashSet<string>(StringComparer.Ordinal);

    // A source without an escape is at fault only when it names a constant that holds one, directly or through another.
    while (suspects.Count > 0) {
      var read = suspects.AsParallel().Select(source => (source.Path, Root: CSharpSyntaxTree.ParseText(source.Text, path: source.Path).GetRoot())).ToList();
      foreach (var (path, root) in read) {
        roots[path] = root;
        constants.AddRange(Constants(root));
      }

      var found = constants.Where(constant => HasUnpaired(Text(constant.Value, constants, []))).Select(constant => constant.Name).Where(names.Add).ToList();
      if (found.Count == 0)
        break;

      var named = new Regex($@"\b(?:{string.Join('|', found.Select(Regex.Escape))})\b");
      suspects = [.. sources.Where(source => !roots.ContainsKey(source.Path) && named.IsMatch(source.Text))];
    }

    return [.. from root in roots.OrderBy(root => root.Key, StringComparer.Ordinal)
               from argument in root.Value.DescendantNodes().OfType<AttributeArgumentSyntax>()
               from text in Texts(argument.Expression)
               where HasUnpaired(Text(text, constants, []))
               select $"{root.Key}:{text.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: an attribute argument holds an unpaired surrogate, which reaches the test as U+FFFD; use [TestCaseSource] of a static field"];
  }

  /// <summary>Whether a text holds a surrogate that is not part of a pair.</summary>
  private static bool HasUnpaired(string? text) {
    for (var i = 0; i < text?.Length; ++i)
      if (char.IsSurrogate(text[i]) && (i + 1 == text.Length || !char.IsSurrogatePair(text[i], text[++i])))
        return true;

    return false;
  }

  private static IEnumerable<Constant> Constants(SyntaxNode root)
    => from field in root.DescendantNodes().OfType<FieldDeclarationSyntax>()
       where field.Modifiers.Any(SyntaxKind.ConstKeyword)
       from variable in field.Declaration.Variables
       where variable.Initializer is not null
       select new Constant(field.FirstAncestorOrSelf<TypeDeclarationSyntax>()!.Identifier.ValueText, variable.Identifier.ValueText, variable.Initializer!.Value);

  /// <summary>The expressions of an argument that may be strings: itself, or the elements of an array.</summary>
  private static IEnumerable<ExpressionSyntax> Texts(ExpressionSyntax expression) => expression switch {
    ArrayCreationExpressionSyntax { Initializer: { } elements } => elements.Expressions.SelectMany(Texts),
    ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions.SelectMany(Texts),
    CollectionExpressionSyntax collection => collection.Elements.OfType<ExpressionElementSyntax>().SelectMany(element => Texts(element.Expression)),
    _ => [expression],
  };

  /// <summary>
  /// The value of a constant string expression, or <see langword="null"/> for one that is no string or is not known;
  /// an unknown part of a longer string counts as a character that is no surrogate.
  /// </summary>
  private static string? Text(ExpressionSyntax expression, IReadOnlyList<Constant> constants, IReadOnlyList<Constant> open) {
    switch (expression) {
      case LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal:
        return literal.Token.ValueText;
      case ParenthesizedExpressionSyntax inner:
        return Text(inner.Expression, constants, open);
      case CastExpressionSyntax cast:
        return Text(cast.Expression, constants, open);
      case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } sum:
        return (Text(sum.Left, constants, open), Text(sum.Right, constants, open)) is (null, null) ? null : Part(sum.Left) + Part(sum.Right);
      case InterpolatedStringExpressionSyntax interpolated:
        return string.Concat(interpolated.Contents.Select(content => content is InterpolationSyntax hole ? Part(hole.Expression) : ((InterpolatedStringTextSyntax)content).TextToken.ValueText));
      case IdentifierNameSyntax name:
        return Named(name.Identifier.ValueText, [.. name.Ancestors().OfType<TypeDeclarationSyntax>().Select(type => type.Identifier.ValueText)], true);
      case MemberAccessExpressionSyntax member:
        return Named(member.Name.Identifier.ValueText, [member.Expression.ToString().Split('.')[^1]], false);
      default:
        return null;
    }

    string Part(ExpressionSyntax part) => Text(part, constants, open) ?? "?";

    // The nearest of the types that has the constant; else, for a bare name, one a base type or a using brings in.
    string? Named(string name, IReadOnlyList<string> types, bool imported) {
      var candidates = constants.Where(constant => constant.Name == name && !open.Contains(constant)).ToList();
      var constant = types.Select(type => candidates.Find(candidate => candidate.Type == type)).FirstOrDefault(candidate => candidate is not null) ?? (imported ? candidates.FirstOrDefault() : null);
      return constant is null ? null : Text(constant.Value, constants, [.. open, constant]);
    }
  }

}
