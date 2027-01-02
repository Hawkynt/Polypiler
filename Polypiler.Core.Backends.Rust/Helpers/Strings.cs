using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Syntax;

namespace Polypiler.Core.Backends.Rust.Helpers;

/// <summary>
/// The string operations of the IR on the Rust representation of a string: a string is its UTF-16
/// code units, a <c>Vec&lt;u16&gt;</c> owned and a <c>&amp;[u16]</c> borrowed, so that length, index,
/// order and every search are by code unit as the IR defines them (<c>StringOperations</c>). Rust's
/// <c>str</c> is UTF-8 and holds no lone surrogate; these functions work on the representation, for
/// which the IR has no weaker operation to write them with. Each is Rust source in rustfmt's layout,
/// read into the syntax tree when a crate needs it, with the functions it calls.
/// </summary>
internal static partial class Strings {

  /// <summary>Every helper by name: its source, and the helpers it calls.</summary>
  private static readonly Dictionary<string, (string Source, string[] Calls)> _helpers = new(StringComparer.Ordinal) {
    ["ply_utf16"] = ("""
      fn ply_utf16(text: &str) -> Vec<u16> {
          text.encode_utf16().collect()
      }
      """, []),
    ["ply_position"] = ("""
      fn ply_position(position: i32, size: usize) -> usize {
          let position = usize::try_from(position).expect("IndexOutOfRange");
          if position > size {
              panic!("IndexOutOfRange");
          }
          position
      }
      """, []),
    ["ply_index_of"] = ("""
      fn ply_index_of(text: &[u16], needle: &[u16], from: i32) -> i32 {
          let mut start = ply_position(from, text.len());
          while start + needle.len() <= text.len() {
              if text[start..].starts_with(needle) {
                  return start as i32;
              }
              start += 1;
          }
          -1
      }
      """, ["ply_position"]),
    ["ply_last_index_of"] = ("""
      fn ply_last_index_of(text: &[u16], needle: &[u16], from: i32) -> i32 {
          let from = ply_position(from, text.len());
          if needle.len() > text.len() {
              return -1;
          }
          let mut start = from.min(text.len() - needle.len()) as i32;
          while start >= 0 {
              if text[start as usize..].starts_with(needle) {
                  return start;
              }
              start -= 1;
          }
          -1
      }
      """, ["ply_position"]),
    ["ply_replace"] = ("""
      fn ply_replace(text: &[u16], needle: &[u16], replacement: &[u16]) -> Vec<u16> {
          if needle.is_empty() {
              panic!("InvalidOperation");
          }
          let mut result = Vec::new();
          let mut start = 0;
          while start < text.len() {
              if text[start..].starts_with(needle) {
                  result.extend_from_slice(replacement);
                  start += needle.len();
              } else {
                  result.push(text[start]);
                  start += 1;
              }
          }
          result
      }
      """, []),
    ["ply_replace_first"] = ("""
      fn ply_replace_first(text: &[u16], needle: &[u16], replacement: &[u16]) -> Vec<u16> {
          let at = ply_index_of(text, needle, 0);
          if at < 0 {
              return text.to_vec();
          }
          let at = at as usize;
          [&text[..at], replacement, &text[at + needle.len()..]].concat()
      }
      """, ["ply_index_of"]),
    ["ply_split"] = ("""
      fn ply_split(text: &[u16], separator: &[u16], limit: i32) -> Vec<Vec<u16>> {
          let mut parts = Vec::new();
          if separator.is_empty() {
              for &unit in text {
                  parts.push(vec![unit]);
              }
          } else {
              let mut start = 0;
              let mut at = ply_index_of(text, separator, 0);
              while at >= 0 {
                  parts.push(text[start..at as usize].to_vec());
                  start = at as usize + separator.len();
                  at = ply_index_of(text, separator, start as i32);
              }
              parts.push(text[start..].to_vec());
          }
          if limit >= 0 {
              parts.truncate(limit as usize);
          }
          parts
      }
      """, ["ply_index_of"]),
    ["ply_trim"] = ("""
      fn ply_trim(text: &[u16], start: bool, end: bool, white: &[u16]) -> Vec<u16> {
          let mut first = 0;
          let mut last = text.len();
          while start && first < last && white.contains(&text[first]) {
              first += 1;
          }
          while end && last > first && white.contains(&text[last - 1]) {
              last -= 1;
          }
          text[first..last].to_vec()
      }
      """, []),
    ["ply_pad"] = ("""
      fn ply_pad(text: &[u16], length: i32, filler: &[u16], at_start: bool) -> Vec<u16> {
          let wanted = usize::try_from(length).unwrap_or(0);
          if wanted <= text.len() || filler.is_empty() {
              return text.to_vec();
          }
          let mut padding = Vec::new();
          while padding.len() < wanted - text.len() {
              padding.extend_from_slice(filler);
          }
          padding.truncate(wanted - text.len());
          if at_start {
              [&padding[..], text].concat()
          } else {
              [text, &padding[..]].concat()
          }
      }
      """, []),
    ["ply_enum_text"] = ("""
      fn ply_enum_text(bits: u64, digits: String, values: &[u64], names: &[&str], flags: bool) -> Vec<u16> {
          let mut index = 0;
          while index < values.len() {
              if values[index] == bits {
                  return ply_utf16(names[index]);
              }
              index += 1;
          }
          if !flags || bits == 0 {
              return ply_utf16(&digits);
          }
          let mut rest = bits;
          let mut found: Vec<&str> = Vec::new();
          let mut index = values.len();
          while index > 0 && rest != 0 {
              index -= 1;
              let flag = values[index];
              if flag != 0 && (rest & flag) == flag {
                  rest &= !flag;
                  found.push(names[index]);
              }
          }
          if rest != 0 {
              return ply_utf16(&digits);
          }
          found.reverse();
          ply_utf16(&found.join(", "))
      }
      """, ["ply_utf16"]),
    ["ply_enum_parse"] = ("""
      fn ply_enum_parse(
          text: &[u16],
          values: &[u64],
          names: &[&str],
          ignore_case: bool,
          low: i128,
          high: i128,
          white: &[u16],
      ) -> u64 {
          let text = ply_trim(text, true, false, white);
          if text.is_empty() {
              panic!("UnknownName");
          }
          let first = text[0];
          if first == 43 || first == 45 || (48..=57).contains(&first) {
              let mut end = text.len();
              while end > 0 && (text[end - 1] == 32 || (9..=13).contains(&text[end - 1])) {
                  end -= 1;
              }
              let mut index = if first == 43 || first == 45 { 1 } else { 0 };
              let mut valid = index < end;
              let mut number: i128 = 0;
              while valid && index < end {
                  if (48..=57).contains(&text[index]) {
                      number = (number * 10 + i128::from(text[index] - 48)).min(1 << 100);
                  } else {
                      valid = false;
                  }
                  index += 1;
              }
              if valid {
                  let value = if first == 45 { -number } else { number };
                  if value < low || value > high {
                      panic!("IntegerOverflow");
                  }
                  return value as u64;
              }
          }
          let mut bits = 0;
          let mut start = 0;
          while start <= text.len() {
              let mut end = start;
              while end < text.len() && text[end] != 44 {
                  end += 1;
              }
              let name = ply_trim(&text[start..end], true, true, white);
              let mut index = 0;
              while index < names.len() && !ply_same_name(names[index], &name, ignore_case) {
                  index += 1;
              }
              if index == names.len() {
                  panic!("UnknownName");
              }
              bits |= values[index];
              start = end + 1;
          }
          bits
      }
      """, ["ply_trim", "ply_same_name"]),
    ["ply_same_name"] = ("""
      fn ply_same_name(name: &str, text: &[u16], ignore_case: bool) -> bool {
          let name: Vec<u16> = ply_utf16(name);
          if name.len() != text.len() {
              return false;
          }
          let mut index = 0;
          while index < name.len() {
              if name[index] != text[index]
                  && !(ignore_case && ply_upper(name[index]) == ply_upper(text[index]))
              {
                  return false;
              }
              index += 1;
          }
          true
      }
      """, ["ply_utf16", "ply_upper"]),
    ["ply_list_index"] = ("""
      fn ply_list_index(index: i32, count: usize) -> usize {
          if index < 0 || index as usize >= count {
              panic!("ArgumentOutOfRange");
          }
          index as usize
      }
      """, []),
    ["ply_list_row"] = ("""
      fn ply_list_row<T>(list: &[T], index: i32) -> &T {
          &list[ply_list_index(index, list.len())]
      }
      """, ["ply_list_index"]),
    ["ply_list_row_mut"] = ("""
      fn ply_list_row_mut<T>(list: &mut [T], index: i32) -> &mut T {
          let at = ply_list_index(index, list.len());
          &mut list[at]
      }
      """, ["ply_list_index"]),
    ["ply_list_insert_index"] = ("""
      fn ply_list_insert_index(index: i32, count: usize) -> usize {
          if index < 0 || index as usize > count {
              panic!("ArgumentOutOfRange");
          }
          index as usize
      }
      """, []),
    ["ply_slot_freed"] = ("""
      fn ply_slot_freed<T>(slots: &[Result<T, u32>]) -> Option<usize> {
          let newest = slots.iter().filter_map(|slot| slot.as_ref().err()).max();
          slots
              .iter()
              .position(|slot| newest.is_some() && slot.as_ref().err() == newest)
      }
      """, []),
    ["ply_slot_insert"] = ("""
      fn ply_slot_insert<T>(slots: &mut Vec<Result<T, u32>>, entry: T) {
          match ply_slot_freed(slots) {
              Some(at) => slots[at] = Ok(entry),
              None => slots.push(Ok(entry)),
          }
      }
      """, ["ply_slot_freed"]),
    ["ply_slot_stamp"] = ("""
      fn ply_slot_stamp<T>(slots: &[Result<T, u32>]) -> u32 {
          slots
              .iter()
              .filter_map(|slot| slot.as_ref().err())
              .max()
              .map_or(0, |stamp| stamp + 1)
      }
      """, []),
    ["ply_map_find"] = ("""
      fn ply_map_find<K: PartialEq, V>(map: &[Result<(K, V), u32>], key: &K) -> Option<usize> {
          map.iter()
              .position(|slot| slot.as_ref().ok().map(|entry| &entry.0) == Some(key))
      }
      """, []),
    ["ply_map_get"] = ("""
      fn ply_map_get<K: PartialEq, V: Clone>(map: &[Result<(K, V), u32>], key: &K) -> Option<V> {
          ply_map_find(map, key)
              .and_then(|at| map[at].as_ref().ok())
              .map(|entry| entry.1.clone())
      }
      """, ["ply_map_find"]),
    ["ply_map_put"] = ("""
      fn ply_map_put<K: PartialEq, V>(map: &mut Vec<Result<(K, V), u32>>, key: K, value: V) {
          let found = ply_map_find(map, &key);
          match found {
              Some(at) => map[at] = Ok((key, value)),
              None => ply_slot_insert(map, (key, value)),
          }
      }
      """, ["ply_map_find", "ply_slot_insert"]),
    ["ply_map_add"] = ("""
      fn ply_map_add<K: PartialEq, V>(map: &mut Vec<Result<(K, V), u32>>, key: K, value: V) {
          if ply_map_find(map, &key).is_some() {
              panic!("DuplicateKey");
          }
          ply_slot_insert(map, (key, value));
      }
      """, ["ply_map_find", "ply_slot_insert"]),
    ["ply_map_try_add"] = ("""
      fn ply_map_try_add<K: PartialEq, V>(map: &mut Vec<Result<(K, V), u32>>, key: K, value: V) -> bool {
          if ply_map_find(map, &key).is_some() {
              return false;
          }
          ply_slot_insert(map, (key, value));
          true
      }
      """, ["ply_map_find", "ply_slot_insert"]),
    ["ply_map_remove"] = ("""
      fn ply_map_remove<K: PartialEq, V>(map: &mut [Result<(K, V), u32>], key: &K) -> bool {
          let found = ply_map_find(map, key);
          match found {
              Some(at) => {
                  let stamp = ply_slot_stamp(map);
                  map[at] = Err(stamp);
                  true
              }
              None => false,
          }
      }
      """, ["ply_map_find", "ply_slot_stamp"]),
    ["ply_map_delete"] = ("""
      fn ply_map_delete<K: PartialEq, V>(map: &mut Vec<Result<(K, V), u32>>, key: &K) -> bool {
          let found = ply_map_find(map, key);
          found.map(|at| map.remove(at)).is_some()
      }
      """, ["ply_map_find"]),
    ["ply_set_find"] = ("""
      fn ply_set_find<T: PartialEq>(set: &[Result<T, u32>], element: &T) -> Option<usize> {
          set.iter().position(|slot| slot.as_ref().ok() == Some(element))
      }
      """, []),
    ["ply_set_add"] = ("""
      fn ply_set_add<T: PartialEq>(set: &mut Vec<Result<T, u32>>, element: T) -> bool {
          if ply_set_find(set, &element).is_some() {
              return false;
          }
          ply_slot_insert(set, element);
          true
      }
      """, ["ply_set_find", "ply_slot_insert"]),
    ["ply_set_delete"] = ("""
      fn ply_set_delete<T: PartialEq>(set: &mut Vec<Result<T, u32>>, element: &T) -> bool {
          let found = ply_set_find(set, element);
          found.map(|at| set.remove(at)).is_some()
      }
      """, ["ply_set_find"]),
    ["ply_set_remove"] = ("""
      fn ply_set_remove<T: PartialEq>(set: &mut [Result<T, u32>], element: &T) -> bool {
          let found = ply_set_find(set, element);
          match found {
              Some(at) => {
                  let stamp = ply_slot_stamp(set);
                  set[at] = Err(stamp);
                  true
              }
              None => false,
          }
      }
      """, ["ply_set_find", "ply_slot_stamp"]),
    ["ply_error"] = ("""
      fn ply_error(class: usize, message: Vec<u16>, inner: Option<Rc<PlyError>>) -> Rc<PlyError> {
          Rc::new(PlyError {
              class,
              message,
              inner,
          })
      }
      """, []),
    ["ply_unwound"] = ("""
      fn ply_unwound(payload: Box<dyn std::any::Any + Send>) -> Rc<PlyError> {
          let text: String = match payload.downcast_ref::<&str>() {
              Some(text) => text.to_string(),
              None => payload.downcast_ref::<String>().cloned().unwrap_or_default(),
          };
          let kept: Option<(String, Rc<PlyError>)> = PLY_THROWN.with(|thrown| thrown.borrow_mut().take());
          if let Some(kept) = kept.filter(|kept| kept.0 == text) {
              return kept.1;
          }
          let name: &str = if text.starts_with("attempt to ") && text.ends_with(" with overflow") {
              "IntegerOverflow"
          } else if text == "attempt to divide by zero" || text == "attempt to calculate the remainder with a divisor of zero" {
              "DivideByZero"
          } else if text.starts_with("index out of bounds") || text.starts_with("range start index") || text.starts_with("range end index") || text.starts_with("slice index starts at") {
              "IndexOutOfRange"
          } else if text.starts_with("called `Option::unwrap()` on a `None` value") {
              "NullReference"
          } else {
              text.split(": ").next().unwrap_or_default()
          };
          for &(trap, class, message) in PLY_TRAPS.iter() {
              if trap == name {
                  return ply_error(class, ply_utf16(message), None);
              }
          }
          ply_error(0, ply_utf16(&text), None)
      }
      """, ["ply_error", "ply_utf16"]),
    ["ply_is"] = ("""
      fn ply_is(class: usize, target: usize) -> bool {
          let mut at = class;
          while at != target && at != PLY_ERROR_BASES[at] {
              at = PLY_ERROR_BASES[at];
          }
          at == target
      }
      """, []),
    ["ply_thrown"] = ("""
      fn ply_thrown(name: &str, error: Rc<PlyError>) -> ! {
          let mut text: String = name.to_string();
          text.push_str(": ");
          text.push_str(&String::from_utf16_lossy(&error.message));
          PLY_THROWN.with(|thrown| *thrown.borrow_mut() = Some((text.clone(), error)));
          panic!("{}", text)
      }
      """, []),
    ["ply_uncaught"] = ("""
      fn ply_uncaught(error: Rc<PlyError>) -> ! {
          ply_thrown(PLY_ERROR_NAMES[error.class], error)
      }
      """, ["ply_thrown"]),
    ["ply_unhandled"] = ("""
      fn ply_unhandled(error: &PlyError) -> ! {
          panic!("{}", PLY_ERROR_NAMES[error.class])
      }
      """, []),
    ["ply_with"] = ("""
      fn ply_with<T, R>(cell: &Mutex<T>, access: impl FnOnce(&mut T) -> R) -> R {
          let mut guard = cell.lock().unwrap_or_else(PoisonError::into_inner);
          access(&mut guard)
      }
      """, []),
    ["ply_value"] = ("""
      fn ply_value<T: Copy>(value: &Option<T>) -> T {
          value.expect("MissingValue")
      }
      """, []),
    ["ply_value_cloned"] = ("""
      fn ply_value_cloned<T: Clone>(value: &Option<T>) -> T {
          value.as_ref().expect("MissingValue").clone()
      }
      """, []),
    ["ply_non_null"] = ("""
      fn ply_non_null<T>(value: &Option<T>) -> &T {
          value.as_ref().expect("NullReference")
      }
      """, []),
    ["ply_non_null_mut"] = ("""
      fn ply_non_null_mut<T>(value: &mut Option<T>) -> &mut T {
          value.as_mut().expect("NullReference")
      }
      """, []),
    ["ply_cast"] = ("""
      fn ply_cast<T: ?Sized, U: ?Sized>(value: Option<Rc<T>>, cast: fn(Rc<T>) -> Option<Rc<U>>) -> Option<Rc<U>> {
          match value.map(cast) {
              Some(None) => panic!("InvalidCast"),
              cast => cast.flatten(),
          }
      }
      """, []),
    ["ply_same_value_f64"] = ("""
      fn ply_same_value_f64(a: f64, b: f64) -> bool {
          a == b || (a.is_nan() && b.is_nan())
      }
      """, []),
    ["ply_same_value_f32"] = ("""
      fn ply_same_value_f32(a: f32, b: f32) -> bool {
          a == b || (a.is_nan() && b.is_nan())
      }
      """, []),
    ["ply_compare_f64"] = ("""
      fn ply_compare_f64(a: f64, b: f64) -> i32 {
          if a < b {
              -1
          } else if a > b {
              1
          } else if a == b || (a.is_nan() && b.is_nan()) {
              0
          } else if a.is_nan() {
              -1
          } else {
              1
          }
      }
      """, []),
    ["ply_compare_f32"] = ("""
      fn ply_compare_f32(a: f32, b: f32) -> i32 {
          if a < b {
              -1
          } else if a > b {
              1
          } else if a == b || (a.is_nan() && b.is_nan()) {
              0
          } else if a.is_nan() {
              -1
          } else {
              1
          }
      }
      """, []),
    ["ply_view"] = ("""
      fn ply_view<T>(source: &[T], start: i32, length: i32) -> &[T] {
          if start < 0 || length < 0 || start as usize + length as usize > source.len() {
              panic!("ArgumentOutOfRange");
          }
          &source[start as usize..start as usize + length as usize]
      }
      """, []),
    ["ply_view_from"] = ("""
      fn ply_view_from<T>(source: &[T], start: i32) -> &[T] {
          if start < 0 || start as usize > source.len() {
              panic!("ArgumentOutOfRange");
          }
          &source[start as usize..]
      }
      """, []),
    // The host operations of JavaScript's Math.random, performance.now and Date.now (#2584), with the
    // standard library alone. The draw is SplitMix64 (Steele, Lea and Flood; the constants of Vigna's
    // public-domain splitmix64.c), its state the static PLY_RANDOM_STATE seeded once from the random
    // keys of RandomState; the monotonic clock counts from the Instant PLY_MONOTONIC_START takes on its
    // first reading. The emitter writes both statics (RustEmitter.HostValue).
    ["ply_random"] = ("""
      fn ply_random() -> f64 {
          let mut current = PLY_RANDOM_STATE.load(std::sync::atomic::Ordering::Relaxed);
          let mut next = ply_random_step(current);
          while let Err(actual) = PLY_RANDOM_STATE.compare_exchange_weak(current, next, std::sync::atomic::Ordering::Relaxed, std::sync::atomic::Ordering::Relaxed) {
              current = actual;
              next = ply_random_step(current);
          }
          let mut mixed = next;
          mixed = (mixed ^ (mixed >> 30)).wrapping_mul(0xbf58_476d_1ce4_e5b9);
          mixed = (mixed ^ (mixed >> 27)).wrapping_mul(0x94d0_49bb_1331_11eb);
          mixed ^= mixed >> 31;
          (mixed >> 11) as f64 / 9007199254740992.0
      }
      """, ["ply_random_step"]),
    ["ply_random_step"] = ("""
      fn ply_random_step(state: u64) -> u64 {
          let base = if state == 0 { ply_random_seed() } else { state };
          base.wrapping_add(0x9e37_79b9_7f4a_7c15)
      }
      """, ["ply_random_seed"]),
    ["ply_random_seed"] = ("""
      fn ply_random_seed() -> u64 {
          let keys = std::collections::hash_map::RandomState::new();
          std::hash::Hasher::finish(&std::hash::BuildHasher::build_hasher(&keys)) | 1
      }
      """, []),
    ["ply_monotonic_clock"] = ("""
      fn ply_monotonic_clock() -> i64 {
          let elapsed = PLY_MONOTONIC_START.get_or_init(std::time::Instant::now).elapsed();
          elapsed.as_secs() as i64 * 1_000_000_000 + i64::from(elapsed.subsec_nanos())
      }
      """, []),
    ["ply_wall_clock"] = ("""
      fn ply_wall_clock() -> i64 {
          match std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH) {
              Ok(after) => after.as_secs() as i64 * 1_000_000_000 + i64::from(after.subsec_nanos()),
              Err(before) => {
                  let span = before.duration();
                  -(span.as_secs() as i64 * 1_000_000_000 + i64::from(span.subsec_nanos()))
              }
          }
      }
      """, []),
    ["ply_write_bytes"] = ("""
      fn ply_write_bytes<T: std::io::Write>(stream: &mut T, text: &[u16]) {
          let mut bytes: Vec<u8> = Vec::with_capacity(text.len());
          for &unit in text {
              if unit > 255 {
                  panic!("codec can't encode a character above 255");
              }
              bytes.push(unit as u8);
          }
          stream.write_all(&bytes).expect("failed printing");
      }
      """, []),
    ["ply_view_mut"] = ("""
      fn ply_view_mut<T>(source: &mut [T], start: i32, length: i32) -> &mut [T] {
          if start < 0 || length < 0 || start as usize + length as usize > source.len() {
              panic!("ArgumentOutOfRange");
          }
          &mut source[start as usize..start as usize + length as usize]
      }
      """, []),
    ["ply_view_from_mut"] = ("""
      fn ply_view_from_mut<T>(source: &mut [T], start: i32) -> &mut [T] {
          if start < 0 || start as usize > source.len() {
              panic!("ArgumentOutOfRange");
          }
          &mut source[start as usize..]
      }
      """, []),
    ["ply_layout"] = ("""
      fn ply_layout(scientific: &str, negative: bool, ecma: bool, high: i32) -> Vec<u16> {
          let at = scientific.find('e').unwrap_or(scientific.len());
          let exponent: i32 = scientific[at + 1..].parse().unwrap_or(0);
          let digits = scientific[..at].replace('.', "");
          let k = digits.len() as i32;
          let n = exponent + 1;
          let mut text = String::new();
          if negative {
              text.push('-');
          }
          if (ecma && n <= 21 && n > -6) || (!ecma && exponent > -5 && exponent < high) {
              if k <= n {
                  text.push_str(&digits);
                  text.push_str(&"0".repeat((n - k) as usize));
              } else if n > 0 {
                  text.push_str(&digits[..n as usize]);
                  text.push('.');
                  text.push_str(&digits[n as usize..]);
              } else {
                  text.push_str("0.");
                  text.push_str(&"0".repeat(-n as usize));
                  text.push_str(&digits);
              }
          } else {
              text.push_str(&digits[..1]);
              if k > 1 {
                  text.push('.');
                  text.push_str(&digits[1..]);
              }
              let sign = if exponent < 0 { "-" } else { "+" };
              if ecma {
                  text.push_str(&format!("e{}{}", sign, exponent.abs()));
              } else {
                  text.push_str(&format!("E{}{:02}", sign, exponent.abs()));
              }
          }
          ply_utf16(&text)
      }
      """, ["ply_utf16"]),
    ["ply_format_f64"] = ("""
      fn ply_format_f64(x: f64, ecma: bool) -> Vec<u16> {
          if x.is_nan() {
              return ply_utf16("NaN");
          }
          if x.is_infinite() {
              return ply_utf16(if x < 0.0 { "-Infinity" } else { "Infinity" });
          }
          if x == 0.0 {
              return ply_utf16(if !ecma && x.is_sign_negative() { "-0" } else { "0" });
          }
          ply_layout(&format!("{:e}", x.abs()), x < 0.0, ecma, 17)
      }
      """, ["ply_utf16", "ply_layout"]),
    ["ply_format_f32"] = ("""
      fn ply_format_f32(x: f32) -> Vec<u16> {
          if x.is_nan() {
              return ply_utf16("NaN");
          }
          if x.is_infinite() {
              return ply_utf16(if x < 0.0 { "-Infinity" } else { "Infinity" });
          }
          if x == 0.0 {
              return ply_utf16(if x.is_sign_negative() { "-0" } else { "0" });
          }
          ply_layout(&ply_even_f32(x.abs()), x < 0.0, false, 9)
      }
      """, ["ply_utf16", "ply_layout", "ply_even_f32"]),
    ["ply_even_f32"] = ("""
      fn ply_even_f32(x: f32) -> String {
          let text = format!("{:e}", x);
          let at = text.find('e').unwrap_or(text.len());
          let last = text[..at].chars().last().unwrap_or('0');
          if !"13579".contains(last) {
              return text;
          }
          let exact = f64::from(x);
          let distance = (text.parse().unwrap_or(f64::NAN) - exact).abs();
          let mut step = 0;
          while step < 2 {
              let mut other = text[..at - 1].to_string();
              other.push(char::from(if step == 0 { last as u8 - 1 } else { last as u8 + 1 }));
              other.push_str(&text[at..]);
              let near: f64 = other.parse().unwrap_or(f64::NAN);
              if other.parse() == Ok(x) && (near - exact).abs() == distance {
                  return other;
              }
              step += 1;
          }
          text
      }
      """, []),
    ["ply_fixed"] = ("""
      fn ply_fixed(x: f64, digits: usize) -> Vec<u16> {
          if x.is_infinite() {
              return ply_utf16(if x < 0.0 { "-Infinity" } else { "Infinity" });
          }
          ply_utf16(&format!("{:.*}", digits, x))
      }
      """, ["ply_utf16"]),
    ["ply_fixed_ecma"] = ("""
      fn ply_fixed_ecma(x: f64, digits: usize) -> Vec<u16> {
          if x.is_nan() || x.abs() >= 1e21 {
              return ply_format_f64(x, true);
          }
          let exact = format!("{:.1074}", x.abs());
          let point = exact.find('.').unwrap_or(exact.len());
          let mut kept: Vec<u8> = exact[..point].bytes().chain(exact[point + 1..point + 1 + digits].bytes()).collect();
          if exact.as_bytes()[point + 1 + digits] >= b'5' {
              let mut index = kept.len();
              loop {
                  if index == 0 {
                      kept.insert(0, b'1');
                      break;
                  }
                  index -= 1;
                  if kept[index] == b'9' {
                      kept[index] = b'0';
                  } else {
                      kept[index] += 1;
                      break;
                  }
              }
          }
          let whole = kept.len() - digits;
          let mut text = String::from(if x < 0.0 { "-" } else { "" });
          text.push_str(std::str::from_utf8(&kept[..whole]).unwrap_or("0"));
          if digits > 0 {
              text.push('.');
              text.push_str(std::str::from_utf8(&kept[whole..]).unwrap_or(""));
          }
          ply_utf16(&text)
      }
      """, ["ply_utf16", "ply_format_f64"]),
    ["ply_signed_digits"] = ("""
      fn ply_signed_digits(value: i128, digits: usize) -> Vec<u16> {
          if value < 0 {
              ply_utf16(&format!("-{:0width$}", value.unsigned_abs(), width = digits))
          } else {
              ply_utf16(&format!("{:0width$}", value, width = digits))
          }
      }
      """, ["ply_utf16"]),
    ["ply_radix_digits"] = ("""
      fn ply_radix_digits(value: i128, radix: u32, digits: usize, upper: bool) -> Vec<u16> {
          let base = u128::from(radix);
          let mut magnitude = value.unsigned_abs();
          let mut text = Vec::new();
          loop {
              let digit = char::from_digit((magnitude % base) as u32, radix).unwrap_or('0');
              text.push((if upper { digit.to_ascii_uppercase() } else { digit }) as u16);
              magnitude /= base;
              if magnitude == 0 {
                  break;
              }
          }
          while text.len() < digits {
              text.push(u16::from(b'0'));
          }
          if value < 0 {
              text.push(u16::from(b'-'));
          }
          text.reverse();
          text
      }
      """, []),
    ["ply_parse_integer"] = ("""
      fn ply_parse_integer(text: &[u16], low: i128, high: i128) -> i128 {
          let mut start = 0;
          let mut end = text.len();
          while start < end && (text[start] == 32 || (9..=13).contains(&text[start])) {
              start += 1;
          }
          while end > start && (text[end - 1] == 32 || (9..=13).contains(&text[end - 1])) {
              end -= 1;
          }
          let negative = start < end && text[start] == 45;
          if start < end && (text[start] == 43 || text[start] == 45) {
              start += 1;
          }
          if start == end {
              panic!("InvalidFormat");
          }
          let mut number: i128 = 0;
          while start < end {
              if !(48..=57).contains(&text[start]) {
                  panic!("InvalidFormat");
              }
              number = (number * 10 + i128::from(text[start] - 48)).min(1 << 100);
              start += 1;
          }
          let value = if negative { -number } else { number };
          if value < low || value > high {
              panic!("IntegerOverflow");
          }
          value
      }
      """, []),
    ["ply_float_text"] = ("""
      fn ply_float_text(text: &[u16]) -> String {
          let mut index = 0;
          let mut end = text.len();
          while index < end && (text[index] == 32 || (9..=13).contains(&text[index])) {
              index += 1;
          }
          while end > index && (text[end - 1] == 32 || (9..=13).contains(&text[end - 1])) {
              end -= 1;
          }
          let mut result = String::new();
          if index < end && (text[index] == 43 || text[index] == 45) {
              result.push(char::from(text[index] as u8));
              index += 1;
          }
          let rest = String::from_utf16_lossy(&text[index..end]).to_ascii_lowercase();
          if rest == "infinity" {
              result.push_str("inf");
              return result;
          }
          if rest == "nan" {
              return rest;
          }
          let mut digits = 0;
          while index < end && ((48..=57).contains(&text[index]) || text[index] == 44) {
              if text[index] != 44 {
                  result.push(char::from(text[index] as u8));
                  digits += 1;
              }
              index += 1;
          }
          if index < end && text[index] == 46 {
              result.push('.');
              index += 1;
              while index < end && (48..=57).contains(&text[index]) {
                  result.push(char::from(text[index] as u8));
                  digits += 1;
                  index += 1;
              }
          }
          if digits == 0 {
              panic!("InvalidFormat");
          }
          if index < end && (text[index] == 101 || text[index] == 69) {
              result.push('e');
              index += 1;
              if index < end && (text[index] == 43 || text[index] == 45) {
                  result.push(char::from(text[index] as u8));
                  index += 1;
              }
              let first = index;
              while index < end && (48..=57).contains(&text[index]) {
                  result.push(char::from(text[index] as u8));
                  index += 1;
              }
              if index == first {
                  panic!("InvalidFormat");
              }
          }
          if index != end {
              panic!("InvalidFormat");
          }
          result
      }
      """, []),
    ["ply_parse_f64"] = ("""
      fn ply_parse_f64(text: &[u16]) -> f64 {
          ply_float_text(text).parse().unwrap_or(f64::NAN)
      }
      """, ["ply_float_text"]),
    ["ply_parse_f32"] = ("""
      fn ply_parse_f32(text: &[u16]) -> f32 {
          ply_float_text(text).parse().unwrap_or(f32::NAN)
      }
      """, ["ply_float_text"]),
    ["ply_ecma_space"] = ("""
      fn ply_ecma_space(unit: u16) -> bool {
          (9..=13).contains(&unit)
              || unit == 32
              || unit == 160
              || unit == 5760
              || (8192..=8202).contains(&unit)
              || unit == 8232
              || unit == 8233
              || unit == 8239
              || unit == 8287
              || unit == 12288
              || unit == 65279
      }
      """, []),
    ["ply_ecma_digit"] = ("""
      fn ply_ecma_digit(unit: u16) -> u32 {
          if (48..=57).contains(&unit) {
              u32::from(unit) - 48
          } else if (97..=122).contains(&unit) {
              u32::from(unit) - 87
          } else if (65..=90).contains(&unit) {
              u32::from(unit) - 55
          } else {
              99
          }
      }
      """, []),
    ["ply_parse_int_ecma"] = ("""
      fn ply_parse_int_ecma(text: &[u16], radix: i32) -> f64 {
          let mut at = 0;
          while at < text.len() && ply_ecma_space(text[at]) {
              at += 1;
          }
          let negative = at < text.len() && text[at] == 45;
          if at < text.len() && (text[at] == 43 || text[at] == 45) {
              at += 1;
          }
          let mut base = 10;
          let mut strip = true;
          if radix != 0 {
              if !(2..=36).contains(&radix) {
                  return f64::NAN;
              }
              base = radix as u32;
              strip = radix == 16;
          }
          if strip && at + 2 <= text.len() && text[at] == 48 && (text[at + 1] == 120 || text[at + 1] == 88) {
              at += 2;
              base = 16;
          }
          let first = at;
          while at < text.len() && ply_ecma_digit(text[at]) < base {
              at += 1;
          }
          if at == first {
              return f64::NAN;
          }
          let mut number = 0.0;
          if base == 10 {
              number = String::from_utf16_lossy(&text[first..at]).parse().unwrap_or(f64::NAN);
          } else if base.is_power_of_two() {
              let width = base.trailing_zeros();
              let mut bits: Vec<bool> = Vec::new();
              for unit in &text[first..at] {
                  let digit = ply_ecma_digit(*unit);
                  for bit in (0..width).rev() {
                      if !bits.is_empty() || (digit >> bit) & 1 == 1 {
                          bits.push((digit >> bit) & 1 == 1);
                      }
                  }
              }
              let kept = bits.len().min(53);
              let mut mantissa: u64 = 0;
              for bit in &bits[..kept] {
                  mantissa = mantissa * 2 + u64::from(*bit);
              }
              if bits.len() > 53 {
                  let sticky = bits[54..].iter().any(|bit| *bit);
                  if bits[53] && (sticky || mantissa & 1 == 1) {
                      mantissa += 1;
                  }
                  let shift = i32::try_from(bits.len() - 53).unwrap_or(i32::MAX).min(2000);
                  number = mantissa as f64 * 2.0f64.powi(shift);
              } else {
                  number = mantissa as f64;
              }
          } else {
              let mut index = first;
              while index < at && text[index] == 48 {
                  index += 1;
              }
              while index < at {
                  let mut part: u32 = 0;
                  let mut multiplier: u32 = 1;
                  while index < at && multiplier * base <= 119304647 {
                      part = part * base + ply_ecma_digit(text[index]);
                      multiplier *= base;
                      index += 1;
                  }
                  number = number * f64::from(multiplier) + f64::from(part);
              }
          }
          if negative { -number } else { number }
      }
      """, ["ply_ecma_space", "ply_ecma_digit"]),
    // StringToNumber of ECMA-262 (§7.1.4.1.1). Rust's parse takes every decimal literal of it, correctly rounded, and the
    // words inf, infinity and nan besides, which no text of digits, signs, points and exponents spells.
    ["ply_parse_number_ecma"] = ("""
      fn ply_parse_number_ecma(text: &[u16]) -> f64 {
          let blank = |unit: &&u16| ply_ecma_space(**unit);
          let start = text.iter().take_while(blank).count();
          let end = text.len() - text[start..].iter().rev().take_while(blank).count();
          let text = &text[start..end];
          if text.is_empty() {
              return 0.0;
          }
          if text.len() > 2 && text[0] == 48 {
              let radix = match text[1] {
                  66 | 98 => 2,
                  79 | 111 => 8,
                  88 | 120 => 16,
                  _ => 0,
              };
              if radix != 0 {
                  let digits = &text[2..];
                  let all = digits.iter().all(|unit| ply_ecma_digit(*unit) < radix as u32);
                  return if all { ply_parse_int_ecma(digits, radix) } else { f64::NAN };
              }
          }
          let text = String::from_utf16_lossy(text);
          let decimal = text.bytes().all(|unit| unit.is_ascii_digit() || "+-.eE".as_bytes().contains(&unit));
          if decimal || ["Infinity", "+Infinity", "-Infinity"].contains(&text.as_str()) {
              text.parse().unwrap_or(f64::NAN)
          } else {
              f64::NAN
          }
      }
      """, ["ply_ecma_space", "ply_ecma_digit", "ply_parse_int_ecma"]),
    ["ply_upper"] = ("""
      fn ply_upper(unit: u16) -> u16 {
          if (97..=122).contains(&unit) {
              unit - 32
          } else {
              unit
          }
      }
      """, []),
    ["ply_regex_test"] = ("""
      fn ply_regex_test(text: &[u16], ops: &[usize], ranges: &[u16]) -> bool {
          let count = ops.len() / 3;
          let mut current = vec![false; count];
          let mut next = vec![false; count];
          let mut stack = Vec::new();
          let mut pos = 0;
          while pos <= text.len() {
              if !current[0] {
                  current[0] = true;
                  stack.push(0);
              }
              let mut head = 0;
              while head < stack.len() {
                  let pc = stack[head];
                  head += 1;
                  let base = pc * 3;
                  let op = ops[base];
                  let a = ops[base + 1];
                  let b = ops[base + 2];
                  if op == 0 {
                      return true;
                  }
                  if ((op == 1 && pos == 0) || (op == 2 && pos == text.len())) && !current[pc + 1] {
                      current[pc + 1] = true;
                      stack.push(pc + 1);
                  } else if op == 4 && !current[a] {
                      current[a] = true;
                      stack.push(a);
                  } else if op == 5 {
                      if !current[a] {
                          current[a] = true;
                          stack.push(a);
                      }
                      if !current[b] {
                          current[b] = true;
                          stack.push(b);
                      }
                  }
              }
              stack.clear();
              if pos == text.len() {
                  return false;
              }
              let unit = text[pos];
              let mut pc = 0;
              while pc < count {
                  if current[pc] {
                      current[pc] = false;
                      let base = pc * 3;
                      if ops[base] == 3 {
                          let mut at = ops[base + 1] * 2;
                          let end = ops[base + 2] * 2;
                          while at < end {
                              if (ranges[at]..=ranges[at + 1]).contains(&unit) {
                                  next[pc + 1] = true;
                                  break;
                              }
                              at += 2;
                          }
                      }
                  }
                  pc += 1;
              }
              pc = 0;
              while pc < count {
                  if next[pc] {
                      current[pc] = true;
                      next[pc] = false;
                      stack.push(pc);
                  }
                  pc += 1;
              }
              pos += 1;
          }
          false
      }
      """, [])
  };

