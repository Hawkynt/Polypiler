using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>Raised inside the lowering of a construct the frontend does not import or of a name it cannot resolve; reported where it stands.</summary>
internal sealed class PbRefusal(DiagnosticDescriptor descriptor, PbAt at, string argument) : Exception(argument) {

  public DiagnosticDescriptor Descriptor { get; } = descriptor;

  public PbAt At { get; } = at;

}

/// <summary>The diagnostics the lowering reports with: of a construct it does not import, and of a name or a type it cannot resolve.</summary>
internal sealed record PbReporting(DiagnosticDescriptor Unsupported, DiagnosticDescriptor Unresolved);

/// <summary>A value of an expression: the IR that computes it and its PowerBASIC type.</summary>
internal readonly record struct PbValue(IrExpr Expr, PbType Type) {

  /// <summary>The values an exact integer operation of pb36 can give, which a parent operation widens from (#4166); <see langword="null"/> where they are those of the type.</summary>
  public (Int128 Low, Int128 High)? Range { get; init; }

}

/// <summary>A variable: a local, a parameter (passed by reference or not) or a global, and its type; of a record, one such variable per field.</summary>
internal sealed class PbSlot(PbType type, IrLocal? local, IrGlobal? global) {

  public PbType Type { get; } = type;

  public IrLocal? Local { get; } = local;

  public IrGlobal? Global { get; } = global;

  /// <summary>The variables of the fields of a record, <see langword="null"/> for a scalar.</summary>
  public IReadOnlyDictionary<string, PbSlot>? Fields { get; init; }

  /// <summary>The field of the module's object that holds the value in <see cref="Global"/>: the elements of a dynamic array that lives in a global.</summary>
  public IrField? Held { get; init; }

  /// <summary>The bytes in memory that hold the value of a variable whose address the program takes.</summary>
  public PbPlace? Memory { get; init; }

  public IrExpr Load() => this.Memory is { } memory ? memory.Load()
    : this.Local is { IsReference: true } reference ? new IrRefLoad(reference)
    : this.Local is { } local ? new IrLocalRef(local)
    : this.Held is { } field ? new IrFieldLoad(new IrGlobalRef(this.Global!), field)
    : new IrGlobalRef(this.Global!);

  /// <summary>Writes the variable; one in memory is written through its place, which <see cref="Memory"/> is.</summary>
  public IrStmt Store(IrExpr value) => this.Local is { IsReference: true } reference ? new IrRefStore(reference, value)
    : this.Local is { } local ? new IrAssign(local, value)
    : this.Held is { } field ? new IrFieldStore(new IrGlobalRef(this.Global!), field, value)
    : new IrGlobalAssign(this.Global!, value);

}

/// <summary>
/// An array: the variable that holds its elements in one IR array, the first subscript fastest, its element type, and the
/// bounds of each dimension - constants for an array declared with constant bounds and never resized,
/// variables otherwise.
/// </summary>
internal sealed class PbArray(PbSlot? storage, PbType element, int rank, IReadOnlyList<(IrExpr Lower, IrExpr Upper)> bounds, IReadOnlyList<(PbSlot Lower, PbSlot Upper)>? variables) {

  /// <summary>The arrays of the fields of an array of records, which share its bounds; <see langword="null"/> for an array of scalars.</summary>
  public IReadOnlyDictionary<string, PbArray>? Fields { get; init; }

  /// <summary>The arrays of scalars that hold the elements: the array itself, or those of its fields.</summary>
  public IEnumerable<PbArray> Leaves => this.Fields is { } fields ? fields.Values.SelectMany(member => member.Leaves) : [this];

  public PbSlot Storage => storage ?? throw new InvalidOperationException("an array of records is held by the arrays of its fields");

  public PbType Element { get; } = element;

  public int Rank { get; } = rank;

  public IReadOnlyList<(IrExpr Lower, IrExpr Upper)> Bounds { get; } = bounds;

  /// <summary>The variables of the bounds of a dynamic array, <see langword="null"/> for one of constant bounds.</summary>
  public IReadOnlyList<(PbSlot Lower, PbSlot Upper)>? Variables { get; } = variables;

  /// <summary>The variable of the segment of an array laid over memory with <c>DIM ... AT</c>, <see langword="null"/> for one with elements of its own.</summary>
  public PbSlot? Segment { get; init; }

  /// <summary>Whether the array lies in memory because the program takes the address of an element: its <c>DIM</c> allocates its bytes.</summary>
  public bool Allocated { get; init; }

}

/// <summary>A procedure's signature, which calls are checked against.</summary>
internal sealed record PbSignature(string Name, string IrName, bool IsFunction, bool IsDefFn, PbType? Returns, IReadOnlyList<(PbParameter Source, PbType Type, bool ByVal)> Parameters, PbProcedure Source);

