using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Specialize;

/// <summary>Why a map of a dynamic source stays a map rather than becoming the record of a shape (#1588), as the report names it.</summary>
public enum ShapeDisqualifier {

  /// <summary>A key that is not a constant string.</summary>
  ComputedKey,

  /// <summary>A key removed, or a key put that the map was not built with.</summary>
  ChangedKeys,

  /// <summary>The map counted, enumerated, cleared or tested for a key: an operation that sees its keys.</summary>
  Enumerated,

  /// <summary>The map passed to a call, returned, stored, captured or used in any way but a get or a put of a field.</summary>
  Escapes,

  /// <summary>Two places the map reaches built with different keys.</summary>
  DifferentKeys,

  /// <summary>A field assigned values of more than one tag, or of none (a missing value, a value the analysis did not type).</summary>
  UntypedField

}

/// <summary>A local of the dynamic type that stays a map, with the reason.</summary>
/// <param name="Function">The function.</param>
/// <param name="Local">The local.</param>
/// <param name="Reason">Why.</param>
public sealed record ShapeRefusal(string Function, string Local, ShapeDisqualifier Reason);

/// <summary>The module with its shapes made records, and the maps that stayed maps.</summary>
/// <param name="Module">The module.</param>
/// <param name="Refusals">Every local holding a map built with constant keys that stayed a map, with the reason.</param>
public sealed record ShapeResult(IrModule Module, IReadOnlyList<ShapeRefusal> Refusals);

/// <summary>
/// Structural shapes become generated records (#1588, ADR 0300 decisions 2 and 5). A local of the
/// dynamic type whose every value is a map of the tag <see cref="IrVariantTag.Map"/> built at an
/// allocation site - a new map followed at once by puts of constant string keys, as a frontend lowers
/// <c>{x: 1, y: 2}</c>, <c>{x =&gt; 1}</c> or <c>{"x": 1}</c> - or a copy of another such local, and
/// that is used only to get and to put those keys, is a shape. The locals a copy connects reach one
/// place and share one shape; their sites have to be built with the same keys, and every value put
/// in a field one of one tag. The shape is a class of the module (<see cref="IrClassType.IsShape"/>),
/// a reference type as the maps of JavaScript, Perl and Python are, with a field per key in the order
/// the first site puts them; two shapes of the same fields are one class. A site becomes the class's
/// new object and its field stores, a put a field store, a get the field boxed with its tag again, a
/// copy a copy of the reference. A key computed, removed or added later, an enumeration, an escape
/// into a call, a result, a field, an element or a closure leaves the map as it is, and the refusal
/// names the reason. Records are named after the place, <c>&lt;Function&gt;&lt;Variable&gt;Shape</c>,
/// in the order of their first allocation site.
/// </summary>
public static class ShapeRecords {

  /// <summary>Makes the shapes of a module records.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module, the same object when no shape is found, and the maps that stayed maps.</returns>
  public static ShapeResult Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var refusals = new List<ShapeRefusal>();
    var types = new List<IrClassType>();
    var constructors = new List<IrFunction>();
    var taken = module.Types.Select(type => type.Name).Concat(module.Functions.Select(function => function.Name)).ToHashSet(StringComparer.Ordinal);
    var functions = new List<IrFunction>();
    var changed = false;
    foreach (var function in module.Functions) {
      var rewritten = new FunctionShapes(function, refusals, types, constructors, taken).Rewrite();
      changed |= !ReferenceEquals(rewritten, function);
      functions.Add(rewritten);
    }

