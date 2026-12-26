using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The lists of <c>tests/features/lang/cpp/be-cpp-reserved-lists.feature</c> (#3604): <c>polypiler translate</c>
/// from C#, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ reserves the elements a counted loop appends to a new list")]
public sealed class CppReserveSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-reserves-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "lists.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the reserving class with \"(.*)\"$")]
  public void TheClass(string function)
    => File.WriteAllText(Path.Combine(this._folder, "Lists.cs"), $"using System;\nusing System.Collections.Generic;\n\npublic static class Lists {{\n  public {function}\n}}\n");

  [When(@"^the reserving class is translated to C\+\+ for ""(.*)"" and compiled with g\+\+$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Lists.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the reserving C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^the reserving C\+\+ does not contain ""(.*)""$")]
  public void DoesNotContain(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then("^the reserving program prints \"(.*)\" for (-?\\d+)$")]
  public void Prints(string text, int n) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"lists.hpp\"\n#include <iostream>\n\nint main() {{\n  for (int value : lists::f({{1, 2, 3}}, {n}))\n    std::cout << value << ' ';\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-O2", "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput.TrimEnd()), Is.EqualTo((0, text)));
  }

}
