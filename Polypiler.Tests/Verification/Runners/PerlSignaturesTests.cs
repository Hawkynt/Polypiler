using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Runners;

namespace Polypiler.Tests.Verification.Runners;

/// <summary>The context, the sub names and the image types of a Perl call, and the trap table of a <c>die</c>, without a toolchain.</summary>
[TestFixture]
public sealed class PerlSignaturesTests {

  [TestCase("perl/5", PerlContext.Scalar)]
  [TestCase("perl", PerlContext.Scalar)]
  [TestCase("perl/5;context=scalar", PerlContext.Scalar)]
  [TestCase("perl/5;context=list", PerlContext.List)]
  [TestCase("perl/5; other=x ;context=list", PerlContext.List)]
  public void TheContext_IsTheOneTheProfileNames(string profile, PerlContext context)
    => Assert.That(PerlSignatures.Context(profile), Is.EqualTo(context));

  [TestCase("perl/5;context=void", "names the context 'void'")]
  [TestCase("perl/5;context=list;context=scalar", "names the context 2 times")]
  public void AContextThatDoesNotExist_IsRefused(string profile, string message)
    => Assert.That(Assert.Throws<ArgumentException>(() => PerlSignatures.Context(profile))!.Message, Does.Contain(message));

  [TestCase("Div::div", "Div::div", "Div.pm")]
  [TestCase("A::B::f", "A::B::f", "A/B.pm")]
  [TestCase("add", "main::add", null)]
  [TestCase("main::add", "main::add", null)]
  [TestCase("_x9", "main::_x9", null)]
  public void AnExport_NamesItsSubAndModule(string export, string qualified, string? module) {
    Assert.That(PerlSignatures.Qualified(export), Is.EqualTo(qualified));
    Assert.That(PerlSignatures.ModuleOf(export), Is.EqualTo(module));
  }

  [TestCase("Div::")]
  [TestCase("::div")]
  [TestCase("9lives")]
  [TestCase("a-b")]
  [TestCase("a b")]
  public void AnExportThatIsNoSubName_IsRefused(string export)
    => Assert.That(Assert.Throws<ArgumentException>(() => PerlSignatures.Qualified(export))!.Message, Does.StartWith($"'{export}' is no Perl sub name"));

  [TestCase("(a: i64, b: seq<opt<record{x:f64,y:tuple<u8,utf8>}>>) -> enum<u8>", null)]
  [TestCase("(a: bigint) -> i64", "parameter 'a' has the type bigint, and bigint has no Perl value in the runner")]
  [TestCase("(a: seq<union<u8|utf8>>) -> i64", "parameter 'a' has the type seq<union<u8|utf8>>, and union<u8|utf8> has no Perl value in the runner")]
  [TestCase("(a: record{x:bigint}) -> i64", "parameter 'a' has the type record{x:bigint}, and bigint has no Perl value in the runner")]
  [TestCase("(a: i64) -> opt<bigint>", "the result has the type opt<bigint>, and bigint has no Perl value in the runner")]
  [TestCase("() -> bytes", null)]
  public void ATypeWithoutAPerlValue_IsNamed(string signature, string? reason)
    => Assert.That(PerlSignatures.Unsupported(Parse(signature)), Is.EqualTo(reason));

  [Test]
  public void AVoidSignature_IsCarried() => Assert.That(PerlSignatures.Unsupported(new([], null)), Is.Null);

  private static CallSignature Parse(string text) {
    var arrow = text.LastIndexOf("->", StringComparison.Ordinal);
    var inner = text[1..text.LastIndexOf(')', arrow)];
    var parameters = inner.Length == 0 ? [] : Split(inner).Select(part => new CallParameter(part[..part.IndexOf(':')].Trim(), ImageType.Parse(part[(part.IndexOf(':') + 1)..].Trim()), ParameterMode.In)).ToList();
    return new(parameters, ImageType.Parse(text[(arrow + 2)..].Trim()));
  }

  private static string[] Split(string text) {
    var parts = new System.Collections.Generic.List<string>();
    var depth = 0;
    var start = 0;
    for (var index = 0; index < text.Length; ++index) {
      depth += text[index] switch { '<' or '{' => 1, '>' or '}' => -1, _ => 0 };
      if (text[index] == ',' && depth == 0) {
        parts.Add(text[start..index]);
        start = index + 1;
      }
    }

    parts.Add(text[start..]);
    return [.. parts];
  }

  [TestCase("Illegal division by zero at Div.pm line 1.\n", "divide-by-zero", "Illegal division by zero")]
  [TestCase("Illegal modulus zero at Div.pm line 1, <STDIN> line 1.\n", "divide-by-zero", "Illegal modulus zero")]
  [TestCase("Can't use an undefined value as an ARRAY reference at T.pm line 3.\n", "null", "Can't use an undefined value as an ARRAY reference")]
  [TestCase("I can't use an undefined value as an ARRAY reference", "other:IcantuseanundefinedvalueasanARRAYreference", "I can't use an undefined value as an ARRAY reference")]
  [TestCase("Overflow: too big\n", "overflow", "Overflow: too big")]
  [TestCase("IndexOutOfRange: 5 at T.pm line 2.\nmore", "bounds", "IndexOutOfRange: 5")]
  [TestCase("NullReference: x", "null", "NullReference: x")]
  [TestCase("ContractViolation: x", "invalid-argument", "ContractViolation: x")]
  [TestCase("ArgumentOutOfRange: x", "invalid-argument", "ArgumentOutOfRange: x")]
  [TestCase("Unreachable: x", "unreachable", "Unreachable: x")]
  [TestCase("Unknown: x", "other:Unknownx", "Unknown: x")]
  [TestCase("custom failure at T.pm line 3.\n", "other:customfailure", "custom failure")]
  [TestCase("Died at T.pm line 3.\n", "other:Died", "Died")]
  [TestCase("!!! at T.pm line 3.\n", "other:Died", "!!!")]
  [TestCase("", "other:Died", "Died")]
  public void EveryRowOfTheTrapTable_Classifies(string message, string trap, string native) {
    var (found, name) = PerlTrapTable.Classify(message, null);

    Assert.That((found.ToString(), name), Is.EqualTo((trap, native)));
  }

  [Test]
  public void AnExceptionObject_IsOtherWithItsClass() {
    Assert.That(PerlTrapTable.Classify("ignored", "My::Error"), Is.EqualTo((new TrapClass(TrapKind.Other, "My::Error"), "My::Error")));
    Assert.That(PerlTrapTable.Classify("Overflow: x", "").Trap.ToString(), Is.EqualTo("overflow"));
  }

  [Test]
  public void TheDriver_DeclaresTheKinds()
    => Assert.That(PerlTrapTable.Script, Is.EqualTo("my %KINDS = (Overflow => 'overflow', IndexOutOfRange => 'bounds', NullReference => 'null', ContractViolation => 'invalid-argument', ArgumentOutOfRange => 'invalid-argument', Unreachable => 'unreachable');"));

  [Test]
  public void NullArguments_AreRefused() {
    Assert.Throws<ArgumentNullException>(() => PerlSignatures.Context(null!));
    Assert.Throws<ArgumentNullException>(() => PerlSignatures.Unsupported(null!));
    Assert.Throws<ArgumentException>(() => PerlSignatures.Qualified(" "));
    Assert.Throws<ArgumentNullException>(() => PerlTrapTable.Classify(null!, null));
  }

}
