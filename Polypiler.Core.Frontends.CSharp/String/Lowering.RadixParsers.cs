using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Texts read as an integer of base 2, 8 or 16 (#3173), <c>Convert.ToUInt64(text, 16)</c>: a call of a private
/// function of the module, one per type and base, that gives the values and throws the exceptions of .NET.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The types a text is read as, as .NET and as C# name them, with their sizes in bits and what a message of .NET calls them.</summary>
  private static readonly (string Name, string Keyword, int Bits, string Called)[] _parsedTypes = [
    ("SByte", "sbyte", 8, "a signed byte"), ("Byte", "byte", 8, "an unsigned byte"), ("Int16", "short", 16, "an Int16"), ("UInt16", "ushort", 16, "a UInt16"),
    ("Int32", "int", 32, "an Int32"), ("UInt32", "uint", 32, "a UInt32"), ("Int64", "long", 64, "an Int64"), ("UInt64", "ulong", 64, "a UInt64")
  ];

  /// <summary>The functions imported so far, by their names.</summary>
  private static readonly ConcurrentDictionary<string, IReadOnlyList<IrFunction>> _radixParsers = [];

  /// <summary>
  /// The function that reads one type in one base, in the subset of C# this frontend imports. As in .NET the
  /// digits are the bits of the value, collected in 32 bits, or in 64 for the types of that size: digits
  /// that do not fit there are an overflow before what follows them is looked at.
  /// </summary>
  private static string RadixParserSource(string name, (string Name, string Keyword, int Bits, string Called) type, int radix) {
    var shift = radix switch { 2 => 1, 8 => 3, _ => 4 };
    var (bits, limit, called) = type.Bits == 64 ? ("ulong", ulong.MaxValue >> shift, "a UInt64") : ("uint", uint.MaxValue >> shift, "a UInt32");
    var prefix = radix == 16 ? "if (start + 1 < text.Length && text[start] == '0' && (text[start + 1] == 'x' || text[start + 1] == 'X')) start += 2;" : "";
    var digits = radix == 16
      ? "if (digit < 0 || digit > 9) { digit = (text[position] | 0x20) - 'a' + 10; if (digit < 10 || digit > 15) break; }"
      : $"if (digit < 0 || digit >= {radix}) break;";
    var narrow = type.Bits < 32 ? $"if (value > {(1 << type.Bits) - 1}) throw new System.OverflowException(\"Value was either too large or too small for {type.Called}.\");" : "";
    return $$"""
      public static class Parsers {
        public static {{type.Keyword}} {{name}}(string text) {
          if (text.Length == 0)
            throw new System.ArgumentOutOfRangeException("Index was out of range. Must be non-negative and less than the size of the collection.");

          if (text[0] == '-')
            throw new System.ArgumentException("String cannot contain a minus sign if the base is not 10.");

          var start = text[0] == '+' ? 1 : 0;
          {{prefix}}
          {{bits}} value = 0;
          var position = start;
          for (; position < text.Length; ++position) {
            var digit = text[position] - '0';
            {{digits}}
            if (value > {{limit}})
              throw new System.OverflowException("Value was either too large or too small for {{called}}.");

            value = value << {{shift}} | (uint)digit;
          }

          if (position == start)
            throw new System.FormatException("Could not find any recognizable digits.");

          if (position < text.Length)
            throw new System.FormatException("Additional non-parsable characters are at the end of the string.");

          {{narrow}}
          return unchecked(({{type.Keyword}})value);
        }
      }
      """;
  }

  /// <summary>A call of <c>Convert</c> that reads a text in a base; <see langword="null"/> for any other call.</summary>
  private IrCall? RadixParser(InvocationExpressionSyntax invocation, IMethodSymbol method, IrType type) {
    if (method is not { Parameters: [{ Type.SpecialType: SpecialType.System_String }, { Type.SpecialType: SpecialType.System_Int32 }] }
        || method.ContainingType.ToDisplayString() != "System.Convert"
        || _parsedTypes.FirstOrDefault(parsed => method.Name == $"To{parsed.Name}") is not { Name: { } parsedName } parsed)
      return null;

    var operands = invocation.ArgumentList.Arguments;
    if (model.GetConstantValue(operands[1].Expression) is not { HasValue: true, Value: int radix and (2 or 8 or 16) })
      throw new UnsupportedException(operands[1], $"{Member(method)} with a base other than the constant 2, 8 or 16");

    var name = $"Parse{parsedName}{radix switch { 2 => "Binary", 8 => "Octal", _ => "Hexadecimal" }}";
    var functions = _radixParsers.GetOrAdd(name, _ => CSharpFrontend.Import("Parsers.cs", RadixParserSource(name, parsed, radix)).Module!.Functions);
    return new(this.Added(name, functions), type, [this.Value(operands[0].Expression)]);
  }

}
