using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Polypiler.Core.Types;

/// <summary>
/// The type registry (#133): types registered one by one, families resolved by pattern on demand, the
/// alias namespaces and the conversion contracts. Every member may be called from several threads.
/// <see cref="CreateDefault"/> makes the registry of <c>spec/types/builtin.yaml</c> and
/// <c>spec/types/aliases.yaml</c>.
/// </summary>
public sealed class TypeRegistry : ITypeRegistry {

  private readonly Lock _gate = new();
  private readonly Dictionary<TypeId, TypeDescriptor> _types = [];
  private readonly Dictionary<TypeId, TypeDescriptor> _parsed = [];
  private readonly List<ITypeFamilyParser> _families = [];
  private readonly AliasTable _aliases = new();
  private readonly Dictionary<(TypeId From, TypeId To), ConversionContract> _conversions = [];

  /// <summary>The registry of the built-in types, the integer and the string families, the float formats of <see cref="SoftFloat.FloatFormats"/>, the MX blocks <c>mxfp4&lt;N&gt;</c> and the aliases of <c>spec/types</c>.</summary>
  /// <returns>A new registry, which the caller may extend.</returns>
  public static TypeRegistry CreateDefault() {
    var registry = new TypeRegistry();
    registry.RegisterFamily(IntegerFamily.Instance);
    registry.RegisterFamily(StringFamily.Instance);
    foreach (var descriptor in TypeSpec.Builtins())
      registry.Register(descriptor);
    SoftFloat.FloatFormats.RegisterWith(registry);
    registry.RegisterFamily(ReducedPrecision.MxBlockFamily.Instance);
    foreach (var (ns, name, target) in TypeSpec.Aliases())
      registry.RegisterAlias(ns, name, target);
    return registry;
  }

  /// <summary>The families, in the order they were registered.</summary>
  public IReadOnlyList<ITypeFamilyParser> Families {
    get {
      lock (this._gate)
        return [.. this._families];
    }
  }

  /// <summary>The alias namespaces, in ordinal order.</summary>
  public IReadOnlyList<string> Namespaces {
    get {
      lock (this._gate)
        return [.. this._aliases.Namespaces];
    }
  }

  /// <inheritdoc />
  /// <exception cref="ArgumentNullException"><paramref name="spelling"/> is <see langword="null"/>.</exception>
  public TypeDescriptor? Resolve(string spelling) {
    ArgumentNullException.ThrowIfNull(spelling);
    lock (this._gate)
      return this.Find(new(spelling));
  }

  /// <inheritdoc />
  /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
  public TypeDescriptor? ResolveAlias(string? ns, string name) {
    ArgumentNullException.ThrowIfNull(name);
    lock (this._gate) {
      if (ns is not null)
        return this._aliases.Find(ns, name) is { } target ? this.Find(target) : null;

      var candidates = this._aliases.Candidates(name);
      if (candidates.Select(candidate => candidate.Target).Distinct().Count() > 1)
        throw new TypeRegistryException(TypeDiagnostics.Ambiguous, name, string.Join(", ", candidates.Select(candidate => $"{candidate.Namespace}:{name}")));

      return candidates.Count == 0 ? null : this.Find(candidates[0].Target);
    }
  }

  /// <inheritdoc />
  /// <exception cref="ArgumentNullException"><paramref name="descriptor"/> is <see langword="null"/>.</exception>
  public void Register(TypeDescriptor descriptor) {
    ArgumentNullException.ThrowIfNull(descriptor);
    if (descriptor.Problem() is { } problem)
      throw new TypeRegistryException(TypeDiagnostics.Invalid, descriptor.Id, problem);

    lock (this._gate) {
      if (this.Find(descriptor.Id) is not null)
        throw new TypeRegistryException(TypeDiagnostics.Duplicate, descriptor.Id);
      this._types.Add(descriptor.Id, descriptor);
    }
  }

  /// <inheritdoc />
  /// <exception cref="ArgumentNullException"><paramref name="family"/> is <see langword="null"/>.</exception>
  public void RegisterFamily(ITypeFamilyParser family) {
    ArgumentNullException.ThrowIfNull(family);
    lock (this._gate)
      this._families.Add(family);
  }

