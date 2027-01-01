using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Runners;

/// <summary>The diagnostics of the Java runner, as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class JavaRunnerDiagnostics {

  /// <summary><c>PLY2091</c>: <c>javac</c> rejected the input. Argument: every error with its file, line, column, javac key and text.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Rejected = new("PLY2091", DiagnosticSeverity.Error, ExitCode.TargetBuildFailure, "javac rejected the input: {0}", "java.runner.compile");

  /// <summary><c>PLY2092</c>: the driver or the test host crashed. Arguments: the exit code, standard error.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Crashed = new("PLY2092", DiagnosticSeverity.Error, ExitCode.OracleFailure, "the Java driver died with exit code {0}: {1}", "java.runner.crash");

  /// <summary><c>PLY2094</c>: the detail of a call whose outcome differs. Arguments: the call, the expected and the actual outcome.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Mismatch = new("PLY2094", DiagnosticSeverity.Error, ExitCode.OracleFailure, "call {0}: expected {1}, actual {2}", "java.runner.mismatch");

  /// <summary><c>PLY2095</c>: a protocol error: output that is no image or trap line, an image that does not fit the signature, a signature that contradicts the declaration, an export the unit does not define.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Protocol = new("PLY2095", DiagnosticSeverity.Error, ExitCode.OracleFailure, "{0}", "java.runner.protocol");

  /// <summary><c>PLY2096</c>: the export is ambiguous, or the test project needs a dependency other than JUnit.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unsupported = new("PLY2096", DiagnosticSeverity.Error, ExitCode.OracleFailure, "{0}", "java.runner.unsupported");

}

/// <summary>How the Java runner builds and runs a unit.</summary>
/// <param name="Release">The language level <c>javac --release</c> compiles for when the profile names none, such as 17 or 21.</param>
/// <param name="CompilerOptions">Further options of <c>javac</c>.</param>
/// <param name="DriverLimits">The limits of one run of the driver.</param>
/// <param name="JUnitJar">The JUnit Platform console launcher jar that test sources compile against; <see langword="null"/> when there is none.</param>
public sealed record JavaBuildOptions(int Release, IReadOnlyList<string> CompilerOptions, RunLimits DriverLimits, string? JUnitJar = null) {

  /// <summary>Level 21, no further options, the default limits, no JUnit.</summary>
  public static JavaBuildOptions Default { get; } = new(21, [], RunLimits.Default);

}

/// <summary>An error of <c>javac -XDrawDiagnostics</c>: <c>Broken.java:3:18: compiler.err.expected: ';'</c>.</summary>
/// <param name="File">The file as javac names it, or empty for an error of no file.</param>
/// <param name="Line">The line, 0 for none.</param>
/// <param name="Column">The column, 0 for none.</param>
/// <param name="Key">The diagnostic key, such as <c>compiler.err.prob.found.req</c>.</param>
/// <param name="Text">The key's arguments as javac prints them.</param>
public sealed record JavaCompilerError(string File, int Line, int Column, string Key, string Text) {

  /// <inheritdoc />
  public override string ToString() => this.File.Length == 0 ? $"{this.Key}: {this.Text}" : $"{this.File}:{this.Line}:{this.Column}: {this.Key}: {this.Text}";

}

/// <summary>
/// The language runner of Java (#713): builds a unit with the pinned JDK's <c>javac</c>, its generated
/// driver (<see cref="JavaDriverGenerator"/>) beside it, and runs it on the JDK's <c>java</c>, every
/// step a plan of the cross-language runner. The build is
/// <c>javac --release &lt;17|21&gt; -Xlint:all -XDrawDiagnostics -encoding UTF-8 -d out &lt;files&gt; PolypilerDriver.java</c>,
/// the level the trailing number of the profile (<c>java/17</c>), the call
/// <c>java -XX:-OmitStackTraceInFastThrow -cp out &lt;package&gt;.PolypilerDriver inputs.hex</c>. The
/// export is <c>Class.method</c> (<see cref="JavaSignatures"/>); a supplied signature must fit the
/// declaration, else <c>PLY2095</c>. <see cref="RunTests"/> compiles a Maven-layout project and runs its
/// JUnit 5 tests on the console launcher of the toolchain <c>junit</c>. It also runs a helper of a
/// frontend (<see cref="IHelperRunner"/>): a jar, or a single source file.
/// </summary>
public sealed partial class JavaRunner : LanguageRunnerBase, IHelperRunner {

