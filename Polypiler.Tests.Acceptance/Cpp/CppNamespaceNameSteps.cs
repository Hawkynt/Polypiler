using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>The steps of <c>tests/features/lang/cpp/be-cpp-namespace-names.feature</c> (#3265): <c>polypiler translate</c>, then the pinned g++ with every warning an error.</summary>
[Binding, Scope(Feature = "The namespace of a C++ translation is no name of the C library")]
public sealed class CppNamespaceNameSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-namespace-names-").FullName;
  private string _stem = "";

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^a C# class \"(.*)\" with a function \"Run\" that returns (\\d+)$")]
  public void TheClass(string name, int value) {
    this._stem = name.ToLowerInvariant();
    File.WriteAllText(Path.Combine(this._folder, "source.cs"), $$"""
      public static class {{name}} {
        public static int Run() => {{value}};
      }
      """);
  }

  [When("^it is translated to C\\+\\+(?: and compiled with g\\+\\+)?$")]
  public void Translate() => this.Translate([]);

  [When("^it is translated to C\\+\\+ with the namespace \"(.*)\"$")]
  public void TranslateWithTheNamespace(string name) => this.Translate(["--namespace", name]);

  [Then("^the program compiles and \"(.*)\" gives (\\d+)$")]
  public void CompilesAndGives(string call, int value) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var main = Path.Combine(this._folder, "out", "main.cpp");
    File.WriteAllText(main, $"#include <cstdlib>\n#include <cmath>\n#include \"{this._stem}.hpp\"\n\nint main() {{\n  return {call} == {value} ? 0 : 1;\n}}\n");
    var program = Path.Combine(this._folder, "main");
    var runner = new ProcessRunner();
    var built = runner.Run(["g++", "-std=c++20", "-Wall", "-Wextra", "-Werror", "-o", program, main, Path.Combine(this._folder, "out", this._stem + ".cpp")], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    Assert.That(runner.Run([program], TimeSpan.FromMinutes(1)).ExitCode, Is.Zero);
  }

  [Then("^the namespace is \"(.*)\"$")]
  public void TheNamespaceIs(string name) {
    var header = File.ReadAllText(Path.Combine(this._folder, "out", this._stem + ".hpp"));
    Assert.That(header, Does.Contain($"namespace {name} {{"));
  }

  private void Translate(string[] options) {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, ["translate", "source.cs", "--from", "csharp", "--to", "cpp", "--output", "out", .. options]);
    Assert.That(exitCode, Is.Zero, output);
  }

}
