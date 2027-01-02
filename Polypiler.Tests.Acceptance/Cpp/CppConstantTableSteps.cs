using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-constant-tables.feature</c> (#3351) and of
/// <c>be-cpp-frame-arrays.feature</c> (#4038): <c>polypiler translate</c> from C#, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ keeps a table that is only read as a constant"), Scope(Feature = "C++ keeps a small array of a function in its frame"), Scope(Feature = "C++ names a row by a reference"),
 Scope(Feature = "C++ passes a row by the reference that names it"), Scope(Feature = "C++ methods of one slot write into the array of the caller"),
 Scope(Feature = "C++ keeps the fields and the base class of an exception class"), Scope(Feature = "C++ selects the clause of the source for every exception"),
 Scope(Feature = "C++ throws the exception of a finally block"), Scope(Feature = "C++ tests no index against a length that is known"),
 Scope(Feature = "C++ reads what a function computes of a byte from a constant table"),
 Scope(Feature = "C++ exchanges two values with std::swap"), Scope(Feature = "C++ makes a new array with the value the next statement fills it with"),
 Scope(Feature = "C++ reads and writes an element whose index is proven by its subscript"), Scope(Feature = "C++ divides by a constant with its operator"),
 Scope(Feature = "C++ names a constant of an enumeration by its member"),
 Scope(Feature = "C++ keeps an array whose length is a named constant in its frame"), Scope(Feature = "C++ proves ranges with the constants of the module"),
 Scope(Feature = "C++ gives a local function that calls itself to itself"), Scope(Feature = "C++ chooses between two functions of one type"), Scope(Feature = "C++ compares an unsigned length as it is"), Scope(Feature = "C++ constructs an array whose length is never negative"),
 Scope(Feature = "C++ casts a number that fits its integer behind two comparisons"), Scope(Feature = "C++ compares records and numbers as .NET does"),
 Scope(Feature = "C++ tests the type of an object without counting a reference"), Scope(Feature = "C++ passes and returns an array by value beside one that may be missing"),
 Scope(Feature = "C++ moves an array that is given away for the last time"), Scope(Feature = "C++ moves an array out of a variable that gets another one next"),
 Scope(Feature = "C++ moves the half a round keeps"), Scope(Feature = "C++ reads and writes a number in a buffer with one access"),
 Scope(Feature = "C++ ends a section of a switch once"), Scope(Feature = "C++ reads a word a function makes of consecutive bytes with one load"),
  Scope(Feature = "C++ writes a local function that is only called as a closure of its own type"), Scope(Feature = "C++ captures a variable nothing writes again by value"),
  Scope(Feature = "C++ calls a function value that is never null without a test"),
  Scope(Feature = "C++ keeps an object that never leaves its function in the frame")]
public sealed class CppConstantTableSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-tables-").FullName;
  private string _standard = "";
  private (string File, string Language) _translated = ("Tables.cs", "csharp");

  private string Source => Path.Combine(this._folder, "out", "tables.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the C# class body \"(.*)\"$")]
  public void TheClass(string body) => File.WriteAllText(Path.Combine(this._folder, "Tables.cs"), $"public static class Tables {{\n  {body}\n}}\n");

  [Given("^the JavaScript module of tables \"(.*)\"$")]
  public void TheModule(string text) {
    this._translated = ("Tables.js", "javascript");
    File.WriteAllText(Path.Combine(this._folder, "Tables.js"), text + "\n");
  }

  [When(@"^it is translated to C\+\+ for ""(.*)"" and compiled with g\+\+$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", this._translated.File, "--from", this._translated.Language, "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^the C\+\+ does not contain ""(.*)""$")]
  public void DoesNotContain(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then(@"^the C\+\+ has (\d+) ""(.*)""$")]
  public void Counts(int count, string text) => Assert.That(File.ReadAllText(this.Source).Split(text), Has.Length.EqualTo(count + 1));

  [Then(@"^the C\+\+ header contains ""(.*)""$")]
  public void HeaderContains(string text) => Assert.That(File.ReadAllText(Path.ChangeExtension(this.Source, ".hpp")), Does.Contain(text));

  [Then(@"^the C\+\+ header does not contain ""(.*)""$")]
  public void HeaderDoesNotContain(string text) => Assert.That(File.ReadAllText(Path.ChangeExtension(this.Source, ".hpp")), Does.Not.Contain(text));

  [Then("^the program prints \"(.*)\" for (-?\\d+)$")]
  public void Prints(string text, int index) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"tables.hpp\"\n#include <iostream>\n#include <stdexcept>\n\nint main() {{\n  try {{\n    std::cout << tables::f({index});\n  }} catch (const std::out_of_range&) {{\n    std::cout << \"out of range\";\n  }}\n}}\n");
    var built = new ProcessRunner().Run(["g++", this._standard, "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, text)));
  }

}
