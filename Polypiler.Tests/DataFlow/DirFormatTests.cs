using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;

namespace Polypiler.Tests.DataFlow;

/// <summary>
/// <see cref="DirFormat"/>: a function written as bytes and read back prints as the same text and numbers
/// its values the same (the oracle is the round trip); bytes of another version, damaged bytes and bytes
/// that are no function are refused.
/// </summary>
[TestFixture]
public sealed class DirFormatTests {

  private static DirFunction RoundTrip(DirFunction function) => DirFormat.Read(DirFormat.Write(function));

  /// <summary>Every text of the test design of <see cref="DirTextTests"/> survives the bytes.</summary>
  [TestCase(DirTextTests.Sum)]
  [TestCase("fn f(t: u64) {\nentry: indirect_jump t -> unresolved\n}")]
  [TestCase("fn f(t: u64) {\nentry: indirect_jump t -> [a(), b(t)]\na(): return\nb(x: u64): trap\n}")]
  [TestCase("fn f(v: i32) -> i32 {\nentry: switch v, 1: one(), -2: two(v), default: other()\none(): return 1\ntwo(x: i32): return x\nother(): return 0\n}")]
  [TestCase("fn f(c: bool) -> f64 {\nentry: branch c, a(), b()\na(): return inf\nb(): return 0x7FF8000000000001\n}")]
  [TestCase("fn f(a: i32, arr: i32[], s: str) {\nentry:\n  x = add.i32 a, 1\n  y = neg.i32 x\n  z = popcount.i32 y\n  w = convert_wrap.i64 z\n  u = call.i32 @g(a, 2:i64)\n  call @h()\n  e = load_element.i32 arr, a\n  store_element arr, 0, e\n  args = host_arguments.str[]\n  host_writeoutput s\n  return\n}")]
  [TestCase("fn f(arr: i32[]) -> i32 {\nentry:\n  n = array_length.i32 arr\n  b = new_array.u8[] n\n  return n\n}")]
  public void AFunction_SurvivesTheBytes(string text) {
    var function = DirText.Parse(text);
    var read = RoundTrip(function);
    Assert.Multiple(() => {
      Assert.That(DirText.Print(read), Is.EqualTo(DirTextTests.Lf(text)));
      Assert.That(read.ValueCount, Is.EqualTo(function.ValueCount));
      Assert.That(DirFormat.Write(read), Is.EqualTo(DirFormat.Write(function)));
    });
  }

  /// <summary>The unresolved indirect jump of the acceptance scenario reads back without targets, and a resolved one with no target stays resolved.</summary>
  [Test]
  public void AnIndirectJump_KeepsWhetherItsTargetsAreKnown() {
    var unresolved = RoundTrip(DirText.Parse("fn f(t: u64) {\nentry: indirect_jump t -> unresolved\n}"));
    var none = RoundTrip(DirText.Parse("fn f(t: u64) {\nentry: indirect_jump t -> []\n}"));
    Assert.Multiple(() => {
      Assert.That(((DirIndirectJump)unresolved.TerminatorOf(unresolved.Entry)!).IsUnresolved, Is.True);
      Assert.That(((DirIndirectJump)none.TerminatorOf(none.Entry)!).IsUnresolved, Is.False);
    });
  }

  /// <summary>Aliases, removed parameters and instructions, blocks without a terminator and unnamed values survive as they were.</summary>
  [Test]
  public void TheStateOfTheArena_SurvivesTheBytes() {
    var function = DirText.Parse("fn f(a: i32) -> i32 {\nentry:\n  x = add.i32 a, 0\n  y = mul.i32 x, 2\n  jump b(y, x)\nb(p: i32, q: i32): return p\n}");
    var x = function.InstructionsOf(function.Entry)[0];
    function.ReplaceUses(x, function.Parameters[0]);
    var removed = function.ParametersOf(function.Blocks[1])[1];
    function.RemoveParameter(function.Blocks[1], 1);
    var open = function.AddBlock();
    var unnamed = function.AddParameter(open, IrType.I64);
    var y = function.InstructionsOf(function.Entry)[1];
    var dropped = function.Append(function.Entry, new DirBinary(IrBinaryOp.Add), IrType.I32, [y, y], "z");
    function.RemoveInstruction(dropped);

    var read = RoundTrip(function);
    Assert.Multiple(() => {
      Assert.That(read.BlockOf(dropped), Is.Null);
      Assert.That(read.InstructionOf(dropped).Arguments, Is.EqualTo(new[] { y, y }));
      Assert.That(read.NameOf(dropped), Is.EqualTo("z"));
      Assert.That(read.InstructionsOf(read.Entry), Is.EqualTo(new[] { x, y }));
      Assert.That(read.Resolve(x), Is.EqualTo(read.Parameters[0]));
      Assert.That(read.BlockOf(removed), Is.Null);
      Assert.That(read.KindOf(removed), Is.EqualTo(DirValueKind.Parameter));
      Assert.That(read.NameOf(removed), Is.EqualTo("q"));
      Assert.That(read.TerminatorOf(open), Is.Null);
      Assert.That(read.NameOf(unnamed), Is.Null);
      Assert.That(read.NameOf(open), Is.Null);
      Assert.That(read.TypeOf(unnamed), Is.EqualTo(IrType.I64));
    });
  }

