using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Analysis.Relational;
using Polypiler.Core.IR;
using static Polypiler.Tests.Analysis.AnalysisIr;

namespace Polypiler.Tests.Analysis;

/// <summary>The relational fact, its lattice and the bounded closure (#349).</summary>
[TestFixture]
public sealed class RelationalDomainTests {

  private static readonly RelationalDomain _domain = RelationalDomain.Instance;

  private static DifferenceBound Bound(IrLocal y, long c, Signedness view = Signedness.Unsigned) => new(R(X), R(y), c, view);

  private static RelationalFact Fact(params DifferenceBound[] bounds) => new(bounds, false);

  [Test]
  public void TheSpecialFacts_SayWhatTheyAre() {
    Assert.That((RelationalFact.Unknown.IsUnknown, RelationalFact.Unreachable.IsUnknown, RelationalFact.Unreachable.IsUnreachable), Is.EqualTo((true, false, true)));
    Assert.That((_domain.Name, _domain.Unknown, _domain.Unreachable, RelationalFact.Domain), Is.EqualTo(("relational", RelationalFact.Unknown, RelationalFact.Unreachable, _domain)));
    Assert.That(new[] { RelationalFact.Unknown, RelationalFact.Unreachable, Fact(Bound(Y, 3), Bound(A, -1, Signedness.Signed)) }.Select(fact => fact.ToString()),
      Is.EqualTo(new[] { "unknown", "unreachable", "x - a <= -1 (signed); x - y <= 3 (unsigned)" }));
    Assert.That(new DifferenceBound(new IrConvert(IrType.I32, R(X)), Op(IrBinaryOp.Add, R(Y), K(1)), 0, Signedness.Signed).ToString(), Is.EqualTo("(i32) x - IrBinary <= 0 (signed)"));
    Assert.That(default(RelationalFact).Against(R(X), Signedness.Unsigned), Is.Null);
  }

  [Test]
  public void JoinMeetAndImplies_WorkPerVariableAndView() {
    var left = Fact(Bound(Y, 3), Bound(A, 0));
    var right = Fact(Bound(Y, 5), Bound(B, 0));

    Assert.That(_domain.Join(left, right), Is.EqualTo(Fact(Bound(Y, 5))));
    Assert.That(_domain.Meet(left, right), Is.EqualTo(Fact(Bound(Y, 3), Bound(A, 0), Bound(B, 0))));
    Assert.That(_domain.Widen(left, right), Is.EqualTo(Fact(Bound(Y, 5))));
    Assert.That((_domain.Join(RelationalFact.Unreachable, left), _domain.Join(left, RelationalFact.Unreachable)), Is.EqualTo((left, left)));
    Assert.That(_domain.Meet(RelationalFact.Unreachable, left), Is.EqualTo(RelationalFact.Unreachable));
    Assert.That((_domain.Implies(left, Fact(Bound(Y, 4))), _domain.Implies(right, Fact(Bound(Y, 4))), _domain.Implies(left, Fact(Bound(Y, 4, Signedness.Signed)))), Is.EqualTo((true, false, false)));
    Assert.That((_domain.Implies(RelationalFact.Unreachable, left), _domain.Implies(left, RelationalFact.Unreachable)), Is.EqualTo((true, false)));
    Assert.That((_domain.Contains(left, new IrConst(IrType.U32, 1)), _domain.Contains(RelationalFact.Unreachable, new IrConst(IrType.U32, 1))), Is.EqualTo((true, false)));
    Assert.That((left.Equals(Fact(Bound(A, 0), Bound(Y, 3))), left.Equals(right), left.GetHashCode() == Fact(Bound(A, 0), Bound(Y, 3)).GetHashCode()), Is.EqualTo((true, false, true)));
  }

  [Test]
  public void TheClosure_TightensCombinesAndDetectsContradictions() {
    var closure = new ConstraintClosure();
    closure.Add(R(X), R(Y), 5, Signedness.Unsigned);
    closure.Add(R(X), R(Y), 3, Signedness.Unsigned);
    closure.Add(R(X), R(Y), 9, Signedness.Unsigned);
    closure.Add(R(X), R(X), -1, Signedness.Unsigned);
    closure.Add(R(Y), R(A), 1, Signedness.Unsigned);

    Assert.That(closure.Count, Is.EqualTo(2));
    Assert.That(closure.Bound(R(X), R(Y), Signedness.Unsigned), Is.EqualTo((BigInteger?)3));
    Assert.That(closure.Bound(R(X), R(A), Signedness.Unsigned), Is.EqualTo((BigInteger?)4));
    Assert.That(closure.Bound(R(X), R(A), Signedness.Signed), Is.Null);
    Assert.That(closure.Bound(R(X), R(X), Signedness.Signed), Is.EqualTo((BigInteger?)0));
    Assert.That(closure.From(R(X), Signedness.Unsigned), Is.EqualTo(new[] { ((IrExpr)R(Y), (BigInteger)3), (R(A), 4) }));
    Assert.That(closure.IsContradictory, Is.False);

    closure.Add(R(A), R(X), -5, Signedness.Unsigned);
    Assert.That(closure.IsContradictory, Is.True);
  }

}
