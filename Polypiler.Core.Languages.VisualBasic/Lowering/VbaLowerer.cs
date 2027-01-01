using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>Raised inside the lowering of a construct the subset does not hold or a name that names nothing; reported with its line.</summary>
internal sealed class VbaRefusal(DiagnosticDescriptor descriptor, int line, string argument) : Exception(argument) {

  public DiagnosticDescriptor Descriptor { get; } = descriptor;

  public int Line { get; } = line;

}

/// <summary>The diagnostics a frontend reports the refusals of the classic lowering with: of a construct it does not take, and of a name it cannot resolve.</summary>
/// <param name="Unsupported">The descriptor of a construct the lowering does not take.</param>
/// <param name="Unresolved">The descriptor of a name or a call it cannot resolve.</param>
internal sealed record VbaReporting(DiagnosticDescriptor Unsupported, DiagnosticDescriptor Unresolved);

/// <summary>Lowers a parsed standard module into the IR: the declarations first, then every procedure.</summary>
internal sealed partial class VbaLowerer(string file, List<Diagnostic> diagnostics, VisualBasicLocale locale, VbaReporting reporting) {

  /// <summary>The regional settings the module runs under.</summary>
  private readonly VisualBasicLocale _locale = locale;

  /// <summary>A procedure's signature, which calls are checked against.</summary>
  private sealed record Signature(string Name, bool IsPublic, IReadOnlyList<(string Name, VbaType Type, bool ByVal, bool Optional, VbaExpr? Default)> Parameters, VbaType? Returns, VbaProcedure? Source) {

    /// <summary>Whether each parameter is declared <c>Variant</c>, explicitly or by giving no type: a clone's typed one keeps the arithmetic of a <c>Variant</c>.</summary>
    public IReadOnlyList<bool> DeclaredVariant { get; init; } = [];

    /// <summary>Whether the result is declared <c>Variant</c>.</summary>
    public bool DeclaredVariantResult { get; init; }

    /// <summary>The kinds a call's result may hold: those the inference found for a clone, any for a dynamic result.</summary>
    public VbaTags ResultTags { get; init; } = VbaTags.Any;

    /// <summary>Whether each parameter is passed by reference (#1745): a VBScript <c>ByRef</c> one the procedure assigns or passes on.</summary>
    public IReadOnlyList<bool> ByReference { get; init; } = [];

    /// <summary>Whether a parameter is passed by reference, its value written back to the variable passed.</summary>
    public bool ByReferenceAt(int index) => index < this.ByReference.Count && this.ByReference[index];

  }

  private readonly Dictionary<string, VbaType> _types = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, (IrField Field, VbaType Type)> _fields = new(StringComparer.Ordinal);
  private readonly Dictionary<string, VbaValue> _constants = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, (IrGlobal Global, VbaType Type)> _globals = new(StringComparer.OrdinalIgnoreCase);
  private readonly Dictionary<string, Signature> _procedures = new(StringComparer.OrdinalIgnoreCase);
  private readonly List<IrTypeDeclaration> _declarations = [];
  private readonly HashSet<string> _enumTypes = new(StringComparer.OrdinalIgnoreCase);
  private readonly HashSet<string> _usedHelpers = new(StringComparer.Ordinal);
  private int _optionBase;
  private IrGlobal? _err;

  /// <summary>Whether the procedures lowered are the frontend's own helpers, whose floating-point arithmetic is not checked and which may name the IR's operations.</summary>
  private bool _raw;

  private VbaRefusal Unsupported(int line, string construct) => new(reporting.Unsupported, line, construct);

  private VbaRefusal Unresolved(int line, string message) => new(reporting.Unresolved, line, message);

  private void Report(VbaRefusal refusal)
    => diagnostics.Add(Diagnostic.Create(refusal.Descriptor, refusal.Line > 0 ? new SourceRange(file, refusal.Line, 1, refusal.Line, 1) : null, refusal.Message));

  /// <summary>The global that holds <c>Err.Number</c>, made when a procedure first uses it.</summary>
  private IrGlobal Err => this._err ??= new IrGlobal("ErrNumber", IrType.I32, new IrConst(IrType.I32, 0));

  /// <summary>The declarations of the module being lowered.</summary>
  private IReadOnlyList<VbaDeclaration> _module = [];

