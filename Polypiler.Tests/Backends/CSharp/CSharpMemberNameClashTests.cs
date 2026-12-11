using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.CSharp;

/// <summary>
/// #1897: a field and a method of one class that the frontend gives one name get two C# names - the
/// method keeps the source's, the field takes a suffix - and a private field nothing reads is not
/// declared, so the C# compiles with warnings as errors (CS0102, CS1656, CS0414). Expected values are
/// perl 5's for the same code.
/// </summary>
[TestFixture]
public sealed class CSharpMemberNameClashTests {

  private const string InsideOut =
    "package BoxQual; use strict; use warnings; use Scalar::Util ();\n"
    + "my %_f_pin;\n"
    + "sub new { my ($class, $pin) = @_; my $self = bless \\(my $o), $class; $_f_pin{Scalar::Util::refaddr($self)} = $pin; return $self; }\n"
    + "sub pin { my ($self) = @_; return $_f_pin{Scalar::Util::refaddr($self)}; }\n"
    + "package main;\n";

  private static GeneratedCSharp Compiled(string source, string contracts) {
    var result = PerlFrontend.Import("clash.pl", source + "1;\n", new PerlImportOptions { Contracts = contracts });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(result.Module!)[0].Content);
  }

  /// <summary>The Gherkin scenario: moose.pl translates to C# that compiles with warnings as errors.</summary>
  [Test]
  public void MoosePl_CompilesWithWarningsAsErrors() {
    var path = System.IO.Path.Combine(Frontends.Perl.PerlTypingGoldenTests.Folder, "moose.pl");
    var result = PerlFrontend.Import("moose.pl", System.IO.File.ReadAllText(path));
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    var source = LegalizedCSharp.Emit(result.Module!)[0].Content;
    Assert.That(() => GeneratedCSharp.CompileSource(source), Throws.Nothing, source);
  }

  /// <summary>An inside-out field and its accessor share the name pin: BoxQual->new(10)->pin is 10.</summary>
  [Test]
  public void AnInsideOutFieldAndItsAccessor_ShareAName() {
    var compiled = Compiled(InsideOut + "sub f { return BoxQual->new(10)->pin(); }\n", "f.return: i64\n");
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(10L));
  }

  /// <summary>A private hash key nothing reads is not declared, and its value is still evaluated.</summary>
  [Test]
  public void APrivateKeyNothingReads_IsNotDeclared() {
    const string source = "package Box;\n"
      + "sub new { my ($class, $x) = @_; return bless { _noted => ($x = $x + 1), x => $x, _hidden => 1 }, $class; }\n"
      + "sub get_x { my ($self) = @_; return $self->{x}; }\n"
      + "package main;\nsub f { my $b = Box->new(4); return $b->get_x() * 10; }\n";
    var result = PerlFrontend.Import("box.pl", source + "1;\n", new PerlImportOptions { Contracts = "f.return: i64\n" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    var text = LegalizedCSharp.Emit(result.Module!)[0].Content;
    Assert.That(text, Does.Not.Contain("_hidden").And.Not.Contain("_noted"));
    Assert.That(GeneratedCSharp.CompileSource(text).Method("f").Invoke(null, []), Is.EqualTo(50L));
    Assert.That(IrInterpreter.Call(result.Module!, "f", []), Is.EqualTo(50L));
  }

  /// <summary>A field and a method that differ only by the underscore are both kept, and a field named like a method is renamed.</summary>
  [Test]
  public void FieldsThatDifferByTheUnderscore_AreBothKept() {
    const string source = "package P;\n"
      + "sub new { my ($c, $v) = @_; return bless { _x => $v, x => $v + 1 }, $c; }\n"
      + "sub x { my ($s) = @_; return $s->{x} * 10 + $s->{_x}; }\n"
      + "package main;\nsub f { return P->new(2)->x(); }\n";
    var compiled = Compiled(source, "f.return: i64\nP::x.return: i64\n");
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(32L));
  }

}
