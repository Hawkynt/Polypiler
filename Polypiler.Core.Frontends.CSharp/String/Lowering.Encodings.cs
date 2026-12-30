using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>GetString</c>, <c>GetBytes</c> and <c>GetByteCount</c> of the encodings <c>Encoding</c> names (#4076): a call of a
/// private function of the module that replaces what the encoding has no character for as .NET 10 does. The bytes of a
/// constant text are constants.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>
  /// The functions, in the subset of C# this frontend imports. What is well formed is what tables 3-5 and 3-7 of the
  /// Unicode Standard say; of an ill-formed UTF-8 sequence each maximal subpart becomes one U+FFFD.
  /// </summary>
  private const string EncodingSource = """
    using System;
    public static class Encodings {
      public static string AsciiText(ReadOnlySpan<byte> bytes) {
        var units = new char[bytes.Length];
        for (var i = 0; i < units.Length; ++i)
          units[i] = bytes[i] < 0x80 ? (char)bytes[i] : '?';

        return new string(units);
      }

      public static string Latin1Text(ReadOnlySpan<byte> bytes) {
        var units = new char[bytes.Length];
        for (var i = 0; i < units.Length; ++i)
          units[i] = (char)bytes[i];

        return new string(units);
      }

      public static string Utf8Text(ReadOnlySpan<byte> bytes) {
        var units = new char[bytes.Length];
        var count = 0;
        var i = 0;
        while (i < bytes.Length) {
          int point = bytes[i];
          ++i;
          if (point >= 0x80) {
            var more = point >= 0xC2 && point < 0xE0 ? 1 : point >= 0xE0 && point < 0xF0 ? 2 : point >= 0xF0 && point < 0xF5 ? 3 : 0;
            var least = point == 0xE0 ? 0xA0 : point == 0xF0 ? 0x90 : 0x80;
            var most = point == 0xED ? 0x9F : point == 0xF4 ? 0x8F : 0xBF;
            point = more == 0 ? 0xFFFD : point & (0x3F >> more);
            while (more > 0 && i < bytes.Length && bytes[i] >= least && bytes[i] <= most) {
              point = point << 6 | bytes[i] & 0x3F;
              least = 0x80;
              most = 0xBF;
              ++i;
              --more;
            }

            if (more > 0)
              point = 0xFFFD;
          }

          if (point > 0xFFFF) {
            units[count] = (char)(0xD7C0 + (point >> 10));
            ++count;
            point = 0xDC00 | point & 0x3FF;
          }

          units[count] = (char)point;
          ++count;
        }

        return new string(units, 0, count);
      }

      public static string Utf16Text(ReadOnlySpan<byte> bytes, int low) {
        var units = new char[(bytes.Length + 1) >> 1];
        for (var i = 0; i < units.Length; ++i) {
          var at = i << 1;
          var unit = at + 1 < bytes.Length ? bytes[at + low] | bytes[at + 1 - low] << 8 : 0xFFFD;
          if (unit >= 0xDC00 && unit < 0xE000)
            unit = 0xFFFD;
          else if (unit >= 0xD800 && unit < 0xDC00) {
            var next = at + 3 < bytes.Length ? bytes[at + 2 + low] | bytes[at + 3 - low] << 8 : 0;
            if (next >= 0xDC00 && next < 0xE000) {
              units[i] = (char)unit;
              ++i;
              unit = next;
            } else
              unit = 0xFFFD;
          }

          units[i] = (char)unit;
        }

        return new string(units);
      }

      public static byte[] AsciiBytes(string text) {
        var bytes = new byte[text.Length];
        for (var i = 0; i < bytes.Length; ++i)
          bytes[i] = text[i] < 0x80 ? (byte)text[i] : (byte)0x3F;

        return bytes;
      }

      public static byte[] Utf8Bytes(string text) {
        var size = 0;
        for (var i = 0; i < text.Length; ++i) {
          int unit = text[i];
          if (unit >= 0xD800 && unit < 0xDC00 && i + 1 < text.Length && text[i + 1] >= 0xDC00 && text[i + 1] < 0xE000) {
            size += 4;
            ++i;
          } else
            size += unit < 0x80 ? 1 : unit < 0x800 ? 2 : 3;
        }

        var bytes = new byte[size];
        var count = 0;
        for (var i = 0; i < text.Length; ++i) {
          int point = text[i];
          if (point < 0x80) {
            bytes[count] = (byte)point;
            ++count;
            continue;
          }

          if (point >= 0xD800 && point < 0xE000) {
            var next = point < 0xDC00 && i + 1 < text.Length ? text[i + 1] : 0;
            if (next >= 0xDC00 && next < 0xE000) {
              point = 0x10000 + ((point & 0x3FF) << 10 | next & 0x3FF);
              ++i;
            } else
              point = 0xFFFD;
          }

          if (point < 0x800)
            bytes[count] = (byte)(0xC0 | point >> 6);
          else {
            if (point < 0x10000)
              bytes[count] = (byte)(0xE0 | point >> 12);
            else {
              bytes[count] = (byte)(0xF0 | point >> 18);
              ++count;
              bytes[count] = (byte)(0x80 | point >> 12 & 0x3F);
            }

            ++count;
            bytes[count] = (byte)(0x80 | point >> 6 & 0x3F);
          }

          ++count;
          bytes[count] = (byte)(0x80 | point & 0x3F);
          ++count;
        }

        return bytes;
      }

      public static byte[] Utf16Bytes(string text, int low) {
        var bytes = new byte[text.Length << 1];
        var high = 0;
        for (var i = 0; i < text.Length; ++i) {
          int unit = text[i];
          var next = i + 1 < text.Length ? text[i + 1] : 0;
          var isFirst = unit >= 0xD800 && unit < 0xDC00 && next >= 0xDC00 && next < 0xE000;
          if (unit >= 0xD800 && unit < 0xE000 && !isFirst && high == 0)
            unit = 0xFFFD;

          high = isFirst ? 1 : 0;
          bytes[(i << 1) + low] = (byte)unit;
          bytes[(i << 1) + 1 - low] = (byte)(unit >> 8);
        }

        return bytes;
      }

      public static string TrimmedStart(string text, char unit) {
        var start = 0;
        while (start < text.Length && text[start] == unit)
          ++start;

        return text.Substring(start);
      }

      public static string TrimmedEnd(string text, char unit) {
        var end = text.Length;
        while (end > 0 && text[end - 1] == unit)
          --end;

        return text.Substring(0, end);
      }
    }
    """;

  private static readonly Lazy<IReadOnlyList<IrFunction>> _encodingFunctions = new(() => CSharpFrontend.Import("Encodings.cs", EncodingSource).Module!.Functions);

  /// <summary>The name of the encoding a method of <c>Encoding</c> is called on; <see langword="null"/> where that is no property of <c>Encoding</c> or the method another one.</summary>
  private static string? EncodingOf(BoundModel semantics, InvocationExpressionSyntax invocation, IMethodSymbol method)
    => method.ContainingType.ToDisplayString() == "System.Text.Encoding" && method.Name is "GetString" or "GetBytes" or "GetByteCount"
        && invocation.Expression is MemberAccessExpressionSyntax { Expression: var encoding }
        && semantics.GetSymbolInfo(encoding).Symbol is IPropertySymbol { IsStatic: true, Name: "ASCII" or "Latin1" or "UTF8" or "Unicode" or "BigEndianUnicode" } named
      ? named.Name
      : null;

  /// <summary>The bytes an encoding has for a constant text, as .NET gives them; <see langword="null"/> for any other call.</summary>
  private static byte[]? Encoded(BoundModel semantics, ExpressionSyntax expression)
    => Bare(expression) is InvocationExpressionSyntax { ArgumentList.Arguments: [{ } argument] } invocation
        && semantics.GetSymbolInfo(invocation).Symbol is IMethodSymbol { Name: "GetBytes" } method
        && EncodingOf(semantics, invocation, method) is { } name
        && semantics.GetConstantValue(argument.Expression) is { HasValue: true, Value: string text }
      ? (name switch {
        "ASCII" => Encoding.ASCII,
        "Latin1" => Encoding.Latin1,
        "UTF8" => Encoding.UTF8,
        "Unicode" => Encoding.Unicode,
        _ => Encoding.BigEndianUnicode
      }).GetBytes(text)
      : null;

  /// <summary>A text of bytes or the bytes of a text; <see langword="null"/> for any other call and for an overload that is refused.</summary>
  private IrExpr? EncodingCall(InvocationExpressionSyntax invocation, IMethodSymbol method, IrType type) {
    if (EncodingOf(model, invocation, method) is not { } encoding)
      return null;

    var arguments = invocation.ArgumentList.Arguments.Select(argument => argument.Expression).ToList();
    IrExpr[] order = encoding switch { "Unicode" => [new IrConst(IrType.I32, 0)], "BigEndianUnicode" => [new IrConst(IrType.I32, 1)], _ => [] };
    if (method.Name == "GetString") {
      if (method.Parameters[0].Type is IPointerTypeSymbol)
        return null;

      var bytes = method.Parameters[0].Type is IArrayTypeSymbol
        ? new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), [this.Read(arguments[0]), .. arguments.Skip(1).Select(this.Index)])
        : this.Value(arguments[0]);
      return Call($"{Prefix()}Text", IrType.String, bytes);
    }

    if (method.Parameters is not [{ Type.SpecialType: SpecialType.System_String }])
      return null;

    if (encoding == "Latin1")
      throw new UnsupportedException(invocation, $"Encoding.Latin1.{method.Name} of a text that is not constant, which .NET maps to similar characters");

    var encoded = Call($"{Prefix()}Bytes", IrType.Array(IrType.U8), this.Value(arguments[0]));
    return method.Name == "GetBytes" ? encoded : new IrArrayLength(encoded);

    string Prefix() => encoding switch { "ASCII" => "Ascii", "UTF8" => "Utf8", "Latin1" => "Latin1", _ => "Utf16" };
    IrCall Call(string name, IrType result, IrExpr given) => new(this.Added(name, _encodingFunctions.Value), result, [given, .. order]);
  }

  /// <summary><c>Trim(c)</c>, <c>TrimStart(c)</c> and <c>TrimEnd(c)</c>: a text without one character at its ends.</summary>
  private IrCall Trimmed(string name, IrExpr text, IrExpr unit) {
    if (name != "TrimEnd")
      text = new IrCall(this.Added("TrimmedStart", _encodingFunctions.Value), IrType.String, [text, unit]);

    return name == "TrimStart" ? (IrCall)text : new IrCall(this.Added("TrimmedEnd", _encodingFunctions.Value), IrType.String, [text, unit]);
  }

}