  /// <summary>The name of the table of the code units a white-space set holds, with the set's units.</summary>
  public static (string Name, IReadOnlyList<char> Units) Whitespace(Polypiler.Core.IR.WhitespaceSet set)
    => set == Polypiler.Core.IR.WhitespaceSet.Ecma
      ? ("PLY_WHITESPACE_ECMA", Polypiler.Core.IR.StringOperations.EcmaWhitespace)
      : ("PLY_WHITESPACE_DOTNET", Polypiler.Core.IR.StringOperations.DotNetWhitespace);

  /// <summary>The names of the helpers.</summary>
  public static IReadOnlyCollection<string> Names => _helpers.Keys;

  /// <summary>
  /// Whether a helper, or one it calls, can panic: it holds <c>panic!</c>, <c>expect</c> or
  /// <c>unwrap()</c>, which the trap policy <c>result</c> leaves no panic to. A name that is no helper
  /// cannot.
  /// </summary>
  /// <param name="name">The helper.</param>
  /// <param name="results">Whether the forms of the trap policy <c>result</c> are asked about (<see cref="ResultForms"/>).</param>
  /// <returns><see langword="true"/> when a call of it may panic.</returns>
  public static bool Panics(string name, bool results = false)
    => _helpers.ContainsKey(name) && (results ? _resultPanics : _panics).GetOrAdd(name, helper => With(helper, results).Any(function => RustSyntaxRewriter.DescendantsAndSelf(function).Any(node =>
      node is RsMacro { Name: "panic" } || node is RsMethodCall { Name: "expect" or "unwrap" })));

