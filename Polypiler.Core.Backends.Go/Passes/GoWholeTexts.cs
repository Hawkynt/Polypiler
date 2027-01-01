using System;
using System.Diagnostics;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// O0030 as the backend runs it, with the texts of numbers in it (#4025): the ECMA-262 text of an <c>f64</c> that
/// <see cref="IrIntegralFloats"/> computes with integers is the text of the integer, <c>"#" + (index + 1)</c> without a
/// formatter for fractions.
/// </summary>
/// <remarks>
/// Each such text asks for its number as an integer, the way an index does. O0030 answers where every value is a whole
/// number inside <c>±2^53</c>, which ECMA-262 writes as its digits, and <c>-0</c> as <c>0</c>, the one value the integer
/// does not hold. Where it does not answer, the conversion is still one of an <c>f64</c>, and the text is of that again.
/// </remarks>
internal static class GoWholeTexts {

  /// <summary>The module with its integral floating-point numbers computed as integers.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    // A text the program itself asks of a number it cut could not be told from one asked for here.
    var isCut = false;
    var asked = Rewrite(module, expression => {
      isCut |= Cut(expression) is not null;
      return expression is IrIntrinsic { Op: IrIntrinsicOp.FormatEcma, Arguments: [{ Type.Kind: IrTypeKind.F64 } number] } text
        ? text with { Arguments = [new IrConvert(IrType.I64, number, IrConversion.Trap)] }
        : null;
    });
    if (isCut || ReferenceEquals(asked, module))
      return IrIntegralFloats.Lower(module, IrType.I64);

    return Rewrite(IrIntegralFloats.Lower(asked, IrType.I64), expression => Cut(expression) is { } number ? ((IrIntrinsic)expression) with { Arguments = [number] } : null);
  }

  /// <summary>The <c>f64</c> whose text is taken as that of an integer; <see langword="null"/> for any other expression.</summary>
  private static IrExpr? Cut(IrExpr expression)
    => expression is IrIntrinsic { Op: IrIntrinsicOp.FormatEcma, Arguments: [IrConvert { Type.Kind: IrTypeKind.I64, Operand: { Type.Kind: IrTypeKind.F64 } number }] } ? number : null;

  private static IrModule Rewrite(IrModule module, Func<IrExpr, IrExpr?> rewrite)
    => LibraryLegalization.Lower(module, () => throw new UnreachableException("The rewrite calls no function of a library."), (expression, _) => rewrite(expression));

}
