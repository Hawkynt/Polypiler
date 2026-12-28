using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The classes of <c>tests/features/lang/cpp/be-cpp-known-references.feature</c> (#3471): <c>polypiler translate</c>
/// from C#, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ tests a reference for null once")]
public sealed class CppKnownReferenceSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-references-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "cells.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the referring class with \"(.*)\"$")]
  public void TheClass(string function)
    => File.WriteAllText(Path.Combine(this._folder, "Cells.cs"), $"using System;\nusing System.Collections.Generic;\n\npublic class Cell {{\n  public int Value;\n  public Cell Next;\n  public Cell(int value, Cell next) {{ Value = value; Next = next; }}\n}}\n\npublic static class Cells {{\n  {function}\n}}\n");

  [When(@"^the referring class is translated to C\+\+ for ""(.*)"" and compiled with g\+\+$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Cells.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the referring C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^the referring C\+\+ does not contain ""(.*)""$")]
  public void DoesNotContain(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then("^the referring program prints \"(.*)\" for (-?\\d+)$")]
  public void Prints(string text, int value) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"cells.hpp\"\n#include <iostream>\n#include <stdexcept>\n\nint main() {{\n  try {{\n    std::cout << cells::f({value});\n  }} catch (const std::runtime_error& error) {{\n    std::cout << error.what();\n  }}\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-O2", "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput.TrimEnd()), Is.EqualTo((0, text)));
  }

}
