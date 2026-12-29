using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The loops of <c>tests/features/lang/cpp/be-cpp-block-fronts.feature</c> (#3749): <c>polypiler translate</c>
/// from C#, the text of the C++, the build with every warning an error and the run.
/// </summary>
[Binding, Scope(Feature = "C++ reads a buffer from an offset while blocks are taken from its front")]
public sealed class CppFrontSteps : IDisposable {

  private const string Class = """
    using System;
    using System.Collections.Generic;

    public sealed class Blocks {
      private readonly List<int> _buffer = new List<int>();
      private int _sum;

      public int Total() => this._sum;

      public int Left() => this._buffer.Count;

      public void Feed(int[] data) { BODY }

      private static List<int> Take(List<int> l, int c) {
        int n = l.Count;
        int i = Math.Min(0, n);
        int k = Math.Min(Math.Max(c, 0), n - i);
        var r = new List<int>();
        while (k > 0) { r.Add(l[i]); l.RemoveAt(i); k--; }
        return r;
      }
    }
    """;

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-fronts-").FullName;
  private string _standard = "";

  private string Source => Path.Combine(this._folder, "out", "blocks_module.cpp");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the blocks class with the body \"(.*)\"$")]
  public void TheClass(string body) => File.WriteAllText(Path.Combine(this._folder, "Blocks.cs"), Class.Replace("BODY", body, StringComparison.Ordinal));

  [When(@"^the blocks class is translated to C\+\+ for ""(.*)"" and compiled with g\+\+$")]
  public void Translate(string profile) {
    this._standard = profile.Replace("cpp/cpp", "-std=c++", StringComparison.Ordinal);
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Blocks.cs", "--from", "csharp", "--to", "cpp", "--profile", profile, "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then(@"^the blocks C\+\+ contains ""(.*)""$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(this.Source), Does.Contain(text));

  [Then(@"^the blocks C\+\+ does not contain ""(.*)""$")]
  public void DoesNotContain(string text) => Assert.That(File.ReadAllText(this.Source), Does.Not.Contain(text));

  [Then("^the blocks program prints \"(.*)\" for \"(.*)\"$")]
  public void Prints(string text, string data) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var (main, program) = (Path.Combine(this._folder, "out", "main.cpp"), Path.Combine(this._folder, "main"));
    var values = "{" + data + "}";
    File.WriteAllText(main, $$"""
      #include "blocks_module.hpp"
      #include <exception>
      #include <iostream>
      #include <memory>

      int main() {
        const auto blocks = std::make_shared<blocks_module::Blocks>();
        const char* end = "";
        try {
          blocks->feed({{values}});
        } catch (const std::exception&) {
          end = " threw";
        }
        std::cout << blocks->total() << ' ' << blocks->left() << end;
      }
      """);
    var built = new ProcessRunner().Run(["g++", this._standard, "-O2", "-Wall", "-Wextra", "-Werror", "-o", program, main, this.Source], TimeSpan.FromMinutes(2));
    Assert.That(built.ExitCode, Is.Zero, built.StandardError);
    var run = new ProcessRunner().Run([program], TimeSpan.FromMinutes(1));
    Assert.That((run.ExitCode, run.StandardOutput.TrimEnd()), Is.EqualTo((0, text)));
  }

}
