using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #1896: a Moose class's <c>new</c> reads its arguments as Moose::Object's <c>BUILDARGS</c> does - one hash
/// reference or <c>key =&gt; value</c> pairs, a later key overriding an earlier one, unknown keys ignored - and
/// an attribute no pair names starts with its <c>default</c>, or <c>undef</c> without one. Expected values
/// are Moose's documented behaviour (Moose::Manual::Attributes, Moose::Object), as Moose is not installed
/// with the pinned perl.
/// </summary>
[TestFixture]
public sealed class PerlMooseConstructorTests {

  private const string Item =
    "package Item; use Moose;\n"
    + "has 'n' => (is => 'rw', isa => 'Int', default => 5);\n"
    + "has 'm' => (is => 'rw');\n"
    + "has 'k' => (is => 'rw', isa => 'Int');\n"
    + "has 's' => (is => 'rw', isa => 'Str', default => sub { 'built' });\n"
    + "package main;\n"
    + "our $calls = 0;\n"
    + "sub bump { $calls++; return 9; }\n";

  private static IrModule Import(string body, string contracts = "f.return: i64\n") {
    var result = PerlFrontend.Import("moose.pl", Item + body + "1;\n", new PerlImportOptions { Contracts = contracts });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>The Gherkin scenario: a missing attribute takes its default, in the interpreter and in C#.</summary>
  [Test]
  public void AMissingAttribute_TakesItsDefault() {
    var module = Import("sub f { return Item->new()->n(); }\n");
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(5L));
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(5L));
  }

  /// <summary>Named pairs, the hash reference, unknown keys and a repeated key, each as Moose reads them.</summary>
  [TestCase("Item->new(n => 7)->n()", 7L, TestName = "Every attribute named")]
  [TestCase("Item->new()->n()", 5L, TestName = "One attribute missing, with a default")]
  [TestCase("Item->new(x => 1)->n()", 5L, TestName = "An unknown key is ignored")]
  [TestCase("Item->new({ n => 7 })->n()", 7L, TestName = "One hash reference")]
  [TestCase("Item->new(n => 1, n => 2)->n()", 2L, TestName = "A later key overrides an earlier one")]
  [TestCase("Item->new(k => 3)->k()", 3L, TestName = "An attribute without a default, given")]
  [TestCase("(defined(Item->new()->k()) ? 1 : 0)", 0L, TestName = "An attribute with isa and no default is undef")]
  [TestCase("(defined(Item->new()->m()) ? 1 : 0)", 0L, TestName = "An attribute with no isa and no default is undef")]
  [TestCase("(Item->new()->s() eq 'built' ? 1 : 0)", 1L, TestName = "A default sub that returns a constant")]
  [TestCase("Item->new(x => bump(), n => 2)->n() * 10 + $calls", 21L, TestName = "The value of an unknown key is evaluated")]
  public void TheArguments_AreReadAsMooseReadsThem(string expression, long expected) {
    var module = Import($"sub f {{ return {expression}; }}\n");
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(expected));
  }

  /// <summary>What Moose dies on, and what only the run could decide, is refused when the file is translated.</summary>
  [TestCase("Item->new(1)", "odd number of arguments", TestName = "An odd-sized list")]
  [TestCase("Item->new(n => 1, 2)", "odd number of arguments", TestName = "An odd-sized list of three")]
  [TestCase("Item->new(@ARGV)", "whose length only the run decides", TestName = "A list of run-time length")]
  [TestCase("Item->new($0 => 1)", "key that is not a constant", TestName = "A key that is not a constant")]
  public void WhatMooseRefuses_IsRefused(string call, string message) {
    var result = PerlFrontend.Import("moose.pl", Item + $"sub f {{ my $o = {call}; return 1; }}\n1;\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1740" }));
    Assert.That(result.Diagnostics[0].Message, Does.Contain(message));
  }

  /// <summary>A required attribute no pair names is refused; given, it is set.</summary>
  [Test]
  public void ARequiredAttribute_MustBeGiven() {
    const string required = "package R; use Moose; has 'v' => (is => 'ro', isa => 'Int', required => 1);\npackage main;\n";
    var missing = PerlFrontend.Import("r.pl", required + "sub f { return R->new()->v(); }\n1;\n");
    Assert.That(missing.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1740" }));
    Assert.That(missing.Diagnostics[0].Message, Does.Contain("required attribute 'v'"));
    var given = PerlFrontend.Import("r.pl", required + "sub f { return R->new(v => 4)->v(); }\n1;\n", new PerlImportOptions { Contracts = "f.return: i64\n" });
    Assert.That(given.Diagnostics, Is.Empty, string.Join("\n", given.Diagnostics));
    Assert.That(IrInterpreter.Call(given.Module!, "f", []), Is.EqualTo(4L));
  }

  /// <summary>A default that is code, not a constant, is refused where an attribute is left out.</summary>
  [Test]
  public void ADefaultThatIsCode_IsRefusedWhereItIsNeeded() {
    const string source = "package C; use Moose; has 'v' => (is => 'rw', isa => 'Int', default => sub { my ($s) = @_; return time; });\npackage main;\n";
    Assert.That(PerlFrontend.Import("c.pl", source + "sub f { return C->new(v => 1)->v(); }\n1;\n").Diagnostics, Is.Empty);
    var missing = PerlFrontend.Import("c.pl", source + "sub f { return C->new()->v(); }\n1;\n");
    Assert.That(missing.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1740" }));
    Assert.That(missing.Diagnostics[0].Message, Does.Contain("default of attribute 'v'"));
  }

  /// <summary>moose.pl's RichItem->new(1.0, 'a', 1, 2.0, 'b', 3) names no attribute, so ratio keeps its default 1.5.</summary>
  [Test]
  public void ArgumentsThatNameNoAttribute_AreIgnored() {
    var path = System.IO.Path.Combine(PerlTypingGoldenTests.Folder, "moose.pl");
    var source = System.IO.File.ReadAllText(path).ReplaceLineEndings("\n").Replace("1;\n", "sub ratio_of { return RichItem->new(1.0, 'a', 1, 2.0, 'b', 3)->ratio(); }\n1;\n");
    var result = PerlFrontend.Import("moose.pl", source, new PerlImportOptions { Contracts = "ratio_of.return: f64\n" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrInterpreter.Call(result.Module!, "ratio_of", []), Is.EqualTo(1.5));
  }

}
