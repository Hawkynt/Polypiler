using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Interfaces and the classes behind them for the Go backend (#3628): implemented by a class, by its base class, by
/// an override and explicitly; every place an object goes to one, as an object and as <c>null</c>; tests and casts
/// to and from them; names that meet; calls on <c>null</c>.
/// </summary>
internal static class GoInterfaceCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    public class Log {
      public static int Trace;
      public static int Add(int digit) { Trace = Trace * 10 + digit; return digit; }
    }

    public interface IMarked { }
    public interface IBlock { int Id { get; } int Level { get; set; } int Pack(int a, int b); }
    public interface IFast : IBlock { int Speed(); }
    public interface ISized { int Size(int unit); int Pack(int a, int b); }
    public interface IBoth : IFast, ISized { }
    public interface IText { string Tell(string prefix); bool Has(string text); }

    public sealed class Lz : IBlock, IMarked {
      private int _level = 1;
      public int Id => 7;
      public int Level { get { return this._level; } set { this._level = value; } }
      public int Pack(int a, int b) => a * this._level + b;
      public IBlock Self() => this;
    }

    public abstract class Coder : IFast {
      public int Rate;
      public IBlock Next;
      protected Coder(int rate) { this.Rate = rate; }
      public int Id { get { return this.Rate + 10; } }
      public int Level { get { return this.Rate; } set { this.Rate = value; } }
      public abstract int Pack(int a, int b);
      public virtual int Speed() => this.Rate * 2;
      public IFast Own() => this;
      public bool IsSized() => this is ISized;
    }

    public class Huffman : Coder {
      public Huffman(int rate) : base(rate) { }
      public override int Pack(int a, int b) => a + b + this.Rate;
    }

    public sealed class Deflate : Huffman, IBoth, IText {
      public Deflate(int rate) : base(rate) { }
      public override int Pack(int a, int b) => base.Pack(a, b) * 2;
      public override int Speed() => base.Speed() + 1;
      public int Size(int unit) => unit * 100 + this.Rate;
      public string Tell(string prefix) => prefix + "deflate";
      public bool Has(string text) => text.Length > this.Rate;
    }

    public class Rans : Coder {
      public Rans() : base(3) { }
      public override int Pack(int a, int b) => a - b;
    }

    public sealed class Two : ISized, IText {
      int ISized.Size(int unit) => unit + 1;
      public int Size(int unit) => unit + 2;
      public int Size(int unit, int more) => unit + more;
      public int Pack(int a, int b) => 5;
      public string Tell(string prefix) => "two";
      public bool Has(string text) => false;
    }

    public sealed class Plain { public int Id() => 1; }
    public sealed class Bare : IMarked { }

    public static class Interfaces {
      static IBlock Pick(int which) {
        if (which == 0) return new Lz();
        if (which == 1) return new Huffman(2);
        if (which == 2) return new Deflate(3);
        if (which == 3) return new Rans();
        return null;
      }
      static Lz MaybeLz(bool none) { if (none) return null; return new Lz(); }
      static Coder MaybeCoder(int which) { if (which == 0) return new Huffman(4); if (which == 1) return new Deflate(5); return null; }
      static int IdOf(IBlock b) => b.Id;
      static bool IsNone(IBlock b) => b == null;
      static IBlock Kept;

      public static int Calls(int which, int a, int b) { var k = Pick(which); k.Level += 2; return (k.Pack(a, b) * 100 + k.Id) * 10 + k.Level; }
      public static int Speeds(int which) { var f = Pick(which) as IFast; return f == null ? -1 : f.Speed(); }
      public static int Locals(bool none) { IBlock b = MaybeLz(none); if (b == null) b = new Rans(); var sum = b.Id; IFast f = new Deflate(1); b = f; return sum * 100 + b.Id; }
      public static bool Arguments(bool none, int which) => IsNone(MaybeLz(none)) || IsNone(MaybeCoder(which));
      public static int Known() => IdOf(new Lz()) * 10000 + IdOf(new Huffman(1)) * 100 + IdOf(new Lz().Self());
      public static bool Fields(int which) { var h = new Huffman(1); h.Next = MaybeCoder(which); return h.Next == null; }
      public static int Statics(bool none) { Kept = MaybeLz(none); return Kept == null ? 0 : Kept.Id; }
      public static int Lists(int which) {
        var lz = new Lz();
        var all = new System.Collections.Generic.List<IBlock> { lz, MaybeCoder(which) };
        all.Add(new Rans()); all.Add(MaybeLz(true)); all.Insert(0, MaybeCoder(which)); all.Insert(1, new Lz()); all.RemoveAt(1); all[2] = MaybeLz(false);
        var sum = all.IndexOf(lz) * 10 + (all.Contains(lz) ? 1 : 0) + (all.Contains(null) ? 2 : 0);
        foreach (var one in all) sum = sum * 20 + (one == null ? 1 : one.Id);
        return sum;
      }
      public static int Choices(bool first, bool none) { var b = first ? Pick(none ? 4 : 0) : Pick(3); return b == null ? 0 : b.Id; }

      public static int Tests(int which) {
        var b = Pick(which);
        return (b is Lz ? 1 : 0) + (b is Coder ? 2 : 0) + (b is Huffman ? 4 : 0) + (b is Deflate ? 8 : 0) + (b is IFast ? 16 : 0) + (b is ISized ? 32 : 0) + (b is IMarked ? 64 : 0) + (b is IBlock ? 128 : 0) + (b is IText ? 256 : 0);
      }
      public static int FromClass(int which) { var c = MaybeCoder(which); return (c is ISized ? 1 : 0) + (c is IText ? 2 : 0) + (c is IFast ? 4 : 0) + (c is IMarked ? 8 : 0) + (c != null && c.IsSized() ? 16 : 0); }
      public static int As(int which) { var c = Pick(which) as Coder; var h = Pick(which) as Huffman; var s = Pick(which) as ISized; return (c == null ? 0 : c.Speed()) * 10000 + (h == null ? 0 : h.Pack(1, 1)) * 100 + (s == null ? 0 : s.Size(1) % 100); }
      public static int CastDown(int which) => ((Huffman)Pick(which)) == null ? -1 : ((Huffman)Pick(which)).Speed();
      public static int CastAcross(int which) { var s = (ISized)Pick(which); return s == null ? -1 : s.Size(2); }
      public static int CastFrom(int which) { var s = (ISized)MaybeCoder(which); return s == null ? -1 : s.Size(3); }

      public static int Same(int which) {
        var d = new Deflate(1); IBlock b = d; ISized s = d; IFast f = d; Coder c = d; IBlock own = c.Own(); IBlock none = null;
        if (which == 0) return b == f ? 1 : 0;
        if (which == 1) return b == d ? 1 : 0;
        if (which == 2) return c == b ? 1 : 0;
        if (which == 3) return own == b ? 1 : 0;
        if (which == 4) return b == new Deflate(1) ? 1 : 0;
        if (which == 5) return none == MaybeLz(true) ? 1 : 0;
        if (which == 6) return MaybeCoder(2) == none ? 1 : 0;
        return (IBlock)s != b ? 1 : 0;
      }
      public static bool Bares(bool same) { IMarked a = new Bare(); IMarked b = a; if (!same) b = new Bare(); return a == b; }

      static ISized Sized(int which) { if (which == 0) return new Two(); if (which == 1) return new Deflate(6); return null; }
      public static int Names(int which) => Sized(which).Size(10) * 100 + Sized(which).Pack(1, 2);
      public static int Overloads() { var t = new Two(); return (t.Size(1) * 100 + t.Size(1, 5)) * 100 + ((ISized)t).Size(1); }
      static IText Text(int which) { if (which == 0) return new Two(); return new Deflate(2); }
      public static string Tells(int which) => Text(which).Tell("a ");
      public static bool Holds(int which) => Text(which).Has("abc");

      public static int NullCall() => Pick(9).Id;
      public static int NullPack(int a) => Pick(9).Pack(a, a);
      static int PackNull() => Pick(9).Pack(1, Log.Add(3));
      static void SetNull() { Pick(9).Level = Log.Add(4); }
      public static int Traced(int which) { Log.Trace = 0; try { if (which == 0) PackNull(); else SetNull(); } catch (System.Exception) { Log.Trace = Log.Trace * 10 + 9; } return Log.Trace; }
      public static int Ordered(int which) { Log.Trace = 0; var sum = Pick(which).Pack(Log.Add(1), Log.Add(2)); return Log.Trace * 1000 + sum; }
    }
    """;

  private static readonly int[] _which = [0, 1, 2, 3, 4];
  private static readonly bool[] _both = [false, true];

  /// <summary>Calls of the module.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. _which.SelectMany(which => new[] { 0, 5, -3 }.Select(a => new PrototypeCall("Calls", [which, a, 4]))),
    .. new[] { "Speeds", "Tests", "As", "CastDown", "CastAcross", "Ordered" }.SelectMany(method => _which.Select(which => new PrototypeCall(method, [which]))),
    .. new[] { "Fields", "Lists", "FromClass", "CastFrom", "Names" }.SelectMany(method => _which.Take(3).Select(which => new PrototypeCall(method, [which]))),
    .. Enumerable.Range(0, 8).Select(which => new PrototypeCall("Same", [which])),
    .. new[] { "Locals", "Statics", "Bares" }.SelectMany(method => _both.Select(flag => new PrototypeCall(method, [flag]))),
    .. _both.SelectMany(first => _both.Select(second => new PrototypeCall("Choices", [first, second]))),
    .. _both.SelectMany(none => _which.Take(3).Select(which => new PrototypeCall("Arguments", [none, which]))),
    .. new[] { "Tells", "Holds" }.SelectMany(method => _which.Take(2).Select(which => new PrototypeCall(method, [which]))),
    new("Known", []), new("Overloads", []), new("NullCall", []), new("NullPack", [1]), new("Traced", [1])
  ];

  /// <summary>A call on <c>null</c> whose argument leaves a trace, which the IR states not to run and .NET runs.</summary>
  public static PrototypeCall OnNull { get; } = new("Traced", [0]);

  /// <summary>
  /// A class and its base class that each implement the method of one interface, which C# writes with <c>new</c> or
  /// explicitly.
  /// </summary>
  /// <returns>The module.</returns>
  public static IrModule Twice() {
    var contract = new IrInterfaceType("IShown");
    var (@base, derived) = (new IrClassType("Shape"), new IrClassType("Square"));
    IrMethod Method(string type, IrInterfaceType? of) => new("Show", $"{type}.Show", false) { Dispatch = of is null ? IrDispatch.Abstract : IrDispatch.Instance, Implements = of?.Methods ?? [] };
    IrFunction Body(IrMethod method, IrType receiver, params IrStmt[] body) => new(method.Function, false, IrType.I32, [new IrLocal("this", receiver)], [], new IrBlock(body));
    var shown = Method("IShown", null);
    contract.DefineMembers([shown], [], []);
    var (first, second) = (Method("Shape", contract), Method("Square", contract));
    @base.Inherit(null, [contract]);
    derived.Inherit(@base, [contract]);
    foreach (var (type, method) in new[] { (@base, first), (derived, second) }) {
      type.Define([]);
      type.DefineMembers([], [method], [], []);
    }

    return new IrModule("M", [
      Body(shown, IrType.Object(contract)),
      Body(first, IrType.Object(@base), new IrReturn(new IrConst(IrType.I32, 1))),
      Body(second, IrType.Object(derived), new IrReturn(new IrConst(IrType.I32, 2)))
    ]) { Types = [contract, @base, derived] };
  }

}