/// <summary>
/// Lowers a parsed PowerBASIC program into the IR: the <c>TYPE</c>s and equates first, then every
/// procedure, then the main program as <c>Main</c>, then the helpers the lowering called. Integer
/// <c>+</c>, <c>-</c> and <c>*</c> are computed wide and wrapped at the store, as the compiler's x87 code
/// computes them; a real stored into an integer rounds half to even; <c>AND</c>, <c>OR</c> and the
/// comparisons give -1 and 0 and evaluate both operands.
/// </summary>
internal sealed partial class PbLowerer(string file, List<Diagnostic> diagnostics, PbReporting reporting) {

  private readonly Dictionary<string, PbRecord> _records = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, PbValue> _equates = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, PbSignature> _procedures = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The names of the pb36 <c>FUNCTION</c> members of the program, which <c>o.F</c> may call.</summary>
  private readonly HashSet<string> _memberFunctions = new(StringComparer.OrdinalIgnoreCase);
  private readonly List<IrGlobal> _globals = [];
  private readonly HashSet<string> _moduleNames = new(StringComparer.OrdinalIgnoreCase);
  private readonly PbType[] _defaults = Enumerable.Repeat(PbType.Single, 26).ToArray();

  /// <summary>The scope of the main program, whose variables are globals; the procedures see those declared <c>SHARED</c>, and <c>DEF FN</c> all of them.</summary>
  private PbScope _main = null!;

  /// <summary>The scope being lowered.</summary>
  private PbScope _scope = null!;

  /// <summary>Whether the procedures lowered are the frontend's own helpers, which may name the IR's operations (<c>PLY_…</c>).</summary>
  private bool _helper;

  /// <summary>Whether the program is pb36, which computes integer <c>+ - *</c> and negation exactly (#4166).</summary>
  public bool Pb36 { get; init; }

  /// <summary>Whether integer <c>+ - *</c> and negation are exact here: in a pb36 program, not in a helper, not under <c>$ERROR OVERFLOW ON</c>.</summary>
  private bool Exact => this.Pb36 && !this._helper && !this.Checks(PbChecks.Overflow);

  /// <summary>Whether a <c>QUAD</c> prints every digit, as pb36 writes it, where PowerBASIC 3.5 prints it as a real.</summary>
  private bool ExactText => this.Pb36 && !this._helper;

  /// <summary>Where the statement being lowered starts, which a refusal without a place of its own is reported at.</summary>
  private PbAt _current = new(file, 1);

  private PbRefusal Unsupported(PbAt at, string construct) => new(reporting.Unsupported, at.File is null ? this._current : at, construct);

  private PbRefusal Unresolved(PbAt at, string message) => new(reporting.Unresolved, at.File is null ? this._current : at, message);

  private void Report(PbRefusal refusal)
    => diagnostics.Add(Diagnostic.Create(refusal.Descriptor, new SourceRange(refusal.At.File, refusal.At.Line, 1, refusal.At.Line, 1), refusal.Message));

  /// <summary>Lowers a program into a module of the given name.</summary>
  public IrModule? Lower(PbProgram program, string name) {
    var statements = program.Statements;
    this._main = new PbScope(this, null, isMain: true);
    var main = this.ModuleName("Main");
    this._chains = Chains(statements);
    var pass = this._chains ? this.ModuleName("PlyMainPass") : main;
    try {
      this.Collect(statements);
    } catch (PbRefusal refusal) {
      this.Report(refusal);
      return null;
    }

    var functions = new List<IrFunction>();
    foreach (var procedure in statements.OfType<PbProcedure>()) {
      try {
        functions.Add(this.LowerProcedure(this._procedures[procedure.Name]));
      } catch (PbRefusal refusal) {
        this.Report(refusal);
      }
    }

    try {
      functions.Insert(0, this.LowerMain(statements, pass));
    } catch (PbRefusal refusal) {
      this.Report(refusal);
    }

    if (diagnostics.Count > 0)
      return null;

    functions.AddRange(this.Helpers());

    if (this._newStrings is { } newStrings)
      functions.Add(this.NewStringsFunction(newStrings));
    functions.AddRange(this._hostFunctions.Values);
    if (this._chains)
      functions.Insert(0, this.Passes(main, pass));
    var types = this.HoldArrays(functions);
    List<IrModuleConst> constants = this._dataTable is { } table ? [table] : [];
    // A PowerBASIC string is bytes, and so are the screen and the redirected streams (#3977).
    return new IrModule(name, functions, constants) {
      Globals = [.. this._globals],
      Types = types,
      StandardStreams = IrTextEncoding.Latin1
    };
  }

  #region Declarations

