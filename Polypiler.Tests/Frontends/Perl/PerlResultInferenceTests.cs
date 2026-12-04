using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>Subs without a result contract that return references take the reference's type, proven from their returns (#1595).</summary>
[TestFixture]
public sealed class PerlResultInferenceTests {

  /// <summary>What a sub's proven result is: an array, a list or a map of 32-bit integers keyed by strings.</summary>
  public enum Proven { Array, List, Map }

  /// <summary>A result contract that may be absent: of a map, as <c>nullable(T)</c> or <c>optional&lt;T&gt;</c>, or of an array.</summary>
  public enum Absent { NullableMap, OptionalMap, NullableArray }

  private static PerlImportResult Import(string source, string contracts = "")
    => PerlFrontend.Import("refs.pl", source, new PerlImportOptions { Contracts = contracts });

  private static IrType ResultOf(PerlImportResult result, string name) {
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!.Functions.Single(function => function.Name == name).ReturnType;
  }

  [TestCase("sub make { return [10, 20]; }", Proven.Array)]
  [TestCase("sub make { [10, 20] }", Proven.Array)]
  [TestCase("sub make { my ($n) = @_; if ($n) { return [1]; } return [2, 3]; }", Proven.Array)]
  [TestCase("sub make { my @a = (1, 2); return \\@a; }", Proven.List)]
  [TestCase("sub make { my ($n) = @_; return if $n < 0; my @a = (1); return \\@a; }", Proven.List)]
  [TestCase("sub make { my %m = (k => 42); return \\%m; }", Proven.Map)]
  public void EveryReturnOfOneReferenceTypeGivesThatType(string sub, Proven proven) {
    var type = ResultOf(Import(sub), "make");
    Assert.That(type.ToString(), Is.EqualTo(proven switch {
      Proven.Array => IrType.Array(IrType.I32).ToString(),
      Proven.List => IrType.List(IrType.I32).ToString(),
      _ => "map<str, i32, insertion>"
    }));
  }

  [Test]
  public void ACallerSeesTheProvenTypeEvenWhenItIsLoweredFirst() {
    var result = Import("sub a_caller { my $r = make(); return scalar(@$r); }\nsub make { return [10, 20, 30]; }", "a_caller.return: i32\n");
    Assert.That(ResultOf(result, "make"), Is.EqualTo(IrType.Array(IrType.I32)));
    Assert.That(IrInterpreter.Call(result.Module!, "a_caller", []), Is.EqualTo(3));
  }

  [Test]
  public void AReturnOfNothingIsUndefInAnArrayReference() {
    var result = Import("sub make { my ($n) = @_; return if $n < 0; return [7]; }", "make.n: i32\n");
    Assert.That(ResultOf(result, "make"), Is.EqualTo(IrType.Array(IrType.I32)));
    Assert.That(IrInterpreter.Call(result.Module!, "make", [-1]), Is.Null);
  }

  /// <summary>A map has no <c>null</c>: a return of nothing beside one makes the result an optional map, none for the bare return (#1756).</summary>
  [Test]
  public void AReturnOfNothingBesideAMapMakesTheResultAnOptionalMap() {
    var result = Import("sub make { my ($n) = @_; return if $n < 0; my %m = (a => 1); return \\%m; }", "make.n: i32\n");
    var map = IrType.Map(IrType.String, IrType.I32, MapOrder.Insertion);
    Assert.That(ResultOf(result, "make"), Is.EqualTo(IrType.Optional(map)));
    Assert.That(IrInterpreter.Call(result.Module!, "make", [-1]), Is.Null);
    Assert.That(IrInterpreter.Call(result.Module!, "make", [1]), Is.Not.Null);
  }

  /// <summary>A caller tests the optional map with <c>defined</c> and reads a key of it (#1756).</summary>
  [TestCase(-1, -1)]
  [TestCase(1, 1)]
  public void ACallerReadsTheOptionalMap(int n, int expected) {
    var result = Import("sub f { my ($n) = @_; return if $n < 0; my %m = (a => 1); return \\%m; }\nsub g { my ($n) = @_; my $m = f($n); return defined($m) ? $m->{a} : -1; }",
      "f.n: i32\ng.n: i32\ng.return: i32\n");
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    Assert.That(IrInterpreter.Call(result.Module!, "g", [n]), Is.EqualTo(expected));
  }

  /// <summary><c>nullable(T)</c> and <c>optional&lt;T&gt;</c> of a map are an optional map; of an array, the array that may be null (#1756).</summary>
  [TestCase(Absent.NullableMap, true)]
  [TestCase(Absent.OptionalMap, true)]
  [TestCase(Absent.NullableArray, false)]
  public void AnAbsentContractOfAMapIsAnOptionalMap(Absent absent, bool optional) {
    var contract = absent switch {
      Absent.NullableMap => "nullable(map<str,i32>)",
      Absent.OptionalMap => "optional<map<str,i32>>",
      _ => "nullable(seq<i32>)"
    };
    var result = Import("sub make { return; }", $"make.return: {contract}\n");
    Assert.That(ResultOf(result, "make").IsOptional, Is.EqualTo(optional));
    Assert.That(IrInterpreter.Call(result.Module!, "make", []), Is.Null);
  }

  [TestCase("sub make { my ($n) = @_; return [1] if $n; return 1; }")]
  [TestCase("sub make { my ($n) = @_; return [1] if $n; my @a = (2); return \\@a; }")]
  public void ReturnsThatShareNoReferenceTypeLeaveTheResultAScalar(string sub) {
    var result = Import(sub);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY1702" }));
    Assert.That(result.Diagnostics.Single().Message, Does.Contain("to a scalar"));
  }

  [Test]
  public void AResultContractIsKeptOverTheProof() {
    var result = Import("sub make { my @a = (1, 2); return \\@a; }", "make.return: seq<i32>\n");
    Assert.That(result.Diagnostics.Single().Message, Does.Contain("to i32[]"));
  }

  [Test]
  public void ASubWhoseProofIsRefusedIsRefusedOnce() {
    var result = Import("sub make { goto FOO; return [1]; }");
    Assert.That(result.Diagnostics, Has.Exactly(1).Items);
  }

  [Test]
  public void ScalarResultsAreNotProvenAndStayScalarsOfAnyKind()
    => Assert.That(ResultOf(Import("sub make { my ($n) = @_; return $n + 1; }"), "make").IsVariant, Is.True);

}
