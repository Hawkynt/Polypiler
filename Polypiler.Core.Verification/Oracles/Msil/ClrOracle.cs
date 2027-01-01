using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Oracles.Msil;

/// <summary>The diagnostics of the CLR oracle (#867), as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class ClrOracleDiagnostics {

  /// <summary><c>PLY3090</c>: the CLR run failed: a build error, the harness ending with a code of its own, a limit. Arguments: the export, the cause.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Failed = new("PLY3090", DiagnosticSeverity.Error, ExitCode.OracleFailure, "CLR oracle failed for '{0}': {1}", "msil.oracle");

  /// <summary><c>PLY3091</c>: <c>ilverify</c> rejects an assembly. Arguments: the assembly, the method, the IL offset, the message.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unverifiable = new("PLY3091", DiagnosticSeverity.Error, ExitCode.TargetBuildFailure, "ilverify rejects '{0}': {1} at IL_{2:x4}: {3}", "msil.ilverify");

  /// <summary><c>PLY3092</c>: the harness cannot invoke the export. Arguments: the export, the parameter's index, its type.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unsupported = new("PLY3092", DiagnosticSeverity.Error, ExitCode.OracleFailure, "the CLR harness cannot invoke '{0}': parameter {1} has type {2}", "msil.harness");

}

/// <summary>A failure of the CLR oracle, with the diagnostics that say why.</summary>
/// <param name="message">What failed.</param>
/// <param name="diagnostics">The diagnostics, <c>PLY3090</c> or <c>PLY3092</c> among them.</param>
public sealed class ClrOracleException(string message, IReadOnlyList<Diagnostic> diagnostics)
  : Exception(string.Concat(message, string.Concat(diagnostics.Select(diagnostic => "\n" + diagnostic)))) {

  /// <summary>Why the oracle failed.</summary>
  public IReadOnlyList<Diagnostic> Diagnostics { get; } = diagnostics;

}

/// <summary>An assembly built from C# sources by the pinned <c>dotnet-sdk</c>, or why it was not.</summary>
/// <param name="Assembly">The assembly's bytes; empty when the build failed.</param>
/// <param name="Diagnostics"><c>PLY3090</c> with the compiler's errors when the build failed; empty otherwise.</param>
public sealed record ClrBuild(ReadOnlyMemory<byte> Assembly, IReadOnlyList<Diagnostic> Diagnostics) {

  /// <summary>Whether the assembly was built.</summary>
  public bool Succeeded => this.Diagnostics.Count == 0;

}

/// <summary>
/// The CLR of the pinned <c>dotnet-sdk</c> as the oracle of a fixture assembly (#867, PRD §23.1): the
/// harness of <c>tests/support/MsilHarness</c>, built in the sandbox, loads the assembly, invokes one
/// static method once per input image and prints the output image of each call, or the type of the
/// exception that escaped, which <see cref="CSharpTraps"/> classifies. It is also the language runner
/// <c>msil</c>: the signature of a call is the caller's, checked by the harness against the method; with
/// none, the oracle derives it from the method (<see cref="Signature"/>).
/// </summary>
public sealed class ClrOracle : LanguageRunnerBase, IVerificationOracle {

  /// <summary>The key of the toolchain in <c>tooling/toolchains.lock</c>.</summary>
  public const string Toolchain = "dotnet-sdk";

  /// <summary>
  /// How long a <c>dotnet build</c> of a fixture or of the harness may run, in seconds: 300, not the runner's default of 60. Such a
  /// build takes about 4 s, but on a Windows runner that runs the unit tests beside it, it starved past 60 s (run 51891236437:
  /// 32 builds ended with <c>PLY0031</c>, while the same builds took 2.5 to 4.1 s in run 51944452301). A build that hangs still
  /// ends at this limit with <c>PLY0031</c>.
  /// </summary>
  public const int BuildWallTimeSeconds = 300;

  /// <summary>The limits of a build: the runner's defaults, with <see cref="BuildWallTimeSeconds"/> as the wall time.</summary>
  public static RunLimits BuildLimits { get; } = new(TimeSpan.FromSeconds(BuildWallTimeSeconds), RunLimits.Default.MemoryBytes, RunLimits.Default.OutputBytes, RunLimits.Default.Processes);

