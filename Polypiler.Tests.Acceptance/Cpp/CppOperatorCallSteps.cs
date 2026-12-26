using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The modules of <c>tests/features/lang/cpp/be-cpp-operator-calls.feature</c> (#3510): <c>polypiler translate</c>
/// from JavaScript, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ writes a function that is one operator as the operator")]
public sealed class CppOperatorCallSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-operators-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "operators.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the operating module \"(.*)\"$")]
  public void TheModule(string text) => File.WriteAllText(Path.Combine(this._folder, "operators.js"), text);

  [When(@"^the operating module is translated to C\+\+ with ""--profile (cpp/cpp\d\d)(.*)""$")]
  public void Translate(string profile, string more) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var options = more.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, ["translate", "operators.js", "--from", "javascript", "--to", "cpp", "--profile", profile, .. options, "--output", "out"]);
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the operating C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^the operating C\+\+ does not contain ""(.*)""$")]
  public void ContainsNot(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then(@"^""f"" of the operating C\+\+ gives (-?\d+) for (-?\d+) and (-?\d+) for (-?\d+)$")]
  public void Gives(int first, int one, int second, int other) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"operators.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << operators::f({one}) << ' ' << operators::f({other});\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-O2", "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, $"{first} {second}")));
  }

}
