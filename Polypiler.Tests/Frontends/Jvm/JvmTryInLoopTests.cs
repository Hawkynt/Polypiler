using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Tests.Backends.Jvm;

namespace Polypiler.Tests.Frontends.Jvm;

/// <summary>
/// <c>try</c> ranges in loops, branches and switches read from the classes javac writes (#2992). The oracle is java,
/// which runs the same class on the same arguments.
/// </summary>
[TestFixture, Category("Slow")]
public sealed class JvmTryInLoopTests {

  private const int Arguments = 9;

  // How deep the frontend nests statements before it writes a dispatcher.
  private const int MaximumDepth = 100;

  private static readonly string[] _nested = [
    // Test design 1
    "static int fallsThrough(int n) { int s = 0, i = 0; while (i < n) { try { s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } i++; } return s; }",
    // Test design 2
    "static int withContinue(int n) { int s = 0, i = 0; while (i < n) { i++; try { s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } if (i == 4) continue; s++; } return s; }",
    "static int withBreak(int n) { int s = 0, i = 0; while (i < n) { i++; try { s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } if (i == 5) break; s++; } return s; }",
    // Test design 3
    "static int breakInTry(int n) { int s = 0, i = 0; while (i < n) { i++; try { s += 10 / (i - 2); if (i == 6) break; } catch (ArithmeticException e) { s += 1000; continue; } s++; } return s; }",
    "static int continueInTry(int n) { int s = 0, i = 0; while (i < n) { i++; try { s += 10 / (i - 2); if (i == 6) continue; s += 3; } catch (ArithmeticException e) { s += 1000; } s++; } return s; }",
    "static int breakInHandler(int n) { int s = 0; for (int i = 0; i < n; i++) { try { s += 10 / (i - 4); } catch (ArithmeticException e) { s += 1000; break; } s++; } return s; }",
    "static int returnInHandler(int n) { int s = 0; for (int i = 0; i < n; i++) { try { s += 10 / (i - 4); } catch (ArithmeticException e) { return s + 1000; } s++; } return s; }",
    // Test design 4
    "static int nestedLoops(int n) { int s = 0; for (int i = 0; i < n; i++) { for (int j = 0; j < 3; j++) { try { s += 10 / (i - j); } catch (ArithmeticException e) { s += 1000; if (i == 2) break; } s++; } } return s; }",
    "static int leftByHandler(int n) { int s = 0, i = n; while (true) { try { s += 10 / i; } catch (ArithmeticException e) { break; } i--; } return s; }",
    // Test design 5
    "static int branchFirst(int n) { int s = n, i = 0; do { i++; if (s > 5) s = s * 3 + n; else s += 1; } while (i < 4); return s; }",
    "static int branchFirstInTry(int n) { int s = n, i = 0; do { i++; if ((i & 1) != 0) { try { s += 60 / (n - 2); } catch (ArithmeticException e) { s ^= 7; } } } while (i < 4); return s; }",
    // Test design 6
    "static int aroundLoop(int n) { int s = 0; try { int i = 0; while (i < n) { i++; s += 10 / (i - 5); if (s == 77) continue; s++; } } catch (ArithmeticException e) { s += 1000; } return s; }",
    "static int tryInTry(int n) { int s = 0; for (int i = 0; i < n; i++) { try { try { s += 10 / (i - 2); } catch (ArithmeticException e) { s += 100 / (i - 2); } s += 7; } catch (ArithmeticException e) { s += 1000; } } return s; }",
    "static int withFinally(int n) { int s = 0; for (int i = 0; i < n; i++) { try { s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } finally { s += 5; } } return s; }",
    "static int twoHandlers(int n) { int[] a = { 3, 0, 5 }; int s = 0; for (int i = 0; i < n; i++) { try { s += 10 / a[i]; } catch (ArithmeticException e) { s += 1000; } catch (ArrayIndexOutOfBoundsException e) { s += 7; } } return s; }",
    "static int returned(int n) { try { return 10 / (n - 4); } catch (ArithmeticException e) { n += 1000; } return n; }",
    "static int nothingCaught(int n) { int s = 0; while (n > 0) { try { s += 10 / (n - 4); } catch (ArithmeticException e) { } n--; } return s; }",
    // Test design 7
    "static int startsWithTry(int n) { int s = 0, i = 0; do { try { s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } i++; } while (i < n); return s; }",
    "static int loopStartsTry(int n) { int s = 0, i = 0; try { while (i < n) { s += 10 / (i - 4); i++; } } catch (ArithmeticException e) { s += 1000; } return s; }",
    // Test design 11
    "static int behindTry(int n) { int s = 0, i = 0; while (i < n) { try { s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } s += 100 / (i - 7); i++; } return s; }",
    "static int otherClass(int n) { int[] a = { 3, 0, 5 }; int s = 0; for (int i = 0; i < n; i++) { try { s += 10 / a[i]; } catch (ArithmeticException e) { s += 1000; } } return s; }"
  ];

