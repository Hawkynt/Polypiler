using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The receiver of <c>run</c>, <c>apply</c>, <c>with</c> or a lambda with a receiver that is none of the types
/// <see cref="ReceiverScope"/> has tables of its own for (#3145): an instance of a class of the program, a text, a number, a
/// collection, a <c>MessageDigest</c>. It stands among the receivers of <see cref="_builders"/>, so that each name is asked
/// of the innermost first. A name the receiver has is its member, <c>this.name</c>: one the subset lacks, or a function
/// whose arguments do not fit, is refused there and never taken for one of a receiver further out, a class or the file.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Receivers of any type

  /// <summary>The functions and properties of a <c>java.security.MessageDigest</c> of JDK 27.</summary>
  private static readonly Dictionary<string, (int Least, int Most)> _digestFunctions = Counts(
    "clone:0 digest:0-3 getAlgorithm:0 getDigestLength:0 getProvider:0 reset:0 update:1-3"
  );

  private static readonly string[] _digestProperties = ["algorithm", "digestLength", "provider"];

  /// <summary>The functions <c>kotlin.ranges</c> and <c>Comparable</c> give a value of a class that compares.</summary>
  private static readonly Dictionary<string, (int Least, int Most)> _comparableFunctions = Counts("coerceAtLeast:1 coerceAtMost:1 coerceIn:1-2 compareTo:1 rangeTo:1 rangeUntil:1");

  private static readonly HashSet<string> _enumProperties = new(StringComparer.Ordinal) { "name", "ordinal", "declaringClass" };

  /// <summary>
  /// The receivers a name may be a member of, the innermost last. A receiver is held under a hidden name of the scope its
  /// lambda stands in, so a function of its own lowered meanwhile, such as one of an object expression, sees none of them.
  /// </summary>
  private List<Builder> Receivers => [.. this._builders.Where(builder => builder.Hidden.Length == 0 || this.Scope.Find(builder.Hidden) is not null)];

  /// <summary>Whether everything Kotlin gives a receiver is known, so that a name it does not have may be another's.</summary>
  private bool KnowsReceiver(IrLocal receiver) => this.KnowsMembers(receiver) || this.IsMessageDigest(receiver.Type) || this.IsChar(new IrLocalRef(receiver));

  /// <summary>The kind a receiver has among those of <see cref="_builders"/>: of a type with tables of its own, else any.</summary>
  private IrTypeKind ReceiverKind(IrType type) => this.IsStringBuilder(type) ? IrTypeKind.String
    : this.IsJavaFile(type) || this.IsJavaProperties(type) || this.IsByteBuffer(type) ? IrTypeKind.Object
    : Builder.Any;

  /// <summary>The functions the library gives a receiver of any type beside those of every value.</summary>
  private IEnumerable<Dictionary<string, (int Least, int Most)>> LibraryFunctions(IrLocal receiver) {
    if (this.IsMessageDigest(receiver.Type))
      return [_digestFunctions];

    if (this.ContainerOf(receiver.Type) is { } container)
      return container.Enum is not null || container.Supers.Any(super => super.Compared is not null) ? [_comparableFunctions] : [];

    return this.LibraryNames(receiver) is { } names ? [names.Functions] : [];
  }

  /// <summary>Whether a receiver of any type has a property of a name: a member, an extension of the program or one of the library.</summary>
  private bool HasProperty(Builder builder, string name) {
    var receiver = builder.Collection!;
    if (this.ExtensionsOf(this._extensionProperties, receiver.Type, name) is not null)
      return true;

    if (this.IsMessageDigest(receiver.Type))
      return _digestProperties.Contains(name);

    return this.ContainerOf(receiver.Type) is { } container
      ? MemberOf(container, name) is not null || container.Enum is not null && _enumProperties.Contains(name)
      : this.LibraryNames(receiver)?.Properties.Contains(name) == true;
  }

  /// <summary>Whether a receiver of any type has a function of a name that takes as many arguments as a call gives, or a property that may be called.</summary>
  private bool HasFunction(Builder builder, string name, KCall call) {
    var receiver = builder.Collection!;
    var count = call.Arguments.Count + (call.Trailing is null ? 0 : 1);
    bool Takes(Signature signature) => count <= signature.Parameters.Count && count >= signature.Defaults.Count(initial => initial is null)
      || signature.Declaration.Parameters.Any(parameter => parameter.Vararg);

    if (this.LibraryFunctions(receiver).Append(_anyFunctions).Any(table => table.TryGetValue(name, out var takes) && count >= takes.Least && count <= takes.Most))
      return true;

    if (this.ExtensionsOf(this._extensions, receiver.Type, name)?.Any(Takes) == true)
      return true;

    return this.ContainerOf(receiver.Type) is { } container && !this._libraryClasses.Contains(container)
      && (this.MethodsOf(container, name)?.Any(Takes) == true
        || container.Supers.Any(super => super.Generics.TryGetValue(name, out var generic) && generic.Instance && generic.Function.Parameters.Count >= count)
        || MemberOf(container, name) is { } property && MayBeCalled(property.Type));
  }

  /// <summary>The names of a receiver of any type a lambda may call or read without <c>this.</c>, for what proves it no <c>null</c>.</summary>
  private (HashSet<string> Functions, HashSet<string> Properties) NamesOf(IrLocal receiver) {
    var supers = this.ContainerOf(receiver.Type)?.Supers.ToList() ?? [];
    return ([.. this.LibraryFunctions(receiver).SelectMany(table => table.Keys), .. supers.SelectMany(super => super.Methods.Keys)],
      [.. supers.SelectMany(super => super.Members.Keys), .. this.IsMessageDigest(receiver.Type) ? _digestProperties : this.LibraryNames(receiver)?.Properties ?? []]);
  }

  /// <summary>The properties a receiver with tables of its own has, those the subset lacks among them.</summary>
  private bool NamesProperty(Builder builder, string name) => builder.Kind switch {
    IrTypeKind.String => _textReceiverProperties.Contains(name) || _lackingTextProperties.Contains(name),
    IrTypeKind.Object => this.IsPropertiesReceiver(builder) ? _propertiesReceiverProperties.Contains(name) || _lackingPropertiesProperties.Contains(name)
      : this.IsBufferReceiver(builder) ? _bufferReceiverProperties.Contains(name) || _lackingBufferProperties.Contains(name)
      : _fileReceiverProperties.Contains(name) || _lackingFileProperties.Contains(name),
    _ => name == "size"
  };

  /// <summary>A name as the property of the innermost receiver that has it, where that one is of any type; <see langword="null"/> for any other name.</summary>
  private KMember? PropertyOfReceiver(KNode at, string name) {
    if (this._builders.Count == 0 || this.Scope.Find(name) is not null)
      return null;

    var found = this.Receivers.LastOrDefault(builder => builder.IsAny ? this.HasProperty(builder, name) : this.NamesProperty(builder, name));
    return found is { IsAny: true } ? Through(found, at, name) : null;
  }

  /// <summary>An unqualified call as one of the innermost receiver that has the function, where that one is of any type; <see langword="null"/> for any other call.</summary>
  private KCall? CallOfReceiver(string name, KCall call) {
    if (this._builders.Count == 0 || this.Scope.Find(name) is { Local.Type: var type } && MayBeCalled(type))
      return null;

    var receivers = this.Receivers;
    var found = OfEveryObject(name) ? receivers.LastOrDefault()
      : receivers.LastOrDefault(builder => builder.IsAny ? this.HasFunction(builder, name, call) : this.MembersOf(builder).Contains(name) || this.LacksFunction(builder, name, call));
    return found is { IsAny: true } ? call with { Callee = Through(found, call, name) } : null;
  }

  /// <summary>Whether a name in an object expression may be one of a receiver around it, or is that receiver by its label.</summary>
  private bool ReadsReceiver(string name) => this.Receivers.Any(builder => name == "this@" + builder.Label || (builder.IsAny
    ? this.HasProperty(builder, name) || this.MembersOf(builder).Contains(name) || _anyFunctions.ContainsKey(name) && name is not ("toString" or "hashCode" or "equals")
    : this.NamesProperty(builder, name) || this.MembersOf(builder).Contains(name)));

  /// <summary>Puts the receiver of a lambda that is a value among the receivers around it, the innermost, until the <see cref="Nesting"/> ends.</summary>
  private void Nest(KLambda lambda, IrLocal self) {
    var kind = this.ReceiverKind(self.Type);
    if (kind == Builder.Any && !this.KnowsReceiver(self))
      throw Refuse(KotlinFrontend.Function, lambda, $"a lambda with {this.An(new IrLocalRef(self))} as its receiver inside another's is outside the imported subset: the members of its type are not known");

    var hidden = $"{HiddenMark}receiver{++this._hiddenNames}";
    this.Scope.Add(hidden, new Variable(self, false));
    this._builders.Add(new Builder(lambda.Label ?? "", kind, self, hidden));
  }

  /// <summary>Takes the innermost receiver away when the lambda it is of ends.</summary>
  private readonly struct Nesting(List<Builder> builders, bool nested) : IDisposable {

    public void Dispose() {
      if (nested)
        builders.RemoveAt(builders.Count - 1);
    }

  }

  /// <summary>The member of a name through the hidden name of a receiver.</summary>
  private static KMember Through(Builder builder, KNode at, string name) => new(new KName(builder.Hidden) { At = at.At }, name, false) { At = at.At };

  #endregion

}
