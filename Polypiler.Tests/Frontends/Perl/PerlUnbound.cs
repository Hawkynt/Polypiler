using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Polypiler.Core.Frontends.Perl.Ast;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// A tree with the entries of package variables (#1945) taken off its variables, for the tests that state the
/// shape of a parse with <c>new PerlVariable(sigil, name, null)</c>: an entry is an object of the parser's own,
/// which no expected tree can hold. The lexicals of <c>my</c>, <c>our</c> and <c>state</c> stay.
/// </summary>
internal static class PerlUnbound {

  /// <summary>The document without its package entries.</summary>
  public static PerlDocument Of(PerlDocument document) => (PerlDocument)Strip(document);

  private static object Strip(object node) {
    if (node is PerlVariable { Lexical.Kind: PerlDeclarator.Package } variable)
      return variable with { Lexical = null };
    var clone = node.GetType().GetMethod("<Clone>$")!.Invoke(node, null)!;
    foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.CanWrite && property.GetIndexParameters().Length == 0)) {
      var value = property.GetValue(node);
      if (value is PerlNode child)
        property.SetValue(clone, Strip(child));
      else if (value is IList list && Element(property.PropertyType) is { } element) {
        var copy = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
        foreach (var item in list)
          copy.Add(item is PerlNode nested ? Strip(nested) : item);
        property.SetValue(clone, copy);
      }
    }
    return clone;
  }

  /// <summary>The element type of a list of nodes, or <see langword="null"/> for any other type.</summary>
  private static Type? Element(Type type)
    => type.IsGenericType && type.GetGenericArguments() is [var element] && typeof(PerlNode).IsAssignableFrom(element) ? element : null;

}
