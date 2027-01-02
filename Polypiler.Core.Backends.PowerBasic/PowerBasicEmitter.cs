using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Passes;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.PowerBasic;

/// <summary>
/// Emits one PowerBASIC 3.5 source file (<c>&lt;MODULE&gt;.BAS</c>) per IR module, for the dialect a
/// <see cref="PowerBasicProfile"/> names, which PB-Compiler compiles unedited. Every procedure declares
/// its variables: <c>bool</c> is an <c>INTEGER</c> holding -1 or 0, <c>u8</c> <c>BYTE</c>, <c>i8</c> and
/// <c>i16</c> <c>INTEGER</c>, <c>u16</c> <c>WORD</c>, <c>i32</c> <c>LONG</c>, <c>u32</c> <c>DWORD</c>,
/// <c>f32</c> <c>SINGLE</c>, <c>f64</c> <c>DOUBLE</c>, a string <c>STRING</c> and an array a dynamic array
/// indexed from 0. A function is a <c>FUNCTION</c> whose name carries the suffix of its result type,
/// declared by a canonical <c>DECLARE</c> line; scalars are passed <c>BYVAL</c>, arrays by reference.
/// PowerBASIC computes integer arithmetic on the x87 where it might leave the type and keeps the exact
/// value in a comparison, so every wrapping and checked result goes through a helper that reduces the
/// exact value to the type (<see cref="PowerBasicHelpers"/>), and every floating-point result is kept
/// in a variable of its type, whose store rounds it. Control flow is structured: every loop is a
/// <c>DO</c> loop, a <c>continue</c> a <c>GOTO</c> to a label before the loop's step, a switch a
/// <c>SELECT CASE</c>. A trap of the IR is the run-time error PowerBASIC raises for it: 6 overflow,
/// 11 division by zero, 9 subscript out of range (the module turns <c>$ERROR BOUNDS</c> on), 5
/// invalid argument.
/// </summary>
public static partial class PowerBasicEmitter {

  /// <summary>The code for a type that has no PowerBASIC representation in the chosen profile.</summary>
  public const string TypeUnsupported = "PLY1250";

  /// <summary>The code for an IR operation that cannot be written as PowerBASIC in the chosen profile.</summary>
  public const string Inexpressible = "PLY1251";

  /// <summary>The code for a control construct that has no PowerBASIC form.</summary>
  public const string ControlUnsupported = "PLY1255";

  /// <summary>The code for exports whose PowerBASIC names collide.</summary>
  public const string NameCollision = "PLY1265";

  /// <summary>The registered diagnostic of <see cref="TypeUnsupported"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor TypeUnsupportedDescriptor = new(TypeUnsupported, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "powerbasic.backend.type");

  /// <summary>The registered diagnostic of <see cref="Inexpressible"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor InexpressibleDescriptor = new(Inexpressible, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "powerbasic.backend.operation");

  /// <summary>The registered diagnostic of <see cref="ControlUnsupported"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ControlUnsupportedDescriptor = new(ControlUnsupported, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "powerbasic.backend.control");

  /// <summary>The registered diagnostic of <see cref="NameCollision"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NameCollisionDescriptor = new(NameCollision, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "powerbasic.backend.names");

  /// <summary>The runtime that runs the output, as <c>tooling/toolchains.lock</c> keys it.</summary>
  public const string Runtime = "pb-compiler";

  /// <summary>The run-time error number PowerBASIC raises for each trap of the IR.</summary>
  public static IReadOnlyDictionary<IrTrap, int> ErrorNumbers { get; } = new Dictionary<IrTrap, int> {
    [IrTrap.IntegerOverflow] = 6,
    [IrTrap.DivideByZero] = 11,
    [IrTrap.IndexOutOfRange] = 9,
    [IrTrap.ArgumentOutOfRange] = 5,
    [IrTrap.InvalidOperation] = 202,
    [IrTrap.NullReference] = NullReferenceError,
    [IrTrap.InvalidCast] = InvalidCastError,
    [IrTrap.CollectionModified] = CollectionModifiedError
  };

