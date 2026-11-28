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
    private sealed class KeyedSlots<TKey, TValue> {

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