    return changed ? new(module with { Functions = [.. functions, .. constructors], Types = [.. module.Types, .. types] }, refusals) : new(module, refusals);
  }

  /// <summary>The map type of the tag <see cref="IrVariantTag.Map"/>, which a local the de-dynamicization typed has.</summary>
  private static readonly IrType MapType = IrVariants.PayloadType(IrVariantTag.Map)!;

  /// <summary>
  /// The local whose map a get or a put works on: <c>IrVariantValue(local, Map)</c> of a variant, or the
  /// local itself where the de-dynamicization typed it as the map; <see langword="null"/> for any other.
  /// </summary>
  private static IrLocal? MapOf(IrExpr expression) => expression switch {
    IrVariantValue { Tag: IrVariantTag.Map, Value: IrLocalRef reference } => reference.Local,
    IrLocalRef reference when reference.Type == MapType => reference.Local,
    _ => null
  };

  /// <summary>Whether an expression makes a new map, as a variant or as the typed map.</summary>
  private static bool IsNewMap(IrExpr? expression)
    => expression is IrVariantOf { Tag: IrVariantTag.Map, Value: IrCollection { Op: IrCollectionOp.MapNew } } || (expression is IrCollection { Op: IrCollectionOp.MapNew } && expression.Type == MapType);

  /// <summary>A put of a constant key on the map of a local, as a statement: the local, the key and the value.</summary>
  private static (IrLocal Local, string Key, IrExpr Value)? Put(IrStmt statement)
    => statement is IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.MapPut, Arguments: [var map, IrStrConst key, var value] } } && MapOf(map) is { } local ? (local, key.Value, value) : null;

  /// <summary>The analysis and the rewrite of one function.</summary>
  private sealed class FunctionShapes(IrFunction function, List<ShapeRefusal> refusals, List<IrClassType> types, List<IrFunction> constructors, HashSet<string> taken) {

    private readonly Dictionary<IrLocal, IrLocal> _parents = [];
    private readonly Dictionary<IrLocal, ShapeDisqualifier> _refused = [];
    private readonly Dictionary<IrLocal, List<string>> _siteKeys = [];
    private readonly Dictionary<IrLocal, List<(string Key, IrExpr Value)>> _puts = [];
    private readonly Dictionary<IrLocal, List<string>> _gets = [];
    private readonly HashSet<IrLocal> _sited = [];
    private readonly List<IrLocal> _order = [];

    /// <summary>The statements of allocation sites: each with the puts that build it, which the rewrite takes with it.</summary>
    private readonly Dictionary<IrStmt, int> _sites = new(ReferenceEqualityComparer.Instance);

    private IrLocal Find(IrLocal local) {
      while (this._parents.TryGetValue(local, out var parent) && parent != local)
        local = parent;
      return local;
    }

    private void Link(IrLocal a, IrLocal b) {
      var (x, y) = (this.Find(a), this.Find(b));
      if (x != y)
        this._parents[y] = x;
    }

    private bool IsCandidate(IrLocal local) => (local.Type.IsVariant || local.Type == MapType) && !function.Parameters.Contains(local) && function.Locals.Contains(local);

    private void Refuse(IrLocal local, ShapeDisqualifier reason) {
      if (this.IsCandidate(local))
        this._refused.TryAdd(local, reason);
    }

    public IrFunction Rewrite() {
      foreach (var local in function.Locals.Where(this.IsCandidate))
        this._parents[local] = local;
      if (this._parents.Count == 0)
        return function;

      this.Block(function.Body);
      var groups = this._parents.Keys.GroupBy(this.Find).Where(group => group.Any(this._sited.Contains)).ToList();
      var shapes = new Dictionary<IrLocal, (IrClassType Type, Dictionary<string, (IrField Field, IrVariantTag Tag)> Fields)>();
      foreach (var group in groups.OrderBy(group => group.Min(local => this._order.IndexOf(local) is var at && at < 0 ? int.MaxValue : at))) {
        var members = group.ToList();
        var reason = this.Qualify(members, out var keys, out var tags);
        if (reason is { } refused) {
          foreach (var local in members.Where(this._sited.Contains))
            refusals.Add(new(function.Name, local.Name, refused));
          continue;
        }

        var first = members.Where(this._sited.Contains).OrderBy(local => this._order.IndexOf(local)).First();
        var type = this.Shape(first, keys!, tags!);
        var fields = keys!.ToDictionary(key => key, key => (type.Fields.Single(field => field.Name == key), tags![key]));
        foreach (var local in members)
          shapes[local] = (type, fields);
      }

      if (shapes.Count == 0)
        return function;

      return new Rewriter(shapes, this._sites).Function(function);
    }

    /// <summary>Why a group of locals is no shape, or <see langword="null"/> with its keys and the tag of each field.</summary>
    private ShapeDisqualifier? Qualify(List<IrLocal> members, out List<string>? keys, out Dictionary<string, IrVariantTag>? tags) {
      keys = null;
      tags = null;
      if (members.Where(this._refused.ContainsKey).Select(member => (ShapeDisqualifier?)this._refused[member]).FirstOrDefault() is { } refused)
        return refused;

      var sites = members.Where(this._siteKeys.ContainsKey).Select(member => this._siteKeys[member]).ToList();
      keys = sites[0];
      var shape = keys;
      if (sites.Any(site => !site.SequenceEqual(shape)))
        return ShapeDisqualifier.DifferentKeys;

      var known = keys.ToHashSet(StringComparer.Ordinal);
      if (members.SelectMany(member => this._gets.GetValueOrDefault(member, [])).Concat(members.SelectMany(member => this._puts.GetValueOrDefault(member, []).Select(put => put.Key))).Any(key => !known.Contains(key)))
        return ShapeDisqualifier.ChangedKeys;

      tags = [];
      foreach (var (key, value) in members.SelectMany(member => this._puts.GetValueOrDefault(member, []))) {
        if (value is not IrVariantOf { Value: { } payload } boxed || IrVariants.PayloadType(boxed.Tag) != payload.Type || boxed.Tag == IrVariantTag.Map)
          return ShapeDisqualifier.UntypedField;
        if (tags.TryGetValue(key, out var tag) && tag != boxed.Tag)
          return ShapeDisqualifier.UntypedField;
        tags[key] = boxed.Tag;
      }

      return null;
    }

    /// <summary>The record of a shape: an existing one of the same fields, or a new class named after the place, with its constructor.</summary>
    private IrClassType Shape(IrLocal place, List<string> keys, Dictionary<string, IrVariantTag> tags) {
      var fields = keys.Select(key => (key, IrVariants.PayloadType(tags[key])!)).ToList();
      if (types.FirstOrDefault(type => type.Fields.Select(field => (field.Name, field.Type)).SequenceEqual(fields)) is { } known)
        return known;

      var stem = Identifier(function.Name) + Capitalised(Identifier(place.Name)) + "Shape";
      var name = stem;
      for (var number = 2; !taken.Add(name); ++number)
        name = stem + number;

      var type = new IrClassType(name) { IsShape = true, IsSealed = true };
      var constructor = new IrConstructor(name + "..ctor");
      type.Inherit(null, []);
      type.Define([.. fields.Select(field => new IrField(field.key, field.Item2, false))]);
      type.DefineMembers([constructor], [], [], []);
      types.Add(type);
      constructors.Add(new IrFunction(constructor.Function, false, IrType.Void, [new IrLocal("this", IrType.Object(type))], [], new IrBlock([])));
      return type;
    }

    private static string Identifier(string name) {
      var letters = new string([.. name.Where(char.IsAsciiLetterOrDigit)]);
      return letters.Length == 0 || char.IsAsciiDigit(letters[0]) ? "P" + letters : letters;
    }

    private static string Capitalised(string name) => char.ToUpperInvariant(name[0]) + name[1..];

    #region The uses

    private void Block(IrBlock block) {
      for (var index = 0; index < block.Statements.Count; ++index) {
        var statement = block.Statements[index];
        var (target, value) = statement switch {
          IrDeclare declare => (declare.Local, declare.Initializer),
          IrAssign assign => (assign.Local, assign.Value),
          _ => ((IrLocal?)null, (IrExpr?)null)
        };
        if (target is not null && this._parents.ContainsKey(target) && IsNewMap(value)) {
          // An allocation site: the puts of constant keys right after it build it.
          var keys = new List<string>();
          var count = 0;
          while (index + 1 + count < block.Statements.Count && Put(block.Statements[index + 1 + count]) is { } put && put.Local == target && !keys.Contains(put.Key)
                 && !IrTree.Nodes(put.Value).OfType<IrLocalRef>().Any(reference => reference.Local == target)) {
            keys.Add(put.Key);
            this.Uses(put.Value);
            (this._puts.TryGetValue(target, out var puts) ? puts : this._puts[target] = []).Add((put.Key, put.Value));
            ++count;
          }

          if (this._siteKeys.TryGetValue(target, out var known) && !known.SequenceEqual(keys))
            this.Refuse(target, ShapeDisqualifier.DifferentKeys);
          this._siteKeys.TryAdd(target, keys);
          if (this._sited.Add(target))
            this._order.Add(target);
          this._sites[statement] = count;
          index += count;
          continue;
        }

        if (target is not null && this._parents.ContainsKey(target)) {
          if (value is IrLocalRef { Local: var source } && this._parents.ContainsKey(source))
            this.Link(target, source);
          else if (value is not null)
            this.Refuse(target, ShapeDisqualifier.Escapes);
          if (value is not null && value is not IrLocalRef)
            this.Uses(value);
          continue;
        }

        this.Statement(statement);
      }
    }

    private void Statement(IrStmt statement) {
      switch (statement) {
        case IrDeclare { Initializer: { } initializer }:
          this.Uses(initializer);
          return;
        case IrAssign assign:
          this.Uses(assign.Value);
          return;
      }

      if (Put(statement) is { } put) {
        (this._puts.TryGetValue(put.Local, out var puts) ? puts : this._puts[put.Local] = []).Add((put.Key, put.Value));
        this.Uses(put.Value);
        return;
      }

      foreach (var expression in IrTree.Expressions(statement))
        this.Uses(expression);
      foreach (var block in IrTree.Blocks(statement))
        this.Block(block);
    }

    /// <summary>The uses of the candidates in an expression: a get of a constant key is one, every other use disqualifies.</summary>
    private void Uses(IrExpr expression) {
      switch (expression) {
        case IrCollection { Op: IrCollectionOp.MapGet, Arguments: [var map, var key] } when MapOf(map) is { } local:
          if (key is IrStrConst text)
            (this._gets.TryGetValue(local, out var gets) ? gets : this._gets[local] = []).Add(text.Value);
          else {
            this.Refuse(local, ShapeDisqualifier.ComputedKey);
            this.Uses(key);
          }

          return;
        case IrCollection { Op: IrCollectionOp.MapPut, Arguments: [var map, var key, var value] } when MapOf(map) is { } local:
          this.Refuse(local, key is IrStrConst ? ShapeDisqualifier.Escapes : ShapeDisqualifier.ComputedKey);
          this.Uses(key);
          this.Uses(value);
          return;
        case IrCollection { Op: IrCollectionOp.MapRemove } removal when MapOf(removal.Arguments[0]) is { } local:
          this.Refuse(local, ShapeDisqualifier.ChangedKeys);
          return;
        case IrCollection removal when removal.Arguments.Count > 0 && MapOf(removal.Arguments[0]) is { } local:
          this.Refuse(local, ShapeDisqualifier.Enumerated);
          foreach (var argument in removal.Arguments.Skip(1))
            this.Uses(argument);
          return;
        case IrLocalRef reference:
          this.Refuse(reference.Local, ShapeDisqualifier.Escapes);
          return;
        case IrBind bind:
          this.Refuse(bind.Local, ShapeDisqualifier.Escapes);
          break;
        case IrLambda lambda:
          foreach (var captured in lambda.Captures.Concat(IrTree.Nodes(lambda.Body).OfType<IrLocalRef>().Select(reference => reference.Local)))
            this.Refuse(captured, ShapeDisqualifier.Escapes);
          return;
      }

      foreach (var operand in IrTree.Operands(expression))
        this.Uses(operand);
    }

    #endregion

  }

  /// <summary>The rewrite of a function whose shapes are known.</summary>
  private sealed class Rewriter(Dictionary<IrLocal, (IrClassType Type, Dictionary<string, (IrField Field, IrVariantTag Tag)> Fields)> shapes, Dictionary<IrStmt, int> sites) {

    private readonly Dictionary<IrLocal, IrLocal> _locals = shapes.Keys.ToDictionary(local => local, local => local with { Type = IrType.Object(shapes[local].Type) });

    private IrLocal Local(IrLocal local) => this._locals.GetValueOrDefault(local, local);

    public IrFunction Function(IrFunction function)
      => function with { Locals = [.. function.Locals.Select(this.Local)], Body = this.Block(function.Body) };

    private IrBlock Block(IrBlock block) {
      var statements = new List<IrStmt>();
      for (var index = 0; index < block.Statements.Count; ++index) {
        var statement = block.Statements[index];
        var site = statement switch { IrDeclare declare => declare.Local, IrAssign assign => assign.Local, _ => null };
        if (site is not null && shapes.TryGetValue(site, out var shape) && sites.TryGetValue(statement, out var count)) {
          var made = new IrNew(IrType.Object(shape.Type), shape.Type.Constructors[0], []);
          statements.Add(statement is IrDeclare declare ? declare with { Local = this.Local(site), Initializer = made } : ((IrAssign)statement) with { Local = this.Local(site), Value = made });
          for (var put = 1; put <= count; ++put)
            statements.Add(this.Statement(block.Statements[index + put]));
          index += count;
          continue;
        }

        statements.Add(this.Statement(statement));
      }

      return block with { Statements = statements };
    }

    private IrStmt Statement(IrStmt statement) {
      if (Put(statement) is { } put && shapes.TryGetValue(put.Local, out var shape)) {
        var (field, _) = shape.Fields[put.Key];
        return new IrFieldStore(new IrLocalRef(this.Local(put.Local)), field, this.Expression(((IrVariantOf)put.Value).Value!)) { Origins = statement.Origins };
      }

      switch (statement) {
        case IrDeclare declare when shapes.ContainsKey(declare.Local):
          return declare with { Local = this.Local(declare.Local), Initializer = declare.Initializer is null ? null : this.Expression(declare.Initializer) };
        case IrAssign assign when shapes.ContainsKey(assign.Local):
          return assign with { Local = this.Local(assign.Local), Value = this.Expression(assign.Value) };
      }

      return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)]);
    }

    private IrExpr Expression(IrExpr expression) {
      switch (expression) {
        case IrCollection { Op: IrCollectionOp.MapGet, Arguments: [var map, IrStrConst key] } when MapOf(map) is { } local && shapes.TryGetValue(local, out var shape):
          var (field, tag) = shape.Fields[key.Value];
          return new IrVariantOf(tag, new IrFieldLoad(new IrLocalRef(this.Local(local)), field)) { Origins = expression.Origins };
        case IrLocalRef reference when this._locals.TryGetValue(reference.Local, out var typed):
          return new IrLocalRef(typed) { Origins = expression.Origins };
      }

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Expression)]);
    }

  }

}
