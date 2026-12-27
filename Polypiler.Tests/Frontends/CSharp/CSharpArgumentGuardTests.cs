using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// The <c>ThrowIf…</c> guards of <c>ArgumentOutOfRangeException</c> (#2923): what the imported module
/// computes against the C# compiler's build of the same source, the shape of the check, and the
/// refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpArgumentGuardTests {

  private const string Header = "using System;\nusing Guard = System.ArgumentOutOfRangeException;\n";

  private static string Snippet(string members, string types = "") => $"{Header}{types} public static class Snippet {{ {members} }}";

  private static IrModule Imported(string source) {
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return module;
  }

  /// <summary>
  /// Holds <c>Guarded</c>, which calls <c>F</c> and tells an <c>ArgumentOutOfRangeException</c> by its
  /// class, against the C# compiler's build; any other exception is compared as the trap it is.
  /// </summary>
  private static IrModule AgreesWithDotNet(string members, string types, params object[][] calls) {
    var type = calls[0][0] is long ? "long" : "int";
    var source = Snippet($"{members} public static long Guarded({type} n) {{ try {{ return F(n); }} catch (ArgumentOutOfRangeException) {{ return -99; }} }}", types);
    var module = Imported(source);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var arguments in calls) {
      var call = new PrototypeCall("Guarded", arguments);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static IrBlock Body(IrModule module) => module.Functions.Single(function => function.Name == "F").Body;

  /// <summary>Test design 1: every guard, below, on and above the bound.</summary>
  [TestCase("ThrowIfZero(n)"), TestCase("ThrowIfNegative(n)"), TestCase("ThrowIfNegativeOrZero(n)")]
  [TestCase("ThrowIfEqual(n, 1)"), TestCase("ThrowIfNotEqual(n, 1)"), TestCase("ThrowIfGreaterThan(n, 1)")]
  [TestCase("ThrowIfGreaterThanOrEqual(n, 1)"), TestCase("ThrowIfLessThan(n, 1)"), TestCase("ThrowIfLessThanOrEqual(n, 1)")]
  public void Guards_ThrowWhereDotNetThrows(string guard)
    => AgreesWithDotNet($"public static int F(int n) {{ Guard.{guard}; return n; }}", "", [int.MinValue], [-1], [0], [1], [2], [int.MaxValue]);

  /// <summary>Test design 2: the ends of every integer type and the values around zero, in one loop over the values.</summary>
  [TestCase("sbyte"), TestCase("byte"), TestCase("short"), TestCase("ushort"), TestCase("char"), TestCase("int"), TestCase("uint"), TestCase("long"), TestCase("ulong")]
  public void Guards_HoldAtTheEndsOfEveryIntegerType(string type) {
    foreach (var guard in new[] { "ThrowIfZero(v)", "ThrowIfNegative(v)", "ThrowIfNegativeOrZero(v)", $"ThrowIfGreaterThan(v, ({type})1)", $"ThrowIfLessThan(v, ({type})1)" })
      AgreesWithDotNet($$"""
        public static int F(long bits) {
          var v = unchecked(({{type}})bits);
          Guard.{{guard}};
          return 7;
        }
        """, "", [0L], [1L], [2L], [-1L], [0x7FL], [0x80L], [0x7FFFL], [0x8000L], [0x7FFFFFFFL], [0x80000000L], [long.MaxValue], [long.MinValue]);
  }

  /// <summary>Test design 3: operands of a common type, and every place a statement stands in.</summary>
  [TestCase("public static int F(int n) { Guard.ThrowIfLessThan(n, 1L); return n; }", "")]
  [TestCase("public static int F(int n) { byte b = 200; Guard.ThrowIfGreaterThan(b, n); return n; }", "")]
  [TestCase("static void Check<T>(T v, T most) where T : IComparable<T> { Guard.ThrowIfGreaterThan(v, most); } public static int F(int n) { Check(n, 0); Check((long)n, 1L); return n; }", "")]
  [TestCase("static void Check(int n) => Guard.ThrowIfNegative(n); public static int F(int n) { Check(n); return n; }", "")]
  [TestCase("public static int F(int n) { void Check() => Guard.ThrowIfNegative(n); Check(); return n; }", "")]
  [TestCase("public static int F(int n) { Action<int> check = v => Guard.ThrowIfNegative(v); check(n); return n; }", "")]
  [TestCase("public static int F(int n) { for (Guard.ThrowIfNegative(n); n > 100; --n) { } return n; }", "")]
  [TestCase("public static int F(int n) { if (n != 0) Guard.ThrowIfNegative(n); else return 5; return n; }", "")]
  [TestCase("static void ThrowIfZero(int n) { if (n == 0) throw new InvalidOperationException(); } public static int F(int n) { ThrowIfZero(n - 1); return n; }", "")]
  [TestCase("public static int F(int n) => new Bits(n).Count;", "public sealed class Bits { public readonly int Count; public Bits(int count) { Guard.ThrowIfLessThan(count, 0); Guard.ThrowIfGreaterThan(count, 0); Count = count; } }")]
  public void Guards_StandWhereStatementsStand(string members, string types) => AgreesWithDotNet(members, types, [-5], [0], [1], [100]);

  /// <summary>Test design 4: each operand is evaluated once, the value first, also where the guard never throws.</summary>
  [TestCase("Guard.ThrowIfNegative(n++); Guard.ThrowIfEqual(n++, n++);")]
  [TestCase("uint u = 3; Guard.ThrowIfNegative(u); Guard.ThrowIfNegative(u++); n += (int)u;")]
  [TestCase("Guard.ThrowIfNegative((uint)(8 / n));")]
  [TestCase("Guard.ThrowIfNegative(checked((uint)n));")]
  [TestCase("var a = new int[1]; Guard.ThrowIfLessThan(a[n - 1], 8 / n);")]
  [TestCase("var a = new int[1]; Guard.ThrowIfLessThan(8 / n, a[n - 1]);")]
  public void Operands_AreEvaluatedOnceInOrder(string guards)
    => AgreesWithDotNet($"public static int F(int n) {{ {guards} return n; }}", "", [-3], [0], [1], [2]);

  /// <summary>Test design 4: a guard that never throws leaves nothing where its value has no effect.</summary>
  [TestCase("uint"), TestCase("char")]
  public void NegativeGuard_OfAnUnsignedValue_LeavesNothing(string type)
    => Assert.That(Body(Imported(Snippet($"public static int F({type} n) {{ Guard.ThrowIfNegative(n); return 1; }}"))).Statements, Has.Count.EqualTo(1).And.All.InstanceOf<IrReturn>());

  /// <summary>Test design 5: the parameter name is not part of the module, however it is given.</summary>
  [TestCase("n, \"n\""), TestCase("n, nameof(n)"), TestCase("n, null"), TestCase("n, paramName: \"count\""), TestCase("value: n")]
  public void ParameterName_ChangesNothing(string arguments) {
    var named = AgreesWithDotNet($"public static int F(int n) {{ Guard.ThrowIfNegative({arguments}); return n; }}", "", [-1], [0]);
    var plain = AgreesWithDotNet("public static int F(int n) { Guard.ThrowIfNegative(n); return n; }", "", [-1]);
    Assert.That(IrModuleFormat.Write(named), Is.EqualTo(IrModuleFormat.Write(plain)));
  }

  /// <summary>Test design 6: the clause .NET selects.</summary>
  [TestCase("catch (ArgumentOutOfRangeException) { return 1; } catch (ArgumentException) { return 2; }")]
  [TestCase("catch (InvalidOperationException) { return 1; } catch (ArgumentException) { return 2; }")]
  [TestCase("catch (Exception e) { return e is ArgumentOutOfRangeException ? 1 : 2; }")]
  public void Guard_IsCaughtAsInDotNet(string handlers)
    => AgreesWithDotNet($"public static int F(int n) {{ try {{ Guard.ThrowIfNegative(n); return 0; }} {handlers} }}", "", [-1], [0]);

  /// <summary>Test design 7: what the operators do not mean, and the forms outside the subset, are refused by name.</summary>
  [TestCase("double n", "Guard.ThrowIfNegative(n)", "ArgumentOutOfRangeException.ThrowIfNegative on f64")]
  [TestCase("float n", "Guard.ThrowIfLessThan(n, 1f)", "ArgumentOutOfRangeException.ThrowIfLessThan on f32")]
  [TestCase("bool n", "Guard.ThrowIfEqual(n, true)", "ArgumentOutOfRangeException.ThrowIfEqual on bool")]
  [TestCase("string n", "Guard.ThrowIfEqual(n, \"a\")", "ArgumentOutOfRangeException.ThrowIfEqual on str")]
  [TestCase("int n", "Guard.ThrowIfEqual((DayOfWeek)n, DayOfWeek.Friday)", "DayOfWeek")]
  [TestCase("int n, string name", "Guard.ThrowIfNegative(n, name)", "a parameter name that is no constant")]
  [TestCase("int n", "Guard.ThrowIfLessThan(other: 1, value: n)", "named arguments out of order")]
  [TestCase("int n", "for (var i = 0; i < 2; Guard.ThrowIfNegative(n)) ++i", "a guard as the step of a for")]
  [TestCase("object n", "ArgumentNullException.ThrowIfNull(n)", "object")]
  [TestCase("string n", "ArgumentException.ThrowIfNullOrEmpty(n)", "ArgumentException.ThrowIfNullOrEmpty")]
  public void OtherForms_AreRefusedByName(string parameters, string guard, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet($"public static int F({parameters}) {{ {guard}; return 1; }}"));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.Matches<(string Code, string Message)>(entry => entry.Code == "PLY1002" && entry.Message.Contains(named)), string.Join("; ", result.Diagnostics));
  }

}
