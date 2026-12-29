// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Polypiler.Library;

/// <summary>
/// The sorts of .NET (#3937), converted from <c>ArraySortHelper&lt;T&gt;</c> of its runtime: an introspective sort that is
/// not stable, so that elements a comparison calls equal end where .NET leaves them. The C# frontend imports this file
/// beside a source that sorts and lowers a method once per element type; every method is generic, so that a module
/// has none it does not use.
/// </summary>
internal static class Sorting {

  /// <summary>Sorts an array of integers.</summary>
  /// <typeparam name="T">The type of an element.</typeparam>
  /// <param name="keys">The array.</param>
  internal static void Array<T>(T[] keys) where T : IBinaryInteger<T> => Integers(keys, 0, keys.Length, 2 * (BitOperations.Log2((uint)keys.Length) + 1));

  /// <summary>Sorts a part of an array of integers.</summary>
  /// <typeparam name="T">The type of an element.</typeparam>
  /// <param name="keys">The array.</param>
  /// <param name="index">Where the part begins.</param>
  /// <param name="length">How many elements it has.</param>
  internal static void Part<T>(T[] keys, int index, int length) where T : IBinaryInteger<T> {
    if (index < 0)
      throw new ArgumentOutOfRangeException(nameof(index), "Non-negative number required.");

    if (length < 0)
      throw new ArgumentOutOfRangeException(nameof(length), "Non-negative number required.");

    if (keys.Length - index < length)
      throw new ArgumentException("Offset and length were out of bounds for the array or count is greater than the number of elements from index to the end of the source collection.");

    Integers(keys, index, index + length, 2 * (BitOperations.Log2((uint)length) + 1));
  }

  /// <summary>Sorts a list of integers.</summary>
  /// <typeparam name="T">The type of an element.</typeparam>
  /// <param name="list">The list.</param>
  internal static void List<T>(List<T> list) where T : IBinaryInteger<T> {
    var keys = list.ToArray();
    Integers(keys, 0, keys.Length, 2 * (BitOperations.Log2((uint)keys.Length) + 1));
    for (var i = 0; i < keys.Length; ++i)
      list[i] = keys[i];
  }

  /// <summary>Sorts an array by a comparison.</summary>
  /// <typeparam name="T">The type of an element.</typeparam>
  /// <param name="keys">The array.</param>
  /// <param name="comparison">The order of two elements.</param>
  internal static void ArrayBy<T>(T[] keys, Comparison<T> comparison) => Compared(keys, 0, keys.Length, 2 * (BitOperations.Log2((uint)keys.Length) + 1), comparison);

  /// <summary>Sorts a part of an array by a comparison.</summary>
  /// <typeparam name="T">The type of an element.</typeparam>
  /// <param name="keys">The array.</param>
  /// <param name="index">Where the part begins.</param>
  /// <param name="length">How many elements it has.</param>
  /// <param name="comparison">The order of two elements.</param>
  internal static void PartBy<T>(T[] keys, int index, int length, Comparison<T> comparison) {
    if (index < 0)
      throw new ArgumentOutOfRangeException(nameof(index), "Non-negative number required.");

    if (length < 0)
      throw new ArgumentOutOfRangeException(nameof(length), "Non-negative number required.");

    if (keys.Length - index < length)
      throw new ArgumentException("Offset and length were out of bounds for the array or count is greater than the number of elements from index to the end of the source collection.");

    Compared(keys, index, index + length, 2 * (BitOperations.Log2((uint)length) + 1), comparison);
  }

  /// <summary>Sorts a list by a comparison.</summary>
  /// <typeparam name="T">The type of an element.</typeparam>
  /// <param name="list">The list.</param>
  /// <param name="comparison">The order of two elements.</param>
  internal static void ListBy<T>(List<T> list, Comparison<T> comparison) {
    var keys = list.ToArray();
    Compared(keys, 0, keys.Length, 2 * (BitOperations.Log2((uint)keys.Length) + 1), comparison);
    for (var i = 0; i < keys.Length; ++i)
      list[i] = keys[i];
  }

  /// <summary>Sorts integers from <paramref name="low"/> to before <paramref name="high"/>; equal ones cannot be told apart, so any sort gives this order.</summary>
  private static void Integers<T>(T[] keys, int low, int high, int depth) where T : IBinaryInteger<T> {
    while (high - low > 16) {
      if (depth-- == 0) {
        IntegerHeap(keys, low, high - low);
        return;
      }

      var middle = low + (high - low - 1 >> 1);
      var last = high - 1;
      if (keys[low] > keys[middle])
        (keys[low], keys[middle]) = (keys[middle], keys[low]);
      if (keys[low] > keys[last])
        (keys[low], keys[last]) = (keys[last], keys[low]);
      if (keys[middle] > keys[last])
        (keys[middle], keys[last]) = (keys[last], keys[middle]);

      var pivot = keys[middle];
      var left = low;
      var right = last;
      while (left <= right) {
        while (keys[left] < pivot)
          ++left;
        while (pivot < keys[right])
          --right;
        if (left > right)
          break;

        (keys[left], keys[right]) = (keys[right], keys[left]);
        ++left;
        --right;
      }

      Integers(keys, left, high, depth);
      high = right + 1;
    }

    for (var i = low + 1; i < high; ++i) {
      var key = keys[i];
      var j = i - 1;
      while (j >= low && key < keys[j]) {
        keys[j + 1] = keys[j];
        --j;
      }

      keys[j + 1] = key;
    }
  }

