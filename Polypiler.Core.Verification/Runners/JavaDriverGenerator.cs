using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.Verification.Images;

namespace Polypiler.Core.Verification.Runners;

/// <summary>
/// Generates <c>PolypilerDriver.java</c>, the program that calls one static method of a Java unit on
/// input images. It reads one input image per line of its first argument, in hexadecimal, decodes the
/// arguments (the little-endian encoding of <see cref="ImageCodec"/>, read with a
/// <see cref="ImageKind"/>-directed <c>ByteBuffer</c> at running offsets) into the Java types of the
/// declaration (<see cref="JavaSignatures"/>), calls the method directly - a generated call, no
/// reflection - inside <c>try</c>/<c>catch (Throwable)</c>, and writes one line per call: the output
/// image in hexadecimal, the result followed by every <c>inout</c> array, or <c>!</c>, the trap class
/// of <see cref="JavaTraps"/> and the simple name of the exception. A <see langword="null"/> where the
/// signature has no <c>opt</c> is <c>!result-type null</c>. A line it cannot read ends it with exit
/// code 2. The driver stands in the method's package, so it reaches a class that is not public.
/// </summary>
public static class JavaDriverGenerator {

  /// <summary>The file name of the driver.</summary>
  public const string FileName = "PolypilerDriver.java";

  /// <summary>The exit code of a driver that cannot read an input line.</summary>
  public const int ProtocolExitCode = 2;

  /// <summary>The class of the driver's <c>main</c>, in a package.</summary>
  /// <param name="package">The method's package, or <see langword="null"/>.</param>
  /// <returns>The qualified class name.</returns>
  public static string MainClass(string? package) => package is null ? "PolypilerDriver" : package + ".PolypilerDriver";

  /// <summary>The source of the driver.</summary>
  /// <param name="method">The method called.</param>
  /// <param name="signature">The images it takes and gives; it agrees with the declaration (<see cref="JavaSignatures.Agree"/>).</param>
  /// <returns>The source.</returns>
  /// <exception cref="ArgumentException">The signature does not agree with the declaration, or has an <c>out</c> parameter.</exception>
  public static string Generate(JavaMethod method, CallSignature signature) {
    ArgumentNullException.ThrowIfNull(method);
    ArgumentNullException.ThrowIfNull(signature);
    if (!JavaSignatures.Agree(signature, method))
      throw new ArgumentException($"the signature {signature} does not fit the declaration of '{method.Class}.{method.Name}', which gives {method.Signature}", nameof(signature));

    var text = new StringBuilder();
    if (method.Package is not null)
      text.Append("package ").Append(method.Package).Append(";\n\n");

    text.Append(Support.ReplaceLineEndings("\n"));
    text.Append("  private static String call(ByteBuffer input, ByteArrayOutputStream output) {\n");
    var arguments = new List<string>();
    for (var index = 0; index < method.Parameters.Count; ++index) {
      var name = "a" + index.ToString(CultureInfo.InvariantCulture);
      text.Append("    ").Append(method.Parameters[index].Type.Name).Append(' ').Append(name).Append(" = ").Append(Read(method.Parameters[index].Type, signature.Parameters[index].Type)).Append(";\n");
      arguments.Add(name);
    }

    text.Append("    if (input.hasRemaining()) System.exit(").Append(ProtocolExitCode).Append(");\n");
    var call = $"{method.Class}.{method.Name}({string.Join(", ", arguments)})";
    if (method.Result is { } result)
      text.Append("    ").Append(result.Name).Append(" result;\n");

    text.Append("    try {\n      ").Append(method.Result is null ? call : "result = " + call).Append(";\n");
    text.Append("    } catch (Throwable e) {\n      return \"!\" + trap(e) + \" \" + e.getClass().getSimpleName();\n    }\n");
    text.Append("    try {\n");
    if (method.Result is { } written)
      text.Append("      ").Append(Write(written, signature.Result!, "result")).Append('\n');

    for (var index = 0; index < method.Parameters.Count; ++index)
      if (signature.Parameters[index].Mode == ParameterMode.InOut)
        text.Append("      ").Append(Write(method.Parameters[index].Type, signature.Parameters[index].Type, arguments[index])).Append('\n');

    text.Append("    } catch (NullPointerException e) {\n      return \"!result-type null\";\n    }\n");
    text.Append("    return null;\n  }\n\n");
    text.Append("  private static String trap(Throwable e) {\n");
    foreach (var row in JavaTraps.Rows) {
      var message = row.Message is null ? "" : $" && \"{row.Message}\".equals(e.getMessage())";
      text.Append("    if (e instanceof ").Append(row.Class).Append(message).Append(") return \"").Append(new TrapClass(row.Trap)).Append("\";\n");
    }

    text.Append("    return \"other:\" + e.getClass().getSimpleName();\n  }\n\n}\n");
    return text.ToString();
  }

