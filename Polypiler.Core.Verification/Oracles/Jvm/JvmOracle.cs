using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Oracles.Jvm;

/// <summary>The diagnostics of the JVM oracle (#843), as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class JvmOracleDiagnostics {

  /// <summary><c>PLY3190</c>: the JVM run failed: a source that does not compile, the harness ending with a code of its own, a limit. Arguments: the export, the cause.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Failed = new("PLY3190", DiagnosticSeverity.Error, ExitCode.OracleFailure, "JVM oracle failed for '{0}': {1}", "jvm.oracle");

  /// <summary><c>PLY3191</c>: the harness cannot invoke the export. Arguments: the export, the parameter's index, its JVM descriptor.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unsupported = new("PLY3191", DiagnosticSeverity.Error, ExitCode.OracleFailure, "the JVM harness cannot invoke '{0}': parameter {1} has type {2}", "jvm.harness");

  /// <summary><c>PLY3192</c>: the JVM rejects a class under full verification. Arguments: the class, the error's class, its message.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Rejected = new("PLY3192", DiagnosticSeverity.Error, ExitCode.TargetBuildFailure, "the JVM rejects class '{0}': {1}: {2}", "jvm.verify");

}

/// <summary>A failure of the JVM oracle, with the diagnostics that say why.</summary>
/// <param name="message">What failed.</param>
/// <param name="diagnostics">The diagnostics, <c>PLY3190</c> or <c>PLY3191</c> among them.</param>
public sealed class JvmOracleException(string message, IReadOnlyList<Diagnostic> diagnostics)
  : Exception(string.Concat(message, string.Concat(diagnostics.Select(diagnostic => "\n" + diagnostic)))) {

  /// <summary>Why the oracle failed.</summary>
  public IReadOnlyList<Diagnostic> Diagnostics { get; } = diagnostics;

}

/// <summary>Class files compiled from Java sources by the pinned <c>jdk</c>, or why they were not.</summary>
/// <param name="Classes">The class files by their path in the class path, <c>pkg/Name.class</c>; empty when the build failed.</param>
/// <param name="Diagnostics"><c>PLY3190</c> with <c>javac</c>'s errors when the build failed; empty otherwise.</param>
public sealed record JvmBuild(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> Classes, IReadOnlyList<Diagnostic> Diagnostics) {

  /// <summary>Whether the classes were built.</summary>
  public bool Succeeded => this.Diagnostics.Count == 0;

}

/// <summary>
/// The JVM of the pinned <c>jdk</c> as the oracle of fixture classes (#843, PRD §23.1): the harness of
/// <c>tests/support/JvmHarness</c>, compiled by the JDK's <c>javac</c> in the sandbox, runs under
/// <c>java -Xverify:all</c>, loads the class, invokes one static method through a method handle once per
/// input image on fresh arrays and prints the output image of each call, or the class of the Throwable
/// that escaped, which <see cref="JavaTraps"/> classifies. It is also the language runner <c>jvm</c>:
/// the signature of a call is the caller's, checked by the harness against the method; with none, the
/// oracle derives it from the method (<see cref="Signature"/>).
/// </summary>
public sealed class JvmOracle : LanguageRunnerBase, IVerificationOracle {

  /// <summary>The key of the JDK in <c>tooling/toolchains.lock</c>; its executable is <c>javac</c>.</summary>
  public const string Toolchain = JavaRunner.Jdk;

  /// <summary>The folder of the fixture classes in the run directory.</summary>
  public const string ClassFolder = "classes";

  /// <summary>The option that verifies every class the JVM loads, the fixture's among them.</summary>
  public const string VerifyAll = "-Xverify:all";

  private const string HarnessSource = "JvmHarness.java";
  private const string HarnessClass = "JvmHarness";
  private const string HarnessFolder = "harness";
  private const string BuildFolder = "out";
  private const int ProtocolExit = 2;
  private const int UnsupportedExit = 3;
  private const int RejectedExit = 4;