  /// <summary>Every fixed helper of the backend a module can carry, by its name, with its licence and origin.</summary>
  public static IReadOnlyDictionary<string, (string Licence, string Origin)> HelperOrigins { get; }
    = PowerBasicHelpers.Order.ToDictionary(name => name, _ => (EmittedHelper.OwnLicence, EmittedHelper.OriginOf(PowerBasicHelpers.Folder)), StringComparer.Ordinal);

  /// <summary>The name of the file a module is written to: its DOS 8.3 name, <c>&lt;MODULE&gt;.BAS</c>.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The file name.</returns>
  public static string FileName(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return PowerBasicNaming.FileName(module.Name);
  }

  /// <summary>Emits a module for the default profile, printed after the target passes.</summary>
  /// <param name="module">A legalized module that <see cref="Check"/> accepts.</param>
  /// <returns>The generated file.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed or cannot be written as PowerBASIC.</exception>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module) => Emit(module, PowerBasicProfile.Default, TargetPassOptions.Default).Files;

  /// <summary>Emits a module: builds its syntax tree, runs the target passes the options let run and prints the tree.</summary>
  /// <param name="module">A module, legalized for the profile, that <see cref="Check"/> accepts.</param>
  /// <param name="profile">The dialect to write.</param>
  /// <param name="passes">Which target passes run.</param>
  /// <returns>The generated file and what the passes changed.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed or cannot be written as PowerBASIC.</exception>
  public static TargetEmission Emit(IrModule module, PowerBasicProfile profile, TargetPassOptions passes) {
    var (result, helpers) = Built(module, profile, passes);
    var text = PbPrinter.Print(result.Tree);
    var texts = result.Tree.Declarations.OfType<PbProcedure>().ToDictionary(procedure => procedure.Name, PbPrinter.Print, StringComparer.Ordinal);
    var measured = EmittedHelper.Measure([.. helpers.Select(helper => helper with { Text = texts.GetValueOrDefault(helper.Name, "") })], text);
    return new([new GeneratedFile(FileName(module), text) { Helpers = measured }], result.Applications);
  }

  /// <summary>The syntax tree of a module after the target passes the options let run: what <see cref="Emit(IrModule, PowerBasicProfile, TargetPassOptions)"/> prints.</summary>
  /// <param name="module">A module, legalized for the profile, that <see cref="Check"/> accepts.</param>
  /// <param name="profile">The dialect to write.</param>
  /// <param name="passes">Which target passes run.</param>
  /// <returns>The tree and what the passes changed.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed or cannot be written as PowerBASIC.</exception>
  public static TargetPipelineResult<PbModule> Build(IrModule module, PowerBasicProfile profile, TargetPassOptions passes) => Built(module, profile, passes).Result;

  private static (TargetPipelineResult<PbModule> Result, IReadOnlyList<HelperText> Helpers) Built(IrModule module, PowerBasicProfile profile, TargetPassOptions passes) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(profile);
    ArgumentNullException.ThrowIfNull(passes);
    if (Check(module, profile).FirstOrDefault() is { } problem)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {problem.Message}.", nameof(module));

