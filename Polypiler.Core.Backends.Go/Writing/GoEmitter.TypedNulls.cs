using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // A constant null that is read through (#4124): what is left of a parameter every call gives null.
  // Go takes nil only where the place says its type, so that []uint8(nil)[i] builds and nil[i] does not.
  // Both panic where the IR traps.
  private sealed partial class Writer {

    /// <summary>The declarations with a <c>nil</c> converted to its type wherever Go asks for one, and the answer in place of <c>nil == nil</c>.</summary>
    private IReadOnlyList<GoDecl> TypedNulls(IReadOnlyList<GoDecl> declarations) {
      var generic = declarations.OfType<GoFuncDecl>().Where(function => function.TypeParameters.Count > 0).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
      return [.. declarations.Select(declaration => declaration switch {
        GoFuncDecl function => function with { Body = this.TypedNulls(function.Body, generic) },
        GoVarDecl variable => variable with { Spec = this.TypedNulls(variable.Spec, generic) },
        _ => declaration
      })];
    }

    private T TypedNulls<T>(T tree, HashSet<string> generic) where T : GoNode {
      var nodes = GoSyntaxRewriter.DescendantsAndSelf(tree).ToList();
      var asked = nodes.SelectMany(node => AsksForType(node, generic)).Where(IsNil).ToHashSet<GoExpr>(ReferenceEqualityComparer.Instance);
      return asked.Count == 0 && !nodes.Any(IsNilTest)
        ? tree
        : (T)GoSyntaxRewriter.Replace(tree, expression => expression switch {
          GoBinary { Op: var op } when IsNilTest(expression) => Name(op == "==" ? "true" : "false") with { Type = IrType.Bool },
          _ when asked.Contains(expression) => new GoCall(this.TypeOf(expression.Type!), [expression]) { Type = expression.Type },
          _ => null
        });
    }

    /// <summary>A <c>nil</c> the writer made of a <c>null</c>, whose type it knows.</summary>
    private static bool IsNil(GoExpr expression) => expression is GoIdent { Name: "nil", Type: not null };

    /// <summary>A test of <c>nil</c> for <c>nil</c>, which Go refuses.</summary>
    private static bool IsNilTest(GoNode node) => node is GoBinary { Left: GoIdent { Name: "nil" }, Right: GoIdent { Name: "nil" } };

    /// <summary>The operands of a node that need a type of their own.</summary>
    private static IEnumerable<GoExpr> AsksForType(GoNode node, HashSet<string> generic) => node switch {
      GoIndex index => [index.Target],
      GoSelector selector => [selector.Target],
      GoStar star => [star.Operand],
      GoRange range => [range.Over],
      GoCall { Callee: GoIdent { Name: var name } } call when name is "len" or "cap" or "copy" or "clear" || generic.Contains(name) => call.Arguments,
      GoCall { Callee: GoSelector { Target: GoIdent { Name: "slices" or "maps" } } } call => call.Arguments.Take(1),
      GoCall call => [call.Callee],
      _ => []
    };

  }

}
