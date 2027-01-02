using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.Rust.Printing;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// The operands of a call that read what an operand before them borrows exclusively are bound before the call (#3599, #4272),
/// every other call stays as it is; a call given a view and the array it is of, one of which it writes, is refused (#4844).
/// </summary>
[TestFixture]
public sealed class BorrowOrderEmitTests {

  private static string Emitted(string methods) => RustCrates.ModuleText(RustCrates.Emit(PrototypeFixture.Import("Snippet.cs", "using System; using System.Collections.Generic; " + PrototypeFixture.Wrap(methods)), level: OptimizationLevel.None));

  [TestCase("public static int F(int n) { var a = new byte[] { 1, 2, 3 }; var r = new byte[n]; Array.Copy(a, r, r.Length); return r[0]; }",
    "    let length = r.len() as i32;\n    ply_copy(&a, 0, &mut r, 0, length);\n", TestName = "ACopyOfAsManyElementsAsItsTargetHas")]
  [TestCase("public static int F(int n) { var r = new int[] { 7, n }; Array.Fill(r, r[1]); return r[0]; }",
    "    let value = r[1];\n    r.fill(value);\n", TestName = "AFillWithAnElement")]
  [TestCase("public static void F(int n) { var l = new List<int> { n }; Push(l, l.Count); } static void Push(List<int> l, int v) { l.Add(v); }",
    "    let length = l.len() as i32;\n    push(&mut l, length)", TestName = "AListAndItsCount")]
  [TestCase("public static int F(int n) { var r = new int[] { 7, n }; return Put(r.AsSpan(1), r[n]); } static int Put(Span<int> s, int v) { s[0] = v; return v; }",
    "    let _ = ply_view_from_mut(&mut r, 1);\n    let value = r[n as usize];\n    put(ply_view_from_mut(&mut r, 1), value)\n", TestName = "AViewThatMayTrapBeforeAnElementThatMayTrap")]
  [TestCase("public static int F(int n) { var r = new int[] { 7, n }; return Put(r.AsSpan(1), r.Length); } static int Put(Span<int> s, int v) { s[0] = v; return v; }",
    "    let length = r.len() as i32;\n    put(ply_view_from_mut(&mut r, 1), length)\n", TestName = "AViewBeforeALengthThatCannotTrap")]
  public void AnOperandThatReadsWhatTheCallBorrows_IsBoundFirst(string methods, string expected) => Assert.That(Emitted(methods), Does.Contain(expected));

  [TestCase("public static int F(int n) { var a = new byte[] { 1, 2, 3 }; var r = new byte[n]; Array.Copy(a, r, a.Length); return r[0]; }",
    "    ply_copy(&a, 0, &mut r, 0, a.len() as i32);\n", TestName = "TheLengthOfAnotherArray")]
  [TestCase("public static int F(int n) { var l = new List<int> { n }; return Peek(l, l.Count); } static int Peek(List<int> l, int v) => l[0] + v;",
    "peek(&l, l.len() as i32)", TestName = "AListTheCalleeOnlyReads")]
  public void AnyOtherCall_StaysAsItIs(string methods, string expected) => Assert.That(Emitted(methods), Does.Contain(expected));

  [Test]
  public void ACopyWithinAFieldsArray_IsACopyWithinOne()
    => Assert.That(RustCrates.ModuleText(RustCrates.Emit(RustBorrowOrderCases.OfAField())), Does.Contain("ply_copy_within(&mut self.b, 0, 1, ").And.Not.Contain("&self.b,\n"));

  [TestCase("y[1] = 7; return x[0];", "g(b.subarray(1), b)", TestName = "AViewAndItsArrayWritten")]
  [TestCase("x[1] = 7; return y[0];", "g(b.subarray(1), b)", TestName = "AViewWrittenAndItsArray")]
  [TestCase("x[0] = 7; y[1] = 9; return x[1];", "g(b.subarray(0, 2), b.subarray(1))", TestName = "TwoViewsWritten")]
  [TestCase("y[0] = 7; return x.length;", "g(b.subarray(4), b)", TestName = "AnEmptyView")]
  [TestCase("x[1] = 7; return y[0];", "g(v, b)", TestName = "AViewAVariableHolds")]
  public void ACallGivenAViewAndItsArray_OneOfThemWritten_IsRefused(string body, string call) {
    var module = RustBorrowOrderCases.Overlapping(body, call);
    Assert.That(RustCrates.Check(module).Select(problem => $"{problem.Code} {problem.Message}"), Has.Some.StartsWith("PLY1550 'a call given a view and the array it is of, one of which it writes'"));
  }

