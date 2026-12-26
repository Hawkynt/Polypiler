using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>StartsWith</c> and <c>EndsWith</c> of two views (#3454): a test of the lengths, then a comparison of that
/// part, as .NET does it. Each operand is evaluated once, the receiver first: one that is the same when read
/// again is read again, any other is held in a temporary.
/// </summary>
internal sealed partial class Lowering {

  /// <summary><c>v.StartsWith(p)</c>, or <c>v.EndsWith(p)</c>: <c>v.Length &gt;= p.Length &amp;&amp; v.Slice(…, p.Length).SequenceEqual(p)</c>.</summary>
  private IrBinary ViewEnds(ExpressionSyntax viewed, ExpressionSyntax sought, bool atStart) {
    var written = this.EffectsOf(sought).Variables;
    var (first, again) = this.HeldView(Unconverted(this.AsView(viewed)), [.. this.EffectsOf(viewed).Variables, .. written]);
    var part = Unconverted(this.AsView(sought));
    // The elements of a constant array are evaluated after the length without a difference.
    var (tested, compared) = CountOf(part) is null ? this.HeldView(part, written) : (part, part);
    var count = LengthOfView(compared);
    return new IrBinary(IrBinaryOp.LogicalAnd,
      new IrBinary(IrBinaryOp.GreaterOrEqual, LengthOfView(first), LengthOfView(tested)),
      new IrIntrinsic(IrIntrinsicOp.ViewEqual, IrType.Bool, [atStart ? Front(again, count) : End(again, count), compared]));
  }

  /// <summary>The view a read-only view of the whole of it is made of: a comparison writes to neither.</summary>
  private static IrExpr Unconverted(IrExpr view)
    => view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.IsView: true } whole] } ? whole : view;

  /// <summary>
  /// An operand as it is evaluated first, and as it is read again. Of a slice the source and the bounds are held,
  /// not the slice: a temporary declared without a value may not take a view of the stack in C#.
  /// </summary>
  private (IrExpr First, IrExpr Again) HeldView(IrExpr operand, HashSet<IrLocal> written) {
    if (IsRepeated(operand, written))
      return (operand, operand);

    if (operand is IrIntrinsic { Op: IrIntrinsicOp.Slice or IrIntrinsicOp.ViewOf } taken) {
      var held = taken.Arguments.Select(argument => this.HeldView(argument, written)).ToList();
      return (taken with { Arguments = [.. held.Select(argument => argument.First)] }, taken with { Arguments = [.. held.Select(argument => argument.Again)] });
    }

    var temporary = this.BoundLocal(operand.Type);
    return (new IrBind(temporary, operand), new IrLocalRef(temporary));
  }

  /// <summary>
  /// Whether a view is the same when it is evaluated again after an expression that writes some variables: a
  /// variable, an array of the module, a table, or a slice of one between bounds made of variables and constants.
  /// </summary>
  private static bool IsRepeated(IrExpr view, HashSet<IrLocal> written) {
    return Repeats(view) && !IrTree.Nodes(view).OfType<IrLocalRef>().Any(variable => written.Contains(variable.Local));

    static bool Repeats(IrExpr expression) => IsSimple(expression) || expression switch {
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } sum => Repeats(sum.Left) && Repeats(sum.Right),
      IrIntrinsic { Op: IrIntrinsicOp.Slice or IrIntrinsicOp.ViewLength or IrIntrinsicOp.ViewOf } taken => taken.Arguments.All(Repeats),
      IrArrayLength length => Repeats(length.Array),
      _ => false
    };
  }

  /// <summary>The number of elements of a view of a table or of an array of constants; <see langword="null"/> for any other.</summary>
  private static int? CountOf(IrExpr view) => view switch {
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var whole] } => CountOf(whole),
    IrConstRef { Type.IsArray: true } table => table.Constant.Values.Count,
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } made when made.Arguments.All(element => element is IrConst) => made.Arguments.Count,
    _ => null
  };

  /// <summary>The length of a view, a constant where its elements are.</summary>
  private static IrExpr LengthOfView(IrExpr view) => CountOf(view) is { } count
    ? new IrConst(IrType.I32, count)
    : new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [view]);

  /// <summary>The first elements of a view, which the test of its length proved to be there.</summary>
  private static IrIntrinsic Front(IrExpr view, IrExpr count) => view is IrIntrinsic { Op: IrIntrinsicOp.Slice or IrIntrinsicOp.ViewOf, Arguments: [var source, var from, ..] } taken
    ? taken with { Arguments = [source, from, count] }
    : PartOf(view, new IrConst(IrType.I32, 0), count);

  /// <summary>The last elements of a view, which the test of its length proved to be there: a slice without a length ends where its source does.</summary>
  private static IrIntrinsic End(IrExpr view, IrExpr count) => view switch {
    IrIntrinsic { Op: IrIntrinsicOp.Slice or IrIntrinsicOp.ViewOf, Arguments: [var source, _] } taken => End(source.Type.IsArray ? taken with { Arguments = [source] } : source, count),
    IrIntrinsic { Op: IrIntrinsicOp.Slice or IrIntrinsicOp.ViewOf, Arguments: [var source, var from, var length] } taken => taken with { Arguments = [source, new IrBinary(IrBinaryOp.Add, from, Less(length, count)), count] },
    _ => PartOf(view, Less(LengthOfView(view), count), count)
  };

  /// <summary>A part of a view; of the view of a whole array, a part of the array.</summary>
  private static IrIntrinsic PartOf(IrExpr view, IrExpr start, IrExpr count)
    => view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.IsArray: true } array] } whole
      ? whole with { Arguments = [array, start, count] }
      : new(IrIntrinsicOp.Slice, view.Type, [view, start, count]);

  private static IrExpr Less(IrExpr length, IrExpr count) => (length, count) switch {
    (IrConst { Value: var whole }, IrConst { Value: var part }) => new IrConst(IrType.I32, whole - part),
    _ => new IrBinary(IrBinaryOp.Subtract, length, count)
  };

}