  /// <summary>Bytes that are no DIR function, of another version, damaged or not valid inside are refused.</summary>
  [Test]
  public void BadBytes_AreRefused() {
    var bytes = DirFormat.Write(DirText.Parse(DirTextTests.Sum));
    var otherVersion = (byte[])bytes.Clone();
    otherVersion[8] = 1;
    var damaged = (byte[])bytes.Clone();
    damaged[20] ^= 1;
    Assert.Multiple(() => {
      Assert.That(() => DirFormat.Read([]), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("no DIR function"));
      Assert.That(() => DirFormat.Read(new byte[bytes.Length]), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("no DIR function"));
      Assert.That(() => DirFormat.Read(otherVersion), Throws.InstanceOf<InvalidDataException>().With.Message.EqualTo("The DIR function has version 1; this build reads version 3."));
      Assert.That(() => DirFormat.Read(damaged), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("damaged"));
    });
  }

  /// <summary>Content whose hash matches but which describes no valid function is refused, never read as another one.</summary>
  [TestCase("No block", "no entry block")]
  [TestCase("Unknown type", "'foo' is not a DIR type")]
  [TestCase("Unknown value kind", "a value of unknown kind 9")]
  [TestCase("Unknown terminator", "a terminator of unknown kind 9")]
  [TestCase("Trailing bytes", "bytes after its end")]
  [TestCase("Count beyond the bytes", "a count of 2147483647")]
  [TestCase("Truncated content", "is not valid")]
  [TestCase("Unknown operation", "an operation of unknown kind 99")]
  [TestCase("Unknown binary operator", "99 is not a IrBinaryOp")]
  [TestCase("Constant twice", "defines value 1 twice")]
  [TestCase("Cycle of aliases", "form a cycle through value 0")]
  [TestCase("Instruction in no block", "is not valid")]
  public void InvalidContent_IsRefused(string @case, string reason)
    => Assert.That(() => DirFormat.Read(Framed(Content(@case))), Throws.InstanceOf<InvalidDataException>().With.Message.Contains(reason));

  /// <summary>The content of a case of <see cref="InvalidContent_IsRefused"/>, written field by field as <see cref="DirFormat"/> lays it out.</summary>
  private static byte[] Content(string @case) {
    using var stream = new MemoryStream();
    using (var writer = new BinaryWriter(stream)) {
      writer.Write("f");
      writer.Write(@case == "Unknown type" ? "foo" : "void");
      if (@case == "Unknown type")
        return stream.ToArray();
      writer.Write(@case switch { "No block" => 0, "Count beyond the bytes" => int.MaxValue, _ => 1 });
      writer.Write(false);
      if (@case == "Truncated content")
        return stream.ToArray();

      switch (@case) {
        case "Unknown value kind":
          writer.Write(1);
          writer.Write((byte)9);
          writer.Write("void");
          break;
        case "Unknown operation" or "Unknown binary operator" or "Instruction in no block":
          writer.Write(1);
          writer.Write((byte)DirValueKind.Instruction);
          writer.Write("i32");
          writer.Write(false);
          writer.Write(@case == "Instruction in no block" ? 7 : 0);
          writer.Write((byte)(@case == "Unknown operation" ? 99 : 0));
          writer.Write(@case == "Unknown binary operator" ? 99 : 0);
          writer.Write(0);
          writer.Write((byte)6);
          writer.Write(-1);
          break;
        case "Constant twice" or "Cycle of aliases":
          writer.Write(2);
          for (var value = 0; value < 2; ++value) {
            writer.Write((byte)DirValueKind.Constant);
            writer.Write("i32");
            writer.Write(@case == "Constant twice" ? 1L : value);
          }
          writer.Write((byte)6);
          writer.Write(1);
          writer.Write(0);
          break;
        default:
          writer.Write(0);
          writer.Write((byte)(@case == "Unknown terminator" ? 9 : 6));
          if (@case == "Trailing bytes")
            writer.Write((byte)0);
          break;
      }
    }
    return stream.ToArray();
  }

  /// <summary>A function with a type or an operation that has no form in DIR is not written.</summary>
  [Test]
  public void AFunctionWithoutAForm_IsNotWritten() {
    var function = new DirFunction("f", IrType.Void);
    function.Append(function.Entry, new DirHost(IrHostOp.Arguments), IrType.List(IrType.String), []);
    Assert.Multiple(() => {
      Assert.That(() => DirFormat.Write(function), Throws.ArgumentException);
      Assert.That(() => DirFormat.Write(null!), Throws.ArgumentNullException);
    });
  }

  /// <summary>Content framed as <see cref="DirFormat.Write"/> frames it: magic, version, content, hash.</summary>
  private static byte[] Framed(byte[] content) {
    using var output = new MemoryStream();
    output.Write("PLYDIRFN"u8);
    output.Write(BitConverter.GetBytes(DirFormat.Version));
    output.Write(content);
    output.Write(System.Security.Cryptography.SHA256.HashData(content));
    return output.ToArray();
  }

}
