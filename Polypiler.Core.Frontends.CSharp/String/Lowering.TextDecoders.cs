using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Bytes written as text (#3134), <c>Convert.FromHexString</c> and <c>Convert.FromBase64String</c>: of a
/// constant text the bytes themselves, of any other a call of a private function of the module.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The functions that decode a text at run time, in the subset of C# this frontend imports, with the messages of .NET.</summary>
  private const string DecoderSource = """
    public static class Decoders {
      public static byte[] FromHexString(string text) {
        if ((text.Length & 1) != 0)
          throw new System.FormatException("The input is not a valid hex string as its length is not a multiple of 2.");

        var bytes = new byte[text.Length >> 1];
        for (var i = 0; i < text.Length; ++i) {
          int unit = text[i];
          var digit = unit - '0';
          if (digit < 0 || digit > 9) {
            digit = (unit | 0x20) - 'a' + 10;
            if (digit < 10 || digit > 15)
              throw new System.FormatException("The input is not a valid hex string as it contains a non-hex character.");
          }

          bytes[i >> 1] = (byte)(bytes[i >> 1] << 4 | digit);
        }

        return bytes;
      }

      public static byte[] FromBase64String(string text) {
        var digits = 0;
        var padding = 0;
        var valid = true;
        for (var i = 0; i < text.Length; ++i) {
          int unit = text[i];
          if (unit == ' ' || unit == '\t' || unit == '\n' || unit == '\r')
            continue;

          ++digits;
          if (unit == '=')
            ++padding;
          else if (padding != 0 || !(unit >= 'A' && unit <= 'Z' || unit >= 'a' && unit <= 'z' || unit >= '0' && unit <= '9' || unit == '+' || unit == '/'))
            valid = false;
        }

        if (!valid || (digits & 3) != 0 || padding > 2)
          throw new System.FormatException("The input is not a valid Base-64 string as it contains a non-base 64 character, more than two padding characters, or an illegal character among the padding characters.");

        var bytes = new byte[(digits >> 2) * 3 - padding];
        var position = 0;
        var pending = 0;
        var bits = 0;
        for (var i = 0; position < bytes.Length; ++i) {
          int unit = text[i];
          if (unit <= ' ')
            continue;

          var digit = unit >= 'a' ? unit - 'a' + 26 : unit >= 'A' ? unit - 'A' : unit >= '0' ? unit - '0' + 52 : unit == '+' ? 62 : 63;
          pending = (pending << 6 | digit) & 0xFFFF;
          bits += 6;
          if (bits >= 8) {
            bits -= 8;
            bytes[position] = (byte)(pending >> bits);
            ++position;
          }
        }

        return bytes;
      }
    }
    """;

  private static readonly Lazy<IReadOnlyList<IrFunction>> _decoderFunctions = new(() => CSharpFrontend.Import("Decoders.cs", DecoderSource).Module!.Functions);

  /// <summary>The functions added to the module because it calls them, by the names they have where they are written.</summary>
  private readonly Dictionary<string, IrFunction> _added = [];

  /// <summary>Adds one of the functions to the module as a private one, once, and gives its name there.</summary>
  private string Added(string name, IReadOnlyList<IrFunction> functions) {
    if (!this._added.TryGetValue(name, out var function))
      this._added[name] = function = functions.Single(candidate => candidate.Name == name) with { Name = this.Unused(name), IsPublic = false };

    return function.Name;
  }

  /// <summary>Whether a method decodes a string: of the overloads the one that takes a span is another method.</summary>
  private static bool IsDecoder(IMethodSymbol method)
    => method is { Name: "FromHexString" or "FromBase64String", Parameters: [{ Type.SpecialType: SpecialType.System_String }] } && method.ContainingType.ToDisplayString() == "System.Convert";

  /// <summary>A call that decodes a text; <see langword="null"/> for any other call.</summary>
  private IrExpr? Decoding(InvocationExpressionSyntax invocation, IMethodSymbol method, IrType type) {
    if (Decoded(model, invocation) is { } bytes)
      return BytesOf(type, bytes);

    return IsDecoder(method) ? new IrCall(this.Added(method.Name, _decoderFunctions.Value), type, [this.Value(invocation.ArgumentList.Arguments[0].Expression)]) : null;
  }

  /// <summary>
  /// The bytes of a constant text, decoded by the call itself or by a static method of the source that only
  /// hands its parameter on; <see langword="null"/> for any other expression and for a text .NET refuses.
  /// </summary>
  private static byte[]? Decoded(BoundModel semantics, ExpressionSyntax expression) {
    if (Encoded(semantics, expression) is { } encoded)
      return encoded;

    if (Bare(expression) is not InvocationExpressionSyntax { ArgumentList.Arguments: [{ } argument] } invocation
        || semantics.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
        || semantics.GetConstantValue(argument.Expression) is not { HasValue: true, Value: string text })
      return null;

    if ((IsDecoder(method) ? method : HandedOnTo(semantics, method)) is not { } decoder)
      return null;

    try {
      return decoder.Name == "FromHexString" ? System.Convert.FromHexString(text) : System.Convert.FromBase64String(text);
    } catch (FormatException) {
      // The function of the module throws when the source does.
      return null;
    }
  }

  /// <summary>The decoding method a static method of the source hands its one parameter to and does nothing else.</summary>
  private static IMethodSymbol? HandedOnTo(BoundModel semantics, IMethodSymbol method) {
    if (method is not { IsStatic: true, Parameters: [{ } parameter], DeclaringSyntaxReferences: [{ } reference] } || reference.GetSyntax() is not MethodDeclarationSyntax declaration)
      return null;

    var value = declaration switch {
      { ExpressionBody: { } arrow } => arrow.Expression,
      { Body.Statements: [ReturnStatementSyntax returned] } => returned.Expression,
      _ => null
    };
    if (value is not InvocationExpressionSyntax { ArgumentList.Arguments: [{ Expression: IdentifierNameSyntax handedOn }] } call)
      return null;

    var there = semantics.Of(declaration.SyntaxTree);
    return there.GetSymbolInfo(call).Symbol is IMethodSymbol target && IsDecoder(target) && SymbolEqualityComparer.Default.Equals(there.GetSymbolInfo(handedOn).Symbol, parameter) ? target : null;
  }

}
