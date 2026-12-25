using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-host.feature</c> (#3244): <c>polypiler translate</c>
/// from JavaScript, the build with every warning an error - on Linux with the sanitizers of addresses and
/// undefined behaviour as well - and the run.
/// </summary>
[Binding, Scope(Feature = "C++ backend: writes, random numbers and the clocks of the host")]
public sealed class CppHostSteps : IDisposable {

  private const string Script = """
    /** @returns {number} */
    export function draw() { return Math.random(); }

    /** @returns {uint8[]} */
    export function fill() { const bytes = new Uint8Array(16); crypto.getRandomValues(bytes); return bytes; }

    /** @returns {number} */
    export function now() { return performance.now(); }
    """;

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-host-").FullName;
  private string _profile = "";
  private IrModule? _module;
  private (int ExitCode, string Stdout, string Stderr) _translated;
  private (int ExitCode, string Stdout, string Stderr) _run;
  private IReadOnlyList<string> _problems = [];

  public void Dispose() => Directory.Delete(this._folder, true);

  private string Output => Path.Combine(this._folder, "out");

  [Given(@"^the JavaScript functions that draw a number, fill bytes and read the clock$")]
  public void TheScript() => File.WriteAllText(Path.Combine(this._folder, "chance.js"), Script);

  [When(@"^they are translated to C\+\+ for ""(.*)""$")]
  public void Translate(string profile) {
    this._profile = profile;
    this._translated = CppAcceptanceTests.RunPolypiler("translate", Path.Combine(this._folder, "chance.js"), "--from", "javascript", "--to", "cpp", "--profile", profile, "--output", this.Output);
  }

  [Then(@"^the program g\+\+ builds of them finds 10000 draws in \[0, 1\), 16 fresh bytes and a clock that does not go back$")]
  public void Finds() {
    var run = this.BuildAndRun("""
      #include "chance.hpp"
      #include <cstdio>
      int main() {
        const double start = chance::now(), first = chance::draw();
        bool inside = true, differ = false;
        for (int i = 0; i < 10000; ++i) {
          const double x = chance::draw();
          inside = inside && x >= 0 && x < 1;
          differ = differ || x != first;
        }
        const auto bytes = chance::fill();
        std::printf("%d%d %d%d %d", inside, differ, static_cast<int>(bytes.size()), bytes != chance::fill(), chance::now() >= start);
      }
      """);
    Assert.That((run.ExitCode, run.Stdout), Is.EqualTo((0, "11 161 1")), run.Stderr);
  }

  private (int ExitCode, string Stdout, string Stderr) BuildAndRun(string source) {
    Assert.That(this._translated.ExitCode, Is.Zero, this._translated.Stderr);
    var compiler = CppAcceptanceTests.FindCppCompiler();
    if (compiler is null)
      Assert.Ignore("No g++/clang++ compiler on PATH.");

    var driver = Path.Combine(this.Output, "driver.cpp");
    File.WriteAllText(driver, source);
    var program = Path.Combine(this.Output, OperatingSystem.IsWindows() ? "chance.exe" : "chance");
    string[] sanitizers = OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : [];
    var built = CppAcceptanceTests.RunProcess(compiler!, this.Output, [
      "-std=" + this._profile["cpp/".Length..].Replace("cpp", "c++", StringComparison.Ordinal), "-Wall", "-Wextra", "-Werror", "-O2", .. sanitizers,
      "-o", program, Path.Combine(this.Output, "chance.cpp"), driver
    ]);
    Assert.That(built.ExitCode, Is.Zero, built.Stderr);
    return CppAcceptanceTests.RunProcess(program, this.Output);
  }

  [Given("^the JavaScript program$")]
  public void TheProgram(string source) => File.WriteAllText(Path.Combine(this._folder, "chance.js"), source);

  [When(@"^it is translated to C\+\+ for ""(.*)"" and run$")]
  public void Run(string profile) {
    this.Translate(profile);
    this._run = this.BuildAndRun("#include \"chance.hpp\"\nint main() { chance::main_(); }\n");
  }

  [Then("^it wrote \"(.*)\" to standard output and \"(.*)\" to standard error$")]
  public void Wrote(string output, string error)
    => Assert.That((this._run.ExitCode, this._run.Stdout.ReplaceLineEndings("\n"), this._run.Stderr), Is.EqualTo((0, output.Replace("\\n", "\n", StringComparison.Ordinal), error)));

  [Given("^a module that tests whether a file exists$")]
  public void TestsAFile() => this._module = new("Files", [
    new IrFunction("main", true, IrType.Void, [], [], new IrBlock([new IrExprStmt(IrHost.Of(IrHostOp.Exists, new IrStrConst("file"))), new IrReturn(null)]))
  ]);

  [When(@"^it is checked for C\+\+$")]
  public void Checked() => this._problems = [.. CppEmitter.Check(this._module!).Select(problem => $"{problem.Code}: {problem.Message}")];

  [Then("^it is refused with (PLY\\d+) and \"(.*)\"$")]
  public void Refused(string code, string text) => Assert.That(this._problems, Is.EqualTo(new[] { this._problems[0] }).And.Some.StartsWith(code + ": ").And.Some.Contains(text));

}
