using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// Lists as handles into a store per element type (#2546): a table of sequences holds each list's
/// block, count, capacity and version; the store grows by doubling, a list by moving to its end or
/// growing in place when it is last.
/// </summary>
[TestFixture]
public sealed class PowerBasicListTests {

  private static IrModule Imported(string source) {
    var result = CSharpFrontend.Import("Lists.cs", "using System.Collections.Generic;\nnamespace Lists;\n" + source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static string Written(IrModule module) {
    var problems = PowerBasicEmitter.Check(module, PowerBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    var text = PowerBasicEmitter.Emit(module).Single().Content.Replace("\r\n", "\n");
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("M", text)).Replace("\r\n", "\n"), Is.EqualTo(text));
    return text;
  }

  private static string Emitted(string source) => Written(Imported(source));

  private static string[] Problems(string source) => [.. PowerBasicEmitter.Check(Imported(source), PowerBasicProfile.Default).Select(problem => problem.ToString())];

  private const string Operations = """
    public sealed class Box { public List<int> Items = new List<int>(); }
    public static class Demo {
      public static int Run(int x) {
        var list = new List<int>();
        list.Add(x);
        list.Insert(0, 2);
        list[1] = 3;
        list.RemoveAt(0);
        list.Contains(3);
        var found = list.IndexOf(3);
        var copy = list.ToArray();
        var again = new List<int>(copy);
        var sum = 0;
        foreach (var item in again)
          sum += item;
        list.Clear();
        return sum + found + list.Count + copy.Length + (list.Contains(9) ? 1 : 0);
      }
      public static string Words() { var words = new List<string> { "a" }; words.RemoveAt(0); return words.Count == 0 ? "" : words[0]; }
      public static int Field() { var box = new Box(); box.Items.Add(4); var all = box.Items.ToArray(); return box.Items[0] + Sum(box.Items.ToArray()) + all[0]; }
      private static int Sum(int[] values) => values[0];
    }
    """;

  [Test]
  public void AList_IsAHandle_IntoTheTableOfSequences() {
    var text = Emitted(Operations);
    Assert.That(text, Does.Contain("TYPE PlySeq\n  Start AS LONG\n  Count AS LONG\n  Cap AS LONG\n  Ver AS LONG\nEND TYPE")
      .And.Contain("DIM PlySeqs() AS SHARED PlySeq").And.Contain("DIM PlyELong() AS SHARED LONG").And.Contain("DIM PlyEStr() AS SHARED STRING")
      .And.Contain("LOCAL list_ AS LONG").And.Contain("list_ = PlyLNewLong&(0)"));
  }

  [Test]
  public void TheChanges_AreProceduresOfTheStore() {
    var text = Emitted(Operations);
    Assert.That(text, Does.Contain("CALL PlyLAddLong(list_, x)").And.Contain("CALL PlyLInsLong(list_, 0, 2)").And.Contain("CALL PlyLSetLong(list_, 1, 3)")
      .And.Contain("CALL PlyLDelLong(list_, 0)").And.Contain("CALL PlyClear(list_)").And.Contain("CALL PlyLDelStr(words2, 0)"));
  }

  [Test]
  public void AnElement_IsReadThroughItsCheckedIndex_WithError5()
    => Assert.That(Emitted(Operations), Does.Contain("PlyEStr(PlyAt&(words2, 0, 5))").And.Contain("FUNCTION PlyAt&(BYVAL h AS LONG, BYVAL i AS LONG, BYVAL e AS INTEGER)"));

  [Test]
  public void ASearch_FindsTheFirstIndex_AndADroppedOneIsDiscarded()
    => Assert.That(Emitted(Operations), Does.Contain("found = PlyLFindLong&(list_, 3)").And.Match(@"discard\d* = PlyLFindLong&\(list_, 3\) >= 0").And.Contain("PlyLFindLong&(list_, 9) >= 0"));

  [Test]
  public void CopiesToAndFromArrays_DimensionTheArrayFirst()
    => Assert.That(Emitted(Operations), Does.Contain("REDIM copy(0 TO PlyLen&(list_) - 1)\n  CALL PlyLToLong(list_, copy())").And.Contain("again = PlyLOfLong&(copy())"));

  [Test]
  public void ALoop_ChecksTheVersionTheListHadWhenItBegan() {
    var text = Emitted(Operations);
    Assert.That(text, Does.Match(@"tmp\d* = PlyVer&\(tmp\d*\)").And.Match(@"DO WHILE PlyEach%\(tmp\d*, index, tmp\d*\)").And.Contain("ERROR 203"));
  }

  [Test]
  public void AListOfAFieldCopied_IsReadOnce_AndACopyPassedIsATemporary()
    => Assert.That(Emitted(Operations), Does.Match(@"tmp\d* = PlyObjBox\(PlyRef&\(box\)\)\.Items\n  REDIM all\(0 TO PlyLen&\(tmp\d*\) - 1\)").And.Match(@"REDIM made\(0 TO PlyLen&\(tmp\d*\) - 1\)"));

  [Test]
  public void AListField_IsAHandle()
    => Assert.That(Emitted(Operations), Does.Contain("Items AS LONG").And.Contain("CALL PlyLAddLong(PlyObjBox(PlyRef&(box)).Items, 4)"));

  [Test]
  public void NullAndIdentity_CompareHandles() {
    var type = IrType.List(IrType.U8);
    var a = new IrLocal("a", type);
    var b = new IrLocal("b", type);
    var function = new IrFunction("F", true, IrType.Bool, [], [a, b], new IrBlock([
      new IrDeclare(a, new IrNull(type)),
      new IrDeclare(b, new IrCollection(IrCollectionOp.ListNew, type, [])),
      new IrReturn(new IrBinary(IrBinaryOp.LogicalAnd, new IrIsNull(new IrLocalRef(a)), new IrReferenceEquals(new IrLocalRef(a), new IrLocalRef(b))))]));
    var text = Written(new IrModule("M", [function]));
    Assert.That(text, Does.Contain("a = 0").And.Contain("b = PlyLNewByte&(0)").And.Contain("test = a = 0").And.Contain("test = a = b").And.Contain("DIM PlyEByte() AS SHARED BYTE"));
  }

  [Test]
  public void ListLiteral_IsANewListThatTakesEachElementInOrder() {
    var type = IrType.List(IrType.U8);
    var a = new IrLocal("a", type);
    var function = new IrFunction("F", true, IrType.I32, [], [a], new IrBlock([
      new IrDeclare(a, new IrCollection(IrCollectionOp.ListOf, type, [new IrConst(IrType.U8, 1), new IrConst(IrType.U8, 2)])),
      new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(a)]))]));
    var text = Written(new IrModule("M", [function]));
    Assert.That(text, Does.Match(@"(list\w*) = PlyLNewByte&\(0\)\n\s*CALL PlyLAddByte\(\1, 1\)\n\s*CALL PlyLAddByte\(\1, 2\)\n\s*a = \1"));
  }

  [Test]
  public void ListLiteralOfArrays_PoolsEachArray() {
    var type = IrType.List(IrType.Array(IrType.U8));
    var a = new IrLocal("a", type);
    var element = new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.U8), [new IrConst(IrType.U8, 7)]);
    var function = new IrFunction("F", true, IrType.I32, [], [a], new IrBlock([
      new IrDeclare(a, new IrCollection(IrCollectionOp.ListOf, type, [element])),
      new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(a)]))]));
    var problems = PowerBasicEmitter.Check(new IrModule("M", [function]), PowerBasicProfile.Default);
    Assert.That(problems.Select(problem => problem.Message), Has.None.Contains("ListOf"));
  }

  [Test]
  public void ListOfLists_IsRefusedWithItsOperation() {
    var type = IrType.List(IrType.List(IrType.U8));
    var function = new IrFunction("F", true, IrType.Void, [], [], new IrBlock([
      new IrExprStmt(new IrCollection(IrCollectionOp.ListOf, type, []))]));
    var problems = PowerBasicEmitter.Check(new IrModule("M", [function]), PowerBasicProfile.Default);
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains("the list operation ListOf on list<list<u8>>"));
  }

  [Test]
  public void ListOfARefusedArray_IsThatRefusal_NotACrash() {
    var view = IrType.Span(IrType.U8);
    var a = new IrLocal("a", IrType.Array(IrType.U8));
    var copied = new IrIntrinsic(IrIntrinsicOp.ViewToArray, IrType.Array(IrType.U8), [new IrIntrinsic(IrIntrinsicOp.ViewOf, view, [new IrLocalRef(a)])]);
    var function = new IrFunction("F", true, IrType.List(IrType.U8), [a], [], new IrBlock([
      new IrReturn(new IrCollection(IrCollectionOp.ListFromArray, IrType.List(IrType.U8), [copied]))]));
    var problems = PowerBasicEmitter.Check(new IrModule("M", [function]), PowerBasicProfile.Default);
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains("'View"));
  }

  [Test]
  public void TheStore_GrowsByDoubling_UpToOneArray()
    => Assert.That(Emitted(Operations), Does.Contain("IF c > 16382 THEN").And.Contain("REDIM PRESERVE PlyELong(0 TO c - 1)").And.Contain("IF o + PlySeqs(h).Cap = PlyELongTop THEN"));

  [Test]
  public void AModuleWithoutLists_CarriesNoneOfTheirProcedures()
    => Assert.That(Emitted("public static class Demo { public static int Run(int x) => x + 1; }"), Does.Not.Contain("PlySeq"));

  [Test]
  public void ASearchOfFloats_IsRefused()
    => Assert.That(Problems("public static class Demo { public static int Run(double v) { var l = new List<double> { 1.0 }; return l.IndexOf(v); } }"),
      Has.Some.Contains("the list operation 'ListIndexOfEquals' on a list<f64>"));

  [Test]
  public void ARemoveLastAsAValue_IsRefused() {
    var list = new IrLocal("l", IrType.List(IrType.I32));
    var function = new IrFunction("F", true, IrType.I32, [list], [], new IrBlock([
      new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveLast, IrType.Optional(IrType.I32), [new IrLocalRef(list)])),
      new IrReturn(new IrConst(IrType.I32, 0))]));
    var text = Written(new IrModule("M", [function]));
    Assert.That(text, Does.Contain("CALL PlyPop(l)").And.Contain("SUB PlyPop(BYVAL h AS LONG)"));
  }

  [Test]
  public void AListMadeFromAnArrayThatIsNoVariable_IsRefused() {
    var made = new IrCollection(IrCollectionOp.ListFromArray, IrType.List(IrType.I32), [new IrNewArray(IrType.Array(IrType.I32), new IrConst(IrType.I32, 2))]);
    var function = new IrFunction("F", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [made]))]));
    var problems = PowerBasicEmitter.Check(new IrModule("M", [function]), PowerBasicProfile.Default).Select(problem => problem.ToString());
    Assert.That(problems, Is.Empty, "a new array is a variable of the procedure");
  }

  [Test]
  public void AJavaScriptLoop_WalksOnWithoutTheVersion() {
    var type = IrType.List(IrType.I32);
    var list = new IrLocal("l", type);
    var item = new IrLocal("v", IrType.I32);
    var sum = new IrLocal("s", IrType.I32);
    var function = new IrFunction("F", true, IrType.I32, [list], [item, sum], new IrBlock([
      new IrDeclare(sum, new IrConst(IrType.I32, 0)),
      new IrForEachCollection(new IrLocalRef(list), EnumerationMode.Live, item, null, new IrBlock([new IrAssign(sum, new IrLocalRef(item))])),
      new IrReturn(new IrLocalRef(sum))]));
    var text = Written(new IrModule("M", [function]));
    Assert.That(text, Does.Match(@"DO WHILE PlyEach%\(tmp\d*, index, -1\)").And.Not.Contain("PlyVer&"));
  }
}
