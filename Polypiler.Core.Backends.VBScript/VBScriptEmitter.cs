using System;
using System.Linq;
using System.Collections.Generic;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.VBScript;

/// <summary>
/// Emits verified IR modules as standalone <c>Option Explicit</c> VBScript 5.8 scripts (<c>.vbs</c>)
/// runnable under Windows Script Host (<c>cscript //Nologo</c>).
/// </summary>
public static partial class VBScriptEmitter {

  /// <summary>A construct cannot be emitted as VBScript.</summary>
  public const string UnsupportedConstructCode = "PLY2650";

  /// <summary>A type has no VBScript representation in the chosen profile.</summary>
  public const string UnsupportedTypeCode = "PLY2651";

  /// <summary>An intrinsic cannot be emitted as VBScript.</summary>
  public const string UnsupportedIntrinsicCode = "PLY2652";

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedConstructCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedConstruct = new(
    UnsupportedConstructCode,
    DiagnosticSeverity.Error,
    ExitCode.UnsupportedConstruct,
    "construct '{0}' cannot be emitted as VBScript",
    "vbscript.backend.construct");

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedTypeCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedType = new(
    UnsupportedTypeCode,
    DiagnosticSeverity.Error,
    ExitCode.UnsupportedConstruct,
    "type '{0}' has no VBScript representation in profile '{1}'",
    "vbscript.backend.type");

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedIntrinsicCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedIntrinsic = new(
    UnsupportedIntrinsicCode,
    DiagnosticSeverity.Error,
    ExitCode.UnsupportedConstruct,
    "intrinsic '{0}' cannot be emitted as VBScript",
    "vbscript.backend.intrinsic");

  /// <summary>The runtime key in <c>tooling/toolchains.lock</c>.</summary>
  public const string Runtime = "cscript";

  /// <summary>
  /// Replaces floating-point, integer and sequence intrinsics that VBScript does not emit natively
  /// with calls into Polypiler's verified IR libraries.
  /// </summary>
  /// <param name="module">The IR module.</param>
  /// <param name="implementations">Supplies the precomputed float and integer library module.</param>
  /// <param name="profile">The target VBScript profile, or <see langword="null"/> for default.</param>
  /// <param name="floatMode">The floating-point mode.</param>
  /// <returns>The legalized module.</returns>
  /// <remarks>An optional of several missing values (#2029) or of one other than Null is written as the Variant it was in VBScript.</remarks>
  public static IrModule Legalize(IrModule module, Func<IrModule> implementations, VBScriptProfile? profile = null, FloatMode floatMode = FloatMode.Accurate) {
    // Selection runs first (ADR 0400): until #2195 the chosen part of every alternative.
    module = AlternativeSelection.Select(module);
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(implementations);
    module = IrMissingSets.ToVariants(module, type => type.Missing == IrMissing.Null);
    _ = profile;
    _ = floatMode;
    var floats = FloatLegalization.Rewrite(VBScriptLibrary.WritesFloat);
    var integers = VBScriptLibrary.Rewrite();
    return LibraryLegalization.Lower(
      SequenceFusion.Run(IrBlockValues.Lower(module, IrBlockValueForms.None)),
      implementations,
      (expression, calls) => floats(expression, calls) ?? integers(expression, calls) ?? SequenceLegalization.Rewrite(expression, calls));
  }

