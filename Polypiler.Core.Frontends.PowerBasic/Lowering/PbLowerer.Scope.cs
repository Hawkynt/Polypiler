using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

internal sealed partial class PbLowerer {

  /// <summary>
  /// The names of the main program or of one procedure: its variables and arrays by name and type
  /// suffix, the locals and temporaries of its IR function and the statements that give them their
  /// first values. The main program's variables are globals, so that its procedures and <c>DEF FN</c>s
  /// reach them; a procedure's are locals, its <c>STATIC</c> ones globals of their own.
  /// </summary>
  private sealed class PbScope(PbLowerer owner, PbSignature? signature, bool isMain) {

    public PbSignature? Signature { get; } = signature;

    public bool IsMain { get; } = isMain;

    /// <summary>The variables by key (name in upper case and the suffix of the type).</summary>
    public Dictionary<string, PbSlot> Variables { get; } = new(StringComparer.Ordinal);

    /// <summary>The key of a variable declared with <c>AS</c> by its name alone, which the name without a suffix reaches.</summary>
    public Dictionary<string, string> Declared { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, PbArray> Arrays { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> DeclaredArrays { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The keys of the main program's variables and arrays declared <c>SHARED</c>.</summary>
    public HashSet<string> Shared { get; } = new(StringComparer.Ordinal);

    /// <summary>The result of a <c>FUNCTION</c> or <c>DEF FN</c>, which an assignment to its name sets.</summary>
    public PbSlot? Result { get; private set; }

    /// <summary>The statements that give the locals their first values and allocate the arrays of constant bounds.</summary>
    public List<IrStmt> Prologue { get; } = [];

    private readonly List<IrLocal> _locals = [];

    /// <summary>The locals of the scope made so far: its variables and temporaries.</summary>
    public IReadOnlyList<IrLocal> Locals => this._locals;
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private int _temporaries;

    public static string Key(string name, PbType type) => name.ToUpperInvariant() + type.Suffix;

    /// <summary>A name for a local of the function, unique in it and distinct from the module's names.</summary>
    public string LocalName(string wanted) {
      var name = Sanitized(wanted);
      var unique = name;
      for (var counter = 2; owner._moduleNames.Contains(unique) || !this._names.Add(unique); ++counter)
        unique = name + "_" + counter;
      return unique;
    }

    /// <summary>A temporary of the function, declared with its default value at its start.</summary>
    public IrLocal Temporary(IrType type) {
      var local = new IrLocal(this.LocalName($"ply{++this._temporaries}"), type);
      this._locals.Add(local);
      this.Prologue.Add(new IrDeclare(local, Zero(type)));
      return local;
    }

    public void AddParameter(PbParameter parameter, PbType type, PbSlot slot) {
      var key = Key(parameter.Name, type);
      if (this.Variables.ContainsKey(key))
        throw owner.Unresolved(parameter.At, $"the parameter '{parameter.Name}' is declared twice");
      this.Variables[key] = slot;
      if (parameter.Type is not null)
        this.Declared[parameter.Name] = key;
    }

    public void AddArrayParameter(PbParameter parameter, PbType type, PbArray array) {
      var key = Key(parameter.Name, type);
      if (!this.Arrays.TryAdd(key, array))
        throw owner.Unresolved(parameter.At, $"the parameter '{parameter.Name}()' is declared twice");
      if (parameter.Type is not null)
        this.DeclaredArrays[parameter.Name] = key;
    }

    /// <summary>A new scalar variable of the scope: a local, or a global for a <c>STATIC</c> one and for one of the main program that is shared.</summary>
    public PbSlot NewVariable(string name, PbType type, bool isStatic, PbAt at) {
      type = type.Stored;
      return this.NewVariable(name, type, isStatic || (this.IsMain && owner._globalKeys.Contains(Key(name, type))), at, isStatic);
    }

    private PbSlot NewVariable(string name, PbType type, bool global, PbAt at, bool isStatic) {
      if (this.IsMain && owner.AddressedVariable(name, type, at) is { } addressed)
        return addressed;
      if (this.IsMain && owner.HandledVariable(name, type, at) is { } handled)
        return handled;
      if (type.Record is { } record)
        return new PbSlot(type, null, null) {
          Fields = record.Ordered.ToDictionary(field => field.Name, field => this.NewVariable(name + "_" + field.Name, field.Type, global, at, isStatic), StringComparer.OrdinalIgnoreCase)
        };
      var initial = owner.DefaultValue(type, at);
      if (global) {
        var held = new IrGlobal(owner.ModuleName(isStatic && !this.IsMain ? this.Signature!.IrName + "_" + name : name), type.Ir, initial);
        owner._globals.Add(held);
        return new PbSlot(type, null, held);
      }

      return new PbSlot(type, this.NewLocal(name, type.Ir, initial), null);
    }

    public IrLocal NewLocal(string name, IrType type, IrExpr initial) {
      var local = new IrLocal(this.LocalName(name), type);
      this._locals.Add(local);
      this.Prologue.Add(new IrDeclare(local, initial));
      return local;
    }

    /// <summary>Declares a scalar variable by a declaration of the scope.</summary>
    public PbSlot DeclareVariable(PbDeclared variable, bool isStatic) {
      var key = Key(variable.Source.Name, variable.Type);
      if (this.Variables.TryGetValue(key, out var existing))
        return existing;
      var created = this.NewVariable(variable.Source.Name, variable.Type, isStatic, variable.Source.At);
      owner.NotePointer(created, variable.Source.Name, variable.Source.Type, variable.Source.At);
      this.Variables[key] = created;
      if (variable.Source.Type is not null)
        this.Declared[variable.Source.Name] = key;
      return created;
    }

    public void SetResult(PbSignature function) {
      var type = function.Returns!;
      this.Result = new PbSlot(type, this.NewLocal(function.Source.Name, type.Ir, owner.DefaultValue(type, function.Source.At)), null);
    }

    /// <summary>The variables, arrays and links to the main program's shared names that the statements of a body declare, before any of them is lowered.</summary>
    public void Declare(IReadOnlyList<PbStatement> body) {
      if (this.Signature is { IsFunction: true } function)
        this.SetResult(function);
      owner.RefuseInitializedTwice(body, this.Signature);
      // a value that gives a variable its type (#4143) or an array the type of its elements (#4127) may name any
      // variable the body declares: those come first, then these in the order of the source
      var untyped = new List<(PbDim Dim, Parsing.PbVariable Variable)>();
      foreach (var dim in Walk(body).OfType<PbDim>())
        foreach (var source in dim.Variables)
          if (source.Inferred || source.Elements is not null)
            untyped.Add((dim, source));
          else
            this.Declare(source, dim, body);

      foreach (var (dim, source) in untyped) {
        var typed = source with { Type = source.Elements is { } values ? owner.InferredElement(source, values) : owner.InferredType(source) };
        if (source.Inferred)
          this.RefuseNameInUse(typed, body);
        if (this.IsMain)
          owner.NoteInferred(typed);
        this.Declare(typed, dim, body);
      }
    }

    /// <summary>One variable or array of a <c>DIM</c>, <c>STATIC</c>, <c>LOCAL</c>, <c>SHARED</c> or <c>REDIM</c> of a body.</summary>
    private void Declare(Parsing.PbVariable source, PbDim dim, IReadOnlyList<PbStatement> body) {
      if (!this.IsMain && dim.Kind == PbDeclareKind.Shared) {
        this.LinkShared(source);
        return;
      }

      if (dim.Kind == PbDeclareKind.ReDim && this.SharedFromMain(source, body) is { } shared) {
        this.Arrays.TryAdd(shared, owner._main.Arrays[shared]);
        this.DeclaredArrays.TryAdd(source.Name, shared);
        return;
      }

      var isArray = source.IsArray || dim.Kind == PbDeclareKind.ReDim;
      // REDIM name(...) without a type is the array another DIM or REDIM gave a type.
      var typed = isArray && source.Type is null && source.Suffix.Length == 0
        ? Walk(body).OfType<PbDim>().SelectMany(other => other.Variables).FirstOrDefault(other => other.Type is not null && string.Equals(other.Name, source.Name, StringComparison.OrdinalIgnoreCase)) ?? source
        : source;
      var type = owner.TypeOf(typed.Name, typed.Suffix, typed.Type, typed.At);
      var variable = new PbDeclared(source, type);
      if (isArray)
        this.DeclareArray(variable, dim, body);
      else
        this.DeclareVariable(variable, dim.Kind == PbDeclareKind.Static && !this.IsMain);
      if (this.IsMain && (dim.Shared || source.Shared))
        this.Shared.Add((isArray ? "()" : "") + Key(source.Name, type));
    }

    /// <summary>
    /// Refuses <c>DIM x = value</c> where <c>x</c> with the suffix of the type the value gives is in use as well:
    /// pbc keeps two variables, <c>x</c> and <c>x%</c>, where both are one here.
    /// </summary>
    private void RefuseNameInUse(Parsing.PbVariable typed, IReadOnlyList<PbStatement> body) {
      var key = Key(typed.Name, owner.TypeOf(typed.Name, "", typed.Type, typed.At));
      if (this.Variables.ContainsKey(key) || NamesBefore(body, typed).Any(name => Key(name.Name, PbType.OfSuffix(name.Suffix) ?? owner.Default(name.Name)) == key))
        throw owner.Unsupported(typed.At, $"DIM {typed.Name} = value beside a variable {typed.Name} with the suffix of the value's type");
    }

    /// <summary>
    /// The key of the main program's shared array that a <c>REDIM</c> of a procedure resizes: one the
    /// procedure declares no array of its own by, <see langword="null"/> otherwise.
    /// </summary>
    private string? SharedFromMain(Parsing.PbVariable source, IReadOnlyList<PbStatement> body) {
      if (this.IsMain || Walk(body).OfType<PbDim>().Any(other => other.Kind is not (PbDeclareKind.ReDim or PbDeclareKind.Shared)
        && other.Variables.Any(variable => string.Equals(variable.Name, source.Name, StringComparison.OrdinalIgnoreCase))))
        return null;
      var mainKey = this.MainArrayKey(source);
      return owner._main.Arrays.ContainsKey(mainKey) && owner._main.Shared.Contains("()" + mainKey) ? mainKey : null;
    }

    /// <summary>The key of the main program's array a name of a procedure names: the type the main program declares it with where the name gives none.</summary>
    private string MainArrayKey(Parsing.PbVariable source)
      => source.Type is null && source.Suffix.Length == 0 && owner._main.DeclaredArrays.TryGetValue(source.Name, out var declared)
        ? declared
        : owner.MainKey(source.Name, source.Suffix, source.Type, source.At);

    /// <summary><c>SHARED name</c> in a procedure: the name is the main program's variable or array.</summary>
    private void LinkShared(Parsing.PbVariable source) {
      var key = owner.MainKey(source.Name, source.Suffix, source.Type, source.At);
      if (source.IsArray) {
        var mainKey = this.MainArrayKey(source);
        this.Arrays[mainKey] = owner._main.Arrays.TryGetValue(mainKey, out var array) ? array : throw owner.Unresolved(source.At, $"SHARED names the array '{source.Name}()', which the main program does not declare");
        this.DeclaredArrays[source.Name] = mainKey;
        return;
      }

      if (!owner._main.Variables.TryGetValue(key, out var variable)) {
        variable = owner._main.NewVariable(source.Name, owner.TypeOf(source.Name, source.Suffix, source.Type, source.At), false, source.At);
        owner._main.Variables[key] = variable;
      }

      this.Variables[key] = variable;
      this.Declared[source.Name] = key;
    }

    private void DeclareArray(PbDeclared variable, PbDim dim, IReadOnlyList<PbStatement> body) {
      var source = variable.Source;
      var key = Key(source.Name, variable.Type);
      if (this.Arrays.ContainsKey(key))
        return;

      var element = variable.Type.Stored;
      // an array laid over memory with DIM AT, or one of the main program an element of which the program takes the address of
      if (dim.Segment is not null || this.IsMain && owner._addressedArrays.Contains(source.Name) && element.IsNumeric && element.Kind is not (PbKind.Ext or PbKind.Bcd)) {
        this.Arrays[key] = this.LaidOverMemory(source, element, this.IsMain && owner._globalKeys.Contains("()" + key), dim.Segment is null);
        if (source.Type is not null)
          this.DeclaredArrays[source.Name] = key;
        return;
      }

      var rank = Math.Max(Walk(body).OfType<PbDim>().SelectMany(other => other.Variables)
        .Where(other => string.Equals(other.Name, source.Name, StringComparison.OrdinalIgnoreCase)).Max(other => other.Bounds.Count), 1);
      // a STATIC array of a procedure and a shared one of the main program live in globals, a dynamic one with globals of its bounds
      var global = dim.Kind == PbDeclareKind.Static && !this.IsMain || this.IsMain && owner._globalKeys.Contains("()" + key);
      var dynamic = dim.Kind == PbDeclareKind.ReDim || dim.Virtual || source.Bounds.Count == 0
        || Walk(body).OfType<PbDim>().Any(other => other.Kind == PbDeclareKind.ReDim && other.Variables.Any(redim => string.Equals(redim.Name, source.Name, StringComparison.OrdinalIgnoreCase)))
        || source.Bounds.Any(bound => !owner.IsConstant(bound.Upper) || bound.Lower is { } lower && !owner.IsConstant(lower))
        || owner.PassesToResizer(body, source.Name)
        || global && this.IsMain && owner.ResizedByAProcedure(source.Name);
      var name = global && !this.IsMain ? this.Signature!.IrName + "_" + source.Name : source.Name;

      PbArray array;
      if (dynamic) {
        var variables = new List<(PbSlot, PbSlot)>();
        for (var dimension = 1; dimension <= rank; ++dimension)
          variables.Add((this.NewBound(name + "_lb" + dimension, 0, global), this.NewBound(name + "_ub" + dimension, -1, global)));
        array = this.NewArray(name, element, rank, [.. variables.Select(pair => ((IrExpr)pair.Item1.Load(), (IrExpr)pair.Item2.Load()))], variables, global, 0, held: global);
      } else {
        var bounds = source.Bounds.Select(bound => (
          (IrExpr)Int32(bound.Lower is { } lower ? owner.ConstantInteger(lower, source.At) : owner.BaseOf(dim)),
          (IrExpr)Int32(owner.ConstantInteger(bound.Upper, source.At)))).ToList();
        var length = bounds.Aggregate(1L, (product, bound) => product * Math.Max(((IrConst)bound.Item2).Value - ((IrConst)bound.Item1).Value + 1, 0));
        if (length > int.MaxValue)
          throw owner.Unresolved(source.At, $"the array '{source.Name}' has more elements than an array holds");
        array = this.NewArray(name, element, rank, bounds, null, global, (int)length);
      }

      this.Arrays[key] = array;
      if (dim.Virtual)
        owner._virtualArrays.Add(array);
      if (source.Type is not null)
        this.DeclaredArrays[source.Name] = key;
    }

    /// <summary>An array laid over memory with <c>DIM ... AT</c>: variables of its bounds and of its segment, which the <c>DIM</c> sets; globals for a shared one.</summary>
    private PbArray LaidOverMemory(Parsing.PbVariable source, PbType element, bool global, bool allocated) {
      if (!element.IsNumeric || element.Kind is PbKind.Ext or PbKind.Bcd)
        throw owner.Unsupported(source.At, $"an array of {element} laid over memory with DIM AT");
      if (source.Bounds.Count == 0)
        throw owner.Unresolved(source.At, $"DIM AT lays the array '{source.Name}' over memory without its bounds");
      var name = source.Name;
      var variables = new List<(PbSlot, PbSlot)>();
      for (var dimension = 1; dimension <= source.Bounds.Count; ++dimension)
        variables.Add((this.NewBound(name + "_lb" + dimension, 0, global), this.NewBound(name + "_ub" + dimension, -1, global)));
      return new PbArray(null, element, variables.Count, [.. variables.Select(pair => ((IrExpr)pair.Item1.Load(), (IrExpr)pair.Item2.Load()))], variables) {
        Segment = this.NewBound(name + "_seg", 0, global),
        Allocated = allocated
      };
    }

    /// <summary>The arrays that hold the elements: one of scalars, or one per field of a record, of a length.</summary>
    private PbArray NewArray(string name, PbType element, int rank, IReadOnlyList<(IrExpr, IrExpr)> bounds, IReadOnlyList<(PbSlot, PbSlot)>? variables, bool global, int length, bool held = false) {
      if (element.Record is { } record)
        return new PbArray(null, element, rank, bounds, variables) {
          Fields = record.Ordered.ToDictionary(field => field.Name, field => this.NewArray(name + "_" + field.Name, field.Type, rank, bounds, variables, global, length, held), StringComparer.OrdinalIgnoreCase)
        };
      var storageType = IrType.Array(element.Ir);
      var initial = owner.NewStorage(element, Int32(length));
      PbSlot storage;
      if (held) {
        storage = owner.HeldArray(name, element, storageType, initial);
      } else if (global) {
        var array = new IrGlobal(owner.ModuleName(name), storageType, initial);
        owner._globals.Add(array);
        storage = new PbSlot(element, null, array);
      } else {
        storage = new PbSlot(element, this.NewLocal(name, storageType, initial), null);
      }

      return new PbArray(storage, element, rank, bounds, variables);
    }

    private PbSlot NewBound(string name, int value, bool global) {
      if (!global)
        return new PbSlot(PbType.Long, this.NewLocal(name, IrType.I32, Int32(value)), null);
      var held = new IrGlobal(owner.ModuleName(name), IrType.I32, Int32(value));
      owner._globals.Add(held);
      return new PbSlot(PbType.Long, null, held);
    }

    public IrFunction Function(string name, bool isPublic, IrType returnType, IReadOnlyList<IrLocal> parameters, List<IrStmt> body) {
      var lowered = new PbStatementsInValues(this).Block(new IrBlock(body));
      return new(name, isPublic, returnType, parameters, [.. this._locals], new IrBlock([.. this.Prologue, .. lowered.Statements]));
    }

  }

  /// <summary>A declared variable with the type its declaration gives it.</summary>
  private sealed record PbDeclared(Parsing.PbVariable Source, PbType Type);

  /// <summary>The statements that allocate the arrays of constant bounds of the main program, at the start of <c>Main</c>.</summary>
  private readonly List<IrStmt> _mainPrologue = [];

  /// <summary>Every statement of a body, those inside blocks too, procedures' bodies excluded.</summary>
  private static IEnumerable<PbStatement> Walk(IReadOnlyList<PbStatement> statements) {
    foreach (var statement in statements) {
      yield return statement;
      IEnumerable<PbStatement> inner = statement switch {
        PbIf conditional => conditional.Branches.SelectMany(branch => branch.Body).Concat(conditional.Else ?? []),
        PbSelect select => select.Cases.SelectMany(arm => arm.Body).Concat(select.Else ?? []),
        PbFor loop => loop.Body,
        PbDo loop => loop.Body,
        PbDefer defer => [defer.Statement],
        _ => []
      };
      foreach (var nested in Walk([.. inner]))
        yield return nested;
    }
  }

  private static IrExpr Zero(IrType type) => type.Kind switch {
    IrTypeKind.String => new IrStrConst(""),
    IrTypeKind.Array => type.Element!.IsString ? Intrinsic(IrIntrinsicOp.ArrayOf, type) : new IrNewArray(type, new IrConst(IrType.I32, 0)),
    _ => new IrConst(type, 0)
  };

  /// <summary>The value a variable of a type starts with: zero, an empty string, a fixed string of spaces, a record of such fields.</summary>
  private IrExpr DefaultValue(PbType type, PbAt at) => type.Kind switch {
    PbKind.Fixed => new IrStrConst(new string('\0', type.Length)),
    PbKind.Asciiz => new IrStrConst(""),
    PbKind.String => new IrStrConst(""),
    _ => new IrConst(type.Ir, 0)
  };

}
