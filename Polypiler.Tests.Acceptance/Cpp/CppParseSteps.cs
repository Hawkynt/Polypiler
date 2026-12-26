using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-parse.feature</c> (#3423): <c>polypiler translate</c>
/// from C#, one build with every warning an error, and a run per text. The expected texts are .NET's.
/// </summary>
[Binding, Scope(Feature = "C++ reads a number from a text as the source does")]
public sealed class CppParseSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-parse-").FullName;

  private string Program => Path.Combine(this._folder, "main");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the reading C# method \"(.*)\"$")]
  public void TheMethod(string method) => File.WriteAllText(Path.Combine(this._folder, "Texts.cs"),
    $"using System.Globalization;\npublic static class Texts {{\n  {method.Replace("(s)", "(s, CultureInfo.InvariantCulture)", StringComparison.Ordinal).Replace("ToString()", "ToString(CultureInfo.InvariantCulture)", StringComparison.Ordinal)}\n}}\n");

  [When(@"^it is translated to C\+\+ for ""(.*)"" and compiled with g\+\+$")]
  public void TranslateAndCompile(string profile) {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Texts.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var main = Path.Combine(this._folder, "out", "main.cpp");
    File.WriteAllText(main, "#include \"texts.hpp\"\n#include <exception>\n#include <iostream>\n\nint main(int, char** arguments) {\n  try {\n    std::cout << texts::of(arguments[1]);\n  } catch (const std::exception& error) {\n    std::cout << error.what();\n  }\n}\n");
    var standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var built = new ProcessRunner().Run(["g++", standard, "-Wall", "-Wextra", "-Werror", "-o", this.Program, main, Path.Combine(this._folder, "out", "texts.cpp")], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
  }

  [Then("^the program prints \"(.*)\" for \"(.*)\"$")]
  public void Prints(string expected, string text) {
    var run = new ProcessRunner().Run([this.Program, text], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, expected)));
  }

}
