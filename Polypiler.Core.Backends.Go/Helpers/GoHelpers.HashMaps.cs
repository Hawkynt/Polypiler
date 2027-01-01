using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The map in the order of the JVM's <c>HashMap</c> (#4578): the table itself, since the order is that of its
/// buckets, each a list of entries in the order they came. Written from the Java SE API specification of
/// <c>java.util.HashMap</c> and the model in <c>docs/reference/collections.md</c>. Its methods are those of
/// <see cref="OrderedMap"/>.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the type of a map in the order of the JVM's table.</summary>
  public const string HashMap = "plyHashMap";

  /// <summary>The name of the type of an entry of <see cref="HashMap"/>.</summary>
  public const string HashEntry = "plyHashEntry";

  /// <summary>The name of the function that makes a <see cref="HashMap"/> of a capacity.</summary>
  public const string NewHashMap = "plyNewHashMap";

  /// <summary>What a step of a loop behind a change of its map panics with.</summary>
  public const string CollectionModified = "collection modified";

  /// <summary>What a ninth key in one bucket of a large table panics with, which the JVM keeps in a tree.</summary>
  public const string UnsupportedOperation = "unsupported operation";

  /// <summary>The name of the function that gives Java's hash of a key: a string, a truth value or an integer.</summary>
  /// <param name="key">The type of the key.</param>
  /// <returns>The name.</returns>
  public static string HashOf(IrType key) => key.IsString ? "plyHashString" : key.Representation == IrType.Bool ? "plyHashBool" : "plyHash" + Title(key.Representation);

  /// <summary>The text of a helper of maps in the order of the JVM, or <see langword="null"/> for another name.</summary>
  private static string? HashMapText(string name) => name switch {
    "plyHashInt8" => """
      func plyHashInt8(key int8) uint32 {
      	return uint32(key)
      }
      """,
    "plyHashInt16" => """
      func plyHashInt16(key int16) uint32 {
      	return uint32(key)
      }
      """,
    "plyHashInt32" => """
      func plyHashInt32(key int32) uint32 {
      	return uint32(key)
      }
      """,
    "plyHashInt64" => """
      func plyHashInt64(key int64) uint32 {
      	return uint32(key ^ key>>32)
      }
      """,
    "plyHashBool" => """
      func plyHashBool(key bool) uint32 {
      	if key {
      		return 1231
      	}
      	return 1237
      }
      """,
    "plyHashString" => """
      // plyHashString is the hash of Java's String, over its UTF-16 code units.
      func plyHashString(key string) uint32 {
      	var hash uint32
      	for _, r := range key {
      		if r > 0xFFFF {
      			high, low := utf16.EncodeRune(r)
      			hash = 31*hash + uint32(high)
      			r = low
      		}
      		hash = 31*hash + uint32(r)
      	}
      	return hash
      }
      """,
    HashEntry => """
      type plyHashEntry[K comparable, V any] struct {
      	key   K
      	value V
      	hash  uint32
      	next  *plyHashEntry[K, V]
      }
      """,
    NewHashMap => """
      func plyNewHashMap[K comparable, V any](capacity int32, hash func(K) uint32) *plyHashMap[K, V] {
      	if capacity < 0 {
      		panic("argument out of range")
      	}
      	size := 1
      	for size < int(capacity) && size < 1<<30 {
      		size <<= 1
      	}
      	return &plyHashMap[K, V]{hash: hash, size: size}
      }
      """,
    HashMap => """
      // plyHashMap keeps its entries in the order of the JVM's HashMap: by bucket, in each in the order
      // they came. The table is made at the first insertion and doubles when it is three quarters full.
      type plyHashMap[K comparable, V any] struct {
      	hash    func(K) uint32
      	size    int
      	buckets []*plyHashEntry[K, V]
      	count   int
      	changes int
      }

      func (m *plyHashMap[K, V]) spread(key K) uint32 {
      	hash := m.hash(key)
      	return hash ^ hash>>16
      }

      func (m *plyHashMap[K, V]) search(key K, hash uint32) *plyHashEntry[K, V] {
      	if m.count == 0 {
      		return nil
      	}
      	e := m.buckets[int(hash)&(len(m.buckets)-1)]
      	for e != nil && (e.hash != hash || e.key != key) {
      		e = e.next
      	}
      	return e
      }

      func (m *plyHashMap[K, V]) find(key K) *plyHashEntry[K, V] {
      	return m.search(key, m.spread(key))
      }

      func (m *plyHashMap[K, V]) has(key K) bool {
      	return m.find(key) != nil
      }

      func (m *plyHashMap[K, V]) get(key K) V {
      	e := m.find(key)
      	if e == nil {
      		panic("key not found")
      	}
      	return e.value
      }

      func (m *plyHashMap[K, V]) lookup(key K) *V {
      	if e := m.find(key); e != nil {
      		value := e.value
      		return &value
      	}
      	return nil
      }

      func (m *plyHashMap[K, V]) value(key K) V {
      	if e := m.find(key); e != nil {
      		return e.value
      	}
      	var none V
      	return none
      }

      func (m *plyHashMap[K, V]) grow() {
      	size := len(m.buckets)
      	buckets := make([]*plyHashEntry[K, V], 2*size)
      	for i, e := range m.buckets {
      		low, high := &buckets[i], &buckets[i+size]
      		for ; e != nil; e = e.next {
      			if int(e.hash)&size == 0 {
      				*low = e
      				low = &e.next
      			} else {
      				*high = e
      				high = &e.next
      			}
      		}
      		*low, *high = nil, nil
      	}
      	m.buckets = buckets
      }

      func (m *plyHashMap[K, V]) insert(key K, value V, hash uint32) {
      	if m.buckets == nil {
      		m.buckets = make([]*plyHashEntry[K, V], m.size)
      	}
      	last, length := &m.buckets[int(hash)&(len(m.buckets)-1)], 0
      	for *last != nil {
      		last = &(*last).next
      		length++
      	}
      	if length >= 8 && len(m.buckets) >= 64 {
      		panic("unsupported operation")
      	}
      	*last = &plyHashEntry[K, V]{key: key, value: value, hash: hash}
      	m.count++
      	m.changes++
      	if length >= 8 {
      		m.grow()
      	}
      	if m.count > len(m.buckets)*3/4 {
      		m.grow()
      	}
      }

      func (m *plyHashMap[K, V]) put(key K, value V) {
      	hash := m.spread(key)
      	if e := m.search(key, hash); e != nil {
      		e.value = value
      		return
      	}
      	m.insert(key, value, hash)
      }

      func (m *plyHashMap[K, V]) add(key K, value V) {
      	if !m.tryAdd(key, value) {
      		panic("duplicate key")
      	}
      }

      func (m *plyHashMap[K, V]) tryAdd(key K, value V) bool {
      	hash := m.spread(key)
      	if m.search(key, hash) != nil {
      		return false
      	}
      	m.insert(key, value, hash)
      	return true
      }

      func (m *plyHashMap[K, V]) remove(key K) bool {
      	e := m.find(key)
      	if e == nil {
      		return false
      	}
      	link := &m.buckets[int(e.hash)&(len(m.buckets)-1)]
      	for *link != e {
      		link = &(*link).next
      	}
      	*link = e.next
      	m.count--
      	m.changes++
      	return true
      }

      // clear keeps the size of the table.
      func (m *plyHashMap[K, V]) clear() {
      	for i := range m.buckets {
      		m.buckets[i] = nil
      	}
      	m.count = 0
      	m.changes++
      }

      func (m *plyHashMap[K, V]) from(bucket int) *plyHashEntry[K, V] {
      	for ; bucket < len(m.buckets); bucket++ {
      		if e := m.buckets[bucket]; e != nil {
      			return e
      		}
      	}
      	return nil
      }

      func (m *plyHashMap[K, V]) first() *plyHashEntry[K, V] {
      	return m.from(0)
      }

      func (m *plyHashMap[K, V]) after(e *plyHashEntry[K, V]) *plyHashEntry[K, V] {
      	if e.next != nil {
      		return e.next
      	}
      	return m.from(int(e.hash)&(len(m.buckets)-1) + 1)
      }

      // next is after where nothing changed the keys since they were counted.
      func (m *plyHashMap[K, V]) next(e *plyHashEntry[K, V], changes int) *plyHashEntry[K, V] {
      	if m.changes != changes {
      		panic("collection modified")
      	}
      	return m.after(e)
      }
      """,
    _ => null
  };

}