  /// <summary>The keys of the main program's variables (<c>KEY</c>) and arrays (<c>()KEY</c>) that are globals: those a procedure shares or a <c>DEF FN</c> names.</summary>
  private readonly HashSet<string> _globalKeys = new(StringComparer.Ordinal);

  /// <summary>The names without a suffix or a type among them (<c>name</c>, <c>()name</c>): the variable or array of the main program they reach may take its type from its value, and its key with it.</summary>
  private readonly HashSet<string> _globalNames = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The key of a variable or an array of the main program, once its value has given it its type (<c>DIM x = value</c>, <c>DIM a() = { ... }</c>).</summary>
  private void NoteInferred(Parsing.PbVariable typed) {
    var key = PbScope.Key(typed.Name, this.TypeOf(typed.Name, typed.Suffix, typed.Type, typed.At));
    var prefix = typed.IsArray ? "()" : "";
    if (this._globalNames.Contains(prefix + typed.Name))
      this._globalKeys.Add(prefix + key);
    if (!typed.IsArray)
      this._mainDeclared[typed.Name] = key;
  }

  /// <summary>The lower bound a dimension that gives none takes in each <c>DIM</c>, <c>REDIM</c> and <c>TYPE</c>: the last <c>OPTION BASE</c> before it in the source, else 0.</summary>
  private readonly Dictionary<PbStatement, int> _bases = new(ReferenceEqualityComparer.Instance);

  /// <summary>The lower bound of a dimension of a statement that gives none.</summary>
  private int BaseOf(PbStatement statement) => this._bases.GetValueOrDefault(statement);

  /// <summary>The key of each variable the main program declares with <c>AS</c>, by its name.</summary>
  private readonly Dictionary<string, string> _mainDeclared = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The statements of the main program: all but the procedures and the declarations.</summary>
  private static List<PbStatement> MainBody(IReadOnlyList<PbStatement> statements)
    => [.. statements.Where(statement => statement is not (PbProcedure or PbTypeDeclaration or PbDefType or PbEquate or PbDeclare or PbTypeAlias or PbEnum))];

  /// <summary>The declarations of the program before any statement is lowered: <c>DEFtype</c>s, <c>TYPE</c>s, equates, procedures, the main program's variables and the <c>DATA</c> of the whole program.</summary>
  private void Collect(IReadOnlyList<PbStatement> statements) {
    foreach (var def in statements.OfType<PbDefType>())
      foreach (var (from, to) in def.Ranges)
        for (var letter = char.ToUpperInvariant(from); letter <= char.ToUpperInvariant(to); ++letter)
          this._defaults[letter - 'A'] = PbType.OfDefType(def.Type);

    this.CollectFields(statements);
    this._scope = this._main;
    this.DeclareAliases(statements);
    foreach (var statement in statements)
      if (statement is PbEquate equate)
        this.DeclareEquate(equate);
      else if (statement is PbEnum enumeration)
        this.DeclareMembers(enumeration);

    // OPTION BASE holds from where it stands in the source to the next one, as the compiler reads it
    var current = 0;
    foreach (var statement in statements.SelectMany(statement => statement is PbProcedure procedure ? Walk(procedure.Body) : Walk([statement]))) {
      if (statement is PbOptionBase option) {
        var value = this.ConstantInteger(option.Base, option.At);
        if (value is not (0 or 1))
          throw this.Unresolved(option.At, "OPTION BASE takes 0 or 1");
        current = (int)value;
      } else if (statement is PbDim or PbTypeDeclaration) {
        this._bases[statement] = current;
      }
    }

    // a TYPE's array fields take their lower bounds from OPTION BASE, and its bounds may be equates
    foreach (var type in statements.OfType<PbTypeDeclaration>())
      this.DeclareRecord(type);

    var procedures = statements.OfType<PbProcedure>().ToList();
    this._memberFunctions.UnionWith(procedures.Where(procedure => procedure.IsFunction).Select(procedure => procedure.Member).OfType<string>());
    foreach (var procedure in procedures) {
      if (this._procedures.ContainsKey(procedure.Name))
        throw this.Unresolved(procedure.At, $"the procedure '{procedure.Name}' is declared twice");
      this._procedures[procedure.Name] = this.Signature(procedure);
    }

    var main = MainBody(statements);
    foreach (var dim in Walk(main).OfType<PbDim>())
      foreach (var variable in dim.Variables.Where(variable => variable.Type is not null))
        this._mainDeclared.TryAdd(variable.Name, PbScope.Key(variable.Name, this.TypeOf(variable.Name, variable.Suffix, variable.Type, variable.At)));
    this.FindGlobals(main, procedures);
    this.FindAddressed(statements);
    this.FindAsmNames(statements);
    this._usesFiles = OpensFiles(statements);
    this.ReadChecks(statements);
    this._traps = HandlesErrors(statements) || this._checks != PbChecks.None || statements.SelectMany(statement => statement is PbProcedure procedure ? Walk(procedure.Body) : Walk([statement])).Any(statement => statement is PbExitFar);
    this._tracksColumn = statements.SelectMany(statement => statement is PbProcedure procedure ? Walk(procedure.Body) : Walk([statement])).OfType<PbPrint>().Any(UsesColumn) || UsesCursor(statements);
    this._main.Declare(main);
    this.CollectData(statements);
  }

