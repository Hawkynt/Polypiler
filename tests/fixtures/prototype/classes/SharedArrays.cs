// Arrays the IR shares: an array field, an array assigned from an array, a null array and its test,
// and arrays returned from functions; a write through one reference is seen through every other.
// Written for this repository.
#nullable disable
using System.Collections.Generic;

namespace Polypiler.Fixtures.Prototype.Classes;

public sealed class Buffer {

  private readonly byte[] _data;

  private int[] _spare;

  public Buffer(int length) {
    this._data = new byte[length];
  }

  public byte[] Data() => this._data;

  public void Put(int index, byte value) {
    this._data[index] = value;
  }

  public bool HasSpare() => this._spare != null;

  public void Adopt(int[] spare) {
    this._spare = spare;
  }

  public int SpareSum() {
    var sum = 0;
    var spare = this._spare;
    for (var i = 0; i < spare.Length; ++i)
      sum += spare[i];

    return sum;
  }

}

public static class SharedArraysDemo {

  private static int[] Made(int count) {
    var made = new int[count];
    for (var i = 0; i < count; ++i)
      made[i] = i * 3;

    return made;
  }

  private static int[] Same(int[] values) => values;

  public static int Field(int index) {
    var buffer = new Buffer(4);
    buffer.Put(index, 7);
    var view = buffer.Data();
    view[0] = 9;
    return buffer.Data()[0] * 10 + buffer.Data()[index];
  }

  public static int Aliased(int count) {
    var first = Made(count);
    var second = first;
    second[0] = 5;
    var third = Same(first);
    third[1] = 6;
    return first[0] * 100 + first[1] * 10 + first.Length;
  }

  public static int NullTest(bool adopt) {
    var buffer = new Buffer(1);
    if (adopt)
      buffer.Adopt(Made(3));
    return buffer.HasSpare() ? buffer.SpareSum() : -1;
  }

  public static int NullRead() {
    int[] values = null;
    return values.Length;
  }

  public static int Returned(int count) {
    var made = Made(count);
    return made[count - 1] + made.Length;
  }

  public static int Rows(int count) {
    var rows = new List<int[]>();
    for (var i = 0; i < count; ++i)
      rows.Add(new[] { i, i * 2 });
    var picked = rows[count - 1];
    picked[0] = 7;
    var sum = 0;
    foreach (var row in rows)
      sum += row[0] + row[1];

    return sum * 10 + rows[count - 1][0];
  }

  public static int Sum(int[] values) {
    var alias = values;
    alias[0] = 1;
    var sum = 0;
    foreach (var value in values)
      sum += value;

    return sum;
  }

}
