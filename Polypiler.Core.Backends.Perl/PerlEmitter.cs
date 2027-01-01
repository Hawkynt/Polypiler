using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.Perl;

/// <summary>
/// Emits verified IR modules as standalone plain Perl 5 modules in CPAN layout (<c>lib/…</c>, plus
/// <c>t/….t</c> with <c>Test::More</c> when test functions are present). Output uses core modules
/// only, requires 64-bit Perl integers and runs cleanly under <c>use strict; use warnings;</c>.
/// </summary>
public static partial class PerlEmitter {

  /// <summary>The runtime key in <c>tooling/toolchains.lock</c>.</summary>
  public const string Runtime = "perl";

  /// <summary>A type has no Perl representation in the chosen profile.</summary>
  public const string TypeUnsupportedCode = "PLY1750";

  /// <summary>An operation cannot be emitted as Perl.</summary>
  public const string OperationUnsupportedCode = "PLY1751";

  /// <summary>A control-flow construct has no Perl form.</summary>
  public const string ControlUnsupportedCode = "PLY1758";

  /// <summary>A pointer construct cannot be represented in Perl.</summary>
  public const string PointerUnsupportedCode = "PLY1766";

  /// <summary>A live reinterpreting view is not supported by the Perl backend.</summary>
  public const string OverlayUnsupportedCode = "PLY1767";

  /// <summary>Two exports map to the same Perl name or a name is empty after mapping.</summary>
  public const string NameCollisionCode = "PLY1774";

  /// <summary>An export signature uses a construct the Perl backend cannot expose.</summary>
  public const string ExportUnsupportedCode = "PLY1775";

  /// <summary>A construct is beyond the Perl backend's plain-Perl subset.</summary>
  public const string TypesUnsupportedCode = "PLY1782";

  /// <summary>A trap kind has no Perl mapping.</summary>
  public const string TrapUnsupportedCode = "PLY1783";

  /// <summary>Registered diagnostic descriptor for <see cref="TypeUnsupportedCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor TypeUnsupported = new(TypeUnsupportedCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "type '{0}' has no Perl representation in profile '{1}'", "perl.backend.type");

  /// <summary>Registered diagnostic descriptor for <see cref="OperationUnsupportedCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor OperationUnsupported = new(OperationUnsupportedCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "operation '{0}' cannot be emitted as Perl", "perl.backend.operation");

  /// <summary>Registered diagnostic descriptor for <see cref="ControlUnsupportedCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ControlUnsupported = new(ControlUnsupportedCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "control construct '{0}' has no Perl form", "perl.backend.control");

  /// <summary>Registered diagnostic descriptor for <see cref="PointerUnsupportedCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor PointerUnsupported = new(PointerUnsupportedCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "pointer '{0}' cannot be represented in Perl", "perl.backend.pointer");

  /// <summary>Registered diagnostic descriptor for <see cref="OverlayUnsupportedCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor OverlayUnsupported = new(OverlayUnsupportedCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "a live view of '{0}' as '{1}' is not supported by the Perl backend; use explicit loads and stores", "perl.backend.overlay");

  /// <summary>Registered diagnostic descriptor for <see cref="NameCollisionCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NameCollision = new(NameCollisionCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "{0}", "perl.backend.names");

  /// <summary>Registered diagnostic descriptor for <see cref="ExportUnsupportedCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ExportUnsupported = new(ExportUnsupportedCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "the signature of export '{0}' uses '{1}', which the Perl backend cannot expose", "perl.backend.export");

  /// <summary>Registered diagnostic descriptor for <see cref="TypesUnsupportedCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor TypesUnsupported = new(TypesUnsupportedCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "'{0}' is beyond the Perl backend's plain-Perl subset (hash records, constants, undef, die/eval)", "perl.backend.types");

  /// <summary>Registered diagnostic descriptor for <see cref="TrapUnsupportedCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor TrapUnsupported = new(TrapUnsupportedCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "trap kind '{0}' has no Perl mapping", "perl.backend.traps");

