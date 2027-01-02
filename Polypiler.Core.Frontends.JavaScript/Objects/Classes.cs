using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>Makes the classes of the IR from the classes of the file, around the lowering of their members.</summary>
internal static class Classes {

  /// <summary>
  /// Gives every class its fields, each of the type every value stored into it has, and its methods,
  /// once the types are known and before any function is lowered; refuses a class the subset does not
  /// have and a field values of two kinds reach.
  /// </summary>
  public static void Declare(IReadOnlyList<ClassModel> classes, TypeInference inference, List<Diagnostic> diagnostics) {
    // A class follows the class it derives from, whose methods its overrides name.
    foreach (var owner in classes.OrderBy(owner => owner.Lineage.Count())) {
      Diagnostic Unsupported(Acornima.Ast.Node node, string what) => inference.Diagnose(node, JavaScriptFrontend.UnsupportedDescriptor, $"'{what}' is not supported yet");
      if (owner.Problem is { } problem)
        diagnostics.Add(Unsupported(owner.Declaration, problem));

      // A derived class without a constructor passes its arguments on to its base class's (#2375).
      if (owner.Constructor is null && owner.Fields.Any(field => field.Start is not null))
        diagnostics.Add(Unsupported(owner.Declaration, "a declared class field in a derived class without a constructor"));

      owner.Ir.Inherit(owner.Base?.Ir, []);

      var fields = new List<IrField>();
      foreach (var field in owner.Fields) {
        var type = field.Variable.Type;
        if (type is { Kind: JsKind.Conflict, IsDynamic: false, IsBigOrNumber: false })
          diagnostics.Add(inference.Diagnose(field.Variable.Evidence ?? field.Variable.Declaration, JavaScriptFrontend.MixedKindsDescriptor, $"'{field.Key}' holds both {type.Kinds.First} and {type.Kinds.Second}"));

        // A view stored into a field is a memory (Stored), so every type a field reaches is one the IR lets a field of a class have.
        var ir = type is { Kind: JsKind.Conflict, IsDynamic: false, IsBigOrNumber: false } ? IrType.F64 : type.Ir ?? IrType.F64;

        // A field derived classes declare accessors over is a virtual property, backed by a private field of a name no key spells (#1402).
        field.Ir = new IrField(ClassModel.IrName(field.Key) + (field.IsVirtual ? "$" : ""), ir, owner.IsValue) { Visibility = field.IsPrivate || field.IsVirtual ? IrVisibility.Private : IrVisibility.Public };
        fields.Add(field.Ir);
        // A field a delete may remove carries whether it did beside it (#3834).
        if (field.Deletable) {
          field.Deleted = new IrField(field.Ir.Name + "$deleted", IrType.Bool, owner.IsValue) { Visibility = IrVisibility.Public };
          fields.Add(field.Deleted);
        }

        // A field of Arrays and typed arrays that Array.isArray tells apart carries the kind of its value beside it (#2792).
        if (inference.Kinds.IsTagged(field)) {
          field.Kind = new IrField(field.Ir.Name + "$isArray", IrType.Bool, owner.IsValue) { Visibility = IrVisibility.Public };
          fields.Add(field.Kind);
        }

        if (field.IsVirtual) {
          field.Getter = new IrMethod(ClassModel.IrName(field.Key), $"{owner.Name}.get_{ClassModel.IrName(field.Key)}", false) { Kind = IrMethodKind.Getter, Dispatch = IrDispatch.Virtual };
          field.Setter = new IrMethod(ClassModel.IrName(field.Key), $"{owner.Name}.set_{ClassModel.IrName(field.Key)}", false) { Kind = IrMethodKind.Setter, Dispatch = IrDispatch.Virtual };
        }
      }

      owner.Ir.Define(fields);
      // Every method of JavaScript is virtual; in the IR one is where a derived class overrides it.
      foreach (var member in owner.Members)
        owner.Methods[member] = new IrMethod(PropertyName(member), member.Name, member.IsStatic) {
          // A static getter is a static method of no parameters, which Class.key calls (#2494).
          Kind = member.IsStatic ? IrMethodKind.Method : member.Member switch { MemberKind.Getter => IrMethodKind.Getter, MemberKind.Setter => IrMethodKind.Setter, _ => IrMethodKind.Method },
          Visibility = member.Key.StartsWith('#') ? IrVisibility.Private : IrVisibility.Public,
          IsSpecialisation = member.Alternatives is not null,
          Dispatch = member.IsStatic ? IrDispatch.Static : member.Overrides is not null || member.OverridesField is not null ? IrDispatch.Override : member.IsOverridden ? IrDispatch.Virtual : IrDispatch.Instance,
          Overrides = member.Overrides is { } replaced ? ClassModel.MethodOf(replaced) : member.OverridesField is { } field ? Accessor(field, member.Member) : null
        };

      // The one specialisation of a class that has no other of its name: the setter of the property is the alternative of the BigInt (#4775).
      foreach (var member in owner.Members.Where(member => member.TakesNumber && inference.ModelOf(member).Parameters[0].Entry.Ir is { IsBigInt: true })) {
        var name = ClassModel.NumberSetterName(member.Key);
        owner.NumberSetters[member] = new IrMethod(name, $"{owner.Name}.{name}", false) { IsSpecialisation = true };
      }

      // An accessor over a field of a base class has the type of the property the field is (#1402).
      foreach (var member in owner.Members.Where(member => member.OverridesField is not null)) {
        var field = member.OverridesField!;
        var model = inference.ModelOf(member);
        var type = member.Member == MemberKind.Getter ? model.ReturnType : model.Parameters[0].Entry.Ir;
        if (type != field.Ir!.Type)
          diagnostics.Add(Unsupported(member.Anchor, $"the accessor {member.Key} of the type {(type is null ? "nothing" : JsType.Spell(type))} over a field of the type {JsType.Spell(field.Ir.Type)}"));
      }

      // The class of a record runs no constructor of its lineage, as a literal runs none (#1388).
      owner.Creator = new IrConstructor(owner.Constructor?.Name ?? $"{owner.Name}.ctor") { SkipsBase = owner.RecordKeys is not null };
    }
  }

