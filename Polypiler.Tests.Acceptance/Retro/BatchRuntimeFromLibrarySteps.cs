using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Verification.Running.Support;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>The steps of <c>tests/features/lang/batch/be-batch-runtime-library.feature</c> (#2234).</summary>
[Binding, Scope(Feature = "Batch integer arithmetic from the IR library")]
public sealed class BatchRuntimeFromLibrarySteps(PrototypeScenario scenario) {

  private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("polypiler-dos-library-");
  private readonly List<string> _sources = [];
  private readonly List<string> _scripts = [];
  private string _output = "";

  [Given("every Batch backend fixture")]
  public void EveryFixture() {
    var fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "batch");
    this._sources.AddRange(Directory.EnumerateFiles(fixtures, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(File.ReadAllText));
  }

  [When("it is translated to batch dos622")]
  public void Translate() {
    Assert.That(this._sources, Is.Not.Empty);
    foreach (var source in this._sources)
      if (BatchRuntimeFromLibrary.Translate(this._work, source) is { } script)
        this._scripts.Add(script);

    Assert.That(this._scripts, Is.Not.Empty, "no fixture translates to dos622");
  }

  [When("""^it is translated to batch dos622 and run in dosbox-x with a = (\d+), b = (\d+)$""")]
  public async Task TranslateAndRun(uint a, uint b) {
    // The method of the step "the C# method" the prototype features share, in its class Snippet.
    var script = BatchRuntimeFromLibrary.Translate(this._work, File.ReadAllText(scenario.Workspace.Resolve(scenario.Source)));
    Assert.That(script, Is.Not.Null, "the method does not translate to dos622");
    this._scripts.Add(script!);
    this._output = await BatchRuntimeFromLibrary.RunInDosBoxAsync(script!, $"M {BatchRuntimeFromLibrary.Argument(a)} {BatchRuntimeFromLibrary.Argument(b)}");
  }

  [Then("""^it prints (\d+)$""")]
  public void Prints(uint value) => Assert.That(this._output.Trim(), Is.EqualTo($"PLYRESULT={value:X8}"));

  [Then("the script contains no label emitted by EmitMul32")]
  public void NoMultiplyHelper() => Assert.That(this._scripts.Single().Split("\r\n"), Has.None.EqualTo(":PMUL"));

  [Then("no line of any script is longer than 127 characters")]
  public void WithinTheLineLimit() {
    foreach (var script in this._scripts)
      Assert.That(script.Split("\r\n").Max(line => line.Length), Is.LessThanOrEqualTo(127));
  }

  [AfterScenario]
  public void CleanUp() => this._work.Delete(recursive: true);

}

/// <summary>Translates C# to the dos622 profile and runs the script in DOSBox-X (toolchain <c>dosbox-x</c>).</summary>
public static class BatchRuntimeFromLibrary {

  private const string _output = "OUT.TXT";

  /// <summary>The script of a C# source under the dos622 profile, or <see langword="null"/> where the profile refuses it.</summary>
  /// <param name="work">A directory for the files.</param>
  /// <param name="source">The source.</param>
  /// <returns>The script.</returns>
  public static string? Translate(DirectoryInfo work, string source) {
    var directory = work.CreateSubdirectory(Guid.NewGuid().ToString("N"));
    var input = Path.Combine(directory.FullName, "Kernel.cs");
    File.WriteAllText(input, source);
    var output = Path.Combine(directory.FullName, "out");
    using var errors = new StringWriter();
    var status = Program.Run(["translate", input, "--from", "csharp", "--to", "batch", "--profile", "dos622", "--output", output], TextWriter.Null, errors);
    if (status == TranslateCommand.UnsupportedConstruct)
      return null;

    Assert.That(status, Is.Zero, errors.ToString());
    return File.ReadAllText(Directory.EnumerateFiles(output, "*.bat").Single());
  }

  /// <summary>
  /// An argument of 32 bits as the script reads it: its hexadecimal digits one parameter each, then a
  /// dot. Spaces separate them: COMMAND.COM also splits at commas, the shell of DOSBox-X does not.
  /// </summary>
  /// <param name="value">The value.</param>
  /// <returns>The parameters.</returns>
  public static string Argument(uint value) => string.Join(' ', value.ToString("X", CultureInfo.InvariantCulture).ToCharArray()) + " .";

  /// <summary>
  /// Runs a script with its arguments in DOSBox-X and gives what it prints. The script runs as the
  /// profile expects, in a child <c>COMMAND /C</c> with 32 768 bytes of environment to spare: the
  /// redirection of a batch file started from AUTOEXEC would end with that command, and control would
  /// not come back to <c>exit</c>.
  /// </summary>
  /// <param name="script">The script.</param>
  /// <param name="arguments">The command line after the script's name.</param>
  /// <returns>The output.</returns>
  public static async Task<string> RunInDosBoxAsync(string script, string arguments) {
    new RequiresToolchainAttribute("dosbox-x").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) {
      ["KERNEL.BAT"] = Encoding.ASCII.GetBytes(script),
      ["dosbox.conf"] = Encoding.ASCII.GetBytes(string.Join("\r\n",
        "[sdl]", "autolock=false", "[dosbox]", "quit warning=false", "fastbioslogo=true", "startbanner=false",
        // COMMAND.COM /E:32768 in DOSBox-X, whose shell takes no /E: the child's environment is the parent's and this much more.
        "[dos]", "additional environment block size on exec=32768",
        "[cpu]", "cycles=max", "[autoexec]", "mount c .", "c:", $"COMMAND /C KERNEL.BAT {arguments} > {_output}", "exit", ""))
    };
    var emulator = new ProcessSpec("dosbox-x", "-fastlaunch", "-nomenu", "-conf", "dosbox.conf") {
      Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["SDL_VIDEODRIVER"] = "dummy", ["SDL_AUDIODRIVER"] = "dummy" }
    };
    // The library's multiply runs some 65 000 commands and DOSBox-X reads every GOTO's label from the
    // top of the script (#2321).
    var limits = new RunLimits(TimeSpan.FromMinutes(5), RunLimits.Default.MemoryBytes, RunLimits.Default.OutputBytes, RunLimits.Default.Processes);
    var run = await new CrossLanguageRunner(RunnerTesting.Host, RunnerTesting.Toolchains)
      .RunAsync(new(files, [], emulator, limits, TrustLevel.Trusted) { Collect = [_output] });
    Assert.That(run.Outcome, Is.EqualTo(RunOutcome.Completed), Encoding.UTF8.GetString(run.Stderr.Span));
    Assert.That(run.Collected.ContainsKey(_output), Is.True, "DOSBox-X wrote no output");
    return Encoding.ASCII.GetString(run.Collected[_output].Span);
  }

}
