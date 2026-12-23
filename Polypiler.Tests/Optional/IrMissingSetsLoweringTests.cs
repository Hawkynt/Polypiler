using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Optional;

/// <summary>
/// An optional of several missing values written as the struct of its missing value and its value
/// (#2029, step 2a): what a backend whose optional has one absent value writes instead. The lowered
/// module computes what the module computes, and a backend that writes neither form refuses the
/// type by name before it writes anything.
/// </summary>
[TestFixture]
public sealed class IrMissingSetsLoweringTests {

  /// <summary>The optional of a number that may be null, undefined or empty: VBScript's and JavaScript's variable together.</summary>
  public static readonly IrType Number = IrType.Optional(IrType.F64, IrMissings.All);

  public static IrConst D(double value) => new(IrType.F64, IrOperators.Bits(IrType.F64, value));

  private static IrConditional Flag(IrExpr condition, double weight) => new(condition, D(weight), D(0));

  private static IrBinary Sum(params IrExpr[] terms) => (IrBinary)terms.Skip(1).Aggregate(terms[0], (left, right) => new IrBinary(IrBinaryOp.Add, left, right));

  private static IrExpr Less(IrExpr left, double right) => new IrBinary(IrBinaryOp.Less, left, D(right));

  /// <summary>
  /// <c>F(n)</c> makes null below 1, undefined below 2, empty below 3 and <c>n * 2</c> otherwise, and
  /// sums what every node of the optional says of it: the tests for each missing value and for any,
  /// both kinds of <c>??</c>, a tested unwrap, a variable and a global that start without a value, a
  /// global that starts with one, a call as the operand and a lambda that reads one. <c>U(n)</c>
  /// unwraps it untested; <c>G(n)</c> is <c>n</c> from 3 on and empty below.
  /// </summary>
  public static IrModule Scenario() {
    var unset = new IrGlobal("unset", Number, null);
    var five = new IrGlobal("five", Number, null);
    var unsetMissing = new IrGlobal("unsetMissing", IrType.I32, new IrConst(IrType.I32, 0));
    var n = new IrLocal("n", IrType.F64);
    var x = new IrLocal("x", Number);
    var y = new IrLocal("y", Number);
    var z = new IrLocal("z", Number);
    var later = new IrLocal("later", IrType.Function(IrType.F64));
    IrExpr Made() => new IrConditional(Less(new IrLocalRef(n), 1), new IrNone(Number) { Missing = IrMissing.Null },
      new IrConditional(Less(new IrLocalRef(n), 2), new IrNone(Number) { Missing = IrMissing.Undefined },
        new IrConditional(Less(new IrLocalRef(n), 3), new IrNone(Number) { Missing = IrMissing.Empty },
          new IrSome(new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(n), D(2)), IrMissings.All))));
    IrExpr X() => new IrLocalRef(x);
    IrExpr G(IrExpr argument) => new IrCall("G", Number, [argument]);
    var lambda = new IrLambda(IrType.Function(IrType.F64), [], [], [], new IrBlock([new IrReturn(new IrCoalesce(G(D(0.5)), D(-2)))]));
    var f = new IrFunction("F", true, IrType.F64, [n], [x, y, z, later], new IrBlock([
      new IrDeclare(x, Made()),
      new IrDeclare(y, null),
      new IrDeclare(later, lambda),
      new IrGlobalAssign(five, new IrSome(D(5), IrMissings.All)),
      new IrGlobalAssign(five, new IrCoalesce(new IrGlobalRef(five), new IrNone(Number) { Missing = IrMissing.Empty })),
      new IrIf(Less(new IrLocalRef(n), 0), new IrBlock([new IrDeclare(z, null), new IrAssign(y, new IrLocalRef(z))]), new IrBlock([])),
      new IrReturn(Sum(
        Flag(new IrIsNone(X()), 1),
        Flag(new IrIsNone(X()) { Missing = IrMissing.Null }, 2),
        Flag(new IrIsNone(X()) { Missing = IrMissing.Undefined }, 4),
        Flag(new IrIsNone(X()) { Missing = IrMissing.Empty | IrMissing.Undefined }, 8),
        new IrBinary(IrBinaryOp.Multiply, new IrCoalesce(X(), D(-1)), D(16)),
        new IrConditional(new IrIsNone(X()), D(0), new IrUnwrap(X()) { IsTested = true }),
        Flag(new IrIsNone(new IrLocalRef(y)) { Missing = IrMissing.Null }, 1000),
        Flag(new IrIsNone(new IrGlobalRef(unset)) { Missing = IrMissing.Null }, 2000),
        new IrConvert(IrType.F64, new IrGlobalRef(unsetMissing), IrConversion.Wrap),
        new IrUnwrap(new IrGlobalRef(five)) { IsTested = true },
        new IrBinary(IrBinaryOp.Multiply, new IrUnwrap(new IrCoalesce(G(new IrLocalRef(n)), new IrSome(D(7), IrMissings.All))) { IsTested = true }, D(10000)),
        new IrBinary(IrBinaryOp.Multiply, new IrCoalesce(G(new IrLocalRef(n)), D(-3)), D(100000)),
        new IrBinary(IrBinaryOp.Multiply, new IrInvoke(IrType.F64, new IrLocalRef(later), []), D(1000000))))
    ]));
    var m = new IrLocal("m", IrType.F64);
    var g = new IrFunction("G", false, Number, [m], [], new IrBlock([
      new IrReturn(new IrConditional(Less(new IrLocalRef(m), 3), new IrNone(Number) { Missing = IrMissing.Empty }, new IrSome(new IrLocalRef(m), IrMissings.All)))]));
    var k = new IrLocal("k", IrType.F64);
    var held = new IrLocal("held", Number);
    var u = new IrFunction("U", true, IrType.F64, [k], [held], new IrBlock([
      new IrDeclare(held, G(new IrLocalRef(k))),
      new IrReturn(new IrUnwrap(new IrLocalRef(held)))]));
    return new IrModule("M", [f, g, u]) { Globals = [unset, five, unsetMissing] };
  }

  /// <summary>The arguments of <c>F</c>: one per kind of what it holds, and the boundaries between them.</summary>
  public static readonly double[] Arguments = [0.5, 1, 1.5, 2, 2.5, 3, 4];

  [Test]
  public void TheScenario_IsWellTypedAndHoldsTheSet() {
    var module = Scenario();
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrMissingSets.Of(module), Is.EqualTo(new[] { "f64?{null|undefined|empty}" }));
  }

  /// <summary>Happy path and every equivalence class: null, undefined, empty and a value give the same sum lowered as before.</summary>
  [Test]
  public void TheLoweredModule_ComputesWhatTheModuleComputes() {
    var module = Scenario();
    var lowered = IrMissingSets.ToStructs(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    Assert.That(IrMissingSets.Of(lowered), Is.Empty);
    foreach (var argument in Arguments)
      Assert.That(IrInterpreter.Call(lowered, "F", [argument]), Is.EqualTo(IrInterpreter.Call(module, "F", [argument])), argument.ToString(System.Globalization.CultureInfo.InvariantCulture));
  }

  /// <summary>The sums by hand: each missing value answers its own test and the test for any, a value none.</summary>
  [TestCase(0.5, 1 + 2 - 16 + 1000 + 2000 + 5 + 70000 - 300000 - 2000000)]
  [TestCase(1.5, 1 + 4 + 8 - 16 + 1000 + 2000 + 5 + 70000 - 300000 - 2000000)]
  [TestCase(2.5, 1 + 8 - 16 + 1000 + 2000 + 5 + 70000 - 300000 - 2000000)]
  [TestCase(4, 128 + 8 + 1000 + 2000 + 5 + 40000 + 400000 - 2000000)]
  public void TheSums_AreTheExpectedOnes(double argument, double expected)
    => Assert.That(IrInterpreter.Call(IrMissingSets.ToStructs(Scenario()), "F", [argument]), Is.EqualTo(expected));

  /// <summary>Error path: an untested unwrap of a missing value traps lowered as it did before; of a value it is the value.</summary>
  [Test]
  public void AnUntestedUnwrap_TrapsOnAMissingValue() {
    var lowered = IrMissingSets.ToStructs(Scenario());
    Assert.That(IrInterpreter.Call(lowered, "U", [4.0]), Is.EqualTo(4.0));
    Assert.That(() => IrInterpreter.Call(lowered, "U", [1.0]), Throws.TypeOf<IrTrapException>());
    Assert.That(() => IrInterpreter.Call(Scenario(), "U", [1.0]), Throws.TypeOf<IrTrapException>());
  }

  /// <summary>The struct: its name, its two fields, value semantics, the variables and globals that start as the first missing value.</summary>
  [Test]
  public void TheStruct_IsOneEquatableDeclarationOfTwoFields() {
    var lowered = IrMissingSets.ToStructs(Scenario());
    var declaration = lowered.Types.OfType<IrStructType>().Single();
    Assert.That((declaration.Name, declaration.IsEquatable), Is.EqualTo(("Missing_f64", true)));
    Assert.That(declaration.Fields.Select(field => (field.Name, field.Type)), Is.EqualTo(new[] { (IrMissingSets.MissingField, IrType.I32), (IrMissingSets.ValueField, IrType.F64) }));
    Assert.That(lowered.Globals.Select(global => (global.Name, global.Type)), Is.EqualTo(new[] {
      ("unsetMissing1", IrType.I32), ("unsetValue", IrType.F64), ("fiveMissing", IrType.I32), ("fiveValue", IrType.F64), ("unsetMissing", IrType.I32)
    }));
    Assert.That(lowered.Globals[0].Initializer, Is.EqualTo(new IrConst(IrType.I32, 1)));
    var f = lowered.Functions[0];
    Assert.That(IrClosures.Within(f.Body).OfType<IrDeclare>().Where(declare => declare.Local.Name is "y" or "z").Select(declare => declare.Initializer?.GetType()), Is.EqualTo(new[] { typeof(IrStructNew), typeof(IrStructNew) }));
    Assert.That(f.Locals.Select(local => local.Name), Does.Contain("$missing0"));
    var claimed = IrTree.Nodes(f.Body).OfType<IrLambda>().Single();
    Assert.That(claimed.Locals.Select(local => local.Name), Has.Exactly(1).StartsWith("$missing"));
  }

  /// <summary>The name of the struct of a type that is no plain word.</summary>
  [Test]
  public void TheNameOfTheStruct_IsMadeOfLettersAndDigits() {
    var bytes = new IrLocal("bytes", IrType.Optional(IrType.Array(IrType.U8), IrMissing.Null | IrMissing.Empty));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [], [bytes], new IrBlock([
      new IrDeclare(bytes, null),
      new IrReturn(new IrIsNone(new IrLocalRef(bytes)) { Missing = IrMissing.Null })]))]);
    var lowered = IrMissingSets.ToStructs(module);
    Assert.That(lowered.Types.Single().Name, Is.EqualTo("Missing_u8_arr_null_empty"));
    Assert.That(IrInterpreter.Call(lowered, "F", []), Is.True);
  }

  /// <summary>A module without an optional of several missing values is the same module.</summary>
  [Test]
  public void AModuleWithoutOne_IsTheSame() {
    var x = new IrLocal("x", IrType.Optional(IrType.F64));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [], [x], new IrBlock([new IrDeclare(x, null), new IrReturn(new IrIsNone(new IrLocalRef(x)))]))]);
    Assert.That(IrMissingSets.ToStructs(module), Is.SameAs(module));
    Assert.That(IrMissingSets.Refusals(module, "go"), Is.Empty);
  }

  /// <summary>
  /// Every place a type is named: a global, a field of a declaration, a parameter, a result, a node,
  /// the parameters and the result of a function type, an element and a key; each set once, in the
  /// order it is met.
  /// </summary>
  [Test]
  public void TheSets_AreFoundWhereverTheyAreNamed() {
    var both = IrType.Optional(IrType.I32, IrMissing.Null | IrMissing.Undefined);
    var empty = IrType.Optional(IrType.String, IrMissing.Undefined | IrMissing.Empty);
    var record = new IrStructType("R", [new IrField("v", IrType.Optional(IrType.Bool, IrMissings.All), false)]);
    var callback = new IrLocal("callback", IrType.Function(IrType.I32, both));
    var listed = new IrLocal("listed", IrType.List(empty));
    var keyed = new IrLocal("keyed", IrType.Map(both, IrType.I32, MapOrder.Insertion));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [callback, listed, keyed], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]))]) {
      Globals = [new IrGlobal("g", both, null), new IrGlobal("h", IrType.Optional(IrType.I32), null)],
      Types = [record]
    };
    Assert.That(IrMissingSets.Of(module), Is.EqualTo(new[] { "i32?{null|undefined}", "bool?{null|undefined|empty}", "str?{undefined|empty}" }));
    Assert.That(IrMissingSets.Refusals(module, "go").Select(refusal => (refusal.Code, refusal.Message)), Is.EqualTo(new[] {
      ("PLY0103", "'i32?{null|undefined}', an optional of several missing values, cannot be written by the go backend"),
      ("PLY0103", "'bool?{null|undefined|empty}', an optional of several missing values, cannot be written by the go backend"),
      ("PLY0103", "'str?{undefined|empty}', an optional of several missing values, cannot be written by the go backend")
    }));
  }

  [Test]
  public void ANullModule_IsRefused() {
    Assert.That(() => IrMissingSets.Of(null!), Throws.ArgumentNullException);
    Assert.That(() => IrMissingSets.ToStructs(null!), Throws.ArgumentNullException);
  }

  /// <summary><c>F(n)</c>: a number that is Empty below 1, Null below 2 and <c>n</c> otherwise, as Visual Basic's variable holds it; 0, 1 and 2 by which.</summary>
  private static IrModule Visual() {
    var set = IrType.Optional(IrType.F64, IrMissing.Null | IrMissing.Empty);
    var n = new IrLocal("n", IrType.F64);
    var x = new IrLocal("x", set);
    return new IrModule("M", [new IrFunction("F", true, IrType.F64, [n], [x], new IrBlock([
      new IrDeclare(x, null),
      new IrIf(Less(new IrLocalRef(n), 2), new IrBlock([new IrIf(Less(new IrLocalRef(n), 1), new IrBlock([]), new IrBlock([new IrAssign(x, new IrNone(set) { Missing = IrMissing.Null })]))]),
        new IrBlock([new IrAssign(x, new IrSome(new IrLocalRef(n), set.Missing))])),
      new IrReturn(new IrConditional(new IrIsNone(new IrLocalRef(x)) { Missing = IrMissing.Empty }, D(0), new IrConditional(new IrIsNone(new IrLocalRef(x)), D(1), new IrUnwrap(new IrLocalRef(x)) { IsTested = true })))
    ]))]);
  }

  /// <summary>
  /// A backend that writes neither form is given the set as a variant (#2029, step 2c): VBScript writes
  /// it; Go, which writes no variant, refuses the variant by name, exit code 3, and writes nothing.
  /// </summary>
  [TestCase("vbscript", 0, "")]
  [TestCase("javascript", 0, "")]
  [TestCase("go", 3, "polypiler: error PLY2150: type 'variant' has no Go representation")]
  public void ABackendWithoutTheSet_IsGivenAVariant(string backend, int exit, string error) {
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    try {
      using var output = new StringWriter();
      using var errors = new StringWriter();
      var options = new Dictionary<string, string> { ["--to"] = backend, ["--output"] = directory };
      Assert.That(TranslateCommand.Emit(Visual(), options, output, errors), Is.EqualTo(exit), errors.ToString());
      Assert.That(errors.ToString(), exit == 0 ? Is.Empty : Does.Contain(error));
      Assert.That(errors.ToString(), Does.Not.Contain("PLY0103"));
      Assert.That(Directory.Exists(directory), Is.EqualTo(exit == 0));
    } finally {
      if (Directory.Exists(directory))
        Directory.Delete(directory, true);
    }
  }

  /// <summary>A module whose class holds a field, or a static field, of such a type: not lowered yet.</summary>
  private static IrModule Boxed(bool asStatic) {
    var type = new IrClassType("Box");
    var field = new IrField("held", Number, false);
    var shared = new IrGlobal("Box.shared", Number, null);
    type.Define(asStatic ? [] : [field]);
    type.DefineMembers([], [], [], asStatic ? [shared] : []);
    return new IrModule("M", [new IrFunction("F", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]))]) {
      Types = [type],
      Globals = asStatic ? [shared] : []
    };
  }

  /// <summary>Error path: every backend refuses a field of such a type by name, the ones that write the set too; none writes anything.</summary>
  [TestCase("javascript", false, "'f64?{null|undefined|empty}', an optional of several missing values, in the field 'Box.held' cannot be written by the javascript backend yet")]
  [TestCase("csharp", false, "'f64?{null|undefined|empty}', an optional of several missing values, in the field 'Box.held' cannot be written by the csharp backend yet")]
  [TestCase("python", true, "'f64?{null|undefined|empty}', an optional of several missing values, in the field 'Box.Box.shared' cannot be written by the python backend yet")]
  [TestCase("go", false, "'f64?{null|undefined|empty}', an optional of several missing values, in the field 'Box.held' cannot be written by the go backend yet")]
  public void AFieldOfTheSet_IsRefusedByEveryBackend(string backend, bool asStatic, string message) {
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      var options = new Dictionary<string, string> { ["--to"] = backend, ["--output"] = directory };
      Assert.That(TranslateCommand.Emit(Boxed(asStatic), options, output, error), Is.EqualTo(TranslateCommand.UnsupportedConstruct));
      Assert.That((output.ToString(), error.ToString().TrimEnd()), Is.EqualTo(("", "polypiler: error PLY0103: " + message)));
      Assert.That(Directory.Exists(directory), Is.False);
    } finally {
      if (Directory.Exists(directory))
        Directory.Delete(directory, true);
    }
  }

  /// <summary>Error path: the lowering never gives a backend a module with such a field half lowered.</summary>
  [Test]
  public void AFieldOfTheSet_IsNotLoweredHalfway() {
    Assert.That(() => IrMissingSets.ToStructs(Boxed(false)), Throws.ArgumentException.With.Message.StartsWith("'f64?{null|undefined|empty}', an optional of several missing values, in the field 'Box.held' is not lowered yet"));
    Assert.That(IrMissingSets.FieldRefusals(Scenario(), "csharp"), Is.Empty);
  }

  /// <summary>
  /// <c>P(x)</c>, public: 1 where <c>x</c> is null, 2 where it is undefined, <c>x * 2</c> otherwise; the
  /// result is none where <c>x</c> is 0.
  /// </summary>
  public static IrModule Public() {
    var x = new IrLocal("x", Number);
    IrExpr X() => new IrLocalRef(x);
    var value = new IrBinary(IrBinaryOp.Multiply, new IrUnwrap(X()) { IsTested = true }, D(2));
    return new IrModule("M", [new IrFunction("P", true, Number, [x], [], new IrBlock([
      new IrReturn(new IrConditional(new IrIsNone(X()) { Missing = IrMissing.Null }, new IrSome(D(1), IrMissings.All),
        new IrConditional(new IrIsNone(X()), new IrSome(D(2), IrMissings.All),
          new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrUnwrap(X()) { IsTested = true }, D(0)), new IrNone(Number) { Missing = IrMissing.Empty }, new IrSome(value, IrMissings.All)))))
    ]))]);
  }

  /// <summary>
  /// A public function keeps the optional of null alone at its boundary, as a caller of the target has
  /// it: null in is the first missing value, any missing value out is null. The function itself stays, private.
  /// </summary>
  [Test]
  public void APublicFunction_TakesAndGivesTheOptionalOfNull() {
    var module = Public();
    var lowered = IrMissingSets.ToStructs(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    Assert.That(lowered.Functions.Select(function => (function.Name, function.IsPublic)), Is.EqualTo(new[] { ("PSets", false), ("P", true) }));
    var boundary = lowered.Functions[1];
    Assert.That((boundary.Parameters.Single().Type, boundary.ReturnType), Is.EqualTo((IrType.Optional(IrType.F64), IrType.Optional(IrType.F64))));
    foreach (var argument in new object?[] { null, 0.0, 3.0 })
      Assert.That(IrInterpreter.Call(lowered, "P", [argument!]), Is.EqualTo(IrInterpreter.Call(module, "P", [argument!])), $"{argument}");
    Assert.That(IrInterpreter.Call(lowered, "P", [3.0]), Is.EqualTo(6.0));
    Assert.That(IrInterpreter.Call(lowered, "P", [0.0]), Is.Null);
  }

  /// <summary>Boundary: the name of the function behind a boundary is one the module does not have yet; a method of a class keeps its sets.</summary>
  [Test]
  public void TheFunctionBehindTheBoundary_HasANameOfItsOwn() {
    var module = Public();
    var taken = module with { Functions = [.. module.Functions, new IrFunction("PSets", false, IrType.I32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]))] };
    Assert.That(IrMissingSets.ToStructs(taken).Functions.Select(function => function.Name), Is.EqualTo(new[] { "PSets1", "P", "PSets" }));
    var y = new IrLocal("y", Number);
    var procedure = new IrFunction("Q", true, IrType.Void, [y], [], new IrBlock([]));
    Assert.That(IrMissingSets.ToStructs(new IrModule("M", [procedure])).Functions.Select(function => (function.Name, function.ReturnType)), Is.EqualTo(new[] { ("QSets", IrType.Void), ("Q", IrType.Void) }));
  }

}
