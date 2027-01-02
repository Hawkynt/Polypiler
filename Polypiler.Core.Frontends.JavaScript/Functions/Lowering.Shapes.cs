using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The calls of the file that leave arguments out of a function called from outside (#2828), as <c>asymmetric/faest.js</c> calls its
/// exported <c>Prg(key, keyOff, iv, tweak, outLen, lambda, out, outOff)</c> with six. The function keeps the contract JSDoc states, and
/// each shape of such a call - how many arguments it gives - calls a copy of the function without the parameters it leaves out, which
/// are variables there that start undefined. The copy is an overload of the function (<see cref="IrFunction.OverloadOf"/>), named by
/// what it leaves out for a target without overloads.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The shapes calls asked for, in the order they did; each is lowered once.</summary>
  private readonly List<(FunctionModel Model, int Given)> _shapes = [];

  private int _shapesTaken;

  /// <summary>The next shape a call asked for that has no copy yet, or <see langword="null"/>; a copy may ask for others.</summary>
  public (FunctionModel Model, int Given)? NextShape() => this._shapesTaken < this._shapes.Count ? this._shapes[this._shapesTaken++] : null;

  /// <summary>Whether calls of the file leave arguments out of a function called from outside, which then has copies by shape.</summary>
  private static bool IsShaped(FunctionModel model) => model.Parameters.Exists(parameter => parameter.IsLeftOutByFile);

  /// <summary>The name of the copy that leaves out the parameters from <paramref name="given"/> on: <c>Prg_without_out_outOff</c>.</summary>
  private static string ShapeName(FunctionModel model, int given)
    => $"{model.Candidate.Name}_without_{string.Join("_", model.Parameters.Skip(given).Select(parameter => parameter.Name))}";

  /// <summary>A call of a function with copies by shape: the arguments in the types JSDoc states, and the copy of the call's shape.</summary>
  private IrCall ShapedCall(CallExpression call, string name, FunctionModel target) {
    if (call.Arguments.Any(argument => argument is SpreadElement))
      throw this.Unsupported(call, $"a spread argument of {name}, which calls of the file leave arguments out of");

    var given = System.Math.Min(call.Arguments.Count, target.Parameters.Count);
    if (target.Parameters.Skip(given).FirstOrDefault(parameter => !parameter.IsLeftOutByFile) is { } other)
      throw this.Unsupported(call, $"a call of {name} that leaves out {other.Name}, which it gives a default or no stated type");

    var handed = new HandOver(call, [.. call.Arguments], target);
    var arguments = new List<IrExpr>();
    for (var index = 0; index < given; ++index) {
      var parameter = target.Parameters[index];
      arguments.Add(this.Argument(call.Arguments[index], parameter, parameter.IsLeftOutByFile ? this.Storable(parameter.Declared!, call.Arguments[index]) : null, handed));
    }

    if (given == target.Parameters.Count)
      return new IrCall(name, target.ReturnType, arguments);

    if (!this._shapes.Contains((target, given)))
      this._shapes.Add((target, given));

    return new IrCall(ShapeName(target, given), target.ReturnType, arguments);
  }


  /// <summary>
  /// The body of a copy with the tests of the parameters it leaves out decided where they are still undefined (#2828): an <c>if</c> of
  /// its top level that tests one before anything could have written it keeps the branch the test takes, as <c>if (!out)</c> of
  /// <c>Prg</c> makes its own buffer. Statements are walked in order; one that writes such a variable, or a lambda that captures it,
  /// ends what is known of it. A variable left out that nothing reads or writes after that is no longer declared, and is returned.
  /// </summary>
  private static (IrBlock Body, IReadOnlySet<IrLocal> Unused) Settled(IrBlock body, IReadOnlyCollection<IrLocal> leftOut) {
    var known = new Dictionary<IrLocal, IrMissing?>();
    IrBlock Walk(IrBlock block) {
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements) {
        if (statement is IrDeclare { Initializer: IrNone or IrNull } start && leftOut.Contains(start.Local)) {
          known[start.Local] = start.Initializer is IrNone none ? none.Missing : null;
          statements.Add(statement);
          continue;
        }

        if (known.Count > 0 && statement is IrIf branch && Decided(branch.Condition, known) is { } taken) {
          if ((taken ? branch.Then : branch.Else) is not { } chosen)
            continue;

          statements.Add(Walk(chosen));
          // A branch that returns or throws is the end of the block: what follows it no longer runs.
          if (chosen.Statements is [.., IrReturn or IrThrow])
            break;

          continue;
        }

        statements.Add(statement);
        foreach (var written in Written(statement))
          known.Remove(written);
      }

      return new IrBlock(statements);
    }

    var settled = Walk(body);
    // A variable left out that the decided tests were all that read is no longer declared either.
    bool Declares(IrStmt statement) => statement is IrDeclare declare && leftOut.Contains(declare.Local);
    var mentioned = settled.Statements.Where(statement => !Declares(statement)).SelectMany(statement => Written(statement).Concat(IrTree.Nodes(statement).OfType<IrLocalRef>().Select(read => read.Local))).ToHashSet();
    var unused = leftOut.Where(local => !mentioned.Contains(local)).ToHashSet();
    return (new IrBlock([.. settled.Statements.Where(statement => !(statement is IrDeclare declare && unused.Contains(declare.Local)))]), unused);
  }

  /// <summary>What a condition gives where the variables known are undefined, or <see langword="null"/> where it depends on more.</summary>
  private static bool? Decided(IrExpr condition, IReadOnlyDictionary<IrLocal, IrMissing?> known) => condition switch {
    IrConst { Type.Kind: IrTypeKind.Bool, Value: var value } => value != 0,
    IrIsNull { Value: IrLocalRef { Local: var local } } when known.ContainsKey(local) => true,
    IrIsNone { Value: IrLocalRef { Local: var local } } test when known.TryGetValue(local, out var missing) => test.Missing == IrMissing.None || (test.Missing & (missing ?? IrMissing.None)) != 0,
    IrUnary { Op: IrUnaryOp.LogicalNot, Operand: var operand } => !Decided(operand, known),
    IrBinary { Op: IrBinaryOp.LogicalAnd } both => Decided(both.Left, known) is { } left ? left ? Decided(both.Right, known) : false : null,
    IrBinary { Op: IrBinaryOp.LogicalOr } either => Decided(either.Left, known) is { } left ? left ? true : Decided(either.Right, known) : null,
    _ => null
  };

  /// <summary>The variables a statement may write: assigned, declared, bound, stored through, iterated, caught or captured by a lambda.</summary>
  private static IEnumerable<IrLocal> Written(IrStmt statement) {
    IEnumerable<IrLocal> Own(IrStmt inner) => inner switch {
      IrAssign assign => [assign.Local],
      IrDeclare declare => [declare.Local],
      IrRefStore store => [store.Reference],
      IrUsing scope => [scope.Resource],
      IrForEachCollection loop => [.. loop.Element is null ? [] : (IrLocal[])[loop.Element], .. loop.Value is null ? [] : (IrLocal[])[loop.Value]],
      IrForEachSequence loop => [loop.Element],
      IrTry attempt => attempt.Catches.Where(clause => clause.Local is not null).Select(clause => clause.Local!),
      _ => []
    };
    IEnumerable<IrStmt> All(IrStmt inner) => inner is IrBlock block ? block.Statements.SelectMany(All) : IrTree.Blocks(inner).SelectMany(All).Prepend(inner);
    var expressions = IrTree.Nodes(statement).SelectMany(node => node switch {
      IrBind bind => [bind.Local],
      IrLambda lambda => lambda.Captures,
      _ => (IEnumerable<IrLocal>)[]
    });
    return All(statement).SelectMany(Own).Concat(expressions);
  }

}
