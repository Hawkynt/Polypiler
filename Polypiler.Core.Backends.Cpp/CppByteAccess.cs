using System;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0015 for a number at the start of a part of a buffer (#4692): <c>ReadUInt32LittleEndian(data[pos..])</c> reads
/// <c>data</c> at <c>pos</c>. The part is not made, and the check of the access finds every offset the one of the part does, with the
/// same exception. The length of a part between constants is a number.
/// </summary>
internal sealed class CppByteAccess : CppMapper {

  private CppByteAccess() { }

  /// <summary>The module with such numbers read and written at their offsets.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has no part.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var mapper = new CppByteAccess();
    var changed = module.Functions.Select(function => IrTree.Nodes(function.Body).Any(IsPart) && mapper.Block(function.Body) is var body && !body.Equals(function.Body) ? function with { Body = body } : function).ToList();
    return changed.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = changed };
  }

  private static bool IsPart(IrExpr node) => node is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Arguments.Count: > 1 };

  protected override IrExpr Value(IrExpr expression) => this.Inside(expression) switch {
    IrIntrinsic { Arguments: [var made, var from, IrBinary { Op: IrBinaryOp.Subtract } length] } part when IsPart(part) => part with { Arguments = [made, from, Difference(length)] },
    IrIntrinsic { Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig } load => AtOffset(load, load.Type),
    // The part is checked before the value is computed: one that traps or writes itself would come first.
    IrIntrinsic { Op: IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig, Arguments: [_, _, var value] } store when IrPurity.IsPure(value) => AtOffset(store, value.Type),
    var other => other
  };

  /// <summary>The difference of two constants as a number, and what is left where 0 is subtracted.</summary>
  private static IrExpr Difference(IrBinary length) => length switch {
    { Right: IrConst { Value: 0 } } => length.Left,
    { Left: IrConst, Right: IrConst } when CppNamedNumbers.Computed(length) is { } number => new IrConst(length.Type, (long)number),
    _ => length
  };

  /// <summary>An access at the start of a part, up to the end or as long as the number, as one of what the part is of.</summary>
  private static IrIntrinsic AtOffset(IrIntrinsic access, IrType number) {
    // A writable part that is read is a read-only view of itself.
    var bytes = access.Arguments[0] is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.IsView: true } writable] } ? writable : access.Arguments[0];
    if (access.Arguments[1] is not IrConst { Value: 0 } || bytes is not IrIntrinsic part || !IsPart(part)
        || (part.Arguments is [_, _, var length] && CppNamedNumbers.Of(length) != number.Size))
      return access;

    // A view of the whole array stays: an access to the array itself traps with another exception.
    var whole = part.Op == IrIntrinsicOp.Slice ? part.Arguments[0] : part with { Arguments = [part.Arguments[0]] };
    return access with { Arguments = [whole, part.Arguments[1], .. access.Arguments.Skip(2)] };
  }

}
