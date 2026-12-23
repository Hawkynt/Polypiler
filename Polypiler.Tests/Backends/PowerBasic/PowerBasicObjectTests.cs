using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// Classes as handles into pools (#2546): a hierarchy is one <c>TYPE</c> record with a tag, kept in a
/// shared array an allocator grows; a reference is a <c>LONG</c>, 0 for <c>null</c>; methods are
/// procedures with the receiver first; virtual and interface calls dispatch on the tag.
/// </summary>
[TestFixture]
public sealed class PowerBasicObjectTests {

  private static IrModule Imported(string source) {
    var result = CSharpFrontend.Import("Objects.cs", "namespace Objects;\n" + source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static string Emitted(string source, string profile = "powerbasic/pb35") {
    var module = Imported(source);
    var problems = PowerBasicEmitter.Check(module, PowerBasicProfile.Parse(profile));
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    return PowerBasicEmitter.Emit(module, PowerBasicProfile.Parse(profile), Core.Optimize.Target.TargetPassOptions.Default).Files.Single().Content.Replace("\r\n", "\n");
  }

  private static string[] Problems(string source) => [.. PowerBasicEmitter.Check(Imported(source), PowerBasicProfile.Default).Select(problem => problem.ToString())];

  private const string Point = """
    public sealed class Cell {
      private int _x;
      private double _y;
      private bool _set;
      private Cell? _next;
      public Cell(int x, double y) { this._x = x; this._y = y; this._set = true; }
      public int X() => this._x;
      public void Link(Cell next) { this._next = next; }
      public Cell? Next() => this._next;
    }
    public static class Demo {
      public static int Run(int x) {
        var p = new Cell(x, 2.5);
        var q = new Cell(x + 1, 0);
        p.Link(q);
        return p.Next()!.X();
      }
      public static bool Same() { var p = new Cell(1, 1); var q = p; return ReferenceEquals(p, q); }
      public static bool IsNull() { Cell? p = null; return p == null; }
    }
    """;

  [Test]
  public void AClass_IsARecordWithItsTag_AndItsFields() {
    var text = Emitted(Point);
    Assert.That(text, Does.Contain("TYPE PlyRecCell\n  PlyTag AS INTEGER\n  x AS LONG\n  y AS DOUBLE\n  set AS INTEGER\n  next_ AS LONG\nEND TYPE")
      .And.Contain("DIM PlyObjCell() AS SHARED PlyRecCell").And.Contain("DIM PlyCapCell AS SHARED LONG").And.Contain("DIM PlyTopCell AS SHARED LONG"));
  }

  [Test]
  public void TheAllocator_DimensionsTheStoreFirst_ThenDoublesIt_UpToOneArray() {
    var text = Emitted(Point);
    // 2 + 4 + 8 + 2 + 4 bytes: 65535 \ 20 - 1 records.
    Assert.That(text, Does.Contain("FUNCTION PlyNewCell&(BYVAL tag AS INTEGER)").And.Contain("REDIM PlyObjCell(0 TO PlyCapCell)")
      .And.Contain("REDIM PRESERVE PlyObjCell(0 TO PlyCapCell)").And.Contain("PlyCapCell = PlyCapCell * 2 + 1")
      .And.Contain("IF PlyCapCell > 3275 THEN").And.Contain("ERROR 7").And.Contain("PlyObjCell(PlyTopCell).PlyTag = tag"));
  }

  [Test]
  public void ANewObject_IsAllocated_ThenItsConstructorRunsWithIt() {
    var text = Emitted(Point);
    Assert.That(text, Does.Match(@"tmp\d* = PlyNewCell&\(1\)\n\s+CALL CellCtor\(tmp\d*, x, 2\.5#?\)"));
  }

  [Test]
  public void AMethod_IsAProcedureWithItsReceiverFirst_AndReadsItsFieldsUnchecked() {
    var text = Emitted(Point);
    Assert.That(text, Does.Contain("FUNCTION CellX&(BYVAL this_ AS LONG)").And.Contain("CellX& = PlyObjCell(this_).x")
      .And.Contain("SUB CellLink(BYVAL this_ AS LONG, BYVAL next_ AS LONG)").Or.Contain("SUB CellLink(BYVAL this_ AS LONG, BYVAL next AS LONG)"));
  }

  [Test]
  public void ACallOnAnotherReference_ChecksIt_WithError91() {
    var text = Emitted(Point);
    Assert.That(text, Does.Contain("= PlyRef&(").And.Contain("FUNCTION PlyRef&(BYVAL h AS LONG)").And.Contain("ERROR 91"));
  }

  [Test]
  public void IdentityAndNull_CompareHandles() {
    var text = Emitted(Point);
    Assert.That(text, Does.Contain("Same% = ").And.Contain(" = 0"));
    Assert.That(PowerBasicEmitter.ErrorNumbers[IrTrap.NullReference], Is.EqualTo(91));
    Assert.That(PowerBasicEmitter.ErrorNumbers[IrTrap.InvalidCast], Is.EqualTo(13));
  }

  private const string Shapes = """
    public interface IShape { double Area(); }
    public abstract class Shape : IShape {
      public abstract double Area();
      public virtual int Sides() => 0;
    }
    public sealed class Rect : Shape {
      private readonly double _w;
      public Rect(double w) { this._w = w; }
      public override double Area() => this._w * 2;
      public override int Sides() => 4;
    }
    public sealed class Circle : Shape {
      public Circle() { }
      public override double Area() => 3;
    }
    public static class Demo {
      public static int Sides(bool rect) { Shape s = new Circle(); if (rect) s = new Rect(1); return s.Sides(); }
      public static double Area(bool rect) { IShape s = new Circle(); if (rect) s = new Rect(1); return s.Area(); }
      public static bool IsRect() { Shape s = new Circle(); return s is Rect; }
      public static bool AsRect() { Shape s = new Circle(); return s as Rect == null; }
      public static double Cast() { Shape s = new Circle(); return ((Rect)s).Area(); }
    }
    """;

  [Test]
  public void AHierarchy_TagsAClassBeforeItsDescendants() {
    var text = Emitted(Shapes);
    Assert.That(text, Does.Contain("PlyNewShape&(2)").And.Contain("PlyNewShape&(3)").And.Not.Contain("PlyNewShape&(1)"));
  }

  [Test]
  public void AVirtualCall_DispatchesOnTheTag() {
    var text = Emitted(Shapes);
    Assert.That(text, Does.Contain("FUNCTION PlyVSides&(BYVAL self AS LONG)").And.Contain("SELECT CASE PlyTagShape%(self)")
      .And.Contain("PlyVSides& = RectSides&(self)").And.Contain("PlyVSides& = ShapeSides&(self)"));
  }

  [Test]
  public void AnInterfaceCall_DispatchesOverItsClasses() {
    var text = Emitted(Shapes, "powerbasic/pb36");
    Assert.That(text, Does.Contain("FUNCTION PlyVArea#(BYVAL self AS LONG)").And.Contain("PlyVArea# = RectArea#(self)").And.Contain("PlyVArea# = Circle_Area#(self)"));
  }

  [Test]
  public void ATypeTest_ReadsTheTagRange_AndACastRaisesError13() {
    var text = Emitted(Shapes);
    Assert.That(text, Does.Contain("PlyTagShape%(").And.Contain("= 2").And.Contain("ERROR 13").And.Contain("FUNCTION PlyTagShape%(BYVAL h AS LONG)"));
  }

  [Test]
  public void AnArrayField_IsRefused() {
    var problems = Problems("""
      public sealed class Bag { private int[] _items = new int[3]; public int First() => this._items[0]; }
      public static class Demo { public static int Run() => new Bag().First(); }
      """);
    Assert.That(problems, Has.Some.Contains("PLY1250").And.Some.Contains("the field '_items'"));
  }

  [Test]
  public void AnInterfaceOfTwoHierarchies_IsRefused() {
    var problems = Problems("""
      public interface INamed { int Id(); }
      public sealed class A : INamed { public int Id() => 1; }
      public sealed class B : INamed { public int Id() => 2; }
      public static class Demo { public static int Run(bool a) { INamed n = new B(); if (a) n = new A(); return n.Id(); } }
      """);
    Assert.That(problems, Has.Some.Contains("implemented by classes of 2 hierarchies"));
  }

  [Test]
  public void TheReferenceHelper_ReadsWhatTheSourceSays()
    => Assert.That(PowerBasicHelpers.Declaration(PowerBasicHelpers.Reference).Name, Is.EqualTo("PlyRef&"));

  private const string Calls = """
    public sealed class Rec {
      public byte B;
      public int Sum(int[] xs) => xs[0] + B;
    }
    public abstract class Op { public abstract int Apply(int x, int[] xs); public virtual void Touch() { } }
    public sealed class Add : Op { public override int Apply(int x, int[] xs) => x + xs[0]; }
    public interface IThing { int Id(); }
    public sealed class Thing : IThing { public int Id() => 7; }
    public sealed class Holder { public int First; public Holder(int[] xs) { First = xs[0]; } }
    public static class Demo {
      public static int Hold() { var a = new int[] { 5 }; return new Holder(a).First; }
      public static int Use() { var r = new Rec(); r.B = 3; r.Sum(new int[] { 1 }); return r.Sum(new int[] { 2 }); }
      public static int Ops(int x) { Op o = new Add(); o.Touch(); o.Touch(); var a = new int[] { 1 }; o.Apply(x, a); return o.Apply(x, a); }
      public static bool IsNull() { Rec? r = null; return r is null; }
      public static bool Face() { Op o = new Add(); return o is IThing; }
      public static bool Unrelated() { Op o = new Add(); return o is Thing; }
      public static int Up() { var t = new Thing(); IThing i = (IThing)t; return i.Id(); }
    }
    """;

  [Test]
  public void AByteField_IsAByteOfTheRecord_AndSizesIt() {
    var text = Emitted(Calls);
    // 2 + 1 bytes: 65535 \ 3 - 1 records.
    Assert.That(text, Does.Contain("TYPE PlyRecRec\n  PlyTag AS INTEGER\n  B AS BYTE\nEND TYPE").And.Contain("IF PlyCapRec > 21844 THEN"));
  }

  [Test]
  public void AnArrayArgument_IsPassedAsTheArray_AndADroppedResultIsDiscarded() {
    var text = Emitted(Calls);
    Assert.That(text, Does.Match(@"discard = RecSum&\(tmp\d*, elements\(\)\)").And.Match(@"CALL HolderCtor\(tmp\d*, a\(\)\)"));
  }

  [Test]
  public void AVirtualSub_DispatchesOnce_ForEveryCallOfIt() {
    var text = Emitted(Calls);
    Assert.That(text, Does.Contain("SUB PlyVTouch(BYVAL self AS LONG)").And.Contain("CALL OpTouch(self)")
      .And.Contain("FUNCTION PlyVApply&(BYVAL self AS LONG, BYVAL x AS LONG, xs() AS LONG)").And.Contain("PlyVApply& = AddApply&(self, x, xs())"));
    Assert.That(text.Split("SUB PlyVTouch(").Length, Is.EqualTo(3), "one declaration and one procedure");
    Assert.That(text, Does.Match(@"discard\d* = PlyVApply&\(tmp\d*, x, a\(\)\)"));
  }

  [Test]
  public void TypeTests_OfAnInterface_AndOfAnotherHierarchy_ReadTheTag() {
    var text = Emitted(Calls);
    Assert.That(text, Does.Contain("Face% = 0").And.Contain("Unrelated% = 0").And.Contain("IsNull% = r = 0"));
  }

  [Test]
  public void ACastUpToAnInterface_IsTheReference()
    => Assert.That(Emitted(Calls), Does.Match(@"i = t\n"));

  [Test]
  public void AMethodThatReturnsAnArray_IsRefused()
    => Assert.That(Problems(Calls.Replace("public int Sum(", "public int[] Make() => new int[2];\n      public int Sum(").Replace("public static int Use()", "public static int Arr() => new Rec().Make()[0];\n      public static int Use()")), Has.Some.Contains("a method 'Make' that returns an array"));

  [Test]
  public void ACallOnAnExceptionClass_IsRefused()
    => Assert.That(Problems("""
      public class E : System.Exception { public int Code() => 1; }
      public static class Demo { public static int Run() { try { new E().Code(); return new E().Code(); } catch (E) { return 0; } } }
      """), Has.Some.Contains("a call of 'Code' on a E"));

  /// <summary>A class built as IR: a string field and a static method, which the C# frontend does not import yet.</summary>
  private static IrModule Strings() {
    var rec = new IrClassType("Rec");
    var name = new IrField("Title", IrType.String, false);
    var count = new IrField("Count", IrType.I32, false);
    rec.Define([name, count]);
    rec.Inherit(null, []);
    var constructor = new IrConstructor("Rec.ctor");
    var make = new IrMethod("Make", "Rec.Make", true);
    rec.DefineMembers([constructor], [make], [], []);
    var self = new IrLocal("this", IrType.Object(rec));
    var r = new IrLocal("r", IrType.Object(rec));
    return new IrModule("M", [
      new IrFunction("Run", true, IrType.String, [], [r], new IrBlock([
        new IrDeclare(r, new IrMethodCall(IrType.Object(rec), make, null, [])),
        new IrReturn(new IrFieldLoad(new IrLocalRef(r), name))])),
      new IrFunction("Rec.ctor", true, IrType.Void, [self], [], new IrBlock([
        new IrFieldStore(new IrLocalRef(self), name, new IrStrConst("a")),
        new IrFieldStore(new IrLocalRef(self), count, new IrConst(IrType.I32, 1))])),
      new IrFunction("Rec.Make", true, IrType.Object(rec), [], [], new IrBlock([new IrReturn(new IrNew(IrType.Object(rec), constructor, []))]))
    ]) { Types = [rec] };
  }

  [Test]
  public void AStringField_IsAnArrayBesideTheRecord_ThatTheAllocatorGrowsWithIt() {
    var module = Strings();
    Assert.That(PowerBasicEmitter.Check(module, PowerBasicProfile.Default), Is.Empty);
    var text = PowerBasicEmitter.Emit(module).Single().Content.Replace("\r\n", "\n");
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("M", text)).Replace("\r\n", "\n"), Is.EqualTo(text));
    Assert.That(text, Does.Contain("TYPE PlyRecRec\n  PlyTag AS INTEGER\n  Count AS LONG\nEND TYPE").And.Contain("DIM PlyStrRecTitle() AS SHARED STRING")
      .And.Contain("REDIM PlyStrRecTitle(0 TO PlyCapRec)").And.Contain("REDIM PRESERVE PlyStrRecTitle(0 TO PlyCapRec)")
      .And.Contain("PlyStrRecTitle(this_) = \"a\"").And.Contain("IF PlyCapRec > 10921 THEN"));
  }

  [Test]
  public void ANullTest_AndACastToItsOwnClass_ReadTheHandle() {
    var module = Strings();
    var rec = module.Types.OfType<IrClassType>().Single();
    var r = new IrLocal("r", IrType.Object(rec));
    var test = new IrFunction("Test", true, IrType.Bool, [r], [], new IrBlock([new IrReturn(new IrIsNull(new IrCast(IrType.Object(rec), new IrLocalRef(r))))]));
    var text = PowerBasicEmitter.Emit(module with { Functions = [.. module.Functions, test] }).Single().Content;
    Assert.That(text, Does.Contain("Test% = r = 0"));
  }

  [Test]
  public void AStaticMethod_IsACallOfItsFunction()
    => Assert.That(PowerBasicEmitter.Emit(Strings()).Single().Content, Does.Contain("r = RecMake&").And.Contain("Run_$ = PlyStrRecTitle(PlyRef&(r))"));
}