  private static readonly Regex _compilerError = new(@"^\S+\.java:\d+: error: ", RegexOptions.CultureInvariant);
  private static readonly string[] _withheld = ["JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "CLASSPATH"];

  private readonly ICrossLanguageRunner _runner;
  private readonly IReadOnlyDictionary<string, ReadOnlyMemory<byte>> _classes;
  private readonly string _export;
  private readonly RunLimits _buildLimits;
  private readonly RunLimits _driverLimits;
  private readonly CallSignature? _signature;
  private readonly IReadOnlyDictionary<string, string> _environment;
  private readonly Lazy<IReadOnlyDictionary<string, ReadOnlyMemory<byte>>> _harness;

  /// <summary>Creates the oracle of one export of a set of classes.</summary>
  /// <param name="runner">Runs the plans; its resolver resolves <see cref="Toolchain"/> and <see cref="JavaRunner.Java"/>.</param>
  /// <param name="classes">The class files by their path in the class path, <c>pkg/Name.class</c>.</param>
  /// <param name="export"><c>&lt;binary class name&gt;.&lt;method&gt;</c>, with overloads followed by the JVM descriptor: <c>fixtures.Adler32.compute([B)I</c>.</param>
  public JvmOracle(ICrossLanguageRunner runner, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> classes, string export)
    : this(runner, classes, export, null) { }

  /// <summary>Creates the oracle of one export of a set of classes.</summary>
  /// <param name="runner">Runs the plans; its resolver resolves <see cref="Toolchain"/> and <see cref="JavaRunner.Java"/>.</param>
  /// <param name="classes">The class files by their path in the class path, <c>pkg/Name.class</c>.</param>
  /// <param name="export"><c>&lt;binary class name&gt;.&lt;method&gt;</c>, with overloads followed by the JVM descriptor: <c>fixtures.Adler32.compute([B)I</c>.</param>
  /// <param name="signature">The signature of the calls, such as a vector file's, which may mark an array <c>inout</c> to observe it or <c>opt&lt;seq&lt;T&gt;&gt;</c> to pass <c>null</c>; the derived one (<see cref="Signature"/>) when <see langword="null"/>.</param>
  /// <param name="buildLimits">The limits of the harness build; the runner's defaults when <see langword="null"/>.</param>
  /// <param name="driverLimits">The limits of a harness run; the runner's defaults when <see langword="null"/>.</param>
  /// <param name="environment">Further variables of every step, such as <c>JAVA_HOME</c> of the pinned JDK; <c>JAVA_TOOL_OPTIONS</c>, <c>_JAVA_OPTIONS</c>, <c>JDK_JAVA_OPTIONS</c> and <c>CLASSPATH</c> are not passed on.</param>
  public JvmOracle(ICrossLanguageRunner runner, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> classes, string export, CallSignature? signature,
      RunLimits? buildLimits = null, RunLimits? driverLimits = null, IReadOnlyDictionary<string, string>? environment = null) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentNullException.ThrowIfNull(classes);
    ArgumentException.ThrowIfNullOrWhiteSpace(export);
    this._runner = runner;
    this._classes = classes;
    this._export = export;
    this._signature = signature;
    this._buildLimits = buildLimits ?? RunLimits.Default;
    this._driverLimits = driverLimits ?? RunLimits.Default;
    this._environment = Withhold(environment);
    this._harness = new(() => BuildHarness(runner, this._buildLimits, this._environment, export), LazyThreadSafetyMode.ExecutionAndPublication);
  }

  /// <inheritdoc />
  public string Id => "jvm";

  /// <inheritdoc />
  public OracleKind Kind => OracleKind.SourceToolchain;

  /// <inheritdoc />
  public string Producer => Toolchain;

  /// <inheritdoc />
  public string? ReferenceFile => null;

  /// <inheritdoc />
  public override string Language => "jvm";

  /// <inheritdoc />
  public override IReadOnlyList<string> Toolchains => [Toolchain, JavaRunner.Java];

  /// <summary>The harness source, as <c>tests/support/JvmHarness/JvmHarness.java</c> holds it.</summary>
  public static string Harness { get; } = Resource(HarnessSource);

  private static string Resource(string name) {
    using var stream = typeof(JvmOracle).Assembly.GetManifestResourceStream("Polypiler.Core.Verification.Oracles.Jvm.Harness." + name)
      ?? throw new InvalidOperationException($"the harness file {name} is not embedded in the assembly");
    using var reader = new StreamReader(stream);
    return reader.ReadToEnd();
  }

