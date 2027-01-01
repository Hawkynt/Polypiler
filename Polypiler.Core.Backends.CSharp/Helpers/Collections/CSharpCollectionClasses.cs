// SPDX-License-Identifier: MIT
namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The classes a generated class nests where the framework's collections do not do what the IR says
/// (#1328), each written in C# 2 against the base library of .NET Framework 2.0. They follow the
/// specification of <c>docs/reference/collections.md</c>, written for this repository from ECMA-262
/// §24.1 and §24.2 and from the behaviour of .NET's <c>Dictionary</c> (the free list of its slots, the
/// enumeration rules of .NET Core 3.0).
/// </summary>
public static class CSharpCollectionClasses {

  /// <summary>The name of <see cref="KeyedSlots"/>.</summary>
  public const string KeyedSlotsName = "KeyedSlots";

  /// <summary>The name of <see cref="JavaSlots"/>.</summary>
  public const string JavaSlotsName = "JavaSlots";

  /// <summary>
  /// A map - a set is one whose values nothing reads - in the order of the JVM's <c>HashMap</c> (#2777,
  /// <c>MapOrder.JavaHash</c>), with the members of <see cref="KeyedSlots"/> the loops and operations
  /// use. It keeps the table of the JVM as far as the order goes - its number of buckets, the count that
  /// doubles it, every key's spread Java hash and the time it was inserted - and enumerates the buckets
  /// in turn, each by the time of insertion. <c>kind</c> names the Java hash of the keys: 0
  /// <c>String.hashCode</c>, 1 an integer of 32 bits or fewer, 2 a <c>long</c>, 3 a <c>boolean</c>, 4 an object of a class whose
  /// <c>GetHashCode</c> is the Java hash of a data class, a pair or a triple (#2817).
  /// A ninth key in one bucket of a table of 64 or more buckets, which the JVM keeps as a tree of
  /// another order, throws <c>NotSupportedException</c>. Written for this repository from the Java SE
  /// API specification of <c>java.util.HashMap</c> and the behavior of the JDK, checked against
  /// kotlinc 2.4.21 on Temurin 27.
  /// </summary>
  public const string JavaSlots = """
    public sealed class JavaSlots<TKey, TValue> {

      private sealed class Node {

        public TKey Key;
        public TValue Value;
        public int Hash;
        public long Time;

      }

      private const int Maximum = 1 << 30;

      private readonly global::System.Collections.Generic.Dictionary<TKey, Node> nodes = new global::System.Collections.Generic.Dictionary<TKey, Node>();
      private global::System.Collections.Generic.List<Node> order = new global::System.Collections.Generic.List<Node>();
      private int[] counts = new int[0];
      private readonly int kind;
      private int buckets;
      private int threshold;
      private long time;
      private int version;

      public JavaSlots(int capacity, int kind) {
        if (capacity < 0) {
          throw new global::System.ArgumentOutOfRangeException("capacity", "Illegal initial capacity: " + capacity);
        }
        this.kind = kind;
        this.threshold = 1;
        while (this.threshold < capacity && this.threshold < Maximum) {
          this.threshold = this.threshold << 1;
        }
      }

      public int Count {
        get {
          return this.nodes.Count;
        }
      }

      public int Slots {
        get {
          return this.Ordered().Count;
        }
      }

      public int Version {
        get {
          return this.version;
        }
      }

      public bool IsUsed(int slot) {
        return true;
      }

      public TKey KeyAt(int slot) {
        return this.Ordered()[slot].Key;
      }

      public TValue ValueAt(int slot) {
        return this.Ordered()[slot].Value;
      }

      public void Check(int expected) {
        if (expected != this.version) {
          throw new global::System.InvalidOperationException("Collection was modified; enumeration operation may not execute.");
        }
      }

      public bool ContainsKey(TKey key) {
        return this.nodes.ContainsKey(key);
      }

      public bool TryGetValue(TKey key, out TValue value) {
        Node node;
        if (this.nodes.TryGetValue(key, out node)) {
          value = node.Value;
          return true;
        }
        value = default(TValue);
        return false;
      }

      public TValue Get(TKey key) {
        Node node;
        if (!this.nodes.TryGetValue(key, out node)) {
          throw new global::System.Collections.Generic.KeyNotFoundException("The given key was not present in the dictionary.");
        }
        return node.Value;
      }

      public void Put(TKey key, TValue value) {
        this.Insert(key, value, true);
      }

      public void Add(TKey key, TValue value) {
        if (!this.Insert(key, value, false)) {
          throw new global::System.ArgumentException("An item with the same key has already been added.");
        }
      }

      public bool TryAdd(TKey key, TValue value) {
        return this.Insert(key, value, false);
      }

      private int Spread(TKey key) {
        object boxed = key;
        int hash = 0;
        if (this.kind == 0) {
          string text = (string)boxed;
          for (int index = 0; index < text.Length; ++index) {
            hash = unchecked(31 * hash + text[index]);
          }
        } else if (this.kind == 2) {
          long value = global::System.Convert.ToInt64(boxed);
          hash = unchecked((int)(value ^ (long)((ulong)value >> 32)));
        } else if (this.kind == 3) {
          hash = (bool)boxed ? 1231 : 1237;
        } else if (this.kind == 4) {
          hash = boxed.GetHashCode();
        } else {
          hash = global::System.Convert.ToInt32(boxed);
        }
        return hash ^ (int)((uint)hash >> 16);
      }

      private bool Insert(TKey key, TValue value, bool replace) {
        Node present;
        if (this.nodes.TryGetValue(key, out present)) {
          if (replace) {
            present.Value = value;
          }
          return false;
        }
        if (this.buckets == 0) {
          this.Resize();
        }
        Node node = new Node();
        node.Key = key;
        node.Value = value;
        node.Hash = this.Spread(key);
        this.time = this.time + 1;
        node.Time = this.time;
        int bucket = node.Hash & (this.buckets - 1);
        int before = this.counts[bucket];
        this.nodes.Add(key, node);
        this.counts[bucket] = before + 1;
        this.order = null;
        this.version = this.version + 1;
        if (before >= 8) {
          if (this.buckets >= 64) {
            throw new global::System.NotSupportedException("A ninth key in one bucket of the JVM's HashMap makes the bucket a tree, whose order is not kept.");
          }
          this.Resize();
        }
        if (this.nodes.Count > this.threshold) {
          this.Resize();
        }
        return true;
      }

      private void Resize() {
        if (this.buckets >= Maximum) {
          this.threshold = int.MaxValue;
          return;
        }
        int doubled = this.buckets > 0 ? this.buckets << 1 : this.threshold;
        if (this.buckets >= 16 && doubled < Maximum) {
          this.threshold = this.threshold << 1;
        } else {
          this.threshold = doubled < Maximum ? (int)(doubled * 0.75f) : int.MaxValue;
        }
        this.buckets = doubled;
        this.counts = new int[doubled];
        foreach (Node node in this.nodes.Values) {
          this.counts[node.Hash & (doubled - 1)] = this.counts[node.Hash & (doubled - 1)] + 1;
        }
        this.order = null;
      }

      public bool Remove(TKey key) {
        Node node;
        if (!this.nodes.TryGetValue(key, out node)) {
          return false;
        }
        this.nodes.Remove(key);
        this.counts[node.Hash & (this.buckets - 1)] = this.counts[node.Hash & (this.buckets - 1)] - 1;
        this.order = null;
        this.version = this.version + 1;
        return true;
      }

      public void Clear() {
        this.nodes.Clear();
        global::System.Array.Clear(this.counts, 0, this.counts.Length);
        this.order = null;
        this.version = this.version + 1;
      }

      private global::System.Collections.Generic.List<Node> Ordered() {
        if (this.order == null) {
          this.order = new global::System.Collections.Generic.List<Node>(this.nodes.Values);
          this.order.Sort(this.Compare);
        }
        return this.order;
      }

      private int Compare(Node left, Node right) {
        int first = left.Hash & (this.buckets - 1);
        int second = right.Hash & (this.buckets - 1);
        if (first != second) {
          return first < second ? -1 : 1;
        }
        return left.Time.CompareTo(right.Time);
      }

    }
    """;