  private static readonly string[] _dispatched = [
    // Test design 3: a loop with two ways out.
    "static int returnInTry(int n) { int s = 0; for (int i = 0; i < n; i++) { try { if (i == 3) return s; s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } } return -s; }",
    // Test design 2
    "static int withSwitch(int n) { int s = 0; for (int i = 0; i < n; i++) { switch (i) { case 0: s++; break; case 3: return s; default: try { s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } } } return -s; }",
    "static int withAll(int n) { int s = 0, i = 0; while (i < n) { i++; try { s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } if (i == 4) continue; switch (i) { case 1: s += 100; break; case 2: case 3: s += 5; break; default: s -= 7; break; } if (i == 5) break; } return s; }",
    // Test design 3 and 6: the code of finally stands between two parts of the range.
    "static int returnThroughFinally(int n) { int s = 0; for (int i = 0; i < n; i++) { try { if (i == 5) return s; s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } finally { s += 5; } } return -s; }",
    "static int leavesBothLoops(int n) { int s = 0; outer: for (int i = 0; i < n; i++) { for (int j = 0; j < 4; j++) { try { s += 10 / (i - j); if (s > 5000) break outer; } catch (ArithmeticException e) { s += 1000; continue outer; } finally { s++; } } s += 3; } return s; }",
    "static int rangesInDispatcher(int n) { int[] a = { 3, 0, 5 }; int s = 0; for (int i = 0; i < n; i++) { try { try { if (i == 4) return s; s += 10 / a[i]; } catch (ArithmeticException e) { s += 100 / (i - 1); } } catch (ArithmeticException e) { s += 1000; } catch (RuntimeException e) { s += 7; } if (i == 6) break; } return -s; }",
    // Test design 9: 24 branches, each of which would write all code behind it twice.
    $"static int doubles(int n) {{ int s = n; {string.Concat(Enumerable.Range(0, 24).Select(at => $"if ((n & {at % 7 + 1}) != 0) {{ if (s == {at * 5 + 100}) return {at}; }} s += {at}; "))}return s; }}",
    // Test design 8
    EarlyReturns("overTheLimit", MaximumDepth),
    // Test design 11
    "static int behindTryInDispatcher(int n) { int s = 0; for (int i = 0; i < n; i++) { try { if (i == 20) return s; s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } if (i == 30) break; s += 100 / (i - 7); } return -s; }"
  ];

  private static readonly string[] _atTheLimit = [EarlyReturns("atTheLimit", MaximumDepth - 1)];

