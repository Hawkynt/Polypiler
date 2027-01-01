using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // The keys compared by the equality of their class (#4665), as Kotlin compares data classes, pairs and triples. Go
  // compares a pointer by identity, so a map of them looks a key up by a digest Go compares, made of the fields the
  // equality reads, and then asks the equality itself. The functions are made for a type of key where one is written.
  private sealed partial class Writer {

    /// <summary>A field of a key as its digest or its hash holds it: the Go type, and the value made of the field.</summary>
    private sealed record KeyPart(IrField Field, GoExpr Type, Func<GoExpr, GoExpr> Of);

    /// <summary>The classes of the module with a value equality.</summary>
    private readonly List<IrClassType> _valued = [];

    /// <summary>The functions of the types of keys: their digest, their equality and their Java hash, by the name of the helper.</summary>
    private readonly Dictionary<(string Purpose, IrType Key), string> _keyFunctions = [];

    /// <summary>The struct types of the digests of more than one field, and of a type above several classes.</summary>
    private readonly Dictionary<IrTypeDeclaration, string> _digests = new(ReferenceEqualityComparer.Instance);

    /// <summary>What writes the functions named and not written yet; one of them may name others.</summary>
    private readonly Queue<Func<GoDecl>> _pendingKeys = [];

    /// <summary>Whether a map compares its keys by the equality of a class.</summary>
    private bool IsValueKeyed(IrType map) => KeyOf(map) is { IsObject: true } key && this.ValuedBelow(key).Any();

    /// <summary>The classes with a value equality an object of a type may be of.</summary>
    private IEnumerable<IrClassType> ValuedBelow(IrType type) => this._valued.Where(valued => IrType.Object(valued).IsAssignableTo(type));

    /// <summary>The class of a type of key every object of which is of that class.</summary>
    private IrClassType? OnlyClass(IrType key) => key.ClassType is { Equality: not null } type && !this._bases.Contains(type) ? type : null;

    /// <summary>The Go type of a map keyed by value.</summary>
    private GoInstance ValueMapTypeOf(IrType map, GoExpr key, GoExpr value) {
      if (this.IsHashed(map)) {
        this.Helper(GoHelpers.HashEntry);
        return new GoInstance(this.Helper(GoHelpers.ValueHashMap), [key, value]);
      }

      if (this.IsSlotted(map))
        this.Inexpressible($"a {map} keyed by value whose slots are freed");

      this.Helper(GoHelpers.ValueEntry);
      return new GoInstance(this.Helper(GoHelpers.ValueMap), [key, this.DigestTypeOf(KeyOf(map)), value]);
    }

    /// <summary>A new map keyed by value, with the functions of its keys.</summary>
    private GoExpr NewValueMap(IrCollection operation) {
      var key = KeyOf(operation.Type);
      var type = (GoInstance)((GoStar)this.MapTypeOf(operation.Type)).Operand;
      return this.IsHashed(operation.Type)
        ? Call(new GoInstance(this.Helper(GoHelpers.NewValueHashMap), type.Arguments), [.. this.Operands(operation.Arguments), Name(this.JavaHashFunction(key.ClassType!)), Name(this.KeyEquality(key))])
        : new GoUnary("&", new GoComposite(type, [new GoKeyValue(Name("digest"), Name(this.DigestFunction(key))), new GoKeyValue(Name("equal"), Name(this.KeyEquality(key)))]));
    }

    /// <summary>Writes the functions of the keys, and those they need in turn.</summary>
    private void WriteKeyFunctions() {
      while (this._pendingKeys.TryDequeue(out var write))
        this._generated.Add(write());

      this._function = "";
    }

    /// <summary>The name of a function of a type of key, which is written once the functions of the module are.</summary>
    private string KeyFunction(string purpose, IrType key, Func<string, GoDecl> write) {
      if (this._keyFunctions.TryGetValue((purpose, key), out var known))
        return known;

      var name = this.TakeHelper("ply" + purpose + this._types[key.Declaration!]);
      this._keyFunctions[(purpose, key)] = name;
      this._pendingKeys.Enqueue(() => write(name));
      return name;
    }

    /// <summary>
    /// The equality of two keys: the same object, or two of one class its equality calls equal. Below a type above such
    /// classes each is asked for; a class another derives from is refused, since the test for it finds that one too.
    /// </summary>
    private string KeyEquality(IrType key) => this.KeyFunction("Same", key, name => {
      var (a, b) = (new IrLocal("a", key), new IrLocal("b", key));
      var (left, right) = (new IrLocalRef(a), new IrLocalRef(b));
      IrExpr same = new IrReferenceEquals(left, right);
      if (this.OnlyClass(key) is { } only)
        return this.KeyHelper(name, [a, b], [], IrType.Bool, new IrReturn(new IrBinary(IrBinaryOp.LogicalOr, same, And(And(IsPresent(left), IsPresent(right)), Equal(only, left, right)))));

      var locals = new List<IrLocal>();
      var statements = new List<IrStmt>();
      foreach (var type in this.ValuedBelow(key)) {
        if (this._bases.Contains(type))
          this.Inexpressible($"a key of {key} of the class '{type.Name}', which another derives from,");

        var reference = IrType.Object(type);
        var (first, second) = (new IrLocal("x", reference), new IrLocal("y", reference));
        locals.AddRange([first, second]);
        statements.Add(new IrDeclare(first, new IrAsCast(reference, left)));
        statements.Add(new IrIf(IsPresent(new IrLocalRef(first)), new IrBlock([
          new IrDeclare(second, new IrAsCast(reference, right)),
          new IrReturn(And(IsPresent(new IrLocalRef(second)), Equal(type, new IrLocalRef(first), new IrLocalRef(second))))
        ]), null));
      }

      return this.KeyHelper(name, [a, b], locals, IrType.Bool, [new IrIf(same, new IrBlock([new IrReturn(new IrConst(IrType.Bool, 1))]), null), .. statements, new IrReturn(new IrConst(IrType.Bool, 0))]);

      static IrExpr And(IrExpr one, IrExpr other) => new IrBinary(IrBinaryOp.LogicalAnd, one, other);
      static IrExpr Equal(IrClassType type, IrExpr one, IrExpr other) => new IrCall(type.Equality!, IrType.Bool, [one, other]);
    });

    private static IrExpr IsPresent(IrExpr reference) => new IrUnary(IrUnaryOp.LogicalNot, new IrReferenceEquals(reference, new IrNull(reference.Type)));

    /// <summary>A function the writer states in the IR, as a helper.</summary>
    private GoFuncDecl KeyHelper(string name, IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals, IrType result, params IrStmt[] statements)
      => this.Function(new IrFunction(name, false, result, parameters, locals, new IrBlock(statements))) with { Name = name, IsHelper = true };

    /// <summary>The Go type of the digest of a key: that of the only field, or a struct of them; of objects of several classes a struct of the digests of each.</summary>
    private GoExpr DigestTypeOf(IrType key) {
      if (this.OnlyClass(key) is not { } type)
        return Name(this.DigestStruct(key.Declaration!, () => this.ClassesBelow(key).Select(below => new GoField([this._types[below]], below.Equality is null ? this.TypeOf(IrType.Object(below)) : this.DigestTypeOf(IrType.Object(below))))));

      if (type.Hash is { } hash)
        return this.TypeOf(this._byName[hash].ReturnType);

      var parts = this.DigestParts(type);
      return parts.Count switch {
        0 => new GoStructType([]),
        1 => parts[0].Type,
        _ => Name(this.DigestStruct(type, () => parts.Select(part => new GoField([this._fields[part.Field]], part.Type))))
      };
    }

    /// <summary>The struct of a digest, whose fields are called as those of the class, or as the classes below a type.</summary>
    private string DigestStruct(IrTypeDeclaration type, Func<IEnumerable<GoField>> fields) {
      if (this._digests.TryGetValue(type, out var name))
        return name;

      name = this.TakeHelper("plyKeyOf" + this._types[type]);
      this._digests[type] = name;
      this._generated.Add(new GoTypeDecl(name, new GoStructType([.. fields()])) { IsHelper = true });
      return name;
    }

    /// <summary>The classes a digest tells apart below a type: those with a value equality, then the topmost of the others, whose objects are compared by identity.</summary>
    private IEnumerable<IrClassType> ClassesBelow(IrType key) {
      bool IsBelow(IrClassType type) => IrType.Object(type).IsAssignableTo(key);
      return this.ValuedBelow(key).Concat(this._classes.Where(type => type.Equality is null && IsBelow(type) && !(EmbeddedBy(type) is { } @base && IsBelow(@base))));
    }

    /// <summary>The function that gives the digest of a key, the zero value for <c>nil</c>.</summary>
    private string DigestFunction(IrType key) => this.KeyFunction("Digest", key, name => {
      var (k, digest) = (Name("k"), Name("digest"));
      GoFuncDecl Of(params GoStmt[] body) => new(name, new GoFuncType([new GoField(["k"], this.TypeOf(key))], [new GoField([], this.DigestTypeOf(key))]), new GoBlock(body)) { IsHelper = true };
      if (this.OnlyClass(key) is not { } type) {
        var parameter = new IrLocal("k", key);
        this.BeginFunction(new IrFunction(name, false, IrType.Void, [parameter], [], new IrBlock([])));
        this._scopes.Add([parameter]);
        this.LocalName(parameter);
        var tests = this.ClassesBelow(key).Select(below => {
          var reference = IrType.Object(below);
          var found = Name("x");
          return (GoStmt)new GoIf(new GoAssign([found], ":=", [this.Expression(new IrAsCast(reference, new IrLocalRef(parameter)))]), Differs(found, Name("nil")),
            new GoBlock([new GoAssign([new GoSelector(digest, this._types[below])], "=", [below.Equality is null ? found : Call(Name(this.DigestFunction(reference)), found)]), new GoReturn([digest])]), null);
        }).ToList();
        return Of([new GoVarStmt(new GoValueSpec(["digest"], this.DigestTypeOf(key), [])), .. tests, new GoReturn([digest])]);
      }

      if (type.Hash is { } hash) {
        var (hashed, result) = (new IrLocal("k", key), this._byName[hash].ReturnType);
        return this.KeyHelper(name, [hashed], [], result, new IrIf(IsPresent(new IrLocalRef(hashed)), new IrBlock([new IrReturn(new IrCall(hash, result, [new IrLocalRef(hashed)]))]), null), new IrReturn(new IrConst(result, 0)));
      }

      var parts = this.DigestParts(type);
      GoExpr Value(KeyPart part) => part.Of(new GoSelector(k, this._fields[part.Field]));
      if (parts.Count == 0)
        return Of(new GoReturn([new GoComposite(this.DigestTypeOf(key), [])]));

      GoExpr made = parts.Count == 1 ? Value(parts[0]) : new GoComposite(this.DigestTypeOf(key), [.. parts.Select(part => new GoKeyValue(Name(this._fields[part.Field]), Value(part)))]);
      return Of(
        new GoVarStmt(new GoValueSpec(["digest"], this.DigestTypeOf(key), [])),
        new GoIf(null, Differs(k, Name("nil")), new GoBlock([new GoAssign([digest], "=", [made])]), null),
        new GoReturn([digest]));
    });

    /// <summary>The fields of a class its digest holds: those equal objects hold equal values of, which Go compares.</summary>
    private IReadOnlyList<KeyPart> DigestParts(IrClassType type)
      => [.. type.EqualityFields.Select(field => this.DigestPart(type, field, this.PlaceType(field), value => value)).OfType<KeyPart>()];

    /// <summary>A field of a digest, or <see langword="null"/> for one Go cannot compare as the equality does; an equal digest is then no equal key, which the equality tells.</summary>
    private KeyPart? DigestPart(IrClassType owner, IrField field, IrType type, Func<GoExpr, GoExpr> read) => type switch {
      { IsOptional: true, Underlying: { } held } => this.DigestPart(owner, field, held, IsHeldByPointer(held) ? value => Call(this.Helper(GoHelpers.KeyHeld), read(value)) : read),
      { IsFloat: true } => new(field, Name("uint64"), value => Call(this.Helper(GoHelpers.KeyBits), type.Kind == IrTypeKind.F64 ? read(value) : Call(Name("float64"), read(value)))),
      { IsString: true } => new(field, this.TypeOf(type), read),
      { IsObject: true } when this.OnlyClass(type) is { } nested => this.LeadsTo(nested, owner, []) ? null : new(field, this.DigestTypeOf(type), value => Call(Name(this.DigestFunction(type)), read(value))),
      { IsObject: true } => this.MayBeRecord(type) || IsError(type) || IsRoot(type) || this.ValuedBelow(type).Any() ? null : new(field, this.TypeOf(type), read),
      _ => IsScalar(type) ? new(field, this.TypeOf(type), read) : null
    };

    /// <summary>Whether the digest of a class would hold that of another: a digest that leads back to its own class has no end.</summary>
    private bool LeadsTo(IrClassType from, IrClassType to, HashSet<IrClassType> seen)
      => ReferenceEquals(from, to) || seen.Add(from) && from.EqualityFields.Any(field => (field.Type.IsOptional ? field.Type.Underlying! : field.Type) is { IsObject: true } type && this.OnlyClass(type) is { } next && this.LeadsTo(next, to, seen));

    /// <summary>The function that gives the Java hash of a key, <c>31 * hash + hash(field)</c> over the fields of its equality and 0 for <c>nil</c>, as Kotlin's data classes, pairs and triples have it.</summary>
    private string JavaHashFunction(IrClassType type) => this.KeyFunction("Hash", IrType.Object(type), name => {
      var (k, hash) = (Name("k"), Name("hash"));
      List<GoStmt> steps = [];
      foreach (var field in type.EqualityFields) {
        var value = this.JavaHashPart(this.PlaceType(field), new GoSelector(k, this._fields[field]));
        steps.Add(new GoAssign([hash], "=", [steps.Count == 0 ? value : new GoBinary(new GoBinary(new GoInt(31), "*", hash), "+", value)]));
      }

      return new GoFuncDecl(name, new GoFuncType([new GoField(["k"], this.TypeOf(IrType.Object(type)))], [new GoField([], Name("uint32"))]), new GoBlock([
        new GoVarStmt(new GoValueSpec(["hash"], Name("uint32"), [])),
        new GoIf(null, Differs(k, Name("nil")), new GoBlock(steps), null),
        new GoReturn([hash])
      ])) { IsHelper = true };
    });

    /// <summary>The Java hash of a field, 0 for an absent value.</summary>
    private GoExpr JavaHashPart(IrType type, GoExpr value) => type switch {
      { IsOptional: true, Underlying: { IsObject: true } held } => this.JavaHashPart(held, value),
      { IsOptional: true, Underlying: { } held } => Call(this.Helper(GoHelpers.HashHeld), value, this.Helper(GoHelpers.HashOf(held))),
      { IsObject: true } => Call(Name(this.JavaHashFunction(type.ClassType!)), value),
      _ => Call(this.Helper(GoHelpers.HashOf(type)), value)
    };

  }

}
