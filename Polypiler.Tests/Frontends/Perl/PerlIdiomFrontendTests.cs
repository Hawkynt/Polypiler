using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// Perl idioms over scalars of any kind (#1789): <c>unpack</c> in scalar context gives the first value of
/// its template, <c>join</c> converts elements of any kind as perl prints them, and a record hash holds
/// scalars of any kind. Expected values are what perl 5 gives for the same code.
/// </summary>
[TestFixture]
public sealed class PerlIdiomFrontendTests {

  private static IrModule Import(string source, string contracts = "") {
    var result = PerlFrontend.Import("idiom.pl", source, new PerlImportOptions { Contracts = contracts });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static string[] Codes(string source, string contracts = "")
    => [.. PerlFrontend.Import("idiom.pl", source, new PerlImportOptions { Contracts = contracts }).Diagnostics.Select(diagnostic => diagnostic.Code)];

  private const string Unpacker = "sub f { my ($s) = @_; my $v = unpack('C*', $s); return defined $v ? $v : -1; }\n";

  /// <summary>The first value a template gives in scalar context, <c>undef</c> (here -1) where the text is shorter than its field.</summary>
  [TestCase("sub g { my $v = unpack('C*', \"AB\"); return defined $v ? $v : -1; }", 65L)]
  [TestCase("sub g { my $v = unpack('C*', \"\"); return defined $v ? $v : -1; }", -1L)]
  [TestCase("sub g { my $v = unpack('C*', \"A\"); return defined $v ? $v : -1; }", 65L)]
  [TestCase("sub g { my $v = unpack('C2', \"AB\"); return defined $v ? $v : -1; }", 65L)]
  [TestCase("sub g { my $v = unpack('n*', \"\\x01\\x02\\x03\"); return defined $v ? $v : -1; }", 258L)]
  [TestCase("sub g { my $v = unpack('n*', \"\\x01\"); return defined $v ? $v : -1; }", -1L)]
  public void UnpackInScalarContext_GivesTheFirstValue(string source, long expected)
    => Assert.That(IrInterpreter.Call(Import(source + "\n1;\n", "g.return: i64\n"), "g", []), Is.EqualTo(expected));

  /// <summary>
  /// #1833: on a byte buffer too, a template in scalar context gives its first value, <c>undef</c> (here -1)
  /// where the buffer is shorter than the field, not the whole buffer.
  /// </summary>
  [TestCase("C*", new byte[] { 5, 7 }, 5L)]
  [TestCase("C*", new byte[] { 9 }, 9L)]
  [TestCase("C*", new byte[0], -1L)]
  [TestCase("C2", new byte[] { 5, 7 }, 5L)]
  [TestCase("c*", new byte[] { 0xFF, 7 }, -1L)]
  [TestCase("n*", new byte[] { 0, 5, 0, 7 }, 5L)]
  [TestCase("n*", new byte[] { 1 }, -1L)]
  [TestCase("v2", new byte[] { 5, 1, 7, 0 }, 261L)]
  [TestCase("N*", new byte[] { 0, 0, 1, 2 }, 258L)]
  public void UnpackInScalarContext_OfAByteBuffer_GivesTheFirstValue(string template, byte[] bytes, long expected) {
    var module = Import($"sub f {{ my ($b) = @_; my $v = unpack('{template}', $b); return defined $v ? $v : -1; }}\n1;\n", "f.b: seq<u8>\nf.return: i64\n");
    Assert.That(IrInterpreter.Call(module, "f", [bytes]), Is.EqualTo(expected));
  }

  /// <summary>The value in scalar context converts to a contract's integer type.</summary>
  [Test]
  public void UnpackInScalarContext_OfAByteBuffer_TakesTheReturnType() {
    var module = Import("sub f { my ($b) = @_; my $n = unpack('C*', $b); return $n; }\n1;\n", "f.b: seq<u8>\nf.return: i32\n");
    Assert.That(IrInterpreter.Call(module, "f", [new byte[] { 5, 7 }]), Is.EqualTo(5));
    var compiled = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content);
    Assert.That((compiled.Method("f").Invoke(null, [new byte[] { 5, 7 }]), compiled.Method("f").Invoke(null, [new byte[] { 9 }])), Is.EqualTo((5, 9)));
  }

