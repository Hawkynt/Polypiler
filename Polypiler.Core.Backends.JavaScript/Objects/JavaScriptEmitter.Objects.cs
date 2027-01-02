using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.JavaScript.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.JavaScript;

public static partial class JavaScriptEmitter {

  private sealed partial class Writer {

    /// <summary>The class of every function of the module that is the body of a member.</summary>
    private readonly Dictionary<string, IrClassType> _owners = [];

    /// <summary>The name each field, auto-property and method of a class is written with, by identity.</summary>
    private readonly Dictionary<object, string> _memberNames = new(ReferenceEqualityComparer.Instance);

    /// <summary>The receiver of the member being written, which is <c>this</c>; <see langword="null"/> in a function of the module.</summary>
    private IrLocal? _receiver;

    /// <summary>Whether a class of the module has a private member that is written as a property with a leading underscore.</summary>
    private bool _underscored;

    /// <summary>Whether a private member is written as a property with a leading underscore because code outside its class uses it (#4718).</summary>
    private bool _opened;

    /// <summary>Whether the constructor being written skips its base classes and makes its object in <see cref="Self"/>, as a derived class cannot through <c>this</c> (#1388).</summary>
    private bool _detached;

    /// <summary>Whether a function of the module is the body of a member of a class.</summary>
    /// <summary>The specialisations of one method of the source by the one written last, and the name of the method that stands for them (#2744).</summary>
    private readonly Dictionary<IrMethod, (string Name, List<IrMethod> Specialisations)> _dispatchers = new(ReferenceEqualityComparer.Instance);

    private bool IsMember(IrFunction function) => this._owners.ContainsKey(function.Name) || this._signatures.Contains(function.Name);

    /// <summary>
    /// Takes note of the classes of a module and names their members: a private member is
    /// <c>#name</c> where the level has private names and <c>_name</c> where it has not - the leading
    /// underscores of the source name dropped first. A method that is not private has the name of its slot
    /// (<see cref="MethodNames"/>, #4905), and a private overload gets <c>$k</c> appended.
    /// One that code outside its class uses is <c>_name</c> at every level, as <c>#name</c> is out of
    /// reach there (#4718). One written <c>_name</c> that a base class or a derived class has as well is
    /// <c>_name$Class</c>, as both are properties of one object (#4741).
    /// </summary>
    private void NameClasses(IrModule module) {
      var classes = module.Types.OfType<IrClassType>().ToList();
      foreach (var type in classes)
        foreach (var function in type.Functions)
          this._owners[function] = type;

      var opened = this.Native("#private") ? this.UsedOutside(module) : [];
      var written = classes.ToDictionary(type => type, _ => new HashSet<string>());
      foreach (var type in classes)
        NameMembers(type, null);

      var names = new MethodNames(module, written.ToDictionary(pair => pair.Key, pair => pair.Value.ToHashSet()));
      foreach (var type in classes)
        NameMembers(type, names);

      foreach (var method in module.Types.OfType<IrInterfaceType>().SelectMany(contract => contract.Methods))
        this._memberNames[method] = MethodNames.IsNamed(method) ? names[method] : method.Name;

      foreach (var function in module.Types.OfType<IrInterfaceType>().SelectMany(contract => contract.Functions))
        this._signatures.Add(function);

      // The fields and properties of a class, or what is named after the methods of all classes: its methods and static fields.
      void NameMembers(IrClassType type, MethodNames? names) {
        var taken = written[type];
        string Named(string name, IrVisibility visibility, object? member = null, string? source = null) {
          // A protected member is reached by the classes derived from its own, which a private name would hide from them.
          if (visibility == IrVisibility.Protected)
            return Named("_" + name.TrimStart('_'), IrVisibility.Public);

          if (visibility != IrVisibility.Private)
            return taken.Add(name) ? name : Named(name + "$", IrVisibility.Public);

          if (member is not null && opened.Contains(member)) {
            this._opened = true;
            return Named(Opened(type, name, classes), IrVisibility.Public);
          }

          // A record compares its fields in a helper outside the class, which no private name reaches.
          var hidden = this.Native("#private") && !type.IsRecord ? "#" : "_";
          this._underscored |= hidden == "_";
          if (hidden == "_" && HasNamesake(type, source ?? name, classes))
            return Named($"{Underscored(name)}${type.Name}", IrVisibility.Public);

          var bare = name.TrimStart('_');
          var chosen = hidden + (bare.Length == 0 ? name : bare);
          for (var number = 1; !taken.Add(chosen); ++number)
            chosen = $"{hidden}{name}${number}";

          return chosen;
        }

        if (names is null) {
          foreach (var field in type.Fields)
            this._memberNames[field] = Named(type.PropertyOf(field) is { } property ? property.Name : field.Name, field.Visibility, field);

          foreach (var property in type.Properties.Where(property => property.BackingField is null))
            this._memberNames[property] = Named(property.Name, property.Visibility, property);

          return;
        }

        foreach (var method in type.Methods.Where(MethodNames.IsNamed)) {
          this._memberNames[method] = names[method];
          taken.Add(names[method]);
        }

        foreach (var method in type.Methods.Where(method => method.Kind == IrMethodKind.Method && !MethodNames.IsNamed(method)))
          this._memberNames[method] = Named(method.Name, method.Visibility, method);

        // The specialisations of one method of the source (#2744): the name is a method that tests the
        // parameter they differ in and calls the one of its kind, each of them a name of its own with a $ and its number.
        foreach (var group in type.Methods.Where(method => method is { Kind: IrMethodKind.Method, IsSpecialisation: true }).GroupBy(method => method.Name).Where(group => group.Count() > 1)) {
          var specialisations = group.ToList();
          this._dispatchers[specialisations[^1]] = (this._memberNames[specialisations[0]], specialisations);
          foreach (var specialisation in specialisations)
            this._memberNames[specialisation] = Named($"{specialisation.Name}${specialisations.IndexOf(specialisation) + 1}", specialisation.Visibility, specialisation, specialisation.Name);
        }

        foreach (var global in type.StaticFields) {
          var local = global.Name[(type.Name.Length + 1)..];
          this._globals[global] = $"{this.Name(type.Name)}.{Named(local, IrVisibility.Public)}";
        }
      }
    }

