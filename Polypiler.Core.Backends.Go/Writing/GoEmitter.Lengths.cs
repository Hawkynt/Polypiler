using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Lengths where Go takes its own int (#3402). A length of the IR is an int32, and Go's len an int of 32 bits
  // or more: what is from 0 to 2147483647 is the same number on every integer type of 32 bits and more.
  private sealed partial class Writer {

    /// <summary>A length without its conversion to an integer type of 32 or 64 bits, as another conversion and a comparison take it; any other expression as it is.</summary>
    private static GoExpr Length(GoExpr value)
      => value is GoCall { Callee: GoIdent { Name: "int32" or "uint32" or "int64" or "uint64" }, Arguments: [GoCall { Callee: GoIdent { Name: "len" } } length] }
        ? length with { Type = value.Type }
        : value;

    /// <summary>The number of an integer literal that every <c>int</c> of Go can hold, 32 bits or more; <see langword="null"/> for anything else.</summary>
    private static int? Literal(GoExpr value) => value switch {
      GoInt { Value: var number } when number <= int.MaxValue => (int)number,
      GoUnary { Op: "-", Operand: GoInt { Value: var number } } when -number >= int.MinValue => (int)-number,
      _ => null
    };

    /// <summary>The operands of a comparison of integers: lengths as they are where both sides are lengths or literals, which take the type of the other side.</summary>
    private static (GoExpr Left, GoExpr Right) Compared(GoExpr left, GoExpr right) {
      var (first, second) = (Length(left), Length(right));
      return (first != left || Literal(left) is not null) && (second != right || Literal(right) is not null) ? (first, second) : (left, right);
    }

    /// <summary>
    /// The tests in front of the last one of a chain, without one for <c>nil</c> right in front of it that the
    /// last one answers as well: the length of <c>nil</c> is 0, so <c>a == nil || len(a) == 0</c> is
    /// <c>len(a) == 0</c>, and <c>a != nil &amp;&amp; len(a) == 32</c> is <c>len(a) == 32</c>.
    /// </summary>
    /// <param name="tests">The tests in front.</param>
    /// <param name="op">The operator of the chain, <c>&amp;&amp;</c> or <c>||</c>.</param>
    /// <param name="last">The last test.</param>
    /// <returns>The tests to write in front of the last one; <see langword="null"/> for none.</returns>
    private static GoExpr? BehindNil(GoExpr tests, string op, GoExpr last) {
      var chain = tests as GoBinary;
      var test = chain?.Op == op ? chain.Right : tests;
      var isAnswered = test is GoBinary { Right: GoIdent { Name: "nil" } } nil && nil.Op == (op == "||" ? "==" : "!=")
        && ForNone(last, nil.Left) == (op == "||") && !GoSyntaxRewriter.DescendantsAndSelf(nil.Left).Any(node => node is GoCall);
      return !isAnswered ? tests : chain!.Op == op ? chain.Left : null;
    }

    /// <summary>What a comparison of the length of an array with a literal gives where the array is <c>nil</c>; <see langword="null"/> for any other test.</summary>
    private static bool? ForNone(GoExpr test, GoExpr array) {
      if (test is not GoBinary comparison)
        return null;

      bool Measures(GoExpr value) => value is GoCall { Callee: GoIdent { Name: "len" }, Arguments: [var measured] } && GoSyntaxRewriter.Shape(measured) == GoSyntaxRewriter.Shape(array);
      int? sign = Measures(comparison.Left) ? Literal(comparison.Right)?.CompareTo(0) * -1 : Measures(comparison.Right) ? Literal(comparison.Left)?.CompareTo(0) : null;
      return (sign, comparison.Op) switch {
        (null, _) => null,
        (0, "==" or "<=" or ">=") or (-1, "!=" or "<" or "<=") or (1, "!=" or ">" or ">=") => true,
        _ => false
      };
    }

  }

}
