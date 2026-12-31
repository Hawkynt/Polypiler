using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The variables a function writes and never reads (#3872). g++ warns of each with <c>-Wall -Wextra</c>, one that only
/// an operation on itself reads, <c>x &amp;= 31</c>, included; the backend declares them <c>[[maybe_unused]]</c>.
/// </summary>
internal static class CppUnread {

  /// <summary>The variables of a function that nothing but an assignment to themselves reads.</summary>
  /// <param name="body">The body of the function.</param>
  /// <param name="isInFrame">Whether a variable is a <c>std::array</c>, which has no destructor either.</param>
  public static HashSet<IrLocal> Of(IrBlock body, Func<IrLocal, bool> isInFrame) {
    var statements = IrBodies.Statements(body).Concat(body.Statements.SelectMany(IrTree.Nodes).SelectMany(Inner).SelectMany(IrBodies.Statements)).ToList();
    var unread = statements.OfType<IrDeclare>().Select(declare => declare.Local).Where(local => IsWarnedOf(local.Type) || isInFrame(local)).ToHashSet();
    if (unread.Count > 0)
      foreach (var statement in statements)
        unread.ExceptWith(IrTree.Expressions(statement).SelectMany(Reads).Where(read => read != WrittenBy(statement)));

    return unread;
  }

  /// <summary>Whether g++ warns of a variable of a type: one without a destructor.</summary>
  private static bool IsWarnedOf(IrType type) => type.Representation == IrType.Bool || type.Integral.IsNumeric || type.IsPointer || type.IsView;

  /// <summary>The blocks of statements an expression holds itself.</summary>
  private static IEnumerable<IrBlock> Inner(IrExpr node) => node switch {
    IrLambda lambda => [lambda.Body],
    IrBlockValue block => [block.Body],
    _ => []
  };

  /// <summary>The variables an expression reads, those of the statements it holds aside; what a lambda captures counts as read.</summary>
  private static IEnumerable<IrLocal> Reads(IrExpr expression) => expression switch {
    IrLocalRef reference => [reference.Local],
    IrLambda lambda => lambda.Captures,
    IrBind bind => Reads(bind.Value).Prepend(bind.Local),
    _ => IrTree.Operands(expression).SelectMany(Reads)
  };

  /// <summary>The variable a statement is an assignment to and nothing else.</summary>
  private static IrLocal? WrittenBy(IrStmt statement) => statement switch {
    IrAssign assign => assign.Local,
    IrExprStmt { Expression: IrStep { Target: IrLocalRef target } } => target.Local,
    _ => null
  };

}
