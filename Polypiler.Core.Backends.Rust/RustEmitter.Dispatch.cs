using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.Backends.Rust.Naming;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>The name of the trait every object of a hierarchy has, through which a value is tested for and converted to another type.</summary>
    private const string ObjectTrait = "PlyObject";

    /// <summary>The interfaces and the classes something derives from: each a trait, a value of it an <c>Rc&lt;dyn Trait&gt;</c>.</summary>
    private readonly HashSet<IrTypeDeclaration> _traits = new(ReferenceEqualityComparer.Instance);

    /// <summary>The classes with a base class, a class derived from them or an interface.</summary>
    private readonly HashSet<IrClassType> _hierarchy = new(ReferenceEqualityComparer.Instance);

    /// <summary>The functions of the methods of a hierarchy, each a function of the module with the object as a reference first, with the class that declares it.</summary>
    private readonly Dictionary<string, IrClassType> _free = new(StringComparer.Ordinal);

    /// <summary>
    /// The functions of a hierarchy whose object is a struct no class derives from and which pass the
    /// object on - store it, return it, give it to a constructor (#1422): they take its <c>Rc</c>,
    /// <c>this: &amp;Rc&lt;Adler&gt;</c>, which they can clone.
    /// </summary>
    private readonly HashSet<string> _rcFree = new(StringComparer.Ordinal);

    /// <summary>The slots one of whose methods takes the <c>Rc</c> of its object: the trait's method takes <c>self: Rc&lt;Self&gt;</c>, which a <c>dyn</c> trait dispatches on.</summary>
    private readonly HashSet<IrMethod> _rcSlots = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a slot's method takes the <c>Rc</c> of its object.</summary>
    private bool IsRcSlot(IrMethod method) => this._rcSlots.Contains(method.Root);

    /// <summary>
    /// Finds the functions of a hierarchy that pass their object on and the slots they make take an
    /// <c>Rc</c>, a fixed point: a call of a method through such a slot passes the object on too. A
    /// function of a class something derives from that passes its object on and that a function calls directly is
    /// refused where it is written, unless every such call gives it the Rc of a type of its own (<see cref="SizedSelves"/>).
    /// </summary>
    private void SharedObjects(IrModule module) {
      var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      var sized = this.SizedSelves(module);
      for (var changed = true; changed;) {
        changed = false;
        foreach (var (name, owner) in this._free) {
          if (this._rcFree.Contains(name) || !sized.Contains(name) || !functions.TryGetValue(name, out var function) || function.Parameters.Count == 0 || !this.PassesOnFree(function))
            continue;

          changed |= this._rcFree.Add(name);
          foreach (var method in this._classes.SelectMany(type => type.Methods).Where(method => method.Function == name && method.IsVirtual))
            this._rcSlots.Add(method.Root);
        }
      }
    }

    /// <summary>
    /// The functions of the hierarchies that may take the Rc of a type of their own, a fixed point. A function of a class
    /// something derives from is called by the methods of the types, each with its own Rc; one a function calls directly may be
    /// given any object of the trait, which is no Rc of a type - unless every such call is a maker's, which gives the object it
    /// makes, or gives the caller's own object where the caller may take such an Rc itself: a method of an algorithm its
    /// constructor calls, which makes an instance of it, <c>_computeTestVector</c> of <c>permutation/simpira-v2.js</c> (#3167).
    /// The functions of a class nothing derives from take their struct's Rc wherever they are called from.
    /// </summary>
    private HashSet<string> SizedSelves(IrModule module) {
      var calls = module.Functions.SelectMany(function => IrClosures.Within(function.Body).SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes)
        .OfType<IrCall>().Select(call => (Caller: function, Call: call))).ToLookup(pair => pair.Call.Function, StringComparer.Ordinal);
      var sized = this._free.Where(pair => !this._traits.Contains(pair.Value) || !calls.Contains(pair.Key)).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
      bool Gives((IrFunction Caller, IrCall Call) pair)
        => pair.Caller.Name.StartsWith(ObjectLowering.NewPrefix, StringComparison.Ordinal)
          || pair.Call.Arguments is [IrLocalRef { Local: var given }, ..] && pair.Caller.Parameters is [var own, ..] && ReferenceEquals(given, own) && sized.Contains(pair.Caller.Name);
      for (var changed = true; changed;) {
        changed = false;
        foreach (var name in this._free.Keys.Where(name => !sized.Contains(name) && calls[name].All(Gives)).ToList())
          changed |= sized.Add(name);
      }

      return sized;
    }

    /// <summary>Whether a function of a hierarchy uses its object otherwise than through a field, or as the object of a call that needs no <c>Rc</c>.</summary>
    private bool PassesOnFree(IrFunction function) {
      var self = function.Parameters[0];
      bool Self(IrExpr? value) => value is IrLocalRef reference && reference.Local == self;
      var nodes = ArrayOwnership.Statements(function.Body).SelectMany(statement => IrTree.Expressions(statement)).SelectMany(IrTree.Nodes).ToList();
      // A closure that captures the object holds an Rc of its own.
      if (nodes.Any(node => node is IrLambda lambda && lambda.Captures.Contains(self)))
        return true;

      var uses = nodes.Count(Self);
      var plain = nodes.Count(node => node is IrFieldLoad load && Self(load.Target)
        || node is IrCall { Arguments: [var receiver, ..] } call && Self(receiver) && this._free.ContainsKey(call.Function) && !this._rcFree.Contains(call.Function)
        || node is IrMethodCall { Target: var target } virtualCall && Self(target) && !this.IsRcSlot(virtualCall.Method));
      plain += ArrayOwnership.Statements(function.Body).Count(statement => statement is IrFieldStore store && Self(store.Target));
      return uses > plain;
    }

    /// <summary>The functions nothing writes: the methods of interfaces and the abstract methods, which have no body.</summary>
    private readonly HashSet<string> _bodiless = new(StringComparer.Ordinal);

    /// <summary>The types a value is tested for or converted to: each an <c>is_</c> and an <c>into_</c> method of <see cref="ObjectTrait"/>.</summary>
    private readonly HashSet<IrTypeDeclaration> _converted = new(ReferenceEqualityComparer.Instance);

    /// <summary>The members of the classes as they are written, by function.</summary>
    private IReadOnlyDictionary<string, RsFunction> _written = new Dictionary<string, RsFunction>();

    /// <summary>The name of the method of every slot: a virtual method's root, an interface's method.</summary>
    private readonly Dictionary<IrMethod, string> _slots = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a type is a trait: an interface or a class something derives from.</summary>
    private bool IsPolymorphic(IrType type) => type.Declaration is { } declaration && this._traits.Contains(declaration);

    /// <summary>The struct of a class: its own name, with <c>Object</c> after it where the name is the trait of its hierarchy.</summary>
    private string StructName(IrClassType type) => this._types[type] + (this._traits.Contains(type) ? "Object" : "");

    /// <summary>
    /// Finds the hierarchies of the module: the interfaces and every class something derives from are
    /// traits; the methods of a class in a hierarchy are functions of the module that take the object
    /// as a reference, generic over the class's trait where it has one; abstract methods and the
    /// methods of interfaces have no function.
    /// </summary>
    private void Hierarchies(IrModule module) {
      foreach (var type in this._classes) {
        if (type.Base is { IsLibrary: false } parent)
          this._traits.Add(parent);
        foreach (var ancestor in type.Lineage.Skip(1).Where(ancestor => !ancestor.IsLibrary))
          this._traits.Add(ancestor);
      }

      foreach (var type in module.Types.OfType<IrInterfaceType>()) {
        this._traits.Add(type);
        this.NameSlots(type.Methods);
        foreach (var method in type.Methods)
          this._bodiless.Add(method.Function);
      }

      foreach (var type in this._classes.Where(type => type.Base is not null || this._traits.Contains(type) || type.Interfaces.Count > 0)) {
        this._hierarchy.Add(type);
        foreach (var method in type.Methods) {
          if (method.Dispatch == IrDispatch.Abstract)
            this._bodiless.Add(method.Function);
          else if (!method.IsStatic)
            this._free[method.Function] = type;
        }

        this.NameSlots(type.Methods.Where(method => method.IsVirtual && method.Overrides is null));

        foreach (var constructor in type.Constructors)
          this._free[constructor.Function] = type;
      }

      // A class whose objects a function gives out as one of its traits, which has public members of its own beside
      // them: a conversion to it, so that whoever holds the trait object can reach them (a Cipher instance's key, #2487).
      foreach (var made in module.Functions.Where(function => function.ReturnType.Declaration is { } returned && this._traits.Contains(returned))
          .SelectMany(function => ArrayOwnership.Statements(function.Body)).OfType<IrReturn>()
          .Select(result => result.Value?.Type.ClassType).OfType<IrClassType>().Distinct())
        if (this._hierarchy.Contains(made) && !this._traits.Contains(made) && !made.IsAbstract
            && made.Methods.Any(method => !method.IsStatic && method.Visibility == IrVisibility.Public && method.Overrides is null && method.Implements.Count == 0))
          this._converted.Add(made);
    }

    /// <summary>The name of a slot's method in its trait: the method's own, <c>set_</c> before a setter's, which shares its name with the getter.</summary>
    private string SlotName(IrMethod method) => RustNames.Snake((method.Kind == IrMethodKind.Setter ? "set_" : "") + method.Name, this.Edition);

    /// <summary>Names the slots a trait declares, overloads of one name apart as the functions of a class are, <c>add</c> and <c>add_2</c> (#3185).</summary>
    private void NameSlots(IEnumerable<IrMethod> declared) {
      var slots = declared.ToList();
      foreach (var (method, name) in slots.Zip(RustNames.Unique([.. slots.Select(this.SlotName)], name => name, new HashSet<string>(StringComparer.Ordinal))))
        this._slots[method] = name;
    }

    /// <summary>The traits a struct implements: its own class's, its base classes', its interfaces' and theirs.</summary>
    private IEnumerable<IrTypeDeclaration> TraitsOf(IrClassType type)
      => type.Lineage.Where(this._traits.Contains).Cast<IrTypeDeclaration>().Concat(type.AllInterfaces);

    /// <summary>The trait that declares a slot, and the slot's method name in it.</summary>
    private (string Trait, string Name) Slot(IrMethod method) {
      var root = method.Root;
      var owner = this._module.Types.FirstOrDefault(type => type is IrClassType classType && classType.Methods.Contains(root) || type is IrInterfaceType interfaceType && interfaceType.Methods.Contains(root));
      return owner is not null && this._slots.TryGetValue(root, out var name) ? (this._types[owner], name) : (((RsPath)this.Refuse("a virtual method outside the module")).Name, "");
    }

    /// <summary>The object of a hierarchy as a reference, for a method of its trait or a function of its class.</summary>
    /// <param name="value">The object.</param>
    /// <param name="generic">Whether the reference goes to a generic parameter, which takes the reference as it is, never through an <c>Rc</c>.</param>
    private RsExpression ObjectRef(IrExpr value, bool generic) {
      var (expression, held) = this.Object(value);
      RsExpression Deref(RsExpression shared) => generic
        ? new RsReference(false, new RsUnary("*", shared)) { Type = value.Type }
        : new RsReference(false, shared) { Type = value.Type };
      return held switch {
        Held.Borrowed or Held.Self => expression,
        Held.Value or Held.Place => Deref(this.Operand(expression, 13)),
        Held.Reference => generic ? new RsReference(false, new RsUnary("*", new RsUnary("*", expression))) { Type = value.Type } : expression,
        Held.OptionalValue => Deref(this.NullReference(expression)),
        Held.OptionalPlace => generic ? new RsReference(false, new RsUnary("*", new RsUnary("*", this.NonNull(expression)))) { Type = value.Type }
          // ply_non_null(&o) would take its type from the parameter, Option<D> for &D, and never look through the Rc (#4165).
          : this.Results ? this.NonNull(expression) : new RsCall(new RsPath("Rc::as_ref"), [this.NonNull(expression)]) { Type = value.Type },
        _ => this.Trap(IrTrap.NullReference)
      };
    }

    /// <summary>A call that the object's class selects the method of: the method of its slot's trait, <c>Trait::m(&amp;*o, ..)</c>.</summary>
    private RsExpression VirtualCall(IrMethodCall call) {
      var (trait, name) = this.Slot(call.Method);
      var arguments = new List<RsExpression> { this.IsRcSlot(call.Method) ? this.ObjectValue(call.Target!, false) : this.ObjectRef(call.Target!, true) };
      var callee = this._module.Functions.FirstOrDefault(function => function.Name == call.Method.Function);
      arguments.AddRange(call.Arguments.Select((argument, index) => argument.Type.IsObject ? this.ObjectArgument(call.Method.Function, index + 1, argument)
        : argument.Type.IsString ? (this.TakesNullString(call.Method.Function, index + 1) ? this.NullableStringValue(argument) : this.StringArgument(argument))
        : argument.Type.IsArray ? this.VirtualArrayArgument(call, callee, index + 1, argument)
        // A shared collection is the Rc of it, handed on as a clone (#2551).
        : argument.Type.IsCollection && this.IsSharedCollection(argument.Type) ? this.SharedCollectionValue(argument)
        : this.Expression(argument)));
      return new RsCall(new RsPath($"{trait}::{name}"), arguments) { Type = call.Type };
    }

    /// <summary>An array a method of a slot takes: a borrow, or the <c>Option</c> of one where the parameter may be null; a whole copy only read is the array itself.</summary>
    private RsExpression VirtualArrayArgument(IrMethodCall call, IrFunction? callee, int index, IrExpr argument) {
      var mutable = callee is not null && this._arrays.TryGetValue(callee.Name, out var facts) && facts.MutableParameters.Contains(index);
      if (callee is null || index >= callee.Parameters.Count || !this._arrayNulls.MayBeNull(callee.Name, callee.Parameters[index]))
        return this.Borrow(mutable ? argument : this.Uncopied(argument, [call.Target!, .. call.Arguments]), mutable);

      // A method that gives no array back keeps no borrow of the argument past the call (#2563).
      return mutable ? this.WrittenNullableArgument(argument) : callee.ReturnType.IsArray ? this.NullableArray(argument, true) : this.LentNullableArray(this.Uncopied(argument, [call.Target!, .. call.Arguments]));
    }

    /// <summary>A field of an object of a trait: through the accessor the trait of the field's class has, <c>Trait::field_f(o)</c>.</summary>
    private RsExpression FieldCell(IrExpr target, IrField field) {
      // The class of the object's lineage that declares the field: two classes may each have a field of one name and type.
      var owner = target.Type.ClassType?.Lineage.FirstOrDefault(type => type.Fields.Any(declared => ReferenceEquals(declared, field)))
        ?? this._classes.FirstOrDefault(type => type.Fields.Contains(field));
      if (owner is null || !this.IsPolymorphic(target.Type))
        return new RsField(this.ObjectReceiver(target), this.FieldName(field));

      return new RsCall(new RsPath($"{this._types[owner]}::{this.Accessor(field)}"), [this.ObjectRef(target, true)]);
    }

    /// <summary>
    /// The name of the accessor of a field in its class's trait: <c>field_key</c> also for a field <c>_key</c>, whose
    /// <c>field__key</c> is no snake case (#2897), unless another field of the class would then have the same accessor.
    /// </summary>
    private string Accessor(IrField field) {
      var name = this.FieldName(field);
      var trimmed = name.TrimStart('_');
      var fields = this._classes.FirstOrDefault(type => type.Fields.Contains(field))?.Fields ?? [field];
      return "field_" + (trimmed.Length > 0 && trimmed != name && fields.All(other => ReferenceEquals(other, field) || this.FieldName(other).TrimStart('_') != trimmed) ? trimmed : name);
    }

    /// <summary><c>value is T</c>: true of a value of a type that is a T where it is not null; otherwise the <c>is_t</c> method.</summary>
    private RsExpression TypeTest(IrExpr value, IrType target) {
      if (value.Type.IsAssignableTo(target) && this.MayBeNull(value))
        return this.Method(this.Object(value).Expression, "is_some", IrType.Bool);

      var method = this.Conversion("is_", target);
      var (expression, held) = this.Object(value);
      return held switch {
        Held.OptionalPlace or Held.OptionalValue => this.Method(this.Method(expression, "as_deref", value.Type), "is_some_and", IrType.Bool, new RsPath($"{ObjectTrait}::{method}")),
        Held.Null => new RsLiteral("false") { Type = IrType.Bool },
        _ => this.Method(this.ObjectReceiver(value), method, IrType.Bool)
      };
    }

    /// <summary>
    /// <c>value as T</c>: a conversion upwards as the value itself; any other the <c>into_t</c> method of
    /// an <c>Rc</c> of it, <c>None</c> where it is no T; <c>(T)value</c> traps instead with <c>InvalidCast</c>,
    /// and keeps a null as it is.
    /// </summary>
    private (RsExpression Expression, Held Held) Conversion(IrExpr value, IrType target, bool trap) {
      if (value.Type.IsAssignableTo(target)) {
        var optional = this.MayBeNull(value);
        return (this.ObjectValue(value, optional, target), optional ? Held.OptionalValue : Held.Value);
      }

      var method = this.Conversion("into_", target);
      var path = new RsPath($"{ObjectTrait}::{method}");
      if (this.MayBeNull(value)) {
        var optional = this.ObjectValue(value, true);
        if (!trap)
          return (this.Method(optional, "and_then", target, path), Held.OptionalValue);

        return (this.HelperCall("ply_cast", target, [optional, path]), Held.OptionalValue);
      }

      var converted = this.Method(this.ObjectValue(value, false), method, target);
      return trap ? (this.Checked(converted, IrTrap.InvalidCast), Held.Value) : (converted, Held.OptionalValue);
    }

    /// <summary>The name of the method of <see cref="ObjectTrait"/> that tests for or converts to a type.</summary>
    private string Conversion(string prefix, IrType target) {
      if (target.Declaration is not { } declaration || !this._types.ContainsKey(declaration))
        return ((RsPath)this.Refuse($"a conversion to {target}")).Name;

      this._converted.Add(declaration);
      return prefix + RustNames.Snake(this._types[declaration], this.Edition);
    }

    /// <summary>
    /// The items of the hierarchies: <see cref="ObjectTrait"/> with a test and a conversion per type a
    /// value is tested for or converted to; a trait per interface - its methods - and per class
    /// something derives from - an accessor per field it declares, its slots, those it implements
    /// calling its function, and its other methods calling theirs; per class with objects of its own a
    /// struct of every field of its lineage, its constructors, and an implementation of every trait it has.
    /// </summary>
    private IEnumerable<RsItem> HierarchyItems() {
      if (this._hierarchy.Count == 0)
        yield break;

      var converted = this._module.Types.Where(this._converted.Contains).ToList();
      var root = converted.Count > 0;
      if (root) {
        var methods = new List<RsItem>();
        foreach (var target in converted) {
          var snake = RustNames.Snake(this._types[target], this.Edition);
          methods.Add(new RsFunction("is_" + snake, "", [new RsParameter("&self", "")], "bool", Abstract));
          methods.Add(new RsFunction("into_" + snake, "", [new RsParameter("self", "Rc<Self>")], $"Option<{this.SharedType(target)}>", Abstract));
        }

        yield return new RsTrait(ObjectTrait, "pub", [], methods);
      }

      foreach (var type in this._module.Types.Where(this._traits.Contains)) {
        this._construct = $"the type '{type.Name}'";
        var name = this._types[type];
        var supertraits = new List<string>();
        if (root)
          supertraits.Add(ObjectTrait);

        var items = new List<RsItem>();
        if (type is IrInterfaceType face) {
          supertraits.AddRange(face.BaseInterfaces.Select(other => this._types[other]));
          foreach (var method in face.Methods)
            items.Add(this.SlotDeclaration(method, null));
        } else {
          var classType = (IrClassType)type;
          if (classType.Base is { IsLibrary: false } parent)
            supertraits.Add(this._types[parent]);
          supertraits.AddRange(classType.Interfaces.Select(other => this._types[other]));
          foreach (var field in classType.Fields)
            items.Add(new RsFunction(this.Accessor(field), "", [new RsParameter("&self", "")], "&" + this.ClassFieldType(field), Abstract));
          foreach (var method in classType.Methods.Where(method => method.IsVirtual && method.Overrides is null))
            items.Add(this.SlotDeclaration(method, method.Dispatch == IrDispatch.Abstract || this.TakesSizedSelf(method.Function) ? null : method.Function));
        }

        yield return new RsTrait(name, "pub", supertraits, items);
      }

      foreach (var type in this._classes.Where(this._hierarchy.Contains).Where(type => !type.IsAbstract)) {
        this._construct = $"the class '{type.Name}'";
        var name = this.StructName(type);
        // A public field is pub, as in Class (#2563).
        var fields = type.AllFields.Select(field => new RsFieldDeclaration(this.FieldName(field), field.Visibility == IrVisibility.Private ? "" : "pub", this.ClassFieldType(field))).ToList();
        yield return new RsStruct(name, "pub", fields) { Attributes = ["derive(Default)"] };
        var makers = this._members.Where(pair => pair.Value.Class == type && pair.Value.Kind == MemberKind.Maker && this._written.ContainsKey(pair.Key))
          .Select(pair => (RsItem)this._written[pair.Key]).ToList();
        if (makers.Count > 0)
          yield return new RsImpl(null, name, makers);

        if (root) {
          var conversions = new List<RsItem>();
          foreach (var target in converted) {
            var snake = RustNames.Snake(this._types[target], this.Edition);
            var isOne = target is IrClassType targetClass ? type.DerivesFrom(targetClass) : type.AllInterfaces.Contains((IrInterfaceType)target);
            conversions.Add(new RsFunction("is_" + snake, "", [new RsParameter("&self", "")], "bool", new RsBlock([], new RsLiteral(isOne ? "true" : "false"))));
            conversions.Add(new RsFunction("into_" + snake, "", [new RsParameter("self", "Rc<Self>")], $"Option<{this.SharedType(target)}>",
              new RsBlock([], isOne ? new RsCall(new RsPath("Some"), [new RsPath("self")]) : new RsPath("None"))));
          }

          yield return new RsImpl(ObjectTrait, name, conversions);
        }

        foreach (var trait in TraitsOf(type).Distinct())
          yield return new RsImpl(this._types[trait], name, [.. this.Implementation(type, trait)]);
      }
    }

    private static readonly RsBlock Abstract = new([], null) { IsDeclaration = true };

    /// <summary>
    /// Whether a function of a class something derives from takes the <c>Rc</c> of a type of its own, <c>&amp;Rc&lt;T&gt;</c>
    /// with <c>T</c> sized: its slot is required of the trait, whose own <c>Self</c> may be no type, and every struct's
    /// implementation calls it with its own <c>Rc</c>.
    /// </summary>
    private bool TakesSizedSelf(string function) => this._rcFree.Contains(function) && this._free.TryGetValue(function, out var owner) && this._traits.Contains(owner);

    /// <summary><c>Rc&lt;dyn Trait&gt;</c> or <c>Rc&lt;Struct&gt;</c>.</summary>
    private string SharedType(IrTypeDeclaration type) => type switch {
      IrClassType classType when !this._traits.Contains(type) => $"Rc<{this.StructName(classType)}>",
      _ => $"Rc<dyn {this._types[type]}>"
    };

    /// <summary>A method of a trait: required, or with a body that calls its function.</summary>
    private RsFunction SlotDeclaration(IrMethod method, string? function) {
      var source = this._module.Functions.FirstOrDefault(candidate => candidate.Name == method.Function);
      var name = this._slots.GetValueOrDefault(method) ?? this.SlotName(method);
      if (source is null)
        return new RsFunction(name, "", [new RsParameter("&self", "")], null, Abstract);

      var (parameters, returns) = this.Signature(source);
      if (this.IsRcSlot(method))
        parameters[0] = new RsParameter("self", "Rc<Self>");
      var body = function is null ? Abstract : new RsBlock([], new RsCall(new RsPath(this._functions[function]), [this.SelfFor(method, function), .. parameters.Skip(1).Select(parameter => (RsExpression)new RsPath(parameter.Name))]));
      return new RsFunction(name, "", parameters, returns, body);
    }

    /// <summary>
    /// The object a method of a trait hands the function it calls: <c>self</c>; of a method that takes the <c>Rc</c>,
    /// <c>&amp;self</c> to a function that takes it too or that takes the struct of a class without a trait, which Rust
    /// derefs to (clippy's <c>explicit_auto_deref</c>, #2897), <c>&amp;*self</c> to one generic over a trait.
    /// </summary>
    private RsExpression SelfFor(IrMethod slot, string? function) {
      if (!this.IsRcSlot(slot))
        return new RsPath("self");

      return function is not null && (this._rcFree.Contains(function) || this._free.TryGetValue(function, out var owner) && !this._traits.Contains(owner))
        ? new RsReference(false, new RsPath("self"))
        : new RsReference(false, new RsUnary("*", new RsPath("self")));
    }

    /// <summary>The parameters and the result of a method of a trait, the object as <c>&amp;self</c>.</summary>
    private (List<RsParameter> Parameters, string? Returns) Signature(IrFunction source) {
      var saved = this._function;
      this._function = source;
      this._arrayFacts = this._arrays.GetValueOrDefault(source.Name) ?? new();
      var parameters = new List<RsParameter> { new("&self", "") };
      parameters.AddRange(source.Parameters.Skip(1).Select((parameter, index) => new RsParameter(RustNames.Snake(parameter.Name, this.Edition), this.ParameterType(source, index + 1))));
      var returns = this.ResultType(source);
      this._function = saved;
      return (parameters, returns);
    }

    /// <summary>The methods of a trait a struct implements: the accessors of the fields, and every slot whose method for the struct is not the trait's own.</summary>
    private IEnumerable<RsItem> Implementation(IrClassType type, IrTypeDeclaration trait) {
      if (trait is IrClassType classType) {
        foreach (var field in classType.Fields)
          yield return new RsFunction(this.Accessor(field), "", [new RsParameter("&self", "")], "&" + this.ClassFieldType(field),
            new RsBlock([], new RsReference(false, new RsField(new RsPath("self"), this.FieldName(field)))));

        foreach (var slot in classType.Methods.Where(method => method.IsVirtual && method.Overrides is null)) {
          var selected = type.Select(slot);
          if (ReferenceEquals(selected, slot) && slot.Dispatch != IrDispatch.Abstract && !this.TakesSizedSelf(slot.Function))
            continue;

          yield return this.Delegate(slot, this._functions[selected.Function], null);
        }

        yield break;
      }

      foreach (var member in ((IrInterfaceType)trait).Methods) {
        if (type.Implementation(member) is not { } implementation) {
          this.Refuse("an interface method without an implementation");
          continue;
        }

        if (implementation.IsVirtual) {
          var (owner, name) = this.Slot(implementation);
          yield return this.Delegate(member, null, $"{owner}::{name}");
        } else {
          yield return this.Delegate(member, this._functions[implementation.Function], null);
        }
      }
    }

    /// <summary>A method of a trait for a struct that calls a function, or the method of another trait.</summary>
    private RsFunction Delegate(IrMethod slot, string? function, string? method) {
      var source = this._module.Functions.First(candidate => candidate.Name == slot.Function);
      var (parameters, returns) = this.Signature(source);
      if (this.IsRcSlot(slot)) {
        if (function is null)
          this.Refuse("an interface method whose implementation takes the Rc of its object");
        parameters[0] = new RsParameter("self", "Rc<Self>");
      }

      var callee = function is null ? null : this._functions.FirstOrDefault(pair => pair.Value == function).Key;
      var arguments = new List<RsExpression> { this.SelfFor(slot, callee) };
      arguments.AddRange(parameters.Skip(1).Select(parameter => (RsExpression)new RsPath(parameter.Name)));
      return new RsFunction(this._slots.GetValueOrDefault(slot.Root) ?? this.SlotName(slot), "", parameters, returns,
        new RsBlock([], new RsCall(new RsPath(function ?? method!), arguments)));
    }

  }

}
