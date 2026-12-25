using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-regex-test.feature</c> (#3207): <c>polypiler translate</c>
/// from JavaScript, the build with every warning an error - on Linux with the sanitizers of addresses and
/// undefined behaviour as well - and the run.
/// </summary>
[Binding, Scope(Feature = "C++ backend: tests of regular expressions")]
public sealed class CppRegexTestSteps : IDisposable {

  private const string Script = """
    /** @param {string} s @returns {boolean} */
    export function hexOrEmpty(s) { return /^[0-9A-Fa-f]*$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function hex(s) { return /^[0-9A-Fa-f]+$/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function letter(s) { return /[A-Za-z]/.test(s); }

    /** @param {string} s @returns {boolean} */
    export function pairs(s) { return /^(?:[0-9a-f]{2})+$/i.test(s); }
    """;

  /// <summary>A C++ literal and what node gave for it from the four functions of <see cref="Script"/>, 1 for a match.</summary>
  private static readonly (string Text, string Matches)[] _texts = [
    ("\"\"", "1000"), ("\"00ffAA\"", "1111"), ("\"00fg\"", "0010"), ("\"12 34\"", "0000"),
    ("\"\\351\"", "0000"), ("\"--z\"", "0010"), ("\"0a1\"", "1110"), ("\"a\\n\"", "0010")
  ];

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-regex-test-").FullName;
  private string _script = "";
  private string _profile = "";
  private (int ExitCode, string Stdout, string Stderr) _translated;

  public void Dispose() => Directory.Delete(this._folder, true);

  private string Output => Path.Combine(this._folder, "out");

  [Given("^the JavaScript functions that test regular expressions$")]
  public void TheScript() => this._script = Script;

  [Given("^the JavaScript source \"(.*)\" of a string s$")]
  public void TheSource(string source) => this._script = "/** @param {string} s @returns {boolean} */\n" + source + "\n";

  [When("^(?:they are|it is) translated to C\\+\\+ for \"(.*)\"$")]
  public void Translate(string profile) {
    this._profile = profile;
    var file = Path.Combine(this._folder, "patterns.js");
    File.WriteAllText(file, this._script);
    this._translated = CppAcceptanceTests.RunPolypiler("translate", file, "--from", "javascript", "--to", "cpp", "--profile", profile, "--output", this.Output);
  }

  [Then("^the program g\\+\\+ builds of them prints what node gave$")]
  public void PrintsWhatNodeGave() {
    Assert.That(this._translated.ExitCode, Is.Zero, this._translated.Stderr);
    var compiler = CppAcceptanceTests.FindCppCompiler();
    if (compiler is null)
      Assert.Ignore("No g++/clang++ compiler on PATH.");

    var driver = Path.Combine(this.Output, "driver.cpp");
    File.WriteAllText(driver, $$"""
      #include "patterns.hpp"
      #include <cstdio>
      int main() {
        for (const std::string& text : { {{string.Join(", ", _texts.Select(entry => $"std::string({entry.Text})"))}} })
          std::printf("%d%d%d%d\n", patterns::hex_or_empty(text), patterns::hex(text), patterns::letter(text), patterns::pairs(text));
      }
      """);
    var program = Path.Combine(this.Output, OperatingSystem.IsWindows() ? "patterns.exe" : "patterns");
    string[] sanitizers = OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : [];
    var built = CppAcceptanceTests.RunProcess(compiler!, this.Output, [
      "-std=" + this._profile["cpp/".Length..].Replace("cpp", "c++", StringComparison.Ordinal), "-Wall", "-Wextra", "-Werror", "-O2", .. sanitizers,
      "-o", program, Path.Combine(this.Output, "patterns.cpp"), driver
    ]);
    Assert.That(built.ExitCode, Is.Zero, built.Stderr);
    var run = CppAcceptanceTests.RunProcess(program, this.Output);
    Assert.That(run.ExitCode, Is.Zero, run.Stderr);
    Assert.That(run.Stdout.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(_texts.Select(entry => entry.Matches)));
  }

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) {
    Assert.That(this._translated.ExitCode, Is.Not.Zero);
    Assert.That(this._translated.Stderr, Does.Contain(code));
    Assert.That(Directory.Exists(this.Output) && Directory.EnumerateFiles(this.Output, "*.cpp").Any(), Is.False);
  }

}
