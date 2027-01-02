using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Slices of zeros made as such (#4437): <c>make</c> gives zeros, so a loop behind it that only stores them goes, and
/// a slice with room for the zeros a loop appends is made with that length. A loop that may end behind the slice
/// panics there, and stays.
/// </summary>
public static class GoZeroFills {

  private static readonly HashSet<string> _numbers = new(StringComparer.Ordinal) {
    "int", "int8", "int16", "int32", "int64", "uint", "uint8", "uint16", "uint32", "uint64", "byte", "float32", "float64"
  };

  /// <summary>What a declaration may call without changing or stopping anything.</summary>
  private static readonly HashSet<string> _builtins = new(_numbers, StringComparer.Ordinal) { "make", "len", "cap", "min", "max" };

  /// <summary>A package without the loops that store zeros into a slice just made.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    var constants = tree.Declarations.OfType<GoConstDecl>().Where(constant => constant.Spec is { Names.Count: 1, Values: [GoInt] })
      .ToDictionary(constant => constant.Spec.Names[0], constant => ((GoInt)constant.Spec.Values[0]).Value, StringComparer.Ordinal);
    return tree with { Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function ? function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, statements => Block(statements, constants)) } : declaration)] };
  }

  private static IReadOnlyList<GoStmt> Block(IReadOnlyList<GoStmt> statements, IReadOnlyDictionary<string, BigInteger> constants) {
    var output = statements.ToList();
    for (var at = 0; at < output.Count; ++at) {
      if (output[at] is not GoAssign { Op: ":=", Left: [GoIdent { Name: var list }], Right: [GoCall { Callee: GoIdent { Name: "make" }, Arguments: { Count: 2 or 3 } sizes } call] } made || sizes[0] is not GoArrayType { Length: null } type)
        continue;

      var next = at + 1;
      while (next < output.Count && IsDeclaration(output[next], made))
        ++next;

      // Go refuses a variable nothing uses, and to be given another value is no use.
      if (next == output.Count || !output.Skip(next + 1).Any(later => IsRead(later, list)))
        continue;

      if (sizes is [_, var length] && IsStored(output[next], list, type.Element, length, constants))
        output.RemoveAt(next);
      else if (sizes is [_, GoInt { Value.IsZero: true }, var capacity] && IsAppended(output[next], list, type.Element, capacity)) {
        output[at] = made with { Right = [call with { Arguments = [type, capacity] }] };
        output.RemoveAt(next);
      }
    }

    return output;
  }

  /// <summary>Whether a statement only declares a variable, of nothing the slice or its length is of.</summary>
  private static bool IsDeclaration(GoStmt statement, GoAssign made) {
    var name = statement switch {
      GoAssign { Op: ":=", Left: [GoIdent declared] } => declared.Name,
      GoVarStmt { Spec.Names: [var declared] } => declared,
      _ => null
    };
    return name is not null && !GoSyntaxRewriter.Names(made).Contains(name) && !GoSyntaxRewriter.Names(statement).Contains(((GoIdent)made.Left[0]).Name)
      && !GoSyntaxRewriter.DescendantsAndSelf(statement).Any(node => node is GoFuncLit or GoUnary { Op: "&" or "<-" } || (node is GoCall call && !(call.Callee is GoIdent { Name: var callee } && _builtins.Contains(callee))));
  }

  /// <summary>Whether a statement names a variable other than to give it another value.</summary>
  private static bool IsRead(GoStmt statement, string name) {
    var nodes = GoSyntaxRewriter.DescendantsAndSelf(statement).ToList();
    return nodes.Count(node => node is GoIdent { Name: var used } && used == name) > nodes.OfType<GoAssign>().Where(assignment => assignment.Op == "=").Sum(assignment => assignment.Left.Count(target => target is GoIdent { Name: var written } && written == name));
  }

  /// <summary>Whether a statement is a loop that stores zeros into elements the slice has, and does nothing else.</summary>
  private static bool IsStored(GoStmt statement, string list, GoExpr element, GoExpr length, IReadOnlyDictionary<string, BigInteger> constants) {
    var (counter, isWithin, body) = statement switch {
      GoRange { Define: true, Key: GoIdent key, Value: null } range => (key.Name, (range.Over is GoIdent { Name: var walked } && walked == list) || Ends(range.Over, length, constants) || IsLengthOf(range.Over, length), range.Body),
      GoFor { Init: GoAssign { Op: ":=", Left: [GoIdent first], Right: [var start] }, Condition: GoBinary { Op: "<", Left: var compared, Right: var end }, Post: { } post } loop
        => (first.Name, Unconverted(start) is GoInt && IsNamed(compared, first.Name) && IsRaised(post, first.Name) && Ends(end, length, constants), loop.Body),
      _ => ("", false, new([]))
    };
    return isWithin && body.Statements is [GoAssign { Op: "=", Left: [GoIndex { Target: GoIdent { Name: var target }, Index: var index }], Right: [var value] }]
      && target == list && IsNamed(index, counter) && IsZero(value, element);
  }

  /// <summary>Whether a statement is a loop that appends a zero in each pass, as often as the slice has room.</summary>
  private static bool IsAppended(GoStmt statement, string list, GoExpr element, GoExpr capacity) {
    var (isWhole, body) = statement switch {
      GoRange range => (Same(range.Over, capacity), range.Body),
      GoFor { Init: GoAssign { Op: ":=", Left: [GoIdent { Name: var counter }], Right: [var start] }, Condition: GoBinary { Op: "<", Left: var compared, Right: var end }, Post: GoIncDec { Increment: true, Target: var raised } } loop
        => (Unconverted(start) is GoInt { Value.IsZero: true } && IsNamed(compared, counter) && IsNamed(raised, counter) && Same(end, capacity), loop.Body),
      _ => (false, new([]))
    };
    return isWhole && body.Statements is [GoAssign { Op: "=", Left: [GoIdent { Name: var target }], Right: [GoCall { Callee: GoIdent { Name: "append" }, Spread: false, Arguments: [GoIdent { Name: var source }, var value] }] }]
      && target == list && source == list && IsZero(value, element);
  }

  /// <summary>Whether a loop up to a number stays within a length: the same number, or constants of which it is not the greater.</summary>
  private static bool Ends(GoExpr end, GoExpr length, IReadOnlyDictionary<string, BigInteger> constants)
    => Same(end, length) || (Constant(end, constants) is { } last && Constant(length, constants) is { } count && last <= count);

  /// <summary>Whether two numbers are the same variable, constant or length of a variable, converted or not.</summary>
  private static bool Same(GoExpr left, GoExpr right)
    => Unconverted(left) is var number && number is GoInt or GoIdent or GoCall { Callee: GoIdent { Name: "len" }, Arguments: [GoIdent] } && GoSyntaxRewriter.Shape(number) == GoSyntaxRewriter.Shape(Unconverted(right));

  private static bool IsLengthOf(GoExpr sequence, GoExpr length) => sequence is GoIdent { Name: var name } && Unconverted(length) is GoCall { Callee: GoIdent { Name: "len" }, Arguments: [GoIdent { Name: var measured }] } && measured == name;

  private static BigInteger? Constant(GoExpr number, IReadOnlyDictionary<string, BigInteger> constants) => Unconverted(number) switch {
    GoInt literal => literal.Value,
    GoIdent { Name: var name } when constants.TryGetValue(name, out var value) => value,
    _ => null
  };

  private static bool IsNamed(GoExpr number, string name) => Unconverted(number) is GoIdent { Name: var named } && named == name;

  private static bool IsRaised(GoStmt post, string counter) => post switch {
    GoIncDec { Increment: true } step => IsNamed(step.Target, counter),
    GoAssign { Op: "+=", Left: [var target], Right: [GoInt { Value.Sign: > 0 }] } => IsNamed(target, counter),
    _ => false
  };

  /// <summary>Whether a value is what <c>make</c> gives the elements of a type; a number in an interface is not.</summary>
  private static bool IsZero(GoExpr value, GoExpr element) => value switch {
    GoIdent { Name: "nil" } => true,
    GoIdent { Name: "false" } => element is GoIdent { Name: "bool" },
    GoString { Value: "" } => element is GoIdent { Name: "string" },
    _ => element is GoIdent { Name: var type } && _numbers.Contains(type) && Unconverted(value) is GoInt { Value.IsZero: true } or GoFloat { Text: "0" or "0.0" }
  };

  private static GoExpr Unconverted(GoExpr number) => number is GoCall { Callee: GoIdent { Name: var name }, Arguments: [var inner] } && _numbers.Contains(name) ? Unconverted(inner) : number;

}
