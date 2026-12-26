using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-integer-casts.feature</c> (#3332): <c>polypiler translate</c>
/// from C#, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ casts an integer only where its type changes")]
public sealed class CppIntegerCastSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-casts-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "sums.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the C# function \"(.*)\"$")]
  public void TheFunction(string function) => File.WriteAllText(Path.Combine(this._folder, "Sums.cs"), $"public static class Sums {{\n  public {function}\n}}\n");

  [When(@"^it is translated to C\+\+ for ""(.*)"" and compiled with g\+\+$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Sums.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^the C\+\+ does not contain ""(.*)""$")]
  public void DoesNotContain(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then("^the program prints \"(.*)\" for (-?\\d+) and (-?\\d+)$")]
  public void Prints(string text, int first, int second) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"sums.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << sums::f({first}, {second});\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, text)));
  }

}
