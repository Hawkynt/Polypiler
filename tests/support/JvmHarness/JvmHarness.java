import java.io.BufferedReader;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.PrintStream;
import java.lang.invoke.MethodHandle;
import java.lang.invoke.MethodHandles;
import java.lang.reflect.Array;
import java.lang.reflect.Method;
import java.lang.reflect.Modifier;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HexFormat;

// The harness of the JVM oracle (#843): it loads a fixture class from the class path, invokes one
// static method once per input image and prints one line per call, the output image in lower-case
// hexadecimal or `!raw <binary class name> <simple names of the class and its bases> <message>` when a
// Throwable escaped (the oracle maps it to its trap class).
//
//   JvmHarness describe <export>
//     prints the parameters and the result as image types: `<name> in <type> ... -> <result>`;
//     exit 3 with `unsupported <index> <descriptor>` on standard error for a method it cannot invoke.
//   JvmHarness call <export> <parameter>... -> <result>
//     a parameter is `<in|inout>:<image type>`, an array may be `opt<seq<T>>` to pass null;
//     reads one hexadecimal input image per line of standard input.
//   JvmHarness load <binary class name>
//     loads and links the class without initialising it, which verifies it; prints `accepted`, or
//     exit 4 with `rejected <error class> <message>` on standard error.
//
// An export is `<binary class name>.<method>`, with overloads followed by the JVM descriptor:
// `fixtures.Adler32.compute([B)I`. Exit 2 is a protocol error, exit 3 an unsupported method. Only the
// method runs in the call; everything else is the harness. Values are the value images of the
// verification library: little-endian integers, IEEE bit patterns, `bool` as one byte, `seq<T>` as a
// u32 count and the elements, `opt<T>` as a presence byte. The JVM's own order is big-endian; the
// harness converts.
public final class JvmHarness {

  private static final class ProtocolException extends RuntimeException {
    private static final long serialVersionUID = 1L;
    ProtocolException(String message) { super(message); }
  }

  private static final class UnsupportedException extends RuntimeException {
    private static final long serialVersionUID = 1L;
    UnsupportedException(String index, String descriptor) { super("unsupported " + index + " " + descriptor); }
  }

  private record Parameter(boolean inOut, boolean optional, String type) {
    String spell() { return (this.inOut ? "inout " : "") + (this.optional ? "opt<" + this.type + ">" : this.type); }
  }

  private JvmHarness() { }

  public static void main(String[] args) {
    var out = new PrintStream(new java.io.FileOutputStream(java.io.FileDescriptor.out), true, StandardCharsets.UTF_8);
    var err = new PrintStream(new java.io.FileOutputStream(java.io.FileDescriptor.err), true, StandardCharsets.UTF_8);
    try {
      if (args.length == 2 && args[0].equals("describe")) {
        out.print(describe(find(args[1])) + "\n");
        System.exit(0);
      }
      if (args.length >= 4 && args[0].equals("call")) {
        out.print(call(find(args[1]), java.util.Arrays.copyOfRange(args, 2, args.length)));
        out.flush();
        System.exit(0);
      }
      if (args.length == 2 && args[0].equals("load")) {
        System.exit(load(args[1], out, err));
      }
      throw new ProtocolException("usage: JvmHarness describe <export> | call <export> <parameter>... -> <result> | load <class>");
    } catch (UnsupportedException exception) {
      err.print(exception.getMessage() + "\n");
      err.flush();
      System.exit(3);
    } catch (ProtocolException exception) {
      err.print(exception.getMessage() + "\n");
      err.flush();
      System.exit(2);
    }
  }

  /** Loads and links a class: reflecting over its methods links it, and linking verifies it. */
  private static int load(String name, PrintStream out, PrintStream err) {
    try {
      var type = Class.forName(name, false, JvmHarness.class.getClassLoader());
      type.getDeclaredMethods();
    } catch (ClassNotFoundException exception) {
      throw new ProtocolException("the class path has no class '" + name + "'");
    } catch (LinkageError error) {
      // The first line of the message: HotSpot appends the frame and the bytecode on further lines.
      err.print("rejected " + error.getClass().getName() + " " + String.valueOf(error.getMessage()).lines().findFirst().orElse("").strip() + "\n");
      err.flush();
      return 4;
    }
    out.print("accepted\n");
    return 0;
  }

