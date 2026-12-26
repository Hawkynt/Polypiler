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

  [TestCase("s->size.value_or(7)", TestName = "a constant beside a field")]
  [TestCase("s->flag.value_or(true)", TestName = "a constant truth value")]
  [TestCase("b.value_or(static_cast<std::uint8_t>(3u))", TestName = "a constant byte")]
  [TestCase("r = maybe(n).value_or(5);", TestName = "a constant beside a call")]
  [TestCase("return ply_nonnull(s)->size.value_or(n);", TestName = "a variable beside a field of an object that may be null")]
  [TestCase("(k.has_value() ? *k : next())", TestName = "a call beside a variable")]
  [TestCase("[&]() { auto ply_opt = maybe(n); return ply_opt.has_value() ? *ply_opt : next(); }()", TestName = "a call beside a call")]
  [TestCase("c = a.has_value() ? a : b;", TestName = "a fallback that may be missing")]
  [TestCase("q = p.has_value() ? *p : Pair{8, 9};", TestName = "a struct")]
  [TestCase("return k.has_value() ? *k : [&]() -> std::int32_t { throw", TestName = "a fallback that throws")]
  public void AFallback_IsWrittenByItsKind(string expected) => Assert.That(Emitted(ImportCSharp(Program)), Does.Contain(expected));

  /// <summary>A field is read twice only where that tests nothing, and so is a global.</summary>
  [Test]
  public void AField_IsReadTwiceOnlyInAnObjectThatIsThere() {
    var optional = IrType.Optional(IrType.I32);
    var size = new IrField("Size", optional, false);
    var holder = new IrStructType("Holder", [size]);
    var (h, g) = (L("h", IrType.Struct(holder)), new IrGlobal("G", optional, new IrNone(optional)));
    var module = new IrModule("M", [
      Function("Field", IrType.I32, [h, _n], new IrReturn(new IrCoalesce(new IrFieldLoad(R(h), size), Sum()))),
      Function("Global", IrType.I32, [_n], new IrReturn(new IrCoalesce(new IrGlobalRef(g), Sum())))
    ]) { Types = [holder], Globals = [g] };
    var text = Emitted(module);
    Assert.That(text, Does.Contain("h.size.has_value() ? *h.size : ").And.Match(@"ply_g_g\.has_value\(\) \? \*ply_g_g : ").And.Not.Contain("[&]"));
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
