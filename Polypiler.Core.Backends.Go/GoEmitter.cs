using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.Go;

/// <summary>What a Go module is laid out as, beyond the profile.</summary>
public sealed record GoEmitOptions {

  /// <summary>
  /// The module path <c>go.mod</c> declares, whose last element (before a major-version suffix such
  /// as <c>/v2</c>) names the package; <see langword="null"/> for the name of the IR module in lower case.
  /// </summary>
  public string? ModulePath { get; init; }

}

/// <summary>
/// Emits one Go module per IR module, for the Go a <see cref="GoProfile"/> names: <c>go.mod</c>
/// with the profile's language version and no requirement, one package file with the module's
/// declarations, and <c>polyrt.go</c> with the helpers the package calls, if any. Every integer type
/// of the IR is the sized type of Go of the same width and signedness, whose arithmetic wraps as the
/// IR's does; <c>f32</c> and <c>f64</c> are <c>float32</c> and <c>float64</c>; truth values are
/// <c>bool</c>; arrays are slices; structs are struct types with exported fields; strings are Go
/// strings. What Go does differently is written out: a shift's count is masked to the IR's width, a
/// signed division traps where the quotient does not fit, a product in a floating-point sum is
/// converted to forbid fusion, a conversion of a floating-point number to an integer saturates or
/// traps through a helper, a constant expression is folded with the IR's semantics before Go folds it
/// exactly. Control flow is Go's: <c>if</c>/<c>else if</c>, the forms of <c>for</c>, <c>switch</c>
/// without <c>fallthrough</c>. The output is in gofmt's layout, declares nothing it does not use and
/// imports only the standard library. A trap is a panic; the text of one the IR's helpers raise is the
/// trap's (<c>docs/reference/exceptions.md</c>).
/// </summary>
public static partial class GoEmitter {

  /// <summary>The code for a type that has no Go representation in the chosen profile.</summary>
  public const string TypeUnsupported = "PLY2150";

  /// <summary>The code for an IR operation that cannot be written as Go.</summary>
  public const string Inexpressible = "PLY2151";

  /// <summary>The code for a control construct that has no Go form.</summary>
  public const string ControlUnsupported = "PLY2160";

  /// <summary>The code for a feature of a function Go has no form of.</summary>
  public const string FunctionUnsupported = "PLY2170";

  /// <summary>The code for functions whose Go names collide: Go has no overloading.</summary>
  public const string NameCollision = "PLY2172";

  /// <summary>The code for a setting of the layout that is missing or invalid.</summary>
  public const string SettingInvalid = "PLY2173";

  /// <summary>The registered diagnostic of <see cref="TypeUnsupported"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor TypeUnsupportedDescriptor = new(TypeUnsupported, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "go.backend.type");

  /// <summary>The registered diagnostic of <see cref="Inexpressible"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor InexpressibleDescriptor = new(Inexpressible, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "go.backend.operation");

  /// <summary>The registered diagnostic of <see cref="ControlUnsupported"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor ControlUnsupportedDescriptor = new(ControlUnsupported, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "go.backend.control");

  /// <summary>The registered diagnostic of <see cref="FunctionUnsupported"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor FunctionUnsupportedDescriptor = new(FunctionUnsupported, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "go.backend.function");

  /// <summary>The registered diagnostic of <see cref="NameCollision"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NameCollisionDescriptor = new(NameCollision, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "go.backend.names");

  /// <summary>The registered diagnostic of <see cref="SettingInvalid"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor SettingInvalidDescriptor = new(SettingInvalid, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "profile setting '{0}' is missing or invalid: {1}", "go.backend.settings");

  /// <summary>The runtime the header names for the floating-point record, as <c>tooling/toolchains.lock</c> keys it.</summary>
  public const string Runtime = "go";

  /// <summary>The file the helpers of a package are written to.</summary>
  public const string RuntimeFile = "polyrt.go";

  /// <summary>The file of the module's layout.</summary>
  public const string ModuleFile = "go.mod";

