using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Variables of one name in scopes beside each other, of which not every one is read (#3200): Go refuses a
/// variable declared and not used, so each is written or left out by the reads of its own scope.
/// </summary>
[TestFixture]
public sealed class UnreadLocalTests {

  private static readonly IrType _list = IrType.List(IrType.I32);
  private static readonly IrType _map = IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion);
  private static readonly IrType _action = IrType.Function(IrType.Void);
  private static readonly IrLocal _x = L("x", IrType.I32);
  private static readonly IrLocal _y = L("y", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _l = L("l", _list);
  private static readonly IrLocal _m = L("m", _map);
  private static readonly IrLocal _f = L("f", _action);

  private static IrFunction Next { get; } = Function("Next", IrType.I32, [], new IrReturn(I(7)));

  private static IrCall Called { get; } = new("Next", IrType.I32, []);

  /// <summary><c>s += x</c></summary>
  private static IrStmt Adds(IrLocal local) => new IrAssign(_s, Bin(IrBinaryOp.Add, R(_s), R(local)));

  /// <summary>The body of <c>F</c>, which reads <c>x</c> in a scope of its own in front of the statements.</summary>
  private static string Behind(IrLocal[] locals, params IrStmt[] body) {
    var function = new IrFunction("F", true, IrType.I32, [_l, _m], [_s, _x, .. locals], new([
      new IrDeclare(_s, I(0)), new IrIf(Bin(IrBinaryOp.Less, R(_s), I(1)), Block(new IrDeclare(_x, Called), Adds(_x), Adds(_x)), null), .. body, new IrReturn(R(_s))
    ]));
    var module = new IrModule("M", [Next, function]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var text = Emit(module);
    return text[text.IndexOf("func F(", System.StringComparison.Ordinal)..];
  }

  private static int Count(string text, string part) => text.Split(part).Length - 1;

  [Test]
  public void ALoopVariableNothingReads_BesideOneOfItsName_IsNotDeclared() {
    var text = Emit(PrototypeFixture.Import("S.cs", "public static class S { public static int F(byte[] d) { var s = 0; foreach (var x in d) s += x; foreach (var x in d) s += 2; return s; } }"));
    Assert.That((Count(text, ":= range d"), Count(text, "for range d")), Is.EqualTo((1, 1)), text);
  }

  [Test]
  public void TheFirstOfTwo_IsLeftOutAsTheSecondIs() {
    var text = Emit(PrototypeFixture.Import("S.cs", "public static class S { public static int F(byte[] d) { var s = 0; foreach (var x in d) s += 2; foreach (var x in d) s += x; return s; } }"));
    Assert.That((Count(text, ":= range d"), Count(text, "for range d")), Is.EqualTo((1, 1)), text);
    Assert.That(text.IndexOf("for range d", System.StringComparison.Ordinal), Is.LessThan(text.IndexOf(":= range d", System.StringComparison.Ordinal)));
  }

  [Test]
  public void BothRead_AreBothDeclared() {
    var text = Behind([], Block(new IrDeclare(_x, Called), Adds(_x), Adds(_x)));
    Assert.That(Count(text, "x := Next()"), Is.EqualTo(2), text);
  }

  /// <summary>Of a variable only written the effects of the values are left.</summary>
  [Test]
  public void AVariableOnlyWritten_KeepsTheEffectsOfItsValues() {
    var text = Behind([], new IrIf(Bin(IrBinaryOp.Less, R(_s), I(9)), Block(new IrDeclare(_x, null), new IrAssign(_x, Called), new IrAssign(_x, I(3))), null));
    Assert.That(text, Does.Contain("if s < 9 {\n\t\tNext()\n\t}\n"));
  }

  /// <summary>A variable only another one is made of, which nothing reads, is left out with it (#4434).</summary>
  [Test]
  public void AVariableOnlyCopied_IsLeftOutWithItsCopy() => Assert.Multiple(() => {
    IrLocal a = L("a", IrType.I32), b = L("b", IrType.I32);
    Assert.That(Behind([a, b], new IrDeclare(a, Called), new IrDeclare(b, R(a))), Does.Contain("\tNext()\n").And.Not.Contain("a := "), "a copy");
    Assert.That(Behind([a, b, _y], new IrDeclare(a, Called), new IrDeclare(b, R(a)), new IrDeclare(_y, null), new IrAssign(_y, R(b))), Does.Contain("\tNext()\n").And.Not.Contain("a := ").And.Not.Contain("b := "), "a copy of a copy");
    Assert.That(Behind([a, b], new IrDeclare(a, Called), new IrDeclare(b, R(a)), Adds(a)), Does.Contain("a := Next()").And.Not.Contain("b := "), "read elsewhere");
    Assert.That(Behind([a, b], new IrDeclare(a, Called), new IrDeclare(b, R(a)), Adds(b)), Does.Contain("a := Next()"), "a copy that is read");
  });

  [Test]
  public void AnAssignmentInsideAnExpression_IsItsValue() {
    var text = Behind([], Block(new IrDeclare(_x, null), new IrAssign(_s, Bin(IrBinaryOp.Multiply, new IrBind(_x, Called), R(_s)))));
    Assert.That(text, Does.Contain("\ts = Next() * s\n").And.Not.Contain("var x"));
  }

  [Test]
  public void AnElementOfAList_IsNotNamed() {
    var text = Behind([], new IrForEachCollection(R(_l), EnumerationMode.Live, _x, null, Block(new IrAssign(_s, Bin(IrBinaryOp.Add, R(_s), I(2))))));
    Assert.That(text, Does.Contain("for range *l {\n"));
  }

  [Test]
  public void AnEntryOfAMap_NamesWhatItsLoopReads() {
    Assert.Multiple(() => {
      Assert.That(Behind([_y], new IrForEachCollection(R(_m), EnumerationMode.Live, _x, _y, Block(Adds(_y)))), Does.Contain("\t\ty := t.value\n"));
      Assert.That(Behind([_y], new IrForEachCollection(R(_m), EnumerationMode.Live, _y, _x, Block(Adds(_y)))), Does.Contain("\t\ty := t.key\n"));
      Assert.That(Behind([_y], new IrForEachCollection(R(_m), EnumerationMode.Live, _y, _x, Block(Adds(_y), Adds(_x)))), Does.Contain("\t\ty, x := t.key, t.value\n"));
    });
  }

  [Test]
  public void AnException_IsNamedByTheClauseThatReadsIt() {
    var text = Emit(PrototypeFixture.Import("S.cs", Throws
      + "public static int F(int k) { var s = 0; try { s = G(k); } catch (E e) { s = e.Code; } try { s += G(k + 1); } catch (E e) { s += 5; } return s; } }"));
    Assert.That((Count(text, "if e, ok := "), Count(text, "if _, ok2 := ")), Is.EqualTo((1, 1)), text);
  }

  private const string Throws = "public class E : System.Exception { public int Code; public E(int code) : base(\"e\") { this.Code = code; } } public static class S { static int G(int k) { if (k > 2) throw new E(k); return k; } ";

  /// <summary>A filter reads the exception as the body does.</summary>
  [Test]
  public void AFilterThatReadsTheException_KeepsItsName() {
    var text = Emit(PrototypeFixture.Import("S.cs", Throws + "public static int F(int k) { var s = 0; try { s = G(k); } catch (E e) when (e.Message == \"e\") { s = 1; } try { s += G(k + 1); } catch (E e) { s += 5; } return s; } }"));
    Assert.That((Count(text, "if e, ok := "), Count(text, "if _, ok2 := ")), Is.EqualTo((1, 1)), text);
  }

  /// <summary>A clause without a name declares nothing, and the scopes of a finally block are its own.</summary>
  [Test]
  public void AVariableOfAFinallyBlock_IsLeftOutByTheReadsOfItsLoop() {
    var text = Emit(PrototypeFixture.Import("S.cs", Throws + "public static int F(int k) { var s = 0; foreach (var x in new int[1]) s += x; try { s += G(k + 2); } catch (E) { s += 6; } finally { foreach (var x in new int[3]) s += 1; } return s; } }"));
    Assert.That((Count(text, "x := "), Count(text, "if _, ok := ")), Is.EqualTo((1, 1)), text);
  }

  /// <summary>The scope of a declaration reaches into the blocks behind it, those inside an expression among them; the value behind such a block reads what the block declares.</summary>
  [Test]
  public void AWriteInAnInnerBlock_IsOneOfItsScope() {
    var inner = new IrBlockValue(Block(new IrAssign(_x, Called), new IrDeclare(_y, Called)), R(_y));
    var text = Behind([_y], Block(new IrDeclare(_x, I(1)), Block(new IrAssign(_x, I(2))), new IrAssign(_s, Bin(IrBinaryOp.Add, R(_s), inner))), Block(new IrDeclare(_y, Called)));
    Assert.That(text, Does.Contain("\t\tNext()\n\t\ty := Next()\n\t\ts += y\n\t}\n\tNext()\n").And.Not.Contain("x = "));
  }

  /// <summary>A closure that only writes a variable writes none that nothing reads; one with a variable of its own of the name keeps it.</summary>
  [Test]
  public void AClosure_WritesAVariableOnlyWhereItIsRead() {
    var writes = new IrLambda(_action, [_x], [], [], Block(new IrAssign(_x, Called)));
    var own = new IrLambda(_action, [], [], [_x], Block(new IrDeclare(_x, Called), new IrGlobalAssign(_global, R(_x))));
    var call = new IrExprStmt(new IrInvoke(IrType.Void, R(_f), []));
    Assert.Multiple(() => {
      Assert.That(Behind([_f], Block(new IrDeclare(_x, I(1)), new IrDeclare(_f, writes), call)), Does.Contain("f := func() {\n\t\t\tNext()\n\t\t}\n").And.Not.Contain("x = Next()"));
      Assert.That(Behind([_f], Block(new IrDeclare(_x, I(1)), new IrDeclare(_f, writes), call, Adds(_x))), Does.Contain("f := func() {\n\t\t\tx = Next()\n\t\t}\n"));
    });
    var module = new IrModule("M", [Next, new IrFunction("F", true, IrType.I32, [], [_s, _x, _f], new([
      new IrDeclare(_s, I(0)), Block(new IrDeclare(_x, Called), Adds(_x)), new IrDeclare(_f, own), call, Block(new IrDeclare(_x, Called)), new IrReturn(R(_s))
    ]))]) { Globals = [_global] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Emit(module), Does.Contain("f := func() {\n\t\tx := Next()\n").And.Contain("\tNext()\n\treturn s\n"));
  }

  private static readonly IrGlobal _global = new("G", IrType.I32, null);

  /// <summary>A variable whose name another one would take keeps clear of it.</summary>
  [Test]
  public void TheNamesOfTheOthers_StayAsTheyAre() {
    var unread = L("xUnread", IrType.I32);
    var text = Behind([unread], new IrDeclare(unread, Called), Adds(unread), Block(new IrDeclare(_x, Called)), Adds(unread));
    Assert.That(text, Does.Contain("xUnread := Next()").And.Not.Contain("xUnread2"));
    Assert.That(Count(text, "\tNext()\n"), Is.EqualTo(1), text);
  }

}
