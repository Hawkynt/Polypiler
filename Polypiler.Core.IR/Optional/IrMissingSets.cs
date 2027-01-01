using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// Optionals of several missing values (#2029) written as a struct of two fields, for a backend whose
/// own optional has one absent value: <c>missing</c>, the <see cref="IrMissing"/> value it holds or 0
/// where it holds a value, and <c>value</c>, the value or the default of its type. The struct has value
/// semantics (<see cref="IrStructType.IsEquatable"/>): two optionals are equal when both hold the same
/// missing value or equal values, so it compares, hashes and keys a map as the optional does. None is
/// the struct of its missing value, some the struct of 0 and the value, a test for none a test of the
/// <c>missing</c> field against the missing values it asks for, and unwrap and <c>??</c> read the value
/// through an optional of one missing value, which traps as before.
/// </summary>
public static class IrMissingSets {

  /// <summary>The code of an optional of several missing values that the target does not write (#2029).</summary>
  public const string Unwritten = "PLY0103";

  /// <summary>The registered diagnostic of <see cref="Unwritten"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnwrittenDescriptor = new(Unwritten, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "ir.missing-set");

  /// <summary>The refusals of a module for a backend that writes no optional of several missing values: one per such type, naming it and the backend.</summary>
  /// <param name="module">The module.</param>
  /// <param name="backend">The name of the backend, as <c>--to</c> names it.</param>
  /// <returns>The diagnostics; empty where the module holds none.</returns>
  public static IReadOnlyList<Diagnostic> Refusals(IrModule module, string backend)
    => [.. Of(module).Select(type => UnwrittenDescriptor.At($"'{type}', an optional of several missing values, cannot be written by the {backend} backend"))];

  /// <summary>
  /// The refusals of a module for a backend that writes optionals of several missing values everywhere
  /// but in a field: one per such type of a field or a static field of a declaration, naming it, the
  /// field and the backend. Such a field is not lowered yet (#2029).
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="backend">The name of the backend, as <c>--to</c> names it.</param>
  /// <returns>The diagnostics; empty where no field holds one.</returns>
  public static IReadOnlyList<Diagnostic> FieldRefusals(IrModule module, string backend)
    => [.. Fields(module).Select(field => UnwrittenDescriptor.At($"'{field.Type}', an optional of several missing values, in the field '{field.Field}' cannot be written by the {backend} backend yet"))];

  /// <summary>
  /// The refusals of a module for a backend that writes the sets as structs (<see cref="ToStructs"/>): one per set of a
  /// <c>bigint</c>, which no struct holds yet (#2850).
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="backend">The name of the backend, as <c>--to</c> names it.</param>
  /// <returns>The diagnostics; empty where the module holds none.</returns>
  public static IReadOnlyList<Diagnostic> StructRefusals(IrModule module, string backend) {
    ArgumentNullException.ThrowIfNull(module);
    var found = new List<string>();
    foreach (var type in Types(module))
      Collect(type, found, set => set.Underlying!.IsBigInt);

    return [.. found.Select(type => UnwrittenDescriptor.At($"'{type}', an optional of several missing values, cannot be written by the {backend} backend: no struct holds a bigint yet"))];
  }

  /// <summary>The fields and static fields of the declarations of a module that hold such a type, with the type.</summary>
  private static IEnumerable<(string Field, string Type)> Fields(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    foreach (var declaration in module.Types.Where(declaration => declaration.IsDefined)) {
      var fields = declaration.Fields.Select(field => (field.Name, field.Type));
      if (declaration is IrClassType type)
        fields = fields.Concat(type.StaticFields.Select(global => (global.Name, global.Type)));

      foreach (var (name, held) in fields) {
        var found = new List<string>();
        Collect(held, found);
        foreach (var text in found)
          yield return ($"{declaration.Name}.{name}", text);
      }
    }
  }

  /// <summary>The name of the field that holds the missing value, 0 where a value is held.</summary>
  public const string MissingField = "missing";

  /// <summary>The name of the field that holds the value.</summary>
  public const string ValueField = "value";

  /// <summary>Whether a type is an optional of more than one missing value.</summary>
  /// <param name="type">The type.</param>
  /// <returns>Whether it is one.</returns>
  public static bool IsSet(IrType type) => type.IsOptional && !IrMissings.IsSingle(type.Missing);

