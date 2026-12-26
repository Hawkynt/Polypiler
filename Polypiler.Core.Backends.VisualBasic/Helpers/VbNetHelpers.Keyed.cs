namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>The lookups of a <c>Dictionary</c> that Visual Basic has no expression for (#3343).</summary>
public static partial class VbNetHelpers {

  /// <summary><c>PlyFindValue(Of TKey, TValue)(map, key)</c>: the value of a key of a map of values, <c>Nothing</c> where it is absent.</summary>
  public const string FindValue = "PlyFindValue";

  /// <summary><c>PlyFind(Of TKey, TValue)(map, key)</c>: the value of a key of a map of references, <c>Nothing</c> where it is absent.</summary>
  public const string Find = "PlyFind";

  /// <summary><c>PlyTryAdd(map, key, value)</c>: <c>Dictionary.TryAdd</c> where the framework lacks it.</summary>
  public const string TryAdd = "PlyTryAdd";

  /// <summary>The name of the dictionary of a type of keys and one of values.</summary>
  /// <param name="key">The name of the type of the keys.</param>
  /// <param name="value">The name of the type of the values.</param>
  /// <returns><c>System.Collections.Generic.Dictionary(Of K, V)</c>.</returns>
  public static string DictionaryOf(string key, string value) => $"System.Collections.Generic.Dictionary(Of {key}, {value})";

  private static VnMethod FindDeclaration(string name) => new("Private", name, [new("map", DictionaryOf("TKey", "TValue")), new("key", "TKey")], name == FindValue ? "TValue?" : "TValue", [
    new VnDim("value", "TValue", L("Nothing")),
    When(Of(N("map"), "TryGetValue", N("key"), N("value")), new VnReturn(N("value"))),
    new VnReturn(L("Nothing"))
  ]) { TypeParameter = "TKey, TValue As " + (name == FindValue ? "Structure" : "Class") };

  private static VnMethod TryAddDeclaration() => new("Private", TryAdd, [new("map", DictionaryOf("TKey", "TValue")), new("key", "TKey"), new("value", "TValue")], "Boolean", [
    When(Of(N("map"), "ContainsKey", N("key")), new VnReturn(L("False"))),
    new VnCallStatement(Of(N("map"), "Add", N("key"), N("value"))),
    new VnReturn(L("True"))
  ]) { TypeParameter = "TKey, TValue" };

}
