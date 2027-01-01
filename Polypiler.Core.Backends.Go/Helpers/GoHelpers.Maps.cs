namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helpers of maps and sets (#3088). Go's <c>map</c> gives the zero value for a missing key, has no
/// order and never finds a NaN again: the lookups that trap or tell are functions of two lines, which Go
/// inlines, and a map whose order can be seen is a map of linked entries.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the helper that gives the value of a key and panics where the key is absent.</summary>
  public const string MapGet = "plyMapGet";

  /// <summary>The name of the helper that gives a pointer to a copy of the value of a key, or <c>nil</c>.</summary>
  public const string MapFind = "plyMapFind";

  /// <summary>The name of the helper that tells whether a key is present.</summary>
  public const string MapHas = "plyMapHas";

  /// <summary>The name of the helper that inserts a key and panics where it is present.</summary>
  public const string MapAdd = "plyMapAdd";

  /// <summary>The name of the helper that inserts a key where it is absent and tells whether it did.</summary>
  public const string MapTryAdd = "plyMapTryAdd";

  /// <summary>The name of the helper that removes a key and tells whether it was present.</summary>
  public const string MapRemove = "plyMapRemove";

  /// <summary>The name of the type of a map that keeps the order its keys were inserted in.</summary>
  public const string OrderedMap = "plyOrderedMap";

  /// <summary>The name of the type of an entry of <see cref="OrderedMap"/>.</summary>
  public const string OrderedEntry = "plyEntry";

  /// <summary>The name of the type of a key that may be absent (#4894).</summary>
  public const string OptionalKey = "plyOptionalKey";

  /// <summary>The name of the function that makes an <see cref="OptionalKey"/> of a pointer.</summary>
  public const string OptionalKeyOf = "plyOptionalKeyOf";

  /// <summary>The name of the function that gives Java's hash of an <see cref="OptionalKey"/>, 0 for an absent one.</summary>
  public const string HashOptional = "plyHashOptional";

  /// <summary>The text of a helper of maps, or <see langword="null"/> for another name.</summary>
  private static string? MapText(string name) => name switch {
    OptionalKey => """
      // plyOptionalKey is a key that may be absent. Absent keys are equal, and no zero equals one.
      type plyOptionalKey[T comparable] struct {
      	held    T
      	present bool
      }

      func (k plyOptionalKey[T]) pointer() *T {
      	if !k.present {
      		return nil
      	}
      	return &k.held
      }
      """,
    OptionalKeyOf => """
      func plyOptionalKeyOf[T comparable](p *T) (key plyOptionalKey[T]) {
      	if p != nil {
      		key.held, key.present = *p, true
      	}
      	return key
      }
      """,
    HashOptional => """
      // plyHashOptional hashes an absent key as Java does null, to 0.
      func plyHashOptional[T comparable](hash func(T) uint32) func(key plyOptionalKey[T]) uint32 {
      	return func(key plyOptionalKey[T]) uint32 {
      		if !key.present {
      			return 0
      		}
      		return hash(key.held)
      	}
      }
      """,
    MapGet => """
      func plyMapGet[K comparable, V any](m map[K]V, key K) V {
      	value, ok := m[key]
      	if !ok {
      		panic("key not found")
      	}
      	return value
      }
      """,
    MapFind => """
      func plyMapFind[K comparable, V any](m map[K]V, key K) *V {
      	if value, ok := m[key]; ok {
      		return &value
      	}
      	return nil
      }
      """,
    MapHas => """
      func plyMapHas[K comparable, V any](m map[K]V, key K) bool {
      	_, ok := m[key]
      	return ok
      }
      """,
    MapAdd => """
      func plyMapAdd[K comparable, V any](m map[K]V, key K, value V) {
      	if _, ok := m[key]; ok {
      		panic("duplicate key")
      	}
      	m[key] = value
      }
      """,
    MapTryAdd => """
      func plyMapTryAdd[K comparable, V any](m map[K]V, key K, value V) bool {
      	if _, ok := m[key]; ok {
      		return false
      	}
      	m[key] = value
      	return true
      }
      """,
    MapRemove => """
      func plyMapRemove[K comparable, V any](m map[K]V, key K) bool {
      	_, ok := m[key]
      	delete(m, key)
      	return ok
      }
      """,
    OrderedEntry => """
      type plyEntry[K comparable, V any] struct {
      	key            K
      	value          V
      	previous, next *plyEntry[K, V]
      	removed        bool
      }
      """,
    OrderedMap => """
      // plyOrderedMap keeps its entries linked in the order their keys were inserted. A NaN, which no
      // map of Go finds again, is one key and has a place of its own.
      type plyOrderedMap[K comparable, V any] struct {
      	entries     map[K]*plyEntry[K, V]
      	nan         *plyEntry[K, V]
      	first, last *plyEntry[K, V]
      	count       int
      }

      func (m *plyOrderedMap[K, V]) find(key K) *plyEntry[K, V] {
      	if key != key {
      		return m.nan
      	}
      	return m.entries[key]
      }

      func (m *plyOrderedMap[K, V]) has(key K) bool {
      	return m.find(key) != nil
      }

      func (m *plyOrderedMap[K, V]) get(key K) V {
      	e := m.find(key)
      	if e == nil {
      		panic("key not found")
      	}
      	return e.value
      }

      func (m *plyOrderedMap[K, V]) lookup(key K) *V {
      	if e := m.find(key); e != nil {
      		value := e.value
      		return &value
      	}
      	return nil
      }

      func (m *plyOrderedMap[K, V]) value(key K) V {
      	if e := m.find(key); e != nil {
      		return e.value
      	}
      	var none V
      	return none
      }

      func (m *plyOrderedMap[K, V]) insert(key K, value V) {
      	e := &plyEntry[K, V]{key: key, value: value, previous: m.last}
      	if m.last == nil {
      		m.first = e
      	} else {
      		m.last.next = e
      	}
      	m.last = e
      	m.count++
      	if key != key {
      		m.nan = e
      		return
      	}
      	if m.entries == nil {
      		m.entries = map[K]*plyEntry[K, V]{}
      	}
      	m.entries[key] = e
      }

      func (m *plyOrderedMap[K, V]) put(key K, value V) {
      	if e := m.find(key); e != nil {
      		e.value = value
      		return
      	}
      	m.insert(key, value)
      }

      func (m *plyOrderedMap[K, V]) add(key K, value V) {
      	if m.find(key) != nil {
      		panic("duplicate key")
      	}
      	m.insert(key, value)
      }

      func (m *plyOrderedMap[K, V]) tryAdd(key K, value V) bool {
      	if m.find(key) != nil {
      		return false
      	}
      	m.insert(key, value)
      	return true
      }

      // remove leaves the removed entry its way back, which after takes.
      func (m *plyOrderedMap[K, V]) remove(key K) bool {
      	e := m.find(key)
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
      	if key != key {
      		m.nan = nil
      	} else {
      		delete(m.entries, key)
      	}
      	return true
      }

      func (m *plyOrderedMap[K, V]) clear() {
      	for e := m.first; e != nil; e = e.next {
      		e.removed = true
      		e.previous = nil
      	}
      	*m = plyOrderedMap[K, V]{}
      }

      // after is the entry behind one, which the walk may have removed meanwhile.
      func (m *plyOrderedMap[K, V]) after(e *plyEntry[K, V]) *plyEntry[K, V] {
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