  /// <summary>The key of a name of the main program: its own type, else the type the main program declares it with, else its default.</summary>
  private string MainKey(string name, string suffix, PbTypeRef? type, PbAt at)
    => type is null && suffix.Length == 0 && this._mainDeclared.TryGetValue(name, out var key) ? key : PbScope.Key(name, this.TypeOf(name, suffix, type, at));

  /// <summary>The names a <c>REDIM</c> of a procedure resizes: a shared array of the main program of such a name is a dynamic one.</summary>
  private readonly HashSet<string> _resizedByProcedures = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The bodies of the procedures, whose calls may pass a shared array of the main program to a procedure that resizes it.</summary>
  private readonly List<IReadOnlyList<PbStatement>> _passedToResizers = [];

  /// <summary>Whether a procedure resizes a shared array of the main program, by a <c>REDIM</c> or by passing it to a procedure that resizes it.</summary>
  private bool ResizedByAProcedure(string name)
    => this._resizedByProcedures.Contains(name) || this._passedToResizers.Any(body => this.PassesToResizer(body, name));

  /// <summary>The main program's variables and arrays that live in globals: declared <c>SHARED</c>, named by a procedure's <c>SHARED</c>, or named in a <c>DEF FN</c>.</summary>
  private void FindGlobals(List<PbStatement> main, List<PbProcedure> procedures) {
    void Add(Parsing.PbVariable variable, bool array) {
      this._globalKeys.Add((array ? "()" : "") + this.MainKey(variable.Name, variable.Suffix, variable.Type, variable.At));
      if (variable.Type is null && variable.Suffix.Length == 0)
        this._globalNames.Add((array ? "()" : "") + variable.Name);
    }

    foreach (var dim in Walk(main).OfType<PbDim>()) {
      // COMMON variables live in globals, which a CHAIN to the program keeps
      if (dim.Common)
        this._common.AddRange(dim.Variables);
      foreach (var variable in dim.Variables.Where(variable => dim.Shared || variable.Shared || dim.Common))
        Add(variable, variable.IsArray || dim.Kind == PbDeclareKind.ReDim);
    }
    foreach (var procedure in procedures) {
      foreach (var dim in Walk(procedure.Body).OfType<PbDim>().Where(dim => dim.Kind == PbDeclareKind.Shared))
        foreach (var variable in dim.Variables)
          Add(variable, variable.IsArray);
      foreach (var redim in Walk(procedure.Body).OfType<PbDim>().Where(dim => dim.Kind == PbDeclareKind.ReDim))
        this._resizedByProcedures.UnionWith(redim.Variables.Select(variable => variable.Name));
      this._passedToResizers.Add(procedure.Body);
      if (!procedure.IsDefFn)
        continue;
      var parameters = procedure.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
      foreach (var expression in Walk(procedure.Body).SelectMany(Expressions).SelectMany(Descendants)) {
        if (expression is PbName { Name: var name } named && !name.StartsWith('%') && !parameters.Contains(name) && !this._procedures.ContainsKey(name)) {
          var key = this.MainKey(name, named.Suffix, null, named.At);
          this._globalKeys.Add(key);
          this._globalKeys.Add("()" + key);
          if (named.Suffix.Length == 0)
            this._globalNames.UnionWith([name, "()" + name]);
        }
      }
    }
  }

  /// <summary>The most elements an array field of a <c>TYPE</c> has: each is a field of its own, which a subscript that is no constant selects among.</summary>
  private const int MaxArrayField = 1024;

  /// <summary>The TYPE whose fields are being declared, which a pointer field may name before it is complete.</summary>
  private string? _declaring;

