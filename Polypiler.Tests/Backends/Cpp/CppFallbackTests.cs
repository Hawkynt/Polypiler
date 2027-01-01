using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The fallback of a missing value (#3581): <c>value_or</c> for a constant and a number a variable holds, a choice for
/// any other one, and a lambda only where the value would be evaluated twice.
/// </summary>
[TestFixture]
public sealed class CppFallbackTests {

  private const string Program = """
    using System;
    public class Sized { public int? Size; public bool? Flag; public double? Ratio; }
    public struct Pair { public int A; public int B; public Pair(int a, int b) { this.A = a; this.B = b; } }
    public static class C {
      static int _c;
      static int Next() { _c = _c + 1; return _c; }
      static int? Maybe(int n) { _c = _c + 10; int? r = null; if (n > 1) r = n; return r; }
      static int Of(Sized s, int n) { return s.Size ?? n; }
      public static int Constants(int n) { var s = new Sized(); if (n > 0) { s.Size = 0; s.Flag = false; s.Ratio = 0.5; } byte? b = null; if (n > 1) b = 0; long? l = null; if (n > 2) l = 5000000000; return (s.Size ?? 7) * 1000 + ((s.Flag ?? true) ? 100 : 200) + (int)((s.Ratio ?? 2.5) * 4) + (b ?? 3) + (int)((l ?? 9L) % 7); }
      public static int Calls(int n) { _c = 0; int r = Maybe(n) ?? 5; r = r * 10 + (Maybe(n) ?? Next()); int? k = null; if (n > 2) k = n; r = r * 10 + (k ?? Next()); return r * 100 + _c; }
      public static int Missing(int n) { Sized? s = null; if (n > 1) s = new Sized(); try { return Of(s!, n); } catch (NullReferenceException) { return 77; } }
      public static int Chain(int n) { int? a = null; int? b = null; if (n > 1) b = n; if (n > 2) a = 40; int? c = a ?? b; return (c ?? -1) * 10 + (a ?? b ?? 6); }
      public static int Pairs(int n) { Pair? p = null; if (n > 1) p = new Pair(n, 2); var q = p ?? new Pair(8, 9); var o = new Pair(3, 4); o = p ?? o; return q.A * 1000 + q.B * 100 + o.A * 10 + o.B; }
      public static int Throws(int n) { int? k = null; if (n > 1) k = n; try { return k ?? throw new InvalidOperationException(); } catch (InvalidOperationException) { return 66; } }
    }
    """;

  private static string Emitted(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [TestCase("s.size.value_or(7)", TestName = "a constant beside a field")]
  [TestCase("s.flag.value_or(true)", TestName = "a constant truth value")]
  [TestCase("b.value_or(static_cast<std::uint8_t>(3u))", TestName = "a constant byte")]
  [TestCase("r = maybe(n).value_or(5);", TestName = "a constant beside a call")]
  [TestCase("return ply_nonnull(s)->size.value_or(n);", TestName = "a variable beside a field of an object that may be null")]
  [TestCase("(k.has_value() ? *k : next())", TestName = "a call beside a variable")]
  [TestCase("[&]() { auto ply_opt = maybe(n); return ply_opt.has_value() ? *ply_opt : next(); }()", TestName = "a call beside a call")]
  [TestCase("c = a.has_value() ? a : b;", TestName = "a fallback that may be missing")]
  [TestCase("q = p.has_value() ? *p : Pair{8, 9};", TestName = "a struct")]
  [TestCase("return k.has_value() ? *k : [&]() -> std::int32_t { throw", TestName = "a fallback that throws")]
  public void AFallback_IsWrittenByItsKind(string expected) => Assert.That(Emitted(ImportCSharp(Program)), Does.Contain(expected));

  /// <summary>A choice between a text and a constant for the missing one is the fallback it says (#4906); any other choice stays.</summary>
  [TestCase("s == null ? \"null\" : s", "return s.value_or(\"null\");", TestName = "missing first")]
  [TestCase("s != null ? s : \"\"", "return s.value_or(\"\");", TestName = "the text first")]
  [TestCase("s == null ? \"null\" : t", "!s.has_value() ? ", TestName = "another text")]
  [TestCase("s == null ? t : s", "!s.has_value() ? ", TestName = "a fallback that is no constant")]
  [TestCase("s != null ? \"set\" : s", "s.has_value() ? ", TestName = "the constant where the text is there")]
  [TestCase("G(t) == null ? \"null\" : G(t)", "g(t).has_value() ? ", TestName = "two calls")]
  public void AChoiceOfAConstantForAMissingText_IsAFallback(string value, string expected) {
    var text = Emitted(ImportCSharp("public static class C { static string G(string t) => t == \"a\" ? null : t; public static string H(int n) => F(G(n > 1 ? \"a\" : \"b\"), G(\"c\")); static string F(string s, string t) { if (t == \"x\") t = G(t); return " + value + "; } }"));
    Assert.That(text, expected.Contains("value_or", StringComparison.Ordinal) ? Does.Contain(expected) : Does.Contain(expected).And.Not.Contain("s.value_or("));
  }

  /// <summary>A field is read twice only where that tests nothing, and so is a global.</summary>
  [Test]
  public void AField_IsReadTwiceOnlyInAnObjectThatIsThere() {
    var optional = IrType.Optional(IrType.I32);
    var size = new IrField("Size", optional, false);
    var holder = new IrStructType("Holder", [size]);
    var x = new IrLocal("x", optional) { Mode = IrLocalMode.Ref };
    var (h, g) = (L("h", IrType.Struct(holder)), new IrGlobal("G", optional, new IrNone(optional)));
    var module = new IrModule("M", [
      Function("Field", IrType.I32, [h, _n], new IrReturn(new IrCoalesce(new IrFieldLoad(R(h), size), Sum()))),
      Function("Reference", IrType.I32, [x, _n], new IrReturn(new IrCoalesce(new IrRefLoad(x), Sum()))),
      Function("Global", IrType.I32, [_n], new IrReturn(new IrCoalesce(new IrGlobalRef(g), Sum())))
    ]) { Types = [holder], Globals = [g] };
    var text = Emitted(module);
    Assert.That(text, Does.Contain("h.size.has_value() ? *h.size : ").And.Contain("x.has_value() ? *x : ").And.Match(@"ply_g_g\.has_value\(\) \? \*ply_g_g : ").And.Not.Contain("[&]"));
  }

  /// <summary>A field of the object itself and one of an object of an object, known to be there or not.</summary>
  [TestCase("public class P { public int? Size; public int Next() { return 4; } public int Of() { return this.Size ?? this.Next(); } }", "return this->size.has_value() ? *this->size : this->next();")]
  [TestCase("public class Q { public int? Size; } public class P { public Q Inner = new Q(); public int Next() { return 4; } public int Of() { return this.Inner.Size ?? this.Next(); } }", "[&]() { auto ply_opt = ply_nonnull(this->inner)->size; return ply_opt.has_value() ? *ply_opt : this->next(); }()")]
  [TestCase("public class Q { public int? Size; } public class P { public Q Inner = new Q(); public int More; public int Of() { if (this.Inner == null) return 1; return this.Inner.Size ?? this.More + 1; } }", "return this->inner->size.has_value() ? *this->inner->size : ")]
  public void APlace_IsReadTwiceWhereNothingIsTested(string source, string expected) => Assert.That(Emitted(ImportCSharp(source + " public static class C { public static int F() { return new P().Of(); } }")), Does.Contain(expected));

  /// <summary>A text that may be <c>null</c> itself is made the optional it is; a container a call gives is held.</summary>
  [Test, Category("Slow")]
  public void ATextAndAContainer_AreTheirForms() {
    var (text, list) = (IrType.Optional(IrType.String), IrType.Optional(IrType.List(IrType.I32)));
    var (held, given, other, made) = (L("held", text), L("given", IrType.String), L("other", list), L("made", list));
    IrExpr List(int value) => new IrSome(new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.I32), [I(value)]));
    var module = new IrModule("M", [
      Function("make", false, list, [_n], new IrIf(Bin(IrBinaryOp.Greater, R(_n), I(1)), Block(new IrReturn(List(5))), null), new IrReturn(new IrNone(list))),
      Function("Pick", list, [_n, other], new IrReturn(new IrCoalesce(new IrCall("make", list, [R(_n)]), R(other)))),
      Function("First", IrType.I32, [_n], new IrDeclare(made, new IrCall("Pick", list, [R(_n), List(8)])), new IrReturn(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrUnwrap(R(made)), I(0)]))),
      Function("Text", IrType.Bool, [_n], new IrDeclare(held, new IrNone(text)), new IrDeclare(given, new IrNull(IrType.String)),
        new IrIf(Bin(IrBinaryOp.Greater, R(_n), I(1)), Block(new IrAssign(held, new IrSome(new IrStrConst("a")))), null),
        new IrReturn(new IrIsNull(new IrCoalesce(R(held), R(given)))))
    ]);
    Assert.That(Emitted(module), Does.Contain("[&]() { auto ply_opt = make(n); return ply_opt != nullptr ? ply_opt : other; }()").And.Contain("held.has_value() ? std::optional<std::string>(*held) : given"));
    Assert.That(new[] { 1, 2 }.Select(n => (Eval(module, "First", n), Eval(module, "Text", n))), Is.EqualTo(new[] { ((object?)8, (object?)true), (5, false) }));
    CompileAndRunAllStandards(module, "#include \"m.hpp\"\n#include <iostream>\nint main() { std::cout << m::first(1) << m::text(1) << m::first(2) << m::text(2); }\n", output => Assert.That(output, Is.EqualTo("8150")));
  }

  private static readonly IrLocal _n = L("n", IrType.I32);

  private static IrBinary Sum() => Bin(IrBinaryOp.Add, R(_n), I(1));

  /// <summary>What .NET 10 writes for the program, for 0, 1, 2, 3 and 5.</summary>
  private const string Expected = "7115 73222 77 -4 8934 66 207 73222 77 -4 8934 66 204 24121 2 22 2222 2 204 33320 3 440 3232 3 204 55520 5 440 5252 5";

  private static readonly int[] _numbers = [0, 1, 2, 3, 5];

  private static readonly string[] _functions = ["Constants", "Calls", "Missing", "Chain", "Pairs", "Throws"];

  [Test]
  public void TheInterpreter_GivesWhatDotNetGives() {
    var module = ImportCSharp(Program);
    Assert.That(string.Join(' ', _numbers.SelectMany(n => _functions.Select(name => Convert.ToString(Eval(module, name, n), CultureInfo.InvariantCulture)))), Is.EqualTo(Expected));
  }

  /// <summary>Each profile, with every warning an error and freed or wrong memory an end of the run.</summary>
  [Test, Category("Slow"), Platform(Exclude = "Win", Reason = "MinGW has no AddressSanitizer")]
  public void TheProgram_GivesWhatDotNetGives([Values(0, 1, 2)] int standard) {
    var profile = AllProfiles[standard];
    var calls = string.Concat(_numbers.SelectMany(n => _functions.Select(name => $"  std::cout << c::{name.ToLowerInvariant()}({n}) << ' ';\n")));
    var output = CompileAndRun(Legalize(ImportCSharp(Program), profile), profile, $"#include \"c.hpp\"\n#include <iostream>\nint main() {{\n{calls}}}\n", flags: ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"]);
    Assert.That(output.TrimEnd(), Is.EqualTo(Expected));
  }

}
