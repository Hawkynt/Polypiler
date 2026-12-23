using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Runners;

/// <summary>The diagnostics of the TypeScript runner, as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class TypeScriptRunnerDiagnostics {

  /// <summary><c>PLY1991</c>: the TypeScript compiler rejected the input; one per error, with its <c>TS</c> id, text and source range. Argument: the error.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Rejected = new("PLY1991", DiagnosticSeverity.Error, ExitCode.TargetBuildFailure, "the TypeScript compiler rejected the input: {0}", "typescript.runner.compile");

  /// <summary><c>PLY1992</c>: the driver or the test host exited non-zero outside a per-call trap. Arguments: the exit code, standard error.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Crashed = new("PLY1992", DiagnosticSeverity.Error, ExitCode.OracleFailure, "the TypeScript driver exited with code {0}: {1}", "typescript.runner.crash");

  /// <summary><c>PLY1994</c>: the detail of a mismatching call. Arguments: the call's index, the expected and the actual outcome.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Mismatch = new("PLY1994", DiagnosticSeverity.Error, ExitCode.SemanticMismatch, "call {0}: expected {1}, actual {2}", "typescript.runner.mismatch");

  /// <summary><c>PLY1995</c>: a protocol error, an image that does not fit the signature, a signature incompatible with the declaration, or an export that does not exist. Argument: the reason.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Protocol = new("PLY1995", DiagnosticSeverity.Error, ExitCode.OracleFailure, "{0}", "typescript.runner.protocol");

  /// <summary><c>PLY1996</c>: the package is not acceptable for the sandbox: it declares dependencies or is not an ES module. Argument: the reason.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unacceptable = new("PLY1996", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "the package is not acceptable for the sandbox: {0}", "typescript.runner.package");

}

/// <summary>
/// The language runner of TypeScript, <c>typescript</c> on the toolchains <c>node</c> and
/// <c>typescript</c>: <c>tsc</c> compiles every program as written (<see cref="Config"/>: strict,
/// ES2022, NodeNext, into <c>out</c>) and node runs it, each step a plan of the cross-language runner.
/// A call compiles the unit together with a generated driver (<see cref="TypeScriptDriverGenerator"/>)
/// and runs <c>node out/driver.js</c>. A package is an ES module without dependencies; nothing is
/// installed. A supplied signature is checked against the declaration <c>tsc</c> emits, and
/// <see cref="Derive"/> derives one from it (<see cref="TypeScriptSignatures"/>).
/// </summary>
public sealed partial class TypeScriptRunner : LanguageRunnerBase, IHelperRunner {

  /// <summary>The key of node in <c>tooling/toolchains.lock</c>.</summary>
  public const string Node = "node";

  /// <summary>The key of the TypeScript compiler in <c>tooling/toolchains.lock</c>.</summary>
  public const string TypeScript = "typescript";

  /// <summary>The directory <c>tsc</c> writes the JavaScript and the declarations to.</summary>
  public const string OutputDirectory = "out";

  /// <summary>The name of the compiler configuration.</summary>
  public const string ConfigName = "tsconfig.json";

  /// <summary>
  /// The compiler configuration of every build: <c>strict</c>, <c>target: ES2022</c>,
  /// <c>module: NodeNext</c>, <c>outDir: out</c> beside a <c>rootDir</c> of the run, declarations on
  /// (they carry the signature), and no ambient type packages, since nothing is installed.
  /// </summary>
  public const string Config = """
    {
      "compilerOptions": {
        "strict": true,
        "target": "ES2022",
        "module": "NodeNext",
        "moduleResolution": "NodeNext",
        "rootDir": ".",
        "outDir": "out",
        "declaration": true,
        "types": [],
        "skipLibCheck": true
      },
      "exclude": ["out", "node_modules"]
    }
    """;

  private const string _package = "{ \"type\": \"module\" }\n";

  private readonly ICrossLanguageRunner _runner;
  private readonly string _workspace;
  private readonly RunLimits _buildLimits;
  private readonly RunLimits _driverLimits;

