using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-radix.feature</c> (#3266): <c>polypiler translate</c>
/// from C#, the build with every warning an error and the run. The expected texts are .NET's.
/// </summary>
[Binding, Scope(Feature = "C++ writes an integer in a radix as the source does")]
public sealed class CppRadixSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-radix-").FullName;
  private string _standard = "";
  private int _exitCode;
  private string _output = "";

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the C# text '(.*)'$")]
  public void TheText(string text) => File.WriteAllText(Path.Combine(this._folder, "Texts.cs"),
    $"using System;\nusing System.Globalization;\npublic static class Texts {{\n  public static string Of(int x) => {text.Replace("\")", "\", CultureInfo.InvariantCulture)", StringComparison.Ordinal)};\n}}\n");

  [When(@"^it is translated to C\+\+ for ""(.*)""(?: and compiled with g\+\+)?$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    (this._exitCode, this._output) = Toolchain.RunPolypiler(this._folder, "translate", "Texts.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
  }

  [Then("^the program prints \"(.*)\" for (-?\\d+)$")]
  public void Prints(string text, int value) {
    Assert.That(this._exitCode, Is.Zero, this._output);
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"texts.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << texts::of({value});\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, Path.Combine(this._folder, "out", "texts.cpp")], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, text)));
  }

  [Then("^the translation is refused with \"(.*)\"$")]
  public void Refused(string code) {
    Assert.That(this._exitCode, Is.Not.Zero, this._output);
    Assert.That(this._output, Does.Contain(code));
  }

}