  /// <summary>
  /// The optionals of several missing values a module holds, as the IR writes them, in the order they
  /// are first met: what a backend without them refuses by name.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The types; empty where there is none.</returns>
  public static IReadOnlyList<string> Of(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var found = new List<string>();
    foreach (var type in Types(module))
      Collect(type, found);

    return found;
  }

  /// <summary>Every type a module names: of its globals, functions, locals, nodes and the fields of its declarations.</summary>
  private static IEnumerable<IrType> Types(IrModule module)
    => module.Globals.Select(global => global.Type)
      .Concat(module.Types.Where(declaration => declaration.IsDefined).SelectMany(declaration => declaration.Fields).Select(field => field.Type))
      .Concat(module.Functions.SelectMany(function => function.Parameters.Concat(function.Locals).Select(local => local.Type).Append(function.ReturnType)
        .Concat(IrTree.Nodes(function.Body).Select(node => node.Type))));

  private static void Collect(IrType type, List<string> found, Func<IrType, bool>? wanted = null) {
    if (IsSet(type) && (wanted is null || wanted(type))) {
      var text = type.ToString();
      if (!found.Contains(text))
        found.Add(text);
    }

    foreach (var part in Parts(type))
      Collect(part, found, wanted);
  }

  /// <summary>The types a type is made of: the parameters and result of a function type, the element and the key.</summary>
  private static IEnumerable<IrType> Parts(IrType type) {
    if (type.Signature is { } signature)
      foreach (var part in signature.Parameters.Append(signature.Result))
        yield return part;

    if (type.Element is { } element)
      yield return element;

    if (type.Key is { } key)
      yield return key;
  }