  /// <summary>The key of the JDK in <c>tooling/toolchains.lock</c>, whose executable is <c>javac</c>.</summary>
  public const string Jdk = "jdk";

  /// <summary>The key of the JUnit Platform console launcher in <c>tooling/toolchains.lock</c>.</summary>
  public const string JUnit = "junit";

  /// <summary>The <c>java</c> launcher of the JDK, which the resolver of the cross-language runner finds beside <c>javac</c>.</summary>
  public const string Java = "java";

  /// <summary>The folder a build writes its classes to.</summary>
  public const string Classes = "out";

  private const string BuildFile = "build.txt";

  private const string JUnitFile = "junit.jar";

  private static readonly string[] _withheld = ["JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "CLASSPATH"];

  private static readonly string[] _testGroups = ["org.junit", "org.opentest4j", "org.apiguardian"];

  private readonly ICrossLanguageRunner _runner;
  private readonly string _workspace;
  private readonly IReadOnlyDictionary<string, string> _environment;

  /// <summary>Creates a runner.</summary>
  /// <param name="runner">Runs the plans; its resolver resolves <see cref="Jdk"/>, <see cref="Java"/> and, for tests, <see cref="JUnit"/>.</param>
  /// <param name="workspace">The folder each build's classes are kept in.</param>
  /// <param name="options">How units are built and run.</param>
  /// <param name="environment">Further variables of every step, such as <c>JAVA_HOME</c> of the pinned JDK; <c>JAVA_TOOL_OPTIONS</c>, <c>_JAVA_OPTIONS</c>, <c>JDK_JAVA_OPTIONS</c> and <c>CLASSPATH</c> are not passed on.</param>
  public JavaRunner(ICrossLanguageRunner runner, string workspace, JavaBuildOptions? options = null, IReadOnlyDictionary<string, string>? environment = null) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentNullException.ThrowIfNull(workspace);
    this._runner = runner;
    this._workspace = workspace;
    this.Options = options ?? JavaBuildOptions.Default;
    this._environment = (environment ?? new Dictionary<string, string>()).Where(variable => !_withheld.Contains(variable.Key, StringComparer.OrdinalIgnoreCase))
      .ToDictionary(variable => variable.Key, variable => variable.Value, StringComparer.Ordinal);
  }

  /// <summary>How units are built and run.</summary>
  public JavaBuildOptions Options { get; }

  /// <inheritdoc />
  public override string Language => "java";

  /// <inheritdoc />
  public override IReadOnlyList<string> Toolchains => [Jdk, JUnit];

