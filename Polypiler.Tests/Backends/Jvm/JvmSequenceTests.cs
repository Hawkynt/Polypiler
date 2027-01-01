using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Lazy sequences (#4400): the body of an iterator function runs only as far as its consumer asks, a restartable one runs
/// anew for every loop, and closing a cursor runs the finally blocks it waits in. The oracles are .NET for the C# fixture,
/// node for the JavaScript one and the interpreter for the modules of this file.
/// </summary>
[TestFixture]
public sealed class JvmSequenceTests {

  private static readonly string[] Profiles = ["jvm/8", "jvm/21"];

  /// <summary>Runs calls of public functions of a module and gives a line for each: the result, or <c>throws</c>.</summary>
  private static string[] Outcomes(IrModule imported, string profile, IEnumerable<(string Name, string Arguments)> calls) {
    var parsed = JvmProfile.Parse(profile);
    var module = JvmEmitter.Legalize(imported, () => PrecomputedImplementations.Module, parsed);
    var lines = calls.Select(call => $"    try {{ System.out.println({imported.Name}.{call.Name}({call.Arguments})); }} catch (RuntimeException e) {{ System.out.println(\"throws\"); }}");
    return Lines(RunHarness(JvmEmitter.Emit(module, parsed), $$"""
      public class Harness {
        public static void main(String[] args) {
      {{string.Join('\n', lines)}}
        }
      }
      """));
  }

  private static string[] Lines(string output) => output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

  private static string Show(object? value) => value switch {
    bool truth => truth ? "true" : "false",
    _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!
  };

  private static string Interpreted(IrModule module, string name) {
    try {
      return Show(IrInterpreter.Call(module, name, []));
    } catch (Exception) {
      return "throws";
    }
  }

  private static IrModule Imported(string source) {
    var imported = CSharpFrontend.Import("M.cs", source);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  }

  [TestCaseSource(nameof(Profiles))]
  public void CSharpFixture_ComputesWhatDotNetComputes(string profile) {
    var calls = SequenceFixtures.Calls().ToList();

    var outcomes = Outcomes(SequenceFixtures.Imported(), profile, calls.Select(call => (call.Method, string.Join(", ", call.Arguments.Select(Show)))));

    Assert.That(outcomes, Is.EqualTo(calls.Select(call => Show(SequenceFixtures.Compiled(call.Method).Invoke(null, call.Arguments)))));
  }

  /// <summary>The expected values are node's (22.23.3).</summary>
  [TestCaseSource(nameof(Profiles))]
  public void ScriptFixture_ComputesWhatNodeComputes(string profile) {
    (string Call, string Argument, long Expected)[] cases = [
      ("delegated", "", 567), ("earlyBreak", "", 57189), ("fibSum", "0", 0), ("fibSum", "1", 0),
      ("fibSum", "3", 2), ("fibSum", "4", 4), ("fibSum", "5", 7), ("fibSum", "10", 88),
      ("fibSum", "47", 512559679), ("fromArray", "", 4567), ("full", "", 718283896), ("nestedClose", "", 189),
      ("nestedFull", "", 128339), ("objects", "", 34), ("returned", "", 71292), ("throwInside", "", 7194),
      ("truths", "", 121), ("twice", "", 3)
    ];

    var outcomes = Outcomes(SequenceFixtures.ImportedScript(), profile, cases.Select(one => (one.Call, one.Argument)));

    Assert.That(outcomes.Select(text => (long)double.Parse(text, System.Globalization.CultureInfo.InvariantCulture)), Is.EqualTo(cases.Select(one => one.Expected)));
  }

  /// <summary>Every form of an iterator the IR has: its loops, switches, lists, maps, closures and delegations.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Module_ComputesWhatTheInterpreterComputes(string profile) {
    var module = SequenceModules.Module();
    var names = SequenceModules.Calls().Select(call => call.Method).ToList();

    Assert.That(Outcomes(module, profile, names.Select(name => (name, ""))), Is.EqualTo(names.Select(name => Interpreted(module, name))));
  }

  /// <summary>What a body keeps over a yield, and the ways out of it; every function gives a number.</summary>
  private const string Bodies = """
    using System;
    using System.Collections.Generic;
    public struct Pair { public int A; public long B; }
    public class Shape {
      public int Size;
      public virtual IEnumerable<int> Sides() { yield return this.Size; this.Size += 1; yield return this.Size; }
      public virtual void Grow(int by) { this.Size += by; }
      public virtual int Area(byte a, long b) { return this.Size * a + (int)b; }
      public static IEnumerable<int> Two(int a) { yield return a; yield return a + 1; }
    }
    public sealed class Square : Shape {
      public override IEnumerable<int> Sides() { foreach (var side in base.Sides()) yield return side * 10; base.Grow(3); yield return base.Area(200, 7); }
      public override void Grow(int by) { this.Size += by * 100; }
      public override int Area(byte a, long b) { Func<int> area = () => base.Area(a, b) + base.Area(1, 1); return area(); }
    }
    public static class M {
      static IEnumerable<double> Kinds(byte b, sbyte s, ushort u, char c, bool t, uint w, long l, float f, double d, string text, int[] a) {
        for (var i = 0; i < 2; ++i) {
          yield return b; yield return s; yield return u; yield return c; yield return t ? 1 : 0; yield return w;
          yield return l; yield return f; yield return d; yield return text.Length; yield return a[i];
          b += 100; s -= 100; u += 60000; c++; t = !t; w += 4000000000; l *= 3; f /= 2; d *= 2; text = text + "x";
        }
      }
      public static long Kept() {
        var sum = 0.0;
        foreach (var v in Kinds(200, -100, 65000, 'a', true, 4000000000, 1L << 40, 1.5f, 0.25, "ab", new[] { 3, 5 })) sum = sum * 1.25 + v;
        return (long)(sum * 64);
      }
      static IEnumerable<Pair> Pairs(Pair p) { p.A++; yield return p; p.A += 10; p.B += 5; yield return p; }
      public static long Structs() {
        var p = new Pair(); p.A = 1; p.B = 2;
        var s = Pairs(p);
        p.A = 100;
        long sum = 0;
        foreach (var v in s) { var w = v; w.A += 1000; sum = sum * 100000 + w.A + w.B; }
        foreach (var v in s) sum += v.A;
        return sum + p.A;
      }
      static IEnumerable<int> Loud(int[] t, int n) {
        try {
          for (var i = 0; i < n; ++i) { try { yield return i; } finally { t[0] = t[0] * 10 + 1; } }
        } finally { t[0] = t[0] * 10 + 2; if (n > 3) throw new InvalidOperationException("late"); }
        t[0] = t[0] * 10 + 3;
      }
      public static int ThrowingClose() {
        var t = new int[1];
        try { foreach (var v in Loud(t, 4)) if (v == 1) break; } catch (InvalidOperationException) { t[0] = t[0] * 10 + 7; }
        return t[0];
      }
      public static int ThrowingEnd() {
        var t = new int[1];
        try { foreach (var v in Loud(t, 4)) t[0] += v; } catch (InvalidOperationException) { t[0] = t[0] * 10 + 7; }
        return t[0];
      }
      public static int Continued() { var t = new int[1]; foreach (var v in Loud(t, 3)) { if (v == 1) continue; t[0] += v; } return t[0]; }
      static int Inside(int[] t) { foreach (var v in Loud(t, 3)) foreach (var w in Loud(t, 2)) if (v + w == 2) return v * 10 + w; return -1; }
      public static int ReturnedFromTwo() { var t = new int[1]; var r = Inside(t); return t[0] * 100 + r; }
      public static int LeftUnhandled() { var t = new int[1]; foreach (var v in Loud(t, 3)) if (v == 1) throw new ArgumentException("x"); return t[0]; }
      static IEnumerable<int> Endless() { var i = 0; while (true) yield return i++; }
      public static int FromEndless() { var sum = 0; foreach (var v in Endless()) { if (v > 100) break; sum += v; } return sum; }
      public static int Methods() {
        Shape shape = new Square(); shape.Size = 3;
        var sum = 0;
        foreach (var v in shape.Sides()) sum = sum * 100 + v;
        foreach (var v in Shape.Two(5)) sum += v;
        return sum + shape.Area(250, 9);
      }
      static IEnumerable<int> Counting(List<int> list) { foreach (var v in list) yield return v; }
      public static int Changed() { var list = new List<int> { 1, 2, 3 }; var sum = 0; foreach (var v in Counting(list)) { sum += v; list.Add(v); } return sum; }
      static IEnumerable<int> Conditional(int n) { if (n == 0) yield break; yield return n > 1 ? n : -n; switch (n) { case 1: yield return 10; break; case 2: yield return 20; goto case 1; default: yield break; } yield return 30; }
      public static int Chosen() { var sum = 0; for (var n = 0; n < 4; ++n) foreach (var v in Conditional(n)) sum = sum * 3 + v; return sum; }
    }
    """;

  private static readonly string[] BodyNames = ["Kept", "Structs", "ThrowingClose", "ThrowingEnd", "Continued", "ReturnedFromTwo", "LeftUnhandled", "FromEndless", "Methods", "Changed", "Chosen"];

  [TestCaseSource(nameof(Profiles))]
  public void Body_KeepsItsLocalsAndLeavesItsTries(string profile) {
    var module = Imported(Bodies);

    Assert.That(Outcomes(module, profile, BodyNames.Select(name => (name, ""))), Is.EqualTo(BodyNames.Select(name => Interpreted(module, name))));
  }

  /// <summary>Two values of every kind an element may have, through an iterator, a loop over an array and an array kept as a sequence.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Element_KeepsItsValue(string profile) {
    (string Name, IrExpr First, IrExpr Second)[] kinds = [
      ("Bool", B(true), B(false)), ("I8", C(IrType.I8, -128), C(IrType.I8, 127)), ("U8", C(IrType.U8, 255), C(IrType.U8, 128)),
      ("I16", C(IrType.I16, -32768), C(IrType.I16, 5)), ("U16", C(IrType.U16, 65535), C(IrType.U16, 32768)),
      ("I32", I(int.MinValue), I(int.MaxValue)), ("U32", U32(uint.MaxValue), U32(0)), ("I64", I64(long.MinValue), I64(1)), ("U64", U64(ulong.MaxValue), U64(1)),
      ("F32", F32(1.5f), F32(-0.25f)), ("F64", F64(1e300), F64(-2.5))
    ];
    var functions = new List<IrFunction>();
    foreach (var (name, first, second) in kinds) {
      var sequence = IrType.Sequence(first.Type, true);
      var array = IrType.Array(first.Type);
      functions.Add(new("Of" + name, false, sequence, [], [], Block(new IrYield(first), new IrYield(second))));
      var (row, kept, v, w, u, code) = (L("row", array), L("kept", sequence), L("v", first.Type), L("w", first.Type), L("u", first.Type), L("code", IrType.I32));
      // Numbers narrower than 32 bits are compared as i32.
      IrExpr Wide(IrExpr value) => value.Type.Representation is var type && (type == IrType.I8 || type == IrType.U8 || type == IrType.I16 || type == IrType.U16) ? new IrConvert(IrType.I32, value) : value;
      IrStmt Note(IrLocal value) => new IrAssign(code, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(code), I(3)), new IrConditional(Bin(IrBinaryOp.Equal, Wide(R(value)), Wide(first)), I(1), new IrConditional(Bin(IrBinaryOp.Equal, Wide(R(value)), Wide(second)), I(2), I(0)))));
      functions.Add(new(name, true, IrType.I32, [], [row, kept, v, w, u, code], Block(
        new IrDeclare(code, I(0)),
        new IrDeclare(row, new IrNewArray(array, I(2))),
        new IrStore(R(row), I(0), first),
        new IrStore(R(row), I(1), second),
        new IrDeclare(kept, new IrArraySequence(R(row))),
        new IrForEachSequence(v, new IrCall("Of" + name, sequence, []), Block(Note(v))),
        new IrForEachSequence(w, new IrArraySequence(R(row)), Block(Note(w))),
        new IrForEachSequence(u, R(kept), Block(Note(u))),
        new IrReturn(R(code)))));
    }

    // 1 2 1 2 1 2 as digits of base 3.
    Assert.That(Outcomes(new("M", functions), profile, kinds.Select(kind => (kind.Name, ""))), Is.EqualTo(kinds.Select(_ => "455")));
  }

  /// <summary>A return without a value ends the sequence, as a yield break does, and runs the finally block.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Return_EndsTheSequence(string profile) {
    var trace = IrType.Array(IrType.I32);
    var sequence = IrType.Sequence(IrType.I32, true);
    var (t, u, v) = (L("t", trace), L("u", trace), L("v", IrType.I32));
    var module = new IrModule("M", [
      new("G", false, sequence, [t], [], Block(new IrTry(Block(new IrYield(I(4)), new IrReturn(null)), [], Block(new IrStore(R(t), I(0), I(50)))))),
      new("F", true, IrType.I32, [], [u, v], Block(
        new IrDeclare(u, new IrNewArray(trace, I(1))),
        new IrForEachSequence(v, new IrCall("G", sequence, [R(u)]), Block(new IrStore(R(u), I(0), R(v)))),
        new IrReturn(new IrArrayLoad(R(u), I(0)))))
    ]);

    Assert.That(Outcomes(module, profile, [("F", "")]), Is.EqualTo(new[] { "50" }));
  }

  /// <summary>A lambda that gives a sequence it did not make returns it: it is no iterator function.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Lambda_GivesASequence(string profile) {
    var sequence = IrType.Sequence(IrType.I32, true);
    var (made, g, v) = (L("made", IrType.Function(sequence, IrType.I32)), L("n", IrType.I32), L("v", IrType.I32));
    var (n, sum) = (L("n", IrType.I32), L("sum", IrType.I32));
    var module = new IrModule("M", [
      new("G", false, sequence, [n], [], Block(new IrYield(R(n)), new IrYield(I(4)))),
      new("F", true, IrType.I32, [], [made, sum, v], Block(
        new IrDeclare(made, IrLambda.Of([g], sequence, [], Block(new IrReturn(new IrCall("G", sequence, [R(g)]))))),
        new IrDeclare(sum, I(0)),
        new IrForEachSequence(v, new IrInvoke(sequence, R(made), [I(3)]), Block(new IrAssign(sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(sum), I(10)), R(v))))),
        new IrReturn(R(sum))))
    ]);

    Assert.That(Outcomes(module, profile, [("F", "")]), Is.EqualTo(new[] { "34" }));
  }

  /// <summary>An exported sequence is an <c>Iterable</c> of Java with boxed values, and asks its body for no value too early.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void ExportedSequence_IsAnIterableOfJava(string profile) {
    var parsed = JvmProfile.Parse(profile);
    var imported = Imported("""
      using System.Collections.Generic;
      public static class M {
        public static IEnumerable<int> Up(int[] t, int n) { for (var i = 0; i < n; ++i) { t[0]++; yield return i; } }
        public static IEnumerable<string> Words() { yield return "a"; yield return "b"; }
      }
      """);
    var module = JvmEmitter.Legalize(imported, () => PrecomputedImplementations.Module, parsed);

    var output = RunHarness(JvmEmitter.Emit(module, parsed), """
      public class Harness {
        public static void main(String[] args) {
          int[] t = { 0 };
          Iterable<?> up = M.Up(t, 3);
          System.out.println(t[0]);
          for (Object v : up) System.out.println(v.getClass().getSimpleName() + v + t[0]);
          java.util.Iterator<?> it = up.iterator();
          System.out.println(it.hasNext() + " " + it.hasNext() + " " + t[0]);
          System.out.println("" + it.next() + it.next() + it.next() + it.hasNext() + t[0]);
          try { it.next(); } catch (java.util.NoSuchElementException e) { System.out.println("end"); }
          for (Object v : M.Words()) System.out.println(v);
        }
      }
      """);

    Assert.That(Lines(output), Is.EqualTo(new[] { "0", "Integer01", "Integer12", "Integer23", "true true 4", "012false6", "end", "a", "b" }));
  }

}
