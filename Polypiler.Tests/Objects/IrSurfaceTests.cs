using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Objects;

/// <summary>
/// What a module shows a caller in another language (#2601): <see cref="IrFunction.Defaults"/>, the
/// constants of the last parameters; <see cref="IrFunction.OverloadOf"/>, an overload that computes the
/// others; <see cref="IrTypeDeclaration.Nesting"/>, where a type stands in the source; and
/// <see cref="IrGlobal.Mutability"/> and <see cref="IrGlobal.Visibility"/>, <see cref="IrModuleConst.IsPublic"/>
/// and <see cref="IrModuleConst.IsValue"/>. What the verifier refuses, and that the module format keeps them.
/// </summary>
[TestFixture]
public sealed class IrSurfaceTests {

  /// <summary>
  /// A module with the class Outer and the class Inner inside it, an enum inside the module's class, the
  /// function <c>f(a, b = 2)</c>, its overload <c>f(a)</c>, a constant global, a read-only one and a public
  /// constant that is a value.
  /// </summary>
  public sealed class Built {

    public IrClassType Outer { get; } = new("Outer");

    public IrClassType Inner { get; } = new("Outer_Inner");

    public IrEnumType Mode { get; } = new("Mode", IrType.I32, [new IrEnumMember("A", 0)]);

    public List<IrFunction> Functions { get; } = [];

    public List<IrGlobal> Globals { get; } = [
      new("K", IrType.I64, new IrConst(IrType.I64, long.MinValue)) { Mutability = IrGlobalMutability.Constant, Visibility = IrVisibility.Private },
      new("V", IrType.I32, new IrConst(IrType.I32, 5)) { Mutability = IrGlobalMutability.ReadOnly }
    ];