  /** The method of an export. */
  private static Method find(String export) {
    var open = export.indexOf('(');
    var head = open < 0 ? export : export.substring(0, open);
    var descriptor = open < 0 ? null : export.substring(open);
    var dot = head.lastIndexOf('.');
    if (dot <= 0 || dot == head.length() - 1)
      throw new ProtocolException("the export '" + export + "' is not <class>.<method>");

    var className = head.substring(0, dot);
    var name = head.substring(dot + 1);
    Class<?> type;
    try {
      type = Class.forName(className, false, JvmHarness.class.getClassLoader());
    } catch (ClassNotFoundException exception) {
      throw new ProtocolException("the class path has no class '" + className + "'");
    }

    var candidates = new ArrayList<Method>();
    for (var method : type.getDeclaredMethods())
      if (method.getName().equals(name) && !method.isSynthetic() && (descriptor == null || descriptor.equals(descriptor(method))))
        candidates.add(method);
    if (candidates.isEmpty())
      throw new ProtocolException("the class '" + className + "' has no method '" + name + (descriptor == null ? "" : descriptor) + "'");
    if (candidates.size() > 1)
      throw new ProtocolException("'" + name + "' is overloaded; append the descriptor: " + name + "(<parameters>)<result>");
    return candidates.get(0);
  }

  private static String descriptor(Method method) {
    var text = new StringBuilder("(");
    for (var parameter : method.getParameterTypes())
      text.append(descriptor(parameter));
    return text.append(')').append(descriptor(method.getReturnType())).toString();
  }

  private static String descriptor(Class<?> type) {
    if (type.isArray())
      return "[" + descriptor(type.getComponentType());
    if (type == boolean.class) return "Z";
    if (type == byte.class) return "B";
    if (type == char.class) return "C";
    if (type == short.class) return "S";
    if (type == int.class) return "I";
    if (type == long.class) return "J";
    if (type == float.class) return "F";
    if (type == double.class) return "D";
    if (type == void.class) return "V";
    return "L" + type.getName().replace('.', '/') + ";";
  }

  private static String scalar(Class<?> type) {
    if (type == boolean.class) return "bool";
    if (type == byte.class) return "i8";
    if (type == char.class) return "char16";
    if (type == short.class) return "i16";
    if (type == int.class) return "i32";
    if (type == long.class) return "i64";
    if (type == float.class) return "f32";
    if (type == double.class) return "f64";
    return null;
  }

  /** The image type of a parameter or result type, or why the harness cannot pass it. */
  private static String imageType(Class<?> type, String index) {
    var scalar = scalar(type);
    if (scalar != null)
      return scalar;
    if (type.isArray() && scalar(type.getComponentType()) != null)
      return "seq<" + scalar(type.getComponentType()) + ">";
    throw new UnsupportedException(index, descriptor(type));
  }

  /** The method's parameters and result as image types, refusing what the harness cannot invoke. */
  private static String describe(Method method) {
    if (!Modifier.isStatic(method.getModifiers()))
      throw new UnsupportedException("this", descriptor(method.getDeclaringClass()));
    if (method.getTypeParameters().length > 0)
      throw new UnsupportedException("generic", method.getTypeParameters()[0].getName());

    var text = new StringBuilder();
    var parameters = method.getParameterTypes();
    for (var index = 0; index < parameters.length; ++index)
      text.append('p').append(index).append(" in ").append(imageType(parameters[index], Integer.toString(index))).append(' ');
    text.append("-> ").append(method.getReturnType() == void.class ? "void" : imageType(method.getReturnType(), "result"));
    return text.toString();
  }

