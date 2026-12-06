using System.IO;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Tests.Precomputed;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.IR;

/// <summary>
/// The logical tag of an IR type (ADR 0011): part of its identity and of the text the IR writes, gone
/// from its representation, and kept by the module format.
/// </summary>
[TestFixture]
public sealed class LogicalTypeTests {

  private static readonly IrType _currency = IrType.I64.As(IrLogicalType.Currency);

  private static readonly IrType _date = IrType.F64.As(IrLogicalType.Date);

  private static readonly IrType _char = IrType.U16.As(IrLogicalType.Char);

  [Test]
  public void AnUntaggedType_HasNoTagAndIsItsOwnRepresentation() {
    Assert.That(IrType.I64.Logical, Is.Null);
    Assert.That(IrType.I64.Representation, Is.SameAs(IrType.I64));
  }

  [Test]
  public void ATaggedType_KeepsItsTagAndKindOfTheRepresentation() {
    Assert.That(_currency.Logical, Is.EqualTo(IrLogicalType.Currency));
    Assert.That(_currency.Kind, Is.EqualTo(IrTypeKind.I64));
    Assert.That(_currency.Representation, Is.EqualTo(IrType.I64));
    Assert.That(_currency.Representation.Logical, Is.Null);
  }

  [Test]
  public void ATaggedType_IsAnotherTypeThanItsRepresentation() {
    Assert.That(_currency, Is.Not.EqualTo(IrType.I64));
    Assert.That(_currency == IrType.I64, Is.False);
    Assert.That(_date, Is.Not.EqualTo(_currency));
  }

  [Test]
  public void TheSameTagOnTheSameRepresentation_IsTheSameType() {
    Assert.That(IrType.I64.As(IrLogicalType.Currency), Is.EqualTo(_currency));
    Assert.That(IrType.I64.As(IrLogicalType.Currency).GetHashCode(), Is.EqualTo(_currency.GetHashCode()));
  }

  [Test]
  public void TheSameTagOnAnotherRepresentation_IsAnotherType()
    => Assert.That(IrType.F64.As(IrLogicalType.Currency), Is.Not.EqualTo(_currency));

  [Test]
  public void TaggingWithTheTagItHas_GivesTheTypeItself()
    => Assert.That(_currency.As(IrLogicalType.Currency), Is.SameAs(_currency));

  [Test]
  public void TaggingWithAnotherTag_ReplacesTheTag() {
    var retagged = _currency.As(IrLogicalType.Date);
    Assert.That(retagged.Logical, Is.EqualTo(IrLogicalType.Date));
    Assert.That(retagged.Representation, Is.EqualTo(IrType.I64));
  }

  [TestCase(IrLogicalType.Currency, "i64'Currency")]
  [TestCase(IrLogicalType.Date, "f64'Date")]
  [TestCase(IrLogicalType.Char, "u16'Char")]
  public void ATaggedType_IsWrittenWithItsTag(IrLogicalType logical, string text) {
    var type = logical switch {
      IrLogicalType.Currency => _currency,
      IrLogicalType.Date => _date,
      _ => _char
    };
    Assert.That(type.ToString(), Is.EqualTo(text));
  }

  [Test]
  public void ATaggedElement_IsWrittenInsideItsArray()
    => Assert.That(IrType.Array(_date).ToString(), Is.EqualTo("f64'Date[]"));

  [Test]
  public void AnUntaggedType_IsWrittenAsBefore()
    => Assert.That(IrType.I64.ToString(), Is.EqualTo("i64"));

  /// <summary>A module whose locals, constants and array elements carry every tag.</summary>
  private static IrModule Tagged() {
    var money = new IrLocal("m", _currency);
    var dates = new IrLocal("d", IrType.Array(_date));
    var letter = new IrLocal("c", _char);
    var body = new IrBlock([
      new IrDeclare(money, new IrConst(_currency, 12_345)),
      new IrDeclare(letter, new IrConst(_char, 'A')),
      new IrDeclare(dates, new IrNewArray(IrType.Array(_date), new IrConst(IrType.I32, 2))),
      new IrReturn(new IrLocalRef(money))
    ]);
    return new IrModule("Tagged", [new IrFunction("Main", true, _currency, [], [money, dates, letter], body)], []);
  }

  [Test]
  public void AModuleWithTaggedTypes_ReadsBackAsTheSameGraph() {
    var module = Tagged();
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    Assert.That(IrGraph.Difference(module, read), Is.Null);
    Assert.That(read.Functions[0].ReturnType, Is.EqualTo(_currency));
    Assert.That(read.Functions[0].Locals[1].Type.Element, Is.EqualTo(_date));
    Assert.That(read.Functions[0].Locals[2].Type, Is.EqualTo(_char));
  }

  [Test]
  public void ATagOfNoKnownLogicalType_IsRefused() {
    var bytes = IrModuleFormatTests.Expression(writer => {
      writer.Write(IrModuleFormatTests.Const);
      writer.Write((byte)0xFB);
      writer.Write7BitEncodedInt(99);
      writer.Write(IrModuleFormatTests.I32);
      writer.Write(7L);
    });
    Assert.That(() => IrModuleFormat.Read(bytes), Throws.TypeOf<InvalidDataException>().With.Message.Contains("99 is no IrLogicalType"));
  }

}
