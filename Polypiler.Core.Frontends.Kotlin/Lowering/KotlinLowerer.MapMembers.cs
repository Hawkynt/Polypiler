using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The members of the standard library that make a new map of a map or of a list of pairs (#3758): <c>toMap</c>,
/// <c>associate</c>, <c>filterKeys</c>, <c>filterValues</c> and <c>toSortedMap</c>, and <c>singleOrNull</c> of a
/// set. Each map they make is a <c>LinkedHashMap</c>, filled in the order of its source: a key put
/// again keeps the place of its first insertion and takes the last value. <c>toSortedMap</c> is a
/// <c>TreeMap</c>, of the natural order of its keys, of <c>String.CASE_INSENSITIVE_ORDER</c> or of a comparator: a map of the
/// module in the order of the sorted keys, where keys the comparator finds equal merge into the first of them
/// with the last value, as <c>TreeMap.put</c> keeps its key. A later write to it is refused, since a map of the
/// module would put a new key last, and so is a lookup in one whose comparator finds keys equal that are not.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Map members

  /// <summary>The members of a sorted map that read it as a whole, or empty it, and give no way to put a key: a map of the module answers them as the <c>TreeMap</c> does.</summary>
  private static readonly HashSet<string> _sortedMapReads = new(System.StringComparer.Ordinal) {
    "size", "isEmpty", "isNotEmpty", "count", "clear", "toString", "values", "keys", "entries", "containsValue", "toMap", "toSortedMap", "toList", "mapValues", "mapKeys", "map", "mapNotNull", "flatMap",
    "filter", "filterNot", "filterKeys", "filterValues", "any", "all", "none", "forEach"
  };

  /// <summary>The members of a sorted map that look a key up: a <c>TreeMap</c> asks its comparator which key it is.</summary>
  private static readonly HashSet<string> _sortedMapLookups = new(System.StringComparer.Ordinal) { "get", "getValue", "getOrDefault", "containsKey", "remove" };

  /// <summary>The members of the keys of a sorted map that walk them and look none up.</summary>
  private static readonly HashSet<string> _sortedKeyWalks = new(System.StringComparer.Ordinal) {
    "size", "isEmpty", "isNotEmpty", "count", "toList", "toMutableList", "toSet", "toMutableSet", "joinToString", "first", "last", "firstOrNull", "lastOrNull", "singleOrNull",
    "map", "mapIndexed", "filter", "filterNot", "any", "all", "none", "forEach", "forEachIndexed", "associate", "associateWith", "withIndex"
  };

  /// <summary>Where the calls of <c>toSortedMap</c> stand whose uses <see cref="FindSortedMapEscapes(KFile)"/> has judged; one it did not see is refused where it is lowered.</summary>
  private readonly HashSet<KPosition> _judgedSortedMaps = [];

  /// <summary>Whether an expression is a call of <c>toSortedMap</c>, whose result is a <c>TreeMap</c>.</summary>
  private static bool IsSortedMapCall(KNode expression) => expression is KCall { Callee: KMember { Name: "toSortedMap" } };

  /// <summary>How a <c>TreeMap</c> of <c>toSortedMap</c> orders its keys.</summary>
  private enum KeyOrder {
    /// <summary>By the keys' own <c>compareTo</c>.</summary>
    Natural,
    /// <summary>By the keys' own <c>compareTo</c>, the greatest first.</summary>
    Descending,
    /// <summary>By <c>String.CASE_INSENSITIVE_ORDER</c>.</summary>
    IgnoringCase,
    /// <summary>By any other comparator.</summary>
    Comparator
  }

  /// <summary>The comparator of a call of <c>toSortedMap</c>, in its parentheses or a lambda after them; <see langword="null"/> where it has none.</summary>
  private static KExpression? SortingComparator(KCall call) => call.Trailing ?? call.Arguments.FirstOrDefault();

  /// <summary>
  /// How a call of <c>toSortedMap</c> orders the keys: <c>compareBy { it }</c> and <c>compareByDescending { it }</c>
  /// are the natural order and its reverse, which find no keys equal that are not.
  /// </summary>
  private KeyOrder KeyOrderOf(KCall call) => SortingComparator(call) switch {
    null => KeyOrder.Natural,
    KCall { Callee: KName { Name: "compareBy" or "compareByDescending" } builder } built when this.Scope.FindFunction(builder.Name) is null && !this._functions.ContainsKey(builder.Name)
      && (built.Trailing is { } trailing ? [.. built.Arguments, trailing] : built.Arguments) is [KLambda { Body: [KExpressionStatement { Expression: KName read }], Parameters: var parameters }]
      && read.Name == (parameters is [var parameter] ? parameter.Name : "it") => builder.Name == "compareBy" ? KeyOrder.Natural : KeyOrder.Descending,
    var comparator => this.IsCaseInsensitiveOrder(comparator) ? KeyOrder.IgnoringCase : KeyOrder.Comparator
  };

  /// <summary>Whether a declared type is Kotlin's <c>Map</c>, which has no member that puts a key, and no cast of the subset leads from it to one that has.</summary>
  private bool IsReadOnlyMap(KTypeRef? type) => type?.Name is "Map" or "kotlin.collections.Map" && this.TypeNamed("Map") is null;

  /// <summary>Every node below a node with its parent, the members of classes and objects among them, which <see cref="KotlinAstWalker"/> leaves out.</summary>
  private static IEnumerable<(KNode Node, KNode Parent)> WithMembers(KNode root)
    => KotlinAstWalker.Descendants(root).Prepend((root, root)).SelectMany(pair => {
      IEnumerable<KNode> members = pair.Item1 switch {
        KClass type => [.. (type.Constructor ?? []).Select(parameter => parameter.Default).OfType<KExpression>(), .. type.Supertypes.SelectMany(super => super.Arguments ?? []), .. type.Entries.SelectMany(entry => entry.Arguments), .. type.Members],
        KObject value => [.. value.Supertypes.SelectMany(super => super.Arguments ?? []), .. value.Members],
        _ => []
      };
      return members.SelectMany(member => WithMembers(member).Select(below => ReferenceEquals(below.Node, member) ? (member, pair.Item1) : below))
        .Prepend((pair.Item1, pair.Item2));
    });

  /// <summary>Whether a <c>+</c> is one of texts: the first operand of the chain is a text.</summary>
  private static bool IsTextChain(KExpression left) => left is KTemplate or KString || left is KBinary { Operator: "+" } chain && IsTextChain(chain.Left);

  private static string SortedMapEscape(string what)
    => $"{what} where a write could reach it is outside the imported subset: a new key would not take its sorted place, so it is only read where it stands, held in a val that is only read, or returned or held as a Map";

  /// <summary>
  /// Refuses each result of <c>toSortedMap</c> that flows where a write could reach it, since a map of the module
  /// would put a new key last: it is read where it stands - by a member known to give no way to it, an index, a
  /// template, a comparison, <c>in</c>, a <c>+</c>, the range of a loop - or held in a local <c>val</c> of no type
  /// or of <c>Map</c> that is read the same way. One of the natural order or its reverse also goes where a declared
  /// <c>Map</c> is its only way out: the result of a function, a property, a variable (#4838). A map of another comparator,
  /// <c>String.CASE_INSENSITIVE_ORDER</c> among them, finds a key that comparator finds equal, which a map of the
  /// module does not, so a lookup or a comparison of one is refused too.
  /// </summary>
  private void FindSortedMapEscapes(KFile kotlin) {
    var nodes = WithMembers(kotlin).ToList();
    if (!nodes.Any(pair => IsSortedMapCall(pair.Node)))
      return;

    var parents = new Dictionary<KNode, KNode>(ReferenceEqualityComparer.Instance);
    foreach (var (node, parent) in nodes)
      parents.TryAdd(node, parent);

    bool Read(KNode node, KNode parent) => parent switch {
      KMember member when ReferenceEquals(member.Receiver, node) => _sortedMapReads.Contains(member.Name) || _sortedMapLookups.Contains(member.Name),
      KIndex index when ReferenceEquals(index.Receiver, node) => !(parents.GetValueOrDefault(index) is KAssignment assignment && ReferenceEquals(assignment.Target, index)),
      KFor loop => ReferenceEquals(loop.Range, node),
      KTemplate => true,
      KBinary { Operator: "==" or "!=" } => true,
      KBinary { Operator: "in" or "!in" } test => ReferenceEquals(test.Right, node),
      // The map plus a pair is a new map, a text plus the map a text; a list plus the map would hold it.
      KBinary { Operator: "+" } sum => ReferenceEquals(sum.Left, node) || IsTextChain(sum.Left),
      _ => false
    };

    // Whether a read asks the comparator which key it is.
    bool LooksUp(KNode node, KNode parent) => parent switch {
      KIndex or KBinary { Operator: not "+" } => true,
      KMember { Name: "keys" or "entries" } view => parents.GetValueOrDefault(view) switch {
        KMember walk => !_sortedKeyWalks.Contains(walk.Name),
        KFor or KTemplate => false,
        _ => true
      },
      KMember member => _sortedMapLookups.Contains(member.Name),
      _ => false
    };

    // Whether the place a call stands in is declared a Map, through which nothing writes.
    bool HeldAsMap(KNode node, KNode parent) {
      switch (parent) {
        case KVariable { Delegate: null } variable:
          return this.IsReadOnlyMap(variable.Type);
        case KProperty { Delegate: null } held:
          return this.IsReadOnlyMap(held.Type);
        case KFunction function when ReferenceEquals(function.Expression, node):
          return this.IsReadOnlyMap(function.Result);
        case KAccessor accessor when ReferenceEquals(accessor.Expression, node):
          return parents.GetValueOrDefault(accessor) is KProperty computed && this.IsReadOnlyMap(computed.Type);
        case KReturn { Label: null }: {
          // The function the return leaves, no lambda between.
          var around = parents.GetValueOrDefault(parent);
          while (around is not (null or KFunction or KAccessor or KLambda or KFile))
            around = parents.GetValueOrDefault(around);

          return around switch {
            KFunction function => this.IsReadOnlyMap(function.Result),
            KAccessor => parents.GetValueOrDefault(around) is KProperty property && this.IsReadOnlyMap(property.Type),
            _ => false
          };
        }
        default:
          return false;
      }
    }

    void Judge(KNode use, KNode user, KeyOrder order, string what) {
      string? message = !Read(use, user) ? SortedMapEscape(what)
        : order == KeyOrder.IgnoringCase && LooksUp(use, user) ? $"a key looked up in {what}, or a comparison of it, is outside the imported subset where it sorts by String.CASE_INSENSITIVE_ORDER: it finds a key written in another case, which a map of the module does not"
        : order == KeyOrder.Comparator && LooksUp(use, user) ? $"a key looked up in {what}, or a comparison of it, is outside the imported subset where it sorts by a comparator: it finds a key that comparator finds equal, which a map of the module does not"
        : null;
      if (message is not null)
        this.Report(KotlinFrontend.Function, use.At, message);
    }

    foreach (var (node, parent) in nodes.Where(pair => IsSortedMapCall(pair.Node))) {
      this._judgedSortedMaps.Add(node.At);
      var order = this.KeyOrderOf((KCall)node);
      if (order is KeyOrder.Natural or KeyOrder.Descending && HeldAsMap(node, parent))
        continue;

      if (parent is not KVariable { Mutable: false, Delegate: null } variable || !ReferenceEquals(variable.Initializer, node) || variable.Type?.Name is not (null or "Map")) {
        Judge(node, parent, order, "the SortedMap of toSortedMap");
        continue;
      }

      // The uses of the val in the statements it is declared among.
      foreach (var (use, user) in WithMembers(parents[variable]).Where(pair => pair.Node is KName { Name: var name } && name == variable.Name).ToList())
        Judge(use, user, order, $"the SortedMap '{variable.Name}' of toSortedMap");
    }
  }

  /// <summary>Whether an expression is <c>String.CASE_INSENSITIVE_ORDER</c>.</summary>
  private bool IsCaseInsensitiveOrder(KExpression comparator)
    => comparator is KMember { Safe: false, Name: "CASE_INSENSITIVE_ORDER", Receiver: KName { Name: "String" } } && this.Scope.Find("String") is null;

  /// <summary>
  /// <c>m.toMap()</c> of a map, a copy in its order; of a list or a set of pairs, a map of each pair's
  /// <c>first</c> to its <c>second</c> in the order of the pairs, a repeated key keeping its place and taking
  /// the last value.
  /// </summary>
  private IrExpr ToMap(IrExpr receiver, KCall call) {
    var type = receiver.Type;
    if (type.IsMap())
      return this.MapCopy(receiver, call);

    if (this.ContainerOf(type.Element!) is not { } pair || !this.IsTuple(pair) || this._entries.Contains(pair) || pair.Fields.Count != 2)
      throw Refuse(KotlinFrontend.Function, call, $"toMap of {this.An(type)}, not of pairs, is outside the imported subset");

    var result = this.PairMap(pair, call);
    var name = this.Helper($"toMap {type}", result, [new IrLocal("pairs", type)], parameters => {
      var (made, element) = (new IrLocal("made", result), new IrLocal("pair", type.Element!));
      return [
        new IrDeclare(made, new IrCollection(IrCollectionOp.MapNew, result, [])),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, element, null, new IrBlock([PutPair(Local(made), Local(element), pair)])),
        new IrReturn(Local(made))
      ];
    });
    return new IrCall(name, result, [receiver]);
  }

  /// <summary>The map of the order of insertion of a pair's <c>first</c> to its <c>second</c>.</summary>
  private IrType PairMap(Container pair, KNode at) => this.Checked(IrType.Map(pair.Fields[0].Type, pair.Fields[1].Type, MapOrder.Insertion), at);

  /// <summary>The put of a pair's <c>first</c> to its <c>second</c>.</summary>
  private static IrStmt PutPair(IrExpr map, IrExpr pair, Container tuple)
    => new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [map, new IrFieldLoad(pair, tuple.Fields[0]), new IrFieldLoad(pair, tuple.Fields[1])]));

  /// <summary>A copy of a map in its order, a <c>LinkedHashMap</c> whatever the order of the source, of the types of the source or those given.</summary>
  private IrExpr MapCopy(IrExpr source, KNode at, IrType? keys = null, IrType? values = null) {
    var type = source.Type;
    var result = this.Checked(IrType.Map(keys ?? type.Key!, values ?? type.Element!, MapOrder.Insertion), at);
    var name = this.Helper($"copy {type} {result}", result, [new IrLocal("source", type)], parameters => {
      var (made, key, value) = (new IrLocal("made", result), new IrLocal("key", type.Key!), new IrLocal("value", type.Element!));
      return [
        new IrDeclare(made, new IrCollection(IrCollectionOp.MapNew, result, [])),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, key, value,
          new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(made), this.Coerce(Local(key), result.Key!, at), this.Coerce(Local(value), result.Element!, at)]))])),
        new IrReturn(Local(made))
      ];
    });
    return new IrCall(name, result, [source]);
  }

  /// <summary>
  /// <c>m.filterKeys { … }</c> and <c>m.filterValues { … }</c>: a new map of the entries whose key or value the
  /// lambda keeps, in the map's order, the lambda inlined.
  /// </summary>
  private IrExpr MapFiltered(KMember member, KCall call, KLambda lambda) {
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    var map = this.Value(this.Expression(member.Receiver, null));
    // What the receiver set pending, a map a call before it made among them, comes before the loop, not inside the lambda's body.
    statements.AddRange(this._pending);
    this._pending.Clear();
    var type = this.Checked(IrType.Map(map.Type.Key!, map.Type.Element!, MapOrder.Insertion), call);
    var (source, made) = (this.NewLocal("source", map.Type), this.NewLocal("filtered", type));
    var (key, value) = (this.NewLocal("key", map.Type.Key!), this.NewLocal("value", map.Type.Element!));
    statements.Add(new IrDeclare(source, map));
    statements.Add(new IrDeclare(made, new IrCollection(IrCollectionOp.MapNew, type, [])));
    var body = new List<IrStmt>();
    var kept = this.Inline(lambda, member.Name, [Local(member.Name == "filterKeys" ? key : value)], IrType.Bool, body)!;
    body.Add(new IrIf(Local(kept), new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(made), Local(key), Local(value)]))]), null));
    statements.Add(new IrForEachCollection(Local(source), EnumerationMode.Checked, key, value, new IrBlock(body)));
    this.Restore(saved, statements);
    return Local(made);
  }

  /// <summary>
  /// <c>m.toSortedMap()</c> and <c>m.toSortedMap(comparator)</c>: a new map in the order of
  /// its sorted keys. Each entry of the source goes, in the source's order, before the first key the comparator
  /// puts after it; a key it finds equal to one there takes its value and leaves the key as it was, as
  /// <c>TreeMap.put</c> does. Strings sort by their code units, integers by their value, other keys as
  /// <c>compareValues</c> orders them, and any keys by a comparator, of which only the sign is read.
  /// </summary>
  private IrExpr SortedMap(IrExpr receiver, KCall call) {
    var type = receiver.Type;
    var key = type.Key!;
    // One of an implicit receiver, toSortedMap() in an extension of the map, was not judged.
    if (!this._judgedSortedMaps.Contains(call.At))
      throw Refuse(KotlinFrontend.Function, call, SortedMapEscape("the SortedMap of toSortedMap"));

    var order = this.KeyOrderOf(call);
    var natural = order is KeyOrder.Natural or KeyOrder.Descending;
    if (order == KeyOrder.IgnoringCase && !key.IsString)
      throw Refuse(KotlinFrontend.Function, call, $"toSortedMap of a map of {this.Spelled(key)} keys is outside the imported subset: it sorts strings");

    var result = this.Checked(IrType.Map(key, type.Element!, MapOrder.Insertion), call);
    var plain = key.IsString || key.IsInteger && !key.IsEnum;
    var compare = order == KeyOrder.IgnoringCase ? this.CompareIgnoringCase() : natural && !plain ? this.ValuesCompared(key, call) : null;
    IrExpr? comparator = null;
    if (order == KeyOrder.Comparator) {
      var before = this._pending.Count;
      comparator = this.ComparatorArgument(SortingComparator(call)!, key, "toSortedMap");
      // What the comparator needs evaluated goes before the statement, and the map before that; a lambda alone evaluates nothing.
      if (this._pending.Skip(before).Any(statement => statement is not IrDeclare { Initializer: IrLambda })) {
        var held = this.NewLocal("source", type);
        this._pending.Insert(before, new IrDeclare(held, receiver));
        receiver = Local(held);
      }
    }

    // The IR compares integers from 32 bits on.
    IrExpr Wide(IrExpr value) => key == IrType.I8 || key == IrType.U8 || key == IrType.I16 || key == IrType.U16 ? new IrConvert(IrType.I32, value) : value;
    IrExpr Ascending(IrExpr a, IrExpr b) => compare is not null ? new IrCall(compare, IrType.I32, [a, b])
      : key.IsString ? new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [a, b])
      : new IrConditional(Binary(IrBinaryOp.Less, Wide(a), Wide(b)), Integer(-1), new IrConditional(Binary(IrBinaryOp.Equal, Wide(a), Wide(b)), Integer(0), Integer(1)));
    var name = this.Helper($"toSortedMap {type} {order}", result, comparator is null ? [new IrLocal("source", type)] : [new IrLocal("source", type), new IrLocal("comparator", comparator.Type)], parameters => {
      var (keys, values) = (new IrLocal("keys", IrType.List(key)), new IrLocal("values", IrType.List(type.Element!)));
      var (entryKey, entryValue, index, made) = (new IrLocal("key", key), new IrLocal("value", type.Element!), new IrLocal("index", IrType.I32), new IrLocal("made", result));
      var inside = Binary(IrBinaryOp.Less, Local(index), Count(Local(keys)));
      IrExpr Placed() => order switch {
        KeyOrder.Comparator => new IrInvoke(IrType.I32, Local(parameters[1]), [Get(Local(keys), Local(index)), Local(entryKey)]),
        KeyOrder.Descending => Ascending(Local(entryKey), Get(Local(keys), Local(index))),
        _ => Ascending(Get(Local(keys), Local(index)), Local(entryKey))
      };
      return [
        new IrDeclare(keys, new IrCollection(IrCollectionOp.ListNew, keys.Type, [])),
        new IrDeclare(values, new IrCollection(IrCollectionOp.ListNew, values.Type, [])),
        new IrDeclare(index, Integer(0)),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, entryKey, entryValue, new IrBlock([
          new IrAssign(index, Integer(0)),
          new IrWhile(Binary(IrBinaryOp.LogicalAnd, inside, Binary(IrBinaryOp.Less, Placed(), Integer(0))), new IrBlock([Increment(index)])),
          new IrIf(Binary(IrBinaryOp.LogicalAnd, inside, Binary(IrBinaryOp.Equal, Placed(), Integer(0))),
            new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [Local(values), Local(index), Local(entryValue)]))]),
            new IrBlock([
              new IrExprStmt(new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [Local(keys), Local(index), Local(entryKey)])),
              new IrExprStmt(new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [Local(values), Local(index), Local(entryValue)]))
            ]))
        ])),
        new IrDeclare(made, new IrCollection(IrCollectionOp.MapNew, result, [])),
        new IrAssign(index, Integer(0)),
        new IrWhile(inside, new IrBlock([
          new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(made), Get(Local(keys), Local(index)), Get(Local(values), Local(index))])),
          Increment(index)
        ])),
        new IrReturn(Local(made))
      ];
    });
    return new IrCall(name, result, comparator is null ? [receiver] : [receiver, comparator]);
  }

  /// <summary>
  /// The function of <c>String.CASE_INSENSITIVE_ORDER</c>, <c>compareToIgnoreCase</c>, as JDK 27 orders: the two
  /// texts are walked code unit by code unit. Two units that differ and that differ ignoring case are read as the
  /// code points they are part of - a high surrogate with the low one after it, which the walk then passes, or a
  /// low surrogate with the high one before it - and those code points ignoring case give the result. Where no
  /// pair differs, the shorter text comes first. Derived from the JDK's results, which the tests pin; the JDK's
  /// source is not this code's.
  /// </summary>
  private string CompareIgnoringCase() {
    var ignoring = this.CompareCodePointsIgnoringCase();
    return this.Helper("string compareToIgnoreCase", IrType.I32, [new IrLocal("text", IrType.String), new IrLocal("other", IrType.String)], parameters => {
      var (text, other) = (Local(parameters[0]), Local(parameters[1]));
      var (i, j, a, b, difference) = (new IrLocal("i", IrType.I32), new IrLocal("j", IrType.I32), new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32), new IrLocal("difference", IrType.I32));
      IrExpr Compared() => new IrCall(ignoring, IrType.I32, [Local(a), Local(b)]);
      // The code point a differing unit is part of: the pair it starts, passing its low surrogate, or the pair it ends.
      IrStmt CodePoint(IrExpr of, IrLocal unit, IrLocal index) {
        var next = CodeAt(of, Binary(IrBinaryOp.Add, Local(index), Integer(1)));
        var before = CodeAt(of, Binary(IrBinaryOp.Subtract, Local(index), Integer(1)));
        return new IrIf(Binary(IrBinaryOp.LogicalAnd, Within(Local(unit), 0xD800, 0xDBFF),
            Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Less, Binary(IrBinaryOp.Add, Local(index), Integer(1)), TextLength(of)), Within(next, 0xDC00, 0xDFFF))),
          new IrBlock([new IrAssign(unit, CodePointOf(Local(unit), next)), Increment(index)]),
          new IrBlock([new IrIf(Binary(IrBinaryOp.LogicalAnd, Within(Local(unit), 0xDC00, 0xDFFF), Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Greater, Local(index), Integer(0)), Within(before, 0xD800, 0xDBFF))),
            new IrBlock([new IrAssign(unit, CodePointOf(before, Local(unit)))]), null)]));
      }

      return [
        new IrDeclare(i, Integer(0)),
        new IrDeclare(j, Integer(0)),
        new IrDeclare(a, Integer(0)),
        new IrDeclare(b, Integer(0)),
        new IrDeclare(difference, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Less, Local(i), TextLength(text)), Binary(IrBinaryOp.Less, Local(j), TextLength(other))), new IrBlock([
          new IrAssign(a, CodeAt(text, Local(i))),
          new IrAssign(b, CodeAt(other, Local(j))),
          new IrIf(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.NotEqual, Local(a), Local(b)), Binary(IrBinaryOp.NotEqual, Compared(), Integer(0))), new IrBlock([
            CodePoint(text, a, i),
            CodePoint(other, b, j),
            new IrAssign(difference, Compared()),
            new IrIf(Binary(IrBinaryOp.NotEqual, Local(difference), Integer(0)), Returning(Local(difference)), null)
          ]), null),
          Increment(i),
          Increment(j)
        ])),
        new IrReturn(Binary(IrBinaryOp.Subtract, TextLength(text), TextLength(other)))
      ];
    });
  }

  /// <summary>The code point of a high and a low surrogate.</summary>
  private static IrExpr CodePointOf(IrExpr high, IrExpr low)
    => Binary(IrBinaryOp.Add, Binary(IrBinaryOp.ShiftLeft, Binary(IrBinaryOp.Subtract, high, Integer(0xD800)), Integer(10)), Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Subtract, low, Integer(0xDC00)), Integer(0x10000)));

  /// <summary>
  /// Two code points compared ignoring case: 0 where their simple upper mappings are equal or the simple lower
  /// mappings of those are, otherwise the difference of the lower ones.
  /// </summary>
  private string CompareCodePointsIgnoringCase() {
    var (upper, lower) = (this.CodePointCase(false), this.CodePointCase(true));
    return this.Helper("codepoint compareIgnoringCase", IrType.I32, [new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32)], parameters => {
      var (a, b) = (parameters[0], parameters[1]);
      IrStmt Map(string function) => new IrBlock([
        new IrAssign(a, new IrCall(function, IrType.I32, [Local(a)])),
        new IrAssign(b, new IrCall(function, IrType.I32, [Local(b)]))
      ]);
      var same = Binary(IrBinaryOp.Equal, Local(a), Local(b));
      return [
        Map(upper),
        new IrIf(same, Returning(Integer(0)), null),
        Map(lower),
        new IrReturn(Binary(IrBinaryOp.Subtract, Local(a), Local(b)))
      ];
    });
  }

  /// <summary>
  /// The simple upper or lower mapping of a code point: that of <see cref="SimpleCase"/> in the Basic Multilingual
  /// Plane; above it, the full mapping of the code point where that is one code point, else the code point itself.
  /// </summary>
  private string CodePointCase(bool lower) {
    var unit = this.SimpleCase(lower);
    var mapping = lower ? _casing.Lower : _casing.Upper;
    return this.Helper($"codepoint {(lower ? "lowercase" : "uppercase")}", IrType.I32, [new IrLocal("code", IrType.I32)], parameters => {
      var code = Local(parameters[0]);
      var (offset, mapped) = (new IrLocal("offset", IrType.I32), new IrLocal("mapped", IrType.String));
      IrExpr Unit(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [new IrConvert(IrType.U16, value)]);
      return [
        new IrIf(Binary(IrBinaryOp.Less, code, Integer(0x10000)), Returning(new IrCall(unit, IrType.I32, [code])), null),
        new IrDeclare(offset, Binary(IrBinaryOp.Subtract, code, Integer(0x10000))),
        new IrDeclare(mapped, new IrCall(mapping, IrType.String, [new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [
          Unit(Binary(IrBinaryOp.Add, Integer(0xD800), Binary(IrBinaryOp.ShiftRight, Local(offset), Integer(10)))),
          Unit(Binary(IrBinaryOp.Add, Integer(0xDC00), Binary(IrBinaryOp.And, Local(offset), Integer(0x3FF))))])])),
        new IrReturn(new IrConditional(Binary(IrBinaryOp.Equal, TextLength(Local(mapped)), Integer(2)),
          CodePointOf(CodeAt(Local(mapped), Integer(0)), CodeAt(Local(mapped), Integer(1))), code))
      ];
    });
  }

  /// <summary><c>xs.singleOrNull()</c> of a set: its element where it has exactly one, otherwise <c>null</c>.</summary>
  private IrExpr SingleOrNull(IrExpr receiver, KCall call) {
    var element = receiver.Type.Element!;
    var result = Nullable(element, call);
    var list = this.Once(this.Copy(receiver, IrType.List(element)), "list");
    return new IrConditional(Binary(IrBinaryOp.Equal, Count(list), Integer(1)), AsNullable(Get(list, Integer(0)), result), new IrNone(result));
  }

  #endregion

}
