using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>HashMap</c> and <c>HashSet</c> whose order nothing reads (#2727). A <c>HashMap</c> enumerates
/// in the JVM's order of hashes, which no target keeps; where the program never enumerates it, the
/// order is not observable and an insertion-ordered map behaves the same. That is decided over the
/// syntax of all the files: a <c>val</c> of a property or a variable whose initializer makes an empty
/// <c>HashMap</c>, <c>HashSet</c>, <c>hashMapOf()</c> or <c>hashSetOf()</c>, where every use of its
/// name anywhere in the files - by itself, through <c>this</c> or through any receiver - is the
/// receiver of an operation that reads or writes single entries: <c>m[k]</c>, <c>m[k] = v</c>,
/// <c>k in m</c>, <c>get</c>, <c>put</c>, <c>set</c>, <c>add</c>, <c>remove</c>, <c>containsKey</c>,
/// <c>contains</c>, <c>containsValue</c>, <c>getOrPut</c>, <c>getOrDefault</c>, <c>getValue</c>,
/// <c>clear</c>, <c>isEmpty</c>, <c>isNotEmpty</c>, <c>size</c>. Any other use of the name - an
/// iteration, <c>keys</c>, <c>values</c>, a call taking the map, a template - leaves the map refused.
/// <c>putIfAbsent</c> reads and writes one entry too (#3986). A <c>ConcurrentHashMap</c> of
/// <c>java.util.concurrent</c> is decided the same way: it enumerates in an order of its own, which is
/// HashMap's no longer once the table grows, so only one whose order nothing reads is taken; one whose
/// name meets <c>in</c> or <c>contains</c>, which mean <c>containsValue</c> there (KT-18053), or
/// <c>getOrPut</c>, which keeps what its lambda stored under the key there, is refused.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Hash order

  /// <summary>The calls making a <c>HashMap</c> or a <c>HashSet</c> and the types naming one whose order the files never read.</summary>
  private readonly HashSet<KNode> _unorderedHashes = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// Where the declared types <c>Map</c>, <c>MutableMap</c>, <c>Set</c> and <c>MutableSet</c> are written that a
  /// collection in the JVM's order reaches (#2796) - a parameter a <c>HashMap</c> is passed to, a variable, a
  /// property or a result one is stored in: they take that order. An import lowers the files again with
  /// the places a lowering found until it finds none (<see cref="FoundJavaOrdered"/>).
  /// </summary>
  public HashSet<KPosition> JavaOrdered { get; init; } = [];

  /// <summary>The type aliases that stand for themselves, through others or alone, which are refused (#3830).</summary>
  public IReadOnlySet<string> CyclicAliases { get; init; } = new HashSet<string>();

  /// <summary>Whether the lowering found a declared type of <see cref="JavaOrdered"/> it did not have.</summary>
  public bool FoundJavaOrdered { get; private set; }

  /// <summary>The declared types written <c>Map</c>, <c>MutableMap</c>, <c>Set</c> or <c>MutableSet</c> in the order of insertion, each by the reference it was made for.</summary>
  private readonly Dictionary<IrType, KTypeRef> _declaredCollections = new(ReferenceEqualityComparer.Instance);

  /// <summary>Notes the declared type a collection in the JVM's order reaches, where it is one written <c>Map</c>, <c>MutableMap</c>, <c>Set</c> or <c>MutableSet</c>.</summary>
  private void NoteJavaOrdered(IrType value, IrType declared) {
    if (this._declaredCollections.TryGetValue(declared, out var written) && this.HasJavaHash(value.Key ?? value.Element!) && this.JavaOrdered.Add(written.At))
      this.FoundJavaOrdered = true;
  }

  /// <summary>Whether a <c>HashMap</c> or a <c>HashSet</c> whose order the files read has keys the JVM hashes by their identity (<see cref="KotlinFrontend.IdentityHashOrder"/>).</summary>
  private bool _identityHashOrder;

  private static readonly HashSet<string> _hashMakers = new(StringComparer.Ordinal) { "HashMap", "HashSet", "hashMapOf", "hashSetOf", ConcurrentMap };

  /// <summary>The simple name of <c>java.util.concurrent.ConcurrentHashMap</c>.</summary>
  private const string ConcurrentMap = "ConcurrentHashMap";

  /// <summary>The calls making a <c>ConcurrentHashMap</c> whose name meets <c>in</c> or <c>contains</c>, which mean <c>containsValue</c> on one.</summary>
  private readonly HashSet<KNode> _concurrentContains = new(ReferenceEqualityComparer.Instance);

  /// <summary>The calls making a <c>ConcurrentHashMap</c> whose name meets <c>getOrPut</c>, which is <c>putIfAbsent(k, d) ?: d</c> on one.</summary>
  private readonly HashSet<KNode> _concurrentGetOrPut = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a class, an object or a function at the top of the files is named <c>ConcurrentHashMap</c>.</summary>
  private bool _declaresConcurrentMap;

  /// <summary>The members that read or write single entries, called on the map or the set.</summary>
  private static readonly HashSet<string> _entryMembers = new(StringComparer.Ordinal) {
    "get", "put", "set", "add", "remove", "containsKey", "contains", "containsValue", "getOrPut", "getOrDefault", "getValue", "clear", "isEmpty", "isNotEmpty", "putIfAbsent"
  };

  /// <summary>Finds the <c>HashMap</c>s and <c>HashSet</c>s of the files whose order nothing reads.</summary>
  private void FindUnorderedHashes(IReadOnlyList<KFile> files) {
    var candidates = new List<Candidate>();
    var parents = new Dictionary<KNode, KNode>(ReferenceEqualityComparer.Instance);
    foreach (var file in files)
      Walk(file.Declarations, null, candidates, parents);

    this._declaresConcurrentMap = files.SelectMany(file => file.Declarations).Any(declaration
      => declaration is KClass { Name: ConcurrentMap } or KObject { Name: ConcurrentMap } or KFunction { Name: ConcurrentMap, Receiver: null });

    foreach (var (name, made, declared, region) in candidates) {
      // A private property is used in its class alone, a variable in its block alone; the rest anywhere in the files.
      IEnumerable<KNode> nodes = parents.Keys;
      if (region is not null) {
        var within = new Dictionary<KNode, KNode>(ReferenceEqualityComparer.Instance);
        if (region is KDeclaration declaration)
          Walk([declaration], null, [], within);
        else
          Walk(region, region, [], within);

        nodes = within.Keys;
      }

      var uses = nodes.Where(node => NameOf(node) == name).ToList();
      if (IsConcurrentMaker(made) && uses.Any(use => IsContainsUse(use, parents))) {
        this._concurrentContains.Add(made);
        continue;
      }

      if (IsConcurrentMaker(made) && uses.Any(use => parents[use] is KMember { Name: "getOrPut" })) {
        this._concurrentGetOrPut.Add(made);
        continue;
      }

      if (!uses.All(use => IsEntryUse(use, parents) && !this.IsOfProgram(use, parents)))
        continue;

      this._unorderedHashes.Add(made);
      if (declared is not null)
        this._unorderedHashes.Add(declared);
    }
  }

  /// <summary>A property or a variable made by an empty <c>HashMap</c> or <c>HashSet</c>, and the class or the block its name is used in; <see langword="null"/> for the files.</summary>
  private sealed record Candidate(string Name, KCall Made, KTypeRef? Declared, KNode? Region);

  /// <summary>The name a node uses: a name, a member, a reference; <see langword="null"/> for any other node.</summary>
  private static string? NameOf(KNode node) => node switch { KName name => name.Name, KMember member => member.Name, KReference reference => reference.Name, _ => null };

  /// <summary>Whether a use of a name is the receiver of an operation on single entries.</summary>
  private static bool IsEntryUse(KNode use, Dictionary<KNode, KNode> parents) {
    var parent = parents[use];
    return parent switch {
      KIndex index => ReferenceEquals(index.Receiver, use),
      KBinary { Operator: "in" or "!in" } binary => ReferenceEquals(binary.Right, use),
      // The receiver is the only child of a member.
      KMember { Safe: false, Name: "size" } => true,
      KMember { Safe: false } member => _entryMembers.Contains(member.Name) && parents[member] is KCall { Callee: var callee } && ReferenceEquals(callee, member),
      _ => false
    };
  }

  /// <summary>Whether an index or an <c>in</c> of a collection may call an operator the program declares for one, which may read its order.</summary>
  private bool IsOfProgram(KNode use, Dictionary<KNode, KNode> parents) => parents[use] switch {
    KIndex => this._collectionOperators.Contains("get") || this._collectionOperators.Contains("set"),
    KBinary => this._collectionOperators.Contains("contains"),
    _ => false
  };

  /// <summary>Whether a use of a name is the right side of <c>in</c> or <c>!in</c> or the receiver of <c>contains</c>.</summary>
  private static bool IsContainsUse(KNode use, Dictionary<KNode, KNode> parents) => parents[use] switch {
    KBinary { Operator: "in" or "!in" } binary => ReferenceEquals(binary.Right, use),
    KMember { Safe: false, Name: "contains" } => true,
    _ => false
  };

  /// <summary>Records the parent of every node of the declarations, and the candidates among their properties and variables.</summary>
  private static void Walk(IEnumerable<KDeclaration> declarations, KDeclaration? owner, List<Candidate> candidates, Dictionary<KNode, KNode> parents) {
    foreach (var declaration in declarations) {
      switch (declaration) {
        case KClass type:
          foreach (var parameter in type.Constructor ?? [])
            if (parameter.Default is { } value)
              Walk(value, parameter, candidates, parents);

          foreach (var super in type.Supertypes)
            foreach (var argument in super.Arguments ?? [])
              Walk(argument, super, candidates, parents);

          Walk(type.Members, type, candidates, parents);
          continue;
        case KObject value:
          Walk(value.Members, value, candidates, parents);
          continue;
        case KProperty { Mutable: false, Initializer: KCall made } property when IsHashMaker(made):
          candidates.Add(new(property.Name, made, property.Type, owner is not null && property.Modifiers.Contains("private") ? owner : null));
          break;
      }

      Walk(declaration, declaration, candidates, parents);
    }
  }

  private static void Walk(KNode node, KNode parent, List<Candidate> candidates, Dictionary<KNode, KNode> parents) {
    if (!ReferenceEquals(node, parent))
      parents[node] = parent;

    foreach (var (child, above) in KotlinAstWalker.Descendants(node)) {
      parents[child] = above;
      switch (child) {
        case KVariable { Mutable: false, Initializer: KCall made } variable when IsHashMaker(made):
          candidates.Add(new(variable.Name, made, variable.Type, above));
          break;
        case KObjectExpression expression:
          Walk(expression.Members, null, candidates, parents);
          break;
        case KLocalClass local:
          Walk([local.Class], null, candidates, parents);
          break;
        case KLocalFunction local:
          Walk([local.Function], null, candidates, parents);
          break;
      }
    }
  }

  /// <summary>Whether a call makes an empty <c>HashMap</c> or <c>HashSet</c>.</summary>
  private static bool IsHashMaker(KCall call) => call is { Arguments: [], Trailing: null } && (call.Callee is KName { Name: var name } && _hashMakers.Contains(name) || IsConcurrentMaker(call));

  /// <summary>Whether a call makes a <c>ConcurrentHashMap</c>, by its simple or its full name.</summary>
  private static bool IsConcurrentMaker(KCall call) => call.Callee is KName { Name: ConcurrentMap } || IsQualifiedConcurrentMap(call.Callee);

  /// <summary>Whether an expression is <c>java.util.concurrent.ConcurrentHashMap</c>.</summary>
  private static bool IsQualifiedConcurrentMap(KExpression callee)
    => callee is KMember { Name: ConcurrentMap, Receiver: KMember { Name: "concurrent", Receiver: KMember { Name: "util", Receiver: KName { Name: "java" } } } };

  #endregion

}