  /// <summary>
  /// The constructor of a class that forwards to a native error taking the message, or the message and the cause: it calls
  /// the constructor of its base of that arity, the native error's or the forwarding one of a class between (#3677).
  /// </summary>
  private static IrFunction Forwarding(ClassModel owner, int arity, IrConstructor constructor) {
    var receiver = new IrLocal("this", IrType.Object(owner.Ir));
    List<IrLocal> parameters = [.. new[] { new IrLocal("message", IrType.String), new IrLocal("cause", IrExceptionClass.Reference) }.Take(arity)];
    var @base = owner.Base!;
    var called = @base.IsLibrary ? IrExceptionClass.Constructor(@base.Ir, arity) : @base.CreatorOf(arity);
    var call = new IrCall(called.Function, IrType.Void, [new IrLocalRef(receiver), .. parameters.Select(parameter => new IrLocalRef(parameter))]);
    return new IrFunction(constructor.Function, false, IrType.Void, [receiver, .. parameters], [], new IrBlock([new IrExprStmt(call)]));
  }

  /// <summary>
  /// The name of a member in the IR: its key, but for a getter that hides one of another type (#4158), and the getters that override
  /// it, the key and the class of the hiding getter, a property of its own beside the one whose setter it may still override.
  /// </summary>
  private static string PropertyName(Candidate member)
    => member.Member != MemberKind.Getter ? ClassModel.MethodName(member.Key)
      : member.Hides is not null ? $"{ClassModel.MethodName(member.Key)}${member.Class!.Name}"
      : member.Overrides is { } replaced ? PropertyName(replaced) : ClassModel.MethodName(member.Key);

  /// <summary>The accessor of the virtual property of a field that a getter or a setter of a derived class overrides.</summary>
  private static IrMethod Accessor(ClassField field, MemberKind kind) => kind == MemberKind.Getter ? field.Getter! : field.Setter!;

