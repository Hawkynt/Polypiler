using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>The steps of <c>tests/features/lang/cpp/be-cpp-hidden-functions.feature</c> (#3264): <c>polypiler translate</c>, then the pinned g++ with every warning an error.</summary>
[Binding, Scope(Feature = "A C++ call reaches the function the source names")]
public sealed class CppHiddenFunctionSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-hidden-functions-").FullName;

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^a C# method \"(.*)\" that returns (\\d+) more than the static function \"Size\" giving (\\d+)$")]
  public void TheMethod(string method, int more, int size) => File.WriteAllText(Path.Combine(this._folder, "shape.cs"), $$"""
    public class Shape {
      public int {{method}}() => Runner.Size() + {{more}};
    }

    public static class Runner {
      public static int Size() => {{size}};

      public static int Run() => new Shape().{{method}}();
    }
    """);

  [When("^it is translated to C\\+\\+(?: and compiled with g\\+\\+)?$")]
  public void Translate() {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "shape.cs", "--from", "csharp", "--to", "cpp", "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then("^the program compiles and gives (\\d+)$")]
  public void CompilesAndGives(int value) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var stem = this.Stem();
    var main = Path.Combine(this._folder, "out", "main.cpp");
    File.WriteAllText(main, $"#include \"{stem}.hpp\"\n\nint main() {{\n  return {stem}::run() == {value} ? 0 : 1;\n}}\n");
    var program = Path.Combine(this._folder, "main");
    var runner = new ProcessRunner();
    var built = runner.Run(["g++", "-std=c++20", "-Wall", "-Wextra", "-Werror", "-o", program, main, Path.Combine(this._folder, "out", stem + ".cpp")], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    Assert.That(runner.Run([program], TimeSpan.FromMinutes(1)).ExitCode, Is.Zero);
  }

  [Then("^no call in the source is qualified$")]
  public void NoCallIsQualified() {
    var stem = this.Stem();
    var source = File.ReadAllText(Path.Combine(this._folder, "out", stem + ".cpp"));
    Assert.That(source, Does.Contain("size()").And.Not.Contain($"::{stem}::"));
  }

  private string Stem() => Path.GetFileNameWithoutExtension(Directory.GetFiles(Path.Combine(this._folder, "out"), "*.hpp")[0]);

}