  private void DeclareRecord(PbTypeDeclaration declaration) {
    if (this._records.ContainsKey(declaration.Name))
      throw this.Unresolved(declaration.At, $"the TYPE '{declaration.Name}' is declared twice");
    var record = new PbRecord(declaration.Name);
    // its own fields may point at it before it is complete, a list's or a tree's node (#4252)
    this._declaring = declaration.Name;
    foreach (var variable in declaration.Fields) {
      var type = this.TypeOf(variable.Name, variable.Suffix, variable.Type, variable.At).Stored;
      if (record.Fields.ContainsKey(variable.Name) || record.Arrays.ContainsKey(variable.Name))
        throw this.Unresolved(variable.At, $"the TYPE '{declaration.Name}' has the field '{variable.Name}' twice");
      if (!variable.IsArray) {
        record.Fields[variable.Name] = type;
        record.Ordered.Add((variable.Name, type));
        continue;
      }

      // an array field: one field per element, the first subscript fastest, as PowerBASIC lays them out
      if (variable.Bounds.Count == 0)
        throw this.Unresolved(variable.At, $"the array field '{variable.Name}' of the TYPE '{declaration.Name}' has no bounds");
      var bounds = variable.Bounds.Select(bound => (Lower: bound.Lower is { } lower ? this.ConstantInteger(lower, variable.At) : this.BaseOf(declaration), Upper: this.ConstantInteger(bound.Upper, variable.At))).ToList();
      var count = bounds.Aggregate(1L, (product, bound) => product * Math.Max(bound.Upper - bound.Lower + 1, 0));
      if (count is < 1 or > MaxArrayField)
        throw this.Unsupported(variable.At, $"an array field of {count} elements (a TYPE holds 1 to {MaxArrayField} here)");
      var names = new List<string>();
      void Elements(int dimension, string suffix) {
        if (dimension < 0) {
          names.Add(variable.Name + "(" + suffix + ")");
          return;
        }

        for (var index = bounds[dimension].Lower; index <= bounds[dimension].Upper; ++index)
          Elements(dimension - 1, suffix.Length == 0 ? index.ToString(System.Globalization.CultureInfo.InvariantCulture) : index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "," + suffix);
      }

      Elements(bounds.Count - 1, "");
      foreach (var name in names) {
        record.Fields[name] = type;
        record.Ordered.Add((name, type));
      }

      record.Arrays[variable.Name] = new PbArrayField(type, [.. bounds.Select(bound => ((long)bound.Lower, (long)bound.Upper))], names);
    }

    // a pb36 property whose accessors name FIELD keeps its value in a hidden field (#4178)
    foreach (var accessor in declaration.Methods.Where(method => method.Backing is not null && !record.Fields.ContainsKey(method.Backing) && Walk(method.Body).SelectMany(Expressions).SelectMany(Descendants).Any(NamesField))) {
      var type = this.TypeOf(accessor.Backing!, "", accessor.Returns ?? accessor.Parameters[^1].Type, accessor.At).Stored;
      record.Fields[accessor.Backing!] = type;
      record.Ordered.Add((accessor.Backing!, type));
    }

    if (declaration.IsUnion)
      this.Overlay(record);
    this._declaring = null;
    this._records[declaration.Name] = record;
  }

  private static bool NamesField(PbExpr expression) => expression is PbName { Suffix: "" } name && name.Name.Equals(Parsing.PbParser.FieldWord, StringComparison.OrdinalIgnoreCase);

  /// <summary>The type of a name: its <c>AS</c> clause, else its suffix, else the default of its first letter.</summary>
  private PbType TypeOf(string name, string suffix, PbTypeRef? declared, PbAt at) {
    declared = this.Unaliased(declared);
    if (declared is { IsNullable: true })
      return PbType.Of(this.NullableRecord(declared with { IsNullable = false }, at));

    // a pointer is the DWORD of a segment and an offset; what it points at must be a type
    if (declared is { IsPointer: true }) {
      if (!string.Equals(declared.Name, this._declaring, StringComparison.OrdinalIgnoreCase))
        _ = this.TypeOf(name, "", declared with { IsPointer = false }, at);
      return PbType.Dword;
    }

    if (declared is not null) {
      if (declared.Length is { } length) {
        var asciiz = string.Equals(declared.Name, "ASCIIZ", StringComparison.OrdinalIgnoreCase);
        if (!asciiz && !string.Equals(declared.Name, "STRING", StringComparison.OrdinalIgnoreCase))
          throw this.Unresolved(declared.At, $"'{declared.Name} * n' names no type; only STRING and ASCIIZ have a length");
        var size = this.ConstantInteger(length, declared.At);
        if (size is < 1 or > 32767)
          throw this.Unresolved(declared.At, asciiz ? $"an ASCIIZ string of {size} bytes" : $"a fixed-length string of {size} characters");
        return asciiz ? PbType.Asciiz((int)size) : PbType.Fixed((int)size);
      }

      if (PbType.OfKeyword(declared.Name) is { } keyword)
        return keyword;
      if (this._records.TryGetValue(declared.Name, out var record))
        return record.Union ?? PbType.Of(record);
      return this.SizedType(declared);
    }

    if (suffix.Length > 0)
      return PbType.OfSuffix(suffix) ?? throw this.Unresolved(at, $"the suffix '{suffix}' names no type");
    return this.Default(name);
  }

