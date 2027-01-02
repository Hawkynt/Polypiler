using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// Arrays passed to a procedure (<c>SUB S (a() AS INTEGER)</c>, <c>S a()</c>): by reference, as
/// PowerBASIC passes them, so that the procedure reads and writes the caller's elements and a
/// <c>REDIM</c> or an <c>ERASE</c> in it changes the caller's array. An array parameter is a reference
/// parameter of the IR for each bound, lower and upper of every dimension, then one for each array that
/// holds the elements - one, or one per field of a record. Its rank is the most subscripts the
/// procedure gives it, or the dimension <c>LBOUND</c>, <c>UBOUND</c>, <c>DIM</c> or <c>REDIM</c> name;
/// one where it names none. A procedure that never resizes the array - no <c>REDIM</c>, no
/// <c>ERASE</c>, and no procedure it passes the array on to resizes it - takes the bounds and the
/// arrays of the elements by value instead, which shares the elements all the same; so it takes a
/// shared array too, whose array the IR never replaces.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The rank of each array parameter of the program.</summary>
  private readonly Dictionary<PbParameter, int> _arrayRanks = [];

  /// <summary>Whether a procedure resizes the array of each array parameter, as far as it is known; <see langword="false"/> while it is being worked out, for a recursion.</summary>
  private readonly Dictionary<PbParameter, bool> _arrayResized = [];

  /// <summary>The name of the array an argument passes - <c>a</c> or <c>a()</c> - or <see langword="null"/>.</summary>
  private static string? ArrayNamed(PbExpr argument) => argument switch {
    PbName name => name.Name,
    PbCall { Target: PbName name, Arguments.Count: 0 } => name.Name,
    _ => null
  };

  /// <summary>Whether a body passes the array of a name to a procedure that resizes it, which makes the array a dynamic one.</summary>
  private bool PassesToResizer(IReadOnlyList<PbStatement> body, string name) {
    IEnumerable<PbSignature> Named(string called) => this._procedures.TryGetValue(called, out var callee) ? [callee] : [];
    // the TYPE of the record a member is called on is not known here: a member of that name of any TYPE counts
    IEnumerable<PbSignature> Members(string called) => this._procedures.Values.Where(procedure => called.Equals(procedure.Source.Member, StringComparison.OrdinalIgnoreCase));
    bool Passes(PbSignature callee, IReadOnlyList<PbExpr> arguments) {
      var hidden = callee.Source.Member is null ? 0 : 1;
      return Enumerable.Range(0, Math.Min(arguments.Count, callee.Parameters.Count - hidden)).Any(argument => callee.Parameters[argument + hidden].Source.IsArray
        && ArrayNamed(arguments[argument]) is { } passed && passed.Equals(name, StringComparison.OrdinalIgnoreCase) && this.Resizes(callee, argument + hidden));
    }

    return Walk(body).Any(statement => statement switch {
      PbCallStatement call => Named(call.Name).Any(callee => Passes(callee, call.Arguments)),
      PbMemberCall call => Members(call.Name).Any(callee => Passes(callee, call.Arguments)),
      _ => false
    }) || Walk(body).SelectMany(Expressions).SelectMany(Descendants).OfType<PbCall>().Any(call => call.Target switch {
      PbName target => Named(target.Name).Any(callee => Passes(callee, call.Arguments)),
      PbMember target => Members(target.Name).Any(callee => Passes(callee, call.Arguments)),
      _ => false
    });
  }

  /// <summary>Whether the procedure resizes the array of its parameter: a <c>REDIM</c> or an <c>ERASE</c> of it, or a procedure it passes it to that resizes it.</summary>
  private bool Resizes(PbSignature procedure, int index) {
    var parameter = procedure.Parameters[index].Source;
    if (this._arrayResized.TryGetValue(parameter, out var known))
      return known;
    this._arrayResized[parameter] = false;
    var name = parameter.Name;
    bool Same(string other) => other.Equals(name, StringComparison.OrdinalIgnoreCase);
    var body = procedure.Source.Body;
    var resized = Walk(body).Any(statement => statement is PbDim { Kind: PbDeclareKind.ReDim } dim && dim.Variables.Any(variable => Same(variable.Name))
      || statement is PbErase erase && erase.Names.Any(erased => Same(erased.Name)));
    resized = resized || this.PassesToResizer(body, name);
    this._arrayResized[parameter] = resized;
    return resized;
  }

  /// <summary>The rank a body gives the array of a name.</summary>
  private static int ArrayRank(IReadOnlyList<PbStatement> body, string name) {
    var rank = 1;
    bool Named(PbExpr expression) => expression is PbName { Name: var named } && named.Equals(name, StringComparison.OrdinalIgnoreCase)
      || expression is PbCall { Target: PbName { Name: var called }, Arguments.Count: 0 } && called.Equals(name, StringComparison.OrdinalIgnoreCase);
    foreach (var expression in Walk(body).SelectMany(Expressions).SelectMany(Descendants)) {
      if (expression is not PbCall { Target: PbName { Name: var target } } call)
        continue;
      if (target.Equals(name, StringComparison.OrdinalIgnoreCase))
        rank = Math.Max(rank, call.Arguments.Count);
      else if ((target.Equals("LBOUND", StringComparison.OrdinalIgnoreCase) || target.Equals("UBOUND", StringComparison.OrdinalIgnoreCase))
        && call.Arguments is [var array, PbInteger { Value: var dimension }] && Named(array))
        rank = Math.Max(rank, (int)Math.Min(dimension, 60));
    }

    foreach (var variable in Walk(body).OfType<PbDim>().SelectMany(dim => dim.Variables))
      if (variable.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        rank = Math.Max(rank, variable.Bounds.Count);
    return rank;
  }

  /// <summary>The array of an array parameter in the procedure: reference parameters of its bounds, then of the arrays of its elements.</summary>
  private PbArray ArrayParameter(PbScope scope, string name, PbType element, int rank, bool resized, List<IrLocal> parameters) {
    var mode = resized ? IrLocalMode.Ref : IrLocalMode.Value;
    PbSlot Bound(string which) {
      var local = new IrLocal(scope.LocalName(which), IrType.I32) { Mode = mode };
      parameters.Add(local);
      return new PbSlot(PbType.Long, local, null);
    }

    var variables = new List<(PbSlot, PbSlot)>();
    for (var dimension = 1; dimension <= rank; ++dimension)
      variables.Add((Bound(name + "_lb" + dimension), Bound(name + "_ub" + dimension)));
    var bounds = variables.Select(pair => ((IrExpr)pair.Item1.Load(), (IrExpr)pair.Item2.Load())).ToList();

    PbArray Storage(string storageName, PbType type) {
      if (type.Record is { } record)
        return new PbArray(null, type, rank, bounds, variables) {
          Fields = record.Ordered.ToDictionary(field => field.Name, field => Storage(storageName + "_" + field.Name, field.Type), StringComparer.OrdinalIgnoreCase)
        };
      var local = new IrLocal(scope.LocalName(storageName), IrType.Array(type.Ir)) { Mode = mode };
      parameters.Add(local);
      return new PbArray(new PbSlot(type, local, null), type, rank, bounds, variables);
    }

    return Storage(name, element);
  }

  /// <summary>The arguments of an array parameter: the bounds of the array passed and the arrays of its elements, by reference where the procedure resizes the array.</summary>
  private IEnumerable<IrExpr> ArrayArguments(PbSignature procedure, int index, PbExpr argument) {
    var (source, type, _) = procedure.Parameters[index];
    var passed = argument switch {
      PbCall { Target: PbName name, Arguments.Count: 0 } => this.ArrayOf(name.Name, name.Suffix),
      PbName name => this.ArrayOf(name.Name, name.Suffix),
      _ => null
    } ?? throw this.Unresolved(argument.At, $"'{procedure.Name}' takes an array as its argument {index + 1}");
    if (passed.Segment is not null)
      throw this.Unsupported(argument.At, "an array laid over memory with DIM AT, passed to a procedure");
    if (passed.Element.Stored != type.Stored)
      throw this.Unresolved(argument.At, $"type mismatch: '{procedure.Name}' takes an array of {type} as its argument {index + 1}, not one of {passed.Element}");
    var rank = this._arrayRanks[source];
    if (passed.Rank != rank)
      throw this.Unresolved(argument.At, $"'{procedure.Name}' takes an array of {rank} dimension(s) as its argument {index + 1}, not one of {passed.Rank}");

    if (!this.Resizes(procedure, index)) {
      var values = new List<IrExpr>();
      foreach (var (lower, upper) in passed.Bounds) {
        values.Add(lower);
        values.Add(upper);
      }

      values.AddRange(passed.Leaves.Select(leaf => leaf.Storage.Load()));
      return values;
    }

    // an array that is passed to a procedure that resizes it is a dynamic one, with variables of its bounds
    var references = new List<IrExpr>();
    foreach (var (lower, upper) in passed.Variables!) {
      references.Add(new PbSlotPlace(lower).Reference());
      references.Add(new PbSlotPlace(upper).Reference());
    }

    references.AddRange(passed.Leaves.Select(leaf => new PbSlotPlace(leaf.Storage).Reference()));
    return references;
  }

}