    /// <summary>
    /// The private members - fields, properties with accessors and methods, by identity - that code outside
    /// their class uses, as an inner class uses the instance around the class it stands in (#4718).
    /// </summary>
    private HashSet<object> UsedOutside(IrModule module) {
      var used = new HashSet<object>(ReferenceEqualityComparer.Instance);
      var declaring = new Dictionary<object, IrClassType>(ReferenceEqualityComparer.Instance);
      foreach (var type in module.Types.OfType<IrClassType>()) {
        foreach (var field in type.Fields.Where(field => field.Visibility == IrVisibility.Private))
          declaring[field] = type;

        foreach (var property in type.Properties.Where(property => property.BackingField is null && property.Visibility == IrVisibility.Private))
          declaring[property] = type;

        foreach (var method in type.Methods.Where(method => method.Kind == IrMethodKind.Method && method.Visibility == IrVisibility.Private))
          declaring[method] = type;
      }

      if (declaring.Count == 0)
        return used;

      foreach (var function in module.Functions) {
        var owner = this._owners.GetValueOrDefault(function.Name);
        void Use(object member) {
          if (declaring.TryGetValue(member, out var type) && type != owner)
            used.Add(member);
        }

        // An accessor is written as its property.
        void Call(IrMethod method)
          => Use(method.Kind == IrMethodKind.Method ? method : (object?)this._owners.GetValueOrDefault(method.Function)?.PropertyOf(method) ?? method);

        void Stores(IrBlock block) {
          foreach (var store in IrBodies.Statements(block).OfType<IrFieldStore>())
            Use(store.Field);
        }

        // The nodes of a body hold those of its lambdas and block values, the statements of a block do not.
        Stores(function.Body);
        foreach (var node in IrTree.Nodes(function.Body))
          switch (node) {
            case IrFieldLoad load:
              Use(load.Field);
              break;
            case IrMethodCall call:
              Call(call.Method);
              break;
            case IrBoundMethod bound:
              Call(bound.Method);
              break;
            case IrLambda lambda:
              Stores(lambda.Body);
              break;
            case IrBlockValue value:
              Stores(value.Body);
              break;
          }
      }

      return used;
    }

