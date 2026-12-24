using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Strings and arrays that may be <c>null</c> in every place Go has for one (#2965): the arrays in C#, the
/// strings in JavaScript, since the C# frontend has no <c>null</c> string. The number of a call selects the
/// value: <c>null</c>, an empty one, or one with content.
/// </summary>
internal static class GoNullCases {

  /// <summary>The C# source: variables, results, fields, overridden methods and conditionals of an array, and what a test proves.</summary>
  public const string Source = """
    using System;

    public class Holder {
      public byte[] Key;
      public byte[] Table = new byte[] { 1, 2 };
      public Holder(byte[] key) { Key = key; }
      public Holder() { }
      public virtual byte[] Data() => new byte[] { 1 };
      public int KeySize() => Key == null ? -1 : Key.Length;
      public int KeyTwice() { if (Key == null) return -1; Forget(); return Key.Length; }
      void Forget() { if (Key.Length == 3) Key = null; }
    }

    public class Quiet : Holder {
      public Quiet() : base(null) { }
      public override byte[] Data() => null;
    }

    public class Plain { public byte[] Bytes; }

    public static class S {
      static int _calls = 0;

      static byte[] Bytes(int which) { if (which == 0) return null; return new byte[which - 1]; }
      static byte[] Counted(byte[] data) { ++_calls; return data; }
      static Holder Make(int which) { if (which == 0) return new Quiet(); if (which == 1) return new Holder(); return new Holder(new byte[4]); }

      public static int Size(int which) => Bytes(which).Length;
      public static int Guarded(int which) { var d = Bytes(which); if (d == null || d.Length == 0) return -1; return d.Length; }
      public static int Nested(int which) { var d = Bytes(which); if (d != null && d.Length > 1) { return d.Length; } return d != null ? 10 + d.Length : -1; }
      public static int Element(int which) { var d = Bytes(which); if (d == null) return -1; var sum = 0; for (var i = 0; i < d.Length; ++i) { d[i] = (byte)(i + 1); sum += d[i]; } return sum; }
      public static int Rewritten(int which) { var d = Bytes(3); var sum = 0; for (var i = 0; i < 2; ++i) { sum += d.Length; d = Bytes(which); } return sum; }
      public static int Until(int which) { var d = Bytes(which); while (d == null) d = Bytes(4); return d.Length; }
      public static int Picked(int which) { byte[] d = null; if (which > 1) d = Bytes(which); else d = Bytes(1); return d.Length; }
      public static int Chosen(int which) { var d = Bytes(which); return (d == null ? Bytes(which + 5) : d).Length; }
      public static int Either(int which) { var d = which > 1 ? Bytes(which) : null; return d.Length; }
      public static int Count(int which) { _calls = 0; var d = Counted(Bytes(which)); return (d == null ? 0 : d.Length) * 10 + _calls; }
      public static int View(int which) { var d = Bytes(which); if (d == null) return -1; ReadOnlySpan<byte> v = d; return v.Length; }
      public static byte[] Given(byte[] data) => data;
      public static int Data(int which) { var d = Make(which).Data(); return d == null ? -1 : d.Length; }
      public static int DataSize(int which) => Make(which).Data().Length;
      public static int KeySize(int which) { var a = Make(1); a.Key = Bytes(which); return a.KeySize(); }
      public static int KeyTwice(int which) { var a = Make(1); a.Key = Bytes(which); return a.KeyTwice(); }
      public static int KeyLength(int which) => Make(which).Key.Length;
      public static int Table(int which) => Make(which).Table.Length;
      public static int PlainField(int which) { var p = new Plain(); if (which > 0) p.Bytes = Bytes(which); return p.Bytes == null ? -1 : p.Bytes.Length; }
    }
    """;

  /// <summary>The calls of <see cref="Source"/>, whose outcomes are .NET's.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. from method in new[] { "Size", "Guarded", "Nested", "Element", "Rewritten", "Until", "Picked", "Chosen", "Either", "Count", "View", "KeySize", "KeyTwice", "PlainField" }
       from which in new[] { 0, 1, 2, 3, 4 }
       select new PrototypeCall(method, [which]),
    .. from method in new[] { "Data", "DataSize", "KeyLength", "Table" } from which in new[] { 0, 1, 2 } select new PrototypeCall(method, [which])
  ];

  /// <summary>The JavaScript source: variables, results, fields, module variables and overridden methods of a string, and its equality.</summary>
  public const string Script = """
    class Algorithm {
      /** @param {string} name */
      constructor(name) { this.name = null; this.country = null; if (name !== null) this.name = name; }
      /** @param {string} prefix @returns {string} */
      describe(prefix) { return prefix === null ? null : prefix + this.label(); }
      /** @returns {string} */
      label() { return this.name === null ? 'unnamed' : this.name; }
    }
    class Quiet extends Algorithm {
      constructor() { super(null); this.country = 'nowhere'; }
      /** @param {string} prefix @returns {string} */
      describe(prefix) { return prefix === null ? 'quiet' : 'quiet ' + prefix; }
    }
    let last = null;
    let calls = 0;
    /** @returns {string} */
    function pick(which) { return which === 0 ? null : which === 1 ? '' : which === 2 ? 'abc' : 'ab' + 'cd'; }
    function counted(text) { ++calls; return text; }
    function make(which) { if (which === 0) return new Quiet(); if (which === 1) return new Algorithm(null); return new Algorithm('named'); }

    export function kind(which) { const s = pick(which | 0); if (s === null) return -1; return s === '' ? 0 : s.length; }
    export function size(which) { return pick(which | 0).length; }
    export function falsy(which) { const s = pick(which | 0); return !s; }
    export function text(which) { const s = pick(which | 0); return s === null ? 'null' : s; }
    export function same(a, b) { return pick(a | 0) === pick(b | 0); }
    export function differ(a, b) { return pick(a | 0) !== pick(b | 0); }
    export function constant(which) { const s = pick(which | 0); return (s === 'abc' ? 1 : 0) + (s !== 'abc' ? 2 : 0) + ('' === s ? 4 : 0) + (!(s === '') ? 8 : 0); }
    export function evaluated(which) { calls = 0; const s = pick(which | 0); const same = s === counted('abc'); return calls * 10 + (same ? 1 : 0); }
    export function assigned(which) { let s = null; if ((which | 0) > 1) s = pick(which | 0); else if ((which | 0) === 1) s = 'one'; return s === null ? 'unset' : s; }
    export function looped(which) { let s = pick(which | 0); let n = 0; while (s !== null && n < 9) { n += s.length + 1; if (n > 4) s = null; } return n; }
    export function field(which) { const a = make(which | 0); return a.label() + ',' + (a.country === null ? 'null' : a.country); }
    export function stored(which) { const a = make(1); a.country = pick(which | 0); a.name = a.country; return a.name === null ? 'null' : a.name + a.country; }
    export function virtual(which, prefix) { const d = make(which | 0).describe(pick(prefix | 0)); return d === null ? 'null' : d; }
    export function nameSize(which) { return make(which | 0).name.length; }
    export function global(which) { last = pick(which | 0); return last === null ? 'null' : last + '!'; }
    export function globalSize(which) { last = pick(which | 0); return last.length; }
    """;

  /// <summary>Every call of <see cref="Script"/> with the value node gives, its <c>TypeError</c> as the trap.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> ScriptCalls { get; } = [
    (new("kind", [0]), "-1"), (new("kind", [1]), "0"), (new("kind", [2]), "3"), (new("kind", [3]), "4"),
    (new("size", [0]), "trap: null reference"), (new("size", [1]), "0"), (new("size", [2]), "3"), (new("size", [3]), "4"),
    (new("falsy", [0]), "true"), (new("falsy", [1]), "true"), (new("falsy", [2]), "false"), (new("falsy", [3]), "false"),
    (new("text", [0]), "null"), (new("text", [1]), ""), (new("text", [2]), "abc"), (new("text", [3]), "abcd"),
    (new("constant", [0]), "10"), (new("constant", [1]), "6"), (new("constant", [2]), "9"), (new("constant", [3]), "10"),
    (new("evaluated", [0]), "10"), (new("evaluated", [1]), "10"), (new("evaluated", [2]), "11"), (new("evaluated", [3]), "10"),
    (new("assigned", [0]), "unset"), (new("assigned", [1]), "one"), (new("assigned", [2]), "abc"), (new("assigned", [3]), "abcd"),
    (new("looped", [0]), "0"), (new("looped", [1]), "5"), (new("looped", [2]), "8"), (new("looped", [3]), "5"),
    (new("stored", [0]), "null"), (new("stored", [1]), ""), (new("stored", [2]), "abcabc"), (new("stored", [3]), "abcdabcd"),
    (new("global", [0]), "null"), (new("global", [1]), "!"), (new("global", [2]), "abc!"), (new("global", [3]), "abcd!"),
    (new("globalSize", [0]), "trap: null reference"), (new("globalSize", [1]), "0"), (new("globalSize", [2]), "3"), (new("globalSize", [3]), "4"),
    (new("same", [0, 0]), "true"), (new("same", [0, 1]), "false"), (new("same", [0, 2]), "false"), (new("same", [0, 3]), "false"),
    (new("same", [1, 0]), "false"), (new("same", [1, 1]), "true"), (new("same", [1, 2]), "false"), (new("same", [1, 3]), "false"),
    (new("same", [2, 0]), "false"), (new("same", [2, 1]), "false"), (new("same", [2, 2]), "true"), (new("same", [2, 3]), "false"),
    (new("same", [3, 0]), "false"), (new("same", [3, 1]), "false"), (new("same", [3, 2]), "false"), (new("same", [3, 3]), "true"),
    (new("differ", [0, 0]), "false"), (new("differ", [0, 1]), "true"), (new("differ", [0, 2]), "true"), (new("differ", [0, 3]), "true"),
    (new("differ", [1, 0]), "true"), (new("differ", [1, 1]), "false"), (new("differ", [1, 2]), "true"), (new("differ", [1, 3]), "true"),
    (new("differ", [2, 0]), "true"), (new("differ", [2, 1]), "true"), (new("differ", [2, 2]), "false"), (new("differ", [2, 3]), "true"),
    (new("differ", [3, 0]), "true"), (new("differ", [3, 1]), "true"), (new("differ", [3, 2]), "true"), (new("differ", [3, 3]), "false"),
    (new("field", [0]), "unnamed,nowhere"), (new("field", [1]), "unnamed,null"), (new("field", [2]), "named,null"), (new("nameSize", [0]), "trap: null reference"),
    (new("nameSize", [1]), "trap: null reference"), (new("nameSize", [2]), "5"), (new("virtual", [0, 0]), "quiet"), (new("virtual", [0, 1]), "quiet "),
    (new("virtual", [0, 2]), "quiet abc"), (new("virtual", [1, 0]), "null"), (new("virtual", [1, 1]), "unnamed"), (new("virtual", [1, 2]), "abcunnamed"),
    (new("virtual", [2, 0]), "null"), (new("virtual", [2, 1]), "named"), (new("virtual", [2, 2]), "abcnamed")
  ];

}
