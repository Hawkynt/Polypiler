namespace Polypiler.Core.Backends.Go;

/// <content>
/// The map in the order of .NET's slots (#4441), for a module that takes keys from a map it walks: a new key takes
/// the slot freed last. Its methods are those of <see cref="OrderedMap"/>.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the type of a map whose entries keep the order of .NET's slots.</summary>
  public const string SlotMap = "plySlotMap";

  /// <summary>The name of the type of a slot of <see cref="SlotMap"/>.</summary>
  public const string Slot = "plySlot";

  /// <summary>The text of a helper of maps in the order of slots, or <see langword="null"/> for another name.</summary>
  private static string? SlotText(string name) => name switch {
    Slot => """
      type plySlot[K comparable, V any] struct {
      	key   K
      	value V
      	freed bool
      }
      """,
    SlotMap => """
      // plySlotMap keeps its entries in the order of their slots, as .NET's dictionaries do: a new key
      // takes the slot freed last. A NaN, which no map of Go finds again, is one key.
      type plySlotMap[K comparable, V any] struct {
      	entries map[K]*plySlot[K, V]
      	nan     *plySlot[K, V]
      	slots   []*plySlot[K, V]
      	free    []*plySlot[K, V]
      	count   int
      }

      func (m *plySlotMap[K, V]) find(key K) *plySlot[K, V] {
      	if key != key {
      		return m.nan
      	}
      	return m.entries[key]
      }

      func (m *plySlotMap[K, V]) has(key K) bool {
      	return m.find(key) != nil
      }

      func (m *plySlotMap[K, V]) get(key K) V {
      	e := m.find(key)
      	if e == nil {
      		panic("key not found")
      	}
      	return e.value
      }

      func (m *plySlotMap[K, V]) lookup(key K) *V {
      	if e := m.find(key); e != nil {
      		value := e.value
      		return &value
      	}
      	return nil
      }

      func (m *plySlotMap[K, V]) value(key K) V {
      	if e := m.find(key); e != nil {
      		return e.value
      	}
      	var none V
      	return none
      }

      func (m *plySlotMap[K, V]) insert(key K, value V) {
      	var e *plySlot[K, V]
      	if last := len(m.free) - 1; last >= 0 {
      		e = m.free[last]
      		m.free = m.free[:last]
      	} else {
      		e = new(plySlot[K, V])
      		m.slots = append(m.slots, e)
      	}
      	*e = plySlot[K, V]{key: key, value: value}
      	m.count++
      	if key != key {
      		m.nan = e
      		return
      	}
      	if m.entries == nil {
      		m.entries = map[K]*plySlot[K, V]{}
      	}
      	m.entries[key] = e
      }

      func (m *plySlotMap[K, V]) put(key K, value V) {
      	if e := m.find(key); e != nil {
      		e.value = value
      		return
      	}
      	m.insert(key, value)
      }

      func (m *plySlotMap[K, V]) add(key K, value V) {
      	if m.find(key) != nil {
      		panic("duplicate key")
      	}
      	m.insert(key, value)
      }

      func (m *plySlotMap[K, V]) tryAdd(key K, value V) bool {
      	if m.find(key) != nil {
      		return false
      	}
      	m.insert(key, value)
      	return true
      }

      func (m *plySlotMap[K, V]) remove(key K) bool {
      	e := m.find(key)
      	if e == nil {
      		return false
      	}
      	*e = plySlot[K, V]{freed: true}
      	m.free = append(m.free, e)
      	m.count--
      	if key != key {
      		m.nan = nil
      	} else {
      		delete(m.entries, key)
      	}
      	return true
      }

      // clear forgets the freed slots as well; a loop that still walks the old ones finds them freed.
      func (m *plySlotMap[K, V]) clear() {
      	for _, e := range m.slots {
      		e.freed = true
      	}
      	*m = plySlotMap[K, V]{}
      }
      """,
    _ => null
  };

}
