using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The classes of <c>tests/features/lang/cpp/be-cpp-read-views.feature</c> (#3563): <c>polypiler translate</c> from C#,
/// the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ reads an array through a read-only view")]
public sealed class CppReadViewSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-viewing-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "viewing.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the viewing class \"(.*)\"$")]
  public void TheClass(string members) => File.WriteAllText(Path.Combine(this._folder, "Viewing.cs"), $"using System;\npublic static class Viewing {{ {members} }}\n");

  [When(@"^the viewing class is translated to C\+\+ with ""--profile cpp/cpp(\d+)""$")]
  public void Translate(string year) {
    this._standard = "-std=c++" + year;
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, ["translate", "Viewing.cs", "--from", "csharp", "--to", "cpp", "--output", "out", "--profile", "cpp/cpp" + year]);
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the viewing C\+\+ does not contain '(.*)'$")]
  public void ContainsNo(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then(@"^the viewing C\+\+ contains '(.*)'$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^""F"" of the viewing C\+\+ gives (\d+) for (\d+) and (\d+) for (\d+)$")]
  public void Gives(int first, int of, int second, int other) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"viewing.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << viewing::f({of}) << ' ' << viewing::f({other});\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, $"{first} {second}")));
  }

}
