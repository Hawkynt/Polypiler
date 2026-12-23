using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// The arrays the IR shares (#2546): an array a field or a list holds, that is assigned from another,
/// returned from a place, null or compared by identity is a handle into the stores of the lists, and so
/// is every array it flows to; every other array stays a native PowerBASIC array, and a public function
/// takes and returns native arrays, copied in and out of handles.
/// </summary>
[TestFixture]
public sealed class PowerBasicSharedArrayTests {

  private static readonly IrType Ints = IrType.Array(IrType.I32);

  private static IrModule Imported(string source) {
    var result = CSharpFrontend.Import("Shared.cs", "#nullable disable\nnamespace Shared;\n" + source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static string Written(IrModule module) {
    var problems = PowerBasicEmitter.Check(module, PowerBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    var text = PowerBasicEmitter.Emit(module, PowerBasicProfile.Default, Core.Optimize.Target.TargetPassOptions.Default).Files.Single().Content.Replace("\r\n", "\n");
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("M", text)).Replace("\r\n", "\n"), Is.EqualTo(text));
    return text;
  }

  private static string Emitted(string source) => Written(Imported(source));

  private static string[] Problems(IrModule module) => [.. PowerBasicEmitter.Check(module, PowerBasicProfile.Default).Select(problem => problem.ToString())];

  private static string[] Problems(string source) => Problems(Imported(source));

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrConst Int(long value) => new(IrType.I32, value);

  private static string Procedure(string text, string header) {
    // The procedure itself, not its DECLARE line.
    var start = text.IndexOf("\n" + header, System.StringComparison.Ordinal) + 1;
    Assert.That(start, Is.GreaterThan(0), text);
    var end = text.IndexOf("\nEND ", start, System.StringComparison.Ordinal);
    return text[start..end];
  }

  [Test]
  public void AnArrayAssignedFromAnother_SharesOneHandle() {
    var text = Emitted("public static class Demo { public static int Work(int n) { var a = new int[n]; var b = a; b[0] = 5; return a[0] + a.Length; } }");
    Assert.That(Procedure(text, "FUNCTION Work&"), Does.Contain("LOCAL a AS LONG, b AS LONG").And.Contain("a = PlyLNewLong&(n)").And.Contain("b = a")
      .And.Contain("PlyELong(PlyAt&(b, 0, 9)) = 5").And.Contain("PlyLen&(a)").And.Contain("IF n < 0 THEN\n    ERROR 6"));
  }

  [Test]
  public void AnArrayNothingShares_StaysNative() {
    var text = Emitted("public static class Demo { public static int Work(int n) { var a = new int[n]; a[0] = 5; return a[0]; } }");
    Assert.That(text, Does.Contain("REDIM a(0 TO n - 1)").And.Not.Contain("PlyAt&"));
  }

  [Test]
  public void ANewArrayOfAConstantLength_NeedsNoTest_AndOfAnExpression_IsHeldFirst() {
    var constant = Emitted("public static class Demo { public static int Work() { var a = new int[3]; var b = a; return b.Length; } }");
    Assert.That(constant, Does.Contain("a = PlyLNewLong&(3)").And.Not.Contain("ERROR 6"));
    var computed = Emitted("public static class Demo { public static int Work(int n) { var a = new int[n * 2]; var b = a; return b.Length; } }");
    Assert.That(computed, Does.Match(@"tmp\d* = PlyMul32&\(n, 2\)\n  IF tmp\d* < 0 THEN\n    ERROR 6"));
  }

  [Test]
  public void AnArrayOfValues_IsANewSequence_ItsElementsSet() {
    var text = Emitted("public static class Demo { public static int Work() { var a = new[] { 4, 5 }; var b = a; return b[1]; } }");
    Assert.That(text, Does.Match(@"tmp\d* = PlyLNewLong&\(2\)\n  PlyELong\(PlyAt&\(tmp\d*, 0, 9\)\) = 4\n  PlyELong\(PlyAt&\(tmp\d*, 1, 9\)\) = 5"));
  }

  [Test]
  public void AGlobalArray_IntoAHandle_IsRefused() {
    var global = new IrGlobal("G", Ints, new IrNewArray(Ints, Int(1)));
    var (a, b) = (new IrLocal("a", Ints), new IrLocal("b", Ints));
    var function = new IrFunction("Work", true, IrType.I32, [], [a, b], new IrBlock([
      new IrDeclare(a, new IrGlobalRef(global)), new IrDeclare(b, Ref(a)), new IrReturn(new IrArrayLength(Ref(b)))]));
    Assert.That(Problems(new IrModule("M", [function]) { Globals = [global] }), Has.Some.Contains("a global array the IR shares"));
  }

  [Test]
  public void AGlobalArrayReturned_IsStillRefused()
    => Assert.That(Problems("public static class Demo { private static int[] G = new int[2]; public static int[] F() => G; }"), Has.Some.Contains("assigned from another array"));

  [Test]
  public void NullArrays_AreZero_AndTheirTestCompares() {
    var text = Emitted("public static class Demo { public static int Work(bool b) { int[] a = new int[3]; int[] c = b ? a : null; return c == null ? -1 : c.Length; } }");
    Assert.That(text, Does.Contain("choice = a").And.Contain("choice = 0").And.Contain("IF c = 0 THEN"));
  }

  [Test]
  public void AConditionalOfANewArray_AndAHandle_GivesBothHandles() {
    var (a, c) = (new IrLocal("a", Ints), new IrLocal("c", Ints));
    var flag = new IrLocal("b", IrType.Bool);
    var function = new IrFunction("Work", true, IrType.I32, [flag], [a, c], new IrBlock([
      new IrDeclare(a, new IrNewArray(Ints, Int(1))),
      new IrDeclare(c, new IrConditional(Ref(flag), new IrNewArray(Ints, Int(2)), Ref(a))),
      new IrAssign(a, new IrConditional(Ref(flag), Ref(c), new IrNewArray(Ints, Int(4)))),
      new IrReturn(new IrArrayLength(Ref(c)))]));
    var text = Written(new IrModule("M", [function]));
    Assert.That(text, Does.Contain("choice = PlyLNewLong&(2)").And.Contain("choice = a").And.Contain("choice2 = PlyLNewLong&(4)"));
  }

  [Test]
  public void AConditionalOfTwoNewArrays_IsNoPlace_AndStaysNative() {
    var (a, flag) = (new IrLocal("a", Ints), new IrLocal("b", IrType.Bool));
    var function = new IrFunction("Work", true, IrType.I32, [flag], [a], new IrBlock([
      new IrDeclare(a, new IrConditional(Ref(flag), new IrNewArray(Ints, Int(2)), new IrNewArray(Ints, Int(3)))),
      new IrReturn(new IrArrayLength(Ref(a)))]));
    Assert.That(Problems(new IrModule("M", [function])), Has.Some.Contains("assigned from another array"));
  }

  [Test]
  public void IdentityOfArrays_ComparesTheHandles() {
    var (a, b) = (new IrLocal("a", Ints), new IrLocal("b", Ints));
    var function = new IrFunction("Work", true, IrType.Bool, [], [a, b], new IrBlock([
      new IrDeclare(a, new IrNewArray(Ints, Int(1))),
      new IrDeclare(b, new IrNewArray(Ints, Int(1))),
      new IrReturn(new IrBinary(IrBinaryOp.LogicalAnd, new IrReferenceEquals(Ref(a), Ref(b)), new IrReferenceEquals(Ref(a), new IrNewArray(Ints, Int(1)))))]));
    var text = Written(new IrModule("M", [function]));
    Assert.That(text, Does.Contain("a = b").And.Match(@"a = PlyLOfLong&\(made\(\)\)"));
  }

  [Test]
  public void IdentityOfNativeArrays_IsNoHandle() {
    var function = new IrFunction("Work", true, IrType.Bool, [], [], new IrBlock([
      new IrReturn(new IrReferenceEquals(new IrNewArray(Ints, Int(1)), new IrNewArray(Ints, Int(1))))]));
    Assert.That(Problems(new IrModule("M", [function])), Is.Not.Empty);
  }

  [Test]
  public void AnArrayField_IsAHandleInTheRecord() {
    var text = Emitted("""
      public sealed class Bag { private int[] _items = new int[3]; public int First() => this._items[0]; public void Set(int v) { this._items[1] = v; } }
      public static class Demo { public static int Work() { var b = new Bag(); b.Set(4); return b.First(); } }
      """);
    Assert.That(text, Does.Contain("  items AS LONG").And.Contain("PlyELong(PlyAt&(PlyObjBag(this_).items, 0, 9))").And.Contain("PlyELong(PlyAt&(PlyObjBag(this_).items, 1, 9)) = v"));
  }

  [Test]
  public void AFieldStoredFromACall_IsHeld() {
    var text = Emitted("""
      public sealed class Bag { private int[] _items; public void Fill(int n) { this._items = Demo.Make(n); } public int Count() => this._items.Length; }
      public static class Demo { public static int[] Make(int n) => new int[n]; public static int Work() { var b = new Bag(); b.Fill(2); return b.Count(); } }
      """);
    Assert.That(text, Does.Contain("tmp = MakePool&(n)\n  PlyObjBag(this_).items = tmp"));
  }

  [Test]
  public void AMethodThatReturnsAnArray_ReturnsAHandle() {
    var text = Emitted("""
      public sealed class Rec { public int[] Make() => new int[2]; }
      public static class Demo { public static int Work() { var r = new Rec(); r.Make(); return r.Make()[1]; } }
      """);
    Assert.That(text, Does.Contain("FUNCTION RecMake&(BYVAL this_ AS LONG)").And.Contain("RecMake& = PlyLNewLong&(2)").And.Match(@"discard = RecMake&\(tmp\d*\)"));
  }

  [Test]
  public void AVirtualMethod_TakesAndReturnsHandles_InEveryOverride() {
    var text = Emitted("""
      public abstract class Shape { public abstract int[] Pick(int[] values); }
      public sealed class A : Shape { private int[] _kept; public override int[] Pick(int[] values) { this._kept = values; return values; } }
      public sealed class B : Shape { public override int[] Pick(int[] values) => values; }
      public static class Demo { public static int Work(bool a) { Shape s = new B(); if (a) s = new A(); var v = new int[2]; return s.Pick(v).Length; } }
      """);
    Assert.That(text, Does.Contain("FUNCTION PlyVPick&(BYVAL self AS LONG, BYVAL values AS LONG)").And.Contain("FUNCTION BPick&(BYVAL this_ AS LONG, BYVAL values AS LONG)"));
  }

  [Test]
  public void AnInterfaceMethod_SharesItsParameters_WithTheImplementation() {
    var text = Emitted("""
      public interface IKeep { void Keep(int[] values); }
      public sealed class A : IKeep { private int[] _kept; public void Keep(int[] values) { this._kept = values; } }
      public static class Demo { public static int Work() { IKeep k = new A(); var v = new int[2]; k.Keep(v); return v.Length; } }
      """);
    Assert.That(text, Does.Contain("SUB AKeep(BYVAL this_ AS LONG, BYVAL values AS LONG)").And.Contain("LOCAL k AS LONG, v AS LONG"));
  }

  [Test]
  public void AConstructor_TakesAHandle_AndAnArgumentGoesInAsOne() {
    var text = Emitted("""
      public sealed class Bag { private int[] _items; public Bag(int[] items) { this._items = items; } public int Count() => this._items.Length; }
      public static class Demo { public static int Work() => new Bag(new int[3]).Count(); }
      """);
    Assert.That(text, Does.Contain("SUB BagCtor(BYVAL this_ AS LONG, BYVAL items AS LONG)").And.Match(@"CALL BagCtor\(tmp\d*, PlyLOfLong&\(made\(\)\)\)"));
  }

  [Test]
  public void AStaticMethodCall_PassesTheHandle() {
    var text = Emitted("""
      public sealed class Bag { private int[] _items; public static int Count(int[] items) { var kept = items; return kept.Length; } public void Keep(int[] items) { this._items = items; } }
      public static class Demo { public static int Work() { var v = new int[3]; new Bag().Keep(v); return Bag.Count(v); } }
      """);
    Assert.That(text, Does.Contain("BagCount&(v)"));
  }

  [Test]
  public void AParameterReturned_IsAHandle_AndThePublicProcedureCopies() {
    var text = Emitted("public static class Demo { public static int[] Same(int[] values) => values; }");
    Assert.That(Procedure(text, "FUNCTION SamePool&"), Does.Contain("FUNCTION SamePool&(BYVAL values AS LONG)\n  SamePool& = values"));
    Assert.That(Procedure(text, "SUB Same("), Does.Contain("SUB Same(values() AS LONG, result() AS LONG)\n  LOCAL plyH AS LONG, plyR AS LONG\n  plyH = PlyLOfLong&(values())\n  plyR = SamePool&(plyH)\n  CALL PlyLToLong(plyH, values())\n  REDIM result(0 TO PlyLen&(plyR) - 1)\n  CALL PlyLToLong(plyR, result())"));
  }

  [Test]
  public void ThePublicNames_AreTheBoundaries() {
    var names = PowerBasicEmitter.FunctionNames(Imported("public static class Demo { public static int[] Same(int[] values) => values; public static int Count(int[] values) { var v = values; return v.Length; } }"));
    Assert.That(names.Values, Is.EquivalentTo(new[] { "Same", "Count&" }));
  }

  [Test]
  public void APublicSub_WithAHandle_CopiesItBack() {
    var text = Emitted("public static class Demo { public static void Bump(int[] values, int by) { var v = values; v[0] = by; } }");
    Assert.That(Procedure(text, "SUB Bump("), Does.Contain("SUB Bump(values() AS LONG, BYVAL by AS LONG)\n  LOCAL plyH AS LONG\n  plyH = PlyLOfLong&(values())\n  CALL BumpPool(plyH, by)\n  CALL PlyLToLong(plyH, values())"));
  }

  [Test]
  public void APublicFunction_WithAHandle_AndANativeResult_PassesTheResultThrough() {
    var text = Emitted("public static class Demo { public static int[] Twice(int[] values) { var v = values; var r = new int[2]; r[0] = v[0]; return r; } }");
    Assert.That(Procedure(text, "SUB Twice("), Does.Contain("SUB Twice(values() AS LONG, result() AS LONG)").And.Contain("CALL TwicePool(plyH, result())"));
  }

  [Test]
  public void APublicFunction_WithAHandle_AndATry_WrapsTheInnerProcedure() {
    var text = Emitted("public static class Demo { public static int Count(int[] values) { try { var v = values; return v.Length; } catch (System.Exception) { return -1; } } }");
    Assert.That(text, Does.Contain("FUNCTION CountPool&(BYVAL values AS LONG)\n  CountPool& = CountBody&(values)").And.Contain("Count& = CountPool&(plyH)"));
  }

  [Test]
  public void AFieldReadIntoALocal_SharesTheHandle() {
    var text = Emitted("""
      public sealed class Bag { private int[] _items = new int[2]; public int Count() { var items = this._items; return items.Length; } }
      public static class Demo { public static int Work() => new Bag().Count(); }
      """);
    Assert.That(text, Does.Contain("items = PlyObjBag(this_).items\n  BagCount& = PlyLen&(items)"));
  }

  [Test]
  public void ANullArgument_IsAHandleOfZero() {
    var text = Emitted("""
      public sealed class Bag { private int[] _items; public void Keep(int[] items) { this._items = items; } }
      public static class Demo { public static int Work() { var b = new Bag(); b.Keep(null); return 0; } }
      """);
    Assert.That(text, Does.Match(@"CALL BagKeep\(tmp\d*, 0\)"));
  }

  [Test]
  public void AListCopiedIntoAHandle_IsCopiedIntoASequence() {
    var text = Emitted("using System.Collections.Generic; public static class Demo { public static int Work() { var l = new List<int>(); l.Add(3); var a = l.ToArray(); var b = a; return b[0]; } }");
    Assert.That(text, Does.Contain("a = PlyLOfLong&(made())"));
  }

  [Test]
  public void AListOfTheElementsOfAHandleFromACall_HoldsTheHandle() {
    var text = Emitted("""
      using System.Collections.Generic;
      public sealed class Rec { public int[] Make() => new int[2]; }
      public static class Demo { public static int Work() { var l = new List<int>(new Rec().Make()); return l.Count; } }
      """);
    Assert.That(text, Does.Match(@"tmp\d* = RecMake&\(tmp\d*\)\n  tmp\d* = PlyLNewLong&\(0\)"));
  }

  [Test]
  public void APublicFunction_WithANativeArrayBesideAHandle_PassesItThrough() {
    var text = Emitted("public static class Demo { public static int Mixed(int[] a, int[] b) { var c = a; return b[0] + c.Length; } }");
    Assert.That(Procedure(text, "FUNCTION Mixed&"), Does.Contain("FUNCTION Mixed&(a() AS LONG, b() AS LONG)").And.Contain("Mixed& = MixedPool&(plyH, b())"));
  }

  [Test]
  public void APublicFunction_WithoutParameters_ReturningAHandle_CallsByName() {
    var text = Emitted("public static class Demo { public static int[] Fetch() { var a = new int[2]; var b = a; return b; } }");
    Assert.That(Procedure(text, "SUB Fetch("), Does.Contain("SUB Fetch(result() AS LONG)").And.Contain("plyR = FetchPool&\n"));
  }

  [Test]
  public void AFieldOfNoPowerBasicType_IsRefused() {
    var problems = Problems("""
      public struct P { public int X; }
      public sealed class Bag { private P _rows; public int Count() => this._rows.X; }
      public static class Demo { public static int Work() => new Bag().Count(); }
      """);
    Assert.That(problems, Has.Some.Contains("the field '_rows'"));
  }

  [Test]
  public void AnArrayOfNoPowerBasicType_IsRefused_AndARefusedArrayStaysItsPlaceholder() {
    var rows = IrType.List(IrType.List(IrType.I32));
    var arrays = IrType.Array(rows);
    var (list, a, b) = (new IrLocal("l", IrType.List(rows)), new IrLocal("a", arrays), new IrLocal("b", arrays));
    var function = new IrFunction("Work", true, IrType.I32, [list], [a, b], new IrBlock([
      new IrDeclare(a, new IrCollection(IrCollectionOp.ListCopyToArray, arrays, [Ref(list)])), new IrDeclare(b, Ref(a)), new IrReturn(new IrArrayLength(Ref(b)))]));
    Assert.That(Problems(new IrModule("M", [function])), Has.Some.Contains("type 'list<list<i32>>[]' has no PowerBASIC representation"));
  }

  [Test]
  public void ANullArrayRead_RaisesError91()
    => Assert.That(Emitted("public static class Demo { public static int Work() { int[] values = null; return values.Length; } }"), Does.Contain("values = 0\n  Work& = PlyLen&(values)"));

  [Test]
  public void AStepOfAnElement_ReadsAndWritesTheStore() {
    var text = Emitted("public static class Demo { public static int Work() { var a = new int[2]; var b = a; b[1]++; return ++b[1]; } }");
    Assert.That(text, Does.Contain("PlyELong(PlyAt&(b, index, 9)) = PlyWrap32&(PlyELong(PlyAt&(b, index, 9)) + 1)"));
  }

  [Test]
  public void ACopyAndAFill_GoThroughTheStore() {
    var text = Emitted("public static class Demo { public static int Work(int[] d) { var a = new int[3]; var b = a; System.Array.Copy(b, 0, d, 0, 2); System.Array.Fill(b, 7); System.Array.Copy(d, 0, b, 1, 1); System.Array.Clear(b); return d[1]; } }");
    Assert.That(Procedure(text, "FUNCTION Work&"), Does.Contain("from + count > PlyLen&(b) OR to2 + count > UBOUND(d) + 1").And.Contain("d(to2 + i) = PlyELong(PlyAt&(b, from + i, 9))")
      .And.Contain("DO WHILE i2 < PlyLen&(b)").And.Contain("PlyELong(PlyAt&(b, to3 + i3, 9)) = d(from2 + i3)"));
  }

  [Test]
  public void AFillOfAHandleFromACall_HoldsTheHandle() {
    var text = Emitted("""
      public sealed class Rec { public int[] Make() => new int[2]; }
      public static class Demo { public static int Work() { System.Array.Fill(new Rec().Make(), 1); return 0; } }
      """);
    Assert.That(text, Does.Match(@"tmp\d* = RecMake&\(tmp\d*\)\n"));
  }

  [Test]
  public void AListOfTheElementsOfAHandle_AddsThemOneByOne() {
    var text = Emitted("using System.Collections.Generic; public static class Demo { public static int Work() { var a = new int[2]; var b = a; b[1] = 4; var l = new List<int>(b); return l[1]; } }");
    Assert.That(text, Does.Match(@"tmp\d* = PlyLNewLong&\(0\)\n  i = 0\n  DO WHILE i < PlyLen&\(b\)\n    CALL PlyLAddLong\(tmp\d*, PlyELong\(PlyAt&\(b, i, 9\)\)\)"));
  }

  [Test]
  public void ACallWhoseHandleIsDropped_KeepsItInATemporary() {
    var text = Emitted("public static class Demo { private static int[] Same(int[] v) => v; public static int Work() { var a = new int[1]; Same(a); return a.Length; } }");
    Assert.That(text, Does.Contain("discard = Same&(a)"));
  }

  [Test]
  public void AListOfArrays_HoldsHandles() {
    var text = Emitted("""
      using System.Collections.Generic;
      public static class Demo {
        public static int Work(int n) {
          var rows = new List<int[]>();
          rows.Add(new int[2]);
          rows.Insert(0, new[] { n });
          rows[1] = rows[0];
          var sum = 0;
          foreach (var row in rows) sum += row[0];
          return sum + rows.Count;
        }
      }
      """);
    Assert.That(text, Does.Contain("rows = PlyLNewLong&(0)").And.Contain("CALL PlyLAddLong(tmp, PlyLOfLong&(made()))").And.Contain("LOCAL rows AS LONG").And.Contain("row AS LONG"));
  }

  [Test]
  public void AListOfArraysOfNoType_IsNoList()
    => Assert.That(Problems("using System.Collections.Generic; public struct P { public int X; } public static class Demo { public static int Work() { var l = new List<P[]>(); return l.Count; } }"), Is.Not.Empty);

  [Test]
  public void AnArrayLocalDeclaredWithoutAValue_IsAHandleOfZero() {
    var (a, b) = (new IrLocal("a", Ints), new IrLocal("b", Ints));
    var function = new IrFunction("Work", true, IrType.I32, [], [a, b], new IrBlock([
      new IrDeclare(a, null), new IrAssign(a, new IrNewArray(Ints, Int(1))), new IrDeclare(b, Ref(a)), new IrAssign(b, Ref(a)), new IrReturn(new IrArrayLength(Ref(b)))]));
    Assert.That(Written(new IrModule("M", [function])), Does.Contain("a = PlyLNewLong&(1)\n  b = a\n  b = a"));
  }

  [Test]
  public void AReturnOfALocalArray_SharesNothing_AndStaysNative() {
    var made = new IrLocal("made", Ints);
    var function = new IrFunction("Make", false, Ints, [], [made], new IrBlock([new IrDeclare(made, new IrNewArray(Ints, Int(2))), new IrReturn(Ref(made))]));
    var user = new IrFunction("Work", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrArrayLength(new IrCall("Make", Ints, [])))]));
    Assert.That(Written(new IrModule("M", [function, user])), Does.Contain("SUB Make(result() AS LONG)"));
  }

  [Test]
  public void ACallOfAFunctionOutsideTheModule_SharesNoParameter() {
    var (a, b) = (new IrLocal("a", Ints), new IrLocal("b", Ints));
    var function = new IrFunction("Work", true, IrType.I32, [], [a, b], new IrBlock([
      new IrDeclare(a, new IrNewArray(Ints, Int(1))), new IrDeclare(b, Ref(a)),
      new IrExprStmt(new IrCall("Elsewhere", IrType.Void, [Ref(b)])), new IrReturn(Int(0))]));
    Assert.That(Problems(new IrModule("M", [function])), Is.Not.Empty);
  }

}
