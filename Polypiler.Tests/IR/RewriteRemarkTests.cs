using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>The vocabulary of remarks (#1998): applied and refused rewrites, their sites and the reason codes.</summary>
[TestFixture]
public sealed class RewriteRemarkTests {

  [TestCase(RefusalReason.Shape, "shape")]
  [TestCase(RefusalReason.Effects, "effects")]
  [TestCase(RefusalReason.Alias, "alias")]
  [TestCase(RefusalReason.Bounds, "bounds")]
  [TestCase(RefusalReason.Volatility, "volatility")]
  [TestCase(RefusalReason.TrapOrder, "trap-order")]
  [TestCase(RefusalReason.TargetCapability, "target-capability")]
  [TestCase(RefusalReason.Profitability, "profitability")]
  [TestCase(RefusalReason.Proof, "proof")]
  [TestCase(RefusalReason.Contract, "contract")]
  [TestCase(RefusalReason.Error, "error")]
  public void EveryReason_HasItsName(RefusalReason reason, string name) => Assert.That(RewriteRemark.NameOf(reason), Is.EqualTo(name));

  [Test]
  public void ASite_NamesItsStatement_WhereOneIsKnown() {
    Assert.That(new RemarkSite("F", "2.1").ToString(), Is.EqualTo("'F' statement 2.1"));
    Assert.That(new RemarkSite("F", "").ToString(), Is.EqualTo("'F'"));
  }

  [Test]
  public void AnApplication_ShowsItsProof_WhereItHasOne() {
    Assert.That(new AppliedRemark("O0121", new("G", "1"), "smt-bitvector").ToString(), Is.EqualTo("O0121 applied: 'G' statement 1 [proof: smt-bitvector]"));
    Assert.That(new AppliedRemark("O0100", new("F", "1"), null).ToString(), Is.EqualTo("O0100 applied: 'F' statement 1"));
  }

  [Test]
  public void ARefusal_ShowsItsReasonCodeAndDetail()
    => Assert.That(new RefusedRemark("O0102", new("F", "3"), RefusalReason.TrapOrder, "checked arithmetic").ToString(), Is.EqualTo("O0102 refused (trap-order): 'F' statement 3: checked arithmetic"));

  [Test]
  public void Remarks_AreValues() {
    var left = new RefusedRemark("O0102", new("F", "3"), RefusalReason.Shape, "x");
    var right = new RefusedRemark("O0102", new("F", "3"), RefusalReason.Shape, "x");
    Assert.That(left, Is.EqualTo(right));
    Assert.That(new AppliedRemark("O0100", new("F", "1"), null), Is.Not.EqualTo(new AppliedRemark("O0100", new("F", "2"), null)));
  }

}
