using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The loops of <c>tests/features/lang/cpp/be-cpp-list-take.feature</c> (#3610): <c>polypiler translate</c>
/// from C#, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ takes a range of elements from a list in one call")]
public sealed class CppListTakeSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-takes-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "lists.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the taking class with \"(.*)\"$")]
  public void TheClass(string function)
    => File.WriteAllText(Path.Combine(this._folder, "Lists.cs"), $"using System;\nusing System.Collections.Generic;\n\npublic static class Lists {{\n  public {function}\n}}\n");

  [When(@"^the taking class is translated to C\+\+ for ""(.*)"" and compiled with g\+\+$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Lists.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the taking C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^the taking C\+\+ does not contain ""(.*)""$")]
  public void DoesNotContain(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then("^the taking program prints \"(.*)\" for (-?\\d+) and (-?\\d+)$")]
  public void Prints(string text, int from, int to) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"lists.hpp\"\n#include <iostream>\n\nint main() {{\n  std::vector<std::int32_t> data{{1, 2, 3, 4}};\n  for (int value : lists::f(data, {from}, {to}))\n    std::cout << value << ' ';\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-O2", "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput.TrimEnd()), Is.EqualTo((0, text)));
  }

}
