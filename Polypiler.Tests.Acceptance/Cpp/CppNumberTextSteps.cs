using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>be-cpp-shortest-digits.feature</c> (#3309) and <c>be-cpp-to-fixed.feature</c> (#3283)
/// in <c>tests/features/lang/cpp</c>: <c>polypiler translate</c> from JavaScript, the build with every
/// warning an error and the run. The expected texts are node's.
/// </summary>
[Binding]
[Scope(Feature = "C++ writes a floating-point number with its shortest digits")]
[Scope(Feature = "C++ writes a fixed number of digits as toFixed does")]
public sealed class CppNumberTextSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-number-text-").FullName;
  private string _program = "";
  private string _standard = "";
  private int _exitCode;
  private string _output = "";

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the JavaScript text \"(.*)\"$")]
  public void TheText(string text)
    => File.WriteAllText(Path.Combine(this._folder, "texts.js"), $"/** @param {{float64}} x @returns {{string}} */\nexport function of(x) {{ return {text}; }}\n");

  [When(@"^it is translated to C\+\+ for ""(.*)""(?: and compiled with g\+\+)?$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    (this._exitCode, this._output) = Toolchain.RunPolypiler(this._folder, "translate", "texts.js", "--from", "javascript", "--to", "cpp", "--profile", profile, "--output", "out");
  }

  [Then("^the program prints \"(.*)\" for (-?[0-9.e]+)$")]
  public void Prints(string text, string value) {
    if (this._program.Length == 0)
      this.Build();
    var run = new ProcessRunner().Run([this._program, value], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, text)));
  }

  [Then("^the translation is refused with \"(.*)\"$")]
  public void Refused(string code) {
    Assert.That(this._exitCode, Is.Not.Zero, this._output);
    Assert.That(this._output, Does.Contain(code));
  }

  private void Build() {
    Assert.That(this._exitCode, Is.Zero, this._output);
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, "#include \"texts.hpp\"\n#include <cstdlib>\n#include <iostream>\n\nint main(int, char** arguments) {\n  std::cout << texts::of(std::strtod(arguments[1], nullptr));\n}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, Path.Combine(this._folder, "out", "texts.cpp")], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    this._program = program;
  }

}
