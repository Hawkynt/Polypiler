using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Clauses and type tests for a class of the library in Go (#3212): thrown exceptions of the library as values of
/// an error type, traps told by their text, and what one text leaves open. <c>be-go-exceptions.feature</c>
/// compares what the packages compute with .NET.
/// </summary>
[TestFixture]
public sealed class LibraryExceptionTests {

  private const string Limit = "public sealed class Limit : ArgumentException { public Limit(string m) : base(m) { } } ";

  private static IrModule Import(string members, string classes = "")
    => PrototypeFixture.Import("S.cs", $"using System; using System.Collections.Generic; {classes} public static class S {{ static int G(int k) {{ if (k > 5) throw new FormatException(\"no\"); return 10 / k; }} {members} }}");

  private static string Text(string members, string classes = "") => Emit(Import(members, classes));

  /// <summary>The body of the function <c>F</c>.</summary>
  private static string Written(string members, string classes = "") => Text(members, classes).Split("func F(")[1].Split("\n}\n")[0].Split("{\n", 2)[1];

  [Test]
  public void AThrownException_IsAValueOfItsErrorType() {
    var text = Text("public static int F(int k) { try { return G(k); } catch (FormatException) { return 1; } }");
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("\t\tpanic(plyFormatException(\"no\"))\n"));
      Assert.That(text, Does.Contain("type plyFormatException string\n\nfunc (e plyFormatException) Error() string {\n\treturn string(e)\n}"));
      Assert.That(text, Does.Contain("func plyIsFormatException(err error) bool {\n\tswitch err.(type) {\n\tcase plyFormatException:\n\t\treturn true\n\t}\n\treturn false\n}"));
      Assert.That(text, Does.Contain("e = plyTrap(fmt.Sprint(v))").And.Contain("type plyTrap string").And.Not.Contain("plyIsTrap").And.Not.Contain("func plyTry("));
    });
  }

  /// <summary>Only a module that asks for a class pays for one.</summary>
  [TestCase("public static int F(int k) { try { return G(k); } catch (Exception) { return 1; } }", TestName = "Go library exception: a clause for every exception")]
  [TestCase("public static bool F(FormatException e) => e is Exception;", TestName = "Go library exception: a test for a base class")]
  [TestCase("public static Exception F(int k) => new ArgumentException(\"a\");", TestName = "Go library exception: no clause")]
  public void AModuleThatAsksForNoClass_ThrowsTexts(string members)
    => Assert.That(Text(members), Does.Contain("\t\tpanic(\"no\")\n").And.Not.Contain("plyFormatException").And.Not.Contain("plyTrap").And.Not.Contain("plyArgumentException"));

  [Test]
  public void AnExceptionThatIsAValue_IsAnError()
    => Assert.That(Text("public static Exception F(int k) { Exception e = new ArgumentException(\"a\"); if (e is FormatException) e = null; return e; }"), Does.Contain("e := error(plyArgumentException(\"a\"))\n"));

  // The forms of a clause.
  [TestCase("try { return G(k); } catch (FormatException e) { return e.Message.Length; }", "}); e != nil {\n\t\tif plyIsFormatException(e) {\n\t\t\treturn ", TestName = "Go library exception: a clause with a variable")]
  [TestCase("try { k = G(k); } catch (FormatException) { } return k;", "\t\tif !plyIsFormatException(err) {\n\t\t\tpanic(err)\n\t\t}\n\t}\n\treturn k", TestName = "Go library exception: a clause without a statement")]
  [TestCase("try { k = G(k); } catch (FormatException) { k = 2; } return k;", "\t\tif plyIsFormatException(err) {\n\t\t\tk = 2\n\t\t} else {\n\t\t\tpanic(err)\n\t\t}\n", TestName = "Go library exception: a clause that ends")]
  [TestCase("try { k = G(k); } catch (FormatException e) when (e.Message == \"a\") { return 2; } return k;", "\t\tif plyIsFormatException(e) && e.Error() == \"a\" {\n\t\t\treturn 2\n\t\t}\n\t\tpanic(e)\n", TestName = "Go library exception: a filter")]
  [TestCase("try { k = G(k); } catch (FormatException) when (k > 1) { } return k;", "\t\tif !plyIsFormatException(err) || k <= 1 {\n\t\t\tpanic(err)\n\t\t}\n", TestName = "Go library exception: a filter without a statement")]
  [TestCase("try { k = G(k); } catch (FormatException) { throw; } return k;", "\t\tif plyIsFormatException(err) {\n\t\t\tpanic(err)\n\t\t}\n", TestName = "Go library exception: thrown again")]
  [TestCase("try { k = G(k); } catch (Limit) { k = 1; } catch (FormatException) { k = 2; } catch (Exception) { k = 3; } return k;", "\t\tif _, ok := err.(*Limit); ok {\n\t\t\tk = 1\n\t\t} else if plyIsFormatException(err) {\n\t\t\tk = 2\n\t\t} else {\n\t\t\tk = 3\n\t\t}\n", TestName = "Go library exception: clauses in order")]
  public void AClause_AsksForTheClass(string body, string form) => Assert.That(Written($"public static int F(int k) {{ {body} }}", Limit), Does.Contain(form));

  [TestCase("DivideByZeroException", "\"integer divide by zero\", \"division by zero\"")]
  [TestCase("OverflowException", "\"integer overflow\", \"makeslice\"")]
  [TestCase("ArithmeticException", "\"integer divide by zero\", \"division by zero\", \"integer overflow\", \"makeslice\", \"invalid operation\"")]
  [TestCase("NullReferenceException", "\"null reference\", \"invalid memory address or nil pointer dereference\", \"assignment to entry in nil map\"")]
  [TestCase("InvalidCastException", "\"invalid cast\", \"interface conversion\"")]
  [TestCase("InvalidOperationException", "\"missing value\"")]
  [TestCase("KeyNotFoundException", "\"key not found\"")]
  [TestCase("ArgumentException", "\"duplicate key\", \"argument out of range\"")]
  [TestCase("ArgumentOutOfRangeException", "\"argument out of range\"")]
  public void ATrap_IsToldByItsText(string type, string texts) {
    var text = Text($"public static int F(int k) {{ try {{ return G(k); }} catch ({type}) {{ return 1; }} }}");
    Assert.That(text, Does.Contain($"func plyIs{type}(err error) bool {{\n\treturn plyIsTrap(err, []string{{{texts}}})\n}}").And.Contain("\tcase plyTrap, runtime.Error:\n"));
  }

  [Test]
  public void ABaseClass_TakesTheClassesDerivedFromIt() {
    var text = Text("static void T(int k) { if (k == 1) throw new ArgumentOutOfRangeException(); if (k == 2) throw new ArgumentException(\"a\"); throw new Limit(\"b\"); } public static int F(int k) { try { T(k); } catch (ArgumentException) { return 1; } return 0; }", Limit);
    Assert.That(text, Does.Contain("\tcase plyArgumentException, plyArgumentOutOfRangeException, *Limit:\n\t\treturn true\n"));
  }

  [Test]
  public void TestsAndCasts_OfAnError() => Assert.Multiple(() => {
    var text = Text("public static bool Is(Exception e) => e is FormatException; public static bool As(Exception e) => (e as FormatException) == null; public static Exception Cast(Exception e) => (FormatException)e;");
    Assert.That(text, Does.Contain("\treturn plyIsFormatException(e)\n"));
    Assert.That(text, Does.Contain("\treturn plyAsFormatException(e) == nil\n").And.Contain("func plyAsFormatException(o error) error {\n\tif plyIsFormatException(o) {\n\t\treturn o\n\t}\n\treturn nil\n}"));
    Assert.That(text, Does.Contain("\treturn plyToFormatException(e)\n").And.Contain("func plyToFormatException(o error) error {\n\tif o == nil || plyIsFormatException(o) {\n\t\treturn o\n\t}\n\tpanic(\"invalid cast\")\n}"));
  });

  // One text of Go for three classes: what the body may run tells which it can be.
  [TestCase("public static int F(int[] a, int k) { try { return a[k]; } catch (IndexOutOfRangeException) { return 1; } }", true, TestName = "Go library exception: an index of an array")]
  [TestCase("public static int F(int[] a, int k) { try { a[k] = 1; } catch (IndexOutOfRangeException) { return 1; } return 0; }", true, TestName = "Go library exception: a write to an array")]
  [TestCase("public static int F(string a, int k) { try { return a[k]; } catch (IndexOutOfRangeException) { return 1; } }", true, TestName = "Go library exception: an index of a string")]
  [TestCase("public static int F(List<int> a, int k) { try { return a[k]; } catch (ArgumentOutOfRangeException) { return 1; } }", true, TestName = "Go library exception: an index of a list")]
  [TestCase("public static int F(List<int> a, int k) { try { return a[k]; } catch (IndexOutOfRangeException) { return 1; } }", false, TestName = "Go library exception: a list raises no index out of range")]
  [TestCase("static int H(List<int> a, int k) => a[k]; public static int F(List<int> a, int k) { try { return H(a, k); } catch (ArgumentException) { return 1; } }", true, TestName = "Go library exception: an index in a function it calls")]
  [TestCase("public static int F(List<int> a, int[] b, int k) { try { return a[k] + b[k]; } catch (FormatException) { return 1; } }", false, TestName = "Go library exception: a class of neither")]
  [TestCase("public static int F(List<int> a, int[] b, int k) { k = b[k]; try { return a[k]; } catch (ArgumentException) { return 1; } }", true, TestName = "Go library exception: an index in front of the try")]
  public void AnIndexOutOfRange_IsOfWhatTheBodyIndexes(string members, bool taken)
    => Assert.That(Text(members).Contains("\"index out of range\", \"slice bounds out of range\"", StringComparison.Ordinal), Is.EqualTo(taken));

  /// <summary>A word of a list (#3360) is outside it with the class an element is.</summary>
  [TestCase("List<byte>", "ArgumentOutOfRangeException", true)]
  [TestCase("List<byte>", "IndexOutOfRangeException", false)]
  [TestCase("byte[]", "IndexOutOfRangeException", true)]
  [TestCase("byte[]", "ArgumentOutOfRangeException", false)]
  public void AWordOutOfRange_IsOfWhatItIsReadFrom(string type, string caught, bool taken) {
    var module = Import($"static uint W(uint a, uint b, uint c, uint d) => a | b << 8 | c << 16 | d << 24; public static uint F({type} l, int k) {{ try {{ return W(l[k], l[k + 1], l[k + 2], l[k + 3]); }} catch ({caught}) {{ return 1; }} }}");
    var text = string.Join("\n", GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, TargetPassOptions.Default).Files.Select(file => file.Content));
    Assert.That(text, Does.Contain("binary.LittleEndian.Uint32("));
    Assert.That(text.Contains("\"index out of range\", \"slice bounds out of range\"", StringComparison.Ordinal), Is.EqualTo(taken));
  }

  private const string Made = "static int[] M(int k) => k > 1 ? null : new int[1]; ";

  /// <summary>Where a module tells a null reference from an index outside an array, an array that may be null is asked for it before it is indexed (#4527).</summary>
  [TestCase("public static int F(int k) { var b = M(k); try { return b[k]; } catch (IndexOutOfRangeException) { return 1; } }", "plyNotNilInt32s(b)[k]", TestName = "Go library exception: a read of an array that may be null")]
  [TestCase("public static int F(int k) { var b = M(k); try { b[k] = 3; } catch (NullReferenceException) { return 1; } return 0; }", "plyNotNilInt32s(b)[k] = 3", TestName = "Go library exception: a store into an array that may be null")]
  [TestCase("public static int F(int k) { var b = M(k); try { b[k] ^= 3; } catch (NullReferenceException) { return 1; } return 0; }", "plyNotNilInt32s(b)[k] ^= 3", TestName = "Go library exception: an operator on an element of an array that may be null")]
  [TestCase("public static int F(int k) { var b = M(k); try { return b[k]++; } catch (NullReferenceException) { return 1; } }", ":= plyNotNilInt32s(b)", TestName = "Go library exception: a step of an element of an array that may be null")]
  [TestCase("public static int F(int k) { var b = M(k); try { return b[k]; } catch (Exception e) { return e is NullReferenceException ? 1 : 2; } }", "plyNotNilInt32s(b)[k]", TestName = "Go library exception: a type test for a null reference")]
  [TestCase("static int _s; static int H(int x) { _s = _s * 10 + x; return 0; } public static int F(int k) { var b = M(k); try { b[H(1) + k] = H(2); } catch (NullReferenceException) { return _s; } return 0; }", "\t\tt := h(1) + k\n\t\tt2 := h(2)\n\t\tplyNotNilInt32s(b)[t] = t2\n", TestName = "Go library exception: calls run in front of the check")]
  public void AnArrayThatMayBeNull_IsAskedForItWhereTheModuleTells(string members, string form)
    => Assert.That(Text(Made + members), Does.Contain(form).And.Contain("panic(\"null reference\")"));

  [TestCase("public static int F(int k) { var b = M(k); try { return b[k]; } catch (FormatException) { return 1; } }", TestName = "Go library exception: a class neither is of")]
  [TestCase("public static int F(int k) { var b = M(k); try { return b[k]; } catch (Exception) { return 1; } }", TestName = "Go library exception: a class both are of")]
  [TestCase("public static int F(int k) { var b = M(k); if (b == null) return 2; try { return b[k]; } catch (NullReferenceException) { return 1; } }", TestName = "Go library exception: an array tested for null")]
  [TestCase("public static int F(int[] b, int k) { try { return b[k]; } catch (NullReferenceException) { return 1; } }", TestName = "Go library exception: an array that is never null")]
  public void AnyOtherArray_IsIndexedAsItIs(string members) => Assert.That(Text(Made + members), Does.Not.Contain("plyNotNil"));

  /// <summary>A word of an array that may be null is loaded through the check, which stands behind the calls of its index (#4527).</summary>
  [Test]
  public void AWordOfANullArray_IsToldFromAnIndexOutsideIt() {
    var (b, k) = (L("b", IrType.Array(IrType.U8)), L("k", IrType.I32));
    var h = Function("h", IrType.I32, [k], new IrReturn(R(k)));
    var load = new IrIntrinsic(IrIntrinsicOp.LoadLittle, IrType.U32, [R(b), new IrCall("h", IrType.I32, [R(k)])]);
    var attempt = new IrTry(Block(new IrReturn(load)), [new IrCatch(IrExceptionClass.NullReferenceException, null, null, Block(new IrReturn(C(IrType.U32, 1))))], null);
    var f = Function("f", IrType.U32, [k], new IrDeclare(b, new IrConditional(new IrBinary(IrBinaryOp.Less, R(k), I(2)), new IrNull(b.Type), new IrNewArray(b.Type, I(8)))), attempt);
    Assert.That(Emit(new IrModule("M", [h, f])), Does.Match(@"(t\d*) := H\(k\)\n\t+result = binary\.LittleEndian\.Uint32\(plyNotNilUint8s\(b\)\[\1:\]\)"));
  }

  [Test]
  public void TwoTriesThatIndexDifferently_HaveATestEach() {
    var text = Text("public static int F(List<int> a, int k) { try { return a[k]; } catch (ArgumentException) { return 1; } } public static int H(int[] a, int k) { try { return a[k]; } catch (ArgumentException) { return 1; } } public static int I(int[] a, int k) { try { return a[k + 1]; } catch (ArgumentException) { return 1; } }");
    Assert.That(text, Does.Contain("func plyIsArgumentException(").And.Contain("func plyIsArgumentException2(").And.Not.Contain("func plyIsArgumentException3("));
  }

  // #4753: where a clause asks for the class of only one of an index outside a list and one outside an array, and the
  // body may do both, the element of the list is taken through a helper that panics with a text of its own.
  private const string Both = "public static int F(List<int> a, int[] b, int k) { try { ";

  private const string Caught = " } catch (ArgumentOutOfRangeException) { return 1; } return k; }";

  [TestCase(Both + "return a[k] + b[k];" + Caught, "= *plyAt(a, int(k)) + b[k]\n", TestName = "Go list index: a read")]
  [TestCase(Both + "a[k] = b[k];" + Caught, "\t\tt := b[k]\n\t\t*plyAt(a, int(k)) = t\n", TestName = "Go list index: a write")]
  [TestCase(Both + "a[k] += b[1];" + Caught, "\t\t*plyAt(a, int(k)) += b[1]\n", TestName = "Go list index: an operator on an element")]
  [TestCase(Both + "a[k]++; k = b[k];" + Caught, "\t\t*plyAt(a, int(k))++\n", TestName = "Go list index: a step")]
  [TestCase(Both + "a[k] = b[k] / k;" + Caught, "\t\tt := plyDivInt32(b[k], k)\n\t\t*plyAt(a, int(k)) = t\n", TestName = "Go list index: a value that may panic runs first")]
  [TestCase(Both + "a[k] = G(k) + b[0];" + Caught, "\t\tt := g(k) + b[0]\n\t\t*plyAt(a, int(k)) = t\n", TestName = "Go list index: a call runs first")]
  [TestCase(Both + "a.RemoveAt(k); k = b[k];" + Caught, "\t\tplyAt(a, int(k))\n\t\t*a = append((*a)[:k], (*a)[k+1:]...)\n", TestName = "Go list index: a removal")]
  [TestCase(Both + "a.RemoveAt(0); k = b[k];" + Caught, "\t\tplyAt(a, 0)\n\t\t*a = (*a)[1:]\n", TestName = "Go list index: a removal of the first")]
  [TestCase("public static int F(List<int> a, int[] b, int k) { k = b[k]; Func<int, int> f = x => a[x]; try { return f(k); } catch (ArgumentException) { return 1; } }", "*plyAt(a, int(x))", TestName = "Go list index: a function value may be any")]
  [TestCase("public static int F(List<int> a, int[] b, Exception e, int k) { k = a[k]; try { if (k > 1) throw e; return b[k]; } catch (IndexOutOfRangeException) { return 1; } }", "= *plyAt(a, int(k))\n", TestName = "Go list index: an exception held as a value")]
  [TestCase("public static int F(List<int> a, int[] b, Exception e, int k) { k = a[k]; try { return k > 1 ? throw e : b[k]; } catch (IndexOutOfRangeException) { return 1; } }", "= *plyAt(a, int(k))\n", TestName = "Go list index: an exception held as a value, in an expression")]
  [TestCase("public static bool F(List<int> a, int[] b, int k) { try { return a[k] + b[k] > 0; } catch (Exception e) { return e is ArgumentException; } }", "*plyAt(a, int(k))+b[k] > 0", TestName = "Go list index: a type test over a list and an array")]
  public void AnIndexOfAList_IsToldFromOneOfAnArray(string members, string form)
    => Assert.That(Text(members), Does.Contain(form).And.Contain("func plyAt[T any](list *[]T, index int) *T {").And.Contain("panic(\"argument out of range\")"));

  [TestCase("public static int F(List<int> a, int[] b, int k) { k = b[k]; try { return a[k]; } catch (ArgumentException) { return 1; } }", TestName = "Go list index: no array in the body")]
  [TestCase("public static int F(List<int> a, int[] b, int k) { try { return a[k] + b[k]; } catch (FormatException) { return 1; } }", TestName = "Go list index: a class neither is of")]
  [TestCase("public static int F(List<int> a, int[] b, int k) { try { return a[k] + b[k]; } catch (Exception) { return 1; } }", TestName = "Go list index: a class both are of")]
  [TestCase("public static int F(List<int> a, int[] b, int k) { try { if (k < 0 || k >= a.Count) throw new FormatException(); return a[k] + b[k]; } catch (ArgumentException) { return 1; } }", TestName = "Go list index: one tested in front")]
  public void WhereNothingIsToTell_TheListIsIndexedAsItIs(string members)
    => Assert.That(Text(members), Does.Contain("(*a)[k]").And.Not.Contain("plyAt"));

  /// <summary>In a module that tells them, an index a test in front keeps inside is not tested again.</summary>
  [Test]
  public void AnIndexTestedInFront_IsNotTestedAgain()
    => Assert.That(Text(Both + "if (k < 0 || k >= a.Count) throw new FormatException(); return a[k] + b[k] + a[k + 1];" + Caught), Does.Contain("(*a)[k] + b[k]").And.Contain("*plyAt(a, int(k+1))"));

  /// <summary>An insertion may be at the length, so it has a test of its own, behind the value; below Go 1.21 it is two appends.</summary>
  [TestCase("go1.27", "*a = slices.Insert(*a, int(k), t)")]
  [TestCase("go1.18", "append([]int32{t}, (*a)[k:]...)")]
  public void AnInsertion_IsTestedAgainstTheLength(string profile, string form)
    => Assert.That(Emit(Import(Both + "a.Insert(k, b[k]);" + Caught), profile), Does.Contain("\t\tt := b[k]\n\t\tif k < 0 || int(k) > len(*a) {\n\t\t\tpanic(\"argument out of range\")\n\t\t}\n").And.Contain(form).And.Not.Contain("plyAt"));

  /// <summary>The operations on an array that may be null ask it for null, so none of them is an index out of range.</summary>
  [TestCase("Array.Fill(b, k);", TestName = "Go library exception: a fill of an array that may be null")]
  [TestCase("Array.Copy(b, 0, new int[3], 0, k);", TestName = "Go library exception: a copy of an array that may be null")]
  public void AnOperationOnAnArrayThatMayBeNull_AsksItForNull(string operation)
    => Assert.That(Text(Made + $"public static int F(int k) {{ var b = M(k); try {{ {operation} }} catch (NullReferenceException) {{ return 1; }} return 0; }}"), Does.Contain("plyNotNilInt32s(b)"));

  /// <summary>A word of a list (#3360) is taken through a helper of the same text.</summary>
  [Test]
  public void AWordOfAListBesideAnArray_IsToldToo() {
    var module = Import("static uint W(uint a, uint b, uint c, uint d) => a | b << 8 | c << 16 | d << 24; public static uint F(List<byte> l, uint[] a, int k) { try { return W(l[k], l[k + 1], l[k + 2], l[k + 3]) + a[k]; } catch (ArgumentOutOfRangeException) { return 1; } }");
    var text = string.Join("\n", GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, TargetPassOptions.Default).Files.Select(file => file.Content));
    Assert.That(text, Does.Contain("binary.LittleEndian.Uint32(plyPart(l, int(k), 4)) + a[k]").And.Contain("func plyPart[T any](list *[]T, index, count int) []T {").And.Not.Contain("plyAt"));
  }

  [TestCase("public static int F(int k) { try { k = G(k); } catch (FormatException e) when (10 / k > 1) { return 2; } return k; }", "PLY2160", "exception filter", TestName = "Go library exception: a filter that has to run first")]
  public void WhatGoCannotTell_IsRefused(string members, string code, string what) => Assert.That(Problems(Import(members)), Has.Some.Contains(code).And.Some.Contains(what));

  [Test]
  public void AnIoError_OfAModuleWithoutFiles_IsItsText() {
    var (type, e) = (IrExceptionClass.IoError, L("e", IrExceptionClass.Reference));
    var thrown = new IrThrow(new IrNew(IrType.Object(type), IrExceptionClass.Constructor(type, 0), []));
    var text = Emit(new IrModule("M", [
      Function("f", IrType.Void, [], new IrTry(Block(thrown), [new IrCatch(type, null, null, Block())], null)),
      Function("g", IrType.Bool, [e], new IrReturn(new IrTypeTest(R(e), IrType.Object(type))))]));
    Assert.That(text, Does.Contain("panic(plyIoError(\"I/O error occurred.\"))").And.Contain("type plyIoError string").And.Contain("case plyIoError:").And.Contain("return plyIsIoError(e)").And.Not.Contain("plyFileError"));
  }

  /// <summary>The methods that make an error of a type are called through the interface, which no declaration names.</summary>
  [Test]
  public void TheMethodOfAnErrorType_StaysWhereNothingCallsIt() {
    var files = Legalized(Import("public static int F(int k) { try { return G(k); } catch (FormatException) { return 1; } }"));
    Assert.That(files[^1].Content, Does.Contain("func (e plyFormatException) Error() string {").And.Contain("func (e plyTrap) Error() string {"));
    Assert.That(files[^1].Helpers, Has.Some.Matches<EmittedHelper>(helper => helper.Symbol == GoHelpersName));
  }

  private const string GoHelpersName = "plyFormatException";

  [Test]
  public void TheCases_HaveNoProblem() => Assert.Multiple(() => {
    Assert.That(Problems(PrototypeFixture.Import("S.cs", GoLibraryExceptionCases.Source)), Is.Empty);
    Assert.That(Problems(PrototypeFixture.Import("S.cs", GoLibraryExceptionCases.Lists)), Is.Empty);
    Assert.That(Problems(PrototypeFixture.Import("S.cs", GoLibraryExceptionCases.Both)), Is.Empty);
  });

}
