using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Checks of an index Go makes itself (#4195): <c>if i == int64(len(a))</c> for <c>t := plyConvInt64ToInt32(i)</c> and
/// <c>if t == int32(len(a))</c>, where <c>a[t]</c> stands behind it. Go takes an index of any integer type and panics for
/// one outside the slice; no slice of the IR has more than 2147483647 elements, so a number outside an <c>int32</c> is no
/// length and outside every one of them.
/// </summary>
/// <remarks>
/// The panic comes later then, so nothing the program can see may stand between: each path from the check takes an
/// element at the index, or finds it equal to a length, before it writes more than a variable of its own.
/// </remarks>
public static class GoCheckedIndexes {

  /// <summary>What a path does with the index: nothing yet, it takes the element, or it does something the check had to stand in front of.</summary>
  private enum Path { Passes, Takes, Open }

  /// <summary>The types of a number the check makes an <c>int32</c>, by the name of the helper.</summary>
  private static readonly Dictionary<string, IrType> _checks = new[] { IrType.I64, IrType.U64, IrType.U32 }.ToDictionary(type => GoHelpers.Narrowed(type, IrType.I32), StringComparer.Ordinal);

  private static readonly HashSet<string> _comparisons = new(StringComparer.Ordinal) { "==", "!=", "<", "<=", ">", ">=" };

  /// <summary>The types a map may have keys of while no index of a slice is one.</summary>
  private static readonly HashSet<string> _keys = new(StringComparer.Ordinal) { "string", "bool", "int64", "uint32", "uint64", "float64" };

  /// <summary>A package without such checks.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <param name="isOrdered">Whether the program can tell two traps apart; then every check stays.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree, bool isOrdered) {
    ArgumentNullException.ThrowIfNull(tree);
    if (isOrdered || tree.Declarations.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).Any(node => node is GoMapType { Key: var key } && !(key is GoIdent { Name: var type } && _keys.Contains(type))))
      return tree;

    var operators = Operators(tree);
    var constants = tree.Declarations.OfType<GoConstDecl>().SelectMany(constant => constant.Spec.Names).ToHashSet(StringComparer.Ordinal);
    return GoCopiedNames.Bodies(tree, (body, own) => (GoBlock)GoSyntaxRewriter.Replace(body, expression => expression as GoFuncLit, statements => new Body(own, operators, constants).Unchecked(statements)));
  }

  /// <summary>The functions of a package that only give a value they compute without effects; one that calls itself may never end.</summary>
  private static HashSet<string> Operators(GoFile tree) {
    var hidden = tree.Declarations.SelectMany(declaration => GoSyntaxRewriter.Declared(declaration)).ToHashSet(StringComparer.Ordinal);
    var open = tree.Declarations.OfType<GoFuncDecl>().Where(function => function is { Receiver: null, Body.Statements: [GoReturn] } && !hidden.Contains(function.Name)).ToDictionary(function => function.Name, function => ((GoReturn)function.Body.Statements[0]).Results, StringComparer.Ordinal);
    var known = new HashSet<string>(StringComparer.Ordinal);
    while (open.Where(function => function.Value.All(value => GoStoredValues.IsPure(value, known))).Select(function => function.Key).ToList() is { Count: > 0 } more)
      foreach (var name in more) {
        known.Add(name);
        open.Remove(name);
      }

    return known;
  }

  /// <summary>The statements of a body.</summary>
  /// <param name="Own">Its variables no closure and no address reaches.</param>
  /// <param name="Operators">The functions that only compute.</param>
  /// <param name="Constants">The constants of the package.</param>
  private sealed record Body(IReadOnlySet<string> Own, IReadOnlySet<string> Operators, IReadOnlySet<string> Constants) {

    public IReadOnlyList<GoStmt> Unchecked(IReadOnlyList<GoStmt> statements) {
      var output = statements.Select(this.Unchecked).ToList();
      for (var at = output.Count - 2; at >= 0; --at)
        if (output[at] is GoAssign { Op: ":=", Left: [GoIdent { Name: var name } index], Right: [GoCall check] } held && this.Own.Contains(name) && this.Number(check) is { } number
          && output.Skip(at + 1).All(later => IsOnlyIndex(later, name)) && this.Of(output, at + 1, name) == Path.Takes) {
          var type = _checks[((GoIdent)check.Callee).Name];
          output[at] = held with { Left = [index with { Type = type }], Right = [number] };
          for (var later = at + 1; later < output.Count; ++later)
            output[later] = With(output[later], name, type);
        }

      return output;
    }

    /// <summary>A statement that writes nothing in front of its elements, with the checks in their indexes left to Go.</summary>
    private GoStmt Unchecked(GoStmt statement) => statement switch {
      GoAssign or GoIncDec or GoVarStmt or GoReturn when Values(statement).All(this.IsPure) => this.Plain(statement),
      GoIf choice when this.IsPure(choice.Condition) => choice with { Condition = this.Plain(choice.Condition) },
      _ => statement
    };

    private T Plain<T>(T node) where T : GoNode => (T)GoSyntaxRewriter.Replace(node, expression => expression is GoIndex { Index: GoCall check } index && this.Number(check) is { } number ? index with { Target = this.Plain(index.Target), Index = this.Plain(number) } : null);

    /// <summary>The number a call checks; <see langword="null"/> for another call, for a constant, which Go would check when the package is built, and for a shift that takes its type from the call.</summary>
    private GoExpr? Number(GoCall call) => call is { Callee: GoIdent { Name: var helper }, Arguments: [var number] } && _checks.ContainsKey(helper) && !GoStoredValues.HasOpenShift(number)
      && GoSyntaxRewriter.Names(number).Any(name => !_checks.Values.Any(type => GoHelpers.GoName(type) == name) && name != "int32" && !this.Constants.Contains(name)) ? number : null;

    /// <summary>What a list of statements does with an index, from one of them on.</summary>
    private Path Of(IReadOnlyList<GoStmt> statements, int from, string name) => statements.Skip(from).Select(statement => this.Of(statement, name)).FirstOrDefault(path => path != Path.Passes);

    private Path Of(GoStmt statement, string name) {
      switch (statement) {
        case GoBlockStmt block:
          return this.Of(block.Body.Statements, 0, name);
        case GoIf { Init: null } choice when this.IsPure(choice.Condition):
          if (Takes(choice.Condition, name))
            return Path.Takes;

          var then = choice.Condition is GoBinary { Op: "==" } test && IsAgainstLength(test, name) ? Path.Takes : this.Of(choice.Then.Statements, 0, name);
          var otherwise = choice.Else is { } other ? this.Of(other, name) : Path.Passes;
          return then == otherwise ? then : then == Path.Open || otherwise == Path.Open ? Path.Open : Path.Passes;
        // The arguments of a call are there before it runs.
        case GoExprStmt { Expression: GoCall call }:
          return this.IsTakenFor(call, name) ? Path.Takes : Path.Open;
        case GoAssign { Left: var places, Right: [GoCall call] } when !this.IsPure(call):
          return places.All(this.IsPure) && this.IsTakenFor(call, name) ? Path.Takes : Path.Open;
        case GoAssign or GoIncDec or GoVarStmt or GoReturn when Values(statement).ToList() is var values && values.All(this.IsPure):
          if (values.Any(value => Takes(value, name)))
            return Path.Takes;

          return statement switch {
            GoAssign assignment => assignment.Left.All(this.IsOwn),
            GoIncDec step => this.IsOwn(step.Target),
            _ => statement is GoVarStmt
          } ? Path.Passes : Path.Open;
        default:
          return Path.Open;
      }
    }

    private bool IsPure(GoExpr value) => GoStoredValues.IsPure(value, this.Operators);

    private bool IsOwn(GoExpr place) => place is GoIdent { Name: var name } && this.Own.Contains(name);

    private bool IsTakenFor(GoCall call, string name) => this.IsPure(call.Callee) && call.Arguments.All(this.IsPure) && call.Arguments.Prepend(call.Callee).Any(value => Takes(value, name));

    /// <summary>The expressions of a statement without blocks, its places first.</summary>
    private static IEnumerable<GoExpr> Values(GoStmt statement) => statement switch {
      GoAssign assignment => assignment.Left.Concat(assignment.Right),
      GoIncDec step => [step.Target],
      GoVarStmt variable => variable.Spec.Values,
      _ => ((GoReturn)statement).Results
    };

    /// <summary>Whether an expression takes an element at an index whatever its other parts are. The length of an element may be a constant, which reads none.</summary>
    private static bool Takes(GoExpr value, string name) => value switch {
      GoIndex { Index: GoIdent { Name: var index } } when index == name => true,
      GoBinary { Op: "&&" or "||", Left: var first } => Takes(first, name),
      GoCall { Callee: GoIdent { Name: "len" or "cap" } } => false,
      _ => GoSyntaxRewriter.Children(value).OfType<GoExpr>().Any(part => Takes(part, name))
    };

    /// <summary>Whether a statement uses a variable, if at all, as an index and against a length alone.</summary>
    private static bool IsOnlyIndex(GoStmt statement, string name) => !GoSyntaxRewriter.Declared(statement).Contains(name)
      && GoSyntaxRewriter.Names(statement).Count(used => used == name) == GoSyntaxRewriter.DescendantsAndSelf(statement).Count(node => node is GoIndex { Index: GoIdent { Name: var index } } && index == name || node is GoBinary test && IsAgainstLength(test, name));

    /// <summary>Whether a comparison is one of a variable with the length of something as an <c>int32</c>.</summary>
    private static bool IsAgainstLength(GoBinary test, string name) => _comparisons.Contains(test.Op)
      && (test.Left is GoIdent { Name: var left } && left == name && IsLength(test.Right) || test.Right is GoIdent { Name: var right } && right == name && IsLength(test.Left));

    private static bool IsLength(GoExpr value) => value is GoCall { Callee: GoIdent { Name: "int32" }, Arguments: [GoCall { Callee: GoIdent { Name: "len" } }] };

    /// <summary>A statement whose variable has another type, and with it the lengths it is compared with.</summary>
    private static GoStmt With(GoStmt statement, string name, IrType type) {
      return (GoStmt)Typed(statement);

      GoNode Typed(GoNode node) => GoSyntaxRewriter.Replace(node, expression => expression switch {
        GoIdent identifier when identifier.Name == name => identifier with { Type = type },
        GoBinary test when IsAgainstLength(test, name) => test with { Left = Side(test.Left), Right = Side(test.Right) },
        _ => null
      });

      GoExpr Side(GoExpr side) => IsLength(side) ? ((GoCall)side) with { Callee = new GoIdent(GoHelpers.GoName(type)), Arguments = [(GoExpr)Typed(((GoCall)side).Arguments[0])], Type = type } : (GoExpr)Typed(side);
    }

  }

}
