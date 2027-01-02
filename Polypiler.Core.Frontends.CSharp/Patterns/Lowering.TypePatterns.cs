using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Patterns of the names of classes and interfaces, <c>x is A or B</c> and <c>x is not (A or B)</c>, as the filters of
/// exceptions list them (#4818): the type tests they are, from left to right. The object is evaluated once.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether a pattern asks for nothing but classes and interfaces, joined by <c>or</c>, <c>and</c>, <c>not</c> and parentheses.</summary>
  private bool IsTypePattern(PatternSyntax pattern) => pattern switch {
    ParenthesizedPatternSyntax parenthesized => this.IsTypePattern(parenthesized.Pattern),
    UnaryPatternSyntax negated => this.IsTypePattern(negated.Pattern),
    BinaryPatternSyntax both => this.IsTypePattern(both.Left) && this.IsTypePattern(both.Right),
    _ => this.PatternType(pattern) is not null
  };

  /// <summary>An object tested by a pattern <see cref="IsTypePattern"/> admits; it is copied when more than one test reads it and it is more than a variable.</summary>
  private IrExpr TypeTest(IsPatternExpressionSyntax test) {
    var value = this.ObjectValue(test.Expression);
    var (next, again) = IsJoined(test.Pattern) ? this.Bound(value) : (value, value);
    return Of(test.Pattern);

    IrExpr Of(PatternSyntax pattern) {
      switch (pattern) {
        case ParenthesizedPatternSyntax parenthesized:
          return Of(parenthesized.Pattern);
        case UnaryPatternSyntax negated:
          return Not(Of(negated.Pattern));
        case BinaryPatternSyntax both:
          var left = Of(both.Left);
          return new IrBinary(both.IsKind(SyntaxKind.AndPattern) ? IrBinaryOp.LogicalAnd : IrBinaryOp.LogicalOr, left, Of(both.Right));
        default:
          var tested = new IrTypeTest(next, this.PatternType(pattern)!);
          next = again;
          return tested;
      }
    }
  }

  /// <summary>Whether a pattern makes more than one test.</summary>
  private static bool IsJoined(PatternSyntax pattern) => pattern switch {
    ParenthesizedPatternSyntax parenthesized => IsJoined(parenthesized.Pattern),
    UnaryPatternSyntax negated => IsJoined(negated.Pattern),
    _ => pattern is BinaryPatternSyntax
  };

}