  /// <summary>
  /// Compiles Java sources with the pinned <c>jdk</c>: <c>javac --release &lt;release&gt; -g:none -encoding UTF-8</c>,
  /// its messages in English.
  /// </summary>
  /// <param name="runner">Runs the plan.</param>
  /// <param name="sources">The sources by file name.</param>
  /// <param name="release">The Java SE release the classes are compiled for, such as 17 or 21.</param>
  /// <param name="limits">The limits of the build; the runner's defaults when <see langword="null"/>.</param>
  /// <param name="environment">Further variables of the step, such as <c>JAVA_HOME</c>.</param>
  /// <returns>The classes, or <c>PLY3190</c> with every error <c>javac</c> reported.</returns>
  public static JvmBuild Build(ICrossLanguageRunner runner, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> sources, int release, RunLimits? limits = null, IReadOnlyDictionary<string, string>? environment = null) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentNullException.ThrowIfNull(sources);
    ArgumentOutOfRangeException.ThrowIfLessThan(release, 8);
    var variables = Withhold(environment);
    var names = sources.Keys.Order(StringComparer.Ordinal).ToList();
    var step = new ProcessSpec(Toolchain, ["-J-Duser.language=en", "-J-Duser.country=US", "--release", release.ToString(CultureInfo.InvariantCulture), "-g:none", "-encoding", "UTF-8", "-d", BuildFolder, .. names]) { Environment = variables };
    var plan = new RunPlan(sources, [step], new ProcessSpec(Toolchain, "-version") { Environment = variables }, limits ?? RunLimits.Default, TrustLevel.Trusted) { Collect = [BuildFolder] };
    var result = runner.RunAsync(plan).GetAwaiter().GetResult();
    var subject = string.Join(", ", names);
    if (result.Outcome == RunOutcome.Completed && result.Collected.Count > 0)
      return new(result.Collected.Where(file => file.Key.EndsWith(".class", StringComparison.Ordinal))
        .ToDictionary(file => file.Key[(BuildFolder.Length + 1)..], file => file.Value, StringComparer.Ordinal), []);

