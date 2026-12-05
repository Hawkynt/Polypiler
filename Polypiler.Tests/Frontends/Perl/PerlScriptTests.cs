using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #1900: the top-level code of a Perl script runs, in its order, as the module's function <c>main</c>,
/// and <c>print</c> and <c>say</c> write to the standard streams. Every expected output is what perl 5
/// writes for the same script.
/// </summary>
[TestFixture]
public sealed class PerlScriptTests {

  private static IrModule Import(string source) {
    var result = PerlFrontend.Import("script.pl", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static string[] Codes(string source)
    => [.. PerlFrontend.Import("script.pl", source).Diagnostics.Select(diagnostic => diagnostic.Code)];

  private static FixedHost Run(IrModule module, string function = "main") {
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(module, host).Call(function);
    return host;
  }

  private static string Printed(string source) => Run(Import(source)).Output;

  /// <summary>A script writes what perl writes.</summary>
  [TestCase("print \"Door $_ is open\\n\" for 1 .. 3;\n", "Door 1 is open\nDoor 2 is open\nDoor 3 is open\n", TestName = "A script of top-level code only")]
  [TestCase("sub sq { my ($n) = @_; return $n * $n; }\nmy $x = sq(3);\nprint \"x=$x\\n\";\nprint sq(4), \"\\n\";\n", "x=9\n16\n", TestName = "A script with subs runs its top level in order")]
  [TestCase("use feature 'say';\nsay 1, 2;\n", "12\n", TestName = "say ends the line")]
  [TestCase("my @a = (1, 2);\nprint @a, \"\\n\";\n", "12\n", TestName = "An array item writes its elements")]
  [TestCase("print 1/3, \" \", 1e21, \" \", 0.1 + 0.2, \"\\n\";\n", "0.333333333333333 1e+21 0.3\n", TestName = "Numbers as perl prints them")]
  [TestCase("my $u;\nprint \"x\", $u, \"|\";\n", "x|", TestName = "undef writes nothing")]
  [TestCase("my @l = (\"t\\n\", \"u\\n\");\nfor (@l) { print; }\n", "t\nu\n", TestName = "print without items writes the topic")]
  [TestCase("use feature 'say';\nfor (1 .. 2) { say; }\n", "1\n2\n", TestName = "say without items writes the topic and a line")]
  [TestCase("sub f { print \"in f\\n\"; }\nf();\nf();\n", "in f\nin f\n", TestName = "print in a sub")]
  [TestCase("print \"a\";\nprint \"b\", \"\\n\";\nprint \"c\" . \"\\n\";\n", "ab\nc\n", TestName = "Lines and open text")]
  [TestCase("sub show { my ($n) = @_; print \"n=$n\\n\" }\nmy $r = show(2);\nprint \"r=$r\\n\";\n", "n=2\nr=1\n", TestName = "print as the last statement of a sub gives 1")]
  [TestCase("print STDOUT \"o\\n\";\n", "o\n", TestName = "STDOUT named")]
  [TestCase("print(\"p\", \"\\n\");\n", "p\n", TestName = "print with parentheses")]
  [TestCase("print((\"a\", \"b\"), \"\\n\");\n", "ab\n", TestName = "A list among the items")]
  [TestCase("my $x = 1;\n", "", TestName = "A script that writes nothing")]
  public void AScript_WritesWhatPerlWrites(string source, string expected)
    => Assert.That(Printed(source), Is.EqualTo(expected));

  /// <summary>
  /// No top-level statement is dropped: what perl runs, main runs, and what main cannot run is refused.
  /// Before #1900 a top-level call such as <c>f(4);</c> vanished from the translation.
  /// </summary>
  [TestCase("sub f { print \"f\\n\"; return 1; }\nf(4);\n", "f\n", TestName = "A call of a sub, whose value is dropped")]
  [TestCase("sub f { print \"f\\n\"; return 1; }\nmy $x = f();\n", "f\n", TestName = "A declaration whose value a sub computes")]
  [TestCase("sub has { print \"h\\n\"; return 1; }\nhas();\n", "h\n", TestName = "A sub of the file named as a Moose directive")]
  [TestCase("sub f { print \"f\\n\"; return 1; }\nf() if 1;\n", "f\n", TestName = "A statement with a modifier")]
  [TestCase("sub f { print \"f\\n\"; return 1; }\nif (1) { f(); }\n", "f\n", TestName = "A compound statement")]
  public void NoTopLevelStatement_IsDropped(string source, string expected)
    => Assert.That(Printed(source), Is.EqualTo(expected));

  /// <summary>An empty phase block runs nothing.</summary>
  [Test]
  public void AnEmptyPhaseBlock_RunsNothing()
    => Assert.That(Printed("END { }\nprint \"m\\n\";\n"), Is.EqualTo("m\n"));

  /// <summary>A Test::More file runs its other statements in order, and its messages write as Test::More writes them.</summary>
  [Test]
  public void ATestFile_RunsEveryStatement() {
    var result = PerlFrontend.Import("t.pl", "use Test::More;\nsub f { print \"f\\n\"; return 3; }\nmy $x = f();\nis($x, 3, 'three');\nnote('n');\ndiag(\"a\\nb\\n\");\ndone_testing();\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    var host = Run(result.Module!, "test_t");
    Assert.That((host.Output, host.Error), Is.EqualTo(("f\n# n\n", "# a\n# b\n")));
  }

  /// <summary>STDERR is standard error.</summary>
  [Test]
  public void Stderr_IsStandardError() {
    var host = Run(Import("use feature 'say';\nprint STDOUT \"o\\n\";\nprint STDERR \"e\\n\";\nsay STDERR 'f';\n"));
    Assert.That((host.Output, host.Error), Is.EqualTo(("o\n", "e\nf\n")));
  }

  /// <summary>A sub of the file named main keeps its name, and the program body is main_.</summary>
  [Test]
  public void ASubNamedMain_LeavesTheBodyMain_() {
    var module = Import("sub main { print \"m\\n\"; }\nmain();\n");
    Assert.That(module.Functions.Select(function => function.Name), Does.Contain("main").And.Contain("main_"));
    Assert.That(Run(module, "main_").Output, Is.EqualTo("m\n"));
  }

  /// <summary>Subs and declarations alone make no program: nothing runs, as before.</summary>
  [TestCase("sub f { return 1; }\n1;\n")]
  [TestCase("package P;\nour @EXPORT_OK = ('f');\nour $VERSION = '1.0';\nsub f { return 1; }\n1;\n")]
  [TestCase("package P;\nmy %_pin;\nsub new { my ($c) = @_; return bless \\(my $o), $c; }\n1;\n")]
  [TestCase("package P;\n@ISA = ('Exporter');\n$VERSION = 2;\nsub f { return 1; }\n1;\n")]
  public void DeclarationsAlone_MakeNoMain(string source)
    => Assert.That(Import(source).Functions.Select(function => function.Name), Has.None.EqualTo("main"));

  /// <summary>The body is public, takes nothing and returns nothing.</summary>
  [Test]
  public void TheBody_IsAPublicFunctionOfNothing() {
    var main = Import("print \"a\\n\";\n").Functions.Single(function => function.Name == "main");
    Assert.That((main.IsPublic, main.Parameters.Count, main.ReturnType), Is.EqualTo((true, 0, IrType.Void)));
  }

  /// <summary>A line is the IR's line write, which every target has; open text is the host's write.</summary>
  [Test]
  public void ALine_IsAWriteLine_OpenTextTheHostsWrite() {
    var body = Import("print \"a\\n\";\nprint \"b\";\n").Functions.Single(function => function.Name == "main").Body.Statements;
    Assert.That(body[0], Is.TypeOf<IrWriteLine>());
    Assert.That(body[1], Is.TypeOf<IrExprStmt>().And.Property("Expression").TypeOf<IrHost>());
  }

  /// <summary>The C# of a script writes its lines through the console; run, it writes what perl writes.</summary>
  [Test, NonParallelizable]
  public void TheCSharpOfAScript_WritesWhatPerlWrites() {
    var module = Import("sub sq { my ($n) = @_; return $n * $n; }\nmy $x = sq(3);\nprint \"x=$x\\n\";\nprint sq(4), \"\\n\";\nprint 1/3, \" \", 0.1 + 0.2, \"\\n\";\n");
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
    var previous = Console.Out;
    try {
      Console.SetOut(output);
      compiled.Method("main").Invoke(null, []);
    } finally {
      Console.SetOut(previous);
    }
    Assert.That(output.ToString(), Is.EqualTo("x=9\n16\n0.333333333333333 0.3\n"));
  }

  /// <summary>The JavaScript of a script writes its lines and its open text to the process's standard output.</summary>
  [Test]
  public void TheJavaScriptOfAScript_WritesToTheProcess() {
    var text = LegalizedJavaScript.Emit(Import("print \"a\\n\";\nprint \"b\";\n"))[0].Content;
    Assert.That(Regex.Matches(text, @"\$hostWrite\(process\.stdout, ").Count, Is.EqualTo(3), text);
  }

  /// <summary>What stays outside the subset is refused.</summary>
  [TestCase("open(my $fh, '>', 'x');\nprint $fh 'a';\n", "PLY1730", TestName = "A top-level open")]
  [TestCase("sub f { my ($fh) = @_; print $fh 'a'; }\nf(1);\n", "PLY1702", TestName = "print to a file handle")]
  [TestCase("sub f { my ($fh) = @_; print {$fh} 'a'; }\nf(1);\n", "PLY1702", TestName = "print to a block handle")]
  [TestCase("$, = ' ';\nprint 1, 2;\n", "PLY1702", TestName = "The output field separator assigned")]
  [TestCase("$\\ = \"\\n\";\nprint 1, 2;\n", "PLY1702", TestName = "The output record separator assigned")]
  [TestCase("my $n = 1;\nsub f { return $n; }\nprint f(), \"\\n\";\n", "PLY1702", TestName = "A top-level lexical a sub reads")]
  [TestCase("sub f { return print('a') || 0; }\nf();\n", "PLY1702", TestName = "print as a value")]
  [TestCase("package P;\nsub v { print \"v\\n\"; return 1; }\nour @EXPORT_OK = (v());\n", "PLY1702", TestName = "An export list a sub computes runs, which a package variable cannot yet")]
  public void OutsideTheSubset_IsRefused(string source, string code)
    => Assert.That(Codes(source), Is.EqualTo(new[] { code }));

}
