using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// The async functions of a module (#3725) as the ordinary functions they are in the subset of the IR
/// (<c>docs/reference/async.md</c>): every task is awaited where it is created, so an awaited call runs to its end
/// before its caller goes on, which is a call. A fault is a panic where the task is awaited. The calls of a
/// <see cref="IrAsyncOp.WhenAll"/> write nothing but their own locals and never wait, and .NET runs them one after the
/// other as well; the first that faults in the order of the arguments is the first that panics.
/// </summary>
public static class GoAsyncFunctions {

  /// <summary>The module without async functions.</summary>
  /// <param name="module">The module.</param>
  /// <returns>
  /// The module rebuilt; itself where it has none, or where an argument of a <see cref="IrAsyncOp.WhenAll"/> writes more
  /// than locals behind a call that may fault: .NET makes that write, a panic would leave it out.
  /// </returns>
  public static IrModule Lower(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    if (!module.Functions.Any(function => function.IsAsync))
      return module;

    var faultFree = IrAsyncFunctions.FaultFree(module);
    var known = IrEffectQuery.Of(module);
    var behind = new List<IrExpr>();
    var lowered = module with { Functions = [.. module.Functions.Select(function => function.IsAsync ? new Body(function, faultFree, known, behind).Lowered() : function)] };
    return behind.Select(IrEffectQuery.Of(lowered).Expression).Any(effect => effect.WritesEverything || effect.Writes.Any(place => place.Kind != IrPlaceKind.Local)) ? module : lowered;
  }

  /// <summary>One async function.</summary>
  private sealed class Body(IrFunction function, IReadOnlySet<string> faultFree, IrEffectTable effects, List<IrExpr> behind) {

    /// <summary>The variables of the arguments that stand in front of the calls.</summary>
    private readonly List<IrLocal> _arguments = [];

    public IrFunction Lowered() {
      var body = this.Block(function.Body);
      return function with { ReturnType = function.ReturnType.Element!, Locals = [.. function.Locals, .. this._arguments], Body = body };
    }

    private IrBlock Block(IrBlock block) => new([.. block.Statements.SelectMany(this.Statement)]);

    private IEnumerable<IrStmt> Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock block:
          return [this.Block(block)];
        case IrExprStmt { Expression: IrAwait { Operand: IrAsync { Op: IrAsyncOp.Completed } } }:
          return [];
        case IrExprStmt { Expression: IrAwait { Operand: IrAsync { Op: IrAsyncOp.WhenAll } all } }: {
          var (front, calls) = this.Calls(all);
          return [.. front, .. calls.Select(call => new IrExprStmt(call))];
        }
        default:
          return [IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)])];
      }
    }

    private IrExpr Expression(IrExpr expression) {
      switch (expression) {
        case IrAwait { Operand: IrAsync { Op: IrAsyncOp.FromResult, Arguments: [var value] } }:
          return this.Expression(value);
        case IrAwait { Operand: IrAsync { Op: IrAsyncOp.WhenAll } all }: {
          var (front, calls) = this.Calls(all);
          var array = new IrIntrinsic(IrIntrinsicOp.ArrayOf, all.Type.Element!, calls);
          return front.Count > 0 ? new IrBlockValue(new([.. front]), array) : array;
        }
        case IrAwait { Operand: IrCall call }:
          return this.Call(call);
        case IrBlockValue value:
          return new IrBlockValue(this.Block(value.Body), this.Expression(value.Value));
        default:
          return IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(this.Expression)]) : expression;
      }
    }

    private IrCall Call(IrCall call) => call with { Type = call.Type.Element!, Arguments = [.. call.Arguments.Select(this.Expression)] };

    /// <summary>
    /// The calls of a <see cref="IrAsyncOp.WhenAll"/>, and what stands in front of them: where an argument behind a call
    /// that may fault may trap, every argument, for .NET throws what the argument throws and drops the fault.
    /// </summary>
    private (IReadOnlyList<IrStmt> Front, IReadOnlyList<IrExpr> Calls) Calls(IrAsync all) {
      var calls = all.Arguments.Cast<IrCall>().ToList();
      var lowered = calls.Select(this.Call).ToList();
      var later = lowered.Skip(calls.TakeWhile(call => faultFree.Contains(call.Function)).Count() + 1).SelectMany(call => call.Arguments).Where(argument => !effects.Expression(argument).IsRemovable).ToList();
      if (later.Count == 0)
        return ([], lowered);

      behind.AddRange(later);
      var writes = lowered.SelectMany(call => call.Arguments).Any(argument => effects.Expression(argument).WritesAnything);
      var front = new List<IrStmt>();
      return (front, [.. lowered.Select(call => call with { Arguments = [.. call.Arguments.Select(argument => this.InFront(argument, front, writes))] })]);
    }

    private IrExpr InFront(IrExpr argument, List<IrStmt> front, bool writes) {
      // What neither traps nor writes may stand in the call, unless another argument changes what it reads.
      if (argument is IrConst || !writes && effects.Expression(argument).IsRemovable)
        return argument;

      var number = this._arguments.Count + 1;
      while (function.Parameters.Concat(function.Locals).Concat(this._arguments).Any(other => other.Name == $"argument{number}"))
        ++number;

      var local = new IrLocal($"argument{number}", argument.Type);
      this._arguments.Add(local);
      front.Add(new IrDeclare(local, argument));
      return new IrLocalRef(local);
    }

  }

}