  /// <summary>The name of the package file of a module: <c>&lt;module in snake_case&gt;.go</c>.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The file name.</returns>
  public static string FileName(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return GoNaming.File(module.Name);
  }

  /// <summary>The module path of a module: the one the options name, or its name in lower case.</summary>
  /// <param name="module">The module.</param>
  /// <param name="options">The options, or <see langword="null"/>.</param>
  /// <returns>The path.</returns>
  public static string ModulePath(IrModule module, GoEmitOptions? options) {
    ArgumentNullException.ThrowIfNull(module);
    return options?.ModulePath ?? GoNaming.Package(module.Name);
  }

  /// <summary>The name of the package of a module: the last element of its module path.</summary>
  /// <param name="module">The module.</param>
  /// <param name="options">The options, or <see langword="null"/>.</param>
  /// <returns>The name.</returns>
  public static string PackageName(IrModule module, GoEmitOptions? options = null) => GoNaming.Package(ModulePath(module, options));

  /// <summary>Emits a module for the default profile, printed as built.</summary>
  /// <param name="module">A legalized module that <see cref="Check"/> accepts.</param>
  /// <returns>The generated files.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed or cannot be written as Go.</exception>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module) => Emit(module, GoProfile.Default);

  /// <summary>Emits a module for a profile, printed as built, without the target passes.</summary>
  /// <param name="module">A legalized module that <see cref="Check"/> accepts.</param>
  /// <param name="profile">The Go to write.</param>
  /// <param name="capabilities">The table the constructs are chosen from; the standard one when <see langword="null"/>.</param>
  /// <returns>The generated files.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed or cannot be written as Go.</exception>
  public static IReadOnlyList<GeneratedFile> Emit(IrModule module, GoProfile profile, GoCapabilities? capabilities = null)
    => Emit(module, profile, FloatMode.Accurate, capabilities, TargetPassOptions.None, null).Files;

  /// <summary>
  /// Emits a module: builds its syntax tree, runs the target passes the options let run
  /// (<see cref="GoTargetPasses.Pipeline"/>), splits the helpers into <see cref="RuntimeFile"/> and
  /// prints both files and <c>go.mod</c>.
  /// </summary>
  /// <param name="module">A module, legalized for the profile, that <see cref="Check"/> accepts.</param>
  /// <param name="profile">The Go to write.</param>
  /// <param name="mode">The floating-point mode the header records.</param>
  /// <param name="capabilities">The table the constructs are chosen from; the standard one when <see langword="null"/>.</param>
  /// <param name="passes">Which target passes run.</param>
  /// <param name="options">The layout, or <see langword="null"/> for the default one.</param>
  /// <returns>The generated files and what the passes changed.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed or cannot be written as Go.</exception>
  public static TargetEmission Emit(IrModule module, GoProfile profile, FloatMode mode, GoCapabilities? capabilities, TargetPassOptions passes, GoEmitOptions? options = null) {
    ArgumentNullException.ThrowIfNull(module);
    var (result, helpers) = Built(module, profile, mode, capabilities, passes, options);
    var (source, runtime) = Split(result.Tree);
    var files = new List<GeneratedFile> { new(ModuleFile, $"module {ModulePath(module, options)}\n\ngo {profile.Version}\n") };
    var text = GoPrinter.Print(source);
    files.Add(new GeneratedFile(FileName(module), text));
    if (runtime is not null) {
      var helperText = GoPrinter.Print(runtime);
      files.Add(new GeneratedFile(RuntimeFile, helperText) { Helpers = Measured(runtime, helpers, helperText, text) });
    }

    return new(files, result.Applications);
  }

