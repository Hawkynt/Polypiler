namespace Polypiler.Core.Backends.Go;

/// <content>
/// The maps whose keys are compared by the equality of their class (#4665). Go's <c>map</c> compares a pointer by
/// identity, so the key gives a digest it does compare, the values its equality reads, and the equality decides
/// between the keys of one digest. In the order of the JVM it is the table of <see cref="HashMap"/> itself.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the type of a map keyed by value that keeps the order its keys were inserted in.</summary>
  public const string ValueMap = "plyValueMap";

  /// <summary>The name of the type of an entry of <see cref="ValueMap"/>.</summary>
  public const string ValueEntry = "plyValueEntry";

  /// <summary>The name of the type of a map keyed by value in the order of the JVM's table.</summary>
  public const string ValueHashMap = "plyValueHashMap";

  /// <summary>The name of the function that makes a <see cref="ValueHashMap"/> of a capacity.</summary>
  public const string NewValueHashMap = "plyNewValueHashMap";

  /// <summary>The name of the function that gives the bits of a number, those of one NaN for all.</summary>
  public const string KeyBits = "plyKeyBits";

  /// <summary>The name of the function that gives the value a pointer holds, the zero value for <c>nil</c>.</summary>
  public const string KeyHeld = "plyKeyHeld";

  /// <summary>The name of the function that gives Java's hash of a value a pointer holds, 0 for <c>nil</c>.</summary>
  public const string HashHeld = "plyHashHeld";

  /// <summary>
  /// The text of <see cref="ValueHashMap"/>, made of that of <see cref="HashMap"/>. A raw string has the line ends of its
  /// source file, CRLF in some checkouts (#4802), which the searched lines do not have.
  /// </summary>
  internal static string ByValue(string hashMap) => hashMap.ReplaceLineEndings("\n")
    .Replace(HashMap, ValueHashMap, System.StringComparison.Ordinal)
    .Replace("they came. The table", "they came, and compares them by the equality of their class. The table", System.StringComparison.Ordinal)
    .Replace("\tsize    int\n", "\tequal func(K, K) bool\n\tsize    int\n", System.StringComparison.Ordinal)
    .Replace("e.key != key", "!m.equal(e.key, key)", System.StringComparison.Ordinal);

  /// <summary>The text of a helper of maps keyed by value, or <see langword="null"/> for another name.</summary>
  private static string? ValueMapText(string name) => name switch {
    ValueHashMap => ByValue(HashMapText(HashMap)!),
    NewValueHashMap => HashMapText(NewHashMap)!
      .Replace(NewHashMap, NewValueHashMap, System.StringComparison.Ordinal)
      .Replace(HashMap, ValueHashMap, System.StringComparison.Ordinal)
      .Replace("hash func(K) uint32)", "hash func(K) uint32, equal func(K, K) bool)", System.StringComparison.Ordinal)
      .Replace("{hash: hash, ", "{hash: hash, equal: equal, ", System.StringComparison.Ordinal),
    "plyHashUint16" => """
      func plyHashUint16(key uint16) uint32 {
      	return uint32(key)
      }
      """,
    "plyHashFloat32" => """
      // plyHashFloat32 is the hash of Java's Float, whose NaNs are one.
      func plyHashFloat32(key float32) uint32 {
      	if key != key {
      		return 0x7FC00000
      	}
      	return math.Float32bits(key)
      }
      """,
    "plyHashFloat64" => """
      // plyHashFloat64 is the hash of Java's Double, whose NaNs are one.
      func plyHashFloat64(key float64) uint32 {
      	if key != key {
      		return 0x7FF80000
      	}
      	hash := math.Float64bits(key)
      	return uint32(hash ^ hash>>32)
      }
      """,
    HashHeld => """
      func plyHashHeld[T any](p *T, hash func(T) uint32) uint32 {
      	if p == nil {
      		return 0
      	}
      	return hash(*p)
      }
      """,
    KeyBits => """
      // plyKeyBits gives a number as a key compares it: by its bits, every NaN alike.
      func plyKeyBits(x float64) uint64 {
      	if x != x {
      		return 0x7FF8000000000000
      	}
      	return math.Float64bits(x)
      }
      """,
    KeyHeld => """
      func plyKeyHeld[T any](p *T) T {
      	if p == nil {
      		var none T
      		return none
      	}
      	return *p
      }
      """,
    ValueEntry => """
      type plyValueEntry[K, V any] struct {
      	key            K
      	value          V
      	previous, next *plyValueEntry[K, V]
      	alike          *plyValueEntry[K, V]
      	removed        bool
      }
      """,
    ValueMap => """
      // plyValueMap keeps its entries linked in the order their keys were inserted and compares the keys by
      // the equality of their class. A key is looked up by its digest, which equal keys share.
      type plyValueMap[K any, D comparable, V any] struct {
      	digest      func(K) D
      	equal       func(K, K) bool
      	entries     map[D]*plyValueEntry[K, V]
      	first, last *plyValueEntry[K, V]
      	count       int
      }

      func (m *plyValueMap[K, D, V]) search(key K, digest D) *plyValueEntry[K, V] {
      	e := m.entries[digest]
      	for e != nil && !m.equal(e.key, key) {
      		e = e.alike
      	}
      	return e
      }

      func (m *plyValueMap[K, D, V]) find(key K) *plyValueEntry[K, V] {
      	return m.search(key, m.digest(key))
      }

      func (m *plyValueMap[K, D, V]) has(key K) bool {
      	return m.find(key) != nil
      }

      func (m *plyValueMap[K, D, V]) get(key K) V {
      	e := m.find(key)
      	if e == nil {
      		panic("key not found")
      	}
      	return e.value
      }

      func (m *plyValueMap[K, D, V]) lookup(key K) *V {
      	if e := m.find(key); e != nil {
      		value := e.value
      		return &value
      	}
      	return nil
      }

      func (m *plyValueMap[K, D, V]) value(key K) V {
      	if e := m.find(key); e != nil {
      		return e.value
      	}
      	var none V
      	return none
      }

      func (m *plyValueMap[K, D, V]) insert(key K, value V, digest D) {
      	e := &plyValueEntry[K, V]{key: key, value: value, previous: m.last}
      	if m.last == nil {
      		m.first = e
      	} else {
      		m.last.next = e
      	}
      	m.last = e
      	m.count++
      	if m.entries == nil {
      		m.entries = map[D]*plyValueEntry[K, V]{}
      	}
      	alike := m.entries[digest]
      	if alike == nil {
      		m.entries[digest] = e
      		return
      	}
      	for alike.alike != nil {
      		alike = alike.alike
      	}
      	alike.alike = e
      }

      func (m *plyValueMap[K, D, V]) put(key K, value V) {
      	digest := m.digest(key)
      	if e := m.search(key, digest); e != nil {
      		e.value = value
      		return
      	}
      	m.insert(key, value, digest)
      }

      func (m *plyValueMap[K, D, V]) add(key K, value V) {
      	if !m.tryAdd(key, value) {
      		panic("duplicate key")
      	}
      }

      func (m *plyValueMap[K, D, V]) tryAdd(key K, value V) bool {
      	digest := m.digest(key)
      	if m.search(key, digest) != nil {
      		return false
      	}
      	m.insert(key, value, digest)
      	return true
      }

      // remove leaves the removed entry its way back, which after takes.
      func (m *plyValueMap[K, D, V]) remove(key K) bool {
      	digest := m.digest(key)
      	e := m.search(key, digest)
      	if e == nil {
      		return false
      	}
      	if e.previous == nil {
      		m.first = e.next
      	} else {
      		e.previous.next = e.next
      	}
      	if e.next == nil {
      		m.last = e.previous
      	} else {
      		e.next.previous = e.previous
      	}
      	e.removed = true
      	m.count--
      	alike := m.entries[digest]
      	if alike != e {
      		for alike.alike != e {
      			alike = alike.alike
      		}
      		alike.alike = e.alike
      	} else if e.alike != nil {
      		m.entries[digest] = e.alike
      	} else {
      		delete(m.entries, digest)
      	}
      	return true
      }

      func (m *plyValueMap[K, D, V]) clear() {
      	for e := m.first; e != nil; e = e.next {
      		e.removed = true
      		e.previous = nil
      	}
      	*m = plyValueMap[K, D, V]{digest: m.digest, equal: m.equal}
      }

      // after is the entry behind one, which the walk may have removed meanwhile.
      func (m *plyValueMap[K, D, V]) after(e *plyValueEntry[K, V]) *plyValueEntry[K, V] {
      	for e != nil && e.removed {
      		e = e.previous
      	}
      	if e == nil {
      		return m.first
      	}
      	return e.next
      }
      """,
    _ => null
  };

}
