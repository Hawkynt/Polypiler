using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Rust;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>
/// The steps of <c>tests/features/optimize/opt-integral-float-backends.feature</c> (#2673): JavaScript
/// through <c>translate</c> to C#, Rust and Perl, the text of the translation, and the translation run
/// by the C# compiler, cargo and perl against the floats of the source.
/// </summary>
[Binding, Scope(Feature = "O0030 in the C#, Rust and Perl backends")]
public sealed class IntegralFloatBackendsSteps {

  /// <summary>The table the source indexes.</summary>
  private static readonly int[] _table = [3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 3, 2];

  /// <summary>The arguments of the runs.</summary>
  private static readonly int[] _arguments = [.. Enumerable.Range(-3, 44)];

  private string _source = "";
  private string _target = "";
  private string _work = "";
  private string _output = "";
  private string _text = "";

  [AfterScenario]
  public void DeleteWork() {
    if (this._work.Length > 0)
      Directory.Delete(this._work, true);
  }

  [Given("^the JavaScript$")]
  public void TheJavaScript(string source) => this._source = source;

  [When("^it is translated to (csharp|rust|perl)$")]
  public void Translated(string target) {
    this._target = target;
    this._work = Directory.CreateTempSubdirectory("polypiler-o0030-").FullName;
    var input = Path.Combine(this._work, "idx.mjs");
    File.WriteAllText(input, this._source);
    this._output = Path.Combine(this._work, "out");
    using var printed = new StringWriter();
    using var error = new StringWriter();
    var status = Program.Run(["translate", input, "--from", "javascript", "--to", target, "--output", this._output], printed, error);
    Assert.That(status, Is.EqualTo((int)ExitCode.Success), error.ToString());
    var file = target switch {
      "csharp" => Path.Combine(this._output, "idx.cs"),
      "rust" => Path.Combine(this._output, "src", "idx.rs"),
      _ => Path.Combine(this._output, "lib", "Idx.pm")
    };
    this._text = File.ReadAllText(file);
  }

  [Then(@"^the index is computed by the integer copy a\$integral$")]
  public void ByTheCopy() {
    var (declaration, call) = this._target switch {
      "csharp" => ("private static int a_integral(long i)", "T[a_integral("),
      "rust" => ("fn a_integral(i: i64) -> i32", "T[a_integral("),
      _ => ("sub _a_integral {", "_a_integral(($i + 9))")
    };
    Assert.That(this._text, Does.Contain(declaration).And.Contain(call), this._text);
  }

  [Then("^no float-to-int conversion is emitted for it$")]
  public void NoConversion() {
    var conversions = this._target switch {
      "csharp" => new[] { "T[checked((int)", "(double)i" },
      "rust" => ["ply_f2i_trap", "as f64 + 9"],
      _ => ["_ply_f2i", "+ 9.0"]
    };
    Assert.That(conversions.Where(this._text.Contains), Is.Empty, this._text);
  }

  [Then("^the translation runs and returns the original's value for i from -3 to 40$")]
  public async Task Runs() {
    var expected = _arguments.Select(Original).ToList();
    var actual = this._target switch {
      "csharp" => this.CSharp(),
      "rust" => await this.Rust(expected),
      _ => this.Perl()
    };
    Assert.That(actual, Is.EqualTo(expected), this._text);
  }

  [Then("^p of g stays a double$")]
  public void StaysADouble() => Assert.That(this._text, Does.Contain("var p = (double)x % 17.0;"), this._text);

  /// <summary><c>f(i)</c> as the source computes it, in doubles.</summary>
  private static int Original(int i) => _table[(int)(((i + 9.0) * 13.0 + 16.0) % 17.0)];

  private List<int> CSharp() {
    var built = GeneratedCSharp.Compile(this._text, checkOverflow: true);
    return [.. _arguments.Select(i => (int)built.Method("f").Invoke(null, [i])!)];
  }

  /// <summary>A test of the crate that asserts every value, run by cargo at the toolchain of the lock.</summary>
  private async Task<List<int>> Rust(IReadOnlyList<int> expected) {
    var files = Directory.EnumerateFiles(this._output, "*", SearchOption.AllDirectories)
      .Where(path => !path.EndsWith(".json", StringComparison.Ordinal))
      .ToDictionary(path => Path.GetRelativePath(this._output, path).Replace('\\', '/'), path => (ReadOnlyMemory<byte>)File.ReadAllBytes(path), StringComparer.Ordinal);
    files["tests/run.rs"] = Encoding.UTF8.GetBytes($$"""
      #[test]
      fn runs() {
          let expected: [i32; {{expected.Count}}] = [{{string.Join(", ", expected)}}];
          for (k, i) in ({{_arguments[0]}}..={{_arguments[^1]}}).enumerate() {
              assert_eq!(idx::idx::f(i), expected[k], "f({})", i);
          }
      }
      """);
    var report = await RustRun.Runner(OverflowChecks.Panic).RunTestsAsync(files);
    Assert.That(report.Diagnostics, Is.Empty, report.Output);
    Assert.That(report.Tests, Is.EqualTo(new[] { ("runs", RustTestOutcome.Passed) }), report.Output);
    return [.. expected];
  }

  private List<int> Perl() {
    var start = new ProcessStartInfo("perl", ["-I" + Path.Combine(this._output, "lib"), "-Mwarnings=FATAL,all", "-MIdx",
      "-e", $"print join(',', map {{ Idx::f($_) }} {_arguments[0]}..{_arguments[^1]}), \"\\n\""]) {
      RedirectStandardOutput = true, RedirectStandardError = true
    };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error);
    return [.. output.Trim().Split(',').Select(value => int.Parse(value, CultureInfo.InvariantCulture))];
  }

}
