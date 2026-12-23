using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Runners;

/// <summary>The diagnostics of the C++ runner, as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class CppRunnerDiagnostics {

  /// <summary><c>PLY1491</c>: a compiler rejected the input. Arguments: the compiler, the configuration, the first error line.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Rejected = new("PLY1491", DiagnosticSeverity.Error, ExitCode.TargetBuildFailure, "{0} ({1}) rejected the input: {2}", "cpp.runner.compile");

  /// <summary><c>PLY1492</c>: the driver or the test executable crashed outside a call. Arguments: the exit code or signal, standard error.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Crashed = new("PLY1492", DiagnosticSeverity.Error, ExitCode.OracleFailure, "the C++ driver died outside a call with {0}: {1}", "cpp.runner.crash");

  /// <summary><c>PLY1494</c>: the detail of a mismatching call. Arguments: the tuple, the expected and the actual values.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Mismatch = new("PLY1494", DiagnosticSeverity.Error, ExitCode.OracleFailure, "tuple {0}: expected {1}, actual {2}", "cpp.runner.mismatch");

  /// <summary><c>PLY1495</c>: malformed driver output, or an input image that does not decode completely under the signature.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Protocol = new("PLY1495", DiagnosticSeverity.Error, ExitCode.OracleFailure, "{0}", "cpp.runner.protocol");

  /// <summary><c>PLY1496</c>: the compilers or configurations give different outcomes for one call. Arguments: the tuple, both builds and outcomes.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Disagreement = new("PLY1496", DiagnosticSeverity.Error, ExitCode.OracleFailure, "tuple {0}: {1} gives {2}, {3} gives {4}", "cpp.runner.disagreement");

  /// <summary><c>PLY1497</c>: a sanitizer report where a value was expected. Argument: the first report line.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Undefined = new("PLY1497", DiagnosticSeverity.Error, ExitCode.OracleFailure, "tuple {0} has undefined behaviour: {1}", "cpp.runner.undefined");

  /// <summary><c>PLY1498</c>: the export is not found or overloaded, a declared type has no image, or the signature does not fit the declaration.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unsupported = new("PLY1498", DiagnosticSeverity.Error, ExitCode.OracleFailure, "{0}", "cpp.runner.declaration");

  /// <summary><c>PLY1499</c>: a sanitizing build was skipped, because the platform's compiler has no sanitizers. Argument: the compiler.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor SanitizersSkipped = new("PLY1499", DiagnosticSeverity.Info, null, "the sanitize build of {0} was skipped: the platform has no sanitizers for it", "cpp.runner.sanitizers");

}

/// <summary>
/// The language runner of C++ (#412). <see cref="Compile"/> reads the export's declaration from
/// <c>clang</c> (<see cref="CppSignatureReader"/>), refuses a signature that does not fit it with
/// <c>PLY1498</c> before anything is built, generates the driver (<see cref="CppDriverGenerator"/>)
/// and builds it once per compiler and configuration of the options (<see cref="CppRunnerOptions.Builds"/>),
/// every step a plan of the cross-language runner. Every call runs on every build; the outcomes of the
/// first are returned, and every other build must give the same ones, except for a call the first
/// answers with undefined behaviour or a memory error (<c>PLY1496</c>). A sanitizer report, a
/// <c>ply_trap</c> or a signal ends the driver: that call's trap is read from standard error and the
/// exit status (<see cref="CppTrapTable.Classify"/>) and the driver restarts on the remaining lines.
/// <see cref="RunTests"/> builds a doctest executable and reads its XML report.
/// </summary>
public sealed class CppRunner : LanguageRunnerBase {

  /// <summary>The key of <c>gcc</c> in <c>tooling/toolchains.lock</c>.</summary>
  public const string Gcc = "gcc";

  /// <summary>The key of <c>clang</c> in <c>tooling/toolchains.lock</c>, which also reads the declarations.</summary>
  public const string Clang = "clang";