  /// <summary>The name of the fixture assembly in the run directory.</summary>
  public const string AssemblyFile = "fixture.dll";

  private const string HarnessProject = "MsilHarness.csproj";
  private const string HarnessSource = "Program.cs";
  private const string OutputFolder = "out";
  private const string HarnessAssembly = OutputFolder + "/MsilHarness.dll";
  private const int ProtocolExit = 2;
  private const int UnsupportedExit = 3;

  private readonly ICrossLanguageRunner _runner;
  private readonly ReadOnlyMemory<byte> _assembly;
  private readonly string _export;
  private readonly RunLimits _buildLimits;
  private readonly RunLimits _driverLimits;
  private readonly CallSignature? _signature;
  private readonly Lazy<string> _built;

  /// <summary>Creates the oracle of one export of an assembly.</summary>
  /// <param name="runner">Runs the plans.</param>
  /// <param name="assembly">The assembly's bytes.</param>
  /// <param name="export"><c>Namespace.Type::Method</c>, or with overloads <c>Namespace.Type::Method(System.Int32,System.Int32)</c>.</param>
  /// <param name="buildLimits">The limits of the harness build; <see cref="BuildLimits"/> when <see langword="null"/>.</param>
  /// <param name="driverLimits">The limits of a harness run; the runner's defaults when <see langword="null"/>.</param>
  /// <param name="signature">The signature of the calls, such as a vector file's, which may mark an array <c>inout</c> to observe it; the derived one (<see cref="Signature"/>) when <see langword="null"/>.</param>
  public ClrOracle(ICrossLanguageRunner runner, ReadOnlyMemory<byte> assembly, string export, RunLimits? buildLimits = null, RunLimits? driverLimits = null, CallSignature? signature = null) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentException.ThrowIfNullOrWhiteSpace(export);
    this._runner = runner;
    this._assembly = assembly;
    this._export = export;
    this._buildLimits = buildLimits ?? BuildLimits;
    this._driverLimits = driverLimits ?? RunLimits.Default;
    this._signature = signature;
    this._built = new(this.BuildHarness, LazyThreadSafetyMode.ExecutionAndPublication);
  }

  /// <inheritdoc />
  public string Id => "clr";

  /// <inheritdoc />
  public OracleKind Kind => OracleKind.SourceToolchain;

  /// <inheritdoc />
  public string Producer => Toolchain;

  /// <inheritdoc />
  public string? ReferenceFile => null;

  /// <inheritdoc />
  public override string Language => "msil";

  /// <inheritdoc />
  public override IReadOnlyList<string> Toolchains => [Toolchain];

  /// <summary>The harness source and project, as <c>tests/support/MsilHarness</c> holds them.</summary>
  public static IReadOnlyDictionary<string, string> Harness { get; } = new Dictionary<string, string>(StringComparer.Ordinal) {
    [HarnessProject] = Resource("MsilHarness.csproj"),
    [HarnessSource] = Resource("Program.cs")
  };

  private static string Resource(string name) {
    using var stream = typeof(ClrOracle).Assembly.GetManifestResourceStream("Polypiler.Core.Verification.Oracles.Msil.Harness." + name)
      ?? throw new InvalidOperationException($"the harness file {name} is not embedded in the assembly");
    using var reader = new StreamReader(stream);
    return reader.ReadToEnd();
  }

  /// <summary>
  /// Builds a class library from C# sources with the pinned <c>dotnet-sdk</c> (<c>Deterministic</c>,
  /// <c>Optimize</c>, no debug information), restored without any package source.
  /// </summary>
  /// <param name="runner">Runs the plan.</param>
  /// <param name="sources">The sources by file name.</param>
  /// <param name="name">The assembly's name.</param>
  /// <param name="limits">The limits of the build; <see cref="BuildLimits"/> when <see langword="null"/>.</param>
  /// <returns>The assembly, or <c>PLY3090</c> with every <c>CS</c> error of the compiler.</returns>
  public static ClrBuild Build(ICrossLanguageRunner runner, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> sources, string name, RunLimits? limits = null) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentNullException.ThrowIfNull(sources);
    ArgumentException.ThrowIfNullOrWhiteSpace(name);
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(sources, StringComparer.Ordinal) {
      [name + ".csproj"] = Encoding.UTF8.GetBytes("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n"
        + "    <OutputType>Library</OutputType>\n    <Nullable>enable</Nullable>\n    <ImplicitUsings>disable</ImplicitUsings>\n"
        + "    <Deterministic>true</Deterministic>\n    <Optimize>true</Optimize>\n    <DebugType>none</DebugType>\n  </PropertyGroup>\n</Project>\n"),
      ["NuGet.config"] = Encoding.UTF8.GetBytes(CSharpRunner.OfflineFeed)
    };
    var step = new ProcessSpec(Toolchain, "build", name + ".csproj", "-c", "Release", "-o", OutputFolder, "--nologo", "--disable-build-servers", "-v", "q", "-p:GenerateFullPaths=false");
    var plan = new RunPlan(files, [step], new(Toolchain, "--version"), limits ?? BuildLimits, TrustLevel.Trusted) { Collect = [$"{OutputFolder}/{name}.dll"] };
    var result = runner.RunAsync(plan).GetAwaiter().GetResult();
    if (result.Outcome == RunOutcome.Completed && result.Collected.TryGetValue($"{OutputFolder}/{name}.dll", out var assembly))
      return new(assembly, []);

    var output = BuildOutput(result);
    var errors = CSharpRunner.CompilerErrors(output);
    var cause = errors.Count > 0 ? string.Join("; ", errors) : $"the build ended with {result.Outcome}: {output.Trim()}";
    return new(ReadOnlyMemory<byte>.Empty, [.. result.Diagnostics, Diagnostic.Create(ClrOracleDiagnostics.Failed, null, name, cause)]);
  }

  /// <summary>
  /// The signature the oracle derives from the method: every parameter <c>in</c>, a <c>Span&lt;T&gt;</c>
  /// <c>inout</c>, an array or span of <c>T</c> as <c>seq&lt;T&gt;</c>.
  /// </summary>
  /// <exception cref="ClrOracleException"><c>PLY3092</c>: the harness cannot invoke the method; <c>PLY3090</c>: the harness failed.</exception>
  public CallSignature Signature() {
    var result = this.RunHarness(["describe", AssemblyFile, this._export], ReadOnlyMemory<byte>.Empty);
    var words = Text(result.Stdout).Trim().Split(' ');
    var parameters = new List<CallParameter>();
    for (var index = 0; index + 2 < words.Length && words[index] != "->"; index += 3)
      parameters.Add(new(words[index], ImageType.Parse(words[index + 2]), words[index + 1] == "inout" ? ParameterMode.InOut : ParameterMode.In));

    return new(parameters, words[^1] == "void" ? null : ImageType.Parse(words[^1]));
  }

  /// <inheritdoc />
  public Task<OracleResult> EvaluateAsync(OracleRequest request, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(request);
    cancellationToken.ThrowIfCancellationRequested();
    try {
      var signature = this._signature ?? this.Signature();
      var outcomes = this.ExecuteFunction(this._built.Value, this._export, signature, [.. request.Vectors.Select(vector => vector.Input)]);
      return Task.FromResult(new OracleResult([.. outcomes.Select(Image)], []));
    } catch (ClrOracleException exception) {
      return Task.FromResult(new OracleResult([], exception.Diagnostics));
    } catch (LanguageRunnerException exception) {
      IReadOnlyList<Diagnostic> diagnostics = exception.Diagnostics.Any(diagnostic => diagnostic.Code.StartsWith("PLY309", StringComparison.Ordinal))
        ? exception.Diagnostics
        : [.. exception.Diagnostics, Diagnostic.Create(ClrOracleDiagnostics.Failed, null, this._export, exception.Message)];
      return Task.FromResult(new OracleResult([], diagnostics));
    }
  }

  /// <summary>The bytes of a call's outcome: the output image, or the UTF-8 trap line <c>!&lt;class&gt; &lt;type&gt;</c>.</summary>
  public static byte[] Image(CallOutcome outcome) {
    ArgumentNullException.ThrowIfNull(outcome);
    return outcome.Image ?? Encoding.UTF8.GetBytes($"!{outcome.Trap} {outcome.NativeTrapName}");
  }

  /// <summary>Builds the harness with the oracle's assembly; <c>PLY0030</c> with <c>PLY3090</c> when the build fails.</summary>
  /// <param name="input">Ignored but for its trust level: the oracle's assembly is what the harness loads.</param>
  public override CompileResult Compile(RunnerInput input) {
    ArgumentNullException.ThrowIfNull(input);
    try {
      return new(RunOutcome.Completed, this._built.Value, [], Completed());
    } catch (ClrOracleException exception) {
      var build = new RunResult(RunOutcome.BuildFailed, -1, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, exception.Diagnostics);
      return new(RunOutcome.BuildFailed, "", exception.Diagnostics, build);
    }
  }

  /// <summary>Runs the harness of a build with the given arguments, the assembly as <see cref="AssemblyFile"/> beside it.</summary>
  public override RunResult Execute(CompileResult compiled, IReadOnlyList<string> arguments) {
    ArgumentNullException.ThrowIfNull(compiled);
    ArgumentNullException.ThrowIfNull(arguments);
    return this.Run(new(this.Files(compiled.Directory), [], new(Toolchain, [HarnessAssembly, .. arguments]), this._driverLimits, TrustLevel.Trusted));
  }

  /// <summary>An assembly has no test suite of its own.</summary>
  /// <exception cref="NotSupportedException">Always.</exception>
  public override TestReport RunTests(string projectDirectory) => throw new NotSupportedException("an msil assembly has no test runner; its tests are its vectors");

  /// <inheritdoc />
  protected override RunResult RunDriver(string directory, string export, CallSignature signature, ReadOnlyMemory<byte> inputs, TrustLevel trust) {
    var tokens = new List<string> { HarnessAssembly, "call", AssemblyFile, export };
    foreach (var parameter in signature.Parameters) {
      if (parameter.Mode == ParameterMode.Out)
        throw new ClrOracleException($"'{export}' cannot be called", [Diagnostic.Create(ClrOracleDiagnostics.Unsupported, null, export,
          signature.Parameters.ToList().IndexOf(parameter).ToString(CultureInfo.InvariantCulture), $"out {parameter.Type}")]);
      tokens.Add($"{(parameter.Mode == ParameterMode.InOut ? "inout" : "in")}:{parameter.Type}");
    }

    tokens.Add("->");
    tokens.Add(signature.Result?.ToString() ?? "void");
    var result = this.Run(new(this.Files(directory), [], new(Toolchain, tokens, inputs), this._driverLimits, trust));
    if (result.Outcome != RunOutcome.Completed)
      return result with { Diagnostics = [.. result.Diagnostics, Diagnostic.Create(ClrOracleDiagnostics.Failed, null, export, Cause(result))] };
    if (result.ExitCode != 0)
      return result with { Diagnostics = [.. result.Diagnostics, this.HarnessFailure(result)] };

    // The harness names the exception's type; the class is the C# runner's table.
    var lines = Text(result.Stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => {
      if (!line.StartsWith("!raw ", StringComparison.Ordinal))
        return line;

      var type = line[5..];
      return $"!{CSharpTraps.Classify(type[(type.LastIndexOf('.') + 1)..])} {type}";
    });
    return result with { Stdout = Encoding.UTF8.GetBytes(string.Concat(lines.Select(line => line + "\n"))) };
  }

  /// <inheritdoc />
  protected override Diagnostic? ProtocolError(string reason) => Diagnostic.Create(ClrOracleDiagnostics.Failed, null, this._export, "the harness output does not follow the protocol: " + reason);

  /// <inheritdoc />
  protected override Diagnostic? InputError(string reason) => Diagnostic.Create(ClrOracleDiagnostics.Failed, null, this._export, "an input image does not fit the signature: " + reason);

  private Diagnostic HarnessFailure(RunResult result) {
    var stderr = Text(result.Stderr).Trim();
    if (result.ExitCode == UnsupportedExit && stderr.StartsWith("unsupported ", StringComparison.Ordinal)) {
      var words = stderr.Split(' ', 3);
      return Diagnostic.Create(ClrOracleDiagnostics.Unsupported, null, this._export, words[1], words[2]);
    }

    return Diagnostic.Create(ClrOracleDiagnostics.Failed, null, this._export, result.ExitCode == ProtocolExit ? stderr : $"the harness ended with exit code {result.ExitCode}: {stderr}");
  }

  /// <summary>Runs the harness outside the call protocol; a failure becomes a <see cref="ClrOracleException"/>.</summary>
  private RunResult RunHarness(IReadOnlyList<string> arguments, ReadOnlyMemory<byte> stdin) {
    var result = this.Run(new(this.Files(this._built.Value), [], new(Toolchain, [HarnessAssembly, .. arguments], stdin), this._driverLimits, TrustLevel.Trusted));
    if (result.Outcome == RunOutcome.Completed && result.ExitCode == 0)
      return result;

    var diagnostic = result.Outcome != RunOutcome.Completed ? Diagnostic.Create(ClrOracleDiagnostics.Failed, null, this._export, Cause(result)) : this.HarnessFailure(result);
    throw new ClrOracleException($"the CLR harness cannot describe '{this._export}'", [.. result.Diagnostics, diagnostic]);
  }

  private string BuildHarness() {
    var files = Harness.ToDictionary(file => file.Key, file => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(file.Value), StringComparer.Ordinal);
    files["NuGet.config"] = Encoding.UTF8.GetBytes(CSharpRunner.OfflineFeed);
    var step = new ProcessSpec(Toolchain, "build", HarnessProject, "-c", "Release", "-o", OutputFolder, "--nologo", "--disable-build-servers", "-v", "q", "-p:GenerateFullPaths=false");
    var result = this.Run(new(files, [step], new(Toolchain, "--version"), this._buildLimits, TrustLevel.Trusted) { Collect = [OutputFolder] });
    if (result.Outcome != RunOutcome.Completed)
      throw new ClrOracleException("the CLR harness did not build", [.. result.Diagnostics, Diagnostic.Create(ClrOracleDiagnostics.Failed, null, this._export, $"the harness build ended with {result.Outcome}: {BuildOutput(result).Trim()}")]);

    var directory = Directory.CreateTempSubdirectory("polypiler-clr-").FullName;
    foreach (var (name, bytes) in result.Collected) {
      var destination = Path.Combine(directory, name);
      _ = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
      File.WriteAllBytes(destination, bytes.Span);
    }

    return directory;
  }

  private Dictionary<string, ReadOnlyMemory<byte>> Files(string directory) {
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [AssemblyFile] = this._assembly };
    foreach (var file in Directory.EnumerateFiles(Path.Combine(directory, OutputFolder), "*", SearchOption.AllDirectories))
      files[OutputFolder + "/" + Path.GetRelativePath(Path.Combine(directory, OutputFolder), file).Replace('\\', '/')] = File.ReadAllBytes(file);
    return files;
  }

  private static RunResult Completed() => new(RunOutcome.Completed, 0, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, []);

  private static string Cause(RunResult result) => result.Outcome switch {
    RunOutcome.TimedOut => "time limit",
    RunOutcome.MemoryExceeded => "memory limit",
    RunOutcome.OutputExceeded => "output limit",
    _ => $"the run ended with {result.Outcome}"
  };

  private static string BuildOutput(RunResult result)
    => string.Join("\n", result.Diagnostics.Select(diagnostic => $"{diagnostic.Message}\n{diagnostic.Cause}").Append(Text(result.Stdout)).Append(Text(result.Stderr)));

  private RunResult Run(RunPlan plan) => this._runner.RunAsync(plan).GetAwaiter().GetResult();

  private static string Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);

}