  private const string Holder = """
    using System;
    public class Box {
      private byte[] _b = new byte[4];
      private byte[] _c = new byte[4];
      private static int Put(byte[] t, byte[] u, int v) { t[0] = (byte)v; return u[0]; }
      private static int PutAt(Span<byte> t, byte[] u) { t[0] = 1; return u[0]; }
      public int Run(int n) => CALL;
    }
    public static class Order { public static int F(int n) { var b = new Box(); return b.Run(n); } }
    """;

  /// <summary>A view of a field's array and the array are one; the array given twice is a version of the callee that takes it once.</summary>
  [TestCase("PutAt(this._b.AsSpan(1), this._b)", true)]
  [TestCase("Put(this._b, this._b, n)", false)]
  [TestCase("PutAt(this._b.AsSpan(1), this._c)", false)]
  [TestCase("Put(this._b, this._c, n)", false)]
  public void ACallGivenTheArrayOfAFieldTwice(string call, bool refused) {
    var problems = RustCrates.Check(PrototypeFixture.Import("Order.cs", Holder.Replace("CALL", call, System.StringComparison.Ordinal)));
    Assert.That(problems.Select(problem => problem.Code), refused ? Has.Some.EqualTo("PLY1550") : Is.Empty);
  }

  /// <summary>Before the 2024 edition a block's value holds the guard of a cell to the end of the statement around it.</summary>
  [Test]
  public void ACallOfACellBeforeTheEditionOf2024_BindsItsResult() {
    var module = RustBorrowOrderCases.OfACell();
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module, RustProfile.Rust2021)), Does.Contain("let result = Box::put(&mut self.b.borrow_mut(), value);"));
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module, RustProfile.Rust2024)), Does.Not.Contain("let result = "));
  }

  [Test]
  public void ACallGivenTwoViewsItOnlyReads_IsAccepted()
    => Assert.That(RustCrates.Check(RustBorrowOrderCases.Overlapping("return x[0] + y[0];", "g(b.subarray(1), b)")), Is.Empty);

  #region The tree

  private static RsPath P(string name, IrType? type = null) => new(name) { Type = type };

  private static RsReference Lent(RsExpression operand, bool mutable = false, IrType? type = null) => new(mutable, operand) { Type = type };

  private static RsCall Call(string name, params RsExpression[] arguments) => new(P(name), arguments);

  private static RsMethodCall Method(RsExpression receiver, string name, params RsExpression[] arguments) => new(receiver, name, arguments);

  private static RsIndex At(RsExpression array, string index) => new(array, P(index));

  /// <summary>The body of a function with one parameter of its own, one statement and a callee that takes an exclusive slice.</summary>
  private static string Ordered(RsExpression call, int edition = 2024) {
    var callee = new RsFunction("put", "", [new RsParameter("s", "&mut [i32]"), new RsParameter("v", "i32")], null, new RsBlock([], null));
    var caller = new RsFunction("run", "", [new RsParameter("held", "&mut [i32]"), new RsParameter("read", "&[i32]")], null, new RsBlock([new RsExpressionStatement(call)], null));
    var file = new RsFile([], [], [callee, caller]);
    var ordered = RustBorrowOrder.Run(file, edition);
    return string.Join("\n", RustPrinter.Print((RsFunction)ordered.Items[1]).Split('\n').Skip(1).TakeWhile(line => line != "}").Select(line => line.Trim()));
  }

  private static RsExpression Grow(string array) => Call("grow", Lent(P(array), true));

  private static readonly TestCaseData[] _trees = [
    new TestCaseData(Call("put", P("held"), At(P("held"), "i")), "let value = held[i];\nput(held, value);").SetArgDisplayNames("a parameter that is a borrow, lent on"),
    new TestCaseData(Call("put", P("read"), At(P("read"), "i")), "put(read, read[i]);").SetArgDisplayNames("a parameter that is a shared borrow"),
    new TestCaseData(Call("peek", P("held"), At(P("held"), "i")), "peek(held, held[i]);").SetArgDisplayNames("a callee the file does not have"),
    new TestCaseData(Method(Call("ply_view_mut", P("held"), new RsLiteral("0"), P("n")), "fill", At(P("held"), "i")), "let _ = ply_view_mut(held, 0, n);\nlet value = held[i];\nply_view_mut(held, 0, n).fill(value);").SetArgDisplayNames("a view of a borrow"),
    new TestCaseData(Call("put", Call("ply_view_from_mut", Lent(P("a"), true), Call("next", P("n"))), At(P("a"), "i")),
      "let value = next(n);\nlet _ = ply_view_from_mut(&mut a, value);\nlet value_2 = a[i];\nput(ply_view_from_mut(&mut a, value), value_2);").SetArgDisplayNames("a view whose position is a call"),
    new TestCaseData(Call("put", new RsTry(Method(Call("ply_view_from_mut", Lent(P("a"), true), new RsLiteral("1")), "ok_or", P("E"))), At(P("a"), "i")),
      "let _ = ply_view_from_mut(&mut a, 1).ok_or(E)?;\nlet value = a[i];\nput(ply_view_from_mut(&mut a, 1).ok_or(E)?, value);").SetArgDisplayNames("a view whose trap is handed on"),
    new TestCaseData(Call("put", new RsBlockExpression(new RsBlock([new RsLet("start", false, null, Call("next", P("n")))], Call("ply_view_from_mut", Lent(P("a"), true), P("start")))), Method(P("a"), "len")),
      "let start = next(n);\nlet value = a.len();\nput(ply_view_from_mut(&mut a, start), value);").SetArgDisplayNames("a view with its positions in a block"),
    new TestCaseData(Call("put", Lent(At(P("rows"), "i"), true), At(At(P("rows"), "j"), "k")), "let _ = &mut rows[i];\nlet value = rows[j][k];\nput(&mut rows[i], value);").SetArgDisplayNames("an element borrowed"),
    new TestCaseData(Call("put", Lent(new RsIndex(P("rows"), Call("next", P("n"))), true), At(At(P("rows"), "j"), "k")), "let value = next(n);\nlet _ = &mut rows[value];\nlet value_2 = rows[j][k];\nput(&mut rows[value], value_2);").SetArgDisplayNames("an element at a computed position"),
    new TestCaseData(Call("three", Call("next", P("n")), Lent(P("a"), true), P("k"), Call("sum", Lent(P("a")))), "let value = next(n);\nlet value_2 = sum(&a);\nthree(value, &mut a, k, value_2);").SetArgDisplayNames("an operand with an effect before it"),
    new TestCaseData(Call("three", P("k"), Lent(P("a"), true), new RsBlockExpression(new RsBlock([new RsExpressionStatement(new RsAssign(P("k"), "=", new RsLiteral("2")))], Method(P("a"), "len")))),
      "let value = k;\nlet value_2 = {\nk = 2;\na.len()\n};\nthree(value, &mut a, value_2);").SetArgDisplayNames("a variable a later operand assigns"),
    new TestCaseData(Call("three", P("c"), Lent(P("a"), true), Call("sum", Lent(P("c"), true), Lent(P("a")))), "let value = c;\nlet value_2 = sum(&mut c, &a);\nthree(value, &mut a, value_2);").SetArgDisplayNames("a variable a later operand lends"),
    new TestCaseData(Call("three", Lent(P("a"), true), Lent(Call("text", At(P("a"), "i"))), Lent(P("s"))), "let value = text(a[i]);\nthree(&mut a, &value, &s);").SetArgDisplayNames("a borrowed temporary"),
    new TestCaseData(Call("three", Lent(P("a"), true), Lent(new RsParenthesized(Call("text", At(P("a"), "i"))))), "let value = text(a[i]);\nthree(&mut a, &value);").SetArgDisplayNames("a borrowed temporary in parentheses"),
    new TestCaseData(Call("three", Lent(P("a"), true), Lent(At(P("c"), "i")), Method(P("a"), "len")), "let value = &c[i];\nlet value_2 = a.len();\nthree(&mut a, value, value_2);").SetArgDisplayNames("an element of another array borrowed between them"),
    new TestCaseData(Call("three", Lent(P("a"), true), Lent(At(P("a"), "i"), type: IrType.String)), "let value = a[i].to_vec();\nthree(&mut a, &value);").SetArgDisplayNames("a string of the array"),
    new TestCaseData(Call("three", Lent(P("a"), true), Lent(At(P("a"), "i"), type: IrType.Array(IrType.U8))), "three(&mut a, &a[i]);").SetArgDisplayNames("an array of the array, which stays"),
    new TestCaseData(Call("three", Lent(P("a"), true), Lent(P("a"), true)), "three(&mut a, &mut a);").SetArgDisplayNames("two exclusive borrows, which stay"),
    new TestCaseData(Call("put", Lent(new RsField(P("self"), "b"), true), Method(P("self"), "total")), "let value = self.total();\nput(&mut self.b, value);").SetArgDisplayNames("a method of the owner"),
    new TestCaseData(Call("put", Lent(new RsField(P("self"), "b"), true), new RsField(P("self"), "c")), "put(&mut self.b, self.c);").SetArgDisplayNames("another field of the owner"),
    new TestCaseData(Call("put", Lent(P("a"), true), new RsField(At(P("a"), "i"), "x")), "let value = a[i].x;\nput(&mut a, value);").SetArgDisplayNames("a field of an element"),
    new TestCaseData(Call("put", Lent(Method(new RsField(P("o"), "b"), "borrow_mut"), true), new RsCast(Method(Method(new RsField(P("o"), "b"), "borrow"), "len"), "i32")), "let length = o.b.borrow().len() as i32;\nput(&mut o.b.borrow_mut(), length);").SetArgDisplayNames("the guard of a cell"),
    new TestCaseData(Call("put", Lent(Method(new RsField(P("o"), "b"), "borrow_mut"), true), Call("size", Lent(P("o")))), "put(&mut o.b.borrow_mut(), size(&o));").SetArgDisplayNames("the guard of a cell and its owner"),
    new TestCaseData(Method(Method(new RsField(P("o"), "b"), "borrow_mut"), "push", Method(Method(new RsField(P("o"), "b"), "borrow"), "len")), "let value = o.b.borrow().len();\no.b.borrow_mut().push(value);").SetArgDisplayNames("a method on the guard of a cell"),
    new TestCaseData(Method(P("a"), "push", Method(P("a"), "len")), "a.push(a.len());").SetArgDisplayNames("a method of a vector"),
    new TestCaseData(Method(Call("make"), "fill", At(P("a"), "i")), "make().fill(a[i]);").SetArgDisplayNames("a fill of a temporary"),
    new TestCaseData(Call("put", Lent(Call("make"), true), At(P("a"), "i")), "put(&mut make(), a[i]);").SetArgDisplayNames("a borrowed temporary written"),
    new TestCaseData(Call("put", Lent(new RsParenthesized(new RsUnary("*", P("a"))), true), new RsBinary(new RsUnary("-", At(P("a"), "i")), "+", new RsLiteral("1"))), "let value = -a[i] + 1;\nput(&mut (*a), value);").SetArgDisplayNames("what a reference refers to")
  ];

  [TestCaseSource(nameof(_trees))]
  public void ATree_IsOrdered(RsExpression call, string expected) => Assert.That(Ordered(call), Is.EqualTo(expected));

  [Test]
  public void ACallBehindAnotherOperand_KeepsItsBlock()
    => Assert.That(Ordered(new RsAssign(P("x"), "=", new RsBinary(Call("next", P("n")), "+", Call("put", Lent(P("a"), true), Method(P("a"), "len"))))), Is.EqualTo("x = next(n)\n+ ({\nlet value = a.len();\nput(&mut a, value)\n});"));

  [Test]
  public void ACallAStatementEvaluatesFirst_TakesItsBindingsBesideIt()
    => Assert.That(Ordered(new RsAssign(P("x"), "=", new RsBinary(new RsCast(Method(Call("put", Lent(P("a"), true), Method(P("a"), "len")), "abs"), "i64"), "+", Call("next", P("n"))))),
      Is.EqualTo("let value = a.len();\nx = put(&mut a, value).abs() as i64 + next(n);"));

  /// <summary>The guard of the cell a call takes is given back before the rest of the statement reads the cell, in a block of its own too where the edition holds it longer.</summary>
  [TestCase(2024, "let length = o.b.borrow().len() as i32;\nlet value = put(&mut o.b.borrow_mut(), length);\nx = value + o.b.borrow()[i];")]
  [TestCase(2021, "let length = o.b.borrow().len() as i32;\nlet value = put(&mut o.b.borrow_mut(), length);\nx = value + o.b.borrow()[i];")]
  public void ACallThatTakesTheGuardOfACell_GivesItBackBeforeTheRest(int edition, string expected) {
    var cell = new RsField(P("o"), "b");
    var call = Call("put", Lent(Method(cell, "borrow_mut"), true), new RsCast(Method(Method(cell, "borrow"), "len"), "i32")) with { Type = IrType.I32 };
    Assert.That(Ordered(new RsAssign(P("x"), "=", new RsBinary(call, "+", At(Method(cell, "borrow"), "i"))), edition), Is.EqualTo(expected));
  }

  private static RsExpression Measured() => Call("put", Lent(P("a"), true), Method(P("a"), "len"));

  private static readonly TestCaseData[] _first = [
    new TestCaseData(new RsReturn(Measured()), "return put(&mut a, value);").SetArgDisplayNames("a returned call"),
    new TestCaseData(new RsTry(Measured()), "put(&mut a, value)?;").SetArgDisplayNames("a call whose error is handed on"),
    new TestCaseData(new RsIf(new RsBinary(Measured(), ">", new RsLiteral("3")), new RsBlock([new RsExpressionStatement(Call("next", P("n")))], null), null), "if put(&mut a, value) > 3 {\nnext(n);").SetArgDisplayNames("a call in a condition"),
    new TestCaseData(Call("put", Lent(P("a"), true), Call("sum", Measured(), Lent(P("a")))), "let value_2 = sum(\n{\nlet value = a.len();").SetArgDisplayNames("a call in an operand that is bound")
  ];

  [TestCaseSource(nameof(_first))]
  public void WhatAStatementEvaluatesFirst_TakesItsBindingsBesideIt(RsExpression statement, string expected)
    => Assert.That(Ordered(statement), Does.Contain(expected));

  [TestCase(">")]
  [TestCase("&&")]
  public void StatementsWithoutSuchACall_StayAsTheyAre(string operation) {
    RsExpression[] others = [new RsReturn(null), new RsReturn(P("n")), new RsTry(P("n")), new RsCast(P("n"), "i32"), new RsIf(new RsBinary(P("n"), operation, P("k")), new RsBlock([], P("n")), null), new RsAssign(P("x"), "=", P("n")), new RsAssign(At(P("x"), "i"), "=", P("n"))];
    var body = new RsBlock([.. others.Select(other => new RsExpressionStatement(other)), new RsLet("late", false, "i32", null), new RsExpressionStatement(Measured())], null);
    var ordered = RustBorrowOrder.Run(new RsFile([], [], [new RsFunction("run", "", [], null, body)]));
    Assert.That(((RsFunction)ordered.Items[0]).Body.Statements.Take(8), Is.EqualTo(body.Statements.Take(8)));
  }

  [Test]
  public void TheValueOfALetAndOfABlock_TakeTheBindingsBesideThem() {
    var call = Call("put", Lent(P("a"), true), Method(P("a"), "len"));
    var body = new RsBlock([new RsLet("x", false, null, call)], call);
    var file = new RsFile([], [], [new RsFunction("run", "", [], "i32", body)]);
    Assert.That(RustPrinter.Print(RustBorrowOrder.Run(file)), Does.Contain("    let value = a.len();\n    let x = put(&mut a, value);\n    let value_2 = a.len();\n    put(&mut a, value_2)\n"));
  }

  [Test]
  public void AFileWithoutSuchACall_IsTheSameFile() {
    var file = new RsFile([], [], [new RsFunction("run", "", [], null, new RsBlock([new RsExpressionStatement(Call("put", Lent(P("a"), true), P("n")))], null))]);
    Assert.That(RustBorrowOrder.Run(file), Is.SameAs(file));
  }

  #endregion

}
