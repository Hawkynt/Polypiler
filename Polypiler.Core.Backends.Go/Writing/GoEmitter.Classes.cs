using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  /// <summary>The method on the root of a hierarchy that gives the object as a pointer to its own class.</summary>
  private const string DynamicObject = "Object";

  // Classes with more than fields (#2898). A class is a struct held through a pointer that embeds the
  // struct of its base class, so that Go finds the fields and methods of the base class through it. A
  // pointer to the embedded struct has lost the class of its object; the root of a hierarchy, and every
  // class that declares a method some class overrides, therefore holds the object itself in an interface
  // of these methods, `self`, which the function that makes the object sets.
  private sealed partial class Writer {

    /// <summary>What a function of the module is to its class: the body of a method, or of a constructor for <see langword="null"/>.</summary>
    private sealed record ClassMember(IrClassType Class, IrMethod? Method);

    private readonly Dictionary<string, ClassMember> _members = new(StringComparer.Ordinal);

    /// <summary>The classes written here, those of fields alone that nothing derives from left out.</summary>
    private readonly List<IrClassType> _classes = [];

    /// <summary>The classes some class derives from.</summary>
    private readonly HashSet<IrTypeDeclaration> _bases = new(ReferenceEqualityComparer.Instance);

    /// <summary>The Go name of the body of every instance method.</summary>
    private readonly Dictionary<IrMethod, string> _bodies = new(ReferenceEqualityComparer.Instance);

    /// <summary>The Go name of the method that selects the override, by the method that first declares it; none for a method nothing overrides.</summary>
    private readonly Dictionary<IrMethod, string> _dispatchers = new(ReferenceEqualityComparer.Instance);

    /// <summary>The field of a class that holds the object as an interface.</summary>
    private readonly Dictionary<IrClassType, string> _selves = new(ReferenceEqualityComparer.Instance);

    /// <summary>The interface of the methods of a class that are overridden.</summary>
    private readonly Dictionary<IrClassType, string> _selfTypes = new(ReferenceEqualityComparer.Instance);

    /// <summary>The method that gives the object of a hierarchy, by its root.</summary>
    private readonly Dictionary<IrClassType, string> _dynamicObjects = new(ReferenceEqualityComparer.Instance);

    /// <summary>The function that makes an object, by the function of the constructor.</summary>
    private readonly Dictionary<string, string> _makers = new(StringComparer.Ordinal);

    /// <summary>The constructors another constructor begins with.</summary>
    private readonly HashSet<string> _chained = new(StringComparer.Ordinal);

    /// <summary>The generated functions of the package by what they are for and between which types: the conversions to a base or a derived class or an interface and the checks for <c>nil</c>.</summary>
    private readonly Dictionary<(string Wanted, IrTypeDeclaration From, IrTypeDeclaration To), string> _references = [];

    /// <summary>The object of the member being written, which is never <c>nil</c>; <see langword="null"/> in any other function.</summary>
    private IrLocal? _receiver;

    /// <summary>Whether the module compares objects by identity, which Go leaves open for pointers to values without a size.</summary>
    private bool _comparesObjects;

    /// <summary>Whether Go writes a class: one of the module that derives from nothing but such classes and exceptions of the library.</summary>
    private static bool IsClass(IrTypeDeclaration declaration)
      => declaration is IrClassType { IsLibrary: false } type && (type.Base is null || IsLibraryException(type.Base) || IsClass(type.Base));

    /// <summary>The topmost class of the module a class derives from, or itself: what an exception of the library is to it, an <c>error</c>, is no struct to embed.</summary>
    private static IrClassType RootOf(IrClassType type) => type.Lineage.Last(ancestor => !IrExceptionClass.IsLibrary(ancestor));

    /// <summary>The class whose struct a class embeds; <see langword="null"/> for a root.</summary>
    private static IrClassType? EmbeddedBy(IrClassType type) => type.Base is { } @base && !IrExceptionClass.IsLibrary(@base) ? @base : null;

    /// <summary>Whether a class is one of fields alone that nothing derives from, whose fields are all exported.</summary>
    private bool IsBare(IrTypeDeclaration declaration) => IsPlainClass(declaration) && !this._bases.Contains(declaration);

    /// <summary>Finds the classes to write and their members.</summary>
    private void FindClasses(IrModule module) {
      var classes = module.Types.OfType<IrClassType>().Where(IsClass).ToList();
      foreach (var type in classes)
        if (type.Base is { } @base)
          this._bases.Add(@base);

      this._classes.AddRange(classes.Where(type => !this.IsBare(type)));
      foreach (var type in classes)
        foreach (var constructor in type.Constructors)
          this._members[constructor.Function] = new(type, null);

      foreach (var type in this._classes) {
        foreach (var method in type.Methods)
          this._members[method.Function] = new(type, method);
      }

      this.FindContracts(module);
      foreach (var call in module.Functions.Where(function => this._members.ContainsKey(function.Name)).SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCall>())
        if (this._members.TryGetValue(call.Function, out var member) && member.Method is null)
          this._chained.Add(call.Function);

      this._comparesObjects = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node
        is IrReferenceEquals or IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual, Left: { Type.IsObject: true } or { Type.IsUnion: true } });
    }

    /// <summary>
    /// The names of the members. The fields, methods and embedded structs of a class and of those it derives
    /// from share one name space, since a name of a derived class would hide the base's; two classes of one
    /// base class may use a name both (#3025). The methods come first, as they are what a caller names, each
    /// name to the first that wants it before any clash gets a number, and of the methods those that implement
    /// one of an interface (<see cref="NameContracts"/>); the getter or setter of a property
    /// gives way to a method as <c>SetKeyProperty</c> (#3063). An override has the name of the method it
    /// overrides.
    /// </summary>
    private void NameMembers() {
      var hierarchies = this._classes.GroupBy(RootOf, ReferenceEqualityComparer.Instance).Select(group => group.OrderBy(type => type.Lineage.Count()).ToList()).ToList();
      foreach (var hierarchy in hierarchies) {
        // The names of a class itself, the struct it embeds among them.
        foreach (var type in hierarchy)
          this._ownNames[type] = EmbeddedBy(type) is { } @base ? new(StringComparer.Ordinal) { this._types[@base] } : new(StringComparer.Ordinal);

        foreach (var type in hierarchy)
          this._relatedNames[type] = [.. hierarchy.Where(other => type.DerivesFrom(other) || other.DerivesFrom(type)).Select(other => this._ownNames[other])];

        // The method that makes a class an error is Go's, so nothing of the source has its name.
        if (IrExceptionClass.IsException(hierarchy[0]))
          this._ownNames[hierarchy[0]].UnionWith(this._keepsInner ? [ErrorMethod, UnwrapMethod] : [ErrorMethod]);
      }

      this.NameContracts();
      foreach (var hierarchy in hierarchies) {
        var methods = hierarchy.SelectMany(type => type.Methods.Where(method => !method.IsStatic).Select(method => (Class: type, Method: method))).ToList();
        var overridden = methods.Where(member => member.Method.Overrides is not null).Select(member => member.Method.Root).ToHashSet(ReferenceEqualityComparer.Instance);
        // A method of an interface has its name already.
        var named = methods.Where(member => member.Method.Overrides is null && this._sharedNames.ContainsKey(member.Method.Function)).ToDictionary(member => member.Method, member => this._sharedNames[member.Method.Function], ReferenceEqualityComparer.Instance as IEqualityComparer<IrMethod>);
        void NameMethods(bool accessors, Func<string, string> otherwise) {
          var clashing = new List<(IrClassType Class, IrMethod Method)>();
          foreach (var (type, method) in methods.Where(member => member.Method.Overrides is null && !named.ContainsKey(member.Method) && (member.Method.Kind != IrMethodKind.Method) == accessors))
            if (this._relatedNames[type].Any(names => names.Contains(this.WantedName(type, method))))
              clashing.Add((type, method));
            else
              named[method] = this.TakeMember(type, this.WantedName(type, method));

          foreach (var (type, method) in clashing)
            named[method] = this.TakeMember(type, otherwise(this.WantedName(type, method)));
        }

        NameMethods(false, wanted => wanted);
        NameMethods(true, wanted => wanted.TrimEnd('_') + "Property");
        foreach (var (type, method) in methods.Where(member => member.Method.Overrides is null)) {
          var name = named[method];
          if (!overridden.Contains(method) && method.Dispatch != IrDispatch.Abstract) {
            this._bodies[method] = name;
            continue;
          }

          this._dispatchers[method] = name;
          this._bodies[method] = this.TakeMember(type, IsExported(method.Name, method.Visibility) ? GoNaming.Mixed(name, false) : name + "Body");
        }

        foreach (var (_, method) in methods.Where(member => member.Method.Overrides is not null))
          this._bodies[method] = this._bodies[method.Root];

        if (this._bases.Contains(hierarchy[0]))
          this._dynamicObjects[hierarchy[0]] = this.TakeMember(hierarchy[0], DynamicObject);

        foreach (var type in hierarchy) {
          if (type.Methods.Any(this._dispatchers.ContainsKey))
            this._selfTypes[type] = this.Take(GoNaming.Mixed(type.Name, false) + "Methods");

          if (this._selfTypes.ContainsKey(type) || this._dynamicObjects.ContainsKey(type))
            this._selves[type] = this.TakeMember(type, "self");
        }

        if (IrExceptionClass.IsException(hierarchy[0])) {
          this._messages[hierarchy[0]] = this.TakeMember(hierarchy[0], "message");
          if (this._keepsInner)
            this._inners[hierarchy[0]] = this.TakeMember(hierarchy[0], "inner");
        }

        foreach (var type in hierarchy)
          foreach (var field in type.Fields)
            this._fields[field] = this.TakeMember(type, GoNaming.Mixed(field.Name, IsExported(field.Name, field.Visibility)));
      }
    }

    /// <summary>The names the members of a class or an interface itself have.</summary>
    private readonly Dictionary<IrTypeDeclaration, HashSet<string>> _ownNames = new(ReferenceEqualityComparer.Instance);

    /// <summary>The names no other member of a class or an interface may have: its own, those of the classes it derives from and that derive from it, those of the interfaces some interface extends together with it.</summary>
    private readonly Dictionary<IrTypeDeclaration, List<HashSet<string>>> _relatedNames = new(ReferenceEqualityComparer.Instance);

    /// <summary>A name for a member that no member beside it has.</summary>
    private string TakeMember(IrTypeDeclaration type, string wanted) {
      var name = GoNaming.Free(wanted, candidate => this._relatedNames[type].Any(names => names.Contains(candidate)));
      this._ownNames[type].Add(name);
      return name;
    }

    /// <summary>
    /// The name a method has where nothing else wants it: that of the source, of the setter of <c>key</c> <c>SetKey</c>,
    /// with an underscore behind it where Go gives the name a signature (<see cref="GoNaming.IsStandardMethod"/>, #3199).
    /// </summary>
    private string WantedName(IrClassType type, IrMethod method) => this.WantedName(method, IrExceptionClass.IsException(type));

    private string WantedName(IrMethod method, bool isOfException) {
      var exported = IsExported(method.Name, method.Visibility);
      if (method.Kind == IrMethodKind.Setter)
        return (exported ? "Set" : "set") + GoNaming.Mixed(method.Name, true);

      var name = GoNaming.Mixed(method.Name, exported);
      var seeks = this._byName[method.Function].Parameters is [_, { Type: var first }, ..] && first == IrType.I64;
      return GoNaming.IsStandardMethod(name, seeks, isOfException) ? name + "_" : name;
    }

    /// <summary>
    /// The names of the functions that make objects, after the functions of the module have theirs: <c>NewCounter</c> of a
    /// public class and constructor, <c>newCounter</c> of any other one used. An object of a class of fields alone whose
    /// constructor is a struct literal has none.
    /// </summary>
    private void NameMakers(IrModule module) {
      var used = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(module.Globals.Where(global => global.Initializer is not null).SelectMany(global => IrTree.Nodes(global.Initializer!)))
        .OfType<IrNew>().Select(creation => creation.Constructor.Function).ToHashSet(StringComparer.Ordinal);
      foreach (var type in module.Types.OfType<IrClassType>().Where(type => IsClass(type) && !type.IsAbstract))
        foreach (var constructor in type.Constructors) {
          if (this.IsBare(type) && this._byName.TryGetValue(constructor.Function, out var function) && LiteralOf(function) is { } stores) {
            this._literals[constructor.Function] = stores;
            continue;
          }

          var exported = type.Visibility == IrVisibility.Public && constructor.Visibility == IrVisibility.Public;
          if (exported || used.Contains(constructor.Function))
            this._makers[constructor.Function] = this.Take((exported ? "New" : "new") + this._types[type]);
        }
    }

    /// <summary>The declarations of a class: its struct, the interface of its overridden methods, the methods that select an override and the one that gives the object.</summary>
    private IEnumerable<GoDecl> ClassDeclarations(IrClassType type) {
      var name = this._types[type];
      var fields = new List<GoField>();
      if (EmbeddedBy(type) is { } @base)
        fields.Add(new GoField([], Name(this._types[@base])));

      if (this._selves.TryGetValue(type, out var self))
        fields.Add(new GoField([self], Name(this._selfTypes.GetValueOrDefault(type, "any"))));

      if (this._messages.TryGetValue(type, out var message))
        fields.Add(new GoField([message], Name("string")));

      if (this._inners.TryGetValue(type, out var inner))
        fields.Add(new GoField([inner], Name("error")));

      fields.AddRange(type.Fields.Select(field => new GoField([this._fields[field]], this.TypeOf(this.PlaceType(field)))));
      yield return new GoTypeDecl(name, new GoStructType(this.Sized(fields, type)));

      var receiver = GoNaming.Usable(char.ToLowerInvariant(name[0]).ToString());
      GoField Receiver(string spelling) => new([spelling], new GoStar(Name(name)));
      if (message is not null)
        yield return new GoFuncDecl(ErrorMethod, new GoFuncType([], [new GoField([], Name("string"))]), new GoBlock([new GoReturn([new GoSelector(Name(receiver), message)])])) { Receiver = Receiver(receiver) };

      if (inner is not null)
        yield return new GoFuncDecl(UnwrapMethod, new GoFuncType([], [new GoField([], Name("error"))]), new GoBlock([new GoReturn([new GoSelector(Name(receiver), inner)])])) { Receiver = Receiver(receiver) };

      var dispatched = type.Methods.Where(this._dispatchers.ContainsKey).ToList();
      if (dispatched.Count > 0) {
        var methods = new List<GoField>();
        var dispatchers = new List<GoDecl>();
        foreach (var method in dispatched) {
          var function = this._byName[method.Function];
          this.BeginFunction(function);
          var spelling = this.Receiver(function);
          var parameters = this.Parameters(function.Parameters.Skip(1));
          var results = this.Results(this.ResultType(function));
          methods.Add(new GoField([this._bodies[method]], new GoFuncType([.. function.Parameters.Skip(1).Select(parameter => new GoField([], this.TypeOf(this.PlaceType(parameter))))], results)));
          var call = Call(new GoSelector(new GoSelector(Name(spelling), self!), this._bodies[method]), [.. function.Parameters.Skip(1).Select(parameter => (GoExpr)Name(this.LocalName(parameter)))]);
          dispatchers.Add(new GoFuncDecl(this._dispatchers[method], new GoFuncType(parameters, results), new GoBlock([results.Count == 0 ? new GoExprStmt(call) : new GoReturn([call])])) { Receiver = Receiver(spelling) });
        }

        yield return new GoTypeDecl(this._selfTypes[type], new GoInterfaceType(methods)) {
          Leading = new(1, [$"{this._selfTypes[type]} are the methods of {name} that a class embedding it may have its own of."])
        };
        foreach (var dispatcher in dispatchers)
          yield return dispatcher;
      }

      if (this._dynamicObjects.TryGetValue(type, out var dynamic))
        yield return new GoFuncDecl(dynamic, new GoFuncType([], [new GoField([], Name("any"))]), new GoBlock([new GoReturn([new GoSelector(Name(receiver), self!)])])) {
          Receiver = Receiver(receiver),
          Leading = new(1, [$"{dynamic} is the object as the pointer to its own type, for a type switch."])
        };
    }

    /// <summary>The fields of a struct, with one that has no name where objects without any would share an address and the module compares objects.</summary>
    private IReadOnlyList<GoField> Sized(IReadOnlyList<GoField> fields, IrTypeDeclaration declaration) => fields.Count == 0 && declaration is IrClassType && this._comparesObjects ? [new GoField(["_"], Name("byte"))] : fields;

    /// <summary>Names the receiver of a member: the first letter of its type, as Go names receivers, or the name of the type where a local has the letter.</summary>
    private string Receiver(IrFunction function) {
      var type = this._types[function.Parameters[0].Type.Declaration!];
      var locals = function.Parameters.Skip(1).Concat(function.Locals).Select(local => GoNaming.Local(local.Name)).ToHashSet(StringComparer.Ordinal);
      bool Occupied(string candidate) => locals.Contains(candidate) || this.Taken(candidate);
      var letter = char.ToLowerInvariant(type[0]).ToString();
      var name = Occupied(letter) ? GoNaming.Free(GoNaming.Mixed(type, false), Occupied) : letter;
      this._localNames.Add(name);
      this._locals[function.Parameters[0]] = name;
      this._receiver = function.Parameters[0];
      this.FindObjects(function);
      return name;
    }

    /// <summary>
    /// The Go of a member of a class: a method with its receiver; nothing for an abstract one; for a
    /// constructor the function that makes the object with the body in it, or beside a function of the
    /// body where another constructor calls that, or a <c>return</c> would leave it early.
    /// </summary>
    private IEnumerable<GoDecl> MemberDeclarations(IrFunction function, ClassMember member) {
      if (member.Method is { } method) {
        if (method.Dispatch == IrDispatch.Abstract)
          yield break;

        var written = this.Function(function);
        yield return method.IsStatic ? written : WithReceiver(written) with { Name = this._bodies[method] };
        yield break;
      }

      var body = this.Function(function);
      var made = this._makers.TryGetValue(function.Name, out var maker);
      var separate = this._chained.Contains(function.Name) || IrTreeStatements(function.Body).Any(statement => statement is IrReturn && statement != function.Body.Statements[^1]);
      if (separate)
        yield return this.WithoutZeros(member.Class, function, body);

      if (!made)
        yield break;

      var type = Name(this._types[member.Class]);
      var signature = WithReceiver(body).Signature with { Results = [new GoField([], new GoStar(type))] };
      var (taken, elements) = separate ? (0, this.Zeros(member.Class, this.StoredFirst(function))) : this.LiteralOf(member.Class, function, body);
      var created = new GoUnary("&", new GoComposite(type, elements));
      var receiver = Name(this.LocalName(function.Parameters[0]));
      List<GoStmt> setup = [.. member.Class.Lineage.Reverse().Where(this._selves.ContainsKey).Select(ancestor => new GoAssign([new GoSelector(receiver, this._selves[ancestor])], "=", [receiver]))];
      if (separate)
        setup.Add(new GoExprStmt(Call(Name(body.Name), [receiver, .. function.Parameters.Skip(1).Select(parameter => Name(this.LocalName(parameter)))])));
      else
        setup.AddRange(body.Body.Statements.Skip(taken));

      List<GoStmt> statements = setup.Count == 0 ? [new GoReturn([created])] : [new GoAssign([receiver], ":=", [created]), .. setup];
      if (!Terminates(statements))
        statements.Add(new GoReturn([receiver]));

      yield return new GoFuncDecl(maker!, signature, new GoBlock(statements));
    }

    /// <summary>A function whose first parameter becomes its receiver.</summary>
    private static GoFuncDecl WithReceiver(GoFuncDecl function) {
      var first = function.Signature.Parameters[0];
      IReadOnlyList<GoField> rest = [.. first.Names.Count > 1 ? [first with { Names = [.. first.Names.Skip(1)] }] : Array.Empty<GoField>(), .. function.Signature.Parameters.Skip(1)];
      return function with { Signature = function.Signature with { Parameters = rest }, Receiver = new GoField([first.Names[0]], first.FieldType) };
    }

    /// <summary>
    /// A value as a place of a type takes it: converted to the base class where it is of a derived one, or to an
    /// interface, which the IR leaves implicit and Go does not or, for <c>nil</c>, does otherwise; a string as a pointer where the place may hold <c>null</c>.
    /// </summary>
    private IrExpr As(IrExpr value, IrType target) {
      if (value.Type.IsString)
        return target == _nullableString ? this.Nullable(value) : target.IsString ? this.NeverNull(value) : value;

      if (!target.IsObject || value.Type.ClassType is not { } from || ReferenceEquals(from, target.Declaration) || !value.Type.IsAssignableTo(target) || IrExceptionClass.IsLibrary(from))
        return value;

      return value is IrConditional choice ? choice with { Type = target, WhenTrue = this.As(choice.WhenTrue, target), WhenFalse = this.As(choice.WhenFalse, target) }
        : value is IrNull ? new IrNull(target)
        : new IrCast(target, value);
    }

    /// <summary>The arguments of a call as the parameters of the function take them, the first ones left out.</summary>
    private IEnumerable<IrExpr> As(IReadOnlyList<IrExpr> arguments, IrFunction called, int first)
      => arguments.Zip(called.Parameters.Skip(first), (argument, parameter) => parameter.IsReference ? this.Reference(argument, called, parameter) : this.As(argument, this.PlaceType(called.Name, parameter)));

    /// <summary>The nodes of classes; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Classes(IrExpr expression) => expression switch {
      IrNew creation when this._makers.TryGetValue(creation.Constructor.Function, out var maker)
        => new GoCall(Name(maker), this.Operands([.. this.As(creation.Arguments, this._byName[creation.Constructor.Function], 1)])) { Type = creation.Type },
      IrMethodCall call => this.MethodCall(call),
      IrBoundMethod bound => this.BoundMethod(bound),
      _ => this.Casts(expression)
    };

    /// <summary>The locals of the function being written that hold an object wherever they are read.</summary>
    private readonly HashSet<IrLocal> _objects = [];

    /// <summary>
    /// Finds the locals that are never <c>nil</c>: every declaration gives one an object, and so does every
    /// assignment. A local without a declaration, or one an expression assigns, is none.
    /// </summary>
    private void FindObjects(IrFunction function) {
      this._objects.Clear();
      var values = IrTreeStatements(function.Body).SelectMany<IrStmt, (IrLocal Local, IrExpr? Value)>(statement => statement switch {
        IrDeclare { Local.Type.IsObject: true } declaration => [(declaration.Local, declaration.Initializer)],
        IrAssign { Local.Type.IsObject: true } assignment => [(assignment.Local, assignment.Value)],
        _ => []
      }).ToLookup(pair => pair.Local, pair => pair.Value);
      var bound = IrTree.Nodes(function.Body).SelectMany<IrExpr, IrLocal>(node => node is IrBind bind ? [bind.Local] : node is IrLambda lambda ? lambda.Captures : []).ToHashSet();
      this._objects.UnionWith(IrTreeDeclarations(function.Body).Where(local => values.Contains(local) && !bound.Contains(local)));
      while (this._objects.RemoveWhere(local => values[local].Any(value => value is null || !this.IsObject(value))) > 0) { }
    }

    /// <summary>Whether a value of a class is known to be an object: the receiver of a member, a new object, a local that holds nothing else, or a read behind an access or a test that has shown it (#3855).</summary>
    private bool IsObject(IrExpr value) => this._nulls.IsProven(value) || value switch {
      IrLocalRef reference => reference.Local == this._receiver || this._objects.Contains(reference.Local),
      IrNew => true,
      IrCast cast => this.IsObject(cast.Value),
      _ => false
    };

    /// <summary>A reference to an object as one to an interface or to its base class: the address of the embedded struct, through a function that keeps <c>nil</c> where the value may be it.</summary>
    private GoExpr Upcast(IrExpr value, IrTypeDeclaration type) {
      if (type is not IrClassType target)
        return this.AsInterface(value, (IrInterfaceType)type);

      var from = value.Type.ClassType!;
      var written = this.Expression(value);
      if (ReferenceEquals(from, target) || value is IrNull || !IsClass(from) || !this._types.ContainsKey(from))
        return written;

      GoExpr Embedded(GoExpr reference) => new GoUnary("&", new GoSelector(reference, this._types[target])) { Type = IrType.Object(target) };
      if (this.IsObject(value))
        return Embedded(written);

      return this.ReferenceHelper($"ply{this._types[from]}As{this._types[target]}", from, target, reference => [
        new GoIf(null, new GoBinary(reference, "==", Name("nil")), new GoBlock([new GoReturn([Name("nil")])]), null),
        new GoReturn([Embedded(reference)])
      ], written);
    }

    private static IrType ReferenceTo(IrTypeDeclaration type) => type is IrInterfaceType contract ? IrType.Object(contract) : IrType.Object((IrClassType)type);

    /// <summary>A call of a generated function on a reference, which is made the first time it is needed.</summary>
    private GoCall ReferenceHelper(string wanted, IrTypeDeclaration from, IrTypeDeclaration to, Func<GoExpr, IReadOnlyList<GoStmt>> body, GoExpr argument) {
      if (!this._references.TryGetValue((wanted, from, to), out var name)) {
        GoExpr Reference(IrTypeDeclaration type) => type is IrInterfaceType ? Name(this._types[type]) : IsRoot(ReferenceTo(type)) ? Name("any") : IrExceptionClass.IsLibrary((IrClassType)type) ? Name("error") : new GoStar(Name(this._types[type]));
        name = this.TakeHelper(wanted);
        this._references[(wanted, from, to)] = name;
        this._generated.Add(new GoFuncDecl(name, new GoFuncType([new GoField(["o"], Reference(from))], [new GoField([], Reference(to))]), new GoBlock(body(Name("o")))) { IsHelper = true });
      }

      return new GoCall(Name(name), [argument]) { Type = ReferenceTo(to) };
    }

    /// <summary>
    /// A call of a method. A virtual one names the body itself where every object the receiver may be
    /// selects the same body of its type or a base class, and otherwise the method that selects it. A
    /// receiver that may be <c>nil</c> is checked first where the body would not read it, or where
    /// arguments with effects would run before it does.
    /// </summary>
    private GoExpr MethodCall(IrMethodCall call) {
      if (this._contractMethods.TryGetValue(call.Method.Function, out var shared))
        return call.Target!.Type.ClassType?.Implementation(call.Method) is { } method
          ? this.MethodCall(call with { Method = method, Kind = IrMethodCallKind.Virtual })
          : this.InterfaceCall(call, shared);

      if (!this._members.TryGetValue(call.Method.Function, out var member))
        return this.Inexpressible($"call of the method '{call.Method.Name}'");

      var function = this._byName[call.Method.Function];
      if (call.Target is not { } target)
        return new GoCall(Name(this._functions[function.Name]), this.Operands([.. this.As(call.Arguments, function, 0)])) { Type = call.Type };

      IReadOnlyList<IrExpr> arguments = [.. this.As(call.Arguments, function, 1)];
      if (call.Kind == IrMethodCallKind.Base) {
        var embedded = new GoSelector(this.Expression(target), this._types[member.Class]);
        return new GoCall(new GoSelector(embedded, this._bodies[call.Method]), this.Operands([.. arguments])) { Type = call.Type };
      }

      var body = call.Kind == IrMethodCallKind.Virtual ? this.OnlyBody(call.Method, target.Type.ClassType!) : call.Method;
      var name = body is null ? this._dispatchers[call.Method.Root] : this._bodies[body];
      var effects = arguments.Any(this.Calls);
      var operands = this.Operands([target, .. arguments]);
      if (!this.IsObject(target)) {
        var reads = body is null || ReadsReceiverFirst(this._byName[body.Function]);
        // The value of a setter is evaluated before the receiver is checked, as that of a field's store is.
        var setter = call.Method.Kind == IrMethodKind.Setter;
        if (setter && effects && !reads) {
          if (operands[0] is not GoIdent)
            operands[0] = this.Hoist(operands[0], target.Type);

          operands[1] = this.Hoist(operands[1], arguments[0].Type);
        }

        if (!reads || (effects && !setter))
          operands[0] = this.NotNil(operands[0], target.Type.ClassType!);
      }

      return new GoCall(new GoSelector(operands[0], name), operands[1..]) { Type = call.Type };
    }

    /// <summary>A pointer to an object of a class through a function that panics where it is <c>nil</c>.</summary>
    private GoCall NotNil(GoExpr target, IrClassType type)
      => this.ReferenceHelper("plyNotNil" + this._types[type], type, type, reference => [new GoAssign([Name("_")], "=", [new GoStar(reference)]), new GoReturn([reference])], target);

    /// <summary>
    /// A method as a value (#3714): a static one is the function, one of an object Go's method value <c>o.m</c>, which holds
    /// the object it was made of. Go panics for a <c>nil</c> interface where the value is made, as the IR traps, but
    /// for a <c>nil</c> pointer only where the method reads the object: one that may be <c>nil</c> is checked first.
    /// </summary>
    private GoExpr BoundMethod(IrBoundMethod bound) {
      if (bound.Receiver is not { } receiver)
        return this.FunctionValue(bound.Method.Function);

      var method = receiver.Type.ClassType?.Implementation(bound.Method) ?? bound.Method;
      GoExpr Value(GoExpr target, string name) => this.AsFunctionValue(method.Function, new GoSelector(target, name) { Type = bound.Type });
      if (this._contractMethods.TryGetValue(method.Function, out var shared))
        return Value(this.Expression(receiver), shared);

      if (!this._members.ContainsKey(method.Function))
        return this.Inexpressible($"the method '{method.Name}' as a value");

      var type = receiver.Type.ClassType!;
      var body = method.IsVirtual ? this.OnlyBody(method, type) : method;
      var target = this.Expression(receiver);
      return Value(this.IsObject(receiver) ? target : this.NotNil(target, type), body is null ? this._dispatchers[method.Root] : this._bodies[body]);
    }

    /// <summary>The one method every object of a class or a class derived from it selects for a virtual method, where the class has it or inherits it; <see langword="null"/> where there are several.</summary>
    private IrMethod? OnlyBody(IrMethod method, IrClassType type) {
      if (!this._dispatchers.ContainsKey(method.Root))
        return method.Root;

      var selected = this._classes.Where(candidate => !candidate.IsAbstract && candidate.DerivesFrom(type)).Select(candidate => candidate.Select(method)).Distinct(ReferenceEqualityComparer.Instance).Cast<IrMethod>().ToList();
      return selected is [var only] && only.Dispatch != IrDispatch.Abstract && type.Lineage.Any(ancestor => ancestor.Methods.Any(candidate => ReferenceEquals(candidate, only))) ? only : null;
    }

    /// <summary>Whether a method reads or writes a field of its object before it does anything else that can be observed, so that Go panics on a <c>nil</c> one where the IR traps.</summary>
    private bool ReadsReceiverFirst(IrFunction function) => this.ReadsReceiverFirst(function, []);

    /// <summary>The same with the methods followed already: one that comes back to them reads nothing first.</summary>
    private bool ReadsReceiverFirst(IrFunction function, HashSet<string> followed) {
      if (!followed.Add(function.Name))
        return false;

      var self = function.Parameters[0];
      bool IsSelf(IrExpr expression) => expression is IrLocalRef reference && reference.Local == self;
      bool Reads(IrExpr expression) => expression switch {
        IrFieldLoad load => IsSelf(load.Target) || Reads(load.Target),
        IrConditional choice => Reads(choice.Condition),
        IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } binary => Reads(binary.Left),
        IrCoalesce coalesce => Reads(coalesce.Value),
        IrLambda => false,
        _ => IrTree.Operands(expression).Any(Reads)
      };

      // An element of another array could be out of range before the field is read.
      bool Harmless(IrExpr expression) => !this.Calls(expression) && !IrTree.Nodes(expression).Any(node => node is IrArrayLoad { Array: not IrFieldLoad } or IrNewArray or IrIntrinsic or IrBlockValue);

      // The first thing the expression does that can be observed is a call of the same object that reads a field first (#3855).
      bool CallsFirst(IrExpr expression) => expression switch {
        IrMethodCall { Target: { } target } call => IsSelf(target) && call.Arguments.All(Harmless) && this.ReadsReceiverFirst(call, followed),
        IrUnary or IrConvert => CallsFirst(IrTree.Operands(expression)[0]),
        IrConditional choice => CallsFirst(choice.Condition),
        IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } binary => CallsFirst(binary.Left),
        IrBinary binary => CallsFirst(binary.Left) || (Harmless(binary.Left) && CallsFirst(binary.Right)),
        _ => false
      };

      bool First(IrExpr expression) => (Harmless(expression) && Reads(expression)) || CallsFirst(expression);
      return function.Body.Statements.SkipWhile(statement => statement is IrDeclare { Initializer: null or IrConst }).FirstOrDefault() switch {
        IrFieldStore store => (Harmless(store.Value) && (IsSelf(store.Target) || Reads(store.Target) || Reads(store.Value))) || (IsSelf(store.Target) && CallsFirst(store.Value)),
        IrReturn { Value: { } value } => First(value),
        IrDeclare { Initializer: { } value } => First(value),
        IrAssign assignment => First(assignment.Value),
        IrExprStmt { Expression: var value } => First(value),
        IrIf branch => First(branch.Condition),
        IrWhile loop => First(loop.Condition),
        _ => false
      };
    }

    /// <summary>Whether the method a call on the receiver runs reads a field first; one selected by the class of the object is found through the object.</summary>
    private bool ReadsReceiverFirst(IrMethodCall call, HashSet<string> followed) {
      if (call.Kind == IrMethodCallKind.Base || !this._members.ContainsKey(call.Method.Function) || this._contractMethods.ContainsKey(call.Method.Function))
        return false;

      var body = call.Kind == IrMethodCallKind.Virtual ? this.OnlyBody(call.Method, call.Target!.Type.ClassType!) : call.Method;
      return body is null || this.ReadsReceiverFirst(this._byName[body.Function], followed);
    }

  }

}
