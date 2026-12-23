using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Batch;

[TestFixture]
public sealed class BatchRuntimeShowcaseTests {

  private static readonly string[] _forbiddenEngines = ["cscript", "wscript", "powershell", "pwsh", "mshta", ".vbs"];

  private static string ShowcasePath(string fileName)
    => Path.Combine(PrototypeFixture.RepositoryRoot, "docs", "showcase", fileName);

  private static IrModule ImportShowcase(string fileName) {
    var path = ShowcasePath(fileName);
    var result = CSharpFrontend.Import(fileName, File.ReadAllText(path));
    Assert.That(result.Diagnostics, Is.Empty, $"Frontend failed for {fileName}");
    return result.Module!;
  }

  private static string EmitValid(IrModule module) {
    var checks = BatchEmitter.Check(module);
    Assert.That(checks, Is.Empty, () => string.Join("\n", checks.Select(d => d.Message)));
    var files = BatchEmitter.Emit(module);
    Assert.That(files, Has.Count.EqualTo(1));
    Assert.That(files[0].Path, Is.EqualTo("kernel.bat"));
    var text = files[0].Content;
    Assert.That(text, Does.EndWith("\r\n"));
    Assert.That(Encoding.UTF8.GetBytes(text).All(b => b < 128), Is.True, "Emitted batch must be pure ASCII.");
    var lower = text.ToLowerInvariant();
    foreach (var forbidden in _forbiddenEngines)
      Assert.That(lower, Does.Not.Contain(forbidden), $"Forbidden external engine '{forbidden}' found.");
    foreach (var line in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
      Assert.That(line.Length, Is.LessThanOrEqualTo(1024), $"Line exceeded 1024 bytes: {line}");
    return text;
  }

  private static string EmitCSharp(string source) {
    var imported = CSharpFrontend.Import("Test.cs", source);
    Assert.That(imported.Diagnostics, Is.Empty, () => string.Join("\n", imported.Diagnostics.Select(d => d.Message)));
    return EmitValid(imported.Module!);
  }

  [TestCase("01-operators-and-checked.cs", "IntegerOverflow")]
  [TestCase("02-recursion.cs", "_SP")]
  [TestCase("03-overloading.cs", "call :fn_")]
  [TestCase("04-structs-and-records.cs", "__ply_copy_s")]
  [TestCase("05-classes-and-properties.cs", "__ply_req_c")]
  [TestCase("06-statics-and-module-state.cs", ":__ply_init")]
  [TestCase("07-inheritance-and-interfaces.cs", ":__ply_i_")]
  [TestCase("08-generics.cs", ":__ply_add64")]
  [TestCase("09-lambdas-and-closures.cs", "lam_")]
  [TestCase("10-callbacks-and-delegates.cs", "_O_!_HID!___fn=")]
  [TestCase("11-enums-and-optionals.cs", "__PLY_NONE__")]
  [TestCase("12-collections.cs", ":__ply_map_find")]
  [TestCase("13-iterators-and-yield.cs", "seq_")]
  [TestCase("14-linq.cs", "lam_")]
  [TestCase("15-exceptions-and-using.cs", "_EX_ACTIVE")]
  [TestCase("16-tasks-and-async.cs", "start \"\" /B cmd /c")]
  [TestCase("17-stdio.cs", "echo(")]
  [TestCase("18-spans-and-pointers.cs", ":__ply_pext32")]
  public void EmitsAllEighteenShowcaseFilesAsPureBatch(string fileName, string expectedMarker) {
    var module = ImportShowcase(fileName);
    var script = EmitValid(module);
    Assert.That(script, Does.Contain(expectedMarker));
  }

  [Test]
  public void RefusesNativeInteropShowcaseWithPly2850() {
    var module = ImportShowcase("19-native-interop.cs");
    var diagnostics = BatchEmitter.Check(module);
    Assert.That(diagnostics, Has.One.Matches<Diagnostic>(d => d.Code == "PLY2850"));
  }

  [Test]
  public void EmitsIdiomaticSetlocalEndlocalAndShiftForManyParameters() {
    const string source = """
      public static class ManyParams {
        public static int Sum11(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9, int a10, int a11)
          => a1 + a2 + a3 + a4 + a5 + a6 + a7 + a8 + a9 + a10 + a11;
      }
      """;
    var script = EmitCSharp(source);
    Assert.That(script, Does.Contain("setlocal EnableExtensions EnableDelayedExpansion")
      .And.Contain("shift")
      .And.Contain("endlocal")
      .And.Contain("set \"_RET=%_RET%\""));
  }

  [Test]
  public void EmitsAllSixtyFourBitOperationsAndUnsignedConversions() {
    const string source = """
      using System;
      using System.Numerics;
      public static class WideOps {
        public static ulong Compute(long a, ulong b, uint c, short d, sbyte e, byte f, ushort g) {
          long s1 = checked(a + 1L);
          long s2 = checked(s1 - 2L);
          long s3 = checked(s2 * 3L);
          long s4 = checked(-s3);
          long d1 = s4 / 2L;
          long r1 = s4 % 3L;
          long sh = (d1 << 2) ^ (r1 >> 1) ^ (a >>> 3) ^ (~a) ^ (a & 7L) ^ (a | 8L);
          bool cmp = sh < a && sh <= a && sh > -100L && sh >= -100L && sh != 0L && sh == sh;
          ulong u1 = checked(b + 1UL);
          ulong u2 = checked(u1 - 1UL);
          ulong u3 = checked(u2 * 2UL);
          ulong ud = u3 / 3UL;
          ulong ur = u3 % 3UL;
          ulong us = (ud << 1) | (ur >> 1) | (b >>> 2);
          bool ucmp = us < b || us <= b || us > 0UL || us >= 0UL;
          uint uc1 = checked(c + 1u);
          uint uc2 = checked(uc1 - 1u);
          uint uc3 = checked(uc2 * 2u);
          uint ucd = uc3 / 3u;
          uint ucr = uc3 % 3u;
          bool u32cmp = ucd < ucr && ucd <= ucr && ucd > 0u && ucd >= 0u;
          int narrow = checked((int)a) + checked((short)a) + checked((sbyte)c) + (int)checked((uint)d) + (int)e + f + g;
          ulong conv = checked((ulong)a);
          ulong rot = BitOperations.RotateLeft(b, 5) + BitOperations.RotateRight(b, 3);
          uint rot32 = BitOperations.RotateRight(c, 4);
          return (cmp && ucmp && u32cmp ? conv : us) + (ulong)narrow + rot + rot32;
        }
      }
      """;
    var script = EmitCSharp(source);
    Assert.That(script, Does.Contain(":__ply_add64")
      .And.Contain(":__ply_sub64")
      .And.Contain(":__ply_mul64")
      .And.Contain(":__ply_sdiv64")
      .And.Contain(":__ply_udiv64")
      .And.Contain(":__ply_shl64")
      .And.Contain(":__ply_shr64")
      .And.Contain(":__ply_ushr64")
      .And.Contain(":__ply_bit64")
      .And.Contain(":__ply_cmp_i64")
      .And.Contain(":__ply_cmp_u64")
      .And.Contain(":__ply_udiv32")
      .And.Contain(":__ply_parse_u64")
      .And.Contain(":__ply_fmt_u64"));
  }

  [Test]
  public void EmitsCheckedInt32StepAndMathIntrinsics() {
    const string source = """
      using System;
      using System.Numerics;
      using System.Runtime.Intrinsics.X86;
      public static class IntIntrinsics {
        public static int Run(int x, int y, uint u, long lx, long ly) {
          int a = checked(x - y);
          int b = checked(a * y);
          int c = checked(-b);
          checked { c++; c--; ++c; --c; }
          int[] arr = [1, 2, 3];
          arr[0]++;
          --arr[1];
          long[] larr = [10L, 20L];
          larr[0]++;
          Array.Fill(arr, 5);
          Array.Clear(arr);
          int[] dst = new int[3];
          Array.Copy(arr, 0, dst, 0, 3);
          int m1 = Math.Abs(x) + Math.Min(x, y) + Math.Max(x, y) + Math.Sign(x) + Math.Clamp(x, -10, 10);
          long m2 = Math.Abs(lx) + Math.Min(lx, ly) + Math.Max(lx, ly) + Math.Sign(lx) + Math.Clamp(lx, -10L, 10L);
          int bits = BitOperations.PopCount(u) + BitOperations.LeadingZeroCount(u) + BitOperations.TrailingZeroCount(u);
          uint pd = Bmi2.ParallelBitDeposit(u, 0xFFu);
          return c + m1 + (int)m2 + bits + (int)pd + dst[0];
        }
      }
      """;
    var script = EmitCSharp(source);
    Assert.That(script, Does.Contain(":__ply_mulchk32")
      .And.Contain(":__ply_pdep32")
      .And.Contain(":__ply_popcnt32")
      .And.Contain(":__ply_clz32")
      .And.Contain(":__ply_ctz32"));
  }

  [Test]
  public void EmitsStructsNestedCopiesRecordEqualityVirtualBaseAndCasts() {
    const string source = """
      public readonly record struct Inner(int V);
      public struct MutableOuter { public Inner In; public int Tag; }
      public readonly record struct OuterRec(Inner In, int Tag);
      public record RecA(int X, int Y);
      public record RecB(RecA Nested, Inner Box);
      public class Animal {
        public virtual int Sound() => 1;
        public int CallSelf() => this.Sound();
      }
      public class Dog : Animal {
        public override int Sound() => base.Sound() + 2;
      }
      public static class ObjectShowcase {
        public static int Run(int x) {
          MutableOuter[] arr = new MutableOuter[2];
          arr[0] = new MutableOuter { In = new Inner(x), Tag = 7 };
          arr[0].Tag = x + 1;
          var o1 = new OuterRec(new Inner(x), 7);
          var o2 = new OuterRec(new Inner(x), 7);
          bool eq = o1 == o2;
          var r1 = new RecB(new RecA(1, 2), new Inner(2));
          var r2 = new RecB(new RecA(1, 2), new Inner(2));
          bool req = r1 == r2;
          Animal a = new Dog();
          Dog? d = a as Dog;
          Dog d2 = (Dog)a;
          bool same = object.ReferenceEquals(d, d2);
          System.Func<int> bound = a.Sound;
          return a.CallSelf() + d2.Sound() + bound() + arr[0].Tag + (eq && req && same ? 1 : 0);
        }
      }
      """;
    var script = EmitCSharp(source);
    Assert.That(script, Does.Contain(":__ply_copy_s")
      .And.Contain(":__ply_eq_s")
      .And.Contain(":__ply_req_c")
      .And.Contain(":__ply_v_")
      .And.Contain("InvalidCast"));
  }

  [Test]
  public void EmitsAllCollectionsIteratorsLinqAndExceptions() {
    const string source = """
      using System;
      using System.Collections.Generic;
      using System.Linq;

      public static class FullFeatures {
        private static IEnumerable<int> YieldChain(int[] items) {
          try {
            foreach (var x in items) {
              if (x < 0) yield break;
              yield return x;
            }
          } finally {
          }
        }

        private static IEnumerable<int> YieldWrap(int[] items) {
          foreach (var x in YieldChain(items))
            yield return x * 2;
        }

        public static int Run(int[] items, string needle) {
          var list = new List<int>();
          list.Add(1);
          list.Insert(0, 2);
          list[1] = 3;
          bool has3 = list.Contains(3);
          int idx3 = list.IndexOf(3);
          list.RemoveAt(0);
          int[] arrCopy = list.ToArray();
          list.Clear();

          var map = new Dictionary<string, int>();
          map.Add("a", 1);
          map["b"] = 2;
          map["a"] = 10;
          bool hasA = map.ContainsKey("a");
          int valA = map["a"];
          bool remB = map.Remove("b");
          int sumMap = 0;
          foreach (var kv in map)
            sumMap += kv.Value;
          map.Clear();

          var set = new HashSet<string>();
          set.Add("x");
          bool hasX = set.Contains("x");
          bool remX = set.Remove("x");
          int setCount = set.Count;
          set.Clear();

          int seqSum = 0;
          foreach (var v in YieldWrap(items)) {
            if (v > 10) break;
            if (v == 2) continue;
            seqSum += v;
          }

          int linq = Enumerable.Range(1, 5).OrderByDescending(x => x).ToArray()[0];
          int strOps = needle.Length + needle.IndexOf("a", StringComparison.Ordinal) + (needle.Contains("a", StringComparison.Ordinal) ? 1 : 0) + (needle.StartsWith("a", StringComparison.Ordinal) ? 1 : 0);
          string sub = needle.Substring(0, 1);
          int ch = sub[0];

          try {
            if (valA < 0)
              throw new InvalidOperationException("bad");
          } catch (InvalidOperationException) {
            throw;
          } finally {
            seqSum += 1;
          }

          return seqSum + linq + strOps + ch + arrCopy.Length + idx3 + sumMap + setCount
            + (has3 && hasA && remB && hasX && remX ? 1 : 0);
        }
      }
      """;
    var script = EmitCSharp(source);
    Assert.That(script, Does.Contain(":__ply_list_find")
      .And.Contain(":__ply_map_find")
      .And.Contain(":__ply_map_alloc")
      .And.Contain(":__ply_map_rem")
      .And.Contain(":__ply_stablesort")
      .And.Contain(":__ply_substr")
      .And.Contain(":__ply_stridx")
      .And.Contain(":__ply_strcode"));
  }

  [Test]
  public void EmitsViewsPointersEnumsAsyncAndCraftedIrPaths() {
    const string source = """
      using System;
      using System.Threading.Tasks;

      public enum Color { Red = 1, Green = 2, Blue = 4 }

      public static class LowLevelAndAsync {
        public static async Task CompletedHelper() {
          await Task.CompletedTask;
        }

        private static async Task<int> SingleAsync(int x) => await Task.FromResult(x + 1);

        public static async Task<int> RunAsync(int x) {
          await CompletedHelper();
          int[] single = await Task.WhenAll(SingleAsync(x));
          return single[0];
        }

        public static unsafe int PointerAndSpanOps(int[] data) {
          Span<int> s = data.AsSpan();
          Span<int> sl = s.Slice(1, 2);
          sl[0] = 9;
          sl.Fill(4);
          int[] back = sl.ToArray();
          Span<int> buf = stackalloc int[2];
          sl.CopyTo(buf);
          bool tried = sl.TryCopyTo(buf);
          bool eq = sl.SequenceEqual(buf);

          int local = 5;
          int* pl = &local;
          *pl = 7;
          int* pstk = stackalloc int[2];
          pstk[0] = 3;
          int* p1 = pstk + 1;
          long diff = p1 - pstk;
          bool pcmp = pstk < p1 && pstk <= p1 && p1 > pstk && p1 >= pstk && pstk != p1 && pstk == pstk;
          void* vp = (void*)pstk;
          int* backPtr = (int*)vp;

          fixed (int* pinned = &data[0]) {
            *pinned = backPtr[0];
          }

          string cName = Color.Red.ToString();
          bool cDef = Enum.IsDefined(typeof(Color), Color.Green);
          Color parsed = Enum.Parse<Color>("Red", true);
          return local + (int)diff + back.Length + (int)parsed + cName.Length + (tried && eq && pcmp && cDef ? 1 : 0);
        }
      }
      """;
    var script = EmitCSharp(source);
    Assert.That(script, Does.Contain(":__ply_enum_str_Color")
      .And.Contain(":__ply_enum_def_Color")
      .And.Contain(":__ply_enum_parse_Color"));

    // Crafted IR covering remaining specialized nodes: PerIteration for-loop, IrYieldFrom, IrArraySequence,
    // IrThrowExpression, IrModuleConst of strings, IrModule.Initializer, IrCollectionOp.ListOf/ListFromArray/
    // ListRemoveLast/MapTryAdd, MapOrder.Insertion, EnumerationMode.Live, HighWord/JoinWords, FormatBoolEcma/DotNet,
    // EnumHasFlag on i64, GenericEquals/GenericCompare on u32/u64/bool/i8, IrNull pointer, IrSwitch on i64.
    var pIter = new IrLocal("i", IrType.I32);
    var capLam = IrLambda.Of([], IrType.I32, [], new([new IrReturn(new IrLocalRef(pIter))]));
    var strConst = IrModuleConst.OfStrings("Tags", IrType.Array(IrType.String), ["a", "b"]);
    var singleStrConst = IrModuleConst.OfStrings("Title", IrType.String, ["hi"]);
    var globalArr = new IrGlobal("GArr", IrType.Array(IrType.I32), new IrNewArray(IrType.Array(IrType.I32), new IrConst(IrType.I32, 2)));
    var globalInit = new IrGlobal("GVal", IrType.I32, new IrConst(IrType.I32, 7));
    var listLocal = new IrLocal("ls", IrType.List(IrType.I32));
    var mapLocal = new IrLocal("mp", IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion));
    var elemLocal = new IrLocal("el", IrType.I32);
    var valLocal = new IrLocal("vl", IrType.I32);
    var seqParam = new IrLocal("arr", IrType.Array(IrType.I32));
    var flagEnum = new IrEnumType("BigFlags", IrType.I64, [new("A", 1), new("B", 2)], true);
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
      new IrForEachCollection(new IrLocalRef(mapLocal), EnumerationMode.Live, elemLocal, valLocal, new([new IrContinue()])),
      new IrForEachSequence(elemLocal, new IrCall("Forward", IrType.Sequence(IrType.I32, true), [new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [new IrConst(IrType.I32, 5)])]),
        new([new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(elemLocal), new IrConst(IrType.I32, 5)), new([new IrReturn(new IrConstRef(singleStrConst))]), null)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.HighWord, IrType.U32, [new IrIntrinsic(IrIntrinsicOp.JoinWords, IrType.I64, [new IrConst(IrType.U32, 1), new IrConst(IrType.U32, 2)])])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.FormatBoolDotNet, IrType.String, [new IrConst(IrType.Bool, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.FormatBoolEcma, IrType.String, [new IrConst(IrType.Bool, 0)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.EnumHasFlag, IrType.Bool, [new IrConst(flagEnum.Type, 3), new IrConst(flagEnum.Type, 1)])),
      new IrExprStmt(new IrGenericEquals(new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 1))),
      new IrExprStmt(new IrGenericCompare(new IrConst(IrType.U32, 1), new IrConst(IrType.U32, 2))),
      new IrExprStmt(new IrGenericCompare(new IrConst(IrType.U64, 1), new IrConst(IrType.U64, 2))),
      new IrExprStmt(new IrGenericCompare(new IrConst(IrType.Bool, 0), new IrConst(IrType.Bool, 1))),
      new IrExprStmt(new IrGenericCompare(new IrConst(IrType.I8, 1), new IrConst(IrType.I8, 2))),
      new IrExprStmt(new IrIsNull(new IrNull(IrType.String))),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.PointerEqual, IrType.Bool, [new IrNull(IrType.Pointer(IrType.I32)), new IrNull(IrType.Pointer(IrType.I32))])),
      new IrExprStmt(new IrConditional(new IrConst(IrType.Bool, 1), new IrConst(IrType.I32, 1), new IrThrowExpression(IrType.I32, new IrNew(IrExceptionClass.Reference, IrExceptionClass.Constructor(IrExceptionClass.Exception, 0), [])))),
      new IrSwitch(new IrConst(IrType.I64, 1), [new IrSwitchSection([1], false, new([new IrBreak()]))]),
      new IrReturn(new IrArrayLoad(new IrConstRef(strConst), new IrConst(IrType.I32, 0)))
    ]));
    var crafted = new IrModule("Crafted", [initFn, iterFn, mainFn], [strConst, singleStrConst]) {
      Types = [flagEnum],
      Globals = [globalArr, globalInit],
      Initializer = "__init"
    };
    var craftedScript = EmitValid(crafted);
    Assert.That(craftedScript, Does.Contain(":__ply_arrseq").And.Contain(":__ply_init"));
  }

  [Test]
  public void CoversRemainingRuntimeAndBranchPaths() {
    // 1. Captured parameters, address-taken parameters, break/continue/return through nested try/finally,
    //    nested struct field stores/loads, struct arrays, span reads, unchecked i64 sub/mul, checked conversions,
    //    FormatDotNet on u32/i64/u64, StrEquals/2-arg Substring/3-arg IndexOf, ViewOf 1-arg & 2-arg, Pin 1-arg on array,
    //    EnumToString on u32/i64/u64, static & interface bound methods.
    const string source = """
      using System;
      public enum U32Flag : uint { A = 1u }
      public enum I64Flag : long { B = 2L }
      public enum U64Flag : ulong { C = 4UL }
      public interface IAct { int Go(); }
      public sealed class Actor : IAct {
        public int Go() => 7;
        public static int Stat() => 9;
      }
      public struct Leaf { public int K; }
      public struct Node { public Leaf L; }
      public sealed class Holder { public Leaf Saved; public Holder() { } }
      public static class ExtraPaths {
        public static unsafe int All(int capParam, int addrParam, int[] data, string a, string b, uint u32v, long i64v, ulong u64v, int? opt) {
          Func<int> f = () => capParam + 1;
          int* pAddr = &addrParam;
          *pAddr = 3;

          Node n = new Node { L = new Leaf { K = 1 } };
          n.L.K = 2;
          Leaf extracted = n.L;
          var h = new Holder();
          h.Saved = extracted;
          Leaf[] larr = new Leaf[1];
          Leaf fromArr = larr[0];

          long sub64 = i64v - 5L;
          long mul64 = sub64 * 3L;
          ulong convU64 = checked((ulong)capParam);
          short convI16 = checked((short)capParam);
          byte b8 = unchecked((byte)capParam);
          sbyte sb8 = unchecked((sbyte)capParam);
          ushort u16 = unchecked((ushort)capParam);

          Span<int> sFull = data.AsSpan();
          Span<int> sTail = data.AsSpan(1);
          Span<int> sSlice = sFull.Slice(0);
          int spanRead = sSlice[0] + sTail[0];
          fixed (int* pArr = data) {
            spanRead += *pArr;
          }

          string s1 = u32v.ToString() + i64v.ToString() + u64v.ToString();
          bool seq = string.Equals(a, b, StringComparison.Ordinal);
          string sub2 = a.Substring(1);
          int idx3 = a.IndexOf(b, 0, StringComparison.Ordinal);
          string e1 = U32Flag.A.ToString();
          string e2 = I64Flag.B.ToString();
          string e3 = U64Flag.C.ToString();

          IAct act = new Actor();
          Func<int> dIface = act.Go;
          Func<int> dStat = Actor.Stat;
          int uw = opt.Value;

          for (int i = 0; i < 3; ++i) {
            try {
              if (i == 0) continue;
              if (i == 1) break;
              try {
                return 99;
              } finally {
                spanRead += 1;
              }
            } finally {
              spanRead += 2;
            }
          }

          return f() + *pAddr + fromArr.K + h.Saved.K + (int)mul64 + (int)convU64 + convI16 + b8 + sb8 + u16
            + spanRead + s1.Length + sub2.Length + idx3 + e1.Length + e2.Length + e3.Length + dIface() + dStat() + uw + (seq ? 1 : 0);
        }
      }
      """;
    var script = EmitCSharp(source);
    Assert.That(script, Does.Contain(":__ply_enum_str_U32Flag")
      .And.Contain(":__ply_enum_str_I64Flag")
      .And.Contain(":__ply_enum_str_U64Flag")
      .And.Contain(":__ply_streq"));

    // 2. Crafted IR for IrStep (local & array, i32 & i64, prefix & postfix, trap & wrap),
    //    IrBind, IrCollectionOp.MapTryGet/ListRemoveLast on object, ViewOf on null array,
    //    record class with string field equality, and over-budget ArrayOf/cumulative NewArray.
    var recStr = new IrClassType("RecNum") { IsRecord = true };
    var fNum = new IrField("Num", IrType.I32, true);
    recStr.Define([fNum]);
    recStr.Inherit(null, []);
    recStr.DefineMembers([], [], [], []);

    var locI32 = new IrLocal("li", IrType.I32);
    var locI64 = new IrLocal("ll", IrType.I64);
    var locArr = new IrLocal("ai", IrType.Array(IrType.I32));
    var locLArr = new IrLocal("al", IrType.Array(IrType.I64));
    var locMapObj = new IrLocal("mo", IrType.Map(IrType.I32, IrType.Object(recStr), MapOrder.SlotReuse));
    var locListObj = new IrLocal("lo", IrType.List(IrType.Object(recStr)));
    var stepFn = new IrFunction("Steps", true, IrType.I32, [], [locI32, locI64, locArr, locLArr, locMapObj, locListObj], new([
      new IrDeclare(locI32, new IrConst(IrType.I32, 1)),
      new IrDeclare(locI64, new IrConst(IrType.I64, 1)),
      new IrDeclare(locArr, new IrNewArray(IrType.Array(IrType.I32), new IrConst(IrType.I32, 2))),
      new IrDeclare(locLArr, new IrNewArray(IrType.Array(IrType.I64), new IrConst(IrType.I64.Bits == 64 ? IrType.I32 : IrType.I32, 2))),
      new IrExprStmt(new IrBind(locI32, new IrConst(IrType.I32, 2))),
      new IrExprStmt(new IrStep(new IrLocalRef(locI32), true, true, false)),
      new IrExprStmt(new IrStep(new IrLocalRef(locI32), false, false, true)),
      new IrExprStmt(new IrStep(new IrLocalRef(locI64), true, false, false)),
      new IrExprStmt(new IrStep(new IrLocalRef(locI64), false, true, true)),
      new IrExprStmt(new IrStep(new IrArrayLoad(new IrLocalRef(locArr), new IrConst(IrType.I32, 0)), true, false, true)),
      new IrExprStmt(new IrStep(new IrArrayLoad(new IrLocalRef(locArr), new IrConst(IrType.I32, 0)), false, true, false)),
      new IrExprStmt(new IrStep(new IrArrayLoad(new IrLocalRef(locLArr), new IrConst(IrType.I32, 0)), true, true, false)),
      new IrDeclare(locMapObj, new IrCollection(IrCollectionOp.MapNew, IrType.Map(IrType.I32, IrType.Object(recStr), MapOrder.SlotReuse), [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.MapTryGet, IrType.Object(recStr), [new IrLocalRef(locMapObj), new IrConst(IrType.I32, 1)])),
      new IrDeclare(locListObj, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.Object(recStr)), [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveLast, IrType.Object(recStr), [new IrLocalRef(locListObj)])),
      new IrExprStmt(new IrStructEquals(new IrNull(IrType.Object(recStr)), new IrNull(IrType.Object(recStr)))),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.I32), [new IrNull(IrType.Array(IrType.I32))])),
      new IrReturn(new IrLocalRef(locI32))
    ]));
    var stepMod = new IrModule("StepMod", [stepFn]) { Types = [recStr] };
    EmitValid(stepMod);

    // Budget refusals: cumulative NewArray > 512 and ArrayOf > 512.
    var overCum = new IrModule("OverCum", [new IrFunction("Run", true, IrType.I32, [], [], new([
      new IrExprStmt(new IrNewArray(IrType.Array(IrType.I32), new IrConst(IrType.I32, 300))),
      new IrExprStmt(new IrNewArray(IrType.Array(IrType.I32), new IrConst(IrType.I32, 300))),
      new IrReturn(new IrConst(IrType.I32, 0))
    ]))]);
    Assert.That(BatchEmitter.Check(overCum), Has.One.Matches<Diagnostic>(d => d.Code == "PLY2850"));

    var overArrOf = new IrModule("OverArrOf", [new IrFunction("Run", true, IrType.I32, [], [], new([
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), Enumerable.Repeat<IrExpr>(new IrConst(IrType.I32, 1), BatchEmitter.CmdArrayStorageBudget + 1).ToList())),
      new IrReturn(new IrConst(IrType.I32, 0))
    ]))]);
    Assert.That(BatchEmitter.Check(overArrOf), Has.One.Matches<Diagnostic>(d => d.Code == "PLY2850"));

    // 3. Uninitialized captured/address-taken/default locals, struct return, and return inside try-without-finally.
    var pairSt = new IrStructType("PairDef", [new IrField("A", IrType.I32, false)]);
    var cOpt = new IrLocal("cOpt", IrType.Optional(IrType.I32));
    var cStr = new IrLocal("cStr", IrType.String);
    var cLong = new IrLocal("cLong", IrType.I64);
    var cStruct = new IrLocal("cStruct", IrType.Struct(pairSt));
    var cInt = new IrLocal("cInt", IrType.I32);
    var cStructInit = new IrLocal("cStructInit", IrType.Struct(pairSt));
    var aInt = new IrLocal("aInt", IrType.I32);
    var plainSt = new IrLocal("plainSt", IrType.Struct(pairSt));
    var lam = IrLambda.Of([], IrType.I32, [], new([
      new IrAssign(cInt, new IrConst(IrType.I32, 5)),
      new IrReturn(new IrBinary(IrBinaryOp.Add,
        new IrLocalRef(cInt),
        new IrBinary(IrBinaryOp.Add,
          new IrCoalesce(new IrLocalRef(cOpt), new IrConst(IrType.I32, 1)),
          new IrBinary(IrBinaryOp.Add,
            new IrConditional(new IrIsNull(new IrLocalRef(cStr)), new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 0)),
            new IrBinary(IrBinaryOp.Add,
              new IrConvert(IrType.I32, new IrLocalRef(cLong)),
              new IrBinary(IrBinaryOp.Add,
                new IrFieldLoad(new IrLocalRef(cStruct), pairSt.Fields[0]),
                new IrFieldLoad(new IrLocalRef(cStructInit), pairSt.Fields[0])))))))
    ]));
    var defFn = new IrFunction("Defaults", true, IrType.Struct(pairSt), [],
      [cOpt, cStr, cLong, cStruct, cInt, cStructInit, aInt, plainSt], new([
        new IrDeclare(cOpt, null),
        new IrDeclare(cStr, null),
        new IrDeclare(cLong, null),
        new IrDeclare(cStruct, null),
        new IrDeclare(cInt, null),
        new IrDeclare(cStructInit, new IrStructNew(IrType.Struct(pairSt), [new IrConst(IrType.I32, 7)])),
        new IrDeclare(aInt, null),
        new IrAssign(aInt, new IrConst(IrType.I32, 9)),
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.AddressOf, IrType.Pointer(IrType.I32), [new IrLocalRef(aInt)])),
        new IrDeclare(plainSt, null),
        new IrExprStmt(new IrInvoke(IrType.I32, lam, [])),
        new IrTry(new([new IrReturn(new IrLocalRef(plainSt))]),
          [new IrCatch(IrExceptionClass.Exception, null, null, new([new IrReturn(new IrLocalRef(cStructInit))]))],
          null),
        new IrReturn(new IrLocalRef(plainSt))
      ]));
    EmitValid(new IrModule("DefMod", [defFn]) { Types = [pairSt] });
  }

  [Test]
  public void LegalizesAndEmitsIntegerBitEndianCrcAndViewIntrinsics() {
    Assert.That(() => BatchEmitter.Legalize(null!, () => PrecomputedImplementations.Module), Throws.ArgumentNullException);
    Assert.That(() => BatchEmitter.Legalize(new IrModule("M", []), null!), Throws.ArgumentNullException);

    var pU8 = new IrLocal("u8", IrType.U8);
    var pU16 = new IrLocal("u16", IrType.U16);
    var pI32 = new IrLocal("i32", IrType.I32);
    var pU32 = new IrLocal("u32", IrType.U32);
    var pI64 = new IrLocal("i64", IrType.I64);
    var pU64 = new IrLocal("u64", IrType.U64);
    var pBytes = new IrLocal("bytes", IrType.Array(IrType.U8));
    var vSpan = new IrLocal("span", IrType.Span(IrType.U8));
    var vI32 = new IrLocal("v32", IrType.Span(IrType.I32));
    var vI16 = new IrLocal("v16", IrType.Span(IrType.I16));
    var vU32 = new IrLocal("vu32", IrType.Span(IrType.U32));
    static IrLocalRef R(IrLocal local) => new(local);
    static IrConst C(IrType type, long value) => new(type, value);

    var fn = new IrFunction("IntAll", true, IrType.I32, [pU8, pU16, pI32, pU32, pI64, pU64, pBytes], [vSpan, vI32, vI16, vU32], new([
      new IrDeclare(vSpan, new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [R(pBytes)])),
      new IrDeclare(vI32, new IrIntrinsic(IrIntrinsicOp.Reinterpret, IrType.Span(IrType.I32), [R(vSpan)])),
      new IrDeclare(vI16, new IrIntrinsic(IrIntrinsicOp.Reinterpret, IrType.Span(IrType.I16), [R(vSpan)])),
      new IrDeclare(vU32, new IrIntrinsic(IrIntrinsicOp.Reinterpret, IrType.Span(IrType.U32), [R(vI32)])),
      // Legalized integer/bit/endian/CRC/shuffle intrinsics across widths
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.Log2, IrType.I32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.Log2, IrType.I32, [R(pU64)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.Log2, IrType.I32, [R(pU8)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.BigMul, IrType.I64, [R(pI32), R(pI32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.Parity, IrType.I32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ByteSwap, IrType.U32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ByteSwap, IrType.U64, [R(pU64)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.BitReverse, IrType.U32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ReverseBitsInBytes, IrType.U32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.IsPow2, IrType.Bool, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.RoundUpPow2, IrType.U32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.MulHigh, IrType.I32, [R(pI32), R(pI32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.DivFloor, IrType.I32, [R(pI32), C(IrType.I32, 3)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ModFloor, IrType.I32, [R(pI32), C(IrType.I32, 3)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.DivEuclid, IrType.I32, [R(pI32), C(IrType.I32, 3)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ModEuclid, IrType.I32, [R(pI32), C(IrType.I32, 3)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.AddSaturate, IrType.I32, [R(pI32), C(IrType.I32, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.SubSaturate, IrType.U32, [R(pU32), C(IrType.U32, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.MulSaturate, IrType.I32, [R(pI32), C(IrType.I32, 2)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.AddCarry, IrType.U32, [R(pU32), R(pU32), C(IrType.Bool, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.SubBorrow, IrType.U32, [R(pU32), R(pU32), C(IrType.Bool, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.CarryOut, IrType.Bool, [R(pU8), R(pU8), C(IrType.Bool, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.CarryOut, IrType.Bool, [R(pU32), R(pU32), C(IrType.Bool, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.CarryOut, IrType.Bool, [R(pU64), R(pU64), C(IrType.Bool, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.BorrowOut, IrType.Bool, [R(pU16), R(pU16), C(IrType.Bool, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.BorrowOut, IrType.Bool, [R(pU32), R(pU32), C(IrType.Bool, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.BorrowOut, IrType.Bool, [R(pU64), R(pU64), C(IrType.Bool, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.AddOverflows, IrType.Bool, [R(pI32), C(IrType.I32, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.SubOverflows, IrType.Bool, [R(pI32), C(IrType.I32, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.MulOverflows, IrType.Bool, [R(pI32), C(IrType.I32, 2)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ExtractBits, IrType.U32, [R(pU32), C(IrType.I32, 4), C(IrType.I32, 8)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ExtractBitsSigned, IrType.I32, [R(pI32), C(IrType.I32, 4), C(IrType.I32, 8)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.InsertBits, IrType.U32, [R(pU32), C(IrType.U32, 5), C(IrType.I32, 4), C(IrType.I32, 8)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.TestBit, IrType.Bool, [R(pU32), C(IrType.I32, 3)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.SetBit, IrType.U32, [R(pU32), C(IrType.I32, 3)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ClearBit, IrType.U32, [R(pU32), C(IrType.I32, 3)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ToggleBit, IrType.U32, [R(pU32), C(IrType.I32, 3)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.LowMask, IrType.U32, [C(IrType.I32, 5)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.IsolateLowestSet, IrType.U32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ClearLowestSet, IrType.U32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.MaskToLowestSet, IrType.U32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.SignExtend, IrType.I32, [R(pI32), C(IrType.I32, 8)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ZeroExtend, IrType.U32, [R(pU32), C(IrType.I32, 8)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.Nand, IrType.U32, [R(pU32), R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.Nor, IrType.U32, [R(pU32), R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.Xnor, IrType.U32, [R(pU32), R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.AndNot, IrType.U32, [R(pU32), R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.OrNot, IrType.U32, [R(pU32), R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.Implies, IrType.U32, [R(pU32), R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.BitSelect, IrType.U32, [R(pU32), R(pU32), R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.Majority, IrType.U32, [R(pU32), R(pU32), R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.TernaryLogic, IrType.U32, [R(pU32), R(pU32), R(pU32), C(IrType.I32, 0x96)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ISqrt, IrType.U32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.LeadingOneCount, IrType.I32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.TrailingOneCount, IrType.I32, [R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ByteShuffle, IrType.U64, [R(pU64), R(pU64), C(IrType.I32, 8)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.CrcUpdate, IrType.U32, [R(pU32), C(IrType.U32, 0xEDB88320), C(IrType.Bool, 1), R(pBytes), C(IrType.I32, 0), C(IrType.I32, 4)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [R(pU64)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.RotateLeft, IrType.U8, [R(pU8), C(IrType.I32, 3)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.LoadLittle, IrType.U32, [R(pBytes), C(IrType.I32, 0)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.LoadBig, IrType.I64, [R(pBytes), C(IrType.I32, 0)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreLittle, IrType.Void, [R(pBytes), C(IrType.I32, 0), R(pU32)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreBig, IrType.Void, [R(pBytes), C(IrType.I32, 0), R(pI64)])),
      // View-based LoadLittle/LoadBig/StoreLittle/StoreBig
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.LoadLittle, IrType.I16, [R(vSpan), C(IrType.I32, 0)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.LoadBig, IrType.U32, [R(vSpan), C(IrType.I32, 0)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreLittle, IrType.Void, [R(vSpan), C(IrType.I32, 0), R(pU16)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreBig, IrType.Void, [R(vSpan), C(IrType.I32, 0), R(pI64)])),
      new IrReturn(R(pI32))
    ]));

    var module = new IrModule("IntAllMod", [fn]);
    var legalized = BatchEmitter.Legalize(module, () => PrecomputedImplementations.Module);
    var script = EmitValid(legalized);
    Assert.That(script, Does.Contain(":__ply_vload")
      .And.Contain(":__ply_vstore")
      .And.Contain(":__ply_vreint"));
  }

  [Test]
  public void EmitsAllStringFormatRadixParseAndEnumIntrinsics() {
    var color = new IrEnumType("Shade", IrType.I32, [new("Red", 1), new("Blue", 2)], false);
    var pStr = new IrLocal("s", IrType.String);
    var pUnits = new IrLocal("u", IrType.Array(IrType.U16));
    var pArr = new IrLocal("a", IrType.Array(IrType.String));
    var pI32 = new IrLocal("x", IrType.I32);
    var pI64 = new IrLocal("y", IrType.I64);
    static IrLocalRef R(IrLocal local) => new(local);
    static IrConst C(IrType type, long value) => new(type, value);

    var fn = new IrFunction("StrAll", true, IrType.String, [pStr, pUnits, pArr, pI32, pI64], [], new([
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [C(IrType.U16, 'A')])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [R(pUnits)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [R(pUnits), C(IrType.I32, 0), C(IrType.I32, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrToCodeUnits, IrType.Array(IrType.U16), [R(pStr)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrRepeat, IrType.String, [R(pStr), C(IrType.I32, 2)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrRepeat, IrType.String, [C(IrType.U16, '*'), C(IrType.I32, 3)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [R(pStr), new IrStrConst("b")])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, [R(pStr), C(IrType.U16, 'a')])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrLastIndexOf, IrType.I32, [R(pStr), new IrStrConst("a")])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrLastIndexOf, IrType.I32, [R(pStr), C(IrType.U16, 'a'), C(IrType.I32, 1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrStartsWith, IrType.Bool, [R(pStr), C(IrType.U16, 'a')])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrEndsWith, IrType.Bool, [R(pStr), new IrStrConst("z")])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrEndsWith, IrType.Bool, [R(pStr), C(IrType.U16, 'z')])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrContains, IrType.Bool, [R(pStr), C(IrType.U16, 'a')])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, [R(pStr), new IrStrConst("a"), new IrStrConst("b")])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, [R(pStr), C(IrType.U16, 'a'), C(IrType.U16, 'b')])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrReplaceFirst, IrType.String, [R(pStr), new IrStrConst("a"), new IrStrConst("b")])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrSplit, IrType.Array(IrType.String), [R(pStr), new IrStrConst(","), C(IrType.I32, -1)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrSplit, IrType.Array(IrType.String), [R(pStr), C(IrType.U16, ','), C(IrType.I32, 2)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrJoin, IrType.String, [new IrStrConst("-"), R(pArr)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrTrim, IrType.String, [R(pStr), StringOperations.Set(WhitespaceSet.DotNet)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrTrimStart, IrType.String, [R(pStr), StringOperations.Set(WhitespaceSet.Ecma)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrTrimEnd, IrType.String, [R(pStr), StringOperations.Set(WhitespaceSet.DotNet)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrPadStart, IrType.String, [R(pStr), C(IrType.I32, 5), new IrStrConst("0")])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrPadEnd, IrType.String, [R(pStr), C(IrType.I32, 5), new IrStrConst(".")])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrCodePointAt, IrType.I32, [R(pStr), C(IrType.I32, 0)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StrNextCodePoint, IrType.I32, [R(pStr), C(IrType.I32, 0)])),
      new IrExprStmt(NumberTextOperations.Radix(R(pI32), 16, 4, true, RadixMode.TwoComplement)),
      new IrExprStmt(NumberTextOperations.Radix(R(pI64), 16, 0, false, RadixMode.SignMagnitude)),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.I8, [R(pStr)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.U8, [R(pStr)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.I16, [R(pStr)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.U16, [R(pStr)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.I32, [R(pStr)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.U32, [R(pStr)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.I64, [R(pStr)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.U64, [R(pStr)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.EnumNames, IrType.Array(IrType.String), [C(color.Type, 0)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.EnumValues, IrType.Array(color.Type), [C(color.Type, 0)])),
      new IrReturn(R(pStr))
    ]));

    var script = EmitValid(new IrModule("StrAllMod", [fn]) { Types = [color] });
    _ = BatchEmitter.Legalize(new IrModule("StrAllMod", [fn]) { Types = [color] }, () => PrecomputedImplementations.Module);
    Assert.That(script, Does.Contain(":__ply_fromcode")
      .And.Contain(":__ply_fromcodes")
      .And.Contain(":__ply_tocodes")
      .And.Contain(":__ply_strrepeat")
      .And.Contain(":__ply_strcmp")
      .And.Contain(":__ply_strridx")
      .And.Contain(":__ply_strendswith")
      .And.Contain(":__ply_strreplace")
      .And.Contain(":__ply_strsplit")
      .And.Contain(":__ply_strjoin")
      .And.Contain(":__ply_strtrim")
      .And.Contain(":__ply_strpad")
      .And.Contain(":__ply_fmtradix")
      .And.Contain(":__ply_parse_dn_int")
      .And.Contain("set \"_BANG=!\""));

    // Hex interpolation via FormatRadix also emits cleanly through CSharpFrontend.
    var hexScript = EmitCSharp("using System; public static class HexOut { public static int Run() { int x = 255; Console.WriteLine($\"{x:X4}\"); return 0; } }");
    Assert.That(hexScript, Does.Contain(":__ply_fmtradix"));

    // Opaque string equality (no Console.WriteLine or string content ops) skips streq and keeps pure ASCII.
    var opaqueEq = EmitCSharp("public static class OpaqueEq { public static int Run() { string a = \"\\u00e9\"; string b = \"e\\u0301\"; return a == b ? 1 : 0; } }");
    Assert.That(opaqueEq, Does.Not.Contain(":__ply_streq"));

    // End-to-end CSharpFrontend -> IrInterpreter -> BatchEmitter.Legalize -> BatchEmitter.Emit check.
    const string combinedSource = """
      using System;
      using System.Buffers.Binary;
      using System.Numerics;
      public enum Tint { Red = 1, Green = 2, Blue = 4 }
      public static class Kernel {
        public static int Run() {
          int log = BitOperations.Log2(64u);
          uint swapped = BinaryPrimitives.ReverseEndianness(0x01020304u);
          byte[] buf = [0x01, 0x02, 0x03, 0x04];
          int be = BinaryPrimitives.ReadInt32BigEndian(buf);
          string hex = $"{255:X4}";
          int parsed = int.Parse(" -12 ");
          string trimmed = "  ab  ".Trim();
          string padded = trimmed.PadLeft(4, '0');
          string[] parts = "x,y,z".Split(',');
          string joined = string.Join("-", parts);
          bool ends = joined.EndsWith("z", StringComparison.Ordinal);
          int last = "ababa".LastIndexOf("ba", StringComparison.Ordinal);
          string rep = "foo bar foo".Replace("foo", "qux", StringComparison.Ordinal);
          string[] names = Enum.GetNames<Tint>();
          Tint[] values = Enum.GetValues<Tint>();
          return log + (swapped == 0x04030201u ? 10 : 0) + (be == 0x01020304 ? 10 : 0)
            + (hex == "00FF" ? 5 : 0) + parsed + padded.Length + joined.Length + (ends ? 1 : 0)
            + last + rep.Length + names.Length + (int)values[2];
        }
      }
      """;
    var imported = CSharpFrontend.Import("Combined.cs", combinedSource);
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(IrInterpreter.Call(imported.Module!, "Run", []), Is.EqualTo(50));
    var legalized = BatchEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module);
    EmitValid(legalized);
  }

  [Test]
  public void EmitsPureCmdSoftwareFloatingPointAndLegalizedMath() {
    // 1. C# f32/f64 arithmetic, comparisons, conversions, rounding, classification, and FloatLegalization transcendentals.
    const string mathSource = """
      using System;
      public static class FloatKernel {
        public static double Calc(double a, float b) {
          double sum = a + b;
          double diff = a - b;
          double prod = a * b;
          double quot = a / b;
          double rem = a % b;
          float fneg = -b;
          double dneg = -a;
          float fsum = b + 1.5f;
          float fmul = fsum * 2.0f;
          float fdiv = fmul / 3.0f;
          float frem = fdiv % 0.5f;
          bool cmp = a < b && a <= b && a > b && a >= b && a == b && a != b && b < fsum;
          double sq = Math.Sqrt(Math.Abs(sum));
          float sqf = MathF.Sqrt(MathF.Abs(fneg));
          double cs = Math.CopySign(a, dneg);
          float csf = MathF.CopySign(b, fneg);
          double mn = Math.Min(a, b);
          double mx = Math.Max(a, b);
          float mnf = MathF.Min(b, fsum);
          double cl = Math.Clamp(a, 0.0, 10.0);
          int sg = Math.Sign(a);
          int sgf = MathF.Sign(b);
          double r1 = Math.Truncate(a) + Math.Floor(a) + Math.Ceiling(a) + Math.Round(a);
          double r2 = Math.Round(a, 2) + Math.Round(a, MidpointRounding.AwayFromZero);
          float r3 = MathF.Round(b, 2);
          double trig = Math.Sin(a) + Math.Cos(a) + Math.Exp(a) + Math.Log(Math.Abs(a) + 1.0) + Math.Pow(Math.Abs(a) + 1.0, 2.0);
          bool cls = double.IsNaN(a) || double.IsInfinity(a) || double.IsFinite(a) || double.IsNegative(a)
            || double.IsNormal(a) || double.IsSubnormal(a) || double.IsInteger(a);
          long bits = BitConverter.DoubleToInt64Bits(a);
          double back = BitConverter.Int64BitsToDouble(bits);
          int fbits = BitConverter.SingleToInt32Bits(b);
          float fback = BitConverter.Int32BitsToSingle(fbits);
          int i32 = (int)a;
          long i64 = (long)a;
          uint u32 = (uint)a;
          ulong u64 = (ulong)a;
          double fromInts = (double)i32 + (double)i64 + (double)u32 + (double)u64;
          string s = a.ToString() + ":" + b.ToString();
          double parsed = double.Parse("3.25");
          Console.WriteLine(s);
          return sum + diff + prod + quot + rem + sq + sqf + cs + csf + mn + mx + mnf + cl + sg + sgf
            + r1 + r2 + r3 + trig + back + fback + fromInts + parsed + (cmp || cls ? 1.0 : 0.0);
        }

        public static float SingleOut(float x) => x + 1.0f;
      }
      """;
    var imported = CSharpFrontend.Import("FloatKernel.cs", mathSource);
    Assert.That(imported.Diagnostics, Is.Empty);
    var legalized = BatchEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module);
    var script = EmitValid(legalized);
    Assert.That(script, Does.Contain(":__ply_f32_to_f64")
      .And.Contain(":__ply_f64_to_f32")
      .And.Contain(":__ply_f64_add")
      .And.Contain(":__ply_f64_mul")
      .And.Contain(":__ply_f64_div")
      .And.Contain(":__ply_f64_rem")
      .And.Contain(":__ply_f64_sqrt")
      .And.Contain(":__ply_f64_cmp")
      .And.Contain(":__ply_f64_class")
      .And.Contain(":__ply_f64_minmax")
      .And.Contain(":__ply_f64_round")
      .And.Contain(":__ply_f64_rdig")
      .And.Contain(":__ply_i64_to_f64")
      .And.Contain(":__ply_f64_to_int")
      .And.Contain(":__ply_f64_fmt")
      .And.Contain(":__ply_f64_parse"));

    // 2. Crafted IR covering remaining float ops: RoundHalfUp, ToInt32/ToUint32, FormatEcma, FixedDotNet,
    //    FixedEcma, FormatVisualBasic, ParseNumberEcma, ParseFloatEcma, ParseIntEcma (1-arg & 2-arg),
    //    IrConversion.Trap/Saturate on float->int, GenericEquals/GenericCompare on f32/f64, float arrays/structs.
    var pD = new IrLocal("d", IrType.F64);
    var pF = new IrLocal("f", IrType.F32);
    var pS = new IrLocal("s", IrType.String);
    var fStruct = new IrStructType("Pair", [new("X", IrType.F64, false), new("Y", IrType.F32, false)]);
    var fStructType = IrType.Struct(fStruct);
    var fn = new IrFunction("FloatAll", true, IrType.F64, [pD, pF, pS], [], new([
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.RoundHalfUp, IrType.F64, [new IrLocalRef(pD)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [new IrLocalRef(pD)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [new IrLocalRef(pD)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [new IrLocalRef(pD)])),
      new IrExprStmt(NumberTextOperations.Fixed(IrIntrinsicOp.FixedDotNet, new IrLocalRef(pD), 2)),
      new IrExprStmt(NumberTextOperations.Fixed(IrIntrinsicOp.FixedEcma, new IrLocalRef(pD), 3)),
      new IrExprStmt(NumberTextOperations.VisualBasic(new IrLocalRef(pF), ',')),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.F32, [new IrLocalRef(pS)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseNumberEcma, IrType.F64, [new IrLocalRef(pS)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseFloatEcma, IrType.F64, [new IrLocalRef(pS)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [new IrLocalRef(pS)])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [new IrLocalRef(pS), new IrConst(IrType.I32, 16)])),
      new IrExprStmt(new IrConvert(IrType.I32, new IrLocalRef(pD), IrConversion.Trap)),
      new IrExprStmt(new IrConvert(IrType.U8, new IrLocalRef(pF), IrConversion.Saturate)),
      new IrExprStmt(new IrConvert(IrType.F32, new IrConst(IrType.I8, 5), IrConversion.Wrap)),
      new IrExprStmt(new IrConvert(IrType.F64, new IrLocalRef(pD), IrConversion.Wrap)),
      new IrExprStmt(new IrGenericEquals(new IrLocalRef(pD), new IrLocalRef(pD))),
      new IrExprStmt(new IrGenericEquals(new IrLocalRef(pF), new IrLocalRef(pF))),
      new IrExprStmt(new IrGenericCompare(new IrLocalRef(pD), new IrLocalRef(pD))),
      new IrExprStmt(new IrGenericCompare(new IrLocalRef(pF), new IrLocalRef(pF))),
      new IrExprStmt(new IrNewArray(IrType.Array(IrType.F64), new IrConst(IrType.I32, 2))),
      new IrExprStmt(new IrStructDefault(fStructType)),
      new IrWriteLine(new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [new IrLocalRef(pD)])),
      new IrReturn(new IrLocalRef(pD))
    ]));
    var craftedScript = EmitValid(new IrModule("FloatAllMod", [fn]) { Types = [fStruct] });
    Assert.That(craftedScript, Does.Contain(":__ply_f64_to_ecma32").And.Contain(":__ply_parse_int_ecma"));
  }

  [Test]
  public void EmitsPureCmdArbitraryPrecisionBigInt() {
    var pA = new IrLocal("a", IrType.BigInt);
    var pB = new IrLocal("b", IrType.BigInt);
    var lDef = new IrLocal("defBig", IrType.BigInt);

    IrExpr R(IrLocal l) => new IrLocalRef(l);
    var huge = BigInteger.Parse("1234567890123456789012345678901234567890");
    var fn = new IrFunction("BigAll", true, IrType.BigInt, [pA, pB], [lDef], new([
      new IrDeclare(lDef, null),
      new IrAssign(lDef, new IrBigConst(BigInteger.Zero)),
      new IrExprStmt(new IrBigConst(huge)),
      new IrExprStmt(new IrBigConst(-huge)),
      new IrExprStmt(new IrUnary(IrUnaryOp.Negate, R(pA))),
      new IrExprStmt(new IrUnary(IrUnaryOp.BitNot, R(pA))),
      new IrExprStmt(new IrBinary(IrBinaryOp.Add, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.Subtract, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.Multiply, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.Divide, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.Remainder, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.And, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.Or, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.Xor, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.ShiftLeft, R(pA), new IrConst(IrType.I32, 33))),
      new IrExprStmt(new IrBinary(IrBinaryOp.ShiftRight, R(pA), new IrConst(IrType.I32, 17))),
      new IrExprStmt(new IrBinary(IrBinaryOp.Equal, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.NotEqual, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.Less, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.LessOrEqual, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.Greater, R(pA), R(pB))),
      new IrExprStmt(new IrBinary(IrBinaryOp.GreaterOrEqual, R(pA), R(pB))),
      new IrExprStmt(new IrConvert(IrType.BigInt, new IrConst(IrType.I32, -42), IrConversion.Wrap)),
      new IrExprStmt(new IrConvert(IrType.BigInt, new IrConst(IrType.U32, 42), IrConversion.Wrap)),
      new IrExprStmt(new IrConvert(IrType.BigInt, new IrConst(IrType.I64, -99), IrConversion.Wrap)),
      new IrExprStmt(new IrConvert(IrType.BigInt, new IrConst(IrType.U64, 99), IrConversion.Wrap)),
      new IrExprStmt(new IrConvert(IrType.BigInt, new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, 12.5f)), IrConversion.Trap)),
      new IrExprStmt(new IrConvert(IrType.BigInt, new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 123.75)), IrConversion.Trap)),
      new IrExprStmt(new IrConvert(IrType.I32, R(pA), IrConversion.Wrap)),
      new IrExprStmt(new IrConvert(IrType.I64, R(pA), IrConversion.Trap)),
      new IrExprStmt(new IrConvert(IrType.U8, R(pA), IrConversion.Trap)),
      new IrExprStmt(new IrConvert(IrType.F64, R(pA), IrConversion.Wrap)),
      new IrReturn(R(lDef))
    ]));
    var script = EmitValid(new IrModule("BigAllMod", [fn]));
    Assert.That(script, Does.Contain("_BI_b0_s=0,_BI_b0_n=0")
      .And.Contain(":__ply_bi_neg")
      .And.Contain(":__ply_bi_not")
      .And.Contain(":__ply_bi_add")
      .And.Contain(":__ply_bi_mul")
      .And.Contain(":__ply_bi_divrem")
      .And.Contain(":__ply_bi_bit")
      .And.Contain(":__ply_bi_shift")
      .And.Contain(":__ply_bi_cmp")
      .And.Contain(":__ply_bi_from_i64")
      .And.Contain(":__ply_bi_to_int")
      .And.Contain(":__ply_bi_to_f64")
      .And.Contain(":__ply_f64_to_bi")
      .And.Contain(":__ply_bi_fmt")
      .And.Contain(":__ply_bi_parse"));
  }

}
