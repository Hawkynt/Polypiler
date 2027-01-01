using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

public static partial class GoFloatCounters {

  /// <summary>Whether an <c>f64</c> holds every number of a type.</summary>
  private static bool IsSmall(IrType type) => type is { IsInteger: true, IsBigInt: false, Bits: <= 32 };

  /// <summary>A body, and those of the closures and the block values in it.</summary>
  private static IEnumerable<IrBlock> Bodies(IrBlock body)
    => IrTree.Nodes(body).Select(node => node switch { IrLambda lambda => lambda.Body, IrBlockValue value => value.Body, _ => null }).OfType<IrBlock>().Prepend(body);

  private sealed partial class Counters {

    /// <summary>The values written to the integer variables nothing but declarations and assignments write.</summary>
    private readonly Lazy<Dictionary<IrLocal, List<IrExpr>>> _wholes = new(() => Wholes(function));

    private static Dictionary<IrLocal, List<IrExpr>> Wholes(IrFunction function) {
      var wholes = function.Locals.Except(function.Parameters).Where(local => IsSmall(local.Type) && !local.IsReference).Distinct().ToDictionary(local => local, _ => new List<IrExpr>());
      if (wholes.Count == 0)
        return wholes;

      foreach (var node in IrTree.Nodes(function.Body))
        switch (node) {
          case IrBind bind:
            wholes.Remove(bind.Local);
            break;
          case IrStep { Target: IrLocalRef stepped }:
            wholes.Remove(stepped.Local);
            break;
          case IrRef { Place: IrLocalRef referred }:
            wholes.Remove(referred.Local);
            break;
          case IrIntrinsic { Op: >= IrIntrinsicOp.Pin and <= IrIntrinsicOp.PointerCast } pointer:
            foreach (var place in pointer.Arguments.OfType<IrLocalRef>())
              wholes.Remove(place.Local);
            break;
        }

      foreach (var statement in Bodies(function.Body).SelectMany(IrBodies.Statements))
        switch (statement) {
          case IrDeclare declaration when wholes.TryGetValue(declaration.Local, out var values):
            values.Add(declaration.Initializer ?? new IrConst(declaration.Local.Type, 0));
            break;
          case IrAssign assignment when wholes.TryGetValue(assignment.Local, out var values):
            values.Add(assignment.Value);
            break;
          case IrForEachSequence loop:
            wholes.Remove(loop.Element);
            break;
          case IrForEachCollection loop:
            foreach (var element in new[] { loop.Element, loop.Value }.OfType<IrLocal>())
              wholes.Remove(element);
            break;
        }

      return wholes;
    }

    /// <summary>What an integer variable holds: any of the values written to it, followed through so many others.</summary>
    private Interval Whole(IrLocal local, int depth) {
      if (depth == 0 || !this._wholes.Value.TryGetValue(local, out var values))
        return Values(local.Type);

      var held = values.Aggregate(Interval.None, (all, value) => all.With(this.Stored(value, depth - 1)));
      return held.IsNone ? Values(local.Type) : held;
    }

    /// <summary>What a value written to an integer variable may be, whatever the floats of the function hold: their intervals are found with this.</summary>
    private Interval Stored(IrExpr value, int depth) => value switch {
      IrLocalRef reference => this.Whole(reference.Local, depth),
      IrConditional choice => this.Stored(choice.WhenTrue, depth).With(this.Stored(choice.WhenFalse, depth)),
      IrConvert conversion when Number(conversion.Operand, constants) is null => Values(value.Type),
      _ => this.Whole(value, [])
    };

  }

}
