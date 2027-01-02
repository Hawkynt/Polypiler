using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.JavaScript;

public static partial class JavaScriptEmitter {

  /// <summary>
  /// The names of the methods of a module that are not private (#4905). JavaScript finds a method by its name
  /// alone, on the object and then on the classes above it, so a method, its overrides and the methods of
  /// interfaces they implement - a slot - are written with one name, and two slots an object may be asked for
  /// with two: the second gets a <c>$</c> appended. The slots of the interfaces are named first, then those of the
  /// classes, a base class before the classes derived from it, each in the order of its declarations.
  /// <para>
  /// A method below an unrelated one of its name keeps that name where no call of the module reaches the upper one
  /// on an object of its class: a JavaScript method with other parameters hides the inherited one (#2371).
  /// </para>
  /// </summary>
  private sealed class MethodNames {

    /// <summary>A method with its overrides and the interface methods they implement, and the types that declare them.</summary>
    private sealed class Slot {

      public List<(IrMethod Method, IrTypeDeclaration Owner)> Members { get; } = [];

      public string Name { get; set; } = "";

      /// <summary>The calls of the slot that select by the object: the type of the receiver and, for a call on the receiver of a method, that method.</summary>
      public List<(IrTypeDeclaration Receiver, IrMethod? On, bool Exact)> Calls { get; } = [];

      /// <summary>The classes whose methods call the slot with <c>super</c>.</summary>
      public List<IrClassType> BaseCalls { get; } = [];

    }

    private readonly IrModule _module;
    private readonly List<IrClassType> _classes;
    private readonly IReadOnlyDictionary<IrClassType, HashSet<string>> _written;
    private readonly Dictionary<IrMethod, Slot> _slots = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, List<Slot>> _named = new(StringComparer.Ordinal);
    private bool _called;

    /// <summary>Names the methods.</summary>
    /// <param name="module">The module.</param>
    /// <param name="written">The names of the fields and properties of each class, which are given before.</param>
    public MethodNames(IrModule module, IReadOnlyDictionary<IrClassType, HashSet<string>> written) {
      this._module = module;
      this._written = written;
      this._classes = [.. module.Types.OfType<IrClassType>().OrderBy(type => type.Lineage.Count())];
      foreach (var contract in module.Types.OfType<IrInterfaceType>())
        foreach (var method in contract.Methods.Where(IsNamed))
          this.Add(new Slot(), method, contract);

      var parameters = module.Functions.GroupBy(function => function.Name).ToDictionary(named => named.Key, named => named.First().Parameters.Count, StringComparer.Ordinal);
      // The toString JavaScript itself calls is the one without parameters.
      foreach (var type in this._classes)
        foreach (var method in type.Methods.Where(IsNamed).OrderBy(method => method is { Name: "toString", IsStatic: false } && parameters.GetValueOrDefault(method.Function) == 1 ? 0 : 1)) {
          var related = method.Implements.Append(method.Overrides).OfType<IrMethod>().Select(other => this._slots.GetValueOrDefault(other)).OfType<Slot>().Distinct().ToList();
          var slot = related.FirstOrDefault() ?? new Slot();
          foreach (var other in related.Skip(1))
            foreach (var (member, owner) in other.Members)
              this.Add(slot, member, owner);

          this.Add(slot, method, type);
        }

      foreach (var slot in this._slots.Values.Distinct()) {
        var name = Source(slot);
        while (this._named.GetValueOrDefault(name, []).Any(other => this.Meet(slot, other)) || this.IsWritten(slot, name))
          name += "$";

        slot.Name = name;
        if (!this._named.TryGetValue(name, out var same))
          this._named[name] = same = [];

        same.Add(slot);
      }
    }

    /// <summary>Whether a method of a class is named here: one that is called by its name and is not private, or private and the implementation of an interface's.</summary>
    /// <param name="method">The method.</param>
    public static bool IsNamed(IrMethod method) => method.Kind == IrMethodKind.Method && (method.Visibility != IrVisibility.Private || method.Implements.Count > 0);

    /// <summary>The name a method is written with.</summary>
    /// <param name="method">A method of an interface, or one of a class that is not private.</param>
    public string this[IrMethod method] => this._slots[method].Name;

    private void Add(Slot slot, IrMethod method, IrTypeDeclaration owner) {
      slot.Members.Add((method, owner));
      this._slots[method] = slot;
    }

    /// <summary>The name of the first declaration, with an underscore in front where the slot is protected in every class.</summary>
    private static string Source(Slot slot) {
      var name = slot.Members[0].Method.Name;
      return slot.Members.All(member => member.Method.Visibility == IrVisibility.Protected) ? "_" + name.TrimStart('_') : name;
    }

