using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>Words (#4714) that are read from a parameter which is a view of the slice it is given (#4664).</summary>
[TestFixture]
public sealed class CppReadWordTests {

  private const string Slice = "internal static List<byte> Slice(List<byte> l, int s, int e) { var n = l.Count; var r = new List<byte>(); var i = s < 0 ? Math.Max(n + s, 0) : Math.Min(s, n); var j = e < 0 ? Math.Max(n + e, 0) : Math.Min(e, n); for (; i < j; ++i) r.Add(l[i]); return r; }";

  /// <summary>The C++ of a function that reads a word from the slice it is given.</summary>
  private static string Written(string type, string slice, string exception) {
    var module = CppEmitter.Legalize(ImportCSharp($$"""
      using System;
      using System.Collections.Generic;
      public static class M {
        {{Slice}}
        static uint Little(uint a, uint b, uint c, uint d) => d << 24 | c << 16 | b << 8 | a;
        static uint Word({{type}} block, int i) => Little(block[i], block[i + 1], block[i + 2], block[i + 3]);
        public static uint F({{type}} d, int i) { try { var p = {{slice}}; return Word(p, i) ^ Word(p, 0); } catch ({{exception}}) { return 7; } }
      }
      """), () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: TargetPassOptions.Default);
    return string.Concat(CppEmitter.Emit(module, CppProfile.Cpp20).Select(file => file.Content));
  }

  [TestCase("byte[]", "d.AsSpan(1, 8).ToArray()")]
  [TestCase("List<byte>", "Slice(d, 1, 9)")]
  public void AWordOfAParameterThatIsAView_IsReadInIt(string type, string slice)
    => Assert.That(Written(type, slice, "Exception"), Does.Contain("word(std::span<const std::uint8_t> block, std::int32_t i)").And.Contain("return ply_load_endian<std::uint32_t, true>(block, i);")
      .And.Contain("std::span<const std::uint8_t> p = ").And.Not.Contain("ply_to_vector"));

  /// <summary>A word outside of a view is another exception than one outside of an array.</summary>
  [TestCase("IndexOutOfRangeException")]
  [TestCase("ArgumentOutOfRangeException")]
  public void AModuleThatTellsTheExceptionsApart_KeepsTheArrayOfAWord(string exception)
    => Assert.That(Written("byte[]", "d.AsSpan(1, 8).ToArray()", exception), Does.Contain("std::vector<std::uint8_t> p = ").And.Contain("ply_load_endian<std::uint32_t, true>(block, i)").And.Not.Contain("std::span<const std::uint8_t> block"));

  private const string Program = """
    using System;
    using System.Collections.Generic;
    public static class Blocks {
      SLICE
      static uint Little(uint a, uint b, uint c, uint d) => d << 24 | c << 16 | b << 8 | a;
      static byte[] Bytes() { var a = new byte[12]; for (var i = 0; i < a.Length; ++i) a[i] = (byte)(i * 37 + 129); return a; }
      static List<byte> Items() { var l = new List<byte>(); foreach (var b in Bytes()) l.Add(b); return l; }
      static uint Word(byte[] block, int i) => Little(block[i], block[i + 1], block[i + 2], block[i + 3]);
      static uint Passed(byte[] whole, int i) => Word(whole, i) + whole[0];
      static uint Listed(List<byte> items, int i) => Little(items[i], items[i + 1], items[i + 2], items[i + 3]) + (uint)items.Count;
      static uint Changed(byte[] own, int i) { own[0] ^= 1; return Little(own[i], own[i + 1], own[i + 2], own[i + 3]); }
      public static int OfArray(int n) { var a = Bytes(); try { var p = a.AsSpan(2, 8).ToArray(); return (int)(Passed(p, n) ^ Word(p, 0)); } catch (Exception) { return -1; } }
      public static int OfList(int n) { var l = Items(); try { var p = Slice(l, 2, 10); return (int)Listed(p, n); } catch (Exception) { return -1; } }
      public static int Alone(int n) { var l = Items(); try { return (int)Listed(Slice(l, n, n + 5), 1); } catch (Exception) { return -1; } }
      public static int Written(int n) { var a = Bytes(); try { var p = a.AsSpan(2, 8).ToArray(); return (int)Changed(p, n) + a[2]; } catch (Exception) { return -1; } }
    }
    """;

  private const string Apart = """
    using System;
    using System.Collections.Generic;
    public static class Apart {
      static uint Little(uint a, uint b, uint c, uint d) => d << 24 | c << 16 | b << 8 | a;
      static byte[] Bytes() { var a = new byte[12]; for (var i = 0; i < a.Length; ++i) a[i] = (byte)(i * 37 + 129); return a; }
      static uint Word(byte[] block, int i) => Little(block[i], block[i + 1], block[i + 2], block[i + 3]);
      public static int OfIndex(int n) { var a = Bytes(); try { var p = a.AsSpan(2, 8).ToArray(); return (int)Word(p, n); } catch (IndexOutOfRangeException) { return -1; } catch (ArgumentOutOfRangeException) { return -2; } }
    }
    """;

  private const string DotNet = """
    OfArray: -1 349 1697638000 -188975647 -1 -1
    OfList: -1 974516435 1597642232 -827751321 -1 -1
    Alone: -1 368102315 974516432 -1450942657 -827751324 -1
    Written: -1 974516629 1597642427 -827751126 -1 -1
    """;

  [Test, Category("Slow")]
  public void Words_AreThoseOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program.Replace("SLICE", Slice, StringComparison.Ordinal), "blocks", DotNet, [-1, 0, 1, 4, 5, 9], standard);

  [Test, Category("Slow")]
  public void TheException_IsTheOneOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Apart, "apart", "OfIndex: -1 974516427 -827751329 -1", [-1, 0, 4, 5], standard);

}