  private static readonly Lazy<(IrModule Module, IReadOnlyDictionary<string, string> Java)> _loops = new(() => {
    string[] methods = [.. _nested, .. _dispatched, .. _atTheLimit];
    var bytes = JvmTestHarness.CompileClass("Loops", $"public class Loops {{\n{string.Join('\n', methods.Select(method => "public " + method))}\n}}\n");
    var calls = string.Concat(methods.Select(NameOf).Select(name =>
      $$"""System.out.print("{{name}}"); for (int n = 0; n < {{Arguments}}; n++) { Object r; try { r = Loops.{{name}}(n); } catch (ArithmeticException e) { r = "DivideByZeroException"; } catch (ArrayIndexOutOfBoundsException e) { r = "IndexOutOfRangeException"; } System.out.print(" " + r); } System.out.println(); """));
    var output = JvmTestRunner.RunHarness([new GeneratedFile("Loops.class", "") { BinaryContent = bytes }], $"public class Harness {{ public static void main(String[] args) {{ {calls} }} }}");
    return (JvmTestHarness.ImportAndVerify("Loops.class", bytes), output.Split('\n').Select(line => line.Split(' ', 2)).ToDictionary(line => line[0], line => line[1]));
  });

  private static string EarlyReturns(string name, int count)
    => $"static int {name}(int n) {{ {string.Concat(Enumerable.Range(0, count).Select(at => $"if (n == {at}) return {at * 3}; "))}return -1; }}";

  private static string NameOf(string method) => Regex.Match(method, @"static int (\w+)").Groups[1].Value;

  private static IEnumerable<string> Nested() => _nested.Concat(_atTheLimit).Select(NameOf);

  private static IEnumerable<string> Dispatched() => _dispatched.Select(NameOf);

  private static string Interpreted(IrModule module, string name)
    => string.Join(' ', Enumerable.Range(0, Arguments).Select(n => {
      try {
        return IrInterpreter.Call(module, name, [n])?.ToString();
      } catch (IrException thrown) {
        return thrown.Class.Name;
      }
    }));

  private static bool IsDispatched(IrModule module, string name)
    => module.Functions.Single(function => function.Name == name).Locals.Any(local => local.Name.StartsWith("__pc_", StringComparison.Ordinal));

  [TestCaseSource(nameof(Nested))]
  public void Method_ThatNests_GivesWhatJavaGives_WithoutADispatcher(string name) {
    var (module, java) = _loops.Value;
    Assert.That(Interpreted(module, name), Is.EqualTo(java[name]));
    Assert.That(IsDispatched(module, name), Is.False);
  }

  [TestCaseSource(nameof(Dispatched))]
  public void Method_ThatDoesNotNest_GivesWhatJavaGives_FromADispatcher(string name) {
    var (module, java) = _loops.Value;
    Assert.That(Interpreted(module, name), Is.EqualTo(java[name]));
    Assert.That(IsDispatched(module, name), Is.True);
  }

