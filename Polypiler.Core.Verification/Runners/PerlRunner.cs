using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Runners;

/// <summary>The diagnostics of the Perl runner, as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class PerlRunnerDiagnostics {

  /// <summary><c>PLY1791</c>: <c>perl -c</c> rejected a module; one per message with its file and line. Argument: the message.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Rejected = new("PLY1791", DiagnosticSeverity.Error, ExitCode.TargetBuildFailure, "the Perl toolchain rejected the input: {0}", "perl.runner.compile");

  /// <summary><c>PLY1792</c>: the driver or the test run exited non-zero outside a per-call trap. Arguments: the exit code, standard error.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Crashed = new("PLY1792", DiagnosticSeverity.Error, ExitCode.OracleFailure, "the Perl driver exited with code {0}: {1}", "perl.runner.crash");

  /// <summary><c>PLY1794</c>: the detail of a mismatching call. Arguments: the call's index, the expected and the actual outcome.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Mismatch = new("PLY1794", DiagnosticSeverity.Error, ExitCode.SemanticMismatch, "call {0}: expected {1}, actual {2}", "perl.runner.mismatch");

  /// <summary><c>PLY1795</c>: a protocol error, an image that does not fit the signature, a signature the driver cannot carry, or an export the unit does not define. Argument: the reason.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Protocol = new("PLY1795", DiagnosticSeverity.Error, ExitCode.OracleFailure, "{0}", "perl.runner.protocol");

}

/// <summary>
/// The language runner of Perl, <c>perl</c> on the toolchain <c>perl</c> (#440): the real interpreter
/// checks and runs every program, each step a plan of the cross-language runner. Perl has no separate
/// compilation, so <see cref="Compile"/> is <c>perl -c -I.</c> of every module; a call runs the
/// generated driver (<see cref="PerlDriverGenerator"/>) in a process of its own per operation, in the
/// context the profile names (<see cref="PerlSignatures.Context"/>). The signature always comes from
/// the caller: a Perl sub declares neither types nor context.
/// </summary>
public sealed partial class PerlRunner : LanguageRunnerBase, IHelperRunner {

  /// <summary>The key of the toolchain in <c>tooling/toolchains.lock</c>.</summary>
  public const string Toolchain = "perl";

  /// <summary>The file a build keeps its profile in, which names the context of its calls.</summary>
  public const string ProfileFile = "polypiler.profile";

  private readonly ICrossLanguageRunner _runner;
  private readonly string _workspace;
  private readonly RunLimits _buildLimits;
  private readonly RunLimits _driverLimits;