    /// <summary>
    /// The name of a private member that code outside its class uses: <c>_name</c>, and <c>_name$Class</c>
    /// where a base class or a derived class has a member of that name, as both are properties of one
    /// object, or the class itself one that is not private and keeps its name.
    /// </summary>
    private static string Opened(IrClassType type, string name, List<IrClassType> classes) {
      var opened = Underscored(name);
      return Relatives(type, classes).Any(other => Writes(other, opened, other != type)) ? $"{opened}${type.Name}" : opened;
    }

    /// <summary>
    /// Whether a base class or a derived class of <paramref name="type"/> writes a member with the name <c>_name</c>
    /// of a private member of <paramref name="type"/>, which is then the same property of an object of both (#4741).
    /// </summary>
    private static bool HasNamesake(IrClassType type, string name, List<IrClassType> classes)
      => Relatives(type, classes).Any(other => other != type && Writes(other, Underscored(name), true));

    /// <summary>A name with one underscore in front, whatever number of them the source writes.</summary>
    private static string Underscored(string name) => "_" + (name.TrimStart('_') is { Length: > 0 } bare ? bare : name);

    /// <summary>The class itself, its base classes and the classes derived from it.</summary>
    private static IEnumerable<IrClassType> Relatives(IrClassType type, List<IrClassType> classes)
      => classes.Where(other => other.Lineage.Contains(type) || type.Lineage.Contains(other));

    /// <summary>Whether a class has a member whose property is <paramref name="written"/>; its private members count where <paramref name="privates"/> says so.</summary>
    private static bool Writes(IrClassType type, string written, bool privates) {
      bool Is(string name, IrVisibility visibility)
        => (privates || visibility != IrVisibility.Private) && (visibility is IrVisibility.Private or IrVisibility.Protected ? Underscored(name) : name) == written;
      return type.Fields.Any(field => Is(type.PropertyOf(field)?.Name ?? field.Name, field.Visibility))
        || type.Properties.Any(property => Is(property.Name, property.Visibility))
        || type.Methods.Any(method => method.Kind == IrMethodKind.Method && Is(method.Name, method.Visibility));
    }

    /// <summary>
    /// The body of the method that stands for the specialisations of one method of the source (#2744): it tests the parameter they
    /// differ in with <c>typeof</c> and calls the specialisation of its kind with the parameters of <paramref name="parameters"/>, the
    /// last one where no test holds. Specialisations that differ in more than one parameter, or in one <c>typeof</c> does not tell
    /// apart, are refused, with <see langword="null"/>.
    /// </summary>
    private JsBlock? Dispatcher(IrClassType owner, List<IrMethod> specialisations, IReadOnlyDictionary<string, IrFunction> functions, IReadOnlyList<string> parameters) {
      var typed = specialisations.Select(specialisation => functions[specialisation.Function]).ToList();
      var skipped = specialisations[0].IsStatic ? 0 : 1;
      var differing = Enumerable.Range(skipped, typed[0].Parameters.Count - skipped)
        .Where(index => typed.Select(function => function.Parameters[index].Type).Distinct().Count() > 1).ToList();
      var kinds = differing.Count == 1 ? typed.Select(function => TypeOf(function.Parameters[differing[0]].Type)).ToList() : [];
      if (differing.Count != 1 || kinds.Contains(null) || kinds.Distinct().Count() != kinds.Count) {
        this._problems.Add(InexpressibleDescriptor.At($"'specialisations of the method {specialisations[0].Name} of {owner.Name} that typeof does not tell apart' cannot be expressed in JavaScript profile '{this._profile.LevelName}'"));
        return null;
      }

      var arguments = parameters.Select(parameter => (JsExpression)Id(parameter)).ToList();
      JsStatement Call(IrMethod specialisation) => new JsReturn(new JsCall(new JsMember(new JsThis(), this._memberNames[specialisation]), arguments));
      var tested = Id(parameters[differing[0] - skipped]);
      var body = new List<JsStatement>();
      for (var index = 0; index < specialisations.Count - 1; ++index)
        body.Add(new JsIf(new JsBinary(new JsUnary("typeof", tested), "===", new JsString(kinds[index]!)), Call(specialisations[index]), null));

      body.Add(Call(specialisations[^1]));
      return new JsBlock(body);
    }