  /// <summary>
  /// The module with every optional of several missing values written as its struct; the same module
  /// where it holds none. A global of such a type, which the IR keeps to scalars, becomes two: one of
  /// the missing value and one of the value. A field of a declaration of such a type is not lowered
  /// yet: the module is refused (<see cref="FieldRefusals"/>), never written half lowered.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The module.</returns>
  /// <exception cref="ArgumentException">A field of a declaration holds such a type.</exception>
  public static IrModule ToStructs(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    if (Of(module).Count == 0)
      return module;

    foreach (var (field, type) in Fields(module).Take(1))
      throw new ArgumentException($"'{type}', an optional of several missing values, in the field '{field}' is not lowered yet", nameof(module));

    module = Bounded(module);

    // One struct per set: the first missing value, which a place starts as, differs between sets.
    var structs = new Dictionary<IrType, IrType>();
    var sets = new Dictionary<IrType, IrType>();
    IrType Struct(IrType set) {
      if (!structs.TryGetValue(set, out var made)) {
        var declaration = new IrStructType(NameOf(set), [new IrField(MissingField, IrType.I32, true), new IrField(ValueField, Type(set.Underlying!), true)]) { IsEquatable = true };
        structs[set] = made = IrType.Struct(declaration);
        sets[made] = set;
      }

      return made;
    }

    IrType Type(IrType type) => IsSet(type) ? Struct(type)
      : type.Signature is { } signature ? IrType.Function(new IrFunctionType([.. signature.Parameters.Select(Type)], Type(signature.Result)))
      : type.Element is { } element && type.Kind is IrTypeKind.Array or IrTypeKind.List ? (type.IsList ? IrType.List(Type(element)) : IrType.Array(Type(element)))
      : type.Element is { } value && type.Kind == IrTypeKind.Map ? IrType.Map(Type(type.Key!), Type(value), type.Order)
      : type.Element is { } member && type.Kind == IrTypeKind.Set ? IrType.Set(Type(member), type.Order)
      : type;

    bool Ours(IrType type) => sets.ContainsKey(type);
    var temporaries = new List<IrLocal>();
    var split = new Dictionary<IrGlobal, (IrGlobal Missing, IrGlobal Value, IrType Type)>(ReferenceEqualityComparer.Instance);
    IrExpr After(IrExpr expression) => expression switch {
      IrNone none when Ours(none.Type) => Made(none.Type, new IrConst(IrType.I32, (long)none.Missing), Default(none.Type.StructType!.Fields[1].Type)),
      IrSome some when IsSet(some.Type) => Made(Type(some.Type), new IrConst(IrType.I32, 0), some.Value),
      IrIsNone test when Ours(test.Value.Type) => Missing(test.Value, test.Missing == IrMissing.None ? IrMissings.All : test.Missing),
      IrUnwrap { IsTested: true } unwrap when Ours(unwrap.Value.Type) => Value(unwrap.Value),
      IrUnwrap unwrap when Ours(unwrap.Value.Type) => new IrUnwrap(Plain(unwrap.Value, temporaries)),
      IrCoalesce coalesce when Ours(coalesce.Value.Type) && coalesce.Fallback.Type == coalesce.Value.Type => Either(coalesce, temporaries),
      IrCoalesce coalesce when Ours(coalesce.Value.Type) => new IrCoalesce(Plain(coalesce.Value, temporaries), coalesce.Fallback),
      IrGlobalRef reference when split.TryGetValue(reference.Global, out var parts) => Made(parts.Type, new IrGlobalRef(parts.Missing), new IrGlobalRef(parts.Value)),
      IrLambda lambda => IrOptionalReferences.Claimed(lambda, temporaries),
      _ => expression
    };

    // A variable that starts without a value starts as the first missing value of its set; a global
    // of such a type is given both of its parts.
    IrStmt Settled(IrStmt statement) => statement switch {
      IrDeclare { Initializer: null } declare when sets.TryGetValue(declare.Local.Type, out var set) => new IrDeclare(declare.Local, None(set, declare.Local.Type)),
      IrGlobalAssign assign when split.TryGetValue(assign.Global, out var parts) => Assigned(assign.Value, parts.Missing, parts.Value, temporaries),
      _ => statement
    };

    var rewriter = new IrGenerics.Rewriter(Type, name => name, _ => null) { After = After, AfterStatement = Settled };
    var names = new HashSet<string>(module.Globals.Select(global => global.Name));
    string Fresh(string name) {
      var made = name;
      for (var suffix = 1; !names.Add(made); ++suffix)
        made = name + suffix;

      return made;
    }

    var globals = new Dictionary<IrGlobal, IrGlobal>(ReferenceEqualityComparer.Instance);
    var written = new List<IrGlobal>();
    foreach (var global in module.Globals) {
      if (!IsSet(global.Type)) {
        written.Add(globals[global] = global with { Type = Type(global.Type), Initializer = global.Initializer is { } initializer ? rewriter.Expression(initializer) : null });
        continue;
      }

      // An initializer of an optional is never static, so such a global starts without a value.
      var type = Type(global.Type);
      var valueType = type.StructType!.Fields[1].Type;
      var missing = new IrGlobal(Fresh(global.Name + "Missing"), IrType.I32, new IrConst(IrType.I32, (long)IrMissings.First(global.Type.Missing)));
      var value = new IrGlobal(Fresh(global.Name + "Value"), valueType, Default(valueType));
      split[missing] = (missing, value, type);
      globals[global] = missing;
      written.Add(missing);
      written.Add(value);
    }

    rewriter.Globals = globals;
    var functions = new List<IrFunction>();
    foreach (var function in module.Functions) {
      temporaries.Clear();
      var rewritten = rewriter.Function(function);
      functions.Add(temporaries.Count == 0 ? rewritten : rewritten with {
        Locals = [.. rewritten.Locals, .. temporaries],
        Body = new IrBlock([.. temporaries.Select(local => (IrStmt)new IrDeclare(local, null)), .. rewritten.Body.Statements])
      });
    }

    return module with {
      Functions = functions,
      Globals = written,
      Types = [.. module.Types, .. structs.Values.Select(type => type.Declaration!)]
    };
  }

  /// <summary>
  /// The sets of a module that <see cref="ToVariants"/> cannot write as a variant: an optional whose
  /// value has no tag of the variant, such as a struct, or that a field of a declaration holds.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="backend">The name of the backend, as <c>--to</c> names it.</param>
  /// <returns>The refusals; empty where every set becomes a variant.</returns>
  public static IReadOnlyList<Diagnostic> VariantRefusals(IrModule module, string backend) {
    ArgumentNullException.ThrowIfNull(module);
    var found = new List<string>();
    foreach (var type in Types(module))
      Untagged(type, found);

    return [.. FieldRefusals(module, backend),
      .. found.Select(type => UnwrittenDescriptor.At($"'{type}', an optional of several missing values, cannot be written by the {backend} backend: its value has no variant to hold it"))];
  }

  private static void Untagged(IrType type, List<string> found) {
    if (IsSet(type) && IrVariants.TagOf(type.Underlying!) is null && !found.Contains(type.ToString()))
      found.Add(type.ToString());

    foreach (var part in Parts(type))
      Untagged(part, found);
  }

