// A stand-in translation of algorithms/checksum/xorsum.js to the JVM, of the form the harness of
// polypiler-tooling cipher kat reaches a translation through: a static field that holds the
// registered algorithms, CreateInstance, Feed and Result, and members of the JavaScript names. The
// tests compile it to a jar. The methods take* check that the driver gives each recorded value as
// the declared type; answer chooses what Result gives. Written for the tests of the jvm target.
import java.math.BigInteger;
import java.util.ArrayList;
import java.util.Arrays;

public class xorsum {
  static int count = 2;
  static ArrayList<Object> oddities = new ArrayList<>(Arrays.asList(null, 7, new Odd(), new Named()));
  public static ArrayList<Algorithm> Algorithms = new ArrayList<>();
  static Object[] others = {null, new Unnamed()};

  static {
    Algorithms.add(new XorSumAlgorithm("XorSum-0", 0));
    Algorithms.add(new XorSumAlgorithm("XorSum-7", 7));
    Algorithms.add(new XorSumAlgorithm("XorSum-99", 99));
  }
}

class Odd {
  public int name = 1;
}

class Named {
  public String name(int index) {
    return "XorSum-0";
  }
}

class Unnamed {
  public String name() {
    return "XorSum-Method";
  }

  public XorSumInstance CreateInstance() {
    return new XorSumInstance(1);
  }
}

class Algorithm {
  public String name;

  public XorSumInstance CreateInstance(boolean isInverse) {
    throw new IllegalStateException("abstract");
  }
}

class XorSumAlgorithm extends Algorithm {
  public int seed;

  XorSumAlgorithm(String name, int seed) {
    this.name = name;
    this.seed = seed;
  }

  @Override
  public XorSumInstance CreateInstance(boolean isInverse) {
    return this.seed == 99 ? null : new XorSumInstance(this.seed);
  }
}

/** A view as the JVM backend writes one: the array, where it starts and how long it is. */
final class Span_B {
  public final byte[] array;
  public final int offset;
  public final int length;

  public Span_B(byte[] array, int offset, int length) {
    this.array = array;
    this.offset = offset;
    this.length = length;
  }
}

/** Lists of numbers as the JVM backend writes them (#3054): the factory keeps the array, toArray gives a copy. */
final class IntList {
  private final int[] items;

  private IntList(int[] items) {
    this.items = items;
  }

  /** No factory: it gives no list. */
  public static int of(int first, int second) {
    return first ^ second;
  }

  public static IntList of(int... items) {
    return new IntList(items);
  }

  public int get(int index) {
    return this.items[index];
  }

  public int[] toArray() {
    return this.items.clone();
  }
}

final class ByteList {
  private final byte[] items;

  private ByteList(byte[] items) {
    this.items = items;
  }

  public static ByteList of(byte... items) {
    return new ByteList(items);
  }

  public byte get(int index) {
    return this.items[index];
  }

  public byte[] toArray() {
    return this.items.clone();
  }
}

class InstanceBase {
  public ArrayList<Byte> inputBuffer = new ArrayList<>();

  public void Feed(byte[] data) {
    for (byte item : data)
      this.inputBuffer.add(item);
  }
}

class XorSumInstance extends InstanceBase {
  public int key;
  public double turns;
  public byte width;
  public boolean flag;
  public Integer limit;
  public final int fixed = 0;
  private int seed;
  private int hidden;
  private byte[] _mask;
  private String kind = "bytes";

  XorSumInstance(int seed) {
    this.seed = seed;
  }

  static void check(boolean arrived) {
    if (!arrived)
      throw new IllegalArgumentException("a value has not arrived");
  }

  public void setKey(int key) {
    this.key = key & 0xFF;
  }

  public void mask(byte[] value) {
    this._mask = value;
  }

  public byte[] mask() {
    return this._mask;
  }

  public void Explode() {
    throw new RuntimeException("boom\nof two lines");
  }

  public void answer(String kind) {
    this.kind = kind;
  }

  public int recurse(int depth) {
    return this.recurse(depth + 1) + 1;
  }

  public void takeNumbers(int whole, float fraction, boolean flag, String text, long big, BigInteger wide, byte[] nothing) {
    check(fraction == 1.5f && flag && text.equals("a\"\\\n\u00e9") && big == -1 && wide.toString().equals("-340282366920938463463374607431768211456") && nothing == null);
    this.key ^= whole;
  }

