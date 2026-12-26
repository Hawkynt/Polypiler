using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Kotlin.Testing;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Kotlin;

/// <summary>
/// <see cref="KotlinSharedBuild"/> (#3574): units compiled by one <c>kotlinc</c> call, a rejected unit
/// failing only its own tests with the compiler's messages.
/// </summary>
[TestFixture]
public sealed class KotlinSharedBuildTests {

  private static KotlinUnit Unit(string package, string? source = null) {
    var text = $"package {package}\n\nfun inc(a: Int): Int = a + 1\n";
    var module = KotlinFrontend.Import(package + ".kt", text).Module!;
    return new KotlinUnit(source ?? text, package, module, KotlinFixture.NamesOf(module));
  }

  private static KotlinUnit Bare(string package) => new("", package, new IrModule(package, []), new System.Collections.Generic.Dictionary<string, string>());

  [TestCase("/tmp/run/scalars/Unit.kt:3:5: error: unresolved reference", "scalars")]
  [TestCase("scalars/PolypilerDriver.kt:1:1: error: x", "scalars")]
  [TestCase("C:\\run\\x\\scalars/Unit.kt:2:1: error: x", "scalars")]
  [TestCase("e: /w/bigscalars/Unit.kt:1:1: x", "bigscalars")]
  public void Rejected_NamesTheUnitWhoseFileTheMessageNames(string message, string package)
    => Assert.That(KotlinSharedBuild.Rejected([Bare("scalars"), Bare("bigscalars"), Bare("other")], message).Keys, Is.EqualTo(new[] { package }));

  [TestCase("")]
  [TestCase("error: out of memory")]
  [TestCase("/w/xscalars/Unit.kt:1:1: x")]
  [TestCase("/w/scalars/Other.kt:1:1: x")]
  // The runner's summary quotes the command line, which names every unit's files without a position.
  [TestCase("PLY0030: target build failed: 'kotlinc scalars/PolypilerDriver.kt scalars/Unit.kt -Werror -include-runtime -d out.jar' exited with 1")]
  public void Rejected_NamesNoUnitWhereNoFileOfOneIsNamed(string message)
    => Assert.That(KotlinSharedBuild.Rejected([Bare("scalars")], message), Is.Empty);

  [Test]
  public void Rejected_KeepsEveryLineThatNamesTheUnit()
    => Assert.That(KotlinSharedBuild.Rejected([Bare("a"), Bare("b")], "/w/a/Unit.kt:1:1: one\n/w/b/Unit.kt:2:1: two\n/w/a/Unit.kt:3:1: three")["a"],
      Is.EqualTo("/w/a/Unit.kt:1:1: one\n/w/a/Unit.kt:3:1: three"));

  [Test, Category("EndToEnd"), Layer("jvm"), RequiresToolchain("kotlinc"), RequiresToolchain("jdk")]
  public async Task ARejectedUnit_FailsOnlyItsOwnTests() {
    var good = Unit("sharedgood");
    var bad = Unit("sharedbad", "package sharedbad\n\nfun inc(a: Int): Int = a +\n");
    var build = new KotlinSharedBuild([good, bad]);

    var (_, rejection) = await build.TryJarOf(bad);
    var outcomes = await KotlinDriver.OutcomesAsync(await build.JarOf(good), good.Package, [new PrototypeCall("inc", [41])]);

    Assert.That(rejection, Does.Contain("kotlinc rejected the unit 'sharedbad'").And.Contain("sharedbad/Unit.kt"));
    Assert.That(outcomes.Single(), Does.Contain("42"));
  }

}
