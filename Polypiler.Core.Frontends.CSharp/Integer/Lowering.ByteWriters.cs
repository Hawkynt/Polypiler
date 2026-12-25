using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The writers of <c>BitConverter</c>, which is little-endian on every supported host: <c>GetBytes(value)</c>
/// is a call of a private function of the module that makes the array, and so is
/// <c>TryWriteBytes(span, value)</c>, which gives <c>false</c> and writes nothing where the span is too short.
/// As a statement on a span that is long enough by its form it is the endian store alone.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The types of the values, as .NET and as C# name them, with their sizes; a <c>bool</c> and a <c>char</c> are no operands of an endian store.</summary>
  private static readonly (string Name, string Keyword, int Size)[] _writtenTypes = [
    ("Boolean", "bool", 1), ("Char", "char", 2), ("Int16", "short", 2), ("UInt16", "ushort", 2), ("Int32", "int", 4), ("UInt32", "uint", 4),
    ("Int64", "long", 8), ("UInt64", "ulong", 8), ("Single", "float", 4), ("Double", "double", 8)
  ];

  private static readonly Lazy<IReadOnlyList<IrFunction>> _writerFunctions = new(() => CSharpFrontend.Import("Writers.cs", WriterSource()).Module!.Functions);

  /// <summary>The functions that write a value of each type, in the subset of C# this frontend imports.</summary>
  private static string WriterSource() {
    var functions = _writtenTypes.Select(type => {
      var store = type.Name switch {
        "Boolean" => "bytes[0] = value ? (byte)1 : (byte)0;",
        "Char" => "System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);",
        _ => $"System.Buffers.Binary.BinaryPrimitives.Write{type.Name}LittleEndian(bytes, value);"
      };
      return $$"""
        public static byte[] GetBytesOf{{type.Name}}({{type.Keyword}} value) {
          var bytes = new byte[{{type.Size}}];
          {{store}}
          return bytes;
        }

        public static bool TryWrite{{type.Name}}(System.Span<byte> bytes, {{type.Keyword}} value) {
          if (bytes.Length < {{type.Size}})
            return false;

          {{store}}
          return true;
        }
        """;
    });
    return $"public static class Writers {{\n{string.Join('\n', functions)}\n}}";
  }

  /// <summary>Whether a method is one of the two writers, of a type the module has a function for.</summary>
  private static bool IsByteWriter(IMethodSymbol method)
    => method is { Name: "GetBytes" or "TryWriteBytes" } && method.ContainingType.ToDisplayString() == "System.BitConverter" && _writtenTypes.Any(type => type.Name == method.Parameters[^1].Type.Name);

  /// <summary>A call of a writer of <c>BitConverter</c>; <see langword="null"/> for any other call.</summary>
  private IrCall? ByteWriter(InvocationExpressionSyntax invocation, IMethodSymbol method, IrType type) {
    if (!IsByteWriter(method))
      return null;

    var operands = invocation.ArgumentList.Arguments.Select(argument => argument.Expression).ToList();
    var name = $"{(method.Name == "GetBytes" ? "GetBytesOf" : "TryWrite")}{method.Parameters[^1].Type.Name}";
    return new(this.Added(name, _writerFunctions.Value), type, operands.Count == 1 ? [this.Value(operands[0])] : [this.AsView(operands[0]), this.Value(operands[1])]);
  }

  /// <summary>Whether a call that stands as a statement is <c>TryWriteBytes</c> of a number on a span whose form shows that it is long enough, so that it always writes.</summary>
  private bool AlwaysWrites(InvocationExpressionSyntax invocation, IMethodSymbol method)
    => IsByteWriter(method) && method is { Name: "TryWriteBytes", Parameters: [_, { Type.SpecialType: not (SpecialType.System_Boolean or SpecialType.System_Char) } value] }
      && this.IsLongEnough(invocation.ArgumentList.Arguments[0].Expression, _writtenTypes.Single(type => type.Name == value.Type.Name).Size);

  /// <summary>
  /// Whether the form of a span shows that it has at least so many elements wherever making it does not
  /// throw: a part of a constant length, or what is left of an array of a constant length.
  /// </summary>
  private bool IsLongEnough(ExpressionSyntax span, int size) {
    if (this.SpanOfArray(span) is { } part)
      return part is [_, _, var length] ? this.IsAtLeast(length, size) : this.IsWithin(part[0], part.ElementAtOrDefault(1), size);

    return span switch {
      InvocationExpressionSyntax { ArgumentList.Arguments: [_, var length] } slice => model.GetSymbolInfo(slice).Symbol is IMethodSymbol { Name: "Slice" } method && ViewKind(method.ContainingType) == IrTypeKind.Span && this.IsAtLeast(length.Expression, size),
      ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: RangeExpressionSyntax { RightOperand: { } to } range }] }
        => model.GetConstantValue(to) is { HasValue: true, Value: int end } && (range.LeftOperand is null ? 0 : model.GetConstantValue(range.LeftOperand).Value) is int start && end - start >= size,
      _ => this.IsWithin(span, null, size)
    };
  }

  private bool IsAtLeast(ExpressionSyntax length, int size) => model.GetConstantValue(length) is { HasValue: true, Value: int constant } && constant >= size;

}
