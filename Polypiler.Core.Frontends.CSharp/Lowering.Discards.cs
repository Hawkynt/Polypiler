using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The assignment to a discard, <c>_ = value</c> (#2963): the value is evaluated for what evaluating it
/// does and stored nowhere. A variable called <c>_</c> is no discard; it is assigned like any other.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Lowers <c>_ = value</c>; <see langword="false"/> for any other assignment.</summary>
  private bool Discard(AssignmentExpressionSyntax assignment, List<IrStmt> into) {
    if (!assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) || !this.IsDiscard(assignment.Left))
      return false;

    // A table of the module may stand here, where no second name for it is made.
    var value = assignment.Right is IdentifierNameSyntax or MemberAccessExpressionSyntax
      ? this.Read(assignment.Right)
      : this.Initialized(assignment.Right, into).Value;
    if (!IsMereRead(value))
      into.Add(new IrExprStmt(value));

    return true;
  }

  /// <summary>
  /// Whether evaluating a value does nothing: it neither changes anything nor traps. A variable of the
  /// module, one passed by reference and a field of a struct are read without either as well.
  /// </summary>
  private static bool IsMereRead(IrExpr value)
    => value is IrGlobalRef or IrRefLoad or IrConstRef or IrStrConst || (value is IrFieldLoad { Target: { Type.IsStruct: true } target } && IsMereRead(target)) || IrPurity.IsPure(value);

}