  private static void IntegerHeap<T>(T[] keys, int low, int count) where T : IBinaryInteger<T> {
    for (var i = count >> 1; i >= 1; --i)
      IntegerSink(keys, low - 1, i, count);

    for (var i = count; i > 1; --i) {
      (keys[low], keys[low + i - 1]) = (keys[low + i - 1], keys[low]);
      IntegerSink(keys, low - 1, 1, i - 1);
    }
  }

  private static void IntegerSink<T>(T[] keys, int before, int i, int count) where T : IBinaryInteger<T> {
    var key = keys[before + i];
    while (i <= count >> 1) {
      var child = 2 * i;
      if (child < count && keys[before + child] < keys[before + child + 1])
        ++child;
      if (!(key < keys[before + child]))
        break;

      keys[before + i] = keys[before + child];
      i = child;
    }

    keys[before + i] = key;
  }

  /// <summary>Sorts from <paramref name="low"/> to before <paramref name="high"/> with the comparisons .NET makes, in its order.</summary>
  private static void Compared<T>(T[] keys, int low, int high, int depth, Comparison<T> comparison) {
    while (high - low > 16) {
      if (depth == 0) {
        ComparedHeap(keys, low, high - low, comparison);
        return;
      }

      --depth;
      var middle = Divide(keys, low, high - 1, comparison);
      Compared(keys, middle + 1, high, depth, comparison);
      high = middle;
    }

    // Two and three elements are ordered pair by pair, which leaves equal ones elsewhere than an insertion does.
    if (high - low == 2) {
      Order(keys, low, low + 1, comparison);
      return;
    }

    if (high - low == 3) {
      Order(keys, low, low + 1, comparison);
      Order(keys, low, low + 2, comparison);
      Order(keys, low + 1, low + 2, comparison);
      return;
    }

    for (var i = low + 1; i < high; ++i) {
      var key = keys[i];
      var j = i - 1;
      while (j >= low && comparison(key, keys[j]) < 0) {
        keys[j + 1] = keys[j];
        --j;
      }

      keys[j + 1] = key;
    }
  }

  private static void Order<T>(T[] keys, int i, int j, Comparison<T> comparison) {
    if (comparison(keys[i], keys[j]) > 0)
      (keys[i], keys[j]) = (keys[j], keys[i]);
  }

  /// <summary>Divides a part around the median of its first, middle and last element, and gives the place of that one.</summary>
  private static int Divide<T>(T[] keys, int low, int last, Comparison<T> comparison) {
    var middle = low + (last - low >> 1);
    Order(keys, low, middle, comparison);
    Order(keys, low, last, comparison);
    Order(keys, middle, last, comparison);

    var pivot = keys[middle];
    (keys[middle], keys[last - 1]) = (keys[last - 1], keys[middle]);
    var left = low;
    var right = last - 1;
    while (left < right) {
      do
        ++left;
      while (comparison(keys[left], pivot) < 0);

      do
        --right;
      while (comparison(pivot, keys[right]) < 0);

      if (left >= right)
        break;

      (keys[left], keys[right]) = (keys[right], keys[left]);
    }

    if (left != last - 1)
      (keys[left], keys[last - 1]) = (keys[last - 1], keys[left]);

    return left;
  }

  private static void ComparedHeap<T>(T[] keys, int low, int count, Comparison<T> comparison) {
    for (var i = count >> 1; i >= 1; --i)
      ComparedSink(keys, low - 1, i, count, comparison);

    for (var i = count; i > 1; --i) {
      (keys[low], keys[low + i - 1]) = (keys[low + i - 1], keys[low]);
      ComparedSink(keys, low - 1, 1, i - 1, comparison);
    }
  }

  private static void ComparedSink<T>(T[] keys, int before, int i, int count, Comparison<T> comparison) {
    var key = keys[before + i];
    while (i <= count >> 1) {
      var child = 2 * i;
      if (child < count && comparison(keys[before + child], keys[before + child + 1]) < 0)
        ++child;
      if (!(comparison(key, keys[before + child]) < 0))
        break;

      keys[before + i] = keys[before + child];
      i = child;
    }

    keys[before + i] = key;
  }

}