  /// <summary>
  /// Whether every <c>Variant</c> stays dynamic and the module names the table of
  /// <see cref="Semantics"/>, for the de-dynamicization of the pipeline to type
  /// (<see cref="VisualBasicInference.Dynamic"/>), instead of being written with the framework's typing.
  /// </summary>
  public bool Dynamic {
    get => !this._writeTypes;
    init => this._writeTypes = !value;
  }

  public IrModule? Lower(VbaModule parsed) {
    // The arrays the source declares, before the split of the webs makes Variants arrays too (#1808).
    this._declaredArrays.UnionWith(parsed.Declarations.OfType<VbaProcedure>()
      .Concat(parsed.Declarations.OfType<VbaClassDeclaration>().SelectMany(type => type.Members))
      .SelectMany(procedure => Dims(procedure.Body)).SelectMany(dim => dim.Variables).Where(variable => variable.IsArray));
    this._moduleArrays.UnionWith(parsed.Declarations.OfType<VbaVariableDeclaration>().SelectMany(declaration => declaration.Variables)
      .Where(variable => variable.IsArray).Select(variable => variable.Name));
    parsed = SplitArrays(parsed);
    this._module = parsed.Declarations;
    this._hasClasses = parsed.Declarations.OfType<VbaClassDeclaration>().Any();
    this._hasCurrency = MakesCurrency(parsed);
    // A dictionary's Keys and Items are arrays in a Variant (#1846); so is a fixed array passed to a procedure (#1886).
    this._hasSequences = this.Script && (MakesSequence(parsed) || PassesFixedArray(parsed) || this.Dictionary is not null || this.ArrayList is not null || this.RegExp is not null || this.FileObjects is not null);
    if (this._hasSequences)
      CollectArrayNames(parsed, this._arrayNames);
    parsed = this.HoldReplacedArrays(parsed);
    parsed = this.AddAllocationFields(parsed);
    this.NameClasses(parsed.Declarations.OfType<VbaClassDeclaration>());
    this._dictionary = this.Dictionary is { } dictionary ? this._classes[dictionary] : null;
    this._fileSystem = this.FileSystem is { } system ? this._classes[system] : null;
    this._arrayList = this.ArrayList is { } arrayList ? this._classes[arrayList] : null;
    this._textStream = this.TextStream is { } stream ? this._classes[stream] : null;
    this.NameFileObjects();
    this._adoStream = this.AdoStream is { } ado ? this._classes[ado] : null;
    this.NameRegExp();
    this.RefuseFileSystem(parsed);
    this.RefuseAdoStream(parsed);
    this.PrepareErr(parsed.Declarations);
    var name = parsed.Name ?? Path.GetFileNameWithoutExtension(file);
    var procedures = new List<VbaProcedure>();
    foreach (var declaration in parsed.Declarations) {
      try {
        this.Declare(declaration, procedures);
      } catch (VbaRefusal refusal) {
        this.Report(refusal);
      }
    }

    if (diagnostics.Count > 0)
      return null;

    this.DeclareState();
    this.PassByReference(procedures);
    this.ReleaseParameters(procedures);
    this.PrivateMembers(procedures);
    var functions = this.LowerAll(procedures);
    if (diagnostics.Count > 0)
      return null;

    functions.AddRange(this.ObjectHelpers(functions));
    functions.AddRange(this.Helpers());
    if (diagnostics.Count > 0)
      return null;

    this.DefineClasses(functions);
    var globals = this.Globals().Concat(this._outputs.Values).Concat(this._released.Values).ToList();
    if (this.StateAccessor() is { } accessor)
      functions.Add(accessor);
    // A script of constants alone is the table they make.
    var constants = this.Script && procedures.Count == 0 ? this.ModuleConstants() : [];
    return new IrModule(name, functions, constants) {
      Types = this._declarations,
      Globals = globals,
      DynamicSemantics = this.Dynamic ? Semantics.Instance.Language : null
    };
  }

  /// <summary>The globals of the module's variables, the module's object among them, and those of <c>Err</c>, <c>Debug.Print</c> and standard input.</summary>
  private IEnumerable<IrGlobal> Globals() {
    var globals = this._globals.Values.Select(global => global.Global);
    if (this._state is { } state)
      globals = globals.Append(state);
    return globals.Concat(this.ErrGlobals()).Concat(this.PrintGlobals()).Concat(this.StdInGlobals()).Concat(this.RndGlobals());
  }

