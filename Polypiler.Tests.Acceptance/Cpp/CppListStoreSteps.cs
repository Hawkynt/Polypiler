using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The modules of <c>tests/features/lang/cpp/be-cpp-list-stores.feature</c> (#3495): <c>polypiler translate</c>
/// from JavaScript, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ writes an element that is there without a test for an append"), Scope(Feature = "C++ gives every parameter of a list a name of its own"), Scope(Feature = "C++ puts arrays together with one allocation"), Scope(Feature = "C++ converts elements from where they are"), Scope(Feature = "C++ constructs a new array with the value it is filled with"), Scope(Feature = "C++ looks into a slice where its elements are"), Scope(Feature = "C++ computes whole numbers with integers"), Scope(Feature = "C++ steps a variable where its value is used"), Scope(Feature = "C++ casts the object where only a member of it is read"), Scope(Feature = "C++ reads the part of a text it only parses where it is"), Scope(Feature = "C++ parses a number for an integer as one")]
public sealed class CppListStoreSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-stores-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "stores.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the storing module \"(.*)\"$")]
  public void TheModule(string text) => File.WriteAllText(Path.Combine(this._folder, "stores.js"), text);

  [When(@"^the storing module is translated to C\+\+ with ""(.*)"" and compiled with g\+\+$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "stores.js", "--from", "javascript", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the storing C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^the storing C\+\+ has (\d+) ""(.*)""$")]
  public void Has(int count, string text) => Assert.That(Regex.Count(File.ReadAllText(this.Source), Regex.Escape(text)), Is.EqualTo(count));

  [Then(@"^""f"" of the storing C\+\+ gives (-?\d+) for (-?\d+) and (-?\d+) for (-?\d+)$")]
  public void Gives(int first, int one, int second, int other) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    File.WriteAllText(main, $"#include \"stores.hpp\"\n#include <iostream>\n\nint main() {{\n  std::cout << stores::f({one}) << ' ' << stores::f({other});\n}}\n");
    // g++ 16 takes the vector of a loop with a counter of 32 bits, inlined at -O2, for a pointer that did not come from new.
    var built = new ProcessRunner().Run(["g++", this._standard, "-O2", "-Wall", "-Wextra", "-Werror", "-Wno-free-nonheap-object", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput), Is.EqualTo((0, $"{first} {second}")));
  }

}
