using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #1908: no statement of a Perl file is dropped from its translation. The setup of a Test::More file and
/// the code of phase blocks are translated or refused with a diagnostic; other top-level code runs in the
/// script's <c>main</c> (#1900, <see cref="PerlScriptTests"/>).
/// </summary>
[TestFixture]
public sealed class PerlTopLevelTests {

  private static PerlImportResult Import(string source, string file = "top.pl") => PerlFrontend.Import(file, source);

  private static string[] Codes(string source) => [.. Import(source).Diagnostics.Select(diagnostic => diagnostic.Code)];

  /// <summary>Declarations the frontend reads, and statements that compile to no code, are no code.</summary>
  [TestCase("package P;\nour @EXPORT_OK = ('f');\nour $VERSION = '1.0';\nour @ISA = qw(Exporter);\nmy %_pin;\nmy $x;\n1;\nsub f { return 1; }\n")]
  [TestCase("package P;\n@ISA = ('Exporter');\n$VERSION = 2;\nsub f { return 1; }\n1;\n")]
  [TestCase("package C;\nuse Moose;\nhas 'x' => (is => 'rw', isa => 'Int', default => 1);\n__PACKAGE__->meta->make_immutable;\n1;\n")]
  [TestCase("END { }\nsub f { return 1; }\n")]
  public void Declarations_AreNoCode(string source)
    => Assert.That(Import(source).Diagnostics, Is.Empty);

  /// <summary>Code of a phase other than BEGIN would run at its own time: refused, not dropped.</summary>
  [TestCase("END { f(); }\nsub f { return 1; }\n")]
  [TestCase("INIT { f(); }\nsub f { return 1; }\n")]
  [TestCase("CHECK { f(); }\nsub f { return 1; }\n")]
  [TestCase("UNITCHECK { f(); }\nsub f { return 1; }\n")]
  public void APhaseBlockWithCode_IsRefused(string source)
    => Assert.That(Codes(source), Is.EqualTo(new[] { "PLY1730" }));

  /// <summary>A Test::More file runs its setup before the assertion that reads it.</summary>
  [TestCase(3, false)]
  [TestCase(4, true)]
  public void ATestFile_RunsItsSetup(int expected, bool fails) {
    var result = Import($"use Test::More;\nsub f {{ return 3; }}\nmy $x = f();\nis($x, {expected}, 'three');\ndone_testing();\n", "t.pl");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    void Run() => IrInterpreter.InstantiateHosted(result.Module!, new FixedHost([], new Dictionary<string, string>())).Call("test_t");
    if (fails)
      Assert.That(Run, Throws.Exception);
    else
      Assert.That(Run, Throws.Nothing);
  }

  /// <summary>diag and note write as Test::More writes them: every line after "# ", on standard error and standard output.</summary>
  [Test]
  public void DiagAndNote_WriteAsTestMoreDoes() {
    var result = Import("use Test::More;\nok(1);\nnote('n');\ndiag(\"a\\nb\\n\");\ndiag('c', 1);\n", "t.pl");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("test_t");
    Assert.That((host.Output, host.Error), Is.EqualTo(("# n\n", "# a\n# b\n# c1\n")));
  }

  /// <summary>A Test::More call that would check nothing, or check something else, is refused.</summary>
  [TestCase("use Test::More;\nis_deeply([1], [1]);\n", TestName = "is_deeply")]
  [TestCase("use Test::More;\nok(1);\nis(1);\n", TestName = "is without the expected value")]
  [TestCase("use Test::More;\nok();\n", TestName = "ok without a value")]
  [TestCase("use Test::More;\ncmp_ok(1, '<', 2);\n", TestName = "cmp_ok with another operator")]
  [TestCase("use Test::More;\nok(1);\nEND { f(); }\nsub f { return 1; }\n", TestName = "A phase block in a test file")]
  public void ATestMoreCallThatChecksNothing_IsRefused(string source)
    => Assert.That(Codes(source), Is.EqualTo(new[] { "PLY1730" }));

}
