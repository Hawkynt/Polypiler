using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The modules of <c>tests/features/lang/cpp/be-cpp-changed-walks.feature</c> (#4932, #4936): <c>polypiler translate</c> from
/// C# and JavaScript, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ walks a collection its loop body changes as the source does")]
public sealed class CppChangedWalkSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-walks-").FullName;
  private string _file = "";
  private string _standard = "";
  private (int ExitCode, string Output) _translated;

  private string Text {
    get {
      Assert.That(this._translated.ExitCode, Is.Zero, this._translated.Output);
      return File.ReadAllText(Path.Combine(this._folder, "out", "walks.cpp"));
    }
  }

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the walking C# class body \"(.*)\"$")]
  public void TheClass(string members) => this.Write("walks.cs", $"using System;\nusing System.Collections.Generic;\n\npublic static class Walks {{\n  {members}\n}}\n");

  [Given("^the walking JavaScript module \"(.*)\"$")]
  public void TheModule(string text) => this.Write("walks.js", text);

  [When(@"^the walking module is translated to C\+\+ for ""cpp/cpp(\d\d)""$")]
  public void Translate(string standard) {
    this._standard = "-std=c++" + standard;
    this._translated = Toolchain.RunPolypiler(this._folder, ["translate", this._file, "--from", this._file.EndsWith(".cs", StringComparison.Ordinal) ? "csharp" : "javascript", "--to", "cpp", "--profile", "cpp/cpp" + standard, "--output", "out"]);
  }

  [Then(@"^the walking C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then(@"^the walking C\+\+ does not contain ""(.*)""$")]
  public void ContainsNot(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then("^the walking translation fails with \"(.*)\" and \"(.*)\"$")]
  public void Fails(string code, string named) {
    Assert.That(this._translated.ExitCode, Is.Not.Zero);
    Assert.That(this._translated.Output, Does.Contain(code).And.Contain(named));
  }

  [Then(@"^""f"" of the walking C\+\+ gives (-?\d+) for (-?\d+)$")]
  public void Gives(int expected, int number) {
    _ = this.Text;
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"walks.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << walks::f({number});\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-O2", "-Wall", "-Wextra", "-Werror", "-o", program, main, Path.Combine(this._folder, "out", "walks.cpp")], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, $"{expected}")));
  }

  private void Write(string file, string text) => File.WriteAllText(Path.Combine(this._folder, this._file = file), text);

}
