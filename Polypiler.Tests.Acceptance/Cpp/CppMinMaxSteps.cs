using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-min-max.feature</c> (#3229): <c>polypiler translate</c>
/// from C#, the build with every warning an error and the run. The expected numbers are .NET's.
/// </summary>
[Binding, Scope(Feature = "The smaller and the larger of a 64-bit value and a constant compile in C++")]
public sealed class CppMinMaxSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-min-max-").FullName;
  private string _standard = "";

  public void Dispose() => Directory.Delete(this._folder, true);

  private string Source => Path.Combine(this._folder, "out", "limits.cpp");

  [Given("^the C# clamp \"(.*)\"$")]
  public void TheMethod(string method) => File.WriteAllText(Path.Combine(this._folder, "Limits.cs"), $"using System;\npublic static class Limits {{\n  {method}\n}}\n");

  [When(@"^it is translated to C\+\+ for ""(.*)""(?: and compiled with g\+\+)?$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Limits.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then("^the program prints \"(.*)\" for -9223372036854775808, -1, 1, 255 and 9223372036854775807$")]
  public void Prints(string values) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, """
      #include "limits.hpp"
      #include <iostream>
      #include <limits>

      int main() {
        using Limits = std::numeric_limits<std::int64_t>;
        std::cout << limits::clamp(Limits::min()) << ' ' << limits::clamp(-1) << ' ' << limits::clamp(1) << ' ' << limits::clamp(255) << ' ' << limits::clamp(Limits::max());
      }
      """);
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, values)));
  }

  [Then("^the source holds \"(.*)\" and not \"(.*)\"$")]
  public void Holds(string text, string other) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text).And.Not.Contain(other));

}