    /// <summary>
    /// The method that takes a Number for the setter of a property of a BigInt, <c>set_k_number</c> (#4775): the only specialisation
    /// of its name, as the setter is the other one. <see langword="null"/> where the class has none.
    /// </summary>
    private static IrMethod? NumberSetter(IrClassType type, IrProperty property)
      => property.Setter is null ? null : type.Methods.SingleOrDefault(method => method.IsSpecialisation && method.Name == $"set_{property.Name}_number");

    /// <summary>What <c>typeof</c> gives of every value of a type, or <see langword="null"/> where values of the type differ in it.</summary>
    private static string? TypeOf(IrType type)
      => type.IsString ? "string"
      : type.Kind == IrTypeKind.Bool ? "boolean"
      : type.IsFloat || type.Kind is IrTypeKind.I8 or IrTypeKind.U8 or IrTypeKind.I16 or IrTypeKind.U16 or IrTypeKind.I32 or IrTypeKind.U32 ? "number"
      : type.IsArray || type.IsList || type.IsObject || type.IsView ? "object"
      : null;

    /// <summary>The name of a field, an accessor's property or a method as the class writes it.</summary>
    private string MemberName(IrField field) => this._memberNames[field];

    private string MemberName(IrMethod method, IrClassType? owner)
      => method.Kind == IrMethodKind.Method || owner is null ? this._memberNames[method] : this._memberNames[owner.PropertyOf(method)!];

    /// <summary>
    /// The method of the class a constructor is written as when the class has several:
    /// <c>$init&lt;k&gt;</c>, and <c>$init_&lt;Class&gt;&lt;k&gt;</c> in a hierarchy, where the
    /// method of a derived class would otherwise replace that of its base class.
    /// </summary>
    private string Initializer(IrClassType type, string function)
      => "$init" + (this.InHierarchy(type) ? $"_{type.Name}" : "") + (type.Constructors.Select(constructor => constructor.Function).ToList().IndexOf(function) + 1);

