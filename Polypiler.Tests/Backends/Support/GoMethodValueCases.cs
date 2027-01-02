using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Methods as function values for the Go backend (#3714): of an object, of a new one, of <c>this</c>, of a base class, an
/// override, an abstract class, an interface, a generic class and an exception, and static ones; what the value holds
/// once the variable it was made of is another object; the order beside other operands; <c>null</c> receivers.
/// </summary>
internal static class GoMethodValueCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System;
    using System.Collections.Generic;

    public class Log {
      public static int Trace;
      public static int Add(int digit) { Trace = Trace * 10 + digit; return digit; }
      private static int Halve(int v) => v / 2;
      public static Func<int, int> Halver() => Halve;
    }

    public interface IStep { int Step(int v); }

    public class Adder : IStep {
      public int _by;
      public int Calls;
      public Adder(int by) { this._by = by; }
      public int Add(int v) { ++this.Calls; return v + this._by; }
      public int Seven(int v) => 7;
      public void Raise(int by) { this._by += by; }
      public virtual int Scale(int v) => v * this._by;
      public int Step(int v) => v - this._by;
      private int Asl(int v) => (v << 1 | this._by & 1) & 255;
      private int Rol(int v) => (v << 1 | v >> 7) & 255;
      private int Rmw(int[] memory, int address, Func<int, int> op) { memory[address] = op(memory[address]); return memory[address]; }
      public int Run(int opcode, int[] memory) => opcode switch { 0 => this.Rmw(memory, 1, this.Asl), 1 => this.Rmw(memory, 2, this.Rol), _ => this.Rmw(memory, 0, this.Scale) };
      public Func<int, int> Own() => this.Add;
      public Func<int, int> Chosen() => this.Scale;
    }

    public class Doubler : Adder {
      public Doubler(int by) : base(by) { }
      public override int Scale(int v) => v * this._by * 2;
      public Func<int, int> Inherited() => this.Add;
    }

    public sealed class Plain : IStep { public int Step(int v) => v + 1000; }

    public abstract class Shape { public abstract int Area(int unit); public Func<int, int> Measure() => this.Area; }
    public sealed class Square : Shape { private readonly int _side; public Square(int side) { this._side = side; } public override int Area(int unit) => this._side * this._side * unit; }

    public sealed class Box<T> {
      private T _value;
      public Box(T value) { this._value = value; }
      public T Swap(T next) { var old = this._value; this._value = next; return old; }
    }

    public sealed class Failure : Exception { public int Code; public Failure(int code) : base("failed") { this.Code = code; } public int Worse(int by) => this.Code + by; }

    public sealed class Holder { public Adder Item; public Func<int, int> Kept; }

    public struct Point { public int X; }
    public sealed class Lengths { public int Of(int[] a) => a.Length; public int[] Give(int n) => n == 0 ? null : new int[n + 2]; }

    public static class Methods {
      private static int Twice(Func<int, int> f, int v) => f(f(v));
      private static int With(Func<int, int> f, int v) => f(v);
      private static int Behind(int first, Func<int, int> f) => first * 100 + f(1);
      private static int Sum(int[] a) => a.Length + a[0];
      private static Adder Made(int by) { Log.Add(by); return new Adder(by); }

      public static int Direct(int n) { var a = new Adder(3); return Twice(a.Add, n) * 10 + a.Calls; }
      public static int OfNew(int n) => Twice(new Adder(n).Add, 1);
      public static int Named(int n) { var a = new Adder(n); int twice = n + 1; int halve = Twice(a.Add, twice); Func<int, int> f = Log.Add; Log.Trace = 0; return f(twice) + halve + Log.Halver()(n) + Log.Trace; }

      public static int Kept(int n) {
        var a = new Adder(n);
        Func<int, int> f = a.Add;
        a.Raise(10);
        int first = f(1);
        a = new Adder(500);
        return first * 1000 + f(2);
      }

      public static int Memory(int opcode, int n) { var memory = new[] { 1, n, 200 }; int r = new Doubler(3).Run(opcode, memory); return r * 1000 + memory[0] + memory[1] + memory[2]; }

      public static int Selected(int n) {
        Adder a = new Doubler(n);
        if (n % 2 == 0) a = new Adder(n);
        Func<int, int> f = a.Scale;
        return Twice(f, 3) + a.Chosen()(5) + a.Own()(7) + new Doubler(n).Inherited()(1);
      }

      public static int Interface(int n) {
        IStep s = new Plain();
        if (n % 2 == 0) s = new Adder(n);
        Func<int, int> f = s.Step;
        s = new Plain();
        return Twice(f, 5) * 10000 + s.Step(1);
      }

      public static int Abstract(int n) { Shape s = new Square(n); Func<int, int> f = s.Area; return f(2) + s.Measure()(3); }

      public static int Generic(int n) {
        var box = new Box<int>(n);
        Func<int, int> swap = box.Swap;
        int first = swap(5);
        var text = new Box<string>("ab");
        Func<string, string> other = text.Swap;
        return first * 100 + swap(6) * 10 + (other("cde") + other("")).Length;
      }

      public static int OfAnException(int n) { try { throw new Failure(n); } catch (Failure failure) { Func<int, int> f = failure.Worse; return f(5); } }

      public static int Stored(int n) {
        var h = new Holder { Item = new Adder(n) };
        h.Kept = h.Item.Add;
        var all = new Func<int, int>[] { h.Item.Add, h.Item.Scale, Log.Add };
        h.Item = new Doubler(100);
        int sum = h.Kept(1);
        foreach (var f in all) sum = sum * 3 + f(2);
        return sum;
      }

      public static int Looped(int n) {
        var all = new List<Func<int, int>>();
        for (int i = 0; i < n; ++i) { var a = new Adder(i); all.Add(a.Add); if (i == 2) a.Raise(50); }
        int sum = 0;
        for (int i = 0; i < all.Count; ++i) sum = sum * 2 + all[i](i);
        return sum;
      }

      public static int Either(int n) {
        var a = new Adder(n);
        Func<int, int> f = n > 5 ? a.Add : n > 0 ? a.Scale : null;
        return f == null ? -1 : f(4);
      }

      // The value holds the object the variable had when it was made, whatever a later argument does to it.
      public static int Replaced(int n) {
        var a = new Adder(n);
        Func<int> replace = () => { a = new Adder(1000); return 2; };
        int first = With(a.Add, replace());
        IStep s = new Adder(n);
        Func<int> other = () => { s = new Plain(); return 3; };
        int second = With(s.Step, other());
        var b = new Adder(n);
        int third = With(b.Add, (b = new Adder(2000)).Add(1));
        return first * 1000000 + second * 10000 + third;
      }

      public static int Ordered(int n) {
        Log.Trace = 0;
        int r = With(Made(1).Add, Log.Add(2)) + Behind(Log.Add(3), Made(4).Seven) + Made(n).Own()(Log.Add(6));
        return Log.Trace * 1000 + r;
      }

      public static int Voids(int n) { var a = new Adder(n); Action<int> raise = a.Raise; raise(5); raise(6); return a.Add(0); }
      public static int Arrays(int n) { Func<int[], int> f = Sum; return f(new[] { n, 2 }); }

      // An operand reads a variable before a closure behind it writes the variable (#3718).
      private static int Pair(int a, int b) => a * 1000 + b;
      private static int Pair(Point p, int b) => p.X * 1000 + b;
      private static Point Moved(int x) => new Point { X = x };
      public static int Written(int n) {
        int x = n;
        var p = Moved(n);
        Func<int> write = () => { x = x + 100; p = Moved(x); return x; };
        int first = Pair(x + 1, write());
        int second = Pair(p, write());
        return first + second * 3 + (x * 2 - write());
      }

      // An array a function value takes or gives may be null (#3717).
      private static int Length(int[] a) => a.Length;
      private static int[] Ones(int n) => n == 0 ? null : new int[n];
      private static int Tried(Func<int> f) { try { return f(); } catch (NullReferenceException) { return -1; } }
      public static int NullArrays(int n) {
        Func<int[], int> named = Length;
        Func<int[], int> closed = a => a.Length + n;
        Func<int[], int> bound = new Lengths().Of;
        Func<int, int[]> made = Ones;
        Func<int, int[]> closing = k => k == 0 ? null : new int[k + 1];
        Func<int, int[]> own = new Lengths().Give;
        int sum = Tried(() => named(n == 0 ? null : new int[n]));
        sum = sum * 10 + Tried(() => closed(n == 0 ? null : new int[n]));
        sum = sum * 10 + Tried(() => bound(n == 0 ? null : new int[n]));
        sum = sum * 10 + Tried(() => made(n).Length);
        sum = sum * 10 + Tried(() => closing(n).Length);
        return sum * 10 + Tried(() => own(n).Length);
      }

      // Of a class .NET throws another exception than the null reference, so these return which part ran.
      private static Adder NoAdder(int n) => n == 0 ? null : new Adder(n);
      private static IStep NoStep(int n) => n == 0 ? null : new Adder(n);
      public static int NullObject(int n) { Log.Trace = 0; try { return With(NoAdder(n).Seven, Log.Add(3)); } catch (Exception) { return -1 - Log.Trace; } }
      public static int NullVirtual(int n) { Log.Trace = 0; try { return With(NoAdder(n).Scale, Log.Add(3)); } catch (Exception) { return -1 - Log.Trace; } }
      public static int NullStep(int n) { Log.Trace = 0; var s = NoStep(n); try { return With(s.Step, Log.Add(3)); } catch (Exception) { return -1 - Log.Trace; } }
      public static int NullKept(int n) { Log.Trace = 0; try { Func<int, int> f = NoAdder(n).Add; Log.Add(5); return f(1); } catch (Exception) { return -1 - Log.Trace; } }
      public static int NullBehind(int n) { Log.Trace = 0; var a = NoAdder(n); try { return Behind(Log.Add(8), a.Seven); } catch (Exception) { return -1 - Log.Trace; } }
    }
    """;

  /// <summary>The calls: every method of <c>Methods</c> with the values that take each of its ways.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. Of("Direct", 0, 5, -9, int.MaxValue), .. Of("OfNew", 4), .. Of("Named", 3, 8), .. Of("Kept", 0, 7), .. new[] { 0, 1, 2 }.SelectMany(opcode => new[] { 5, 129 }.Select(value => new PrototypeCall("Memory", [opcode, value]))),
    .. Of("Selected", 4, 5), .. Of("Interface", 4, 5), .. Of("Abstract", 3), .. Of("Generic", 7), .. Of("OfAnException", 40), .. Of("Stored", 3), .. Of("Looped", 0, 1, 5),
    .. Of("Either", 9, 3, 0), .. Of("Replaced", 5), .. Of("Ordered", 5), .. Of("Voids", 1), .. Of("Arrays", 9), .. Of("Written", 5), .. Of("NullArrays", 0, 1),
    .. Of("NullObject", 0, 2), .. Of("NullVirtual", 0, 2), .. Of("NullStep", 0, 2), .. Of("NullKept", 0, 2), .. Of("NullBehind", 0, 2)
  ];

  /// <summary>
  /// A class with a method that tests its string for <c>null</c>, and a function that gives the method as a value: of
  /// the class, of the interface it implements, or a static one.
  /// </summary>
  /// <param name="modifier">What stands in front of the method: nothing or <c>static</c>.</param>
  /// <param name="owner">The type of the receiver, <c>A</c> or <c>I</c>.</param>
  /// <returns>The module.</returns>
  public static IrModule OfANullString(string modifier = "", string owner = "A") {
    var receiver = modifier.Length > 0 ? "A" : "o";
    var contract = modifier.Length > 0 ? "" : " : I";
    var module = PrototypeFixture.Import("S.cs", $"public interface I {{ bool Has(string s); }} public sealed class A{contract} {{ public {modifier} bool Has(string s) => s.Length == 0; }} public static class S {{ public static System.Func<string, bool> G({owner} o) => {receiver}.Has; }}");
    return module with {
      Functions = [.. module.Functions.Select(function => function.ReturnType == IrType.Bool && function.Body.Statements.Count > 0 ? function with { Body = new IrBlock([new IrReturn(new IrIsNull(new IrLocalRef(function.Parameters[^1])))]) } : function)]
    };
  }

  /// <summary>A class of JavaScript that asks whether it was given a function (#4958).</summary>
  public const string Asked = """
    class Checked {
      /** @param {function(int32): int32} each */
      constructor(each) { if (each === null) throw new Error("each"); this.each = each; }
      /** @param {int32} v @returns {int32} */
      feed(v) { return this.each(v); }
    }
    /** @param {int32} n @returns {int32} */
    export function made(n) { const c = new Checked(x => (x * 2) | 0); return c.feed(n); }
    /** @param {int32} n @returns {int32} */
    export function none(n) { try { const c = new Checked(null); return c.feed(n); } catch (e) { return 7; } }
    """;

  /// <summary>The calls of <see cref="Asked"/> and what node gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> AskedCalls { get; } = [(new PrototypeCall("made", [3]), "6"), (new PrototypeCall("made", [0]), "0"), (new PrototypeCall("none", [3]), "7")];

  private static IEnumerable<PrototypeCall> Of(string method, params int[] arguments) => arguments.Select(argument => new PrototypeCall(method, [argument]));

}
