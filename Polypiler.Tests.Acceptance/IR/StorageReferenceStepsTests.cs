using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The outcomes of the compiled storage reference fixture stay what one caller sees when the
/// scenarios ask for them at once (#2718): its <c>Static</c> writes a static field they all share.
/// </summary>
[TestFixture, Layer("core")]
public sealed class StorageReferenceStepsTests {

  private static readonly Type _compiled = typeof(Polypiler.Fixtures.Prototype.References.StorageReferences);

  [TestCase(0, "3")]
  [TestCase(3, "6")]
  [TestCase(-3, "0")]
  public void OneCaller_SeesStartPlusThree(int start, string expected)
    => Assert.That(StorageReferenceSteps.CompiledOutcomes([new PrototypeCall("Static", [start])], _compiled), Is.EqualTo(new[] { expected }));

  [Test]
  public void ManyCallersAtOnce_EachSeeTheirOwnValue() {
    var outcomes = new string[2000];
    Parallel.For(0, outcomes.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 },
      index => outcomes[index] = StorageReferenceSteps.CompiledOutcomes([new PrototypeCall("Static", [index])], _compiled)[0]);
    Assert.That(outcomes, Is.EqualTo(Enumerable.Range(0, outcomes.Length).Select(index => (index + 3).ToString())));
  }

}