  /// <summary>pb36's explicit-width names of the classic scalars (#4262, docs/PB36-LANGUAGE.md "Sized type names").</summary>
  private static readonly Dictionary<string, string> _sized = new(StringComparer.OrdinalIgnoreCase) {
    ["UINT8"] = "BYTE", ["INT16"] = "INTEGER", ["UINT16"] = "WORD",
    ["INT32"] = "LONG", ["UINT32"] = "DWORD", ["INT64"] = "QUAD"
  };

  /// <summary>The names pb36 once accepted and removed, each with the name it says to write instead.</summary>
  private static readonly Dictionary<string, string> _removed = new(StringComparer.OrdinalIgnoreCase) {
    ["SBYTE"] = "INT8", ["SHORT"] = "INT16 (or INTEGER)", ["DQUAD"] = "INT128", ["QQUAD"] = "INT256",
    ["OQUAD"] = "INT512", ["DQWORD"] = "UINT128", ["QQWORD"] = "UINT256", ["OWORD"] = "UINT512"
  };

  /// <summary>A type name that is no keyword and no TYPE: a sized name under pb36, else refused, a removed name with what replaces it.</summary>
  private PbType SizedType(PbTypeRef declared) {
    if (_sized.TryGetValue(declared.Name, out var sized))
      return this.Pb36 ? PbType.OfKeyword(sized)! : throw this.Unresolved(declared.At, $"the sized type name '{declared.Name}' needs the pb36 dialect");
    this.RefuseRemoved(declared.Name, declared.At);
    throw this.Unresolved(declared.At, $"the type '{declared.Name}' is not declared");
  }

  /// <summary>Refuses, under pb36, a type name it removed, with the name to write instead.</summary>
  private void RefuseRemoved(string name, PbAt at) {
    if (this.Pb36 && _removed.TryGetValue(name, out var replacement))
      throw this.Unresolved(at, $"{name.ToUpperInvariant()} was removed in pb36: write {replacement}");
  }

  private PbType Default(string name) => char.IsAsciiLetter(name[0]) ? this._defaults[char.ToUpperInvariant(name[0]) - 'A'] : PbType.Single;

  private long ConstantInteger(PbExpr expression, PbAt at) {
    if (this.Constant(expression) is { } folded)
      return folded;
    var saved = this._scope;
    this._scope ??= this._main;
    try {
      var value = this.Expression(expression);
      return value.Expr is IrConst constant && value.Type.IsInteger ? constant.Value : throw this.Unresolved(at, "expected a constant integer");
    } finally {
      this._scope = saved;
    }
  }

  /// <summary>
  /// The signature of a procedure. A parameter is passed by reference only when the procedure may write
  /// it: assigns it, steps it, reads into it or passes it on to a procedure; one it only reads is passed
  /// by value, which is the same for every caller and needs no temporary for an argument that is no variable.
  /// </summary>
  private PbSignature Signature(PbProcedure procedure) {
    PbType? returns = procedure.IsFunction ? this.TypeOf(procedure.Name, procedure.Suffix, procedure.Returns, procedure.At).Stored : null;
    if (returns?.Record is not null)
      throw this.Unsupported(procedure.At, $"the FUNCTION '{procedure.Name}' that returns a {returns}");
    var written = this.Written(procedure.Body);
    var parameters = new List<(PbParameter, PbType, bool)>();
    foreach (var parameter in procedure.Parameters) {
      var type = this.TypeOf(parameter.Name, parameter.Suffix, parameter.Type, parameter.At);
      if (parameter.IsArray)
        this._arrayRanks[parameter] = ArrayRank(procedure.Body, parameter.Name);
      // A DEF FN takes its arguments by value; a TYPE member takes its record by reference, as a member it calls may change it.
      var receiver = procedure.Member is not null && ReferenceEquals(parameter, procedure.Parameters[0]);
      parameters.Add((parameter, type, !receiver && (parameter.ByVal || procedure.IsDefFn || !written.Contains(parameter.Name))));
    }

    return new(procedure.Name, this.ModuleName(procedure.Name), procedure.IsFunction, procedure.IsDefFn, returns, parameters, procedure);
  }

