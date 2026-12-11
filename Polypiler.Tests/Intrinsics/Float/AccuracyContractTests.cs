using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Intrinsics;

namespace Polypiler.Tests.Intrinsics.Float;

/// <summary>The <c>accuracy</c> attribute of a floating-point operation and <c>PLY0262</c> (#650, test design 12).</summary>
[TestFixture]
public sealed class AccuracyContractTests {

  [TestCase("cr", AccuracyKind.CorrectlyRounded, 0, null)]
  [TestCase("ulp(1)", AccuracyKind.Ulp, 1, null)]
  [TestCase("ulp(250)", AccuracyKind.Ulp, 250, null)]
  [TestCase("library(glibc-2.41)", AccuracyKind.Library, 0, "glibc-2.41")]
  public void Spelling_IsRead_AndWrittenBack(string text, AccuracyKind kind, int bound, string? library) {
    var contract = AccuracyContract.Parse(text);
    Assert.That(contract, Is.EqualTo(new AccuracyContract(kind, bound, library)));
    Assert.That(contract!.ToString(), Is.EqualTo(text));
  }

  [TestCase("exactish")]
  [TestCase("ulp(0)")]
  [TestCase("ulp(-1)")]
  [TestCase("ulp(01)")]
  [TestCase("ulp()")]
  [TestCase("library()")]
  [TestCase("CR")]
  [TestCase("")]
  [TestCase(null)]
  public void UnknownSpelling_IsNoContract(string? text) => Assert.That(AccuracyContract.Parse(text), Is.Null);

  [TestCase(IrIntrinsicOp.Sin, "cr")]
  [TestCase(IrIntrinsicOp.Sin, "ulp(1)")]
  [TestCase(IrIntrinsicOp.Pow, "cr")]
  [TestCase(IrIntrinsicOp.LogBase, "ulp(2)")]
  public void ContractTheImplementationKeeps_IsAvailable(IrIntrinsicOp op, string contract) {
    Assert.That(AccuracyContract.Check(op, IrType.F64, contract), Is.Null);
    Assert.That(AccuracyContract.Check(op, IrType.F32, contract), Is.Null);
  }

  [TestCase(IrIntrinsicOp.Sin, "f64", "exactish", false, "the contracts are ulp(n) with n > 0, cr and library(<name>)")]
  [TestCase(IrIntrinsicOp.LogBase, "f64", "cr", false, "no correctly rounded implementation is registered")]
  [TestCase(IrIntrinsicOp.LogBase, "f32", "ulp(1)", false, "the registered implementation is within 2 ULP")]
  [TestCase(IrIntrinsicOp.Sin, "f64", "ulp(1)", true, "the profile strict refuses ulp(n)")]
  [TestCase(IrIntrinsicOp.Sin, "f64", "library(glibc)", false, "no implementation identical to the library 'glibc' is registered")]
  [TestCase(IrIntrinsicOp.Sqrt, "f64", "cr", false, "the operation is exact and takes no accuracy contract")]
  [TestCase(IrIntrinsicOp.PopCount, "f64", "cr", false, "it is not a floating-point operation")]
  [TestCase(IrIntrinsicOp.Sin, "i32", "cr", false, "the operation has no i32 form")]
  public void ContractNotKept_IsPLY0262(IrIntrinsicOp op, string format, string contract, bool strict, string reason) {
    var type = format switch { "f64" => IrType.F64, "f32" => IrType.F32, _ => IrType.I32 };
    var diagnostic = AccuracyContract.Check(op, type, contract, strict);
    Assert.That(diagnostic, Is.Not.Null);
    Assert.That((diagnostic!.Code, diagnostic.Severity, diagnostic.ExitCode, diagnostic.Message),
      Is.EqualTo(("PLY0262", DiagnosticSeverity.Error, (ExitCode?)ExitCode.UnsupportedConstruct, $"{op}.{format}: accuracy contract '{contract}' is not available ({reason})")));
  }

  [Test]
  public void StrictProfile_AcceptsCorrectlyRounded() => Assert.That(AccuracyContract.Check(IrIntrinsicOp.Sin, IrType.F64, "cr", strict: true), Is.Null);

  [Test]
  public void Default_IsTheReferenceBound_AndNoneForAnExactOperation() {
    Assert.That(AccuracyContract.Default(IrIntrinsicOp.LogBase), Is.EqualTo(AccuracyContract.Ulp(2)));
    Assert.That(AccuracyContract.Default(IrIntrinsicOp.Sin)!.Kind, Is.EqualTo(AccuracyKind.Ulp));
    Assert.That(AccuracyContract.Default(IrIntrinsicOp.Sqrt), Is.Null);
    Assert.That(AccuracyContract.Default(IrIntrinsicOp.PopCount), Is.Null);
  }

}
