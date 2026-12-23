using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;

namespace Polypiler.Tests.DataFlow;

/// <summary>
/// <see cref="DirSyntax"/>: every operation of the tree has one name and every name one operation, so
/// that text and bytes never give an operation a second meaning; types and constants read back as written.
/// </summary>
[TestFixture]
public sealed class DirSyntaxTests {

  /// <summary>Every operator, conversion, intrinsic and host operation (but the open of a file) has a name that reads back as itself.</summary>
  [Test]
  public void EveryOperation_HasOneName() {
    var operations = Enum.GetValues<IrBinaryOp>().Select(op => (DirOperation)new DirBinary(op))
      .Concat(Enum.GetValues<IrUnaryOp>().Select(op => new DirUnary(op)))
      .Concat(Enum.GetValues<IrConversion>().Select(mode => new DirConvert(mode)))
      .Concat(Enum.GetValues<IrIntrinsicOp>().Select(op => new DirIntrinsic(op)))
      .Concat(Enum.GetValues<IrHostOp>().Where(op => op != IrHostOp.Open).Select(op => new DirHost(op)))
      .Concat([DirLoadElement.Instance, DirStoreElement.Instance, DirArrayLength.Instance, DirNewArray.Instance])
      .ToList();
    var names = operations.Select(DirSyntax.NameOf).ToList();
    Assert.Multiple(() => {
      Assert.That(names, Is.Unique);
      Assert.That(names.Select(name => DirSyntax.Operations[name]), Is.EqualTo(operations));
      Assert.That(DirSyntax.Operations, Has.Count.EqualTo(operations.Count));
      Assert.That(names.Intersect(DirSyntax.Keywords), Is.Empty);
      Assert.That(DirSyntax.NameOf(new DirCall("g")), Is.EqualTo("call"));
      Assert.That(() => DirSyntax.NameOf(new DirHost(IrHostOp.Open)), Throws.ArgumentException);
    });
  }

  /// <summary>A type with a text form reads back from its name; one without has none.</summary>
  [Test]
  public void Types_ReadBackFromTheirNames() {
    IrType[] writable = [IrType.Void, IrType.Bool, IrType.U16, IrType.F64, IrType.BigInt, IrType.Variant, IrType.String,
      IrType.Pointer(IrType.U8), IrType.Array(IrType.Array(IrType.I32)), IrType.Span(IrType.U8), IrType.Memory(IrType.I64), IrType.Optional(IrType.I32)];
    IrType[] unwritable = [IrType.I64.As(IrLogicalType.Currency), IrType.Pointer(IrType.U8).Volatile(), IrType.List(IrType.I32),
      IrType.ReadOnlySpan(IrType.U8), IrType.Function(IrType.I32), IrType.Optional(IrType.String, IrMissing.Undefined | IrMissing.Null)];
    Assert.Multiple(() => {
      foreach (var type in writable)
        Assert.That(DirSyntax.ParseType(DirSyntax.TypeName(type)), Is.EqualTo(type), type.ToString());
      foreach (var type in unwritable)
        Assert.That(() => DirSyntax.TypeName(type), Throws.ArgumentException, type.ToString());
      Assert.That(DirSyntax.ParseType("i32 "), Is.Null);
      Assert.That(DirSyntax.ParseType("span<i32"), Is.Null);
      Assert.That(DirSyntax.ParseType("span<frob>"), Is.Null);
      Assert.That(DirSyntax.ParseType("i32["), Is.EqualTo(null));
      Assert.That(DirSyntax.ParseType(""), Is.Null);
    });
  }

  /// <summary>Literals that are no value of their type read as none.</summary>
  [TestCase("bool", "1")]
  [TestCase("i32", "+1")]
  [TestCase("i32", "2147483648")]
  [TestCase("u32", "-1")]
  [TestCase("u64", "-1")]
  [TestCase("f64", "nan")]
  [TestCase("f64", "0x")]
  [TestCase("f64", "1e999")]
  [TestCase("f32", "0x100000000")]
  [TestCase("f32", "1e99")]
  [TestCase("f64", "")]
  public void ALiteralOfNoValue_ReadsAsNone(string type, string literal)
    => Assert.That(DirSyntax.ParseLiteral(DirSyntax.ParseType(type)!, literal), Is.Null);

  /// <summary>Only truth values and numbers are constants.</summary>
  [Test]
  public void ConstantTypes_AreTruthValuesAndNumbers() => Assert.Multiple(() => {
    Assert.That(DirSyntax.IsConstantType(IrType.U8), Is.True);
    Assert.That(DirSyntax.IsConstantType(IrType.F32), Is.True);
    Assert.That(DirSyntax.IsConstantType(IrType.Bool), Is.True);
    Assert.That(DirSyntax.IsConstantType(IrType.BigInt), Is.False);
    Assert.That(DirSyntax.IsConstantType(IrType.I64.As(IrLogicalType.Currency)), Is.False);
    Assert.That(() => DirSyntax.IsWritable(null!), Throws.ArgumentNullException);
    Assert.That(() => DirSyntax.ParseType(null!), Throws.ArgumentNullException);
    Assert.That(() => DirSyntax.ParseLiteral(null!, "1"), Throws.ArgumentNullException);
  });

}
