using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// <c>Array(n)</c> and <c>Array(a, b, …)</c> called as a function (#2638): ECMA-262 §23.1.1.1 makes a new Array as
/// <c>new Array(…)</c> does, so the call is that construction before the file is bound. A file that declares a name
/// <c>Array</c> of its own keeps its calls as they are.
/// </summary>
internal sealed class ArrayCalls : PositionedRewriter {

  /// <summary>The program with every call of <c>Array</c> as a construction.</summary>
  /// <param name="program">The parsed file.</param>
  /// <returns>The program, rewritten where it calls <c>Array</c>.</returns>
  public static Program Rewrite(Program program) => Declares(program) ? program : (Program)new ArrayCalls().Visit(program)!;

  protected override object? VisitCallExpression(CallExpression node) {
    var visited = (CallExpression)base.VisitCallExpression(node)!;
    return visited is { Callee: Identifier { Name: "Array" }, Optional: false }
      ? new NewExpression(visited.Callee, visited.Arguments) { Range = visited.Range, Location = visited.Location }
      : visited;
  }

  /// <summary>Whether the file declares a name <c>Array</c>: a variable, a function, a class or a parameter.</summary>
  private static bool Declares(Node root) {
    var pending = new Stack<Node>([root]);
    while (pending.TryPop(out var node)) {
      var declared = node switch {
        VariableDeclarator { Id: Identifier name } => name,
        FunctionDeclaration { Id: { } name } => name,
        ClassDeclaration { Id: { } name } => name,
        _ => null
      };
      if (declared?.Name == "Array" || (node is IFunction function && function.Params.Any(parameter => parameter is Identifier { Name: "Array" })))
        return true;

      foreach (var child in node.ChildNodes)
        pending.Push(child);
    }

    return false;
  }
}
