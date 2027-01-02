namespace Polypiler.Backends.Testing;

/// <summary>The programs of #3656, #3185 and #4202, whose text the emit tests read and whose values the acceptance tests compare.</summary>
internal static class RustTraitCases {

  /// <summary>C#: interfaces one of whose implementations gives or is given null where another never is.</summary>
  public const string Nulls = """
    public sealed class Node { public int V; public Node(int v) { V = v; } }
    public interface IBook { int[] Items { get; } string Name(int n); Node Next(); int Sum(int[] a, string s, Node o); }
    public class Full : IBook {
      private readonly int[] _items = new int[] { 7, 8 };
      public int[] Items => _items;
      public string Name(int n) => "full";
      public Node Next() => new Node(3);
      public int Sum(int[] a, string s, Node o) => a[0] + s.Length + o.V;
    }
    public class Bare : IBook {
      private readonly int[] _items = null;
      public int[] Items => _items;
      public string Name(int n) => n == 0 ? null : "bare!";
      public Node Next() => null;
      public int Sum(int[] a, string s, Node o) => (a == null ? 1 : a.Length * 10) + (s == null ? 2 : 20) + (o == null ? 4 : 40);
    }
    public static class S {
      private static IBook Make(bool full) { IBook b = new Full(); if (!full) b = new Bare(); return b; }
      public static int Items(bool full) { var q = Make(full).Items; return q.Length; }
      public static int Tested(bool full) { var q = Make(full).Items; return q == null ? -1 : q[1]; }
      public static int Name(bool full, int n) { var s = Make(full).Name(n); return s == null ? -1 : s.Length; }
      public static int Length(bool full, int n) => Make(full).Name(n).Length;
      public static int Next(bool full) { var o = Make(full).Next(); return o == null ? -1 : o.V; }
      public static int Followed(bool full) => Make(full).Next().V;
      public static int Given(bool full) { var b = Make(full); return b.Sum(new int[] { 5 }, "ab", new Node(6)); }
      public static int GivenNull(bool full) { var b = Make(full); return b.Sum(null, null, null); }
    }
    """;

  /// <summary>C#: the same through an interface that extends another one, a virtual method that implements it and its override.</summary>
  public const string Inherited = """
    public interface ISource { int[] Data(int n); }
    public interface INamed : ISource { int Size(); }
    public class Plain : INamed { public virtual int[] Data(int n) => new int[] { n, n }; public int Size() => 2; }
    public class Empty : Plain { public override int[] Data(int n) => n == 0 ? null : new int[] { n }; }
    public static class S {
      private static INamed Make(bool plain) { INamed s = new Plain(); if (!plain) s = new Empty(); return s; }
      public static int Read(bool plain, int n) { var d = Make(plain).Data(n); return d == null ? -1 : d.Length; }
      private static ISource Source(bool plain) { ISource s = new Plain(); if (!plain) s = new Empty(); return s; }
      public static int Whole(bool plain, int n) { var d = Source(plain).Data(n); return d.Length * 10 + Make(plain).Size(); }
    }
    """;

  /// <summary>C#: interfaces and base classes with methods of one name, or of names that are one in snake case.</summary>
  public const string Overloads = """
    public interface ISum { void Add(byte b); void Add(int n); void Add(int a, int b); int Value { get; set; } void SetValue(int v); }
    public sealed class Sum : ISum {
      private int _v;
      public void Add(byte b) { _v += b; }
      public void Add(int n) { _v ^= n; }
      public void Add(int a, int b) { _v += a * b; }
      public int Value { get => _v; set => _v = value; }
      public void SetValue(int v) { _v = v * 2; }
    }
    public abstract class Shape { public abstract int Put(int a); public virtual int Put(int a, int b) => a + b; }
    public sealed class Square : Shape { public override int Put(int a) => a * a; public override int Put(int a, int b) => a * b; }
    public sealed class Line : Shape { public override int Put(int a) => a * 3; }
    public static class S {
      public static int Sums(int a) { ISum s = new Sum(); s.Add((byte)a); s.Add(a); s.Add(a, 3); return s.Value; }
      public static int Set(int a) { ISum s = new Sum(); s.Value = a; var first = s.Value; s.SetValue(a); return first * 100 + s.Value; }
      public static int Shapes(bool square, int a) { Shape s = new Line(); if (square) s = new Square(); var one = s.Put(a); var two = s.Put(a, 5); return one * 100 + two; }
    }
    """;

  /// <summary>C#: a base class made with a text that is never null, whose constructor a derived class may give null.</summary>
  public const string Constructors = """
    public class Base { public string Text; public Base(string text) { Text = text; } }
    public class Item : Base { public Item(string text) : base(text) { } }
    public sealed class Alone : Base { public Alone(int n) : base(n > 0 ? "alone" : null) { } }
    public static class S {
      public static int Made() { var a = new Base("ab"); var t = a.Text; return t.Length; }
      public static int Empty() { var a = new Base(""); var t = a.Text; return t.Length; }
      public static int Derived(int n) { var a = new Item(n > 0 ? "x" : null); var t = a.Text; return t == null ? -1 : t.Length; }
      public static int Never() { var a = new Item("never"); var t = a.Text; return t.Length; }
      public static int Inner(int n) { var a = new Alone(n); var t = a.Text; return t.Length; }
    }
    """;

  /// <summary>C#: a class whose constructor never takes null.</summary>
  public const string NeverNull = """
    public class Base { public string Text; public Base(string text) { Text = text; } }
    public class Item : Base { public Item(string text) : base(text) { } }
    public static class S { public static int F(int n) { var a = new Item("abc"); var b = new Base("x"); return a.Text.Length + b.Text.Length; } }
    """;

  /// <summary>JavaScript: the program of #4202, whose optional parameter the framework's <c>LinkItem</c> has.</summary>
  public const string Optional = """
    class Base { /** @param {string} text */ constructor(text) { /** @type {string} */ this.text = text; } }
    class Item extends Base { /** @param {string} text */ constructor(text = '') { super(text); } }
    /** @param {int32} n @returns {int32} */
    export function f(n) { const list = [new Item('x')]; list.push({ n: n }); const o = list[n % 2]; const r = new Item(o.text || 'none'); const t = r.text; return t === 'x' ? 1 : t === 'none' ? 2 : 3; }
    """;

}
