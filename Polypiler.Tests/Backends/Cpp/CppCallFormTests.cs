using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The forms on both sides of a call (#4585): a function gives a new container by value and takes one by a reference to it,
/// whatever holds it in the caller, unless the two could be told apart. All functions give the values of the interpreter,
/// and the address sanitizer sees that no call goes on with a container that was let go.
/// </summary>
[TestFixture]
public sealed class CppCallFormTests {

  /// <summary>Test design 1: every result is new, and the place it goes to is shared.</summary>
  private const string Given = """
    using System.Collections.Generic;
    public sealed class Node { public byte[] Key; public int[][] Rows = new[] { new[] { 1 }, new[] { 2 } }; public ulong[] Bits; public List<short> Items; }
    public static class Given {
      private static byte[] Twice(byte[] a) { var r = new byte[a.Length]; for (var i = 0; i < a.Length; ++i) r[i] = (byte)(a[i] * 2); return r; }
      private static int[] Row(int n) { var r = new int[n + 2]; r[0] = n; r[n + 1] = 7; return r; }
      private static ulong[] Both(ulong n) { var r = new ulong[] { n, n + 1 }; r[0]++; return r; }
      private static ulong[] Passes(ulong n) => Both(n * 2);
      private static List<short> Counted(int n) { var l = new List<short>(); for (var i = 0; i <= n; ++i) l.Add((short)i); return l; }
      private static uint[] Named(int n) { var r = new uint[n + 1]; r[n] = 5; return r; }
      private static Dictionary<int, int> Squares(int n) { var m = new Dictionary<int, int>(); for (var i = 0; i < n; ++i) m[i] = i * i; return m; }
      public static int ToKey(int n) { var o = new Node(); if (n > 2) o.Key = Twice(new byte[n]); var t = Twice(new byte[] { 1, (byte)n }); if (o.Key != null) t = Twice(t); return t[1]; }
      public static int ToElement(int n) { var o = new Node(); var first = o.Rows[1]; if (n > 1) o.Rows[1] = Row(n); first[0] += 4; var now = o.Rows[1]; now[0]++; return o.Rows[1][0] * 10 + first[0] + Row(1)[0]; }
      public static ulong ToField(int n) { var o = new Node(); if (n > 0) o.Bits = Passes((ulong)n); return o.Bits == null ? 9 : o.Bits[0] * 10 + o.Bits[1]; }
      public static int ToFieldAsList(int n) { var o = new Node(); if (n > 0) o.Items = Counted(n); return n > 0 ? o.Items.Count + Counted(2)[1] : 9; }
      public static uint ToTwoNames(int n) { var a = Named(n); var b = a; b[0] += 3; return a[0] * 10 + Named(1)[1]; }
      public static uint ToChoice(int n) { var a = Named(1); var b = a; if (n > 3) a = Named(n); b[1]++; return a[a.Length - 1] * 10 + b[1]; }
      public static int ToMap(int n) { var m = Squares(1); var k = m; if (n > 0) m = Squares(n); k[7] = 3; return m.Count * 100 + k.Count * 10 + Squares(3)[2]; }
    }
    """;

  /// <summary>Test design 2: every argument is shared, and the function reads it, writes it, makes it longer or hands it on.</summary>
  private const string Lent = """
    using System.Collections.Generic;
    public sealed class Shelf { public short[] Kept; }
    public sealed class Box { public int[] Data; public List<byte> Tail; public Box(int n) { if (n > 0) { Data = new[] { n, 2, 3 }; Tail = new List<byte>(); } } }
    public static class Lent {
      private static int Sum(int[] a) { var s = 0; foreach (var x in a) s = s * 10 + x; return s; }
      private static void Bump(int[] a, int by) { for (var i = 0; i < a.Length; ++i) a[i] += by; }
      private static void Outer(int[] a) { if (a.Length > 1) Inner(a); }
      private static void Inner(int[] a) { if (a.Length > 0) a[1] = 9; }
      private static void Grow(List<byte> l, int n) { for (var i = l.Count; i < n; ++i) l.Add((byte)i); }
      private static long Pair(long[] a, long[] b) { var n = a.Length; b[0] += 5; return a[0] * 10 + n; }
      private static short[] Make(int n) { var r = new short[] { (short)n, 4 }; return r; }
      private static short[] Keep(Shelf s, short[] a) { s.Kept = a; return a; }
      private static int Add(short[] a) { if (a.Length == 0) return 0; a[0] += 5; return a[0]; }
      public static int Read(int n) => Sum(new Box(n).Data);
      public static int Written(int n) { var b = new Box(n); var other = b.Data; Bump(b.Data, n); return Sum(other); }
      public static int HandedOn(int n) { var b = new Box(n); var other = b.Data; Outer(b.Data); return Sum(other); }
      public static int Longer(int n) { var b = new Box(n); var other = b.Tail; Grow(b.Tail, n); return other.Count * 10 + b.Tail.Count; }
      public static long Twice(int n) { var a = new long[] { n, 2 }; var b = a; return Pair(a, b); }
      public static int CallWritten(int n) { var s = new Shelf(); var a = Add(Keep(s, Make(n))); return a * 100 + s.Kept[0]; }
    }
    """;

  /// <summary>Test design 3, 4 and 6: each container has two names on the way through the call, or may be replaced during it.</summary>
  private const string Same = """
    using System;
    using System.Collections.Generic;
    public sealed class Home { public int[] Last; }
    public abstract class Step { public abstract int Run(sbyte[] a); }
    public sealed class Reads : Step { public override int Run(sbyte[] a) { if (a.Length > 0) a[0]++; return a[0]; } }
    public sealed class Keeps : Step { public sbyte[] Last; public override int Run(sbyte[] a) { Last = a; Last[1] = 8; return 1; } }
    public sealed class Owner {
      private uint[] _now = { 1, 2 }; private uint[] _old;
      private uint Swap(uint[] a) { if (a.Length < 2) return 0; _old = _now; _now = new uint[] { 50, 60 }; _old = null; return a[0] * 10 + a[1]; }
      public uint Run(uint n) { _now = new uint[] { n, 3 }; return Swap(_now) * 100 + _now[0]; }
    }
    public static class Same {
      private static int[] Kept(Home h, int n) { var r = new[] { n, 2 }; h.Last = r; return r; }
      private static byte[] Back(byte[] a) { if (a.Length > 1) a[1]++; return a; }
      private static long[] Element(long[][] rows, int i) => rows[i];
      private static char[] Again(char[] a) { if (a.Length > 3) a = new[] { 'x', 'y' }; a[0]++; return a; }
      private static Func<int> Closed(ushort[] a) { a[0]++; return () => a[0] + a.Length; }
      private static int Missing(float[] a) => a == null ? -5 : a.Length;
      private static IEnumerable<int> Walk(double[] a) { for (var i = 0; i < a.Length; ++i) yield return (int)a[i]; }
      public static int Field(int n) { var h = new Home(); var a = Kept(h, n); a[0] += 5; return h.Last[0]; }
      public static int Parameter(int n) { var a = new byte[] { (byte)n, 2 }; var b = Back(a); b[0] += 5; return a[0] * 10 + a[1]; }
      public static long AnElement(int n) { var rows = new[] { new long[] { 1, 2 }, new long[] { 3, 4 } }; var a = Element(rows, n); a[0] += 5; return rows[n][0]; }
      public static int Assigned(int n) { var a = new char[n + 1]; a[0] = 'a'; var b = Again(a); return a[0] * 1000 + b[0]; }
      public static int Captured(int n) { var a = new ushort[] { (ushort)n, 1 }; var f = Closed(a); a[0] += 3; return f(); }
      public static int Tested(int n) { float[] a = null; if (n > 2) a = new float[n]; return Missing(a); }
      public static int Later(int n) { var a = new double[] { n, 2 }; var s = Walk(a); a[0] = 7; var r = 0; foreach (var x in s) r = r * 10 + x; return r; }
      public static int InSlot(int n) { Step s = new Reads(); if ((n & 1) != 0) s = new Keeps(); var a = new sbyte[] { (sbyte)n, 2 }; var r = s.Run(a); a[0] += 2; return r * 1000 + a[0] * 10 + a[1]; }
      public static uint Replaced(int n) => new Owner().Run((uint)n);
    }
    """;

  /// <summary>Test design 5: where a missing array throws, and what was done before.</summary>
  private const string Missing = """
    using System;
    using System.Collections.Generic;
    public class Reader { public int Steps; public virtual int Read(byte[] a) { var n = a.Length; Steps += 10; return n; } }
    public sealed class Later : Reader { public override int Read(byte[] a) { Steps += 100; return Steps > 0 ? 5 : a.Length; } }
    public sealed class Tally {
      public int Steps; private int[] _data; private List<short> _list;
      public Tally(int n) { if (n > 1) { _data = new int[n]; _list = new List<short>(); for (var i = 0; i < n; ++i) _list.Add((short)i); } }
      private int Count(int[] a) => a.Length * 2;
      private int Through(int[] a, int k) { Steps++; return k; }
      private int Again(int[] a) { var r = Count(a); Steps += 3; return r; }
      private int Walk(List<short> l) { var s = 0; foreach (var x in l) s += x; Steps += 5; return s; }
      private int Size(List<short> l) { while (l.Count > 9) return 1; Steps += 7; return 2; }
      private int First(int[] a, int k) { Steps++; return k > 2 ? a[0] : k; }
      private int Then(int[] a, int k) { var r = First(a, k); Steps += 9; return r; }
      public int Run(int k, int n) { switch (k) { case 0: return Again(_data); case 1: return Walk(_list); case 2: return Size(_list); case 3: return Then(_data, n); default: return Through(_data, n); } }
    }
    public static class Missing {
      private static int _steps;
      private static byte[] Of(int n) { byte[] a = null; if (n >= 0) a = new byte[n]; return a; }
      private static int First(byte[] a) { var n = a.Length; _steps += 10; return n; }
      private static int Given(byte[] a) { var n = a.Length; _steps += 10; return n; }
      private static int Below(byte[] a) => First(a) + 1;
      private static int Late(byte[] a, int n) { _steps += 100; return n > 2 ? a.Length : n; }
      private static int Branch(byte[] a, int n) { if (n > 2 && a.Length > 2) return 5; return n; }
      private static int Beside(byte[] a, int n) { var s = a.Length; return s + n; }
      private static int Step() => ++_steps;
      private static int Try(Func<int> f) { _steps = 0; try { return f() * 1000 + _steps; } catch (NullReferenceException) { return -1 - _steps; } catch (IndexOutOfRangeException) { return -5000 - _steps; } }
      private static Reader Pick(int n) { Reader r = new Reader(); if ((n & 1) != 0) r = new Later(); return r; }
      public static int InSlot(int n) { var r = Pick(n); var a = -7; try { a = r.Read(Of(n - 2)); } catch (NullReferenceException) { a = -1; } return a * 1000 + r.Steps; }
      private static int Counts(int k, int n) { var t = new Tally(n); var a = -7; try { a = t.Run(k, n); } catch (NullReferenceException) { a = -1; } return a * 1000 + t.Steps; }
      public static int OfItsObject(int n) => Counts(0, n);
      public static int WalkedOver(int n) => Counts(1, n);
      public static int InLoop(int n) => Counts(2, n);
      public static int LateThroughAnother(int n) => Counts(3, n);
      public static int Unread(int n) => Counts(4, n);
      public static int AtOnce(int n) => Try(() => First(Of(n - 2)));
      public static int ThroughAnother(int n) => Try(() => Below(Of(n - 2)));
      public static int BehindAnEffect(int n) => Try(() => Late(Of(n - 4), n));
      public static int InBranch(int n) => Try(() => Branch(Of(n - 5), n));
      public static int BesideAnEffect(int n) => Try(() => Beside(Of(n - 2), Step()));
      public static int BesideAnother(int n) { var t = new[] { 1, 2, 3 }; return Try(() => Beside(Of(n - 2), t[n])); }
      public static int WrittenDown(int n) => Try(() => Given(null) + n);
    }
    """;

  /// <summary>The checks of the build: MinGW has no library of the sanitizers, there the assertions of libstdc++ stand alone.</summary>
  private static readonly string[] Sanitizers = OperatingSystem.IsLinux()
    ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all", "-D_GLIBCXX_ASSERTIONS"]
    : ["-D_GLIBCXX_ASSERTIONS"];

  private static string BehindTheHelpers(string source) => source[source.IndexOf("\n} // namespace\n", StringComparison.Ordinal)..];

  private static string[] Lines(string source) => [.. BehindTheHelpers(source).Split('\n').Where(line => !line.EndsWith(';')).Select(line => line.Trim())];

  [Test, Category("Slow")]
  public void ANewContainer_IsReturnedByValue([Values] CppStandard standard) {
    var source = Check(Given, standard, Sanitizers);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("std::make_shared<std::vector<std::uint8_t>>(twice("));
      Assert.That(source, Does.Contain("std::make_shared<std::vector<std::int32_t>>(row("));
      Assert.That(source, Does.Contain("std::make_shared<std::vector<std::uint64_t>>(passes("));
      Assert.That(source, Does.Contain("std::make_shared<std::vector<std::int16_t>>(counted("));
      Assert.That(source, Does.Contain("auto a = std::make_shared<std::vector<std::uint32_t>>(named("));
      Assert.That(Lines(source).Where(line => line.StartsWith("static std::shared_ptr<", StringComparison.Ordinal)), Is.Empty);
    });
  }

  [Test, Category("Slow")]
  public void ASharedArgument_IsLentAsTheContainerItself([Values] CppStandard standard) {
    var source = Check(Lent, standard, Sanitizers);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("sum(const std::vector<std::int32_t>& a)"));
      Assert.That(source, Does.Contain("bump(std::vector<std::int32_t>& a, std::int32_t by)"));
      Assert.That(source, Does.Contain("outer(std::vector<std::int32_t>& a)"));
      Assert.That(source, Does.Contain("grow(std::vector<std::uint8_t>& l, std::int32_t n)"));
      Assert.That(source, Does.Contain("add(std::vector<std::int16_t>& a)"));
      Assert.That(source, Does.Contain("add(ply_deref(keep(s, "));
    });
  }

  [Test, Category("Slow")]
  public void AContainerWithTwoNames_IsSharedAcrossTheCall([Values] CppStandard standard) {
    var source = Check(Same, standard, Sanitizers);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("static std::shared_ptr<std::vector<std::int32_t>> kept("));
      Assert.That(source, Does.Contain("static std::shared_ptr<std::vector<std::uint8_t>> back("));
      Assert.That(source, Does.Contain("static std::shared_ptr<std::vector<std::int64_t>> element("));
      Assert.That(source, Does.Contain("missing(const std::shared_ptr<std::vector<float>>&"));
      Assert.That(source, Does.Contain("swap(std::shared_ptr<std::vector<std::uint32_t>> a)"));
    });
  }

  [Test, Category("Slow")]
  public void AMissingContainer_ThrowsWhereTheFunctionWould([Values] CppStandard standard) {
    var source = Check(Missing, standard, Sanitizers);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("first(const std::vector<std::uint8_t>& a)"));
      Assert.That(source, Does.Contain("below(const std::vector<std::uint8_t>& a)"));
      Assert.That(source, Does.Contain("Tally::again(const std::vector<std::int32_t>& a)"));
      Assert.That(source, Does.Contain("Tally::walk(const std::vector<std::int16_t>& l)"));
      Assert.That(source, Does.Contain("Tally::size(const std::vector<std::int16_t>& l)"));
      Assert.That(source, Does.Contain("Tally::then(const std::shared_ptr<std::vector<std::int32_t>>& a"));
      Assert.That(source, Does.Contain("late(const std::shared_ptr<std::vector<std::uint8_t>>& a"));
      Assert.That(source, Does.Contain("branch(const std::shared_ptr<std::vector<std::uint8_t>>& a"));
      Assert.That(source, Does.Contain("beside(const std::shared_ptr<std::vector<std::uint8_t>>& a"));
    });
  }

}
