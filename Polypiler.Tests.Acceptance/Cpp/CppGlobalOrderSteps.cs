using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>The steps of <c>tests/features/lang/cpp/be-cpp-global-order.feature</c> (#3048): <c>polypiler translate</c>, then the pinned g++ with every warning an error.</summary>
[Binding, Scope(Feature = "A global of C++ is made by a function of the file")]
public sealed class CppGlobalOrderSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-global-order-").FullName;
  private string _standard = "";

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the JavaScript table \"(.*)\" of a private function make that counts squares$")]
  public void TheTable(string table) => File.WriteAllText(Path.Combine(this._folder, "squares.js"), $$"""
    {{table}}
    /** @param {int32} count @returns {uint8[]} */
    function make(count) {
      const squares = new Uint8Array(count);
      for (let i = 0; i < count; ++i)
        squares[i] = i * i;
      return squares;
    }
    /** @param {int32} i @returns {int32} */
    export function at(i) { return table[i]; }
    """);

  [When(@"^it is translated to C\+\+ for ""(.*)""$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "squares.js", "--from", "javascript", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^g\+\+ builds it and the program prints ""(.*)""$")]
  public void Prints(string values) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, "#include \"squares.hpp\"\n#include <iostream>\n\nint main() {\n  std::cout << squares::at(0) << ' ' << squares::at(1) << ' ' << squares::at(2) << ' ' << squares::at(3);\n}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, Path.Combine(this._folder, "out", "squares.cpp")], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, values)));
  }

  [Then("^the header does not name \"(.*)\"$")]
  public void HeaderDoesNotName(string name) => Assert.That(File.ReadAllText(Path.Combine(this._folder, "out", "squares.hpp")), Does.Contain(" at(").And.Not.Contain(name));

}
