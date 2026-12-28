using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

internal static partial class JvmWords {

  /// <summary>
  /// Writes a function whose result has 128 bits where it is called (#3645): a method of the JVM gives one <c>long</c>,
  /// and a number of two would be an object. Only a function that is declarations and one <c>return</c>, which is as many
  /// statements at the call.
  /// </summary>
  private sealed class Placer : Mapper {

    /// <summary>The most nodes of such a function: what the step of a generator has several times over.</summary>
    private const int Limit = 60;

    private readonly Dictionary<string, IrFunction> _placed;

    /// <summary>The variables the function at hand gets.</summary>
    private readonly List<IrLocal> _made = [];

    /// <summary>Chooses the functions.</summary>
    /// <param name="module">The module.</param>
    /// <param name="facts">What was found in it.</param>
    public Placer(IrModule module, JvmWordFacts facts) => this._placed = module.Functions.Where(function => facts.ReturnsDouble(function.Name) && IsStraight(function)).ToDictionary(function => function.Name, StringComparer.Ordinal);

    /// <summary>Whether no function is written where it is called.</summary>
    public bool IsEmpty => this._placed.Count == 0;

    private static bool IsStraight(IrFunction function)
      => function.Body.Statements is [.., IrReturn { Value: not null }] && function.Body.Statements.SkipLast(1).All(statement => statement is IrDeclare { Initializer: not null })
        && !IrTree.Nodes(function.Body).Skip(Limit).Any()
        && !IrTree.Nodes(function.Body).Any(node => node is IrLambda or IrBlockValue or IrBind or IrStep or IrAwait or IrRef || node is IrCall call && call.Function == function.Name);

    public IrModule Run(IrModule module) => module with { Functions = [.. module.Functions.Select(this.Function)] };

    private IrFunction Function(IrFunction function) {
      this._made.Clear();
      var body = this.Block(function.Body);
      return this._made.Count == 0 ? function : function with { Body = body, Locals = [.. function.Locals, .. this._made] };
    }

    protected override IrExpr Value(IrExpr expression) {
      // The variables of a closure are its own.
      if (expression is IrLambda)
        return expression;
      var inside = this.Inside(expression);
      return inside is IrCall call && this._placed.TryGetValue(call.Function, out var function) ? this.Placed(call, function) : inside;
    }

    private IrBlockValue Placed(IrCall call, IrFunction function) {
      var names = new Names(this._made);
      List<IrStmt> statements = [.. function.Parameters.Zip(call.Arguments, (parameter, argument) => new IrDeclare(names.Of(parameter), argument))];
      foreach (var declare in function.Body.Statements.SkipLast(1).Cast<IrDeclare>()) {
        var value = names.In(declare.Initializer!);
        statements.Add(declare with { Local = names.Of(declare.Local), Initializer = value });
      }

      return new(new(statements), names.In(((IrReturn)function.Body.Statements[^1]).Value!)) { Origins = call.Origins };
    }

    /// <summary>Gives the variables of a function that is written into another one names of their own.</summary>
    /// <param name="made">The variables the other one gets.</param>
    private sealed class Names(List<IrLocal> made) : Mapper {

      private readonly Dictionary<IrLocal, IrLocal> _locals = [];

      public IrLocal Of(IrLocal local) {
        if (!this._locals.TryGetValue(local, out var own)) {
          this._locals[local] = own = local with { Name = $"{local.Name}$at{made.Count}" };
          made.Add(own);
        }

        return own;
      }

      public IrExpr In(IrExpr expression) => this.Value(expression);

      protected override IrExpr Value(IrExpr expression) => expression is IrLocalRef { Local: var local } reference ? reference with { Local = this.Of(local) } : this.Inside(expression);

    }

  }

  private sealed partial class Rewriter {

    /// <summary>
    /// A call of a function that takes numbers of 128 bits as two words each (#3645). The words are computed in front of
    /// the call, and so is every argument before the last of them, so that all are evaluated in their order.
    /// </summary>
    private IrExpr WithPairs(IrCall call) {
      var type = facts.ReturnsWord(call.Function) ? IrType.U64 : facts.Arrays.ReturnsHeld(call.Function) ? JvmWordArrays.Narrow(call.Type) : call.Type;
      var parameters = call.Arguments.Select((_, index) => facts.PairTaking(call.Function, index)).ToList();
      var last = parameters.FindLastIndex(parameter => parameter is not null);
      var isMovable = !call.Arguments.Any(argument => IrTree.Nodes(argument).Any(node => node is IrAwait or IrRef));
      if (!isMovable || Enumerable.Range(0, last + 1).Any(index => parameters[index] is not null && !this.IsPair(call.Arguments[index]))) {
        for (var index = 0; index <= last; ++index)
          if (parameters[index] is { } parameter && (!isMovable || !this.IsPair(call.Arguments[index])))
            this._widened |= facts.Widen(call.Function, parameter);
        return call;
      }

      var outer = this.Begin(call);
      // Another function may write a variable that a closure shares with this one.
      var isQuiet = !this._writes && !call.Arguments.SelectMany(IrTree.Nodes).Any(node => node is IrCall or IrMethodCall or IrInvoke or IrNew);
      var arguments = new List<IrExpr>();
      for (var index = 0; index < call.Arguments.Count; ++index) {
        var argument = call.Arguments[index];
        if (parameters[index] is not null) {
          var (low, high) = this.Halves(argument);
          arguments.AddRange([low, high]);
        } else {
          var value = facts.TakesWord(call.Function, index) ? this.Low(argument) : this.Value(argument);
          arguments.Add(index > last || value is IrConst or IrStrConst or IrNull || value is IrLocalRef && isQuiet ? value : this.Kept(value));
        }
      }

      var made = call with { Type = type, Arguments = arguments };
      var steps = this.End(outer);
      return steps.Count == 0 ? made : new IrBlockValue(new(steps), made) { Origins = call.Origins };
    }

  }

}
