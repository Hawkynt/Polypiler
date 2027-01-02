using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>The clause C++ selects for an exception of the library and behind a filter (#4139).</summary>
[TestFixture]
public sealed class CppExceptionClauseTests {

  private const string Traps = "public class X : Exception { public int V = 3; public X(string m) : base(m) { } } public class Y : X { public Y() : base(\"y\") { } } static void T(int n) { if (n == 1) throw new ArgumentException(\"a\"); if (n == 2) throw new Y(); }";

  private static IrModule Module(string members) => ImportCSharp($"using System; using System.Collections.Generic; public static class C {{ {Traps} {members} }}");

  private static string Written(string members, string extension = ".cpp") {
    var profile = CppProfile.Cpp20;
    return CppEmitter.Emit(Legalize(Module(members), profile), profile).Single(file => file.Path.EndsWith(extension, StringComparison.Ordinal)).Content;
  }

  /// <summary>Equivalence classes: a library class std has no class of its own for is one of the module where a clause, a test or a cast asks for it.</summary>
  [TestCase("IndexOutOfRangeException", "std::out_of_range")]
  [TestCase("KeyNotFoundException", "std::out_of_range")]
  [TestCase("ArgumentOutOfRangeException", "std::out_of_range")]
  [TestCase("ArgumentException", "std::invalid_argument")]
  [TestCase("FormatException", "std::invalid_argument")]
  [TestCase("InvalidOperationException", "std::logic_error")]
  [TestCase("NotSupportedException", "std::runtime_error")]
  [TestCase("NullReferenceException", "std::runtime_error")]
  [TestCase("ArithmeticException", "std::runtime_error")]
  public void AClassThatIsAskedFor_IsOneOfTheModule(string name, string above) {
    var declared = $"class {name} : public {above} {{\npublic:\n  using {above}::{above[5..]};\n}};";
    Assert.That(Written($"public static int F(int n) {{ try {{ T(n); return 0; }} catch ({name}) {{ return 1; }} }}", ".hpp"), Does.Contain(declared));
    Assert.That(Written($"public static int F(int n) {{ try {{ T(n); return 0; }} catch (Exception e) {{ return e is {name} ? 1 : 2; }} }}", ".hpp"), Does.Contain(declared));
    Assert.That(Written($"public static int F(int n) {{ try {{ T(n); return 0; }} catch (Exception e) {{ return (({name})e).Message.Length; }} }}", ".hpp"), Does.Contain(declared));
    Assert.That(Written($"public static int F(int n) => n > 1 ? n : throw new {name}();", ".hpp"), Does.Not.Contain("class " + name));
    Assert.That(Written($"public static int F(int n) {{ try {{ throw new {name}(); }} catch ({name}) {{ return n; }} }}"), Does.Contain($"throw {name}(\""));
  }

  /// <summary>The classes std tells apart itself stay those of std.</summary>
  [TestCase("OverflowException", "std::overflow_error")]
  [TestCase("DivideByZeroException", "std::domain_error")]
  [TestCase("InvalidCastException", "std::bad_cast")]
  [TestCase("Exception", "std::exception")]
  public void AClassOfStd_IsCaughtAsItIs(string name, string expected) {
    var body = $"public static int F(int n) {{ try {{ T(n); return 0; }} catch ({name}) {{ return 1; }} }}";
    Assert.That(Written(body), Does.Contain($"}} catch (const {expected}&) {{"));
    Assert.That(Written(body, ".hpp"), Does.Not.Contain("class " + name));
  }

  [TestCase("public static int F(int n) { try { T(n); return 0; } catch (ArithmeticException) { return 1; } }", "if (!(dynamic_cast<const ArithmeticException*>(&ply_caught1) != nullptr || dynamic_cast<const std::domain_error*>(&ply_caught1) != nullptr || dynamic_cast<const std::overflow_error*>(&ply_caught1) != nullptr)) throw;", TestName = "the only clause of a class with others below it")]
  [TestCase("public static int F(int n) { try { T(n); return 0; } catch (Y e) when (n > 1) { return e.V; } catch (X e) { return e.V; } }", "if (const auto* e = dynamic_cast<const Y*>(&ply_caught1); e != nullptr && (n > 1)) {", TestName = "a filter in front of a clause for the same exception")]
  [TestCase("public static int F(int n) { try { T(n); return 0; } catch (Y e) when (n > 1) { return e.V; } catch (X e) { return e.V; } }", " else {\n      throw;\n    }", TestName = "what no clause takes is thrown on")]
  [TestCase("public static int F(int n) { try { T(n); return 0; } catch (Y e) when (n > 1) { e.V = 4; return e.V; } catch (Exception) { return 2; } }", "if (auto* e = dynamic_cast<Y*>(&ply_caught1); e != nullptr && (n > 1)) {\n      e->v = 4;", TestName = "a clause that changes its exception")]
  [TestCase("public static int F(int n) { try { T(n); return 0; } catch (Y) when (n > 1) { return 1; } catch (FormatException) { return 2; } }", "} catch (const Y&) {\n    if (!(n > 1)) throw;", TestName = "a filter in front of a clause for other exceptions")]
  [TestCase("public static int F(int n) { try { T(n); return 0; } catch (Y) { return 1; } catch (ArgumentException) { return 2; } catch (Exception) { return 3; } }", "  } catch (const Y&) {\n    return 1;\n  } catch (const std::exception& ply_caught1) {", TestName = "a clause in front of the ones that are selected")]
  [TestCase("static int G(ArgumentException e) => e.Message.Length; public static int F(int n) { try { T(n); return 0; } catch (ArgumentException e) { return G(e); } }", "g(const std::exception& e) {", TestName = "a parameter of a class with others below it")]
  [TestCase("public static int F(int n) { try { T(n); return 0; } catch (Exception e) { return ((ArgumentException)e).Message.Length; } }", " ? e : throw std::bad_cast())", TestName = "a cast to a class with others below it")]
  [TestCase("public static int F(int n) { try { return new List<int>()[n]; } catch (ArgumentOutOfRangeException) { return -1; } }", "ply_item(", TestName = "an element of a list")]
  [TestCase("public static int F(int n) { try { return (new int[3])[n]; } catch (ArgumentOutOfRangeException) { return -1; } }", "ply_at(", TestName = "an element of an array")]
  [TestCase("public static int F(List<int> l, int n) { var m = new List<int>(); try { for (int i = n; i > 0; i--) { m.Add(l[2]); l.RemoveAt(2); } return 0; } catch (ArgumentOutOfRangeException) { return m.Count; } }", "into.push_back(ply_item(list, index));", TestName = "elements taken out of a list")]
  [TestCase("public static int F(List<int> l, int n) { var m = new List<int>(); try { for (int i = 0; i < n; i++) m.Add(l[i]); return 0; } catch (IndexOutOfRangeException) { return m.Count; } }", "ply_append_items(m, l, 0, n);", TestName = "elements of a list appended")]
  [TestCase("public static int F(int[] l, int n) { var m = new List<int>(); try { for (int i = 0; i < n; i++) m.Add(l[i]); return 0; } catch (IndexOutOfRangeException) { return m.Count; } }", "ply_append(m, l, 0, n);", TestName = "elements of an array appended")]
  [TestCase("public static int F(int n) { try { return new List<int>()[n]; } catch (FormatException) { return -1; } }", "ply_at(", TestName = "an element of a list where nobody asks")]
  [TestCase("public enum K { A, B } public static int F(string s) { try { return (int)Enum.Parse<K>(s); } catch (ArgumentException) { return -1; } }", "throw ArgumentException(\"unknown enum member\");", TestName = "a name that is no member")]
  public void TheClauseOfTheSource_IsSelected(string member, string expected) => Assert.That(Written(member), Does.Contain(expected));

  /// <summary>A type of the module keeps its name.</summary>
  [Test]
  public void AClassOfTheModule_KeepsItsName() {
    var header = Written("public class FormatException : Exception { } public static int F(int n) { try { T(n); return 0; } catch (System.FormatException) { return 1; } catch (FormatException) { return 2; } }", ".hpp");
    Assert.That(header, Does.Contain("class FormatException : public std::runtime_error {").And.Contain("class FormatException_2 : public std::invalid_argument {"));
  }

  /// <summary>Every throw of every helper has its library class; a helper that is new names one or this fails.</summary>
  [Test]
  public void EveryThrowOfAHelper_HasAClass() {
    var thrown = CppHelpers.Order.SelectMany(helper => Regex.Matches(CppHelpers.Get(helper).Code, """throw (?!std::bad_cast\(\))([^;]*);""").Select(match => (Helper: helper, Text: match.Groups[1].Value))).ToList();
    Assert.That(thrown, Has.Count.GreaterThan(50));
    Assert.Multiple(() => {
      foreach (var (helper, text) in thrown) {
        var parts = Regex.Match(text, """^std::(\w+)\("([^"]*)"\)$""");
        Assert.That(parts.Success, Is.True, $"{helper}: {text}");
        Assert.That(() => CppHelpers.Thrown(helper, parts.Groups[1].Value, parts.Groups[2].Value), Throws.Nothing, $"{helper}: {text}");
      }
    });
    Assert.That(() => CppHelpers.Thrown("ply_new", "runtime_error", "another one"), Throws.ArgumentException);
  }

  [TestCase(CppHelpers.ListInsert, "out_of_range", "index out of range", "ArgumentOutOfRangeException")]
  [TestCase(CppHelpers.ListItem, "out_of_range", "index out of range", "ArgumentOutOfRangeException")]
  [TestCase(CppHelpers.ArrayAt, "out_of_range", "index out of range", "IndexOutOfRangeException")]
  [TestCase(CppHelpers.FloatSign, "runtime_error", "NaN has no sign", "ArithmeticException")]
  [TestCase(CppHelpers.ToBytes, "runtime_error", "codec can't encode a character above 255", "IoError")]
  public void AThrowOfAHelper_IsTheOneOfDotNet(string helper, string type, string message, string expected) => Assert.That(CppHelpers.Thrown(helper, type, message).Name, Is.EqualTo(expected));

  private const string Library = """
    using System; using System.Collections.Generic;
    public static class Clauses {
      public class Above : Exception { public int Code; public Above(int c) : base("m" + c) { this.Code = c; } }
      public class Below : Above { public Below(int c) : base(c + 10) { } }
      public class Arg : ArgumentException { public Arg(string m) : base(m) { } }
      public class Rng : ArgumentOutOfRangeException { public Rng() : base("r") { } }
      static void T(int n) {
        int zero = n - n; int[] a = new int[2]; var l = new List<int>(); var d = new Dictionary<int, int>();
        switch (n) {
          case 1: a[0] = 1 / zero; break;
          case 2: a[1] = checked(int.MaxValue + n); break;
          case 3: a[n] = 1; break;
          case 4: l.Add(l[n]); break;
          case 5: l.Insert(n, 1); break;
          case 6: l.RemoveAt(n); break;
          case 7: a[0] = d[n]; break;
          case 8: d.Add(1, 1); d.Add(1, 2); break;
          case 9: a[0] = int.Parse("x"); break;
          case 10: a[0] = Math.Sign(double.NaN * n); break;
          case 11: throw new Exception("e");
          case 12: throw new ArgumentException("a");
          case 13: throw new ArgumentOutOfRangeException();
          case 14: throw new InvalidOperationException("i");
          case 15: throw new NotSupportedException("n");
          case 16: throw new FormatException("f");
          case 17: throw new ArithmeticException("h");
          case 18: throw new OverflowException("o");
          case 19: throw new KeyNotFoundException("k");
          case 20: throw new NullReferenceException("u");
          case 21: throw new InvalidCastException("c");
          case 22: throw new Above(n);
          case 23: throw new Below(n);
          case 24: throw new Arg("g");
          case 25: throw new Rng();
          case 26: { int? q = null; if (n < 0) q = 3; a[0] = q.Value; break; }
          case 27: { ReadOnlySpan<int> s = a; a[0] = s.Slice(n).Length; break; }
          case 28: { int[] o = null; if (n < 0) o = a; a[0] = o[0]; break; }
          case 29: throw new IndexOutOfRangeException("x");
          case 30: { var m = new List<int>(); for (int i = 0; i < n; i++) m.Add(l[i]); break; }
          case 31: { var m = new List<int>(); for (int i = 0; i < n; i++) m.Add(a[i]); break; }
          default: break;
        }
      }
      public static int F(int n) { try { return 10 / n; } catch (ArithmeticException) { return -1; } }
      public static int G(int n) { try { if (n == 0) throw new ArgumentException("a"); return 1; } catch (InvalidOperationException) { return -1; } catch (ArgumentException) { return -2; } }
      public static int H(int n) { try { if (n == 0) throw new ArgumentException("a"); return 1; } catch (ArgumentException e) when (e.Message == "b") { return -1; } catch (Exception) { return -2; } }
      public static int All(int n) { try { T(n); return 0; } catch (ArgumentOutOfRangeException) { return 1; } catch (ArgumentException) { return 2; } catch (IndexOutOfRangeException) { return 3; } catch (KeyNotFoundException) { return 4; } catch (FormatException) { return 5; } catch (DivideByZeroException) { return 6; } catch (OverflowException) { return 7; } catch (ArithmeticException) { return 8; } catch (InvalidOperationException) { return 9; } catch (NotSupportedException) { return 10; } catch (NullReferenceException) { return 11; } catch (InvalidCastException) { return 12; } catch (Below e) { return e.Code; } catch (Above e) { return e.Code * 2; } catch (Exception e) { return 1000 + e.Message.Length; } }
      public static int Arith(int n) { try { T(n); return 0; } catch (ArithmeticException e) when (n != 2) { return e is DivideByZeroException ? 1 : e is OverflowException ? 2 : 3; } catch (Exception e) { return e is ArithmeticException ? 4 : 5; } }
      public static int Args(int n) { try { T(n); return 0; } catch (ArgumentException e) { return e is ArgumentOutOfRangeException ? 1 : 2; } catch (Above e) when (e.Code > 25) { e.Code += 1; return e.Code; } catch (Below e) { return 100 + e.Code; } catch (InvalidOperationException) { return 3; } catch (Exception) { return 4; } }
      public static int Invalid(int n) { try { try { T(n); return 0; } catch (InvalidOperationException) { return 1; } } catch (Exception) { return 2; } }
      public static int Filters(int n) { try { try { T(n); return 0; } catch (Below e) when (e.Code == 1) { return 1; } catch (Above e) when (e.Code == 22) { return 2; } catch (Arg) { return 3; } catch (Above e) { if (e.Code > 30) throw; return 4; } } catch (Exception e) { return e is Below ? 5 : 6; } finally { n++; } }
      public static int Casts(int n) { try { try { T(n); return 0; } catch (Exception e) { var a = (ArgumentException)e; return a.Message.Length > 0 ? 1 : 2; } } catch (InvalidCastException) { return 3; } }
      public static int Index(int n) { try { try { T(n); return 0; } catch (IndexOutOfRangeException) { return 1; } } catch (Exception) { return 2; } }
      static int Look(ArgumentException e) => e is ArgumentOutOfRangeException ? 1 : 2;
      public static int Pass(int n) { try { T(n); return 0; } catch (ArgumentException e) { return Look(e); } catch (Exception) { return 3; } }
    }
    """;

  /// <summary>What .NET 10 gives for the functions of the program and 0 to 31, each number another exception.</summary>
  private const string LibraryValues = """
    F: -1 10 5 3 2 2 1 1 1 1 1 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0
    G: -2 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1
    H: -2 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1
    All: 0 6 7 3 1 1 1 4 2 5 8 1001 2 1 9 10 5 8 7 4 11 12 44 33 2 1 9 1 11 3 1 3
    Arith: 0 1 4 5 5 5 5 5 5 5 3 5 5 5 5 5 5 3 2 5 5 5 5 5 5 5 5 5 5 5 5 5
    Args: 0 4 4 4 1 1 1 4 2 4 4 4 2 1 3 4 4 4 4 4 4 4 4 34 2 1 3 1 4 4 1 4
    Invalid: 0 2 2 2 2 2 2 2 2 2 2 2 2 2 1 2 2 2 2 2 2 2 2 2 2 2 1 2 2 2 2 2
    Filters: 0 6 6 6 6 6 6 6 6 6 6 6 6 6 6 6 6 6 6 6 6 6 2 5 3 6 6 6 6 6 6 6
    Casts: 0 3 3 3 1 1 1 3 1 3 3 3 1 1 3 3 3 3 3 3 3 3 3 3 1 1 3 1 3 3 1 3
    Index: 0 2 2 1 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 1 2 1
    Pass: 0 3 3 3 1 1 1 3 2 3 3 3 2 1 3 3 3 3 3 3 3 3 3 3 2 1 3 1 3 3 1 3
    """;

  private const string Behind = """
    using System; using System.Collections.Generic;
    public static class Filters {
      public class FormatException : Exception { public int V; public FormatException(int v) : base("own" + v) { this.V = v; } }
      public class Low : FormatException { public Low(int v) : base(v + 1) { } }
      static void T(int n) { if (n == 1) throw new FormatException(n); if (n == 2) throw new Low(n); if (n == 3) throw new System.FormatException("lib"); if (n == 4) throw new ArgumentException("x"); if (n == 5) throw new KeyNotFoundException("y"); if (n == 6) throw new ArgumentOutOfRangeException(); if (n == 7) throw new DivideByZeroException(); if (n == 8) throw new InvalidOperationException("abc"); }
      public static int Names(int n) { try { T(n); return 0; } catch (System.FormatException e) { return e.Message.Length; } catch (Low e) { return 10 + e.V; } catch (FormatException e) { return 20 + e.V; } catch (Exception) { return 9; } }
      public static int Again(int n) { try { try { T(n); return 0; } catch (Low e) when (e.V > 7) { e.V += 5; throw; } catch (FormatException e) { e.V += 9; throw; } catch (ArgumentException e) { if (n == 6) throw; throw new Low(e.Message.Length); } } catch (FormatException e) { return e.V; } catch (Exception e) { return e is ArgumentOutOfRangeException ? 77 : 78; } }
      public static int Nested(int n) { try { T(n); return 0; } catch (ArgumentException e) when (n == 4) { try { T(5); return e.Message.Length; } catch (ArgumentException i) when (i.Message == "q") { return 1; } catch (KeyNotFoundException i) when (i.Message == "y") { return 50 + e.Message.Length; } catch (Exception) { return 3; } } catch (ArgumentException e) { return e is ArgumentOutOfRangeException ? 60 : 61; } catch (Exception e) when (e.Message == "abc") { return 5; } catch (Exception e) { return 6 + (e is KeyNotFoundException ? 1 : 0); } }
      public static int Lists(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5 }; var m = new List<int>(); try { if (n < 10) for (int i = 0; i < n; i++) m.Add(l[i]); else for (int i = 0; i < n - 10; i++) m.Add(a[i]); l[n % 5] = 3; a[n % 3] = 1; return m.Count; } catch (IndexOutOfRangeException) { return 100 + m.Count; } catch (ArgumentOutOfRangeException) { return 200 + m.Count; } }
      static int Deep(int n) { try { T(n); return 1; } finally { if (n == 0) T(8); } }
      public static int Finals(int n) { int s = 0; try { s += Deep(n); } catch (InvalidOperationException) { s += 10; } catch (ArithmeticException) { s += 20; } catch (Exception) when (n > 2) { s += 30; } catch (Exception) { s += 40; } finally { s += 100; } return s; }
      public static int Closed(int n) { Func<int, int> f = k => { try { T(k); return 0; } catch (ArgumentException e) when (e.Message.Length == 1) { return 1; } catch (Exception e) { return 2 + e.Message.Length % 3; } }; return f(n) * 10 + f(n % 4); }
      public static int Name(int n) { try { T(n); return 0; } catch (Exception e) { var k = e; return k is ArithmeticException ? k.Message.Length : k is ArgumentException ? ((ArgumentException)k).Message.Length : -1; } }
    }
    """;

  /// <summary>What .NET 10 gives for the functions of the program and 0 to 31.</summary>
  private const string BehindValues = """
    Names: 0 21 13 3 9 9 9 9 9 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0
    Again: 0 10 12 78 2 78 77 78 78 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0
    Nested: 0 6 6 6 51 7 60 6 5 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0
    Lists: 0 1 102 203 203 203 203 203 203 203 0 101 2 102 102 102 102 102 102 102 102 102 102 102 102 102 102 102 102 102 102 102
    Finals: 110 140 140 130 130 130 130 120 110 101 101 101 101 101 101 101 101 101 101 101 101 101 101 101 101 101 101 101 101 101 101 101
    Closed: 0 33 33 22 10 33 43 32 20 3 3 2 0 3 3 2 0 3 3 2 0 3 3 2 0 3 3 2 0 3 3 2
    Name: 0 -1 -1 -1 1 -1 56 28 -1 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0
    """;

  /// <summary>Every trap and every library class by the interpreter and by C++, in clauses, tests, casts and parameters.</summary>
  [Test, Category("Slow")]
  public void EveryLibraryException_GivesTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Library, "clauses", LibraryValues, [.. Enumerable.Range(0, 32)], standard);

  /// <summary>Filters in front of clauses for the same exceptions, thrown on, nested, in closures and beside a class with a name of the library.</summary>
  [Test, Category("Slow")]
  public void EveryFilter_GivesTheValuesOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Behind, "filters", BehindValues, [.. Enumerable.Range(0, 32)], standard);

}