  /// <summary>The name of <see cref="NullableKeys"/>.</summary>
  public const string NullableKeysName = "NullableKeys";

  /// <summary>
  /// A <c>Dictionary</c> that takes <c>null</c> as one key among the others (#4345), as far as the slots of a map use one: the entry
  /// of <c>null</c> is held beside the dictionary, which refuses it. Its <c>Values</c> are in no order.
  /// </summary>
  public const string NullableKeys = """
    public sealed class NullableKeys<TKey, TValue> {

      private readonly global::System.Collections.Generic.Dictionary<TKey, TValue> others;
      private bool hasNull;
      private TValue ofNull;

      public NullableKeys() : this(null) {
      }

      public NullableKeys(global::System.Collections.Generic.IEqualityComparer<TKey> comparer) {
        this.others = new global::System.Collections.Generic.Dictionary<TKey, TValue>(comparer);
      }

      public int Count {
        get {
          return this.hasNull ? this.others.Count + 1 : this.others.Count;
        }
      }

      public global::System.Collections.Generic.List<TValue> Values {
        get {
          global::System.Collections.Generic.List<TValue> values = new global::System.Collections.Generic.List<TValue>(this.others.Values);
          if (this.hasNull) {
            values.Add(this.ofNull);
          }
          return values;
        }
      }

      public bool ContainsKey(TKey key) {
        return (object)key == null ? this.hasNull : this.others.ContainsKey(key);
      }

      public bool TryGetValue(TKey key, out TValue value) {
        if ((object)key == null) {
          value = this.ofNull;
          return this.hasNull;
        }
        return this.others.TryGetValue(key, out value);
      }

      public void Add(TKey key, TValue value) {
        if ((object)key == null) {
          this.hasNull = true;
          this.ofNull = value;
        } else {
          this.others.Add(key, value);
        }
      }

      public bool Remove(TKey key) {
        if ((object)key != null) {
          return this.others.Remove(key);
        }
        bool removed = this.hasNull;
        this.hasNull = false;
        this.ofNull = default(TValue);
        return removed;
      }

      public void Clear() {
        this.others.Clear();
        this.Remove(default(TKey));
      }

    }
    """;

