using Polypiler.Core.Frontends.Go.Ast;

namespace Polypiler.Core.Frontends.Go.Syntax;

/// <summary>
/// The checks go/parser (BSD-3-Clause, see <c>THIRD-PARTY-NOTICE.Go.txt</c>) makes on a construct it
/// has parsed, with its messages: what the grammar accepts as an expression or a simple statement but
/// Go allows only in one form - the call of a <c>go</c> or <c>defer</c>, the condition of a control
/// clause, the guard of a type switch. The parser runs each check where go/parser makes it, so that
/// the first error is go/parser's first.
/// </summary>
internal static class GoSyntaxCheck {

  private static GoNode Unparen(GoNode x) => x.Is("ParenExpr") ? Unparen(x.Node("X")!) : x;

  /// <summary>The expression of a <c>go</c> or <c>defer</c>: a call, not parenthesized (go/parser's <c>parseCallExpr</c>).</summary>
  /// <param name="x">The expression.</param>
  /// <param name="keyword">The statement's keyword.</param>
  /// <param name="end">The offset just after the token after the expression, where go/parser reports a missing call.</param>
  public static GoNode Call(GoNode x, string keyword, int end) {
    if (!ReferenceEquals(Unparen(x), x))
      throw new GoSyntaxException(x.Offset, $"expression in {keyword} must not be parenthesized");

    if (!x.Is("CallExpr"))
      throw new GoSyntaxException(end, $"expression in {keyword} must be function call");

    return x;
  }

  /// <summary>The expression of a statement where an expression is wanted: a condition or a switch tag (go/parser's <c>makeExpr</c>).</summary>
  /// <param name="statement">The statement, or <see langword="null"/>.</param>
  /// <param name="want">What is wanted, for the message.</param>
  public static GoNode? MakeExpr(GoNode? statement, string want) {
    if (statement is null)
      return null;

    if (statement.Is("ExprStmt"))
      return statement.Node("X");

    var found = statement.Is("AssignStmt") ? "assignment" : "simple statement";
    throw new GoSyntaxException(statement.Offset, $"expected {want}, found {found} (missing parentheses around composite literal?)");
  }

  private static bool IsTypeSwitchAssert(GoNode x) => x.Is("TypeAssertExpr") && x.Node("Type") is null;

  /// <summary>Whether the statement of a switch header is a type switch guard; a guard assigned with <c>=</c> is an error (go/parser's <c>isTypeSwitchGuard</c>).</summary>
  /// <param name="statement">The statement, or <see langword="null"/>.</param>
  public static bool IsTypeSwitchGuard(GoNode? statement) {
    switch (statement?.Kind) {
      case "ExprStmt":
        return IsTypeSwitchAssert(statement.Node("X")!);
      case "AssignStmt":
        if (statement.Nodes("Lhs").Count == 1 && statement.Nodes("Rhs").Count == 1 && IsTypeSwitchAssert(statement.Nodes("Rhs")[0])) {
          switch (statement.Text("Tok")) {
            case "=":
              throw new GoSyntaxException(statement.Nodes("Lhs")[0].Offset, "expected ':=', found '='");
            case ":=":
              return true;
          }
        }

        return false;
      default:
        return false;
    }
  }

}
