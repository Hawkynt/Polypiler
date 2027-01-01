using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The class of an object is asked for once (#4043): <c>if dog := plyAnimalAsDog(a); dog != nil { … dog.Name … }</c> for a
/// test and further casts of <c>a</c> in the block, and <c>dog := plyAnimalToDog(a)</c> in front of statements that repeat
/// that cast; a variable that holds the object already is that name. The object a variable names does not change its class, so only a write to the variable ends the name.
/// </summary>
public static class GoNamedCasts {

  /// <summary>A package without repeated casts of a variable.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    var helpers = tree.Declarations.OfType<GoFuncDecl>().Where(function => function.IsHelper).ToList();
    var tests = helpers.Where(AsksForClass).ToDictionary(helper => helper.Name, helper => new Cast(helper.Name, ClassOf(helper), false), StringComparer.Ordinal);
    if (tests.Count == 0)
      return tree;

    var casts = new Dictionary<string, Cast>(tests, StringComparer.Ordinal);
    foreach (var helper in helpers)
      if (helper.Body.Statements is [GoAssign { Right: [GoCall { Callee: GoIdent { Name: var test } }] }, GoIf { Then.Statements: [GoExprStmt { Expression: GoCall { Callee: GoIdent { Name: "panic" } } }] }, GoReturn] && tests.TryGetValue(test, out var asked))
        casts[helper.Name] = asked with { Panics = true };

    var taken = tree.Declarations.SelectMany(declaration => declaration switch {
      GoFuncDecl { Receiver: null } function => [function.Name],
      GoTypeDecl type => [type.Name],
      GoVarDecl variable => variable.Spec.Names,
      GoConstDecl constant => constant.Spec.Names,
      _ => []
    }).ToHashSet(StringComparer.Ordinal);
    return GoCopiedNames.Bodies(tree, (body, own) => {
      var nodes = GoSyntaxRewriter.DescendantsAndSelf(body).ToList();
      // A goto may not jump over the declaration of a variable.
      return nodes.Any(node => node is GoBranch { Keyword: "goto" }) || !nodes.Any(node => node is GoExpr expression && Of(expression, casts, own) is not null)
        ? body
        : new Function(casts, own, [.. taken, .. own, .. GoSyntaxRewriter.Names(body), .. GoSyntaxRewriter.Declared(body)]).Written(body);
    });
  }

  /// <summary>A helper that casts: the one that only tests, the class, and whether this one panics where the test finds none.</summary>
  private sealed record Cast(string Test, string Class, bool Panics);

  /// <summary>Whether a helper gives its parameter as one of another class and does nothing else.</summary>
  private static bool AsksForClass(GoFuncDecl helper) => helper.Signature is { Parameters: [{ Names: [var asked] }], Results: [{ FieldType: GoIdent or GoStar { Operand: GoIdent } }] } && !GoNaming.Reserved.Contains(ClassOf(helper))
    && GoSyntaxRewriter.DescendantsAndSelf(helper.Body).ToList() is var nodes && nodes.Any(node => node is GoTypeAssert)
    && nodes.All(node => node switch {
      GoCall call => call is { Callee: GoSelector { Target: GoIdent { Name: var target } }, Arguments.Count: 0 } && target == asked,
      GoStmt => node is GoIf or GoSwitch or GoReturn or GoAssign { Op: ":=" },
      _ => true
    });

  private static string ClassOf(GoFuncDecl helper) => helper.Signature.Results[0].FieldType is GoStar { Operand: GoIdent { Name: var name } } ? name : ((GoIdent)helper.Signature.Results[0].FieldType).Name;

  /// <summary>The cast an expression is, of a variable of the function; <see langword="null"/> for any other.</summary>
  private static (Cast Cast, string Variable)? Of(GoNode expression, IReadOnlyDictionary<string, Cast> casts, IReadOnlySet<string> own)
    => expression is GoCall { Callee: GoIdent { Name: var callee }, Arguments: [GoIdent { Name: var variable }] } && casts.TryGetValue(callee, out var cast) && own.Contains(variable) ? (cast, variable) : null;

  private sealed class Function(IReadOnlyDictionary<string, Cast> casts, IReadOnlySet<string> own, HashSet<string> taken) {

    private readonly Dictionary<(string Test, string Variable), string> _names = [];

    /// <summary>A block, from the outside in: what the block names, those in it do not ask for again.</summary>
    public GoBlock Written(GoBlock block) => new(this.Written(block.Statements));

    private List<GoStmt> Written(IReadOnlyList<GoStmt> statements) {
      var output = statements.ToList();
      var named = new HashSet<string>(StringComparer.Ordinal);
      for (var at = 0; at < output.Count; ++at) {
        if (First(output[at]) is { } first && Of(first, casts, own) is { Cast: { Panics: true } cast, Variable: var variable }) {
          // A variable that holds the object already is its name, from the next statement on.
          var held = output[at] is GoAssign { Op: ":=", Left: [GoIdent holder], Right: [var value] } && ReferenceEquals(value, first) ? holder : null;
          var from = held is null ? at : at + 1;
          var end = output.FindIndex(from, statement => GoCopiedNames.Writes(statement, variable) || (held is not null && GoCopiedNames.Writes(statement, held.Name)));
          var reach = output.GetRange(from, (end < 0 ? output.Count : end) - from);
          if (held is null ? reach.Sum(statement => this.Count(statement, cast, variable)) > 1 : own.Contains(held.Name) && held.Name != variable) {
            var name = held ?? this.Name(cast, variable, named);
            for (var index = 0; index < reach.Count; ++index)
              output[from + index] = this.With(reach[index], cast, variable, name);

            if (held is null) {
              output.Insert(at, new GoAssign([name with { Type = first.Type }], ":=", [first]) { Leading = output[at].Leading });
              ++at;
              output[at] = output[at] with { Leading = GoTrivia.None };
            }
          }
        }

        output[at] = this.Inside(output[at]);
      }

      return output;
    }

    /// <summary>A statement with the blocks in it written.</summary>
    private GoStmt Inside(GoStmt statement) => statement switch {
      GoBlockStmt block => block with { Body = this.Written(block.Body) },
      GoIf conditional => this.Tested(conditional) is var tested ? tested with { Then = this.Written(tested.Then), Else = tested.Else is { } other ? this.Inside(other) : null } : statement,
      GoFor loop => loop with { Body = this.Written(loop.Body) },
      GoRange range => range with { Body = this.Written(range.Body) },
      GoSwitch choice => choice with { Clauses = [.. choice.Clauses.Select(clause => clause with { Body = this.Written(clause.Body) })] },
      GoLabeled labeled => labeled with { Statement = this.Inside(labeled.Statement) },
      _ => statement
    };

    /// <summary>A test for a class whose block casts to it, with a name for the object.</summary>
    private GoIf Tested(GoIf conditional) {
      if (conditional.Init is not null || Test(conditional.Condition) is not { } test || Of(test, casts, own) is not { Cast: { Panics: false } cast, Variable: var variable }
        || GoCopiedNames.Writes(new GoBlockStmt(conditional.Then), variable) || this.Count(conditional.Condition, cast, variable) + this.Count(conditional.Then, cast, variable) < 2)
        return conditional;

      var name = this.Name(cast, variable, []);
      return conditional with {
        Init = new GoAssign([name with { Type = test.Type }], ":=", [test]),
        Condition = this.With(conditional.Condition, cast, variable, name),
        Then = this.With(conditional.Then, cast, variable, name)
      };
    }

    /// <summary>The test a condition starts with and cannot hold without: <c>f(a)</c> of <c>f(a) != nil &amp;&amp; b</c>.</summary>
    private static GoExpr? Test(GoExpr condition) => condition switch {
      GoBinary { Op: "&&", Left: var left } => Test(left),
      GoBinary { Op: "!=", Left: var asked, Right: GoIdent { Name: "nil" } } => asked,
      _ => null
    };

    /// <summary>The name of the object as one of a class: one for a variable, and a further one where the block has it already.</summary>
    private GoIdent Name(Cast cast, string variable, HashSet<string> named) {
      if (!this._names.TryGetValue((cast.Test, variable), out var name) || named.Contains(name)) {
        var wanted = GoNaming.Mixed(cast.Class, false);
        name = wanted;
        for (var number = 2; !taken.Add(name); ++number)
          name = wanted + number;

        this._names[(cast.Test, variable)] = name;
      }

      named.Add(name);
      return new GoIdent(name);
    }

    private int Count(GoNode node, Cast cast, string variable) => GoSyntaxRewriter.DescendantsAndSelf(node).Count(part => this.Is(part, cast, variable));

    private T With<T>(T node, Cast cast, string variable, GoIdent name) where T : GoNode => (T)GoSyntaxRewriter.Replace(node, expression => this.Is(expression, cast, variable) ? name with { Type = expression.Type } : null);

    private bool Is(GoNode node, Cast cast, string variable) => Of(node, casts, own) is { } other && other.Cast.Test == cast.Test && other.Variable == variable;

  }

  /// <summary>The call a statement evaluates before anything else that could have an effect; <see langword="null"/> where it is none.</summary>
  private static GoCall? First(GoStmt statement) => statement switch {
    GoExprStmt { Expression: var value } => First(value),
    GoAssign { Op: "=" or ":=", Left: [GoIdent], Right: [var value] } => First(value),
    GoAssign { Left: [var place] } => First(place),
    GoIncDec step => First(step.Target),
    GoReturn { Results: [var value, ..] } => First(value),
    GoIf { Init: null, Condition: var value } => First(value),
    _ => null
  };

  private static GoCall? First(GoExpr expression) => expression switch {
    GoCall { Callee: GoIdent, Arguments: [var argument, ..] } call => First(argument) ?? call,
    GoCall { Callee: var callee } call => First(callee) ?? call,
    GoSelector { Target: var target } => First(target),
    GoIndex { Target: var target } => First(target),
    GoSliceExpr { Target: var target } => First(target),
    GoStar { Operand: var operand } => First(operand),
    GoUnary { Operand: var operand } => First(operand),
    GoBinary { Left: var left } => First(left),
    _ => null
  };

}
