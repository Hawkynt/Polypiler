using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Handlers of exceptions in Go (#3032): the forms, each with no more variables than its ways out need, and what is
/// refused. <c>be-go-exceptions.feature</c> compares what the packages compute with .NET and node.
/// </summary>
[TestFixture]
public sealed class ExceptionTests {

  private static readonly IrType _exception = IrExceptionClass.Reference;

  private static readonly IrLocal _k = L("k", IrType.I32);

  /// <summary>The Go of the body of a C# function of a number, beside one that may throw.</summary>
  private static string CSharp(string result, string body)
    => GoIr.Emit(PrototypeFixture.Import("S.cs", $"using System; public static class S {{ static int G(int x) {{ if (x < 0) throw new Exception(\"no\"); return x; }} public static {result} F(int k) {{ {body} }} }}")).Split("func F(")[1].Split("\n}\n")[0].Split("{\n", 2)[1];

  // The short forms: the only way out of the body is a return, or none; the handler ends, or does not.
  [TestCase("try { return G(k); } catch (Exception) { return -1; }", "\tvar result int32\n\tif err := plyTry(func() {\n\t\tresult = g(k)\n\t}); err != nil {\n\t\treturn -1\n\t}\n\treturn result", TestName = "Go try: a return")]
  [TestCase("try { return G(k); } catch (Exception) { k = 3; } return k;", "\t}); err != nil {\n\t\tk = 3\n\t} else {\n\t\treturn result\n\t}\n\treturn k", TestName = "Go try: a return, and a handler that ends")]
  [TestCase("try { return G(k); } catch { } return k;", "\tif plyTry(func() {\n\t\tresult = g(k)\n\t}) == nil {\n\t\treturn result\n\t}\n\treturn k", TestName = "Go try: a return, and a handler without a statement")]
  [TestCase("try { k = G(k); } catch { } return k;", "\t_ = plyTry(func() {\n\t\tk = g(k)\n\t})\n\treturn k", TestName = "Go try: a handler without a statement")]
  [TestCase("try { if (k > 1) return G(k); k = 2; } catch (Exception) { k = 3; } return k;", "\tvar result int32\n\tvar returned bool\n\tif err := plyTry(func() {\n\t\tif k > 1 {\n\t\t\tresult = g(k)\n\t\t\treturned = true\n\t\t\treturn\n\t\t}\n\t\tk = 2\n\t}); err != nil {\n\t\tk = 3\n\t}\n\tif returned {\n\t\treturn result\n\t}\n\treturn k", TestName = "Go try: a body that returns or ends")]
  [TestCase("while (k > 0) { try { G(k); continue; } catch (Exception) { k = 0; } } return k;", "\t\t}); err != nil {\n\t\t\tk = 0\n\t\t} else {\n\t\t\tcontinue\n\t\t}\n", TestName = "Go try: a continue")]
  [TestCase("while (k > 0) { try { if (G(k) == 3) break; --k; } catch (Exception) { k = 0; } } return k;", "\t\tif broke {\n\t\t\tbreak\n\t\t}\n", TestName = "Go try: a break or the end")]
  [TestCase("while (k > 0) { try { if (G(k) == 3) break; if (k == 2) return 7; --k; } catch (Exception) { k = 0; } } return k;", "\t\tif way == 1 {\n\t\t\treturn result\n\t\t}\n\t\tif way == 2 {\n\t\t\tbreak\n\t\t}\n", TestName = "Go try: several ways")]
  [TestCase("while (k > 0) { try { if (G(k) == 3) continue; --k; } catch (Exception) { k = 0; } --k; } return k;", "\t\tif continued {\n\t\t\tcontinue\n\t\t}\n", TestName = "Go try: a continue or the end")]
  [TestCase("try { return k > 1 ? G(k) : 3; } catch (Exception) { return 2; }", "\t\tif k > 1 {\n\t\t\tresult = g(k)\n\t\t} else {\n\t\t\tresult = 3\n\t\t}\n\t}); err != nil {", TestName = "Go try: a return of a choice")]
  [TestCase("try { if (k > 1) return G(k); else throw new Exception(\"b\"); } catch (Exception) { k = 2; } return k;", "\t} else {\n\t\treturn result\n\t}\n", TestName = "Go try: a body whose branches both leave")]
  [TestCase("try { if (k > 1) { return G(k); } else { k = 4; } } catch (Exception) { k = 2; } return k;", "\tif returned {\n", TestName = "Go try: a body one of whose branches ends")]
  [TestCase("try { foreach (var x in new int[] { 1, 2 }) { if (x == k) break; if (x > k) continue; G(x); } } catch (Exception) { k = 2; } return k;", "\tif err := plyTry(func() {\n", TestName = "Go try: the jumps of a loop inside stay")]
  [TestCase("try { do { --k; if (k == 3) break; if (k == 2) continue; G(k); } while (k > 5); } catch (Exception) { k = 2; } return k;", "\tif err := plyTry(func() {\n", TestName = "Go try: the jumps of a loop that tests last stay")]
  [TestCase("try { return G(k); } catch (Exception e) { e = null; return 1; }", "\t}); err != nil {\n\t\treturn 1\n\t}", TestName = "Go try: a variable written and never read")]
  [TestCase("try { G(k); } catch (Exception e) { if (k > 1) e = new Exception(\"b\"); throw e; } return k;", "\t}); err != nil {\n\t\te := err\n\t\tif k > 1 {\n\t\t\te = errors.New(\"b\")\n\t\t}\n\t\tpanic(e)\n\t}", TestName = "Go try: a variable written and read")]
  [TestCase("try { return G(k); } finally { G(1); }", "\tdefer func() {\n\t\tg(1)\n\t}()\n\treturn g(k)", TestName = "Go try: the last statement's finally is deferred")]
  [TestCase("try { return G(k); } catch (Exception) { return 2; } finally { G(1); }", "\tdefer func() {\n\t\tg(1)\n\t}()\n\tvar result int32\n\tif err := plyTry(func() {", TestName = "Go try: a clause and a finally at the end")]
  [TestCase("try { k = G(k); } finally { G(1); } return k;", "\tfunc() {\n\t\tdefer func() {\n\t\t\tg(1)\n\t\t}()\n\t\tk = g(k)\n\t}()\n\treturn k", TestName = "Go try: a finally before the end")]
  [TestCase("try { k = G(k); } finally { } return k;", "\tk = g(k)\n\treturn k", TestName = "Go try: a finally without a statement")]
  [TestCase("try { G(k); } catch (Exception e) when (k > 2) { return 1; } return 2;", "\t}); e != nil {\n\t\tif k > 2 {\n\t\t\treturn 1\n\t\t}\n\t\tpanic(e)\n\t}\n\treturn 2", TestName = "Go try: a filter whose handler leaves")]
  [TestCase("try { G(k); } catch (Exception) when (k > 2) { k = 1; } catch (Exception) when (k > 1) { k = 5; } return k;", "\t\tif k > 2 {\n\t\t\tk = 1\n\t\t} else if k > 1 {\n\t\t\tk = 5\n\t\t} else {\n\t\t\tpanic(err)\n\t\t}\n", TestName = "Go try: filters in order")]
  [TestCase("try { G(k); } catch (Exception e) { throw; } return 2;", "\t}); e != nil {\n\t\tpanic(e)\n\t}", TestName = "Go try: a rethrow")]
  [TestCase("try { } catch (Exception) { k = 1; } return k;", "\treturn k", TestName = "Go try: a body without a statement")]
  public void ATry_HasTheVariablesItsWaysNeed(string body, string form) => Assert.That(CSharp("int", body), Does.Contain(form));

  [Test]
  public void AMethodThatGivesNothing_ReturnsWithoutAVariable()
    => Assert.That(CSharp("void", "try { if (k > 1) return; G(k); } catch (Exception) { G(1); } G(2);"), Does.Contain("\t\tif k > 1 {\n\t\t\treturned = true\n\t\t\treturn\n\t\t}").And.Contain("\tif returned {\n\t\treturn\n\t}").And.Not.Contain("result"));

  /// <summary>A way out of several literals is told by each to the one around it; a value is stored once.</summary>
  [Test]
  public void AWayOutOfSeveralLiterals_IsPassedOn() {
    var text = Emit(PrototypeFixture.Import("S.cs", GoExceptionCases.Source));
    var deeper = text.Split("func Deeper(")[1].Split("\n}\n")[0];
    Assert.That(deeper.Split("result = ").Length - 1, Is.EqualTo(1));
    Assert.That(deeper, Does.Contain("if way3 == 1 {\n\t\t\t\t\t\tway2 = 1\n\t\t\t\t\t\treturn\n").And.Contain("if way2 == 2 {\n\t\t\t\tway = 2\n\t\t\t\treturn\n").And.Contain("\t\tif way == 2 {\n\t\t\tbreak\n\t\t}\n"));
    Assert.That(text.Split("func LeftSwitch(")[1], Does.Contain("\t\t\tif broke {\n\t\t\t\tbreak\n\t\t\t}\n"), "a break of the switch around the try");
    Assert.That(text.Split("func Closed(")[1], Does.Contain("f := func(x int32) int32 {\n\t\tvar result int32"), "a lambda has its own");
  }

  /// <summary>JavaScript calls the exception <c>error</c>, which is the name of Go's type.</summary>
  [Test]
  public void AVariableNamedError_IsErr() {
    var text = Emit(JavaScriptFrontend.Import("m.js", "export function f(k) { try { if ((k | 0) > 1) throw new Error('no'); return 'yes'; } catch (error) { return error.message; } }").Module!);
    Assert.That(text, Does.Contain("}); err != nil {\n\t\treturn err.Error()\n\t}").And.Contain("\"errors\""));
  }

  private static IrNew New(IrClassType type, params IrExpr[] arguments) => new(IrType.Object(type), IrExceptionClass.Constructor(type, arguments.Length), arguments);

  private static string Statements(IrLocal[] parameters, params IrStmt[] body) => Emit(new IrModule("M", [Function("f", IrType.Void, parameters, body)]));

  private static string Value(IrExpr value, params IrLocal[] parameters) => Body(value.Type, parameters, value).Split("\treturn ")[1].Split('\n')[0];

  [Test]
  public void AnExceptionThatIsAValue_IsAnError() => Assert.Multiple(() => {
    var (e, narrow) = (L("e", _exception), L("n", IrType.Object(IrExceptionClass.FormatException)));
    Assert.That(Value(New(IrExceptionClass.Exception, new IrStrConst("a"))), Is.EqualTo("errors.New(\"a\")"));
    Assert.That(Value(New(IrExceptionClass.FormatException)), Is.EqualTo("errors.New(\"One of the identified items was in an invalid format.\")"));
    Assert.That(Value(New(IrExceptionClass.Exception, new IrStrConst("a"), R(e)), e), Is.EqualTo("errors.New(\"a\")"), "the inner exception, which nothing reads");
    Assert.That(Value(new IrFieldLoad(R(e), IrExceptionClass.Message), e), Is.EqualTo("e.Error()"));
    Assert.That(Value(new IrIsNull(R(e)), e), Is.EqualTo("e == nil"));
    Assert.That(Value(new IrReferenceEquals(R(e), new IrNull(_exception)), e), Is.EqualTo("e == nil"));
    Assert.That(Value(new IrTypeTest(R(narrow), _exception), narrow), Is.EqualTo("n != nil"), "a test for a base class");
    Assert.That(Value(new IrCast(_exception, R(narrow)), narrow), Is.EqualTo("n"));
    Assert.That(Value(new IrAsCast(_exception, R(narrow)), narrow), Is.EqualTo("n"));
    Assert.That(Statements([], new IrExprStmt(New(IrExceptionClass.Exception, new IrStrConst("a")))), Does.Contain("\t_ = errors.New(\"a\")\n"), "go vet reports one that is dropped");
  });

  [Test]
  public void AThrow_ChecksWhatMayBeNil() => Assert.Multiple(() => {
    var (e, narrow) = (L("e", _exception), L("n", IrType.Object(IrExceptionClass.FormatException)));
    Assert.That(Statements([e], new IrThrow(R(e))), Does.Contain("\tpanic(plyNotNilError(e))\n").And.Contain("func plyNotNilError(e error) error {\n\tif e == nil {\n\t\tpanic(\"null reference\")\n\t}\n\treturn e\n}"));
    Assert.That(Statements([narrow], new IrThrow(new IrCast(_exception, R(narrow)))), Does.Contain("\tpanic(plyNotNilError(n))\n"));
    Assert.That(Statements([], new IrThrow(new IrCast(_exception, New(IrExceptionClass.FormatException, new IrStrConst("a"))))), Does.Contain("\tpanic(\"a\")\n"));
    Assert.That(Statements([], new IrThrow(new IrNull(_exception))), Does.Contain("panic(plyNotNilError(nil))"));
  });

  /// <summary>A string known not to be null in front of a try may be null once the body ran: its filter and its handler test it again.</summary>
  [Test]
  public void WhatTheBodyWrites_IsNotKnownInTheFilter() {
    var (text, e) = (L("s", IrType.String), L("e", _exception));
    static IrExpr IsA(IrLocal local) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [R(local), new IrStrConst("a")]);
    var written = Statements([_k, text],
      new IrIf(new IrIsNull(R(text)), Block(new IrReturn(null)), null),
      new IrIf(IsA(text), Block(new IrReturn(null)), null),
      new IrTry(Block(new IrAssign(text, new IrNull(IrType.String)), new IrThrow(New(IrExceptionClass.Exception))), [new IrCatch(IrExceptionClass.Exception, e, IsA(text), Block(new IrReturn(null)))], null));
    Assert.That(written, Does.Contain("\tif *s == \"a\" {\n\t\treturn\n\t}\n\tif e := plyTry("), "in front of the try");
    Assert.That(written, Does.Contain("if s != nil && *s == \"a\" {"), "the filter");
  }

  private static string[] Problems(IrLocal[] parameters, params IrStmt[] body) => [.. GoIr.Problems(new IrModule("M", [Function("f", IrType.Void, parameters, body)]))];

  /// <summary>What a panic of Go does not tell, or a handler cannot do late.</summary>
  [Test]
  public void WhatGoCannotTell_IsRefused() => Assert.Multiple(() => {
    var (e, other) = (L("e", _exception), L("o", _exception));
    var thrown = new IrThrow(New(IrExceptionClass.Exception));
    IrTry Caught(IrClassType type, IrExpr? filter, params IrStmt[] body) => new(Block(thrown), [new IrCatch(type, null, filter, Block(body))], null);
    IrExprStmt Read(IrExpr value) => new(value);
    Assert.That(Problems([], Caught(IrExceptionClass.FormatException, null)), Has.Some.Contains("PLY2160").And.Contains("catch of FormatException"));
    Assert.That(Problems([_k], Caught(IrExceptionClass.Exception, Bin(IrBinaryOp.Equal, Bin(IrBinaryOp.Divide, I(1), R(_k)), I(0)))), Has.Some.Contains("PLY2160").And.Contains("exception filter"));
    Assert.That(Problems([e], Read(new IrFieldLoad(R(e), IrExceptionClass.InnerException))), Has.Some.Contains("InnerException of an exception"));
    Assert.That(Problems([e], Read(new IrTypeTest(R(e), IrType.Object(IrExceptionClass.FormatException)))), Has.Some.Contains("PLY2151"));
    Assert.That(Problems([e, other], Read(new IrReferenceEquals(R(e), R(other)))), Has.Some.Contains("identity of two exceptions"));
    var computed = new IrNew(_exception, IrExceptionClass.Constructor(IrExceptionClass.Exception, 2), [new IrStrConst("a"), New(IrExceptionClass.Exception)]);
    Assert.That(Problems([], Read(computed)), Has.Some.Contains("an inner exception that is computed"));
    Assert.That(Problems([], new IrThrow(computed)), Has.Some.Contains("an inner exception that is computed"));
  });

  [Test]
  public void AClassOfTheModule_IsNotThrownYet()
    => Assert.That(GoIr.Problems(PrototypeFixture.Import("S.cs", "public class X : System.Exception { public X(string m) : base(m) { } } public static class S { public static void F() { throw new X(\"a\"); } }")).ToArray(), Has.Some.Contains("PLY2150"));

}
