using System;
using System.Linq;
using System.Collections.Generic;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Emits verified IR modules directly as verifier-clean JVMS Chapter 4 <c>.class</c> bytecode
/// (Java 8, 17, or 21) packaged either as a deterministic <c>.jar</c> archive or standalone
/// <c>.class</c> files.
/// </summary>
public static partial class JvmEmitter {

  /// <summary>The runtime key in <c>tooling/toolchains.lock</c>.</summary>
  public const string Runtime = "jdk";

  /// <summary>An IR statement or expression construct is not supported by the JVM backend.</summary>
  public const string UnsupportedConstructCode = "PLY3150";

  /// <summary>An IR type is not supported by the JVM backend.</summary>
  public const string UnsupportedTypeCode = "PLY3151";

  /// <summary>An IR intrinsic is not supported by the JVM backend.</summary>
  public const string UnsupportedIntrinsicCode = "PLY3152";

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedConstructCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedConstruct = new(
    UnsupportedConstructCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "{0}", "jvm.backend.construct");

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedTypeCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedType = new(
    UnsupportedTypeCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "{0}", "jvm.backend.type");

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedIntrinsicCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedIntrinsic = new(
    UnsupportedIntrinsicCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "{0}", "jvm.backend.intrinsic");

  /// <summary>
  /// O0030 as the JVM's legalization runs it (#3018): the expressions of integral floats converted to an
  /// integer or compared, the float variables they write and the functions of their results, computed
  /// with <c>int</c> and <c>long</c> (<see cref="IrIntegralFloats"/>).
  /// </summary>
  public static PassEntry IntegralFloats => IntegralFloatNarrowing.Entry;

  /// <summary>
  /// Replaces floating-point and integer intrinsics that the JVM backend does not emit natively
  /// with calls into Polypiler's verified IR libraries.
  /// </summary>
  /// <param name="module">The IR module to legalize.</param>
  /// <param name="implementations">Supplies the precomputed float and integer helper library module.</param>
  /// <param name="profile">The target JVM profile, or <see langword="null"/> for default.</param>
  /// <param name="floatMode">The floating-point accuracy mode.</param>
  /// <param name="passes">Whether <see cref="IntegralFloats"/> and <see cref="OperatorCalls"/> run; they do by default.</param>
  /// <returns>The legalized IR module.</returns>
  public static IrModule Legalize(IrModule module, Func<IrModule> implementations, JvmProfile? profile = null, FloatMode floatMode = FloatMode.Accurate, TargetPassOptions? passes = null) {
    // Selection runs first (ADR 0400): until #2195 the chosen part of every alternative.
    module = AlternativeSelection.Select(module);
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(implementations);
    _ = profile;
    module = JvmReferences.Lower(module);
    // In front of all that asks for a length or an index: those of an array are known better than those of a view (#3736).
    if ((passes ?? TargetPassOptions.Default).Level != OptimizationLevel.None)
      module = JvmWholeViews.Run(module);

    module = JvmWords.Run(module);
    // O0030 before the floats are legalized, in int and long; and again over the helpers of the library the
    // legalization adds, so that a second legalization finds nothing to do. What conditions bound comes first (#3198),
    // behind the calls that only convert a number (#3460) and the elements that may be missing (#3463).
    if ((passes ?? TargetPassOptions.Default) is var options && options.Level != OptimizationLevel.None && !options.Disabled.Contains(IntegralFloats.Id)) {
      var conversions = JvmConversionCalls.Of(module);
      module = JvmWholeCopies.Run(JvmMissingElements.Run(LibraryLegalization.Lower(module, implementations, (expression, _) => conversions.Rewrite(expression))), passes);
    }

    module = IntegralFloatNarrowing.Run(module, IrType.I64, passes);
    // Behind the floats: an index that is an integer now has a range (#3666).
    if ((passes ?? TargetPassOptions.Default).Level != OptimizationLevel.None)
      module = JvmKnownLengths.Run(module);

    var floats = FloatLegalization.Rewrite(intrinsic => floatMode == FloatMode.Accurate && JvmLibrary.WritesFloat(intrinsic));
    var ecma = JvmLibrary.EcmaRewrite();
    var integers = JvmLibrary.IntegerRewrite();
    var legalized = LibraryLegalization.Lower(SequenceFusion.Run(LowerBlockValues(module)), implementations,
      (expression, calls) => floats(expression, calls) ?? ecma(expression, calls) ?? integers(expression, calls) ?? SequenceLegalization.Rewrite(expression, calls));
    // Last: O0030 knows the functions of its results by their calls.
    return WithListSizes(OperatorCalls.Run(IntegralFloatNarrowing.Run(legalized, IrType.I64, passes), passes), passes ?? TargetPassOptions.Default);
  }

