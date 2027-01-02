using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>A list: its elements and the count of its changes, which a checked loop compares.</summary>
  private sealed class ListValue {

    public List<object> Items { get; } = [];

    public int Version { get; set; }

  }

  /// <summary>
  /// A map or a set (whose values are all <see langword="null"/>): its entries in slots, in the order
  /// they are enumerated. A key takes a slot as its order says - the most recently freed one or the
  /// next unused one for <see cref="MapOrder.SlotReuse"/>, always the next unused one for
  /// <see cref="MapOrder.Insertion"/>. A removed entry leaves its slot empty; a clear of a slot-reuse
  /// map drops every slot, as .NET resets its count, and one of an insertion-ordered map empties them,
  /// so that a live loop goes on to the keys inserted after it.
  /// </summary>
  private sealed class TableValue(MapOrder order, KeyEquality keys) {

    private readonly Dictionary<object, int> _index = new(keys);
    private readonly Stack<int> _free = [];

    public List<Entry?> Slots { get; } = [];

    /// <summary>The JVM's table the slots follow for <see cref="MapOrder.JavaHash"/>; <see langword="null"/> for the other orders.</summary>
    public JavaTable? Java { get; init; }

    /// <summary>The count of insertions of new keys - for <see cref="MapOrder.JavaHash"/> also of removals and clears - which a checked loop compares.</summary>
    public int Version { get; private set; }

    public int Count => this._index.Count;

    public bool TryGet(object key, out object? value) {
      var found = this._index.TryGetValue(key, out var slot);
      value = found ? this.Slots[slot]!.Value : null;
      return found;
    }

    public bool Contains(object key) => this._index.ContainsKey(key);

    /// <summary>Inserts a key with its value, or replaces the value of the key present when <paramref name="replace"/> says so; says whether the key was new.</summary>
    public bool Put(object key, object? value, bool replace) {
      if (this._index.TryGetValue(key, out var present)) {
        if (replace)
          this.Slots[present]!.Value = value;

        return false;
      }

      var entry = new Entry(key, value);
      if (this.Java is { } java) {
        java.Insert(entry);
        ++this.Version;
        this.Reorder(java);
        return true;
      }

      int slot;
      if (order == MapOrder.SlotReuse && this._free.Count > 0) {
        slot = this._free.Pop();
        this.Slots[slot] = entry;
      } else {
        slot = this.Slots.Count;
        this.Slots.Add(entry);
      }

      this._index[key] = slot;
      ++this.Version;
      return true;
    }

    public bool Remove(object key) {
      if (!this._index.Remove(key, out var slot))
        return false;

      if (this.Java is { } java) {
        java.Remove(this.Slots[slot]!);
        ++this.Version;
        this.Reorder(java);
        return true;
      }

      this.Slots[slot] = null;
      if (order == MapOrder.SlotReuse)
        this._free.Push(slot);

      return true;
    }

    public void Clear() {
      this._index.Clear();
      this._free.Clear();
      if (this.Java is { } java) {
        java.Clear();
        ++this.Version;
        this.Slots.Clear();
        return;
      }

      if (order == MapOrder.SlotReuse)
        this.Slots.Clear();
      else
        for (var slot = 0; slot < this.Slots.Count; ++slot)
          this.Slots[slot] = null;
    }

    /// <summary>The slots in the order of the JVM's table, and the index of every key by them.</summary>
    private void Reorder(JavaTable java) {
      this.Slots.Clear();
      this._index.Clear();
      foreach (var entry in java.Ordered()) {
        this._index[entry.Key] = this.Slots.Count;
        this.Slots.Add(entry);
      }
    }

  }

  /// <summary>
  /// The table of the JVM's <c>HashMap</c> as far as its order goes (<see cref="MapOrder.JavaHash"/>,
  /// #2777): the number of buckets, the count that makes it double, and for every key its spread hash
  /// and when it was inserted; the order is the buckets in turn, each by the time of insertion, which is
  /// the order of a bucket's list as the JVM appends to it, unlinks from it and splits it in order when
  /// the table doubles. Written for this repository from the Java SE API specification of
  /// <c>java.util.HashMap</c> and the behavior of the JDK, checked against kotlinc 2.4.21 on Temurin 27.
  /// </summary>
  private sealed class JavaTable {

    private const int Maximum = 1 << 30;

    private readonly IrType _key;
    private readonly Dictionary<Entry, (int Hash, long Time)> _entries = new(ReferenceEqualityComparer.Instance);
    private int _buckets;
    private int _threshold;
    private long _time;

    /// <summary>A table of an initial capacity, as <c>new HashMap(capacity)</c> makes it.</summary>
    public JavaTable(IrType key, long capacity) {
      if (capacity < 0)
        throw new IrTrapException(IrTrap.ArgumentOutOfRange);

      this._key = key;
      this._threshold = SizeFor((int)Math.Min(capacity, Maximum));
    }

    /// <summary>The power of two at or above a capacity, 1 at least: Java's <c>tableSizeFor</c>.</summary>
    private static int SizeFor(int capacity) => capacity <= 1 ? 1 : (int)Math.Min(Maximum, System.Numerics.BitOperations.RoundUpToPowerOf2((uint)capacity));

    /// <summary>The Java hash of a key spread over the low bits: <c>h ^ (h &gt;&gt;&gt; 16)</c>.</summary>
    private int Spread(object key) {
      var hash = JavaHash(key, this._key);
      return hash ^ (int)((uint)hash >> 16);
    }

    /// <summary>
    /// The Java hash of a value of a type: <c>String.hashCode</c>, a <c>boolean</c>'s, a <c>long</c>'s, an integer itself, and an
    /// object of a class with a value equality <c>31 * h + hash(field)</c> over its equality's fields from 0 (#2817), as Kotlin's
    /// data classes, pairs and triples compute <c>hashCode</c>; of a field also a <c>double</c>'s, a <c>float</c>'s, a <c>char</c>'s
    /// and 0 for an absent value.
    /// </summary>
    private static int JavaHash(object value, IrType type) {
      if (value is Absent or NullReference)
        return 0;

      if (type.IsOptional)
        type = type.Underlying!;

      if (value is Instance instance) {
        var hash = 0;
        foreach (var field in instance.Type.EqualityFields)
          hash = unchecked(31 * hash + JavaHash(instance.Fields[ObjectPosition(field, IrType.Object(instance.Type))], field.Type));

        return hash;
      }

      return value switch {
        string text => JavaStringHash(text),
        // Double.hashCode and Float.hashCode of the canonical bits: every NaN is the one of doubleToLongBits and floatToIntBits.
        double number => JavaLongHash(double.IsNaN(number) ? 0x7ff8000000000000L : BitConverter.DoubleToInt64Bits(number)),
        float number => float.IsNaN(number) ? 0x7fc00000 : BitConverter.SingleToInt32Bits(number),
        _ when type.Representation == IrType.Bool => Convert.ToBoolean(value) ? 1231 : 1237,
        _ when type.Representation.Kind == IrTypeKind.I64 => JavaLongHash(Convert.ToInt64(value)),
        _ => (int)Convert.ToInt64(value)
      };
    }

    private static int JavaLongHash(long value) => (int)(value ^ (long)((ulong)value >> 32));

    private static int JavaStringHash(string text) {
      var hash = 0;
      foreach (var unit in text)
        hash = unchecked(31 * hash + unit);

      return hash;
    }

    public void Insert(Entry entry) {
      if (this._buckets == 0)
        this.Resize();

      var hash = this.Spread(entry.Key);
      var bucket = hash & (this._buckets - 1);
      var before = this._entries.Values.Count(held => (held.Hash & (this._buckets - 1)) == bucket);
      this._entries[entry] = (hash, ++this._time);
      // A bucket of eight takes a ninth: a small table doubles, a large one makes the bucket a tree.
      if (before >= 8) {
        if (this._buckets >= 64)
          throw new IrTrapException(IrTrap.UnsupportedOperation);

        this.Resize();
      }

      if (this._entries.Count > this._threshold)
        this.Resize();
    }

    public void Remove(Entry entry) => this._entries.Remove(entry);

    public void Clear() => this._entries.Clear();

    /// <summary>The table doubled, or allocated: Java's <c>resize</c>.</summary>
    private void Resize() {
      if (this._buckets >= Maximum) {
        this._threshold = int.MaxValue;
        return;
      }

      var doubled = this._buckets > 0 ? this._buckets << 1 : this._threshold;
      this._threshold = this._buckets >= 16 && doubled < Maximum ? this._threshold << 1 : doubled < Maximum ? (int)(doubled * 0.75f) : int.MaxValue;
      this._buckets = doubled;
    }

    /// <summary>The entries in the order of the table.</summary>
    public IEnumerable<Entry> Ordered() => this._entries.OrderBy(pair => pair.Value.Hash & (this._buckets - 1)).ThenBy(pair => pair.Value.Time).Select(pair => pair.Key);

  }

  /// <summary>An entry of a map or a set: the key it was inserted with and its value.</summary>
  private sealed class Entry(object key, object? value) {

    public object Key { get; } = key;

    public object? Value { get; set; } = value;

  }

  /// <summary>
  /// The equality of keys: integers, truth values and strings by value, references by identity, and
  /// floating-point numbers by <c>Equals</c>, under which every NaN is one key and <c>-0</c> is <c>+0</c>.
  /// An object of a class with a value equality (<see cref="IrClassType.Equality"/>, #2817) is equal to
  /// another of its class that the equality calls equal; it hashes by the class's <see cref="IrClassType.Hash"/>,
  /// or else by the values of its <see cref="IrClassType.EqualityFields"/>, which equal objects share. The absent value of an
  /// optional key (#4345) is equal to itself alone.
  /// </summary>
  private sealed class KeyEquality(Machine machine) : IEqualityComparer<object> {

    public new bool Equals(object? x, object? y) {
      // The absent value of an optional reference may be either.
      if (x is Absent or NullReference && y is Absent or NullReference)
        return true;

      if (x is Instance first && y is Instance second && first.Type.Equality is { } equality)
        return ReferenceEquals(first, second) || first.Type == second.Type && (bool)machine.Call(equality, [first, second])!;

      return x is Instance || y is Instance || x is NullReference || y is NullReference ? ReferenceEquals(x, y) : object.Equals(x, y);
    }

    public int GetHashCode(object value) => value switch {
      double number => double.IsNaN(number) ? -1 : number == 0 ? 0 : number.GetHashCode(),
      float number => float.IsNaN(number) ? -1 : number == 0 ? 0 : number.GetHashCode(),
      Instance { Type.Hash: { } hash } instance when instance.Type.Equality is not null => unchecked((int)System.Convert.ToInt64(machine.Call(hash, [instance]))),
      Instance { Type.Equality: not null } instance => this.FieldHash(instance),
      Absent or NullReference => 0,
      Instance => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value),
      _ => value.GetHashCode()
    };

    private int FieldHash(Instance instance) {
      var hash = 17;
      foreach (var field in instance.Type.EqualityFields)
        hash = unchecked(hash * 31 + this.GetHashCode(instance.Fields[ObjectPosition(field, IrType.Object(instance.Type))]));

      return hash;
    }

  }

  /// <summary>An element a list searches by <c>Equals</c>: a struct by its fields, a record class by its fields, any other reference by identity.</summary>
  private static bool ElementEquals(IrType type, object element, object value)
    => type.IsStruct ? Same(element, value) : GenericEquals(type, element, value);

  /// <summary>An element JavaScript compares with <c>===</c>: a NaN equals nothing, <c>-0</c> equals <c>0</c>, a reference only itself.</summary>
  private static bool StrictEquals(object element, object value) => element switch {
    double number => value is double other && number == other,
    float number => value is float other && number == other,
    Instance or NullReference => ReferenceEquals(element, value),
    Record => Same(element, value),
    _ => element.Equals(value)
  };

  /// <summary>A list, of which a null reference (#1403) traps.</summary>
  private static ListValue AsList(object value) => (ListValue)NotNull(value);

  private static TableValue AsTable(object value) => (TableValue)value;

  /// <summary>An index of a list checked against its count, or the count itself where <paramref name="end"/> admits it.</summary>
  private static int ListIndex(ListValue list, object index, bool end = false) {
    var position = (long)index;
    return position < 0 || position > list.Items.Count || (position == list.Items.Count && !end) ? throw new IrTrapException(IrTrap.ArgumentOutOfRange) : (int)position;
  }

  private sealed partial class Machine {

    /// <summary>The equality of the keys of the maps and sets, made at the first one.</summary>
    private KeyEquality? _keys;

    /// <summary>A function of the program called by its name, as a key's equality or hash calls it.</summary>
    public object? Call(string function, object[] arguments) => this.Invoke(program.Functions[function], arguments);

    /// <summary>An operation on a collection; <see langword="null"/> for one without a value.</summary>
    private object Collection(IrCollection operation, Frame frame) {
      var arguments = operation.Arguments.Select(argument => this.Evaluate(argument, frame)).ToArray();
      var constructs = IrCollections.Constructs(operation.Op);
      if (constructs)
        this.Allocated();

      var collection = constructs ? operation.Type : operation.Arguments[0].Type;
      switch (operation.Op) {
        case IrCollectionOp.ListNew:
          // The room for its elements is nothing a program sees, but a number below zero is none.
          if (arguments is [var room] && System.Convert.ToInt64(room) is < 0 and var capacity)
            throw new ArgumentOutOfRangeException(nameof(operation), capacity, "A list is made with room for less than no element.");

          return new ListValue();
        case IrCollectionOp.ListFromArray:
          var made = new ListValue();
          var array = (Array)NotNull(arguments[0]);
          for (var index = 0; index < array.Length; ++index)
            made.Items.Add(Copied(LoadElement(array, index)));

          return made;
        case IrCollectionOp.ListOf:
          var listed = new ListValue();
          foreach (var element in arguments)
            listed.Items.Add(Copied(element));

          return listed;
        case IrCollectionOp.MapNew or IrCollectionOp.SetNew:
          return new TableValue(operation.Type.Order, this._keys ??= new KeyEquality(this)) {
            Java = operation.Type.Order == MapOrder.JavaHash ? new JavaTable(operation.Type.Key ?? operation.Type.Element!, System.Convert.ToInt64(arguments[0])) : null
          };
        case IrCollectionOp.ListCount:
          return (long)AsList(arguments[0]).Items.Count;
        case IrCollectionOp.MapCount or IrCollectionOp.SetCount:
          return (long)AsTable(arguments[0]).Count;
      }

      if (operation.Op <= IrCollectionOp.ListFromArray)
        return this.ListOperation(operation.Op, collection.Element!, AsList(arguments[0]), arguments);

      return TableOperation(operation.Op, collection, AsTable(arguments[0]), arguments);
    }

    private object ListOperation(IrCollectionOp op, IrType element, ListValue list, object[] arguments) {
      var items = list.Items;
      switch (op) {
        case IrCollectionOp.ListGet:
          return Copied(items[ListIndex(list, arguments[1])]);
        case IrCollectionOp.ListSet:
          items[ListIndex(list, arguments[1])] = arguments[2];
          ++list.Version;
          return null!;
        case IrCollectionOp.ListAdd:
          items.Add(arguments[1]);
          ++list.Version;
          return null!;
        case IrCollectionOp.ListInsert:
          items.Insert(ListIndex(list, arguments[1], true), arguments[2]);
          ++list.Version;
          return null!;
        case IrCollectionOp.ListRemoveAt:
          items.RemoveAt(ListIndex(list, arguments[1]));
          ++list.Version;
          return null!;
        case IrCollectionOp.ListRemoveLast:
          if (items.Count == 0)
            return element.IsObject ? NullReference.Value : Absent.Value;

          var last = items[^1];
          items.RemoveAt(items.Count - 1);
          ++list.Version;
          return last;
        case IrCollectionOp.ListClear:
          items.Clear();
          ++list.Version;
          return null!;
        case IrCollectionOp.ListContains:
          return items.Exists(item => ElementEquals(element, item, arguments[1]));
        case IrCollectionOp.ListIndexOfEquals:
          return (long)items.FindIndex(item => ElementEquals(element, item, arguments[1]));
        case IrCollectionOp.ListIndexOfStrict:
          return (long)items.FindIndex(item => StrictEquals(item, arguments[1]));
        case IrCollectionOp.ListIncludesSameValueZero:
          return items.Exists(item => element.IsObject ? ReferenceEquals(item, arguments[1]) : ElementEquals(element, item, arguments[1]));
        default:
          var copy = Array.CreateInstance(HostType(element), items.Count);
          for (var index = 0; index < items.Count; ++index)
            copy.SetValue(ToElement(copy.GetType().GetElementType()!, Copied(items[index])), index);

          return copy;
      }
    }

    private static object TableOperation(IrCollectionOp op, IrType type, TableValue table, object[] arguments) {
      switch (op) {
        case IrCollectionOp.MapGet:
          return table.TryGet(arguments[1], out var value) ? Copied(value!) : throw new IrTrapException(IrTrap.KeyNotFound);
        case IrCollectionOp.MapTryGet:
          return table.TryGet(arguments[1], out var held) ? Copied(held!) : type.Element!.IsObject ? NullReference.Value : Absent.Value;
        case IrCollectionOp.MapContainsKey or IrCollectionOp.SetContains:
          return table.Contains(arguments[1]);
        case IrCollectionOp.MapPut:
          table.Put(arguments[1], arguments[2], true);
          return null!;
        case IrCollectionOp.MapAdd:
          return table.Put(arguments[1], arguments[2], false) ? null! : throw new IrTrapException(IrTrap.DuplicateKey);
        case IrCollectionOp.MapTryAdd:
          return table.Put(arguments[1], arguments[2], false);
        case IrCollectionOp.SetAdd:
          return table.Put(arguments[1], null, false);
        case IrCollectionOp.MapRemove or IrCollectionOp.SetRemove:
          return table.Remove(arguments[1]);
        default:
          table.Clear();
          return null!;
      }
    }

    /// <summary>
    /// A loop over a collection. A checked loop compares the count of changes before every step, the
    /// one that would end the loop included; a live one reads the length, or the slots, at every step.
    /// </summary>
    private Flow ForEachCollection(IrForEachCollection loop, Frame frame) {
      var collection = NotNull(this.Evaluate(loop.Collection, frame));
      var checks = loop.Mode == EnumerationMode.Checked;
      if (collection is ListValue list) {
        var version = list.Version;
        for (var index = 0; ; ++index) {
          if (checks && list.Version != version)
            throw new IrTrapException(IrTrap.CollectionModified);

          if (index >= list.Items.Count)
            return Flow.Next;

          frame.Declare(loop.Element!, Copied(list.Items[index]));
          var pass = this.Run(loop.Body, frame);
          if (pass is Flow.Break or Flow.Return)
            return pass & Flow.Return;
        }
      }

      var table = AsTable(collection);
      var inserted = table.Version;
      for (var slot = 0; ; ++slot) {
        if (checks && table.Version != inserted)
          throw new IrTrapException(IrTrap.CollectionModified);

        if (slot >= table.Slots.Count)
          return Flow.Next;

        if (table.Slots[slot] is not { } entry)
          continue;

        if (loop.Element is { } element)
          frame.Declare(element, entry.Key);

        if (loop.Value is { } value)
          frame.Declare(value, Copied(entry.Value!));

        var pass = this.Run(loop.Body, frame);
        if (pass is Flow.Break or Flow.Return)
          return pass & Flow.Return;
      }
    }

  }

}
