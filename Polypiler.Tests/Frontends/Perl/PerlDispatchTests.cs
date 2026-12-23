using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// #1889: a method call on a scalar of any kind dispatches by the class of the object it holds, among the
/// file's classes, and dies with perl's message where no method answers. Expected values and messages are
/// perl 5's for the same code.
/// </summary>
[TestFixture]
public sealed class PerlDispatchTests {

  private const string Classes =
    "package Box; sub new { my ($c, $x) = @_; return bless { x => $x }, $c; } sub get { my ($s) = @_; return $s->{x}; }\n"
    + "package SubBox; our @ISA = ('Box'); sub doubled { my ($s) = @_; return 2 * $s->get(); }\n"
    + "package Sq; sub new { my ($c, $x) = @_; return bless { x => $x }, $c; } sub area { my ($s) = @_; return $s->{x} * $s->{x}; }\n"
    + "package Dbl; sub new { my ($c, $x) = @_; return bless { x => $x }, $c; } sub area { my ($s) = @_; return 2 * $s->{x}; }\n"
    + "package main;\n"
    + "sub _area { my ($s) = @_; return $s->area(); }\n"
    + "sub _get { my ($s) = @_; return $s->get(); }\n";

  private const string Callers =
    "sub f { return _area(Sq->new(3)) + _area(Dbl->new(4)); }\n"
    + "sub g { return _get(SubBox->new(5)) + _get(Box->new(1)); }\n"
    + "sub n { return _area(5); }\n"
    + "sub u { return _get(undef); }\n"
    + "sub e { return _get(''); }\n"
    + "sub w { return _area(Box->new(1)); }\n";

  private static IrModule Import() {
    var result = PerlFrontend.Import("dispatch.pl", Classes + Callers + "1;\n", new PerlImportOptions { Contracts = "f.return: i32\ng.return: i32\n" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>Callers that also pass no object leave the receiver a scalar of any kind, which dispatches by the class it holds: 9 + 8, and 5 + 1 through the inherited get.</summary>
  [Test]
  public void TheObjectsClassPicksTheMethod() {
    var module = Import();
    Assert.That((IrInterpreter.Call(module, "f", []), IrInterpreter.Call(module, "g", [])), Is.EqualTo((17, 6)));
  }

  /// <summary>A value no method answers dies as perl dies.</summary>
  [TestCase("n", "Can't locate object method \"area\" via package \"5\" (perhaps you forgot to load \"5\"?)")]
  [TestCase("u", "Can't call method \"get\" on an undefined value")]
  [TestCase("e", "Can't call method \"get\" without a package or object reference")]
  [TestCase("w", "Can't locate object method \"area\" via package \"Box\"")]
  public void AValueNoMethodAnswers_DiesAsPerlDoes(string function, string message) {
    var thrown = Assert.Throws<IrException>(() => IrInterpreter.Call(Import(), function, []))!;
    Assert.That(thrown.Message, Is.EqualTo(message));
  }

  /// <summary>The C# of the dispatch compiles and picks the same methods.</summary>
  [Test]
  public void TheDispatchInCSharp_PicksTheSameMethods() {
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(Import())[0].Content);
    Assert.That((compiled.Method("f").Invoke(null, []), compiled.Method("g").Invoke(null, [])), Is.EqualTo((17, 6)));
  }

  /// <summary>A method no class of the file has is refused when the file is translated.</summary>
  [Test]
  public void AMethodNoClassHas_IsRefused() {
    var result = PerlFrontend.Import("dispatch.pl", Classes + "sub nope { my ($s) = @_; return $s->nope(); }\n1;\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1740" }));
  }

  /// <summary>A sub others may call keeps an original whose receiver dispatches; the file's calls go to its copy.</summary>
  [Test]
  public void ThePublicOriginal_Dispatches() {
    var result = PerlFrontend.Import("dispatch.pl", Classes + "sub twice { my ($b) = @_; return 2 * $b->get(); }\nsub f { return twice(Box->new(21)); }\n1;\n",
      new PerlImportOptions { Contracts = "f.return: i32\n" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(result.Module!.Functions.Single(function => function.Name == "twice").Parameters[0].Type, Is.EqualTo(IrType.Variant));
    Assert.That(IrInterpreter.Call(result.Module, "f", []), Is.EqualTo(42));
  }

  /// <summary>moose.pl, whose public call_role calls role methods on its parameter, translates.</summary>
  [Test]
  public void MoosePl_Translates() {
    var path = System.IO.Path.Combine(PerlTypingGoldenTests.Folder, "moose.pl");
    var result = PerlFrontend.Import("moose.pl", System.IO.File.ReadAllText(path));
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
  }

  /// <summary>
  /// A Moose class made immutable, whose method implements a role, is a sealed C# class: the method is no
  /// new virtual member there (CS0549), and the role call through the receiver its caller types runs.
  /// </summary>
  [Test]
  public void AnImmutableMooseClassWithARole_CompilesInCSharp() {
    var result = PerlFrontend.Import("role.pl", "package R; use Moose::Role; requires 'v';\npackage C; use Moose; with 'R'; sub v { my ($s) = @_; return 3; }\n__PACKAGE__->meta->make_immutable;\n"
      + "package main;\nsub _f { my ($r) = @_; return $r->v(); }\nsub f { return _f(C->new()); }\n1;\n", new PerlImportOptions { Contracts = "f.return: i32\n" });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(result.Module!)[0].Content);
    Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(3));
  }

}
