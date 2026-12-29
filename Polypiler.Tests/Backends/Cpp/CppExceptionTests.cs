using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>An exception class of the source is one of C++ (#4095): with its fields, its constructors and its base class, caught and looked into by reference; what a copy would change is refused by name.</summary>
[TestFixture]
public sealed class CppExceptionTests {

  private const string Classes = "public class X : Exception { public int V; public X(string m) : base(m) { this.V = 1; } } public class Y : X { public Y(string m) : base(m) { } } ";

  private static IrModule Module(string members) => Legalize(ImportCSharp("using System; using System.Collections.Generic; public static class C { " + Classes + members + " }"), CppProfile.Cpp20);

  private static string Written(IrModule module, string end = ".cpp") => CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(end, StringComparison.Ordinal)).Content;

  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (X e) { return e.V; } }", "} catch (const X& e) {", TestName = "a handler names the exception")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (X e) { e.V = 4; throw; } }", "} catch (X& e) {", TestName = "a handler that changes the exception")]
  [TestCase("public static void F(int n) { try { throw new Y(\"a\"); } catch (X e) { throw e; } }", "    throw;", TestName = "a handler throws its exception on")]
  [TestCase("static int G(Exception e) => e.Message.Length; public static int F(int n) => G(new X(\"a\"));", "g(const std::exception& e) {", TestName = "a parameter names the exception")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Exception e) { return e is X ? 1 : 0; } }", "dynamic_cast<const X*>(&e) != nullptr", TestName = "a test of the class")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (X e) { return e is Exception ? n : 0; } }", "(static_cast<void>(e), true)", TestName = "a test the type answers")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Exception e) { return ((X)e).V; } }", "dynamic_cast<const X&>(e).v", TestName = "a cast")]
  [TestCase("public static int F(int n) { var e = new Exception(\"kept\"); return e.Message.Length; }", "std::runtime_error e = std::runtime_error(\"kept\");", TestName = "an Exception that is kept has its message")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (X e) { var k = e; return k.V + k.Message.Length; } }", "const X& k = e;", TestName = "a second name")]
  [TestCase("static int G(Exception e) { var k = e; return k.Message.Length; } public static int F(int n) => G(new X(\"a\"));", "const std::exception& k = e;", TestName = "a second name of a parameter")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Exception e) { var k = (X)e; return k.V + k.V; } }", "const X& k = dynamic_cast<const X&>(e);", TestName = "a second name of another class")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (X e) { var k = e; if (n > k.V) throw k; return 1; } }", "      throw;", TestName = "the throw of a second name")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Y e) { Y k = e; if (n > 1) k = new Y(\"b\"); return k.V; } }", "Y k = e;", TestName = "a second name that is given another exception")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Exception e) { ((X)e).V = n; return ((X)e).V; } }", "dynamic_cast<X&>(e).v = n;", TestName = "a change by way of a cast")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Y e) { return ((Exception)e).Message.Length; } }", "std::string(e.what())", TestName = "a cast to a base class")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (X e) { return e.V++ * 10 + e.V; } }", "} catch (X& e) {", TestName = "a changed field that is read at once")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (X e) { int t; return (t = e.V + 1) * 10 + t; } }", "e.v", TestName = "an assignment among the operands")]
  [TestCase("public static int F(int n) { try { throw new X(\"a\"); } catch (Exception e) { if (e is X x) return x.V; return 0; } }", "      const X& x = dynamic_cast<const X&>(e);", TestName = "a pattern")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Exception e) { return ((Y)(X)e).V; } }", "dynamic_cast<const Y&>(dynamic_cast<const X&>(e)).v", TestName = "a cast by way of another class")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Exception e) { ((Y)(X)e).V = n; return n; } }", "dynamic_cast<Y&>(dynamic_cast<X&>(e)).v = n;", TestName = "a change by way of two casts")]
  [TestCase("public class M : Exception { public int K; public M(string m, Exception i) : base(m, i) { this.K = 2; } } public static int F(int n) { try { throw new M(\"b\", new X(\"c\")); } catch (M e) { return e.K; } }", "throw M(\"b\", ", TestName = "a new exception of the module as an inner one")]
  public void AnException_IsNamedByAReference(string member, string expected) => Assert.That(Written(Module(member)), Does.Contain(expected));

  /// <summary>Equivalence classes: every library exception is thrown as the class of <c>std</c> the backend has for it.</summary>
  [TestCase("Exception", "std::runtime_error")]
  [TestCase("OverflowException", "std::overflow_error")]
  [TestCase("DivideByZeroException", "std::domain_error")]
  [TestCase("IndexOutOfRangeException", "std::out_of_range")]
  [TestCase("ArgumentOutOfRangeException", "std::out_of_range")]
  [TestCase("System.Collections.Generic.KeyNotFoundException", "std::out_of_range")]
  [TestCase("ArgumentException", "std::invalid_argument")]
  [TestCase("FormatException", "std::invalid_argument")]
  [TestCase("InvalidOperationException", "std::logic_error")]
  [TestCase("NotSupportedException", "std::runtime_error")]
  [TestCase("InvalidCastException", "std::bad_cast")]
  public void ALibraryException_IsAClassOfStd(string name, string expected)
    => Assert.That(Written(Module($"public static int F(int n) => n > 1 ? n : throw new {name}();")), Does.Contain($"throw {expected}("));

  /// <summary>Boundaries of a class that only hands its message on: another message, a parameter more, a constant.</summary>
  [TestCase("public M(string m) : base(m) { }", "explicit M(const std::string& msg) : std::runtime_error(msg) {}")]
  [TestCase("public M(string m, int k) : base(m) { }", "M(const std::string& m, std::int32_t k);")]
  [TestCase("public M(string m) : base(\"c\" + m) { }", "explicit M(const std::string& m);")]
  [TestCase("public M() : base(\"c\") { }", "M();")]
  [TestCase("public M(string m) : base(m) { } public M(int k) : this(\"k\" + k) { }", "explicit M(std::int32_t k);")]
  public void AConstructor_IsDeclaredWhereItDoesMore(string constructors, string expected)
    => Assert.That(Written(Module($"public class M : Exception {{ {constructors} }} public static int F(int n) => n;"), ".hpp"), Does.Contain(expected));

  /// <summary>A class that only hands its message on stays one line; every other one declares its fields and constructors.</summary>
  [Test]
  public void AClass_HasItsBaseFieldsAndConstructors() {
    var header = Written(Module("public sealed class P : ArgumentException { public P(string m) : base(m) { } } public sealed class Q : Y { public string T; public Q(int k) : base(\"q\" + k) { this.T = \"t\"; } } public static int F(int n) => throw new Q(n);"), ".hpp");
    Assert.That(header, Does.Contain("class X : public std::runtime_error {\npublic:\n  std::int32_t v{};\n\n  explicit X(const std::string& m);\n};"));
    Assert.That(header, Does.Contain("class P : public std::invalid_argument {\npublic:\n  explicit P(const std::string& msg) : std::invalid_argument(msg) {}\n  P() : std::invalid_argument(\"Value does not fall within the expected range.\") {}\n};"));
    Assert.That(header, Does.Contain("class Y : public X {\npublic:\n  explicit Y(const std::string& m);\n};").And.Contain("class Q : public Y {"));
    Assert.That(header.IndexOf("class X ", StringComparison.Ordinal), Is.LessThan(header.IndexOf("class Y ", StringComparison.Ordinal)).And.LessThan(header.IndexOf("class Q ", StringComparison.Ordinal)));
  }

  /// <summary>An inner exception nobody reads has no parameter, through the constructors that hand it on; one a constructor looks into keeps it.</summary>
  [TestCase("public class M : Exception { public int K; public M(string m, Exception i) : base(m, i) { this.K = 2; } } public class N : M { public N(string m, Exception i) : base(m, i) { this.K = 3; } } public static int F(int n) { try { throw new X(\"a\"); } catch (X e) { throw new N(\"b\", e); } }", "N(const std::string& m);")]
  [TestCase("public class M : Exception { public int K; public M(string m, Exception i) : base(m, i) { this.K = i.Message.Length; } } public static int F(int n) { try { throw new X(\"a\"); } catch (X e) { throw new M(\"b\", e); } }", "M(const std::string& m, const std::exception& i);")]
  [TestCase("public class M : Exception { public int K; public M(string m, Exception i = null) : base(m, i) { this.K = 2; } } public static int F(int n) => n > 1 ? throw new M(\"b\") : throw new M(\"c\", new FormatException(\"d\"));", "explicit M(const std::string& m);")]
  public void AnInnerException_IsLeftOutWhereNobodyReadsIt(string member, string expected) => Assert.That(Written(Module(member), ".hpp"), Does.Contain(expected));

  [TestCase("public static int F(int n) { Exception e = new X(\"a\"); return e.Message.Length; }", "an exception kept where its class is not known", TestName = "refused: another class")]
  [TestCase("public static int F(int n) { X e = null; if (n > 1) e = new X(\"a\"); return e == null ? 0 : 1; }", "null for an exception", TestName = "refused: null")]
  [TestCase("public static int F(int n) { try { throw new X(\"a\"); } catch (Exception e) { return e.InnerException == null ? 0 : 1; } }", "the inner exception of an exception", TestName = "refused: the inner exception")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (X e) { X k = e; if (n > 1) k = new X(\"b\"); return k.V; } }", "an exception kept where its class is not known", TestName = "refused: the exception of a handler of a base class, in a variable")]
  [TestCase("static void G(X e) { e.V = 3; } public static int F(int n) { var e = new X(\"a\"); G(e); return e.V; }", "a write to an exception that is a parameter", TestName = "refused: a changed parameter")]
  [TestCase("public static int F(int n) { var e = new X(\"a\"); var k = e; k.V = 4; return e.V; }", "a write to an exception with two names", TestName = "refused: a changed copy")]
  [TestCase("public static int F(int n) { try { throw new ArgumentException(\"a\"); } catch (Exception e) { return e is ArgumentException ? 1 : 0; } }", "a test for ArgumentException, which C++ has no class for", TestName = "refused: a test for a class of the library")]
  [TestCase("public static int F(int n) { var l = new List<Exception>(); l.Add(new X(\"a\")); return l.Count; }", "a container of exceptions", TestName = "refused: a list")]
  [TestCase("public class M : Exception { public int G() => 3; } public static int F(int n) { return new M().G(); }", "a method of an exception class", TestName = "refused: a method")]
  [TestCase("public class M : Exception { public int[] A = new int[3]; } public static int F(int n) { return new M().A.Length; }", "an exception class with a field that is a container or an exception", TestName = "refused: an array in a field")]
  [TestCase("class H { public Exception E; } public static int F(int n) { var h = new H(); return n; }", "a field that holds an exception", TestName = "refused: a field")]
  [TestCase("static Exception G(int n) => new X(\"a\"); public static int F(int n) { throw G(n); }", "an exception kept where its class is not known", TestName = "refused: a returned exception of another class")]
  [TestCase("static int G(Exception e) => e == null ? 0 : 1; public static int F(int n) => G(null);", "null for an exception", TestName = "refused: null for a parameter")]
  [TestCase("static void G(Exception e) { throw e; } public static void F(int n) { G(new X(\"a\")); }", "the throw of an exception whose class is not known", TestName = "refused: a thrown parameter")]
  [TestCase("public static int F(int n) { var e = new X(\"a\"); try { throw e; } catch (X x) { x.V = 9; } return e.V; }", "an exception that is thrown and kept where a handler changes it", TestName = "refused: a thrown exception changed by its handler")]
  [TestCase("public class M : Exception { public M(int k) { this.V = k; } public int V; } public class N : M { public N() : base(3) { } } public static int F(int n) => new N().Message.Length;", "a constructor without a message of an exception class with one derived from it", TestName = "refused: a message that names the class")]
  [TestCase("public class M : InvalidCastException { public M() { } } public static int F(int n) => throw new M();", "an exception class derived from InvalidCastException", TestName = "refused: a class below InvalidCastException")]
  [TestCase("public class M : Exception { public static int S = 3; public M() { } } public static int F(int n) => M.S;", "a static field of an exception class", TestName = "refused: a static field")]
  [TestCase("public static int F(int n) { X e; e = new X(\"a\"); return e.V; }", "a variable for an exception without one", TestName = "refused: a variable without an exception")]
  [TestCase("public static int F(int n) { var e = n > 1 ? new X(\"a\") : new X(\"b\"); return e.V; }", "an exception kept where its class is not known", TestName = "refused: a choice")]
  [TestCase("public static int F(int n) { try { throw new X(\"a\"); } catch (X e) { Func<int> f = () => e.V; return f(); } }", "a closure that keeps an exception", TestName = "refused: a closure over the exception of a handler")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (X e) { var k = e; k.V = 4; return e.V; } }", "a write to an exception with two names", TestName = "refused: a changed second name")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (X e) { e = new X(\"b\"); return e.V; } }", "another exception for a parameter or the variable of a handler", TestName = "refused: another exception for a handler's variable")]
  [TestCase("public static int F(int n) { Func<int, X> f = k => new X(\"a\" + k); Func<int, X> g = k => new X(\"b\" + k); return (n > 1 ? f : g)(n).V; }", "a closure that returns an exception", TestName = "refused: a closure that makes an exception")]
  [TestCase("static X G(int n) => new X(\"a\" + n); public static int F(int n) { G(n).V = 3; return n; }", "a write to an exception that is no variable", TestName = "refused: a change of what a call returns")]
  [TestCase("static int G(Exception e) => e.Message.Length; public class M : Exception { public int K; public M() : base(\"b\") { this.K = G(this); } } public static int F(int n) => throw new M();", "an exception that its constructor hands on", TestName = "refused: a constructor that hands itself on")]
  [TestCase("public class M : Exception { public int K; public M() : base(\"b\") { M k = this; k = new M(); this.K = k.K; } } public static int F(int n) => throw new M();", "an exception kept where its class is not known", TestName = "refused: a constructor that keeps itself")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Exception e) { return ((ArgumentException)e).Message.Length; } }", "a cast to ArgumentException, which C++ has no class for", TestName = "refused: a cast to a class of the library")]
  [TestCase("static int G(Exception e) => e.Message.Length; public static int F(int n) => G(n > 1 ? new X(\"a\") : new X(\"bc\"));", "a choice or a computation of an exception", TestName = "refused: a passed choice")]
  [TestCase("static X G(int n) => new Y(\"a\" + n); static X H(int n) => n > 1 ? throw G(n) : new X(\"b\"); public static int F(int n) => H(n) is Y ? 1 : 0;", "a test of the class of an exception that is no variable", TestName = "refused: a test of what a call returns")]
  [TestCase("public interface I { } public static int F(int n) { try { throw new Y(\"a\"); } catch (Exception e) { return e is I ? 1 : 0; } }", "a test of an exception for an interface", TestName = "refused: a test for an interface")]
  [TestCase("static void G(ref int k) { k = 3; } public static int F(int n) { try { throw new Y(\"a\"); } catch (X e) { G(ref e.V); return e.V; } }", "a reference to a field of an exception", TestName = "refused: a reference to a field")]
  [TestCase("static X G(int n) => new X(\"a\" + n); public static int F(int n) => throw new Exception(\"b\", G(n));", "an inner exception that is computed", TestName = "refused: a computed inner exception")]
  [TestCase("static X S = new X(\"a\"); public static int F(int n) => S.V;", "a variable of the module that holds an exception", TestName = "refused: an exception of the module")]
  [TestCase("static void G(ref X e) { e = new X(\"q\"); } public static int F(int n) { var e = new X(\"a\"); G(ref e); return e.V; }", "an exception passed by reference", TestName = "refused: an exception by reference")]
  [TestCase("static IEnumerable<int> G(Exception e) { yield return e.Message.Length; } public static int F(int n) { var s = 0; foreach (var k in G(new X(\"a\"))) s += k; return s; }", "an exception passed to a function that runs later", TestName = "refused: an iterator over an exception")]
  [TestCase("public static int F(List<X> l) => l.Count;", "a container of exceptions", TestName = "refused: a parameter that is a list")]
  [TestCase("public interface I { } public class M : Exception, I { public M() : base(\"b\") { } } public static int F(int n) => throw new M();", "an exception class with an interface", TestName = "refused: an interface")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Exception e) { return e.InnerException.Message.Length; } }", "the inner exception of an exception", TestName = "refused: the message of an inner exception")]
  [TestCase("public class M : Exception { public int K; public M(string m, Exception i) : base(m, i) { this.K = 2; } } public static int F(int n) { try { throw new M(\"b\", new X(\"c\")); } catch (M e) { return e.InnerException == null ? 1 : 0; } }", "the inner exception of an exception", TestName = "refused: an inner exception of its own class")]
  [TestCase("public static int F(int n) { var e = new X(\"a\"); for (var i = 0; i < n; ++i) { e.V += i; try { if (i > 1) throw e; } catch (X) { } } return e.V; }", "a write to an exception with two names", TestName = "refused: a change in a loop around the throw")]
  [TestCase("public static int F(int n) { var e = new X(\"a\"); try { if (n > 1) throw e; } catch (X) { } e.V += 3; return e.V; }", "a write to an exception with two names", TestName = "refused: a change behind the throw")]
  [TestCase("static async System.Threading.Tasks.Task<int> G(Exception e) { return await System.Threading.Tasks.Task.FromResult(e.Message.Length); } public static int F(int n) => n;", "an exception passed to a function that runs later", TestName = "refused: an exception passed to an async function")]
  public void WhatACopyWouldChange_IsRefusedByName(string member, string construct)
    => Assert.That(CppEmitter.Check(Module(member), CppProfile.Cpp20).Select(problem => problem.Message), Has.Some.Contain($"'{construct}'"));

  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Y e) { Y k = e; return k.V; } }", TestName = "written: a copy of an exception of a class without one below it")]
  [TestCase("public static int F(int n) { var e = new X(\"a\"); Func<int> f = () => e.V; return f(); }", TestName = "written: a closure over an exception of the function")]
  [TestCase("static X G(int n) => new X(\"a\" + n); public static int F(int n) { throw G(n); }", TestName = "written: a thrown result")]
  [TestCase("public static void F(int n) { try { throw new Y(\"a\"); } catch (X e) { throw e; } }", TestName = "written: the throw of what a handler has caught")]
  [TestCase("public static int F(int n) { try { throw new X(\"a\"); } catch (X e) { e.V++; return e.V; } }", TestName = "written: a stepped field")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch { return 1; } }", TestName = "written: a handler without a variable")]
  [TestCase("public struct P { public int A; } public static int F(P p) { var e = new X(\"a\"); e.V += p.A; try { if (p.A > 1) throw e; } catch (X x) { return x.V; } return 0; }", TestName = "written: a change in front of the throw")]
  [TestCase("public class M : Exception { public int K; public M(string m, Exception i) : base(m, i) { this.K = 2; } } static readonly Func<int, int> T = k => k > 1 ? k : throw new M(\"b\", null); public static int F(int n) => T(n);", TestName = "written: an inner exception in the first value of a static field")]
  [TestCase("static X G(int n) { var e = new X(\"a\" + n); e.V = n; return e; } public static int F(int n) { try { throw G(n); } catch (X e) { return e.V; } }", TestName = "written: a changed copy of what a call returns")]
  [TestCase("public static int F(int n) { try { throw new Y(\"a\"); } catch (Exception e) { if (n > 1) throw (Y)(X)e; return 1; } }", TestName = "written: a narrowed exception thrown on")]
  public void WhatACopyDoesNotChange_IsWritten(string member) => Assert.That(CppEmitter.Check(Module(member), CppProfile.Cpp20), Is.Empty);

  [Test]
  public void TheMessageOfAWideModule_IsReadAsUtf16() {
    var written = Written(Module("public static int F(int n) { try { throw new X(\"\\u2603\" + n); } catch (X e) { return e.Message[0]; } }"));
    Assert.That(written, Does.Contain("(e.what())").And.Not.Contain("std::string(e.what())"));
  }

  /// <summary>An optional that is given a new exception holds the only one; what it holds is no exception to work with.</summary>
  [TestCase(false, null, TestName = "an optional of a new exception is written")]
  [TestCase(true, "a choice or a computation of an exception", TestName = "refused: the message of what an optional holds")]
  public void AnOptional_HoldsANewException(bool isRead, string? construct) {
    var made = new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [new IrStrConst("a")]);
    var held = new IrLocal("held", IrType.Optional(made.Type));
    IrExpr answer = isRead ? new IrFieldLoad(new IrUnwrap(new IrLocalRef(held)), IrExceptionClass.Message) : new IrStrConst("b");
    var module = new IrModule("M", [new IrFunction("F", true, IrType.String, [], [held], new IrBlock([new IrDeclare(held, new IrSome(made)), new IrReturn(answer)]))]);
    var problems = CppEmitter.Check(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20).Select(problem => problem.Message).ToList();
    if (construct is null)
      Assert.That(problems, Is.Empty);
    else
      Assert.That(problems, Has.Some.Contain($"'{construct}'"));
  }

  private const string Program = """
    using System;
    public sealed class Named : Exception { public int Id; public Named(int id) { this.Id = id; } }
    public sealed class Plain : Exception { public Plain() { } public Plain(string m) : base(m) { } }
    public static class Faults {
      private class Above : Exception { public int Code = 5; public string Tag; public Above(string m, int code) : base("x: " + m) { this.Code += code; this.Tag = "t" + code; } public Above(int code) : this("own", code) { this.Tag = this.Message; } }
      private class Below : Above { public int Extra { get; } public Below(string m) : base(m, 9) { this.Extra = this.Code * 2; } }
      private sealed class Last : Below { public long Wide; public double Real; public Last(long wide) : base("last") { this.Wide = wide; this.Real = wide / 2.0; } }
      private sealed class Arg : ArgumentException { public readonly int Pos; public Arg(string m, int pos, Exception inner) : base(m, inner) { this.Pos = pos; } public Arg(int pos) { this.Pos = pos; } }
      private class Root : Exception { public Root(string m) : base(m) { } }
      private sealed class Leaf : Root { public Leaf(string m) : base(m) { } }
      private sealed class What : Exception { public int what; public int What1; public What(int w) : base("w") { this.what = w; this.What1 = w + 1; } }
      private static int Sum(string s) { var r = 0; foreach (var c in s) r = r * 31 % 100003 + c; return r; }
      private static void Fail(int n) { switch (n % 6) { case 0: throw new Above("a", n); case 1: throw new Below("b"); case 2: throw new Last(n); case 3: throw new Arg("arg", n, null); case 4: throw new Leaf("leaf"); default: throw new Exception("plain"); } }
      private static int Look(Exception e) => e.Message.Length * 10 + (e is Above ? ((Above)e).Code : -1);
      private static int LookAbove(Above e) => e.Code * 3 + (e is Last ? 1 : 0) + e.Tag.Length;
      private static Below Made(int n) { var e = new Below("m" + n); e.Code = n; return e; }
      public static int Clauses(int n) { try { Fail(n); return 0; } catch (Last e) { return (int)e.Wide + (int)(e.Real * 2) + e.Extra + e.Code; } catch (Below e) { return e.Extra * 100 + e.Code; } catch (Above e) { return e.Code * 1000 + e.Tag.Length; } catch (Arg e) { return e.Pos + 50000; } catch (Root e) { return e.Message.Length; } catch (Exception e) { return -e.Message.Length; } }
      public static int ByBase(int n) { try { Fail(n); return 0; } catch (Above e) { return Look(e) * 100 + LookAbove(e); } catch (Exception e) { return Look(e); } }
      public static int Tests(int n) { try { Fail(n); return 0; } catch (Exception e) { return (e is Above ? 1 : 0) + (e is Below ? 2 : 0) + (e is Last ? 4 : 0) + (e is Arg ? 8 : 0) + (e is Root ? 16 : 0) + (e is Leaf ? 32 : 0) + (e is Exception ? 64 : 0); } }
      public static int Again(int n) { var log = 1; try { try { Fail(n); } catch (Above e) { e.Code += 7; log = 2; throw; } catch (Exception) { log = 3; throw; } } catch (Below e) { return e.Code * 10 + log; } catch (Above e) { return e.Code * 100 + log; } catch (Exception e) { return e.Message.Length * 1000 + log; } return log; }
      public static int Messages(int n) { try { if (n == 1) throw new Named(4); if (n == 2) throw new Plain(); if (n == 3) throw new Arg(3); if (n == 5) throw new Plain("p"); throw new Above(n); } catch (Above e) { return Sum(e.Tag) + e.Code; } catch (Named e) { return Sum(e.Message) + e.Id; } catch (Exception e) { return Sum(e.Message); } }
      public static int Kept(int n) { var e = new Above("k", n); e.Code *= 3; e.Tag += "!"; var c = e.Code; try { throw e; } catch (Above x) { return x.Code * 10 + x.Tag.Length + (c == x.Code ? 1 : 0); } }
      public static int Returned(int n) { var e = Made(n); try { throw Made(n + 1); } catch (Below x) { return x.Code * 100 + e.Code + x.Message.Length; } }
      public static int Wrong(int n) { try { Fail(n); return 0; } catch (Exception e) { try { return ((Below)e).Extra; } catch (InvalidCastException) { return -n; } } }
      public static int Nested(int n) { try { try { Fail(n); } catch (Above e) { try { Fail(n + 1); } catch (Above x) { return e.Code * 100 + x.Code; } } } catch (Exception e) { return Look(e); } return -5; }
      public static int Loop(int n) { var s = 0; for (var i = 0; i < n + 3; ++i) { var e = new Above("l", i); e.Code += i; var c = e.Code; try { if (i % 2 == 0) throw e; s += c; } catch (Above x) { s += x.Code * 10; } } return s; }
      public static int Finally(int n) { var s = 0; try { try { Fail(n); } finally { s += 7; } } catch (Below e) { s += e.Extra; } catch (Exception e) { s += e.Message.Length * 100; } return s; }
      public static int Names(int n) { try { throw new What(n); } catch (What e) { return e.what * 10 + e.What1 + e.Message.Length; } }
      public static int Expression(int n) { try { return n > 2 ? n : throw new Above("e", n); } catch (Above e) { return e.Code + 100; } }
      public static int Wrapped(int n) { try { try { Fail(n); return 0; } catch (Exception e) { throw new Arg("w" + e.Message, n, e); } } catch (Arg e) { return e.Pos * 100 + e.Message.Length; } }
    }
    """;

  private static readonly int[] _numbers = [1, 2, 3, 5, 6, 10];

  /// <summary>What .NET 10 gives for the functions of the program and <see cref="_numbers"/>.</summary>
  private const string DotNet = """
    Clauses: 2814 46 50003 -5 11002 4
    ByBase: 5444 8445 29 49 5135 39
    Tests: 67 71 72 64 65 112
    Again: 212 212 3003 5003 1802 4003
    Messages: 21243 54888 63394 112 21431 21435
    Kept: 184 214 244 304 334 455
    Returned: 206 307 408 610 711 1116
    Wrong: 28 28 -3 -5 -6 -10
    Nested: 1414 29 29 49 1114 39
    Loop: 158 288 303 492 702 1292
    Finally: 35 35 307 507 407 407
    Names: 13 24 35 57 68 112
    Expression: 106 107 3 5 6 10
    Wrapped: 105 208 304 506 605 1005
    """;

  /// <summary>Every function by the interpreter and by C++: handlers, tests, casts, messages, changed, rethrown and returned exceptions.</summary>
  [Test, Category("Slow")]
  public void EveryException_GivesTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "faults", DotNet, _numbers, standard);

  /// <summary>The errors of JavaScript with a message and a field beyond Latin-1, whose strings are wide; the values are node's.</summary>
  [Test, Category("Slow")]
  public void AnErrorOfJavaScript_GivesTheValuesOfNode([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var result = JavaScriptFrontend.Import("errors.mjs", """
      class Fault extends Error { constructor(m, code) { super("x: " + m); this.code = code; } }
      class Deep extends Fault { constructor(code) { super("deep\u2603", code * 2); this.note = "n\u2603"; } }
      class Bare extends Error { }
      class Under extends Bare { }
      /** @param {Deep} e @returns {number} */
      function deep(e) { return e.note.charCodeAt(1) + e.code; }
      /** @param {Fault} e @returns {number} */
      function plain(e) { return e.code; }
      /** @param {number} n */
      function fail(n) { if (n === 1) throw new Fault("one", 11); if (n === 2) throw new Deep(4); if (n === 3) throw new Under("u"); if (n === 4) throw new Bare(); throw new Error("e"); }
      /** @param {number} n @returns {number} */
      export function kinds(n) { try { fail(n); return 0; } catch (e) { return (e instanceof Error ? 1 : 0) + (e instanceof Fault ? 2 : 0) + (e instanceof Deep ? 4 : 0) + (e instanceof Bare ? 8 : 0) + (e instanceof Under ? 16 : 0) + e.message.length * 100; } }
      /** @param {number} n @returns {number} */
      export function fields(n) { try { fail(n); return 0; } catch (e) { if (e instanceof Deep) return deep(e); if (e instanceof Fault) return plain(e); return e.message.length; } }
      """);
    Assert.That(result.Diagnostics, Is.Empty);
    Assert.That(CompileAndRun(Legalize(result.Module!, profile), profile, """
      #include "errors.hpp"
      #include <iostream>

      int main() {
        for (int n = 1; n < 6; ++n)
          std::cout << static_cast<int>(errors::kinds(n)) << ' ' << static_cast<int>(errors::fields(n).value()) << ' ';
      }
      """), Is.EqualTo("603 11 807 9739 125 1 9 0 101 1 "));
  }

}
