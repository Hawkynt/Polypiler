namespace Polypiler.Core.IR;

/// <summary>
/// A variable of a module: state that every function of the module reads and writes and that keeps
/// its value from one call to the next. Both languages share the smallest semantics of it: the
/// globals of a module instance are initialised once, in the order of <see cref="IrModule.Globals"/>,
/// before any function of the instance runs; every function sees and changes the same value; there
/// is one thread. A global of an array type holds a reference to an array, whose elements may change
/// and which an <see cref="IrGlobalAssign"/> replaces with another (<see cref="IrReplacedGlobals"/>).
/// <para>
/// The initializer is static: constants, operators on them and on globals declared earlier, a new
/// array of such a length, an array of listed values, and calls of functions of the module that are
/// pure - that read and write no global, directly or through the functions they call - and the
/// element and the count of a list a global declared earlier holds (#2377). So it observes
/// no global that is not initialised yet, and the order in which a target language runs the
/// initializers of its module cannot be observed.
/// </para>
/// </summary>
/// <param name="Name">The name, unique among the functions, constants and globals of the module.</param>
/// <param name="Type">A truth value, a number, or an array of numbers.</param>
/// <param name="Initializer">
/// The first value, of <paramref name="Type"/>; <see langword="null"/> for the default value, zero or
/// false, which an array has none of.
/// </param>
public sealed record IrGlobal(string Name, IrType Type, IrExpr? Initializer) {

  /// <summary>Whether every load of the global acquires and every store releases (#2362), as <see cref="IrField.IsVolatile"/>.</summary>
  public bool IsVolatile { get; init; }

  /// <summary>
  /// Whether the source writes the global after its initializer (#2601): a variable, a value it never
  /// writes again, or a constant of the language whose initializer is a number, a truth value or a
  /// string. A target with read-only variables and constants writes it as one, so that no caller can
  /// change it; the IR computes the same either way.
  /// </summary>
  public IrGlobalMutability Mutability { get; init; }

  /// <summary>
  /// Who may name the global where it is a static field of a class (<see cref="IrClassType.StaticFields"/>,
  /// #2601): everybody, the assembly, or the class alone. A global of the module itself is the module's own.
  /// </summary>
  public IrVisibility Visibility { get; init; } = IrVisibility.Public;

  /// <summary>
  /// Whether code outside the module may read the global of the module, as the source exports it (#3783): a target writes it as a member
  /// its language exports, any other global stays the module's own. A static field of a class goes by <see cref="Visibility"/>.
  /// </summary>
  public bool IsPublic { get; init; }

}

/// <summary>Whether a global is written after its initializer (<see cref="IrGlobal.Mutability"/>).</summary>
public enum IrGlobalMutability {

  /// <summary>Any function may write it.</summary>
  Mutable,

  /// <summary>Nothing writes it but its initializer, which it has.</summary>
  ReadOnly,

  /// <summary>Nothing writes it but its initializer, a constant number, truth value or string, which a caller compiled against it may copy.</summary>
  Constant

}

/// <summary>The current value of a global of the module; of an array global, the array it holds.</summary>
/// <param name="Global">The global read.</param>
public sealed record IrGlobalRef(IrGlobal Global) : IrExpr(Global.Type);

/// <summary>An assignment to a global of the module that is no array; the value is evaluated first, then stored.</summary>
/// <param name="Global">The global written.</param>
/// <param name="Value">The value stored, of the global's type.</param>
public sealed record IrGlobalAssign(IrGlobal Global, IrExpr Value) : IrStmt;
