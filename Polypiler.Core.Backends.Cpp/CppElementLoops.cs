using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>A loop over the elements of an array or a view (#3384).</summary>
/// <param name="Element">The variable that holds the element of a pass.</param>
/// <param name="Sequence">The array or the view.</param>
/// <param name="Rest">What a pass does with the element.</param>
internal sealed record CppElementLoop(IrLocal Element, IrExpr Sequence, IrBlock Rest);

/// <summary>
/// The counted loops that use their counter only to read every element in order (#3384). C++ binds the range
/// of such a loop once and reads an element when its pass begins, as the counted loop does: a write to an
/// element is seen by both, and only another array in the place it is read from would be missed.
/// </summary>
internal static class CppElementLoops {

  /// <summary>The loop over elements a counted loop is, or <see langword="null"/>.</summary>
  /// <param name="counter">The declaration of the counter, which nothing after the loop names.</param>
  /// <param name="loop">The loop.</param>
  public static CppElementLoop? Of(IrDeclare counter, IrFor loop) {
    if (counter is not { Local: var index, Initializer: null or IrConst { Value: 0 } }
      || loop.Condition is not IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var compared }, Right: var bound } || compared != index || Measured(bound) is not { } sequence
      || CppCounters.StepOf(loop.Step.Statements[0]) is not { IsByOne: true, IsUp: true }
      || loop.Body.Statements is not [IrDeclare { Local: var element, Initializer: IrArrayLoad { Array: var read, Index: IrLocalRef { Local: var at } } }, ..]
      || at != index || read != sequence)
      return null;

    var others = new IrBlock([.. loop.Body.Statements.Skip(1)]);
    return IrClosures.Named(others).Contains(index) || (sequence is IrLocalRef { Local: var held } && CppCounters.Writes(others, held)) ? null : new(element, sequence, others);
  }

  /// <summary>The array or the view a length is taken of, or <see langword="null"/>.</summary>
  private static IrExpr? Measured(IrExpr bound) => bound switch {
    IrArrayLength length => length.Array,
    IrIntrinsic { Op: IrIntrinsicOp.ViewLength } length => length.Arguments[0],
    _ => null
  };

}
