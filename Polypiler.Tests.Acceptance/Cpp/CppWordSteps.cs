using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The modules of <c>tests/features/lang/cpp/be-cpp-words.feature</c> (#3626, #3748, #4006): <c>polypiler translate</c>
/// from JavaScript, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ computes the 64-bit words of BigInt in std::uint64_t")]
public sealed class CppWordSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-words-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "words.cpp");

  /// <summary>The header, which declares the fields and the methods of the classes, and the source.</summary>
  private string Text => File.ReadAllText(Path.ChangeExtension(this.Source, ".hpp")) + File.ReadAllText(this.Source);

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the word module \"(.*)\"$")]
  public void TheModule(string text) => File.WriteAllText(Path.Combine(this._folder, "words.js"), text);

  [When(@"^the word module is translated to C\+\+ with ""--profile (cpp/cpp\d\d)(.*)""$")]
  public void Translate(string profile, string more) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var options = more.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, ["translate", "words.js", "--from", "javascript", "--to", "cpp", "--profile", profile, .. options, "--output", "out"]);
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the word C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(this.Text, Does.Contain(text));

  [Then(@"^the word C\+\+ does not contain ""(.*)""$")]
  public void ContainsNot(string text) => Assert.That(this.Text, Does.Not.Contain(text));

  [Then(@"^""f"" of the word C\+\+ gives (-?\d+) for (-?\d+) and (-?\d+) for (-?\d+)$")]
  public void Gives(int first, int one, int second, int other) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"words.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << words::f({one}) << ' ' << words::f({other});\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-O2", "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, $"{first} {second}")));
  }

}