  /// <summary>
  /// The text of <see cref="KeyedSlots"/> or <see cref="JavaSlots"/>: as it is, or for a module with an optional key with
  /// <see cref="NullableKeys"/> for the dictionary of its keys and 0 for the Java hash of <c>null</c>.
  /// A checkout on Windows may give the text CRLF line ends, which the searched lines do not have.
  /// </summary>
  internal static string Slots(string text, bool takesNull) => !takesNull ? text : text.ReplaceLineEndings("\n")
    .Replace("global::System.Collections.Generic.Dictionary<TKey, ", NullableKeysName + "<TKey, ", System.StringComparison.Ordinal)
    .Replace("    int hash = 0;\n    if (this.kind == 0) {", "    int hash = 0;\n    if (boxed == null) {\n      return hash;\n    }\n    if (this.kind == 0) {", System.StringComparison.Ordinal);

  /// <summary>The name of <see cref="FloatKeys"/>.</summary>
  public const string FloatKeysName = "FloatKeys";

  /// <summary>The name of <see cref="AssertionException"/>.</summary>
  public const string AssertionExceptionName = "AssertionException";

  /// <summary>
  /// The exception class of the IR's library .NET has no class of its own for: a failed assertion of
  /// the source, Python's <c>AssertionError</c>, with the three constructors every library class has.
  /// </summary>
  public const string AssertionException = """
    public sealed class AssertionException : global::System.Exception {

      public AssertionException() : base("Assertion failed.") {
      }

      public AssertionException(string message) : base(message) {
      }

      public AssertionException(string message, global::System.Exception innerException) : base(message, innerException) {
      }

    }
    """;