  /// <summary>Creates a runner.</summary>
  /// <param name="runner">Runs the plans.</param>
  /// <param name="workspace">The directory the checked programs are kept in, one directory per check.</param>
  /// <param name="buildLimits">The limits of a check and of a test run; the runner's defaults when <see langword="null"/>.</param>
  /// <param name="driverLimits">The limits of a driver run, a program run and a helper run; the runner's defaults when <see langword="null"/>.</param>
  public PerlRunner(ICrossLanguageRunner runner, string workspace, RunLimits? buildLimits = null, RunLimits? driverLimits = null) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspace);
    this._runner = runner;
    this._workspace = workspace;
    this._buildLimits = buildLimits ?? RunLimits.Default;
    this._driverLimits = driverLimits ?? RunLimits.Default;
  }

  /// <inheritdoc />
  public override string Language => "perl";

  /// <inheritdoc />
  public override IReadOnlyList<string> Toolchains => [Toolchain];

  /// <summary>
  /// Checks every <c>.pm</c> and <c>.pl</c> file with <c>perl -c -I.</c>, one build step each, and keeps
  /// the files with the profile: <c>PLY0030</c> with one <c>PLY1791</c> per message when perl rejects one.
  /// </summary>
  /// <param name="input">The modules, the export, its signature and the profile, which names the context.</param>
  /// <exception cref="ArgumentException">The profile names a context that does not exist.</exception>
  public override CompileResult Compile(RunnerInput input) {
    ArgumentNullException.ThrowIfNull(input);
    _ = PerlSignatures.Context(input.Profile);
    var directory = Path.Combine(this._workspace, Guid.NewGuid().ToString("N"));
    var checks = input.Files.Keys.Where(IsModule).Order(StringComparer.Ordinal).Select(file => new ProcessSpec(Toolchain, "-c", "-I.", file)).ToList();
    var result = this.Run(new(input.Files, checks, new(Toolchain, "-e", "1"), this._buildLimits, input.Trust));
    if (result.Outcome == RunOutcome.BuildFailed) {
      var output = string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.Cause).OfType<string>());
      return new(result.Outcome, directory, [.. result.Diagnostics, .. Rejections(output)], result);
    }

    if (result.Outcome != RunOutcome.Completed)
      return new(result.Outcome, directory, result.Diagnostics, result);

    foreach (var (name, bytes) in input.Files) {
      var destination = Path.Combine(directory, name);
      _ = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
      File.WriteAllBytes(destination, bytes.Span);
    }

    File.WriteAllText(Path.Combine(directory, ProfileFile), input.Profile);
    return new(result.Outcome, directory, [], result);
  }

  /// <summary>
  /// The messages of a rejecting <c>perl -c</c>, one <c>PLY1791</c> each with its file and line:
  /// every line that ends in <c>at &lt;file&gt; line &lt;n&gt;</c>, perl's summary
  /// <c>had compilation errors</c> left out; the whole output when no line names a place.
  /// </summary>
  /// <param name="output">What perl printed.</param>
  public static IReadOnlyList<Diagnostic> Rejections(string output) {
    ArgumentNullException.ThrowIfNull(output);
    var messages = output.ReplaceLineEndings("\n").Split('\n').Select(line => (Line: line.Trim(), Match: PlaceLine().Match(line.Trim())))
      .Where(entry => entry.Match.Success && !entry.Line.EndsWith("had compilation errors.", StringComparison.Ordinal))
      .Select(entry => {
        var line = int.Parse(entry.Match.Groups["line"].Value, CultureInfo.InvariantCulture);
        return Diagnostic.Create(PerlRunnerDiagnostics.Rejected, new(entry.Match.Groups["file"].Value, line, 1, line, 1), entry.Line);
      }).ToList();
    return messages.Count > 0 ? messages : [Diagnostic.Create(PerlRunnerDiagnostics.Rejected, null, output.Trim())];
  }

  /// <summary>Runs the one script of a checked program: <c>perl -I. &lt;script&gt; &lt;arguments&gt;</c>, the result unchanged.</summary>
  /// <param name="compiled">The check.</param>
  /// <param name="arguments">The arguments.</param>
  /// <exception cref="ArgumentException">The program has no script, or more than one.</exception>
  public override RunResult Execute(CompileResult compiled, IReadOnlyList<string> arguments) {
    ArgumentNullException.ThrowIfNull(compiled);
    ArgumentNullException.ThrowIfNull(arguments);
    var files = Files(compiled.Directory);
    var scripts = files.Keys.Where(name => name.EndsWith(".pl", StringComparison.Ordinal)).ToList();
    if (scripts.Count != 1)
      throw new ArgumentException($"the program has {scripts.Count} script(s); Execute runs exactly one .pl file", nameof(compiled));

    return this.Run(new(files, [], new(Toolchain, ["-I.", scripts[0], .. arguments]), this._driverLimits, TrustLevel.Trusted));
  }

  /// <summary>
  /// Runs a helper as trusted code on the pinned perl with the standard input given: a script as
  /// <c>perl &lt;script&gt; &lt;arguments&gt;</c>, a module <c>Name.pm</c> as
  /// <c>perl -I. -MName -e 1 &lt;arguments&gt;</c>.
  /// </summary>
  /// <param name="helperPath">The script or module; it is copied into the run under its file name.</param>
  /// <param name="arguments">The arguments.</param>
  /// <param name="stdin">The standard input.</param>
  public RunResult RunHelper(string helperPath, IReadOnlyList<string> arguments, ReadOnlyMemory<byte> stdin) {
    ArgumentException.ThrowIfNullOrWhiteSpace(helperPath);
    ArgumentNullException.ThrowIfNull(arguments);
    var name = Path.GetFileName(helperPath);
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [name] = File.ReadAllBytes(helperPath) };
    IReadOnlyList<string> command = name.EndsWith(".pm", StringComparison.Ordinal) ? ["-I.", "-M" + name[..^3], "-e", "1", .. arguments] : [name, .. arguments];
    return this.Run(new(files, [], new(Toolchain, command, stdin), this._driverLimits, TrustLevel.Trusted));
  }

  /// <summary>
  /// Runs every <c>t/*.t</c> of a distribution with <c>perl -Ilib -I. &lt;test&gt;</c>, a plan each, and
  /// reads their TAP (<see cref="ReadTap"/>) into one report.
  /// </summary>
  /// <param name="projectDirectory">The distribution.</param>
  /// <exception cref="LanguageRunnerException">The distribution has no test file, or a test run did not complete.</exception>
  public override TestReport RunTests(string projectDirectory) {
    ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
    var files = Files(projectDirectory);
    var tests = files.Keys.Where(name => name.StartsWith("t/", StringComparison.Ordinal) && name.EndsWith(".t", StringComparison.Ordinal) && name.IndexOf('/', 2) < 0).Order(StringComparer.Ordinal).ToList();
    if (tests.Count == 0)
      throw new LanguageRunnerException("the Perl distribution has no test file", [Diagnostic.Create(PerlRunnerDiagnostics.Crashed, null, "-1", $"{projectDirectory} has no t/*.t")]);

    var reports = new List<TestReport>();
    foreach (var test in tests) {
      var result = this.Run(new(files, [], new(Toolchain, "-Ilib", "-I.", test), this._buildLimits, TrustLevel.Trusted));
      if (result.Outcome != RunOutcome.Completed)
        throw new LanguageRunnerException($"the Perl test {test} ended with {result.Outcome}", result.Diagnostics);

      reports.Add(ReadTap(test, Text(result.Stdout), Text(result.Stderr), result.ExitCode));
    }

    return new(reports.Sum(report => report.Total), reports.Sum(report => report.Passed), reports.Sum(report => report.Failed), reports.Sum(report => report.Skipped), [.. reports.SelectMany(report => report.Failures)]);
  }

  /// <summary>
  /// The report of one test file's TAP: its plan <c>1..N</c>, every <c>ok</c> and <c>not ok</c> line
  /// (a <c># SKIP</c> one skipped, a failing <c># TODO</c> one skipped as well), and the failures of
  /// the file itself, each counted as a failed test: no plan, a plan the run did not meet,
  /// <c>Bail out!</c>, or a non-zero exit code with no failing test to explain it. A failure's
  /// message is the diagnostic block <c>Test::More</c> printed for it on standard error.
  /// </summary>
  /// <param name="file">The test file, which names the failures of the file itself.</param>
  /// <param name="stdout">The TAP.</param>
  /// <param name="stderr">What the test wrote to standard error.</param>
  /// <param name="exitCode">The exit code of the test.</param>
  public static TestReport ReadTap(string file, string stdout, string stderr, int exitCode) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(stdout);
    ArgumentNullException.ThrowIfNull(stderr);
    int? planned = null;
    var run = 0;
    var structural = 0;
    var passed = 0;
    var skipped = 0;
    var failures = new List<TestFailure>();
    foreach (var line in stdout.ReplaceLineEndings("\n").Split('\n')) {
      var plan = PlanLine().Match(line);
      var test = TestLine().Match(line);
      if (plan.Success) {
        planned = int.Parse(plan.Groups["count"].Value, CultureInfo.InvariantCulture);
      } else if (line.StartsWith("Bail out!", StringComparison.Ordinal)) {
        failures.Add(new(file, line));
        ++structural;
      } else if (test.Success) {
        ++run;
        var name = test.Groups["name"].Value.Trim() is { Length: > 0 } described ? described : $"{file} test {test.Groups["number"].Value}";
        var directive = test.Groups["directive"].Value.ToUpperInvariant();
        if (directive == "SKIP" || directive == "TODO" && test.Groups["not"].Success)
          ++skipped;
        else if (test.Groups["not"].Success)
          failures.Add(new(name, Diagnostics(stderr, name)));
        else
          ++passed;
      }
    }

    var problem = planned is null ? "no plan"
      : planned != run ? $"planned {planned} test(s), ran {run}"
      : exitCode != 0 && failures.Count == 0 ? $"exited with code {exitCode}: {stderr.Trim()}"
      : null;
    if (problem is not null) {
      failures.Add(new(file, problem));
      ++structural;
    }

    return new(run + structural, passed, failures.Count, skipped, failures);
  }

  /// <summary>The diagnostic block <c>Test::More</c> printed on standard error for a failing test: from <c>#   Failed test 'name'</c> up to the next block.</summary>
  private static string Diagnostics(string stderr, string name) {
    var lines = stderr.ReplaceLineEndings("\n").Split('\n');
    var start = Array.FindIndex(lines, line => line.StartsWith("#   Failed test '" + name + "'", StringComparison.Ordinal));
    if (start < 0)
      return "";

    var block = lines.Skip(start + 1).TakeWhile(line => line.StartsWith('#') && !line.StartsWith("#   Failed test", StringComparison.Ordinal)).Select(line => line.TrimStart('#').Trim());
    return string.Join("\n", block.Where(line => line.Length > 0));
  }

  /// <summary>
  /// The diagnostics of the vectors of a report that failed: <c>PLY0051</c> or <c>PLY0052</c> of the
  /// comparer, each followed by <c>PLY1794</c> with the expected and actual values of the call.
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
      diagnostics.Add(Diagnostic.Create(PerlRunnerDiagnostics.Mismatch, null, index.ToString(CultureInfo.InvariantCulture), expected, actual));
    }

    return diagnostics;
  }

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
    var profile = files.Remove(ProfileFile, out var kept) ? Text(kept) : "perl";
    string driver;
    try {
      var module = PerlSignatures.ModuleOf(export);
      IReadOnlyList<string> modules = module is not null && files.ContainsKey(module) ? [module] : [.. files.Keys.Where(IsModule).Order(StringComparer.Ordinal)];
      driver = PerlDriverGenerator.Generate(modules, export, signature, PerlSignatures.Context(profile));
    } catch (ArgumentException exception) {
      return new(RunOutcome.Refused, -1, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited,
        [Diagnostic.Create(PerlRunnerDiagnostics.Protocol, null, exception.Message.Replace($" (Parameter '{exception.ParamName}')", "", StringComparison.Ordinal))]);
    }

    files[PerlDriverGenerator.FileName] = Encoding.UTF8.GetBytes(driver);
    var result = this.Run(new(files, [], new(Toolchain, ["-I.", PerlDriverGenerator.FileName], inputs), this._driverLimits, trust));
    if (result.Outcome != RunOutcome.Completed || result.ExitCode == 0)
      return result;

    var stderr = Text(result.Stderr).Trim();
    var diagnostic = result.ExitCode is PerlDriverGenerator.ProtocolExitCode or PerlDriverGenerator.MissingExportExitCode
      ? Diagnostic.Create(PerlRunnerDiagnostics.Protocol, null, stderr)
      : Diagnostic.Create(PerlRunnerDiagnostics.Crashed, null, result.ExitCode.ToString(CultureInfo.InvariantCulture), stderr) with { Cause = stderr };
    return result with { Diagnostics = result.Diagnostics.Append(diagnostic).ToList() };
  }

  /// <inheritdoc />
  protected override Diagnostic? ProtocolError(string reason) => Diagnostic.Create(PerlRunnerDiagnostics.Protocol, null, reason);

  /// <inheritdoc />
  protected override Diagnostic? InputError(string reason) => Diagnostic.Create(PerlRunnerDiagnostics.Protocol, null, reason);

  private static bool IsModule(string name) => name.EndsWith(".pm", StringComparison.Ordinal) || name.EndsWith(".pl", StringComparison.Ordinal);

  private static Dictionary<string, ReadOnlyMemory<byte>> Files(string directory) {
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
    if (Directory.Exists(directory))
      foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        files[Path.GetRelativePath(directory, file).Replace('\\', '/')] = File.ReadAllBytes(file);

    return files;
  }

  private RunResult Run(RunPlan plan) => this._runner.RunAsync(plan).GetAwaiter().GetResult();

  private static string Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);

  [GeneratedRegex(@" at (?<file>\S+) line (?<line>\d+)\b", RegexOptions.CultureInvariant)]
  private static partial Regex PlaceLine();

  [GeneratedRegex(@"^1\.\.(?<count>\d+)(?:\s*#.*)?$", RegexOptions.CultureInvariant)]
  private static partial Regex PlanLine();

  [GeneratedRegex(@"^(?<not>not )?ok (?<number>\d+)(?:\s*-?\s*(?<name>[^#]*?))?\s*(?:#\s*(?<directive>SKIP|TODO)\b.*)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
  private static partial Regex TestLine();

}
