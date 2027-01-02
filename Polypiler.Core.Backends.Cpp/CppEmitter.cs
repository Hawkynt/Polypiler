using System;
using System.Linq;
using System.Collections.Generic;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Emits verified IR modules as idiomatic, UB-free, standard-library-only ISO C++17, C++20, or C++23
/// header (<c>.hpp</c>) and implementation (<c>.cpp</c>) files.
/// </summary>
public static partial class CppEmitter {

  /// <summary>An IR construct has no representation in the C++ backend.</summary>
  public const string UnsupportedConstructCode = "PLY1450";

  /// <summary>An IR type has no representation in the chosen C++ profile.</summary>
  public const string UnsupportedTypeCode = "PLY1451";

  /// <summary>An IR intrinsic has no representation in the C++ backend.</summary>
  public const string UnsupportedIntrinsicCode = "PLY1452";

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedConstructCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedConstruct = new(UnsupportedConstructCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "construct '{0}' cannot be emitted as C++", "cpp.backend.construct");

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedTypeCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedType = new(UnsupportedTypeCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "type '{0}' has no C++ representation in profile '{1}'", "cpp.backend.type");

  /// <summary>Registered diagnostic descriptor for <see cref="UnsupportedIntrinsicCode"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnsupportedIntrinsic = new(UnsupportedIntrinsicCode, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct,
    "intrinsic '{0}' cannot be emitted as C++", "cpp.backend.intrinsic");

  /// <summary>The runtime key in <c>tooling/toolchains.lock</c>.</summary>
  public const string Runtime = "gcc";

  /// <summary>The part of O0002 the legalization runs first (#4656): tables a function of the module computes from constants when it is loaded (<see cref="CppComputedTables"/>).</summary>
  public static PassEntry ComputedTables { get; } = new("O0002", "compile-time evaluation", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0005 the legalization runs over every function: conditions that are constants, and what they leave without a use (<see cref="CppDecidedConditions"/>).</summary>
  public static PassEntry DecidedConditions { get; } = new("O0005", "dead-code removal", PassStage.Target, PassKind.Optional);

  /// <summary>
  /// O0030 as the legalization runs it (#3480): the expressions of integral floats converted to an integer
  /// or compared, the <c>double</c> variables they write or a condition bounds (#3492) and the functions of
  /// their results, computed with <c>std::int32_t</c> and <c>std::int64_t</c>.
  /// </summary>
  public static PassEntry IntegralFloats => IntegralFloatNarrowing.Entry;

  /// <summary>The part of O0006 the legalization runs over the functions of the program (#3510): calls of functions that are one operator (<see cref="CppOperatorCalls"/>).</summary>
  public static PassEntry OperatorCalls { get; } = new("O0006", "inlining", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0062 the legalization runs over a whole module (#3626): integers of any size that are words of 64 bits (<see cref="CppWords"/>).</summary>
  public static PassEntry Words { get; } = new("O0062", "Python int specialization", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0451 the legalization runs over a whole module (#4334): arrays of numbers put together with one allocation (<see cref="CppJoins"/>).</summary>
  public static PassEntry Joins { get; } = new("O0451", "multi-concatenation", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0010 the legalization runs over a whole module (#4365, #4401): elements converted from where they are (<see cref="CppElementCopies"/>) and copies of whole lists (<see cref="CppListCopies"/>).</summary>
  public static PassEntry ElementCopies { get; } = new("O0010", "copy elision", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0011 the legalization runs over a whole module (#4443): new arrays made with the value they are filled with (<see cref="CppFills"/>).</summary>
  public static PassEntry Fills { get; } = new("O0011", "dead-store elimination", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0001 the legalization runs last (#4469): the clamps of a slice that do nothing (<see cref="CppClamps"/>).</summary>
  public static PassEntry Clamps { get; } = new("O0001", "constant folding", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0010 the legalization runs ahead of O0030: texts of one unit that are only looked at (<see cref="CppUnitTexts"/>).</summary>
  public static PassEntry UnitTexts { get; } = new("O0010", "copy elision", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0015 the legalization runs last (#4692): numbers in the bytes of a buffer at their offsets (<see cref="CppByteAccess"/>).</summary>
  public static PassEntry ByteAccess { get; } = new("O0015", "bounds-check elimination", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0015 the legalization runs over a whole module: tests of an index against a length that is known (<see cref="CppDecidedSizes"/>).</summary>
  public static PassEntry DecidedSizes { get; } = new("O0015", "bounds-check elimination", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0140 the legalization runs last (#4714): calls that make a word of consecutive bytes (<see cref="CppWordCalls"/>).</summary>
  public static PassEntry WordCalls { get; } = new("O0140", "endian load from byte loads", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0350 the legalization runs last (#4739): what a looping function computes of a byte, read from a constant table (<see cref="CppLookupTables"/>).</summary>
  public static PassEntry LookupTables { get; } = new("O0350", "lookup-table generation", PassStage.Target, PassKind.Optional);

  private static bool Runs(PassEntry pass, TargetPassOptions passes) => passes.Level != OptimizationLevel.None && !passes.Disabled.Contains(pass.Id);

  /// <summary>
  /// Replaces floating-point, integer, and sequence intrinsics that C++ does not emit natively
  /// with calls to Polypiler's verified IR libraries.
  /// </summary>
  /// <param name="module">The IR module to legalize.</param>
  /// <param name="implementations">Supplies the precomputed library module on demand.</param>
  /// <param name="profile">The target C++ profile, or <see langword="null"/> for <see cref="CppProfile.Default"/>.</param>
  /// <param name="floatMode">The floating-point accuracy mode.</param>
  /// <param name="passes">Whether <see cref="ComputedTables"/>, <see cref="DecidedConditions"/>, <see cref="IntegralFloats"/>, <see cref="OperatorCalls"/>, <see cref="Words"/>, <see cref="Joins"/>, <see cref="ElementCopies"/>, <see cref="UnitTexts"/>, <see cref="Fills"/>, <see cref="Clamps"/>, <see cref="WordCalls"/>, <see cref="LookupTables"/> and <see cref="ByteAccess"/> run; they do by default.</param>
  /// <returns>The legalized IR module.</returns>
  public static IrModule Legalize(IrModule module, Func<IrModule> implementations, CppProfile? profile = null, FloatMode floatMode = FloatMode.Accurate, TargetPassOptions? passes = null) {
    // Selection runs first (ADR 0400): until #2195 the chosen part of every alternative.
    module = AlternativeSelection.Select(module);
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(implementations);
    _ = profile;
    _ = floatMode;
    if (Runs(ComputedTables, passes ?? TargetPassOptions.Default))
      module = CppComputedTables.Run(module);
    // Ahead of O0030: the code of a character is an integer then.
    if (Runs(UnitTexts, passes ?? TargetPassOptions.Default))
      module = CppUnitTexts.Run(module);
    if (Runs(Words, passes ?? TargetPassOptions.Default) && Runs(OperatorCalls, passes ?? TargetPassOptions.Default))
      module = CppOperatorCalls.RunOfAnySize(module);
    if (Runs(IntegralFloats, passes ?? TargetPassOptions.Default)) {
      module = CppMaskedNumbers.Run(CppScopedVariables.Split(module));
      // Integers of any size made of integers instead of floats: a count then has the bounds the words need.
      if (module.Functions.Any(function => IrTree.Nodes(function.Body).Any(CppWholeNumbers.IsOfAnySize)))
        module = CppOperatorCalls.WithoutEmptied(module, CppWholeNumbers.Run(module, ranges: new(module)));
    }
    if (Runs(Words, passes ?? TargetPassOptions.Default))
      module = CppOperatorCalls.WithoutEmptied(module, CppWords.Run(module));
    module = CppListStores.Settle(CppIndexFills.Run(CppReturnedChoices.Split(ReferenceLegalization.PlaceForm(module))));
    var floats = FloatLegalization.Rewrite(WritesFloat);
    LibraryRewrite integers = static (expression, calls) =>
      expression is IrIntrinsic intrinsic && NeedsIntegerLibrary(intrinsic)
        ? IntegerLibrary.Call(intrinsic, calls)
        : null;
    // The conditions first, so that fewer statements stand inside an expression; what they leave without a use once none does.
    var decides = Runs(DecidedConditions, passes ?? TargetPassOptions.Default);
    module = decides ? CppDecidedConditions.Decide(module) : module;
    if (Runs(IntegralFloats, passes ?? TargetPassOptions.Default)) {
      var missing = CppMissingWords.Of(module);
      var conversions = CppConversionCalls.Of(module, missing);
      module = CppOperatorCalls.WithoutEmptied(module, LibraryLegalization.Lower(module, implementations, (expression, _) => missing.Rewrite(expression) ?? conversions.Rewrite(expression)));
    }
    // Integers have ranges that decide what the floats they were did not.
    var counts = CppFillCounts.None;
    if (Runs(IntegralFloats, passes ?? TargetPassOptions.Default))
      (module, counts) = CppFillCounts.Run(module);
    var whole = Runs(IntegralFloats, passes ?? TargetPassOptions.Default) ? CppWholeNumbers.Run(module, counts, ranges: new(module)) : module;
    if (IntegralFloatNarrowing.Run(FloatCounters.Run(whole, passes), IrType.I64, passes) is var narrowed && !ReferenceEquals(narrowed, module))
      module = CppOperatorCalls.WithoutEmptied(module, decides ? CppDecidedConditions.Decide(narrowed) : narrowed);
    // What none of them bounds the time does, fields as well.
    if (Runs(IntegralFloats, passes ?? TargetPassOptions.Default)) {
      module = CppWholeFields.Run(module, out var fields);
      counts = counts.With(module, fields);
    }

    if (Runs(IntegralFloats, passes ?? TargetPassOptions.Default) && CppWholeNumbers.Run(module, counts, byTime: true) is var timed && !ReferenceEquals(timed, module)) {
      timed = IntegralFloatNarrowing.Run(FloatCounters.Run(timed, passes), IrType.I64, passes);
      module = decides ? CppOperatorCalls.WithoutEmptied(module, CppDecidedConditions.Decide(timed)) : timed;
    }
    if (Runs(IntegralFloats, passes ?? TargetPassOptions.Default))
      module = CppIntegerRemainders.Run(module);
    // The words behind the trees: what is left of the floats is read as a word or is none. The next O0030 computes with them.
    if (Runs(IntegralFloats, passes ?? TargetPassOptions.Default) && IntegralFloatNarrowing.Run(CppWordNumbers.Run(module), IrType.I64, passes) is var words && !ReferenceEquals(words, module))
      module = decides ? CppOperatorCalls.WithoutEmptied(module, CppDecidedConditions.Decide(words)) : words;
    if (Runs(IntegralFloats, passes ?? TargetPassOptions.Default))
      module = CppScopedVariables.Join(module);
    // Again behind O0030: an index and a length that were floats are integers now, which have ranges and names.
    module = CppListStores.Settle(module);
    module = Runs(DecidedSizes, passes ?? TargetPassOptions.Default) ? CppDecidedSizes.Run(module) : module;
    module = CppInPlace.Lower(IrMissingSets.ToStructs(module));
    var legalized = LibraryLegalization.Lower(SequenceFusion.Run(decides ? CppDecidedConditions.Tidy(module) : module), implementations,
      (expression, calls) => floats(expression, calls) ?? integers(expression, calls) ?? SequenceLegalization.Rewrite(expression, calls));
    // Again over the helpers of the library the legalization adds, so that a second legalization finds nothing to do.
    legalized = IntegralFloatNarrowing.Run(legalized, IrType.I64, passes);
    legalized = Runs(IntegralFloats, passes ?? TargetPassOptions.Default) ? CppMaskedNumbers.Settle(CppIntegerTests.Run(legalized)) : legalized;
    // Last: O0030 knows the functions of its results by their calls.
    legalized = Runs(OperatorCalls, passes ?? TargetPassOptions.Default) ? CppOperatorCalls.Run(legalized) : legalized;
    legalized = Runs(Fills, passes ?? TargetPassOptions.Default) ? CppFills.Run(legalized) : legalized;
    // Nothing behind them has to know what a copy or a join reads: the types of the elements are settled.
    legalized = Runs(ElementCopies, passes ?? TargetPassOptions.Default) ? CppElementCopies.Run(CppListCopies.Run(legalized)) : legalized;
    legalized = Runs(Joins, passes ?? TargetPassOptions.Default) ? CppJoins.Run(legalized) : legalized;
    // Behind all that knows a slice by its clamps.
    legalized = Runs(Clamps, passes ?? TargetPassOptions.Default) ? CppClamps.Run(legalized, counts) : legalized;
    legalized = Runs(WordCalls, passes ?? TargetPassOptions.Default) ? CppWordCalls.Run(legalized) : legalized;
    legalized = Runs(LookupTables, passes ?? TargetPassOptions.Default) ? CppLookupTables.Run(legalized) : legalized;
    return Runs(ByteAccess, passes ?? TargetPassOptions.Default) ? CppByteAccess.Run(legalized) : legalized;
  }

  private static bool WritesFloat(IrIntrinsic intrinsic) => intrinsic.Op switch {
    IrIntrinsicOp.CopySign or IrIntrinsicOp.IsNaN or IrIntrinsicOp.IsInfinity
      or IrIntrinsicOp.IsFinite or IrIntrinsicOp.IsNegative or IrIntrinsicOp.IsNormal
      or IrIntrinsicOp.IsSubnormal or IrIntrinsicOp.IsInteger => true,
    _ => !FloatLegalization.IsReplaceable(intrinsic)
  };

  /// <summary>Checks whether a module can be emitted for the chosen C++ profile.</summary>
  /// <param name="module">The IR module.</param>
  /// <param name="profile">The C++ profile, or <see langword="null"/> for <see cref="CppProfile.Default"/>.</param>
  /// <returns>The verification and backend diagnostics; empty when emission will succeed.</returns>
  public static IReadOnlyList<Diagnostic> Check(IrModule module, CppProfile? profile = null) {
    if (AlternativeSelection.Refusals(module, "C++") is { Count: > 0 } alternatives)
      return alternatives;

    ArgumentNullException.ThrowIfNull(module);
    var problems = IrVerifier.Verify(module).Concat(IrExceptionClass.KindRefusals(module, "C++").Select(refusal => UnsupportedConstruct.At(refusal))).Concat(IrCursors.Refusals(module, "C++").Select(refusal => UnsupportedConstruct.At(refusal))).ToList();
    if (problems.Count > 0)
      return problems;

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
    var csharpOnly = IrCollections.CSharpOnlyKeyed(module);
    if (csharpOnly.Count > 0)
      return [.. csharpOnly.Select(item => Diagnostic.Create(UnsupportedConstruct, null, item.Construct) with { Cause = $"in {item.Name}" })];

    // A digest (#2993) has no form here; the C# backend keeps it.
    var digests = IrHostDigests.Of(module);
    if (digests.Count > 0)
      return [.. digests.Select(name => Diagnostic.Create(UnsupportedConstruct, null, "a digest") with { Cause = $"in {name}" })];

    var writer = new Writer(profile ?? CppProfile.Default, CppEmitOptions.Default);
    writer.EmitModule(ReferenceLegalization.PlaceForm(module));
    return writer.Problems;
  }

  /// <summary>Emits a verified IR module as a C++ header (<c>.hpp</c>) and source (<c>.cpp</c>) pair.</summary>
  /// <param name="module">The IR module.</param>
  /// <param name="profile">The C++ profile, or <see langword="null"/> for <see cref="CppProfile.Default"/>.</param>
  /// <param name="options">Optional emission options.</param>
  /// <returns>The generated <c>.hpp</c> and <c>.cpp</c> files.</returns>
  /// <exception cref="ArgumentException">The module fails verification or contains an unsupported construct.</exception>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module, CppProfile? profile = null, CppEmitOptions? options = null)
    => EmitTarget(module, profile, options).Files;

  /// <summary>Emits a verified IR module and returns a <see cref="TargetEmission"/> for the CLI pipeline.</summary>
  /// <param name="module">The IR module.</param>
  /// <param name="profile">The C++ profile, or <see langword="null"/> for <see cref="CppProfile.Default"/>.</param>
  /// <param name="options">Optional emission options.</param>
  /// <returns>The emitted files and target pass applications.</returns>
  /// <exception cref="ArgumentException">The module fails verification or contains an unsupported construct.</exception>
  public static TargetEmission EmitTarget(IrModule module, CppProfile? profile = null, CppEmitOptions? options = null) {
    ArgumentNullException.ThrowIfNull(module);
    var problems = IrVerifier.Verify(module).Concat(IrExceptionClass.KindRefusals(module, "C++").Select(refusal => UnsupportedConstruct.At(refusal))).Concat(IrCursors.Refusals(module, "C++").Select(refusal => UnsupportedConstruct.At(refusal))).ToList();
    if (problems.Count > 0)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {problems[0].Message}.", nameof(module));

    var writer = new Writer(profile ?? CppProfile.Default, options ?? CppEmitOptions.Default);
    var files = writer.EmitModule(ReferenceLegalization.PlaceForm(module));
    if (writer.Problems.Count > 0)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {writer.Problems[0].Message}.", nameof(module));

    return new(files, []);
  }

  /// <summary>Whether a number is clamped to two constants the right way round, which <c>std::clamp</c> asks for.</summary>
  private static bool HasBounds(IrIntrinsic clamp) => clamp.Arguments is [_, IrConst low, IrConst high]
    && (clamp.Type.IsFloat ? IrOperators.Float(clamp.Type, low.Value) <= IrOperators.Float(clamp.Type, high.Value) : IrOperators.Number(clamp.Type, low.Value) <= IrOperators.Number(clamp.Type, high.Value));

  private static bool NeedsIntegerLibrary(IrIntrinsic intrinsic) {
    if (intrinsic.Arguments.Count == 0 || !IntegerLibrary.Operand(intrinsic).IsInteger)
      return false;

    return intrinsic.Op switch {
      IrIntrinsicOp.Abs or IrIntrinsicOp.Min or IrIntrinsicOp.Max or IrIntrinsicOp.Sign => false,
      IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight or IrIntrinsicOp.PopCount
        or IrIntrinsicOp.LeadingZeroCount or IrIntrinsicOp.TrailingZeroCount or IrIntrinsicOp.ByteSwap
        or IrIntrinsicOp.ParallelBitExtract or IrIntrinsicOp.ParallelBitDeposit => false,
      IrIntrinsicOp.HighWord or IrIntrinsicOp.JoinWords => false,
      IrIntrinsicOp.Clamp => false,
      IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig => false,
      _ => true
    };
  }

}