  /// <summary>The name of <see cref="SingleKeys"/>.</summary>
  public const string SingleKeysName = "SingleKeys";

  /// <summary>The name of <see cref="Uninitialized"/>.</summary>
  public const string UninitializedName = "Uninitialized";

  /// <summary>The name of <see cref="VariantDate"/>.</summary>
  public const string VariantDateName = "VariantDate";

  /// <summary>The name of <see cref="VariantBox"/>.</summary>
  public const string VariantBoxName = "VariantBox";

  /// <summary>
  /// The box of a value of the dynamic type whose tag no .NET type of its own names (#1583): a decimal,
  /// a sequence, a map, a function, a big integer, JavaScript's <c>undefined</c> and an object reference
  /// that is none - its tag and its payload, so that the tag is read from the box for these as for
  /// every other tag.
  /// </summary>
  public const string VariantBox = """
    public sealed class VariantBox {

      public readonly int Tag;

      public readonly object Value;

      public VariantBox(int tag, object value) {
        this.Tag = tag;
        this.Value = value;
      }

    }
    """;

  /// <summary>
  /// The box of a value of the dynamic type of the tag <c>Date</c>: its days since 1899-12-30 exactly
  /// as the <c>double</c> they are, which <c>DateTime.FromOADate</c> would round to the millisecond,
  /// and a type of its own, so that the tag is the type of the box as for every other tag.
  /// </summary>
  public const string VariantDate = """
    public sealed class VariantDate {

      public readonly double Value;

      public VariantDate(double value) {
        this.Value = value;
      }

    }
    """;

  /// <summary>
  /// The type of the parameter of the constructors that run no code (#1388): a class whose constructor
  /// skips its base classes (<c>IrConstructor.SkipsBase</c>) reaches every base class through one of
  /// them, which C# requires and which leaves the fields at their defaults. No value of it exists.
  /// </summary>
  public const string Uninitialized = """
    public sealed class Uninitialized {

      private Uninitialized() {
      }

    }
    """;