  /// <inheritdoc />
  /// <exception cref="ArgumentNullException">The namespace or the name is <see langword="null"/>.</exception>
  public void RegisterAlias(string ns, string name, TypeId target) {
    ArgumentNullException.ThrowIfNull(ns);
    ArgumentNullException.ThrowIfNull(name);
    var alias = $"{ns}:{name}";
    if (!AliasTable.IsNamespace(ns))
      throw new TypeRegistryException(TypeDiagnostics.Invalid, alias, "the namespace is not lower-case ASCII");
    if (!AliasTable.IsName(name))
      throw new TypeRegistryException(TypeDiagnostics.Invalid, alias, "the name is empty, has a ':' or white space at an end");

    lock (this._gate) {
      if (target.Spelling is null || this.Find(target) is null)
        throw new TypeRegistryException(TypeDiagnostics.Unknown, target);
      if (!this._aliases.Add(ns, name, target))
        throw new TypeRegistryException(TypeDiagnostics.Duplicate, alias);
    }
  }

  /// <inheritdoc />
  /// <exception cref="ArgumentNullException"><paramref name="contract"/> is <see langword="null"/>.</exception>
  public void RegisterConversion(ConversionContract contract) {
    ArgumentNullException.ThrowIfNull(contract);
    lock (this._gate) {
      foreach (var type in (ReadOnlySpan<TypeId>)[contract.From, contract.To])
        if (type.Spelling is null || this.Find(type) is null)
          throw new TypeRegistryException(TypeDiagnostics.Unknown, type);

      var problem = contract switch {
        _ when contract.From == contract.To => "a conversion from a type to itself",
        _ when !Enum.IsDefined(contract.Exactness) => $"exactness {(int)contract.Exactness} is not defined",
        _ when string.IsNullOrWhiteSpace(contract.Opcode) => $"the conversion to {contract.To} names no opcode",
        _ when this._conversions.ContainsKey((contract.From, contract.To)) => $"a conversion to {contract.To} is already registered",
        _ => null
      };
      if (problem is not null)
        throw new TypeRegistryException(TypeDiagnostics.Invalid, contract.From, problem);

      this._conversions.Add((contract.From, contract.To), contract);
    }
  }

  /// <inheritdoc />
  public ConversionContract? Conversion(TypeId from, TypeId to) {
    lock (this._gate)
      return this._conversions.GetValueOrDefault((from, to));
  }

  /// <summary>The descriptor of an identity: a registered type, else the first family that parses it; the gate is held.</summary>
  private TypeDescriptor? Find(TypeId id) {
    if (this._types.TryGetValue(id, out var registered) || this._parsed.TryGetValue(id, out registered))
      return registered;

    foreach (var family in this._families)
      if (family.Parse(id.Spelling) is { } parsed && parsed.Id == id && parsed.Problem() is null) {
        this._parsed.Add(id, parsed);
        return parsed;
      }

    return null;
  }

}

/// <summary>What a registry may be asked to make sure of: the lookups that refuse instead of answering <see langword="null"/>.</summary>
public static class TypeRegistryExtensions {

  /// <summary>The descriptor of a spelling.</summary>
  /// <param name="registry">The registry.</param>
  /// <param name="spelling">The canonical spelling.</param>
  /// <returns>The descriptor.</returns>
  /// <exception cref="TypeRegistryException"><c>PLY0200</c>: the spelling names no type.</exception>
  public static TypeDescriptor Require(this ITypeRegistry registry, string spelling) {
    ArgumentNullException.ThrowIfNull(registry);
    return registry.Resolve(spelling) ?? throw new TypeRegistryException(TypeDiagnostics.Unknown, spelling);
  }

  /// <summary>The descriptor an alias names.</summary>
  /// <param name="registry">The registry.</param>
  /// <param name="ns">The namespace, or <see langword="null"/> to look in every namespace.</param>
  /// <param name="name">The name.</param>
  /// <returns>The descriptor.</returns>
  /// <exception cref="TypeRegistryException"><c>PLY0200</c>: the alias names no type; <c>PLY0204</c>: it is ambiguous.</exception>
  public static TypeDescriptor RequireAlias(this ITypeRegistry registry, string? ns, string name) {
    ArgumentNullException.ThrowIfNull(registry);
    return registry.ResolveAlias(ns, name) ?? throw new TypeRegistryException(TypeDiagnostics.Unknown, ns is null ? name : $"{ns}:{name}");
  }

  /// <summary>The contract of a conversion.</summary>
  /// <param name="registry">The registry.</param>
  /// <param name="from">The type converted from.</param>
  /// <param name="to">The type converted to.</param>
  /// <returns>The contract.</returns>
  /// <exception cref="TypeRegistryException"><c>PLY0203</c>: no contract is registered.</exception>
  public static ConversionContract RequireConversion(this ITypeRegistry registry, TypeId from, TypeId to) {
    ArgumentNullException.ThrowIfNull(registry);
    return registry.Conversion(from, to) ?? throw new TypeRegistryException(TypeDiagnostics.NoConversion, from, to);
  }

}