  private const string Support = """
    import java.io.ByteArrayOutputStream;
    import java.nio.ByteBuffer;
    import java.nio.ByteOrder;

    public final class PolypilerDriver {

      private PolypilerDriver() { }

      public static void main(String[] args) throws java.io.IOException {
        StringBuilder out = new StringBuilder();
        for (String line : java.nio.file.Files.readAllLines(java.nio.file.Path.of(args[0]))) {
          ByteBuffer input = ByteBuffer.wrap(unhex(line)).order(ByteOrder.LITTLE_ENDIAN);
          ByteArrayOutputStream output = new ByteArrayOutputStream();
          String trap;
          try {
            trap = call(input, output);
          } catch (java.nio.BufferUnderflowException e) {
            System.exit(2);
            return;
          }
          out.append(trap != null ? trap : hex(output.toByteArray())).append('\n');
        }
        System.out.print(out);
        System.out.flush();
      }

      private static byte[] unhex(String text) {
        if (text.length() % 2 != 0) System.exit(2);
        byte[] bytes = new byte[text.length() / 2];
        for (int i = 0; i < bytes.length; ++i) {
          int high = Character.digit(text.charAt(2 * i), 16), low = Character.digit(text.charAt(2 * i + 1), 16);
          if (high < 0 || low < 0) System.exit(2);
          bytes[i] = (byte) (high << 4 | low);
        }
        return bytes;
      }

      private static String hex(byte[] bytes) {
        StringBuilder text = new StringBuilder();
        for (byte b : bytes) text.append(Character.forDigit(b >> 4 & 0xF, 16)).append(Character.forDigit(b & 0xF, 16));
        return text.toString();
      }

      private static int count(ByteBuffer input, int width) {
        int n = input.getInt();
        if (n < 0 || (long) n * width > input.remaining()) System.exit(2);
        return n;
      }

      private static int ordinal(ByteBuffer input, int length) {
        int n = input.getInt();
        if (n < 0 || n >= length) System.exit(2);
        return n;
      }

      private static void put(ByteArrayOutputStream output, long value, int bytes) {
        for (int i = 0; i < bytes; ++i) output.write((int) (value >>> (8 * i)) & 0xFF);
      }

      private static String text(ByteBuffer input) {
        char[] a = new char[count(input, 2)];
        for (int i = 0; i < a.length; ++i) a[i] = input.getChar();
        return new String(a);
      }

      private static byte[] bytes(ByteBuffer input) {
        byte[] a = new byte[count(input, 1)];
        input.get(a);
        return a;
      }

      private static short[] shorts(ByteBuffer input) {
        short[] a = new short[count(input, 2)];
        for (int i = 0; i < a.length; ++i) a[i] = input.getShort();
        return a;
      }

      private static int[] ints(ByteBuffer input) {
        int[] a = new int[count(input, 4)];
        for (int i = 0; i < a.length; ++i) a[i] = input.getInt();
        return a;
      }

      private static long[] longs(ByteBuffer input) {
        long[] a = new long[count(input, 8)];
        for (int i = 0; i < a.length; ++i) a[i] = input.getLong();
        return a;
      }

      private static boolean[] booleans(ByteBuffer input) {
        boolean[] a = new boolean[count(input, 1)];
        for (int i = 0; i < a.length; ++i) a[i] = input.get() != 0;
        return a;
      }

      private static char[] chars(ByteBuffer input) {
        char[] a = new char[count(input, 2)];
        for (int i = 0; i < a.length; ++i) a[i] = input.getChar();
        return a;
      }

      private static float[] floats(ByteBuffer input) {
        float[] a = new float[count(input, 4)];
        for (int i = 0; i < a.length; ++i) a[i] = Float.intBitsToFloat(input.getInt());
        return a;
      }

      private static double[] doubles(ByteBuffer input) {
        double[] a = new double[count(input, 8)];
        for (int i = 0; i < a.length; ++i) a[i] = Double.longBitsToDouble(input.getLong());
        return a;
      }

      private static void writeText(ByteArrayOutputStream output, String value) {
        put(output, value.length(), 4);
        for (int i = 0; i < value.length(); ++i) put(output, value.charAt(i), 2);
      }


    """;