  /// <summary>The syntax tree of a module after the target passes the options let run, helpers and declarations in one file: what <see cref="Emit(IrModule, GoProfile, FloatMode, GoCapabilities?, TargetPassOptions, GoEmitOptions?)"/> splits and prints.</summary>
  /// <param name="module">A module, legalized for the profile, that <see cref="Check"/> accepts.</param>
  /// <param name="profile">The Go to write.</param>
  /// <param name="mode">The floating-point mode the header records.</param>
  /// <param name="capabilities">The table the constructs are chosen from; the standard one when <see langword="null"/>.</param>
  /// <param name="passes">Which target passes run.</param>
  /// <param name="options">The layout, or <see langword="null"/> for the default one.</param>
  /// <returns>The tree and what the passes changed.</returns>
  /// <exception cref="ArgumentException">The module is ill-typed or cannot be written as Go.</exception>
  public static TargetPipelineResult<GoFile> Build(IrModule module, GoProfile profile, FloatMode mode, GoCapabilities? capabilities, TargetPassOptions passes, GoEmitOptions? options = null)
    => Built(module, profile, mode, capabilities, passes, options).Result;

  /// <summary>The package file and the file of the helpers of a tree; the latter <see langword="null"/> without helpers.</summary>
  /// <param name="tree">The tree, helpers and declarations in one file.</param>
  /// <returns>Both files, each importing what it uses.</returns>
  public static (GoFile Source, GoFile? Runtime) Split(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    var own = tree.Declarations.Where(declaration => !declaration.IsHelper).ToList();
    var helpers = tree.Declarations.Except(own).ToList();
    static bool Licence(string line) => line.StartsWith("Helpers added by", StringComparison.Ordinal);
    var source = tree with { Header = [.. tree.Header.Where(line => !Licence(line))], Declarations = own };
    source = source with { Imports = Writer.Imports(source) };
    if (helpers.Count == 0)
      return (source, null);

    var runtime = new GoFile(["Code generated by polypiler. DO NOT EDIT.", "", "The helpers of the package: what Go has no expression for.", .. tree.Header.Where(Licence)], tree.Package, tree.Imports, helpers);
    return (source, runtime with { Imports = Writer.Imports(runtime) });
  }

  private static (TargetPipelineResult<GoFile> Result, IReadOnlyList<HelperText> Helpers) Built(IrModule module, GoProfile profile, FloatMode mode, GoCapabilities? capabilities, TargetPassOptions passes, GoEmitOptions? options) {
    ArgumentNullException.ThrowIfNull(profile);
    ArgumentNullException.ThrowIfNull(passes);
    module = ReferenceLegalization.PlaceForm(SequenceFusion.Run(GoResourceScopes.Lower(module)));
    if (Runs(KnownBounds, passes))
      module = GoKnownLengths.Run(module);

    // Once more: the passes over the legalized module put constants where a function is only ever called with one.
    if (Runs(DecidedConditions, passes))
      module = GoDecidedConditions.Run(module);

    // The lengths first: a variable is what a test in front of a bound can be read for.
    if (Runs(LoopLengths, passes))
      module = GoLoopLengths.Run(module);
    if (Runs(KnownBounds, passes))
      module = GoKnownBounds.Run(GoSaturatedClamps.Run(module), Runs(IntegralFloats, passes));

    // Behind the last pass over the module: what the writer proves holds for a node in one place.
    module = GoSingleNodes.Run(Walked(module, passes));
    var problems = IrVerifier.Verify(module).Concat(Settings(module, options)).ToList();
    var writer = new Writer(profile, capabilities ?? GoCapabilities.Standard, mode, PackageName(module, options)) { ReadsWords = Runs(WordCalls, passes), KnowsRanges = Runs(KnownBounds, passes), NarrowsRemainders = Runs(IntegralFloats, passes) };
    var tree = problems.Count > 0 ? null : writer.Module(module);
    if (problems.Concat(writer.Problems).FirstOrDefault() is { } problem)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: {problem.Message}.", nameof(module));

    // Not of the pipeline: its number is a rule's as well, and the registry of the passes takes one stage for each.
    var appended = new List<TargetPassApplication>();
    if (Runs(WordAppends, passes))
      tree = GoWordAppends.Run(tree!, profile, detail => appended.Add(new(WordAppends.Id, WordAppends.Name, detail)));

    tree = GoZeroFills.Run(GoListCapacities.Run(GoIdleCopies.Run(GoUpdates.Run(GoCheckedIndexes.Run(GoStoredValues.Run(tree!, writer.AsksForClasses), writer.AsksForClasses)), writer.AsksForClasses)));
    tree = GoLateDeclarations.Run(GoOwnValues.Run(GoJoinedArms.Run(GoIdleAssignments.Run(GoHandedValues.Run(tree)))));
    tree = GoPlainDeclarations.Run(GoCopiedNames.Run(GoNamedCasts.Run(GoPlainConditions.Run(GoCopiedNames.Run(GoHeldPlaces.Run(GoOutdentedElse.Run(tree)))))));
    var hasNew = (capabilities ?? GoCapabilities.Standard).Has(GoCapabilities.NewOfValue, profile);
    if (hasNew)
      tree = GoNewValues.Run(tree);

    // First the lists: a slice may be the array of the next pass.
    tree = GoArrayValues.Run(GoCopiedNames.Run(GoListValues.Run(tree, writer.AsksForClasses, hasNew)));

    // Behind every pass that reads the type of a literal.
    tree = GoPlainElements.Run(tree);

    // Behind the lists too: what is still a pointer there is one here.
    tree = GoJoinedLists.Run(tree, (capabilities ?? GoCapabilities.Standard).Has(GoCapabilities.Concat, profile), hasNew);
    tree = GoJoinedWords.Run(tree, profile, Runs(WordAppends, passes), detail => appended.Add(new(WordAppends.Id, WordAppends.Name, detail)));

    // Behind the passes that read a name to know a list by, and in front of the elements: one may be a literal then.
    tree = GoReadOnce.Run(GoReadParts.Run(tree), writer.AsksForClasses, hasNew);

    // Behind the lists, which know what an append to a string does and nothing of a builder.
    if (Runs(TextBuilders, passes))
      tree = GoTextBuilders.Run(tree);

    // Last: what the passes left without a read, and what the compiler makes of two tests.
    tree = GoJoinedTests.Run(GoUnreadVariables.Run(tree));

    var result = GoTargetPasses.Pipeline.Run(tree!, profile, passes);
    return (result with { Applications = [.. appended, .. result.Applications] }, writer.HelperTexts);
  }

