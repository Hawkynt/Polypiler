using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Optional;

/// <summary>
/// An optional of several missing values written as a variant (#2029, step 2c): what a backend that
/// writes variants but not such optionals writes instead. The variant holds <c>Empty</c>, <c>Null</c> and
/// <c>undefined</c> as tags of their own, so the module computes what the module computes; a set the
/// variant cannot hold is refused by name.
/// </summary>
[TestFixture]
public sealed class IrMissingSetsVariantTests {

  private static IrType Number => IrMissingSetsLoweringTests.Number;

  /// <summary>Happy path and every equivalence class: null, undefined, empty and a value give the same sum as variants.</summary>
  [Test]
  public void TheVariantModule_ComputesWhatTheModuleComputes() {
    var module = IrMissingSetsLoweringTests.Scenario();
    var variants = IrMissingSets.ToVariants(module);
    Assert.That(IrVerifier.Verify(variants), Is.Empty);
    Assert.That(IrMissingSets.Of(variants), Is.Empty);
    foreach (var argument in IrMissingSetsLoweringTests.Arguments)
      Assert.That(IrInterpreter.Call(variants, "F", [argument]), Is.EqualTo(IrInterpreter.Call(module, "F", [argument])), argument.ToString(System.Globalization.CultureInfo.InvariantCulture));
  }

  /// <summary>The places of the set are variants; a variable and a global that start without a value start as the first missing value, null.</summary>
  [Test]
  public void ThePlaces_AreVariants_AndStartAsTheFirstMissingValue() {
    var variants = IrMissingSets.ToVariants(IrMissingSetsLoweringTests.Scenario());
    Assert.That(variants.Globals.Where(global => global.Name is "unset" or "five").Select(global => (global.Type, global.Initializer)),
      Is.EqualTo(new[] { (IrType.Variant, (IrExpr?)new IrVariantOf(IrVariantTag.Null, null)), (IrType.Variant, new IrVariantOf(IrVariantTag.Null, null)) }));
    var f = variants.Functions[0];
    Assert.That(f.Locals.Where(local => local.Name is "x" or "y" or "z").Select(local => local.Type), Has.All.EqualTo(IrType.Variant));
    Assert.That(IrClosures.Within(f.Body).OfType<IrDeclare>().Where(declare => declare.Local.Name is "y" or "z").Select(declare => declare.Initializer),
      Has.All.EqualTo(new IrVariantOf(IrVariantTag.Null, null)));
    Assert.That(variants.Functions.Single(function => function.Name == "G").ReturnType, Is.EqualTo(IrType.Variant));
  }

  /// <summary>Error path: an untested unwrap of a missing value traps as variant as it did as optional; of a value it is the value.</summary>
  [Test]
  public void AnUntestedUnwrap_TrapsOnAMissingValue() {
    var variants = IrMissingSets.ToVariants(IrMissingSetsLoweringTests.Scenario());
    Assert.That(IrInterpreter.Call(variants, "U", [4.0]), Is.EqualTo(4.0));
    Assert.That(() => IrInterpreter.Call(variants, "U", [1.0]), Throws.TypeOf<IrTrapException>());
  }