  /// <summary>The Java expression that reads a value of a type, under the image type of the signature, from <c>input</c>.</summary>
  private static string Read(JavaType type, ImageType image) {
    if (image.Kind == ImageKind.Optional)
      return $"(input.get() != 0 ? {Read(type, image.Element!)} : null)";

    return type.Image.Kind switch {
      ImageKind.Utf16 => "text(input)",
      ImageKind.Bytes => "bytes(input)",
      ImageKind.Sequence => type.Name[..^2] switch {
        "short" => "shorts(input)",
        "int" => "ints(input)",
        "long" => "longs(input)",
        "boolean" => "booleans(input)",
        "char" => "chars(input)",
        "float" => "floats(input)",
        _ => "doubles(input)"
      },
      ImageKind.Enum => $"{type.Name}.values()[ordinal(input, {type.Name}.values().length)]",
      ImageKind.Record => $"new {type.Name}({string.Join(", ", type.Components.Select((component, index) => Read(component, image.Fields[index].Type)))})",
      _ => Scalar(type.Image)
    };
  }

  /// <summary>A primitive read from <c>input</c>.</summary>
  private static string Scalar(ImageType type) => type.Kind switch {
    ImageKind.Boolean => "(input.get() != 0)",
    ImageKind.Char16 => "input.getChar()",
    ImageKind.Float => type.Width == 4 ? "Float.intBitsToFloat(input.getInt())" : "Double.longBitsToDouble(input.getLong())",
    _ => type.Width switch { 1 => "input.get()", 2 => "input.getShort()", 4 => "input.getInt()", _ => "input.getLong()" }
  };

  /// <summary>The Java statement that writes a value of a type, under the image type of the signature, to <c>output</c>.</summary>
  private static string Write(JavaType type, ImageType image, string value) {
    if (image.Kind == ImageKind.Optional)
      return $"if ({value} == null) output.write(0); else {{ output.write(1); {Write(type, image.Element!, value)} }}";

    return type.Image.Kind switch {
      ImageKind.Utf16 => $"writeText(output, {value});",
      ImageKind.Bytes or ImageKind.Sequence => $"put(output, {value}.length, 4); for ({type.Name[..^2]} e : {value}) {{ {WriteScalar(type.Image.Kind == ImageKind.Bytes ? ImageType.I8 : type.Image.Element!, "e")} }}",
      ImageKind.Enum => $"put(output, {value}.ordinal(), 4);",
      ImageKind.Record => string.Join(" ", type.Components.Select((component, index) => Write(component, image.Fields[index].Type, $"{value}.{image.Fields[index].Name}()"))),
      _ => WriteScalar(type.Image, value)
    };
  }

  /// <summary>A primitive written to <c>output</c> as its little-endian bytes.</summary>
  private static string WriteScalar(ImageType type, string value) => type.Kind switch {
    ImageKind.Boolean => $"output.write({value} ? 1 : 0);",
    ImageKind.Char16 => $"put(output, {value}, 2);",
    ImageKind.Float => type.Width == 4 ? $"put(output, Float.floatToRawIntBits({value}), 4);" : $"put(output, Double.doubleToRawLongBits({value}), 8);",
    _ => $"put(output, {value}, {type.Width.ToString(CultureInfo.InvariantCulture)});"
  };

}
