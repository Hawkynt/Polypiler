using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// The scalar path beside vector code, <c>if (Vector256.IsHardwareAccelerated)</c> (#3091): imported as .NET
/// runs it on a machine without vector instructions. Held against the C# compiler's build of the same source,
/// which takes the vector path where the machine has one.
/// </summary>
[TestFixture]
public sealed class CSharpScalarPathTests {

  /// <summary>Counts the leading zeros of an array in steps of 32, to be followed by a scalar loop over <c>i</c>.</summary>
  private const string Wide = "while (i + 32 <= d.Length && Vector256.Create(d, i) == Vector256<byte>.Zero) i += 32;";

  private const string Tail = "while (i < d.Length && d[i] == 0) ++i;";

  /// <summary>Counts what is evaluated, and in which order.</summary>
  private const string Next = "private static int _seen; private static bool Next(int by, bool gives) { _seen = _seen * 10 + by; return gives; } ";

  private static string Source(string members, string types = "")
    => $"using System; using System.Numerics; using System.Runtime.Intrinsics; using System.Runtime.Intrinsics.X86; public static class Snippet {{ {members} }} {types}";

  private static IrModule AgreesWithDotNet(string source, params object?[][] calls) {
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    foreach (var arguments in calls) {
      var call = new PrototypeCall("F", arguments!);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Arrays of zeros that end in a one, at the lengths where a vector path begins and ends.</summary>
  private static object?[][] Arrays() => [.. new[] { 0, 1, 31, 32, 33, 64, 100 }.SelectMany(length => new[] { new byte[length], [.. new byte[length], 1, 0] }).Select(array => new object?[] { array })];

  private static object?[][] Numbers() => [.. new[] { -1, 0, 1, 2, 5, 40 }.Select(value => new object?[] { value })];

  /// <summary>The <c>if</c> statements of the function <c>F</c>, nested ones included.</summary>
  private static IReadOnlyList<IrIf> Ifs(IrModule module) => [.. Statements(module.Functions.Single(function => function.Name == "F").Body).OfType<IrIf>()];

  private static IEnumerable<IrStmt> Statements(IrStmt statement) => (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement)).SelectMany(Statements).Prepend(statement);

  private static ImportResult Import(string source) => CSharpFrontend.Import("Snippet.cs", source);

  /// <summary>Test design 1: every place a vector path stands in.</summary>
  [TestCase("if (Vector256.IsHardwareAccelerated) " + Wide + " " + Tail + " return i;")]
  [TestCase("if (Vector256.IsHardwareAccelerated) { " + Wide + " } else { } " + Tail + " return i;")]
  [TestCase("if (Vector256.IsHardwareAccelerated) { " + Wide + " " + Tail + " return i; } else { " + Tail + " return i; }")]
  [TestCase("if (Vector256.IsHardwareAccelerated) { " + Wide + " " + Tail + " return i; } else if (d.Length > 40) { return Slow(d); } else " + Tail + " return i;")]
  [TestCase("if (d.Length > 40) " + Tail + " else if (Vector256.IsHardwareAccelerated) { " + Wide + " " + Tail + " } else " + Tail + " return i;")]
  [TestCase("if (d.Length > 40) { " + Tail + " } else if (Vector256.IsHardwareAccelerated) " + Wide + " " + Tail + " return i;")]
  [TestCase("do if (Vector256.IsHardwareAccelerated) " + Wide + " while (i < 0); " + Tail + " return i;")]
  [TestCase("if (!Vector256.IsHardwareAccelerated) return Slow(d); " + Wide + " " + Tail + " return i;")]
  [TestCase("if (!Vector256.IsHardwareAccelerated || d.Length < Vector256<byte>.Count) { " + Tail + " return i; } " + Wide + " " + Tail + " return i;")]
  [TestCase("if (!Vector256.IsHardwareAccelerated) { var j = 0; while (j < d.Length && d[j] == 0) ++j; return j; } " + Wide + " " + Tail + " return i;")]
  [TestCase("if (!Vector256.IsHardwareAccelerated) { throw new InvalidOperationException(); }  " + Wide + " " + Tail + " return i;", false)]
  [TestCase("switch (d.Length & 1) { case 0: if (Vector256.IsHardwareAccelerated) " + Wide + " " + Tail + " return i; default: if (!Vector256.IsHardwareAccelerated) { " + Tail + " break; } " + Wide + " " + Tail + " break; } return i;")]
  [TestCase("checked { if (Vector256.IsHardwareAccelerated) { " + Wide + " } " + Tail + " } return i;")]
  [TestCase("Func<int> tail = () => { if (Vector256.IsHardwareAccelerated) return 7 + Vector256<byte>.Count; return 39; }; " + Tail + " return i + tail();")]
  public void Arm_WithVectorCode_IsLeftOut(string body, bool same = true)
    => AgreesWithDotNet(Source($"public static int F(byte[] d) {{ var i = 0; {body} }} private static int Slow(byte[] d) {{ var i = 0; {Tail} return i; }}"), same ? Arrays() : []);

  /// <summary>Test design 2: operands beside a question, behind it and in front of it.</summary>
  [TestCase("n > 1 && Vector256.IsHardwareAccelerated")]
  [TestCase("Vector256.IsHardwareAccelerated && n > Vector256<byte>.Count")]
  [TestCase("(Vector256.IsHardwareAccelerated && n != 0) && Vector128.IsHardwareAccelerated && n < 9")]
  [TestCase("!(!Vector256.IsHardwareAccelerated || -n < 0)")]
  [TestCase("(n & 1) + n * 2 - 1 > (n << 1 | 3) && Avx2.IsSupported")]
  [TestCase("(Vector.IsHardwareAccelerated && Avx2.IsSupported) || Bmi2.X64.IsSupported")]
  [TestCase("(n > 0 || n < -5) && Vector256.IsHardwareAccelerated")]
  [TestCase("(long)Limit > n && Vector256.IsHardwareAccelerated")]
  [TestCase("n + 0L < Limit && Vector256.IsHardwareAccelerated")]
  [TestCase("Snippet.Limit != 3 && Vector256.IsHardwareAccelerated")]
  [TestCase("(n > 1) == (Limit > 2) && Vector256.IsHardwareAccelerated")]
  public void Condition_ThatFollowsFromQuestions_IsDecided(string condition) {
    var module = AgreesWithDotNet(Source($"internal static readonly int Limit = 7; public static int F(int n) {{ if ({condition}) return n + Vector256<int>.Count - 8; return n; }}"), Numbers());
    Assert.That(Ifs(module), Is.Empty);
  }

  /// <summary>Test design 2: a question that does not decide the condition goes, the other operand stays.</summary>
  [TestCase("!Vector256.IsHardwareAccelerated && n > 1", "n > 1")]
  [TestCase("n > 1 && !Vector256.IsHardwareAccelerated", "n > 1")]
  [TestCase("Vector256.IsHardwareAccelerated || n > 1", "n > 1")]
  [TestCase("n > 1 || (Vector256.IsHardwareAccelerated && n > 0)", "n > 1")]
  [TestCase("n > 1 && (n < 9 || !Vector256.IsHardwareAccelerated) && n != 5", "n > 1 && n != 5")]
  public void Condition_ThatIsLeft_IsTheOtherOperand(string condition, string left) {
    static string Of(string condition) => Source($"public static int F(int n) {{ if ({condition}) return 1; return 0; }}");
    Assert.That(IrModuleFormat.Write(Import(Of(condition)).Module!), Is.EqualTo(IrModuleFormat.Write(Import(Of(left)).Module!)));
  }

  /// <summary>Test design 3: an operand that is evaluated in front of a question keeps its effect and its exception.</summary>
  [TestCase("if (Next(1, n > 0) && Vector256.IsHardwareAccelerated) n += Vector256<int>.Count - 8;")]
  [TestCase("if (Next(1, n > 0) && Next(2, n > 1) && Vector256.IsHardwareAccelerated) { n += Vector256<int>.Count - 8; } else { n += 0; }")]
  [TestCase("if (Next(1, n > 0) || !Vector256.IsHardwareAccelerated || Next(2, n > 1)) { Next(4, true); } else n += Vector256<int>.Count - 8;", 2)]
  [TestCase("var box = new int[n > 4 ? 0 : 1]; if (box[0] == 0 && Vector256.IsHardwareAccelerated) n += Vector256<int>.Count - 8;")]
  [TestCase("if (10 / n > 1 && Vector256.IsHardwareAccelerated) n += Vector256<int>.Count - 8;")]
  [TestCase("if (checked(n + int.MaxValue) > 1 && Vector256.IsHardwareAccelerated) n += Vector256<int>.Count - 8;")]
  [TestCase("if (Vector256.IsHardwareAccelerated && Next(1, true)) n += 0; else Next(1, true);")]
  public void Operand_WithAnEffect_IsEvaluated(string body, int leastWithoutVectors = int.MinValue)
    => AgreesWithDotNet(Source($"{Next} public static int F(int n) {{ _seen = 0; {body} return n * 100000 + _seen; }}"), [.. Numbers().Where(call => leastWithoutVectors == int.MinValue || (int)call[0]! > 0)]);

  /// <summary>Test design 3: the length of an array that may be <c>null</c> throws, that of a span does not.</summary>
  [Test]
  public void Length_OfAnArray_IsStillRead() {
    var array = AgreesWithDotNet(Source("public static int F(byte[] d) { if (d.Length >= 32 && Vector256.IsHardwareAccelerated) return 5 + Vector256<byte>.Count - 32; return 5; }"), [null], [new byte[3]], [new byte[40]]);
    Assert.That(Ifs(array), Has.Count.EqualTo(1));
    var span = AgreesWithDotNet(Source("public static int F(ReadOnlySpan<byte> d) { if (!d.IsEmpty && d.Length >= 32 && Vector256.IsHardwareAccelerated) return 5 + Vector256<byte>.Count - 32; return 5; }"));
    Assert.That(Ifs(span), Is.Empty);
  }

  /// <summary>Test design 4: <c>?:</c> whose arm has the type of the whole.</summary>
  [TestCase("return Vector256.IsHardwareAccelerated ? n + Vector256<int>.Count - 8 : n;")]
  [TestCase("return 2 * (!Vector256.IsHardwareAccelerated ? n + 1 : n + Vector256<int>.Count - 7) - 1;")]
  [TestCase("return n > 1 ? n : Vector256.IsHardwareAccelerated && n > 0 ? n + Vector256<int>.Count - 8 : n;")]
  [TestCase("return (int)((Vector256.IsHardwareAccelerated ? 1L : n) + int.MaxValue >> 1) * 0;")]
  public void Conditional_IsTheArmTaken(string body) => AgreesWithDotNet(Source($"public static int F(int n) {{ {body} }}"), Numbers());

  /// <summary>Test design 4: an arm that <c>?:</c> converts keeps the conversion, so that vector code in the other is refused.</summary>
  [Test]
  public void Conditional_ThatConverts_IsKept() {
    var result = Import(Source("public static long F(int n) => Vector256.IsHardwareAccelerated ? (long)Vector256.Create(n)[0] : n;"));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { CSharpFrontend.Unsupported }));
  }

  /// <summary>Test design 5: what vector code alone uses goes with it, and what that alone used.</summary>
  [Test]
  public void Members_OfVectorCodeAlone_AreLeftOut() {
    var module = AgreesWithDotNet(Source("""
      private static readonly Vector256<byte> Zero = Vector256.Create((byte)0);
      private static readonly byte[] Lanes = [32, 32];
      private static readonly byte[] Shared = [0, 1];
      private static readonly byte[] Unused = [5];
      public static int F(byte[] d) {
        if (Vector256.IsHardwareAccelerated) return Fast(d, 0) + Lane();
        return Tail(d, Shared[0]);
        int Lane() => Vector256<byte>.Count - Lanes[0];
      }
      private static int Fast(byte[] d, int i) => i + 32 <= d.Length && IsZero(Vector256.Create(d, i)) ? Fast(d, i + Lanes[1]) : Tail(d, i + Shared[0]);
      private static bool IsZero(Vector256<byte> v) => v == Zero;
      private static int Tail(byte[] d, int i) { while (i < d.Length && d[i] == 0) ++i; return i; }
      private static int Alone() => 3;
      """), Arrays());
    Assert.Multiple(() => {
      Assert.That(module.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "F", "Tail", "Alone" }));
      Assert.That(module.Constants.Select(constant => constant.Name), Is.EquivalentTo(new[] { "Shared", "Unused" }));
    });
  }

  /// <summary>Test design 5: what code outside sees stays, and so does a table whose initializer calls something.</summary>
  [Test]
  public void Members_ThatAreSeen_Stay() {
    var module = AgreesWithDotNet(Source("""
      private static readonly int[] Made = Make();
      private static int[] Make() => [8, 8];
      public static int F(int n) { if (Vector256.IsHardwareAccelerated) return G(n) + Made[0] - 8 + Other.H(0); return n; }
      public static int G(int n) => n;
      """, "internal static class Other { public static int H(int n) => n * Vector256<int>.Count; }"), Numbers());
    Assert.That(module.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "Make", "F", "G" }));
  }

  /// <summary>Test design 5: without a public class the first one is the module, whose public methods stay.</summary>
  [Test]
  public void Members_OfAModuleThatIsInternal_Stay() {
    var result = Import("using System.Runtime.Intrinsics; internal static class Snippet { public static int F(int n) { if (Vector256.IsHardwareAccelerated) return G(n); return n; } public static int G(int n) => n; internal static int H(int n) => n; }");
    Assert.That(result.Module!.Functions.Select(function => function.Name), Is.EqualTo(new[] { "F", "G", "H" }));
  }

  /// <summary>Test design 6: the questions .NET has, and the ones a source asks by a name of its own.</summary>
  [TestCase("System.Numerics.Vector.IsHardwareAccelerated")]
  [TestCase("Vector64.IsHardwareAccelerated")]
  [TestCase("Vector512.IsHardwareAccelerated")]
  [TestCase("System.Runtime.Intrinsics.Arm.Crc32.Arm64.IsSupported")]
  [TestCase("Sse42.X64.IsSupported")]
  [TestCase("Other.IsSupported")]
  [TestCase("Other.Both")]
  [TestCase("Fast")]
  [TestCase("Snippet.Fast")]
  public void Question_IsAnsweredWithFalse(string question) {
    var module = AgreesWithDotNet(Source($"private static bool Fast => Avx2.IsSupported; public static int F(int n) {{ var asked = {question}; if ({question}) return n + Vector256<int>.Count - 8; return n; }}", "internal static class Other { public static bool IsSupported => Avx2.IsSupported; public static bool Both => !(!IsSupported || !Snippet_.Is); } internal static class Snippet_ { public static bool Is => Bmi2.IsSupported; }"), Numbers());
    Assert.That(Ifs(module), Is.Empty);
  }

  /// <summary>Test design 6: names that look like a question and are none.</summary>
  [TestCase("return Mine.IsSupported ? 1 : 2;")]
  [TestCase("return Mine.IsHardwareAccelerated && n > 0 ? 1 : 2;")]
  [TestCase("if (Avx2.IsSupported) n += 0; return nameof(Avx2.IsSupported).Length + n;")]
  public void Name_ThatIsNoQuestion_IsReadAsItIs(string body)
    => AgreesWithDotNet(Source($"public static int F(int n) {{ {body} }}", "internal static class Mine { public static bool IsSupported => true; public static bool IsHardwareAccelerated => 1 < 2; }"), Numbers());

  /// <summary>Test design 6 and 9: <c>IsSupported</c> of a vector type asks about its elements; a property that names itself has no answer.</summary>
  [TestCase("public static int F(int n) { if (Vector256<int>.IsSupported) return Vector256<int>.Count; return n; }")]
  [TestCase("private static bool Loop => n_ > 0 && Loop; private static int n_ = 0; public static int F(int n) { if (Loop) return Vector256<int>.Count + (Avx2.IsSupported ? 1 : 0); return n; }")]
  [TestCase("private static bool Asks { get { return Avx2.IsSupported; } } public static int F(int n) { if (Asks) return Vector256<int>.Count; return n; }")]
  [TestCase("public static int F(byte[] d) { var i = 0; while (Vector256.IsHardwareAccelerated && i + 32 <= d.Length) i += Vector256.Create(d, i).ToScalar(); return i; }")]
  [TestCase("public static int F(byte[] d) => Vector256.Create(d, 0) == Vector256<byte>.Zero ? 1 : 0;")]
  public void VectorCode_BehindNoQuestion_IsRefused(string members)
    => Assert.That(Import(Source(members)).Diagnostics.Select(diagnostic => diagnostic.Code).Distinct(), Is.EqualTo(new[] { CSharpFrontend.Unsupported }));

  /// <summary>Test design 7: what stands behind an arm that leaves, always or only sometimes.</summary>
  [TestCase("for (var i = 0; i < 3; ++i) { if (!Vector256.IsHardwareAccelerated) { n += 2; continue; } n += Vector256<int>.Count - 6; } return n;")]
  [TestCase("for (var i = 0; i < 3; ++i) { if (!Vector256.IsHardwareAccelerated) { if (n > 3) break; else continue; } if (n > 3 + 0 * Vector256<int>.Count) break; } return n;")]
  [TestCase("if (!Vector256.IsHardwareAccelerated) { if (n > 1) return n; } return n * 1;")]
  [TestCase("if (!Vector256.IsHardwareAccelerated) { if (n > 1) return n; else { n += 0; } } return n * 1;")]
  [TestCase("{ if (!Vector256.IsHardwareAccelerated) return n; } return n + Vector256<int>.Count - 8;")]
  [TestCase("if (Vector256.IsHardwareAccelerated) { } else return n; return n + Vector256<int>.Count - 8;")]
  [TestCase("if (!Vector256.IsHardwareAccelerated) return One(); return 1; int One() => 1;")]
  public void Statements_BehindAnArmThatLeaves(string body) => AgreesWithDotNet(Source($"public static int F(int n) {{ {body} }}"), Numbers());

  /// <summary>Test design 7: a label behind it can still be reached, so nothing is left out there.</summary>
  [TestCase("if (n > 1) goto end; if (!Vector256.IsHardwareAccelerated) return n; end: return Vector256<int>.Count;")]
  [TestCase("{ if (n > 1) goto end; if (!Vector256.IsHardwareAccelerated) return n; end: n = 1; } return Vector256<int>.Count;")]
  public void Statements_BehindALabel_AreKept(string body) {
    var source = Source($"public static int F(int n) {{ {body} }}");
    Assert.That(Import(source).Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(CSharpFrontend.Unsupported));
  }

  /// <summary>Test design 8: directives in unreachable code stay balanced, and a refusal behind it keeps its line and column.</summary>
  [TestCase("\n")]
  [TestCase("\r\n")]
  public void Position_BehindUnreachableCode_IsThatOfTheSource(string line) {
    var source = string.Join(line, [
      "using System.Runtime.Intrinsics;",
      "public static class Snippet {",
      "  #region vectors",
      "  public static int F(int n) {",
      "    if (Vector256.IsHardwareAccelerated) {",
      "#if NEVER",
      "      nonsense",
      "#else",
      "      n += Vector256<int>.Count - 8;",
      "#endif",
      "    }",
      "    return n;",
      "  }",
      "  #endregion",
      "  public static int G(int n) { if (Vector256.IsHardwareAccelerated) return 1;   return Vector256<int>.Count; }",
      "}"]);
    var diagnostic = Import(source).Diagnostics.Single();
    Assert.That((diagnostic.Code, diagnostic.Line, diagnostic.Column), Is.EqualTo((CSharpFrontend.Unsupported, 15, source.Split(line)[14].LastIndexOf("Vector256<int>", StringComparison.Ordinal) + 1)));
    AgreesWithDotNet(source.Replace("return Vector256<int>.Count;", "return 1;"), Numbers());
  }

  /// <summary>Test design 8: a variable that unreachable code declares and other code uses leaves the source as it is written.</summary>
  [Test]
  public void Variable_DeclaredInACondition_KeepsTheSource() {
    var result = Import(Source("public static int F(int n) { if (Vector256.IsHardwareAccelerated && Set(out var k)) return Vector256<int>.Count; else k = n; return k; } private static bool Set(out int k) { k = 1; return true; }"));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code).Distinct(), Is.EqualTo(new[] { CSharpFrontend.Unsupported }));
  }

  /// <summary>Test design 9: an error of the compiler is reported in unreachable code too.</summary>
  [Test]
  public void Error_InVectorCode_IsReported() {
    var result = Import(Source("public static int F(int n) { if (Vector256.IsHardwareAccelerated) return Vector256.Nothing(n); return n; }"));
    Assert.That(result.Diagnostics.Single().Code, Is.EqualTo(CSharpFrontend.CompilerError));
  }

  /// <summary>Several files: a property of one decides a condition of another, which itself asks nothing by those names.</summary>
  [Test]
  public void Question_OfAnotherFile_IsAnswered() {
    var result = CSharpFrontend.Import([
      new CSharpSource("A.cs", "public static class A { public static int F(int n) { if (Cpu.Fast) return Cpu.Lanes(); return n; } }"),
      new CSharpSource("B.cs", "using System.Runtime.Intrinsics; internal static class Cpu { internal static bool Fast => Vector256.IsHardwareAccelerated; internal static int Lanes() => Vector256<int>.Count; }")
    ]);
    Assert.That(result.Diagnostics, Is.Empty);
    Assert.That(result.Module!.Functions.Select(function => function.Name), Is.EqualTo(new[] { "F" }));
  }

}