  /// <summary>
  /// A map - a set is one whose values nothing reads - whose entries stand in slots in the order they
  /// are enumerated. With <c>reuse</c> a new key takes the slot freed last, or the next one, and
  /// <c>Clear</c> drops every slot: the order of .NET's <c>Dictionary</c>, whose enumerator checks
  /// <see cref="Version"/>, which only an insertion of a new key changes, as on .NET Core 3.0 and later.
  /// Without it a new key always takes the next slot, a removed one leaves its slot empty and
  /// <c>Clear</c> empties every slot: the order of JavaScript's <c>Map</c>, whose live loop goes on to
  /// what is inserted after it began.
  /// </summary>
  public const string KeyedSlots = """
    public sealed class KeyedSlots<TKey, TValue> {

      private readonly global::System.Collections.Generic.Dictionary<TKey, int> slotOf;
      private readonly global::System.Collections.Generic.List<TKey> keys = new global::System.Collections.Generic.List<TKey>();
      private readonly global::System.Collections.Generic.List<TValue> values = new global::System.Collections.Generic.List<TValue>();
      private readonly global::System.Collections.Generic.List<bool> used = new global::System.Collections.Generic.List<bool>();
      private readonly global::System.Collections.Generic.List<int> free = new global::System.Collections.Generic.List<int>();
      private readonly bool reuse;
      private int version;

      public KeyedSlots(bool reuse, global::System.Collections.Generic.IEqualityComparer<TKey> comparer) {
        this.reuse = reuse;
        this.slotOf = comparer == null ? new global::System.Collections.Generic.Dictionary<TKey, int>() : new global::System.Collections.Generic.Dictionary<TKey, int>(comparer);
      }

      public int Count {
        get {
          return this.slotOf.Count;
        }
      }

      public int Slots {
        get {
          return this.used.Count;
        }
      }

      public int Version {
        get {
          return this.version;
        }
      }

      public bool IsUsed(int slot) {
        return this.used[slot];
      }

      public TKey KeyAt(int slot) {
        return this.keys[slot];
      }

      public TValue ValueAt(int slot) {
        return this.values[slot];
      }

      public void Check(int expected) {
        if (expected != this.version) {
          throw new global::System.InvalidOperationException("Collection was modified; enumeration operation may not execute.");
        }
      }

      public bool ContainsKey(TKey key) {
        return this.slotOf.ContainsKey(key);
      }

      public bool TryGetValue(TKey key, out TValue value) {
        int slot;
        if (this.slotOf.TryGetValue(key, out slot)) {
          value = this.values[slot];
          return true;
        }
        value = default(TValue);
        return false;
      }

      public TValue Get(TKey key) {
        int slot;
        if (!this.slotOf.TryGetValue(key, out slot)) {
          throw new global::System.Collections.Generic.KeyNotFoundException("The given key was not present in the dictionary.");
        }
        return this.values[slot];
      }

      public void Put(TKey key, TValue value) {
        this.Insert(key, value, true);
      }

      public void Add(TKey key, TValue value) {
        if (!this.Insert(key, value, false)) {
          throw new global::System.ArgumentException("An item with the same key has already been added.");
        }
      }

      public bool TryAdd(TKey key, TValue value) {
        return this.Insert(key, value, false);
      }

      private bool Insert(TKey key, TValue value, bool replace) {
        int slot;
        if (this.slotOf.TryGetValue(key, out slot)) {
          if (replace) {
            this.values[slot] = value;
          }
          return false;
        }
        if (this.reuse && this.free.Count > 0) {
          slot = this.free[this.free.Count - 1];
          this.free.RemoveAt(this.free.Count - 1);
          this.keys[slot] = key;
          this.values[slot] = value;
          this.used[slot] = true;
        } else {
          slot = this.used.Count;
          this.keys.Add(key);
          this.values.Add(value);
          this.used.Add(true);
        }
        this.slotOf.Add(key, slot);
        this.version = this.version + 1;
        return true;
      }

      public bool Remove(TKey key) {
        int slot;
        if (!this.slotOf.TryGetValue(key, out slot)) {
          return false;
        }
        this.slotOf.Remove(key);
        this.used[slot] = false;
        this.keys[slot] = default(TKey);
        this.values[slot] = default(TValue);
        if (this.reuse) {
          this.free.Add(slot);
        }
        return true;
      }

      public void Clear() {
        this.slotOf.Clear();
        this.free.Clear();
        if (this.reuse) {
          this.keys.Clear();
          this.values.Clear();
          this.used.Clear();
          return;
        }
        for (int slot = 0; slot < this.used.Count; ++slot) {
          this.used[slot] = false;
          this.keys[slot] = default(TKey);
          this.values[slot] = default(TValue);
        }
      }

    }
    """;

  /// <summary>
  /// The equality of <c>double</c> keys the IR has, with a hash that agrees with it on .NET Framework,
  /// whose <c>double.GetHashCode</c> hashes the NaNs and the two zeros apart: every NaN is one key,
  /// <c>-0</c> and <c>+0</c> are one key.
  /// </summary>
  public const string FloatKeys = """
    private sealed class FloatKeys : global::System.Collections.Generic.IEqualityComparer<double> {

      public bool Equals(double x, double y) {
        return x.Equals(y);
      }

      public int GetHashCode(double value) {
        return double.IsNaN(value) ? -1 : value == 0.0 ? 0 : value.GetHashCode();
      }

    }
    """;

  /// <summary>The equality of <c>float</c> keys, as <see cref="FloatKeys"/>.</summary>
  public const string SingleKeys = """
    private sealed class SingleKeys : global::System.Collections.Generic.IEqualityComparer<float> {

      public bool Equals(float x, float y) {
        return x.Equals(y);
      }

      public int GetHashCode(float value) {
        return float.IsNaN(value) ? -1 : value == 0.0f ? 0 : value.GetHashCode();
      }

    }
    """;

}