  /// <summary>Whether a helper panics, by name, as <see cref="Panics"/> found it.</summary>
  private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _panics = new(StringComparer.Ordinal);

  /// <summary>Whether a helper's form under the trap policy <c>result</c> panics, by name, as <see cref="Panics"/> found it.</summary>
  private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _resultPanics = new(StringComparer.Ordinal);

  /// <summary>A helper as its function, and every helper it calls, each once, the helper first.</summary>
  /// <param name="name">The helper.</param>
  /// <param name="results">Whether to take the forms of the trap policy <c>result</c> where a helper has one.</param>
  /// <returns>The functions.</returns>
  public static IReadOnlyList<RsFunction> With(string name, bool results = false) {
    (string Source, string[] Calls) Of(string helper) => results && _resultForms.TryGetValue(helper, out var form) ? (form.Source, form.Calls) : _helpers[helper];
    var names = new List<string>();
    void Add(string helper) {
      if (names.Contains(helper))
        return;

      names.Add(helper);
      foreach (var call in Of(helper).Calls)
        Add(call);
    }

    Add(name);
    return [.. names.Select(helper => (RsFunction)RustSyntaxReader.Read(Of(helper).Source.Replace("\r", "", StringComparison.Ordinal) + "\n").Items[0])];
  }

}
