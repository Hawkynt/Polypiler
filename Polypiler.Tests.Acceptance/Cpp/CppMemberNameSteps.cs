using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>The steps of <c>tests/features/lang/cpp/be-cpp-member-names.feature</c> (#3210): <c>polypiler translate</c>, then the pinned g++ with every warning an error.</summary>
[Binding, Scope(Feature = "Members of a C++ class have names of their own")]
public sealed class CppMemberNameSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-member-names-").FullName;

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^a C# class Sum with the field \"(.*)\" that overrides \"Result\\(\\)\" of its base class$")]
  public void TheClass(string field) => File.WriteAllText(Path.Combine(this._folder, "sum.cs"), $$"""
    public abstract class Base {
      public abstract int Result();
    }

    public class Sum : Base {
      private int {{field}};

      public Sum(int start) {
        this.{{field}} = start;
      }

      public override int Result() => this.{{field}} + 2;
    }

    public static class Runner {
      public static int Run() => new Sum(40).Result();
    }
    """);

  [When("^it is translated to C\\+\\+(?: and compiled with g\\+\\+)?$")]
  public void Translate() {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "sum.cs", "--from", "csharp", "--to", "cpp", "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then("^the program compiles and Result\\(\\) gives (\\d+)$")]
  public void CompilesAndGives(int value) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var header = Path.GetFileName(Directory.GetFiles(Path.Combine(this._folder, "out"), "*.hpp")[0]);
    var stem = Path.GetFileNameWithoutExtension(header);
    var main = Path.Combine(this._folder, "out", "main.cpp");
    File.WriteAllText(main, $"#include \"{header}\"\n\nint main() {{\n  return {stem}::run() == {value} ? 0 : 1;\n}}\n");
    var program = Path.Combine(this._folder, "main");
    var runner = new ProcessRunner();
    var built = runner.Run(["g++", "-std=c++20", "-Wall", "-Wextra", "-Werror", "-o", program, main, Path.Combine(this._folder, "out", stem + ".cpp")], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    Assert.That(runner.Run([program], TimeSpan.FromMinutes(1)).ExitCode, Is.Zero);
  }

  [Then("^its field is named \"(.*)\" and no member has a suffix$")]
  public void TheFieldIsNamed(string field) {
    var header = File.ReadAllText(Directory.GetFiles(Path.Combine(this._folder, "out"), "*.hpp")[0]);
    Assert.That(header, Does.Contain($"std::int32_t {field}{{}};").And.Contain("std::int32_t result() override;").And.Not.Contain("_2"));
  }

}