  /// <summary>A string set: its value is the variant of a string, its missing values their tags.</summary>
  [Test]
  public void AStringSet_IsAVariantOfAString() {
    var text = IrType.Optional(IrType.String, IrMissing.Undefined | IrMissing.Empty);
    var n = new IrLocal("n", IrType.I32);
    var s = new IrLocal("s", text);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.String, [n], [s], new IrBlock([
      new IrDeclare(s, new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(n), new IrConst(IrType.I32, 0)), new IrNone(text) { Missing = IrMissing.Empty },
        new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(n), new IrConst(IrType.I32, 1)), new IrNone(text) { Missing = IrMissing.Undefined }, new IrSome(new IrStrConst("v"), text.Missing)))),
      new IrReturn(new IrConditional(new IrIsNone(new IrLocalRef(s)) { Missing = IrMissing.Empty }, new IrStrConst("empty"), new IrCoalesce(new IrLocalRef(s), new IrStrConst("undefined"))))]))]);
    var variants = IrMissingSets.ToVariants(module);
    Assert.That(IrVerifier.Verify(variants), Is.Empty);
    Assert.That(new[] { 0, 1, 2 }.Select(argument => IrInterpreter.Call(variants, "F", [argument])), Is.EqualTo(new[] { "empty", "undefined", "v" }));
  }

  /// <summary>A module without an optional of several missing values is the same module, and nothing is refused.</summary>
  [Test]
  public void AModuleWithoutOne_IsTheSame() {
    var x = new IrLocal("x", IrType.Optional(IrType.F64));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [], [x], new IrBlock([new IrDeclare(x, null), new IrReturn(new IrIsNone(new IrLocalRef(x)))]))]);
    Assert.That(IrMissingSets.ToVariants(module), Is.SameAs(module));
    Assert.That(IrMissingSets.VariantRefusals(module, "go"), Is.Empty);
  }

  /// <summary>
  /// Boundaries of the optionals a backend writes: an optional of <c>Empty</c> alone stays by default and
  /// becomes a variant where only those of <c>Null</c> are written, one of <c>Null</c> alone stays there and
  /// becomes a variant where none is written, and one whose value has no tag stays.
  /// </summary>
  [Test]
  public void AnOptionalOfOneMissingValue_IsAVariant_WhereItIsNotWritten() {
    static IrModule Of(IrType type, IrExpr some) {
      var x = new IrLocal("x", type);
      var n = new IrLocal("n", IrType.I32);
      return new IrModule("M", [new IrFunction("F", true, IrType.Bool, [n], [x], new IrBlock([
        new IrDeclare(x, null),
        new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(n), new IrConst(IrType.I32, 1)), new IrBlock([new IrAssign(x, new IrSome(some, type.Missing))]), null),
        new IrReturn(new IrIsNone(new IrLocalRef(x)))]))]);
    }

    var empty = Of(IrType.Optional(IrType.I32, IrMissing.Empty), new IrConst(IrType.I32, 5));
    Assert.That(IrMissingSets.ToVariants(empty), Is.SameAs(empty));
    var variants = IrMissingSets.ToVariants(empty, type => type.Missing == IrMissing.Null);
    Assert.That(IrVerifier.Verify(variants), Is.Empty);
    Assert.That(variants.Functions[0].Locals.Single(local => local.Name == "x").Type, Is.EqualTo(IrType.Variant));
    Assert.That(IrClosures.Within(variants.Functions[0].Body).OfType<IrDeclare>().Single(declare => declare.Local.Name == "x").Initializer, Is.EqualTo(new IrVariantOf(IrVariantTag.Empty, null)));
    Assert.That(new[] { 0, 1 }.Select(argument => IrInterpreter.Call(variants, "F", [argument])), Is.EqualTo(new[] { true, false }));
    var plain = Of(IrType.Optional(IrType.I32), new IrConst(IrType.I32, 5));
    Assert.That(IrMissingSets.ToVariants(plain, type => type.Missing == IrMissing.Null), Is.SameAs(plain));
    var all = IrMissingSets.ToVariants(plain, _ => false);
    Assert.That(all.Functions[0].Locals.Single(local => local.Name == "x").Type, Is.EqualTo(IrType.Variant));
    Assert.That(new[] { 0, 1 }.Select(argument => IrInterpreter.Call(all, "F", [argument])), Is.EqualTo(new[] { true, false }));
    var record = IrType.Struct(new IrStructType("R", [new IrField("v", IrType.I32, true)]));
    var held = new IrLocal("held", IrType.Optional(record, IrMissing.Empty));
    var untagged = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [], [held], new IrBlock([new IrDeclare(held, null), new IrReturn(new IrIsNone(new IrLocalRef(held)))]))]) {
      Types = [record.Declaration!]
    };
    Assert.That(IrMissingSets.ToVariants(untagged, _ => false), Is.SameAs(untagged));
  }

  /// <summary>Error path: a set whose value has no tag of the variant is refused by name, and never written half lowered.</summary>
  [Test]
  public void ASetWithoutATag_IsRefused() {
    var record = IrType.Struct(new IrStructType("R", [new IrField("v", IrType.I32, true)]));
    var held = new IrLocal("held", IrType.Optional(record, IrMissing.Null | IrMissing.Empty));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [], [held], new IrBlock([new IrDeclare(held, null), new IrReturn(new IrIsNone(new IrLocalRef(held)))]))]) {
      Types = [record.Declaration!]
    };
    Assert.That(IrMissingSets.VariantRefusals(module, "go").Select(refusal => (refusal.Code, refusal.Message)), Is.EqualTo(new[] {
      ("PLY0102", "'R?{null|empty}', an optional of several missing values, cannot be written by the go backend: its value has no variant to hold it")
    }));
    Assert.That(() => IrMissingSets.ToVariants(module), Throws.ArgumentException.With.Message.Contains("its value has no variant to hold it"));
  }

  /// <summary>Error path: a field of such a type is refused for the variant as for every backend.</summary>
  [Test]
  public void AFieldOfTheSet_IsRefused() {
    var record = new IrStructType("R", [new IrField("v", Number, false)]);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]))]) { Types = [record] };
    Assert.That(IrMissingSets.VariantRefusals(module, "go").Select(refusal => refusal.Message), Has.Exactly(1).Contains("in the field 'R.v'"));
  }

  [Test]
  public void ANullModule_IsRefused() {
    Assert.That(() => IrMissingSets.ToVariants(null!), Throws.ArgumentNullException);
    Assert.That(() => IrMissingSets.VariantRefusals(null!, "go"), Throws.ArgumentNullException);
  }

}