  /// <summary>The key of the vendored doctest header in <c>tooling/toolchains.lock</c>.</summary>
  public const string Doctest = "doctest";

  /// <summary>Where the doctest header is placed in a test run's directory, as a system include directory.</summary>
  public const string DoctestFolder = "polypiler_doctest";

  private const string BuildFile = "build.txt";

  private const string Inputs = "inputs.hex";

  private readonly ICrossLanguageRunner _runner;
  private readonly string _workspace;
  private readonly IReadOnlyDictionary<string, string> _environment;
  private readonly string? _doctestHeader;
  private List<string?> _evidence = [];

  /// <summary>Creates a runner.</summary>
  /// <param name="runner">Runs the plans; its resolver resolves <see cref="Gcc"/> and <see cref="Clang"/>.</param>
  /// <param name="workspace">The folder each build's programs are kept in.</param>
  /// <param name="options">How units are built and run; a profile's parts are applied on top of them.</param>
  /// <param name="environment">Further variables of every step, such as <c>SDKROOT</c> on macOS.</param>
  /// <param name="doctestHeader">The vendored <c>doctest.h</c> that <see cref="RunTests"/> compiles against; <see langword="null"/> when there is none.</param>
  public CppRunner(ICrossLanguageRunner runner, string workspace, CppRunnerOptions? options = null, IReadOnlyDictionary<string, string>? environment = null, string? doctestHeader = null) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentNullException.ThrowIfNull(workspace);
    this._runner = runner;
    this._workspace = workspace;
    this.Options = options ?? CppRunnerOptions.Default;
    this._environment = environment ?? new Dictionary<string, string>(StringComparer.Ordinal);
    this._doctestHeader = doctestHeader;
  }

  /// <summary>How units are built and run.</summary>
  public CppRunnerOptions Options { get; }

  /// <inheritdoc />
  public override string Language => "cpp";

  /// <inheritdoc />
  public override IReadOnlyList<string> Toolchains => [Gcc, Clang, Doctest];

  /// <summary>How many times the last <see cref="LanguageRunnerBase.ExecuteFunction(string, string, CallSignature, IReadOnlyList{byte[]})"/> started a driver, over every build.</summary>
  public int DriverStarts { get; private set; }

  /// <summary>The outcomes of every build in the last call of <see cref="LanguageRunnerBase.ExecuteFunction(string, string, CallSignature, IReadOnlyList{byte[]})"/>, by its program name: one driver line per call.</summary>
  public IReadOnlyDictionary<string, IReadOnlyList<string>> LastLines { get; private set; } = new Dictionary<string, IReadOnlyList<string>>();

  /// <summary>The evidence of the returned outcomes of the last call: per call the sanitizer or signal line it died with, else <see langword="null"/>.</summary>
  public IReadOnlyList<string?> LastEvidence => this._evidence;

  /// <summary>The signature the declaration of an export gives, read by <c>clang</c> from the sources of a unit.</summary>
  /// <param name="files">The unit's files.</param>
  /// <param name="export">The qualified name of the export.</param>
  /// <param name="profile">The profile, whose parts may set the standard and the signedness of <c>char</c>.</param>
  /// <returns>The signature, every parameter in its default mode.</returns>
  /// <exception cref="LanguageRunnerException">The declaration cannot be read (<c>PLY1498</c>, or the shared codes of the run).</exception>
  public CallSignature Derive(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, string export, string profile) {
    ArgumentNullException.ThrowIfNull(files);
    var options = this.Options.ForProfile(profile);
    var (declaration, failure) = this.Declaration(files, export, options, TrustLevel.Trusted);
    return declaration?.Signature ?? throw new LanguageRunnerException($"the declaration of '{export}' cannot be read", failure!.Diagnostics);
  }

  /// <inheritdoc />
  public override CompileResult Compile(RunnerInput input) {
    ArgumentNullException.ThrowIfNull(input);
    var options = this.Options.ForProfile(input.Profile);
    var (declaration, failure) = this.Declaration(input.Files, input.Export, options, input.Trust);
    if (declaration is null)
      return failure!;

    string driver;
    try {
      driver = CppDriverGenerator.Generate(Sources(input.Files), declaration, input.Signature, Sources(input.Files).Any(name => CppDriverGenerator.DefinesMain(Text(input.Files[name]))));
    } catch (CppSignatureException exception) {
      return Refused(CppRunnerDiagnostics.Unsupported, exception.Message);
    }

    var files = new Dictionary<string, ReadOnlyMemory<byte>>(input.Files, StringComparer.Ordinal) { [CppDriverGenerator.FileName] = Encoding.UTF8.GetBytes(driver) };
    var (results, diagnostics) = this.Build(files, options, [CppDriverGenerator.FileName], input.Trust);
    var directory = Path.Combine(this._workspace, Guid.NewGuid().ToString("N"));
    var notes = options.Skipped.Select(skipped => Diagnostic.Create(CppRunnerDiagnostics.SanitizersSkipped, null, skipped.Compiler)).ToList();
    var failed = results.FirstOrDefault(result => result.Result.Outcome != RunOutcome.Completed);
    if (failed.Result is not null)
      return new(failed.Result.Outcome, directory, [.. diagnostics, .. notes], failed.Result);

    Directory.CreateDirectory(directory);
    foreach (var (program, result) in results)
      File.WriteAllBytes(Path.Combine(directory, program), result.Collected[program].ToArray());

    File.WriteAllLines(Path.Combine(directory, BuildFile), [input.Export, .. results.Select(result => result.Program)]);
    return new(RunOutcome.Completed, directory, notes, results[0].Result);
  }

  /// <summary>Runs the program of the first build with the arguments: the <c>main</c> of the unit.</summary>
  /// <param name="compiled">The build.</param>
  /// <param name="arguments">The program's arguments.</param>
  /// <returns>What the program did.</returns>
  public override RunResult Execute(CompileResult compiled, IReadOnlyList<string> arguments) {
    ArgumentNullException.ThrowIfNull(compiled);
    ArgumentNullException.ThrowIfNull(arguments);
    var program = File.ReadAllLines(Path.Combine(compiled.Directory, BuildFile))[1];
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [program] = File.ReadAllBytes(Path.Combine(compiled.Directory, program)) };
    var step = ProcessSpec.Built(program, arguments) with { Environment = this._environment };
    return this._runner.RunAsync(new RunPlan(files, [], step, RunLimits.Default, TrustLevel.Trusted)).GetAwaiter().GetResult();
  }

  /// <summary>
  /// Builds the doctest executable of a generated package - every <c>*.cpp</c> of the folder, with the
  /// vendored <c>doctest.h</c> as a system header and a <c>main</c> of doctest's own unless a source
  /// implements it - with the first compiler and configuration, runs it with <c>-r=xml</c> and reads
  /// the report: one test case per <c>TestCase</c>, a failure per failed case with its first failed assertion.
  /// </summary>
  /// <param name="projectDirectory">The package.</param>
  /// <returns>The counts and failures.</returns>
  /// <exception cref="LanguageRunnerException">No doctest header was given, the package does not compile, or the executable wrote no report.</exception>
  public override TestReport RunTests(string projectDirectory) {
    ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
    if (this._doctestHeader is null)
      throw new LanguageRunnerException("the C++ runner was created without the doctest header", []);

    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
    foreach (var path in Directory.EnumerateFiles(projectDirectory, "*", SearchOption.AllDirectories))
      files[Path.GetRelativePath(projectDirectory, path).Replace('\\', '/')] = File.ReadAllBytes(path);

    var sources = files.Keys.Where(name => name.EndsWith(".cpp", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
    if (!sources.Any(name => Text(files[name]).Contains("DOCTEST_CONFIG_IMPLEMENT", StringComparison.Ordinal))) {
      files["polypiler_doctest_main.cpp"] = Encoding.UTF8.GetBytes("#define DOCTEST_CONFIG_IMPLEMENT_WITH_MAIN\n#include <doctest.h>\n");
      sources.Add("polypiler_doctest_main.cpp");
    }

    files[DoctestFolder + "/doctest.h"] = File.ReadAllBytes(this._doctestHeader);
    var options = this.Options with { SystemIncludeDirectories = this.Options.SystemIncludeDirectories.Append(DoctestFolder).ToArray() };
    var (compiler, configuration) = options.Builds[0];
    var program = CppRunnerOptions.Program(compiler, configuration);
    var build = this.Step(compiler, [.. options.Switches(compiler, configuration), .. sources, "-o", program, .. CppRunnerOptions.Libraries(compiler)]);
    var run = ProcessSpec.Built(program, "-r=xml", "--no-colors=true") with { Environment = this._environment };
    var result = this._runner.RunAsync(new RunPlan(files, [build], run, RunLimits.Default, TrustLevel.Trusted)).GetAwaiter().GetResult();
    if (result.Outcome == RunOutcome.BuildFailed)
      throw new LanguageRunnerException("the C++ test package does not compile", [.. result.Diagnostics, Diagnostic.Create(CppRunnerDiagnostics.Rejected, null, compiler, Name(configuration), FirstError(Cause(result)))]);
    if (result.Outcome != RunOutcome.Completed)
      throw new LanguageRunnerException($"the C++ test run ended with {result.Outcome}", result.Diagnostics);

    var stdout = Text(result.Stdout);
    var start = stdout.IndexOf("<doctest", StringComparison.Ordinal);
    if (start < 0) {
      var stderr = Text(result.Stderr).Trim();
      throw new LanguageRunnerException("the doctest executable wrote no report", [Diagnostic.Create(CppRunnerDiagnostics.Crashed, null, ExitText(result.ExitCode), stderr) with { Cause = stderr }]);
    }

    return DoctestReport(stdout[start..]);
  }

  /// <summary>Reads doctest's XML report: one test per <c>TestCase</c>, skipped ones counted apart, a failure per failed case with its first failed assertion.</summary>
  /// <param name="xml">The report.</param>
  /// <returns>The counts and failures.</returns>
  /// <exception cref="FormatException">The text is no doctest report.</exception>
  public static TestReport DoctestReport(string xml) {
    ArgumentNullException.ThrowIfNull(xml);
    XDocument document;
    try {
      document = XDocument.Parse(xml);
    } catch (System.Xml.XmlException exception) {
      throw new FormatException($"the doctest report is no XML: {exception.Message}", exception);
    }

    if (document.Root!.Name.LocalName != "doctest")
      throw new FormatException("the doctest report has no root element 'doctest'");

    var total = 0;
    var passed = 0;
    var skipped = 0;
    var failures = new List<TestFailure>();
    foreach (var testCase in document.Descendants("TestCase")) {
      ++total;
      if ((string?)testCase.Attribute("skipped") == "true") {
        ++skipped;
        continue;
      }

      var results = testCase.Element("OverallResultsAsserts");
      var failed = (int?)results?.Attribute("failures") ?? 0;
      var thrown = testCase.Elements("Exception").FirstOrDefault();
      if (failed == 0 && thrown is null && (string?)results?.Attribute("test_case_success") != "false") {
        ++passed;
        continue;
      }

      var expression = testCase.Descendants("Expression").FirstOrDefault(element => (string?)element.Attribute("success") == "false");
      var message = expression is not null
        ? $"{(string?)expression.Attribute("type")}( {Child(expression, "Original")} ) is {Child(expression, "Expanded")} at {(string?)expression.Attribute("filename")}:{(string?)expression.Attribute("line")}"
        : thrown is not null ? $"threw {thrown.Value.Trim()}" : "failed";
      failures.Add(new((string?)testCase.Attribute("name") ?? "", message));
    }

    return new(total, passed, failures.Count, skipped, failures);

    static string Child(XElement element, string name) => element.Element(name)?.Value.Trim() ?? "";
  }

  /// <summary>
  /// The diagnostics of the vectors of a report that failed: <c>PLY0051</c> or <c>PLY0052</c> of the
  /// comparer, each followed by <c>PLY1494</c> with the decoded values, and by <c>PLY1497</c> where the
  /// call ended in a sanitizer report though the vector expects a value.
  /// </summary>
  /// <param name="report">The report of <see cref="LanguageRunnerBase.RunVectors"/> by this runner.</param>
  /// <param name="vectors">The vectors it ran.</param>
  /// <returns>The diagnostics, empty when every vector passed.</returns>
  public IReadOnlyList<Diagnostic> Explain(Oracles.ComparisonReport report, Oracles.VectorFile vectors) {
    ArgumentNullException.ThrowIfNull(report);
    ArgumentNullException.ThrowIfNull(vectors);
    var signature = vectors.Signature ?? throw new ImageException("a vector file used by a language runner requires a call signature");
    var diagnostics = new List<Diagnostic>();
    var compared = report.Diagnostics(vectors.Fixture);
    var failed = 0;
    for (var index = 0; index < report.Outcomes.Count; ++index) {
      var outcome = report.Outcomes[index];
      if (outcome.Passed)
        continue;

      var vector = vectors.Vectors[index];
      diagnostics.Add(compared[failed++]);
      var expected = vector.Expected is { } image ? Convert.ToHexStringLower(image) : "!" + vector.ExpectedTrap;
      diagnostics.Add(Diagnostic.Create(CppRunnerDiagnostics.Mismatch, null, index, Describe(signature, expected), Describe(signature, outcome.ActualHex)));
      if (vector.Expected is not null && index < this._evidence.Count && this._evidence[index] is { } evidence)
        diagnostics.Add(Diagnostic.Create(CppRunnerDiagnostics.Undefined, null, index, evidence));
    }

    return diagnostics;
  }

  /// <inheritdoc />
  protected override Diagnostic? ProtocolError(string reason) => Diagnostic.Create(CppRunnerDiagnostics.Protocol, null, $"the driver output does not follow the protocol: {reason}");

  /// <inheritdoc />
  protected override Diagnostic? InputError(string reason) => Diagnostic.Create(CppRunnerDiagnostics.Protocol, null, $"an input image does not decode under the signature: {reason}");

  /// <inheritdoc />
  protected override RunResult RunDriver(string directory, string export, CallSignature signature, ReadOnlyMemory<byte> inputs, TrustLevel trust) {
    var build = File.ReadAllLines(Path.Combine(directory, BuildFile));
    if (build[0] != export)
      return Failed(Diagnostic.Create(CppRunnerDiagnostics.Protocol, null, $"the build drives '{build[0]}', not '{export}'"));

    var total = Text(inputs).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
    this.DriverStarts = 0;
    this._evidence = [];
    var lines = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
    var evidence = new Dictionary<string, List<CppDeath?>>(StringComparer.Ordinal);
    RunResult? first = null;
    foreach (var program in build.Skip(1)) {
      var (programLines, deaths, failure) = this.RunAll(directory, program, inputs, total, trust);
      if (failure is not null)
        return failure;

      lines[program] = programLines;
      evidence[program] = deaths;
      first ??= new RunResult(RunOutcome.Completed, 0, Encoding.UTF8.GetBytes(string.Concat(programLines.Select(line => line + "\n"))), ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, []);
    }

    this.LastLines = lines;
    var primary = build[1];
    var primaryDeaths = evidence[primary];
    this._evidence = [.. primaryDeaths.Select(death => death is { IsUndefined: true } ? death.Evidence : null)];
    foreach (var program in build.Skip(2))
      for (var index = 0; index < lines[primary].Count && index < lines[program].Count; ++index)
        if (primaryDeaths[index] is not { IsUndefined: true } && lines[primary][index] != lines[program][index])
          return Failed(Diagnostic.Create(CppRunnerDiagnostics.Disagreement, null, index, Describe(primary), lines[primary][index], Describe(program), lines[program][index]));

    if (!this.Options.AllowUndefinedBehaviour && primaryDeaths.Select((death, index) => (death, index)).FirstOrDefault(entry => entry.death is { IsUndefined: true }) is { death: { } undefined } found)
      return Failed(Diagnostic.Create(CppRunnerDiagnostics.Undefined, null, found.index, undefined.Evidence));

    return first!;
  }

  /// <summary>
  /// Runs one build's driver on every input line, restarting it after a call that ended it: the call
  /// is the first line without output, its trap read from what the driver left. Returns the lines,
  /// per line the death it came from, or the failed run.
  /// </summary>
  private (List<string> Lines, List<CppDeath?> Deaths, RunResult? Failure) RunAll(string directory, string program, ReadOnlyMemory<byte> inputs, int total, TrustLevel trust) {
    var lines = new List<string>();
    var deaths = new List<CppDeath?>();
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) {
      [program] = File.ReadAllBytes(Path.Combine(directory, program)),
      [Inputs] = inputs
    };
    while (true) {
      var step = ProcessSpec.Built(program, CppDriverGenerator.DriverSwitch, Inputs, lines.Count.ToString(CultureInfo.InvariantCulture)) with { Environment = this.DriverEnvironment };
      var result = this._runner.RunAsync(new RunPlan(files, [], step, this.Options.DriverLimits, trust)).GetAwaiter().GetResult();
      ++this.DriverStarts;
      if (result.Outcome != RunOutcome.Completed)
        return (lines, deaths, result);

      var stdout = Text(result.Stdout);
      var complete = stdout.LastIndexOf('\n') + 1;
      foreach (var line in stdout[..complete].Split('\n', StringSplitOptions.None).SkipLast(1)) {
        lines.Add(line);
        deaths.Add(null);
      }

      if (result.ExitCode == 0)
        return (lines, deaths, null);

      var stderr = Text(result.Stderr);
      if (result.ExitCode == CppDriverGenerator.ProtocolExitCode)
        return (lines, deaths, result with { Diagnostics = result.Diagnostics.Append(Diagnostic.Create(CppRunnerDiagnostics.Protocol, null, $"the driver could not read input line {lines.Count + 1}: it does not decode completely under the signature")).ToArray() });

      var crash = Diagnostic.Create(CppRunnerDiagnostics.Crashed, null, ExitText(result.ExitCode), stderr.Trim()) with { Cause = stderr.Trim() };
      if (!stderr.Contains(CppDriverGenerator.ReadyLine, StringComparison.Ordinal) || lines.Count >= total)
        return (lines, deaths, result with { Diagnostics = result.Diagnostics.Append(crash).ToArray() });

      var death = CppTrapTable.Classify(stderr, Signal(result.ExitCode), this.Options.TrapCodes);
      if (death is null)
        return (lines, deaths, result with { Diagnostics = result.Diagnostics.Append(crash).ToArray() });

      lines.Add($"!{death.Trap} {death.NativeName}");
      deaths.Add(death);
      if (lines.Count >= total)
        return (lines, deaths, null);
    }
  }

  /// <summary>The variables of a driver run: the given ones, and sanitizer options that print reports without colour or symbolizer and keep the exit status a report gives.</summary>
  private IReadOnlyDictionary<string, string> DriverEnvironment => new Dictionary<string, string>(this._environment, StringComparer.Ordinal) {
    ["ASAN_OPTIONS"] = "color=never:symbolize=0:detect_leaks=0:handle_abort=0:handle_sigill=0",
    ["UBSAN_OPTIONS"] = "color=never:symbolize=0:print_stacktrace=0:halt_on_error=1"
  };

  /// <summary>Reads the declaration of the export with <c>clang</c>; the refusal when it cannot be read or the sources do not compile.</summary>
  private (CppDeclaration? Declaration, CompileResult? Failure) Declaration(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, string export, CppRunnerOptions options, TrustLevel trust) {
    var sources = Sources(files);
    string probe;
    try {
      probe = CppSignatureReader.ProbeSource(sources, export);
    } catch (CppSignatureException exception) {
      return (null, Refused(CppRunnerDiagnostics.Unsupported, exception.Message));
    }

    var probing = new Dictionary<string, ReadOnlyMemory<byte>>(files, StringComparer.Ordinal) { [CppSignatureReader.ProbeFile] = Encoding.UTF8.GetBytes(probe) };
    var arguments = new List<string>(options.Switches(Clang, CppConfiguration.Release).Where(argument => argument != "-O2" && argument != "-pedantic-errors")) {
      "-fsyntax-only", "-Xclang", "-ast-dump=json", "-Xclang", "-ast-dump-filter=" + CppSignatureReader.ProbeVariable, CppSignatureReader.ProbeFile
    };
    var result = this._runner.RunAsync(new RunPlan(probing, [], this.Step(Clang, arguments), RunLimits.Default, trust)).GetAwaiter().GetResult();
    if (result.Outcome != RunOutcome.Completed)
      return (null, new(result.Outcome, "", result.Diagnostics, result));

    var stderr = Text(result.Stderr);
    if (result.ExitCode != 0) {
      if (CppSignatureReader.ProbeFailure(export, stderr) is { } reason)
        return (null, Refused(CppRunnerDiagnostics.Unsupported, reason));

      return (null, this.Rejections(files, sources, options, trust) ?? Refused(CppRunnerDiagnostics.Unsupported, $"clang cannot read the declaration of '{export}': {FirstError(stderr)}"));
    }

    try {
      return (CppSignatureReader.Read(Text(result.Stdout), export, sources.Select(name => Text(files[name])), options.CharSigned), null);
    } catch (CppSignatureException exception) {
      return (null, Refused(CppRunnerDiagnostics.Unsupported, exception.Message));
    }
  }

  /// <summary>The rejections of sources that do not compile: each compiler checks them, and every one that rejects them is reported; <see langword="null"/> when none does.</summary>
  private CompileResult? Rejections(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, IReadOnlyList<string> sources, CppRunnerOptions options, TrustLevel trust) {
    var diagnostics = new List<Diagnostic>();
    RunResult? failed = null;
    foreach (var compiler in options.Compilers) {
      var configuration = options.Builds.FirstOrDefault(build => build.Compiler == compiler).Configuration;
      var check = this.Step(compiler, [.. options.Switches(compiler, configuration), "-fsyntax-only", .. sources]);
      var result = this._runner.RunAsync(new RunPlan(files, [check], this.Step(compiler, "--version"), RunLimits.Default, trust)).GetAwaiter().GetResult();
      if (result.Outcome == RunOutcome.Completed)
        continue;

      failed ??= result;
      diagnostics.AddRange(result.Diagnostics);
      if (result.Outcome == RunOutcome.BuildFailed)
        diagnostics.Add(Diagnostic.Create(CppRunnerDiagnostics.Rejected, null, compiler, Name(configuration), FirstError(Cause(result))));
    }

    return failed is null ? null : new(failed.Outcome, "", diagnostics, failed);
  }

  /// <summary>Builds the driver with every build of the options, one plan each, so that every compiler that rejects it is reported.</summary>
  private (List<(string Program, RunResult Result)> Results, List<Diagnostic> Diagnostics) Build(Dictionary<string, ReadOnlyMemory<byte>> files, CppRunnerOptions options, IReadOnlyList<string> sources, TrustLevel trust) {
    var results = new List<(string, RunResult)>();
    var diagnostics = new List<Diagnostic>();
    foreach (var (compiler, configuration) in options.Builds) {
      var program = CppRunnerOptions.Program(compiler, configuration);
      var build = this.Step(compiler, [.. options.Switches(compiler, configuration), .. sources, "-o", program, .. CppRunnerOptions.Libraries(compiler)]);
      var result = this._runner.RunAsync(new RunPlan(files, [build], this.Step(compiler, "--version"), RunLimits.Default, trust) { Collect = [program] }).GetAwaiter().GetResult();
      results.Add((program, result));
      diagnostics.AddRange(result.Diagnostics);
      if (result.Outcome == RunOutcome.BuildFailed)
        diagnostics.Add(Diagnostic.Create(CppRunnerDiagnostics.Rejected, null, compiler, Name(configuration), FirstError(Cause(result))));
    }

    return (results, diagnostics);
  }

  private ProcessSpec Step(string compiler, params IReadOnlyList<string> arguments) => new(compiler, arguments) { Environment = this._environment };

  /// <summary>The <c>*.cpp</c> files of a unit, in ordinal order, without the runner's own.</summary>
  private static List<string> Sources(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files)
    => [.. files.Keys.Where(name => name.EndsWith(".cpp", StringComparison.Ordinal) && name != CppDriverGenerator.FileName && name != CppSignatureReader.ProbeFile).Order(StringComparer.Ordinal)];

  /// <summary>The first line of a compiler's output that reports an error, else its first line.</summary>
  internal static string FirstError(string output) {
    var lines = output.Split('\n').Select(line => line.TrimEnd('\r').Trim()).Where(line => line.Length > 0).ToList();
    return lines.FirstOrDefault(line => line.Contains("error:", StringComparison.Ordinal) || line.Contains("error ", StringComparison.Ordinal) || line.Contains("undefined reference", StringComparison.Ordinal))
      ?? lines.FirstOrDefault() ?? "the compiler printed nothing";
  }

  /// <summary>The signal of an exit status: a process killed by a signal exits with 128 and the signal's number.</summary>
  internal static int Signal(int exitCode) => !OperatingSystem.IsWindows() && exitCode is > 128 and < 160 ? exitCode - 128 : 0;

  private static string ExitText(int exitCode) => Signal(exitCode) is var signal and > 0 ? $"signal {signal}" : $"exit code {exitCode}";

  private static string Name(CppConfiguration configuration) => configuration == CppConfiguration.Sanitize ? "sanitize" : "release";

  private static string Describe(string program) => Path.GetFileNameWithoutExtension(program)["driver-".Length..].Replace('-', '/');

  private static CompileResult Refused(DiagnosticDescriptor descriptor, string message) {
    var diagnostic = Diagnostic.Create(descriptor, null, message);
    var refusal = new RunResult(RunOutcome.BuildFailed, -1, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, [diagnostic]);
    return new(RunOutcome.BuildFailed, "", [diagnostic], refusal);
  }

  private static RunResult Failed(Diagnostic diagnostic)
    => new(RunOutcome.Completed, CppDriverGenerator.ProtocolExitCode, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, [diagnostic]);

  /// <summary>What a failed build printed: the causes its diagnostics carry.</summary>
  private static string Cause(RunResult result) => string.Join('\n', result.Diagnostics.Select(diagnostic => diagnostic.Cause).Where(cause => !string.IsNullOrEmpty(cause)));

  private static string Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);

  /// <summary>An outcome as a person reads it: a trap as <c>!class</c>, an image as its decoded values, or its hexadecimal where it does not decode.</summary>
  private static string Describe(CallSignature signature, string outcome) {
    if (outcome.StartsWith('!'))
      return outcome;
    if (outcome.Length == 0)
      return "nothing";

    var image = Convert.FromHexString(outcome);
    try {
      var values = CallImages.Decode(signature, CallImage.Output, image);
      return values.Count == 1 && values[0].Name == CallImages.ResultName ? values[0].Value.ToString()! : string.Join(", ", values);
    } catch (ImageException) {
      return outcome;
    }
  }

}
