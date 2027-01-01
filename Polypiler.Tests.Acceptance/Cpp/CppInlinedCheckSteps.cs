using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The classes of <c>tests/features/lang/cpp/be-cpp-inlined-checks.feature</c> (#3502) and of
/// <c>be-cpp-compared-indices.feature</c> beside it (#4522): <c>polypiler translate</c> from C#, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ checks an index and a reference without a call")]
[Scope(Feature = "C++ tests an index once that the source compares with the length")]
public sealed class CppInlinedCheckSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-checks-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "checks.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the checking class with \"(.*)\"$")]
  public void TheClass(string function)
    => File.WriteAllText(Path.Combine(this._folder, "Checks.cs"), $"using System;\nusing System.Collections.Generic;\n\npublic static class Checks {{\n  {function}\n}}\n");

  [When(@"^the checking class is translated to C\+\+ for ""(.*)"" and compiled with g\+\+$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Checks.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the checking C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^the checking C\+\+ does not contain ""(.*)""$")]
  public void ContainsNo(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then("^the object code calls no \"(.*)\"$")]
  public void CallsNo(string helper) {
    var binary = Path.Combine(this._folder, "checks.o");
    this.Build("-c", "-o", binary, this.Source);
    var symbols = new ProcessRunner().Run(["nm", binary], TimeSpan.FromMinutes(1));
    Assert.That(symbols.ExitCode, Is.Zero, symbols.StandardError);
    Assert.That(symbols.StandardOutput, Does.Not.Contain(helper));
  }

  [Then("^the checking program prints \"(.*)\" for (-?\\d+)$")]
  public void Prints(string text, int value) {
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"checks.hpp\"\n#include <exception>\n#include <iostream>\n\nint main() {{\n  try {{\n    std::cout << checks::f({value});\n  }} catch (const std::exception& error) {{\n    std::cout << error.what();\n  }}\n}}\n");
    this.Build("-o", program, main, this.Source);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, text)));
  }

  private void Build(params string[] arguments) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var built = new ProcessRunner().Run(["g++", this._standard, "-O2", "-Wall", "-Wextra", "-Werror", .. arguments], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
  }

}