    /// <summary>Whether two slots cannot share a name: one type declares both, or a call may ask an object that has both for the upper one.</summary>
    private bool Meet(Slot slot, Slot other)
      => slot.Members.Any(member => other.Members.Any(beside => this.Meet(slot, member, other, beside)));

    private bool Meet(Slot slot, (IrMethod Method, IrTypeDeclaration Owner) member, Slot other, (IrMethod Method, IrTypeDeclaration Owner) beside) {
      if (ReferenceEquals(member.Owner, beside.Owner))
        return true;

      if (member.Owner is IrInterfaceType contract && beside.Owner is IrInterfaceType second)
        return contract.Closure.Contains(second) || second.Closure.Contains(contract);

      // A static method is a property of its class, not of the objects, and a class names its own.
      if (member.Method.IsStatic || beside.Method.IsStatic || member.Owner is not IrClassType type || beside.Owner is not IrClassType relative)
        return false;

      return type.DerivesFrom(relative) ? this.Reaches(other, type) : relative.DerivesFrom(type) && this.Reaches(slot, relative);
    }

    /// <summary>
    /// Whether a field or a property has the name: one of a class that declares the slot or of a class above it, which
    /// every object has, or one below on whose objects the slot is called.
    /// </summary>
    private bool IsWritten(Slot slot, string name)
      => slot.Members.Any(member => member.Owner is IrClassType type && (this._written[type].Contains(name) || !member.Method.IsStatic
        && this._classes.Any(other => other != type && this._written[other].Contains(name) && (type.DerivesFrom(other) || other.DerivesFrom(type) && this.Reaches(slot, other)))));

    /// <summary>Whether a call of the module may ask an object of a class, or of one derived from it, for a slot of a class above.</summary>
    private bool Reaches(Slot slot, IrClassType type) {
      if (!this._called)
        this.Calls();

      return slot.BaseCalls.Any(caller => caller != type && caller.DerivesFrom(type))
        || slot.Calls.Any(call => call.Exact ? ((IrClassType)call.Receiver).DerivesFrom(type) : this.MayBe(call.Receiver, type) && !this.IsReplaced(call.On, type));
    }

    /// <summary>Whether a reference of a type may hold an object of a class or of one derived from it.</summary>
    private bool MayBe(IrTypeDeclaration receiver, IrClassType type) => receiver is IrClassType known
      ? type.DerivesFrom(known) || known.DerivesFrom(type)
      : this._classes.Any(other => other.DerivesFrom(type) && other.AllInterfaces.Contains(receiver));

    /// <summary>Whether a method never runs on the objects of a class: one between them overrides it and none of them calls it with <c>super</c>.</summary>
    private bool IsReplaced(IrMethod? method, IrClassType type)
      => method is not null && !ReferenceEquals(type.Select(method), method) && type.OwnerOf(method) is not null
        && !this._slots[method].BaseCalls.Any(caller => caller.DerivesFrom(type) || type.DerivesFrom(caller));

    /// <summary>Notes the calls of every slot, those of lambdas included.</summary>
    private void Calls() {
      this._called = true;
      var owners = this._classes.SelectMany(type => type.Functions.Select(function => (Type: type, Function: function))).ToDictionary(pair => pair.Function, pair => pair.Type, StringComparer.Ordinal);
      foreach (var function in this._module.Functions) {
        var owner = owners.GetValueOrDefault(function.Name);
        var running = owner?.Methods.FirstOrDefault(method => method.Function == function.Name && !method.IsStatic && IsNamed(method));
        foreach (var node in IrTree.Nodes(function.Body)) {
          var (method, target, kind) = node switch {
            IrMethodCall call => (call.Method, call.Target, call.Kind),
            IrBoundMethod bound => (bound.Method, bound.Receiver, bound.Kind),
            _ => ((IrMethod?)null, (IrExpr?)null, IrMethodCallKind.Direct)
          };
          if (method is null || target is null || !this._slots.TryGetValue(method, out var slot))
            continue;

          if (kind == IrMethodCallKind.Base) {
            slot.BaseCalls.Add(owner!);
            continue;
          }

          var on = running is not null && target is IrLocalRef { Local: var local } && function.Parameters[0] == local ? running : null;
          slot.Calls.Add(((IrTypeDeclaration?)target.Type.ClassType ?? target.Type.InterfaceType!, on, target is IrNew));
        }
      }
    }

  }

}
