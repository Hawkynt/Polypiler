using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The classes of <c>be-cpp-view-owners.feature</c> (#3870), <c>be-cpp-view-calls.feature</c> (#3884),
/// <c>be-cpp-owning-memory.feature</c> (#3894), <c>be-cpp-replaced-operands.feature</c> (#3998), <c>be-cpp-clamp.feature</c> (#3871), <c>be-cpp-wide-text.feature</c> (#4078) and <c>be-cpp-unread.feature</c> (#3872, #4422): <c>polypiler translate</c> from C#, its refusals, the text of the C++, the
/// build with every warning an error and the run.
/// </summary>
[Binding]
[Scope(Feature = "C++ keeps the array a view is made of")]
[Scope(Feature = "C++ keeps the array of a view across a call")]
[Scope(Feature = "C++ keeps the array of a memory")]
[Scope(Feature = "C++ passes the array an operand named in its turn")]
[Scope(Feature = "C++ clamps and rounds to digits")]
[Scope(Feature = "C++ keeps every UTF-16 code unit of a string")]
[Scope(Feature = "C++ compiles without a warning where a variable is never read")]
public sealed class CppKeptSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-kept-").FullName;
  private string _standard = "";
  private string _refusal = "";

  private string Source => Path.Combine(this._folder, "out", "kept.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  private (int ExitCode, string Output) Translate(string profile)
    => Toolchain.RunPolypiler(this._folder, ["translate", "Kept.cs", "--from", "csharp", "--to", "cpp", "--output", "out", "--profile", profile]);

  [Given("^the kept class \"(.*)\"$")]
  public void TheClass(string members) => File.WriteAllText(Path.Combine(this._folder, "Kept.cs"), $"using System;\npublic static class Kept {{ {members} }}\n");

  [When(@"^the kept class is translated to C\+\+ with ""--profile cpp/cpp(\d+)""$")]
  public void IsTranslated(string year) {
    this._standard = "-std=c++" + year;
    var (exitCode, output) = this.Translate("cpp/cpp" + year);
    Assert.That(exitCode, Is.Zero, output);
  }

  [When(@"^the kept class is refused by C\+\+$")]
  public void IsRefused() {
    (var exitCode, this._refusal) = this.Translate("cpp/cpp20");
    Assert.That(exitCode, Is.Not.Zero, this._refusal);
    Assert.That(File.Exists(this.Source), Is.False);
  }

  [Then("^the refusal names \"(.*)\" and \"(.*)\"$")]
  public void Names(string code, string construct) => Assert.That(this._refusal, Does.Contain(code).And.Contain(construct));

  [Then(@"^the kept C\+\+ does not contain '(.*)'$")]
  public void ContainsNo(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then(@"^the kept C\+\+ contains '(.*)'$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^""F"" of the kept C\+\+ gives (-?\d+) for (\d+) and (-?\d+) for (\d+)$")]
  public void Gives(int first, int of, int second, int other) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"kept.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << kept::f({of}) << ' ' << kept::f({other});\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, $"{first} {second}")));
  }

  [Then(@"^clang\+\+ takes the kept C\+\+ without a warning$")]
  public void IsTakenByClang() {
    new RequiresToolchainAttribute("clang").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var built = new ProcessRunner().Run(["clang++", this._standard, "-Wall", "-Wextra", "-Werror", "-fsyntax-only", this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
  }

}