  /// <summary>The CPAN library path a module is emitted to (<c>lib/…</c>).</summary>
  /// <param name="module">The IR module.</param>
  /// <param name="options">Optional emission options overriding the package name.</param>
  /// <returns>The relative path of the generated <c>.pm</c> file.</returns>
  public static string FileName(IrModule module, PerlEmitOptions? options = null) {
    ArgumentNullException.ThrowIfNull(module);
    var package = options?.PackageName is { Length: > 0 } custom ? custom : PerlNaming.Package(module.Name);
    return PerlNaming.PackagePath(package);
  }

  /// <summary>Whether the Perl backend writes a floating-point intrinsic directly instead of lowering via the portable float library.</summary>
  /// <param name="intrinsic">The intrinsic node.</param>
  /// <returns><see langword="true"/> when the emitter writes it natively.</returns>
  public static bool Writes(IrIntrinsic intrinsic) {
    ArgumentNullException.ThrowIfNull(intrinsic);
    return !FloatLegalization.IsReplaceable(intrinsic);
  }

  /// <summary>
  /// Replaces floating-point and integer intrinsics that Perl does not emit natively with calls to
  /// Polypiler's verified IR libraries.
  /// </summary>
  /// <param name="module">The IR module.</param>
  /// <param name="implementations">Supplies the precomputed float and integer library module.</param>
  /// <param name="profile">The target Perl profile.</param>
  /// <param name="mode">The floating-point mode.</param>
  /// <param name="passes">Whether O0030 (<see cref="IntegralFloatNarrowing"/>) runs; it does by default.</param>
  /// <returns>The legalized module.</returns>
  public static IrModule Legalize(IrModule module, Func<IrModule> implementations, PerlProfile? profile = null, FloatMode mode = FloatMode.Accurate, TargetPassOptions? passes = null) {
    // Selection runs first (ADR 0400): until #2195 the chosen part of every alternative.
    module = AlternativeSelection.Select(module);
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(implementations);
    // O0030 before the floats are legalized: integral float arithmetic as perl's integers.
    module = IntegralFloatNarrowing.Run(module, IrType.I64, passes);
    _ = profile;
    _ = mode;
    var floats = FloatLegalization.Rewrite(Writes);
    var integers = PerlLibrary.Rewrite();
    var wrappers = IrWrappers.Of(module);
    // A statement inside an expression is the call of a closure made where it stands: perl's closures
    // share the variables they capture with the sub around them (#1994).
    var lowered = LibraryLegalization.Lower(SequenceFusion.Run(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), implementations,
      (expression, calls) => wrappers.Rewrite(expression) ?? floats(expression, calls) ?? integers(expression, calls) ?? SequenceLegalization.Rewrite(expression, calls));
    // O0001 once more over what the narrowing and the copied-in helpers leave (#3526): the wrap of a wrap, i32(u32(x)) of an i32 x, and
    // the test x == x of an index that is an integer now.
    return new O0001ConstantFolding().Run(lowered, _ => true, (_, _) => { });
  }

