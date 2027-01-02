using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// What the sources of the frontend tests showed when each was built as Go: packages the compiler refused (#4512,
/// #4513, #4514, #4820), a type it had no form for (#4821) and answers other than those of the original (#4515, #4516, #4517, #4523, #4528, #4819).
/// </summary>
[TestFixture]
public sealed class FrontendSourceTests {

  private static string Text(GoTranslation translation) {
    Assert.That(translation.Problems, Is.Empty);
    return string.Join("\n", translation.Files!.Where(file => file.Path.EndsWith(".go", System.StringComparison.Ordinal)).Select(file => file.Content)).ReplaceLineEndings("\n");
  }

  private static string OfCSharp(string members) => Text(GoFixtures.Translate(PrototypeFixture.Import("S.cs", $"using System; using System.Collections.Generic; public static class S {{ {members} }}")));

  private static GoTranslation OfJavaScript(string source, string file = "snippet.js") {
    var result = JavaScriptFrontend.Import(file, source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    return GoFixtures.Translate(result.Module!);
  }

  // #4512, rows 1 to 3.
  [TestCase(32, int.MinValue, "OnesCount32(uint32(2147483648))")]
  [TestCase(32, -1, "OnesCount32(uint32(4294967295))")]
  [TestCase(32, int.MaxValue, "OnesCount32(uint32(2147483647))")]
  [TestCase(64, -1, "OnesCount64(uint64(18446744073709551615))")]
  [TestCase(64, long.MinValue, "OnesCount64(uint64(9223372036854775808))")]
  [TestCase(16, short.MinValue, "OnesCount16(uint16(32768))")]
  [TestCase(8, -1, "OnesCount8(uint8(255))")]
  [TestCase(8, sbyte.MaxValue, "OnesCount8(uint8(127))")]
  public void AConstantOutsideTheUnsignedType_IsWrapped(int bits, long value, string expected) {
    var type = bits switch { 8 => IrType.I8, 16 => IrType.I16, 32 => IrType.I32, _ => IrType.I64 };
    Assert.That(Emit(Returning(IrType.I32, [], new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [C(type, value)]))), Does.Contain(expected));
  }