  private static Parameter parse(String token) {
    var colon = token.indexOf(':');
    if (colon < 0)
      throw new ProtocolException("the parameter '" + token + "' is not <in|inout>:<type>");

    var mode = token.substring(0, colon);
    if (!mode.equals("in") && !mode.equals("inout"))
      throw new ProtocolException("the mode of '" + token + "' is neither in nor inout");

    var type = token.substring(colon + 1);
    var optional = type.startsWith("opt<seq<") && type.endsWith(">>");
    return new Parameter(mode.equals("inout"), optional, optional ? type.substring(4, type.length() - 1) : type);
  }

  /** Invokes the method once per input line; returns the output lines. */
  private static String call(Method method, String[] signature) {
    var described = describe(method).split(" ");
    var arrow = java.util.Arrays.asList(signature).indexOf("->");
    if (arrow < 0 || arrow != signature.length - 2)
      throw new ProtocolException("the signature must end in '-> <result>'");

    var parameters = new Parameter[arrow];
    for (var index = 0; index < arrow; ++index)
      parameters[index] = parse(signature[index]);
    var declared = method.getParameterTypes();
    if (parameters.length != declared.length)
      throw new ProtocolException("the signature has " + parameters.length + " parameter(s), the method " + declared.length);
    for (var index = 0; index < declared.length; ++index) {
      var expected = described[index * 3 + 2];
      if (!parameters[index].type().equals(expected))
        throw new ProtocolException("parameter " + index + " is " + parameters[index].spell() + " in the signature, but the method takes " + expected);
      if (parameters[index].inOut() && !declared[index].isArray())
        throw new ProtocolException("parameter " + index + " is a scalar and cannot be inout");
    }

    var result = signature[signature.length - 1];
    if (!result.equals(described[described.length - 1]))
      throw new ProtocolException("the result is " + result + " in the signature, but the method returns " + described[described.length - 1]);

    MethodHandle handle;
    try {
      method.setAccessible(true);
      handle = MethodHandles.lookup().unreflect(method);
    } catch (IllegalAccessException | RuntimeException exception) {
      throw new ProtocolException("the harness cannot reach '" + method + "': " + exception.getMessage());
    }

    var output = new StringBuilder();
    var input = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.US_ASCII));
    try {
      String line;
      // One line per call; the empty line is the image of a call without arguments.
      while ((line = input.readLine()) != null) {
        byte[] image;
        try {
          image = HexFormat.of().parseHex(line);
        } catch (IllegalArgumentException exception) {
          throw new ProtocolException("'" + line + "' is not a hexadecimal image");
        }
        output.append(invoke(handle, declared, parameters, result, image)).append('\n');
      }
    } catch (IOException exception) {
      throw new ProtocolException("standard input cannot be read: " + exception.getMessage());
    }
    return output.toString();
  }

  /** One call: decodes the arguments into fresh arrays, invokes, encodes the result and the inout arrays. */
  private static String invoke(MethodHandle handle, Class<?>[] declared, Parameter[] parameters, String result, byte[] image) {
    var reader = new Reader(image);
    var arguments = new Object[parameters.length];
    for (var index = 0; index < parameters.length; ++index) {
      var parameter = parameters[index];
      if (parameter.optional() && reader.bool("presence") == false)
        continue;
      arguments[index] = declared[index].isArray() ? reader.array(declared[index].getComponentType()) : reader.scalar(declared[index]);
    }
    if (!reader.atEnd())
      throw new ProtocolException("the input image has " + reader.remaining() + " byte(s) more than the signature takes");

    Object returned;
    try {
      returned = handle.invokeWithArguments(arguments);
    } catch (Throwable thrown) {
      return raw(thrown);
    }

    var writer = new Writer();
    if (result.startsWith("seq<"))
      writer.array(returned);
    else if (!result.equals("void"))
      writer.value(returned);
    for (var index = 0; index < parameters.length; ++index) {
      if (!parameters[index].inOut())
        continue;
      if (parameters[index].optional()) {
        writer.write(arguments[index] == null ? 0 : 1);
        if (arguments[index] == null)
          continue;
      }
      writer.array(arguments[index]);
    }
    return HexFormat.of().formatHex(writer.bytes());
  }

  /** The line of an escaped Throwable: its binary name, the simple names of it and its bases, its message in hexadecimal or `-`. */
  private static String raw(Throwable thrown) {
    var hierarchy = new StringBuilder();
    for (Class<?> type = thrown.getClass(); type != null && type != Object.class; type = type.getSuperclass())
      hierarchy.append(hierarchy.length() == 0 ? "" : ",").append(type.getSimpleName());
    var message = thrown.getMessage();
    return "!raw " + thrown.getClass().getName() + " " + hierarchy + " "
      + (message == null ? "-" : HexFormat.of().formatHex(message.getBytes(StandardCharsets.UTF_8)));
  }

  /** Writes values little-endian. */
  private static final class Writer {

    private final ByteArrayOutputStream _stream = new ByteArrayOutputStream();

    void write(int value) { this._stream.write(value); }

    private void little(long value, int bytes) {
      for (var index = 0; index < bytes; ++index)
        this._stream.write((int) (value >>> (8 * index)) & 0xFF);
    }

    void value(Object value) {
      if (value instanceof Boolean flag) this.write(flag ? 1 : 0);
      else if (value instanceof Byte number) this.write(number & 0xFF);
      else if (value instanceof Character number) this.little(number, 2);
      else if (value instanceof Short number) this.little(number, 2);
      else if (value instanceof Integer number) this.little(number, 4);
      else if (value instanceof Long number) this.little(number, 8);
      else if (value instanceof Float number) this.little(Float.floatToRawIntBits(number), 4);
      else if (value instanceof Double number) this.little(Double.doubleToRawLongBits(number), 8);
      else throw new ProtocolException("the method returned " + (value == null ? "null" : value.getClass().getName()) + ", which has no image");
    }

    void array(Object array) {
      if (array == null)
        throw new ProtocolException("the method returned null, which has no seq image");
      var length = Array.getLength(array);
      this.little(length, 4);
      for (var index = 0; index < length; ++index)
        this.value(Array.get(array, index));
    }

    byte[] bytes() { return this._stream.toByteArray(); }

  }

  /** Reads the values of an input image in order. */
  private static final class Reader {

    private final byte[] _image;
    private int _position;

    Reader(byte[] image) { this._image = image; }

    boolean atEnd() { return this._position == this._image.length; }

    int remaining() { return this._image.length - this._position; }

    private long take(int count) {
      if (this.remaining() < count)
        throw new ProtocolException("the input image ends " + (count - this.remaining()) + " byte(s) early");
      long value = 0;
      for (var index = 0; index < count; ++index)
        value |= (long) (this._image[this._position + index] & 0xFF) << (8 * index);
      this._position += count;
      return value;
    }

    boolean bool(String what) {
      var value = (int) this.take(1);
      if (value > 1)
        throw new ProtocolException(String.format("%02x is not a %s byte", value, what));
      return value == 1;
    }

    Object scalar(Class<?> type) {
      if (type == boolean.class) return this.bool("bool");
      if (type == byte.class) return (byte) this.take(1);
      if (type == char.class) return (char) this.take(2);
      if (type == short.class) return (short) this.take(2);
      if (type == int.class) return (int) this.take(4);
      if (type == long.class) return this.take(8);
      if (type == float.class) return Float.intBitsToFloat((int) this.take(4));
      if (type == double.class) return Double.longBitsToDouble(this.take(8));
      throw new ProtocolException(type.getName() + " has no image");
    }

    Object array(Class<?> element) {
      var count = this.take(4);
      if (count > this.remaining())
        throw new ProtocolException("a sequence of " + count + " elements does not fit the " + this.remaining() + " byte(s) left");
      var array = Array.newInstance(element, (int) count);
      for (var index = 0; index < count; ++index)
        Array.set(array, index, this.scalar(element));
      return array;
    }

  }

}
