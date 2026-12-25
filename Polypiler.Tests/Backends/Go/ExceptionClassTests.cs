using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Exception classes of the module in Go (#2960): a struct with the method <c>Error</c>, thrown as the pointer it
/// is held through and caught by a type assertion. <c>be-go-exception-classes.feature</c> compares what the
/// packages compute with .NET.
/// </summary>
[TestFixture]
public sealed class ExceptionClassTests {

  private const string Coded = "public class Coded : System.Exception { public int Code; public Coded(string m, int c) : base(m) { Code = c; } } ";
  private const string Plain = "public sealed class Plain : System.Exception { } ";
  private const string Named = "public sealed class Named : System.ArgumentException { public Named(string m) : base(m) { } } ";
  private const string Inner = "public sealed class Inner : Coded { public Inner(int c) : base(\"inner\", c) { } } ";

  private static readonly Lazy<string> _cases = new(() => Emit(PrototypeFixture.Import("S.cs", GoExceptionClassCases.Source)));

  private static IrModule Import(string classes, string members) => PrototypeFixture.Import("S.cs", $"{classes} public static class S {{ static int G(int k) {{ if (k > 5) throw new System.Exception(\"no\"); return k; }} {members} }}");

  private static string Text(string classes, string members) => Emit(Import(classes, members));

  /// <summary>The body of the function <c>F</c>.</summary>
  private static string Written(string classes, string members) => Text(classes, members).Split("func F(")[1].Split("\n}\n")[0].Split("{\n", 2)[1];

  [Test]
  public void AClassWithAMessageAlone_IsAnErrorMadeInOneExpression() {
    var text = Text(Named, "public static void F() { throw new Named(\"a\"); }");
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("type Named struct {\n\tmessage string\n}\n\nfunc (n *Named) Error() string {\n\treturn n.message\n}\n"));
      Assert.That(text, Does.Contain("func NewNamed(m string) *Named {\n\treturn &Named{message: m}\n}\n"));
      Assert.That(text, Does.Contain("\tpanic(NewNamed(\"a\"))\n").And.Not.Contain("plyNotNilError").And.Not.Contain("func (n *Named) Object"));
    });
  }

  [Test]
  public void AClassWithAField_StoresItBehindTheMessage() {
    var text = Text(Coded, "public static void F(int k) { throw new Coded(\"a\", k); }");
    Assert.That(text, Does.Contain("type Coded struct {\n\tmessage string\n\tCode    int32\n}").And.Contain("\tcoded := &Coded{}\n\tcoded.message = m\n\tcoded.Code = c\n\treturn coded\n"));
  }

  // .NET words the message of an exception made without one: Exception with the class of the object, any other class of the library with its own text.
  [TestCase("public sealed class A : System.Exception { } ", "new A()", "Exception of type 'A' was thrown.", TestName = "Go exception class: the message names the class")]
  [TestCase("public sealed class A : System.ArgumentException { } ", "new A()", "Value does not fall within the expected range.", TestName = "Go exception class: the message of the library class")]
  public void AClassWithoutAMessage_HasDotNets(string classes, string made, string message)
    => Assert.That(Text(classes, $"public static void F() {{ throw {made}; }}"), Does.Contain($"return &A{{message: \"{message}\"}}"));

  /// <summary>A module with a class of one constructor, which begins with a constructor of the library.</summary>
  private static IrModule Own(IrClassType @base, IrConstructor library, IrLocal[] parameters, params IrExpr[] arguments) {
    var type = new IrClassType("Lost") { IsSealed = true };
    type.Inherit(@base, []);
    type.Define([]);
    var constructor = new IrConstructor("Lost.ctor");
    type.DefineMembers([constructor], [], [], []);
    var self = new IrLocal("this", IrType.Object(type));
    return new IrModule("M", [
      new IrFunction(constructor.Function, false, IrType.Void, [self, .. parameters], [], Block(new IrExprStmt(new IrCall(library.Function, IrType.Void, [R(self), .. arguments])))),
      Function("f", IrType.Void, [], new IrThrow(new IrNew(IrType.Object(type), constructor, [.. parameters.Select(parameter => new IrNull(parameter.Type))])))
    ]) { Types = [type] };
  }

  [Test]
  public void AMessageThatMayBeNull_IsDotNetsThen() {
    var message = L("m", IrType.String);
    var text = Emit(Own(IrExceptionClass.Exception, IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [message], R(message)));
    Assert.That(text, Does.Contain("Exception of type 'Lost' was thrown.").And.Contain("(m *string) *Lost {").And.Contain("panic(newLost(nil))").Or.Contain("panic(NewLost(nil))"));
  }

  // The forms of a clause for a class of the module.
  [TestCase("try { return G(k); } catch (Coded e) { return e.Code; }", "\t}); err != nil {\n\t\tif e, ok := err.(*Coded); ok {\n\t\t\treturn e.Code\n\t\t}\n\t\tpanic(err)\n\t}\n\treturn result", TestName = "Go exception class: a clause with a variable")]
  [TestCase("try { return G(k); } catch (Coded) { return 1; }", "\t\tif _, ok := err.(*Coded); ok {\n\t\t\treturn 1\n\t\t}\n\t\tpanic(err)\n", TestName = "Go exception class: a clause without a variable")]
  [TestCase("try { k = G(k); } catch (Coded) { } return k;", "\t\tif _, ok := err.(*Coded); !ok {\n\t\t\tpanic(err)\n\t\t}\n\t}\n\treturn k", TestName = "Go exception class: a clause without a statement")]
  [TestCase("try { k = G(k); } catch (Coded) { k = 2; } return k;", "\t\tif _, ok := err.(*Coded); ok {\n\t\t\tk = 2\n\t\t} else {\n\t\t\tpanic(err)\n\t\t}\n", TestName = "Go exception class: a clause that ends")]
  [TestCase("try { k = G(k); } catch (Coded e) when (e.Message == \"a\") { return 2; } return k;", "\t\tif e, ok := err.(*Coded); ok && e.Error() == \"a\" {\n\t\t\treturn 2\n\t\t}\n\t\tpanic(err)\n", TestName = "Go exception class: a filter")]
  [TestCase("try { k = G(k); } catch (Coded) { throw; } return k;", "\t\tif _, ok := err.(*Coded); ok {\n\t\t\tpanic(err)\n\t\t}\n\t\tpanic(err)\n", TestName = "Go exception class: thrown again")]
  [TestCase("try { k = G(k); } catch (Coded e) { throw e; } return k;", "\t\tif e, ok := err.(*Coded); ok {\n\t\t\tpanic(e)\n\t\t}\n\t\tpanic(err)\n", TestName = "Go exception class: its variable thrown")]
  [TestCase("try { k = G(k); } catch (Coded e) { k = e.Code; } catch (Plain) { k = 5; } catch (System.Exception e) { k = e.Message.Length; } return k;", "\t\tif e, ok := err.(*Coded); ok {\n\t\t\tk = e.Code\n\t\t} else if _, ok2 := err.(*Plain); ok2 {\n\t\t\tk = 5\n\t\t} else {\n", TestName = "Go exception class: clauses in order")]
  [TestCase("try { k = G(k); } catch (Coded e) { if (k > 1) e = null; if (e == null) return 3; return e.Code; } return k;", "\t\tif e, ok := err.(*Coded); ok {\n\t\t\tif k > 1 {\n\t\t\t\te = nil\n\t\t\t}\n\t\t\tif e == nil {", TestName = "Go exception class: its variable written")]
  public void AClause_TestsTheClass(string body, string form) => Assert.That(Written(Coded + Plain, $"public static int F(int k) {{ {body} }}"), Does.Contain(form));

  [Test]
  public void AClauseForABaseClass_AsksForEveryClass() {
    var text = Text(Coded + Inner, "public static int F(int k) { try { return G(k); } catch (Coded e) { return e.Code; } } public static int H(int k) { try { return G(k); } catch (Coded) { return 1; } }");
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("\t\tif e := plyErrorAsCoded(err); e != nil {\n\t\t\treturn e.Code\n\t\t}\n\t\tpanic(err)\n"));
      Assert.That(text, Does.Contain("\t\tif plyErrorAsCoded(err) != nil {\n\t\t\treturn 1\n\t\t}\n"));
      Assert.That(text, Does.Contain("func plyErrorAsCoded(o error) *Coded {\n\tswitch d := o.(type) {\n\tcase *Coded:\n\t\treturn d\n\tcase *Inner:\n\t\treturn &d.Coded\n\t}\n\treturn nil\n}"));
      Assert.That(text.Split("func (c *Coded) Error() string").Length - 1, Is.EqualTo(1));
      Assert.That(text, Does.Not.Contain("func (i *Inner) Error() string"), "the embedded struct has it");
    });
  }

  /// <summary>A pointer to the embedded struct has lost the class of its object, so what is thrown is the object.</summary>
  [Test]
  public void AnObjectOfADerivedClass_IsThrownWhole() => Assert.Multiple(() => {
    var text = Text(Coded + Inner, "public static void F(int k) { try { G(k); } catch (Coded e) { throw e; } } public static void H(Coded c) { throw c; } public static System.Exception Up(Coded c) => c; public static System.Exception Leaf(Inner c) => c;");
    Assert.That(text, Does.Contain("\t\t\tpanic(e.Object().(error))\n"));
    Assert.That(text, Does.Contain("\tpanic(plyNotNilError(plyCodedAsError(c)))\n"));
    Assert.That(text, Does.Contain("func plyCodedAsError(o *Coded) error {\n\tif o == nil {\n\t\treturn nil\n\t}\n\treturn o.Object().(error)\n}"));
    Assert.That(text, Does.Contain("func plyInnerAsError(o *Inner) error {\n\tif o == nil {\n\t\treturn nil\n\t}\n\treturn o\n}"));
  });

  [Test]
  public void TestsAndCasts_OfAnError() => Assert.Multiple(() => {
    var text = Text(Coded + Plain, "public static bool Is(System.Exception e) => e is Plain; public static int As(System.Exception e) { var c = e as Coded; return c == null ? 0 : c.Code; } public static int Cast(System.Exception e) => ((Coded)e).Code; public static bool Any(Plain p) => p is System.Exception;");
    Assert.That(text, Does.Contain("return plyErrorAsPlain(e) != nil\n"));
    Assert.That(text, Does.Contain("c := plyErrorAsCoded(e)\n"));
    Assert.That(text, Does.Contain("return plyErrorToCoded(e).Code\n").And.Contain("func plyErrorToCoded(o error) *Coded {\n\td := plyErrorAsCoded(o)\n\tif d == nil && o != nil {\n\t\tpanic(\"invalid cast\")\n\t}\n\treturn d\n}"));
    Assert.That(text, Does.Contain("return p != nil\n"));
  });

  /// <summary>Go's <c>error</c> has the name <c>Error</c>, and the message a field of its own beside those of the source.</summary>
  [Test]
  public void MembersOfTheSource_GiveWay() {
    var text = Text("public sealed class E : System.Exception { private int message; public E(int k) : base(\"a\") { message = k; } public int Error() => message; } ", "public static int F(int k) => new E(k).Error();");
    Assert.That(text, Does.Contain("message  string\n\tmessage2 int32\n").And.Contain("func (e *E) Error() string {\n\treturn e.message\n}").And.Contain("func (e *E) Error2() int32 {").And.Contain("return NewE(k).Error2()\n"));
  }

  /// <summary>The constructor of the library with which one of the module begins is no function of the module, and changes no list.</summary>
  [Test]
  public void AListInALoopThatThrows_IsNotCheckedForIt() {
    var text = Text(Named, "static int H(int x) { if (x < 0) throw new Named(\"a\"); return x; } public static int F(System.Collections.Generic.List<int> l) { var s = 0; foreach (var x in l) { if (x > 9) throw new Named(\"b\"); s += H(x); } if (l.Count > 2) { H(s); l[1] = s; } return s; }");
    Assert.That(text, Does.Contain("for _, x := range *l {").And.Contain("\t\th(s2)\n\t\t(*l)[1] = s2\n"));
  }

  [Test]
  public void AnUpcastOfAnUpcast_IsOne()
    => Assert.That(Text(Coded + Inner, "public static System.Exception F(Inner c) => (Coded)c;"), Does.Contain("return plyInnerAsError(c)\n").And.Not.Contain("plyInnerAsCoded"));

  /// <summary>An embedded struct called <c>Error</c> would hide the method <c>Error</c> it brings.</summary>
  [Test]
  public void ABaseClassNamedError_GivesWay() => Assert.Multiple(() => {
    var text = Text("public class Error : System.Exception { public Error(string m) : base(m) { } } public sealed class Lost : Error { public Lost() : base(\"lost\") { } } ", "public static void F() { throw new Lost(); }");
    Assert.That(text, Does.Contain("type Lost struct {\n\tError2\n}").And.Contain("func (e *Error2) Error() string {"));
    Assert.That(Text("public sealed class Error : System.Exception { public Error(string m) : base(m) { } } ", "public static void F() { throw new Error(\"a\"); }"), Does.Contain("func (e *Error) Error() string {"), "nothing embeds it");
  });

  [Test]
  public void TheMessage_IsRead()
    => Assert.That(Text(Named, "public static string F(Named n) => n.Message;"), Does.Contain("return n.Error()\n"));

  [TestCase(Coded, "public static int F(int k) { try { return G(k); } catch (System.FormatException) { return 1; } catch (Coded) { return 2; } }", "PLY2160", "catch of FormatException", TestName = "Go exception class: a clause for a class of the library")]
  [TestCase(Coded, "public static int F(int k) { try { return G(k); } catch (Coded e) when (e.Message == (k > 1 ? \"a\" : \"b\")) { return 2; } }", "PLY2160", "needs statements", TestName = "Go exception class: a filter that needs statements")]
  [TestCase(Coded, "public static int F(int k) { try { return G(k); } catch (Coded e) when (e.Code > 3) { return 2; } }", "PLY2160", "exception filter", TestName = "Go exception class: a filter that reads a field")]
  [TestCase("public class A : System.Exception { } public sealed class B : A { } ", "public static void F() { throw new B(); }", "PLY2151", "the message of an object made without one", TestName = "Go exception class: a message only the object knows")]
  [TestCase("public sealed class A : System.Exception { public A(string m) : base(m, new System.Exception(\"b\")) { } } ", "public static void F() { throw new A(\"a\"); }", "PLY2151", "an inner exception that is computed", TestName = "Go exception class: an inner exception that is computed")]
  [TestCase(Plain, "public static bool F(Plain p) => p.InnerException == null;", "PLY2151", "InnerException of an exception", TestName = "Go exception class: the inner exception read")]
  [TestCase(Plain, "public static bool F(Plain p, System.Exception e) => p == e;", "PLY2151", "identity of two exceptions", TestName = "Go exception class: identity with an error")]
  public void WhatGoCannotTell_IsRefused(string classes, string members, string code, string what)
    => Assert.That(Problems(Import(classes, members)), Has.Some.Contains(code).And.Some.Contains(what));

  [Test]
  public void AClassThatNamesTheKindOfAnIoError_IsRefused()
    => Assert.That(Problems(Own(IrExceptionClass.IoError, IrExceptionClass.IoErrorOfKind, [], new IrStrConst("a"), I(1))), Has.Some.Contains("the kind of an IoError"));

  [Test]
  public void TheCases_HaveNoProblem() => Assert.That(_cases.Value, Does.Contain("func (d *DataError) Error() string {").And.Contain("func (d *DataError) Error2() string {"));

}