    /// <summary>
    /// The declarations of a class: an ECMAScript 2015 class where the level has classes, otherwise a
    /// constructor function with its methods on its prototype; then the static fields where the level
    /// has none of its own, assigned after the class. Several constructors become methods
    /// <c>$init&lt;k&gt;</c> that the one constructor of JavaScript chooses from by the number of its arguments.
    /// </summary>
    private List<JsStatement> Class(IrClassType type, IrModule module) {
      this._construct = $"the class '{type.Name}'";
      // The record of a shape (#1588) is the plain object a literal of its source makes, every key present, made by a factory.
      if (type.IsShape)
        return [new JsFunctionDeclaration(this.DeclaredName(type.Name), [],
          new JsBlock([new JsReturn(new JsObject([.. type.Fields.Select(field => new JsProperty(this.MemberName(field), this.FieldDefault(field.Type)))]))]))];

      this._class = type;
      var name = this.DeclaredName(type.Name);
      var functions = module.Functions.Where(function => this._owners.GetValueOrDefault(function.Name) == type).ToDictionary(function => function.Name);
      var classes = this.Native("class");
      var fields = classes && this.Native("class fields");
      var statics = classes && this.Native("static fields");
      var accessors = classes && this.Native("class accessor");
      var defaults = fields ? [] : type.Fields.Select(field => (JsStatement)new JsExpressionStatement(new JsAssignment(new JsMember(new JsThis(), this.MemberName(field)), "=", this.FieldDefault(field.Type)))).ToList();

      // The constructor of JavaScript; a derived class of ECMAScript 2015 reaches this only after super(…).
      var parameters = new List<string>();
      var body = new List<JsStatement>(type.Base is not null && classes ? [] : defaults);
      if (type.Constructors.Any(constructor => constructor.SkipsBase) && type.Base is not null) {
        (parameters, body) = this.Detached(type, name, functions, classes);
      } else if (type.Constructors.Count == 0) {
        // A class no constructor of the IR makes - a Kotlin object of functions alone, which derives from nothing - has
        // the constructor of its fields' defaults alone (#4024).
      } else if (type.Constructors.Count == 1) {
        var (written, block) = this.Member(functions[type.Constructors[0].Function], type);
        parameters = written;
        body.AddRange(block.Statements);
        if (type.Base is not null && classes)
          body.InsertRange(1, defaults);
      } else {
        var arities = type.Constructors.Select(constructor => functions[constructor.Function].Parameters.Count - 1).ToList();
        if (arities.Distinct().Count() != arities.Count && this._refused.Add("constructors of one arity"))
          this._problems.Add(InexpressibleDescriptor.At($"'constructors of one arity' of the class '{type.Name}' cannot be expressed in JavaScript profile '{this._profile.LevelName}'"));

        // super(…) stands in the constructor itself, never in a method it calls: each constructor of a derived class is a branch of it.
        var inline = type.Base is not null && classes;
        if (inline && type.Constructors.Any(constructor => this.ChainsWithin(type, functions[constructor.Function])) && this._refused.Add("several constructors of a derived class"))
          this._problems.Add(InexpressibleDescriptor.At($"'several constructors of a derived class' of the class '{type.Name}' cannot be expressed in JavaScript profile '{this._profile.LevelName}'"));

        parameters = [.. Enumerable.Range(0, arities.Max()).Select(index => $"a{index}")];
        JsStatement? choice = null;
        for (var index = type.Constructors.Count - 1; index >= 0; --index) {
          var branch = inline ? this.InlineConstructor(type, functions[type.Constructors[index].Function], parameters, defaults)
            : new JsBlock([new JsExpressionStatement(new JsCall(new JsMember(new JsThis(), this.Initializer(type, type.Constructors[index].Function)), [.. parameters.Take(arities[index]).Select(Id)]))]);
          choice = choice is null ? branch : new JsIf(Infix(new JsMember(Id("arguments"), "length"), "===", Number(arities[index])), branch, choice);
        }

        body.Add(choice!);
      }

      var members = new List<JsClassMember>();
      var after = new List<JsStatement>();
      if (fields)
        members.AddRange(type.Fields.Select(field => new JsClassMember(JsClassMemberKind.Field, this.MemberName(field), false, [], null, this.FieldDefault(field.Type))));

      if (statics)
        members.AddRange(type.StaticFields.Select(global => new JsClassMember(JsClassMemberKind.Field, this._globals[global].Split('.')[1], true, [], null, this.GlobalValue(global))));
      else
        after.AddRange(type.StaticFields.Select(global => (JsStatement)new JsExpressionStatement(new JsAssignment(this.GlobalName(global), "=", this.GlobalValue(global)))));

      members.Add(new JsClassMember(JsClassMemberKind.Constructor, "constructor", false, parameters, new JsBlock(body), null));
      JsExpression Prototype() => new JsMember(Id(name), "prototype");
      if (type.Constructors.Count > 1 && !(type.Base is not null && classes))
        foreach (var constructor in type.Constructors) {
          var (written, block) = this.Member(functions[constructor.Function], type);
          var initializer = this.Initializer(type, constructor.Function);
          if (classes)
            members.Add(new JsClassMember(JsClassMemberKind.Method, initializer, false, written, block, null));
          else
            after.Add(new JsExpressionStatement(new JsAssignment(new JsMember(Prototype(), initializer), "=", new JsFunctionExpression(null, written, block))));
        }

      // A setter tells a Number from a BigInt itself (#4775): what the method beside the property does for a Number stands in front of its body.
      var numbers = type.Properties.Where(property => NumberSetter(type, property) is not null).ToDictionary(property => property, property => NumberSetter(type, property)!);
      foreach (var method in type.Methods.Where(method => method.Kind == IrMethodKind.Method && method.Dispatch != IrDispatch.Abstract && !numbers.ContainsValue(method))) {
        var (written, block) = this.Member(functions[method.Function], type);
        var member = this.MemberName(method, type);
        if (classes)
          members.Add(new JsClassMember(JsClassMemberKind.Method, member, method.IsStatic, written, block, null));
        else
          after.Add(new JsExpressionStatement(new JsAssignment(new JsMember(method.IsStatic ? Id(name) : Prototype(), member), "=", new JsFunctionExpression(null, written, block))));

        if (this._dispatchers.TryGetValue(method, out var dispatched) && this.Dispatcher(type, dispatched.Specialisations, functions, written) is { } dispatcher) {
          if (classes)
            members.Add(new JsClassMember(JsClassMemberKind.Method, dispatched.Name, method.IsStatic, written, dispatcher, null));
          else
            after.Add(new JsExpressionStatement(new JsAssignment(new JsMember(method.IsStatic ? Id(name) : Prototype(), dispatched.Name), "=", new JsFunctionExpression(null, written, dispatcher))));
        }
      }

      foreach (var property in type.Properties.Where(property => property.BackingField is null)) {
        var member = this._memberNames[property];
        var getter = property.Getter is { } read ? this.Member(functions[read.Function], type) : default;
        var setter = property.Setter is { } write ? this.Member(functions[write.Function], type) : default;
        if (numbers.TryGetValue(property, out var number)) {
          var (taken, converting) = this.Member(functions[number.Function], type);
          setter.Body = new JsBlock([new JsIf(new JsBinary(new JsUnary("typeof", Id(taken[0])), "===", new JsString("number")), new JsBlock([.. converting.Statements, new JsReturn(null)]), null), .. setter.Body.Statements]);
        }

        if (accessors) {
          if (property.Getter is not null)
            members.Add(new JsClassMember(JsClassMemberKind.Getter, member, false, [], getter.Body, null));

          if (property.Setter is not null)
            members.Add(new JsClassMember(JsClassMemberKind.Setter, member, false, setter.Parameters, setter.Body, null));

          continue;
        }

        this.Native("Object.defineProperty");
        var descriptor = new List<JsProperty>();
        if (property.Getter is not null)
          descriptor.Add(new JsProperty("get", new JsFunctionExpression(null, [], getter.Body)));

        if (property.Setter is not null)
          descriptor.Add(new JsProperty("set", new JsFunctionExpression(null, setter.Parameters, setter.Body)));

        descriptor.Add(new JsProperty("configurable", new JsBoolean(true)));
        after.Add(new JsExpressionStatement(Invoke("Object.defineProperty", Prototype(), new JsString(member), new JsObject(descriptor) { Multiline = true })));
      }

      JsStatement declaration;
      var baseName = type.Base is { } inherited ? this.ClassName(inherited) : null;
      if (classes) {
        this.Native("extends");
        declaration = new JsClass(name, members) { Base = baseName };
      } else {
        var constructor = members.Single(member => member.Kind == JsClassMemberKind.Constructor);
        declaration = new JsFunctionDeclaration(name, constructor.Parameters, constructor.Body!);
        if (baseName is not null) {
          // The prototype is replaced before the methods are put on it.
          this.Native("extends");
          this.Native("Object.create");
          after.InsertRange(0, [
            new JsExpressionStatement(new JsAssignment(Prototype(), "=", Invoke("Object.create", new JsMember(Id(baseName), "prototype")))),
            new JsExpressionStatement(new JsAssignment(new JsMember(Prototype(), "constructor"), "=", Id(name)))
          ]);
        }
      }

      after.AddRange(this.Markers(type, Prototype()));

      var exported = type.Visibility == IrVisibility.Public && this._profile.Module == JavaScriptModuleFormat.Esm;
      if (type.Visibility == IrVisibility.Public && !exported)
        this._exported.Add(name);

      return [(exported ? new JsExport(declaration) : declaration) with { Leading = new JsTrivia(1, [$"class {name}"]) }, .. after];
    }

