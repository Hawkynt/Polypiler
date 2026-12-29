using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The module's initializer (#2579): a property of the file, an object or a companion whose initializer
/// is not static - it creates an object, calls a method, reads a field, needs statements before it, or
/// reads such a property - is a global the initializer of the module assigns, in source order, once
/// every static global has its value (<c>IrModule.Initializer</c>, docs/reference/module-state.md).
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The statements of the module's initializer, in source order.</summary>
  private readonly List<IrStmt> _initialization = [];

  /// <summary>The locals the statements of the module's initializer declare.</summary>
  private readonly List<IrLocal> _initializationLocals = [];

  /// <summary>The globals the module's initializer assigns, which a static initializer cannot read.</summary>
  private readonly HashSet<IrGlobal> _initialized = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// Whether a value has to be computed by the module's initializer rather than by a static initializer of its global:
  /// one the IR takes for no static initializer, such as <c>pow</c> or <c>exp</c> (#4226), is too.
  /// </summary>
  private bool NeedsInitializer(IrExpr value)
    => this._pending.Count > 0 || !IrVerifier.IsStaticInitializer(value) || IrTree.Nodes(value).Any(node => node is IrNew or IrMethodCall or IrFieldLoad or IrInvoke
      || node is IrGlobalRef { Global: var global } && this._initialized.Contains(global));

  /// <summary>
  /// The global of a property the module's initializer assigns: the statements before the value and the
  /// assignment join the initializer. An array global holds one array for its whole life, so it is created
  /// by its static initializer with the length of the array the value makes, which the initializer copies
  /// in; any other starts at its default.
  /// </summary>
  private IrGlobal InitializedGlobal(string name, IrType type, IrExpr value, KProperty property, IrVisibility visibility = IrVisibility.Public) {
    var statements = new List<IrStmt>();
    this.Flush(statements);
    IrGlobal global;
    if (type.IsArray) {
      if (value is not IrLocalRef { Local: var array } || statements.OfType<IrDeclare>().FirstOrDefault(declare => declare.Local == array)?.Initializer is not IrNewArray created
        || this.LengthValue(created.Length, statements) is not { } length || created.Type.Element is not { IsNumeric: true })
        throw Refuse(KotlinFrontend.Function, property, $"the initializer of the property '{property.Name}' makes an array whose length is no constant, which the module's initializer cannot copy into its global");

      global = new IrGlobal(name, type, created with { Length = new IrConst(IrType.I32, length) }) { Visibility = visibility };
      statements.Add(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void,
        [value, new IrConst(IrType.I32, 0), new IrGlobalRef(global), new IrConst(IrType.I32, 0), new IrArrayLength(value)])));
    } else {
      global = new IrGlobal(name, type, type.IsString ? new IrStrConst("") : null) { Visibility = visibility };
      statements.Add(new IrGlobalAssign(global, value));
    }

    this._initialization.AddRange(statements);
    this._initializationLocals.AddRange(this._locals);
    this._initialized.Add(global);
    return global;
  }

  /// <summary>The globals of the <c>const val</c>s of the objects and companions, whose value a length of an array may be computed from.</summary>
  private readonly HashSet<IrGlobal> _constantGlobals = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The value of the length of an array computed from constants alone - a number, a <c>const val</c>, a temporary of one, and
  /// <c>+</c>, <c>-</c>, <c>*</c> of them as <c>Int</c> wraps (#2702); <see langword="null"/> for any other.
  /// </summary>
  private int? LengthValue(IrExpr length, List<IrStmt> statements) => length switch {
    IrConst { Type.Kind: IrTypeKind.I32 } constant => (int)constant.Value,
    IrConstRef { Constant: { Type.Kind: IrTypeKind.I32, Values: [var value] } } => (int)value,
    IrGlobalRef { Global: { Initializer: IrConst { Type.Kind: IrTypeKind.I32 } constant } global } when this._constantGlobals.Contains(global) => (int)constant.Value,
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary when this.LengthValue(binary.Left, statements) is { } left && this.LengthValue(binary.Right, statements) is { } right
      => binary.Op switch { IrBinaryOp.Add => unchecked(left + right), IrBinaryOp.Subtract => unchecked(left - right), _ => unchecked(left * right) },
    // The temporary the length was evaluated into once, before the array.
    IrLocalRef { Local: var local } when statements.OfType<IrDeclare>().FirstOrDefault(declare => declare.Local == local)?.Initializer is { } initializer => this.LengthValue(initializer, statements),
    _ => null
  };

  /// <summary>The module's initializer, a private function nothing calls; <see langword="null"/> where no property needs one.</summary>
  private IrFunction? ModuleInitializer()
    => this._initialization.Count == 0 ? null
      : new IrFunction(this.TakeName("kotlin_initialize"), false, IrType.Void, [], [.. this._initializationLocals.Distinct()], new IrBlock(this._initialization));
}