    var release = PowerBasicTargetPasses.RegionRelease;
    var writer = new Writer(profile) { Releases = passes.Level != OptimizationLevel.None && !passes.Disabled.Contains(release.Id) };
    var tree = writer.Module(SequenceFusion.Run(module));
    var result = PowerBasicTargetPasses.Pipeline.Run(tree, profile, passes);
    IReadOnlyList<TargetPassApplication> regions = [.. writer.RegionReport.Select(line => new TargetPassApplication(release.Id, release.Name, line))];
    return (result with { Applications = [.. regions, .. result.Applications] }, writer.Helpers);
  }

  /// <summary>Says why a module cannot be emitted for a profile.</summary>
  /// <param name="module">The module, legalized for the profile.</param>
  /// <param name="profile">The dialect to write.</param>
  /// <returns>
  /// The findings of <see cref="IrVerifier"/> for an ill-typed module; otherwise one diagnostic per
  /// type, operation, control construct or name PowerBASIC cannot carry. Empty when the module can be emitted.
  /// </returns>
  public static IReadOnlyList<Diagnostic> Check(IrModule module, PowerBasicProfile profile) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(profile);
    if (AlternativeSelection.Refusals(module, "PowerBASIC") is { Count: > 0 } alternatives)
      return alternatives;

    module = SequenceFusion.Run(module);
    var problems = IrVerifier.Verify(module).Concat(IrExceptionClass.KindRefusals(module, "PowerBASIC").Select(refusal => InexpressibleDescriptor.At(refusal))).Concat(IrCursors.Refusals(module, "PowerBASIC").Select(refusal => InexpressibleDescriptor.At(refusal))).ToList();
    if (problems.Count > 0)
      return problems;

    var references = IrReferences.Of(module);
    if (references.Count > 0)
      return [.. references.Select(function => InexpressibleDescriptor.At($"'reference to storage' cannot be expressed in PowerBASIC profile '{profile.Name}'") with { Cause = $"function {function}" })];
    var overlays = IrOverlays.Of(module);
    if (overlays.Count > 0)
      return [.. overlays.Select(name => InexpressibleDescriptor.At($"'bit cast or overlay union' cannot be expressed in PowerBASIC profile '{profile.Name}'") with { Cause = $"in {name}" })];
    var packed = IrPackedFields.Of(module);
    if (packed.Count > 0)
      return [.. packed.Select(name => InexpressibleDescriptor.At($"'packed bit field' cannot be expressed in PowerBASIC profile '{profile.Name}'") with { Cause = $"in {name}" })];
    var streams = IrStreams.Of(module);
    if (streams.Count > 0)
      return [.. streams.Select(name => InexpressibleDescriptor.At($"'stream' cannot be expressed in PowerBASIC profile '{profile.Name}'") with { Cause = $"in {name}" })];

    // A map or a set in the JVM's order (#2777) has no form here; the C# backend keeps it.
    var csharpOnly = IrCollections.CSharpOnlyKeyed(module);
    if (csharpOnly.Count > 0)
      return [.. csharpOnly.Select(item => InexpressibleDescriptor.At($"'{item.Construct}' cannot be expressed in PowerBASIC profile '{profile.Name}'") with { Cause = $"in {item.Name}" })];

    // A digest (#2993) has no form here; the C# backend keeps it.
    var digests = IrHostDigests.Of(module);
    if (digests.Count > 0)
      return [.. digests.Select(name => InexpressibleDescriptor.At($"'a digest' cannot be expressed in PowerBASIC profile '{profile.Name}'") with { Cause = $"in {name}" })];

    var writer = new Writer(profile);
    writer.Module(module);
    return writer.Problems;
  }

  /// <summary>
  /// Whether the backend writes a floating-point operation of the table itself: the square root, the
  /// roundings, the absolute value, the minimum, the maximum, the sign and the moves between a float and
  /// its bits, some by PowerBASIC's own functions and the others by helpers of the runtime.
  /// </summary>
  /// <param name="intrinsic">The operation.</param>
  /// <returns>Whether the backend writes it.</returns>
  public static bool Writes(IrIntrinsic intrinsic) {
    ArgumentNullException.ThrowIfNull(intrinsic);
    return intrinsic.Op is IrIntrinsicOp.Sqrt or IrIntrinsicOp.Abs or IrIntrinsicOp.Floor or IrIntrinsicOp.Truncate or IrIntrinsicOp.Ceiling
      or IrIntrinsicOp.Min or IrIntrinsicOp.Max or IrIntrinsicOp.Sign or IrIntrinsicOp.RoundEven or IrIntrinsicOp.RoundAway
      or IrIntrinsicOp.FloatBits or IrIntrinsicOp.BitsFloat;
  }

  /// <summary>
  /// The module with every floating-point operation the backend does not write replaced by its
  /// portable implementation, every operation on 64-bit integers replaced by the call of its helper of
  /// the limb library (<see cref="WideIntegerLibrary"/>, O0075), which computes with the 32-bit halves
  /// of a <c>QUAD</c>, and every other integer operation PowerBASIC has no form of replaced by the call
  /// of its helper of the library (<see cref="IntegerLibrary"/>), each copied into the module.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="implementations">Gives the libraries as one module; asked only when needed.</param>
  /// <param name="profile">The profile.</param>
  /// <returns>The module to emit.</returns>
  public static IrModule Legalize(IrModule module, Func<IrModule> implementations, PowerBasicProfile profile) {
    // Selection runs first (ADR 0400): until #2195 the chosen part of every alternative.
    module = AlternativeSelection.Select(module);
    ArgumentNullException.ThrowIfNull(profile);
    // No object is seen outside a PowerBASIC program, so a field nothing reads goes (O0334, #2821).
    module = PowerBasicUnreadFields.Run(module);
    // A span in a variable is an array with its bounds (#4574).
    var spans = PowerBasicSpans.Run(module);
    // A view an operation takes as it is made is a copy or a loop over the array (#3587).
    module = PowerBasicViews.Run(spans.Module);
    // The text of a double that is an integer by its form is the integer's, without the helpers of any double (#3623).
    module = PowerBasicIntegerTexts.Run(module);
    var floats = FloatLegalization.Rewrite(intrinsic => !FloatLegalization.IsReplaceable(intrinsic) || Writes(intrinsic));
    LibraryRewrite integers = (expression, calls) => expression is IrIntrinsic intrinsic && intrinsic.Arguments.Count > 0 && IntegerLibrary.Operand(intrinsic).IsInteger
      ? IntegerLibrary.Call(intrinsic, calls) : null;
    module = PowerBasicSpans.Prove(spans with { Module = IrBlockValues.Lower(module, IrBlockValueForms.None) });
    return LibraryLegalization.Lower(SequenceFusion.Run(module), implementations,
      (expression, calls) => floats(expression, calls) ?? (WritesLong(expression, profile) ? null : WideIntegerLibrary.Call(expression, calls)) ?? integers(expression, calls) ?? SequenceLegalization.Rewrite(expression, calls));
  }

  /// <summary>
  /// Whether the backend writes an operation on 64-bit integers as PowerBASIC's own, which computes it
  /// exactly: equality, the bitwise operators and their complement on either type; an ordering of a
  /// <c>QUAD</c>; and, where the dialect has the <c>QWORD</c>, an ordering of one and its sum,
  /// difference, product, quotient and remainder, which wrap as the IR's do; and a narrower integer
  /// widened to a 64-bit one whose range holds it. Everything else - a
  /// <c>QUAD</c> sum, difference or product past its range, which the x87 does not wrap; a signed
  /// quotient, whose smallest value by -1 must overflow; a shift; a conversion; an unsigned operation
  /// without the <c>QWORD</c> - stays with the limb library.
  /// </summary>
  /// <param name="expression">The expression.</param>
  /// <param name="profile">The profile.</param>
  /// <returns>Whether it is written as it is.</returns>
  internal static bool WritesLong(IrExpr expression, PowerBasicProfile profile) => expression switch {
    IrBinary { Left.Type: { IsLong: true, IsEnum: false } left, Right.Type.IsEnum: false } binary => binary.Op switch {
      IrBinaryOp.Equal or IrBinaryOp.NotEqual or IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor => true,
      IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual => left.IsSigned || profile.CarriesQword,
      IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Divide or IrBinaryOp.Remainder => !left.IsSigned && profile.CarriesQword,
      _ => false
    },
    IrUnary { Op: IrUnaryOp.BitNot, Type: { IsLong: true, IsEnum: false } } => true,
    IrConvert { Operand.Type: { Kind: IrTypeKind.U8 or IrTypeKind.I8 or IrTypeKind.U16 or IrTypeKind.I16 or IrTypeKind.U32 or IrTypeKind.I32 } from, Type: { IsLong: true, IsEnum: false } to } => !from.IsSigned || to.IsSigned,
    _ => false
  };

  /// <summary>The PowerBASIC name of every function of a module, with the suffix of its result type, by its name in the IR.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The names.</returns>
  public static IReadOnlyDictionary<string, string> FunctionNames(IrModule module) => FunctionNames(module, PowerBasicProfile.Default);

  /// <summary>The PowerBASIC name of every function of a module in a profile, by its name in the IR: a function with a <c>QWORD</c> result has no suffix.</summary>
  /// <param name="module">The module.</param>
  /// <param name="profile">The profile.</param>
  /// <returns>The names.</returns>
  public static IReadOnlyDictionary<string, string> FunctionNames(IrModule module, PowerBasicProfile profile) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(profile);
    return new Writer(profile).Names(module);
  }

}
