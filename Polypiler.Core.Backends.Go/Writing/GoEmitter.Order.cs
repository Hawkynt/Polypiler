using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>What evaluating an operand may do.</summary>
    /// <param name="Effects">What it reads and writes, and whether it may panic or never end.</param>
    /// <param name="IsOneTrap">Whether all it panics for is an index outside an array: of two such operands no program can tell which one did.</param>
    private readonly record struct Doing(IrEffects Effects, bool IsOneTrap) {

      /// <summary>Whether it may panic or never end.</summary>
      public bool Ends => this.Effects.MayTrap || this.Effects.MayNotTerminate;

      /// <summary>Whether it can be told whether another operand ran in front of this one where this one ends the evaluation.</summary>
      public bool Hides(Doing other) => this.Ends && (other.Effects.WritesAnything || other.Effects.MayNotTerminate || this.Effects.MayNotTerminate && other.Ends
        || (other.Effects.MayTrap && !(this.IsOneTrap && other.IsOneTrap)));

      public Doing With(Doing other) => new(this.Effects.With(other.Effects), this.IsOneTrap && other.IsOneTrap);

    }

    /// <summary>
    /// Whether an operand has to be taken into a temporary because a later one calls something, though Go calls it in its
    /// place: the call may write what the operand reads, or the operand may panic in front of what the call does (#3414).
    /// </summary>
    private bool IsSeenBy(IrExpr operand, IrExpr later) {
      var (own, other) = (this.DoingOf(operand, true), this.DoingOf(later));
      return other.Effects.WritesWhatIsRead(own.Effects) || own.Hides(other);
    }

    /// <summary>Whether an operand and the statements a later one needs in front of it may not swap: one writes what the other reads or writes, or one may end the evaluation in front of what the other does.</summary>
    private bool IsOrdered(IrExpr operand, IrExpr later) {
      var (own, other) = (this.DoingOf(operand), this.DoingOf(later));
      return !own.Effects.Commutes(other.Effects) || own.Hides(other) || other.Hides(own);
    }

    /// <summary>
    /// What evaluating an expression of the function being written may do, with what the writer knows: objects and arrays
    /// that are there, conversions that are exact, reads of lists. Without what is in order anyhow: a function, whose
    /// arguments Go evaluates first, is called in front of those behind it. With lists, the read of an element of one
    /// counts as an index outside an array (#3920), though the list may be missing.
    /// </summary>
    private Doing DoingOf(IrExpr expression, bool withoutCalls = false, bool withLists = false) {
      if (withoutCalls && this.IsCalled(expression))
        return new(IrEffects.None, true);

      var table = IrEffectQuery.Of(this._module);
      var own = this.EffectsOfNode(expression, table);
      return expression is IrBlockValue or IrLambda or IrThrowExpression ? new(own, false)
        : IrTree.Operands(expression).Aggregate(new Doing(own, (expression is IrArrayLoad load && !this.IsMissing(load.Array)) || !own.MayTrap || (withLists && !this._tellsLists && expression is IrCollection { Op: IrCollectionOp.ListGet })), (doing, operand) => doing.With(this.DoingOf(operand, withoutCalls, withLists)));
    }

    /// <summary>Whether Go writes an expression as the call of a function of the package and nothing behind it: a string may come as a pointer that is read behind the call.</summary>
    private bool IsCalled(IrExpr expression) => !expression.Type.IsString && expression switch {
      IrCall call => this._functions.ContainsKey(call.Function),
      IrMethodCall => true,
      IrNew created => this._makers.ContainsKey(created.Constructor.Function),
      _ => false
    };

    /// <summary>What a node may do itself; with everything in it for one whose operands are not simply evaluated in front of it.</summary>
    private IrEffects EffectsOfNode(IrExpr node, IrEffectTable table) => node switch {
      IrBlockValue => IrEffects.Unknown,
      IrLambda or IrThrowExpression => table.Expression(node),
      IrFieldLoad load when load.Target.Type.IsObject && this.IsObject(load.Target) => table.Node(node) with { MayTrap = false },
      IrArrayLength length when !this.MayBeNull(length.Array) => IrEffects.None,
      IrBinary or IrUnary or IrConvert when this._fitting.TryGetValue(node, out var neverTraps) && neverTraps => IrEffects.None,
      // A method of an object is taken of one that is there, or panics.
      IrBoundMethod { Receiver: { } receiver } => table.Node(node) with { MayTrap = !this.IsObject(receiver) },
      IrNew created when this._literals.ContainsKey(created.Constructor.Function) => IrEffects.None with { Allocates = true },
      IrConvert when this._exact.ContainsKey(node) || this._indexes.Contains(node) => IrEffects.None,
      IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount } => IrEffects.None with { ReadsEverything = true, MayTrap = true },
      IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListOf or IrCollectionOp.MapNew or IrCollectionOp.SetNew } => IrEffects.None with { Allocates = true },
      // The body that runs is known; the object it is called on may be missing.
      IrMethodCall { Kind: IrMethodCallKind.Direct } call when !call.Arguments.Any(argument => argument is IrRef)
        => table.Function(call.Method.Function) is var effects && call.Target is { } target && !this.IsObject(target) ? effects with { MayTrap = true } : effects,
      _ => table.Node(node)
    };

  }

}