  /// <summary>Checks whether a module can be emitted for the chosen Perl profile.</summary>
  /// <param name="module">The IR module.</param>
  /// <param name="profile">The Perl profile, or <see langword="null"/> for default.</param>
  /// <param name="options">Optional emission options.</param>
  /// <returns>The verification and backend diagnostics; empty when emission will succeed.</returns>
  public static IReadOnlyList<Diagnostic> Check(IrModule module, PerlProfile? profile = null, PerlEmitOptions? options = null) {
    if (AlternativeSelection.Refusals(module, "Perl") is { Count: > 0 } alternatives)
      return alternatives;

    ArgumentNullException.ThrowIfNull(module);
    var problems = IrVerifier.Verify(module).Concat(IrExceptionClass.KindRefusals(module, "Perl").Select(refusal => OperationUnsupported.At(refusal))).Concat(IrCursors.Refusals(module, "Perl").Select(refusal => OperationUnsupported.At(refusal))).ToList();
    if (problems.Count > 0)
      return problems;

    // Perl has no volatile access (#146).
    var volatiles = IrVolatileTypes.Of(module);
    if (volatiles.Count > 0)
      return [.. volatiles.Select(use => Diagnostic.Create(TypeUnsupported, null, use.Type.ToString(), (profile ?? PerlProfile.Default).Name) with { Cause = $"function {use.Function}" })];

    // This target has no form of a reference to storage yet: C#, JavaScript and Python write them (#1997, ADR 0013).
    var references = IrReferences.Of(module);
    if (references.Count > 0)
      return [.. references.Select(function => Diagnostic.Create(OperationUnsupported, null, "reference to storage") with { Cause = $"function {function}" })];

    // The bit casts, checked reinterpretations and overlay unions of #375 have no target form yet (docs/reference/overlays.md).
    var overlays = IrOverlays.Of(module);
    if (overlays.Count > 0)
      return [.. overlays.Select(name => Diagnostic.Create(OperationUnsupported, null, "bit cast or overlay union") with { Cause = $"in {name}" })];
    // The packed records and packed loads and stores of #377 have no target form yet (docs/reference/packed-bit-fields.md).
    var packed = IrPackedFields.Of(module);
    if (packed.Count > 0)
      return [.. packed.Select(name => Diagnostic.Create(OperationUnsupported, null, "packed bit field") with { Cause = $"in {name}" })];

    // The streams of #378 have no target form yet (docs/reference/streams.md).
    var streams = IrStreams.Of(module);
    if (streams.Count > 0)
      return [.. streams.Select(name => Diagnostic.Create(OperationUnsupported, null, "stream") with { Cause = $"in {name}" })];

    // A map or a set in the JVM's order (#2777) has no form here; the C# backend keeps it.
    var csharpOnly = IrCollections.CSharpOnlyKeyed(module);
    if (csharpOnly.Count > 0)
      return [.. csharpOnly.Select(item => Diagnostic.Create(OperationUnsupported, null, item.Construct) with { Cause = $"in {item.Name}" })];

    // A digest (#2993) has no form here; the C# backend keeps it.
    var digests = IrHostDigests.Of(module);
    if (digests.Count > 0)
      return [.. digests.Select(name => Diagnostic.Create(OperationUnsupported, null, "a digest") with { Cause = $"in {name}" })];

    var writer = new Writer(profile ?? PerlProfile.Default, options ?? PerlEmitOptions.Default);
    writer.EmitModule(module);
    return writer.Problems;
  }

  /// <summary>Emits a verified IR module as Perl 5 files.</summary>
  /// <param name="module">The IR module.</param>
  /// <param name="profile">The Perl profile, or <see langword="null"/> for default.</param>
  /// <param name="options">Optional emission options.</param>
  /// <returns>The generated Perl module file and, when test functions are present, the <c>Test::More</c> test file.</returns>
  /// <exception cref="ArgumentException">The module fails verification or contains an unsupported construct.</exception>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module, PerlProfile? profile = null, PerlEmitOptions? options = null)
    => EmitTarget(module, profile ?? PerlProfile.Default, options ?? PerlEmitOptions.Default).Files;

  /// <summary>Emits a verified IR module and returns a <see cref="TargetEmission"/> for the CLI pipeline.</summary>
  /// <param name="module">The IR module.</param>
  /// <param name="profile">The Perl profile.</param>
  /// <param name="options">Emission options.</param>
  /// <returns>The emitted files and target pass applications.</returns>
  public static TargetEmission EmitTarget(IrModule module, PerlProfile profile, PerlEmitOptions? options = null) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(profile);
    var effective = options ?? PerlEmitOptions.Default;
    var problems = IrVerifier.Verify(module).Concat(IrExceptionClass.KindRefusals(module, "Perl").Select(refusal => OperationUnsupported.At(refusal))).Concat(IrCursors.Refusals(module, "Perl").Select(refusal => OperationUnsupported.At(refusal))).ToList();
    if (problems.Count > 0)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {problems[0].Message}.", nameof(module));

    var writer = new Writer(profile, effective);
    var files = writer.EmitModule(module);
    if (writer.Problems.Count > 0)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {writer.Problems[0].Message}.", nameof(module));

    return new(files, []);
  }

  /// <summary>The Perl sub names assigned to each IR function of a module.</summary>
  /// <param name="module">The IR module.</param>
  /// <returns>A mapping from IR function name to Perl sub name.</returns>
  public static IReadOnlyDictionary<string, string> FunctionNames(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var writer = new Writer(PerlProfile.Default, PerlEmitOptions.Default);
    return writer.AssignFunctionNames(module);
  }

}
