using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// What a part outside of its text throws (#4481). The substring of the IR traps with an index out of range, .NET throws
/// <c>ArgumentOutOfRangeException</c>. A module with a handler that can tell the two apart takes the part by a function
/// that checks as .NET does; in any other the trap leaves the module, and the substring is the operation of the target.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>
  /// The substrings of .NET, in the subset of C# this frontend imports; the messages of .NET change with its version and are no
  /// part of the contract, as for the guards. This source has no handler, so that its own substrings are the operation.
  /// </summary>
  private const string TextPartSource = """
    public static class Parts {
      public static string TextFrom(string text, int start) {
        if (start < 0 || start > text.Length)
          throw new System.ArgumentOutOfRangeException();

        return text.Substring(start);
      }

      public static string TextPart(string text, int start, int length) {
        if (start < 0 || length < 0 || start > text.Length - length)
          throw new System.ArgumentOutOfRangeException();

        return text.Substring(start, length);
      }
    }
    """;

  private static readonly Lazy<IReadOnlyList<IrFunction>> _textPartFunctions = new(() => CSharpFrontend.Import("Parts.cs", TextPartSource).Module!.Functions);

  /// <summary>Whether a handler of the sources names an exception that tells a part outside of its text from an index outside of it.</summary>
  private readonly Lazy<bool> _tellsTextBounds = new(() => model.Compilation.SyntaxTrees.Any(tree => tree.GetRoot().DescendantNodes().OfType<CatchClauseSyntax>()
    .Any(handler => handler.DescendantNodes().OfType<IdentifierNameSyntax>()
      .Any(name => name.Identifier.ValueText is nameof(ArgumentOutOfRangeException) or nameof(ArgumentException) or nameof(IndexOutOfRangeException)))));

  /// <summary>The part of a text from a start, or from a start on of a length: <c>Substring</c>, and the range the compiler makes one of.</summary>
  private IrExpr TextPart(params IrExpr[] operands)
    => this._tellsTextBounds.Value
      ? new IrCall(this.Added(operands.Length == 2 ? "TextFrom" : "TextPart", _textPartFunctions.Value), IrType.String, operands)
      : Str(IrIntrinsicOp.StrSubstring, IrType.String, operands);

}
