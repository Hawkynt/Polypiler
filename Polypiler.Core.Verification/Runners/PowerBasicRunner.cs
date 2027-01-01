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

/// <summary>The diagnostics of the PowerBASIC runner, as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class PowerBasicRunnerDiagnostics {

  /// <summary><c>PLY1291</c>: <c>pbc</c> rejected the input; one per <c>error:</c> line, with the file it names. Argument: the message.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Rejected = new("PLY1291", DiagnosticSeverity.Error, ExitCode.TargetBuildFailure, "PB-Compiler rejected the input: {0}", "powerbasic.runner.compile");

  /// <summary><c>PLY1292</c>: the program ended outside a per-call error handler. Argument: how it ended.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Crashed = new("PLY1292", DiagnosticSeverity.Error, ExitCode.OracleFailure, "the PowerBASIC program ended outside its error handler: {0}", "powerbasic.runner.crash");

  /// <summary><c>PLY1294</c>: the detail of a mismatching call. Arguments: the call's index, the expected and the actual outcome.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Mismatch = new("PLY1294", DiagnosticSeverity.Error, ExitCode.SemanticMismatch, "call {0}: expected {1}, actual {2}", "powerbasic.runner.mismatch");

  /// <summary><c>PLY1295</c>: a protocol error: malformed driver output, a <c>DECLARE</c> line that is not canonical, or a signature that does not agree with it. Argument: the reason.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Protocol = new("PLY1295", DiagnosticSeverity.Error, ExitCode.OracleFailure, "{0}", "powerbasic.runner.protocol");

}

/// <summary>
/// The language runner of PowerBASIC, <c>powerbasic</c> (#248): PB-Compiler's <c>pbc</c> builds a DOS
/// executable and DOSBox-X runs it without a window, the run directory mounted as <c>C:</c>, each step a
/// plan of the cross-language runner. Files go into a run under DOS 8.3 upper-case names
/// (<see cref="Aliases"/>), and messages name them by their own names again. The profile
/// <c>powerbasic/pb35</c> or <c>powerbasic/pb36</c> selects <c>pbc --dialect</c>. A call runs the
/// generated driver (<see cref="PowerBasicDriverGenerator"/>), after the caller's signature was checked
/// against the export's <c>DECLARE</c> line (<see cref="PowerBasicSignature"/>). What the program wrote to
/// standard output inside DOS is the run's output, with CR LF turned into LF.
/// </summary>
public sealed partial class PowerBasicRunner : LanguageRunnerBase {

  /// <summary>The key of PB-Compiler in <c>tooling/toolchains.lock</c>.</summary>
  public const string Compiler = "pb-compiler";

  /// <summary>The key of DOSBox-X in <c>tooling/toolchains.lock</c>.</summary>
  public const string Emulator = "dosbox-x";

  /// <summary>The file a build keeps its profile in, which names the dialect of the driver it builds.</summary>
  public const string ProfileFile = "polypiler.profile";

  /// <summary>The test program <see cref="RunTests"/> builds and runs.</summary>
  public const string TestProgram = "TESTS.BAS";

  /// <summary>The log PB-Compiler's <c>tests/TESTLIB.BI</c> appends its lines to.</summary>
  public const string TestLog = "UNITTEST.LOG";

  /// <summary>The file the program's standard output is redirected to inside DOS.</summary>
  public const string Output = "OUT.TXT";

  /// <summary>The file the batch file writes the program's DOS exit code to: <c>0</c>, or <c>1</c> for any non-zero one.</summary>
  public const string ExitFile = "EXIT.TXT";

  /// <summary>The batch file that runs the program.</summary>
  public const string Batch = "RUN.BAT";

  /// <summary>The emulator's configuration in the run directory.</summary>
  public const string Configuration = "dosbox.conf";

  /// <summary>
  /// The emulator's configuration: no start-up delay, the fastest emulated CPU, and an autoexec that
  /// mounts the run directory as <c>C:</c>, calls <see cref="Batch"/> and leaves the emulator.
  /// </summary>
  public static string ConfigurationText { get; } = Dos(
    "[sdl]", "autolock=false",
    "[dosbox]", "quit warning=false", "fastbioslogo=true", "startbanner=false",
    "[cpu]", "cycles=max",
    "[autoexec]", "mount c .", "c:", $"CALL {Batch}", "exit");

