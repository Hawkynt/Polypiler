using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-block-values.feature</c> (#3241): <c>polypiler translate</c>
/// from JavaScript, the build with every warning an error, and the run; the values are those node 22 prints for the same source.
/// </summary>
[Binding, Scope(Feature = "A statement inside an expression runs where it stands in C++")]
public sealed class CppBlockValueSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-block-value-").FullName;

  public void Dispose() => Directory.Delete(this._folder, true);

  private string Translated => Path.Combine(this._folder, "out", "source.cpp");

  private string Run(params string[] command) {
    var run = new ProcessRunner().Run(command, TimeSpan.FromMinutes(2));
    Assert.That(run.ExitCode, Is.Zero, run.StandardError);
    return run.StandardOutput.Trim();
  }

  [Given("^a JavaScript function of x that returns \"(.*)\"$")]
  public void TheFunction(string expression) => File.WriteAllText(Path.Combine(this._folder, "source.mjs"), $$"""
    /** @param {number} x @returns {number} */
    export function value(x) { let y = 1; const result = {{expression}}; return result + (y - y); }

    """);

  [When(@"^it is translated to C\+\+(?: and compiled with g\+\+)?$")]
  public void Translate() {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "source.mjs", "--from", "javascript", "--to", "cpp", "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then("^the program prints \"(.*)\" for x = (\\d+), as node 22 does$")]
  public void Prints(string value, int x) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"source.hpp\"\n#include <iostream>\n\nint main() {{ std::cout << source::value({x}); }}\n");
    this.Run("g++", "-std=c++20", "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Translated);
    Assert.That(this.Run(program), Is.EqualTo(value));
  }

  [Then("^the source holds no lambda$")]
  public void HoldsNone() => Assert.That(File.ReadAllText(this.Translated), Does.Contain("x = 7").And.Not.Contain("[&]"));

}
