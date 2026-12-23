using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.IR;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Optional references in C# (#1756): the reference type itself, none its <c>null</c>, some the
/// reference and its value the reference, never <c>.Value</c> or <c>T?</c> - which a reference type has
/// only as an annotation of C# 8.
/// </summary>
[TestFixture]
public sealed class CSharpOptionalReferenceTests {

  private static string Emit(IrModule module) => LegalizedCSharp.Emit(module).Single().Content;

  /// <summary>Test design 4: some and none of each kind of reference, compiled and run.</summary>
  [TestCaseSource(typeof(OptionalReferenceModules), nameof(OptionalReferenceModules.Kinds))]
  public void EveryKind_IsItsReferenceOrNull(string kind) {
    var text = Emit(OptionalReferenceModules.SomeOrNone(kind));
    Assert.That(text, Does.Not.Contain("?)null").And.Not.Contain(".Value"), text);
    var build = GeneratedCSharp.Compile(text, checkOverflow: false);
    Assert.That((build.Method("F").Invoke(null, [true]), build.Method("F").Invoke(null, [false])), Is.EqualTo((false, true)));
  }

  /// <summary>Test design 7: the unwrapped optional is the list itself, changed after it was made optional.</summary>
  [Test]
  public void TheValue_IsTheReferenceItself() {
    var text = Emit(OptionalReferenceModules.Aliased());
    Assert.That(GeneratedCSharp.Compile(text, checkOverflow: false).Method("F").Invoke(null, []), Is.EqualTo(7));
  }

  /// <summary>A parameter of an optional string takes <c>null</c> for none, and <c>??</c> falls back for it.</summary>
  [Test]
  public void ANoneReference_Coalesces() {
    var held = new IrLocal("held", IrType.Optional(IrType.String));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.String, [held], [], new IrBlock([
      new IrReturn(new IrCoalesce(new IrLocalRef(held), new IrStrConst("none")))]))]);
    var method = GeneratedCSharp.Compile(Emit(module), checkOverflow: false).Method("F");
    Assert.That((method.Invoke(null, ["a"]), method.Invoke(null, [null])), Is.EqualTo(("a", "none")));
  }

  /// <summary>The oldest profile, C# 2 on .NET Framework 2.0, compiles optional references of every kind.</summary>
  [Test, Category("Slow")]
  public void TheOldestProfile_CompilesEveryKind() {
    var profile = CSharpProfile.All.First();
    foreach (var kind in OptionalReferenceModules.Kinds) {
      var text = CSharpEmitter.Emit(OptionalReferenceModules.SomeOrNone(kind), profile).Single().Content;
      Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
    }
  }

}
