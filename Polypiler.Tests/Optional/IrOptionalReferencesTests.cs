using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.IR;

namespace Polypiler.Tests.Optional;

/// <summary>
/// <see cref="IrOptionalReferences.ToNullable"/> (#1756): an optional of a reference that may be
/// <c>null</c> written as that reference keeps what the module computes.
/// </summary>
[TestFixture]
public sealed class IrOptionalReferencesTests {

  private static IrModule Lowered(IrModule module) {
    var lowered = IrOptionalReferences.ToNullable(module, _ => true);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    return lowered;
  }

  /// <summary>Every kind but a map is the reference itself, and computes what the optional did.</summary>
  [TestCaseSource(typeof(OptionalReferenceModules), nameof(OptionalReferenceModules.Kinds))]
  public void EveryKind_ComputesTheSame(string kind) {
    var module = OptionalReferenceModules.SomeOrNone(kind);
    var lowered = Lowered(module);
    var optional = lowered.Functions[0].Locals.Single().Type.IsOptional;
    Assert.That(optional, Is.EqualTo(kind == "map"), "a map has no null and keeps its optional");
    Assert.That((IrInterpreter.Call(lowered, "F", [true]), IrInterpreter.Call(lowered, "F", [false])), Is.EqualTo((false, true)));
  }

  /// <summary>The aliasing modules and <c>??</c>, the latter through a temporary for a call, compute the same.</summary>
  [Test]
  public void AliasingAndCoalesce_ComputeTheSame() {
    Assert.That(IrInterpreter.Call(Lowered(OptionalReferenceModules.Aliased()), "F", []), Is.EqualTo(7));
    Assert.That(IrInterpreter.Call(Lowered(OptionalReferenceModules.AliasedArray()), "F", []), Is.EqualTo(7));
    Assert.That(IrInterpreter.Call(Lowered(OptionalReferenceModules.Rebound()), "F", []), Is.EqualTo(2));
    var coalesced = Lowered(OptionalReferenceModules.Coalesced());
    Assert.That((IrInterpreter.Call(coalesced, "Count", [true]), IrInterpreter.Call(coalesced, "Count", [false])), Is.EqualTo((1, 0)));
    Assert.That(coalesced.Functions.Single(function => function.Name == "Count").Locals.Single().Name, Is.EqualTo("$held0"));
  }

  /// <summary>
  /// <c>??</c> of a variable reads it twice; of a call inside a lambda, binds it to a temporary of the
  /// lambda's own; an optional global, an optional fallback and a function type are lowered too.
  /// </summary>
  [Test]
  public void VariablesLambdasAndGlobals_AreLowered() {
    var text = IrType.Optional(IrType.String);
    var global = new IrGlobal("Held", text, null);
    var held = new IrLocal("held", text);
    var source = IrType.Function(text);
    var callee = new IrLocal("callee", source);
    var lambda = new IrLambda(IrType.Function(IrType.String), [callee], [], [],
      new IrBlock([new IrReturn(new IrCoalesce(new IrInvoke(text, new IrLocalRef(callee), []), new IrStrConst("lambda")))]));
    var made = new IrLocal("made", IrType.Function(IrType.String));
    var module = new IrModule("M", [
      new IrFunction("Give", false, text, [], [], new IrBlock([new IrReturn(new IrGlobalRef(global))])),
      new IrFunction("F", true, IrType.String, [held], [callee, made], new IrBlock([
        new IrDeclare(callee, new IrFunctionRef(source, "Give")),
        new IrDeclare(made, lambda),
        new IrIf(new IrIsNone(new IrCoalesce(new IrLocalRef(held), new IrGlobalRef(global))), new IrBlock([new IrReturn(new IrInvoke(IrType.String, new IrLocalRef(made), []))]), null),
        new IrReturn(new IrUnwrap(new IrLocalRef(held)))]))]) { Globals = [global] };
    var lowered = Lowered(module);
    Assert.That((lowered.Globals.Single().Type, lowered.Globals.Single().Initializer), Is.EqualTo((IrType.String, new IrNull(IrType.String))));
    Assert.That((IrInterpreter.Call(lowered, "F", ["a"]), IrInterpreter.Call(lowered, "F", [null!])), Is.EqualTo(("a", "lambda")));
    var claimed = IrTree.Nodes(lowered.Functions[1].Body).OfType<IrLambda>().Single();
    Assert.That(claimed.Locals.Select(local => local.Name), Is.EqualTo(new[] { "$held0" }));
    Assert.That(lowered.Functions[1].Locals.Select(local => local.Name), Does.Not.Contain("$held0"));
  }

  /// <summary>A module without an optional the predicate lowers is the same module.</summary>
  [Test]
  public void AModuleWithoutOne_IsTheSame() {
    var module = OptionalReferenceModules.SomeOrNone("list");
    Assert.That(IrOptionalReferences.ToNullable(module, held => !held.IsList), Is.SameAs(module));
    var map = OptionalReferenceModules.SomeOrNone("map");
    Assert.That(IrOptionalReferences.ToNullable(map, _ => true), Is.SameAs(map));
  }

}
