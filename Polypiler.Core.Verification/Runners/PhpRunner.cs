using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Runners;

/// <summary>The diagnostics of the PHP runner, as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class PhpRunnerDiagnostics {

  /// <summary><c>PLY2491</c>: <c>php -l</c> rejected a file. Arguments: the message, the file, the line.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Rejected = new("PLY2491", DiagnosticSeverity.Error, ExitCode.TargetBuildFailure, "PHP syntax check failed: {0} in {1}:{2}", "php.runner.compile");

  /// <summary><c>PLY2492</c>: the driver exited non-zero outside a per-call trap, or PHPUnit crashed. Arguments: the exit code, standard error.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Crashed = new("PLY2492", DiagnosticSeverity.Error, ExitCode.OracleFailure, "php exited with {0}: {1}", "php.runner.crash");

  /// <summary><c>PLY2494</c>: the detail of a mismatching call. Arguments: the call's index, the expected and the actual outcome.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Mismatch = new("PLY2494", DiagnosticSeverity.Error, ExitCode.SemanticMismatch, "call {0}: expected {1}, actual {2}", "php.runner.mismatch");

  /// <summary><c>PLY2495</c>: a protocol error. Arguments: the export, the reason.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Protocol = new("PLY2495", DiagnosticSeverity.Error, ExitCode.OracleFailure, "'{0}': {1}", "php.runner.protocol");

  /// <summary><c>PLY2496</c>: the php build's integers are not 8 bytes wide. Argument: their width in bytes.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Platform = new("PLY2496", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "the php build has {0}-byte integers; 8 are required", "php.runner.platform");

  /// <summary><c>PLY2497</c>: <c>composer install</c> failed, or the package has no <c>composer.lock</c>. Argument: what went wrong.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Composer = new("PLY2497", DiagnosticSeverity.Error, ExitCode.TargetBuildFailure, "composer: {0}", "php.runner.composer");

  /// <summary><c>PLY2498</c>: PHPUnit reported failures or errors. Arguments: the failed and the total tests.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor TestsFailed = new("PLY2498", DiagnosticSeverity.Error, ExitCode.SemanticMismatch, "phpunit: {0} of {1} tests failed", "php.runner.tests");

}

/// <summary>
/// The language runner of PHP, <c>php</c> on the toolchain <c>php</c> (#727): the real interpreter checks
/// and runs every program, each step a plan of the cross-language runner, and every <c>php</c> process
/// starts with the same fixed configuration (<see cref="Arguments"/>) and no ini file. PHP has no
/// separate compilation, so <see cref="Compile"/> is <c>php -l</c> of every file. A call runs the
/// generated driver (<see cref="PhpDriverGenerator"/>) as <c>php … polypiler_driver.php
/// polypiler_input.txt</c> in a process of its own per operation; <see cref="Reflect"/> derives a
/// signature from the function's declarations where none is stated. A generated package's PHPUnit
/// suite is installed by <c>composer install</c> from the Composer cache the layer's install step
/// filled, read-only and with the network disabled, and run as <c>php vendor/bin/phpunit</c>.
/// </summary>
public sealed partial class PhpRunner : LanguageRunnerBase, IHelperRunner {

  /// <summary>The key of the interpreter in <c>tooling/toolchains.lock</c>.</summary>
  public const string Toolchain = "php";

  /// <summary>The key of Composer, which installs a package's PHPUnit, in <c>tooling/toolchains.lock</c>.</summary>
  public const string ComposerToolchain = "composer";

  /// <summary>The key of PHPUnit, the test framework of a generated package, in <c>tooling/toolchains.lock</c>.</summary>
  public const string PhpUnit = "phpunit";

  /// <summary>The environment variable naming the Composer cache the layer's install step filled.</summary>
  public const string ArtifactsVariable = "POLYPILER_PHP_ARTIFACTS";

  private const string Report = "junit.xml";

  private readonly ICrossLanguageRunner _runner;
  private readonly string _workspace;
  private readonly RunLimits _buildLimits;
  private readonly RunLimits _driverLimits;
  private readonly IReadOnlyList<string> _arguments;
  private readonly string? _artifacts;