  /// <summary>
  /// The fields the constructor of the class of a record stores (#1388): the field of each key of the
  /// record, in its order, then every field of the lineage that is no private one and that it lacks.
  /// </summary>
  public static List<ClassField> RecordFields(ClassModel owner)
    => [.. owner.RecordKeys!.Select(key => owner.Field(key)!), .. (owner.Base?.Lineage ?? []).Reverse().SelectMany(type => type.Fields).Where(field => !field.IsPrivate && !owner.RecordKeys!.Contains(field.Key))];

  /// <summary>The method that takes a Number for a setter of a BigInt (#4775), <c>this.k = BigInt(v)</c>: no integer is the RangeError of <c>BigInt</c>, before the setter runs.</summary>
  private static IrFunction NumberSetter(ClassModel owner, Candidate setter, IrMethod method, TypeInference inference) {
    var receiver = new IrLocal("this", IrType.Object(owner.Ir));
    var number = new IrLocal(inference.ModelOf(setter).Parameters[0].Parameter!.Name, IrType.F64);
    var integer = new IrCall(Semantics.JsHelpers.Integer, IrType.F64, [new IrLocalRef(number)]);
    return new IrFunction(method.Function, false, IrType.Void, [receiver, number], [],
      new IrBlock([new IrExprStmt(new IrMethodCall(IrType.Void, owner.Methods[setter], new IrLocalRef(receiver), [new IrConvert(IrType.BigInt, integer, IrConversion.Trap)]))]));
  }