  /// <summary>Creates a runner.</summary>
  /// <param name="runner">Runs the plans.</param>
  /// <param name="workspace">The directory the compiled programs are kept in, one directory per build.</param>
  /// <param name="buildLimits">The limits of a build and of a test run; the runner's defaults when <see langword="null"/>.</param>
  /// <param name="driverLimits">The limits of a driver run, a program run and a helper run; the runner's defaults when <see langword="null"/>.</param>
  public TypeScriptRunner(ICrossLanguageRunner runner, string workspace, RunLimits? buildLimits = null, RunLimits? driverLimits = null) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspace);
    this._runner = runner;
    this._workspace = workspace;
    this._buildLimits = buildLimits ?? RunLimits.Default;
    this._driverLimits = driverLimits ?? RunLimits.Default;
  }

  /// <inheritdoc />
  public override string Language => "typescript";

  /// <inheritdoc />
  public override IReadOnlyList<string> Toolchains => [Node, TypeScript];

  /// <summary>
  /// Compiles the program with <c>tsc -p . --pretty false</c> and keeps its sources with what
  /// <c>tsc</c> wrote: <c>PLY0030</c> with one <c>PLY1991</c> per compiler error when it rejects the
  /// program, <c>PLY1996</c> without a build when the package is not acceptable.
  /// </summary>
  /// <param name="input">The modules, the export and its signature.</param>
  public override CompileResult Compile(RunnerInput input) {
    ArgumentNullException.ThrowIfNull(input);
    var directory = Path.Combine(this._workspace, Guid.NewGuid().ToString("N"));
    if (Unacceptable(input.Files) is { } reason)
      return new(RunOutcome.Refused, directory, [Diagnostic.Create(TypeScriptRunnerDiagnostics.Unacceptable, null, reason)], Refused(TypeScriptRunnerDiagnostics.Unacceptable, reason));

    var files = Prepared(input.Files);
    var result = this.Run(new(files, [Compiler()], new(Node, "--version"), this._buildLimits, input.Trust) { Collect = [OutputDirectory] });
    if (result.Outcome != RunOutcome.Completed)
      return new(result.Outcome, directory, Rejections(result), result);

    foreach (var (name, bytes) in files.Concat(result.Collected)) {
      var destination = Path.Combine(directory, name);
      _ = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
      File.WriteAllBytes(destination, bytes.Span);
    }

    return new(result.Outcome, directory, [], result);
  }

  /// <summary>
  /// The call signature of an export as the table derives it from the declaration <c>tsc</c> emits:
  /// one build of the program.
  /// </summary>
  /// <param name="files">The modules.</param>
  /// <param name="export">The export.</param>
  /// <returns>The signature.</returns>
  /// <exception cref="LanguageRunnerException">The package is not acceptable (<c>PLY1996</c>), it does not compile (<c>PLY1991</c>), or the export has no derivable signature (<c>PLY1995</c>).</exception>
  public CallSignature Derive(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, string export) {
    ArgumentNullException.ThrowIfNull(files);
    ArgumentException.ThrowIfNullOrWhiteSpace(export);
    var compiled = this.Compile(new(files, export, new([], null), "typescript", TrustLevel.Trusted));
    try {
      if (compiled.Outcome != RunOutcome.Completed)
        throw new LanguageRunnerException($"the TypeScript build ended with {compiled.Outcome}", compiled.Diagnostics);

      try {
        return TypeScriptSignatures.Derive(Declarations(NodeRunner.Files(compiled.Directory), export, out _), export);
      } catch (ArgumentException exception) {
        throw new LanguageRunnerException("the export has no derivable signature", [Diagnostic.Create(TypeScriptRunnerDiagnostics.Protocol, null, Reason(exception))]);
      }
    } finally {
      if (Directory.Exists(compiled.Directory))
        Directory.Delete(compiled.Directory, true);
    }
  }

  /// <summary>
  /// Why a package cannot run in the sandbox, or <see langword="null"/>: a <c>package.json</c> that
  /// is no JSON object, declares <c>dependencies</c> or <c>devDependencies</c>, or a <c>type</c>
  /// other than <c>module</c>; a CommonJS module (<c>.cts</c>).
  /// </summary>
  /// <param name="files">The files, by name relative to the package.</param>
  public static string? Unacceptable(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files) {
    ArgumentNullException.ThrowIfNull(files);
    if (files.Keys.Order(StringComparer.Ordinal).FirstOrDefault(name => name.EndsWith(".cts", StringComparison.Ordinal)) is { } commonJs)
      return $"'{commonJs}' is a CommonJS module; the package must be an ES module";
    if (!files.TryGetValue("package.json", out var bytes))
      return null;

    JsonObject? package;
    try {
      package = JsonNode.Parse(bytes.Span) as JsonObject;
    } catch (JsonException exception) {
      return "package.json is not JSON: " + exception.Message;
    }

    if (package is null)
      return "package.json is not a JSON object";

    foreach (var key in new[] { "dependencies", "devDependencies" })
      if (package[key] is JsonObject declared && declared.Count > 0)
        return $"package.json declares {key} ({string.Join(", ", declared.Select(pair => pair.Key))}), and nothing is installed";

    return package["type"] is JsonValue type && type.TryGetValue<string>(out var text) && text == "module" ? null
      : "package.json does not declare \"type\": \"module\"; the package must be an ES module";
  }

  /// <summary>Runs the entry module of a compiled program: <c>node out/&lt;entry&gt;.js &lt;arguments&gt;</c>, the result unchanged.</summary>
  /// <param name="compiled">The build.</param>
  /// <param name="arguments">The arguments.</param>
  /// <exception cref="ArgumentException">The program has no entry module.</exception>
  public override RunResult Execute(CompileResult compiled, IReadOnlyList<string> arguments) {
    ArgumentNullException.ThrowIfNull(compiled);
    ArgumentNullException.ThrowIfNull(arguments);
    var files = NodeRunner.Files(compiled.Directory);
    var entry = OutputDirectory + "/" + TypeScriptDriverGenerator.Compiled(Entry(files));
    return this.Run(new(files, [], new(Node, [entry, .. arguments]), this._driverLimits, TrustLevel.Trusted));
  }

  /// <summary>Runs a helper script as trusted code: <c>node &lt;helper&gt; &lt;arguments&gt;</c> with the standard input given.</summary>
  /// <param name="helperPath">The script; it is copied into the run under its file name.</param>
  /// <param name="arguments">The arguments.</param>
  /// <param name="stdin">The standard input.</param>
  public RunResult RunHelper(string helperPath, IReadOnlyList<string> arguments, ReadOnlyMemory<byte> stdin) {
    ArgumentException.ThrowIfNullOrWhiteSpace(helperPath);
    ArgumentNullException.ThrowIfNull(arguments);
    var name = Path.GetFileName(helperPath);
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [name] = File.ReadAllBytes(helperPath) };
    return this.Run(new(files, [], new(Node, [name, .. arguments], stdin), this._driverLimits, TrustLevel.Trusted));
  }

  /// <summary>
  /// Compiles a package with <c>tsc -p .</c> (its own <c>tsconfig.json</c>, else <see cref="Config"/>)
  /// and runs its compiled <c>node:test</c> files (<see cref="TestPatterns"/>) with <c>node --test --test-reporter=tap</c>;
  /// a suite with a failing test is a report with <c>Failed</c> above zero.
  /// </summary>
  /// <param name="projectDirectory">The package; its <c>node_modules</c> and <c>out</c> are not copied.</param>
  /// <exception cref="LanguageRunnerException">The package is not acceptable, does not compile, or its tests printed no report.</exception>
  public override TestReport RunTests(string projectDirectory) {
    ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
    foreach (var path in Directory.EnumerateFiles(projectDirectory, "*", SearchOption.AllDirectories)) {
      var name = Path.GetRelativePath(projectDirectory, path).Replace('\\', '/');
      if (!name.StartsWith("node_modules/", StringComparison.Ordinal) && !name.StartsWith(OutputDirectory + "/", StringComparison.Ordinal))
        files[name] = File.ReadAllBytes(path);
    }

    if (Unacceptable(files) is { } reason)
      throw new LanguageRunnerException("the TypeScript package is not acceptable", [Diagnostic.Create(TypeScriptRunnerDiagnostics.Unacceptable, null, reason)]);

    var result = this.Run(new(Prepared(files), [Compiler()], new(Node, ["--test", "--test-reporter=tap", .. TestPatterns]), this._buildLimits, TrustLevel.Trusted));
    if (result.Outcome != RunOutcome.Completed)
      throw new LanguageRunnerException($"the TypeScript test run ended with {result.Outcome}", Rejections(result));

    return TapParser.Read(Text(result.Stdout)) ?? throw new LanguageRunnerException("the TypeScript test run printed no report",
      [Diagnostic.Create(TypeScriptRunnerDiagnostics.Crashed, null, result.ExitCode.ToString(CultureInfo.InvariantCulture), Text(result.Stderr).Trim())]);
  }

  /// <summary>The compiled test files <c>node --test</c> runs: node's own naming patterns, inside <c>out</c>.</summary>
  public static IReadOnlyList<string> TestPatterns { get; } = [.. new[] { "*.test.js", "*.test.mjs", "*-test.js", "*_test.js" }.Select(pattern => OutputDirectory + "/**/" + pattern)];

  /// <summary>
  /// The diagnostics of the vectors of a report that failed: <c>PLY0051</c> or <c>PLY0052</c> of the
  /// comparer, each followed by <c>PLY1994</c> with the expected and actual values of the call.
  /// </summary>
  /// <param name="report">The report of <see cref="LanguageRunnerBase.RunVectors"/>.</param>
  /// <param name="vectors">The vectors it ran.</param>
  /// <returns>The diagnostics, empty when every vector passed.</returns>
  public static IReadOnlyList<Diagnostic> Explain(ComparisonReport report, VectorFile vectors) => NodeRunner.Explain(report, vectors, TypeScriptRunnerDiagnostics.Mismatch);

  /// <summary>
  /// The errors of <c>tsc --pretty false</c>, one <c>PLY1991</c> each with the file, line and column
  /// as its source: <c>file(line,column): error TSnnnn: text</c>, or an error without a location.
  /// </summary>
  /// <param name="output">What <c>tsc</c> printed.</param>
  /// <returns>The diagnostics; one with the whole output when it names no error.</returns>
  public static IReadOnlyList<Diagnostic> CompilerErrors(string output) {
    ArgumentNullException.ThrowIfNull(output);
    var errors = ErrorLine().Matches(output).Select(match => {
      var text = $"{match.Groups["code"].Value}: {match.Groups["text"].Value.Trim()}";
      if (!match.Groups["file"].Success)
        return Diagnostic.Create(TypeScriptRunnerDiagnostics.Rejected, null, text);

      var file = match.Groups["file"].Value.Replace('\\', '/');
      var line = int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture);
      var column = int.Parse(match.Groups["column"].Value, CultureInfo.InvariantCulture);
      return Diagnostic.Create(TypeScriptRunnerDiagnostics.Rejected, new(file, line, column, line, column), $"{file}({line},{column}): {text}");
    }).ToList();
    return errors.Count > 0 ? errors : [Diagnostic.Create(TypeScriptRunnerDiagnostics.Rejected, null, output.Trim())];
  }

  /// <summary>
  /// The entry module of a program: <c>index.ts</c>, else <c>index.mts</c>, else the one TypeScript
  /// module when there is exactly one (declaration files, the driver and the output left out).
  /// </summary>
  /// <param name="files">The files, by name relative to the run's directory.</param>
  /// <returns>The entry, relative to the directory.</returns>
  /// <exception cref="ArgumentException">No rule names an entry.</exception>
  public static string Entry(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files) {
    ArgumentNullException.ThrowIfNull(files);
    foreach (var index in new[] { "index.ts", "index.mts" })
      if (files.ContainsKey(index))
        return index;

    var modules = files.Keys.Where(IsModule).ToList();
    return modules.Count == 1 ? modules[0] : throw new ArgumentException($"there is no entry module among {modules.Count} TypeScript module(s): no index.ts or index.mts", nameof(files));
  }

  private static bool IsModule(string name)
    => (name.EndsWith(".ts", StringComparison.Ordinal) || name.EndsWith(".mts", StringComparison.Ordinal))
       && !name.EndsWith(".d.ts", StringComparison.Ordinal) && !name.EndsWith(".d.mts", StringComparison.Ordinal)
       && name != TypeScriptDriverGenerator.FileName && !name.StartsWith(OutputDirectory + "/", StringComparison.Ordinal);

  /// <summary>The declarations of an export in the declaration file <c>tsc</c> wrote for the entry module.</summary>
  private static IReadOnlyList<TypeScriptDeclaration> Declarations(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, string export, out string entry) {
    entry = Entry(files);
    var compiled = TypeScriptDriverGenerator.Compiled(entry);
    var declarations = OutputDirectory + "/" + compiled[..compiled.LastIndexOf('.')] + (compiled.EndsWith(".mjs", StringComparison.Ordinal) ? ".d.mts" : ".d.ts");
    return files.TryGetValue(declarations, out var bytes)
      ? TypeScriptSignatures.Read(Encoding.UTF8.GetString(bytes.Span), export)
      : throw new ArgumentException($"the build wrote no declarations '{declarations}' for the entry module '{entry}'", nameof(files));
  }

  /// <inheritdoc />
  protected override RunResult RunDriver(string directory, string export, CallSignature signature, ReadOnlyMemory<byte> inputs, TrustLevel trust) {
    var compiled = NodeRunner.Files(directory);
    string driver;
    try {
      var declarations = Declarations(compiled, export, out var entry);
      if (TypeScriptSignatures.Incompatibility(signature, declarations, export) is { } reason)
        return Refused(TypeScriptRunnerDiagnostics.Protocol, reason);

      driver = TypeScriptDriverGenerator.Generate(entry, export, signature, declarations.FirstOrDefault(declaration => TypeScriptSignatures.Incompatibility(signature, [declaration], export) is null));
    } catch (ArgumentException exception) {
      return Refused(TypeScriptRunnerDiagnostics.Protocol, Reason(exception));
    }

    var files = compiled.Where(pair => !pair.Key.StartsWith(OutputDirectory + "/", StringComparison.Ordinal)).ToDictionary(StringComparer.Ordinal);
    files[TypeScriptDriverGenerator.FileName] = Encoding.UTF8.GetBytes(driver);
    var result = this.Run(new(files, [Compiler()], new(Node, [TypeScriptDriverGenerator.Program, export], inputs), this._driverLimits, trust));
    if (result.Outcome == RunOutcome.BuildFailed)
      return result with { Diagnostics = Rejections(result) };
    if (result.Outcome != RunOutcome.Completed || result.ExitCode == 0)
      return result;

    var stderr = Text(result.Stderr).Trim();
    var diagnostic = result.ExitCode is TypeScriptDriverGenerator.ProtocolExitCode or TypeScriptDriverGenerator.MissingExportExitCode
      ? Diagnostic.Create(TypeScriptRunnerDiagnostics.Protocol, null, stderr)
      : Diagnostic.Create(TypeScriptRunnerDiagnostics.Crashed, null, result.ExitCode.ToString(CultureInfo.InvariantCulture), stderr) with { Cause = stderr };
    return result with { Diagnostics = result.Diagnostics.Append(diagnostic).ToList() };
  }

  /// <inheritdoc />
  protected override Diagnostic? ProtocolError(string reason) => Diagnostic.Create(TypeScriptRunnerDiagnostics.Protocol, null, reason);

  /// <inheritdoc />
  protected override Diagnostic? InputError(string reason) => Diagnostic.Create(TypeScriptRunnerDiagnostics.Protocol, null, reason);

  /// <summary>The diagnostics of a run that did not complete: those of the run, and after a rejected build one <c>PLY1991</c> per compiler error.</summary>
  private static IReadOnlyList<Diagnostic> Rejections(RunResult result) {
    if (result.Outcome != RunOutcome.BuildFailed)
      return result.Diagnostics;

    var output = string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.Cause).OfType<string>());
    return [.. result.Diagnostics, .. CompilerErrors(output)];
  }

  /// <summary>The files of a build: the configuration and an ES <c>package.json</c> added where the program has none.</summary>
  private static Dictionary<string, ReadOnlyMemory<byte>> Prepared(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files) {
    var prepared = files.ToDictionary(StringComparer.Ordinal);
    prepared.TryAdd(ConfigName, Encoding.UTF8.GetBytes(Config.ReplaceLineEndings("\n") + "\n"));
    prepared.TryAdd("package.json", Encoding.UTF8.GetBytes(_package));
    return prepared;
  }

  private static ProcessSpec Compiler() => new(TypeScript, "-p", ".", "--pretty", "false");

  private static RunResult Refused(DiagnosticDescriptor descriptor, string reason)
    => new(RunOutcome.Refused, -1, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited,
      [Diagnostic.Create(descriptor, null, reason)]);

  private static string Reason(ArgumentException exception) => exception.Message.Replace($" (Parameter '{exception.ParamName}')", "", StringComparison.Ordinal);

  private RunResult Run(RunPlan plan) => this._runner.RunAsync(plan).GetAwaiter().GetResult();

  private static string Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);

  [GeneratedRegex(@"^(?:(?<file>[^\r\n(]+)\((?<line>\d+),(?<column>\d+)\): )?error (?<code>TS\d+): (?<text>[^\r\n]*)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
  private static partial Regex ErrorLine();

}
