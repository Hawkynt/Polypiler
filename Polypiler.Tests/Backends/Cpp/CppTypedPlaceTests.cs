using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A value is not given the type its place names already (#3595).</summary>
[TestFixture]
public sealed class CppTypedPlaceTests {

  private const string Program = """
    using System;
    using System.Collections.Generic;
    public enum Small : byte { A = 1, B = 200 }
    public class Holder {
      public int N;
      public Holder(byte b) { this.N = 1 + b; }
      public Holder(uint b) { this.N = 1000 + (int)b; }
      public int Of(byte b) { return 1 + b; }
      public int Of(uint b) { return 1000 + (int)b; }
    }
    public static class C {
      static readonly byte[] Box = { 1, 2, 255 };
      static readonly sbyte[] Low = { -128, 0, 127 };
      static readonly short[] Wide = { -32768, -1, 32767 };
      static readonly ushort[] Most = { 0, 65535, 7 };
      const byte K = 7;
      static ushort g = 65535;
      static sbyte Next(byte b) { g = 3; return b > 7 ? (sbyte)-9 : (sbyte)0; }
      static byte Last() { return 9; }
      static IEnumerable<byte> Some() { yield return 5; }
      static byte[] None() { return new byte[] { }; }
      static byte[] One() { return new byte[] { 7 }; }
      public static int F(int n) {
        byte b = 3;
        if (n > 1) b = 4;
        var a = new byte[] { 1, 2, (byte)n };
        a[0] = 200;
        var list = new List<byte> { 1, 2 };
        list.Add(3);
        list[0] = 9;
        byte c = n > 1 ? (byte)1 : (byte)2;
        var copy = list.ToArray();
        copy[1] = 77;
        int s = 0;
        foreach (var y in Some()) s = s * 3 + y;
        s = s * 3 + a[0]; s = s * 3 + a[2];
        Array.Fill(a, (byte)3);
        s = s * 3 + a[0]; s = s * 3 + b; s = s * 3 + c; s = s * 3 + list[0]; s = s * 3 + list[1]; s = s * 3 + copy[1];
        s = s * 3 + Box[n]; s = s * 3 + Low[n]; s = s * 3 + Wide[n]; s = s * 3 + Most[n]; s = s * 3 + K; s = s * 3 + g;
        s = s * 3 + Next(8); s = s * 3 + g; s = s * 3 + Last(); s = s * 3 + None().Length; s = s * 3 + One().Length + One()[0];
        s = s * 3 + new Holder((byte)1).N; s = s * 3 + new Holder(1u).N; s = s * 3 + new Holder(1u).Of((byte)1); s = s * 3 + new Holder(1u).Of(1u);
        return s * 3 + (int)Small.B;
      }
      public static int Room(int n) { try { return new byte[n].Length; } catch (Exception) { return -5; } }
    }
    """;

  private static string Emitted(IrModule module)
    => string.Concat(CppEmitter.Emit(Legalize(module, CppProfile.Cpp20)).OrderBy(file => file.Path, StringComparer.Ordinal).Select(file => file.Content));

  [TestCase("ply_c_box = {1u, 2u, 255u};")]
  [TestCase("ply_c_low = {-128, 0, 127};")]
  [TestCase("ply_c_wide = {-32768, -1, 32767};")]
  [TestCase("ply_c_most = {0u, 65535u, 7u};")]
  [TestCase("const std::uint8_t ply_c_k = 7u;")]
  [TestCase("std::uint16_t ply_g_g = 65535u;")]
  [TestCase("  ply_g_g = 3u;\n")]
  [TestCase("  return 9u;\n")]
  [TestCase("  std::uint8_t b = 3u;\n")]
  [TestCase("  b = 4u;\n")]
  [TestCase("  std::vector<std::uint8_t> a = {1u, 2u, static_cast<std::uint8_t>(n)};\n")]
  [TestCase("  ply_at(a, 0) = 200u;\n")]
  [TestCase("  list.push_back(3u);\n")]
  [TestCase("  ply_at(list, 0) = 9u;\n")]
  [TestCase(".push_back(5u);\n")]
  [TestCase("  return {};\n")]
  [TestCase("  return {7u};\n")]
  [TestCase("next(8u)")]
  [TestCase("->of(1u)")]
  [TestCase("  B = 200u")]
  public void AConstant_InAPlaceOfItsType_IsItsNumber(string expected) => Assert.That(Emitted(ImportCSharp(Program)), Does.Contain(expected));

  [TestCase("? static_cast<std::uint8_t>(1u) : static_cast<std::uint8_t>(2u);")]
  [TestCase("? static_cast<std::int8_t>(-9) : static_cast<std::int8_t>(0);")]
  [TestCase("std::fill(a.begin(), a.end(), static_cast<std::uint8_t>(3u));")]
  [TestCase("(static_cast<std::uint8_t>(1u))")]
  public void AConstant_WhosePlaceTakesItsType_KeepsTheCast(string expected) => Assert.That(Emitted(ImportCSharp(Program)), Does.Contain(expected));

  [TestCase("short", "(n > 0) ? static_cast<std::int16_t>(-300) : static_cast<std::int16_t>(5)", -300)]
  [TestCase("ushort", "(n > 0) ? static_cast<std::uint16_t>(300u) : static_cast<std::uint16_t>(5u)", 300)]
  public void AChoiceOfConstantsOf16Bits_KeepsTheCasts(string type, string expected, int value)
    => Assert.That(Emitted(ImportCSharp($"public static class C {{ public static {type} F(int n) {{ return n > 0 ? ({type})({value}) : ({type})5; }} }}")), Does.Contain(expected));

  [TestCase("new List<byte>(new byte[] { 1, 2 })", "= {1u, 2u};\n")]
  [TestCase("new List<byte>(new byte[a.Length])", "= ply_new_array<std::uint8_t>(static_cast<std::int32_t>(a.size()));\n")]
  public void AListOfANewArray_IsThatArray(string made, string expected)
    => Assert.That(Emitted(ImportCSharp($"using System.Collections.Generic; public static class C {{ public static int F(byte[] a) {{ var l = {made}; l.Add(a[0]); return l.Count; }} }}")), Does.Contain(" l " + expected));

  [Test]
  public void ASharedConstantArray_HoldsNumbers()
    => Assert.That(Emitted(ImportCSharp("public static class C { static readonly byte[] T = { 1, 2 }; static byte[] Pick(bool b) { return b ? T : null; } public static int F(bool b) { var t = Pick(b); return t == null ? 0 : t.Length; } }")), Does.Contain("{1u, 2u}"));

  [Test]
  public void ASharedVector_IsMadeOnce() {
    var source = Emitted(JavaScriptFrontend.Import("m.js", """
      export class Held {
        constructor() { /** @type {uint8[]|null} */ this.key = null; /** @type {uint32[]|null} */ this.words = null; }
        /** @param {uint8[]} key */
        set(key) { this.key = [...key]; this.words = new Uint32Array(4); }
        /** @returns {uint8[]|null} */
        get() { return this.key ? [...this.key] : null; }
      }
      """).Module!);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("std::make_shared<std::vector<std::uint8_t>>("));
      Assert.That(source, Does.Contain("std::make_shared<std::vector<std::uint32_t>>(ply_new_array<std::uint32_t>("));
      Assert.That(source, Does.Not.Contain("std::vector<std::uint8_t>>(std::vector<std::uint8_t>("));
      Assert.That(source, Does.Not.Contain("std::vector<std::uint8_t>(std::vector<std::uint8_t>"));
    });
  }

  [Test, Category("Slow")]
  public void TheProgram_GivesWhatDotNetGives() => CompileAndRunAllStandards(ImportCSharp(Program), """
    #include "c.hpp"
    #include <iostream>
    int main() { std::cout << c::f(0) << ' ' << c::f(1) << ' ' << c::f(2) << ' ' << c::room(-1) << ' ' << c::room(0) << ' ' << c::room(3); }
    """, output => Assert.That(output, Is.EqualTo("858443375 101523539 -371248016 -5 0 3")));

  [Test, Category("Slow")]
  public void NoConstant_IsANarrowingConversion()
    => Assert.That(CompileAndRun(Legalize(ImportCSharp("public static class C { static byte b = 0; static sbyte l = 0; static ushort m = 0; static short w = 0; static void Set() { b = 255; l = -128; m = 65535; w = -32768; } public static int F() { Set(); var a = new short[] { -32768, 32767 }; a = new short[] { 5, -5, 0 }; return b + l + m + w + a.Length; } }"), CppProfile.Cpp20), CppProfile.Cpp20, """
      #include "c.hpp"
      #include <iostream>
      int main() { std::cout << c::f(); }
      """, flags: ["-Wconversion", "-Wsign-conversion"]), Is.EqualTo("32897"));

}
