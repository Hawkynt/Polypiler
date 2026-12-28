using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Batch;

[TestFixture]
public sealed class DosBatchTranslationTests {

  [Test]
  public void TranslatesThePinnedWrapKernelToStandaloneDosBatch() {
    var fixture = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "batch", "dos622", "DosWrap.cs");
    var (status, errors, bytes, manifest) = Translate(File.ReadAllText(fixture));
    Assert.That(status, Is.Zero, errors);
    Assert.That(bytes, Is.Not.Null);
    using var parsed = JsonDocument.Parse(manifest!);
    var target = parsed.RootElement.GetProperty("target");
    Assert.That(target.GetProperty("profile").GetString(), Is.EqualTo("dos622"));
    Assert.That(target.GetProperty("runtime").GetString(), Is.EqualTo("command.com"));
    Assert.That(bytes!.All(value => value < 128), Is.True);
    var script = Encoding.ASCII.GetString(bytes!);
    Assert.That(script, Does.EndWith("\r\n"));
    var lines = script.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    var labels = lines.Where(line => line.StartsWith(':')).Select(line => line[1..]).ToArray();
    Assert.That(labels, Is.All.Length.LessThanOrEqualTo(8));
    Assert.That(labels.Distinct(StringComparer.OrdinalIgnoreCase).Count(), Is.EqualTo(labels.Length));
    Assert.That(lines.Count(line => line.StartsWith("ECHO PLYRESULT=", StringComparison.Ordinal)), Is.EqualTo(1));
    foreach (var line in lines) {
      Assert.That(line, Does.StartWith(":").Or.EqualTo("@ECHO OFF").Or.StartWith("SET ")
        .Or.StartWith("IF ").Or.StartWith("GOTO ").Or.StartWith("FOR ").Or.StartWith("ECHO PLYRESULT=")
        .Or.EqualTo("ECHO PLYERR=UnknownEntryPoint").Or.EqualTo("SHIFT"));
      Assert.That(line.Length, Is.LessThanOrEqualTo(127));
      Assert.That(line.IndexOfAny(['\r', '\n']), Is.EqualTo(-1));
    }
    // The addition is AddLimbs32 of the limb library, unrolled over its eight digits (#2234, ADR 0303).
    Assert.That(lines.Length, Is.LessThan(3000), "Compacted DosWrap should not emit a 512-label adder table.");