    /// <summary>
    /// The constructor of a class whose constructor skips its base classes (#1388): no base constructor
    /// runs, and every field of the lineage first holds its default, as the IR says. A class of ECMAScript
    /// 2015 makes the object from its prototype and returns it - a derived class has no <c>this</c>
    /// before <c>super(…)</c> - a constructor function writes into its <c>this</c>.
    /// </summary>
    private (List<string> Parameters, List<JsStatement> Body) Detached(IrClassType type, string name, Dictionary<string, IrFunction> functions, bool classes) {
      // A private name of a base class is out of reach of the class below it.
      if (type.AllFields.Any(field => this.MemberName(field).StartsWith('#') && !type.Fields.Contains(field)) && this._refused.Add("a constructor that skips a base class with private fields"))
        this._problems.Add(InexpressibleDescriptor.At($"'a constructor that skips a base class with private fields' of the class '{type.Name}' cannot be expressed in JavaScript profile '{this._profile.LevelName}'"));

      JsExpression self = classes ? Id(Self) : new JsThis();
      this._detached = classes;
      var (parameters, block) = this.Member(functions[type.Constructors[0].Function], type);
      this._detached = false;
      var body = new List<JsStatement>();
      if (classes) {
        this.Native("Object.create");
        body.Add(new JsVariableDeclaration(this.Let, [new JsDeclarator(Self, Invoke("Object.create", new JsMember(Id(name), "prototype")))]));
      }

      body.AddRange(type.AllFields.Select(field => (JsStatement)new JsExpressionStatement(new JsAssignment(new JsMember(self, this.MemberName(field)), "=", this.FieldDefault(field.Type)))));
      body.AddRange(block.Statements);
      if (classes)
        body.Add(new JsReturn(Id(Self)));

      return (parameters, body);
    }