  /// <summary>The constants of the module as the constants of the IR's module, each a number, a truth value or a string.</summary>
  private List<IrModuleConst> ModuleConstants() => [.. this._constants.Select(pair => pair.Value.Expr is IrStrConst text
    ? IrModuleConst.OfStrings(pair.Key, IrType.String, [text.Value])
    : new IrModuleConst(pair.Key, pair.Value.Expr.Type, [((IrConst)pair.Value.Expr).Value]))];

  #region Declarations

  private void Declare(VbaDeclaration declaration, List<VbaProcedure> procedures) {
    switch (declaration) {
      case VbaOption option:
        this.Option(option);
        break;
      case VbaTypeDeclaration type:
        var record = new IrStructType(type.Name);
        this._types[type.Name] = new(VbaKind.Record, record);
        var fields = new List<IrField>();
        foreach (var variable in type.Fields) {
          var fieldType = this.VariableType(variable, true);
          var field = new IrField(variable.Name, fieldType.Ir, false);
          fields.Add(field);
          this._fields[Key(record, variable.Name)] = (field, fieldType);
        }

        record.Define(fields);
        this._declarations.Add(record);
        break;
      case VbaEnumDeclaration enumeration:
        // An Enum's members are Long constants; a variable of the Enum is a Long ([MS-VBAL] 5.2.3.4).
        this._enumTypes.Add(enumeration.Name);
        long next = 0;
        foreach (var member in enumeration.Members) {
          var value = member.Value is null ? next : this.ConstantValue(member.Value, member.Line);
          if (value is < int.MinValue or > int.MaxValue)
            throw this.Unsupported(member.Line, $"the Enum value {value}, which is no Long");
          this._constants[member.Name] = new(new IrConst(IrType.I32, value), VbaType.Long);
          next = value + 1;
        }

        break;
      case VbaConstDeclaration constant:
        this.Constant(constant.Name, constant.Type, constant.Value, constant.Line, this._constants);
        break;
      case VbaVariableDeclaration variables:
        foreach (var variable in variables.Variables) {
          var type = this.VariableType(variable, false, this._module.OfType<VbaProcedure>().SelectMany(procedure => procedure.Body));
          // A reference starts as Nothing, which a global holds without an initializer.
          var global = new IrGlobal("g" + variable.Name, type.Ir, type.IsObject ? null : this.Initial(variable, type));
          this._globals[variable.Name] = (global, type);
          if (type.IsArray && !variable.IsDynamicArray && variable.Bounds.Count > 0)
            this._fixedGlobals.Add(variable.Name);
        }

        break;
      case VbaProcedure procedure:
        if (this._procedures.ContainsKey(procedure.Name) || this._classes.ContainsKey(procedure.Name))
          throw this.Unresolved(procedure.Line, $"the procedure '{procedure.Name}' is declared twice");
        this._procedures[procedure.Name] = this.SignatureOf(procedure);
        procedures.Add(procedure);
        break;
      case VbaClassDeclaration type:
        this.DeclareClass(type, procedures);
        this.ExecuteOf(type);
        break;
      case VbaUnsupportedDeclaration unsupported:
        throw this.Unsupported(unsupported.Line, unsupported.Construct);
    }
  }

  private void Option(VbaOption option) {
    var words = option.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    switch (words.FirstOrDefault()?.ToLowerInvariant()) {
      case "explicit":
        break;
      case "base" when words.Length == 2 && words[1] is "0" or "1":
        this._optionBase = words[1] == "1" ? 1 : 0;
        break;
      case "compare" when words.Length == 2 && string.Equals(words[1], "Binary", StringComparison.OrdinalIgnoreCase):
        break;
      case "private" when words.Length == 2 && string.Equals(words[1], "Module", StringComparison.OrdinalIgnoreCase):
        break;
      default:
        throw this.Unsupported(option.Line, "Option " + option.Text);
    }
  }

  private static string Key(IrStructType record, string field) => record.Name + "." + field.ToUpperInvariant();

