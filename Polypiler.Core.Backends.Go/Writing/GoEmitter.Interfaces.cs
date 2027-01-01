using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Interfaces (#3628). A value of an interface holds the object as the pointer to its own class, or nil: never the
  // pointer to an embedded struct, which has lost the class, nor a nil pointer, which Go tells from a nil interface.
  // Calls, `==` and type switches are Go's own for that. Go finds the method of a class by its name, so a method has
  // one name in the interface and in every class that implements it.
  private sealed partial class Writer {

    /// <summary>The interfaces of the module.</summary>
    private readonly List<IrInterfaceType> _contracts = [];

    /// <summary>The Go name of every method of an interface, by the function that is its signature.</summary>
    private readonly Dictionary<string, string> _contractMethods = new(StringComparer.Ordinal);

    /// <summary>The Go name of every method of a class that implements one of an interface, by its function; that of the method it overrides for an override.</summary>
    private readonly Dictionary<string, string> _sharedNames = new(StringComparer.Ordinal);

    /// <summary>The function that stands for the slot of a method, by the function of the method.</summary>
    private Dictionary<string, string> _slots = [];

    private void FindContracts(IrModule module) {
      this._contracts.AddRange(module.Types.OfType<IrInterfaceType>());
      this._slots = GoSlots.Of(module);
    }

    /// <summary>
    /// Names the methods of the interfaces, in the interface and in every class that implements them, before a
    /// class names anything else: methods first, then accessors. No other method of an interface some interface
    /// extends together with it has the name, nor another member of a hierarchy with such a class.
    /// </summary>
    private void NameContracts() {
      foreach (var contract in this._contracts)
        this._ownNames[contract] = new(StringComparer.Ordinal);

      var closures = this._contracts.Select(contract => contract.Closure.ToHashSet()).ToList();
      foreach (var contract in this._contracts)
        this._relatedNames[contract] = [.. closures.Where(closure => closure.Contains(contract)).SelectMany(closure => closure).Distinct().Select(other => this._ownNames[other])];

      var implementing = this._classes.SelectMany(type => type.Methods.Where(method => !method.IsStatic && method.Overrides is null).Select(method => (Type: type, Method: method)))
        .ToLookup(member => this._slots[member.Method.Function], StringComparer.Ordinal);
      var slots = this._contracts.SelectMany(contract => contract.Methods.Select(method => (Contract: contract, Method: method))).GroupBy(member => this._slots[member.Method.Function], StringComparer.Ordinal).ToList();
      foreach (var slot in slots.OrderBy(slot => slot.First().Method.Kind != IrMethodKind.Method)) {
        var method = slot.First().Method;
        var members = implementing[slot.Key].ToList();
        List<IrTypeDeclaration> owners = [.. slot.Select(member => member.Contract), .. members.Select(member => member.Type)];
        var taken = owners.SelectMany(owner => this._relatedNames[owner]).ToHashSet<HashSet<string>>(ReferenceEqualityComparer.Instance);
        bool Taken(string name) => taken.Any(names => names.Contains(name));
        var wanted = this.WantedName(method, members.Any(member => IrExceptionClass.IsException(member.Type)));
        var name = GoNaming.Free(method.Kind != IrMethodKind.Method && Taken(wanted) ? wanted.TrimEnd('_') + "Property" : wanted, Taken);
        owners.ForEach(owner => this._ownNames[owner].Add(name));
        foreach (var member in slot)
          this._contractMethods[member.Method.Function] = name;

        foreach (var (type, implementation) in members) {
          this._sharedNames[implementation.Function] = name;
          if (members.Any(other => !ReferenceEquals(other.Method, implementation) && type.DerivesFrom(other.Type)))
            this.Refuse(TypeUnsupportedDescriptor, $"type '{type.Name}' has no Go representation in profile '{profile.Name}': a second method of its hierarchy implements the method '{method.Name}' of an interface");
        }
      }
    }

    /// <summary>The declaration of an interface: the interfaces it extends embedded, then its methods.</summary>
    private GoTypeDecl InterfaceDeclaration(IrInterfaceType type) {
      var methods = type.BaseInterfaces.Select(inherited => new GoField([], Name(this._types[inherited]))).ToList();
      foreach (var method in type.Methods) {
        var function = this._byName[method.Function];
        this.BeginFunction(function);
        methods.Add(new GoField([this._contractMethods[method.Function]], new GoFuncType(this.Parameters(function.Parameters.Skip(1)), this.Results(this.ResultType(function)))));
      }

      return new GoTypeDecl(this._types[type], new GoInterfaceType(methods));
    }

    /// <summary>
    /// A call through an interface, which Go makes itself: a <c>nil</c> one panics as the IR traps. Go evaluates the
    /// arguments first, so where one calls something the receiver is checked in front of them, and the value of a
    /// setter, which the IR evaluates before it checks the receiver, is taken into a variable.
    /// </summary>
    private GoCall InterfaceCall(IrMethodCall call, string name) {
      var signature = this._byName[call.Method.Function];
      var target = this.As(call.Target!, signature.Parameters[0].Type);
      IReadOnlyList<IrExpr> arguments = [.. this.As(call.Arguments, signature, 1)];
      var operands = this.Operands([target, .. arguments]);
      if (!this.IsObject(target) && arguments.Any(this.Calls)) {
        if (call.Method.Kind == IrMethodKind.Setter) {
          operands[0] = operands[0] is GoIdent ? operands[0] : this.Hoist(operands[0], target.Type);
          operands[1] = this.Hoist(operands[1], arguments[0].Type);
        } else {
          // The method of a nil interface is no value: taking it panics as calling it does.
          var type = target.Type.Declaration!;
          operands[0] = this.ReferenceHelper("plyNotNil" + this._types[type], type, type, reference => [new GoAssign([Name("_")], "=", [new GoSelector(reference, name)]), new GoReturn([reference])], operands[0]);
        }
      }

      return new GoCall(new GoSelector(operands[0], name), operands[1..]) { Type = call.Type };
    }

    /// <summary>
    /// An object as a value of an interface: the reference itself where its class is that of the object, the object
    /// its hierarchy gives where another class derives from it; through a function that gives a <c>nil</c> interface
    /// for a <c>nil</c> pointer where the value may be one.
    /// </summary>
    private GoExpr AsInterface(IrExpr value, IrInterfaceType target) {
      var written = this.Expression(value);
      if (value is IrNull || value.Type.ClassType is not { } from)
        return written;

      // An abstract class nothing derives from has no objects, and may lack a method of the interface.
      GoExpr Whole(GoExpr reference) => value is IrNew || !this._bases.Contains(from) ? from.IsAbstract ? Name("nil") : reference
        : new GoTypeAssert(Call(new GoSelector(reference, this._dynamicObjects[RootOf(from)])), Name(this._types[target])) { Type = IrType.Object(target) };
      return this.IsObject(value) ? Whole(written) : this.ReferenceHelper($"ply{this._types[from]}As{this._types[target]}", from, target, reference => [
        new GoIf(null, new GoBinary(reference, "==", Name("nil")), new GoBlock([new GoReturn([Name("nil")])]), null),
        new GoReturn([Whole(reference)])
      ], written);
    }

    /// <summary>
    /// Whether Go's type of an expression as it is written is the interface a variable has, so that <c>:=</c> gives
    /// it that type: not where the interface takes a pointer or an interface that extends it.
    /// </summary>
    private bool IsWrittenAs(IrExpr value, IrType type) => (type.InterfaceType is not null || type.IsVariant || IsRoot(type)) && value.Type == type && value switch {
      IrCast cast => this.IsConverted(cast.Value, type),
      IrAsCast cast => this.IsConverted(cast.Value, type),
      IrBlockValue or IrNull or IrVariantOf => false,
      _ => true
    };

    /// <summary>Whether a function gives the interface a value is cast to: that of another object, or of a pointer that may be <c>nil</c>.</summary>
    private bool IsConverted(IrExpr value, IrType type) => !value.Type.IsAssignableTo(type) || (value.Type.ClassType is not null && !this.IsObject(value));

    /// <summary>A value as an operand from which Go infers the type of the elements of a list, which would be the pointer to a class or an interface that extends that of the elements, or the struct of the member a union is made of (#3015): converted.</summary>
    private GoExpr AsElement(GoExpr written, IrExpr value, IrType element)
      => element.UnionType is { } union && value is IrUnionOf && !IsTaggedStruct(union) ? new GoCall(this.TypeOf(element), [written])
        : (element.InterfaceType is null && !element.IsVariant) || value is IrNull || this.IsWrittenAs(this.As(value, element), element) ? written : this.Conversion(element, written);

    /// <summary>Whether a value may be a record, which is compared by its fields where the IR asks for an equality: of a record class, or of an interface one implements.</summary>
    private bool MayBeRecord(IrType type) => type.ClassType is { IsRecord: true }
      || (type.InterfaceType is { } contract && this._classes.Any(candidate => candidate.IsRecord && candidate.AllInterfaces.Contains(contract)));

  }

}