  /// <summary>
  /// O0648 (#4941): a new list gets the number of elements a counted loop appends. It runs behind the passes of the
  /// floats, since the counters of JavaScript are integers only then; a list that has its size keeps it.
  /// </summary>
  private static IrModule WithListSizes(IrModule module, TargetPassOptions passes) {
    var sizes = new ReserveKnownSize();
    return passes.Level == OptimizationLevel.None || passes.Disabled.Contains(sizes.Id) ? module : sizes.Run(module, _ => true, (_, _) => { });
  }

  /// <summary>The classfile version of Java 9, the first with <c>java.lang.invoke.VarHandle</c> (#2049).</summary>
  private const int VarHandleMajorVersion = 53;

  private const string VarHandleClass = "java/lang/invoke/VarHandle";

  private const string VarHandleDescriptor = "L" + VarHandleClass + ";";

  /// <summary>Checks whether an IR module can be emitted for the chosen JVM profile.</summary>
  /// <param name="module">The IR module to check.</param>
  /// <param name="profile">The target JVM profile, or <see langword="null"/> for default.</param>
  /// <returns>Verification and backend diagnostics; empty when emission will succeed.</returns>
  public static IReadOnlyList<Diagnostic> Check(IrModule module, JvmProfile? profile = null) {
    if (AlternativeSelection.Refusals(module, "JVM bytecode") is { Count: > 0 } alternatives)
      return alternatives;

    ArgumentNullException.ThrowIfNull(module);
    var problems = IrVerifier.Verify(module).Concat(IrExceptionClass.KindRefusals(module, "JVM bytecode").Select(refusal => UnsupportedConstruct.At(refusal))).Concat(IrCursors.Refusals(module, "JVM bytecode").Select(refusal => UnsupportedConstruct.At(refusal))).ToList();
    if (problems.Count > 0)
      return problems;

    // An array element is volatile on the JVM only through a VarHandle (#2049), which Java 9 (classfile 53) brought.
    var volatiles = IrVolatileTypes.Of(module);
    if (volatiles.Count > 0 && (profile ?? JvmProfile.Default).MajorVersion < VarHandleMajorVersion)
      return [.. volatiles.Select(use => UnsupportedType.At($"type '{use.Type}' in function '{use.Function}' is not supported by the JVM backend"))];

    // Legalization writes the references to storage as arrays and boxes (#3104, ADR 0013); a module without it keeps them.
    var references = IrReferences.Of(module);
    if (references.Count > 0)
      return [.. references.Select(function => UnsupportedConstruct.At($"a reference to storage in function '{function}' is not supported by the JVM backend"))];

    // The bit casts, checked reinterpretations and overlay unions of #375 have no target form yet (docs/reference/overlays.md).
    var overlays = IrOverlays.Of(module);
    if (overlays.Count > 0)
      return [.. overlays.Select(name => UnsupportedConstruct.At($"a bit cast or overlay union in '{name}' is not supported by the JVM backend"))];
    // The packed records and packed loads and stores of #377 have no target form yet (docs/reference/packed-bit-fields.md).
    var packed = IrPackedFields.Of(module);
    if (packed.Count > 0)
      return [.. packed.Select(name => UnsupportedConstruct.At($"a packed bit field in '{name}' is not supported by the JVM backend"))];

    // The streams of #378 have no target form yet (docs/reference/streams.md).
    var streams = IrStreams.Of(module);
    if (streams.Count > 0)
      return [.. streams.Select(name => UnsupportedConstruct.At($"a stream in '{name}' is not supported by the JVM backend"))];

    // A map or a set in the JVM's order (#2777) has no form here; the C# backend keeps it.
    var csharpOnly = IrCollections.CSharpOnlyKeyed(module);
    if (csharpOnly.Count > 0)
      return [.. csharpOnly.Select(item => UnsupportedConstruct.At($"{item.Construct} in '{item.Name}' is not supported by the JVM backend"))];

    // A digest (#2993) has no form here; the C# backend keeps it.
    var digests = IrHostDigests.Of(module);
    if (digests.Count > 0)
      return [.. digests.Select(name => UnsupportedConstruct.At($"a digest in '{name}' is not supported by the JVM backend"))];

    var emitter = new ModuleEmitter(module, profile ?? JvmProfile.Default, JvmEmitOptions.Default);
    var unsupported = emitter.CheckOnly();
    if (unsupported.Count > 0)
      return unsupported;

    // Only the written classes tell whether they keep the limits of the class file (#2969, #3029).
    try {
      emitter.EmitFiles();
      return [];
    } catch (JvmClassFileLimitException limit) {
      return [UnsupportedConstruct.At(limit.Message)];
    }
  }

