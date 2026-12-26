using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The modules of <c>tests/features/lang/cpp/be-cpp-function-values.feature</c> (#3580): <c>polypiler translate</c>
/// from JavaScript, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ calls a function value as a function")]
public sealed class CppFunctionValueSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-calling-").FullName;
  private string _standard = "-std=c++20";

  private string Source => Path.Combine(this._folder, "out", "calling.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the calling module \"(.*)\"$")]
  public void TheModule(string source) => File.WriteAllText(Path.Combine(this._folder, "calling.js"), source + "\n");

  [When(@"^the calling module is translated to C\+\+ with ""(.*)""$")]
  public void Translate(string options) {
    if (options.StartsWith("--profile ", StringComparison.Ordinal))
      this._standard = options.Replace("--profile cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, ["translate", "calling.js", "--from", "javascript", "--to", "cpp", "--output", "out", .. options.Split(' ')]);
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the calling C\+\+ does not contain '(.*)'$")]
  public void ContainsNo(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then(@"^the calling C\+\+ contains '(.*)'$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^""f"" of the calling C\+\+ gives (-?\d+) for (-?\d+) and (-?\d+) for (-?\d+)$")]
  public void Gives(int first, int of, int second, int other) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"calling.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << calling::f({of}) << ' ' << calling::f({other});\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, $"{first} {second}")));
  }

}