  /// <summary>
  /// The module with every optional of several missing values written as a variant, for a backend
  /// that writes variants but not such optionals (#2029): a variant holds <c>Empty</c>, <c>Null</c> and
  /// <c>undefined</c> as tags of their own, so nothing is lost. None is the variant of its missing value,
  /// some the variant of the value, a test for none a test of the tag against the missing values it asks
  /// for, unwrap the payload of the value's tag and <c>??</c> the fallback where the tag is a missing
  /// one. A variable that starts without a value starts as the first missing value of its set, as the
  /// optional does. Every set must have a tag for its value and no field may hold one
  /// (<see cref="VariantRefusals"/>).
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="written">
  /// For a backend that writes only some optionals of one missing value, the ones it writes: every
  /// other optional whose value has a tag becomes a variant too, as in Visual Basic and VBScript, where
  /// the value was a <c>Variant</c> to begin with. <see langword="null"/>, the default, changes only the
  /// sets.
  /// </param>
  /// <returns>The module.</returns>
  /// <exception cref="ArgumentException">A set cannot be written as a variant.</exception>
  public static IrModule ToVariants(IrModule module, Func<IrType, bool>? written = null) {
    ArgumentNullException.ThrowIfNull(module);
    bool Held(IrType type) => IsSet(type)
      || (written is not null && type.IsOptional && !written(type) && IrVariants.TagOf(type.Underlying!) is not null);
    bool Holds(IrType type) => Held(type) || Parts(type).Any(Holds);
    if (!Types(module).Any(Holds))
      return module;

    if (VariantRefusals(module, "variant").FirstOrDefault() is { } refusal)
      throw new ArgumentException(refusal.Message, nameof(module));

    // A variable of a set that starts without a value starts as the first missing value of its set,
    // not as the variant's Empty: made explicit while the set is still known.
    IrStmt Started(IrStmt statement) => statement is IrDeclare { Initializer: null } declare && Held(declare.Local.Type)
      ? new IrDeclare(declare.Local, new IrNone(declare.Local.Type))
      : statement;
    var starts = new IrGenerics.Rewriter(type => type, name => name, _ => null) { AfterStatement = Started };
    module = module with { Functions = [.. module.Functions.Select(starts.Function)] };

    IrType Type(IrType type) => Held(type) ? IrType.Variant
      : type.Signature is { } signature ? IrType.Function(new IrFunctionType([.. signature.Parameters.Select(Type)], Type(signature.Result)))
      : type.Element is { } element && type.Kind is IrTypeKind.Array or IrTypeKind.List ? (type.IsList ? IrType.List(Type(element)) : IrType.Array(Type(element)))
      : type.Element is { } value && type.Kind == IrTypeKind.Map ? IrType.Map(Type(type.Key!), Type(value), type.Order)
      : type.Element is { } member && type.Kind == IrTypeKind.Set ? IrType.Set(Type(member), type.Order)
      : type;

    var temporaries = new List<IrLocal>();
    IrExpr After(IrExpr expression) => expression switch {
      IrNone none when none.Type.IsVariant => Absent(none.Missing),
      IrSome some when Held(some.Type) => new IrVariantOf(IrVariants.TagOf(some.Value.Type)!.Value, some.Value),
      IrIsNone test when test.Value.Type.IsVariant => Tagged(Once(test.Value, temporaries), test.Missing == IrMissing.None ? IrMissings.All : test.Missing),
      IrUnwrap unwrap when unwrap.Value.Type.IsVariant => new IrVariantValue(unwrap.Value, IrVariants.TagOf(unwrap.Type)!.Value) { IsTested = unwrap.IsTested },
      IrCoalesce coalesce when coalesce.Value.Type.IsVariant => Fallen(coalesce, temporaries),
      IrLambda lambda => IrOptionalReferences.Claimed(lambda, temporaries),
      _ => expression
    };

    var rewriter = new IrGenerics.Rewriter(Type, name => name, _ => null) { After = After };
    var globals = new Dictionary<IrGlobal, IrGlobal>(ReferenceEqualityComparer.Instance);
    foreach (var global in module.Globals)
      globals[global] = Held(global.Type)
        ? global with { Type = IrType.Variant, Initializer = Absent(IrMissings.First(global.Type.Missing)) }
        : global with { Type = Type(global.Type), Initializer = global.Initializer is { } initializer ? rewriter.Expression(initializer) : null };

    rewriter.Globals = globals;
    var functions = new List<IrFunction>();
    foreach (var function in module.Functions) {
      temporaries.Clear();
      var rewritten = rewriter.Function(function);
      functions.Add(temporaries.Count == 0 ? rewritten : rewritten with {
        Locals = [.. rewritten.Locals, .. temporaries],
        Body = new IrBlock([.. temporaries.Select(local => (IrStmt)new IrDeclare(local, null)), .. rewritten.Body.Statements])
      });
    }

    return module with { Functions = functions, Globals = [.. module.Globals.Select(global => globals[global])] };
  }

