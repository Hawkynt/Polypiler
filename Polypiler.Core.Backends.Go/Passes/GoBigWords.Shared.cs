using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

public static partial class GoBigWords {

  /// <summary>What the functions of the module share: unexported fields of its classes, and its globals (#3936).</summary>
  private sealed partial class Calls {

    /// <summary>The places of the fields that may change their type.</summary>
    private readonly Dictionary<IrField, Place> _fields = new(ReferenceEqualityComparer.Instance);

    /// <summary>The places of the globals that may, by name.</summary>
    private readonly Dictionary<string, Place> _globals = new(StringComparer.Ordinal);

    /// <summary>The initializers of the globals that name a number of any size, each as a function that returns it.</summary>
    private readonly Dictionary<string, Body> _initializers = new(StringComparer.Ordinal);

    /// <summary>The new fields by the ones they were, one object for each.</summary>
    private readonly Dictionary<IrField, IrField> _newFields = new(ReferenceEqualityComparer.Instance);

    /// <summary>The place of a field; <see langword="null"/> for one that keeps its type.</summary>
    public Place? Of(IrField field) => this._fields.GetValueOrDefault(field)?.Root;

    /// <summary>The place of a global; <see langword="null"/> for one that keeps its type.</summary>
    public Place? Of(IrGlobal global) => this._globals.GetValueOrDefault(global.Name)?.Root;

    /// <summary>The field in the place of another one.</summary>
    public IrField Now(IrField field) {
      if (this.Of(field) is not { IsWord: true })
        return field;

      if (!this._newFields.TryGetValue(field, out var word))
        this._newFields.Add(field, word = field with { Type = GoBigWords.Of(field.Type) });
      return word;
    }

    /// <summary>The global in the place of another one, with the initializer it had.</summary>
    public IrGlobal Now(IrGlobal global) => this.Of(global) is { IsWord: true } ? global with { Type = GoBigWords.Of(global.Type) } : global;

    private bool HasSharedWords => this._fields.Values.Concat(this._globals.Values).Any(place => place.Root.IsWord);

    /// <summary>Finds the fields and the globals nobody but the module can name.</summary>
    private void Share(IReadOnlyList<IrClassType> classes) {
      var bases = classes.Select(type => type.Base).OfType<IrClassType>().ToHashSet();
      foreach (var type in classes.Where(type => !type.IsLibrary && !type.IsRecord && (bases.Contains(type) || !GoEmitter.IsPlainClass(type))))
        foreach (var field in type.Fields.Where(field => IsFollowed(field.Type) && !GoEmitter.IsExported(field.Name, field.Visibility) && type.PropertyOf(field) is null))
          this._fields.Add(field, new());
      if (this._fields.Count > 0 && !GoRetypedClasses.CanChange(this._module, this._fields.ContainsKey, _ => false))
        this._fields.Clear();

      var members = classes.SelectMany(type => type.StaticFields).Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
      foreach (var global in this._module.Globals) {
        var isOwn = IsFollowed(global.Type) && !members.Contains(global.Name);
        if (isOwn)
          this._globals.Add(global.Name, new());
        if (global.Initializer is not { } first || !IrTree.Nodes(first).Any(node => IsFollowed(node.Type)))
          continue;

        var body = new Body(new(global.Name, false, global.Type, [], [], new([new IrReturn(first)])), this, !isOwn, false);
        this._initializers.Add(global.Name, body);
        if (isOwn)
          Place.Join(this._globals[global.Name], body.Result);
      }
    }

    /// <summary>The places of the fields and globals the statements of a block read and write, those in its expressions among them.</summary>
    public IEnumerable<Place> In(IrBlock block) {
      if (this._fields.Count + this._globals.Count == 0)
        return [];

      var nodes = IrTree.Nodes(block).ToList();
      var statements = nodes.SelectMany(node => node switch { IrLambda lambda => IrBodies.Statements(lambda.Body), IrBlockValue value => IrBodies.Statements(value.Body), _ => [] }).Concat(IrBodies.Statements(block));
      return nodes.Select(node => node switch { IrFieldLoad load => this.Of(load.Field), IrGlobalRef reference => this.Of(reference.Global), _ => null })
        .Concat(statements.Select(statement => statement switch { IrFieldStore store => this.Of(store.Field), IrGlobalAssign assignment => this.Of(assignment.Global), _ => null })).OfType<Place>();
    }

    /// <summary>The module with the new types of its fields and globals.</summary>
    /// <param name="initializers">The functions that return the first values of the globals.</param>
    /// <param name="module">The module with its new functions.</param>
    private IrModule Shared(Dictionary<string, IrFunction> initializers, IrModule module) {
      if (!this.HasSharedWords && this._initializers.All(pair => ReferenceEquals(initializers[pair.Key], pair.Value.Function)) && this._methodCopies.Count == 0)
        return module;

      foreach (var field in this._fields.Keys)
        _ = this.Now(field);
      return GoRetypedClasses.Run(module with {
        Globals = [.. module.Globals.Select(global => this.Now(global) with { Initializer = initializers.TryGetValue(global.Name, out var function) ? ((IrReturn)function.Body.Statements[0]).Value : global.Initializer })]
      }, this._newFields, this._methodCopies);
    }

  }

  private sealed partial class Body {

    /// <summary>The place of what the function returns.</summary>
    public Place Result => this._result;

  }

}
