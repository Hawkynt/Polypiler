using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// The unchecked string operations (#1358): <see cref="IrIntrinsicOp.UnitAtUnchecked"/>,
/// <see cref="IrIntrinsicOp.SubstringUnchecked"/> and <see cref="IrIntrinsicOp.IndexOfUnchecked"/>,
/// the operations of a target that does not trap - JavaScript's <c>charCodeAt</c>, <c>substring</c> and
/// <c>indexOf</c> - with the check of the IR's operation made before them. A helper of the library is
/// that check followed by the unchecked operation, so every pass sees the check and may remove one it
/// can prove. Program code never holds one: the C# frontend imports the methods that stand for them
/// (<see cref="HelperOperationSources.Intrinsics"/>) only for the library, and the verifier accepts them
/// only in a module that carries the helpers of the library (<see cref="IrModule.Implementations"/>) -
/// the library itself, or a module legalization bound helpers into, where inlining may copy them.
/// </summary>
public static class UncheckedStringOperations {

  private static readonly Dictionary<IrIntrinsicOp, (IrType Result, IrType[] Arguments)> _signatures = new() {
    [IrIntrinsicOp.UnitAtUnchecked] = (IrType.U16, [IrType.String, IrType.I32]),
    [IrIntrinsicOp.SubstringUnchecked] = (IrType.String, [IrType.String, IrType.I32, IrType.I32]),
    [IrIntrinsicOp.IndexOfUnchecked] = (IrType.I32, [IrType.String, IrType.String, IrType.I32])
  };

  /// <summary>The unchecked string operations.</summary>
  public static IReadOnlyCollection<IrIntrinsicOp> Operations { get; } = [.. _signatures.Keys];

  /// <summary>Whether an operation is one of the unchecked string operations.</summary>
  /// <param name="op">The operation.</param>
  public static bool IsUnchecked(IrIntrinsicOp op) => _signatures.ContainsKey(op);

  /// <summary>Whether an unchecked string operation takes the types, or <see langword="null"/> for an operation that is none.</summary>
  internal static bool? Accepts(IrIntrinsicOp op, IrType result, IReadOnlyList<IrType> arguments)
    => _signatures.TryGetValue(op, out var signature) ? signature.Result == result && signature.Arguments.SequenceEqual(arguments) : null;

  /// <summary>
  /// What is wrong with an unchecked operation where it stands, or <see langword="null"/>: it belongs to
  /// the helpers of the library, and a module that neither carries one nor had the code of one copied
  /// into its functions (<see cref="IrModule.Inlined"/>, O0006) is program code. A helper inlined at
  /// its every call and then removed leaves its operation, behind its own check, in the caller.
  /// </summary>
  /// <param name="intrinsic">The node.</param>
  /// <param name="module">The module it stands in.</param>
  public static string? Problem(IrIntrinsic intrinsic, IrModule module) {
    ArgumentNullException.ThrowIfNull(intrinsic);
    ArgumentNullException.ThrowIfNull(module);
    return IsUnchecked(intrinsic.Op) && module.Implementations.Count == 0 && module.Inlined.Count == 0
      ? $"{intrinsic.Op} stands only in the helpers of the library, and the module carries none"
      : null;
  }

  /// <summary>
  /// Evaluates a node on the values of its arguments: what the checked operation computes, which is
  /// what the unchecked one computes wherever its caller's check let it run.
  /// </summary>
  internal static object Evaluate(IrIntrinsic intrinsic, object[] arguments) {
    var text = (string)arguments[0];
    int Int(int index) => (int)(long)arguments[index];
    return intrinsic.Op switch {
      IrIntrinsicOp.UnitAtUnchecked => (long)StringOperations.CodeUnitAt(text, Int(1)),
      IrIntrinsicOp.SubstringUnchecked => StringOperations.Substring(text, Int(1), Int(2)),
      _ => (long)StringOperations.IndexOf(text, (string)arguments[1], Int(2))
    };
  }

}
