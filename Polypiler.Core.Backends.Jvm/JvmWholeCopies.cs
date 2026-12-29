using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The part of O0030 that keeps whole numbers integers in calls of public functions (#3957). Java code may give
/// <c>stableSort(int[] ranks, double count)</c> any number, so its signature stays; the calls inside the module, which pass a
/// length, go to a copy that <see cref="FloatCounters"/> gives an <c>int</c>.
/// </summary>
internal sealed class JvmWholeCopies : JvmCopies {

  /// <summary>The most nodes of a function that gets a copy, as <see cref="JvmWords.ArrayCopyLimit"/>.</summary>
  internal const int CopyLimit = 500;

  private readonly HashSet<string> _useless;

  /// <summary>The methods that calls on objects the callers made give fractions, so that the copy is only for the calls of the class itself (#4225).</summary>
  private readonly HashSet<string> _own;

  private JvmWholeCopies(IrModule module, HashSet<string> useless, HashSet<string> own) : base(module, own) {
    (this._useless, this._own) = (useless, own);
    var calls = this.Calls(module).ToList();
    var called = calls.Select(call => call.Called).ToHashSet(StringComparer.Ordinal);
    var libraries = module.Implementations.Select(implementation => implementation.Function).ToHashSet(StringComparer.Ordinal);
    var constructors = module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
    var able = module.Functions.Where(function => called.Contains(function.Name) && HasDouble(function) && !function.IsAsync && !function.ReturnType.IsLazySequence
      && !libraries.Contains(function.Name) && !constructors.Contains(function.Name) && !CallsBase(function) && !IrTree.Nodes(function.Body).Skip(CopyLimit).Any()).ToDictionary(function => function.Name, StringComparer.Ordinal);

    // What a public function calls with the numbers of others needs a copy as well, or those numbers would reach it.
    var waiting = new Queue<string>(able.Values.Where(function => function.IsPublic || this.Methods.ContainsKey(function.Name)).Select(function => function.Name));
    var behind = calls.ToLookup(call => call.Caller, call => call.Called, StringComparer.Ordinal);
    var chosen = new HashSet<string>(StringComparer.Ordinal);
    while (waiting.TryDequeue(out var name))
      if (able.ContainsKey(name) && !useless.Contains(name) && chosen.Add(name))
        foreach (var next in behind[name])
          waiting.Enqueue(next);
    foreach (var function in module.Functions.Where(function => chosen.Contains(function.Name)))
      this.Add(function.Name, "$whole");
  }

  /// <summary>The module with whole numbers in the variables, parameters and results of its functions, and the copies that gives a purpose.</summary>
  /// <param name="module">The module.</param>
  /// <param name="passes">Which passes run.</param>
  /// <returns>The module rebuilt.</returns>
  public static IrModule Run(IrModule module, TargetPassOptions? passes) {
    // Each round takes a function out or some of its calls, so there is a last one.
    var (useless, own) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
    while (true) {
      var copies = new JvmWholeCopies(module, useless, own);
      var copied = copies.IsEmpty ? module : copies.AddTo(module);
      var objects = new JvmOwnObjects(copied);
      var lowered = FloatCounters.Run(copied, passes, calls: true, OwnFields(copied, objects), objects.Facts());
      // The bodies know what the calls pass, so a call cannot go back to the function: the module is lowered anew.
      if (!copies.FindUseless(lowered))
        return lowered;
    }
  }

  /// <summary>
  /// The fields only the module writes (#3987): those of classes that are private or read-only, and those whose names are
  /// words in capitals, as JavaScript marks a constant. The latter are public, but Java code has no business writing them, as
  /// with the fields of <c>BigInteger</c> (#3645); it may well write the <c>X</c> of a point. Any other field is one where the
  /// module only sees objects it has made (#4244).
  /// </summary>
  private static HashSet<string> OwnFields(IrModule module, JvmOwnObjects objects) {
    var fields = module.Types.SelectMany(type => type.Fields.Select(field => (Type: type, Field: field))).ToList();
    var others = fields.Where(pair => pair.Type is not IrClassType { IsRecord: false, IsShape: false, IsLibrary: false } owner || owner.PropertyOf(pair.Field) is not null || !(IsOwn(pair.Field) || objects.Contains(owner))).Select(pair => pair.Field.Name);
    return fields.Select(pair => pair.Field.Name).Except(others).ToHashSet(StringComparer.Ordinal);
  }

  private static bool IsOwn(IrField field)
    => field.IsReadOnly || field.Visibility == IrVisibility.Private || (JvmWords.FieldConstants.IsNamedAsConstant(field.Name) && field.Name.Count(char.IsAsciiLetterUpper) > 1);

  /// <summary>Notes the copies that take and give what their functions do; whether there is one.</summary>
  private bool FindUseless(IrModule lowered) {
    var functions = lowered.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var found = this.Names.Where(pair => functions[pair.Key] is var function && functions[pair.Value] is var copy
      && copy.ReturnType == function.ReturnType && copy.Parameters.Select(parameter => parameter.Type).SequenceEqual(function.Parameters.Select(parameter => parameter.Type))).Select(pair => pair.Key).ToList();
    this._useless.UnionWith(found.Where(name => !this.Methods.ContainsKey(name) || !this._own.Add(name)));
    return found.Count > 0;
  }

  /// <summary>A function that has a copy is there for others, and hands on what they give it: it calls no copy.</summary>
  protected override bool IsKept(IrExpr call) => this.Original is { } original && this.Names.ContainsKey(original);

  private static bool HasDouble(IrFunction function) => function.ReturnType == IrType.F64 || function.Parameters.Any(parameter => parameter is { IsReference: false } && parameter.Type == IrType.F64);

}
