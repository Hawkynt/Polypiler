// An instance with a method per kind of value, as the JavaScript frontend writes one for a parameter
// of several types (#2744). Each method notes its number and what it was given, Result gives the notes:
// a vector of jvm-overloads passes only where the driver called the method of the recorded kind.
import java.math.BigInteger;
import java.util.ArrayList;
import java.util.List;

class overloads {
  static List<Object> Algorithms = List.of(new OverloadAlgorithm());
}

class OverloadAlgorithm {
  public String name = "Overloads";

  public OverloadInstance CreateInstance(boolean isInverse) {
    return new OverloadInstance();
  }
}

class OverloadBase {
  final ArrayList<Byte> notes = new ArrayList<>();

  void note(int... values) {
    for (int value : values)
      this.notes.add((byte)value);
  }

  public void Feed(byte[] data) {
    this.notes.addAll(new ArrayList<>(bytes(data)));
  }

  static List<Byte> bytes(byte[] data) {
    ArrayList<Byte> list = new ArrayList<>();
    for (byte item : data)
      list.add(item);
    return list;
  }

  public void inherited(double value) {
    this.note(0x10, (int)value);
  }
}

class OverloadInstance extends OverloadBase {
  public void Feed(String text) {
    this.note(0x20, text.length());
  }

  @Override
  public void inherited(double value) {
    this.note(0x11, (int)value);
  }

  public void kind(String text) {
    this.note(1, text.length());
  }

  public void kind(boolean flag) {
    this.note(2, flag ? 1 : 0);
  }

  public void kind(double value) {
    this.note(3, (int)value);
  }

  public void kind(int[] values) {
    this.note(4, values.length);
  }

  public void kind(OverloadInstance other) {
    this.note(5, other == null ? 0 : 1);
  }

  public void big(BigInteger value) {
    this.note(6, value.intValue());
  }

  public void big(String text) {
    this.note(7, text.length());
  }

  public void any(Object value) {
    this.note(8);
  }

  public void any(byte[] data) {
    this.note(9, data[0]);
  }

  public void list(ArrayList<Integer> values) {
    this.note(10, values.get(0));
  }

  public void list(boolean flag) {
    this.note(11);
  }

  public void view(Span_B window) {
    this.note(12, window.array[window.offset]);
  }

  public void view(String text) {
    this.note(13);
  }

  public void second(int number, byte[] data) {
    this.note(14, number, data[0]);
  }

  public void second(int number, String text) {
    this.note(15, number, text.length());
  }

  public void nothing(int value) {
    this.note(16);
  }

  public void nothing(String text) {
    this.note(17, text == null ? 0 : 1);
  }

  public void text(String text) {
    this.note(18, text.length());
  }

  public byte[] Result() {
    byte[] data = new byte[this.notes.size()];
    for (int i = 0; i < data.length; ++i)
      data[i] = this.notes.get(i);
    return data;
  }
}