    /// <summary>Whether a constructor begins with the call of another constructor of its own class, <c>: this(…)</c>.</summary>
    private bool ChainsWithin(IrClassType type, IrFunction function)
      => function.Body.Statements is [IrExprStmt { Expression: IrCall call }, ..] && this._owners.GetValueOrDefault(call.Function) == type;

    /// <summary>
    /// A constructor of a derived class as a branch of the one constructor of JavaScript: its
    /// parameters taken from the arguments, the call of the base constructor, the fields' defaults, the rest.
    /// </summary>
    private JsBlock InlineConstructor(IrClassType type, IrFunction function, List<string> arguments, List<JsStatement> defaults) {
      var (written, block) = this.Member(function, type);
      var statements = new List<JsStatement>();
      for (var index = 0; index < written.Count; ++index)
        statements.Add(new JsVariableDeclaration(this.Let, [new JsDeclarator(written[index], Id(arguments[index]))]));

      // The base constructor's call, with the name and the cause a library class's call sets after it, comes before the defaults.
      var split = block.Statements.Count > 0 && block.Statements[0] is JsExpressionStatement { Expression: JsCall { Callee: JsIdentifier { Name: "super" } } }
        ? 1 + block.Statements.Skip(1).TakeWhile(statement => statement is JsExpressionStatement { Expression: JsAssignment { Left: JsMember { Target: JsThis, Property: "name" or "cause" } } }).Count()
        : 0;
      statements.AddRange(block.Statements.Take(split));
      statements.AddRange(defaults);
      statements.AddRange(block.Statements.Skip(split));
      return new JsBlock(statements);
    }

    /// <summary>The value a field of a new object has before its constructor runs: zero, false, the default struct, an empty view or <c>null</c> - of a reference, a string and an optional value.</summary>
    private JsExpression FieldDefault(IrType type)
      => type.StructType is { } nested ? this.Default(nested)
        : type.Representation == IrType.Bool ? new JsBoolean(false)
        : type.IsMemory ? this.EmptyView(type)
        : type.IsObject || type.IsArray || type.IsString || type.IsOptional ? new JsNull()
        : this.Zero(type);

    /// <summary>The first value of a static field: its initializer, or the zero of its type.</summary>
    private JsExpression GlobalValue(IrGlobal global) => global.Initializer is { } initializer ? this.Value(initializer) : this.Constant(global.Type, 0).Node;

