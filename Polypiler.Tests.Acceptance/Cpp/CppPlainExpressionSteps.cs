using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The functions of <c>tests/features/lang/cpp/be-cpp-plain-expressions.feature</c> (#3431): <c>polypiler translate</c>
/// from C#, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ has no parentheses around an expression that stands alone")]
public sealed class CppPlainExpressionSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-plain-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "sums.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the plain function \"(.*)\"$")]
  public void TheFunction(string function) => File.WriteAllText(Path.Combine(this._folder, "Sums.cs"), $"public static class Sums {{\n  public {function}\n}}\n");

  [When(@"^the plain function is translated to C\+\+ for ""(.*)"" and compiled with g\+\+$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Sums.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the plain function in C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^the plain function in C\+\+ does not contain ""(.*)""$")]
  public void DoesNotContain(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then(@"^the plain function gives ""(.*)"" for the bytes (\d+), (\d+) and (\d+)$")]
  public void Gives(string text, int first, int second, int third) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"sums.hpp\"\n#include <cstdint>\n#include <iostream>\n#include <vector>\n\nint main() {{\n  std::vector<std::uint8_t> data{{{first}, {second}, {third}}};\n  std::cout << sums::f(data);\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, text)));
  }

}
