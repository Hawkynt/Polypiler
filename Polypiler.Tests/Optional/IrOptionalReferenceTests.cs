using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Optional references (#1756): an optional over a map, a list, an array, an object, a string or a
/// function value, which the verifier admits and the interpreter runs, whose some is the reference
/// itself; and the optionals the verifier refuses.
/// </summary>
[TestFixture]
public sealed class IrOptionalReferenceTests {

  private static readonly IrType Ints = IrType.List(IrType.I32);

  private static IReadOnlyList<string> Problems(IrModule module) => [.. IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message)];

  /// <summary>Test design 3: a reference of each kind, made in the function, returned as some or as none.</summary>
  [TestCaseSource(typeof(OptionalReferenceModules), nameof(OptionalReferenceModules.Kinds))]
  public void AnOptionalOfEveryReference_HoldsTheReferenceOrNone(string kind) {
    var type = OptionalReferenceModules.Reference(kind).Type;
    Assert.That((type.IsOptionalReference, type.IsOptionalValue, IrType.Optional(type).IsStorable), Is.EqualTo((true, false, true)));
    var module = OptionalReferenceModules.SomeOrNone(kind);
    Assert.That(Problems(module), Is.Empty);
    Assert.That((IrInterpreter.Call(module, "F", [true]), IrInterpreter.Call(module, "F", [false])), Is.EqualTo((false, true)));
  }

  [Test]
  public void AnUnknownKind_IsNoReference()
    => Assert.That(() => OptionalReferenceModules.Reference("set"), Throws.ArgumentException);

  /// <summary>Test design 7: some never copies the reference - a list changed after it was made optional is changed in the optional too.</summary>
  [Test]
  public void Some_KeepsTheReference() {
    var module = OptionalReferenceModules.Aliased();
    Assert.That(Problems(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(7));
  }

  /// <summary>A reference falls back to another of its type, and an unwrapped none traps as an optional value's does.</summary>
  [Test]
  public void ANoneReference_CoalescesAndTrapsWhenUnwrapped() {
    var optional = IrType.Optional(IrType.String);
    var held = new IrLocal("held", optional);
    var module = new IrModule("M", [
      new IrFunction("F", true, IrType.String, [held], [], new IrBlock([new IrReturn(new IrCoalesce(new IrLocalRef(held), new IrStrConst("none")))])),
      new IrFunction("U", true, IrType.String, [held], [], new IrBlock([new IrReturn(new IrUnwrap(new IrLocalRef(held)))]))]);
    Assert.That(Problems(module), Is.Empty);
    Assert.That((IrInterpreter.Call(module, "F", ["a"]), IrInterpreter.Call(module, "F", [null!])), Is.EqualTo(("a", "none")));
    Assert.That(() => IrInterpreter.Call(module, "U", [null!]), Throws.InstanceOf<IrTrapException>());
  }

  /// <summary>Test designs 5 and 6, and the other kinds no optional holds: the verifier names the type it was asked to make optional.</summary>
  [TestCase("optional<list<i32>>")]
  [TestCase("void")]
  [TestCase("variant")]
  public void AnOptionalOfNeitherAValueNorAReference_IsRefused(string inner) {
    var type = inner switch {
      "optional<list<i32>>" => IrType.Optional(Ints),
      "void" => IrType.Void,
      _ => IrType.Variant
    };
    var module = OptionalReferenceModules.Holding(IrType.Optional(type));
    Assert.That(Problems(module), Has.Some.EndsWith($": an optional of the type {type}"));
  }

  /// <summary>An optional deep inside a type is checked too: in a parameter's list, and as a function's result.</summary>
  [Test]
  public void AnOptionalInsideAType_IsChecked() {
    var nested = IrType.Optional(IrType.Optional(IrType.I32));
    var parameter = new IrLocal("p", IrType.List(nested));
    var module = new IrModule("M", [new IrFunction("F", true, nested, [parameter], [], new IrBlock([new IrReturn(new IrNone(nested))]))]);
    Assert.That(Problems(module).Count(problem => problem.EndsWith(": an optional of the type i32?", System.StringComparison.Ordinal)), Is.EqualTo(2));
  }

  /// <summary>Test design 8: an optional value keeps its meaning.</summary>
  [Test]
  public void AnOptionalValue_IsUnchanged()
    => Assert.That((IrType.I32.IsOptionalValue, IrType.I32.IsOptionalReference, IrType.Optional(IrType.I32).IsStorable), Is.EqualTo((true, false, true)));

}
