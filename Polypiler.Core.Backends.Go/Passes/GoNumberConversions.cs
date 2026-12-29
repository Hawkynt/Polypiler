using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0062 that takes the way over an integer of any size out of a conversion (#4329), as JavaScript writes
/// one wherever a <c>number</c> meets a <c>BigInt</c>:
/// <list type="bullet">
/// <item>The count of <c>x &lt;&lt; BigInt(n)</c> is <c>n</c> as an <c>i32</c>, checked: both conversions truncate towards
/// zero, and trap for a NaN, an infinity and a number outside the type.</item>
/// <item>The function that throws where a <c>number</c> has a fraction is not asked about an integer.</item>
/// <item>An integer that became a <c>number</c> which holds it exactly, then an integer of any size, is converted itself.</item>
/// </list>
/// </summary>
public static class GoNumberConversions {

  /// <summary>The largest integer up to which a <c>number</c> holds every one.</summary>
  private static readonly BigInteger _mostExact = BigInteger.One << 53;

  /// <summary>The module with its conversions made at once.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has no such conversion.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    // One that only gives its argument back is a function of the program, whose call stays.
    var tests = module.Functions.Where(function => function.Body.Statements.Count == 2 && GoBigWords.IsIntegerTest(function)).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    return LibraryLegalization.Lower(module, () => throw new UnreachableException("The rewrite calls no function of a library."), (expression, _) => Direct(expression, tests));
  }

  private static bool IsOfANumber(IrExpr expression) => expression is IrConvert { Type.IsBigInt: true, Operand.Type.IsFloat: true };

  /// <summary>A conversion without the way it took; <see langword="null"/> for any other expression.</summary>
  /// <param name="expression">An expression whose operands are rewritten already.</param>
  /// <param name="tests">The names of the functions that throw where a <c>number</c> has a fraction.</param>
  private static IrExpr? Direct(IrExpr expression, HashSet<string> tests) => expression switch {
    IrConvert { Type.IsInteger: true, Contract: IrConversion.Trap, Operand: IrConvert { Operand: var number } way } checkedOne when IsOfANumber(way) => checkedOne with { Operand = number },
    IrConvert { Operand: var number } big when IsOfANumber(big) && Whole(number) is { } integer => new IrConvert(IrType.BigInt, integer) { Origins = big.Origins },
    IrCall { Arguments: [{ Type: { IsInteger: true } type } argument] } call when call.Type == type && tests.Contains(call.Function) => argument,
    IrCall { Arguments: [var argument], Type.Kind: IrTypeKind.F64 } call when tests.Contains(call.Function) && Whole(argument) is not null => argument,
    _ => null
  };

  /// <summary>The integer a <c>number</c> was and holds exactly; <see langword="null"/> where it was none.</summary>
  private static IrExpr? Whole(IrExpr number)
    => number is IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type.IsInteger: true } integer } && Size(integer) <= _mostExact ? integer : null;

  /// <summary>A bound of the size of an integer; <see langword="null"/> where only its 64 bits bound it.</summary>
  private static BigInteger? Size(IrExpr integer) => integer switch {
    { Type.Bits: <= 32 } => BigInteger.One << integer.Type.Bits,
    { Type.Kind: not IrTypeKind.I64 } => null,
    IrConst constant => BigInteger.Abs(constant.Value),
    IrConvert { Operand: { Type.IsInteger: true } operand } => Size(operand),
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } sum => Size(sum.Left) + Size(sum.Right),
    IrBinary { Op: IrBinaryOp.Multiply } product => Size(product.Left) * Size(product.Right),
    _ => null
  };

}