  /// <summary>
  /// Test design 10: control flow javac does not write: <c>int f(int n)</c> from its bytes, in a class of version 50, which java runs without
  /// stack map frames.
  /// </summary>
  private static IEnumerable<TestCaseData> Assembled() {
    // s = 0; if (n != 5) { try { s += 10 / (n - 2); mid: s += 10 / (n - 5); } catch { s += 100; } } else goto mid; return s;
    yield return new TestCaseData(new byte[] {
      0x03, 0x3C, 0x1A, 0x08, 0x9F, 0x00, 0x0C, 0x1B, 0x10, 0x0A, 0x1A, 0x05, 0x64, 0x6C, 0x60, 0x3C,
      0x1B, 0x10, 0x0A, 0x1A, 0x08, 0x64, 0x6C, 0x60, 0x3C, 0x1B, 0xAC, 0x57, 0x84, 0x01, 0x64, 0x1B, 0xAC
    }, new[] { (7, 25, 27) }, true).SetArgDisplayNames("a jump into the middle of a range");
    // s = 0; try { s += 7; mid: return 10 / (n - 2) + s; } catch { s += 100; n++; goto mid; }
    yield return new TestCaseData(new byte[] {
      0x03, 0x3C, 0x84, 0x01, 0x07, 0x10, 0x0A, 0x1A, 0x05, 0x64, 0x6C, 0x1B, 0x60, 0xAC, 0x57, 0x84, 0x01, 0x64, 0x84, 0x00, 0x01, 0xA7, 0xFF, 0xF0
    }, new[] { (2, 13, 14) }, true).SetArgDisplayNames("a handler that goes back into its range");
    // s = 0; again: try { return 10 / (n - 2) + s; } catch { s += 100; n++; goto again; }
    yield return new TestCaseData(new byte[] {
      0x03, 0x3C, 0x10, 0x0A, 0x1A, 0x05, 0x64, 0x6C, 0x1B, 0x60, 0xAC, 0x57, 0x84, 0x01, 0x64, 0x84, 0x00, 0x01, 0xA7, 0xFF, 0xF0
    }, new[] { (2, 10, 11) }, false).SetArgDisplayNames("a handler that goes back to the start of its range");
    // s = 0; try { return 10 / (n - 2); } catch { again: try { s++; return 20 / (s - 1); } catch { goto again; } }
    yield return new TestCaseData(new byte[] {
      0x03, 0x3C, 0x10, 0x0A, 0x1A, 0x05, 0x64, 0x6C, 0xAC, 0x57, 0x84, 0x01, 0x01, 0x10, 0x14, 0x1B, 0x04, 0x64, 0x6C, 0xAC
    }, new[] { (2, 8, 9), (9, 19, 9) }, true).SetArgDisplayNames("a handler that protects itself");
    // if (n < 0) for (;;); try { return 10 / n; } catch { return 5; }
    yield return new TestCaseData(new byte[] {
      0x1A, 0x9C, 0x00, 0x06, 0xA7, 0x00, 0x00, 0x10, 0x0A, 0x1A, 0x6C, 0xAC, 0x57, 0x08, 0xAC
    }, new[] { (7, 11, 12) }, false).SetArgDisplayNames("a jump to itself");
  }

  [TestCaseSource(nameof(Assembled))]
  public void Method_JavacDoesNotWrite_GivesWhatJavaGives(byte[] code, (int Start, int End, int Handler)[] ranges, bool dispatched) {
    var builder = new JvmTestHarness.SyntheticClassBuilder().SetVersion(50);
    builder.SetClasses(builder.AddClass("Assembled"), builder.AddClass("java/lang/Object"));
    builder.AddMethod(0x0009, builder.AddUtf8("f"), builder.AddUtf8("(I)I"), (builder.AddUtf8("Code"), JvmTestHarness.SyntheticClassBuilder.BuildCodeAttribute(
      5, 2, code, [.. ranges.Select(range => ((ushort)range.Start, (ushort)range.End, (ushort)range.Handler, (ushort)0))])));
    var bytes = builder.Build();
    var java = JvmTestRunner.RunHarness([new GeneratedFile("Assembled.class", "") { BinaryContent = bytes }],
      $$"""public class Harness { public static void main(String[] args) { for (int n = 0; n < {{Arguments}}; n++) System.out.print(Assembled.f(n) + " "); } }""");
    var module = JvmTestHarness.ImportAndVerify("Assembled.class", bytes);
    Assert.That(Interpreted(module, "f"), Is.EqualTo(java.Trim()));
    Assert.That(IsDispatched(module, "f"), Is.EqualTo(dispatched));
  }

  /// <summary>A target that wants a value on every way out of a method refuses one whose last loop has a condition.</summary>
  [Test]
  public void Dispatcher_OverTheWholeMethod_LeavesItsEndUnreachable() {
    var method = _loops.Value.Module.Functions.Single(function => function.Name == "overTheLimit");
    Assert.That(method.Body.Statements[^1], Is.InstanceOf<IrWhile>());
    Assert.That(((IrWhile)method.Body.Statements[^1]).Condition, Is.EqualTo(new IrConst(IrType.Bool, 1)));
  }

}
