using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-operand-order.feature</c> (#3262): <c>polypiler translate</c>
/// from JavaScript, the build with every warning an error, and the run; the values are those node 22 prints for the same source.
/// </summary>
[Binding, Scope(Feature = "The operands of a C++ expression are evaluated in the order of the source")]
public sealed class CppOperandOrderSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-operand-order-").FullName;

  public void Dispose() => Directory.Delete(this._folder, true);

  private string Translated => Path.Combine(this._folder, "out", "source.cpp");

  private string Run(params string[] command) {
    var run = new ProcessRunner().Run(command, TimeSpan.FromMinutes(2));
    Assert.That(run.ExitCode, Is.Zero, run.StandardError);
    return run.StandardOutput.Trim();
  }

  [Given("^a JavaScript class that counts its calls and returns \"(.*)\"$")]
  public void TheClass(string expression) => File.WriteAllText(Path.Combine(this._folder, "source.mjs"), $$"""
    /** @param {number} a @param {number} b @returns {number} */
    export function weigh(a, b) { return a * 10 + b; }
    export class Source {
      constructor() { /** @type {number} */ this.at = 0; }
      /** @returns {number} */
      next() { this.at = this.at + 1; return this.at; }
      /** @returns {number} */
      value() { return {{expression}}; }
    }
    /** @returns {number} */
    export function run() { return new Source().value(); }

    """);

  [When(@"^it is translated to C\+\+(?: and compiled with g\+\+)?$")]
  public void Translate() {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "source.mjs", "--from", "javascript", "--to", "cpp", "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then("^the program prints \"(.*)\", as node 22 does$")]
  public void Prints(string value) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, "#include \"source.hpp\"\n#include <iostream>\n\nint main() { std::cout << source::run(); }\n");
    this.Run("g++", "-std=c++20", "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Translated);
    Assert.That(this.Run(program), Is.EqualTo(value));
  }

  [Then("^the source holds no held operand$")]
  public void HoldsNone() => Assert.That(File.ReadAllText(this.Translated), Does.Contain("weigh(this->at").And.Not.Contain("held"));

}