  /// <summary>
  /// The names a body may write: the variables it assigns, steps or reads into, and every name it passes to a
  /// procedure or a function that is no built-in, the record a <c>TYPE</c> member is called on among them.
  /// </summary>
  private HashSet<string> Written(IReadOnlyList<PbStatement> body) {
    var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    void Mark(PbExpr target) {
      switch (target) {
        case PbName name:
          written.Add(name.Name);
          break;
        case PbCall { Target: PbName name }:
          written.Add(name.Name);
          break;
        case PbCall { Target: PbMember element }:
          Mark(element.Target);
          break;
        case PbMember member:
          Mark(member.Target);
          break;
      }
    }

    foreach (var statement in Walk(body)) {
      switch (statement) {
        case PbAssign assign:
          Mark(assign.Target);
          break;
        case PbIncrement increment:
          Mark(increment.Target);
          break;
        case PbReplace replace:
          Mark(replace.Target);
          break;
        case PbBitStatement bit:
          Mark(bit.Target);
          break;
        case PbField field:
          foreach (var item in field.Items)
            Mark(item.Target);
          break;
        case PbArrayStatement array:
          foreach (var option in array.Options.Where(option => option.Kind == "TO"))
            Mark(option.Value!);
          break;
        case PbJustify justify:
          Mark(justify.Target);
          break;
        case PbAscAssign asc:
          Mark(asc.Target);
          break;
        case PbSwap swap:
          Mark(swap.Left);
          Mark(swap.Right);
          break;
        case PbRead read:
          read.Targets.ToList().ForEach(Mark);
          break;
        case PbMidAssign mid:
          Mark(mid.Target);
          break;
        case PbFor loop:
          Mark(loop.Counter);
          break;
        case PbShift shift:
          Mark(shift.Target);
          break;
        case PbCallStatement call:
          call.Arguments.ToList().ForEach(Mark);
          break;
        case PbMemberCall call:
          Mark(call.Receiver);
          call.Arguments.ToList().ForEach(Mark);
          break;
      }

      foreach (var expression in Expressions(statement).SelectMany(Descendants))
        switch (expression) {
          case PbCall { Target: PbName callee } call when !IsBuiltinName(callee.Name + callee.Suffix):
            call.Arguments.ToList().ForEach(Mark);
            break;
          case PbCall { Target: PbMember { Name: var member } } call when this._memberFunctions.Contains(member):
            call.Arguments.ToList().ForEach(Mark);
            break;
          case PbMember member when this._memberFunctions.Contains(member.Name):
            Mark(member.Target);
            break;
          case PbNullMember member when this._memberFunctions.Contains(member.Name):
            Mark(member.Nullable);
            break;
        }
    }

    return written;
  }

  /// <summary>The expressions a statement holds directly, not those of the statements inside it.</summary>
  private static IEnumerable<PbExpr> Expressions(PbStatement statement) => statement switch {
    PbAssign assign => [assign.Target, assign.Value],
    PbCallStatement call => call.Arguments,
    PbMemberCall call => [call.Receiver, .. call.Arguments],
    PbIf conditional => conditional.Branches.Select(branch => branch.Condition),
    PbSelect select => [select.Subject, .. select.Cases.SelectMany(arm => arm.Clauses).SelectMany(clause => clause.Upper is { } upper ? [clause.Value, upper] : new[] { clause.Value })],
    PbFor loop => loop.Step is { } step ? [loop.Counter, loop.Start, loop.End, step] : [loop.Counter, loop.Start, loop.End],
    PbDo loop => loop.Condition is { } condition ? [condition] : [],
    PbOnJump jump => [jump.Selector],
    PbJumpTo jump => [jump.Address],
    PbPrint print => print.Items.OfType<PbPrintValue>().Select(item => item.Value),
    PbIncrement increment => increment.Amount is { } amount ? [increment.Target, amount] : [increment.Target],
    PbSwap swap => [swap.Left, swap.Right],
    PbShift shift => [shift.Target, shift.Count],
    PbMidAssign mid => mid.Length is { } length ? [mid.Target, mid.Start, length, mid.Value] : [mid.Target, mid.Start, mid.Value],
    PbRead read => read.Targets,
    PbRuntimeStatement runtime => runtime.Arguments.OfType<PbExpr>(),
    PbReplace replace => [replace.Find, replace.With, replace.Target],
    PbJustify justify => [justify.Target, justify.Value],
    PbAscAssign asc => [asc.Target, asc.Position, asc.Value],
    PbDirectory directory => [directory.Path],
    PbBitStatement bit => [bit.Target, bit.Bit],
    PbField field => field.Items.SelectMany(item => new[] { item.Width, item.Target }).Prepend(field.File),
    PbArrayStatement array => new PbExpr?[] { array.Start, array.Count }.Concat(array.Options.SelectMany(option => option.Kind == "TAGARRAY" ? [option.Other] : new[] { option.Value, option.Other })).OfType<PbExpr>(),
    PbDim dim => dim.Variables.SelectMany(variable => variable.Bounds).SelectMany(bound => bound.Lower is { } lower ? [lower, bound.Upper] : new[] { bound.Upper }).Concat(dim.Segment is { } segment ? [segment] : []).Concat(dim.Variables.Select(variable => variable.Initializer).OfType<PbExpr>()),
    PbDefSeg { Segment: { } segment } => [segment],
    _ => []
  };

