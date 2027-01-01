using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

namespace Polypiler.Core.Syntax.Generator {

  /// <summary>
  /// The members of newer .NET the generator uses and netstandard2.0 lacks, with the meaning they have
  /// there: the compiler host that runs a source generator loads only netstandard2.0.
  /// </summary>
  internal static class Polyfills {

    extension(ArgumentNullException) {

      /// <summary>Throws where <paramref name="argument"/> is null.</summary>
      public static void ThrowIfNull(object? argument, [CallerArgumentExpression(nameof(argument))] string? paramName = null) {
        if (argument is null)
          throw new ArgumentNullException(paramName);
      }

    }

    extension(string text) {

      /// <summary>Whether the text starts with the character.</summary>
      public bool StartsWith(char value) => text.Length > 0 && text[0] == value;

      /// <summary>Whether the text ends with the character.</summary>
      public bool EndsWith(char value) => text.Length > 0 && text[text.Length - 1] == value;

      /// <summary>Replaces every occurrence; every caller compares ordinally, as netstandard2.0's <c>Replace</c> does.</summary>
      public string Replace(string oldValue, string newValue, StringComparison _) => text.Replace(oldValue, newValue);

      /// <summary>The first index of the character; every caller compares ordinally, as netstandard2.0's <c>IndexOf</c> does.</summary>
      public int IndexOf(char value, StringComparison _) => text.IndexOf(value);

      /// <summary>Whether the text contains the character; every caller compares ordinally.</summary>
      public bool Contains(char value, StringComparison _) => text.IndexOf(value) >= 0;

      /// <summary>The parts between the separators, empty parts kept.</summary>
      public string[] Split(string separator) => text.Split([separator], StringSplitOptions.None);

      /// <summary>
      /// The text with CR LF and CR replaced; a grammar is ASCII text, so the other separators of .NET's
      /// <c>ReplaceLineEndings</c> (NEL, LS, PS, FF) do not occur in it.
      /// </summary>
      public string ReplaceLineEndings(string replacement) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", replacement);

    }

    extension<TKey, TValue>(Dictionary<TKey, TValue> dictionary) where TKey : notnull {

      /// <summary>Adds the entry where the key is absent; whether it did.</summary>
      public bool TryAdd(TKey key, TValue value) {
        if (dictionary.ContainsKey(key))
          return false;

        dictionary.Add(key, value);
        return true;
      }

    }

    extension<T>(IEnumerable<T> source) {

      /// <summary>The items as a set with the comparer.</summary>
      public HashSet<T> ToHashSet(IEqualityComparer<T>? comparer) => new(source, comparer);

      /// <summary>The items in the comparer's order, a stable sort.</summary>
      public IOrderedEnumerable<T> Order(IComparer<T> comparer) => source.OrderBy(item => item, comparer);

      /// <summary>The least item by the comparer; the default where there is none.</summary>
      public T? Min(IComparer<T> comparer) => source.Order(comparer).FirstOrDefault();

      /// <summary>The items in their default order, a stable sort.</summary>
      public IOrderedEnumerable<T> Order() => source.OrderBy(item => item, Comparer<T>.Default);

    }

    extension<TKey, TValue>(KeyValuePair<TKey, TValue> pair) {

      /// <summary>The key and the value.</summary>
      public void Deconstruct(out TKey key, out TValue value) {
        key = pair.Key;
        value = pair.Value;
      }

    }

    extension<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> dictionary) {

      /// <summary>The value of the key; the default where the key is absent.</summary>
      public TValue? GetValueOrDefault(TKey key) => dictionary.TryGetValue(key, out var value) ? value : default;

      /// <summary>The value of the key; <paramref name="defaultValue"/> where the key is absent.</summary>
      public TValue GetValueOrDefault(TKey key, TValue defaultValue) => dictionary.TryGetValue(key, out var value) ? value : defaultValue;

    }

    extension(char) {

      /// <summary>Whether the character is an ASCII digit.</summary>
      public static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

      /// <summary>Whether the character is an ASCII letter.</summary>
      public static bool IsAsciiLetter(char c) => (c | 0x20) is >= 'a' and <= 'z';

      /// <summary>Whether the character is an ASCII letter or digit.</summary>
      public static bool IsAsciiLetterOrDigit(char c) => char.IsAsciiLetter(c) || char.IsAsciiDigit(c);

    }

    extension(StringBuilder builder) {

      /// <summary>Appends the interpolated text formatted with the provider.</summary>
      public StringBuilder Append(IFormatProvider provider, FormattableString value) => builder.Append(value.ToString(provider));

    }

  }

}

namespace System.Collections.Generic {

  /// <summary>Compares objects by reference.</summary>
  internal sealed class ReferenceEqualityComparer : IEqualityComparer<object> {

    /// <summary>The comparer.</summary>
    public static ReferenceEqualityComparer Instance { get; } = new();

    /// <summary>Whether the two are the same object.</summary>
    public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

    /// <summary>The identity hash of the object.</summary>
    public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);

  }

}

namespace System.Runtime.CompilerServices {

  /// <summary>Lets the compiler emit <c>init</c> accessors.</summary>
  internal static class IsExternalInit { }

  /// <summary>Lets the compiler pass an argument's expression.</summary>
  /// <param name="parameterName">The parameter whose expression is passed.</param>
  [AttributeUsage(AttributeTargets.Parameter)]
  internal sealed class CallerArgumentExpressionAttribute(string parameterName) : Attribute {

    /// <summary>The parameter whose expression is passed.</summary>
    public string ParameterName { get; } = parameterName;

  }

  /// <summary>Lets the compiler emit <c>required</c> members.</summary>
  [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
  internal sealed class RequiredMemberAttribute : Attribute { }

  /// <summary>Lets the compiler mark what needs a feature of its own.</summary>
  /// <param name="featureName">The feature.</param>
  [AttributeUsage(AttributeTargets.All, AllowMultiple = true, Inherited = false)]
  internal sealed class CompilerFeatureRequiredAttribute(string featureName) : Attribute {

    /// <summary>The feature.</summary>
    public string FeatureName { get; } = featureName;

  }

}
