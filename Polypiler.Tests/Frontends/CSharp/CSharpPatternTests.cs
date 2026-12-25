using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Constant, relational and combined patterns of <c>is</c>, <c>switch</c> expressions and
/// <c>switch</c> statements (#2991): what the imported module computes against the C# compiler's build
/// of the same source, the shape of the tests, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpPatternTests {

  private static string Snippet(string members, string types = "") => $"using System;\n{types} public static class Snippet {{ {members} }}";

  private static IrModule AgreesWithDotNet(string members, string types, params object[][] calls) {
    var source = Snippet(members, types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var arguments in calls) {
      var call = new PrototypeCall("F", arguments);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static object[][] Ints(params int[] values) => values.Select(value => new object[] { value }).ToArray();

  private static readonly object[][] _around = Ints(int.MinValue, -1, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, int.MaxValue);

  /// <summary>Test design 1 and 2: every pattern kind and their combinations, below, on and above each bound.</summary>
  [TestCase("1"), TestCase("not 1"), TestCase("(1)"), TestCase("not (not 1)"), TestCase("-1"), TestCase("int.MaxValue"), TestCase("Two")]
  [TestCase("> 4"), TestCase(">= 4"), TestCase("< 4"), TestCase("<= 4"), TestCase("not > 4")]
  [TestCase("1 or 2"), TestCase("1 or 3 or 5"), TestCase(">= 1 and <= 4"), TestCase("< 1 or > 4"), TestCase("not (3 or 4)")]
  [TestCase("not 3 and not 4"), TestCase(">= 1 and <= 8 and not 5 or 10"), TestCase("(> 0 and < 3) or (> 5 and < 8)")]
  public void IsPattern_HoldsWhereDotNetSaysSo(string pattern)
    => AgreesWithDotNet($"const int Two = 2; public static bool F(int n) => n is {pattern};", "", _around);

  /// <summary>Test design 3: the ends of every integer type and of char, the constant taking the type of the operand.</summary>
  [TestCase("sbyte"), TestCase("byte"), TestCase("short"), TestCase("ushort"), TestCase("char"), TestCase("int"), TestCase("uint"), TestCase("long"), TestCase("ulong")]
  public void IsPattern_HoldsAtTheEndsOfEveryIntegerType(string type) {
    var small = type == "char" ? "'\\u0007'" : "7";
    AgreesWithDotNet($$"""
      public static int F(long bits) {
        var v = unchecked(({{type}})bits);
        return (v is {{type}}.MinValue ? 1 : 0) + (v is {{type}}.MaxValue ? 2 : 0) + (v is < {{small}} ? 4 : 0) + (v is >= {{small}} and not {{type}}.MaxValue ? 8 : 0)
          + (v is {{type}}.MinValue or {{small}} ? 16 : 0) + (v is > {{type}}.MinValue and < {{type}}.MaxValue ? 32 : 0);
      }
      """, "", [0L], [1L], [6L], [7L], [8L], [-1L], [0x7FL], [0x80L], [0x7FFFL], [0x8000L], [0x7FFFFFFFL], [0x80000000L], [long.MaxValue], [long.MinValue]);
  }

  /// <summary>Test design 3 and 4: floating-point operands, with integer constants, at NaN, the zeros and the infinities.</summary>
  [TestCase("double"), TestCase("float")]
  public void IsPattern_OfAFloat_FollowsItsComparisons(string type) {
    foreach (var pattern in new[] { "0", "1", "not 1", "> 1", "not > 1", "<= 1", "not <= 1", "> 0 and < 2", "not (1 or 2)", $"{type}.PositiveInfinity", "< 0 or 1" })
      AgreesWithDotNet($"public static bool F(double d) => ({type})d is {pattern};", "",
        [double.NaN], [0d], [-0d], [1d], [Math.BitIncrement(1d)], [2d], [-1d], [double.PositiveInfinity], [double.NegativeInfinity], [double.Epsilon]);
  }

  /// <summary>Test design 3: enums of narrow and of wide underlying types, truth values and strings.</summary>
  [TestCase("", "((Kind)n) is Kind.A or Kind.C", "enum Kind : byte { A = 1, B, C = 5 }")]
  [TestCase("", "((Kind)n) is not Kind.B", "enum Kind { A = 1, B, C = 5 }")]
  [TestCase("", "((Kind)n) is >= Kind.B and < Kind.C", "enum Kind : byte { A = 1, B, C = 5 }")]
  [TestCase("", "((Kind)n) is > Kind.A", "enum Kind : long { A = 1, B, C = 5 }")]
  [TestCase("", "((Kind)n) switch { Kind.A => false, 0 => true, _ => true }", "enum Kind { A = 1, B, C = 5 }")]
  [TestCase("", "(n > 3) is true", "")]
  [TestCase("", "(n > 3) is false", "")]
  [TestCase("", "(n > 3) is not true", "")]
  [TestCase("const int Top = 5;", "n is Top", "")]
  [TestCase("const byte Top = 5;", "(n + 1) is Snippet.Top", "")]
  [TestCase("", "((Kind)n) is Kind.C", "enum Kind : byte { A = 1, B, C = 5 }")]
  [TestCase("const bool Yes = true;", "(n > 3) is Yes", "")]
  [TestCase("static string Name(int n) => n > 3 ? \"abc\" : n > 1 ? \"\" : \"Abc\";", "Name(n) is \"abc\"", "")]
  [TestCase("static string Name(int n) => n > 3 ? \"abc\" : n > 1 ? \"\" : \"Abc\";", "Name(n) is not (\"abc\" or \"\")", "")]
  [TestCase("static string Name(int n) => n > 3 ? \"abc\" : n > 1 ? \"\" : \"Abc\";", "Name(n) switch { \"abc\" => false, \"\" => true, _ => n < 0 }", "")]
  public void Pattern_OfAnotherScalar_IsItsEquality(string members, string expression, string types)
    => AgreesWithDotNet($"{members} public static bool F(int n) => {expression};", types, Ints(0, 1, 2, 3, 4, 5, 6));

  /// <summary>Test design 5: the arms of a switch expression, their order, their types and where the expression stands.</summary>
  [TestCase("return n switch { 1 => 10, 2 or 3 => 20, >= 5 and < 8 => 30, _ => 40 };")]
  [TestCase("return n switch { < 5 => 1, >= 5 => 2 };")]
  [TestCase("return n switch { < 5 => 1, 5 => 7, > 5 => 2 };")]
  [TestCase("return n switch { _ => n };")]
  [TestCase("return (n > 2) switch { true => 1, false => 2 };")]
  [TestCase("return n switch { > 3 when n % 2 == 0 => 1, > 3 => 2, _ when n < 0 => 3, _ => 4 };")]
  [TestCase("return n switch { > 0 => 100 / (n - 1), _ => 5 };")]
  [TestCase("return n switch { 0 => throw new InvalidOperationException(), 1 => 7, _ => throw new ArgumentException(\"n\") };")]
  [TestCase("byte b = n switch { 1 => 200, _ => 3 }; return b;")]
  [TestCase("long l = n switch { 1 => 200, 2 => 5000000000, _ => 3u }; return (int)(l >> 1);")]
  [TestCase("var d = n switch { 1 => 1.5, _ => 2 }; return (int)(d * 4);")]
  [TestCase("var x = n switch { 1 => n switch { 1 => 5, _ => 6 }, > 4 => (n + 1) switch { 6 => 7, _ => 8 }, _ => 9 }; return x;")]
  [TestCase("var s = 0; for (var i = 0; i < 6; ++i) s += (i ^ n) switch { 0 => 1, 1 or 2 => 10, _ => 100 }; return s;")]
  [TestCase("if (n is > 2 and < 7) return 1; else if (n is not 0) return 2; return 3;")]
  [TestCase("while (n is > 0 and < 100) n *= 3; return n;")]
  public void SwitchExpression_ChoosesTheArmOfDotNet(string body)
    => AgreesWithDotNet($"public static int F(int n) {{ {body} }}", "", _around);

  /// <summary>Test design 6: the operand is evaluated once and first, wherever the pattern stands.</summary>
  [TestCase("return a[n] is 1 or 2 ? 1 : 0;")]
  [TestCase("var i = n; var r = a[i++] is 1 or 2 or 3; return i + (r ? 10 : 0);")]
  [TestCase("return (8 / n) switch { 1 => 5, 2 => 6, > 2 => 7, _ => 8 };")]
  [TestCase("return n++ switch { 1 => n, 2 => n * 2, _ => -n };")]
  [TestCase("Func<int, int> f = v => (v + 1) is 1 or 2 or 4 ? v : -v; return f(n) + f(n + 1);")]
  [TestCase("Func<int, int> f = v => (v + n) switch { 1 => 5, 2 => 6, _ => v }; return f(n) + ((n + 1) is 1 or 3 ? 1 : 0);")]
  [TestCase("int G(int v) => (v + 1) is 1 or 2 or 4 ? v : -v; return G(n) + ((n * 2) is 2 or 4 ? 1 : 0);")]
  [TestCase("return new Box(n).V;")]
  [TestCase("Set((n + 1) is 1 or 3); return _last;")]
  [TestCase("Action<int> f = v => { Set((v + 1) is 1 or 3); }; f(n); return _last;")]
  [TestCase("var t = new Tagged(n); return t.V * 10 + t.W;")]
  public void Operand_IsEvaluatedOnce(string body)
    => AgreesWithDotNet($"static int _last; static void Set(bool b) {{ _last = b ? 7 : 8; }} public static int F(int n) {{ var a = new[] {{ 3, 1, 2, 7 }}; {body} }}",
      "public sealed class Box { public readonly int V; public Box(int n) { V = (n + 1) is 1 or 3 ? 4 : 5; } } public class Tag { public readonly int V; public Tag(int v) { V = v; } } public sealed class Tagged : Tag { public Tagged(int n) : base(n is 1 or 3 ? 4 : 5) { W = (n + 1) is 1 or 3 ? 4 : 5; } public readonly int W; }", Ints(-1, 0, 1, 2, 3, 4));

  /// <summary>Test design 7: the operand is the value it had before a <c>when</c> clause wrote the variable.</summary>
  [TestCase("return n switch { > 5 when n++ > 7 => 1, 6 => 2, 7 => 3, _ => n };")]
  [TestCase("return n switch { > 5 when --n > 7 => 1, 6 => 2, 7 => 3, _ => n };")]
  [TestCase("bool Step() { ++n; return false; } return n switch { > 5 when Step() => 1, 6 => 2, 7 => 3, _ => n };")]
  [TestCase("switch (n) { case > 5 when n++ > 7: return 1; case 6: return 2; case 7: return 3; default: return n; }")]
  public void WhenClause_MayWriteTheOperand(string body) => AgreesWithDotNet($"public static int F(int n) {{ {body} }}", "", _around);

  /// <summary>Test design 8: patterns as labels of a switch statement, chosen in their order.</summary>
  [TestCase("switch (n) { case > 5: return 1; case 2 or 3: return 2; case 4: return 3; default: return 4; }")]
  [TestCase("switch (n) { default: return 4; case > 5: return 1; case > 3 and < 8: return 2; }")]
  [TestCase("var r = 0; switch (n) { case 1: case > 5 and < 8: r = 1; break; case int.MaxValue: case < 0: r = 2; break; } return r;")]
  [TestCase("switch (n) { case > 0 when n % 2 == 0: return 1; case > 0: return 2; case 0 when n == 1: return 5; } return 3;")]
  [TestCase("var s = 0; for (var i = 0; i < 9; ++i) { switch (i ^ n) { case < 2: continue; case 3 or 4: s += 5; break; default: ++s; break; } s *= 2; } return s;")]
  [TestCase("switch ((char)(n + 'a')) { case >= 'c' and <= 'e': return 1; case 'a': return 2; default: return 3; }")]
  [TestCase("switch (n > 3 ? \"abc\" : \"x\") { case \"abc\" when n > 5: return 1; case \"abc\" or \"y\": return 2; default: return 3; }")]
  [TestCase("switch (n / 2) { case 1 when n == 3: return 1; default: return 3; case 1 or 2: return 2; }")]
  public void PatternLabel_ChoosesTheSectionOfDotNet(string body) => AgreesWithDotNet($"public static int F(int n) {{ {body} }}", "", _around);

  /// <summary>The operand is copied only where it is more than a variable and read more than once.</summary>
  [TestCase("n is 1 or 2", 0), TestCase("(n + 1) is 1", 0), TestCase("(n + 1) is 1 or 2", 1), TestCase("(n + 1) switch { 1 => true, _ => false }", 0)]
  [TestCase("n switch { > 5 when n > 7 => true, 6 => false, _ => true }", 0)]
  public void Operand_IsCopiedOnlyWhereItHasTo(string expression, int copies) {
    var module = AgreesWithDotNet($"public static bool F(int n) => {expression};", "", _around);
    Assert.That(module.Functions.Single().Locals, Has.Count.EqualTo(copies));
  }

  /// <summary>Test design 9: what the comparisons do not mean, and the forms outside the subset, are refused by name.</summary>
  [TestCase("int n", "n switch { 1 => true, 2 => false }", "a switch expression that does not cover every value")]
  [TestCase("DayOfWeek n", "n switch { DayOfWeek.Friday => true }", "DayOfWeek")]
  [TestCase("int n", "(Kind)n switch { Kind.A => true, Kind.B => false }", "a switch expression that does not cover every value")]
  [TestCase("int n", "n switch { 1 => true, _ when n > 2 => false }", "a switch expression that does not cover every value")]
  [TestCase("int n", "(n + 1) switch { _ => true }", "a switch on an operand no pattern reads")]
  [TestCase("int n", "(n / 2) switch { _ when n > 2 => true, 1 => true, _ => false }", "a switch on an operand no pattern reads")]
  [TestCase("double n", "n is double.NaN", "a NaN as a pattern")]
  [TestCase("float n", "n is 1 or float.NaN", "a NaN as a pattern")]
  [TestCase("string n", "n is null or \"\"", "null")]
  [TestCase("int[] n", "n is { Length: 3 }", "a type pattern")]
  [TestCase("int[] n", "n is [1, 2]", "ListPattern")]
  [TestCase("int[] n", "n is null or { Length: 0 }", "RecursivePattern")]
  [TestCase("int n", "n is var m and > 2", "VarPattern")]
  [TestCase("int n", "n is > 2 and int m", "DeclarationPattern")]
  [TestCase("int n", "n switch { int m => m > 1 }", "DeclarationPattern")]
  [TestCase("int n", "(n, n) switch { (1, 2) => true, _ => false }", "RecursivePattern")]
  [TestCase("int? n", "n is 1 or 2", "a pattern on")]
  [TestCase("ReadOnlySpan<char> n", "n is \"ab\"", "System.ReadOnlySpan<char>")]
  public void OtherForms_AreRefusedByName(string parameters, string expression, string named)
    => Refused(Snippet($"public static bool F({parameters}) => {expression};", "public enum Kind { A, B }"), named);

  /// <summary>The call of a chained constructor stays first, so its arguments cannot use a temporary.</summary>
  [Test]
  public void ChainedConstructor_WhoseArgumentNeedsATemporary_IsRefused()
    => Refused(Snippet("public static int F(int n) => new B(n).V;", "public class A { public readonly int V; public A(int v) { V = v; } } public sealed class B : A { public B(int n) : base((n + 1) is 1 or 3 ? 4 : 5) { } }"),
      "an argument of a chained constructor that reads a value twice");

  /// <summary>A lambda of a query declares its own temporary.</summary>
  [Test]
  public void QueryLambda_DeclaresItsTemporary() {
    var module = PrototypeFixture.Import("Snippet.cs", "using System.Linq; public static class Snippet { public static int F(int n) { var a = new[] { 1, 2, 3, n }; var s = 0; foreach (var v in from x in a where (x + 1) is 2 or 4 select x * 2) s += v; return s; } }");
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    foreach (var n in new[] { 0, 1, 2, 3, 4 }) {
      var expected = (from x in new[] { 1, 2, 3, n } where (x + 1) is 2 or 4 select x * 2).Sum();
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("F", [n])).ToString(), Does.Contain(expected.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }
  }

  /// <summary>Test design 9: labels outside the subset.</summary>
  [TestCase("case int m: return m; default: return 1;", "DeclarationPattern")]
  [TestCase("case var m when m > 1: return m; default: return 1;", "VarPattern")]
  public void OtherLabels_AreRefusedByName(string sections, string named)
    => Refused(Snippet($"public static int F(int n) {{ switch (n) {{ {sections} }} }}"), named);

  /// <summary>Test design 9: the compiler's word on the values left out counts where the source suppresses its warning too.</summary>
  [Test]
  public void SuppressedWarning_StillRefusesTheExpression()
    => Refused("#pragma warning disable CS8524\npublic enum Kind { A, B }\npublic static class Snippet { public static int F(Kind n) => n switch { Kind.A => 1, Kind.B => 2 }; }", "a switch expression that does not cover every value");

  private static void Refused(string source, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.Matches<(string Code, string Message)>(entry => entry.Code == "PLY1002" && entry.Message.Contains(named)), string.Join("; ", result.Diagnostics));
  }

  /// <summary>Patterns beside several static classes and overloads (#2971, #2902): the constants of another class, an overload as the operand, and a guarded value in an arm.</summary>
  [Test]
  public void Patterns_NameTheConstantsOfAnotherStaticClassAndTestItsOverloads()
    => AgreesWithDotNet("""
      static int Length(byte[] data) => (data ?? throw new ArgumentNullException(nameof(data))).Length;
      static int Refused() {
        try {
          return Length(null);
        } catch (ArgumentException e) {
          return e.Message.Length;
        }
      }
      public static int F(int n) {
        Func<int, int> g = m => T.Twice(m) is > T.Low and not T.High ? T.Twice(m, 2) switch { T.High => 1, < T.High => 2, _ => 3 } : 0;
        return g(n) * 10 + n switch { T.Low => Length(new byte[4]), 4 => Refused(), _ => 5 };
      }
      """, "internal static class T { internal const int Low = 2; internal const int High = 8; internal static int Twice(int a) => a * 2; internal static int Twice(int a, int b) => a * 2 * b; }", _around);

  /// <summary>Patterns beside assignments whose value is used (#3017): an assigned operand is stored once, and a chain stores the value of a <c>switch</c> expression.</summary>
  [TestCase("var c = 0; return (c = Next(n)) is > 2 and < 9 or 1 ? c + _calls * 100 : -c - _calls * 100;")]
  [TestCase("var c = 0; var s = 0; while ((c = Next(n)) is > -5 and not 5 and < 9) s += c; return s * 100 + c;")]
  [TestCase("int a, b; a = b = Next(n) switch { 1 or 2 => 10, > 5 and < 9 => 20, _ => 30 }; return a * 100 + b + _calls;")]
  [TestCase("var x = new int[4]; var i = 0; x[i] = x[i + 1] = (i = Next(n)) is 1 or 3 ? 7 : 8; return x[0] * 100 + x[1] * 10 + i;")]
  [TestCase("var c = 0; var r = (c = Next(n)) switch { 1 or 3 => c, > 4 when (c = 50) is > 40 and < 60 => c, _ => -c }; return r * 100 + c;")]
  public void Patterns_ReadAnAssignedValueOnce(string body)
    => AgreesWithDotNet($"private static int _calls; private static int Next(int n) => n + ++_calls; public static int F(int n) {{ _calls = 0; {body} }}", "", _around);

}
