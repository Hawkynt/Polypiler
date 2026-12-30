using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// <c>Scripting.Dictionary</c> (#1846): the class of the frontend's own that a script creating one
/// carries (<see cref="Dictionary"/>), whose object <c>CreateObject("Scripting.Dictionary")</c> makes.
/// Besides the fields its source declares it has two maps of the IR in insertion order, from the
/// canonical text of a key to the key as given and to the value. Its members reach them through the
/// built-ins <c>PlyIrDict…</c>, which only a procedure of that class names: <c>PlyIrDictHas</c>,
/// <c>PlyIrDictGet</c>, <c>PlyIrDictCount</c>, <c>PlyIrDictKeys</c>, <c>PlyIrDictItems</c> and
/// <c>PlyIrDictNumber</c> as values, <c>PlyIrDictPut</c>, <c>PlyIrDictRemove</c>,
/// <c>PlyIrDictClear</c> and <c>PlyIrDictRename</c> as statements. <c>For Each</c> over a dictionary
/// walks a copy of its keys; <c>TypeName</c> of one is <c>Dictionary</c>.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The name of the class of the dictionary a script creates, which the frontend added to the module; <see langword="null"/> where it creates none.</summary>
  public string? Dictionary { get; init; }

  /// <summary>The class of the dictionary, once the classes are named.</summary>
  private ClassInfo? _dictionary;

  /// <summary>The map from the text of a key to the key as given.</summary>
  private IrField? _dictionaryKeys;

  /// <summary>The map from the text of a key to its value.</summary>
  private IrField? _dictionaryItems;

  /// <summary>The type of both maps: from a key's text to a <c>Variant</c>, in insertion order.</summary>
  private static readonly IrType _dictionaryMap = IrType.Map(IrType.String, IrType.Variant, MapOrder.Insertion);

  /// <summary>Whether the procedure being lowered is a member of the dictionary's class, which alone names the built-ins of its maps.</summary>
  private bool InDictionary => this._dictionary is { } dictionary && ReferenceEquals(this._class, dictionary);

  /// <summary>
  /// The name <c>TypeName</c> gives an object of a class: <c>Dictionary</c> for the dictionary's,
  /// <c>FileSystemObject</c> and <c>TextStream</c> for those of the file system (#1852), <c>ArrayList</c>
  /// for the ArrayList's (#1890), <c>Folder</c>, <c>File</c>, <c>Folders</c> and <c>Files</c> for the file
  /// system's objects (#1942), the class's own otherwise.
  /// </summary>
  private string TypeNameOf(ClassInfo info)
    => ReferenceEquals(info, this._dictionary) ? "Dictionary"
      : ReferenceEquals(info, this._fileSystem) ? "FileSystemObject"
      : ReferenceEquals(info, this._textStream) ? "TextStream"
      : ReferenceEquals(info, this._adoStream) ? "Stream"
      : ReferenceEquals(info, this._arrayList) ? "ArrayList"
      : this.RegExpTypeName(info) ?? this.FileObjectTypeName(info) ?? info.Type.Name;

  /// <summary>The maps of the dictionary's class, added to its fields.</summary>
  private void DictionaryFields(ClassInfo info, List<IrField> fields) {
    if (!ReferenceEquals(info, this._dictionary))
      return;
    this._dictionaryKeys = new IrField("plyKeys", _dictionaryMap, false) { Visibility = IrVisibility.Private };
    this._dictionaryItems = new IrField("plyItems", _dictionaryMap, false) { Visibility = IrVisibility.Private };
    fields.Add(this._dictionaryKeys);
    fields.Add(this._dictionaryItems);
  }

  /// <summary>The new maps the constructor of the dictionary's class gives its object.</summary>
  private IEnumerable<IrStmt> DictionaryInitial(ClassInfo info, IrLocal me) {
    if (!ReferenceEquals(info, this._dictionary))
      return [];
    return [
      new IrFieldStore(new IrLocalRef(me), this._dictionaryKeys!, new IrCollection(IrCollectionOp.MapNew, _dictionaryMap, [])),
      new IrFieldStore(new IrLocalRef(me), this._dictionaryItems!, new IrCollection(IrCollectionOp.MapNew, _dictionaryMap, []))
    ];
  }

  /// <summary>
  /// <c>CreateObject</c> in a script: a new dictionary for the ProgID <c>Scripting.Dictionary</c> and a
  /// new file system for <c>Scripting.FileSystemObject</c> (#1852) and a new ArrayList for
  /// <c>System.Collections.ArrayList</c> (#1890), each as a literal matched without
  /// case; any other ProgID, and one that is no literal, is refused by name.
  /// </summary>
  private VbaValue CreateObject(IReadOnlyList<VbaExpr> arguments, int line) {
    if (arguments is not [VbaString { Value: var progId }])
      throw this.Unsupported(line, "CreateObject of a ProgID that is no string literal");
    if (this.Created(progId) is not { } created)
      throw this.Unsupported(line, $"CreateObject(\"{progId}\")");
    return this.ObjectExpression(new VbaNew(created.Type.Name, line));
  }

  /// <summary>The class whose object <c>CreateObject</c> of a ProgID makes, matched without case; <see langword="null"/> for one the script carries no class of.</summary>
  private ClassInfo? Created(string progId)
    => string.Equals(progId, "Scripting.Dictionary", StringComparison.OrdinalIgnoreCase) ? this._dictionary
      : string.Equals(progId, "Scripting.FileSystemObject", StringComparison.OrdinalIgnoreCase) ? this._fileSystem
      : string.Equals(progId, "ADODB.Stream", StringComparison.OrdinalIgnoreCase) ? this._adoStream
      : string.Equals(progId, "System.Collections.ArrayList", StringComparison.OrdinalIgnoreCase) ? this._arrayList
      : string.Equals(progId, "VBScript.RegExp", StringComparison.OrdinalIgnoreCase) ? this._regExp
      : null;

  /// <summary>The maps of the object a member of the dictionary runs on.</summary>
  private IrExpr Keys(IrExpr receiver) => new IrFieldLoad(receiver, this._dictionaryKeys!);

  private IrExpr Items(IrExpr receiver) => new IrFieldLoad(receiver, this._dictionaryItems!);

  /// <summary>A built-in of the dictionary's maps that gives a value, on the object the member runs on.</summary>
  private VbaValue DictionaryValue(string key, IReadOnlyList<VbaExpr> arguments, int line) {
    var me = new IrLocalRef(this._me!);
    IrExpr Text(int index) => this.Coerce(this.Expression(arguments[index]), VbaType.String, line);
    return key switch {
      "plyirdicthas" => new(new IrCollection(IrCollectionOp.MapContainsKey, IrType.Bool, [this.Items(me), Text(0)]), VbaType.Boolean),
      "plyirdictget" => new(new IrCollection(IrCollectionOp.MapGet, IrType.Variant, [this.Items(me), Text(0)]), VbaType.Variant) { Tags = this.Outside },
      "plyirdictcount" => new(new IrCollection(IrCollectionOp.MapCount, IrType.I32, [this.Items(me)]), VbaType.Long),
      "plyirdictkeys" => new(this.DictionaryArray(this.Keys(me)), _sequence),
      "plyirdictitems" => new(this.DictionaryArray(this.Items(me)), _sequence),
      _ => new(new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [this.Coerce(this.Expression(arguments[0]), VbaType.Double, line)]), VbaType.String)
    };
  }

  /// <summary>A new array of the values of a map, in its order.</summary>
  private IrExpr DictionaryArray(IrExpr map) {
    var held = this.Temporary(_dictionaryMap, map);
    var array = this.Temporary(_sequence.Ir, NewArray(_sequence, new IrCollection(IrCollectionOp.MapCount, IrType.I32, [new IrLocalRef(held)])));
    var index = this.Temporary(IrType.I32, I32(0));
    var value = new IrLocal($"ply{++this._temporaries}", IrType.Variant);
    this._declared.Add(value);
    this._pending.Add(new IrForEachCollection(new IrLocalRef(held), EnumerationMode.Checked, null, value, new IrBlock([
      new IrStore(new IrLocalRef(array), new IrLocalRef(index), new IrLocalRef(value)),
      new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), I32(1)))
    ])));
    return new IrLocalRef(array);
  }

  /// <summary>A built-in of the dictionary's maps called as a statement.</summary>
  private List<IrStmt> DictionaryStatement(string name, VbaCallStatement call) {
    var me = new IrLocalRef(this._me!);
    IrExpr Text(int index) => this.Coerce(this.Expression(call.Arguments[index]), VbaType.String, call.Line);
    switch (name.ToLowerInvariant()) {
      case "plyirdictput":
        // A key present keeps the key it was given first, as cscript's text comparison shows.
        var text = this.Temporary(IrType.String, Text(0));
        var given = this.Box(this.Expression(call.Arguments[1]), call.Line);
        var value = this.Box(this.Expression(call.Arguments[2]), call.Line);
        return [
          new IrExprStmt(new IrCollection(IrCollectionOp.MapTryAdd, IrType.Bool, [this.Keys(me), new IrLocalRef(text), given])),
          new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [this.Items(me), new IrLocalRef(text), value]))
        ];
      case "plyirdictremove":
        var removed = this.Temporary(IrType.String, Text(0));
        return [
          new IrExprStmt(new IrCollection(IrCollectionOp.MapRemove, IrType.Bool, [this.Keys(me), new IrLocalRef(removed)])),
          new IrExprStmt(new IrCollection(IrCollectionOp.MapRemove, IrType.Bool, [this.Items(me), new IrLocalRef(removed)]))
        ];
      case "plyirdictclear":
        return [
          new IrExprStmt(new IrCollection(IrCollectionOp.MapClear, IrType.Void, [this.Keys(me)])),
          new IrExprStmt(new IrCollection(IrCollectionOp.MapClear, IrType.Void, [this.Items(me)]))
        ];
      default:
        return this.Rename(me, Text(0), Text(1), this.Box(this.Expression(call.Arguments[2]), call.Line));
    }
  }

  /// <summary>
  /// <c>Key(k) = renamed</c>: new maps of the same entries in the same order, the key of the text
  /// <paramref name="from"/> replaced by <paramref name="renamed"/> under the text <paramref name="to"/>.
  /// </summary>
  private List<IrStmt> Rename(IrExpr me, IrExpr from, IrExpr to, IrExpr renamed) {
    var old = this.Temporary(IrType.String, from);
    var fresh = this.Temporary(IrType.String, to);
    var key = this.Temporary(IrType.Variant, renamed);
    var keys = this.Temporary(_dictionaryMap, new IrCollection(IrCollectionOp.MapNew, _dictionaryMap, []));
    var items = this.Temporary(_dictionaryMap, new IrCollection(IrCollectionOp.MapNew, _dictionaryMap, []));
    var text = new IrLocal($"ply{++this._temporaries}", IrType.String);
    var given = new IrLocal($"ply{++this._temporaries}", IrType.Variant);
    this._declared.Add(text);
    this._declared.Add(given);
    IrStmt Put(IrLocal map, IrExpr at, IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [new IrLocalRef(map), at, value]));
    var item = new IrCollection(IrCollectionOp.MapGet, IrType.Variant, [this.Items(me), new IrLocalRef(text)]);
    return [
      new IrForEachCollection(this.Keys(me), EnumerationMode.Checked, text, given, new IrBlock([
        new IrIf(new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [new IrLocalRef(text), new IrLocalRef(old)]),
          new IrBlock([Put(keys, new IrLocalRef(fresh), new IrLocalRef(key)), Put(items, new IrLocalRef(fresh), item)]),
          new IrBlock([Put(keys, new IrLocalRef(text), new IrLocalRef(given)), Put(items, new IrLocalRef(text), item)]))
      ])),
      new IrFieldStore(me, this._dictionaryKeys!, new IrLocalRef(keys)),
      new IrFieldStore(me, this._dictionaryItems!, new IrLocalRef(items))
    ];
  }

  /// <summary>
  /// The statements that make the holder of a <c>For Each</c> the array of a dictionary's keys where it
  /// holds a dictionary, so that the loop walks them as it walks an array.
  /// </summary>
  private List<IrStmt> DictionaryKeysOf(IrLocal holder) {
    var saved = this._pending;
    this._pending = [];
    try {
      var held = new IrVariantValue(new IrLocalRef(holder), IrVariantTag.Object) { IsTested = true };
      var dictionary = IrType.Object(this._dictionary!.Type);
      var keys = this.DictionaryArray(this.Keys(new IrCast(dictionary, held)));
      var walk = new List<IrStmt>([.. this._pending, new IrAssign(holder, Sequence(keys))]);
      var isObject = new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(new IrLocalRef(holder)), I32((int)IrVariantTag.Object));
      return [new IrIf(isObject, new IrBlock([new IrIf(new IrTypeTest(held, dictionary), new IrBlock(walk), null)]), null)];
    } finally {
      this._pending = saved;
    }
  }

}
