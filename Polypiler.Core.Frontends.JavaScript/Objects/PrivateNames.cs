using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The private names of the classes of a file (#4762). ECMAScript gives each class body a private name of its own for
/// each <c>#name</c> it declares (ECMA-262 §15.7), which the code inside that body alone can write. A class whose base
/// class declares the same name has a second one: its key is <c>#name</c> with the class behind it, so that a look-up
/// through the lineage of an object never takes the one for the other, whatever class the object is of.
/// </summary>
internal static partial class PrivateNames {

  /// <summary>What stands between a name and its class in a key: a character no name of a source has.</summary>
  private const char _Separator = '\u001F';

  /// <summary>The key of a private name: <c>#name</c>, with the class that declares it where a base class has one of that name.</summary>
  public static string KeyOf(PrivateIdentifier name) => name.UserData is string key ? key : "#" + name.Name;

  /// <summary>A key as the source spells it, without the class that declares it.</summary>
  public static string Spelled(string key) => key.IndexOf(_Separator) is >= 0 and var end ? key[..end] : key;

  /// <summary>
  /// The name of a private method or accessor in the IR: <c>_name</c>, and <c>_name$Class</c> where a base class has the name as
  /// well. Two methods of one name along a lineage are one to a target that looks methods up by name in the class of the object,
  /// as the JVM does; a field is found by the class that declares it everywhere and stays <c>_name</c> in both.
  /// </summary>
  public static string MethodName(string key) => "_" + key[1..].Replace(_Separator, '$');

  /// <summary>Whether a key names the class that declares it, as a base class has the name as well.</summary>
  public static bool IsOwned(string key) => key.Contains(_Separator);

  /// <summary>A text with every key in it as the source spells it.</summary>
  public static string SpelledIn(string text) => text.Contains(_Separator) ? Owners().Replace(text, "") : text;

  /// <summary>Settles the key of every private name in the classes of a file, before any is read.</summary>
  public static void Resolve(Program program) {
    var classes = new Dictionary<string, ClassDeclaration>();
    foreach (var statement in program.Body)
      if ((statement is ExportNamedDeclaration { Declaration: var exported } ? exported : statement as Declaration) is ClassDeclaration { Id.Name: var name } declaration)
        classes.TryAdd(name, declaration);

    foreach (var (name, declaration) in classes) {
      var inherited = new HashSet<string>();
      var seen = new HashSet<ClassDeclaration> { declaration };
      for (var above = Above(declaration); above is not null && seen.Add(above); above = Above(above))
        inherited.UnionWith(Declared(above.Body));

      inherited.IntersectWith(Declared(declaration.Body));
      if (inherited.Count > 0)
        Own(declaration.Body, name, inherited);
    }

    ClassDeclaration? Above(ClassDeclaration declaration) => declaration.SuperClass is Identifier { Name: var name } ? classes.GetValueOrDefault(name) : null;
  }

  private static IEnumerable<string> Declared(ClassBody body)
    => body.Body.OfType<ClassProperty>().Select(member => member.Key).OfType<PrivateIdentifier>().Select(name => name.Name);

  /// <summary>Gives the uses of some names their class; a class inside that declares one of them has it for itself.</summary>
  private static void Own(Node node, string owner, IReadOnlySet<string> names) {
    foreach (var child in node.ChildNodes)
      switch (child) {
        case PrivateIdentifier name when names.Contains(name.Name):
          name.UserData = $"#{name.Name}{_Separator}{owner}";
          break;
        case ClassBody inner:
          Own(inner, owner, names.Except(Declared(inner)).ToHashSet());
          break;
        default:
          Own(child, owner, names);
          break;
      }
  }

  [GeneratedRegex("\u001F[\\p{L}\\p{Nl}\\p{Mn}\\p{Mc}\\p{Nd}\\p{Pc}$\u200C\u200D]*")]
  private static partial Regex Owners();

}
