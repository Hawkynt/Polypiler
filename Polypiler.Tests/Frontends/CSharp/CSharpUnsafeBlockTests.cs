using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Blocks of bytes moved through references and the question for the order of bytes (#4318), against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpUnsafeBlockTests {

  private static string Source(string body, string members = "") => $$"""
    using System; using System.Runtime.CompilerServices; using System.Runtime.InteropServices; using System.Runtime.Intrinsics;
    public static class Snippet {
      private static byte[] Bytes(int n) { var a = new byte[n]; for (var i = 0; i < n; ++i) a[i] = (byte)(i * 7 + 1); return a; }
      private static int Sum(byte[] s) { var r = s.Length; foreach (var x in s) r = r * 31 + x; return r; }
      {{members}}
      public static int F(int n) { n &= 3; {{body}} }
    }
    """;

  private const string Start = "var t = Bytes(80); ref var r = ref MemoryMarshal.GetArrayDataReference(t); ";

  private static string AgreesWithDotNet(string body, string members = "") => CSharpSourceAgreement.Require(Source(body, members));

  /// <summary>
  /// Test design 1 to 3: blocks through vectors of each width. .NET copies a vector wider than the registers of the
  /// machine in halves, so a wide block that overlaps what it is read from is no measure.
  /// </summary>
  [TestCase("Unsafe.WriteUnaligned(ref Unsafe.Add(ref r, n + 40), Unsafe.ReadUnaligned<Vector64<byte>>(ref r));")]
  [TestCase("Unsafe.WriteUnaligned(ref Unsafe.Add(ref r, n + 40), Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.Add(ref r, n)));")]
  [TestCase("Unsafe.WriteUnaligned(ref Unsafe.Add(ref r, 48), Unsafe.ReadUnaligned<Vector256<byte>>(ref Unsafe.Add(ref r, n)));")]
  [TestCase("var u = Bytes(90); Unsafe.WriteUnaligned(ref r, Unsafe.ReadUnaligned<Vector512<byte>>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(u), 20 + n)));")]
  [TestCase("Unsafe.WriteUnaligned(ref Unsafe.Add(ref r, n), Unsafe.ReadUnaligned<Vector128<ushort>>(ref Unsafe.Add(ref r, 1)));")]
  [TestCase("Unsafe.CopyBlockUnaligned(ref Unsafe.Add(ref r, 50), ref Unsafe.Add(ref r, n), (uint)(n * 10));")]
  [TestCase("uint c = 5; Unsafe.CopyBlock(ref Unsafe.Add(ref r, n + 40), ref r, c);")]
  [TestCase("Unsafe.InitBlockUnaligned(ref Unsafe.Add(ref r, n), r, (uint)n);")]
  [TestCase("Unsafe.InitBlock(ref Unsafe.Add(ref r, 80 - n), (byte)(n + 254), (uint)n);")]
  [TestCase("Unsafe.InitBlockUnaligned(ref r, 9, 80);")]
  public void Block_IsMoved(string body) => AgreesWithDotNet($"{Start}{body} return Sum(t);");

  /// <summary>Test design 4: the copy of a match of DEFLATE, as CompressionWorkbench writes it.</summary>
  [Test]
  public void Match_IsCopiedInBlocks() {
    const string copy = """
      private static void CopyMatch(ref byte destination, int distance, int length) {
        ref var source = ref Unsafe.Subtract(ref destination, distance);
        if (distance >= 16) {
          var i = 0;
          do { Unsafe.WriteUnaligned(ref Unsafe.Add(ref destination, i), Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.Add(ref source, i))); i += 16; } while (i < length);
        } else if (distance == 1)
          Unsafe.InitBlockUnaligned(ref destination, source, (uint)length);
        else
          for (var i = 0; i < length; ++i) Unsafe.Add(ref destination, i) = Unsafe.Add(ref source, i);
      }
      """;
    var written = AgreesWithDotNet(Start + "CopyMatch(ref Unsafe.Add(ref r, 20), 16 + n, 17 + n * 8); CopyMatch(ref Unsafe.Add(ref r, 60), n + 1, n * 6); return Sum(t);", copy);
    Assert.That(written, Does.Contain("Array.Copy(").Or.Contain("Buffer.BlockCopy("), written);
  }

  /// <summary>A function that only fills or copies walks its arrays too.</summary>
  [Test]
  public void Parameter_OfABlockOnly_Walks()
    => AgreesWithDotNet(Start + "Move(ref r, ref Unsafe.Add(ref r, 40), (uint)n); Zero(ref Unsafe.Add(ref r, n)); return Sum(t);",
      "private static void Move(ref byte a, ref byte b, uint c) => Unsafe.CopyBlock(ref a, ref b, c); private static void Zero(ref byte a) => Unsafe.InitBlock(ref a, 0, 3);");

  /// <summary>Test design 3: the question decides what is left of a condition, and is <c>true</c> as a value.</summary>
  [TestCase("return BitConverter.IsLittleEndian ? n : BitConverter.ToInt32(t, n);")]
  [TestCase("if (!BitConverter.IsLittleEndian) return BitConverter.ToInt32(t, n); return n + 1;")]
  [TestCase("if (BitConverter.IsLittleEndian) n += 2; else n = 0; return n;")]
  [TestCase("var little = BitConverter.IsLittleEndian; return little && n > 1 ? 5 : 6;")]
  public void ByteOrder_IsLittle(string body) => Assert.That(AgreesWithDotNet("var t = Bytes(8); " + body), Does.Not.Contain("LittleEndian").And.Not.Contain("ToInt32"));

  /// <summary>Test design 2: a block that leaves the array traps.</summary>
  [TestCase("Unsafe.WriteUnaligned(ref Unsafe.Add(ref r, 65), Unsafe.ReadUnaligned<Vector128<byte>>(ref r));", IrTrap.IndexOutOfRange)]
  [TestCase("Unsafe.WriteUnaligned(ref r, Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.Subtract(ref r, 1)));", IrTrap.IndexOutOfRange)]
  [TestCase("Unsafe.InitBlock(ref Unsafe.Add(ref r, 78), 1, 3);", IrTrap.ArgumentOutOfRange)]
  public void Block_BehindTheEnd_Traps(string body, IrTrap trap) {
    var module = PrototypeFixture.Import("Snippet.cs", Source($"{Start}{body} return 0;"));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("F", [0])), Is.EqualTo(PrototypeFixture.Trap(trap)));
  }

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("var v = Unsafe.ReadUnaligned<Vector128<byte>>(ref r); Unsafe.WriteUnaligned(ref r, v);", "Vector128")]
  [TestCase("Unsafe.WriteUnaligned(ref r, Unsafe.ReadUnaligned<Vector128<byte>>(ref r) + Unsafe.ReadUnaligned<Vector128<byte>>(ref r));", "Vector128")]
  [TestCase("Unsafe.WriteUnaligned(ref Unsafe.Add(ref r, n++), Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.Add(ref r, n)));", "Unsafe.WriteUnaligned of a place with an effect of its own")]
  [TestCase("Unsafe.InitBlock(ref t[n], 1, 2);", "Unsafe.InitBlock of a reference other than one into an array")]
  [TestCase("byte b = 1; Unsafe.CopyBlock(ref r, ref b, 1);", "Unsafe.CopyBlock of a reference other than one into an array")]
  public void OtherBlock_IsRefused(string body, string named) => CSharpSourceAgreement.RequireRefusal(Source($"{Start}{body} return Sum(t);"), named);

}
