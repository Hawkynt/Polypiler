using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The modules of <c>tests/features/lang/cpp/be-cpp-decided-conditions.feature</c> (#3451): <c>polypiler translate</c>
/// from JavaScript, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ has no condition the types decide")]
public sealed class CppDecidedConditionSteps : IDisposable {

  private const string Constant = @"\b(true|false)\b";

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-decided-").FullName;
  private string _standard = "-std=c++20";

  private string Source => Path.Combine(this._folder, "out", "decided.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the decided module \"(.*)\"$")]
  public void TheModule(string source) => File.WriteAllText(Path.Combine(this._folder, "decided.js"), source + "\n");

  [When(@"^the decided module is translated to C\+\+ with ""(.*)""$")]
  public void Translate(string options) {
    if (options.StartsWith("--profile ", StringComparison.Ordinal))
      this._standard = options.Replace("--profile cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, ["translate", "decided.js", "--from", "javascript", "--to", "cpp", "--output", "out", .. options.Split(' ')]);
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the decided C\+\+ has no constant condition$")]
  public void HasNone() => Assert.That(File.ReadAllText(this.Source), Does.Not.Match(Constant));

  [Then(@"^the decided C\+\+ has a constant condition$")]
  public void HasOne() => Assert.That(File.ReadAllText(this.Source), Does.Match(Constant));

  [Then(@"^the decided C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^the decided C\+\+ does not contain ""(.*)""$")]
  public void ContainsNot(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then(@"^""f"" of the decided C\+\+ gives (-?\d+) for (-?\d+) and (-?\d+) for (-?\d+)$")]
  public void Gives(int first, int of, int second, int other) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"decided.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << decided::f({of}) << ' ' << decided::f({other});\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, $"{first} {second}")));
  }

}