  /// <summary>A parameter that holds a text in one call and a number in another, a scalar of any kind, unpacks as its text: 5 is "5", 53.</summary>
  [Test]
  public void UnpackInScalarContext_OfAScalarOfAnyKind_ReadsItsText() {
    var module = Import(Unpacker + "sub g { return f(\"AB\"); }\nsub h { return f(5); }\n1;\n", "g.return: i64\nh.return: i64\n");
    Assert.That((IrInterpreter.Call(module, "g", []), IrInterpreter.Call(module, "h", [])), Is.EqualTo((65L, 53L)));
  }

  /// <summary>Only padding gives no value: the subset still refuses it.</summary>
  [TestCase("sub f { my ($s) = @_; my $v = unpack('x', $s); return $v; }\n1;\n")]
  [TestCase("sub f { my ($s) = @_; my $v = unpack('x2', $s); return $v; }\n1;\n")]
  public void UnpackOfOnlyPadding_IsRefused(string source)
    => Assert.That(Codes(source, "f.s: str\n"), Has.Member("PLY1723"));

  /// <summary>A list context keeps the forms it had: a template of many values is still refused there.</summary>
  [Test]
  public void UnpackOfManyValuesInListContext_IsRefused()
    => Assert.That(Codes("sub f { my ($s) = @_; my @v = unpack('C*', $s); return scalar(@v); }\n1;\n", "f.s: str\n"), Has.Member("PLY1723"));

  private const string Joiner = "sub f { my ($a) = @_; return join(',', @$a); }\n";

  /// <summary>Callers that put scalars of any kind, their parameters, in an array and join it with <c>f</c>.</summary>
  private const string Callers = "sub g { my ($x, $y, $z) = @_; my @l = ($x, $y, $z); return f(\\@l); }\nsub h { my ($x) = @_; my @l = ($x); return f(\\@l); }\n1;\n";

  /// <summary>The scalars of any kind <c>g</c> and <c>h</c> put in an array: a number, a text, a float and <c>undef</c>.</summary>
  private static readonly object?[][] _scalars = [[1L, "x", 2.5], ["a", null, 3L], [7L], [-0.5]];

  /// <summary>The elements of an array of scalars of any kind, each as perl prints it.</summary>
  [TestCase(0, "1,x,2.5")]
  [TestCase(1, "a,,3")]
  [TestCase(2, "7")]
  [TestCase(3, "-0.5")]
  public void JoinOverScalarsOfAnyKind_PrintsEachAsPerlDoes(int index, string expected) {
    var module = Import(Joiner + Callers, "g.return: str\nh.return: str\n");
    var arguments = _scalars[index];
    Assert.That(PerlScalars.Call(module, arguments.Length == 1 ? "h" : "g", arguments), Is.EqualTo(expected));
  }

  /// <summary>The parameter of <c>f</c>, read as <c>@$a</c> only, is an array of scalars of any kind, as bounds.pl reads its own.</summary>
  [Test]
  public void TheJoinedParameter_IsAListOfScalarsOfAnyKind()
    => Assert.That(Import(Joiner + "1;\n").Functions.Single(function => function.Name == "f").Parameters[0].Type, Is.EqualTo(IrType.List(IrType.Variant)));

  /// <summary>An array of integers and one of floats, typed by their contracts, print as perl prints numbers.</summary>
  [Test]
  public void JoinOverTypedNumbers_PrintsThemAsPerlDoes() {
    var integers = Import(Joiner + "1;\n", "f.a: seq<i64>\nf.return: str\n");
    var floats = Import(Joiner + "1;\n", "f.a: seq<f64>\nf.return: str\n");
    Assert.That((IrInterpreter.Call(integers, "f", [new long[] { -1, 0, 12 }]), IrInterpreter.Call(floats, "f", [new[] { 0.5, 3.0, -2.25 }])),
      Is.EqualTo(("-1,0,12", "0.5,3,-2.25")));
  }

