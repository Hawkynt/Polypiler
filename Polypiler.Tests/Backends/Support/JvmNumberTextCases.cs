using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.String;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Numbers read from text, written to it and rounded to digits on the JVM (#4600): the source and the calls of
/// <see cref="GoNumberTextCases"/> with fixed digits and <c>Math.Round</c>, and the Java program that makes them.
/// </summary>
internal static class JvmNumberTextCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public static string Source { get; } = GoNumberTextCases.Source.Replace("public static class Numbers {", """
    public static class Numbers {
      public static string Fixed0(double x) => x.ToString("F0", CultureInfo.InvariantCulture);
      public static string Fixed2(double x) => x.ToString("F2", CultureInfo.InvariantCulture);
      public static string Fixed15(double x) => x.ToString("F15", CultureInfo.InvariantCulture);

      public static double Even2(double x) => Math.Round(x, 2);
      public static double Even15(double x) => Math.Round(x, 15);
      public static double Even(double x, int digits) => Math.Round(x, digits);
      public static double Away(double x, int digits) => Math.Round(x, digits, MidpointRounding.AwayFromZero);
      public static double ToZero(double x, int digits) => Math.Round(x, digits, MidpointRounding.ToZero);
      public static double Down(double x, int digits) => Math.Round(x, digits, MidpointRounding.ToNegativeInfinity);
      public static double Up(double x, int digits) => Math.Round(x, digits, MidpointRounding.ToPositiveInfinity);
      public static float SingleEven2(float x) => MathF.Round(x, 2);
      public static float SingleEven(float x, int digits) => MathF.Round(x, digits);
      public static float SingleAway(float x, int digits) => MathF.Round(x, digits, MidpointRounding.AwayFromZero);
      public static float SingleToZero(float x, int digits) => MathF.Round(x, digits, MidpointRounding.ToZero);
      public static float SingleDown(float x, int digits) => MathF.Round(x, digits, MidpointRounding.ToNegativeInfinity);
      public static float SingleUp(float x, int digits) => MathF.Round(x, digits, MidpointRounding.ToPositiveInfinity);
      public static string Outside(double x, int digits) { try { return "rounded " + Math.Round(x, digits); } catch (ArgumentOutOfRangeException) { return "outside"; } }
      public static string OutsideSingle(float x, int digits) { try { return "rounded " + MathF.Round(x, digits); } catch (ArgumentException) { return "outside"; } }
      public static string SixteenDigits(double x) { try { return "rounded " + Math.Round(x, 16); } catch (ArgumentOutOfRangeException) { return "outside"; } }

    """, StringComparison.Ordinal);

  private static readonly double[] _doubles = [
    .. NumberTextModules.Doubles,
    .. new[] { 0.4, 0.001, 0.005, 0.015, 0.025, 2.675, 1.45, 99.995, 0.49999999999999994, 4503599627370497.5, 1e8, 123456.785, Math.BitDecrement(1e16), Math.BitIncrement(1e16) }.SelectMany(value => new[] { value, -value })
  ];

  private static readonly float[] _singles = [
    .. NumberTextModules.Singles,
    .. new[] { 0.5f, 1.5f, 2.5f, 0.125f, 0.375f, 0.001f, 2.675f, 99.995f, 0.49999997f, 8388609.5f, MathF.BitDecrement(1e8f), MathF.BitIncrement(1e8f) }.SelectMany(value => new[] { value, -value })
  ];

  private static IEnumerable<PrototypeCall> Rounded<T>(string method, IEnumerable<T> numbers, params int[] digits)
    => numbers.SelectMany(number => digits.Select(count => new PrototypeCall(method, [number!, count])));

  /// <summary>The calls: those of the Go backend, every number with fixed digits, and rounded in every mode.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. GoNumberTextCases.Calls,
    .. new[] { "Fixed0", "Fixed2", "Fixed15", "Even2", "Even15", "SixteenDigits" }.SelectMany(method => _doubles.Select(number => new PrototypeCall(method, [number]))),
    .. _singles.Select(number => new PrototypeCall("SingleEven2", [number])),
    .. new[] { "Even", "Away", "ToZero", "Down", "Up" }.SelectMany(method => Rounded(method, _doubles, 0, 1, 2, 15)),
    .. new[] { "SingleEven", "SingleAway", "SingleToZero", "SingleDown", "SingleUp" }.SelectMany(method => Rounded(method, _singles, 0, 1, 2, 6)),
    .. Rounded("Outside", [1.25, double.NaN, 1e300], int.MinValue, -1, 0, 15, 16, int.MaxValue),
    .. Rounded("OutsideSingle", [1.25f, float.NaN, 1e30f], int.MinValue, -1, 0, 6, 7, int.MaxValue)
  ];

  /// <summary>
  /// A Java program that makes the calls a file lists and prints a line for each: the type and the value of the result by its bits or
  /// its UTF-16 code units, or the class of what was thrown.
  /// </summary>
  /// <param name="type">The class of the functions.</param>
  /// <param name="calls">The path of the file.</param>
  /// <returns>The source of <c>Harness.java</c>.</returns>
  public static string Program(string type, string calls) => $$"""
    import java.lang.reflect.*;
    import java.nio.file.*;
    import java.util.*;

    public class Harness {
      static String text(String hex) {
        StringBuilder text = new StringBuilder();
        for (int at = 0; at < hex.length(); at += 4) text.append((char)Integer.parseInt(hex.substring(at, at + 4), 16));
        return text.toString();
      }

      static Object value(String given) {
        String rest = given.substring(1);
        switch (given.charAt(0)) {
          case 'd': return Double.longBitsToDouble(Long.parseUnsignedLong(rest, 16));
          case 'f': return Float.intBitsToFloat(Integer.parseUnsignedInt(rest, 16));
          case 'i': return Integer.parseInt(rest);
          default: return text(rest);
        }
      }

      static String shown(Object result) {
        if (result instanceof Double) return "d" + Long.toHexString(Double.doubleToLongBits((Double)result));
        if (result instanceof Float) return "f" + Integer.toHexString(Float.floatToIntBits((Float)result));
        if (result instanceof Character) return "i" + (int)(char)result;
        if (result instanceof Number) return "i" + ((Number)result).longValue();
        StringBuilder text = new StringBuilder("s");
        for (char unit : ((String)result).toCharArray()) text.append(String.format("%04x", (int)unit));
        return text.toString();
      }

      public static void main(String[] args) throws Exception {
        Map<String, Method> methods = new HashMap<>();
        for (Method method : {{type}}.class.getMethods()) methods.put(method.getName(), method);
        StringBuilder output = new StringBuilder();
        for (String line : Files.readAllLines(Paths.get("{{calls.Replace('\\', '/')}}"))) {
          String[] parts = line.split(" ");
          Object[] arguments = new Object[parts.length - 1];
          for (int index = 0; index < arguments.length; ++index) arguments[index] = value(parts[index + 1]);
          try {
            output.append(shown(methods.get(parts[0]).invoke(null, arguments)));
          } catch (InvocationTargetException thrown) {
            output.append('x').append(thrown.getCause().getClass().getName());
          }
          output.append('\n');
        }
        System.out.print(output);
      }
    }
    """;

  /// <summary>Writes the file <see cref="Program"/> reads: a call a line.</summary>
  /// <param name="path">The path of the file.</param>
  /// <param name="calls">The calls, of doubles, floats, <c>int</c>s and texts.</param>
  public static void Write(string path, IEnumerable<PrototypeCall> calls)
    => File.WriteAllLines(path, calls.Select(call => string.Join(' ', call.Arguments.Select(Written).Prepend(call.Method))));

  private static string Written(object argument) => argument switch {
    double number => $"d{BitConverter.DoubleToInt64Bits(number):x}",
    float number => $"f{BitConverter.SingleToInt32Bits(number):x}",
    int number => "i" + number.ToString(CultureInfo.InvariantCulture),
    _ => "s" + string.Concat(((string)argument).Select(unit => ((int)unit).ToString("x4", CultureInfo.InvariantCulture)))
  };

  /// <summary>The outcomes of the printed lines, as <see cref="PrototypeFixture.InvokedOutcome"/> writes them; an <c>ulong</c> is what its bits are.</summary>
  /// <param name="output">What the program printed.</param>
  /// <param name="calls">The calls.</param>
  /// <param name="results">The type C# gives the result of a function.</param>
  /// <returns>An outcome for every call.</returns>
  public static IReadOnlyList<string> Outcomes(string output, IReadOnlyList<PrototypeCall> calls, Func<string, Type> results)
    => [.. output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Zip(calls, (line, call) => Outcome(line[0], line[1..], results(call.Method)))];

  private static string Outcome(char kind, string value, Type type) => kind switch {
    'd' => PrototypeFixture.Show(BitConverter.UInt64BitsToDouble(ulong.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture))),
    'f' => PrototypeFixture.Show((object)BitConverter.UInt32BitsToSingle(uint.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture))),
    'i' => Unsigned(long.Parse(value, CultureInfo.InvariantCulture), type),
    's' => Text(value),
    // The class of the JDK, or the module's own where a handler tells it apart.
    _ => value.EndsWith("FormatException", StringComparison.Ordinal) ? PrototypeFixture.Trap(IrTrap.InvalidFormat)
      : value is "java.lang.ArithmeticException" || value.EndsWith("OverflowException", StringComparison.Ordinal) ? PrototypeFixture.Trap(IrTrap.IntegerOverflow)
      : value
  };

  /// <summary>An integer of the JVM, which has no unsigned types but <c>char</c>, read as its type in C#.</summary>
  private static string Unsigned(long value, Type type)
    => (type == typeof(byte) ? (byte)value : type == typeof(ushort) ? (ushort)value : type == typeof(uint) ? (uint)value : type == typeof(ulong) ? (Int128)(ulong)value : value).ToString(CultureInfo.InvariantCulture);

  private static string Text(string hex) {
    var text = new StringBuilder();
    for (var at = 0; at < hex.Length; at += 4)
      text.Append((char)ushort.Parse(hex.AsSpan(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));

    return text.ToString();
  }

}
