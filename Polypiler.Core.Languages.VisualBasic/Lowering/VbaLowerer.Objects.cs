using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// The classes of VBScript (#1592): <c>Class … End Class</c> as a class of the IR, each variable a
/// <c>Variant</c> field, each procedure a method, <c>Property Get</c>, <c>Let</c> and <c>Set</c> its
/// accessors, <c>Class_Initialize</c> its constructor. An object lives in a <c>Variant</c> of the tag
/// <see cref="IrVariantTag.Object"/>; <c>Nothing</c> is that tag without an object. A local the
/// framework proves to hold only objects, and every <c>Set</c> of which makes an object of one class or
/// copies a local that holds one, has that class as its type, and its members are bound statically;
/// every other member access is late-bound, as VBScript's own is: a function of the module per member
/// tests the object against each class that has the member. The errors are VBScript's: 424 (Object
/// required) for a member of something that is no object or of <c>Nothing</c>, 438 (Object doesn't
/// support this property or method) for a member the object does not have, 450 (Wrong number of
/// arguments) for a call with the wrong number of arguments, 91 (Object variable not set) for the
/// <c>Let</c> of <c>Nothing</c> and 438 for the <c>Let</c> of an object whose class has no default member.
/// The default member (#1745) is what the value of an object is, where a <c>Let</c>, an operator or a
/// built-in reads it, and what a call of an object calls: <c>x = o</c> and <c>o(1)</c> reach it, late-bound
/// as any member, its result taken as a value in turn; <c>Set x = o</c> copies the reference.
/// A member is reached through an object only where it is <c>Public</c>; a <c>Private</c> one only by
/// its bare name inside its class.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>A class of the module: its IR class, its fields and its members by name.</summary>
  private sealed class ClassInfo(IrClassType type, VbaClassDeclaration source) {

    public IrClassType Type { get; } = type;

    public VbaClassDeclaration Source { get; } = source;

    /// <summary>The fields, each with its type, its declaration and whether it is public.</summary>
    public Dictionary<string, (IrField Field, VbaType Type, VbaVariable Variable, bool IsPublic)> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The procedures, by the name they share with their accessors.</summary>
    public Dictionary<string, MemberInfo> Members { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The constructor, which runs <c>Class_Initialize</c>.</summary>
    public IrConstructor Constructor { get; set; } = null!;

    /// <summary>The name of the default member, or <see langword="null"/> for a class without one.</summary>
    public string? Default { get; set; }

    /// <summary>The methods as declared, which the class is given once the module is lowered (<see cref="DefineClasses"/>).</summary>
    public List<IrMethod> Methods { get; } = [];

  }

  /// <summary>A procedure of a class, or the accessors of a property: each with its method and the number of its parameters.</summary>
  private sealed class MemberInfo {

    /// <summary>The <c>Sub</c> or the <c>Function</c>.</summary>
    public (IrMethod Method, int Arity, bool IsFunction, bool IsPublic)? Body { get; set; }

    /// <summary>The <c>Property Get</c>, with the number of its parameters.</summary>
    public (IrMethod Method, int Arity, bool IsPublic)? Get { get; set; }

    /// <summary>The <c>Property Let</c>, with the number of its parameters before the value.</summary>
    public (IrMethod Method, int Arity, bool IsPublic)? Let { get; set; }

    /// <summary>The <c>Property Set</c>, with the number of its parameters before the value.</summary>
    public (IrMethod Method, int Arity, bool IsPublic)? Set { get; set; }

  }

  /// <summary>How a member is reached.</summary>
  private enum Access { Get, Let, Set }

  /// <summary>Whether the module is VBScript's: its classes and objects, and its <c>For</c> over bounds of any kind.</summary>
  public bool Script { get; init; }

  private readonly Dictionary<string, ClassInfo> _classes = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The class each function of a member belongs to, by the function's name.</summary>
  private readonly Dictionary<string, ClassInfo> _ownerOf = new(StringComparer.Ordinal);

  /// <summary>The functions the lowering writes itself in a module of classes, by name: the late-bound members and the checks of a value.</summary>
  private readonly Dictionary<string, Func<IrFunction>> _objectHelpers = new(StringComparer.Ordinal);

  /// <summary>The class of the procedure being lowered, and the object it runs on.</summary>
  private ClassInfo? _class;

  private IrLocal? _me;

  /// <summary>Whether the module declares a class, so that a value from outside may hold an object.</summary>
  private bool _hasClasses;

  /// <summary>Whether the module can make a <c>Currency</c>, so that a value from outside may hold one (#1809).</summary>
  private bool _hasCurrency;

  /// <summary>
  /// Whatever a value from outside the procedure may hold: in a module of classes an object as well,
  /// in one that can make a <c>Currency</c> that too, so that its operations take the helpers that know
  /// one. A module that makes none carries no 64-bit helper.
  /// </summary>
  private VbaTags Outside => VbaTags.Any | (this._hasClasses ? VbaTags.Object : VbaTags.None) | (this._hasCurrency ? VbaTags.Currency : VbaTags.None)
    | (this._hasSequences && !this._raw ? VbaTags.ArrayFrom0 : VbaTags.None);

  /// <summary>Whether a script can make an array a <c>Variant</c> holds, so that a value from outside may hold one (#1822).</summary>
  private bool _hasSequences;

  /// <summary>The names a script may give an array: of a module variable, the others hold none (#1822).</summary>
  private HashSet<string> _arrayNames = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>
  /// The names of the module's syntax that may get an array: the target of a <c>ReDim</c>, of an
  /// assignment of a value that is no literal and no operator's result, the variable of a
  /// <c>For Each</c>, and a name passed to a procedure, which may assign its parameter.
  /// </summary>
  private static void CollectArrayNames(object? node, HashSet<string> names) {
    switch (node) {
      case null or string:
        return;
      case VbaAssign { Target: VbaName target, Value: var value } when !Scalar(value):
        names.Add(target.Name);
        break;
      case VbaReDim redim:
        foreach (var item in redim.Items)
          if (item.Target is VbaName redimmed)
            names.Add(redimmed.Name);
        break;
      case VbaForEach each:
        names.Add(each.Variable);
        break;
      case VbaCall call:
        foreach (var argument in call.Arguments)
          if (argument is VbaName passed)
            names.Add(passed.Name);
        break;
      case VbaCallStatement call:
        foreach (var argument in call.Arguments)
          if (argument is VbaName passed)
            names.Add(passed.Name);
        break;
    }

    if (node is System.Collections.IEnumerable items) {
      foreach (var item in items)
        CollectArrayNames(item, names);
      return;
    }

    if (node.GetType().Namespace != typeof(VbaNode).Namespace)
      return;
    foreach (var property in node.GetType().GetProperties())
      if (property.GetIndexParameters().Length == 0)
        CollectArrayNames(property.GetValue(node), names);
  }

  /// <summary>Whether an expression's value is never an array: a literal, or the result of an operator.</summary>
  private static bool Scalar(VbaExpr value) => value switch {
    VbaInteger or VbaFloat or VbaString or VbaDate or VbaBoolean or VbaEmpty or VbaNull or VbaNothing or VbaNew or VbaUnary or VbaBinary => true,
    VbaParenthesized inner => Scalar(inner.Inner),
    _ => false
  };

  /// <summary>
  /// Whether the module passes a fixed-size array to one of its procedures (#1886): its <c>Variant</c>
  /// parameter then holds the array, as it holds a dynamic one.
  /// </summary>
  private static bool PassesFixedArray(VbaModule parsed) {
    var procedures = parsed.Declarations.OfType<VbaProcedure>()
      .Concat(parsed.Declarations.OfType<VbaClassDeclaration>().SelectMany(type => type.Members)).ToList();
    var fixedArrays = new HashSet<string>(procedures.SelectMany(procedure => Dims(procedure.Body)).SelectMany(dim => dim.Variables)
      .Concat(parsed.Declarations.OfType<VbaVariableDeclaration>().SelectMany(declaration => declaration.Variables))
      .Where(variable => variable.Bounds.Count > 0).Select(variable => variable.Name), StringComparer.OrdinalIgnoreCase);
    if (fixedArrays.Count == 0)
      return false;
    var names = new HashSet<string>(procedures.Select(procedure => procedure.Name), StringComparer.OrdinalIgnoreCase);
    return Passes(parsed);

    bool Calls(VbaExpr target) => target is VbaMember || target is VbaName { Name: var name } && names.Contains(name);

    bool Passed(IReadOnlyList<VbaExpr> arguments) => arguments.Any(argument => argument is VbaName { Name: var name } && fixedArrays.Contains(name));

    // A call of a procedure of the module, or of a member of an object, with a fixed array as an argument.
    bool Passes(object? node) => node switch {
      null or string => false,
      VbaCallStatement call when Calls(call.Target) && Passed(call.Arguments) => true,
      VbaCall call when Calls(call.Target) && Passed(call.Arguments) => true,
      System.Collections.IEnumerable items => items.Cast<object?>().Any(Passes),
      _ => node.GetType().Namespace == typeof(VbaNode).Namespace
        && node.GetType().GetProperties().Any(property => property.GetIndexParameters().Length == 0 && Passes(property.GetValue(node)))
    };
  }

  /// <summary>
  /// Whether a part of the module's syntax can make an array a <c>Variant</c> holds: a call of
  /// <c>Array</c> or <c>Split</c>, or a <c>ReDim</c>.
  /// </summary>
  private static bool MakesSequence(object? node) => node switch {
    null or string => false,
    VbaReDim => true,
    VbaName name => string.Equals(name.Name, "Array", StringComparison.OrdinalIgnoreCase) || string.Equals(name.Name, "Split", StringComparison.OrdinalIgnoreCase),
    System.Collections.IEnumerable items => items.Cast<object?>().Any(MakesSequence),
    _ => node.GetType().Namespace == typeof(VbaNode).Namespace
      && node.GetType().GetProperties().Any(property => property.GetIndexParameters().Length == 0 && MakesSequence(property.GetValue(node)))
  };

  /// <summary>
  /// Whether a part of the module's syntax can make a <c>Currency</c>: a type named so (a declaration,
  /// a field, a contract), a call of <c>CCur</c>, or a name or a number with the type character <c>@</c>.
  /// </summary>
  private static bool MakesCurrency(object? node) => node switch {
    null or string => false,
    VbaTypeRef type => string.Equals(type.Name, "Currency", StringComparison.OrdinalIgnoreCase),
    VbaName name => name.Suffix == "@" || string.Equals(name.Name, "CCur", StringComparison.OrdinalIgnoreCase),
    VbaInteger integer => integer.Suffix == "@",
    VbaFloat number => number.Suffix == "@",
    System.Collections.IEnumerable items => items.Cast<object?>().Any(MakesCurrency),
    _ => node.GetType().Namespace == typeof(VbaNode).Namespace
      && node.GetType().GetProperties().Any(property => property.GetIndexParameters().Length == 0 && MakesCurrency(property.GetValue(node)))
  };

  /// <summary>
  /// Whether no object of the module's classes can reach the host (#1746), so that their members are
  /// procedures only the script calls: private ones, which the framework specialises by their calls.
  /// </summary>
  private bool _membersPrivate;

  /// <summary>The functions of members a late-bound function of the lowering reaches, which keep their declared signature.</summary>
  private readonly HashSet<string> _late = new(StringComparer.Ordinal);

  /// <summary>The method each function of a member was declared as, by the function's name.</summary>
  private readonly Dictionary<string, IrMethod> _declaredMethods = new(StringComparer.Ordinal);

  /// <summary>The plain methods of the clones of members and of the accessors with a typed signature, by the function's name.</summary>
  private readonly Dictionary<string, IrMethod> _typedMethods = new(StringComparer.Ordinal);

  /// <summary>The procedure being lowered.</summary>
  private VbaProcedure? _current;

  /// <summary>The classes each procedure's locals hold where they hold an object, as the <c>Set</c>s of the procedure show it; a local of several classes or of one no <c>Set</c> shows is none.</summary>
  private readonly Dictionary<string, Dictionary<string, IrClassType>> _classesOf = new(StringComparer.OrdinalIgnoreCase);

  #region Declarations

  /// <summary>The classes of the module named before anything is declared, so that a type of a variable or a parameter may name one declared after it.</summary>
  private void NameClasses(IEnumerable<VbaClassDeclaration> declarations) {
    foreach (var declaration in declarations)
      this._classes.TryAdd(declaration.Name, new ClassInfo(new IrClassType(declaration.Name), declaration));
  }

  private void DeclareClass(VbaClassDeclaration declaration, List<VbaProcedure> procedures) {
    if (!ReferenceEquals(this._classes[declaration.Name].Source, declaration) || this._procedures.ContainsKey(declaration.Name))
      throw this.Unresolved(declaration.Line, $"the class '{declaration.Name}' is declared twice");

    var info = this._classes[declaration.Name];
    var type = info.Type;
    type.Inherit(null, []);
    var fields = new List<IrField>();
    foreach (var group in declaration.Fields) {
      foreach (var variable in group.Variables) {
        if (info.Fields.ContainsKey(variable.Name))
          throw this.Unresolved(variable.Line, $"the field '{variable.Name}' of '{declaration.Name}' is declared twice");

        // An array of more dimensions (#1871) has those its declaration or its first ReDim gives: in the
        // module's bodies for an array of the module the class holds, in the class's own otherwise.
        var fieldType = variable.IsArray
          ? this.VariableType(variable with { Type = null }, false, ReferenceEquals(declaration, this._stateClass)
            ? this._module.OfType<VbaProcedure>().Concat(this._module.OfType<VbaClassDeclaration>().SelectMany(owner => owner.Members)).SelectMany(procedure => procedure.Body)
            : declaration.Members.SelectMany(member => member.Body))
          : VbaType.Variant;
        if (fieldType.IsArray && !fieldType.IsMultidimensional)
          fieldType = VbaType.ArrayOf(VbaType.Variant, 0);
        var field = new IrField(variable.Name, fieldType.Ir, false) { Visibility = group.IsPublic ? IrVisibility.Public : IrVisibility.Private };
        fields.Add(field);
        info.Fields[variable.Name] = (field, fieldType, variable, group.IsPublic);
      }
    }

    var methods = new List<IrMethod>();
    VbaProcedure? initialize = null;
    foreach (var member in declaration.Members) {
      if (member.Accessor == VbaAccessor.None && string.Equals(member.Name, "Class_Initialize", StringComparison.OrdinalIgnoreCase)) {
        if (member.IsFunction || member.Parameters.Count > 0)
          throw this.Unresolved(member.Line, "Class_Initialize is a Sub without parameters");
        initialize = member;
        continue;
      }

      if (member.Accessor == VbaAccessor.None && string.Equals(member.Name, "Class_Terminate", StringComparison.OrdinalIgnoreCase)) {
        if (member.Body.Count > 0)
          throw this.Unsupported(member.Line, "Class_Terminate with statements, which VBScript runs when the last reference to an object goes and the IR's objects have no such moment");
        continue;
      }

      if (info.Fields.ContainsKey(member.Name))
        throw this.Unresolved(member.Line, $"'{member.Name}' of '{declaration.Name}' is a field and a procedure");
      if (member.Accessor is VbaAccessor.Let or VbaAccessor.Set && member.Parameters.Count == 0)
        throw this.Unresolved(member.Line, $"the Property {member.Accessor} '{member.Name}' without the parameter of its value");

      var entry = info.Members.TryGetValue(member.Name, out var known) ? known : info.Members[member.Name] = new MemberInfo();
      var function = declaration.Name + "." + member.Accessor switch {
        VbaAccessor.Get => "get_",
        VbaAccessor.Let => "set_",
        VbaAccessor.Set => "setref_",
        _ => ""
      } + member.Name;
      var taken = member.Accessor switch {
        VbaAccessor.Get => entry.Get is not null,
        VbaAccessor.Let => entry.Let is not null,
        VbaAccessor.Set => entry.Set is not null,
        _ => entry.Body is not null
      };
      var other = member.Accessor == VbaAccessor.None ? entry.Get is not null || entry.Let is not null || entry.Set is not null : entry.Body is not null;
      if (taken || other)
        throw this.Unresolved(member.Line, $"'{member.Name}' of '{declaration.Name}' is declared twice");
      if (member.IsDefault) {
        if (info.Default is { } first && !string.Equals(first, member.Name, StringComparison.OrdinalIgnoreCase))
          throw this.Unresolved(member.Line, $"the class '{declaration.Name}' has two default members, '{first}' and '{member.Name}'");
        info.Default = member.Name;
      }

      // An accessor with parameters besides the value is a method of its own, which no property of the IR holds.
      var visibility = member.IsPublic ? IrVisibility.Public : IrVisibility.Private;
      var arity = member.Accessor is VbaAccessor.Let or VbaAccessor.Set ? member.Parameters.Count - 1 : member.Parameters.Count;
      var indexed = member.Accessor != VbaAccessor.None && arity > 0;
      var method = new IrMethod(member.Accessor == VbaAccessor.Set ? "setref_" + member.Name : indexed ? (member.Accessor == VbaAccessor.Get ? "get_" : "set_") + member.Name : member.Name, function, false) {
        Visibility = visibility,
        Kind = indexed ? IrMethodKind.Method : member.Accessor switch { VbaAccessor.Get => IrMethodKind.Getter, VbaAccessor.Let => IrMethodKind.Setter, _ => IrMethodKind.Method }
      };
      methods.Add(method);
      this._declaredMethods[function] = method;
      switch (member.Accessor) {
        case VbaAccessor.Get:
          entry.Get = (method, arity, member.IsPublic);
          break;
        case VbaAccessor.Let:
          entry.Let = (method, arity, member.IsPublic);
          break;
        case VbaAccessor.Set:
          entry.Set = (method, arity, member.IsPublic);
          break;
        default:
          entry.Body = (method, member.Parameters.Count, member.IsFunction, member.IsPublic);
          break;
      }

      this.Member(info, member with { Name = function, Member = member.Name, IsFunction = member.IsFunction || member.Accessor == VbaAccessor.Get }, procedures);
    }

    var constructor = $"{declaration.Name}..ctor";
    info.Constructor = new IrConstructor(constructor);
    this.Member(info, (initialize ?? new VbaProcedure(true, false, "Class_Initialize", [], null, false, [], declaration.Line)) with { Name = constructor, Member = "Class_Initialize" }, procedures);

    this.DictionaryFields(info, fields);
    this.FileFields(info, fields);
    type.Define(fields);
    info.Methods.AddRange(methods);
    this._declarations.Add(type);
  }

  /// <summary>
  /// Gives every class its members once the module is lowered: each method whose function the module
  /// has, as declared, and the plain method of each clone and typed accessor (#1746). A property keeps
  /// the accessors that are still its own; one left without any is none.
  /// </summary>
  private void DefineClasses(IReadOnlyList<IrFunction> functions) {
    var written = functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    foreach (var info in this._classes.Values.Where(info => !info.Type.HasMembers && info.Constructor is not null)) {
      var methods = info.Methods.Where(method => written.Contains(method.Function) && !this._typedMethods.ContainsKey(method.Function)).ToList();
      methods.AddRange(this._typedMethods.Values.Where(method => written.Contains(method.Function) && this._ownerOf.GetValueOrDefault(this.RootOf(method.Function)) == info));
      // An accessor with parameters besides its value is a plain method, no accessor of a property.
      IrMethod? Own((IrMethod Method, int Arity, bool IsPublic)? accessor) => accessor is { Arity: 0 } && methods.Contains(accessor.Value.Method) ? accessor.Value.Method : null;
      var properties = info.Members
        .Select(pair => (pair.Key, Getter: Own(pair.Value.Get), Setter: Own(pair.Value.Let), Member: pair.Value))
        .Where(property => property.Getter is not null || property.Setter is not null)
        .Select(property => new IrProperty(property.Key, IrType.Variant) {
          Getter = property.Getter,
          Setter = property.Setter,
          Visibility = property.Member.Get is { IsPublic: true } || property.Member.Let is { IsPublic: true } ? IrVisibility.Public : IrVisibility.Private
        }).ToList();
      info.Type.DefineMembers([info.Constructor], methods, properties, []);
    }
  }

  /// <summary>The procedure of the module a function or a clone of it was lowered from.</summary>
  private string RootOf(string function) => this._typings.TryGetValue(function, out var typing) ? typing.Function : function;

  /// <summary>
  /// Whether an object of the module's classes may reach the host (#1746). Only a <c>Set</c> and the
  /// variable of a <c>For Each</c> store an object - a <c>Let</c> stores a value or raises - so one
  /// escapes where either stores into a variable of the module, the result of a public procedure of
  /// the module or a parameter of one passed by reference, or into an element of one of them.
  /// </summary>
  private bool ObjectsEscape(IEnumerable<VbaProcedure> procedures) {
    foreach (var procedure in procedures) {
      var owner = this._ownerOf.GetValueOrDefault(procedure.Name);
      var host = owner is null && procedure.IsPublic;
      var locals = Dims(procedure.Body).SelectMany(dim => dim.Variables).Select(variable => variable.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
      bool Escapes(string name) {
        if (procedure.Parameters.FirstOrDefault(parameter => string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase)) is { } parameter)
          return host && !parameter.ByVal;
        if (locals.Contains(name) || owner?.Fields.ContainsKey(name) == true)
          return false;
        if (procedure.IsFunction && string.Equals(name, procedure.ResultName, StringComparison.OrdinalIgnoreCase))
          return host;
        return this._globals.ContainsKey(name);
      }

      foreach (var statement in All(procedure.Body)) {
        var stored = statement switch {
          VbaSet { Target: VbaName target } => target.Name,
          VbaSet { Target: VbaCall { Target: VbaName array } } => array.Name,
          VbaForEach loop => loop.Variable,
          _ => null
        };
        if (stored is not null && Escapes(stored))
          return true;
      }
    }

    return false;
  }

  /// <summary>Makes the members of the classes private procedures where no object of them can reach the host (#1746).</summary>
  private void PrivateMembers(List<VbaProcedure> procedures) {
    this._membersPrivate = this.Script && this._ownerOf.Count > 0 && !this.ObjectsEscape(procedures);
    if (!this._membersPrivate)
      return;
    foreach (var function in this._ownerOf.Keys.Where(function => !IsConstructor(function)))
      this._procedures[function] = this._procedures[function] with { IsPublic = false };
    // A default member is reached late-bound wherever an object stands for a value.
    foreach (var info in this._classes.Values.Where(info => info.Default is not null))
      this.Late(info.Default!, true);
  }

  /// <summary>
  /// The method a call of a member goes to, for the signature the call takes: the declared one, but for
  /// a clone, and for an accessor of a typed signature, which a property cannot hold, a plain method
  /// named as the function (#1746).
  /// </summary>
  private IrMethod MethodOf(Signature signature) {
    var declared = this._declaredMethods[signature.Source!.Name];
    var root = this._procedures[declared.Function];
    var typed = signature.Returns != root.Returns || signature.Parameters.Where((parameter, index) => parameter.Type != root.Parameters[index].Type).Any();
    if (signature.Name == declared.Function && (declared.Kind == IrMethodKind.Method || !typed))
      return declared;
    if (!this._typedMethods.TryGetValue(signature.Name, out var method))
      this._typedMethods[signature.Name] = method = new IrMethod(signature.Name[(signature.Name.IndexOf('.', StringComparison.Ordinal) + 1)..], signature.Name, false) { Visibility = declared.Visibility };
    return method;
  }

  /// <summary>
  /// The call of the function of a member with its arguments: where the members are private and the
  /// call is the script's own (<paramref name="site"/>), the procedure's call by name while the module
  /// is analysed, so that the framework sees it, and the call of the clone it sent it to once it is
  /// written; otherwise the declared method with <c>Variant</c>s. Its signature, and whether the kinds
  /// of its result are the procedure's, as those of a call of a procedure of the module are.
  /// </summary>
  private (IrExpr Call, Signature Signature, bool Kinds) Invoke(IrMethod method, IrExpr receiver, IReadOnlyList<VbaValue> arguments, object? site, int line) {
    var signature = this._procedures[method.Function];
    var returns = signature.Returns?.Ir ?? IrType.Void;
    if (site is null || !this._membersPrivate || this._late.Contains(method.Function) || this._phase == Phase.None || !this._writeTypes)
      return (new IrMethodCall(returns, method, receiver, [.. arguments.Select(argument => this.Box(argument, line))]), signature, false);

    if (this._phase == Phase.Analysing)
      return (this.Site(site, new IrCall(method.Function, returns, [receiver, .. arguments.Select(argument => this.Box(argument, line))])), signature, true);

    var planned = this.Planned(signature, site);
    var values = arguments.Select((argument, index) => planned.Parameters[index].Type.IsVariant ? this.Box(argument, line) : this.Coerce(argument, planned.Parameters[index].Type, line));
    return (new IrMethodCall(planned.Returns?.Ir ?? IrType.Void, this.MethodOf(planned), receiver, [.. values]), planned, true);
  }

  /// <summary>Marks the functions of a member every class has by a name as reached late-bound: while the module is written, or <paramref name="always"/>.</summary>
  private void Late(string member, bool always = false) {
    if (!always && this._phase != Phase.Writing)
      return;
    foreach (var info in this._classes.Values)
      if (info.Members.TryGetValue(member, out var entry))
        this._late.UnionWith(new[] { entry.Body?.Method, entry.Get?.Method, entry.Let?.Method, entry.Set?.Method }.OfType<IrMethod>().Select(method => method.Function));
  }

  /// <summary>Registers a procedure of a class under the name of its function, which no procedure of the module can have.</summary>
  private void Member(ClassInfo info, VbaProcedure procedure, List<VbaProcedure> procedures) {
    this._procedures[procedure.Name] = this.SignatureOf(procedure) with { IsPublic = true };
    this._ownerOf[procedure.Name] = info;
    procedures.Add(procedure);
  }

  /// <summary>Whether a procedure is the constructor of its class.</summary>
  private static bool IsConstructor(string function) => function.EndsWith("..ctor", StringComparison.Ordinal);

  /// <summary>The receiver of a procedure of a class, and the fields its constructor gives their first values.</summary>
  private IEnumerable<IrStmt> EnterClass(string function, List<IrLocal> parameters) {
    if (!this._ownerOf.TryGetValue(function, out var info))
      return [];

    this._class = info;
    this._me = new IrLocal("Me", IrType.Object(info.Type));
    parameters.Insert(0, this._me);
    if (!IsConstructor(function))
      return [];

    return info.Fields.Values.Select(field => (IrStmt)new IrFieldStore(new IrLocalRef(this._me), field.Field, this.Initial(field.Variable, field.Type))).Concat(this.DictionaryInitial(info, this._me)).ToList();
  }

  #endregion

  #region Classes of locals

  /// <summary>
  /// The class each local of a procedure holds where it holds an object: the one class every <c>Set</c>
  /// of it gives, by <c>New</c>, <c>Nothing</c> or another local of one class. A local no <c>Set</c> gives
  /// an object of a known class has none.
  /// </summary>
  private Dictionary<string, IrClassType> ClassesOf(VbaProcedure procedure) {
    if (this._classesOf.TryGetValue(procedure.Name, out var known))
      return known;

    var sets = All(procedure.Body).OfType<VbaSet>().Where(set => set.Target is VbaName).ToList();
    var found = new Dictionary<string, HashSet<IrClassType?>>(StringComparer.OrdinalIgnoreCase);
    for (var changed = true; changed;) {
      changed = false;
      foreach (var set in sets) {
        var name = ((VbaName)set.Target).Name;
        IEnumerable<IrClassType?> given = set.Value switch {
          VbaNew creation when this._classes.TryGetValue(creation.Class, out var info) => [info.Type],
          // CreateObject makes a dictionary or a file system: any other ProgID is refused.
          VbaCall { Target: VbaName { Name: var called }, Arguments: [VbaString { Value: var progId }] } when string.Equals(called, "CreateObject", StringComparison.OrdinalIgnoreCase) && this.Created(progId) is { } created => [created.Type],
          VbaNothing => [],
          VbaName other when found.TryGetValue(other.Name, out var copied) => copied,
          _ => [null]
        };
        var classes = found.TryGetValue(name, out var existing) ? existing : found[name] = [];
        foreach (var type in given)
          changed |= classes.Add(type);
      }
    }

    var result = found.Where(pair => pair.Value.Count == 1 && pair.Value.Single() is not null).ToDictionary(pair => pair.Key, pair => pair.Value.Single()!, StringComparer.OrdinalIgnoreCase);
    this._classesOf[procedure.Name] = result;
    return result;
  }

  #endregion

  #region Values

  /// <summary>A new object, <c>Nothing</c> or <c>Me</c>.</summary>
  private VbaValue ObjectExpression(VbaExpr expression) {
    switch (expression) {
      case VbaNew creation:
        if (!this._classes.TryGetValue(creation.Class, out var info))
          throw this.Unresolved(creation.Line, $"the class '{creation.Class}' is not declared");
        return new(new IrNew(IrType.Object(info.Type), info.Constructor, []), VbaType.ObjectOf(info.Type));
      case VbaNothing:
        return new(new IrNull(IrVariants.RootObjectType), VbaType.ObjectOf(null));
      default:
        if (this._me is not { } me)
          throw this.Unresolved(expression.Line, "Me outside a procedure of a class");
        return new(new IrLocalRef(me), VbaType.ObjectOf(this._class!.Type));
    }
  }

  /// <summary>Whether a class of the module has a default member, which the value of an object may then be.</summary>
  private bool HasDefaults => this._classes.Values.Any(info => info.Default is not null);

  /// <summary>
  /// A value as a <c>Variant</c> a <c>Let</c> stores, or an operator or a condition reads: one that holds
  /// an object is the value of its default member, <c>Nothing</c> raises 91 and an object without one 438.
  /// </summary>
  private VbaValue LetValue(VbaValue value) {
    if (!this.Script || (TagsOf(value) & VbaTags.Object) == VbaTags.None)
      return value;
    var rest = TagsOf(value) & ~VbaTags.Object;
    var checkedValue = this.ObjectHelper("PlyVarLet", this.Box(value, 0));
    if (this.HasDefaults)
      return new(checkedValue, VbaType.Variant) { Tags = this.Outside & ~VbaTags.Object };
    // An object alone always raises: no value follows, and the String it stands for, which every
    // built-in and operator takes, is never read.
    if (rest == VbaTags.None)
      return new(new IrVariantValue(checkedValue, IrVariantTag.String) { IsTested = true }, VbaType.String);
    return new(checkedValue, VbaType.Variant) { Tags = rest };
  }

  /// <summary>A value a <c>Set</c> stores, or <c>Is</c> compares: an object, or <c>Nothing</c>; anything else raises 424.</summary>
  private VbaValue SetValue(VbaValue value) {
    if (value.Type.IsObject || (value.Type.IsVariant && value.Tags == VbaTags.Object))
      return value;
    return new(this.ObjectHelper("PlyVarSet", this.Box(value, 0)), VbaType.Variant) { Tags = VbaTags.Object };
  }

  /// <summary>A value converted to or from a reference: boxed as a <c>Variant</c>, its object taken out of one, cast to the class of a typed local.</summary>
  private IrExpr CoerceObject(VbaValue value, VbaType target, int line) {
    if (target.IsVariant)
      return this.Box(value, line);
    if (!target.IsObject)
      return this.Coerce(this.Boxed(value, line), target, line);

    if (value.Type.IsObject) {
      if (value.Expr is IrNull)
        return new IrNull(target.Ir);
      // A reference of any class, a parameter the framework typed so, is the object a Variant holds.
      if (target.Class is null)
        return new IrVariantValue(this.Box(value, line), IrVariantTag.Object) { IsTested = true };
      // A reference of the target's own class is the value itself, which Coerce returned.
      return new IrCast(target.Ir, value.Expr);
    }

    if (!value.Type.IsVariant)
      throw this.Unresolved(line, $"Type mismatch: '{value.Type}' where '{target}' is expected");
    var payload = new IrVariantValue(value.Expr, IrVariantTag.Object) { IsTested = value.Tags == VbaTags.Object };
    return target.Class is null ? payload : new IrCast(target.Ir, payload);
  }

  /// <summary><c>a Is b</c>: whether two references name the same object, both <c>Nothing</c> too; an operand that is no object raises 424.</summary>
  private VbaValue Is(VbaValue left, VbaValue right) {
    var a = this.SetValue(left);
    var b = this.SetValue(right);
    IrExpr Root(VbaValue value) => value.Type.IsObject && value.Type.Class is null ? value.Expr
      : new IrVariantValue(value.Type.IsObject ? new IrVariantOf(IrVariantTag.Object, value.Expr) : value.Expr, IrVariantTag.Object) { IsTested = true };
    if (a.Type.IsObject && b.Type.IsObject && (a.Type.Class == b.Type.Class || a.Expr is IrNull || b.Expr is IrNull)) {
      var type = (a.Type.Class ?? b.Type.Class) is { } shared ? IrType.Object(shared) : IrVariants.RootObjectType;
      IrExpr Typed(VbaValue value) => value.Expr is IrNull ? new IrNull(type) : value.Expr;
      return new(new IrReferenceEquals(Typed(a), Typed(b)), VbaType.Boolean);
    }

    return new(new IrReferenceEquals(Root(a), Root(b)), VbaType.Boolean);
  }

  #endregion

  #region Members

  /// <summary>A field or a procedure of the class being lowered, named bare inside it, as a value; <see langword="null"/> for a name that is none.</summary>
  private VbaValue? ClassName(string name, IReadOnlyList<VbaExpr> arguments, int line, object site) {
    if (this._class is not { } info || this._me is not { } me)
      return null;
    if (!info.Fields.ContainsKey(name) && !info.Members.ContainsKey(name))
      return null;
    return this.Reach(info, new IrLocalRef(me), name, Access.Get, arguments, null, true, line, site).Value;
  }

  /// <summary>The store of a value into a field or a property of the class being lowered, named bare, or the call of one of its procedures.</summary>
  private IrStmt ClassStore(string name, IReadOnlyList<VbaExpr> arguments, VbaExpr? value, Access access, int line, object site) {
    var (statements, read) = this.Reach(this._class!, new IrLocalRef(this._me!), name, access, arguments, value is null ? null : this.Expression(value), true, line, site);
    if (read is { Expr: var called } && !Pure(called))
      statements.Add(new IrExprStmt(called));
    return new IrBlock(statements);
  }

  /// <summary>A member of an object read or called: bound statically on a value of a known class, late otherwise.</summary>
  private VbaValue Through(VbaValue receiver, string name, Access access, IReadOnlyList<VbaExpr> arguments, int line, object? site) {
    var (statements, value) = this.Through(receiver, name, access, arguments, null, line, site);
    this._pending.AddRange(statements);
    return value!.Value;
  }

  /// <summary>A member of an object assigned by <c>Let</c> or <c>Set</c>, or called as a statement.</summary>
  private IrStmt Stored(VbaExpr target, string name, Access access, IReadOnlyList<VbaExpr> arguments, VbaExpr? value, int line, object site) {
    var receiver = this.Expression(target);
    var (statements, read) = this.Through(receiver, name, access, arguments, value, line, site);
    if (read is { Expr: var called } && !Pure(called))
      statements.Add(new IrExprStmt(called));
    return new IrBlock(statements);
  }

  /// <summary>Whether a bare name inside a class names a field or a procedure of it, not a local.</summary>
  private bool IsClassName(string name) => this._class is { } info && !this._locals.ContainsKey(name) && (info.Fields.ContainsKey(name) || info.Members.ContainsKey(name));

  /// <summary>
  /// While the module is analysed with private members, the receiver a local of the procedure is,
  /// taken as the one class its <c>Set</c>s give it (#1746): the framework then sees the calls of the
  /// members, as the module calls them once the local is typed. A parameter, which a caller gives any
  /// object, and the variable of a <c>For Each</c> are none.
  /// </summary>
  private VbaValue Known(VbaValue receiver) {
    if (this._phase != Phase.Analysing || !this._membersPrivate || receiver.Type.IsObject || receiver.Expr is not IrLocalRef { Local.Name: var name } || this._current is not { } procedure)
      return receiver;
    if (!this.ClassesOf(procedure).TryGetValue(name, out var type) || procedure.Parameters.Any(parameter => string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase))
        || All(procedure.Body).OfType<VbaForEach>().Any(loop => string.Equals(loop.Variable, name, StringComparison.OrdinalIgnoreCase)))
      return receiver;
    return new(new IrCast(IrType.Object(type), new IrVariantValue(receiver.Expr, IrVariantTag.Object) { IsTested = true }), VbaType.ObjectOf(type));
  }

  /// <summary>A member reached through a value: statically where it is a reference of a class, late-bound otherwise.</summary>
  private (List<IrStmt> Statements, VbaValue? Value) Through(VbaValue receiver, string name, Access access, IReadOnlyList<VbaExpr> arguments, VbaExpr? value, int line, object? site) {
    this.RefuseErrObject(arguments, line);
    receiver = this.Known(receiver);
    if (receiver.Type is { IsObject: true, Class: { } type }) {
      var info = this._classes[type.Name];
      var target = receiver.Expr;
      if (target is IrLocalRef { Local.Name: "Me" } or IrNew)
        return this.Reach(info, target, name, access, arguments, value is null ? null : this.Expression(value), false, line, site);

      var held = this.Temporary(target.Type, target);
      target = new IrLocalRef(held);
      // Nothing has no member: error 424, raised when the member is reached, after the value and the arguments ran (#1925).
      VbaValue Evaluated(VbaValue given) => Calls(given.Expr) ? given with { Expr = new IrLocalRef(this.Temporary(given.Expr.Type, given.Expr)) } : given;
      var stored = value is null ? (VbaValue?)null : Evaluated(this.Expression(value));
      var values = this.InOrder(arguments).Select(Evaluated).ToList();
      this._pending.Add(new IrIf(new IrReferenceEquals(target, new IrNull(target.Type)), new IrBlock([this.RaiseStatement(424)]), null));
      var kept = stored is not { } given ? (VbaValue?)null : access == Access.Set ? this.SetValue(given) : this.LetValue(given);
      return this.Reached(info, target, name, access, values, kept, false, line, site);
    }

    // A store that replaces an array field is refused where it stands, as the static one is, not in the late function.
    if (access != Access.Get && arguments.Count == 0
        && this._classes.Values.FirstOrDefault(info => info.Fields.TryGetValue(name, out var field) && field.IsPublic && field.Type.IsArray) is { } holder)
      throw this.Unsupported(line, $"the store into the array field '{name}' of '{holder.Type.Name}', which the IR's array field cannot hold");

    // Late: the receiver and the arguments as Variants, then the function of the member.
    var boxed = new List<IrExpr> { this.Box(receiver, line) };
    boxed.AddRange(this.InOrder(arguments, argument => this.Box(this.Expression(argument), line)));
    var helper = this.LateHelper(access, name, arguments.Count);
    if (access == Access.Get)
      return ([], new VbaValue(this.ObjectHelper(helper, [.. boxed]), VbaType.Variant) { Tags = this.Outside });

    var stored2 = this.Expression(value!);
    boxed.Add(this.Box(access == Access.Let ? this.LetValue(stored2) : this.SetValue(stored2), line));
    return ([new IrExprStmt(this.ObjectHelper(helper, [.. boxed]))], null);
  }

  /// <summary>
  /// A member of an object of a class reached on a receiver: a field, an element of an array field, a
  /// procedure, an accessor. Its statements, and for a read its value; one the class does not have, or
  /// has only <c>Private</c> where it is reached through an object, raises 438, a wrong number of
  /// arguments 450.
  /// </summary>
  private (List<IrStmt> Statements, VbaValue? Value) Reach(ClassInfo info, IrExpr receiver, string name, Access access, IReadOnlyList<VbaExpr> arguments, VbaValue? value, bool inside, int line, object? site) {
    var values = this.InOrder(arguments);
    var stored = value is not { } given ? (VbaValue?)null : access == Access.Set ? this.SetValue(given) : this.LetValue(given);
    return this.Reached(info, receiver, name, access, values, stored, inside, line, site);
  }

  /// <summary>
  /// The access of a member of a class on a receiver with its arguments and the value stored; a call
  /// of the script's own carries its node, <paramref name="site"/>, which the framework's plan of it is
  /// found by (#1746); one of a late-bound function of the lowering carries none.
  /// </summary>
  private (List<IrStmt> Statements, VbaValue? Value) Reached(ClassInfo info, IrExpr receiver, string name, Access access, IReadOnlyList<VbaValue> arguments, VbaValue? stored, bool inside, int line, object? site) {
    var empty = new VbaValue(new IrVariantOf(IrVariantTag.Empty, null), VbaType.Variant) { Tags = VbaTags.Empty };
    (List<IrStmt>, VbaValue?) Raise(int number) => ([this.RaiseStatement(number)], access == Access.Get ? empty : null);

    if (info.Fields.TryGetValue(name, out var field) && (field.IsPublic || inside)) {
      var load = new IrFieldLoad(receiver, field.Field);
      // An array field is an array of Variants; cscript would let a store replace it with any value.
      if (arguments.Count == 0 && field.Type.IsArray)
        return access == Access.Get ? ([], new VbaValue(load, field.Type)) : throw this.Unsupported(line, $"the store into the array field '{name}' of '{info.Type.Name}', which the IR's array field cannot hold");

      if (arguments.Count == 0)
        return access == Access.Get ? ([], new VbaValue(load, VbaType.Variant) { Tags = this.Outside }) : ([new IrFieldStore(receiver, field.Field, this.Box(stored!.Value, line))], null);
      // A field that is no array is indexed as cscript indexes a value that holds none (438); an array has one dimension (9).
      if (!field.Type.IsArray)
        return Raise(438);
      if (arguments.Count != 1)
        return Raise(9);
      var index = this.Coerce(arguments[0], VbaType.Long, line);
      return access == Access.Get ? ([], this.Element(new IrArrayLoad(load, index), VbaType.Variant)) : ([new IrStore(load, index, this.Box(stored!.Value, line))], null);
    }

    if (!info.Members.TryGetValue(name, out var member))
      return Raise(438);
    // The optional arguments of the file system's members, which cscript gives a value of their own (#1852).
    if (access == Access.Get)
      arguments = this.WithOptional(info, name, arguments);

    // A value of the call: the kinds of the procedure's result for one by its plan, any for one of the declared method.
    VbaValue Value((IrExpr Call, Signature Signature, bool Kinds) call)
      => call.Kinds ? Returned(call.Call, call.Signature) : new VbaValue(call.Call, VbaType.Variant) { Tags = this.Outside };
    switch (access) {
      case Access.Let when member.Let is { } let && (let.IsPublic || inside):
        return arguments.Count == let.Arity ? ([new IrExprStmt(this.Invoke(let.Method, receiver, [.. arguments, stored!.Value], site, line).Call)], null) : Raise(450);
      case Access.Set when member.Set is { } set && (set.IsPublic || inside):
        // An object passed stays a Variant: the framework types no reference.
        return arguments.Count == set.Arity ? ([new IrExprStmt(this.Invoke(set.Method, receiver, [.. arguments, stored!.Value], null, line).Call)], null) : Raise(450);
      case Access.Get when member.Body is { } body && (body.IsPublic || inside):
        if (arguments.Count != body.Arity)
          return Raise(450);
        if (!body.IsFunction)
          return ([new IrExprStmt(this.Invoke(body.Method, receiver, arguments, site, line).Call)], empty);
        return ([], Value(this.Invoke(body.Method, receiver, arguments, site, line)));
      case Access.Get when member.Get is { } get && (get.IsPublic || inside):
        // Arguments to a property of a match that takes none go to the default member of its value, as
        // COM's do: m.SubMatches(0) (#1895). A class of the script raises 450 there, as cscript does.
        if (get.Arity == 0 && arguments.Count > 0 && this.RegExpTypeName(info) is not null)
          return ([], this.DefaultOf(Value(this.Invoke(get.Method, receiver, [], site, line)), arguments, line));
        return arguments.Count == get.Arity ? ([], Value(this.Invoke(get.Method, receiver, arguments, site, line))) : Raise(450);
      default:
        return Raise(438);
    }
  }

  /// <summary>The default member of a value read with arguments already lowered, decided when it runs.</summary>
  private VbaValue DefaultOf(VbaValue value, IReadOnlyList<VbaValue> arguments, int line)
    => new(this.ObjectHelper(this.DefaultHelper(Access.Get, arguments.Count), [this.Box(value, line), .. arguments.Select(argument => this.Box(argument, line))]), VbaType.Variant) { Tags = this.Outside };

  /// <summary>The statement that raises a runtime error of VBScript by its number.</summary>
  private IrStmt RaiseStatement(int number) => new IrExprStmt(this.ObjectHelper("PlyRaise", new IrConst(IrType.I32, number), new IrStrConst(ObjectError(number))));

  /// <summary>The texts VBScript gives the errors of objects and of their members.</summary>
  private static string ObjectError(int number) => number switch {
    9 => "Subscript out of range",
    13 => "Type mismatch",
    62 => "Input past end of file",
    92 => "For loop not initialized",
    94 => "Invalid use of Null",
    91 => "Object variable not set",
    424 => "Object required",
    438 => "Object doesn't support this property or method",
    451 => "Object not a collection",
    _ => "Wrong number of arguments or invalid property assignment"
  };

  #endregion

  #region Functions of the lowering's own

  /// <summary>The call of a function the lowering writes itself, which the module then carries.</summary>
  private IrExpr ObjectHelper(string name, params IrExpr[] arguments) {
    if (!this._objectHelpers.ContainsKey(name))
      this._objectHelpers[name] = this.ObjectHelperBody(name);
    var type = name switch {
      "PlyRaise" => IrType.Void,
      "PlyVarTypeNameO" => IrType.String,
      "PlyVarObj" => IrVariants.RootObjectType,
      _ when name.StartsWith("PlyLateLet", StringComparison.Ordinal) || name.StartsWith("PlyLateSet", StringComparison.Ordinal) || name.StartsWith("PlyDefaultLet", StringComparison.Ordinal) || name.StartsWith("PlyDefaultSet", StringComparison.Ordinal) => IrType.Void,
      _ => IrType.Variant
    };
    return new IrCall(name, type, arguments);
  }

  /// <summary>The name of the late-bound function of an access of a member with a number of arguments.</summary>
  private string LateHelper(Access access, string member, int arity) {
    var name = $"PlyLate{access}{arity}_{member.ToLowerInvariant()}";
    this.Late(member);
    if (!this._objectHelpers.ContainsKey(name))
      this._objectHelpers[name] = () => this.Late(name, access, member, arity);
    return name;
  }

  private Func<IrFunction> ObjectHelperBody(string name) => name switch {
    "PlyRaise" => this.RaiseHelper,
    "PlyVarLet" => () => this.Checked("PlyVarLet", value => [
      new IrIf(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(value), I32(9)), new IrBlock([
        new IrIf(new IrReferenceEquals(new IrVariantValue(value, IrVariantTag.Object) { IsTested = true }, new IrNull(IrVariants.RootObjectType)),
          new IrBlock([this.RaiseStatement(91)]), new IrBlock([.. this.Defaults(new IrVariantValue(value, IrVariantTag.Object) { IsTested = true }, [],
            result => [new IrReturn(this.ObjectHelper("PlyVarLet", result))]), this.RaiseStatement(438)]))
      ]), null),
      new IrReturn(value)
    ], IrType.Variant),
    "PlyVarSet" => () => this.Checked("PlyVarSet", value => [
      new IrIf(new IrBinary(IrBinaryOp.NotEqual, new IrVariantTagOf(value), I32(9)), new IrBlock([this.RaiseStatement(424)]), null),
      new IrReturn(value)
    ], IrType.Variant),
    "PlyVarObj" => () => this.Checked("PlyVarObj", value => [
      new IrIf(new IrBinary(IrBinaryOp.NotEqual, new IrVariantTagOf(value), I32(9)), new IrBlock([this.RaiseStatement(424)]), null),
      new IrIf(new IrReferenceEquals(new IrVariantValue(value, IrVariantTag.Object) { IsTested = true }, new IrNull(IrVariants.RootObjectType)), new IrBlock([this.RaiseStatement(424)]), null),
      new IrReturn(new IrVariantValue(value, IrVariantTag.Object) { IsTested = true })
    ], IrVariants.RootObjectType),
    _ => this.TypeNameHelper
  };

  /// <summary>
  /// The tests of an object against each class with a default member, the call of the member with the
  /// arguments in the first that it is, and what the caller does with the result.
  /// </summary>
  private IEnumerable<IrStmt> Defaults(IrExpr target, IReadOnlyList<VbaValue> arguments, Func<IrExpr, IReadOnlyList<IrStmt>> then, IrExpr? stored = null, Access access = Access.Let) {
    foreach (var info in this._classes.Values.Where(info => info.Default is not null)) {
      var typed = new IrCast(IrType.Object(info.Type), target);
      var (reached, result) = this.Reached(info, typed, info.Default!, stored is null ? Access.Get : access, arguments, stored is null ? null : new VbaValue(stored, VbaType.Variant) { Tags = this.Outside }, false, 0, null);
      yield return new IrIf(new IrTypeTest(target, IrType.Object(info.Type)), new IrBlock([.. reached, .. then(result is { } read ? this.Box(read, 0) : null!)]), null);
    }
  }

  /// <summary>
  /// The call of an object with arguments, <c>o(1)</c>: of its default member, bound statically on a
  /// reference of a class that has one, late-bound otherwise, which raises 438 for a class without one.
  /// </summary>
  private VbaValue DefaultCall(VbaValue receiver, IReadOnlyList<VbaExpr> arguments, int line) {
    this.RefuseErrObject(arguments, line);
    if (receiver.Type is { IsObject: true, Class: { } type } && this._classes[type.Name].Default is { } member)
      return this.Through(receiver, member, Access.Get, arguments, line, null);

    var name = this.DefaultHelper(Access.Get, arguments.Count);
    return new(this.ObjectHelper(name, [this.Box(receiver, line), .. this.InOrder(arguments, argument => this.Box(this.Expression(argument), line))]), VbaType.Variant) { Tags = this.Outside };
  }

  /// <summary>
  /// The store into an object with arguments, <c>o(1) = v</c>: the <c>Property Let</c> of its default
  /// member; <c>Set o(1) = v</c> its <c>Property Set</c> (#1846).
  /// </summary>
  private IrStmt DefaultStore(VbaValue receiver, IReadOnlyList<VbaExpr> arguments, VbaExpr value, int line, Access access = Access.Let) {
    if (receiver.Type is { IsObject: true, Class: { } type } && this._classes[type.Name].Default is { } member)
      return new IrBlock(this.Through(receiver, member, access, arguments, value, line, null).Statements);

    var name = this.DefaultHelper(access, arguments.Count);
    var given = new List<IrExpr> { this.Box(receiver, line) };
    given.AddRange(this.InOrder(arguments, argument => this.Box(this.Expression(argument), line)));
    var stored = this.Expression(value);
    given.Add(this.Box(access == Access.Set ? this.SetValue(stored) : this.LetValue(stored), line));
    return new IrExprStmt(this.ObjectHelper(name, [.. given]));
  }

  /// <summary>The name of the late-bound function that reads or stores the default member with a number of arguments.</summary>
  private string DefaultHelper(Access access, int arity) {
    var name = $"PlyDefault{access}{arity}";
    if (!this._objectHelpers.ContainsKey(name))
      this._objectHelpers[name] = () => this.LateDefault(name, access, arity);
    return name;
  }

  /// <summary>
  /// The late-bound read or store of the default member of an object with a number of arguments: 13
  /// (Type mismatch) for no object or <c>Nothing</c>, as Microsoft's cscript calls them, 438 for an
  /// object of a class without a default member.
  /// </summary>
  private IrFunction LateDefault(string name, Access access, int arity) {
    var receiver = new IrLocal("o", IrType.Variant);
    var arguments = Enumerable.Range(0, arity).Select(index => new IrLocal($"a{index}", IrType.Variant)).ToList();
    var value = access == Access.Get ? null : new IrLocal("v", IrType.Variant);
    var target = new IrLocal("r", IrVariants.RootObjectType);
    var given = arguments.Select(argument => new VbaValue(new IrLocalRef(argument), VbaType.Variant) { Tags = this.Outside }).ToList();
    var held = new IrVariantValue(new IrLocalRef(receiver), IrVariantTag.Object) { IsTested = true };
    List<IrStmt> statements = [
      new IrIf(new IrBinary(IrBinaryOp.NotEqual, new IrVariantTagOf(new IrLocalRef(receiver)), I32(9)), new IrBlock([this.RaiseStatement(13)]), null),
      new IrDeclare(target, held),
      new IrIf(new IrReferenceEquals(new IrLocalRef(target), new IrNull(IrVariants.RootObjectType)), new IrBlock([this.RaiseStatement(13)]), null),
      .. this.Defaults(new IrLocalRef(target), given, result => [new IrReturn(result)], value is null ? null : new IrLocalRef(value), access),
      this.RaiseStatement(438)
    ];
    if (value is null)
      statements.Add(new IrReturn(new IrVariantOf(IrVariantTag.Empty, null)));
    return new IrFunction(name, false, value is null ? IrType.Variant : IrType.Void, [receiver, .. arguments, .. value is null ? [] : new[] { value }], [target], new IrBlock(statements));
  }

  /// <summary>A function of one <c>Variant</c> parameter <c>v</c> whose body the caller gives.</summary>
  private IrFunction Checked(string name, Func<IrExpr, IReadOnlyList<IrStmt>> body, IrType returns) {
    var value = new IrLocal("v", IrType.Variant);
    return new IrFunction(name, false, returns, [value], [], new IrBlock([.. body(new IrLocalRef(value))]));
  }

  /// <summary><c>PlyRaise n, text</c>: the error raised as the base exception, its number kept for the handler, its text the description.</summary>
  private IrFunction RaiseHelper() {
    var number = new IrLocal("n", IrType.I32);
    var text = new IrLocal("d", IrType.String);
    var statements = new List<IrStmt>();
    if (this._errDescription is { } description)
      statements.Add(new IrGlobalAssign(description, new IrLocalRef(text)));
    statements.Add(new IrGlobalAssign(this._errRaised!, new IrLocalRef(number)));
    statements.Add(new IrThrow(new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [new IrLocalRef(text)])));
    return new IrFunction("PlyRaise", false, IrType.Void, [number, text], [], new IrBlock(statements));
  }

  /// <summary><c>TypeName</c> of a <c>Variant</c> that may hold an object: <c>Nothing</c>, the name of the object's class, or the name of the kind it holds.</summary>
  private IrFunction TypeNameHelper() {
    var value = new IrLocal("v", IrType.Variant);
    var statements = new List<IrStmt>();
    var payload = new IrVariantValue(new IrLocalRef(value), IrVariantTag.Object) { IsTested = true };
    var objects = new List<IrStmt> { new IrIf(new IrReferenceEquals(payload, new IrNull(IrVariants.RootObjectType)), new IrBlock([new IrReturn(new IrStrConst("Nothing"))]), null) };
    foreach (var info in this._classes.Values)
      objects.Add(new IrIf(new IrTypeTest(payload, IrType.Object(info.Type)), new IrBlock([new IrReturn(new IrStrConst(this.TypeNameOf(info)))]), null));
    objects.Add(new IrReturn(new IrStrConst("Object")));
    statements.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(new IrLocalRef(value)), I32(9)), new IrBlock(objects), null));
    statements.Add(new IrReturn(this.HelperCall("PlyVarTypeName", new IrLocalRef(value))));
    return new IrFunction("PlyVarTypeNameO", false, IrType.String, [value], [], new IrBlock(statements));
  }

  /// <summary>
  /// The late-bound function of a member: the receiver an object (424 otherwise), then a test of its
  /// class against each class of the module that has the member, the access of the first that is it,
  /// and 438 for an object of none.
  /// </summary>
  private IrFunction Late(string name, Access access, string member, int arity) {
    var receiver = new IrLocal("o", IrType.Variant);
    var arguments = Enumerable.Range(0, arity).Select(index => new IrLocal($"a{index}", IrType.Variant)).ToList();
    var value = access == Access.Get ? null : new IrLocal("v", IrType.Variant);
    var parameters = new List<IrLocal> { receiver };
    parameters.AddRange(arguments);
    if (value is not null)
      parameters.Add(value);

    var target = new IrLocal("r", IrVariants.RootObjectType);
    var statements = new List<IrStmt> { new IrDeclare(target, this.ObjectHelper("PlyVarObj", new IrLocalRef(receiver))) };
    var given = arguments.Select(argument => new VbaValue(new IrLocalRef(argument), VbaType.Variant) { Tags = this.Outside }).ToList();
    foreach (var info in this._classes.Values.Where(info => info.Fields.TryGetValue(member, out var field) && field.IsPublic || info.Members.ContainsKey(member))) {
      var typed = new IrCast(IrType.Object(info.Type), new IrLocalRef(target));
      var stored = value is null ? (VbaValue?)null : new VbaValue(new IrLocalRef(value), VbaType.Variant) { Tags = this.Outside };
      var (reached, result) = this.Reached(info, typed, member, access, given, stored, false, 0, null);
      List<IrStmt> branch = [.. reached, new IrReturn(result is { } read ? this.Box(read, 0) : null)];

      statements.Add(new IrIf(new IrTypeTest(new IrLocalRef(target), IrType.Object(info.Type)), new IrBlock(branch), null));
    }

    statements.Add(this.RaiseStatement(438));
    if (access == Access.Get)
      statements.Add(new IrReturn(new IrVariantOf(IrVariantTag.Empty, null)));
    return new IrFunction(name, false, access == Access.Get ? IrType.Variant : IrType.Void, parameters, [target], new IrBlock(statements));
  }

  /// <summary>The functions of the lowering's own that the functions of the module call, and those they call in turn.</summary>
  private IEnumerable<IrFunction> ObjectHelpers(IReadOnlyList<IrFunction> functions) {
    var written = new Dictionary<string, IrFunction>(StringComparer.Ordinal);
    var pending = new Queue<IrFunction>(functions);
    while (pending.TryDequeue(out var function)) {
      foreach (var call in IrTree.Nodes(function.Body).OfType<IrCall>()) {
        if (written.ContainsKey(call.Function) || !this._objectHelpers.TryGetValue(call.Function, out var make))
          continue;
        var made = make();
        written[call.Function] = made;
        pending.Enqueue(made);
      }
    }

    return written.Values.OrderBy(function => function.Name, StringComparer.Ordinal);
  }

  #endregion

}
