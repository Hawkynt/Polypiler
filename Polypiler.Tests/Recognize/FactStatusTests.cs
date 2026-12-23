using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Recognize;

/// <summary>
/// The status of a fact (#1998): proven facts and assumed facts whose source the run authorises may drive a
/// rewrite; a hypothesised fact never does. The fact here says that <c>y</c> holds <c>x</c>, which turns
/// <c>(x &lt;&lt; 8) | (y &gt;&gt; 24)</c> into a rotation of <c>x</c>.
/// </summary>
[TestFixture]
public sealed class FactStatusTests {

  private const string Shifts = "public static uint F(uint x, uint y) => (x << 8) | (y >> 24);";

  private static (IrModule Module, IrLocal X, IrLocal Y) Module() {
    var module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(Shifts));
    var parameters = module.Functions.Single().Parameters;
    return (module, parameters[0], parameters[1]);
  }

  private static bool Rotated(FactStatus status, string source = "recovery", IReadOnlySet<string>? authorised = null, string function = "F") {
    var (module, x, y) = Module();
    var options = RecognitionFixtures.Options with {
      Facts = new Dictionary<string, IReadOnlyList<IrValueFact>> { [function] = [new IrValueFact(y, new IrLocalRef(x), status, source)] },
      Authorised = authorised ?? new HashSet<string>()
    };
    return Optimizer.Run(module, options).Applications.Any(application => application.Id == "O0100");
  }

  [Test]
  public void WithoutAFact_TwoValuesAreNoRotation() => Assert.That(Optimizer.Run(Module().Module, RecognitionFixtures.Options).Applications, Is.Empty);

  [Test]
  public void AProvenFact_DrivesTheRewrite() => Assert.That(Rotated(FactStatus.Proven), Is.True);

  /// <summary>The acceptance case of #1998: no rewrite consumes a hypothesised fact, even from a source the run authorises.</summary>
  [TestCase("recovery")]
  [TestCase("--assume")]
  public void AHypothesisedFact_NeverDrivesTheRewrite(string source) => Assert.That(Rotated(FactStatus.Hypothesised, source, new HashSet<string> { "--assume" }), Is.False);

  [TestCase("--assume", true)]
  [TestCase("calling convention", false)]
  public void AnAssumedFact_DrivesTheRewriteOnlyFromAnAuthorisedSource(string source, bool rotated)
    => Assert.That(Rotated(FactStatus.Assumed, source, new HashSet<string> { "--assume" }), Is.EqualTo(rotated));

  [Test]
  public void AFactOfAnotherFunction_IsNotUsed() => Assert.That(Rotated(FactStatus.Proven, function: "G"), Is.False);

  [Test]
  public void Enables_FollowsTheStatus() {
    var (_, x, y) = Module();
    var authorised = new HashSet<string> { "--assume" };
    Assert.That(new IrValueFact(y, new IrLocalRef(x), FactStatus.Proven, "proof").Enables(new HashSet<string>()), Is.True);
    Assert.That(new IrValueFact(y, new IrLocalRef(x), FactStatus.Assumed, "--assume").Enables(authorised), Is.True);
    Assert.That(new IrValueFact(y, new IrLocalRef(x), FactStatus.Assumed, "abi").Enables(authorised), Is.False);
    Assert.That(new IrValueFact(y, new IrLocalRef(x), FactStatus.Hypothesised, "--assume").Enables(authorised), Is.False);
  }

  /// <summary>A fact about a variable that is written does not hold at every read, and a value that may trap cannot stand for one.</summary>
  [Test]
  public void AFactNeedsAStableVariableAndATrapFreeValue() {
    var module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap("public static uint F(uint x, uint y, uint[] a) { y = y + 0; return (x << 8) | (y >> 24); }"));
    var parameters = module.Functions.Single().Parameters;
    var written = RecognitionFixtures.Options with {
      Facts = new Dictionary<string, IReadOnlyList<IrValueFact>> { ["F"] = [new IrValueFact(parameters[1], new IrLocalRef(parameters[0]), FactStatus.Proven, "proof")] }
    };
    Assert.That(Optimizer.Run(module, written).Applications.Select(application => application.Id), Has.No.Member("O0100"));

    var (plain, x, y) = Module();
    var trapping = RecognitionFixtures.Options with {
      Facts = new Dictionary<string, IReadOnlyList<IrValueFact>> {
        ["F"] = [new IrValueFact(y, new IrBinary(IrBinaryOp.Divide, new IrLocalRef(x), new IrLocalRef(y)), FactStatus.Proven, "proof")]
      }
    };
    Assert.That(Optimizer.Run(plain, trapping).Applications.Select(application => application.Id), Has.No.Member("O0100"));
  }

}