  public void takeReals(double[] reals) {
    check(Double.isNaN(reals[0]) && reals[1] == Double.NEGATIVE_INFINITY && 1 / reals[2] < 0 && reals[3] == 0.5);
  }

  public void takeBoxes(Integer whole, Double real, Boolean flag, Integer none) {
    check(real == 2.0 && flag && none == null);
    this.key ^= whole;
  }

  public void takeSequences(byte[] data, int[] words, char[] units, int[][] rows, Span_B window) {
    check(window.length == 2 && rows[1].length == 0);
    this.key ^= data[0] ^ words[0] ^ units[0] ^ rows[0][0] ^ window.array[window.offset + 1];
  }

  public void takeLists(ArrayList<Byte> bytes, ArrayList<Integer> words, ArrayList<Double> reals, ArrayList<byte[]> rows) {
    this.key ^= bytes.get(0) ^ words.get(0) ^ (int)(double)reals.get(0) ^ rows.get(0)[0];
  }

  public void takeNested(ArrayList<ArrayList<Integer>> rows) {
    this.key ^= rows.get(1).get(0);
  }

  public void takeNumberLists(ByteList bytes, IntList words) {
    this.key ^= bytes.get(0) ^ words.get(1);
  }

  public void takeNestedNumberLists(ArrayList<IntList> rows, ArrayList<ByteList> bytes) {
    this.key ^= rows.get(1).get(0) ^ bytes.get(0).get(0);
  }

  public void takeMixed(ArrayList<Object> items) {
    this.key ^= (Integer)items.get(0) ^ ((String)items.get(1)).length();
  }

  public void takeAnything(Object number, Object big, Object flag, Object text, Object data, Object typed) {
    check((Double)number == 6 && ((BigInteger)big).intValue() == 7 && (Boolean)flag && text.equals("t"));
    this.key ^= ((byte[])data)[0] ^ ((int[])typed)[0];
  }

  public void takeNever(ArrayList<Object> items) {
    throw new ClassCastException("no box is right");
  }

  public void takeByte(byte value) {
    this.key ^= value & 0xFF;
  }

  public void takeShort(short value) {
    this.key ^= value & 0xFF;
  }

  public void takeChar(char value) {
    this.key ^= value & 0xFF;
  }

  public void takeInt(int value) {
    this.key ^= value & 0xFF;
  }

  public void takeLong(long value) {
    this.key ^= (int)value & 0xFF;
  }

  public void takeReal(double value) {
    this.key ^= (int)value;
  }

  public void takeError(RuntimeException value) {
    throw value;
  }

  public void takeCipher(XorSumInstance cipher) {
    this.key ^= cipher.key;
  }

  public void takeAlgorithm(XorSumAlgorithm algorithm) {
    this.key ^= algorithm.seed;
  }

  public Object Result() {
    int sum = this.seed ^ this.key ^ (int)this.turns ^ this.width ^ this.hidden;
    if (this.flag)
      sum ^= 1;
    if (this.limit != null)
      sum ^= this.limit;
    if (this._mask != null)
      sum ^= this._mask[0];
    for (byte item : this.inputBuffer)
      sum = (sum ^ item) & 0xFF;
    switch (this.kind) {
      case "none": return null;
      case "empty": return new byte[0];
      case "longer": return new byte[] {(byte)sum, 0};
      case "ints": return new int[] {sum};
      case "chars": return new char[] {(char)sum};
      case "list": return new ArrayList<>(Arrays.asList((double)sum));
      case "byte list": return new ArrayList<>(Arrays.asList((byte)sum));
      case "number list": return IntList.of(new int[] {sum});
      case "number byte list": return ByteList.of((byte)sum);
      case "view": return new Span_B(new byte[] {9, (byte)sum, 9}, 1, 1);
      case "number": return sum;
      case "hole": return new ArrayList<>(Arrays.asList((Object)null));
      case "text": return new String[] {"a"};
      case "too big": return new int[] {256};
      case "negative": return new int[] {-1};
      case "fraction": return new double[] {0.5};
      case "nan": return new double[] {Double.NaN};
      default: return new byte[] {(byte)sum};
    }
  }
}
