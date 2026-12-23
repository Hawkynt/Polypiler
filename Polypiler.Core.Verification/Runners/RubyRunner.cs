using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Runners;

/// <summary>The diagnostics of the Ruby runner, as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class RubyRunnerDiagnostics {

  /// <summary><c>PLY2591</c>: <c>ruby -wc</c> rejected a file, with a syntax error or a warning. Arguments: the file, the message.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Rejected = new("PLY2591", DiagnosticSeverity.Error, ExitCode.TargetBuildFailure, "ruby rejected '{0}': {1}", "ruby.runner.compile");

  /// <summary><c>PLY2592</c>: the driver or the test run exited non-zero outside a per-call trap. Arguments: the exit code, standard error.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Crashed = new("PLY2592", DiagnosticSeverity.Error, ExitCode.OracleFailure, "ruby driver exited with code {0}: {1}", "ruby.runner.crash");

  /// <summary><c>PLY2594</c>: the detail of a mismatching call. Arguments: the call's index, the expected and the actual outcome.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Mismatch = new("PLY2594", DiagnosticSeverity.Error, ExitCode.SemanticMismatch, "call {0}: expected {1}, actual {2}", "ruby.runner.mismatch");

  /// <summary><c>PLY2595</c>: a protocol error, an image that does not fit the signature, a signature the driver cannot carry, or an export that is not defined. Argument: the reason.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Protocol = new("PLY2595", DiagnosticSeverity.Error, ExitCode.OracleFailure, "{0}", "ruby.runner.protocol");

}

/// <summary>
/// The language runner of Ruby, <c>ruby</c> on the toolchain <c>ruby</c> (#733): the real interpreter
/// checks and runs every program, each step a plan of the cross-language runner. Ruby has no separate
/// compilation, so <see cref="Compile"/> is <c>ruby -wc</c> of every file, and any output besides
/// <c>Syntax OK</c> - a warning as much as an error - fails it. A call runs the generated driver
/// (<see cref="RubyDriverGenerator"/>) as <c>ruby --disable=gems,rubyopt polypiler_driver.rb
/// polypiler_input.txt</c> in a process of its own per operation. Ruby declares no types, so the
/// signature always comes from the caller. Test suites run under minitest.
/// </summary>
public sealed class RubyRunner : LanguageRunnerBase, IHelperRunner {

  /// <summary>The key of the toolchain in <c>tooling/toolchains.lock</c>.</summary>
  public const string Toolchain = "ruby";

  /// <summary>The key of minitest, the test library of a generated package, in <c>tooling/toolchains.lock</c>.</summary>
  public const string Minitest = "minitest";

  private const string SyntaxOk = "Syntax OK";

  private readonly ICrossLanguageRunner _runner;
  private readonly string _workspace;
  private readonly RunLimits _buildLimits;
  private readonly RunLimits _driverLimits;

