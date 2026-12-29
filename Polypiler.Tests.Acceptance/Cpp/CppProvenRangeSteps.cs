using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-proven-ranges.feature</c> (#3612): <c>polypiler translate</c>
/// from C#, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ writes integers that cannot overflow with plain operators")]
public sealed class CppProvenRangeSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-ranged-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "ranged.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the ranged class with \"(.*)\"$")]
  public void TheClass(string function) => File.WriteAllText(Path.Combine(this._folder, "Ranged.cs"), $"public static class Ranged {{\n  public {function}\n}}\n");

  [When(@"^the ranged class is translated to C\+\+ for ""(.*)"" and compiled with g\+\+$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Ranged.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the ranged C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then("^the ranged program prints \"(.*)\" for (-?\\d+)$")]
  public void Prints(string text, int argument) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"ranged.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << ranged::f({argument});\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, text)));
  }

}
