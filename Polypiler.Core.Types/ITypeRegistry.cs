namespace Polypiler.Core.Types;

/// <summary>
/// The port <c>ITypeRegistry</c> of PRD §5.3 (#133): every semantic type by its identity, the families
/// resolved by pattern, the names languages give types, and the conversions that exist between them.
/// A refusal is a <see cref="TypeRegistryException"/> carrying <c>PLY0200</c> to <c>PLY0204</c>.
/// </summary>
public interface ITypeRegistry {

  /// <summary>The descriptor of a spelling, or <see langword="null"/> when it names no type; the spelling is exact.</summary>
  /// <param name="spelling">The canonical spelling.</param>
  /// <returns>The descriptor, or <see langword="null"/>.</returns>
  TypeDescriptor? Resolve(string spelling);

  /// <summary>The descriptor an alias names, or <see langword="null"/> when it names none.</summary>
  /// <param name="ns">The namespace, or <see langword="null"/> to look in every namespace.</param>
  /// <param name="name">The name, exactly as its language spells it.</param>
  /// <returns>The descriptor, or <see langword="null"/>.</returns>
  /// <exception cref="TypeRegistryException"><c>PLY0204</c>: without a namespace, the name aliases different types in different namespaces.</exception>
  TypeDescriptor? ResolveAlias(string? ns, string name);

  /// <summary>Registers a type.</summary>
  /// <param name="descriptor">The descriptor.</param>
  /// <exception cref="TypeRegistryException"><c>PLY0202</c>: the descriptor is invalid; <c>PLY0201</c>: its identity already resolves.</exception>
  void Register(TypeDescriptor descriptor);

  /// <summary>Registers a family that resolves its spellings by pattern.</summary>
  /// <param name="family">The family.</param>
  void RegisterFamily(ITypeFamilyParser family);

  /// <summary>Registers a name of a type in a namespace.</summary>
  /// <param name="ns">The namespace.</param>
  /// <param name="name">The name.</param>
  /// <param name="target">The type it names.</param>
  /// <exception cref="TypeRegistryException"><c>PLY0202</c>: the namespace or the name is malformed; <c>PLY0200</c>: the target resolves to no type; <c>PLY0201</c>: the namespace already has the name.</exception>
  void RegisterAlias(string ns, string name, TypeId target);

  /// <summary>Registers a conversion.</summary>
  /// <param name="contract">The contract.</param>
  /// <exception cref="TypeRegistryException"><c>PLY0200</c>: a type resolves to none; <c>PLY0202</c>: the contract is malformed or its pair already has one.</exception>
  void RegisterConversion(ConversionContract contract);

  /// <summary>The contract of a conversion, or <see langword="null"/> when none is registered.</summary>
  /// <param name="from">The type converted from.</param>
  /// <param name="to">The type converted to.</param>
  /// <returns>The contract, or <see langword="null"/>.</returns>
  ConversionContract? Conversion(TypeId from, TypeId to);

}