  /// <summary>Creates a runner.</summary>
  /// <param name="runner">Runs the plans.</param>
  /// <param name="workspace">The directory the checked programs are kept in, one directory per check.</param>
  /// <param name="buildLimits">The limits of a check and of a test run; the runner's defaults when <see langword="null"/>.</param>
  /// <param name="driverLimits">The limits of a driver run, a program run and a helper run; the runner's defaults when <see langword="null"/>.</param>
  public RubyRunner(ICrossLanguageRunner runner, string workspace, RunLimits? buildLimits = null, RunLimits? driverLimits = null) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspace);
    this._runner = runner;
    this._workspace = workspace;
    this._buildLimits = buildLimits ?? RunLimits.Default;
    this._driverLimits = driverLimits ?? RunLimits.Default;
  }

  /// <inheritdoc />
  public override string Language => "ruby";

  /// <inheritdoc />
  public override IReadOnlyList<string> Toolchains => [Toolchain, Minitest];

  /// <summary>
  /// Checks every <c>.rb</c> file with <c>ruby -wc</c>, a plan each, and keeps the files: when ruby
  /// prints anything but <c>Syntax OK</c> for one, the check fails with <c>PLY0030</c> and <c>PLY2591</c>
  /// naming the file and what ruby said, and no later file is checked.
  /// </summary>
  /// <param name="input">The files, the export and its signature.</param>
  public override CompileResult Compile(RunnerInput input) {
    ArgumentNullException.ThrowIfNull(input);
    var directory = Path.Combine(this._workspace, Guid.NewGuid().ToString("N"));
    var result = Completed();
    foreach (var file in input.Files.Keys.Where(IsSource).Order(StringComparer.Ordinal)) {
      var step = new ProcessSpec(Toolchain, "-wc", file);
      result = this.Run(new(input.Files, [], step, this._buildLimits, input.Trust));
      if (result.Outcome != RunOutcome.Completed)
        return new(result.Outcome, directory, result.Diagnostics, result);

      var said = (Text(result.Stdout) + Text(result.Stderr)).ReplaceLineEndings("\n").Trim();
      if (result.ExitCode != 0 || said != SyntaxOk) {
        var message = string.Join("; ", said.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && line != SyntaxOk));
        var failed = Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, $"ruby -wc {file}", result.ExitCode) with { Cause = said };
        var rejected = Diagnostic.Create(RubyRunnerDiagnostics.Rejected, null, file, message.Length > 0 ? message : $"exit code {result.ExitCode}") with { Cause = said };
        var build = result with { Outcome = RunOutcome.BuildFailed, Diagnostics = [.. result.Diagnostics, failed] };
        return new(RunOutcome.BuildFailed, directory, [.. build.Diagnostics, rejected], build);
      }
    }

    foreach (var (name, bytes) in input.Files) {
      var destination = Path.Combine(directory, name);
      _ = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
      File.WriteAllBytes(destination, bytes.Span);
    }

    return new(RunOutcome.Completed, directory, [], result);
  }

  /// <summary>Runs the first <c>.rb</c> file of a checked program: <c>ruby --disable=gems,rubyopt &lt;file&gt; &lt;arguments&gt;</c>, the result unchanged.</summary>
  /// <param name="compiled">The check.</param>
  /// <param name="arguments">The arguments.</param>
  /// <exception cref="ArgumentException">The program has no Ruby file.</exception>
  public override RunResult Execute(CompileResult compiled, IReadOnlyList<string> arguments) {
    ArgumentNullException.ThrowIfNull(compiled);
    ArgumentNullException.ThrowIfNull(arguments);
    var files = Files(compiled.Directory);
    var entry = Sources(files).FirstOrDefault() ?? throw new ArgumentException("the program has no .rb file", nameof(compiled));
    return this.Run(new(files, [], new(Toolchain, ["--disable=gems,rubyopt", entry, .. arguments]), this._driverLimits, TrustLevel.Trusted));
  }

  /// <summary>Runs a helper script as trusted code on the pinned ruby: <c>ruby --disable=gems,rubyopt &lt;script&gt; &lt;arguments&gt;</c>.</summary>
  /// <param name="helperPath">The script; it is copied into the run under its file name.</param>
  /// <param name="arguments">The arguments.</param>
  /// <param name="stdin">The standard input.</param>
  public RunResult RunHelper(string helperPath, IReadOnlyList<string> arguments, ReadOnlyMemory<byte> stdin) {
    ArgumentException.ThrowIfNullOrWhiteSpace(helperPath);
    ArgumentNullException.ThrowIfNull(arguments);
    var name = Path.GetFileName(helperPath);
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [name] = File.ReadAllBytes(helperPath) };
    return this.Run(new(files, [], new(Toolchain, ["--disable=gems,rubyopt", name, .. arguments], stdin), this._driverLimits, TrustLevel.Trusted));
  }

  /// <summary>
  /// Runs the minitest files <c>test/test_*.rb</c> of a generated package in ordinal order in one
  /// process, <c>ruby -Ilib -Itest -e 'ARGV.each { |f| require File.expand_path(f) }' &lt;files&gt;</c>,
  /// and reads minitest's report (<see cref="MinitestReportParser"/>).
  /// </summary>
  /// <param name="projectDirectory">The package.</param>
  /// <exception cref="LanguageRunnerException">The package has no test file, the run did not complete, or it printed no minitest summary (<c>PLY2592</c>).</exception>
  public override TestReport RunTests(string projectDirectory) {
    ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
    var files = Files(projectDirectory);
    var tests = files.Keys.Where(name => name.StartsWith("test/test_", StringComparison.Ordinal) && name.EndsWith(".rb", StringComparison.Ordinal) && name.IndexOf('/', 5) < 0)
      .Order(StringComparer.Ordinal).ToList();
    if (tests.Count == 0)
      throw new LanguageRunnerException("the Ruby package has no test file", [Diagnostic.Create(RubyRunnerDiagnostics.Crashed, null, "-1", $"{projectDirectory} has no test/test_*.rb")]);

    var result = this.Run(new(files, [], new(Toolchain, ["-Ilib", "-Itest", "-e", "ARGV.each { |f| require File.expand_path(f) }", .. tests]), this._buildLimits, TrustLevel.Trusted));
    if (result.Outcome != RunOutcome.Completed)
      throw new LanguageRunnerException($"the Ruby tests ended with {result.Outcome}", result.Diagnostics);

    return MinitestReportParser.Parse(Text(result.Stdout))
      ?? throw new LanguageRunnerException("the Ruby tests printed no minitest summary", [Diagnostic.Create(RubyRunnerDiagnostics.Crashed, null,
        result.ExitCode.ToString(CultureInfo.InvariantCulture), (Text(result.Stderr) + "\n" + Text(result.Stdout)).Trim())]);
  }

  /// <summary>
  /// The diagnostics of the vectors of a report that failed: <c>PLY0051</c> or <c>PLY0052</c> of the
  /// comparer, each followed by <c>PLY2594</c> with the expected and actual values of the call.
  /// </summary>
  /// <param name="report">The report of <see cref="LanguageRunnerBase.RunVectors"/>.</param>
  /// <param name="vectors">The vectors it ran.</param>
  /// <returns>The diagnostics, empty when every vector passed.</returns>
  public static IReadOnlyList<Diagnostic> Explain(ComparisonReport report, VectorFile vectors) {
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
      var actual = outcome.ActualHex.StartsWith('!') ? $"!{TrapClass.Parse(outcome.ActualHex[1..])}" : Describe(signature, Convert.FromHexString(outcome.ActualHex));
      var expected = vector.ExpectedTrap is { } trap ? $"!{trap}" : Describe(signature, vector.Expected!);
      diagnostics.Add(Diagnostic.Create(RubyRunnerDiagnostics.Mismatch, null, index.ToString(CultureInfo.InvariantCulture), expected, actual));
    }

    return diagnostics;
  }

  /// <summary>The values of an image for a mismatch: the result alone as its value, else every value with its name.</summary>
  private static string Describe(CallSignature signature, byte[] image) {
    try {
      var values = CallImages.Decode(signature, CallImage.Output, image);
      return values.Count switch {
        0 => "nothing",
        1 when values[0].Name == CallImages.ResultName => values[0].Value.ToString()!,
        _ => string.Join(", ", values)
      };
    } catch (ImageException) {
      return Convert.ToHexStringLower(image);
    }
  }

  /// <inheritdoc />
  protected override RunResult RunDriver(string directory, string export, CallSignature signature, ReadOnlyMemory<byte> inputs, TrustLevel trust) {
    var files = Files(directory);
    string driver;
    try {
      driver = RubyDriverGenerator.Generate([.. Sources(files).Take(1)], export, signature);
    } catch (ArgumentException exception) {
      return new(RunOutcome.Refused, -1, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited,
        [Diagnostic.Create(RubyRunnerDiagnostics.Protocol, null, exception.Message.Replace($" (Parameter '{exception.ParamName}')", "", StringComparison.Ordinal))]);
    }

    files[RubyDriverGenerator.FileName] = Encoding.UTF8.GetBytes(driver);
    files[RubyDriverGenerator.InputFileName] = inputs;
    var result = this.Run(new(files, [], new(Toolchain, "--disable=gems,rubyopt", RubyDriverGenerator.FileName, RubyDriverGenerator.InputFileName), this._driverLimits, trust));
    if (result.Outcome != RunOutcome.Completed || result.ExitCode == 0)
      return result;

    var stderr = Text(result.Stderr).Trim();
    var diagnostic = result.ExitCode is RubyDriverGenerator.ProtocolExitCode or RubyDriverGenerator.MissingExportExitCode
      ? Diagnostic.Create(RubyRunnerDiagnostics.Protocol, null, stderr)
      : Diagnostic.Create(RubyRunnerDiagnostics.Crashed, null, result.ExitCode.ToString(CultureInfo.InvariantCulture), stderr) with { Cause = stderr };
    return result with { Diagnostics = [.. result.Diagnostics, diagnostic] };
  }

  /// <inheritdoc />
  protected override Diagnostic? ProtocolError(string reason) => Diagnostic.Create(RubyRunnerDiagnostics.Protocol, null, reason);

  /// <inheritdoc />
  protected override Diagnostic? InputError(string reason) => Diagnostic.Create(RubyRunnerDiagnostics.Protocol, null, reason);

  /// <summary>
  /// The Ruby files a driver loads, in the order it loads them: <c>lib/&lt;package&gt;.rb</c> of a
  /// generated package first, then the files at the top of the run in ordinal order, then the rest.
  /// The driver requires the first.
  /// </summary>
  private static IEnumerable<string> Sources(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files) {
    var sources = files.Keys.Where(IsSource).Where(name => name != RubyDriverGenerator.FileName && !name.StartsWith("test/", StringComparison.Ordinal)).ToList();
    return sources.OrderBy(name => name.StartsWith("lib/", StringComparison.Ordinal) && name.IndexOf('/', 4) < 0 ? 0 : name.Contains('/', StringComparison.Ordinal) ? 2 : 1)
      .ThenBy(name => name, StringComparer.Ordinal);
  }

  private static bool IsSource(string name) => name.EndsWith(".rb", StringComparison.Ordinal);

  private static RunResult Completed() => new(RunOutcome.Completed, 0, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, []);

  private static Dictionary<string, ReadOnlyMemory<byte>> Files(string directory) {
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
    if (Directory.Exists(directory))
      foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        files[Path.GetRelativePath(directory, file).Replace('\\', '/')] = File.ReadAllBytes(file);

    return files;
  }

  private RunResult Run(RunPlan plan) => this._runner.RunAsync(plan).GetAwaiter().GetResult();

  private static string Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);

}
