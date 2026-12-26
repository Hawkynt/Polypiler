using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The equality by value in Go (#3614): of records, held through a pointer, and of structs, with a field of
/// every type either may have. <c>be-go-record-equality.feature</c> compares what the packages compute with .NET.
/// </summary>
[TestFixture]
public sealed class RecordEqualityTests {

  private static readonly IrType _ints = IrType.Array(IrType.I32);

  private static IrClassType Record(string name, params IrField[] fields) {
    var record = new IrClassType(name) { IsRecord = true };
    record.Define(fields);
    record.DefineMembers([], [], [], []);
    return record;
  }

  private static IrStructType Struct(string name, params IrField[] fields) {
    var structure = new IrStructType(name);
    structure.Define(fields);
    return structure;
  }

  private static IrField Field(string name, IrType type) => new(name, type, false);

  /// <summary>A function that compares two parameters of a type.</summary>
  private static IrFunction Compares(IrType type, string name = "same") {
    var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
    return GoIr.Function(name, IrType.Bool, [a, b], new IrReturn(new IrStructEquals(GoIr.R(a), GoIr.R(b))));
  }

  private static string Emit(IrType type, params IrTypeDeclaration[] types) => GoIr.Emit(new IrModule("M", [Compares(type)]) { Types = types });

  /// <summary>What the generated equality of a type returns.</summary>
  private static string Equality(string text, string type) => text.Split($"func plyEqual{type}(")[1].Split("return ")[1].Split('\n')[0];

  [Test]
  public void RecordsOfPlainFields_AreComparedAsStructsBehindTheTestForNil() {
    var step = Record("Step", Field("start", IrType.I32), Field("last", IrType.Bool));
    var text = GoIr.Emit(new IrModule("M", [Compares(IrType.Object(step)), Compares(IrType.Object(step), "again")]) { Types = [step] });
    Assert.That(text, Does.Contain("return plyEqualStep(a, b)"));
    Assert.That(text, Does.Contain("func plyEqualStep(a, b *Step) bool {\n\treturn a == b || a != nil && b != nil && *a == *b\n}"));
    Assert.That(text.Split("func plyEqualStep"), Has.Length.EqualTo(2), "one function for a class");
  }

  [Test]
  public void ATestForNull_IsOneForNil() {
    var step = Record("Step", Field("start", IrType.I32));
    var type = IrType.Object(step);
    var a = new IrLocal("a", type);
    string Of(IrExpr value) => GoIr.Emit(new IrModule("M", [GoIr.Function("f", IrType.Bool, [a], new IrReturn(value))]) { Types = [step] }).Split("func F(")[1];
    var none = new IrNull(type);
    Assert.Multiple(() => {
      Assert.That(Of(new IrStructEquals(GoIr.R(a), none)), Does.Contain("return a == nil").And.Not.Contain("plyEqual"));
      Assert.That(Of(new IrStructEquals(none, GoIr.R(a))), Does.Contain("return nil == a").And.Not.Contain("plyEqual"));
      Assert.That(Of(new IrUnary(IrUnaryOp.LogicalNot, new IrStructEquals(GoIr.R(a), none))), Does.Contain("return a != nil"));
      Assert.That(Of(new IrStructEquals(none, none)), Does.Contain("return true"));
    });
  }

  [Test]
  public void EveryField_IsComparedAsTheIrSays() {
    var point = Struct("Point", Field("x", IrType.I32));
    var weight = Struct("Weight", Field("value", IrType.F64));
    var box = new IrClassType("Box");
    box.Define([Field("size", IrType.I32)]);
    box.DefineMembers([], [], [], []);
    var chain = new IrClassType("Chain") { IsRecord = true };
    chain.Define([Field("next", IrType.Object(chain))]);
    chain.DefineMembers([], [], [], []);
    void Compared(IrType type, string expected) {
      var note = Record("Note", Field("f", type), Field("g", IrType.F32));
      Assert.That(Equality(Emit(IrType.Object(note), point, weight, box, chain, note), "Note"),
        Is.EqualTo($"a == b || a != nil && b != nil && {expected} && (a.G == b.G || a.G != a.G && b.G != b.G)"), $"{type}");
    }

    Assert.Multiple(() => {
      Compared(IrType.I64, "a.F == b.F");
      Compared(IrType.F64, "(a.F == b.F || a.F != a.F && b.F != b.F)");
      Compared(IrType.Struct(point), "a.F == b.F");
      Compared(IrType.Struct(weight), "plyEqualWeight(a.F, b.F)");
      Compared(IrType.Object(chain), "plyEqualChain(a.F, b.F)");
      Compared(IrType.Object(box), "a.F == b.F");
      Compared(_ints, "plySameInt32s(a.F, b.F)");
      Compared(IrType.Optional(IrType.I32), "(a.F == b.F || a.F != nil && b.F != nil && *a.F == *b.F)");
      Compared(IrType.Optional(IrType.F64), "(a.F == b.F || a.F != nil && b.F != nil && (*a.F == *b.F || *a.F != *a.F && *b.F != *b.F))");
    });
  }

  [Test]
  public void ARecordThatHoldsItsOwnClass_CallsItsOwnEquality() {
    var chain = new IrClassType("Chain") { IsRecord = true };
    chain.Define([Field("value", IrType.I32), Field("next", IrType.Object(chain))]);
    chain.DefineMembers([], [], [], []);
    Assert.That(Equality(Emit(IrType.Object(chain), chain), "Chain"), Is.EqualTo("a == b || a != nil && b != nil && a.Value == b.Value && plyEqualChain(a.Next, b.Next)"));
  }

  [Test]
  public void AStructWithAnArrayOrAnOptional_HasAnEqualityOfItsOwn() {
    var view = Struct("View", Field("data", _ints), Field("end", IrType.Optional(IrType.I32)));
    var outer = Struct("Outer", Field("view", IrType.Struct(view)));
    var text = Emit(IrType.Struct(outer), view, outer);
    Assert.That(text, Does.Contain("return plyEqualOuter(a, b)").And.Contain("func plyEqualOuter(a, b Outer) bool {\n\treturn plyEqualView(a.View, b.View)\n}"));
    Assert.That(Equality(text, "View"), Is.EqualTo("plySameInt32s(a.Data, b.Data) && (a.End == b.End || a.End != nil && b.End != nil && *a.End == *b.End)"));
  }

  [Test]
  public void ArraysAndObjectsARecordCompares_HaveAddressesOfTheirOwn() {
    var mark = new IrClassType("Mark");
    mark.Define([]);
    mark.DefineMembers([], [], [], []);
    var inner = Record("Inner", Field("data", _ints), Field("mark", IrType.Object(mark)));
    var outer = Record("Outer", Field("inner", IrType.Object(inner)));
    var n = new IrLocal("n", IrType.I32);
    var made = GoIr.Function("make", _ints, [n], new IrReturn(new IrNewArray(_ints, GoIr.R(n))));
    string With(params IrFunction[] functions) => GoIr.Emit(new IrModule("M", [made, .. functions]) { Types = [mark, inner, outer] });
    var compared = With(Compares(IrType.Object(outer)));
    Assert.That(compared, Does.Contain("make([]int32, n, max(n, 1))").And.Match(@"type Mark struct \{\n\t_ byte\n\}"));
    var a = new IrLocal("a", IrType.Object(outer));
    var tested = With(GoIr.Function("isNull", IrType.Bool, [a], new IrReturn(new IrStructEquals(GoIr.R(a), new IrNull(a.Type)))));
    Assert.That(tested, Does.Contain("make([]int32, n)").And.Not.Contain("_ byte"), "a test for null compares no field");
  }

  [Test]
  public void WhatHasNoEqualityInGo_IsRefused() {
    var plain = new IrClassType("Plain") { IsRecord = true };
    plain.Define([]);
    plain.DefineMembers([], [], [], []);
    var shown = new IrInterfaceType("IShown");
    shown.DefineMembers([], [], []);
    var implementing = new IrClassType("Shown") { IsRecord = true };
    implementing.Inherit(null, [shown]);
    implementing.Define([]);
    implementing.DefineMembers([], [], [], []);
    Assert.Multiple(() => {
      Assert.That(GoIr.Problems(GoRecordCases.Comparing(IrType.Object(IrExceptionClass.Exception))), Has.Some.Contains("StructEquals of the field 'Value'"));
      Assert.That(GoIr.Problems(GoRecordCases.Comparing(IrType.I32, plain)), Has.Some.Contains("a record in a hierarchy"));
      Assert.That(GoIr.Problems(new IrModule("M", [Compares(IrType.Object(implementing))]) { Types = [shown, implementing] }), Is.Empty, "one that implements an interface is a record like any other");
    });
    var based = GoRecordCases.Comparing(IrType.I32, plain);
    Assert.That(GoIr.Problems(based with { Functions = [Compares(IrType.Object(plain))] }), Has.Some.Contains("a record in a hierarchy"), "the base is one of it");
  }

  [Test]
  public void ARecord_MayHoldWhatIsComparedHere() => Assert.Multiple(() => {
    foreach (var type in new[] { IrType.I32, IrType.F64, _ints, IrType.Optional(IrType.F64) })
      Assert.That(IrVerifier.Verify(GoRecordCases.Comparing(type)), Is.Empty, $"{type}");
  });

}