  /// <summary>An expression and every expression inside it.</summary>
  private static IEnumerable<PbExpr> Descendants(PbExpr expression) => Children(expression).SelectMany(Descendants).Prepend(expression);

  /// <summary>The expressions an expression holds directly.</summary>
  private static IEnumerable<PbExpr> Children(PbExpr expression) => expression switch {
    PbCall call => [call.Target, .. call.Arguments],
    PbMember member => [member.Target],
    PbUnary unary => [unary.Operand],
    PbBinary binary => [binary.Left, binary.Right],
    PbTernary ternary => [ternary.Condition, ternary.WhenTrue, ternary.WhenFalse],
    PbCoalesce coalesce => [coalesce.Nullable, coalesce.Default],
    PbNullMember member => [member.Nullable],
    PbParenthesized parenthesized => [parenthesized.Inner],
    PbAny any => [any.Value],
    PbDeref deref => deref.Index is { } index ? [deref.Pointer, index] : [deref.Pointer],
    _ => []
  };

  /// <summary>A name of the module - a function, a global or a type - unique among them, of letters, digits and <c>_</c>.</summary>
  private string ModuleName(string wanted) {
    var name = Sanitized(wanted);
    var unique = name;
    for (var counter = 2; !this._moduleNames.Add(unique); ++counter)
      unique = name + "_" + counter;
    return unique;
  }

  private static string Sanitized(string name) {
    var clean = new string([.. name.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_')]);
    return clean.Length == 0 || char.IsAsciiDigit(clean[0]) ? "_" + clean : clean;
  }

  #endregion

  #region Procedures

  private IrFunction LowerMain(IReadOnlyList<PbStatement> statements, string name) {
    this._scope = this._main;
    var body = MainBody(statements);
    // The END that closes the program is where Main ends anyway.
    if (body is [.., PbEnd] && !NeedsMachine(body))
      body.RemoveAt(body.Count - 1);
    var lowered = this.Body(body, null);
    // A state machine closes the files where its last section returns.
    if (!NeedsMachine(body))
      lowered.AddRange(this.CloseAll());
    this._main.Prologue.AddRange(this._mainPrologue);
    return this._main.Function(name, !this._chains, IrType.Void, [], this.Unhandled(lowered));
  }

  private IrFunction LowerProcedure(PbSignature signature) {
    var scope = new PbScope(this, signature, isMain: false);
    this._scope = scope;
    var parameters = new List<IrLocal>();
    for (var index = 0; index < signature.Parameters.Count; ++index) {
      var (source, type, byVal) = signature.Parameters[index];
      if (source.IsArray) {
        scope.AddArrayParameter(source, type.Stored, this.ArrayParameter(scope, source.Name, type.Stored, this._arrayRanks[source], this.Resizes(signature, index), parameters));
      } else {
        var slot = this.ParameterSlot(scope, source.Name, type.Stored, byVal, parameters);
        scope.AddParameter(source, type.Stored, slot);
        this.NotePointer(slot, source.Name, source.Type, source.At);
      }
    }

    scope.Declare(signature.Source.Body);
    this._loops.Clear();
    var body = this.Probed(this.Body(signature.Source.Body, signature), signature);
    var returnType = signature.Returns?.Ir ?? IrType.Void;
    return scope.Function(signature.IrName, !this._helper, returnType, parameters, body);
  }

  /// <summary>The variable of a parameter: one IR parameter, or one per field of a record.</summary>
  private PbSlot ParameterSlot(PbScope scope, string name, PbType type, bool byVal, List<IrLocal> parameters) {
    if (type.Record is { } record)
      return new PbSlot(type, null, null) {
        Fields = record.Ordered.ToDictionary(field => field.Name, field => this.ParameterSlot(scope, name + "_" + field.Name, field.Type, byVal, parameters), StringComparer.OrdinalIgnoreCase)
      };
    var local = new IrLocal(scope.LocalName(name), type.Ir) { Mode = byVal ? IrLocalMode.Value : IrLocalMode.Ref };
    parameters.Add(local);
    return new PbSlot(type, local, null);
  }

  /// <summary>The statements of a body, with the return of a function's result at its end.</summary>
  private List<IrStmt> Body(IReadOnlyList<PbStatement> statements, PbSignature? signature) {
    if (NeedsMachine(statements))
      return this.Machine(statements, signature);
    var body = this.Block(statements);
    if (signature?.IsFunction == true)
      body.Add(new IrReturn(this._scope.Result!.Load()));
    return body;
  }

  #endregion

}
