using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Objects as struct literals (#3590). Go leaves the order of a call and the read of a variable beside it
  // open, and a literal has its fields struct by struct, so a store moves into the literal only where no
  // program can tell.
  private sealed partial class Writer {

    /// <summary>The stores of the constructors that are nothing but a struct literal, by the function of the constructor.</summary>
    private readonly Dictionary<string, IReadOnlyList<IrFieldStore>> _literals = new(StringComparer.Ordinal);

    /// <summary>
    /// The stores of a constructor that does nothing else: one into each field, of a constant or a parameter, every
    /// parameter once and in the order the arguments are evaluated in; <see langword="null"/> for any other.
    /// </summary>
    private static IReadOnlyList<IrFieldStore>? LiteralOf(IrFunction constructor) {
      var stores = new List<IrFieldStore>();
      var parameters = new Queue<IrLocal>(constructor.Parameters);
      var self = parameters.Dequeue();
      foreach (var statement in constructor.Body.Statements) {
        if (statement is not IrFieldStore { Target: IrLocalRef { Local: var target } } store || target != self || stores.Any(earlier => ReferenceEquals(earlier.Field, store.Field)))
          return null;

        if (store.Value is IrLocalRef { Local: var given } ? !parameters.TryDequeue(out var next) || next != given || given.IsReference : store.Value is not (IrConst or IrStrConst or IrNull))
          return null;

        stores.Add(store);
      }

      return parameters.Count == 0 ? stores : null;
    }

    /// <summary>The struct literal of a new object of a constructor that is one.</summary>
    private GoExpr Literal(IrNew created, IReadOnlyList<IrFieldStore> stores) {
      var arguments = new Queue<IrExpr>(created.Arguments);
      var values = this.Operands([.. stores.Select(store => this.As(store.Value is IrLocalRef ? arguments.Dequeue() : store.Value, this.PlaceType(store.Field)))]);
      var type = created.Type.ClassType!;
      var elements = stores.Zip(values).Where(pair => !IsZeroOf(pair.First.Field, pair.Second)).Select(pair => (GoExpr)new GoKeyValue(Name(this.FieldName(pair.First.Field)), pair.Second));
      return new GoUnary("&", new GoComposite(Name(this._types[type]), [.. elements, .. this.Zeros(type, [.. stores.Select(store => store.Field)])])) { Type = created.Type };
    }

    /// <summary>Whether a value is what Go gives a field nothing is stored into.</summary>
    private static bool IsZeroOf(IrField field, GoExpr value) => value switch {
      GoInt { Value.IsZero: true } => field.Type.Representation.IsNumeric,
      GoFloat { Text: var text } => field.Type.Representation.IsNumeric && text.All(character => character is '0' or '.'),
      GoString { Value: "" } => field.Type.IsString,
      GoIdent { Name: "false" } => field.Type.Kind == IrTypeKind.Bool,
      GoIdent { Name: "nil" } => true,
      _ => false
    };

    /// <summary>What a value of a literal is made of, which says what may stand beside it.</summary>
    private enum Made {

      /// <summary>Parameters, constants and new objects of them.</summary>
      Fixed,

      /// <summary>What a call could change, or what may panic in front of one.</summary>
      Read,

      /// <summary>The call of a function with nothing but <see cref="Fixed"/> arguments.</summary>
      Called,

      /// <summary>Calls and reads in one expression, in the order it has.</summary>
      Mixed

    }

    /// <summary>
    /// Takes the stores a body begins with into the literal of the object: how many statements that are, and the
    /// elements, those of a base class in the literal of its struct.
    /// </summary>
    /// <param name="type">The class of the object.</param>
    /// <param name="constructor">Its constructor.</param>
    /// <param name="body">The function of its body.</param>
    private (int Taken, IReadOnlyList<GoExpr> Elements) LiteralOf(IrClassType type, IrFunction constructor, GoFuncDecl body) {
      var receiver = this.LocalName(constructor.Parameters[0]);
      var parameters = constructor.Parameters.Skip(1).Where(parameter => !parameter.IsReference).Select(this.LocalName).ToHashSet(StringComparer.Ordinal);
      var stored = new Dictionary<IrClassType, List<(string Name, GoExpr? Value)>>(ReferenceEqualityComparer.Instance);
      var kinds = new List<Made>();
      var taken = 0;
      foreach (var statement in body.Body.Statements) {
        if (this.StoreOf(type, receiver, statement) is not var (owner, field, name, value) || stored.Values.Any(names => names.Exists(earlier => earlier.Name == name)) || this.KindOf(value, parameters) is not { } kind)
          break;

        if (kind != Made.Fixed)
          kinds.Add(kind);
        if (kinds.Count > 1 && (kinds.Contains(Made.Mixed) || kinds.Distinct().Count() > 1 || (kind == Made.Called && stored.Keys.Any(other => !ReferenceEquals(other, owner)))))
          break;

        if (!stored.TryGetValue(owner, out var fields))
          stored[owner] = fields = [];

        fields.Add((name, field is not null && IsZeroOf(field, value) ? null : value));
        ++taken;
      }

      return (taken, Elements(type));

      IReadOnlyList<GoExpr> Elements(IrClassType of) {
        var elements = new List<GoExpr>();
        if (EmbeddedBy(of) is { } @base && Elements(@base) is { Count: > 0 } inherited)
          elements.Add(new GoKeyValue(Name(this._types[@base]), new GoComposite(Name(this._types[@base]), inherited)));

        var own = stored.GetValueOrDefault(of, []);
        elements.AddRange(own.Where(element => element.Value is not null).Select(element => new GoKeyValue(Name(element.Name), element.Value!)));
        elements.AddRange(of.Fields.Where(field => field.Type.IsBigInt && !own.Exists(element => element.Name == this.FieldName(field))).Select(field => new GoKeyValue(Name(this.FieldName(field)), this.Big(0))));
        return elements;
      }
    }

    /// <summary>The store into a field of a new object a statement is, with the class that has the field, which is none of the source for the message and the inner exception of an exception; <see langword="null"/> for any other statement and a value that names the object.</summary>
    private (IrClassType Class, IrField? Field, string Name, GoExpr Value)? StoreOf(IrClassType type, string receiver, GoStmt statement) {
      if (statement is not GoAssign { Op: "=", Left: [GoSelector { Target: GoIdent target, Name: var name }], Right: [var value] } || target.Name != receiver || GoSyntaxRewriter.Names(value).Contains(receiver))
        return null;

      var owner = type.Lineage.First(candidate => this._messages.GetValueOrDefault(candidate) == name || this._inners.GetValueOrDefault(candidate) == name || candidate.Fields.Any(field => this._fields.GetValueOrDefault(field) == name));
      return (owner, owner.Fields.FirstOrDefault(field => this._fields.GetValueOrDefault(field) == name), name, value);
    }

    /// <summary>The body of a constructor that has a function of its own without the stores of zeros into fields of its class it begins with: the object holds them, since a constructor calls another one before it does anything else.</summary>
    private GoFuncDecl WithoutZeros(IrClassType type, IrFunction constructor, GoFuncDecl body) {
      var receiver = this.LocalName(constructor.Parameters[0]);
      var written = new HashSet<string>(StringComparer.Ordinal);
      var kept = new List<GoStmt>();
      var statements = body.Body.Statements;
      var index = 0;
      for (; index < statements.Count && this.StoreOf(type, receiver, statements[index]) is var (_, field, name, value); ++index)
        if (field is null || !type.Fields.Contains(field, ReferenceEqualityComparer.Instance) || !IsZeroOf(field, value) || written.Contains(name)) {
          written.Add(name);
          kept.Add(statements[index]);
        }

      return body with { Body = new GoBlock([.. kept, .. statements.Skip(index)]) };
    }

    /// <summary>The functions and conversions of Go that read nothing but their arguments and change nothing.</summary>
    private static readonly HashSet<string> _harmless = new(["bool", "float32", "float64", "int", "int8", "int16", "int32", "int64", "len", "max", "min", "string", "uint", "uint8", "uint16", "uint32", "uint64"], StringComparer.Ordinal);

    /// <summary>What a value is made of; <see langword="null"/> for one that may not move: with a closure in a call or the address of a variable.</summary>
    private Made? KindOf(GoExpr value, IReadOnlySet<string> parameters) {
      switch (value) {
        case GoInt or GoFloat or GoString or GoFuncLit:
          return Made.Fixed;
        case GoIdent { Name: var name }:
          return parameters.Contains(name) || name is "nil" or "true" or "false" ? Made.Fixed : Made.Read;
        case GoComposite composite:
          return Together(composite.Elements.Select(element => element is GoKeyValue pair ? pair.Value : element), Made.Fixed);
        case GoCall { Callee: GoIdent { Name: "make" } } made:
          return Together(made.Arguments.Skip(1), Made.Read);
        case GoCall { Callee: GoIdent { Name: var called } } call when _harmless.Contains(called):
          return Together(call.Arguments, Made.Fixed);
        case GoCall call when !GoSyntaxRewriter.DescendantsAndSelf(call).Any(node => node is GoFuncLit):
          return Together(call.Arguments, Made.Fixed) switch {
            Made.Fixed when call.Callee is GoIdent { Name: var function } && !this._globals.ContainsValue(function) => Made.Called,
            null => null,
            _ => Made.Mixed
          };
        // A division may panic, in front of what a call does.
        case GoBinary { Op: "/" or "%" } division:
          return Together([division.Left, division.Right], Made.Read);
        // The place of a text that may be missing, &[]string{x}[0].
        case GoUnary { Operand: GoIndex { Target: GoComposite boxed } }:
          return this.KindOf(boxed, parameters);
        case GoUnary { Op: not "&" } or GoUnary { Operand: GoComposite } or GoBinary:
          return Together(GoSyntaxRewriter.Children(value).Cast<GoExpr>(), Made.Fixed);
        case GoSelector or GoIndex or GoStar or GoSliceExpr:
          return Together(GoSyntaxRewriter.Children(value).OfType<GoExpr>(), Made.Read);
        default:
          return null;
      }

      // One call among constants and parameters is a call; beside anything else the expression alone has the order.
      Made? Together(IEnumerable<GoExpr> parts, Made least) {
        var all = least;
        foreach (var part in parts) {
          if (this.KindOf(part, parameters) is not { } kind)
            return null;

          all = kind == Made.Fixed ? all : all == Made.Fixed || (all == Made.Read && kind == Made.Read) ? kind : Made.Mixed;
        }

        return all;
      }
    }

  }

}