    var output = BuildOutput(result);
    var errors = output.Split('\n').Select(line => line.Trim()).Where(line => _compilerError.IsMatch(line)).Distinct(StringComparer.Ordinal).ToList();
    var cause = errors.Count > 0 ? string.Join("; ", errors) : $"the build ended with {result.Outcome}: {output.Trim()}";
    return new(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal), [.. result.Diagnostics, Diagnostic.Create(JvmOracleDiagnostics.Failed, null, subject, cause)]);
  }

  /// <summary>
  /// The signature the oracle derives from the method: every parameter <c>in</c>, named <c>p0</c>,
  /// <c>p1</c>, …; an array of <c>T</c> as <c>seq&lt;T&gt;</c>.
  /// </summary>
  /// <exception cref="JvmOracleException"><c>PLY3191</c>: the harness cannot invoke the method; <c>PLY3190</c>: the harness failed.</exception>
  public CallSignature Signature() {
    var result = this.RunHarness(["describe", this._export]);
    var words = Text(result.Stdout).Trim().Split(' ');
    var parameters = new List<CallParameter>();
    for (var index = 0; index + 2 < words.Length && words[index] != "->"; index += 3)
      parameters.Add(new(words[index], ImageType.Parse(words[index + 2]), ParameterMode.In));

    return new(parameters, words[^1] == "void" ? null : ImageType.Parse(words[^1]));
  }

  /// <inheritdoc />
  public Task<OracleResult> EvaluateAsync(OracleRequest request, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(request);
    cancellationToken.ThrowIfCancellationRequested();
    try {
      var signature = this._signature ?? this.Signature();
      var outcomes = this.ExecuteFunction("", this._export, signature, [.. request.Vectors.Select(vector => vector.Input)]);
      return Task.FromResult(new OracleResult([.. outcomes.Select(Image)], []));
    } catch (JvmOracleException exception) {
      return Task.FromResult(new OracleResult([], exception.Diagnostics));
    } catch (LanguageRunnerException exception) {
      IReadOnlyList<Diagnostic> diagnostics = exception.Diagnostics.Any(diagnostic => diagnostic.Code.StartsWith("PLY319", StringComparison.Ordinal))
        ? exception.Diagnostics
        : [.. exception.Diagnostics, Diagnostic.Create(JvmOracleDiagnostics.Failed, null, this._export, exception.Message)];
      return Task.FromResult(new OracleResult([], diagnostics));
    }
  }

  /// <summary>The bytes of a call's outcome: the output image, or the UTF-8 trap line <c>!&lt;class&gt; &lt;binary class name&gt;</c>.</summary>
  public static byte[] Image(CallOutcome outcome) {
    ArgumentNullException.ThrowIfNull(outcome);
    return outcome.Image ?? Encoding.UTF8.GetBytes($"!{outcome.Trap} {outcome.NativeTrapName}");
  }

  /// <summary>Compiles the harness; <c>PLY0030</c> with <c>PLY3190</c> when it does not compile.</summary>
  /// <param name="input">Ignored: the oracle's classes are what the harness loads.</param>
  public override CompileResult Compile(RunnerInput input) {
    ArgumentNullException.ThrowIfNull(input);
    try {
      _ = this._harness.Value;
      return new(RunOutcome.Completed, "", [], Completed());
    } catch (JvmOracleException exception) {
      var build = new RunResult(RunOutcome.BuildFailed, -1, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, exception.Diagnostics);
      return new(RunOutcome.BuildFailed, "", exception.Diagnostics, build);
    }
  }

  /// <summary>Runs the harness with the given arguments under full verification, the classes on its class path.</summary>
  public override RunResult Execute(CompileResult compiled, IReadOnlyList<string> arguments) {
    ArgumentNullException.ThrowIfNull(compiled);
    ArgumentNullException.ThrowIfNull(arguments);
    return this.Run(this.Plan(arguments, ReadOnlyMemory<byte>.Empty, TrustLevel.Trusted));
  }

  /// <summary>Classes have no test suite of their own.</summary>
  /// <exception cref="NotSupportedException">Always.</exception>
  public override TestReport RunTests(string projectDirectory) => throw new NotSupportedException("jvm classes have no test runner; their tests are their vectors");

  /// <inheritdoc />
  protected override RunResult RunDriver(string directory, string export, CallSignature signature, ReadOnlyMemory<byte> inputs, TrustLevel trust) {
    var tokens = new List<string> { "call", export };
    foreach (var parameter in signature.Parameters) {
      if (parameter.Mode == ParameterMode.Out)
        throw new JvmOracleException($"'{export}' cannot be called", [Diagnostic.Create(JvmOracleDiagnostics.Unsupported, null, export,
          signature.Parameters.ToList().IndexOf(parameter).ToString(CultureInfo.InvariantCulture), $"out {parameter.Type}")]);
      tokens.Add($"{(parameter.Mode == ParameterMode.InOut ? "inout" : "in")}:{parameter.Type}");
    }

    tokens.Add("->");
    tokens.Add(signature.Result?.ToString() ?? "void");
    var result = this.Run(this.Plan(tokens, inputs, trust));
    if (result.Outcome != RunOutcome.Completed)
      return result with { Diagnostics = [.. result.Diagnostics, Diagnostic.Create(JvmOracleDiagnostics.Failed, null, export, Cause(result))] };
    if (result.ExitCode != 0)
      return result with { Diagnostics = [.. result.Diagnostics, this.HarnessFailure(result)] };

    return result with { Stdout = Encoding.UTF8.GetBytes(string.Concat(Text(result.Stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => Classify(line) + "\n"))) };
  }

  /// <summary>
  /// A harness line with its Throwable classified: <c>!raw &lt;binary name&gt; &lt;simple names, class first&gt; &lt;message in hexadecimal or -&gt;</c>
  /// becomes <c>!&lt;trap class&gt; &lt;binary name&gt;</c> by <see cref="JavaTraps"/>; any other line is kept.
  /// </summary>
  /// <param name="line">The line.</param>
  public static string Classify(string line) {
    ArgumentNullException.ThrowIfNull(line);
    if (!line.StartsWith("!raw ", StringComparison.Ordinal))
      return line;

    var words = line[5..].Split(' ');
    if (words.Length != 3)
      return line;

    string? message;
    try {
      message = words[2] == "-" ? null : Encoding.UTF8.GetString(Convert.FromHexString(words[2]));
    } catch (FormatException) {
      return line;
    }

    var (trap, _) = JavaTraps.Classify(words[1].Split(','), message);
    return $"!{trap} {words[0]}";
  }

  /// <inheritdoc />
  protected override Diagnostic? ProtocolError(string reason) => Diagnostic.Create(JvmOracleDiagnostics.Failed, null, this._export, "the harness output does not follow the protocol: " + reason);

  /// <inheritdoc />
  protected override Diagnostic? InputError(string reason) => Diagnostic.Create(JvmOracleDiagnostics.Failed, null, this._export, "an input image does not fit the signature: " + reason);

  /// <summary>
  /// Compiles the harness with the JDK's <c>javac</c> and keeps its class files; a source that does not
  /// compile is <c>PLY3190</c> with <c>javac</c>'s message.
  /// </summary>
  internal static IReadOnlyDictionary<string, ReadOnlyMemory<byte>> BuildHarness(ICrossLanguageRunner runner, RunLimits limits, IReadOnlyDictionary<string, string> environment, string subject) {
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [HarnessSource] = Encoding.UTF8.GetBytes(Harness) };
    var step = new ProcessSpec(Toolchain, "-J-Duser.language=en", "-J-Duser.country=US", "-encoding", "UTF-8", "-d", HarnessFolder, HarnessSource) { Environment = environment };
    var result = runner.RunAsync(new RunPlan(files, [step], new ProcessSpec(Toolchain, "-version") { Environment = environment }, limits, TrustLevel.Trusted) { Collect = [HarnessFolder] })
      .GetAwaiter().GetResult();
    if (result.Outcome != RunOutcome.Completed || result.Collected.Count == 0)
      throw new JvmOracleException("the JVM harness did not compile", [.. result.Diagnostics, Diagnostic.Create(JvmOracleDiagnostics.Failed, null, subject, $"the harness build ended with {result.Outcome}: {BuildOutput(result).Trim()}")]);

    return result.Collected;
  }

  /// <summary>The plan of one harness run: <c>java -XX:-UsePerfData -Xverify:all -cp harness:classes JvmHarness &lt;arguments&gt;</c>.</summary>
  internal static RunPlan HarnessPlan(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> harness, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> classes,
      IReadOnlyList<string> arguments, ReadOnlyMemory<byte> stdin, RunLimits limits, TrustLevel trust, IReadOnlyDictionary<string, string> environment) {
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(harness, StringComparer.Ordinal);
    foreach (var (path, bytes) in classes)
      files[ClassFolder + "/" + path.Replace('\\', '/').TrimStart('/')] = bytes;
    var classPath = string.Join(Path.PathSeparator, HarnessFolder, ClassFolder);
    return new(files, [], new ProcessSpec(JavaRunner.Java, ["-XX:-UsePerfData", VerifyAll, "-cp", classPath, HarnessClass, .. arguments], stdin) { Environment = environment }, limits, trust);
  }

  /// <summary>The variables of a step, without those that would change how the JVM starts.</summary>
  internal static IReadOnlyDictionary<string, string> Withhold(IReadOnlyDictionary<string, string>? environment)
    => (environment ?? new Dictionary<string, string>()).Where(variable => !_withheld.Contains(variable.Key, StringComparer.OrdinalIgnoreCase))
      .ToDictionary(variable => variable.Key, variable => variable.Value, StringComparer.Ordinal);

  private RunPlan Plan(IReadOnlyList<string> arguments, ReadOnlyMemory<byte> stdin, TrustLevel trust)
    => HarnessPlan(this._harness.Value, this._classes, arguments, stdin, this._driverLimits, trust, this._environment);

  private Diagnostic HarnessFailure(RunResult result) {
    var stderr = Text(result.Stderr).Trim();
    if (result.ExitCode == UnsupportedExit && stderr.StartsWith("unsupported ", StringComparison.Ordinal)) {
      var words = stderr.Split(' ', 3);
      if (words.Length == 3)
        return Diagnostic.Create(JvmOracleDiagnostics.Unsupported, null, this._export, words[1], words[2]);
    }

    return Diagnostic.Create(JvmOracleDiagnostics.Failed, null, this._export, result.ExitCode == ProtocolExit ? stderr : $"the harness ended with exit code {result.ExitCode}: {stderr}");
  }

  /// <summary>Runs the harness outside the call protocol; a failure becomes a <see cref="JvmOracleException"/>.</summary>
  private RunResult RunHarness(IReadOnlyList<string> arguments) {
    var result = this.Run(this.Plan(arguments, ReadOnlyMemory<byte>.Empty, TrustLevel.Trusted));
    if (result.Outcome == RunOutcome.Completed && result.ExitCode == 0)
      return result;

    var diagnostic = result.Outcome != RunOutcome.Completed ? Diagnostic.Create(JvmOracleDiagnostics.Failed, null, this._export, Cause(result)) : this.HarnessFailure(result);
    throw new JvmOracleException($"the JVM harness cannot describe '{this._export}'", [.. result.Diagnostics, diagnostic]);
  }

  /// <summary>The exit code of the harness for a class the JVM rejects.</summary>
  internal static int RejectedExitCode => RejectedExit;

  private static RunResult Completed() => new(RunOutcome.Completed, 0, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, []);

  internal static string Cause(RunResult result) => result.Outcome switch {
    RunOutcome.TimedOut => "time limit",
    RunOutcome.MemoryExceeded => "memory limit",
    RunOutcome.OutputExceeded => "output limit",
    _ => $"the run ended with {result.Outcome}"
  };

  internal static string BuildOutput(RunResult result)
    => string.Join("\n", result.Diagnostics.Select(diagnostic => $"{diagnostic.Message}\n{diagnostic.Cause}").Append(Text(result.Stdout)).Append(Text(result.Stderr)));

  private RunResult Run(RunPlan plan) => this._runner.RunAsync(plan).GetAwaiter().GetResult();

  internal static string Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);

}
