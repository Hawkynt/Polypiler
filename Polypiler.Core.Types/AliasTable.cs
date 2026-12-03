using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Types;

/// <summary>
/// The names languages give types, by namespace: <c>csharp:uint</c>, <c>c:uint32_t</c>, <c>pb:DWORD</c>
/// (#133). An alias names a type; it never makes one. Names are compared ordinally, as their language
/// spells them, and never case-insensitively.
/// </summary>
public sealed class AliasTable {

  private readonly SortedDictionary<string, Dictionary<string, TypeId>> _namespaces = new(StringComparer.Ordinal);

  /// <summary>Whether a text is a namespace: a lower-case ASCII letter, then lower-case letters, digits and <c>_</c>.</summary>
  /// <param name="text">The text.</param>
  /// <returns>Whether it is a namespace.</returns>
  public static bool IsNamespace(string? text)
    => !string.IsNullOrEmpty(text) && text[0] is >= 'a' and <= 'z' && text.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

  /// <summary>Whether a text is an alias name: not empty, without <c>:</c> and without white space at either end.</summary>
  /// <param name="text">The text.</param>
  /// <returns>Whether it is an alias name.</returns>
  public static bool IsName(string? text)
    => !string.IsNullOrEmpty(text) && !text.Contains(':') && !char.IsWhiteSpace(text[0]) && !char.IsWhiteSpace(text[^1]);

  /// <summary>The namespaces, in ordinal order.</summary>
  public IEnumerable<string> Namespaces => this._namespaces.Keys;

  /// <summary>Adds an alias.</summary>
  /// <param name="ns">The namespace.</param>
  /// <param name="name">The name in it.</param>
  /// <param name="target">The type it names.</param>
  /// <returns>Whether it was added; <see langword="false"/> when the namespace already has the name.</returns>
  public bool Add(string ns, string name, TypeId target) {
    if (!this._namespaces.TryGetValue(ns, out var names))
      this._namespaces.Add(ns, names = new(StringComparer.Ordinal));
    return names.TryAdd(name, target);
  }

  /// <summary>The type a name of a namespace names, or <see langword="null"/>.</summary>
  /// <param name="ns">The namespace.</param>
  /// <param name="name">The name.</param>
  /// <returns>The type, or <see langword="null"/>.</returns>
  public TypeId? Find(string ns, string name)
    => this._namespaces.TryGetValue(ns, out var names) && names.TryGetValue(name, out var target) ? target : null;

  /// <summary>Every namespace that has a name, with the type it names there, in ordinal order of the namespaces.</summary>
  /// <param name="name">The name.</param>
  /// <returns>The namespaces and their types.</returns>
  public IReadOnlyList<(string Namespace, TypeId Target)> Candidates(string name)
    => [.. this._namespaces.Where(entry => entry.Value.ContainsKey(name)).Select(entry => (entry.Key, entry.Value[name]))];

}
