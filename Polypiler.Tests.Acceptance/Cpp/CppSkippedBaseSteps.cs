using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>The steps of <c>tests/features/lang/cpp/be-cpp-skipped-base.feature</c> (#3228): <c>polypiler translate</c>, then the pinned g++ with every warning an error.</summary>
[Binding, Scope(Feature = "A C++ class made of an object literal runs no constructor of its base class")]
public sealed class CppSkippedBaseSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-skipped-base-").FullName;

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the JavaScript class \"(.*)\" made with \"(.*)\" beside the literal \"(.*)\"$")]
  public void TheClass(string constructor, string arguments, string literal) => File.WriteAllText(Path.Combine(this._folder, "parts.js"), $$"""
    let made = 0;
    export class Part {
      {{constructor}}
    }
    export class Holder {
      constructor() {
        /** @type {Part[]} */
        this.parts = [new Part({{arguments}}), {{literal}}];
      }
      /** @returns {number} */
      sum() {
        let total = made * 1000;
        for (const part of this.parts)
          total = total + part.size * 10 + part.seen;
        return total;
      }
    }
    /** @returns {number} */
    export function run() { return new Holder().sum(); }
    """);

  [When("^it is translated to C\\+\\+(?: and compiled with g\\+\\+)?$")]
  public void Translate() {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "parts.js", "--from", "javascript", "--to", "cpp", "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then("^the program prints (\\d+)$")]
  public void Prints(string value) {
    var built = this.Build("std::cout << parts::run();");
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([Path.Combine(this._folder, "main")], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, value)));
  }

  [Then("^g\\+\\+ refuses a caller that makes a Part without arguments$")]
  public void RefusesTheCaller() {
    // The same file without the call builds, so the call is what is refused.
    var built = this.Build("std::cout << sizeof(parts::Part);");
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var refused = this.Build("parts::Part part;");
    Assert.That(refused.ExitCode, Is.Not.Zero);
    Assert.That(refused.StandardError, Does.Contain("Part()"));
  }

  private ProcessResult Build(string statement) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var main = Path.Combine(this._folder, "out", "main.cpp");
    File.WriteAllText(main, $"#include \"parts.hpp\"\n#include <iostream>\n\nint main() {{\n  {statement}\n}}\n");
    return new ProcessRunner().Run(["g++", "-std=c++20", "-Wall", "-Wextra", "-Werror", "-o", Path.Combine(this._folder, "main"), main, Path.Combine(this._folder, "out", "parts.cpp")], TimeSpan.FromMinutes(2));
  }

}
