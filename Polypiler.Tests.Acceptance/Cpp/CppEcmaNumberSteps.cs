using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/lang/cpp/be-cpp-ecma-numbers.feature</c> (#3204): <c>polypiler translate</c>
/// from JavaScript, the build with every warning an error - on Linux with the sanitizer of undefined
/// behaviour as well - and the run.
/// </summary>
[Binding, Scope(Feature = "C++ backend: ECMA-262 number conversions")]
public sealed class CppEcmaNumberSteps : IDisposable {

  private const string Script = """
    /** @param {number} x @returns {number} */
    export function int32(x) { return x | 0; }

    /** @param {number} x @returns {number} */
    export function uint32(x) { return x >>> 0; }

    /** @param {number} x @returns {number} */
    export function round(x) { return Math.round(x); }

    /** @param {string} s @returns {number} */
    export function parse(s) { return parseInt(s); }

    /** @param {string} s @returns {number} */
    export function hex(s) { return parseInt(s, 16); }

    /** @param {string} s @returns {number} */
    export function real(s) { return parseFloat(s); }

    /** @param {string} s @returns {number} */
    export function whole(s) { return Number(s); }
    """;

  /// <summary>A call in C++ and the text node gives for the value, the sign of a zero included.</summary>
  private static readonly (string Call, string Value)[] _calls = [
    ("int32(2147483648.0)", "-2147483648"), ("int32(-2147483649.0)", "2147483647"), ("int32(4294967297.9)", "1"),
    ("int32(9223372036854775808.0)", "0"), ("int32(9223372036854777856.0)", "2048"), ("int32(1.7976931348623157e308)", "0"),
    ("int32(NAN)", "0"), ("int32(-INFINITY)", "0"), ("uint32(-1.0)", "4294967295"), ("uint32(-9223372036854777856.0)", "4294965248"),
    ("round(2.5)", "3"), ("round(-2.5)", "-2"), ("round(-0.2)", "-0"), ("round(0.49999999999999994)", "0"),
    ("parse(\"-42abc\")", "-42"), ("parse(\"0xfF\")", "255"), ("parse(\" \\t\\n7\")", "7"), ("parse(\"9007199254740993\")", "9007199254740992"),
    ("parse(\"\")", "nan"), ("hex(\"FFffFFff\")", "4294967295"), ("hex(\"20000000000003\")", "9007199254740996"), ("hex(\"g\")", "nan"),
    ("real(\" 1.5e3px\")", "1500"), ("real(\"px\")", "nan"), ("whole(\" 1.5e3 \")", "1500"), ("whole(\"0b101\")", "5"), ("whole(\"1.5e3px\")", "nan"), ("whole(\"\")", "0")
  ];

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-cpp-ecma-numbers-").FullName;
  private string _script = "";
  private string _profile = "";
  private (int ExitCode, string Stdout, string Stderr) _translated;

  public void Dispose() => Directory.Delete(this._folder, true);

  private string Output => Path.Combine(this._folder, "out");

  [Given("^the JavaScript functions of number conversions$")]
  public void TheScript() => this._script = Script;

  [Given("^the JavaScript source \"(.*)\" of a string s$")]
  public void TheSource(string source) => this._script = "/** @param {string} s @returns {number} */\n" + source + "\n";

  [When("^(?:they are|it is) translated to C\\+\\+ for \"(.*)\"$")]
  public void Translate(string profile) {
    this._profile = profile;
    var file = Path.Combine(this._folder, "numbers.js");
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
      #include "numbers.hpp"
      #include <cmath>
      #include <cstdio>
      static void print(double value) {
        if (std::isnan(value))
          std::puts("nan");
        else
          std::printf("%.0f\n", value);
      }
      int main() {
        {{string.Join("\n  ", _calls.Select(entry => $"print(numbers::{entry.Call});"))}}
      }
      """);
    var program = Path.Combine(this.Output, OperatingSystem.IsWindows() ? "numbers.exe" : "numbers");
    string[] sanitizers = OperatingSystem.IsLinux() ? ["-fsanitize=undefined,float-cast-overflow", "-fno-sanitize-recover=all"] : [];
    var built = CppAcceptanceTests.RunProcess(compiler!, this.Output, [
      "-std=" + this._profile["cpp/".Length..].Replace("cpp", "c++", StringComparison.Ordinal), "-Wall", "-Wextra", "-Werror", "-O2", .. sanitizers,
      "-o", program, Path.Combine(this.Output, "numbers.cpp"), driver
    ]);
    Assert.That(built.ExitCode, Is.Zero, built.Stderr);
    var run = CppAcceptanceTests.RunProcess(program, this.Output);
    Assert.That(run.ExitCode, Is.Zero, run.Stderr);
    Assert.That(run.Stdout.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(_calls.Select(entry => entry.Value)));
  }

  [Then("^it is refused with \"(.*)\"$")]
  public void Refused(string code) {
    Assert.That(this._translated.ExitCode, Is.Not.Zero);
    Assert.That(this._translated.Stderr, Does.Contain(code));
    Assert.That(Directory.Exists(this.Output) && Directory.EnumerateFiles(this.Output, "*.cpp").Any(), Is.False);
  }

}