  /// <summary>What is wrong with the settings of the layout: a module path the <c>go</c> command would refuse.</summary>
  private static IEnumerable<Diagnostic> Settings(IrModule module, GoEmitOptions? options) {
    if (options?.ModulePath is { } path && !GoNaming.IsModulePath(path))
      yield return SettingInvalidDescriptor.At($"profile setting 'modulePath' is missing or invalid: '{path}' is no module path the go command accepts");
  }

  /// <summary>The helpers of the file of helpers, measured in its text; a helper the passes removed is left out.</summary>
  private static IReadOnlyList<EmittedHelper> Measured(GoFile runtime, IReadOnlyList<HelperText> helpers, string helperText, string source) {
    var texts = runtime.Declarations.GroupBy(GoHelpers.Owner).Where(group => group.Key is not null).ToDictionary(group => group.Key!, group => string.Join("\n", group.Select(GoPrinter.Print)), StringComparer.Ordinal);
    var kept = helpers.Where(helper => texts.ContainsKey(helper.Name)).Select(helper => helper with { Text = texts[helper.Name].TrimEnd('\n') }).ToList();
    return EmittedHelper.Measure(kept, helperText + source);
  }

  /// <summary>Says why a module cannot be emitted for a profile.</summary>
  /// <param name="module">The module, legalized for the profile.</param>
  /// <param name="profile">The Go to write.</param>
  /// <param name="capabilities">The table the constructs are chosen from; the standard one when <see langword="null"/>.</param>
  /// <param name="options">The layout, or <see langword="null"/> for the default one.</param>
  /// <returns>
  /// The findings of <see cref="IrVerifier"/> for an ill-typed module; otherwise one diagnostic per
  /// type, operation, control construct, function feature, name or setting Go cannot carry. Empty when the module can be emitted.
  /// </returns>
  public static IReadOnlyList<Diagnostic> Check(IrModule module, GoProfile profile, GoCapabilities? capabilities = null, GoEmitOptions? options = null) {
    if (AlternativeSelection.Refusals(module, "Go") is { Count: > 0 } alternatives)
      return alternatives;

    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(profile);
    module = SequenceFusion.Run(GoResourceScopes.Lower(module));
    var problems = IrVerifier.Verify(module).ToList();
    if (problems.Count > 0)
      return problems;

    // A parameter passed by reference is a pointer (#3186, ADR 0013), a reference local its place.
    module = ReferenceLegalization.PlaceForm(module);
    var references = ReferenceRefusals(module, profile);
    if (references.Count > 0)
      return references;

    // The optionals of several missing values the legalization leaves: those of a bigint (#2850) and those in a field (#2029).
    var sets = IrMissingSets.Refusals(module, "go");
    if (sets.Count > 0)
      return sets;

    // The bit casts, checked reinterpretations and overlay unions of #375 have no target form yet (docs/reference/overlays.md).
    var overlays = IrOverlays.Of(module);
    if (overlays.Count > 0)
      return [.. overlays.Select(name => InexpressibleDescriptor.At($"'bit cast or overlay union' cannot be expressed in Go profile '{profile.Name}'") with { Cause = $"in {name}" })];

    // What is left of the pointers has no form (docs/reference/pointers.md).
    var pointers = GoPointers.Refusals(module);
    if (pointers.Count > 0)
      return [.. pointers.Select(refusal => InexpressibleDescriptor.At($"'{refusal.Problem}' cannot be expressed in Go profile '{profile.Name}'") with { Cause = $"function {refusal.Function}" })];

    // The packed records and packed loads and stores of #377 have no target form yet (docs/reference/packed-bit-fields.md).
    var packed = IrPackedFields.Of(module);
    if (packed.Count > 0)
      return [.. packed.Select(name => InexpressibleDescriptor.At($"'packed bit field' cannot be expressed in Go profile '{profile.Name}'") with { Cause = $"in {name}" })];

    // A stream of bytes is an interface of io (#4594); any other has no form.
    var streams = RefusedStreams(module).ToList();
    if (streams.Count > 0)
      return [.. streams.Select(name => InexpressibleDescriptor.At($"'stream' cannot be expressed in Go profile '{profile.Name}'") with { Cause = $"in {name}" })];

    // A map or a set with an optional key (#4345) has no form here; the C# backend keeps it.
    var optional = IrCollections.OptionalKeyed(module);
    if (optional.Count > 0)
      return [.. optional.Select(name => InexpressibleDescriptor.At($"'a map or a set with an optional key' cannot be expressed in Go profile '{profile.Name}'") with { Cause = $"in {name}" })];

    // A digest (#2993) has no form here; the C# backend keeps it.
    var digests = IrHostDigests.Of(module);
    if (digests.Count > 0)
      return [.. digests.Select(name => InexpressibleDescriptor.At($"'a digest' cannot be expressed in Go profile '{profile.Name}'") with { Cause = $"in {name}" })];

    var settings = Settings(module, options).ToList();
    if (settings.Count > 0)
      return settings;

    var writer = new Writer(profile, capabilities ?? GoCapabilities.Standard, FloatMode.Accurate, PackageName(module, options));
    // As Build does: what the writer proves of a string holds for a node in one place.
    writer.Module(GoSingleNodes.Run(module));
    return writer.Problems;
  }