    var sim = Dos622Simulator.Run(script);
    Assert.That(sim.ResultHex, Is.EqualTo("80000000"));
  }

  [TestCase("[System.Runtime.InteropServices.DllImport(\"geom\")] private static extern int f(int x); public static int Run() => f(1);", "foreign native interop")]
  [TestCase("public static double Run() => 1.5;", "f64")]
  [TestCase("public static float Run() => 1.5f;", "f32")]
  [TestCase("public static int Run() { System.Console.WriteLine(\"\\u00E9\"); return 0; }", "non-ASCII")]
  [TestCase("public static int Run() { System.Console.WriteLine(\"a<b\"); return 0; }", "cannot be safely emitted")]
  public void RefusesUnsupportedOperationsBeforeOpeningTheOutputDirectory(string method, string detail) {
    var (status, errors, bytes, _) = Translate($"public static class Kernel {{ {method} }}");
    Assert.That(status, Is.EqualTo(TranslateCommand.UnsupportedConstruct), errors);
    Assert.That(errors, Does.Contain("PLY2851").And.Contain(detail));
    Assert.That(bytes, Is.Null);
  }

  [Test]
  public void RefusesBigIntForeignAndUnsupportedIntrinsics() {
    var bigParam = new IrLocal("x", IrType.BigInt);
    var bigMod = new IrModule("Big", [new IrFunction("Run", true, IrType.BigInt, [bigParam], [], new([new IrReturn(new IrLocalRef(bigParam))]))]);
    Assert.That(DosBatchEmitter.Check(bigMod), Has.One.Matches<Diagnostic>(d => d.Code == "PLY2851"));

    var regexMod = new IrModule("Reg", [new IrFunction("Run", true, IrType.Bool, [], [],
      new([new IrReturn(new IrIntrinsic(IrIntrinsicOp.RegexTest, IrType.Bool, [new IrStrConst("a"), new IrStrConst("a"), new IrStrConst("")]))]))]);
    Assert.That(DosBatchEmitter.Check(regexMod), Has.One.Matches<Diagnostic>(d => d.Code == "PLY2851"));

    var nativeShowcase = Path.Combine(PrototypeFixture.RepositoryRoot, "docs", "showcase", "19-native-interop.cs");
    var imported = CSharpFrontend.Import("19-native-interop.cs", File.ReadAllText(nativeShowcase));
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(DosBatchEmitter.Check(imported.Module!), Has.One.Matches<Diagnostic>(d => d.Code == "PLY2851"));
  }

  [Test]
  public void ReportIsSharedAndCompactCrumbAdderCoversEveryCrumbAndCarry() {
    var (_, _, output, _) = Translate("public static class Kernel { public static int Run() { int x = 42; return x + 1; } }");
    Assert.That(output, Is.Not.Null);
    var lines = Encoding.ASCII.GetString(output!).Split("\r\n");
    var table = lines.Select((line, index) => (line, index))
      .Where(entry => entry.line.StartsWith(":CA", StringComparison.Ordinal)).ToDictionary(entry => entry.line, entry => entry.index);
    Assert.That(table.Count, Is.EqualTo(32));
    for (var left = 0; left < 4; ++left)
      for (var right = 0; right < 4; ++right)
        for (var carry = 0; carry <= 1; ++carry) {
          var index = table[$":CA{left}{right}{carry}"];
          var quotient = Math.DivRem(left + right + carry, 4, out var remainder);
          Assert.That(lines[(index + 1)..(index + 4)], Is.EqualTo(new[] { $"SET PLYD={remainder}", $"SET PLYC={quotient}", "GOTO %ZU%" }));
        }
  }

  [Test]
  public void PreservesVerificationDiagnosticsAndRefusesToEmitInvalidIr() {
    var body = new IrBlock([new IrReturn(new IrConst(IrType.Bool, 1))]);
    var module = new IrModule("Kernel", [new("Run", true, IrType.I32, [], [], body)], []);
    var expected = IrVerifier.Verify(module);
    Assert.That(expected, Is.Not.Empty);
    Assert.That(DosBatchEmitter.Check(module).Select(item => item.Message), Is.EqualTo(expected.Select(item => item.Message)));
    Assert.That(() => DosBatchEmitter.Emit(module), Throws.ArgumentException.With.Message.Contains(expected[0].Message));
  }

  [Test]
  public void RefusesAnIrKernelWithNoResult() {
    var module = new IrModule("Kernel", [new("Run", true, IrType.I32, [], [], new([]))], []);
    Assert.That(DosBatchEmitter.Check(module).Single().Message, Does.Contain("kernel with no Int32 return"));
  }

  [TestCase(494, true)]
  [TestCase(495, true)]
  [TestCase(496, false)]
  public void BudgetsGeneratedEntriesWithRoomForTheCaller(int count, bool fits) {
    var locals = string.Concat(Enumerable.Range(0, count).Select(i => $"int x{i} = {i};"));
    var (status, errors, bytes, _) = Translate($"public static class Kernel {{ public static int Run() {{ {locals} return x{count - 1}; }} }}");
    Assert.That(status, Is.EqualTo(fits ? 0 : TranslateCommand.UnsupportedConstruct), errors);
    if (fits)
      Assert.That(bytes, Is.Not.Null);
    else {
      Assert.That(bytes, Is.Null);
      Assert.That(errors, Does.Contain("PLY2851").And.Contain("generated environment exceeds 32768 bytes"));
    }
  }

  [Test, Category("Slow")]
  public void ExecutesAllEighteenShowcaseFilesAccuratelyInPureDos622() {
    // 01-operators-and-checked.cs
    var s01 = EmitShowcase("01-operators-and-checked.cs");
    var expectedMix = unchecked((System.Numerics.BitOperations.RotateLeft(0x12345678u, 7) ^ 0x9E3779B9u) * 0x85EBCA6Bu);
    Assert.That(Dos622Simulator.Run(s01, $"Mix {HexArg(0x12345678u)} {HexArg(7)}").ResultU32, Is.EqualTo(expectedMix));
    Assert.That(Dos622Simulator.Run(s01, $"SafeAdd {HexArg(100)} {HexArg(23)}").ResultI32, Is.EqualTo(123));
    Assert.That(Dos622Simulator.Run(s01, $"SafeAdd {HexArg(int.MaxValue)} {HexArg(1)}").Trap, Is.EqualTo("IntegerOverflow"));

    // 02-recursion.cs
    var s02 = EmitShowcase("02-recursion.cs");
    Assert.That(Dos622Simulator.Run(s02, $"Gcd {HexArg(48)} {HexArg(18)}").ResultI32, Is.EqualTo(6));
    Assert.That(Dos622Simulator.Run(s02, $"Gcd {HexArg(-35)} {HexArg(14)}").ResultI32, Is.EqualTo(7));
    Assert.That(Dos622Simulator.Run(s02, $"Fib {HexArg(7)}").ResultI32, Is.EqualTo(13));

    // 03-overloading.cs
    var s03 = EmitShowcase("03-overloading.cs");
    Assert.That(Dos622Simulator.Run(s03, $"Run {HexArg(10)} {HexArg(3)} {HexArg(4)}").ResultI32, Is.EqualTo(20));

    // 04-structs-and-records.cs
    var s04 = EmitShowcase("04-structs-and-records.cs");
    Assert.That(Dos622Simulator.Run(s04, $"Dot {HexArg(3)} {HexArg(4)} {HexArg(5)} {HexArg(6)}").ResultI32, Is.EqualTo(39));
    Assert.That(Dos622Simulator.Run(s04, $"AreEqual {HexArg(7)} {HexArg(9)}").ResultI32, Is.EqualTo(1));
    Assert.That(Dos622Simulator.Run(s04, $"CopyValue {HexArg(5)}").ResultI32, Is.EqualTo(506));

    // 05-classes-and-properties.cs
    var s05 = EmitShowcase("05-classes-and-properties.cs");
    Assert.That(Dos622Simulator.Run(s05, $"Measure {HexArg(4)} {HexArg(7)}").ResultI32, Is.EqualTo(28));

    // 06-statics-and-module-state.cs
    var s06 = EmitShowcase("06-statics-and-module-state.cs");
    Assert.That(Dos622Simulator.Run(s06, $"NextWeighted {HexArg(2)}").ResultI32, Is.EqualTo(18));

    // 07-inheritance-and-interfaces.cs
    var s07 = EmitShowcase("07-inheritance-and-interfaces.cs");
    Assert.That(Dos622Simulator.Run(s07, $"Measure 1 {HexArg(3)} {HexArg(4)}").ResultI32, Is.EqualTo(24));
    Assert.That(Dos622Simulator.Run(s07, $"Measure 0 {HexArg(5)} {HexArg(0)}").ResultI32, Is.EqualTo(26));

    // 08-generics.cs
    var s08 = EmitShowcase("08-generics.cs");
    Assert.That(Dos622Simulator.Run(s08, $"Run {HexArg(120)} {HexArg64(-80L)}").ResultI64, Is.EqualTo(50L));
    Assert.That(Dos622Simulator.Run(s08, $"Run {HexArg(42)} {HexArg64(10L)}").ResultI64, Is.EqualTo(52L));

    // 09-lambdas-and-closures.cs
    var s09 = EmitShowcase("09-lambdas-and-closures.cs");
    Assert.That(Dos622Simulator.Run(s09, $"Run {HexArg(5)} {HexArg(3)}").ResultI32, Is.EqualTo(24));

    // 10-callbacks-and-delegates.cs
    var s10 = EmitShowcase("10-callbacks-and-delegates.cs");
    Assert.That(Dos622Simulator.Run(s10, $"Run {HexArrayArg(1, 2, 3)} {HexArg(2)}").ResultI32, Is.EqualTo(25));

    // 11-enums-and-optionals.cs
    var s11 = EmitShowcase("11-enums-and-optionals.cs");
    Assert.That(Dos622Simulator.Run(s11, $"Resolve {HexArg(3)} {HexArg(5)}").ResultI32, Is.EqualTo(15));
    Assert.That(Dos622Simulator.Run(s11, $"Resolve {HexArg(1)} N").ResultI32, Is.EqualTo(1));

    // 12-collections.cs
    var s12 = EmitShowcase("12-collections.cs");
    Assert.That(Dos622Simulator.Run(s12, $"Run {HexArrayArg(3, -1, 3, 5, -2)}").ResultI32, Is.EqualTo(43));

    // 13-iterators-and-yield.cs
    var s13 = EmitShowcase("13-iterators-and-yield.cs");
    Assert.That(Dos622Simulator.Run(s13, $"SumEvens {HexArg(10)}").ResultI32, Is.EqualTo(30));

    // 14-linq.cs
    var s14 = EmitShowcase("14-linq.cs");
    Assert.That(Dos622Simulator.Run(s14, $"TopSquaredSum {HexArrayArg(-2, 3, 0, 4, 5)} {HexArg(2)}").ResultI32, Is.EqualTo(25));

    // 15-exceptions-and-using.cs
    var s15 = EmitShowcase("15-exceptions-and-using.cs");
    Assert.That(Dos622Simulator.Run(s15, $"Evaluate {HexArg(5)}").ResultI32, Is.EqualTo(11));
    Assert.That(Dos622Simulator.Run(s15, $"Evaluate {HexArg(-3)}").ResultI32, Is.EqualTo(0));

    // 16-tasks-and-async.cs
    var s16 = EmitShowcase("16-tasks-and-async.cs");
    Assert.That(Dos622Simulator.Run(s16, $"CombineAsync {HexArg(3)} {HexArg(4)}").ResultI32, Is.EqualTo(27));

    // 17-stdio.cs
    var s17 = EmitShowcase("17-stdio.cs");
    var r17 = Dos622Simulator.Run(s17);
    Assert.That(r17.ResultI32, Is.EqualTo(14));
    Assert.That(r17.OutputLines, Is.EqualTo(new[] { "step 1: sum=1", "step 2: sum=5", "step 3: sum=14", "PLYRESULT=0000000E" }));

    // 18-spans-and-pointers.cs
    var s18 = EmitShowcase("18-spans-and-pointers.cs");
    Assert.That(Dos622Simulator.Run(s18, $"ExtractBits {HexArg(0xB5u)} {HexArg(0xF0u)}").ResultU32, Is.EqualTo(0xBu));
    Assert.That(Dos622Simulator.Run(s18, $"SumSlice {HexArrayArg(10, 20, 30, 40)} {HexArg(1)} {HexArg(2)}").ResultI32, Is.EqualTo(50));
  }

  [Test, Category("Slow")]
  public void ExecutesWideArithmeticConversionsBitOpsAndTrapsInPureDos622() {
    const string source = """
      using System;
      using System.Numerics;
      using System.Runtime.Intrinsics.X86;
      public static class WideOps {
        public static long Compute64(long a, long b, ulong u) {
          long s1 = checked(a + b);
          long s2 = checked(s1 - 2L);
          long s3 = checked(s2 * 3L);
          long s4 = checked(-s3);
          long d1 = s4 / 2L;
          long r1 = s4 % 3L;
          long sh = (d1 << 2) ^ (r1 >> 1) ^ (a >>> 1) ^ (~a) ^ (a & 7L) ^ (a | 8L);
          bool cmp = sh < a || sh <= a || sh > -100L || sh >= -100L || sh != 0L || sh == sh;
          ulong u1 = checked(u + 1UL);
          ulong u2 = checked(u1 - 1UL);
          ulong u3 = checked(u2 * 2UL);
          ulong ud = u3 / 3UL;
          ulong ur = u3 % 3UL;
          ulong us = (ud << 1) | (ur >> 1) | (u >>> 1);
          ulong rot = BitOperations.RotateLeft(u, 5) + BitOperations.RotateRight(u, 3);
          bool ucmp = us < u || us <= u || us > 0UL || us >= 0UL;
          int narrow = checked((int)a) + checked((short)a) + checked((sbyte)a) + unchecked((byte)a) + unchecked((ushort)a);
          return (cmp && ucmp ? (long)rot : 0L) + narrow + (long)us;
        }

        public static int Ops32(int x, int y, uint u) {
          int a = checked(x - y);
          int b = checked(a * y);
          int c = checked(-b);
          checked { c++; c--; ++c; --c; }
          uint uc1 = checked(u + 1u);
          uint uc2 = checked(uc1 - 1u);
          uint uc3 = checked(uc2 * 2u);
          uint ud = uc3 / 3u;
          uint ur = uc3 % 3u;
          uint sh = (ud << 17) | (ur >> 1) | (u >>> 17);
          int sar = (x >> 17) + (x >> 2);
          uint rot = BitOperations.RotateLeft(u, 17) ^ BitOperations.RotateRight(u, 17);
          uint pd = Bmi2.ParallelBitDeposit(u, 0xF0u);
          int bits = BitOperations.PopCount(u) + BitOperations.LeadingZeroCount(u) + BitOperations.TrailingZeroCount(u);
          int m1 = Math.Abs(x) + Math.Min(x, y) + Math.Max(x, y) + Math.Sign(x) + Math.Clamp(x, -10, 10);
          long m2 = Math.Abs((long)x) + Math.Min((long)x, (long)y) + Math.Max((long)x, (long)y) + Math.Sign((long)x) + Math.Clamp((long)x, -10L, 10L);
          return c + (int)sh + sar + (int)rot + (int)pd + bits + m1 + (int)m2;
        }

        public static int DivTrap(int a, int b) => a / b;
        public static int MulTrap(int a, int b) => checked(a * b);
        public static uint SubTrap(uint a, uint b) => checked(a - b);
        public static long Div64Trap(long a, long b) => a / b;
      }
      """;
    var script = EmitCSharp(source);
    var res64 = Dos622Simulator.Run(script, $"Compute64 {HexArg64(10L)} {HexArg64(5L)} {HexArg64(7L)}");
    Assert.That(res64.Trap, Is.Null);
    var res32 = Dos622Simulator.Run(script, $"Ops32 {HexArg(-12)} {HexArg(5)} {HexArg(0x1234u)}");
    Assert.That(res32.Trap, Is.Null);
    Assert.That(Dos622Simulator.Run(script, $"DivTrap {HexArg(10)} {HexArg(0)}").Trap, Is.EqualTo("DivideByZero"));
    Assert.That(Dos622Simulator.Run(script, $"DivTrap {HexArg(int.MinValue)} {HexArg(-1)}").Trap, Is.EqualTo("IntegerOverflow"));
    Assert.That(Dos622Simulator.Run(script, $"MulTrap {HexArg(100000)} {HexArg(100000)}").Trap, Is.EqualTo("IntegerOverflow"));
    Assert.That(Dos622Simulator.Run(script, $"SubTrap {HexArg(1u)} {HexArg(2u)}").Trap, Is.EqualTo("IntegerOverflow"));
    Assert.That(Dos622Simulator.Run(script, $"Div64Trap {HexArg64(10L)} {HexArg64(0L)}").Trap, Is.EqualTo("DivideByZero"));
    Assert.That(Dos622Simulator.Run(script, $"Div64Trap {HexArg64(long.MinValue)} {HexArg64(-1L)}").Trap, Is.EqualTo("IntegerOverflow"));
  }

  [Test, Category("Slow")]
  public void ExecutesObjectsCollectionsViewsPointersStringsEnumsAndControlFlowInPureDos622() {
    const string source = """
      using System;
      using System.Collections.Generic;
      using System.Threading.Tasks;

      public enum Color { Red = 1, Green = 2 }
      public readonly record struct Inner(int V);
      public struct Outer { public Inner In; public int Tag; }
      public record RecA(int X, int Y);
      public record RecB(RecA Nested, Inner Box);
      public class Animal {
        public virtual int Sound() => 1;
        public int CallSelf() => this.Sound();
      }
      public class Dog : Animal {
        public override int Sound() => base.Sound() + 2;
      }

      public static class RichFeatures {
        public static async Task Completed() { await Task.CompletedTask; }

        public static unsafe int ExerciseAll(int x, int[] data) {
          Outer[] oarr = new Outer[1];
          oarr[0] = new Outer { In = new Inner(x), Tag = 7 };
          oarr[0].Tag = x + 1;
          var r1 = new RecB(new RecA(1, 2), new Inner(2));
          var r2 = new RecB(new RecA(1, 2), new Inner(2));
          bool req = r1 == r2;

          Animal a = new Dog();
          Dog? d = a as Dog;
          Dog d2 = (Dog)a;
          bool same = object.ReferenceEquals(d, d2);
          Func<int> bound = a.Sound;

          var list = new List<int>();
          list.Add(10);
          list.Insert(0, 20);
          list[1] = 30;
          bool has30 = list.Contains(30);
          int idx30 = list.IndexOf(30);
          list.RemoveAt(0);
          int[] arrCopy = list.ToArray();
          int lsum = 0;
          foreach (var lv in list) lsum += lv;
          list.Clear();

          var map = new Dictionary<string, int>();
          map.Add("a", 5);
          map["b"] = 6;
          map["a"] = 7;
          bool hasA = map.ContainsKey("a");
          int valA = map["a"];
          bool remB = map.Remove("b");
          int msum = 0;
          foreach (var kv in map) msum += kv.Value;
          map.Clear();

          var set = new HashSet<int>();
          set.Add(1);
          bool has1 = set.Contains(1);
          bool rem1 = set.Remove(1);
          int scnt = set.Count;
          set.Clear();

          Span<int> s = data.AsSpan();
          Span<int> sl = s.Slice(1, 2);
          sl[0] = 9;
          sl.Fill(4);
          int[] back = sl.ToArray();
          Span<int> buf = stackalloc int[2];
          sl.CopyTo(buf);
          bool tried = sl.TryCopyTo(buf);
          bool seq = sl.SequenceEqual(buf);

          int local = 5;
          int* pl = &local;
          *pl = 7;
          int* pstk = stackalloc int[2];
          pstk[0] = 3;
          int* p1 = pstk + 1;
          long diff = p1 - pstk;
          bool pcmp = pstk < p1 && pstk <= p1 && p1 > pstk && p1 >= pstk && pstk != p1 && pstk == pstk;
          void* vp = (void*)pstk;
          int* bp = (int*)vp;
          fixed (int* pinned = &data[0]) {
            *pinned = bp[0];
          }

          Array.Fill(back, 2);
          int[] dst = new int[2];
          Array.Copy(back, 0, dst, 0, 2);
          Array.Clear(back);

          string cName = Color.Red.ToString();
          bool cDef = Enum.IsDefined(typeof(Color), Color.Green);
          bool strEq = string.Equals("ab", "ab", StringComparison.Ordinal);

          int sw = 0;
          for (int i = 0; i < 3; ++i) {
            switch (i) {
              case 0: sw += 1; break;
              case 1: continue;
              default: sw += 2; break;
            }
          }

          int finAcc = 0;
          try {
            try {
              if (x < 0) throw new InvalidOperationException("bad");
            } catch (InvalidOperationException) {
              throw;
            } finally {
              finAcc += 1;
            }
          } catch (InvalidOperationException) {
            finAcc += 10;
          }

          return a.CallSelf() + d2.Sound() + bound() + oarr[0].Tag + lsum + valA + msum + scnt + local + (int)diff
            + dst[0] + cName.Length + sw + finAcc + arrCopy.Length + idx30
            + (req && same && has30 && hasA && remB && has1 && rem1 && tried && seq && pcmp && cDef && strEq ? 1 : 0);
        }
      }
      """;
    var script = EmitCSharp(source);
    var pos = Dos622Simulator.Run(script, $"ExerciseAll {HexArg(5)} {HexArrayArg(1, 2, 3)}");
    Assert.That(pos.Trap, Is.Null);
    Assert.That(pos.ResultI32, Is.EqualTo(79));

    var neg = Dos622Simulator.Run(script, $"ExerciseAll {HexArg(-1)} {HexArrayArg(1, 2, 3)}");
    Assert.That(neg.Trap, Is.Null);
    Assert.That(neg.ResultI32, Is.EqualTo(83));
  }

  [Test, Category("Slow")]
  public void MultipliesThroughTheLimbLibraryWithoutAHelperOfItsOwn() {
    var script = EmitCSharp("public static class K { public static uint M(uint a, uint b) => a * b; public static long N(long a, long b) => checked(a * b); }");
    Assert.That(script.Split("\r\n"), Has.None.EqualTo(":PMUL").And.None.EqualTo(":PM64"));
    Assert.That(Dos622Simulator.Run(script, $"M {HexArg(65537u)} {HexArg(65537u)}").ResultU32, Is.EqualTo(131073u));
    Assert.That(Dos622Simulator.Run(script, $"N {HexArg64(-3L)} {HexArg64(1L << 20)}").ResultI64, Is.EqualTo(-3L << 20));
    Assert.That(Dos622Simulator.Run(script, $"N {HexArg64(1L << 40)} {HexArg64(1L << 30)}").Trap, Is.EqualTo("IntegerOverflow"));
  }

  [Test, Category("Slow")]
  public void TheTablesComeBeforeTheProgramsCode_AsGotoSearchesFromTheTop() {
    var script = EmitCSharp("public static class K { public static uint M(uint a, uint b) => a * b; }");
    var lines = script.Split("\r\n").ToList();
    var table = lines.IndexOf(":PLMB");
    Assert.That(table, Is.Positive);
    Assert.That(table, Is.LessThan(lines.IndexOf(":F000")));
    Assert.That(lines[table - 1], Does.StartWith("GOTO "), "nothing falls through into the tables");
    Assert.That(lines[lines.IndexOf(":F000") - 1], Does.StartWith("GOTO "), "nothing falls through out of the tables");
    Assert.That(Dos622Simulator.Run(script, $"M {HexArg(65537u)} {HexArg(65537u)}").ResultU32, Is.EqualTo(131073u));
  }

  [Test, Category("Slow")]
  public void AddsWrappingAndTrapsADivisionByZeroThroughTheLimbLibrary() {
    var script = EmitCSharp("public static class K { public static uint A(uint a, uint b) => a + b; public static int D(int a, int b) => a / b; }");
    Assert.That(Dos622Simulator.Run(script, $"A {HexArg(0xFFFFFFFFu)} {HexArg(1u)}").ResultU32, Is.Zero);
    Assert.That(Dos622Simulator.Run(script, $"D {HexArg(-7)} {HexArg(2)}").ResultI32, Is.EqualTo(-3));
    Assert.That(Dos622Simulator.Run(script, $"D {HexArg(5)} {HexArg(0)}").Trap, Is.EqualTo("DivideByZero"));
  }

  [Test]
  public void ExecutesCraftedIrConstructsInPureDos622() {
    var pIter = new IrLocal("i", IrType.I32);
    var capLam = IrLambda.Of([], IrType.I32, [], new([new IrReturn(new IrLocalRef(pIter))]));
    var strConst = IrModuleConst.OfStrings("Tags", IrType.Array(IrType.String), ["a", "b"]);
    var singleStrConst = IrModuleConst.OfStrings("Title", IrType.String, ["hi"]);
    var globalInit = new IrGlobal("GVal", IrType.I32, new IrConst(IrType.I32, 7));
    var listLocal = new IrLocal("ls", IrType.List(IrType.I32));
    var mapLocal = new IrLocal("mp", IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion));
    var elemLocal = new IrLocal("el", IrType.I32);
    var valLocal = new IrLocal("vl", IrType.I32);
    var seqParam = new IrLocal("arr", IrType.Array(IrType.I32));
    var flagEnum = new IrEnumType("BigFlags", IrType.I64, [new("A", 1), new("B", 2)], true);
    var uEnum = new IrEnumType("UFlags", IrType.U32, [new("One", 1)], false);
    var initFn = new IrFunction("__init", false, IrType.Void, [], [], new([new IrGlobalAssign(globalInit, new IrConst(IrType.I32, 9))]));
    var iterFn = new IrFunction("Forward", false, IrType.Sequence(IrType.I32, true), [seqParam], [],
      new([new IrYieldFrom(new IrArraySequence(new IrLocalRef(seqParam)))]));
    var mainFn = new IrFunction("Exercise", true, IrType.String, [], [pIter, listLocal, mapLocal, elemLocal, valLocal], new([
      new IrDeclare(pIter, new IrConst(IrType.I32, 0)),
      new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(pIter), new IrConst(IrType.I32, 2)),
        new([new IrExprStmt(new IrInvoke(IrType.I32, capLam, []))]),
        new([new IrAssign(pIter, new IrBinary(IrBinaryOp.Add, new IrLocalRef(pIter), new IrConst(IrType.I32, 1)))])) { PerIteration = [pIter] },
      new IrDeclare(listLocal, new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.I32), [new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 2)])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListFromArray, IrType.List(IrType.I32), [new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [new IrConst(IrType.I32, 3)])])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveLast, IrType.Optional(IrType.I32), [new IrLocalRef(listLocal)])),
      new IrForEachCollection(new IrLocalRef(listLocal), EnumerationMode.Live, elemLocal, null, new([new IrBreak()])),
      new IrDeclare(mapLocal, new IrCollection(IrCollectionOp.MapNew, IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion), [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.MapTryAdd, IrType.Bool, [new IrLocalRef(mapLocal), new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 2)])),
      new IrExprStmt(new IrCollection(IrCollectionOp.MapTryGet, IrType.Optional(IrType.I32), [new IrLocalRef(mapLocal), new IrConst(IrType.I32, 1)])),
      new IrForEachCollection(new IrLocalRef(mapLocal), EnumerationMode.Live, elemLocal, valLocal, new([new IrContinue()])),
      new IrForEachSequence(elemLocal, new IrCall("Forward", IrType.Sequence(IrType.I32, true), [new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [new IrConst(IrType.I32, 5)])]),
        new([new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(elemLocal), new IrConst(IrType.I32, 5)), new([new IrReturn(new IrConstRef(singleStrConst))]), null)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.HighWord, IrType.U32, [new IrIntrinsic(IrIntrinsicOp.JoinWords, IrType.I64, [new IrConst(IrType.U32, 1), new IrConst(IrType.U32, 2)])])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.FormatBoolDotNet, IrType.String, [new IrConst(IrType.Bool, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.FormatBoolEcma, IrType.String, [new IrConst(IrType.Bool, 0)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.EnumHasFlag, IrType.Bool, [new IrConst(flagEnum.Type, 3), new IrConst(flagEnum.Type, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.EnumToString, IrType.String, [new IrConst(uEnum.Type, 1)])),
      new IrExprStmt(new IrGenericEquals(new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 1))),
      new IrExprStmt(new IrGenericCompare(new IrConst(IrType.U32, 1), new IrConst(IrType.U32, 2))),
      new IrExprStmt(new IrGenericCompare(new IrConst(IrType.U64, 1), new IrConst(IrType.U64, 2))),
      new IrExprStmt(new IrIsNull(new IrNull(IrType.String))),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.PointerEqual, IrType.Bool, [new IrNull(IrType.Pointer(IrType.I32)), new IrNull(IrType.Pointer(IrType.I32))])),
      new IrExprStmt(new IrConditional(new IrConst(IrType.Bool, 1), new IrConst(IrType.I32, 1), new IrThrowExpression(IrType.I32, new IrNew(IrExceptionClass.Reference, IrExceptionClass.Constructor(IrExceptionClass.Exception, 0), [])))),
      new IrIf(new IrConst(IrType.Bool, 0), new([new IrExprStmt(new IrConst(IrType.I32, 0))]), null),
      new IrSwitch(new IrConst(IrType.I64, 1), [new IrSwitchSection([1], false, new([new IrBreak()]))]),
      new IrReturn(new IrArrayLoad(new IrConstRef(strConst), new IrConst(IrType.I32, 0)))
    ]));
    var crafted = new IrModule("Crafted", [initFn, iterFn, mainFn], [strConst, singleStrConst]) {
      Types = [flagEnum, uEnum],
      Globals = [globalInit],
      Initializer = "__init"
    };
    var files = DosBatchEmitter.Emit(DosBatchEmitter.Legalize(crafted, () => PrecomputedImplementations.Module));
    var res = Dos622Simulator.Run(files[0].Content, "Exercise");
    Assert.That(res.Trap, Is.Null);
    Assert.That(res.RawResult, Is.EqualTo("hi"));
  }

  [Test, Category("Slow")]
  public void ExercisesRemainingDos622PathsAndEdgeCases() {
    const string source = """
      using System;
      using System.Collections.Generic;
      using System.Linq;
      using System.Numerics;

      public interface IVal { int Get(); }
      public sealed class BoxVal : IVal { public int Get() => 5; }
      public readonly record struct Pair32(int A, int B);
      public struct LongPair { public long A; public int B; }
      public struct UninitPair { public int X; public int Y; }

      public static class ExtraCoverage {
        private const long K64 = 3L;
        private static readonly long[] C64 = [10L, 20L];
        private static long _g64 = 1L;
        private static int _gUninit;

        private static int DoubleIt(int v) => v * 2;

        private static IEnumerable<long> Longs(long n) {
          for (long i = 0L; i < n; i++)
            yield return i + 1L;
        }

        private static long ReturnFromTryFinally(int v) {
          long acc = 0L;
          try {
            try {
              if (v > 0) return (long)v + 1L;
            } finally {
              acc += 1L;
            }
          } finally {
            acc += 2L;
          }
          return acc;
        }

        public static unsafe int RunExtra(int p1, int p2, long l, ulong ul, uint u, bool flag, int[] data) {
          Func<int> capParam = () => ++p1;
          int* addrParam = &p2;
          *addrParam = 7;

          long cap64 = 1L;
          Func<long> fCap64 = () => ++cap64;
          long addr64 = 2L;
          long* pAddr64 = &addr64;
          *pAddr64 = 3L;

          int inv32 = ~p1;
          bool nf = !flag;
          bool ne = p1 != p2;
          bool eq = p1 == p2;
          bool uc = u < 20u;
          bool l64eq = l == 4L;
          Console.WriteLine($"{u} {l} {ul}");

          int s1 = p1++;
          int s2 = checked(++p1);
          int s3 = checked(p1--);
          int s4 = checked(--p1);
          long ls1 = checked(++l);
          long ls2 = checked(--l);
          int[] sa = [1];
          int saStep = sa[0]++;

          int? oi = p1;
          int uoi = oi.Value;
          long? ol = l;
          long uol1 = ol ?? 5L;
          long uol2 = ol.Value;

          long[] la = new long[2];
          la[0] = C64[0] + K64 + _g64;
          la[1] = 6L;
          long lv = la[0];
          ReadOnlySpan<int> rs = data;
          int r0 = rs[0];

          Pair32[] pa = [new Pair32(1, 2)];
          Pair32 pcopy = pa[0];
          bool peq = pcopy == new Pair32(1, 2);

          IVal iv = new BoxVal();
          Func<int> ibound = iv.Get;
          Func<int, int> sref = DoubleIt;

          var list = new List<int> { 4, 8 };
          int lg = list[0];
          var imap = new Dictionary<int, int>();
          imap.Add(1, 9);
          int mv = 0;
          if (imap.TryGetValue(1, out var found)) mv = found;
          int rcnt = Enumerable.Range(1, 4).Count();

          UninitPair up = default;
          int finLoops = 0;
          for (int k = 0; k < 3; k++) {
            try {
              if (k == 0) continue;
              if (k == 2) break;
            } finally {
              finLoops += 1;
            }
          }

          long seqSum = 0L;
          foreach (var v in Longs(4L)) {
            if (v == 1L) continue;
            if (v == 4L) break;
            seqSum += v;
          }

          long rf = ReturnFromTryFinally(3);
          _g64 += 1L;
          _gUninit = 1;
          return capParam() + p2 + (int)fCap64() + (int)addr64 + inv32 + s1 + s2 + s3 + s4 + (int)ls1 + (int)ls2 + saStep
            + uoi + (int)uol1 + (int)uol2
            + (int)lv + r0 + ibound() + sref(3) + lg + mv + rcnt + up.X + finLoops + (int)seqSum + (int)rf + _gUninit
            + (nf || ne || eq || uc || l64eq || peq ? 1 : 0);
        }

        public static long TakeWideArgs(long? opt, long[] arr, string text, LongPair pair) {
          long a = opt ?? 0L;
          long b = arr.Length > 0 ? arr[0] : 0L;
          return a + b + text.Length + pair.A + pair.B;
        }
      }
      """;
    var script = EmitCSharp(source);
    var r1 = Dos622Simulator.Run(script, $"RunExtra {HexArg(5)} {HexArg(2)} {HexArg64(4L)} {HexArg64(7L)} {HexArg(9u)} 1 {HexArrayArg(11, 12)}");
    Assert.That(r1.Trap, Is.Null);
    var r2 = Dos622Simulator.Run(script, $"TakeWideArgs {HexArg64(10L)} {HexArg(1)} {HexArg64(20L)} hello {HexArg(5)} {HexArg64(30L)} {HexArg(4)}");
    Assert.That(r2.Trap, Is.Null);
    Assert.That(r2.ResultI64, Is.EqualTo(69L));

    // The checked conversions and the bit counts take helpers of the library of their own: a program of
    // their own keeps each within the environment.
    const string conversions = """
      using System.Numerics;
      public static class ConversionCoverage {
        public static int Convert(int p1, long l, ulong ul, uint u) {
          uint cu1 = checked((uint)p1);
          byte cb1 = checked((byte)p1);
          sbyte csb1 = checked((sbyte)p1);
          short cs1 = checked((short)p1);
          ushort cus1 = checked((ushort)p1);
          uint cul1 = checked((uint)l);
          ulong cul2 = checked((ulong)l);
          int cui = checked((int)u);
          int cuul = checked((int)ul);
          long clu = checked((long)u);
          int ui = unchecked((int)l);
          int b64 = BitOperations.PopCount(ul) + BitOperations.LeadingZeroCount(ul) + BitOperations.TrailingZeroCount(ul);
          return (int)cu1 + cb1 + csb1 + cs1 + cus1 + (int)cul1 + (int)cul2 + cui + cuul + (int)clu + ui + b64;
        }
      }
      """;
    var converted = Dos622Simulator.Run(EmitCSharp(conversions), $"Convert {HexArg(5)} {HexArg64(4L)} {HexArg64(7L)} {HexArg(9u)}");
    Assert.That(converted.Trap, Is.Null);
    Assert.That(converted.ResultI32, Is.EqualTo(5 + 5 + 5 + 5 + 5 + 4 + 4 + 9 + 7 + 9 + 4 + 3 + 61 + 0));
    Assert.That(Dos622Simulator.Run(EmitCSharp(conversions), $"Convert {HexArg(300)} {HexArg64(4L)} {HexArg64(7L)} {HexArg(9u)}").Trap, Is.EqualTo("IntegerOverflow"));

    const string smallExtras = """
      using System;
      public struct InnerCell { public int X; }
      public struct OuterBox { public InnerCell Inner; }
      public readonly record struct SmallPair(int A, int B);
      public static class SmallExtras {
        private static int _flag;
        private static long Rec64(long n) => n <= 0L ? 0L : n + Rec64(n - 1L);
        private static void VoidTry() {
          try { return; } finally { _flag += 1; }
        }
        public static int Run() {
          OuterBox ob = default;
          ob.Inner.X = 3;
          SmallPair sp = new SmallPair(4, 5);
          Func<int> fsp = () => sp.A;
          VoidTry();
          return ob.Inner.X + fsp() + _flag + (int)Rec64(3L);
        }
      }
      """;
    var smallScript = EmitCSharp(smallExtras);
    Assert.That(Dos622Simulator.Run(smallScript).ResultI32, Is.EqualTo(14));

    // Parameterless Int32 kernel exercising memory + exceptions + string constant array
    const string richKernel = """
      using System;
      public static class RichKernel {
        private static readonly string[] Tags = ["ok"];
        public static int Run() {
          int[] a = new int[2];
          a[0] = Tags[0].Length;
          try {
            a[1] = checked(a[0] + 40);
          } catch (OverflowException) {
            return -1;
          }
          return a[1];
        }
      }
      """;
    var kScript = EmitCSharp(richKernel);
    Assert.That(Dos622Simulator.Run(kScript).ResultI32, Is.EqualTo(42));
  }

  [Test]
  public void CompactsRepeatingTablesRecursionAndMemoryAccessAndCleansUpOnTrap() {
    var s01 = EmitShowcase("01-operators-and-checked.cs");
    var s02 = EmitShowcase("02-recursion.cs");
    var s12 = EmitShowcase("12-collections.cs");

    var lines01 = s01.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    var lines02 = s02.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    var lines12 = s12.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    // The integer arithmetic is the limb library's (#2234, ADR 0303): its helpers, unoptimized here, are most of each script.
    Assert.That(lines01.Length, Is.LessThan(9500), $"01-operators-and-checked grew to {lines01.Length} lines.");
    Assert.That(lines02.Length, Is.LessThan(6000), $"02-recursion grew to {lines02.Length} lines.");
    Assert.That(lines12.Length, Is.LessThan(7800), $"12-collections grew to {lines12.Length} lines.");

    Assert.That(s12, Does.Contain(":MR\r\n").And.Contain(":MW\r\n").And.Contain(":DC\r\n").And.Contain(":A\r\n")
      .And.Contain("CALL _PLY.BAT\r\n").And.Contain("IF EXIST _PLY.BAT DEL _PLY.BAT\r\n"));
    Assert.That(s12, Does.Not.Contain(":MR01\r\n").And.Not.Contain(":MW01\r\n").And.Not.Contain(":DC00\r\n").And.Not.Contain(":A000\r\n"));
    Assert.That(s02, Does.Contain(":QS00\r\n").And.Contain(":QR00\r\n").And.Not.Contain(":QS001\r\n").And.Not.Contain(":QR001\r\n"));

    // Verify temporary helper batch file is cleaned up even when a heap/array program traps.
    const string trapKernel = """
      public static class TrapKernel {
        public static int Run() {
          int[] a = new int[2];
          a[0] = 7;
          int v = a[0];
          return a[v];
        }
      }
      """;
    var trapScript = EmitCSharp(trapKernel);
    var trapRun = Dos622Simulator.Run(trapScript);
    Assert.That(trapRun.Trap, Is.EqualTo("IndexOutOfRange"));
  }

  private static string EmitShowcase(string fileName) {
    var path = Path.Combine(PrototypeFixture.RepositoryRoot, "docs", "showcase", fileName);
    return EmitCSharp(File.ReadAllText(path));
  }

  private static string EmitCSharp(string source) {
    var imported = CSharpFrontend.Import("Test.cs", source);
    Assert.That(imported.Diagnostics, Is.Empty, () => string.Join("\n", imported.Diagnostics.Select(d => d.Message)));
    var legalized = DosBatchEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module);
    var checks = DosBatchEmitter.Check(legalized);
    Assert.That(checks, Is.Empty, () => string.Join("\n", checks.Select(d => d.Message)));
    var files = DosBatchEmitter.Emit(legalized);
    Assert.That(files, Has.Count.EqualTo(1));
    Assert.That(files[0].Path, Is.EqualTo("kernel.bat"));
    return files[0].Content;
  }

  private static string HexArg(int value) => HexArg(unchecked((uint)value));

  private static string HexArg(uint value) {
    var hex = value.ToString("X", CultureInfo.InvariantCulture);
    return string.Join(',', hex.ToCharArray()) + ",.";
  }

  private static string HexArg64(long value) {
    var hex = unchecked((ulong)value).ToString("X", CultureInfo.InvariantCulture);
    return string.Join(',', hex.ToCharArray()) + ",.";
  }

  private static string HexArrayArg(params int[] values)
    => string.Join(' ', new[] { HexArg(values.Length) }.Concat(values.Select(HexArg)));

  private static (int Status, string Errors, byte[]? Script, string? Manifest) Translate(string source) {
    var workspace = Directory.CreateTempSubdirectory();
    try {
      var fixture = Path.Combine(workspace.FullName, "Kernel.cs");
      File.WriteAllText(fixture, source);
      var output = Path.Combine(workspace.FullName, "out");
      using var errors = new StringWriter();
      var status = Program.Run(["translate", fixture, "--from", "csharp", "--to", "batch", "--profile", "dos622",
        "--opt", "none", "--output", output], TextWriter.Null, errors);
      var script = Directory.Exists(output) ? File.ReadAllBytes(Directory.EnumerateFiles(output, "*.bat").Single()) : null;
      return (status, errors.ToString(), script, script is null ? null : File.ReadAllText(Path.Combine(output, "polypiler.manifest.json")));
    } finally {
      workspace.Delete(recursive: true);
    }
  }

  /// <summary>Strict pure MS-DOS 6.22 COMMAND.COM batch interpreter enforcing every DOS 6.22 constraint.</summary>
  private sealed class Dos622Simulator {

    public sealed record RunResult(IReadOnlyList<string> OutputLines, string? RawResult, string? Trap, int PeakEnvBytes) {
      public string ResultHex => this.RawResult ?? throw new AssertionException($"No PLYRESULT emitted (trap={this.Trap}, out={string.Join(" | ", this.OutputLines)})");
      public int ResultI32 => unchecked((int)uint.Parse(this.ResultHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
      public uint ResultU32 => uint.Parse(this.ResultHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
      public long ResultI64 => unchecked((long)ulong.Parse(this.ResultHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    private static readonly string[] _forbiddenTokens = [
      "SETLOCAL", "ENDLOCAL", "SET /A", "CALL :", "GOTO :", "EXIT /B", "%~",
      "FOR /", " ELSE ", " EQU ", " NEQ ", " LSS ", " LEQ ", " GTR ", " GEQ ", "SET \""
    ];

    public static RunResult Run(string script, string arguments = "") {
      Assert.That(script, Does.EndWith("\r\n"), "DOS batch must use CRLF line endings.");
      var bytes = Encoding.UTF8.GetBytes(script);
      Assert.That(bytes.All(b => b < 128), Is.True, "DOS batch must be pure 7-bit ASCII.");

      var lines = script.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
      var labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

      for (var i = 0; i < lines.Length; ++i) {
        var line = lines[i];
        Assert.That(line.Length, Is.LessThanOrEqualTo(127), $"Physical line {i + 1} > 127 bytes: {line}");
        Assert.That(line.IndexOfAny(['\r', '\n']), Is.EqualTo(-1));
        Assert.That(
          line.StartsWith(':') || line == "@ECHO OFF" || line.StartsWith("SET ", StringComparison.Ordinal)
          || line.StartsWith("IF ", StringComparison.Ordinal) || line.StartsWith("GOTO ", StringComparison.Ordinal)
          || line.StartsWith("FOR ", StringComparison.Ordinal) || line.StartsWith("CALL ", StringComparison.Ordinal)
          || line.StartsWith("DEL ", StringComparison.Ordinal)
          || line.StartsWith("ECHO", StringComparison.Ordinal) || line == "SHIFT"
          || line.StartsWith("REM ", StringComparison.Ordinal),
          Is.True, $"Line {i + 1} violates DOS 6.22 allowed commands: {line}");

        var upper = line.ToUpperInvariant();
        foreach (var bad in _forbiddenTokens)
          Assert.That(upper, Does.Not.Contain(bad), $"Line {i + 1} contains cmd.exe extension '{bad}': {line}");
        Assert.That(line.IndexOfAny(['&', '!']), Is.EqualTo(-1), $"Line {i + 1} contains forbidden char: {line}");
        if (line.StartsWith("FOR ", StringComparison.Ordinal)) {
          var doIdx = line.IndexOf(") DO ", StringComparison.Ordinal);
          Assert.That(doIdx, Is.GreaterThan(0), $"Malformed DOS FOR on line {i + 1}: {line}");
          Assert.That(line[(doIdx + 5)..].IndexOfAny(['(', ')']), Is.EqualTo(-1), $"FOR body uses cmd.exe grouping on line {i + 1}: {line}");
        } else {
          Assert.That(line.IndexOfAny(['(', ')']), Is.EqualTo(-1), $"Line {i + 1} contains forbidden grouping char: {line}");
        }

        if (line.StartsWith(':')) {
          var label = line[1..];
          Assert.That(label.Length, Is.InRange(1, 8), $"Label '{label}' exceeds 8 ASCII chars.");
          Assert.That(labels.TryAdd(label, i), Is.True, $"Duplicate case-insensitive label '{label}'.");
        }
      }

      var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      var files = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
      var args = TokenizeDosArgs(arguments);
      var output = new List<string>();
      var pc = 0;
      var steps = 0;
      var envBytes = 1025;
      var peakEnv = 1025;
      const int maxSteps = 10_000_000;

      while (pc < lines.Length) {
        if (++steps > maxSteps)
          throw new AssertionException($"DOS simulator exceeded {maxSteps} steps at line {pc + 1}: {lines[pc]}");

        var raw = lines[pc++];
        if (raw.StartsWith(':') || raw == "@ECHO OFF" || raw.StartsWith("REM ", StringComparison.Ordinal))
          continue;

        var expanded = Expand(raw, env, args);
        Assert.That(expanded.Length, Is.LessThanOrEqualTo(127), $"Expanded line > 127 bytes ({expanded.Length}): {expanded}");

        if (!Execute(expanded, env, files, args, labels, output, ref pc, ref envBytes, ref peakEnv))
          break;
      }

      Assert.That(files, Is.Empty, "Temporary helper batch files must be cleaned up before exit.");

      string? result = null;
      string? trap = null;
      foreach (var o in output) {
        if (o.StartsWith("PLYRESULT=", StringComparison.Ordinal))
          result = o["PLYRESULT=".Length..];
        else if (o.StartsWith("PLYTRAP=", StringComparison.Ordinal))
          trap = o["PLYTRAP=".Length..];
      }

      return new(output, result, trap, peakEnv);
    }

    private static List<string> TokenizeDosArgs(string arguments) {
      var list = new List<string>();
      if (string.IsNullOrEmpty(arguments))
        return list;
      var sb = new StringBuilder();
      foreach (var ch in arguments) {
        if (ch is ' ' or '\t' or ',' or ';' or '=') {
          if (sb.Length > 0) {
            list.Add(sb.ToString());
            sb.Clear();
          }
        } else {
          sb.Append(ch);
        }
      }

      if (sb.Length > 0)
        list.Add(sb.ToString());
      return list;
    }

    private static string Expand(string line, Dictionary<string, string> env, List<string> args) {
      var sb = new StringBuilder(line.Length);
      for (var i = 0; i < line.Length; ++i) {
        if (line[i] != '%') {
          sb.Append(line[i]);
          continue;
        }

        if (i + 1 < line.Length && line[i + 1] == '%') {
          sb.Append('%');
          ++i;
          continue;
        }

        if (i + 1 < line.Length && line[i + 1] is >= '0' and <= '9') {
          var idx = line[i + 1] - '0';
          if (idx == 0)
            sb.Append("KERNEL.BAT");
          else if (idx - 1 < args.Count)
            sb.Append(args[idx - 1]);
          ++i;
          continue;
        }

        var end = line.IndexOf('%', i + 1);
        if (end > i + 1) {
          var name = line[(i + 1)..end];
          if (env.TryGetValue(name, out var val))
            sb.Append(val);
          i = end;
        }
      }

      return sb.ToString();
    }

    private static bool Execute(
      string cmd,
      Dictionary<string, string> env,
      Dictionary<string, List<string>> files,
      List<string> args,
      Dictionary<string, int> labels,
      List<string> output,
      ref int pc,
      ref int envBytes,
      ref int peakEnv) {
      if (cmd.StartsWith('@'))
        cmd = cmd[1..];

      if (cmd == "SHIFT") {
        if (args.Count > 0)
          args.RemoveAt(0);
        return true;
      }

      if (cmd.StartsWith("FOR %", StringComparison.Ordinal)) {
        Assert.That(cmd.Length, Is.GreaterThan(12), $"Malformed FOR: {cmd}");
        var loopVar = "%" + cmd[5];
        var inIdx = cmd.IndexOf(" IN (", 6, StringComparison.Ordinal);
        var closeIdx = cmd.IndexOf(") DO ", inIdx + 5, StringComparison.Ordinal);
        Assert.That(inIdx, Is.GreaterThan(0), $"Malformed FOR IN: {cmd}");
        Assert.That(closeIdx, Is.GreaterThan(inIdx), $"Malformed FOR DO: {cmd}");
        var items = cmd[(inIdx + 5)..closeIdx].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var bodyTemplate = cmd[(closeIdx + 5)..];
        foreach (var item in items) {
          var inst = bodyTemplate.Replace(loopVar, item, StringComparison.Ordinal);
          Assert.That(inst.Length, Is.LessThanOrEqualTo(127), $"Expanded FOR body > 127 bytes: {inst}");
          if (!Execute(inst, env, files, args, labels, output, ref pc, ref envBytes, ref peakEnv))
            return false;
        }
        return true;
      }

      if (cmd.StartsWith("CALL ", StringComparison.Ordinal)) {
        var target = cmd[5..].Trim();
        Assert.That(target, Does.Not.StartWith(":"), $"cmd.exe CALL :label forbidden: {cmd}");
        Assert.That(files.TryGetValue(target, out var subLines), Is.True, $"CALL target '{target}' does not exist.");
        var subCopy = subLines!.ToList();
        var dummyPc = 0;
        var emptyLabels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in subCopy) {
          var subExpanded = Expand(rawLine, env, args);
          Assert.That(subExpanded.Length, Is.LessThanOrEqualTo(127), $"Expanded CALL line > 127 bytes: {subExpanded}");
          Execute(subExpanded, env, files, args, emptyLabels, output, ref dummyPc, ref envBytes, ref peakEnv);
        }
        return true;
      }

      if (cmd.StartsWith("DEL ", StringComparison.Ordinal)) {
        var target = cmd[4..].Trim();
        files.Remove(target);
        return true;
      }

      if (cmd == "ECHO.") {
        output.Add("");
        return true;
      }

      if (cmd.StartsWith("ECHO ", StringComparison.Ordinal)) {
        var payload = cmd[5..];
        var appendIdx = payload.LastIndexOf(">>", StringComparison.Ordinal);
        if (appendIdx >= 0) {
          var text = payload[..appendIdx];
          var fileName = payload[(appendIdx + 2)..].Trim();
          Assert.That(fileName.Length, Is.InRange(1, 12), $"Invalid DOS filename: {fileName}");
          if (!files.TryGetValue(fileName, out var list)) {
            list = [];
            files[fileName] = list;
          }
          list.Add(text);
          return true;
        }

        var writeIdx = payload.LastIndexOf('>');
        if (writeIdx >= 0) {
          var text = payload[..writeIdx];
          var fileName = payload[(writeIdx + 1)..].Trim();
          Assert.That(fileName.Length, Is.InRange(1, 12), $"Invalid DOS filename: {fileName}");
          files[fileName] = [text];
          return true;
        }

        output.Add(payload);
        return true;
      }

      if (cmd.StartsWith("SET ", StringComparison.Ordinal)) {
        var eq = cmd.IndexOf('=', 4);
        Assert.That(eq, Is.GreaterThan(4), $"Invalid SET: {cmd}");
        var name = cmd[4..eq];
        var val = cmd[(eq + 1)..];
        if (env.TryGetValue(name, out var prev))
          envBytes -= name.Length + prev.Length + 2;
        if (val.Length == 0) {
          env.Remove(name);
        } else {
          env[name] = val;
          envBytes += name.Length + val.Length + 2;
        }

        if (envBytes > peakEnv) peakEnv = envBytes;
        Assert.That(envBytes, Is.LessThanOrEqualTo(32768), $"DOS environment exceeded 32768 bytes ({envBytes}) on: {cmd}");
        return true;
      }

      if (cmd.StartsWith("GOTO ", StringComparison.Ordinal)) {
        var target = cmd[5..].Trim();
        Assert.That(target.Length, Is.InRange(1, 8), $"GOTO target exceeds 8 chars: {target}");
        Assert.That(labels.TryGetValue(target, out var idx), Is.True, $"Unknown GOTO label '{target}'");
        pc = idx + 1;
        return true;
      }

      if (cmd.StartsWith("IF ", StringComparison.Ordinal)) {
        var rest = cmd[3..];
        var negate = false;
        if (rest.StartsWith("NOT ", StringComparison.Ordinal)) {
          negate = true;
          rest = rest[4..];
        }

        if (rest.StartsWith("EXIST ", StringComparison.Ordinal)) {
          var afterExist = rest[6..];
          var sp = afterExist.IndexOf(' ');
          Assert.That(sp, Is.GreaterThan(0), $"Malformed IF EXIST: {cmd}");
          var fileName = afterExist[..sp];
          var body = afterExist[(sp + 1)..].TrimStart();
          var exists = files.ContainsKey(fileName);
          if (negate ? !exists : exists)
            return Execute(body, env, files, args, labels, output, ref pc, ref envBytes, ref peakEnv);
          return true;
        }

        var eqIdx = rest.IndexOf("==", StringComparison.Ordinal);
        Assert.That(eqIdx, Is.GreaterThan(0), $"Malformed IF: {cmd}");
        var left = rest[..eqIdx];
        var afterEq = rest[(eqIdx + 2)..];
        var spIdx = afterEq.IndexOf(' ');
        // Handle quoted right-hand side that might contain spaces.
        if (afterEq.StartsWith('"')) {
          var closeQ = afterEq.IndexOf('"', 1);
          Assert.That(closeQ, Is.GreaterThan(0), $"Unclosed quote in IF: {cmd}");
          spIdx = afterEq.IndexOf(' ', closeQ + 1);
        }

        Assert.That(spIdx, Is.GreaterThan(0), $"Missing IF body: {cmd}");
        var right = afterEq[..spIdx];
        var ifBody = afterEq[(spIdx + 1)..].TrimStart();
        var match = string.Equals(left, right, StringComparison.Ordinal);
        if (negate ? !match : match)
          return Execute(ifBody, env, files, args, labels, output, ref pc, ref envBytes, ref peakEnv);
        return true;
      }

      throw new AssertionException($"Unsupported DOS 6.22 command: {cmd}");
    }

  }

}
