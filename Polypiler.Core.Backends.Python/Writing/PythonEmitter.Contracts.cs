using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Python;

public static partial class PythonEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// Names the members of the interfaces and every method of a class that implements one of them (#3120, #4928). Python
    /// finds a method by its name alone, so the methods one object has through its interfaces have names of their own:
    /// the first overload has the name of the source, the next one that name with a number, <c>get</c> and
    /// <c>get_2</c>. An interface method, the methods that implement it and the methods those override are one slot,
    /// which has one name everywhere.
    /// </summary>
    private void NameContracts(IrModule module) {
      var contracts = module.Types.OfType<IrInterfaceType>().ToList();
      foreach (var property in contracts.SelectMany(contract => contract.Properties))
        this._memberNames[property] = MemberWord(property.Name);

      var parents = new Dictionary<IrMethod, IrMethod>(ReferenceEqualityComparer.Instance);
      IrMethod Slot(IrMethod method) {
        while (parents.TryGetValue(method, out var parent))
          method = parent;

        return method;
      }

      void Join(IrMethod first, IrMethod second) {
        if (Slot(first) is var slot && Slot(second) is var other && !ReferenceEquals(slot, other))
          parents[other] = slot;
      }

      // An interface that declares a method of one it extends again declares no other method.
      foreach (var contract in contracts)
        foreach (var method in CalledByName(contract.Methods))
          foreach (var inherited in CalledByName(contract.Closure.Skip(1).SelectMany(@base => @base.Methods)).Where(inherited => this.HasSignatureOf(inherited, method)))
            Join(inherited, method);

      var classes = module.Types.OfType<IrClassType>().ToList();
      foreach (var method in classes.SelectMany(type => CalledByName(type.Methods))) {
        foreach (var member in method.Implements)
          Join(member, method);

        Join(method.Root, method);
      }

      // What one object has: the slots of its interfaces, and the names of their properties.
      var objects = contracts.Select(contract => contract.Closure).Concat(classes.Select(type => type.AllInterfaces))
        .Select(closure => closure.ToList())
        .Select(closure => (
          Slots: CalledByName(closure.SelectMany(contract => contract.Methods)).Select(Slot).ToHashSet<IrMethod>(ReferenceEqualityComparer.Instance),
          Words: closure.SelectMany(contract => contract.Properties).Select(property => this._memberNames[property]).ToHashSet(StringComparer.Ordinal)))
        .ToList();
      var names = new Dictionary<IrMethod, string>(ReferenceEqualityComparer.Instance);
      foreach (var method in contracts.SelectMany(contract => CalledByName(contract.Methods))) {
        var slot = Slot(method);
        if (!names.TryGetValue(slot, out var name)) {
          var around = objects.Where(@object => @object.Slots.Contains(slot)).ToList();
          name = PythonNaming.Free(MemberWord(method.Name), word => around.Any(@object => @object.Words.Contains(word)));
          names.Add(slot, name);
          foreach (var @object in around)
            @object.Words.Add(name);
        }

        this._memberNames[method] = name;
      }

      foreach (var type in classes) {
        var implementing = CalledByName(type.Methods).Where(method => names.ContainsKey(Slot(method))).ToList();
        foreach (var method in implementing)
          this._memberNames[method] = names[Slot(method)];

        // Two bodies for one slot: another class implements both interface methods with one method.
        foreach (var twice in implementing.Where(method => !method.IsSpecialisation).GroupBy(Slot).Where(group => group.Count() > 1))
          this.Refuse(InexpressibleDescriptor, $"'the implementations of {twice.First().Name} of two interfaces' in the class '{type.Name}', which another class implements with one method, cannot be expressed in Python profile '{profile.Name}'");
      }
    }

    /// <summary>The methods among some that are called by their names, which accessors are not.</summary>
    private static IEnumerable<IrMethod> CalledByName(IEnumerable<IrMethod> methods) => methods.Where(method => method.Kind == IrMethodKind.Method);

    /// <summary>Whether two methods of interfaces have one name and the same parameters after the receiver.</summary>
    private bool HasSignatureOf(IrMethod first, IrMethod second)
      => first.Name == second.Name && this.ParameterTypes(first).SequenceEqual(this.ParameterTypes(second));

    private IEnumerable<IrType> ParameterTypes(IrMethod method) => this._byName[method.Function].Parameters.Skip(1).Select(parameter => parameter.Type);

  }

}