    public Built(bool nest = true) {
      foreach (var type in new[] { this.Outer, this.Inner }) {
        type.Inherit(null, []);
        type.Define([]);
        type.DefineMembers([], [], [], []);
      }

      if (nest) {
        this.Inner.Nest(new IrNesting("Inner", this.Outer));
        this.Mode.Nest(new IrNesting("Mode", null));
      }

      var (a, b, only) = (new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32), new IrLocal("a", IrType.I32));
      this.Functions.Add(new IrFunction("f", true, IrType.I32, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Add, new IrLocalRef(a), new IrLocalRef(b)))])) {
        Defaults = [new IrConst(IrType.I32, 2)]
      });
      this.Functions.Add(new IrFunction("f_1", true, IrType.I32, [only], [], new IrBlock([new IrReturn(new IrCall("f", IrType.I32, [new IrLocalRef(only), new IrLocalRef(only)]))])) {
        OverloadOf = "f"
      });
    }

    public IrModule Module() => new("M", [.. this.Functions], [IrModuleConst.OfStrings("NAME", IrType.String, ["n"]) with { IsPublic = true, IsValue = true }]) {
      Types = [this.Outer, this.Inner, this.Mode], Globals = [.. this.Globals]
    };

  }

  private static IReadOnlyList<string> Problems(IrModule module) => [.. IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message)];

  [Test]
  public void TheSurface_IsVerifiedAndKeptByTheFormat() {
    var module = new Built().Module();
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    var inner = read.Types.Single(type => type.Name == "Outer_Inner");
    Assert.Multiple(() => {
      Assert.That(Problems(module), Is.Empty);
      Assert.That(IrGraph.Difference(module, read), Is.Null);
      Assert.That(inner.Nesting, Is.EqualTo(new IrNesting("Inner", read.Types[0])));
      Assert.That(read.Types.Single(type => type.Name == "Mode").Nesting, Is.EqualTo(new IrNesting("Mode", null)));
      Assert.That(read.Types[0].Nesting, Is.Null);
      Assert.That(read.Functions[0].Defaults, Is.EqualTo(new[] { new IrConst(IrType.I32, 2) }));
      Assert.That((read.Functions[0].OverloadOf, read.Functions[1].OverloadOf), Is.EqualTo(((string?)null, "f")));
      Assert.That(read.Globals.Select(global => (global.Mutability, global.Visibility)),
        Is.EqualTo(new[] { (IrGlobalMutability.Constant, IrVisibility.Private), (IrGlobalMutability.ReadOnly, IrVisibility.Public) }));
      Assert.That((read.Constants[0].IsPublic, read.Constants[0].IsValue), Is.EqualTo((true, true)));
    });
  }

  // Without any of it every part is as it always was: a mutable public global, a private constant, no defaults.
  [Test]
  public void TheDefaults_AreNone() {
    var global = new IrGlobal("g", IrType.I32, null);
    var function = new IrFunction("f", true, IrType.Void, [], [], new IrBlock([]));
    var constant = new IrModuleConst("c", IrType.I32, [1]);
    Assert.Multiple(() => {
      Assert.That((global.Mutability, global.Visibility), Is.EqualTo((IrGlobalMutability.Mutable, IrVisibility.Public)));
      Assert.That((function.Defaults.Count, function.OverloadOf), Is.EqualTo((0, (string?)null)));
      Assert.That((constant.IsPublic, constant.IsValue), Is.EqualTo((false, false)));
      Assert.That(new IrClassType("C").Nesting, Is.Null);
    });
  }

  [Test]
  public void ADeclaration_IsNestedOnce() {
    var type = new IrClassType("C");
    type.Nest(new IrNesting("C", null));
    Assert.That(() => type.Nest(new IrNesting("C", null)), Throws.InvalidOperationException.With.Message.Contains("'C'"));
  }

  // Every parameter defaulted, of each kind of constant: a number, a string, none of an optional, null of an object.
  [Test]
  public void EveryParameterDefaulted_WithEachKindOfConstant_IsVerified() {
    var type = new IrClassType("T");
    type.Inherit(null, []);
    type.Define([]);
    type.DefineMembers([], [], [], []);
    IrLocal[] parameters = [new("n", IrType.F64), new("s", IrType.String), new("o", IrType.Optional(IrType.I32)), new("t", IrType.Object(type))];
    var function = new IrFunction("all", true, IrType.Void, parameters, [], new IrBlock([])) {
      Defaults = [new IrConst(IrType.F64, 0), new IrStrConst("x"), new IrNone(IrType.Optional(IrType.I32)), new IrNull(IrType.Object(type))]
    };
    Assert.That(Problems(new IrModule("M", [function]) { Types = [type] }), Is.Empty);
  }

  private static IEnumerable<TestCaseData> Broken() {
    TestCaseData Case(string name, Func<Built, IrModule> make, string message) => new TestCaseData(make, message).SetName("Refused_" + name);
    IrModule With(Built built, int index, Func<IrFunction, IrFunction> change) {
      built.Functions[index] = change(built.Functions[index]);
      return built.Module();
    }

    yield return Case("ADefaultThatIsNoConstant", built => With(built, 0, function => function with { Defaults = [new IrLocalRef(function.Parameters[0])] }), "defaults");
    yield return Case("ADefaultOfAnotherType", built => With(built, 0, function => function with { Defaults = [new IrConst(IrType.I64, 2)] }), "defaults");
    yield return Case("MoreDefaultsThanParameters", built => With(built, 1, function => function with { Defaults = [new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 2)] }), "defaults");
    yield return Case("AnOverloadOfItself", built => With(built, 1, function => function with { OverloadOf = "f_1" }), "an overload of 'f_1'");
    yield return Case("AnOverloadOfNothing", built => With(built, 1, function => function with { OverloadOf = "missing" }), "an overload of 'missing'");
    yield return Case("AnOverloadOfAnOverload", built => {
      built.Functions.Add(built.Functions[1] with { Name = "f_2", OverloadOf = "f_1", Parameters = [] });
      return built.Module();
    }, "an overload of 'f_1'");
    yield return Case("AnOverloadWithTheSameParameters", built => With(built, 1, function => function with { Parameters = built.Functions[0].Parameters }), "an overload of 'f'");
    yield return Case("ANestedTypeWithoutAName", _ => Nested(built => new IrNesting("", built.Outer)), "a nested declaration");
    yield return Case("ATypeInAnEnum", _ => Nested(built => new IrNesting("Inner", built.Mode)), "a nested declaration");
    yield return Case("ATypeInATypeOfAnotherModule", _ => Nested(_ => new IrNesting("Inner", new IrClassType("Elsewhere"))), "a nested declaration");
    yield return Case("ATypeInItself", _ => Nested(built => new IrNesting("Inner", built.Inner)), "a nested declaration");
    yield return Case("AConstantGlobalOfAComputedValue", built => {
      built.Globals[1] = built.Globals[1] with { Initializer = new IrBinary(IrBinaryOp.Add, new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 2)), Mutability = IrGlobalMutability.Constant };
      return built.Module();
    }, "a constant global");
    yield return Case("AReadOnlyGlobalWithoutAnInitializer", built => {
      built.Globals[1] = built.Globals[1] with { Initializer = null };
      return built.Module();
    }, "a readonly global");
    yield return Case("AReadOnlyGlobalThatAFunctionWrites", built => {
      built.Functions.Add(new IrFunction("w", true, IrType.Void, [], [], new IrBlock([new IrIf(new IrConst(IrType.Bool, 1), new IrBlock([new IrGlobalAssign(built.Globals[1], new IrConst(IrType.I32, 1))]), null)])));
      return built.Module();
    }, "a readonly global");
  }

  /// <summary>The module with Inner placed elsewhere than in Outer.</summary>
  private static IrModule Nested(Func<Built, IrNesting> nesting) {
    var built = new Built(nest: false);
    built.Inner.Nest(nesting(built));
    return built.Module();
  }

  [TestCaseSource(nameof(Broken))]
  public void AMisusedSurface_IsRefused(Func<Built, IrModule> make, string message)
    => Assert.That(Problems(make(new Built())), Has.Some.Contains(message));

  // A cycle of two: each stands in the other.
  [Test]
  public void TwoTypesInEachOther_AreRefused() {
    var built = new Built(nest: false);
    built.Inner.Nest(new IrNesting("Inner", built.Outer));
    built.Outer.Nest(new IrNesting("Outer", built.Inner));
    Assert.That(Problems(built.Module()), Has.Some.Contains("a nested declaration"));
  }

}