  /// <summary>Checks whether a module can be emitted for the chosen VBScript profile.</summary>
  /// <param name="module">The IR module.</param>
  /// <param name="profile">The VBScript profile, or <see langword="null"/> for default.</param>
  /// <returns>The verification and backend diagnostics; empty when emission will succeed.</returns>
  public static IReadOnlyList<Diagnostic> Check(IrModule module, VBScriptProfile? profile = null) {
    if (AlternativeSelection.Refusals(module, "VBScript") is { Count: > 0 } alternatives)
      return alternatives;

    ArgumentNullException.ThrowIfNull(module);
    var problems = IrVerifier.Verify(module).Concat(IrExceptionClass.KindRefusals(module, "VBScript").Select(refusal => UnsupportedConstruct.At(refusal))).Concat(IrCursors.Refusals(module, "VBScript").Select(refusal => UnsupportedConstruct.At(refusal))).ToList();
    if (problems.Count > 0)
      return problems;

    // VBScript has no volatile access (#146).
    var volatiles = IrVolatileTypes.Of(module);
    if (volatiles.Count > 0)
      return [.. volatiles.Select(use => Diagnostic.Create(UnsupportedType, null, use.Type.ToString(), (profile ?? VBScriptProfile.Default).Name) with { Cause = $"function {use.Function}" })];

    // This target has no form of a reference to storage yet: C#, JavaScript and Python write them (#1997, ADR 0013).
    var references = IrReferences.Of(module);
    if (references.Count > 0)
      return [.. references.Select(function => Diagnostic.Create(UnsupportedConstruct, null, "reference to storage") with { Cause = $"function {function}" })];

    // The bit casts, checked reinterpretations and overlay unions of #375 have no target form yet (docs/reference/overlays.md).
    var overlays = IrOverlays.Of(module);
    if (overlays.Count > 0)
      return [.. overlays.Select(name => Diagnostic.Create(UnsupportedConstruct, null, "bit cast or overlay union") with { Cause = $"in {name}" })];
    // The packed records and packed loads and stores of #377 have no target form yet (docs/reference/packed-bit-fields.md).
    var packed = IrPackedFields.Of(module);
    if (packed.Count > 0)
      return [.. packed.Select(name => Diagnostic.Create(UnsupportedConstruct, null, "packed bit field") with { Cause = $"in {name}" })];

    // The streams of #378 have no target form yet (docs/reference/streams.md).
    var streams = IrStreams.Of(module);
    if (streams.Count > 0)
      return [.. streams.Select(name => Diagnostic.Create(UnsupportedConstruct, null, "stream") with { Cause = $"in {name}" })];

    // A map or a set in the JVM's order (#2777) has no form here; the C# backend keeps it.
    var javaHashed = IrCollections.JavaHashed(module);
    if (javaHashed.Count > 0)
      return [.. javaHashed.Select(name => Diagnostic.Create(UnsupportedConstruct, null, "a map or a set in the JVM's order") with { Cause = $"in {name}" })];

    // A digest (#2993) has no form here; the C# backend keeps it.
    var digests = IrHostDigests.Of(module);
    if (digests.Count > 0)
      return [.. digests.Select(name => Diagnostic.Create(UnsupportedConstruct, null, "a digest") with { Cause = $"in {name}" })];

    var writer = new Writer(profile ?? VBScriptProfile.Default, VBScriptEmitOptions.Default);
    writer.EmitModule(module);
    return writer.Problems;
  }

  /// <summary>Emits a verified IR module as a VBScript 5.8 script file.</summary>
  /// <param name="module">The IR module.</param>
  /// <param name="profile">The VBScript profile, or <see langword="null"/> for default.</param>
  /// <param name="options">Optional emission options.</param>
  /// <returns>The generated <c>.vbs</c> file.</returns>
  /// <exception cref="ArgumentException">The module fails verification or contains an unsupported construct.</exception>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module, VBScriptProfile? profile = null, VBScriptEmitOptions? options = null)
    => EmitTarget(module, profile, options).Files;

  /// <summary>Emits a verified IR module and returns a <see cref="TargetEmission"/> for the CLI pipeline.</summary>
  /// <param name="module">The IR module.</param>
  /// <param name="profile">The VBScript profile, or <see langword="null"/> for default.</param>
  /// <param name="options">Optional emission options.</param>
  /// <returns>The emitted files and target pass applications.</returns>
  /// <exception cref="ArgumentException">The module fails verification or contains an unsupported construct.</exception>
  public static TargetEmission EmitTarget(IrModule module, VBScriptProfile? profile = null, VBScriptEmitOptions? options = null) {
    ArgumentNullException.ThrowIfNull(module);
    var effectiveProfile = profile ?? VBScriptProfile.Default;
    var effectiveOptions = options ?? VBScriptEmitOptions.Default;
    var problems = IrVerifier.Verify(module).Concat(IrExceptionClass.KindRefusals(module, "VBScript").Select(refusal => UnsupportedConstruct.At(refusal))).Concat(IrCursors.Refusals(module, "VBScript").Select(refusal => UnsupportedConstruct.At(refusal))).ToList();
    if (problems.Count > 0)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {problems[0].Message}.", nameof(module));

    var writer = new Writer(effectiveProfile, effectiveOptions);
    var files = writer.EmitModule(module);
    if (writer.Problems.Count > 0)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {writer.Problems[0].Message}.", nameof(module));

    return new(files, []);
  }

}