  /// <summary>Emits a verified IR module as JVM bytecode (<c>.jar</c> or <c>.class</c>).</summary>
  /// <param name="module">The verified IR module.</param>
  /// <param name="profile">The target JVM profile, or <see langword="null"/> for default.</param>
  /// <param name="options">Optional packaging, Java package, and main-class options.</param>
  /// <returns>The generated binary file(s).</returns>
  /// <exception cref="ArgumentException">The module fails verification or contains an unsupported construct.</exception>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module, JvmProfile? profile = null, JvmEmitOptions? options = null)
    => EmitTarget(module, profile, options).Files;

  /// <summary>Emits a verified IR module and returns a <see cref="TargetEmission"/> for the CLI pipeline.</summary>
  /// <param name="module">The verified IR module.</param>
  /// <param name="profile">The target JVM profile, or <see langword="null"/> for default.</param>
  /// <param name="options">Optional packaging, Java package, and main-class options.</param>
  /// <returns>The emitted binary file(s) and target pass applications.</returns>
  /// <exception cref="ArgumentException">The module fails verification or contains an unsupported construct.</exception>
  public static TargetEmission EmitTarget(IrModule module, JvmProfile? profile = null, JvmEmitOptions? options = null) {
    ArgumentNullException.ThrowIfNull(module);
    var effectiveProfile = profile ?? JvmProfile.Default;
    var effectiveOptions = options ?? JvmEmitOptions.Default;
    var problems = IrVerifier.Verify(module).Concat(IrExceptionClass.KindRefusals(module, "JVM bytecode").Select(refusal => UnsupportedConstruct.At(refusal))).Concat(IrCursors.Refusals(module, "JVM bytecode").Select(refusal => UnsupportedConstruct.At(refusal))).ToList();
    if (problems.Count > 0)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {problems[0].Message}.", nameof(module));

    var emitter = new ModuleEmitter(module, effectiveProfile, effectiveOptions);
    var checkProblems = emitter.CheckOnly();
    if (checkProblems.Count > 0)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {checkProblems[0].Message}.", nameof(module));

    try {
      return new(emitter.EmitFiles(), []);
    } catch (JvmClassFileLimitException limit) {
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {limit.Message}.", nameof(module), limit);
    }
  }

}