  /// <summary>Elements that have no text in the subset, hashes, are still refused.</summary>
  [Test]
  public void JoinOverHashes_IsRefused()
    => Assert.That(Codes("sub f { my %h = (a => 1); my @l = (\\%h); return join(',', @l); }\n1;\n"), Has.Member("PLY1722"));

  /// <summary>The C# of a join over scalars of any kind compiles with warnings as errors and prints what perl prints.</summary>
  [Test]
  public void JoinOverScalarsOfAnyKind_InCSharp_PrintsWhatPerlPrints() {
    var module = Import(Joiner + Callers, "g.return: str\nh.return: str\n");
    Assert.That(GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content).Method("g").Invoke(null, [1L, "x", 2.5]), Is.EqualTo("1,x,2.5"));
  }

  private const string Area = "sub f { my ($w, $h) = @_; my $p = { width => $w, height => $h }; return $p->{width} * $p->{height}; }\n";

  /// <summary>A record hash of scalars of any kind: its fields hold them, and arithmetic on them is perl's.</summary>
  [Test]
  public void ARecordHashOfScalarsOfAnyKind_HoldsThem() {
    var module = Import(Area + "sub g { return f(3, \"4\"); }\nsub h { return f(\"2.5\", 2); }\n1;\n", "g.return: i64\nh.return: f64\n");
    Assert.That((IrInterpreter.Call(module, "g", []), IrInterpreter.Call(module, "h", [])), Is.EqualTo((12L, 5.0)));
  }

  /// <summary>A record of a number and a scalar of any kind keeps the number's type for its field and the variant for the other.</summary>
  [Test]
  public void ARecordOfATypedAndAVariantField_KeepsEachType() {
    var module = Import("sub f { my ($x) = @_; my $p = { n => 1, v => $x }; return $p->{n}; }\nsub g { return f(\"a\") + f(2); }\n1;\n", "g.return: i64\n");
    var record = module.Types.OfType<IrClassType>().Single();
    Assert.That((record.Field("n")!.Type.IsVariant, record.Field("v")!.Type.IsVariant, IrInterpreter.Call(module, "g", [])), Is.EqualTo((false, true, 2L)));
  }

  /// <summary>A store into the variant field of a record boxes the value, and a read gives it back.</summary>
  [Test]
  public void AStoreIntoAVariantField_IsReadBack() {
    var module = Import("sub f { my ($x) = @_; my $p = { v => $x }; $p->{v} = 7; return $p->{v} + 1; }\nsub g { return f(\"a\") + f(2); }\n1;\n", "g.return: i64\n");
    Assert.That(IrInterpreter.Call(module, "g", []), Is.EqualTo(16L));
  }

  /// <summary>The fixtures these idioms held back translate to C# that compiles with warnings as errors.</summary>
  [TestCase("bounds.pl")]
  [TestCase("constructs.pl")]
  [TestCase("types.pl")]
  public void TheFixturesTheyHeldBack_CompileInCSharp(string fixture) {
    var path = System.IO.Path.Combine(PerlTypingGoldenTests.Folder, fixture);
    var module = Import(System.IO.File.ReadAllText(path));
    Assert.That(() => GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content), Throws.Nothing);
  }

  /// <summary>The C# of a record hash of scalars of any kind compiles with warnings as errors and computes perl's product.</summary>
  [Test]
  public void ARecordHashOfScalarsOfAnyKind_InCSharp_ComputesPerlsProduct() {
    var module = Import(Area + "sub g { return f(3, \"4\"); }\n1;\n", "g.return: i64\n");
    Assert.That(GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module)[0].Content).Method("g").Invoke(null, []), Is.EqualTo(12L));
  }

}