  /// <summary>The part of O0140 the writer runs (#3360): calls that make a word of consecutive bytes (<see cref="GoWordCalls"/>).</summary>
  public static PassEntry WordCalls { get; } = new("O0140", "endian load from byte loads", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0141 that runs over the tree (#3453): bytes of a word a function gives and a caller appends (<see cref="GoWordAppends"/>) or joins (<see cref="GoJoinedWords"/>, #4347).</summary>
  public static PassEntry WordAppends { get; } = new("O0141", "endian store from byte stores", PassStage.Target, PassKind.Optional);

  /// <summary>The module with its loops over strings: without the tests of an index the loop has answered, and with the units they read taken once, behind the bounds, which read a variable better than the length of an array.</summary>
  private static IrModule Walked(IrModule module, TargetPassOptions passes) {
    if (Runs(KnownBounds, passes) && Runs(DecidedConditions, passes))
      module = GoDecidedConditions.Run(GoKnownBounds.WithoutTests(module));

    return Runs(LoopLengths, passes) ? GoTextUnits.Run(module) : module;
  }

  /// <summary>The part of O0455 that runs over the tree (#4247): strings a loop appends to (<see cref="GoTextBuilders"/>).</summary>
  public static PassEntry TextBuilders { get; } = new("O0455", "string builder recognition", PassStage.Target, PassKind.Optional);

  /// <summary>
  /// Whether the backend writes a floating-point operation of the table itself: only those that have
  /// no portable implementation - the square root, which <c>math.Sqrt</c> rounds correctly, the
  /// roundings, the sign, minimum and maximum, and the bit casts. Every other operation of the table is
  /// its portable implementation, in both modes, so that the bits are the same on every <c>GOARCH</c>.
  /// </summary>
  /// <param name="intrinsic">The operation.</param>
  /// <returns>Whether the backend writes it.</returns>
  public static bool Writes(IrIntrinsic intrinsic) {
    ArgumentNullException.ThrowIfNull(intrinsic);
    return !FloatLegalization.IsReplaceable(intrinsic);
  }

  /// <summary>The part of O0012 that runs in front of the writer (#3335): lengths of strings a loop asks for (<see cref="GoLoopLengths"/>) and the code units it reads (#4245, <see cref="GoTextUnits"/>).</summary>
  public static PassEntry LoopLengths { get; } = new("O0012", "loop-invariant code motion", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0008 that runs in front of the writer (#3334): minima and maxima whose answer is known (<see cref="GoKnownBounds"/>), and clamps a saturating conversion makes idle (#3670, <see cref="GoSaturatedClamps"/>), and tests of an index that always hold (#4246).</summary>
  public static PassEntry KnownBounds { get; } = new("O0008", "range and known-bits simplification", PassStage.Target, PassKind.Optional);

  /// <summary>
  /// O0030 as Go's legalization runs it (#3097): the expressions of integral floats converted to an
  /// integer or compared, the <c>float64</c> variables they write and the functions of their results,
  /// computed with <c>int32</c> and <c>int64</c> (<see cref="IrIntegralFloats"/>).
  /// </summary>
  public static PassEntry IntegralFloats { get; } = new("O0030", "integral float narrowing", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0005 Go's legalization runs over every function (#3113): conditions that are constants (<see cref="GoDecidedConditions"/>).</summary>
  public static PassEntry DecidedConditions { get; } = new("O0005", "dead-code removal", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0062 Go's legalization runs over a whole module (#3924, #3936): integers of any size that are words of 64 bits (<see cref="GoBigWords"/>).</summary>
  public static PassEntry BigWords { get; } = new("O0062", "Python int specialization", PassStage.Target, PassKind.Optional);

  /// <summary>The part of O0006 Go's legalization runs over the functions of the program (#3282): calls of functions that are one operator (<see cref="GoOperatorCalls"/>).</summary>
  public static PassEntry OperatorCalls { get; } = new("O0006", "inlining", PassStage.Target, PassKind.Optional);

  private static bool Runs(PassEntry pass, TargetPassOptions passes) => passes.Level != OptimizationLevel.None && !passes.Disabled.Contains(pass.Id);

  /// <summary>
  /// The module with every floating-point operation the backend does not write replaced by its
  /// portable implementation and every integer operation Go has no form of replaced by the call of its
  /// helper of the library (<see cref="GoLibrary"/>), each copied into the module.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="implementations">Gives the libraries as one module; asked only when needed.</param>
  /// <param name="profile">The profile.</param>
  /// <param name="mode">The floating-point mode; Go writes the same in both.</param>
  /// <param name="capabilities">The capability table; the standard one when <see langword="null"/>.</param>
  /// <param name="passes">Whether <see cref="DecidedConditions"/>, <see cref="IntegralFloats"/>, <see cref="BigWords"/> and <see cref="OperatorCalls"/> run; they do by default.</param>
  /// <returns>The module to emit.</returns>
  public static IrModule Legalize(IrModule module, Func<IrModule> implementations, GoProfile profile, FloatMode mode, GoCapabilities? capabilities = null, TargetPassOptions? passes = null) {
    // Selection runs first (ADR 0400): until #2195 the chosen part of every alternative.
    module = GoAsyncFunctions.Lower(GoResourceScopes.Lower(AlternativeSelection.Select(module)));
    ArgumentNullException.ThrowIfNull(profile);
    // In front of all else, which then sees arrays and integers only.
    module = GoPointers.Run(module);
    // A pointer has one nil: null beside undefined is a struct that says which (#4516).
    if (IrMissingSets.FieldRefusals(module, "go").Count == 0 && IrMissingSets.StructRefusals(module, "go").Count == 0)
      module = IrMissingSets.ToStructs(module);

    // O0030 before the floats are legalized, and again over the helpers of the library the legalization
    // adds, so that a second legalization finds nothing to do.
    passes ??= TargetPassOptions.Default;
    var narrows = Runs(IntegralFloats, passes);
    // In front of the conditions: an interval decides some of them.
    if (narrows) {
      module = GoWholeRemainders.Run(module);
      var missing = GoMissingWords.Of(module);
      var (conversions, unchanged) = (GoConversionCalls.Of(module, missing), GoUnchangedCalls.Of(module));
      module = GoFloatCounters.Run(GoWholeFields.Run(LibraryLegalization.Lower(module, implementations, (expression, _) => missing.Rewrite(expression) ?? conversions.Rewrite(expression) ?? unchanged.Rewrite(expression))));
    }

    if (Runs(DecidedConditions, passes))
      module = GoDecidedConditions.Run(module);
    // The part of O0062 in front of the integers (#4329): the count of a shift is one of them then.
    if (Runs(BigWords, passes))
      module = GoNumberConversions.Run(module);

    // The words behind the trees: what is left of the floats is read as a word or is none. The next O0030 computes with them.
    if (narrows)
      module = GoWholeTexts.Run(GoWholeRemainders.Numbered(module));
    // Behind the integers, whose ranges it asks, and in front of the words of the floats, which are made of its own.
    if (Runs(BigWords, passes))
      module = GoBigWords.WithoutEmptied(module, Runs(OperatorCalls, passes) ? GoBigWords.Run(GoOperatorCalls.RunOfAnySize(module)) : GoBigWords.Run(module, false));
    if (narrows)
      module = GoWordNumbers.Run(module);

    var floats = FloatLegalization.Rewrite(Writes);
    var helpers = GoLibrary.Rewrite();
    var (whole, copies) = (module, GoListCopies.Of(module));
    var legalized = LibraryLegalization.Lower(SequenceFusion.Run(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), implementations, (expression, calls) => floats(expression, calls) ?? helpers(expression, calls) ?? copies.Rewrite(expression) ?? SequenceLegalization.Rewrite(expression, calls));
    // A function nothing calls any more, since each of its copies was one of a whole list.
    legalized = GoBigWords.WithoutEmptied(whole, legalized);
    if (narrows)
      legalized = IrIntegralFloats.Lower(legalized, IrType.I64);
    // Again: a number may have become an integer just now.
    if (Runs(BigWords, passes))
      legalized = GoNumberConversions.Run(legalized);

    // Last: O0030 knows the functions of its results by their calls.
    return Runs(OperatorCalls, passes) ? GoOperatorCalls.Run(legalized) : legalized;
  }

  /// <summary>
  /// The Go name of every function of a module, by its name in the IR: a public function's is
  /// exported, what a caller of the package calls; any other's is not.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The names.</returns>
  public static IReadOnlyDictionary<string, string> FunctionNames(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return new Writer(GoProfile.Default, GoCapabilities.Standard, FloatMode.Accurate, PackageName(module)).Names(module);
  }

}
