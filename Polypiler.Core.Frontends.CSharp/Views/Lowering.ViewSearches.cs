using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The searches of <c>MemoryExtensions</c> (#3933), of integers: <c>IndexOf</c> of a value or of a run of values,
/// <c>LastIndexOf</c>, <c>IndexOfAny(a, b)</c>, <c>IndexOfAnyExcept</c>, <c>Contains</c> and <c>CommonPrefixLength</c>. Each is a
/// call of a private function of the module, one per member and element type.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The element types, as .NET and as C# name them.</summary>
  private static readonly Dictionary<string, string> _searchedTypes = new() {
    ["SByte"] = "sbyte", ["Byte"] = "byte", ["Int16"] = "short", ["UInt16"] = "ushort", ["Int32"] = "int", ["UInt32"] = "uint", ["Int64"] = "long", ["UInt64"] = "ulong"
  };

  private static readonly ConcurrentDictionary<string, IReadOnlyList<IrFunction>> _searches = new();

  /// <summary>The searches of one element type, in the subset of C# this frontend imports.</summary>
  private static string SearchSource(string name, string keyword) => $$"""
    using System;
    public static class Searches {
      public static int IndexOf{{name}}(ReadOnlySpan<{{keyword}}> span, {{keyword}} value) {
        for (var i = 0; i < span.Length; ++i)
          if (span[i] == value)
            return i;

        return -1;
      }

      public static int LastIndexOf{{name}}(ReadOnlySpan<{{keyword}}> span, {{keyword}} value) {
        for (var i = span.Length - 1; i >= 0; --i)
          if (span[i] == value)
            return i;

        return -1;
      }

      public static int IndexOfAny{{name}}(ReadOnlySpan<{{keyword}}> span, {{keyword}} value0, {{keyword}} value1) {
        for (var i = 0; i < span.Length; ++i)
          if (span[i] == value0 || span[i] == value1)
            return i;

        return -1;
      }

      public static int IndexOfAnyExcept{{name}}(ReadOnlySpan<{{keyword}}> span, {{keyword}} value) {
        for (var i = 0; i < span.Length; ++i)
          if (span[i] != value)
            return i;

        return -1;
      }

      public static bool Contains{{name}}(ReadOnlySpan<{{keyword}}> span, {{keyword}} value) {
        for (var i = 0; i < span.Length; ++i)
          if (span[i] == value)
            return true;

        return false;
      }

      public static int IndexOfRun{{name}}(ReadOnlySpan<{{keyword}}> span, ReadOnlySpan<{{keyword}}> run) {
        var last = span.Length - run.Length;
        for (var i = 0; i <= last; ++i) {
          var length = 0;
          while (length < run.Length && span[i + length] == run[length])
            ++length;

          if (length == run.Length)
            return i;
        }

        return -1;
      }

      public static int CommonPrefixLength{{name}}(ReadOnlySpan<{{keyword}}> span, ReadOnlySpan<{{keyword}}> other) {
        var count = Math.Min(span.Length, other.Length);
        var length = 0;
        while (length < count && span[length] == other[length])
          ++length;

        return length;
      }
    }
    """;

  /// <summary>A search of a view for values, or for a run of values another view holds.</summary>
  private IrCall ViewSearch(InvocationExpressionSyntax invocation, IMethodSymbol method, IrType type, List<ExpressionSyntax> operands) {
    var element = method.TypeArguments[0];
    if (!_searchedTypes.TryGetValue(element.Name, out var keyword) || element.TypeKind == TypeKind.Enum)
      throw new UnsupportedException(invocation, $"MemoryExtensions.{method.Name} of {element.ToDisplayString()}");

    // The parameters of the definition behind the span: values, or one more span.
    var sought = method.OriginalDefinition.Parameters.TakeLast(operands.Count - 1).ToList();
    var isRun = sought is [{ Type: INamedTypeSymbol other }] && ViewKind(other) is not null;
    if (isRun != method.Name is "CommonPrefixLength" && method.Name != "IndexOf" || !isRun && sought.Any(parameter => parameter.Type is not ITypeParameterSymbol))
      throw new UnsupportedException(invocation, $"MemoryExtensions.{method.Name} of a set of values or with a comparer");

    var name = $"{method.Name}{(isRun && method.Name == "IndexOf" ? "Run" : "")}{element.Name}";
    var functions = _searches.GetOrAdd(element.Name, key => CSharpFrontend.Import("Searches.cs", SearchSource(key, keyword)).Module!.Functions);
    var view = IrType.ReadOnlySpan(this.Map(element, invocation));
    return new(this.Added(name, functions), type, [ToView(this.AsView(operands[0]), view), .. operands.Skip(1).Select(operand => isRun ? ToView(this.AsView(operand), view) : this.Value(operand))]);
  }

}