  /// <summary>The value of a constant expression of integers, as an enum member's value needs it.</summary>
  private long ConstantValue(VbaExpr expression, int line) {
    var value = this.ConstantExpression(expression, line);
    return value.Expr is IrConst { Type.IsInteger: true } constant ? constant.Value : throw this.Unsupported(line, "a value that is no integer constant where Visual Basic needs one");
  }

  /// <summary>A constant: its value lowered, of the declared type or the literal's, and recorded under its name.</summary>
  private void Constant(string name, VbaTypeRef? declared, VbaExpr value, int line, Dictionary<string, VbaValue> into) {
    var lowered = this.ConstantExpression(value, line);
    if (declared is not null)
      lowered = new(this.Coerce(lowered, this.TypeOf(declared, false), line), this.TypeOf(declared, false));
    into[name] = lowered;
  }

  /// <summary>An expression of literals and constants, lowered outside any procedure.</summary>
  private VbaValue ConstantExpression(VbaExpr expression, int line) {
    if (!IsConstant(expression))
      throw this.Unsupported(line, "a constant whose value is no constant expression");

    var saved = this._pending;
    this._pending = [];
    try {
      var value = this.Expression(expression);
      if (this._pending.Count > 0)
        throw this.Unsupported(line, "a constant whose value needs statements");
      return value;
    } finally {
      this._pending = saved;
    }
  }

  private static bool IsConstant(VbaExpr expression) => expression switch {
    VbaInteger or VbaFloat or VbaString or VbaBoolean or VbaName or VbaDate => true,
    VbaUnary unary => IsConstant(unary.Operand),
    VbaBinary binary => IsConstant(binary.Left) && IsConstant(binary.Right),
    VbaParenthesized parenthesized => IsConstant(parenthesized.Inner),
    _ => false
  };

  /// <summary>The type a name of a type denotes.</summary>
  private VbaType TypeOf(VbaTypeRef type, bool field) {
    switch (type.Name.ToLowerInvariant()) {
      case "boolean":
        return VbaType.Boolean;
      case "byte":
        return VbaType.Byte;
      case "integer":
        return VbaType.Integer;
      case "long":
        return VbaType.Long;
      case "longlong":
        return VbaType.LongLong;
      case "single":
        return VbaType.Single;
      case "double":
        return VbaType.Double;
      case "string":
        return VbaType.String;
      case "variant":
        return VbaType.Variant;
      case "currency":
        return VbaType.Currency;
      case "date":
        return VbaType.Date;
    }

    if (this._enumTypes.Contains(type.Name))
      return VbaType.Long;
    if (this._types.TryGetValue(type.Name, out var record))
      return record;
    if (this._classes.TryGetValue(type.Name, out var declared))
      return VbaType.ObjectOf(declared.Type);

    var name = type.Name.ToLowerInvariant() switch {
      "object" => "Object",
      "decimal" => "Decimal",
      "longptr" => "LongPtr",
      _ when type.Name.EndsWith(" * n", StringComparison.Ordinal) => "String * n",
      _ => null
    };
    if (name is not null)
      throw this.Unsupported(type.Line, name);

    throw this.Unresolved(type.Line, $"the type '{type.Name}' is not declared");
  }

  /// <summary>The type of a declared variable: an array of its element type with its lower bound, or a scalar. A field of a record holds no array.</summary>
  private VbaType VariableType(VbaVariable variable, bool field, IEnumerable<VbaStatement>? resized = null) {
    var element = variable.Type is null ? VbaType.Variant : this.TypeOf(variable.Type, field);
    if (element.IsVariant && field)
      throw this.Unsupported(variable.Line, $"the Variant field '{variable.Name}' of a Type");
    if (field && element.Kind == VbaKind.String)
      throw this.Unsupported(variable.Line, $"the String field '{variable.Name}' of a Type, which the IR's records do not hold");
    if (!variable.IsArray)
      return element;
    if (field)
      throw this.Unsupported(variable.Line, $"the array field '{variable.Name}' of a Type");
    if (element.Kind is VbaKind.String or VbaKind.Boolean)
      throw this.Unsupported(variable.Line, $"the array of {element}s '{variable.Name}', which the IR's arrays do not hold");

    // A dynamic array takes the lower bound and the dimensions its first ReDim gives it.
    var first = variable.IsDynamicArray ? ReDims(resized ?? [], variable.Name).FirstOrDefault() : null;
    var bounds = variable.Bounds.Count > 0 ? variable.Bounds : first?.Bounds ?? [];
    var lower = bounds.Count > 0 && bounds[0].Lower is { } given ? (int)this.ConstantValue(given, variable.Line) : this._optionBase;
    var array = VbaType.ArrayOf(element, lower);
    if (bounds.Count < 2)
      return array;

    // An array of more dimensions (#1871): each starts at the lower bound of the first.
    if (bounds.Any(bound => (bound.Lower is { } own ? (int)this.ConstantValue(own, variable.Line) : this._optionBase) != lower))
      throw this.Unsupported(variable.Line, $"the array '{variable.Name}' whose dimensions start at different lower bounds");
    if (variable.Bounds.Count == 0) {
      if (!element.IsVariant)
        throw this.Unsupported(variable.Line, $"the dynamic multidimensional array of {element}s '{variable.Name}'");
      return array with { Dimensions = bounds.Count };
    }

    var extents = bounds.Select(bound => (int)(this.ConstantValue(bound.Upper, variable.Line) - lower + 1)).ToList();
    if (extents.Any(extent => extent < 1))
      throw this.Unresolved(variable.Line, $"the array '{variable.Name}' has an upper bound below its lower bound");
    return array with { Dimensions = bounds.Count, Extents = extents };
  }

