using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The modules of <c>tests/features/lang/cpp/be-cpp-string-literals.feature</c> (#3464): <c>polypiler translate</c>
/// from JavaScript, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ writes a text as a literal where a string is expected")]
public sealed class CppLiteralSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-literal-").FullName;
  private string _standard = "-std=c++20";

  private string Source => Path.Combine(this._folder, "out", "literal.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the literal module \"(.*)\"$")]
  public void TheModule(string source) => File.WriteAllText(Path.Combine(this._folder, "literal.js"), source + "\n");

  [When(@"^the literal module is translated to C\+\+ with ""(.*)""$")]
  public void Translate(string options) {
    if (options.StartsWith("--profile ", StringComparison.Ordinal))
      this._standard = options.Replace("--profile cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, ["translate", "literal.js", "--from", "javascript", "--to", "cpp", "--output", "out", .. options.Split(' ')]);
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the literal C\+\+ does not contain '(.*)'$")]
  public void ContainsNo(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then(@"^the literal C\+\+ contains '(.*)'$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^""f"" of the literal C\+\+ gives (-?\d+) for (-?\d+) and (-?\d+) for (-?\d+)$")]
  public void Gives(int first, int of, int second, int other) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"literal.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << literal::f({of}) << ' ' << literal::f({other});\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, $"{first} {second}")));
  }

}
