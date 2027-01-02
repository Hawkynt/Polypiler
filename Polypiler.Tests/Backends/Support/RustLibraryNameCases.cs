using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Types of the source named as types of Rust's library (#4974), as modules whose public functions take and give an integer:
/// what the interpreter gives is the expected value.
/// </summary>
internal static class RustLibraryNameCases {

  /// <summary>The numbers every function is called with; the last ones are outside of the arrays.</summary>
  private static readonly int[] _numbers = [0, 1, 3, 5, -1];

  /// <summary>A class <c>NAME</c> whose objects are shared, one kept in a field that may be null, beside a caught trap, an optional, a list and a text.</summary>
  private const string Class = """
    using System;
    using System.Collections.Generic;
    public class NAME { public int V; public NAME Next; public string Text = "ab"; public int[] Items = new int[] { 1, 2 }; }
    public static class S {
      static int _calls;
      static void Set(NAME c) { c.V += 1; _calls += 1; }
      static int? Half(int n) => n % 2 == 0 ? n / 2 : null;
      public static int Shared(int n) { var b = new NAME(); b.V = n; var c = b; Set(c); return b.V; }
      public static int Linked(int n) { var b = new NAME(); var c = new NAME(); b.V = n; c.Next = b; b.V += 2; return (c.Next == null ? 0 : c.Next.V) + (b.Next == null ? 10 : 0); }
      public static int Caught(int n) { var b = new NAME(); b.V = n; var r = 0; try { r = b.Items[n]; } catch (Exception e) { r = e.Message.Length > 0 ? 40 : 50; } return r + b.V; }
      public static int Listed(int n) { var l = new List<NAME>(); for (var i = 0; i < 3; ++i) l.Add(new NAME { V = i * n }); Set(l[1]); return l[1].V + l[2].V + l.Count; }
      public static int Texts(int n) { var b = new NAME(); b.Text += n.ToString(); return b.Text.Length + (Half(n) ?? 7); }
    }
    """;

  /// <summary>The other kinds of types: an enum, a struct and an interface.</summary>
  private const string Kinds = """
    using System;
    using System.Collections.Generic;
    public enum Ordering { Less, Equal, Greater }
    public struct Vec { public int X; public int Y; }
    public interface Iterator { int Step(int n); }
    public class Some : Iterator { public int Step(int n) => n + 1; }
    public class None : Iterator { public int Step(int n) => n * 2; }
    public static class S {
      static Ordering Compare(int a, int b) => a < b ? Ordering.Less : a > b ? Ordering.Greater : Ordering.Equal;
      public static int OfAnEnum(int n) => (int)Compare(n, 1) * 10 + (Compare(n, 3) == Ordering.Equal ? 1 : 0);
      public static int OfAStruct(int n) { var v = new Vec { X = n, Y = 2 }; var all = new List<Vec> { v, v }; return all[1].X * all.Count + v.Y; }
      public static int OfAnInterface(int n) { Iterator i = new Some(); if (n > 1) i = new None(); var j = i; return i.Step(n) + j.Step(1); }
      TRAPPING
    }
    """;

  /// <summary>A generic class whose members may trap and two functions whose iterators are named after them, which the trap policy <c>result</c> does not write.</summary>
  private const string Trapping = """
    public static int OfAGenericClass(int n) { var a = new Box<int>(); a.Add(n); a.Add(4); var b = new Box<long>(); b.Add(n * 3L); return a.At(0) + a.At(1) + (int)b.At(0); }
    public class Box<T> { private T[] _items = new T[3]; private int _count; public void Add(T v) { this._items[this._count] = v; this._count += 1; } public T At(int i) => this._items[i]; }
    static IEnumerable<int> Option(int n) { for (var i = 0; i < n; ++i) yield return i * i; }
    static IEnumerable<int> Result(int[] a) { foreach (var x in a) if (x > 0) yield return x; }
    public static int OfAnIterator(int n) { var s = 0; foreach (var x in Option(n)) s += x; foreach (var x in Result(new int[] { n, 2, -3 })) s += x; return s; }
    """;

  /// <summary>Names of types, traits and variants the prelude, an import or the backend itself brings.</summary>
  public static IReadOnlyList<string> Names { get; } = ["Box", "Cell", "RefCell", "Rc", "Vec", "Option", "Some", "None", "Ok", "Err", "Result", "String", "Default", "Clone", "Iterator", "Drop", "Error", "PlyError", "Ordering", "AtomicI32"];

  /// <summary>The module whose class has a name.</summary>
  public static IrModule Named(string name) => PrototypeFixture.Import("S.cs", Class.Replace("NAME", name, System.StringComparison.Ordinal));

  /// <summary>The module of the other kinds of types, with or without the generic class and the iterators.</summary>
  public static IrModule OfEachKind(bool trapping = true) => PrototypeFixture.Import("S.cs", Kinds.Replace("TRAPPING", trapping ? Trapping : "", System.StringComparison.Ordinal));

  /// <summary>The calls of a module: every public function with every number.</summary>
  public static IReadOnlyList<PrototypeCall> Calls(IrModule module)
    => [.. module.Functions.Where(function => function.IsPublic && function.ReturnType == IrType.I32 && function.Parameters is [{ Type.Kind: IrTypeKind.I32 }])
      .SelectMany(function => _numbers.Select(number => new PrototypeCall(function.Name, [(object)number])))];

}
