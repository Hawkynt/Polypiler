using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Programs in which several constructs of the frontend meet in one member, as they do in the readers and
/// writers of a codec: cursors, strategies, views, arrays that grow, strings and records. Held against the C#
/// compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpCombinedTests {

  private const string Order = "public interface IOrder { static abstract int Take(int value, int bit); static abstract string Name { get; } } public readonly struct Lsb : IOrder { public static int Take(int value, int bit) => value >> bit & 1; public static string Name => \"lsb\"; } public readonly struct Msb : IOrder { public static int Take(int value, int bit) => value >> 7 - bit & 1; public static string Name => \"msb\"; } ";

  private static void AgreesWithDotNet(string declarations, string members) {
    var source = $"using System; using System.Collections.Generic; {declarations} public static class Snippet {{ {members} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    var target = CSharpProfile.Parse("net10.0");
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    var written = GeneratedCSharp.CompileSource(text);
    Assert.Multiple(() => {
      foreach (var n in new[] { -1, 0, 1, 2, 3, 9 }) {
        var call = new PrototypeCall("F", [n]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
        Assert.That(written.Outcome(call), Is.EqualTo(built.Outcome(call)), $"{call} as written back\n{text}");
      }
    });
  }

  /// <summary>A cursor whose view is compared, whose array grows, and that is made from a view under a cast.</summary>
  [TestCase("private ref struct Reader(ReadOnlySpan<byte> data) { private readonly ReadOnlySpan<byte> _data = data; private int _at; public bool Skip(ReadOnlySpan<byte> mark) { if (!_data[_at..].StartsWith(mark)) return false; _at += mark.Length; return true; } public readonly bool Ends(byte[] tail) => this._data.EndsWith(tail); public readonly int At => _at; } private static readonly byte[] Magic = [1, 2]; public static int F(int n) { byte[] data = [1, 2, 1, 2, (byte)n]; var bits = new Reader((ReadOnlySpan<byte>)data); var c = 0; while (bits.Skip(Magic)) ++c; return c * 100 + bits.At * 10 + (bits.Ends([2, 3]) ? 1 : 0); }", TestName = "Cursor_ComparesItsView")]
  [TestCase("private ref struct Writer(int size) { private byte[] _output = new byte[size]; private int _count; public void Put(int value) { if (_count == _output.Length) Array.Resize(ref _output, _count * 2 + 1); _output[_count++] = (byte)value; } public byte[] Done() { Array.Resize(ref this._output, this._count); return this._output; } } public static int F(int n) { var bits = new Writer(2); for (var i = 0; i < n + 3; ++i) bits.Put(i * 3); var all = bits.Done(); var sum = all.Length; foreach (var one in all) sum = sum * 5 + one; return sum; }", TestName = "Cursor_GrowsItsArray")]
  public void Cursor_MeetsViewsAndArrays(string members) => AgreesWithDotNet("", members);

  /// <summary>A strategy in the first use of a generic class, beside a cursor, and with a string.</summary>
  [TestCase("public sealed class Bits<T>(byte[] data) where T : struct, IOrder { private int _at; public int Next() { var bit = T.Take(data[_at >> 3], _at & 7); ++_at; return bit; } public int Read(int count) { var value = 0; for (var i = 0; i < count; ++i) value = value << 1 | this.Next(); return value; } }", "public static int F(int n) => new Bits<Lsb>([0xB2, 0x5A]).Read(n + 4) * 1000 + new Bits<Msb>([0xB2, 0x5A]).Read(n + 4);", TestName = "Strategy_InTheFirstUse")]
  [TestCase("", "private ref struct At(int n) { private int _n = n; public int Next() => ++_n; } private static int G<T>(int n) where T : struct, IOrder { var at = new At(n); return T.Take(at.Next() * 37, at.Next() & 7) * 10 + at.Next(); } public static int F(int n) => G<Lsb>(n) * 100 + G<Msb>(n);", TestName = "Strategy_BesideACursor")]
  [TestCase("public sealed class Named<T> where T : struct, IOrder { private readonly string _name = T.Name; public string Text(int n) => $\"{_name}{n}{T.Name}\"; }", "public static string F(int n) => new Named<Lsb>().Text(n) + new Named<Msb>().Text(n + 1);", TestName = "Strategy_GivesAString")]
  public void Strategy_MeetsClassesAndCursors(string declarations, string members) => AgreesWithDotNet(Order + declarations, members);

  /// <summary>Arrays that grow, strings and defaults in the members of classes and records.</summary>
  [TestCase("public sealed class Stack<T> { private T[] _all = new T[1]; private int _count; public void Push(T value) { if (_count == _all.Length) Array.Resize(ref _all, _count * 2); _all[_count++] = value; } public T Pop() => _all[--_count]; public int Room => _all.Length; }", "public static long F(int n) { var a = new Stack<int>(); var b = new Stack<long>(); for (var i = 0; i < n; ++i) { a.Push(i); b.Push(i * 5L); } return a.Pop() * 1000 + b.Pop() * 10 + a.Room; }", TestName = "GenericClass_GrowsItsArray")]
  [TestCase("public sealed record Options(int Level = 6, int Window = 15) { public required byte[] Data { get; set; } public string Name => $\"L{Level}W{Window}\"; public void Grow(int by) { var data = this.Data; Array.Resize(ref data, data.Length + by); this.Data = data; } }", "public static string F(int n) { var o = new Options(Window: n) { Data = [1, 2] }; o.Grow(n); return o.Name + o.Data.Length + (((ReadOnlySpan<byte>)o.Data).StartsWith(new byte[] { 1, 2 }) ? \"y\" : \"n\"); }", TestName = "Record_GrowsItsArray")]
  [TestCase("public sealed class Entry(string name, int size) { public string Name { get; } = name; public int Size => size; public string Path => $\"{this.Name}/{size}\"; }", "private ref struct Names(Entry entry) { private readonly Entry _entry = entry; private string _all = \"\"; public string Add(int n) { _all += _entry.Path; return _all + n; } } public static string F(int n) { var names = new Names(new Entry(\"a\", n)); names.Add(n); return names.Add(n + 1); }", TestName = "Cursor_HoldsAClassWithStrings")]
  public void Member_MeetsArraysAndStrings(string declarations, string members) => AgreesWithDotNet(declarations, members);

}
