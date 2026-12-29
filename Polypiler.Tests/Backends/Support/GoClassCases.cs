using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// The classes the Go backend is tested with (#2898) and calls of them: three levels of inheritance,
/// an abstract, an overridden and a never overridden method, siblings, accessors, overloads, names that
/// clash in Go, every place a value of a class goes to one of its base class, and calls on <c>null</c>.
/// </summary>
internal static class GoClassCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    public class Log {
      public static int Trace;
      public static int Add(int digit) { Trace = Trace * 10 + digit; return digit; }
    }

    public abstract class Account {
      private int _balance;
      public int Rate = 2;
      public static int Made;
      protected Account(int balance) { this._balance = balance; ++Made; }
      public int Balance { get { return this._balance; } set { this._balance = value; } }
      public abstract int Fee(int amount);
      public virtual int Kind() => 1;
      public virtual int Label(int account) => account + this.Kind();
      public int Draw(int amount) { this._balance -= amount + this.Fee(amount); return this._balance; }
      public Account Same() => this;
      public int Constant() => 7;
      public void Touch(int digit) { Log.Add(digit); }
      public int Ignored { get { return 0; } set { Log.Add(value); } }
    }

    public class Savings : Account {
      public int Months;
      public Savings(int balance, int months) : base(balance) { this.Months = months; }
      public Savings(int balance) : this(balance, 12) { this.Rate = 3; }
      public override int Fee(int amount) => amount / 10 + this.Rate;
      public override int Kind() => base.Kind() * 10 + 2;
      public int Get(int x) => x + this.Months;
      public int Get(int x, int y) => x * y + this.Months;
    }

    public sealed class Bonus : Savings {
      public Account Partner;
      public Bonus(int balance, Account partner) : base(balance) { if (partner == null) return; this.Partner = partner; }
      public override int Kind() => base.Kind() * 10 + 3;
      public int account() => 5;
    }

    public class Giro : Account {
      public Giro() : base(100) { }
      public override int Fee(int amount) => 0;
    }

    public class Empty { public int One() => 1; }

    public static class Hierarchy {
      static Account Pick(int which) {
        if (which == 0) return new Savings(1000);
        if (which == 1) return new Bonus(500, new Giro());
        if (which == 2) return new Giro();
        return null;
      }
      static Giro NoGiro() => null;
      static int KindOf(Account a) => a.Kind();

      public static int Draw(int which, int amount) => Pick(which).Draw(amount);
      public static int Kind(int which) => Pick(which).Kind();
      public static int Label(int which) => Pick(which).Label(1000);
      public static int Constant(int which) => Pick(which).Constant();
      public static int Chained() { var s = new Savings(1, 2); var t = new Savings(3); return s.Months * 1000 + s.Rate * 100 + t.Months * 10 + t.Rate; }
      public static int Overloads() { var s = new Savings(1, 2); return s.Get(3) * 100 + s.Get(3, 4); }
      public static int Accessors(int value) { var g = new Giro(); g.Balance = value; g.Balance += 5; return g.Balance; }
      public static int Statics() { var before = Account.Made; new Giro(); new Bonus(1, null); return Account.Made - before; }

      public static int Upcasts(bool first) {
        var s = new Savings(10);
        var g = new Giro();
        Account a = s;
        var sum = KindOf(s);
        a = g;
        sum = sum * 10 + a.Kind();
        Account b = g;
        if (first)
          b = s;
        sum = sum * 1000 + KindOf(b);
        var bonus = new Bonus(1, g);
        bonus.Partner = s;
        sum = sum * 1000 + bonus.Partner.Kind();
        return sum;
      }

      public static bool Identity(int which) { var s = new Savings(1); Account a = s; Account other = new Savings(1); return which == 0 ? a == s : which == 1 ? s == other : which == 2 ? a.Same() == s : s != a; }
      public static bool NullUpcast() { Giro none = NoGiro(); Account a = none; return a == null && a == none; }
      public static int Names() { var b = new Bonus(1, null); b.Balance = 4; return b.account() * 100 + b.Label(3) + b.Balance; }
      public static bool EmptyObjects(bool same) { var e = new Empty(); var f = same ? e : new Empty(); return e == f; }
      public static int EmptyCall() => new Empty().One();

      public static int NullFee(int amount) { Account a = Pick(9); return a.Fee(amount); }
      public static int NullEmpty() { Empty e = null; return e.One(); }
      static void TouchNull() { Pick(9).Touch(Log.Add(3)); }
      static void SetNull() { Pick(9).Ignored = Log.Add(4); }
      public static int BeforeTrap() => Log.Trace;
      public static void TraceTouch() => TouchNull();
      public static void TraceSet() => SetNull();
    }
    """;

  /// <summary>
  /// A hierarchy whose middle class declares overridden methods of its own, with members whose names
  /// differ in C# and meet in Go, and a base reference that walks objects of every class.
  /// </summary>
  public const string Levels = """
    public class Node { private int _v; public int Self = 1; public Node Next; public Node(int v) { this._v = v; } public int V() => this._v; public int Object() => 3; public virtual int Tag() => 0;
      public int Sum() { var n = this; var s = 0; while (n != null) { s = s * 10 + n.Tag() + n._v; n = n.Next; } return s; } }
    public abstract class Mid : Node { private int v; public int X; protected Mid(int v) : base(v) { this.v = v + 1; } public abstract int Area(int t); public virtual int W() => this.v; public int Twice() => 2 * this.Area(this.X); }
    public class Leaf : Mid { private int __v; public Leaf(int v) : base(v) { this.__v = v + 2; this.X = 5; } public override int Area(int t) => t + this.__v; public override int Tag() => 1; }
    public class Other : Mid { public Other() : base(3) { } public override int Area(int t) => -t; public override int W() => base.W() + 100; }
    public class Keyed { public int K; public int Key { get => this.K + 1; set => this.K = -value; } public int key() => 7; public int Get(int x) => x; public int Get(int x, int y) => x - y; public int get2() => 3; }
    public class Locked : Keyed { public void SetKey(int k) => this.K = 2 * k; public void SetKey2(int k) => this.K += 3 * k; }
    public static class Adv {
      static int Turn(Keyed k, int v) { k.Key = v; return k.Key * 10 + k.key(); }
      public static int F8(int v) { var l = new Locked(); l.SetKey(v); l.SetKey2(v); var before = l.K; return ((before * 100 + Turn(l, v)) * 100 + Turn(new Keyed(), v)) * 10 + l.Get(9) - l.Get(8, 3) + l.get2(); }
      static Node Chain() { var a = new Leaf(1); a.Next = new Other(); a.Next.Next = new Node(2); return a; }
      static int Areas(Mid m) => m.Area(1) * 1000 + m.Twice() * 10 + m.W();
      public static int F1() => Chain().Sum();
      public static int F2() => Areas(new Leaf(1));
      public static int F3() => Areas(new Other());
      public static int F4() { System.Func<int, Node> f = k => new Leaf(k); return f(4).V() + f(5).Self; }
      public static int F5() { var l = new Leaf(1); Node n = l; for (var i = 0; i < 3; ++i) { n = new Leaf(i); } return n.V() * 10 + (n == l ? 1 : 0) + n.Object(); }
      static Leaf Pick(bool none) { if (none) return null; return new Leaf(4); }
      public static int F7(bool none) {
        var known = new Leaf(1);
        var l = new System.Collections.Generic.List<Node> { known, Pick(none), new Other() };
        l.Add(known); l.Add(Pick(none)); l.Insert(1, new Other()); l[2] = known; l[0] = Pick(false);
        var sum = l.IndexOf(known) * 10 + (l.Contains(known) ? 1 : 0);
        foreach (var n in l) sum = sum * 3 + (n == null ? 1 : n.Tag() + n.V());
        return sum;
      }
      public static int F6(int a, int self) { var o = new Other(); o.X = a; return o.Twice() + self; }
    }
    """;

  /// <summary>The calls of <see cref="Levels"/>.</summary>
  public static IReadOnlyList<PrototypeCall> LevelCalls { get; } = [
    new("F1", []), new("F2", []), new("F3", []), new("F4", []), new("F5", []), new("F6", [7, 9]), new("F6", [int.MinValue, 0]), new("F7", [false]), new("F7", [true]), new("F8", [4]), new("F8", [-3])
  ];

  /// <summary>Type tests and casts (#2914) over three levels, an abstract class between them and a sibling, on objects of every class and on <c>null</c>.</summary>
  public const string Casts = """
    public class Shape { public int Id; public Shape(int id) { this.Id = id; } public virtual int Sides() => 0; }
    public abstract class Polygon : Shape { protected Polygon(int id) : base(id) { } }
    public class Square : Polygon { public int Edge = 4; public Square(int id) : base(id) { } public override int Sides() => 4; }
    public class Tile : Square { public int Color = 9; public Tile(int id) : base(id) { this.Edge = 6; } }
    public class Circle : Shape { public int Radius = 3; public Circle(int id) : base(id) { } }
    public static class Casts {
      static int made = 0;
      static Shape Make(int which) {
        ++made;
        if (which == 0) return new Shape(1);
        if (which == 1) return new Square(2);
        if (which == 2) return new Tile(3);
        if (which == 3) return new Circle(4);
        return null;
      }
      public static int Tests(int which) {
        var s = Make(which);
        return (s is Shape ? 1 : 0) + (s is Polygon ? 2 : 0) + (s is Square ? 4 : 0) + (s is Tile ? 8 : 0) + (!(s is Circle) ? 16 : 0);
      }
      public static int Cast(int which) { var q = (Square)Make(which); return q == null ? -1 : q.Edge * 10 + q.Id; }
      public static int Deep(int which) => ((Tile)Make(which)).Color;
      public static int As(int which) { var q = Make(which) as Square; return q == null ? -1 : q.Edge; }
      public static int Middle(int which) { var p = Make(which) as Polygon; return p == null ? -1 : p.Sides() + ((Tile)p).Color; }
      public static int Pattern(int which) { if (Make(which) is Circle c) return c.Radius; return 0; }
      public static bool Same(int which) { var s = Make(which); return (Shape)(s as Polygon) == s; }
      public static int Once() { var before = made; var seen = Make(2) is Square; return made - before; }
    }
    """;

  /// <summary>The calls of <see cref="Casts"/>: every function that takes one on every class and on <c>null</c>.</summary>
  public static IReadOnlyList<PrototypeCall> CastCalls { get; } = [
    .. from name in new[] { "Tests", "Cast", "Deep", "As", "Middle", "Pattern", "Same" } from which in Enumerable.Range(0, 5) select new PrototypeCall(name, [which]),
    new("Once", [])
  ];

  /// <summary>Classes whose objects are cast more than once (#4043).</summary>
  public const string RepeatedCasts = """
    public class Shape { public int Id; public Shape(int id) { this.Id = id; } }
    public class Square : Shape { public int Edge = 4; public Square(int id) : base(id) { } }
    public class Circle : Shape { public int Radius = 3; public Circle(int id) : base(id) { } }
    public static class Casts {
      static Shape Make(int which) {
        if (which == 0) return new Shape(1);
        if (which == 1) return new Square(2);
        if (which == 2) return new Circle(4);
        return null;
      }
      public static int Both(int which) {
        var s = Make(which);
        if (s is Square) return ((Square)s).Edge * 10 + ((Square)s).Id;
        else if (s is Circle && ((Circle)s).Radius == 3) return ((Circle)s).Radius + ((Circle)s).Id;
        return 0;
      }
      public static int Twice(int which) { var s = Make(which); ((Square)s).Edge += 1; ((Square)s).Id *= 2; return s.Id * 100 + ((Square)s).Edge; }
      public static int Changed(int which) {
        var s = Make(1);
        ((Square)s).Edge = 7;
        var sum = ((Square)s).Edge + ((Square)s).Id;
        s = Make(which);
        return sum * 100 + ((Square)s).Edge + ((Square)s).Id;
      }
    }
    """;

  /// <summary>The calls of <see cref="RepeatedCasts"/>: every function on every class and on <c>null</c>.</summary>
  public static IReadOnlyList<PrototypeCall> RepeatedCastCalls { get; } = [.. from name in new[] { "Both", "Twice", "Changed" } from which in Enumerable.Range(0, 4) select new PrototypeCall(name, [which])];

  /// <summary>The calls whose outcomes are .NET's.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    new("Draw", [0, 100]), new("Draw", [1, 50]), new("Draw", [2, 30]), new("Draw", [3, 1]),
    new("Kind", [0]), new("Kind", [1]), new("Kind", [2]), new("Kind", [3]),
    new("Label", [0]), new("Label", [1]), new("Label", [2]),
    new("Constant", [0]), new("Constant", [3]),
    new("Chained", []), new("Overloads", []), new("Accessors", [int.MaxValue]), new("Statics", []),
    new("Upcasts", [true]), new("Upcasts", [false]),
    new("Identity", [0]), new("Identity", [1]), new("Identity", [2]), new("Identity", [3]),
    new("NullUpcast", []), new("Names", []), new("EmptyObjects", [true]), new("EmptyObjects", [false]), new("EmptyCall", []),
    new("NullFee", [1]), new("NullEmpty", [])
  ];

  /// <summary>
  /// What ran before a call on <c>null</c> failed, read from a static field, in one process and in this
  /// order. .NET evaluates the arguments first; the IR checks the receiver before them, and the value of a
  /// setter before the receiver (<c>docs/reference/classes.md</c>), as JavaScript does: the values are node's.
  /// </summary>
  public static IReadOnlyList<(PrototypeCall Call, string Outcome)> Order { get; } = [
    (new("BeforeTrap", []), "0"), (new("TraceTouch", []), "trap: null reference"), (new("BeforeTrap", []), "0"),
    (new("TraceSet", []), "trap: null reference"), (new("BeforeTrap", []), "4")
  ];

}