  // #4512, rows 3 and 4.
  [Test]
  public void AValueThatIsNoConstant_IsConvertedAsBefore()
    => Assert.That(Emit(Returning(IrType.I32, [L("x", IrType.I32)], new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [R(L("x", IrType.I32))]))), Does.Contain("OnesCount32(uint32(x))"));

  // #4819, rows 1 to 3: the jump alone, and nothing behind it.
  [TestCase("static int _n; static void G() { try { return; } catch (Exception) { _n = 50; } _n += 100; } public static int F(int k) { _n = k; G(); return _n; }", "func F(k int32) int32 {\n\treturn k\n}", "100")]
  [TestCase("public static int F(int k) { while (k > 0) { --k; try { break; } catch (Exception) { k = 50; } k += 1000; } return k; }", "\t\tk--\n\t\tbreak\n", "1000")]
  [TestCase("public static int F(int k) { for (var i = 0; i < 3; ++i) { k += i; try { continue; } catch (FormatException) { k = 50; } k += 1000; } return k; }", "\t\tk += i\n\t\tcontinue\n", "1000")]
  [TestCase("public static int F(int k) { while (k > 0) { --k; try { try { break; } catch (FormatException) { k = 50; } } catch (Exception) { k = 60; } k += 1000; } return k; }", "\t\tk--\n\t\tbreak\n", "1000")]
  public void ATryThatOnlyLeaves_IsItsJump(string members, string form, string dead)
    => Assert.That(OfCSharp(members), Does.Contain(form).And.Not.Contain("plyCatch").And.Not.Contain("plyTry").And.Not.Contain(dead));

  // #4819: what the passes leave out by the option is still there, behind the jump.
  [Test]
  public void ATryThatOnlyLeaves_LeavesWithoutThePasses() {
    var module = PrototypeFixture.Import("S.cs", "using System; public static class S { static int _n; public static void F() { try { return; } catch (Exception) { _n = 50; } _n += 100; } }");
    var text = GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, TargetPassOptions.None).Files.Single(file => file.Path == "s.go").Content;
    Assert.That(text, Does.Contain("\treturn\n").And.Not.Contain("plyTry"));
  }

  // #4819, row 4.
  [Test]
  public void ATryWithoutAStatement_IsNothing()
    => Assert.That(OfCSharp("public static int F(int k) { try { } catch (Exception) { k = 50; } return k; }"), Does.Contain("func F(k int32) int32 {\n\treturn k\n}"));

  private const string Errors = "public class A : Exception { public A(string m) : base(m) { } } public class B : Exception { public B(string m) : base(m) { } } public sealed class C : A { public C(string m) : base(m) { } } ";

  // #4820, rows 1 to 4: a pointer to a class of the module, whose type := would give the variable.
  [TestCase("Exception e = new B(\"x\"); if (k > 0) e = new A(\"y\"); return e.Message;", "var e error = NewB(\"x\")")]
  [TestCase("Exception e = new A(\"x\"); if (k > 0) e = new C(\"y\"); return e.Message;", "var e error = NewA(\"x\")")]
  [TestCase("Exception e; if (k > 0) e = new A(\"y\"); else e = new B(\"z\"); return e.Message;", "var e error\n")]
  [TestCase("var e = k > 0 ? new A(\"y\") : (Exception)new B(\"z\"); return e.Message;", "var e error\n")]
  [TestCase("Exception e; var s = (e = new B(\"x\")).Message; if (k > 0) e = new A(\"y\"); return s + e.Message;", "var e error = NewB(\"x\")")]
  [TestCase("var b = new B(\"x\"); Exception e = b; if (k > 0) e = new A(\"y\"); return e.Message + b.Message;", "var e error = b\n")]
  public void AVariableOfTheTypeException_KeepsItsType(string body, string form) => Assert.That(OfCSharp($"{Errors} public static string F(int k) {{ {body} }}"), Does.Contain(form));

  // #4820, row 5: what Go has as an error gives the variable the type by itself.
  [TestCase("Exception e = new FormatException(\"x\"); if (k > 0) e = new A(\"y\"); return e.Message;")]
  [TestCase("A a = k > 1 ? new A(\"x\") : new C(\"z\"); Exception e = a; if (k > 0) e = new B(\"y\"); return e.Message;")]
  public void AnError_GivesTheVariableItsType(string body) => Assert.That(OfCSharp($"{Errors} public static string F(int k) {{ {body} }}"), Does.Contain("e := ").And.Not.Contain("var e error"));

  // #4821, rows 1 and 2: the slice of the view, whose nil is the one that is absent.
  [Test]
  public void AViewThatMayBeNull_IsASliceThatMayBeNil() {
    var text = Text(OfJavaScript("class H { constructor() { /** @type {Uint8Array} */ this.m = null; } /** @param {Uint8Array} b @param {int32} n */ put(b, n) { this.m = b.subarray(n); } } /** @param {int32} n @returns {int32} */ export function f(n) { const h = new H(); if (n > 0) h.put(new Uint8Array(4), n); return h.m === null ? -1 : h.m.length; }"));
    Assert.That(text, Does.Contain("\tm []uint8\n").Or.Contain("\tM []uint8\n"));
    Assert.That(text, Does.Contain(" == nil {").Or.Contain(" != nil {"));
    Assert.That(text, Does.Not.Contain("plySome").And.Not.Contain("*[]uint8"));
  }

  private static readonly IrType _memory = IrType.Memory(IrType.U8), _view = IrType.Optional(_memory);

  // #4821, row 3: a memory nothing was stored into is nil as well, and no absent one.
  [Test]
  public void AMemoryThatMayBeNil_IsSomeOfAnEmptyOne() {
    var m = L("m", _memory);
    Assert.That(Emit(Returning(_view, [m], new IrSome(R(m)))), Does.Contain("return plySomeUint8(m2)").And.Contain("func plySomeUint8(v []uint8) []uint8 {\n\tif v == nil {\n\t\treturn []uint8{}\n\t}\n\treturn v\n}"));
  }

  // #4820: a class of a hierarchy is given as an error by its function, and a choice with a constant arm.
  [TestCase("static string G(C c, int k) { Exception e = c; if (k > 0) e = new B(\"y\"); return e.Message; } public static string F(int k) => G(new C(\"x\"), k) + G(new C(\"z\"), 0);", "e := plyCAsError(c)\n")]
  [TestCase("static string G(A a, int k) { Exception e = a; if (k > 0) e = new B(\"y\"); return e.Message; } public static string F(int k) => G(new A(\"x\"), k) + G(new C(\"z\"), 0);", "e := plyAAsError(a)\n")]
  [TestCase("public static string F(int k) { Exception e = k > 0 ? new B(\"y\") : null; return e == null ? \"none\" : e.Message; }", "var e error\n")]
  public void AVariableThatBeginsWithAnother_KeepsItsType(string members, string declaration) => Assert.That(OfCSharp(Errors + members), Does.Contain(declaration));

  // #4821: one function for all memories of a type.
  [Test]
  public void TwoMemoriesThatMayBeNil_ShareTheFunction() {
    var (m, n, t) = (L("m", _memory), L("n", _memory), L("t", IrType.Bool));
    var text = Emit(Returning(_view, [m, n, t], new IrConditional(R(t), new IrSome(R(m)), new IrSome(R(n)))));
    Assert.That(text.Split("func plySomeUint8(").Length, Is.EqualTo(2));
    Assert.That(text.Split("plySomeUint8(").Length, Is.EqualTo(4));
  }

  // #4821: what a slice expression or the storage of an array gives is never nil, nor is what an optional is known to hold.
  [Test]
  public void AMemoryMadeThere_IsTheSliceItself() {
    var (a, v) = (L("a", IrType.Array(IrType.U8)), L("v", _view));
    var whole = new IrIntrinsic(IrIntrinsicOp.ViewOf, _memory, [R(a)]);
    Assert.That(Emit(Returning(_view, [a], new IrSome(whole))), Does.Contain("return a\n").And.Not.Contain("plySome"));
    Assert.That(Emit(Returning(_view, [a], new IrSome(new IrIntrinsic(IrIntrinsicOp.Slice, _memory, [whole, C(IrType.I32, 1)])))), Does.Not.Contain("plySome"));
    Assert.That(Emit(Returning(_view, [v], new IrSome(new IrUnwrap(R(v))))), Does.Contain("panic(\"missing value\")").And.Not.Contain("plySome"));
  }

  // #4513, row 1.
  [Test]
  public void AVariableBehindAThrow_IsNotDeclared() {
    var text = OfCSharp("private sealed class C { public C(int n) => throw new InvalidOperationException(\"new \" + n); } public static string F(int n) { try { if (n > 0) new C(n); } catch (Exception e) { return e.Message; } return \"none\"; }");
    Assert.That(text, Does.Contain("panic(\"new \" + strconv.FormatInt(int64(n), 10))").And.Not.Contain("c := &C{}"));
  }

  // #4514, rows 1 to 3.
  [TestCase("main", null, "main_")]
  [TestCase("Main", null, "main_")]
  [TestCase("domain", null, "domain")]
  [TestCase("mainframe", null, "mainframe")]
  [TestCase("m", "example.com/main", "main_")]
  [TestCase("m", "example.com/main/v2", "main_")]
  public void APackage_IsNeverAProgram(string name, string? path, string package) {
    var module = Returning(IrType.I32, [], I(1)) with { Name = name };
    var options = path is null ? null : new GoEmitOptions { ModulePath = path };
    Assert.That(GoEmitter.PackageName(module, options), Is.EqualTo(package));
    Assert.That(GoEmitter.ModulePath(module, options), Is.EqualTo(path ?? package));
  }

  private const string Calls = "static int _calls; static byte[] Made(byte[] a) { _calls = _calls * 10 + 7; return a; } static int N(int n) { _calls++; return n; } ";

  // #4515, rows 1 and 3.
  [TestCase("Array.Copy(Made(a), Made(t), N(n));", "made(a)", "made(t)", "n(k)")]
  [TestCase("Array.Copy(Made(a), N(n), Made(t), N(1), 2);", "made(a)", "n(k)", "made(t)", "n(1)")]
  public void TheOperandsOfACopiedRange_RunFromTheLeft(string statement, params string[] order) {
    var text = OfCSharp(Calls + $"static void G(byte[] a, byte[] t, int k) {{ {statement.Replace("N(n)", "N(k)", System.StringComparison.Ordinal)} }} public static int F(int n) {{ _calls = 0; G(new byte[4], new byte[6], n); return _calls; }}");
    var at = order.Select(call => text.IndexOf(call, System.StringComparison.Ordinal)).ToList();
    Assert.That(at, Has.None.EqualTo(-1), text);
    Assert.That(at, Is.Ordered, text);
  }

  // #4515, row 2.
  [Test]
  public void ACopiedRangeWithoutEffects_IsOneStatement()
    => Assert.That(OfCSharp("public static void F(byte[] a, byte[] t, int n) => Array.Copy(a, 1, t, 2, n);"), Does.Contain("\tcopy(t[2:2+n:len(t)], a[1:1+n:len(a)])\n"));

  // #4516, row 1.
  [Test]
  public void UndefinedBesideNull_IsTold() {
    var text = Text(OfJavaScript("export function b(n) { let x = 1; if (n > 0) x = null; if (n > 1) x = undefined; if (x === null) return 'null'; return x === undefined ? 'u' : String(x * 2); }"));
    Assert.That(text, Does.Contain("Missing"));
  }

  // #4516, row 3.
  [Test]
  public void OneMissingValue_StaysAPointer() {
    var text = Text(OfJavaScript("export function b(n) { let x = 1; if (n > 0) x = null; return x === null ? 'null' : String(x * 2); }"));
    Assert.That(text, Does.Contain("x == nil").And.Not.Contain("Missing"));
  }

  // #4516, row 2.
  [Test]
  public void ABigIntSeveralMissingValuesReach_IsRefused() {
    var set = IrType.Optional(IrType.BigInt, IrMissing.Null | IrMissing.Undefined);
    var x = L("x", set);
    var module = Returning(IrType.Bool, [x], new IrIsNone(R(x)));
    Assert.That(GoFixtures.Translate(module).Problems, Has.Some.Contains("PLY0103"));
  }

  // #4523, rows 1 to 3: where a row may be missing.
  [TestCase("public static int F(int i) { int[][] a = [[2], [1]]; a[1] = null; return a[i].Length; }", "len(plyNotNilInt32s(a[i]))", TestName = "Go missing rows: a store")]
  [TestCase("public static int F(int i) { int[][] a = [[2], null]; return a[i].Length; }", "len(plyNotNilInt32s(a[i]))", TestName = "Go missing rows: a literal")]
  [TestCase("static readonly int[][] T = [[2], null]; public static int F(int i) => T[i].Length;", "len(plyNotNilInt32s(t[i]))", TestName = "Go missing rows: a table")]
  [TestCase("static int[] M(int n) => n > 1 ? null : [n]; public static int F(int i) { int[][] a = [M(i)]; return a[0].Length; }", "len(plyNotNilInt32s(a[0]))", TestName = "Go missing rows: the result of a call")]
  [TestCase("static void D(int[][] a) { a[0] = null; } static int G(int[][] a, int i) => a[i].Length; public static int F(int i) { int[][] a = [[1]]; D(a); return G(a, i); }", "len(plyNotNilInt32s(a[i]))", TestName = "Go missing rows: another function")]
  [TestCase("public static int F(int i) { int[][] a = [[2], null]; return a[i][0]; }", "plyNotNilInt32s(a[i])[0]", TestName = "Go missing rows: a read")]
  [TestCase("public static void F(int i) { int[][] a = [[2], null]; a[i][0] = 3; }", "plyNotNilInt32s(a[i])[0] = 3", TestName = "Go missing rows: a write")]
  [TestCase("public static int F(int i) { int[][] a = [[2], null]; return a[i][0]++; }", ":= plyNotNilInt32s(a[i])", TestName = "Go missing rows: a step")]
  [TestCase("public static int F(int i) { int[][] a = [[2], null]; var r = a[i]; return r.Length; }", "len(plyNotNilInt32s(", TestName = "Go missing rows: a row in a variable")]
  [TestCase("public static int F(int i) { int[][][] a = [[[2], null], null]; return a[i][i].Length; }", "len(plyNotNilInt32s(plyNotNilArrayOfInt32s(a[i])[i]))", TestName = "Go missing rows: rows of rows")]
  [TestCase("public static int F(int i) { string[][] a = [[\"x\"], null]; return a[i].Length; }", "len(plyNotNilStrings(a[i]))", TestName = "Go missing rows: rows of strings")]
  [TestCase("public static int F(int i) { int[][] a = [[2], null]; return System.Linq.Enumerable.Sum(a, r => r.Length); }", "len(plyNotNilInt32s(", TestName = "Go missing rows: a sequence")]
  [TestCase("public static int F(int i) { int[][] a = [[2, 3], [4]]; int l = a[i].Length; a[0] = null; return l + a[i].Length; }", "+ int32(len(plyNotNilInt32s(a[i])))", TestName = "Go missing rows: a store behind the first length")]
  [TestCase("public static int F(int n) { int[][] a = [[2], null]; System.Collections.Generic.IEnumerable<int[]> e = a; int s = 0; foreach (var r in e) s += r.Length; return s; }", "len(plyNotNilInt32s(r))", TestName = "Go missing rows: a loop over a sequence")]
  [TestCase("public static int F(int n) { int[][] a = [[2], null]; System.Collections.Generic.IEnumerable<int[]> e = System.Linq.Enumerable.Where(a, r => r.Length > n); int s = 0; foreach (var r in e) s++; foreach (var r in e) s += 2; return s; }", "len(plyNotNilInt32s(r))", TestName = "Go missing rows: a closure of a sequence")]
  public void ARowThatMayBeMissing_IsAskedForIt(string members, string expected)
    => Assert.That(OfCSharp(members), Does.Contain(expected).And.Contain("panic(\"null reference\")"));

  // #4523, row 4, and what a test or a read has shown.
  [TestCase("public static int F(int i) { int[][] a = [[2], [1]]; a[1] = a[0]; return a[i].Length + a[i][0]; }", TestName = "Go missing rows: none")]
  [TestCase("public static int F(int i) { int[][] a = [[2], null]; return a[i] != null ? a[i].Length + a[i][0] : -1; }", TestName = "Go missing rows: a tested one")]
  [TestCase("public static int F(int i) { byte[][] b = [[1], null]; int[][] a = [[2], [1]]; return b[i] == null ? 0 : a[i].Length; }", TestName = "Go missing rows: rows of another type")]
  public void ARowThatIsThere_IsReadAsItIs(string members) => Assert.That(OfCSharp(members), Does.Not.Contain("plyNotNil"));

  // #4523: one check shows the row until something may write it.
  [TestCase("public static int F(int i) { int[][] a = [[2], null]; return a[i].Length * 10 + a[i][0]; }", 1, TestName = "Go missing rows: a length, then a read")]
  [TestCase("public static int F(int i) { int[][] a = [[2], null, [3]]; int l = a[i].Length; i++; return l + a[i].Length; }", 2, TestName = "Go missing rows: the index changes")]
  [TestCase("static void D(int[][] a) { a[0] = null; } public static int F(int i) { int[][] a = [[2], [3]]; int l = a[i].Length; D(a); return l + a[i].Length; }", 2, TestName = "Go missing rows: a call between")]
  [TestCase("public static int F(int i) { int[][] a = [[2], [3]]; int l = a[i].Length; for (int k = 0; k < i; k++) { l += a[i].Length; a[k] = null; } return l; }", 2, TestName = "Go missing rows: a store in a loop")]
  public void ACheck_HoldsUntilARowMayBeWritten(string members, int checks) => Assert.That(OfCSharp(members).Split("plyNotNilInt32s(a[").Length - 1, Is.EqualTo(checks));

  // #4528, rows 1 to 3: arrays lists and maps hold.
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, null }; return l[i].Length; }", "len(plyNotNilInt32s(l[i]))", TestName = "Go missing arrays: a list written out")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l[1] = null; return l[i].Length; }", "len(plyNotNilInt32s(l[i]))", TestName = "Go missing arrays: a store")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l.Add(null); return l[i].Length; }", "len(plyNotNilInt32s(l[i]))", TestName = "Go missing arrays: an addition")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l.Insert(0, null); return l[i].Length; }", "len(plyNotNilInt32s(l[i]))", TestName = "Go missing arrays: an insertion")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l[1] = null; int s = 0; foreach (var r in l) s += r.Length; return s; }", "len(plyNotNilInt32s(r))", TestName = "Go missing arrays: a loop over a list")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l[1] = null; return l.ToArray()[i].Length; }", "len(plyNotNilInt32s(", TestName = "Go missing arrays: a copy to an array")]
  [TestCase("public static int F(int i) { var d = new Dictionary<int, int[]>(); d[0] = null; return d[i].Length; }", "len(plyNotNilInt32s(", TestName = "Go missing arrays: the value of a map")]
  [TestCase("public static int F(int i) { var d = new Dictionary<int, int[]>(); d.Add(0, null); int s = 0; foreach (var p in d) s += p.Value.Length; return s; }", "len(plyNotNilInt32s(", TestName = "Go missing arrays: a loop over a map")]
  public void AnArrayOfACollectionThatMayBeMissing_IsAskedForIt(string members, string expected)
    => Assert.That(OfCSharp(members), Does.Contain(expected).And.Contain("panic(\"null reference\")"));

  // #4528, row 1: a list that is made with its elements.
  [Test]
  public void AListMadeWithAMissingArray_IsAskedForIt() {
    var row = IrType.Array(IrType.I32);
    var (list, i) = (L("l", IrType.List(row)), L("i", IrType.I32));
    string Of(params IrExpr[] elements) => Emit(new IrModule("M", [Function("f", IrType.I32, [i], new IrDeclare(list, new IrCollection(IrCollectionOp.ListOf, list.Type, elements)),
      new IrReturn(new IrArrayLength(new IrCollection(IrCollectionOp.ListGet, row, [R(list), R(i)]))))]));
    Assert.That(Of(new IrNewArray(row, I(2)), new IrNull(row)), Does.Contain("len(plyNotNilInt32s(l[i]))"));
    Assert.That(Of(new IrNewArray(row, I(2)), new IrNewArray(row, I(0))), Does.Contain("len(l[i])"));
  }

  // #4528: Go panics for the element of a missing array; only a module that tells the two exceptions asks first (#4527).
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l[1] = null; l[i][0] ^= 4; return l[i][0]; }", "l[i][0] ^= 4", TestName = "Go missing arrays: elements")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l[1] = null; try { return l[i][0]; } catch (NullReferenceException) { return 1; } }", "plyNotNilInt32s(l[i])[0]", TestName = "Go missing arrays: elements in a module that tells")]
  public void AnElementOfAMissingArray_PanicsByItself(string members, string expected) => Assert.That(OfCSharp(members), Does.Contain(expected));

  // #4528, rows 2 and 4.
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l.Add(new int[i]); return l[i].Length + l[i][0]; }", TestName = "Go missing arrays: none")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l[1] = null; return l[i] == null ? 0 : 1; }", TestName = "Go missing arrays: only tested")]
  [TestCase("public static int F(int i) { var l = new List<int> { 1, 2 }; int[][] a = [[1], null]; var c = l.ToArray(); return c.Length + (a[i] == null ? 1 : 0); }", TestName = "Go missing arrays: the array a list of numbers becomes")]
  public void AnArrayOfACollectionThatIsThere_IsReadAsItIs(string members) => Assert.That(OfCSharp(members), Does.Not.Contain("plyNotNil"));

  // #4528, row 1: the null reaches the list through another name of it.
  [TestCase("static List<int[]> _l = new(); static void P(int[] v) => _l.Add(v); public static int F(int i) { P(new[] { 1 }); P(null); return _l[i].Length; }", 1, TestName = "Go missing arrays: a global")]
  [TestCase("static void P(List<int[]> a) => a.Add(null); public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; P(l); return l[i].Length; }", 1, TestName = "Go missing arrays: a parameter")]
  [TestCase("static List<int[]> M() => new() { null }; public static int F(int i) { var l = M(); return l[i].Length; }", 1, TestName = "Go missing arrays: the result of a function")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; var m = l; m[0] = null; return l[i].Length; }", 1, TestName = "Go missing arrays: a copy of the variable")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; Action a = () => l.Add(null); a(); return l[i].Length; }", 1, TestName = "Go missing arrays: a closure")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; Action<List<int[]>> a = m => m.Add(null); a(l); return l[i].Length; }", 1, TestName = "Go missing arrays: the parameter of a closure")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; var o = new List<List<int[]>> { l }; o[0].Add(null); return l[i].Length; }", 1, TestName = "Go missing arrays: a list of lists")]
  [TestCase("class C { public List<int[]> L = new(); } public static int F(int i) { var c = new C(); c.L.Add(null); var l = c.L; return l[i].Length; }", 1, TestName = "Go missing arrays: a field")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l.Add(null); int s = l[i].Length; l.Add(new[] { 1 }); return s + l[i].Length; }", 1, TestName = "Go missing arrays: an addition behind the first length")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; int s = l[i].Length; l[i] = null; return s + l[i].Length; }", 2, TestName = "Go missing arrays: a store behind the first length")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l.Add(null); int s = l[i].Length; for (int k = 0; k < 2; k++) { s += l[i].Length; l.RemoveAt(0); } return s; }", 2, TestName = "Go missing arrays: a removal in a loop")]
  [TestCase("public static int F(int i) { var d = new Dictionary<string, int[]> { [\"a\"] = null }; return d[\"a\"].Length + d[\"a\"].Length; }", 1, TestName = "Go missing arrays: one check for a key")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; IEnumerable<int[]> e = l; l.Add(null); int s = 0; foreach (var r in e) s += r.Length; return s; }", 1, TestName = "Go missing arrays: a loop over a sequence of a list")]
  [TestCase("static List<int[]> _l = new(); public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; _l = l; _l.Add(null); return l[i].Length; }", 1, TestName = "Go missing arrays: a global given another list")]
  [TestCase("public static int F(int i) { int[][] a = [[1], null]; var l = new List<int[]>(a); return l[i].Length; }", 1, TestName = "Go missing arrays: a list made of an array")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; Func<List<int[]>> g = () => l; g().Add(null); return l[i].Length; }", 1, TestName = "Go missing arrays: the result of a closure")]
  public void EveryNameOfACollection_IsAskedAlike(string members, int checks)
    => Assert.That(OfCSharp(members).Split("len(plyNotNilInt32s(").Length - 1, Is.EqualTo(checks));

  // #4528, row 4: a missing array in one list says nothing of another.
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; var m = new List<int[]> { null }; return l[i].Length + m.Count; }", TestName = "Go missing arrays: another list")]
  [TestCase("static int P(List<int[]> a, int i) => a[i].Length; public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; var m = new List<int[]> { null }; return P(l, i) + m.Count; }", TestName = "Go missing arrays: another list, a parameter")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; int[][] a = [[1], null]; return l[i].Length + a.Length; }", TestName = "Go missing arrays: a row of an array")]
  [TestCase("public static int F(int i) { var l = new List<int[]> { new[] { 2 }, new[] { 3 } }; l.Add(null); return l[i] != null ? l[i].Length : 7; }", TestName = "Go missing arrays: a tested one")]
  public void AnotherCollection_IsReadAsItIs(string members) => Assert.That(OfCSharp(members), Does.Not.Contain("plyNotNil"));

  // #4528: the places new Array(n) and a store behind the end of a list leave wait for their arrays, as the rows of a new array do.
  [TestCase("export function f(n) { const a = new Array(3); for (let i = 0; i < 3; i++) a[i] = new Uint8Array(i + 1); return a[n].length; }", TestName = "Go missing arrays: new Array(n)")]
  [TestCase("export function f(n) { const a = []; for (let i = 2; i >= 0; i--) a[i] = new Uint8Array(i + 1); return a[n].length; }", TestName = "Go missing arrays: a store behind the end")]
  public void APlaceThatAwaitsItsArray_IsNoMissingOne(string source) => Assert.That(Text(OfJavaScript(source)), Does.Contain("nil").And.Not.Contain("plyNotNil"));

  // #4528: any other loop that adds null adds a missing array.
  [TestCase("for (int k = 0; k < i; k++) l.Add(null);", TestName = "Go missing arrays: a loop with a counter")]
  [TestCase("int k = 0; while (k < i) { l.Add(null); k++; }", TestName = "Go missing arrays: a loop with a counter in it")]
  [TestCase("while (i > l.Count) l.Add(null);", TestName = "Go missing arrays: a loop up to a length")]
  [TestCase("var m = new List<int>(); while (m.Count < i) { l.Add(null); break; }", TestName = "Go missing arrays: a loop up to the length of another list")]
  public void ALoopThatAddsNull_AddsMissingArrays(string loop)
    => Assert.That(OfCSharp("public static int F(int i) { var l = new List<int[]> { new[] { 2 } }; " + loop + " return l[0].Length; }"), Does.Contain("len(plyNotNilInt32s(l[0]))"));

  // #4523: a field of a struct in a row, whose value is computed behind the check only where it calls nothing.
  [Test]
  public void AFieldOfAStructInARow_IsWrittenThroughTheCheck() {
    var field = new IrField("X", IrType.I32, false);
    var type = new IrStructType("P", [field]);
    var (rows, i) = (L("a", IrType.Array(IrType.Array(IrType.Struct(type)))), L("i", IrType.I32));
    var f = Function("f", IrType.Void, [rows, i], new IrStore(R(rows), I(0), new IrNull(rows.Type.Element!)), new IrFieldStore(new IrArrayLoad(new IrArrayLoad(R(rows), R(i)), I(1)), field, I(3)));
    Assert.That(Emit(new IrModule("M", [f]) { Types = [type] }), Does.Contain("\tplyNotNilPs(a[i])[1].X = 3\n"));
  }

  // #4523: the view of an array that may be null.
  [Test]
  public void AViewOfANullArray_IsMadeBehindTheCalls() {
    var (b, k) = (L("b", IrType.Array(IrType.U8)), L("k", IrType.I32));
    var h = Function("h", IrType.I32, [k], new IrReturn(R(k)));
    var view = new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), [R(b), new IrCall("h", IrType.I32, [R(k)])]);
    var f = Function("f", IrType.I32, [k], new IrDeclare(b, new IrConditional(new IrBinary(IrBinaryOp.Less, R(k), I(2)), new IrNull(b.Type), new IrNewArray(b.Type, I(8)))),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [view])));
    Assert.That(Emit(new IrModule("M", [h, f])), Does.Match(@"(t\d*) := H\(k\)\n[^\n]*plyNotNilUint8s\(b\), int\(\1\)"));
  }

  private const string When = "public static int F(int n) => n switch { > 5 when n++ > 7 => 1, 6 => 2, 7 => 3, _ => n };";

  // #4517, row 1.
  [TestCase(When, "\t} else {\n")]
  [TestCase("public static int F(int n) { bool t = n > 5; if (t) { t = n > 7; n++; } if (t) return 1; return n; }", "\t\tt = false\n")]
  [TestCase("public static int F(int n) { bool t = n > 5; if (!t) { t = n < 2; n++; } if (t) return 1; return n; }", "\t\tt = true\n")]
  [TestCase("public static int F(int n) { bool t = n != 5; if (t) { t = n != 7; n += 3; } if (!t) return 1; return n; }", "\t\tt = false\n")]
  public void TwoTestsOfOneValue_MeetInABlockOfTheirOwn(string members, string expected) => Assert.That(OfCSharp(members), Does.Contain(expected).And.Contain("golang"));

  // #4517, rows 2 and 4.
  [TestCase("public static int F(int n, int d) { bool t = n > 5; if (t) { t = d > 7; d--; } if (t) return 1; return d; }", TestName = "Go joined tests: another operand")]
  [TestCase("public static int F(int n) { bool t = n > 5; if (t) { t = n > 7; } if (t) return 1; return n; }", TestName = "Go joined tests: no other variable")]
  [TestCase("public static int F(int n) { bool t = n > 5; if (t) { t = n > 7; n++; } n *= 3; if (t) return 1; return n; }", TestName = "Go joined tests: a statement between")]
  public void OtherTests_StayAsTheyAre(string members) => Assert.That(OfCSharp(members), Does.Not.Contain("golang"));

  /// <summary>The text of a function <c>f</c> behind a pass; the body stands on lines of its own.</summary>
  private static string Behind(System.Func<GoFile, GoFile> pass, string signature, string body) {
    var text = GoPrinter.Print(pass(GoSyntaxReader.ReadFile($"package p\n\nfunc f{signature} {{\n{body}\n}}\n")));
    return text[(text.IndexOf("{\n", System.StringComparison.Ordinal) + 2)..text.LastIndexOf("\n}", System.StringComparison.Ordinal)].Replace("\t", "", System.StringComparison.Ordinal);
  }

  // #4513, rows 1 to 3, statement by statement.
  [TestCase("var x int = 1\ng()", "g()", TestName = "Go unread variables: a value nobody misses")]
  [TestCase("var x int\ng()", "g()", TestName = "Go unread variables: no value")]
  [TestCase("var x int = g()", "_ = g()", TestName = "Go unread variables: the value of a call")]
  [TestCase("var x int\nx = g()", "_ = g()", TestName = "Go unread variables: assigned by a call")]
  [TestCase("x := 1\nx = 2\ng()", "g()", TestName = "Go unread variables: assigned constants")]
  [TestCase("x, y := h()\ng(y)", "_, y := h()\ng(y)", TestName = "Go unread variables: one of two results")]
  [TestCase("x, y := h()", "_, _ = h()", TestName = "Go unread variables: neither of two results")]
  [TestCase("x := 1\ny := x\ng()", "g()", TestName = "Go unread variables: read by an unread one only")]
  [TestCase("switch n {\ncase 1:\nx := 1\ng()\n}", "switch n {\ncase 1:\ng()\n}", TestName = "Go unread variables: in a clause")]
  [TestCase("x := 1\ng(x)", "x := 1\ng(x)", TestName = "Go unread variables: a read one")]
  [TestCase("a[0] = 1\ny := 2\na[1] = y", "a[0] = 1\ny := 2\na[1] = y", TestName = "Go unread variables: elements")]
  [TestCase("x := 1\n{\nx := 2\ng(x)\n}", "x := 1\n{\nx := 2\ng(x)\n}", TestName = "Go unread variables: a name of two variables")]
  [TestCase("x := 1\nx += 2\ng()", "x := 1\nx += 2\ng()", TestName = "Go unread variables: an operator assignment")]
  public void AVariableNothingReads_IsNotWritten(string body, string expected) => Assert.That(Behind(GoUnreadVariables.Run, "(n int, a []int)", body), Is.EqualTo(expected));

  private const string Both = "t := n > 5\nif t {\nt = n > 7\nd--\n}\n";

  // #4517, statement by statement.
  [TestCase(Both + "if t {\ng()\n}", true, TestName = "Go joined tests: two comparisons")]
  [TestCase(Both + "for t {\ng()\n}", true, TestName = "Go joined tests: a loop behind")]
  [TestCase(Both + "for {\ng()\n}", false, TestName = "Go joined tests: an endless loop behind")]
  [TestCase(Both + "for i := 0; t; i++ {\ng()\n}", false, TestName = "Go joined tests: a loop that starts with something")]
  [TestCase(Both + "if i := g(); t {\ng(i)\n}", false, TestName = "Go joined tests: a test that starts with something")]
  [TestCase(Both + "if d > 0 {\ng()\n}", false, TestName = "Go joined tests: a test of something else")]
  [TestCase("var t bool = x != x\nif t {\nt = x > 7.5\nd = 1\n}\nif t {\ng()\n}", true, TestName = "Go joined tests: declared with a type")]
  [TestCase("t := math.IsNaN(x)\nif t {\nt = x > -7.5\nd = 1\n}\nif t {\ng()\n}", true, TestName = "Go joined tests: not a number")]
  [TestCase("m := n\nt := m > 5\nif t {\nt = n > 7\nd = 1\n}\nif t {\ng()\n}", true, TestName = "Go joined tests: a copy")]
  [TestCase("t := n > 5\nif t {\nd--\n}\nif t {\ng()\n}", false, TestName = "Go joined tests: the flag stays")]
  [TestCase("t := n > 5\nif t {\nt = g()\nd--\n}\nif t {\ng()\n}", false, TestName = "Go joined tests: no comparison")]
  [TestCase("t := 5 < d\nif t {\nt = 5 < n\nd--\n}\nif t {\ng()\n}", false, TestName = "Go joined tests: one constant, two values")]
  [TestCase("t := n > 5\nif t {\nt = n > 7\ne := 1\ne = 2\ng(e)\n}\nif t {\ng()\n}", false, TestName = "Go joined tests: a variable of the branch")]
  [TestCase("t := n > 5\nif t {\nt = n > 7\nd--\n} else {\nd++\n}\nif t {\ng()\n}", false, TestName = "Go joined tests: an else")]
  public void TwoTestsAroundAFlag_GetAnElseWhereTheyAreJoined(string body, bool isJoined)
    => Assert.That(Behind(GoJoinedTests.Run, "(n, d int, x float64)", body), isJoined ? Does.Contain("golang").And.Contain("t = false") : Is.EqualTo(body));

}