  /// <summary>Creates a runner.</summary>
  /// <param name="runner">Runs the plans.</param>
  /// <param name="workspace">The directory the checked programs are kept in, one directory per check.</param>
  /// <param name="buildLimits">The limits of a check and of a test run; the runner's defaults when <see langword="null"/>.</param>
  /// <param name="driverLimits">The limits of a driver run, a program run and a helper run; the runner's defaults when <see langword="null"/>.</param>
  /// <param name="extensions">The extensions the <c>php</c> entry of the lock lists, loaded by name.</param>
  /// <param name="artifacts">The Composer cache of the layer; <see cref="ArtifactsVariable"/> when <see langword="null"/>.</param>
  public PhpRunner(ICrossLanguageRunner runner, string workspace, RunLimits? buildLimits = null, RunLimits? driverLimits = null, IReadOnlyList<string>? extensions = null, string? artifacts = null) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspace);
    this._runner = runner;
    this._workspace = workspace;
    this._buildLimits = buildLimits ?? RunLimits.Default;
    this._driverLimits = driverLimits ?? RunLimits.Default;
    this._arguments = Arguments(extensions ?? []);
    this._artifacts = artifacts ?? Environment.GetEnvironmentVariable(ArtifactsVariable);
  }

  /// <summary>
  /// The integer width in bytes the driver's platform check sees instead of <c>PHP_INT_SIZE</c>, so that
  /// the check (<c>PLY2496</c>) can be shown on a 64-bit build; <see langword="null"/>, the default, checks the build itself.
  /// </summary>
  public int? IntegerSize { get; init; }

  /// <inheritdoc />
  public override string Language => "php";

  /// <inheritdoc />
  public override IReadOnlyList<string> Toolchains => [Toolchain, ComposerToolchain, PhpUnit];

  /// <summary>
  /// The arguments every <c>php</c> process starts with: no ini file, errors on standard error and all
  /// of them reported, floats printed exactly, assertions that throw, UTC, no opcache, no memory limit
  /// of its own (the sandbox's holds), and one <c>-d extension=&lt;name&gt;</c> per extension.
  /// </summary>
  /// <param name="extensions">The extensions to load.</param>
  public static IReadOnlyList<string> Arguments(IReadOnlyList<string> extensions) {
    ArgumentNullException.ThrowIfNull(extensions);
    return ["-n", "-d", "display_errors=stderr", "-d", "error_reporting=-1", "-d", "precision=17", "-d", "serialize_precision=-1",
      "-d", "zend.assertions=1", "-d", "assert.exception=1", "-d", "date.timezone=UTC", "-d", "opcache.enable_cli=0",
      .. extensions.SelectMany(extension => new[] { "-d", $"extension={extension}" }), "-d", "memory_limit=-1"];
  }

  /// <summary>
  /// Checks every <c>.php</c> file with <c>php -l</c>, a plan each, and keeps the files: when php
  /// rejects one, or says anything on standard error about it, the check fails with <c>PLY0030</c> and
  /// <c>PLY2491</c> naming the message, the file and the line, and no later file is checked.
  /// </summary>
  /// <param name="input">The files, the export and its signature.</param>
  public override CompileResult Compile(RunnerInput input) {
    ArgumentNullException.ThrowIfNull(input);
    var directory = Path.Combine(this._workspace, Guid.NewGuid().ToString("N"));
    var result = Completed();
    foreach (var file in input.Files.Keys.Where(IsSource).Order(StringComparer.Ordinal)) {
      result = this.Run(new(input.Files, [], this.Php([.. this._arguments, "-l", file]), this._buildLimits, input.Trust));
      if (result.Outcome != RunOutcome.Completed)
        return new(result.Outcome, directory, result.Diagnostics, result);

      var stderr = Text(result.Stderr).ReplaceLineEndings("\n").Trim();
      if (result.ExitCode != 0 || stderr.Length > 0) {
        var said = (stderr + "\n" + Text(result.Stdout)).Trim();
        var (message, line) = SyntaxError(said, file, result.ExitCode);
        var failed = Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, $"php -l {file}", result.ExitCode) with { Cause = said };
        var rejected = Diagnostic.Create(PhpRunnerDiagnostics.Rejected, null, message, file, line) with { Cause = said };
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

  /// <summary>
  /// The message and line of what <c>php -l</c> said about a file: the first <c>… error: &lt;message&gt;
  /// in &lt;file&gt; on line &lt;n&gt;</c>, else the first line it said and line 0.
  /// </summary>
  /// <param name="said">Standard error and standard output.</param>
  /// <param name="file">The file.</param>
  /// <param name="exitCode">The exit code, the message when php said nothing.</param>
  public static (string Message, string Line) SyntaxError(string said, string file, int exitCode) {
    ArgumentNullException.ThrowIfNull(said);
    if (LintMessage().Match(said) is { Success: true } match)
      return (match.Groups["message"].Value.Trim(), match.Groups["line"].Value);

    var first = said.Split('\n').Select(text => text.Trim()).FirstOrDefault(text => text.Length > 0);
    return (first ?? $"exit code {exitCode}", "0");
  }

  /// <summary>Runs the first <c>.php</c> file of a checked program: <c>php … &lt;file&gt; &lt;arguments&gt;</c>, the result unchanged.</summary>
  /// <param name="compiled">The check.</param>
  /// <param name="arguments">The arguments.</param>
  /// <exception cref="ArgumentException">The program has no PHP file.</exception>
  public override RunResult Execute(CompileResult compiled, IReadOnlyList<string> arguments) {
    ArgumentNullException.ThrowIfNull(compiled);
    ArgumentNullException.ThrowIfNull(arguments);
    var files = Files(compiled.Directory);
    var entry = Sources(files).FirstOrDefault() ?? throw new ArgumentException("the program has no .php file", nameof(compiled));
    return this.Run(new(files, [], this.Php([.. this._arguments, entry, .. arguments]), this._driverLimits, TrustLevel.Trusted));
  }

  /// <summary>Runs a helper script as trusted code on the pinned php: <c>php … &lt;script&gt; &lt;arguments&gt;</c>.</summary>
  /// <param name="helperPath">The script; it is copied into the run under its file name.</param>
  /// <param name="arguments">The arguments.</param>
  /// <param name="stdin">The standard input.</param>
  public RunResult RunHelper(string helperPath, IReadOnlyList<string> arguments, ReadOnlyMemory<byte> stdin) {
    ArgumentException.ThrowIfNullOrWhiteSpace(helperPath);
    ArgumentNullException.ThrowIfNull(arguments);
    var name = Path.GetFileName(helperPath);
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [name] = File.ReadAllBytes(helperPath) };
    return this.Run(new(files, [], new(Toolchain, [.. this._arguments, name, .. arguments], stdin), this._driverLimits, TrustLevel.Trusted));
  }

  /// <summary>
  /// Runs the PHPUnit suite of a generated package: <c>composer install --no-interaction --no-progress
  /// --no-scripts</c> from the package's <c>composer.lock</c> and the layer's Composer cache, which it
  /// reads only, with the network disabled; then <c>php … vendor/bin/phpunit --log-junit junit.xml</c>,
  /// whose report is the result. A failing test is part of the report, not an exception; <see cref="Explain(TestReport)"/>
  /// gives its diagnostic.
  /// </summary>
  /// <param name="projectDirectory">The package.</param>
  /// <exception cref="LanguageRunnerException">
  /// The package has no <c>composer.lock</c> or Composer failed (<c>PLY0030</c> and <c>PLY2497</c>), the
  /// run did not complete, or PHPUnit wrote no report (<c>PLY2492</c>).
  /// </exception>
  public override TestReport RunTests(string projectDirectory) {
    ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
    var files = Files(projectDirectory);
    foreach (var name in files.Keys.Where(name => name.StartsWith("vendor/", StringComparison.Ordinal) || name == Report).ToList())
      _ = files.Remove(name);
    var install = new ProcessSpec(ComposerToolchain, "install", "--no-interaction", "--no-progress", "--no-scripts") { Environment = this.ComposerEnvironment() };
    if (!files.ContainsKey("composer.lock"))
      throw ComposerFailed(install, -1, $"{projectDirectory} has no composer.lock");
    if (this._artifacts is null)
      throw ComposerFailed(install, -1, $"{ArtifactsVariable} names no Composer cache");

    files[".composer/config.json"] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { config = new Dictionary<string, object> { ["cache-dir"] = this._artifacts, ["cache-read-only"] = true } }));
    var result = this.Run(new(files, [install], this.Php([.. this._arguments, "vendor/bin/phpunit", "--log-junit", Report]), this._buildLimits, TrustLevel.Trusted) { Collect = [Report] });
    if (result.Outcome == RunOutcome.BuildFailed) {
      var said = (Text(result.Stderr) + "\n" + Text(result.Stdout)).Trim();
      var line = said.Split('\n').Select(text => text.Trim()).LastOrDefault(text => text.Length > 0) ?? $"exit code {result.ExitCode}";
      throw new LanguageRunnerException("composer install failed", [.. result.Diagnostics, Diagnostic.Create(PhpRunnerDiagnostics.Composer, null, line) with { Cause = said }]);
    }

    if (result.Outcome != RunOutcome.Completed)
      throw new LanguageRunnerException($"the PHPUnit run ended with {result.Outcome}", result.Diagnostics);

    if (!result.Collected.TryGetValue(Report, out var report)) {
      var said = (Text(result.Stderr) + "\n" + Text(result.Stdout)).Trim();
      throw new LanguageRunnerException("PHPUnit wrote no report", [Diagnostic.Create(PhpRunnerDiagnostics.Crashed, null, result.ExitCode.ToString(CultureInfo.InvariantCulture), said) with { Cause = said }]);
    }

    return JUnitReportParser.Parse([Text(report)]);
  }

  /// <summary>The diagnostic of a test report: <c>PLY2498</c> when a test failed, none when every one passed.</summary>
  /// <param name="report">The report of <see cref="RunTests"/>.</param>
  public static IReadOnlyList<Diagnostic> Explain(TestReport report) {
    ArgumentNullException.ThrowIfNull(report);
    return report.Failed == 0 ? [] : [Diagnostic.Create(PhpRunnerDiagnostics.TestsFailed, null, report.Failed, report.Total)];
  }

  /// <summary>
  /// The diagnostics of the vectors of a report that failed: <c>PLY0051</c> or <c>PLY0052</c> of the
  /// comparer, each followed by <c>PLY2494</c> with the expected and actual values of the call.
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
      diagnostics.Add(Diagnostic.Create(PhpRunnerDiagnostics.Mismatch, null, index.ToString(CultureInfo.InvariantCulture), expected, actual));
    }

    return diagnostics;
  }

  /// <summary>
  /// The signature of a function of a checked program, derived from its declarations by the table of
  /// <see cref="PhpTypes"/>, for a caller that states none.
  /// </summary>
  /// <param name="directory">The checked program.</param>
  /// <param name="export">The function, as <see cref="PhpDriverGenerator.Split"/> reads it.</param>
  /// <exception cref="LanguageRunnerException">
  /// A declaration has no image type (<c>PLY0064</c>), the export is not defined (<c>PLY2495</c>), or the
  /// driver failed.
  /// </exception>
  public CallSignature Reflect(string directory, string export) {
    ArgumentException.ThrowIfNullOrWhiteSpace(directory);
    var result = this.Run(directory, export, null, ReadOnlyMemory<byte>.Empty, TrustLevel.Trusted);
    if (result.Outcome != RunOutcome.Completed || result.ExitCode != 0)
      throw new LanguageRunnerException($"reflecting '{export}' ended with {result.Outcome}", result.Diagnostics);

    try {
      using var document = JsonDocument.Parse(Text(result.Stdout));
      var parameters = document.RootElement.GetProperty("p").EnumerateArray()
        .Select(parameter => new PhpParameter(parameter.GetProperty("n").GetString()!, parameter.GetProperty("t").GetString(), parameter.GetProperty("r").GetBoolean())).ToList();
      return PhpTypes.SignatureOf(parameters, document.RootElement.GetProperty("r").GetString());
    } catch (ImageException exception) {
      throw new LanguageRunnerException($"'{export}' has no derivable signature", [Diagnostic.Create(ImageDiagnostics.Invalid, null, exception.Message)]);
    } catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException) {
      throw new LanguageRunnerException($"reflecting '{export}' printed no declarations", [Diagnostic.Create(PhpRunnerDiagnostics.Protocol, null, export, $"the declarations are no JSON: {exception.Message}")]);
    }
  }

  /// <summary>
  /// The values of an image for a mismatch: the result alone as its value, else every value with its
  /// name. Both images decode: the vector file checks the expected one and the runner the actual one.
  /// </summary>
  private static string Describe(CallSignature signature, byte[] image) {
    var values = CallImages.Decode(signature, CallImage.Output, image);
    return values.Count == 1 && values[0].Name == CallImages.ResultName ? values[0].Value.ToString()! : string.Join(", ", values);
  }

  /// <inheritdoc />
  protected override RunResult RunDriver(string directory, string export, CallSignature signature, ReadOnlyMemory<byte> inputs, TrustLevel trust)
    => this.Run(directory, export, signature, inputs, trust);

  /// <summary>Runs the driver of an export: the calls of a signature, or the declarations without one.</summary>
  private RunResult Run(string directory, string export, CallSignature? signature, ReadOnlyMemory<byte> inputs, TrustLevel trust) {
    var files = Files(directory);
    string driver;
    try {
      driver = PhpDriverGenerator.Generate([.. Sources(files)], export, signature, this.IntegerSize);
    } catch (ArgumentException exception) {
      return new(RunOutcome.Refused, -1, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited,
        [Diagnostic.Create(PhpRunnerDiagnostics.Protocol, null, export, exception.Message.Replace($" (Parameter '{exception.ParamName}')", "", StringComparison.Ordinal))]);
    }

    files[PhpDriverGenerator.FileName] = Encoding.UTF8.GetBytes(driver);
    files[PhpDriverGenerator.InputFileName] = inputs;
    var result = this.Run(new(files, [], this.Php([.. this._arguments, PhpDriverGenerator.FileName, PhpDriverGenerator.InputFileName]), this._driverLimits, trust));
    if (result.Outcome != RunOutcome.Completed || result.ExitCode == 0)
      return result;

    var stderr = Text(result.Stderr).Trim();
    var diagnostic = result.ExitCode switch {
      PhpDriverGenerator.PlatformExitCode => Diagnostic.Create(PhpRunnerDiagnostics.Platform, null, stderr),
      PhpDriverGenerator.ProtocolExitCode or PhpDriverGenerator.MissingExportExitCode
        => Diagnostic.Create(PhpRunnerDiagnostics.Protocol, null, export, stderr.StartsWith(export + ": ", StringComparison.Ordinal) ? stderr[(export.Length + 2)..] : stderr),
      _ => Diagnostic.Create(PhpRunnerDiagnostics.Crashed, null, result.ExitCode.ToString(CultureInfo.InvariantCulture), stderr) with { Cause = stderr }
    };
    return result with { Diagnostics = [.. result.Diagnostics, diagnostic] };
  }

  /// <inheritdoc />
  protected override Diagnostic? ProtocolError(string reason) => Diagnostic.Create(PhpRunnerDiagnostics.Protocol, null, "driver", reason);

  /// <inheritdoc />
  protected override Diagnostic? InputError(string reason) => Diagnostic.Create(PhpRunnerDiagnostics.Protocol, null, "input", reason);

  /// <summary>The variables of a Composer step: its home in the run, no prompts, no network.</summary>
  private Dictionary<string, string> ComposerEnvironment() => new(StringComparer.Ordinal) {
    ["COMPOSER_HOME"] = ".composer",
    ["COMPOSER_NO_INTERACTION"] = "1",
    ["COMPOSER_DISABLE_NETWORK"] = "1"
  };

  private static LanguageRunnerException ComposerFailed(ProcessSpec install, int exitCode, string message)
    => new($"composer: {message}", [Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, install.ToString(), exitCode), Diagnostic.Create(PhpRunnerDiagnostics.Composer, null, message)]);

  /// <summary>
  /// The PHP files a driver loads, in the order it loads them: every <c>.php</c> file outside
  /// <c>vendor/</c> and <c>tests/</c>, those at the top of the run first, each group in ordinal order.
  /// </summary>
  private static IEnumerable<string> Sources(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files)
    => files.Keys.Where(IsSource)
      .Where(name => name != PhpDriverGenerator.FileName && !name.StartsWith("vendor/", StringComparison.Ordinal) && !name.StartsWith("tests/", StringComparison.Ordinal))
      .OrderBy(name => name.Contains('/', StringComparison.Ordinal) ? 1 : 0).ThenBy(name => name, StringComparer.Ordinal);

  private static bool IsSource(string name) => name.EndsWith(".php", StringComparison.Ordinal);

  private ProcessSpec Php(IReadOnlyList<string> arguments) => new(Toolchain, arguments);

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

  [GeneratedRegex(@"(?:Parse|Fatal) error:\s*(?<message>.*?) in (?<file>.+?) on line (?<line>\d+)", RegexOptions.CultureInvariant)]
  private static partial Regex LintMessage();

}
