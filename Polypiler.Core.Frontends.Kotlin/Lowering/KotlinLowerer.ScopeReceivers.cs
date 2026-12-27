using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>x.run { … }</c>, <c>x.apply { … }</c> and <c>with(x) { … }</c> over a <c>java.io.File</c> or a
/// <c>StringBuilder</c> (#3760): the receiver evaluated once and held, the lambda inlined with it as its implicit
/// receiver, as the builders of #2835 and #3395 have theirs. In the lambda an unqualified member of the receiver -
/// <c>mkdirs()</c>, <c>name</c>, <c>append(x)</c>, <c>length</c> - and <c>this</c>, <c>this@run</c>, <c>this@apply</c>,
/// <c>this@with</c> name the receiver before a property or a function of the file or a class around it; a variable
/// or a local function still hides it, and an inner receiver that has the member takes it before an outer one.
/// <c>apply</c> gives the receiver, <c>run</c> and <c>with</c> the lambda's result. A receiver of any other type
/// stays refused by name, since the subset would not know which of its members a name in the lambda is.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Scope receivers

  /// <summary>The functions of a file an unqualified call in the lambda of <c>run</c>, <c>apply</c> or <c>with</c> names.</summary>
  private static readonly HashSet<string> _fileReceiverMembers = new(System.StringComparer.Ordinal) {
    "exists", "length", "lastModified", "listFiles", "list", "mkdir", "mkdirs", "delete", "renameTo", "readText", "writeText", "readBytes",
    "writeBytes", "inputStream", "outputStream", "copyTo", "toString", "hashCode"
  };

  /// <summary>The properties of a file an unqualified name in the lambda of <c>run</c>, <c>apply</c> or <c>with</c> names.</summary>
  private static readonly HashSet<string> _fileReceiverProperties = new(System.StringComparer.Ordinal) {
    "path", "name", "parent", "parentFile", "isAbsolute", "absolutePath", "absoluteFile", "isDirectory", "isFile", "isHidden", "extension",
    "nameWithoutExtension"
  };

  /// <summary>The functions every object has: an unqualified call of one goes to the innermost receiver alone.</summary>
  private static bool OfEveryObject(string name) => name is "toString" or "hashCode";

  /// <summary>The functions of a receiver a name in its lambda may call without <c>this.</c>.</summary>
  private static HashSet<string> MembersOf(Builder builder) => builder.Kind switch {
    IrTypeKind.String => _textBuilderMembers,
    IrTypeKind.Object => _fileReceiverMembers,
    _ => _builderMembers
  };

  /// <summary>Whether a name is a function of some receiver, which a call in a receiver's lambda may name without <c>this.</c>.</summary>
  private static bool AnyReceiverMember(string name) => _builderMembers.Contains(name) || _textBuilderMembers.Contains(name) || _fileReceiverMembers.Contains(name);

  /// <summary>
  /// <c>with(x) { … }</c>: the lambda over <c>x</c> as its implicit receiver; <see langword="null"/> where the call is
  /// no such call or a declaration of the file named <c>with</c> takes it.
  /// </summary>
  private IrExpr? WithCall(string name, KCall call) {
    if (name != "with" || LambdaOf(call) is not { } lambda || this.Scope.FindFunction(name) is not null || this._functions.ContainsKey(name))
      return null;

    var others = call.Trailing is null ? call.Arguments.Take(call.Arguments.Count - 1).ToList() : call.Arguments.ToList();
    if (others is not [var receiver] || receiver is KNamedArgument or KSpread or KLambda)
      throw Refuse(KotlinFrontend.Function, call, "with with these arguments is outside the imported subset: it takes a receiver and a lambda");

    return this.ReceiverScope("with", receiver, lambda, call);
  }

  /// <summary>
  /// <c>run</c>, <c>apply</c> or <c>with</c> of <paramref name="receiver"/>: the receiver held in a local the lambda sees as
  /// <c>this</c>, the result the receiver for <c>apply</c>, else the lambda's.
  /// </summary>
  private IrExpr ReceiverScope(string name, KExpression receiver, KLambda lambda, KNode at) {
    if (lambda.Parameters.Count > 0)
      throw Refuse(KotlinFrontend.Function, lambda, $"{name} with a lambda of parameters is outside the imported subset: its lambda sees its receiver as this");

    var value = this.Value(this.Expression(receiver, null));
    var kind = this.IsStringBuilder(value.Type) ? IrTypeKind.String
      : this.IsJavaFile(value.Type) ? IrTypeKind.Object
      : throw Refuse(KotlinFrontend.Function, at, $"{name} of a {Spelled(value.Type)}, whose lambda sees its receiver as this, is outside the imported subset: a File's and a StringBuilder's are in it");

    var held = this.NewLocal("receiver", value.Type);
    this._pending.Add(new IrDeclare(held, value));
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    var hidden = $"{HiddenMark}receiver{++this._hiddenNames}";
    this.Scope.Add(hidden, new Variable(held, false));
    this._builders.Add(new Builder(lambda.Label ?? name, kind, held, hidden));
    IrExpr result;
    try {
      if (name == "apply") {
        this.Inline(lambda, name, [], IrType.Void, statements);
        result = new IrLocalRef(held);
      } else {
        var type = this.InferResult(lambda, [], name);
        var produced = this.Inline(lambda, name, [], type, statements);
        result = produced is null ? Unit : new IrLocalRef(produced);
      }
    } finally {
      this._builders.RemoveAt(this._builders.Count - 1);
    }

    this.Restore(saved, statements);
    return result;
  }

  /// <summary>A property of the innermost file among the receivers, as an unqualified name in its lambda; <see langword="null"/> for any other name.</summary>
  private IrExpr? FileReceiverProperty(KName name) {
    if (!_fileReceiverProperties.Contains(name.Name) || this._builders.LastOrDefault(builder => builder.Kind == IrTypeKind.Object) is not { } file)
      return null;

    return this.JavaFileProperty(new IrLocalRef(this.LocalOf(file)!), new KMember(new KName("this") { At = name.At }, name.Name, false) { At = name.At });
  }

  #endregion

}
