using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Python.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Python;

// Element accesses whose index is a double (#4044).
public static partial class PythonEmitter {

  private sealed partial class Writer {

    /// <summary>The doubles that are whole indexes of an array or a list wherever the code being written runs: the guards around it tested them.</summary>
    private readonly List<IrExpr> _wholeIndexes = [];

    /// <summary>The double of an index that converts it to int32 with the overflow trap, or <see langword="null"/>.</summary>
    private static IrExpr? TrappingDouble(IrExpr index)
      => index is IrConvert { Contract: IrConversion.Trap, Operand: { Type.IsFloat: true } value } && index.Type == IrType.I32 ? value : null;

    /// <summary>The double an expression saturates to int32, or <see langword="null"/>.</summary>
    private static IrExpr? SaturatedDouble(IrExpr index)
      => index is IrConvert { Contract: IrConversion.Saturate, Operand: var value } && index.Type == IrType.I32 && value.Type == IrType.F64 ? value : null;

    /// <summary>Whether an expression is the int32 of a double a guard around it found to be a whole index, which <c>int</c> gives.</summary>
    private bool IsWholeIndex(IrExpr index) => this._wholeIndexes.Count > 0 && SaturatedDouble(index) is { } value && this._wholeIndexes.Contains(value);

    /// <summary>
    /// The guard of the JavaScript frontend, "x is a whole index": <c>u32 length &gt; u32 sat(x)</c> and <c>f64 sat(x) == x</c>,
    /// where x reads variables only, or is bound to one in the first comparison; <see langword="null"/> for anything else.
    /// </summary>
    private static (IrExpr Length, IrExpr Tested, IrExpr Index)? IndexGuard(IrExpr condition) {
      if (condition is not IrBinary {
            Op: IrBinaryOp.LogicalAnd,
            Left: IrBinary {
              Op: IrBinaryOp.Greater,
              Left: IrConvert { Contract: IrConversion.Wrap, Operand: var length } measured,
              Right: IrConvert { Contract: IrConversion.Wrap, Operand: var bounded } compared
            },
            Right: IrBinary { Op: IrBinaryOp.Equal, Left: IrConvert { Contract: IrConversion.Wrap, Operand: var whole }, Right: var index }
          } || measured.Type != IrType.U32 || compared.Type != IrType.U32 || !IsLength(length)
          || SaturatedDouble(bounded) is not { } tested || SaturatedDouble(whole) != index || !Locals(index, []))
        return null;

      return tested == index || (tested is IrBind { Local: var bound } && index is IrLocalRef { Local: var held } && bound == held) ? (length, tested, index) : null;
    }

    /// <summary>A length: an int32 that is never negative.</summary>
    private static bool IsLength(IrExpr expression)
      => expression is IrArrayLength or IrCollection { Op: IrCollectionOp.ListCount } or IrIntrinsic { Op: IrIntrinsicOp.ViewLength };

    /// <summary>Collects the variables a double reads, and whether it is made of variables, constants and quiet arithmetic alone.</summary>
    private static bool Locals(IrExpr expression, HashSet<IrLocal> reads) {
      if (expression is IrLocalRef { Local: var local }) {
        reads.Add(local);
        return true;
      }

      return expression is IrConst or IrUnary or IrBinary or IrConvert && IsQuiet(expression) && IrTree.Operands(expression).All(operand => Locals(operand, reads));
    }

    /// <summary>
    /// The guard as comparisons, evaluated in its order: a NaN, an infinity, a fraction, a negative and a too large x
    /// fail them as they fail the conversions, and -0.0 passes both.
    /// </summary>
    private PyExpression? GuardTest(IrExpr condition) {
      if (IndexGuard(condition) is not { } guard)
        return null;

      var inside = new PyCompare([this.Expression(guard.Length), this.Expression(guard.Tested), new PyFloat(0.0)], [">", ">="]);
      return new PyBoolOp(inside, "and", Compare(this.Expression(guard.Index), "==", this.Whole(guard.Index)));
    }

    /// <summary><c>int(x)</c>: the value of a whole double.</summary>
    private PyExpression Whole(IrExpr value) => new PyCall(Name("int"), [this.Expression(value)]);

    /// <summary>The doubles a condition that holds has found to be whole indexes, and that nothing in the condition wrote since.</summary>
    private IReadOnlyList<IrExpr> WholeIndexes(IrExpr condition) {
      if (IndexGuard(condition) is { } guard)
        return [guard.Index];

      return condition is IrBinary { Op: IrBinaryOp.LogicalAnd } both
        ? [.. this.Kept(this.WholeIndexes(both.Left), IrTree.Nodes(both.Right), writes => Written(both.Right, writes)), .. this.WholeIndexes(both.Right)]
        : [];
    }

    /// <summary>
    /// The doubles that keep their value throughout some code: none of their variables is written there, by a closure or
    /// through a pointer, and the code holds no lambda, which runs when the guard may hold no longer.
    /// </summary>
    private IEnumerable<IrExpr> Kept(IReadOnlyList<IrExpr> indexes, IEnumerable<IrExpr> nodes, Action<HashSet<IrLocal>> written) {
      if (indexes.Count == 0 || nodes.Any(node => node is IrLambda))
        return [];

      var writes = new HashSet<IrLocal>(this._writtenByClosures);
      written(writes);
      return indexes.Where(index => {
        var reads = new HashSet<IrLocal>();
        Locals(index, reads);
        return !reads.Overlaps(writes);
      });
    }

    /// <summary>An expression that runs only where a condition holds.</summary>
    private PyExpression Under(IrExpr condition, IrExpr expression)
      => this.Under(this.Kept(this.WholeIndexes(condition), IrTree.Nodes(expression), writes => Written(expression, writes)), () => this.Expression(expression));

    /// <summary>The statements of a block that runs only where a condition holds.</summary>
    private List<PyStatement> Under(IrExpr condition, IrBlock block)
      => this.Under(this.Kept(this.WholeIndexes(condition), IrTree.Nodes(block), writes => Written(block, writes)), () => this.Statements(block.Statements));

    private T Under<T>(IEnumerable<IrExpr> indexes, Func<T> write) {
      var outside = this._wholeIndexes.Count;
      this._wholeIndexes.AddRange(indexes);
      var written = write();
      this._wholeIndexes.RemoveRange(outside, this._wholeIndexes.Count - outside);
      return written;
    }

  }

}