  /// <summary>The variant of one missing value.</summary>
  private static IrVariantOf Absent(IrMissing missing) => new(missing switch {
    IrMissing.Null => IrVariantTag.Null,
    IrMissing.Undefined => IrVariantTag.Undefined,
    _ => IrVariantTag.Empty
  }, null);

  /// <summary>Whether a variant holds one of the missing values of a set: its tag is one of theirs, the variant read once.</summary>
  private static IrExpr Tagged((IrExpr First, IrExpr Again) value, IrMissing set) {
    var (first, again) = value;
    IrExpr? test = null;
    foreach (var missing in new[] { IrMissing.Null, IrMissing.Undefined, IrMissing.Empty }.Where(missing => (set & missing) != 0)) {
      var one = new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(test is null ? first : again), new IrConst(IrType.I32, (long)Absent(missing).Tag));
      test = test is null ? one : new IrBinary(IrBinaryOp.LogicalOr, test, one);
    }

    return test!;
  }

  /// <summary><c>x ?? f</c> of a variant: <c>f</c> where it holds a missing value; else <c>x</c> itself where the fallback is a set too, or its value.</summary>
  private static IrConditional Fallen(IrCoalesce coalesce, List<IrLocal> temporaries) {
    var (first, again) = Once(coalesce.Value, temporaries);
    var held = coalesce.Fallback.Type.IsVariant ? again : new IrVariantValue(again, IrVariants.TagOf(coalesce.Type)!.Value) { IsTested = true };
    return new IrConditional(Tagged((first, again), IrMissings.All), coalesce.Fallback, held);
  }

  /// <summary>
  /// The module with every public function that takes or gives an optional of several missing values
  /// behind a public function of the same name that takes and gives the optional of <c>null</c> alone,
  /// as a caller of the target has it: <c>null</c> in is the first missing value of the set, any missing
  /// value out is <c>null</c>, as the interpreter's boundary has them. The function itself stays,
  /// renamed and private. A method of a class is left as it is.
  /// </summary>
  private static IrModule Bounded(IrModule module) {
    var members = module.Types.OfType<IrClassType>().SelectMany(type => type.Functions).ToHashSet(StringComparer.Ordinal);
    var names = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    var functions = new List<IrFunction>();
    foreach (var function in module.Functions) {
      if (!function.IsPublic || members.Contains(function.Name) || !function.Parameters.Select(parameter => parameter.Type).Append(function.ReturnType).Any(IsSet)) {
        functions.Add(function);
        continue;
      }

      var inner = function.Name + "Sets";
      for (var suffix = 1; !names.Add(inner); ++suffix)
        inner = function.Name + "Sets" + suffix;

      functions.Add(function with { Name = inner, IsPublic = false });
      functions.Add(Boundary(function, inner));
    }

    return module with { Functions = functions };
  }

  /// <summary>The public function of a boundary: its sets as the optional of <c>null</c> alone, converted both ways around the call.</summary>
  private static IrFunction Boundary(IrFunction function, string inner) {
    static IrType Plain(IrType type) => IsSet(type) ? IrType.Optional(type.Underlying!) : type;
    var parameters = function.Parameters.Select(parameter => new IrLocal(parameter.Name, Plain(parameter.Type))).ToList();
    var arguments = function.Parameters.Zip(parameters, (original, given) => IsSet(original.Type)
      ? new IrConditional(new IrIsNone(new IrLocalRef(given)), new IrNone(original.Type), new IrSome(new IrUnwrap(new IrLocalRef(given)) { IsTested = true }, original.Type.Missing))
      : (IrExpr)new IrLocalRef(given)).ToList();
    IrExpr call = new IrCall(inner, function.ReturnType, arguments);
    if (!IsSet(function.ReturnType))
      return new IrFunction(function.Name, true, function.ReturnType, parameters, [], new IrBlock([function.ReturnType == IrType.Void ? new IrExprStmt(call) : new IrReturn(call)])) { Absent = function.Absent };

    var result = new IrLocal("result", function.ReturnType);
    var plain = Plain(function.ReturnType);
    return new IrFunction(function.Name, true, plain, parameters, [result], new IrBlock([
      new IrDeclare(result, call),
      new IrReturn(new IrConditional(new IrIsNone(new IrLocalRef(result)), new IrNone(plain), new IrSome(new IrUnwrap(new IrLocalRef(result)) { IsTested = true })))
    ])) { Absent = function.Absent };
  }

  /// <summary>The name of the struct of a set: <c>Missing_f64</c> for all three, <c>Missing_str_null_undefined</c>, <c>Missing_u8_arr_null_empty</c>.</summary>
  private static string NameOf(IrType set) {
    var text = set.Underlying!.ToString().Replace("[]", "_arr", StringComparison.Ordinal) + (set.Missing == IrMissings.All ? "" : "_" + IrMissings.Spell(set.Missing));
    return "Missing_" + new string([.. text.Select(unit => char.IsAsciiLetterOrDigit(unit) ? unit : '_')]);
  }

  /// <summary>The assignment of an optional to the two globals of its parts: the missing value first, as the struct holds it.</summary>
  private static IrBlock Assigned(IrExpr value, IrGlobal missing, IrGlobal held, List<IrLocal> temporaries) {
    if (value is IrStructNew made)
      return new([new IrGlobalAssign(missing, made.Arguments[0]), new IrGlobalAssign(held, made.Arguments[1])]);

    var (first, again) = Once(value, temporaries);
    return new([new IrGlobalAssign(missing, Field(first, 0)), new IrGlobalAssign(held, Value(again))]);
  }

  private static IrStructNew Made(IrType type, IrExpr missing, IrExpr value) => new(type, [missing, value]);

  /// <summary>The struct of the first missing value of a type: how a place starts that starts without a value.</summary>
  private static IrStructNew None(IrType original, IrType written)
    => Made(written, new IrConst(IrType.I32, (long)IrMissings.First(original.Missing)), Default(written.StructType!.Fields[1].Type));

  /// <summary>The value field of an optional that holds no value: zero, false, the default struct or <c>null</c>.</summary>
  private static IrExpr Default(IrType type)
    => type.StructType is not null ? new IrStructDefault(type)
      : type.IsNumeric || type == IrType.Bool ? new IrConst(type, 0)
      : new IrNull(type);

  private static IrFieldLoad Field(IrExpr target, int index) => new(target, target.Type.StructType!.Fields[index]);

  private static IrFieldLoad Value(IrExpr target) => Field(target, 1);

  /// <summary>Whether the optional holds one of the missing values a set names: <c>(missing &amp; set) != 0</c>.</summary>
  private static IrBinary Missing(IrExpr target, IrMissing set)
    => new(IrBinaryOp.NotEqual, new IrBinary(IrBinaryOp.And, Field(target, 0), new IrConst(IrType.I32, (long)set)), new IrConst(IrType.I32, 0));

  /// <summary>The optional as one of a single missing value, evaluated once: none where it holds a missing value, its value otherwise.</summary>
  private static IrConditional Plain(IrExpr value, List<IrLocal> temporaries) {
    var (first, again) = Once(value, temporaries);
    var plain = IrType.Optional(value.Type.StructType!.Fields[1].Type);
    return new IrConditional(Missing(first, IrMissings.All), new IrNone(plain), new IrSome(Value(again)));
  }

  /// <summary><c>x ?? f</c> where the fallback is an optional of the same set: <c>x</c> where it holds a value, <c>f</c> otherwise.</summary>
  private static IrConditional Either(IrCoalesce coalesce, List<IrLocal> temporaries) {
    var (first, again) = Once(coalesce.Value, temporaries);
    return new IrConditional(Missing(first, IrMissings.All), coalesce.Fallback, again);
  }

  /// <summary>A value read twice: a variable as it is, anything else bound to a temporary the first time.</summary>
  private static (IrExpr First, IrExpr Again) Once(IrExpr value, List<IrLocal> temporaries) {
    if (value is IrLocalRef or IrGlobalRef)
      return (value, value);

    var temporary = new IrLocal($"$missing{temporaries.Count}", value.Type);
    temporaries.Add(temporary);
    return (new IrBind(temporary, value), new IrLocalRef(temporary));
  }

}