  /// <summary>The variables that keep the emulator off any display and sound device.</summary>
  public static IReadOnlyDictionary<string, string> Headless { get; } = new Dictionary<string, string>(StringComparer.Ordinal) {
    ["SDL_VIDEODRIVER"] = "dummy",
    ["SDL_AUDIODRIVER"] = "dummy"
  };

  private readonly ICrossLanguageRunner _runner;
  private readonly string _workspace;
  private readonly RunLimits _buildLimits;
  private readonly RunLimits _driverLimits;

  /// <summary>Creates a runner.</summary>
  /// <param name="runner">Runs the plans.</param>
  /// <param name="workspace">The directory the built programs are kept in, one directory per build.</param>
  /// <param name="buildLimits">The limits of a build and of a test run; the runner's defaults when <see langword="null"/>.</param>
  /// <param name="driverLimits">The limits of a driver run and a program run; the runner's defaults when <see langword="null"/>.</param>
  public PowerBasicRunner(ICrossLanguageRunner runner, string workspace, RunLimits? buildLimits = null, RunLimits? driverLimits = null) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspace);
    this._runner = runner;
    this._workspace = workspace;
    this._buildLimits = buildLimits ?? RunLimits.Default;
    this._driverLimits = driverLimits ?? RunLimits.Default;
  }

  /// <summary>
  /// Whether <c>pbc</c> builds with <c>--optimize</c>, its optimizer on in any dialect. PB-Compiler puts the
  /// program, its run time and its data into one 64 KiB near segment (PB-Compiler#891), and the optimizer's
  /// smaller code is what lets a large translation fit.
  /// </summary>
  public bool Optimize { get; init; }

  /// <inheritdoc />
  public override string Language => "powerbasic";

  /// <inheritdoc />
  public override IReadOnlyList<string> Toolchains => [Compiler, Emulator];

  /// <summary>The <c>pbc --dialect</c> of a profile: <c>pb35</c> for <c>powerbasic</c> and <c>powerbasic/pb35</c>, <c>pb36</c> for <c>powerbasic/pb36</c>.</summary>
  /// <param name="profile">The profile.</param>
  /// <exception cref="ArgumentException">The profile is no PowerBASIC profile.</exception>
  public static string Dialect(string profile) {
    ArgumentNullException.ThrowIfNull(profile);
    return profile switch {
      "powerbasic" or "powerbasic/pb35" => "pb35",
      "powerbasic/pb36" => "pb36",
      _ => throw new ArgumentException($"the profile '{profile}' is none of powerbasic/pb35 and powerbasic/pb36", nameof(profile))
    };
  }

  /// <summary>
  /// The DOS names of files, deterministic: in each folder, a segment that upper case is a DOS 8.3 name of
  /// the characters <c>A-Z 0-9 _ -</c> no other segment of the folder shares keeps that name; every other
  /// segment, in ordinal order, becomes the first six such characters of its base, <c>~</c>, the lowest
  /// number that makes it unique in the folder, and the first three of its extension.
  /// </summary>
  /// <param name="names">The names, relative, <c>/</c> between segments.</param>
  /// <returns>The DOS name of each name.</returns>
  public static IReadOnlyDictionary<string, string> Aliases(IEnumerable<string> names) {
    ArgumentNullException.ThrowIfNull(names);
    var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
    Alias([.. names.Distinct(StringComparer.Ordinal).Select(name => (name, name))], "", aliases);
    return aliases;
  }

  /// <summary>Names the segments of one folder and descends into its folders.</summary>
  private static void Alias(IReadOnlyList<(string Name, string Tail)> entries, string prefix, Dictionary<string, string> aliases) {
    var segments = entries.Select(entry => entry.Tail.Split('/')[0]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    var reserved = segments.Select(ShortName).OfType<string>().GroupBy(name => name, StringComparer.Ordinal).Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
    var taken = new HashSet<string>(reserved, StringComparer.Ordinal);
    var dos = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var segment in segments) {
      if (ShortName(segment) is { } kept && reserved.Contains(kept)) {
        dos[segment] = kept;
        continue;
      }

      var dot = segment.LastIndexOf('.');
      var stem = Dos(dot > 0 ? segment[..dot] : segment);
      var extension = dot > 0 ? Dos(segment[(dot + 1)..]) : "";
      stem = stem[..Math.Min(stem.Length, 6)];
      extension = extension.Length > 0 ? "." + extension[..Math.Min(extension.Length, 3)] : "";
      var number = 1;
      while (!taken.Add($"{stem}~{number.ToString(CultureInfo.InvariantCulture)}{extension}"))
        ++number;
      dos[segment] = $"{stem}~{number.ToString(CultureInfo.InvariantCulture)}{extension}";
    }

    foreach (var group in entries.GroupBy(entry => entry.Tail.Split('/')[0], StringComparer.Ordinal)) {
      foreach (var (name, _) in group.Where(entry => !entry.Tail.Contains('/')))
        aliases[name] = prefix + dos[group.Key];
      var inner = group.Where(entry => entry.Tail.Contains('/')).Select(entry => (entry.Name, entry.Tail[(entry.Tail.IndexOf('/') + 1)..])).ToList();
      if (inner.Count > 0)
        Alias(inner, prefix + dos[group.Key] + "/", aliases);
    }
  }

  /// <summary>The name upper case when it already is a DOS 8.3 name, otherwise <see langword="null"/>.</summary>
  private static string? ShortName(string name) {
    var upper = name.ToUpperInvariant();
    var dot = upper.IndexOf('.', StringComparison.Ordinal);
    var stem = dot < 0 ? upper : upper[..dot];
    var extension = dot < 0 ? "" : upper[(dot + 1)..];
    return stem.Length is > 0 and <= 8 && extension.Length <= 3 && (dot < 0 || extension.Length > 0) && Dos(stem) == stem && Dos(extension) == extension ? upper : null;
  }

  /// <summary>A text in the characters of a DOS name: upper case, every character but <c>A-Z 0-9 _ -</c> left out, <c>_</c> when nothing is left of a text that was not empty.</summary>
  private static string Dos(string text) {
    var dos = new string([.. text.ToUpperInvariant().Where(character => character is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-')]);
    return dos.Length > 0 || text.Length == 0 ? dos : "_";
  }

  /// <summary>
  /// Builds every <c>.BAS</c> file with <c>pbc --dialect &lt;d&gt; &lt;FILE&gt;.BAS -O &lt;FILE&gt;.EXE</c>, one
  /// step each, and keeps the files with the executables and the profile: <c>PLY0030</c> with one
  /// <c>PLY1291</c> per <c>error:</c> line when <c>pbc</c> rejects one.
  /// </summary>
  /// <param name="input">The sources, the export, its signature and the profile, which names the dialect.</param>
  /// <exception cref="ArgumentException">The profile is no PowerBASIC profile.</exception>
  public override CompileResult Compile(RunnerInput input) {
    ArgumentNullException.ThrowIfNull(input);
    var dialect = Dialect(input.Profile);
    var directory = Path.Combine(this._workspace, Guid.NewGuid().ToString("N"));
    var aliases = Aliases(input.Files.Keys);
    var programs = input.Files.Keys.Where(IsProgram).Order(StringComparer.Ordinal).ToList();
    if (programs.Count == 0)
      throw new ArgumentException("the input has no .BAS file", nameof(input));

    var files = input.Files.ToDictionary(pair => aliases[pair.Key], pair => pair.Value, StringComparer.Ordinal);
    var steps = programs.Select(program => Build(dialect, aliases[program])).ToList();
    var result = this.Run(new(files, steps[..^1], steps[^1], this._buildLimits, input.Trust) { Collect = [.. programs.Select(program => Executable(aliases[program]))] });
    if (result.Outcome == RunOutcome.Completed && result.ExitCode != 0)
      result = result with { Outcome = RunOutcome.BuildFailed, Diagnostics = [Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, steps[^1].ToString(), result.ExitCode) with { Cause = Text(result.Stdout) + Text(result.Stderr) }] };
    if (result.Outcome == RunOutcome.BuildFailed)
      return new(result.Outcome, directory, [.. result.Diagnostics, .. Rejections(Causes(result), aliases)], result);
    if (result.Outcome != RunOutcome.Completed)
      return new(result.Outcome, directory, result.Diagnostics, result);

    foreach (var (name, bytes) in input.Files)
      Write(directory, name, bytes);
    foreach (var program in programs)
      Write(directory, Executable(program), result.Collected[Executable(aliases[program])]);
    File.WriteAllText(Path.Combine(directory, ProfileFile), input.Profile);
    return new(result.Outcome, directory, [], result);
  }

  /// <summary>The output of the failed steps of a run, which its diagnostics carry as their causes.</summary>
  private static string Causes(RunResult result) => string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.Cause).OfType<string>());

  private ProcessSpec Build(string dialect, string program)
    => this.Optimize ? new(Compiler, "--dialect", dialect, "--optimize", program, "-O", Executable(program)) : new(Compiler, "--dialect", dialect, program, "-O", Executable(program));

  private static string Executable(string program) => Path.ChangeExtension(program, ".EXE");

  private static bool IsProgram(string name) => name.EndsWith(".BAS", StringComparison.OrdinalIgnoreCase);

  private static void Write(string directory, string name, ReadOnlyMemory<byte> bytes) {
    var destination = Path.Combine(directory, name);
    _ = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
    File.WriteAllBytes(destination, bytes.Span);
  }

  /// <summary>
  /// The messages of a rejecting <c>pbc</c>, one <c>PLY1291</c> each: every line <c>error: &lt;file&gt;(&lt;line&gt;,&lt;column&gt;): &lt;message&gt;</c>
  /// with the file named by its own name again and the place as the location, a line <c>error: (0,0): …</c>
  /// without a location; the whole output when no line starts with <c>error:</c>.
  /// </summary>
  /// <param name="output">What <c>pbc</c> printed.</param>
  /// <param name="aliases">The DOS name of each file, from <see cref="Aliases"/>.</param>
  public static IReadOnlyList<Diagnostic> Rejections(string output, IReadOnlyDictionary<string, string> aliases) {
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(aliases);
    var messages = new List<Diagnostic>();
    var seen = new HashSet<string>(StringComparer.Ordinal);
    foreach (var line in output.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim())) {
      var match = ErrorLine().Match(line);
      if (!match.Success || !seen.Add(line))
        continue;

      var place = match.Groups["file"].Value;
      var row = int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture);
      var column = int.Parse(match.Groups["column"].Value, CultureInfo.InvariantCulture);
      if (place.Length == 0 || row == 0) {
        messages.Add(Diagnostic.Create(PowerBasicRunnerDiagnostics.Rejected, null, match.Groups["message"].Value));
        continue;
      }

      var dos = place.Replace('\\', '/').Split('/')[^1];
      var file = aliases.FirstOrDefault(pair => string.Equals(pair.Value.Split('/')[^1], dos, StringComparison.OrdinalIgnoreCase)).Key ?? dos;
      messages.Add(Diagnostic.Create(PowerBasicRunnerDiagnostics.Rejected, new(file, row, column, row, column), $"{file}({row},{column}): {match.Groups["message"].Value}"));
    }

    return messages.Count > 0 ? messages : [Diagnostic.Create(PowerBasicRunnerDiagnostics.Rejected, null, output.Trim())];
  }

  /// <summary>
  /// Runs the one executable of a build in the emulator, <c>&lt;FILE&gt;.EXE &lt;arguments&gt; &gt; OUT.TXT</c>:
  /// the result with what the program printed as its standard output and the DOS exit code as its exit code
  /// (<c>1</c> for any non-zero one, <c>-1</c> when the batch file never wrote it).
  /// </summary>
  /// <param name="compiled">The build.</param>
  /// <param name="arguments">The command tail.</param>
  /// <exception cref="ArgumentException">The build has no executable, or more than one.</exception>
  public override RunResult Execute(CompileResult compiled, IReadOnlyList<string> arguments) {
    ArgumentNullException.ThrowIfNull(compiled);
    ArgumentNullException.ThrowIfNull(arguments);
    var files = Files(compiled.Directory);
    _ = files.Remove(ProfileFile);
    var executables = files.Keys.Where(name => name.EndsWith(".EXE", StringComparison.OrdinalIgnoreCase)).ToList();
    if (executables.Count != 1)
      throw new ArgumentException($"the build has {executables.Count} executable(s); Execute runs exactly one", nameof(compiled));

    var aliases = Aliases(files.Keys);
    var dos = files.ToDictionary(pair => aliases[pair.Key], pair => pair.Value, StringComparer.Ordinal);
    return this.Emulate(dos, [], string.Join(' ', arguments.Prepend(aliases[executables[0]])), [], this._driverLimits, TrustLevel.Trusted);
  }

  /// <summary>
  /// Runs a plan whose last step is the emulator running a command line through <see cref="Batch"/>: the
  /// result has <see cref="Output"/> as its standard output, CR LF turned into LF, and the exit code
  /// <see cref="ExitFile"/> holds.
  /// </summary>
  private RunResult Emulate(Dictionary<string, ReadOnlyMemory<byte>> files, IReadOnlyList<ProcessSpec> build, string command, IReadOnlyList<string> collect, RunLimits limits, TrustLevel trust) {
    files[Configuration] = Encoding.ASCII.GetBytes(ConfigurationText);
    files[Batch] = Encoding.ASCII.GetBytes(Dos($"{command} > {Output}", "IF ERRORLEVEL 1 GOTO FAILED", $"ECHO 0 > {ExitFile}", "GOTO DONE", ":FAILED", $"ECHO 1 > {ExitFile}", ":DONE"));
    var emulator = new ProcessSpec(Emulator, "-fastlaunch", "-nomenu", "-conf", Configuration) { Environment = Headless };
    var result = this.Run(new(files, build, emulator, limits, trust) { Collect = [Output, ExitFile, .. collect] });
    if (result.Outcome != RunOutcome.Completed)
      return result;

    var exit = result.Collected.TryGetValue(ExitFile, out var code) && int.TryParse(Encoding.ASCII.GetString(code.Span).Trim(), CultureInfo.InvariantCulture, out var value) ? value : -1;
    var output = result.Collected.TryGetValue(Output, out var printed) ? Encoding.Latin1.GetString(printed.Span).Replace("\r\n", "\n", StringComparison.Ordinal) : "";
    return result with { ExitCode = exit, Stdout = Encoding.Latin1.GetBytes(output) };
  }

  /// <summary>
  /// Builds <see cref="TestProgram"/> of a project and runs it, reading the lines of PB-Compiler's
  /// <c>tests/TESTLIB.BI</c> from <see cref="TestLog"/> and from the program's standard output
  /// (<see cref="ReadTestLog"/>).
  /// </summary>
  /// <param name="projectDirectory">The project, with its profile when <see cref="Compile"/> made it.</param>
  /// <exception cref="LanguageRunnerException">The project has no test program, its build failed, or the program did not end its suites (<c>PLY1292</c>).</exception>
  public override TestReport RunTests(string projectDirectory) {
    ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
    var files = Files(projectDirectory);
    var dialect = Dialect(files.Remove(ProfileFile, out var profile) ? Text(profile) : "powerbasic");
    foreach (var executable in files.Keys.Where(name => name.EndsWith(".EXE", StringComparison.OrdinalIgnoreCase)).ToList())
      _ = files.Remove(executable);

    var aliases = Aliases(files.Keys);
    var program = aliases.FirstOrDefault(pair => string.Equals(pair.Key, TestProgram, StringComparison.OrdinalIgnoreCase)).Value
      ?? throw new LanguageRunnerException($"the PowerBASIC project has no {TestProgram}", [Diagnostic.Create(PowerBasicRunnerDiagnostics.Crashed, null, $"{projectDirectory} has no {TestProgram}")]);
    var dos = files.ToDictionary(pair => aliases[pair.Key], pair => pair.Value, StringComparer.Ordinal);
    _ = dos.Remove(TestLog);
    var result = this.Emulate(dos, [Build(dialect, program)], Executable(program), [TestLog], this._buildLimits, TrustLevel.Trusted);
    if (result.Outcome == RunOutcome.BuildFailed)
      throw new LanguageRunnerException($"the PowerBASIC test program {TestProgram} did not build", [.. result.Diagnostics, .. Rejections(Causes(result), aliases)]);
    if (result.Outcome != RunOutcome.Completed)
      throw new LanguageRunnerException($"the PowerBASIC test program ended with {result.Outcome}", result.Diagnostics);

    var log = result.Collected.TryGetValue(TestLog, out var bytes) ? Encoding.Latin1.GetString(bytes.Span) : "";
    var report = ReadTestLog(log + "\n" + Text(result.Stdout), out var problem);
    return problem is null ? report : throw new LanguageRunnerException($"the PowerBASIC test program {TestProgram} crashed", [Diagnostic.Create(PowerBasicRunnerDiagnostics.Crashed, null, problem) with { Cause = Text(result.Stdout) }]);
  }

  /// <summary>
  /// The report of the lines of PB-Compiler's <c>tests/TESTLIB.BI</c>: every <c>[PASS]</c> line a passed
  /// test, every <c>[FAIL] &lt;case&gt; :: &lt;assertion&gt;</c> a failure named by its case, every <c>[SKIP]</c>
  /// a skipped one. A suite counts as ended by its <c>[RESULT] &lt;name&gt; assertions=&lt;n&gt; failed=&lt;m&gt;</c>.
  /// </summary>
  /// <param name="text">The lines.</param>
  /// <param name="problem">Why the lines do not show a test program that ended: no <c>[SUITE]</c>, a <c>[SUITE]</c> without its <c>[RESULT]</c>, or counts that do not agree with the lines; <see langword="null"/> when they do.</param>
  public static TestReport ReadTestLog(string text, out string? problem) {
    ArgumentNullException.ThrowIfNull(text);
    problem = null;
    string? open = null;
    var suites = 0;
    var passed = 0;
    var skipped = 0;
    var failures = new List<TestFailure>();
    var (assertions, failed) = (0, 0);
    foreach (var line in text.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim())) {
      if (line.StartsWith("[SUITE] ", StringComparison.Ordinal)) {
        problem ??= open is null ? null : $"the suite '{open}' has no [RESULT] line";
        open = line[8..].Trim();
        ++suites;
        (assertions, failed) = (0, 0);
      } else if (line.StartsWith("[PASS] ", StringComparison.Ordinal)) {
        ++passed;
        ++assertions;
      } else if (line.StartsWith("[FAIL] ", StringComparison.Ordinal)) {
        var body = line[7..];
        var separator = body.IndexOf(" :: ", StringComparison.Ordinal);
        failures.Add(separator < 0 ? new(body.Trim(), body.Trim()) : new(body[..separator].Trim(), body[(separator + 4)..].Trim()));
        ++assertions;
        ++failed;
      } else if (line.StartsWith("[SKIP] ", StringComparison.Ordinal)) {
        ++skipped;
      } else if (ResultLine().Match(line) is var result && result.Success) {
        var name = result.Groups["name"].Value;
        var counted = (int.Parse(result.Groups["assertions"].Value, CultureInfo.InvariantCulture), int.Parse(result.Groups["failed"].Value, CultureInfo.InvariantCulture));
        if (open != name)
          problem ??= $"the [RESULT] line of '{name}' ends no open suite";
        else if (counted != (assertions, failed))
          problem ??= $"the suite '{name}' reports assertions={counted.Item1} failed={counted.Item2}, its lines {assertions} and {failed}";
        open = null;
      }
    }

    problem ??= open is not null ? $"the suite '{open}' has no [RESULT] line" : suites == 0 ? "the test program wrote no [SUITE] line" : null;
    return new(passed + failures.Count + skipped, passed, failures.Count, skipped, failures);
  }

  /// <summary>
  /// The diagnostics of the vectors of a report that failed: <c>PLY0051</c> or <c>PLY0052</c> of the
  /// comparer, each followed by <c>PLY1294</c> with the expected and actual values of the call.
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
      diagnostics.Add(Diagnostic.Create(PowerBasicRunnerDiagnostics.Mismatch, null, index.ToString(CultureInfo.InvariantCulture), expected, actual));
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
    var profile = files.Remove(ProfileFile, out var kept) ? Text(kept) : "powerbasic";
    foreach (var executable in files.Keys.Where(name => name.EndsWith(".EXE", StringComparison.OrdinalIgnoreCase)).ToList())
      _ = files.Remove(executable);

    var aliases = Aliases(files.Keys);
    var units = files.Keys.Where(name => IsProgram(name) && !string.Equals(name, TestProgram, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).Select(name => aliases[name]).ToList();
    string driver;
    string dialect;
    try {
      dialect = Dialect(profile);
      var sources = files.Where(pair => IsProgram(pair.Key) || pair.Key.EndsWith(".BI", StringComparison.OrdinalIgnoreCase)).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => Text(pair.Value));
      driver = PowerBasicDriverGenerator.Generate(units, PowerBasicSignature.Find(sources, export), signature);
    } catch (ArgumentException exception) {
      return new(RunOutcome.Refused, -1, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited,
        [Diagnostic.Create(PowerBasicRunnerDiagnostics.Protocol, null, exception.Message.Replace($" (Parameter '{exception.ParamName}')", "", StringComparison.Ordinal))]);
    }

    var dos = files.ToDictionary(pair => aliases[pair.Key], pair => pair.Value, StringComparer.Ordinal);
    dos[PowerBasicDriverGenerator.FileName] = Encoding.ASCII.GetBytes(driver);
    dos[PowerBasicDriverGenerator.InputFile] = Encoding.ASCII.GetBytes(Text(inputs).Replace("\n", "\r\n", StringComparison.Ordinal));
    var result = this.Emulate(dos, [Build(dialect, PowerBasicDriverGenerator.FileName)], PowerBasicDriverGenerator.Executable, [PowerBasicDriverGenerator.EndFile], this._driverLimits, trust);
    if (result.Outcome == RunOutcome.BuildFailed)
      return result with { Diagnostics = [.. result.Diagnostics, .. Rejections(Causes(result), aliases)] };
    if (result.Outcome != RunOutcome.Completed)
      return result;

    var problem = result.Collected.ContainsKey(PowerBasicDriverGenerator.EndFile) ? null : "the driver stopped before the last input line";
    return problem is null ? result with { ExitCode = 0 } : result with {
      ExitCode = Math.Max(result.ExitCode, 1),
      Diagnostics = [.. result.Diagnostics, Diagnostic.Create(PowerBasicRunnerDiagnostics.Crashed, null, problem) with { Cause = Text(result.Stdout) }]
    };
  }

  /// <inheritdoc />
  protected override Diagnostic? ProtocolError(string reason) => Diagnostic.Create(PowerBasicRunnerDiagnostics.Protocol, null, reason);

  private static Dictionary<string, ReadOnlyMemory<byte>> Files(string directory) {
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
    if (Directory.Exists(directory))
      foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        files[Path.GetRelativePath(directory, file).Replace('\\', '/')] = File.ReadAllBytes(file);

    return files;
  }

  private RunResult Run(RunPlan plan) => this._runner.RunAsync(plan).GetAwaiter().GetResult();

  private static string Text(ReadOnlyMemory<byte> bytes) => Encoding.Latin1.GetString(bytes.Span);

  private static string Dos(params string[] lines) => string.Join("\r\n", lines) + "\r\n";

  [GeneratedRegex(@"^error: (?<file>.*?)\((?<line>\d+),(?<column>\d+)\): (?<message>.*)$", RegexOptions.CultureInvariant)]
  private static partial Regex ErrorLine();

  [GeneratedRegex(@"^\[RESULT\] (?<name>.*?) assertions=\s*(?<assertions>\d+)\s+failed=\s*(?<failed>\d+)\s*$", RegexOptions.CultureInvariant)]
  private static partial Regex ResultLine();

}
