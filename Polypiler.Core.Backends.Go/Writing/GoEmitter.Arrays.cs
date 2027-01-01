using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>A copy between two arrays, or the elements of one set (#3082), or <see langword="null"/> for any other operation.</summary>
    private GoExpr? ArrayOperation(IrIntrinsic operation) => operation.Op switch {
      IrIntrinsicOp.ArrayCopy => this.ArrayCopy(operation),
      IrIntrinsicOp.ArrayFill => this.Filled(operation, operation.Arguments[1]),
      IrIntrinsicOp.ArrayClear => this.Filled(operation, new IrConst(operation.Arguments[0].Type.Element!, 0)),
      _ => null
    };

    /// <summary>Sets every element: <c>clear(a)</c> where the value is zero and Go has it, else a helper. The bits of -0.0 are not zero.</summary>
    private GoExpr Filled(IrIntrinsic operation, IrExpr value) {
      var operands = this.Operands([operation.Arguments[0], value]);
      var array = this.Measured(operation.Arguments[0], operands[0]);
      return value is IrConst { Value: 0 } && this.Has(GoCapabilities.Clear)
        ? Call(Name("clear"), array) with { Type = operation.Type }
        : this.CallHelper(GoHelpers.Fill(value.Type), operation.Type, array, operands[1]);
    }

    /// <summary>
    /// A range copied between two arrays: <c>copy(t[j:j+n:len(t)], s[i:i+n:len(s)])</c>. Go slices up to the
    /// capacity, which <c>append</c> may leave above the length, so the third index holds the range inside the
    /// array; both ranges are taken, and tested, before anything is copied.
    /// </summary>
    private GoExpr ArrayCopy(IrIntrinsic copy) {
      var operands = this.Operands(copy.Arguments);
      static bool IsLiteral(IrExpr bound) => bound is IrConst { Value: >= 0 };
      // The length stands in both ranges and is taken first: where that can be told, each operand is taken in its turn (#4515).
      if (Enumerable.Range(1, 4).Any(later => Enumerable.Range(0, later).Any(index => this.IsOrdered(copy.Arguments[index], copy.Arguments[later]))))
        operands = [.. operands.Select((operand, index) => this.Settled(operand, copy.Arguments[index].Type))];

      int[] bounds = [1, 3, 4];
      var isMixed = bounds.Select(index => copy.Arguments[index]).Where(bound => !IsLiteral(bound)).Select(bound => bound.Type).Distinct().Count() > 1;

      // Go refuses a negative constant as an index; a sum of 32 bits that wraps is below the start, and panics.
      GoExpr Bound(int index) {
        if (IsLiteral(copy.Arguments[index]))
          return operands[index];

        var value = this.Typed(operands[index], copy.Arguments[index].Type);
        return this.Settled(isMixed ? Position(value) : value, copy.Arguments[index].Type);
      }

      var length = Bound(4);
      GoExpr Range(int array) {
        var elements = this.Settled(this.Measured(copy.Arguments[array], operands[array]), copy.Arguments[array].Type);
        var room = Call(Name("len"), elements);
        return Bound(array + 1) switch {
          GoInt { Value.IsZero: true } => new GoSliceExpr(elements, null, length, room),
          GoInt first when length is GoInt count => new GoSliceExpr(elements, first, new GoInt(first.Value + count.Value), room),
          var start => new GoSliceExpr(elements, start, new GoBinary(start, "+", length), room)
        };
      }

      var source = Range(0);
      return Call(Name("copy"), Range(2), source) with { Type = copy.Type };
    }

  }

}