  /// <summary>The language level of a profile: its trailing number (<c>java/17</c> is 17), else the fallback.</summary>
  /// <param name="profile">The profile.</param>
  /// <param name="fallback">The level of a profile without a number.</param>
  /// <returns>The level.</returns>
  public static int ReleaseOf(string profile, int fallback) {
    ArgumentNullException.ThrowIfNull(profile);
    return TrailingNumber().Match(profile) is { Success: true } match && int.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var release) ? release : fallback;
  }

  /// <summary>The errors of <c>javac -XDrawDiagnostics</c> output, in the order printed, each once.</summary>
  /// <param name="output">What javac printed.</param>
  /// <returns>The errors.</returns>
  public static IReadOnlyList<JavaCompilerError> CompilerErrors(string output) {
    ArgumentNullException.ThrowIfNull(output);
    return [.. RawError().Matches(output).Select(match => new JavaCompilerError(
      match.Groups["file"].Success ? match.Groups["file"].Value[(match.Groups["file"].Value.LastIndexOfAny(['/', '\\']) + 1)..] : "",
      match.Groups["line"].Success ? int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture) : 0,
      match.Groups["column"].Success ? int.Parse(match.Groups["column"].Value, CultureInfo.InvariantCulture) : 0,
      match.Groups["key"].Value, match.Groups["text"].Value.TrimEnd('\r'))).Distinct()];
  }

  /// <inheritdoc />
  public override CompileResult Compile(RunnerInput input) {
    ArgumentNullException.ThrowIfNull(input);
    var sources = input.Files.Where(file => file.Key.EndsWith(".java", StringComparison.Ordinal) && file.Key != JavaDriverGenerator.FileName)
      .OrderBy(file => file.Key, StringComparer.Ordinal).ToList();
    JavaMethod method;
    string driver;
    try {
      method = JavaSignatures.Derive(sources.Select(file => Text(file.Value)), input.Export, input.Signature.Parameters.Count);
      driver = JavaDriverGenerator.Generate(method, input.Signature);
    } catch (JavaExportException exception) when (exception.Problem == JavaExportProblem.Ambiguous) {
      return Refused(JavaRunnerDiagnostics.Unsupported, exception.Message);
    } catch (ArgumentException exception) {
      return Refused(JavaRunnerDiagnostics.Protocol, exception.Message);
    }

    var files = new Dictionary<string, ReadOnlyMemory<byte>>(input.Files, StringComparer.Ordinal) { [JavaDriverGenerator.FileName] = Encoding.UTF8.GetBytes(driver) };
    var release = ReleaseOf(input.Profile, this.Options.Release);
    var build = new ProcessSpec(Jdk, [.. this.CompilerArguments(release), "-Xlint:all", "-d", Classes, .. sources.Select(file => file.Key), JavaDriverGenerator.FileName]) { Environment = this._environment };
    var plan = new RunPlan(files, [build], new ProcessSpec(Java, "-version") { Environment = this._environment }, RunLimits.Default, input.Trust) { Collect = [Classes] };
    var result = this._runner.RunAsync(plan).GetAwaiter().GetResult();
    var directory = Path.Combine(this._workspace, Guid.NewGuid().ToString("N"));
    if (result.Outcome == RunOutcome.Completed) {
      Directory.CreateDirectory(directory);
      foreach (var (name, bytes) in result.Collected) {
        var path = Path.Combine(directory, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes.ToArray());
      }

      var main = sources.Count > 0 ? Qualify(JavaSignatures.PackageOf(Text(sources[0].Value)), Path.GetFileNameWithoutExtension(sources[0].Key)) : JavaDriverGenerator.MainClass(method.Package);
      File.WriteAllLines(Path.Combine(directory, BuildFile), [JavaDriverGenerator.MainClass(method.Package), main, input.Export]);
      return new(result.Outcome, directory, result.Diagnostics, result);
    }

    if (result.Outcome != RunOutcome.BuildFailed)
      return new(result.Outcome, directory, result.Diagnostics, result);

    var errors = CompilerErrors(Cause(result));
    var diagnostic = errors.Any(error => error.File == JavaDriverGenerator.FileName)
      ? Diagnostic.Create(JavaRunnerDiagnostics.Protocol, null, $"the driver of '{input.Export}' does not compile against the unit: {string.Join("; ", errors.Where(error => error.File == JavaDriverGenerator.FileName))}")
      : Diagnostic.Create(JavaRunnerDiagnostics.Rejected, null, errors.Count > 0 ? string.Join("; ", errors) : Cause(result).Trim());
    return new(result.Outcome, directory, [.. result.Diagnostics, diagnostic], result);
  }

  /// <summary>Runs the <c>main</c> of the class of the unit's first file with the arguments.</summary>
  /// <param name="compiled">The build.</param>
  /// <param name="arguments">The program's arguments.</param>
  /// <returns>What the program did.</returns>
  public override RunResult Execute(CompileResult compiled, IReadOnlyList<string> arguments) {
    ArgumentNullException.ThrowIfNull(compiled);
    ArgumentNullException.ThrowIfNull(arguments);
    var main = File.ReadAllLines(Path.Combine(compiled.Directory, BuildFile))[1];
    var step = new ProcessSpec(Java, ["-cp", Classes, main, .. arguments]) { Environment = this._environment };
    return this._runner.RunAsync(new RunPlan(Built(compiled.Directory), [], step, RunLimits.Default, TrustLevel.Trusted)).GetAwaiter().GetResult();
  }

  /// <summary>
  /// Compiles a Maven-layout project - <c>src/main/java</c>, then <c>src/test/java</c> against it and
  /// the JUnit jar - and runs every test class on the JUnit Platform console launcher with
  /// <c>--scan-class-path</c>, reading its XML reports (<see cref="JUnitReportParser"/>). No build tool
  /// runs and nothing is downloaded: a <c>pom.xml</c> that needs a dependency other than JUnit is
  /// <c>PLY2096</c>.
  /// </summary>
  /// <param name="projectDirectory">The project.</param>
  /// <returns>The counts and failures.</returns>
  /// <exception cref="LanguageRunnerException">The project needs another dependency, does not compile, or the launcher wrote no report.</exception>
  public override TestReport RunTests(string projectDirectory) {
    ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
    foreach (var path in Directory.EnumerateFiles(projectDirectory, "*", SearchOption.AllDirectories)) {
      var name = Path.GetRelativePath(projectDirectory, path).Replace('\\', '/');
      if (!name.StartsWith(Classes + "/", StringComparison.Ordinal) && !name.StartsWith("target/", StringComparison.Ordinal))
        files[name] = File.ReadAllBytes(path);
    }

    if (files.TryGetValue("pom.xml", out var pom) && ForeignDependencies(Text(pom)) is { Count: > 0 } foreign)
      throw new LanguageRunnerException("the Java test project needs dependencies", [Diagnostic.Create(JavaRunnerDiagnostics.Unsupported, null, $"the project needs {string.Join(", ", foreign)}, which is not junit")]);

    var junit = this.Options.JUnitJar is { } jar ? File.ReadAllBytes(jar) : null;
    if (junit is not null)
      files[JUnitFile] = junit;

    var release = this.Options.Release;
    var separator = Path.PathSeparator.ToString();
    var main = files.Keys.Where(name => name.StartsWith("src/main/java/", StringComparison.Ordinal) && name.EndsWith(".java", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
    var tests = files.Keys.Where(name => name.StartsWith("src/test/java/", StringComparison.Ordinal) && name.EndsWith(".java", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
    var build = new List<ProcessSpec>();
    if (main.Count > 0)
      build.Add(new(Jdk, [.. this.CompilerArguments(release), "-d", Classes + "/main", .. main]) { Environment = this._environment });
    if (tests.Count > 0)
      build.Add(new(Jdk, [.. this.CompilerArguments(release), "-cp", string.Join(separator, Classes + "/main", JUnitFile), "-d", Classes + "/test", .. tests]) { Environment = this._environment });

    var launch = new ProcessSpec(JUnit, "execute", "--class-path", string.Join(separator, Classes + "/main", Classes + "/test"), "--scan-class-path",
      "--reports-dir", "reports", "--disable-banner", "--details=none") { Environment = this._environment };
    var result = this._runner.RunAsync(new RunPlan(files, build, launch, RunLimits.Default, TrustLevel.Trusted) { Collect = ["reports"] }).GetAwaiter().GetResult();
    if (result.Outcome == RunOutcome.BuildFailed) {
      var errors = CompilerErrors(Cause(result));
      throw new LanguageRunnerException("the Java test project does not compile", [.. result.Diagnostics,
        Diagnostic.Create(JavaRunnerDiagnostics.Rejected, null, errors.Count > 0 ? string.Join("; ", errors) : Cause(result).Trim())]);
    }

    if (result.Outcome != RunOutcome.Completed)
      throw new LanguageRunnerException($"the Java test run ended with {result.Outcome}", result.Diagnostics);

    var reports = result.Collected.Where(file => file.Key.EndsWith(".xml", StringComparison.Ordinal)).OrderBy(file => file.Key, StringComparer.Ordinal).Select(file => Text(file.Value)).ToList();
    if (reports.Count == 0) {
      var stderr = (Text(result.Stderr) + "\n" + Text(result.Stdout)).Trim();
      throw new LanguageRunnerException("the JUnit launcher wrote no report", [Diagnostic.Create(JavaRunnerDiagnostics.Crashed, null, result.ExitCode.ToString(CultureInfo.InvariantCulture), stderr) with { Cause = stderr }]);
    }

    return JUnitReportParser.Parse(reports);
  }

  /// <summary>The dependencies of a <c>pom.xml</c> that are not part of JUnit, as <c>group:artifact</c>.</summary>
  /// <param name="pom">The text of the project file.</param>
  /// <returns>The dependencies, in the order declared.</returns>
  /// <exception cref="FormatException">The text is no XML.</exception>
  public static IReadOnlyList<string> ForeignDependencies(string pom) {
    ArgumentNullException.ThrowIfNull(pom);
    XDocument document;
    try {
      document = XDocument.Parse(pom);
    } catch (System.Xml.XmlException exception) {
      throw new FormatException($"the pom.xml is no XML: {exception.Message}", exception);
    }

    return [.. document.Descendants().Where(element => element.Name.LocalName == "dependency")
      .Select(dependency => (Group: Child(dependency, "groupId"), Artifact: Child(dependency, "artifactId")))
      .Where(dependency => !_testGroups.Any(group => dependency.Group == group || dependency.Group.StartsWith(group + ".", StringComparison.Ordinal)))
      .Select(dependency => $"{dependency.Group}:{dependency.Artifact}")];

    static string Child(XElement element, string name) => element.Elements().FirstOrDefault(child => child.Name.LocalName == name)?.Value.Trim() ?? "";
  }

  /// <summary>
  /// The diagnostics of the vectors of a report that failed: <c>PLY0051</c> or <c>PLY0052</c> of the
  /// comparer, each followed by <c>PLY2094</c> with the expected and actual values of the call.
  /// </summary>
  /// <param name="report">The report of <see cref="LanguageRunnerBase.RunVectors"/>.</param>
  /// <param name="vectors">The vectors it ran.</param>
  /// <returns>The diagnostics, empty when every vector passed.</returns>
  public static IReadOnlyList<Diagnostic> Explain(Oracles.ComparisonReport report, Oracles.VectorFile vectors) {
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
      diagnostics.Add(Diagnostic.Create(JavaRunnerDiagnostics.Mismatch, null, vector.Name,
        Describe(signature, vector.Expected, vector.ExpectedTrap), Describe(signature, Image(outcome.ActualHex), Trap(outcome.ActualHex))));
    }

    return diagnostics;
  }

  /// <inheritdoc />
  protected override Diagnostic? ProtocolError(string reason) => Diagnostic.Create(JavaRunnerDiagnostics.Protocol, null, $"the driver output does not follow the protocol: {reason}");

  /// <inheritdoc />
  protected override RunResult RunDriver(string directory, string export, CallSignature signature, ReadOnlyMemory<byte> inputs, TrustLevel trust) {
    var build = File.ReadAllLines(Path.Combine(directory, BuildFile));
    if (build[2] != export)
      return Failed(Diagnostic.Create(JavaRunnerDiagnostics.Protocol, null, $"the build drives '{build[2]}', not '{export}'"));

    var files = Built(directory);
    files["inputs.hex"] = inputs;
    var step = new ProcessSpec(Java, "-XX:-OmitStackTraceInFastThrow", "-cp", Classes, build[0], "inputs.hex") { Environment = this._environment };
    var result = this._runner.RunAsync(new RunPlan(files, [], step, this.Options.DriverLimits, trust)).GetAwaiter().GetResult();
    if (result.Outcome != RunOutcome.Completed || result.ExitCode == 0)
      return result;

    var stderr = Text(result.Stderr).Trim();
    var diagnostic = result.ExitCode == JavaDriverGenerator.ProtocolExitCode
      ? Diagnostic.Create(JavaRunnerDiagnostics.Protocol, null, $"the driver could not read an input image of '{export}' under {signature}")
      : Diagnostic.Create(JavaRunnerDiagnostics.Crashed, null, result.ExitCode.ToString(CultureInfo.InvariantCulture), stderr) with { Cause = stderr };
    return result with { Diagnostics = [.. result.Diagnostics, diagnostic] };
  }

  /// <inheritdoc />
  public RunResult RunHelper(string helperPath, IReadOnlyList<string> arguments, ReadOnlyMemory<byte> stdin) {
    ArgumentNullException.ThrowIfNull(helperPath);
    ArgumentNullException.ThrowIfNull(arguments);
    var name = Path.GetFileName(helperPath);
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [name] = File.ReadAllBytes(helperPath) };
    string[] launch = name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ? ["-jar", name] : [name];
    var step = new ProcessSpec(Java, [.. launch, .. arguments], stdin) { Environment = this._environment };
    return this._runner.RunAsync(new RunPlan(files, [], step, RunLimits.Default, TrustLevel.Trusted)).GetAwaiter().GetResult();
  }

  /// <summary>The options of every <c>javac</c> run: the level, raw diagnostics, UTF-8 sources and the further options.</summary>
  private string[] CompilerArguments(int release)
    => ["--release", release.ToString(CultureInfo.InvariantCulture), "-XDrawDiagnostics", "-encoding", "UTF-8", .. this.Options.CompilerOptions];

  private static string Qualify(string? package, string name) => package is null ? name : package + "." + name;

  private static Dictionary<string, ReadOnlyMemory<byte>> Built(string directory) {
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
    var classes = Path.Combine(directory, Classes);
    if (Directory.Exists(classes))
      foreach (var file in Directory.EnumerateFiles(classes, "*", SearchOption.AllDirectories))
        files[Classes + "/" + Path.GetRelativePath(classes, file).Replace('\\', '/')] = File.ReadAllBytes(file);

    return files;
  }

  private static CompileResult Refused(DiagnosticDescriptor descriptor, string message) {
    var diagnostic = Diagnostic.Create(descriptor, null, message);
    var refusal = new RunResult(RunOutcome.BuildFailed, -1, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, [diagnostic]);
    return new(RunOutcome.BuildFailed, "", [diagnostic], refusal);
  }

  private static RunResult Failed(Diagnostic diagnostic)
    => new(RunOutcome.Completed, JavaDriverGenerator.ProtocolExitCode, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, [diagnostic]);

  /// <summary>What a failed build printed: the causes its diagnostics carry.</summary>
  private static string Cause(RunResult result) => string.Join('\n', result.Diagnostics.Select(diagnostic => diagnostic.Cause).Where(cause => !string.IsNullOrEmpty(cause)));

  private static string Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);

  private static byte[]? Image(string text) => text.StartsWith('!') ? null : Convert.FromHexString(text);

  private static TrapClass? Trap(string text) => text.StartsWith('!') ? TrapClass.Parse(text[1..]) : null;

  private static string Describe(CallSignature signature, byte[]? image, TrapClass? trap) {
    if (trap is not null)
      return "!" + trap;
    if (image is null)
      return "nothing";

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

  [GeneratedRegex(@"\d+$", RegexOptions.CultureInvariant)]
  private static partial Regex TrailingNumber();

  [GeneratedRegex(@"^(?:(?<file>[^\r\n:]+(?::\\[^\r\n:]+)?):(?<line>\d+):(?<column>\d+): |- )?(?<key>compiler\.err\.[\w.]+)(?:: (?<text>[^\r\n]*))?\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
  private static partial Regex RawError();

}
