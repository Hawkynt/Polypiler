using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The modules of <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c> (#3480) and <c>be-cpp-word-numbers.feature</c> (#4264): <c>polypiler translate</c>
/// from JavaScript, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ computes whole numbers with integers"), Scope(Feature = "C++ holds numbers only words are read of in words")]
public sealed class CppWholeNumberSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-whole-").FullName;
  private string _standard = "-std=c++20";

  private string Source => Path.Combine(this._folder, "out", "whole.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the whole-number module \"(.*)\"$")]
  public void TheModule(string source) => File.WriteAllText(Path.Combine(this._folder, "whole.js"), source + "\n");

  [When(@"^the whole-number module is translated to C\+\+ with ""(.*)""$")]
  public void Translate(string options) {
    if (options.StartsWith("--profile ", StringComparison.Ordinal))
      this._standard = options.Replace("--profile cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, ["translate", "whole.js", "--from", "javascript", "--to", "cpp", "--output", "out", .. options.Split(' ')]);
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the whole-number C\+\+ does not contain ""(.*)""$")]
  public void ContainsNo(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then(@"^the whole-number C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^""f"" of the whole-number C\+\+ gives (-?\d+) for (-?\d+) and (-?\d+) for (-?\d+)$")]
  public void Gives(int first, int of, int second, int other) => Assert.That(this.Run($"std::cout << whole::f({of}) << ' ' << whole::f({other});"), Is.EqualTo($"{first} {second}"));

  [Then(@"^""f"" of the whole-number C\+\+ throws ""(.*)"" for (-?\d+)$")]
  public void Throws(string message, int of)
    => Assert.That(this.Run($"try {{ std::cout << whole::f({of}); }} catch (const std::exception& error) {{ std::cout << error.what(); }}"), Is.EqualTo(message));

  private string Run(string body) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"whole.hpp\"\n#include <exception>\n#include <iostream>\n\nint main() {{\n  {body}\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That(run.ExitCode, Is.Zero, run.StandardError);
    return run.StandardOutput;
  }

}
