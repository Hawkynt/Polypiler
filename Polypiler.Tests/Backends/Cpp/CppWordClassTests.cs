using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The classes declared anew for a field that holds words of 64 bits (#3748), converted from the tests of the JVM backend (#3588).</summary>
[TestFixture]
public sealed class CppWordClassTests {

  /// <summary>The fields that can change their type, by where they are declared.</summary>
  [TestCase("class", true)]
  [TestCase("beside an instantiation", true)]
  [TestCase("record", false)]
  [TestCase("property", false)]
  [TestCase("struct", false)]
  [TestCase("named by a struct", false)]
  [TestCase("in a struct too", false)]
  [TestCase("in the first value of a global", false)]
  [TestCase("with a struct inside", false)]
  [TestCase("of an instantiation", false)]
  public void AField_CanChangeInAPlainClass(string place, bool canChange) {
    var field = new IrField("_w", IrType.BigInt, false);
    var type = new IrClassType("Cell") { IsRecord = place == "record", Origin = place == "of an instantiation" ? new("Cell", ["T"], [IrType.I32], []) : null };
    type.Define([field]);
    type.Inherit(null, []);
    type.DefineMembers([], [], place == "property" ? [new IrProperty("W", IrType.BigInt) { BackingField = field }] : [], []);
    var inside = new IrStructType("Inside", [new IrField("X", IrType.I32, false)]);
    inside.Nest(new("Inside", type));
    IrTypeDeclaration[] types = place switch {
      "with a struct inside" => [type, inside],
      "beside an instantiation" => [type, Defined(new IrClassType("Box") { Origin = new("Box", ["T"], [IrType.I32], []) })],
      "struct" => [new IrStructType("Slot", [field])],
      "named by a struct" => [type, new IrStructType("Slot", [new IrField("Cell", IrType.Object(type), false)])],
      "in a struct too" => [type, new IrStructType("Slot", [new IrField("_w", IrType.BigInt, false)])],
      _ => [type]
    };
    IrGlobal[] globals = place == "in the first value of a global" ? [new("g", IrType.BigInt, new IrFieldLoad(new IrNull(IrType.Object(type)), field))] : [];
    Assert.That(CppWordFacts.Fields(new IrModule("Words", []) { Types = types, Globals = globals }), canChange ? Is.EquivalentTo(new[] { "_w" }) : Is.Empty);
  }

  private static IrClassType Defined(IrClassType type) {
    type.Define([]);
    return type;
  }

  /// <summary>Every kind of type that can name a class.</summary>
  private static IrType[] Kinds(IrType named) => [
    named, IrType.Array(named), IrType.Array(IrType.List(named)), IrType.List(named), IrType.Map(IrType.String, named, MapOrder.Insertion), IrType.Set(named, MapOrder.Insertion),
    IrType.Sequence(named, true), IrType.Cursor(named), IrType.Async(named, true), IrType.Optional(named, IrMissing.Undefined), IrType.Function(named, named, IrType.I32), IrType.Function(IrType.Void, named), IrType.Union(named, IrType.String)
  ];

  /// <summary>A struct that names the class in any way keeps it as it is.</summary>
  [Test]
  public void AStruct_ThatNamesAClassKeepsIt() {
    var cell = new IrClassType("Cell");
    cell.Define([new IrField("_w", IrType.BigInt, false)]);
    foreach (var kind in Kinds(IrType.Object(cell)))
      Assert.That(CppWordClasses.CanChange(new IrModule("Words", []) { Types = [cell, new IrStructType("Slot", [new IrField("X", kind, false)])] }, field => field.Name == "_w"), Is.False, kind.ToString());
  }

  /// <summary>The nodes that name a class and that no frontend writes around one with such a field.</summary>
  [Test]
  public void AClass_IsNamedAnewInEveryNode() {
    var field = new IrField("_w", IrType.BigInt, false);
    var cell = new IrClassType("Cell");
    cell.Define([field]);
    var old = IrType.Object(cell);
    var union = IrType.Union(old, IrType.String);
    var place = new IrLocal("place", old) { Mode = IrLocalMode.Ref };
    var (one, key, sequence, made) = (L("one", old), L("key", IrType.String), L("sequence", IrType.Sequence(old, true)), field with { Type = IrType.U64 });
    var map = L("map", IrType.Map(IrType.String, old, MapOrder.Insertion));
    var nothing = new IrBlock([]);
    var body = new IrBlock([
      new IrRefStore(place, new IrRefLoad(place)),
      new IrExprStmt(new IrBind(one, new IrNull(old))),
      new IrExprStmt(new IrUnionOf(union, 0, R(one))),
      new IrFor(new IrConst(IrType.Bool, 0), nothing, nothing) { PerIteration = [one] },
      new IrForEachCollection(R(map), EnumerationMode.Checked, key, one, nothing),
      new IrForEachCollection(R(map), EnumerationMode.Checked, null, null, nothing),
      new IrForEachSequence(one, R(sequence), nothing)
    ]);
    var module = CppWordClasses.Run(new("Words", [new("f", false, IrType.Void, [place, map, sequence], [one, key], body)]) { Types = [cell] }, new Dictionary<IrField, IrField>(ReferenceEqualityComparer.Instance) { [field] = made });
    var (function, anew) = (module.Functions[0], IrType.Object((IrClassType)module.Types[0]));
    var (thePlace, theOne, statements) = (function.Parameters[0], function.Locals[0], function.Body.Statements);
    Assert.Multiple(() => {
      Assert.That((thePlace.Type, thePlace.Mode, theOne.Type), Is.EqualTo((anew, IrLocalMode.Ref, anew)));
      Assert.That(function.Locals[1], Is.SameAs(key));
      Assert.That(((IrRefStore)statements[0]).Reference, Is.SameAs(thePlace));
      Assert.That(((IrRefLoad)((IrRefStore)statements[0]).Value).Reference, Is.SameAs(thePlace));
      Assert.That(((IrRefStore)statements[0]).Value.Type, Is.EqualTo(anew));
      Assert.That(((IrBind)((IrExprStmt)statements[1]).Expression).Local, Is.SameAs(theOne));
      Assert.That(((IrUnionOf)((IrExprStmt)statements[2]).Expression).Union, Is.EqualTo(IrType.Union(anew, IrType.String)));
      Assert.That(((IrFor)statements[3]).PerIteration[0], Is.SameAs(theOne));
      Assert.That((((IrForEachCollection)statements[4]).Element, ((IrForEachCollection)statements[4]).Value), Is.EqualTo((key, theOne)));
      Assert.That((((IrForEachCollection)statements[5]).Element, ((IrForEachCollection)statements[5]).Value), Is.EqualTo(((IrLocal?)null, (IrLocal?)null)));
      Assert.That(((IrForEachSequence)statements[6]).Element, Is.SameAs(theOne));
    });
  }

  /// <summary>Every kind of type that can name a class, and every part a class can have.</summary>
  [Test]
  public void AClass_IsNamedAnewInEveryKindOfType() {
    IrType[] others = [IrType.Span(IrType.U8), IrType.I32, IrType.String];
    var field = new IrField("_w", IrType.BigInt, false);
    var cell = new IrClassType("Cell") { Visibility = IrVisibility.Internal };
    cell.Define([field]);
    var part = new IrClassType("Part");
    part.Define([]);
    part.Nest(new("Part", cell));
    var inner = new IrClassType("Inner");
    inner.Define([]);
    inner.Nest(new("Inner", null));
    var holder = new IrClassType("Holder") { IsShape = true };
    holder.Define([.. Kinds(IrType.Object(cell)).Concat(others).Select((type, index) => new IrField($"f{index}", type, false))]);
    holder.Inherit(null, []);
    holder.Nest(new("Holder", new IrInterfaceType("Outside")));
    var one = new IrGlobal("one", IrType.Object(holder), null);
    holder.DefineMembers([], [], [new IrProperty("P", IrType.Object(cell)) { BackingField = holder.Fields[0] }, new IrProperty("Q", IrType.I32)], [one]);
    holder.DefineInstance(one);
    holder.DefineValue("same", [holder.Fields[0], holder.Fields[^1]], null, "hash");
    var made = field with { Type = IrType.U64 };
    var module = CppWordClasses.Run(new("Words", []) { Types = [cell, part, inner, holder], Globals = [one] }, new Dictionary<IrField, IrField>(ReferenceEqualityComparer.Instance) { [field] = made });
    var types = module.Types.Cast<IrClassType>().ToList();
    Assert.Multiple(() => {
      Assert.That((types[0].Fields[0], types[0].Visibility, types[0].HasMembers, types[0].HasHierarchy), Is.EqualTo((made, IrVisibility.Internal, false, false)));
      Assert.That(types[1].Nesting!.Outer, Is.SameAs(types[0]));
      Assert.That(types[2], Is.SameAs(inner));
      Assert.That(types[3].Fields.Select(member => member.Type), Is.EqualTo(Kinds(IrType.Object(types[0])).Concat(others)));
      Assert.That(types[3].Fields[^1], Is.SameAs(holder.Fields[^1]));
      Assert.That((types[3].IsShape, types[3].Properties[0].Type, types[3].Properties[1].BackingField), Is.EqualTo((true, IrType.Object(types[0]), (IrField?)null)));
      Assert.That(types[3].Properties[0].BackingField, Is.SameAs(types[3].Fields[0]));
      Assert.That(types[3].EqualityFields[0], Is.SameAs(types[3].Fields[0]));
      Assert.That((types[3].Equality, types[3].Text, types[3].Hash), Is.EqualTo(("same", (string?)null, "hash")));
      Assert.That(types[3].Instance, Is.SameAs(module.Globals[0]).And.SameAs(types[3].StaticFields[0]));
      Assert.That(module.Globals[0].Type, Is.EqualTo(IrType.Object(types[3])));
      Assert.That(holder.Fields[0].Type, Is.EqualTo(IrType.Object(cell)));
    });
  }

}