  /// <summary>
  /// Gives every class its members once they are lowered: the constructor - one that does nothing for
  /// a class without one - the methods, the properties of its accessors and its static fields.
  /// </summary>
  /// <returns>The functions of the module that only a class has: the constructors and the methods made here.</returns>
  public static List<IrFunction> Define(IReadOnlyList<ClassModel> classes, TypeInference inference, ISet<string> helpers) {
    var made = new List<IrFunction>();
    foreach (var owner in classes) {
      if (owner.Forwards) {
        // A class over a native error without a constructor down to it hands each arity the file uses on to its base (#3677).
        foreach (var (arity, constructor) in owner.Forwarding.Prepend(new(1, owner.Creator!)))
          made.Add(Forwarding(owner, arity, constructor));
      } else if (owner.Constructor is null) {
        // A class without a constructor takes the parameters of the nearest one it inherits and passes them on (#1369).
        var receiver = new IrLocal("this", IrType.Object(owner.Ir));
        List<IrLocal> parameters = owner.Initial is { } initial ? [.. inference.ModelOf(initial).Parameters.Select(parameter => new IrLocal(parameter.Name, parameter.Parameter!.Type))] : [];
        List<IrStmt> inherited = owner.Base is { } @base ? [new IrExprStmt(new IrCall(@base.Creator!.Function, IrType.Void, [new IrLocalRef(receiver), .. parameters.Select(parameter => new IrLocalRef(parameter))]))] : [];
        // The object that keys are copied into lacks those that may be missing until the copy stores them (#3834).
        if (owner.IsExtension)
          inherited.AddRange(owner.Fields.Where(field => field.Deleted is not null).Select(field => (IrStmt)new IrFieldStore(new IrLocalRef(receiver), field.Deleted!, new IrConst(IrType.Bool, 1))));

        // The class of a record takes the value of each key in the record's order, then of each field it lacks, and stores them (#1388).
        if (owner.RecordKeys is not null) {
          var stored = RecordFields(owner);
          parameters = [.. stored.Select(field => new IrLocal(field.Ir!.Name, field.Ir.Type))];
          inherited = [.. stored.Select((field, index) => (IrStmt)new IrFieldStore(new IrLocalRef(receiver), field.Ir!, new IrLocalRef(parameters[index])))];
          // A key of the lineage the literal lacks is no key of its object; where a delete may remove it, the object says so (#3834).
          inherited.AddRange(stored.Where(field => field.Deleted is not null && !owner.RecordKeys.Contains(field.Key))
            .Select(field => (IrStmt)new IrFieldStore(new IrLocalRef(receiver), field.Deleted!, new IrConst(IrType.Bool, 1))));
        }

        // The class of the members of a frozen object takes the value of every field (#1371), as does that of a typedef (#1409).
        if (owner.IsValue) {
          parameters = [.. owner.Fields.Select(field => new IrLocal(field.Ir!.Name, field.Ir.Type))];
          inherited = [.. owner.Fields.Select((field, index) => (IrStmt)new IrFieldStore(new IrLocalRef(receiver), field.Ir!, new IrLocalRef(parameters[index])))];
        }

        made.Add(new IrFunction(owner.Creator!.Function, false, IrType.Void, [receiver, .. parameters], [], new IrBlock(inherited)));
      }

      foreach (var (setter, method) in owner.NumberSetters) {
        made.Add(NumberSetter(owner, setter, method, inference));
        helpers.Add(Semantics.JsHelpers.Integer);
      }

      var properties = new List<IrProperty>();
      // A getter that hides one of another type is a property of its own; its setter, if any, stays in the inherited one (#4158).
      foreach (var accessors in owner.Members.Where(member => member.Member is MemberKind.Getter or MemberKind.Setter && !member.IsStatic).GroupBy(member => owner.Methods[member].Name)) {
        var getter = accessors.FirstOrDefault(member => member.Member == MemberKind.Getter);
        var setter = accessors.FirstOrDefault(member => member.Member == MemberKind.Setter);
        var type = getter is not null ? inference.ModelOf(getter).ReturnType : inference.ModelOf(setter!).Parameters[0].Parameter!.Type;
        properties.Add(new IrProperty(accessors.Key, type) {
          Getter = getter is null ? null : owner.Methods[getter], Setter = setter is null ? null : owner.Methods[setter],
          Visibility = accessors.First().Key.StartsWith('#') ? IrVisibility.Private : IrVisibility.Public
        });
      }

      // The virtual property of a field derived classes declare accessors over reads and writes the field (#1402).
      var virtuals = owner.Fields.Where(field => field.IsVirtual).ToList();
      foreach (var field in virtuals) {
        var self = new IrLocal("this", IrType.Object(owner.Ir));
        var value = new IrLocal("value", field.Ir!.Type);
        made.Add(new IrFunction(field.Getter!.Function, false, field.Ir.Type, [self], [], new IrBlock([new IrReturn(new IrFieldLoad(new IrLocalRef(self), field.Ir))])));
        made.Add(new IrFunction(field.Setter!.Function, false, IrType.Void, [self, value], [], new IrBlock([new IrFieldStore(new IrLocalRef(self), field.Ir, new IrLocalRef(value))])));
        properties.Add(new IrProperty(ClassModel.IrName(field.Key), field.Ir.Type) { Getter = field.Getter, Setter = field.Setter });
      }

      owner.Ir.DefineMembers([owner.Creator!, .. owner.Forwarding.Values], [.. owner.Members.Select(member => owner.Methods[member]), .. owner.NumberSetters.Values, .. virtuals.SelectMany(field => (IrMethod[])[field.Getter!, field.Setter!])], properties,
        [.. owner.Statics.Values.Select(field => field.Global!)]);
      // An error that names itself has the text node gives it, name: message, as its own (#3703): the text an uncaught error
      // shows where a target makes it the object's text, as C#'s ToString.
      if (owner.Base is { IsLibrary: true } && owner.OwnField("name") is { Ir: { } named }) {
        var self = new IrLocal("this", IrType.Object(owner.Ir));
        var name = new IrFieldLoad(new IrLocalRef(self), named);
        var message = new IrFieldLoad(new IrLocalRef(self), owner.Field("message")!.Ir!);
        IrExpr Empty(IrExpr text) => new IrBinary(IrBinaryOp.Equal, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]), new IrConst(IrType.I32, 0));
        var joined = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [name, new IrStrConst(": ")]), message]);
        var text = $"{owner.Name}$text";
        made.Add(new IrFunction(text, false, IrType.String, [self], [],
          new IrBlock([new IrReturn(new IrConditional(Empty(name), message, new IrConditional(Empty(message), name, joined)))])));
        owner.Ir.DefineValue(null, [], text);
      }
    }

    return made;
  }

}
