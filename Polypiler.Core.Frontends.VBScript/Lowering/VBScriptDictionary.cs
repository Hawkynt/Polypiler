using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VBScript.Parsing;
using Polypiler.Core.Frontends.VisualBasic.Parsing;

namespace Polypiler.Core.Frontends.VBScript.Lowering;

/// <summary>
/// <c>Scripting.Dictionary</c> (#1846): a script that calls <c>CreateObject("Scripting.Dictionary")</c>
/// gets a class of its own, written below in VBScript, whose object the call makes. Its entries live in
/// two maps of the IR in insertion order, from the canonical text of a key to the key as given and to
/// its value; the members reach them through the built-ins <c>PlyIrDict…</c>, which the lowering takes
/// only inside this class. A key's text is <c>N</c> for <c>Null</c>, <c>S</c> and the string, in lower
/// case under text comparison, <c>S</c> alone for <c>Empty</c> as for <c>""</c>, as Microsoft's cscript
/// takes them for one key, <c>O</c> and the number of an object in the order the dictionary first saw it,
/// kept in a second dictionary made when the first object comes, so that an object is a key by identity, and <c>D</c> and the shortest digits of the
/// <c>Double</c> of a number of any subtype, so that <c>1</c>, <c>CLng(1)</c>, <c>1.0</c> and
/// <c>CByte(1)</c> are one key and <c>"1"</c> is another.
/// </summary>
internal static class VBScriptDictionary {

  /// <summary>The ProgID that makes a dictionary.</summary>
  public const string ProgId = "Scripting.Dictionary";

  /// <summary>The name the class takes unless the script already uses it.</summary>
  private const string Name = "PlyDictionary";

  /// <summary>The class, its name <c>{0}</c>: the members of cscript's dictionary, as Microsoft's cscript gives them.</summary>
  private const string Source = """
    Class {0}
      Private mode
      Private seen

      Private Sub Class_Initialize()
        mode = 0
      End Sub

      Private Function ObjectNumber(o)
        Dim i, all
        If IsEmpty(seen) Then Set seen = New {0}
        all = seen.Items
        For i = 0 To UBound(all)
          If all(i) Is o Then
            ObjectNumber = i
            Exit Function
          End If
        Next
        ObjectNumber = seen.Count
        seen.Add ObjectNumber, o
      End Function

      Private Function KeyText(k)
        Dim number
        Select Case VarType(k)
          Case 0
            KeyText = "S"
          Case 1
            KeyText = "N"
          Case 8
            If mode = 0 Then
              KeyText = "S" & k
            Else
              KeyText = "S" & LCase(k)
            End If
          Case 2, 3, 4, 5, 6, 7, 11, 17
            number = CDbl(k)
            If number = 0 Then
              KeyText = "D0"
            Else
              KeyText = "D" & PlyIrDictNumber(number)
            End If
          Case 9
            KeyText = "O" & ObjectNumber(k)
          Case Else
            Err.Raise 5
        End Select
      End Function

      Public Sub Add(k, v)
        Dim t
        t = KeyText(k)
        If PlyIrDictHas(t) Then Err.Raise 457
        PlyIrDictPut t, k, v
      End Sub

      Public Default Property Get Item(k)
        Dim t
        t = KeyText(k)
        If Not PlyIrDictHas(t) Then PlyIrDictPut t, k, Empty
        If IsObject(PlyIrDictGet(t)) Then
          Set Item = PlyIrDictGet(t)
        Else
          Item = PlyIrDictGet(t)
        End If
      End Property

      Public Property Let Item(k, v)
        PlyIrDictPut KeyText(k), k, v
      End Property

      Public Property Set Item(k, v)
        PlyIrDictPut KeyText(k), k, v
      End Property

      Public Function Exists(k)
        Exists = PlyIrDictHas(KeyText(k))
      End Function

      Public Property Get Count()
        Count = PlyIrDictCount()
      End Property

      Public Sub Remove(k)
        Dim t
        t = KeyText(k)
        If Not PlyIrDictHas(t) Then Err.Raise 32811
        PlyIrDictRemove t
      End Sub

      Public Sub RemoveAll()
        PlyIrDictClear
      End Sub

      Public Function Keys()
        Keys = PlyIrDictKeys()
      End Function

      Public Function Items()
        Items = PlyIrDictItems()
      End Function

      Public Property Let Key(k, renamed)
        Dim t, n
        t = KeyText(k)
        If Not PlyIrDictHas(t) Then Err.Raise 32811
        n = KeyText(renamed)
        If n <> t Then
          If PlyIrDictHas(n) Then Err.Raise 457
        End If
        PlyIrDictRename t, n, renamed
      End Property

      Public Property Get CompareMode()
        CompareMode = mode
      End Property

      Public Property Let CompareMode(v)
        If PlyIrDictCount() > 0 Then Err.Raise 5
        mode = CLng(v)
      End Property
    End Class
    """;

  /// <summary>
  /// The module with the class of the dictionary added where the script creates one, and the class's
  /// name; the module itself and <see langword="null"/> where it creates none.
  /// </summary>
  /// <param name="module">The script as a classic module.</param>
  /// <param name="fileName">The script's file, which diagnostics of the class would name.</param>
  /// <returns>The module and the name of the class, if any.</returns>
  public static (VbaModule Module, string? Class) Added(VbaModule module, string fileName) {
    if (!Creates(module))
      return (module, null);

    var taken = new HashSet<string>(module.Declarations.SelectMany(Names), StringComparer.OrdinalIgnoreCase);
    var name = Name;
    for (var suffix = 2; taken.Contains(name); ++suffix)
      name = Name + suffix;

    var diagnostics = new List<Diagnostic>();
    var text = Source.Replace("{0}", name, StringComparison.Ordinal);
    var program = VBScriptParser.Parse(fileName, VBScriptLexer.Tokenize(fileName, text, diagnostics), diagnostics);
    var classic = VBScriptClassic.Module(program, VBScriptContracts.Parse(fileName, null, _ => null, diagnostics));
    return (module with { Declarations = [.. module.Declarations, .. classic.Declarations.OfType<VbaClassDeclaration>()] }, name);
  }

  /// <summary>Whether a call is <c>CreateObject</c> of the dictionary's ProgID as a literal, matched without case.</summary>
  /// <param name="call">The call.</param>
  /// <returns><see langword="true"/> for a call that makes a dictionary.</returns>
  public static bool IsCreation(VbaCall call)
    => call is { Target: VbaName { Name: var called }, Arguments: [VbaString { Value: var progId }] }
      && string.Equals(called, "CreateObject", StringComparison.OrdinalIgnoreCase) && string.Equals(progId, ProgId, StringComparison.OrdinalIgnoreCase);

  /// <summary>Whether a part of the module's syntax creates a dictionary.</summary>
  private static bool Creates(object? node) => node switch {
    null or string => false,
    VbaCall call when IsCreation(call) => true,
    System.Collections.IEnumerable items => items.Cast<object?>().Any(Creates),
    _ => node.GetType().Namespace == typeof(VbaNode).Namespace
      && node.GetType().GetProperties().Any(property => property.GetIndexParameters().Length == 0 && Creates(property.GetValue(node)))
  };

  /// <summary>The names a declaration of the module takes.</summary>
  private static IEnumerable<string> Names(VbaDeclaration declaration) => declaration switch {
    VbaClassDeclaration type => [type.Name],
    VbaProcedure procedure => [procedure.Name],
    VbaVariableDeclaration variables => variables.Variables.Select(variable => variable.Name),
    VbaConstDeclaration constant => [constant.Name],
    _ => []
  };

}