  /// <summary>Every item of a <c>ReDim</c> of a name in statements and their blocks, in order.</summary>
  private static IEnumerable<VbaReDimItem> ReDims(IEnumerable<VbaStatement> statements, string name) {
    foreach (var statement in statements) {
      if (statement is VbaReDim redim)
        foreach (var item in redim.Items.Where(item => item.Target is VbaName named && string.Equals(named.Name, name, StringComparison.OrdinalIgnoreCase)))
          yield return item;
      foreach (var block in Blocks(statement))
        foreach (var item in ReDims(block, name))
          yield return item;
    }
  }

  private Signature SignatureOf(VbaProcedure procedure) {
    var parameters = new List<(string, VbaType, bool, bool, VbaExpr?)>();
    foreach (var parameter in procedure.Parameters) {
      var type = parameter.Type is null ? VbaType.Variant : this.TypeOf(parameter.Type, false);
      if (parameter.IsArray && type.IsVariant)
        throw this.Unsupported(parameter.Line, $"the Variant array parameter '{parameter.Name}'");
      if (parameter.IsArray)
        type = VbaType.ArrayOf(type, this._optionBase);
      if (parameter.Optional && parameter.Default is null && !this._raw)
        throw this.Unsupported(parameter.Line, $"the Optional parameter '{parameter.Name}' without a default, which IsMissing tests");
      parameters.Add((parameter.Name, type, parameter.ByVal, parameter.Optional, parameter.Default));
    }

    VbaType? returns = null;
    if (procedure.IsFunction) {
      returns = procedure.Returns is null ? VbaType.Variant : this.TypeOf(procedure.Returns, false);
      if (procedure.ReturnsArray && returns.IsVariant)
        throw this.Unsupported(procedure.Line, $"the function '{procedure.Name}' that returns a Variant array");
      if (procedure.ReturnsArray)
        returns = VbaType.ArrayOf(returns, this._optionBase);
    }

    return new(procedure.Name, procedure.IsPublic, parameters, returns, procedure) {
      DeclaredVariant = [.. parameters.Select(parameter => parameter.Item2.IsVariant)],
      DeclaredVariantResult = returns is { IsVariant: true },
      ResultTags = returns is { IsVariant: true } ? this.Outside : VbaTags.None
    };
  }

  /// <summary>The value a variable of a type starts with: zero, <c>False</c>, an empty string, an empty array, a record of defaults.</summary>
  private IrExpr Default(VbaType type, int line) => type.Kind switch {
    VbaKind.String => new IrStrConst(""),
    VbaKind.Record => new IrStructNew(type.Ir, [.. type.Record!.Fields.Select(field => this.Default(this._fields[Key(type.Record, field.Name)].Type, line))]),
    VbaKind.Array => new IrNewArray(type.Ir, new IrConst(IrType.I32, 0)),
    VbaKind.Variant => new IrVariantOf(IrVariantTag.Empty, null),
    VbaKind.Object => new IrNull(type.Ir),
    _ => new IrConst(type.Ir, 0)
  };

  #endregion

}