    /// <summary>The parameters after the receiver and the body of a member's function, in which the receiver is <c>this</c>.</summary>
    private (List<string> Parameters, JsBlock Body) Member(IrFunction function, IrClassType owner) {
      this._receiver = owner.Methods.Any(method => method.Function == function.Name && method.IsStatic) ? null : function.Parameters[0];
      // A member is called from outside like a public function: a struct it is given is the caller's.
      var (parameters, body) = this.Body(function with { IsPublic = true }, this._receiver is null ? 0 : 1);
      this._receiver = null;
      return (parameters, body);
    }

    /// <summary>The expressions of objects.</summary>
    private (JsExpression Node, bool Atomic) Object(IrExpr expression) {
      switch (expression) {
        case IrNew { Type.ClassType.IsShape: true } creation:
          return (new JsCall(Id(this.Name(creation.Type.ClassType!.Name)), []), true);
        case IrNew creation:
          return (new JsNew(Id(this.Name(creation.Type.ClassType!.Name)), [.. creation.Arguments.Select(this.Value)]), true);
        case IrNull:
          return (new JsNull(), true);
        case IrReferenceEquals identity:
          var left = this.Operand(identity.Left);
          return (Infix(left, "===", this.Operand(identity.Right)), false);
        case IrStructEquals equality:
          var helper = this.StructHelper("equals", equality.Left.Type.ClassType!);
          var first = this.Text(equality.Left);
          return (Invoke(helper, first, this.Text(equality.Right)), true);
        case IrFieldLoad load:
          return (new JsMember(this.Operand(load.Target), this.MemberName(load.Field)), true);
        default:
          var call = (IrMethodCall)expression;
          var owner = this._owners.GetValueOrDefault(call.Method.Function);
          if (call.Kind == IrMethodCallKind.Base && call.Method.Kind == IrMethodKind.Method)
            return (this.BaseCall(call, owner!), true);

          var target = call.Target is null ? Id(this.Name(owner!.Name)) : this.Operand(call.Target);
          var member = new JsMember(target, this.MemberName(call.Method, owner));
          return call.Method.Kind switch {
            IrMethodKind.Getter => (member, true),
            IrMethodKind.Setter => (new JsAssignment(member, "=", this.Value(call.Arguments[0])), false),
            _ => (new JsCall(member, [.. call.Arguments.Select(this.Value)]), true)
          };
      }
    }

    /// <summary>
    /// A call of a constructor's function from another constructor: the method <c>$init&lt;k&gt;</c> on
    /// <c>this</c>; of a constructor of the base class, <c>super(…)</c>, or <c>Base.call(this, …)</c>
    /// where the level has no classes.
    /// </summary>
    private JsCall Chained(IrCall call) {
      var owner = this._owners[call.Function];
      var arguments = call.Arguments.Skip(1).Select(this.Value).ToList();
      if (owner != this._class && this.Native("class"))
        return new JsCall(Id("super"), arguments);

      if (owner != this._class) {
        this.Native(".call");
        return new JsCall(new JsMember(Id(this.Name(owner.Name)), "call"), [new JsThis(), .. arguments]);
      }

      return new JsCall(new JsMember(new JsThis(), this.Initializer(owner, call.Function)), arguments);
    }

    /// <summary>
    /// The equality of a record class as a helper of the module: the same object or both <c>null</c>,
    /// or two objects whose fields are equal.
    /// </summary>
    private JsFunctionDeclaration RecordEquals(string name, IrClassType type) {
      var compared = type.Fields.Select(field => this.FieldEquals(field, this.MemberName(field))).ToList();
      JsExpression both = Infix(Infix(Id("a"), "!==", new JsNull()), "&&", Infix(Id("b"), "!==", new JsNull()));
      foreach (var field in compared)
        both = Infix(both, "&&", field);

      return new JsFunctionDeclaration(name, ["a", "b"], new JsBlock([new JsReturn(Infix(Infix(Id("a"), "===", Id("b")), "||", both))]));
    }

  }

}
