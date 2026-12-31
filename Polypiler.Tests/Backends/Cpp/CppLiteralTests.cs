using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A constant string is a literal of C++ where its place is a <c>std::string</c> already (#3464), and names its
/// type where nothing else does.
/// </summary>
[TestFixture]
public sealed class CppLiteralTests {

  private static readonly IrLocal _s = L("s", IrType.String);

  private static string Emitted(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static string Emitted(string source) => Emitted(ImportCSharp(source));

  private static IrExpr Joined(params IrExpr[] parts) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts);

  private static IrExpr Same(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right]);

  private static string Returned(IrExpr value) {
    var source = Emitted(new IrModule("M", [Function("f", value.Type, [_s], new IrReturn(value))]));
    var start = source.LastIndexOf("  return ", StringComparison.Ordinal) + "  return ".Length;
    return source[start..source.IndexOf(";\n", start, StringComparison.Ordinal)];
  }

  private static IrStrConst T(string text) => new(text);

  [TestCase("public static string F() { return \"r\"; }", "  return \"r\";\n")]
  [TestCase("public static string F(int n) { var s = \"a\"; if (n > 0) s = \"b\"; return s; }", "  std::string s = \"a\";\n")]
  [TestCase("public static string F(int n) { var s = \"a\"; if (n > 0) s = \"b\"; return s; }", "    s = \"b\";\n")]
  [TestCase("public static int F() { return G(\"g\"); } static int G(string s) { return s.Length + s.Length; }", "g(\"g\")")]
  [TestCase("public static string F(string[] a) { a[0] = \"e\"; return a[0]; }", ", 0) = \"e\";\n")]
  [TestCase("static string g = \"g\"; public static string F() { g = \"h\"; return g; }", " = \"g\";\n")]
  [TestCase("static string g = \"g\"; public static string F() { g = \"h\"; return g; }", " = \"h\";\n")]
  [TestCase("public static string[] F() { return new string[] { \"a\", \"b\" }; }", "{\"a\", \"b\"}")]
  [TestCase("public static int F(int n) { if (n < 0) throw new System.ArgumentException(\"below\"); return n; }", "(\"below\")")]
  public void AConstantString_InAPlaceForAString_IsALiteral(string members, string expected) {
    var source = Emitted("public static class C { " + members + " }");
    Assert.That(source, Does.Contain(expected));
    Assert.That(source, Does.Not.Contain("std::string(\""));
  }

  [Test]
  public void AConstantString_InAFieldAndForAMethod_IsALiteral() {
    var source = Emitted(JavaScriptFrontend.Import("m.js", "class P { constructor() { this.name = 'n'; } /** @param {string} s */ of(s) { return s.length + this.name.length; } } export function f() { const p = new P(); p.name = 'm'; return p.of('o'); }").Module!);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("  this->name = \"n\";\n"));
      Assert.That(source, Does.Contain("->name = \"m\";\n"));
      Assert.That(source, Does.Contain("(\"o\")"));
      Assert.That(source, Does.Not.Contain("std::string(\""));
    });
  }

  [Test]
  public void ConstantsOfTheModuleAndMessagesOfExceptions_AreLiterals() {
    var files = CppEmitter.Emit(Legalize(ImportCSharp("public class Own : System.Exception { public Own() { } public Own(string m) : base(m) { } } public static class C { const string K = \"konst\"; static readonly string[] T = { \"one\", \"two\" }; public static int F(int n) { if (n > 5) throw new Own(); if (n > 4) throw new Own(K + n); return K.Length + T[n].Length; } }"), CppProfile.Cpp20));
    var text = string.Concat(files.Select(file => file.Content));
    var constant = IrModuleConst.OfStrings("K", IrType.String, ["konst"]);
    var named = Emitted(new IrModule("M", [Function("f", IrType.String, [_s], new IrReturn(Joined(R(_s), new IrConstRef(constant))))]) { Constants = [constant] });
    Assert.Multiple(() => {
      Assert.That(named, Does.Contain("const std::string ply_c_k = \"konst\";\n"));
      Assert.That(text, Does.Contain(" = {\"one\", \"two\"};\n"));
      Assert.That(text, Does.Contain("throw Own(\"Exception of type 'Own' was thrown.\");"));
      Assert.That(text, Does.Contain("throw Own(\"konst\" + std::to_string(n));"));
      Assert.That(text, Does.Contain("Own() : std::runtime_error(\"Exception of type 'Own' was thrown.\") {}"));
    });
  }

  [Test]
  public void APlaceThatMayBeNullAndAStaticField_AreGivenLiterals() {
    var source = Emitted(JavaScriptFrontend.Import("m.js", "class A { static kind = 'kind'; } export function f(n) { n = n | 0; const a = [null, 'a']; a[0] = n > 0 ? 'xyz' : null; if (n > 1) a[1] = 'b'; return (a[0] === null ? 50 : a[0].length) + A.kind.length; }").Module!);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain(" = \"kind\";\n"));
      Assert.That(source, Does.Contain("{std::optional<std::string>(), \"a\"}"));
      Assert.That(source, Does.Contain("std::optional<std::string>(\"xyz\") : std::optional<std::string>()"));
      Assert.That(source, Does.Contain(", 1) = \"b\";\n"));
    });
  }

  [Test]
  public void AConcatenation_NamesTheTypeOnceWhereItBeginsWithTwoConstants() => Assert.Multiple(() => {
    Assert.That(Returned(Joined(T("a"), R(_s))), Is.EqualTo("\"a\" + s"));
    Assert.That(Returned(Joined(R(_s), T("b"))), Is.EqualTo("s + \"b\""));
    Assert.That(Returned(Joined(T("a"), R(_s), T("b"))), Is.EqualTo("\"a\" + s + \"b\""));
    Assert.That(Returned(Joined(T("a"), T("b"))), Is.EqualTo("std::string(\"a\") + \"b\""));
    Assert.That(Returned(Joined(T("a"), T("b"), R(_s), T("c"))), Is.EqualTo("std::string(\"a\") + \"b\" + s + \"c\""));
    Assert.That(Returned(Joined(R(_s), Joined(T("a"), T("b")))), Is.EqualTo("s + (std::string(\"a\") + \"b\")"));
  });

  [Test]
  public void AComparison_NamesTheTypeOnceWhereBothSidesAreConstants() => Assert.Multiple(() => {
    Assert.That(Returned(Same(R(_s), T("b"))), Is.EqualTo("s == \"b\""));
    Assert.That(Returned(Same(T("a"), R(_s))), Is.EqualTo("\"a\" == s"));
    Assert.That(Returned(Same(T("a"), T("b"))), Is.EqualTo("std::string(\"a\") == \"b\""));
  });

  [TestCase("\0", "std::string(\"\\000\", 1)")]
  [TestCase("a\0b", "std::string(\"a\\000b\", 3)")]
  [TestCase("ab\0", "std::string(\"ab\\000\", 3)")]
  [TestCase("", "\"\"")]
  [TestCase("a\"\\\u00ff", "\"a\\\"\\\\\\377\"")]
  public void OnlyAStringWithANul_KeepsItsLength(string text, string expected) => Assert.Multiple(() => {
    Assert.That(Returned(T(text)), Is.EqualTo(expected));
    Assert.That(Returned(Joined(R(_s), T(text))), Is.EqualTo("s + " + expected));
    Assert.That(Returned(Same(R(_s), T(text))), Is.EqualTo("s == " + expected));
  });

  [Test]
  public void AnArgumentOfAConstructor_KeepsItsType()
    => Assert.That(Emitted("public class P { public int N; public P(bool b) { this.N = b ? 1 : 2; } public P(string s) { this.N = s.Length + 10; } } public static class C { public static int F() { return new P(\"abc\").N; } }"), Does.Contain("(std::string(\"abc\"))"));

  [Test]
  public void AnArgumentOfAFunctionValue_IsTheLiteral()
    => Assert.That(Emitted("public static class C { public static int F(int n) { System.Func<string, int> g = s => s.Length + n; return g(\"abc\"); } }"), Does.Contain("return ply_nonnull_fn(g)(\"abc\");"));

  [Test, Category("Slow")]
  public void TheOutputOfAProgram_HasTheLineEndsOfEveryPlatform()
    => Assert.That(CompileAndRun(Legalize(ImportCSharp("public static class C { public static int F() { return 1; } }"), CppProfile.Cpp20), CppProfile.Cpp20, """
      #include "c.hpp"
      #include <iostream>
      #ifdef _WIN32
      #define LINE_END "\n"
      #else
      #define LINE_END "\r\n"
      #endif
      int main() { std::cout << c::f() << LINE_END << 2 << LINE_END; }
      """), Is.EqualTo("1\n2\n"));

  [Test, Category("Slow")]
  public void TheProgram_GivesWhatDotNetGives() {
    var module = ImportCSharp("""
      using System;
      using System.Collections.Generic;
      public class P {
        public int N;
        public P(bool b) { this.N = b ? 1 : 2; }
        public P(string s) { this.N = s.Length + 10; }
        public int Of(string s) { return s.Length + this.N; }
      }
      public static class C {
        static int Length(string s) { return s.Length + s.Length; }
        static string Maybe(int n) { return n > 0 ? "some" : "none"; }
        static int Checked(int n) { if (n < 0) throw new ArgumentException("below zero"); if (n == 0) throw new InvalidOperationException(); return n; }
        public static string F(int n) {
          var two = new string[] { "first", "second" };
          var list = new List<string> { "x", "yy" };
          var s = "0123456789abcde";
          if (n > 0) s = "0123456789abcdef";
          two[0] = "stored";
          var text = "<" + s + ">" + two[0] + two[1] + list[0] + list[1] + list.Count;
          text += new P("abc").N + new P(true).N + new P("abc").Of("argument") + Length("") + Length("a\0b");
          text += (s == "0123456789abcdef" ? "same" : "other") + ("0123456789abcde" == s ? "same" : "other") + (Maybe(n) == "some" ? "some" : "none");
          try { Checked(n - 1); } catch (ArgumentException) { text += "argument"; } catch (InvalidOperationException) { text += "invalid"; }
          return text + "\"\\";
        }
      }
      """);
    CompileAndRunAllStandards(module, """
      #include "c.hpp"
      #include <iostream>
      int main() { std::cout << c::f(0) << '\n' << c::f(1) << '\n' << c::f(2); }
      """, output => Assert.That(output, Is.EqualTo("""
      <0123456789abcde>storedsecondxyy241othersamenoneargument"\
      <0123456789abcdef>storedsecondxyy241sameothersomeinvalid"\
      <0123456789abcdef>storedsecondxyy241sameothersome"\
      """.ReplaceLineEndings("\n"))));
  }

}
