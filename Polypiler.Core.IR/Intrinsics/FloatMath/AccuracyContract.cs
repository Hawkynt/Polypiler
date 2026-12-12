using System.Globalization;
using System.Text.RegularExpressions;

namespace Polypiler.Core.IR.Intrinsics;

/// <summary>The kinds of <see cref="AccuracyContract"/> (ADR 0005, "Accuracy contracts").</summary>
public enum AccuracyKind {

  /// <summary><c>ulp(n)</c>: the reference error is at most <c>n</c>.</summary>
  Ulp,

  /// <summary><c>cr</c>: correctly rounded, ties to even.</summary>
  CorrectlyRounded,

  /// <summary><c>library(&lt;name&gt;)</c>: identical to the named external library on the source platform.</summary>
  Library

}

/// <summary>
/// The <c>accuracy</c> attribute of a floating-point operation whose contract is a ULP bound
/// (<c>docs/intrinsics-float-accuracy.md</c>): <c>ulp(n)</c>, <c>cr</c> or <c>library(&lt;name&gt;)</c>. A
/// contract is available when the registered implementation keeps it; otherwise the operation fails
/// with <see cref="Unavailable"/>.
/// </summary>
/// <param name="Kind">The kind.</param>
/// <param name="Bound">The <c>n</c> of <c>ulp(n)</c>; 0 otherwise.</param>
/// <param name="Library">The name of <c>library(&lt;name&gt;)</c>; <see langword="null"/> otherwise.</param>
public sealed partial record AccuracyContract(AccuracyKind Kind, int Bound, string? Library) {

  /// <summary><c>PLY0262</c>: the requested accuracy contract is not available for the operation.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unavailable = new("PLY0262", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}.{1}: accuracy contract '{2}' is not available ({3})", "intrinsics.floatmath.accuracy");

  /// <summary>The contract <c>cr</c>.</summary>
  public static AccuracyContract CorrectlyRounded { get; } = new(AccuracyKind.CorrectlyRounded, 0, null);

  /// <summary>The contract <c>ulp(n)</c>.</summary>
  /// <param name="bound">A positive number of ULP.</param>
  /// <returns>The contract.</returns>
  public static AccuracyContract Ulp(int bound) => new(AccuracyKind.Ulp, bound, null);

  /// <summary>The default contract of an operation: <c>ulp(n)</c> with its reference bound; <see langword="null"/> for an exact operation, which takes none.</summary>
  /// <param name="op">The operation.</param>
  /// <returns>The contract.</returns>
  public static AccuracyContract? Default(IrIntrinsicOp op)
    => FloatOperationTable.Of(op) is { Contract: { Kind: FloatContractKind.Ulp } contract } ? Ulp(contract.Bound) : null;

  /// <summary>Reads a contract as an <c>accuracy</c> attribute spells it.</summary>
  /// <param name="text">The text, such as <c>ulp(1)</c>; the spelling of <c>spec/schemas/intrinsics.schema.json</c>.</param>
  /// <returns>The contract, or <see langword="null"/> when the text is none of the three kinds.</returns>
  public static AccuracyContract? Parse(string? text) {
    if (text == "cr")
      return CorrectlyRounded;

    var match = Spelling().Match(text ?? string.Empty);
    if (!match.Success)
      return null;

    if (match.Groups["library"].Success)
      return new(AccuracyKind.Library, 0, match.Groups["library"].Value);

    return Ulp(int.Parse(match.Groups["bound"].Value, NumberStyles.None, CultureInfo.InvariantCulture));
  }

  /// <summary>
  /// Whether an operation in a format can keep a contract: <c>cr</c> and <c>ulp(n)</c> where the
  /// registered portable implementation is that close to the correctly rounded result, never on an
  /// exact operation, never <c>ulp(n)</c> under the profile <c>strict</c>, and <c>library(&lt;name&gt;)</c>
  /// only where an implementation identical to that library is registered, which none is yet.
  /// </summary>
  /// <param name="op">The operation.</param>
  /// <param name="format">The format of its result.</param>
  /// <param name="text">The contract as written.</param>
  /// <param name="strict">Whether the profile is <c>strict</c>.</param>
  /// <returns><see langword="null"/> when available; otherwise <c>PLY0262</c>.</returns>
  public static Diagnostic? Check(IrIntrinsicOp op, IrType format, string text, bool strict = false) {
    var reason = Reason(op, format, Parse(text), strict);
    return reason is null ? null : Unavailable.At(string.Format(CultureInfo.InvariantCulture, Unavailable.MessageFormat, op, format, text, reason));
  }

  private static string? Reason(IrIntrinsicOp op, IrType format, AccuracyContract? contract, bool strict) {
    if (contract is null)
      return "the contracts are ulp(n) with n > 0, cr and library(<name>)";
    if (FloatOperationTable.Of(op) is not { } operation)
      return "it is not a floating-point operation";
    if (!format.IsFloat)
      return $"the operation has no {format} form";
    if (operation.Contract.Kind == FloatContractKind.Exact)
      return "the operation is exact and takes no accuracy contract";

    return contract.Kind switch {
      AccuracyKind.CorrectlyRounded when operation.Contract.HelperDistance != 0 => "no correctly rounded implementation is registered",
      AccuracyKind.Ulp when strict => "the profile strict refuses ulp(n)",
      AccuracyKind.Ulp when operation.Contract.HelperDistance > contract.Bound => $"the registered implementation is within {operation.Contract.HelperDistance} ULP",
      AccuracyKind.Library => $"no implementation identical to the library '{contract.Library}' is registered",
      _ => null
    };
  }

  /// <summary>The contract as the attribute spells it.</summary>
  public override string ToString() => this.Kind switch {
    AccuracyKind.CorrectlyRounded => "cr",
    AccuracyKind.Library => $"library({this.Library})",
    _ => $"ulp({this.Bound})"
  };

  [GeneratedRegex(@"^(?:ulp\((?<bound>[1-9][0-9]{0,8})\)|library\((?<library>[A-Za-z0-9_.-]+)\))$")]
  private static partial Regex Spelling();

}
