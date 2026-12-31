using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-variants.feature</c> (#4378): <c>polypiler translate</c>
/// from Visual Basic, the header of the C++, the build with every warning an error and a caller that makes values of any kind.
/// </summary>
[Binding, Scope(Feature = "C++ holds a value whose kind is known when the program runs")]
public sealed class CppVariantSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-variants-").FullName;
  private string _standard = "";

  private string Out(string file) => Path.Combine(this._folder, "out", file);

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the Visual Basic function \"(.*)\" of any value$")]
  public void TheFunction(string function)
    => File.WriteAllText(Path.Combine(this._folder, "Kinds.bas"), $"Attribute VB_Name = \"Kinds\"\nOption Explicit\n\n{function.Replace(": ", "\n", StringComparison.Ordinal)}\n");

  [When(@"^the function of any value is translated to C\+\+ with ""(.*)"" and compiled with g\+\+$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Kinds.bas", "--from", "visualbasic", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
    this.Compile("-c", "-o", Out("kinds.o"), Out("kinds.cpp"));
  }

  [Then("^its header contains \"(.*)\"$")]
  public void HeaderContains(string text) => Assert.That(File.ReadAllText(this.Out("kinds.hpp")), Does.Contain(text));

  [Then("^it gives the kind \"([^\"]*)\" and the value (\\S+) for \"(.*)\"$")]
  public void Gives(string kind, string value, string argument)
    => Assert.That(this.Run($"const auto given = kinds::added({argument});\n  std::cout << (given.tag() == {kind}) << ' ' << given.as<{kind}>();"), Is.EqualTo($"1 {value}"));

  [Then("^the kind it gives for \"(.*)\" is \"([^\"]*)\"$")]
  public void GivesTheKind(string argument, string kind)
    => Assert.That(this.Run($"std::cout << (kinds::added({argument}).tag() == {kind});"), Is.EqualTo("1"));

  [Then("^reading \"([^\"]*)\" of what it gives for \"(.*)\" throws std::bad_cast$")]
  public void ReadingThrows(string kind, string argument)
    => Assert.That(this.Run($"try {{\n    std::cout << kinds::added({argument}).as<{kind}>();\n  }} catch (const std::bad_cast&) {{\n    std::cout << \"bad_cast\";\n  }}"), Is.EqualTo("bad_cast"));

  /// <summary>What a program prints whose <c>main</c> has these statements.</summary>
  private string Run(string statements) {
    var program = Path.Combine(this._folder, "main");
    File.WriteAllText(this.Out("main.cpp"), $"#include \"kinds.hpp\"\n#include <iostream>\n#include <typeinfo>\n\nusing kinds::PlyVariant;\n\nint main() {{\n  {statements}\n}}\n");
    this.Compile("-o", program, this.Out("main.cpp"), this.Out("kinds.o"));
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That(run.ExitCode, Is.Zero, run.StandardError);
    return run.StandardOutput;
  }

  private void Compile(params string[] arguments) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", .. arguments], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
  }

}
