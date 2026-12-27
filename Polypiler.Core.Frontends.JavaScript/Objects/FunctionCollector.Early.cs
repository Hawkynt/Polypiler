using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The fields code the constructor runs may read before the constructor assigns them (#3432). JavaScript reads <c>undefined</c> from a
/// property not stored yet, so a field the constructor hands <c>this</c> on before it is definitely assigned starts as undefined, as
/// one declared without a value does (#2375): its type is the stated one or undefined. So does a field the constructor may end
/// without (#3449): by a return, a branch that does not store it, or a throw once something holds the object.
/// </summary>
internal sealed partial class FunctionCollector {

  /// <summary>
  /// Gives each field of a class that code its constructor runs may read before the constructor definitely assigns it
  /// <c>undefined</c> as the value it starts with.
  /// </summary>
  private void Early(Program program) {
    var reach = new Reach(this._candidates, this._classes);
    var arrays = new Arrays(program);
    foreach (var owner in this._classes.Where(owner => owner is { Problem: null, IsSynthesized: false, IsValue: false, Constructor: not null })) {
      var construction = new Construction(owner, reach, arrays, this.ClassNamed);
      construction.Begin();
      construction.Run(owner.Constructor!.Function.Body, []);
      construction.Finish(owner.Constructor.Function.Body);
      // A member a base constructor may run instead of its own - an override, an accessor over a field of a base - may have
      // stored a field before this constructor starts: it does not start as undefined, and the construction refusal stays.
      var written = owner.Members.Where(member => member.Overrides is not null || member.OverridesField is not null)
        .SelectMany(member => Stored(member.Function.Body)).ToHashSet();
      foreach (var field in owner.Fields.Where(field => !field.IsDeclared && field.Undefined is null && construction.Early.Contains(field.Key) && !written.Contains(field.Key)))
        field.Undefined = new Identifier("undefined") { Range = field.Variable.Declaration.Range, Location = field.Variable.Declaration.Location };
    }
  }

  /// <summary>The keys a body stores through <c>this</c>, <c>this.k = …</c>, at any depth.</summary>
  private static IEnumerable<string> Stored(Node? body) {
    if (body is null)
      yield break;

    if (body is AssignmentExpression { Left: MemberExpression { Object: ThisExpression, Computed: false } target } && Binder.KeyOf(target) is { } key)
      yield return key;

    foreach (var child in body.ChildNodes)
      foreach (var inner in Stored(child))
        yield return inner;
  }

  /// <summary>
  /// A walk of the statements a constructor runs in order, with the fields they have definitely assigned so far. A statement
  /// <c>this.k = v</c> assigns <c>k</c> once <c>v</c> ran; a block runs its statements; an <c>if</c> assigns what both branches assign
  /// that run to their end; <c>this.m(…)</c> as a statement runs the statements of the method, where no class overrides it, and assigns
  /// what they assign before a statement that may return. Any other statement assigns nothing. A field is read early where a statement
  /// reads it through <c>this</c>, or a name that may hold <c>this</c>, before it is assigned; and, once <c>this</c> was handed on - as a
  /// value, to a method, an accessor or an arrow - where a function the statement may call, or one inside it, reads a property of its
  /// key, whatever the object is: the order of the calls and which object is read are not followed.
  /// </summary>
  private sealed class Construction(ClassModel owner, Reach reach, Arrays arrays, System.Func<string, ClassModel?> classes) {

    private HashSet<string> _assigned = [.. owner.Fields.Where(field => field.IsDeclared).Select(field => field.Key)];

    /// <summary>The names that may hold <c>this</c>, wherever a statement gives it to them: <c>const self = this</c>, <c>s = self</c>.</summary>
    private readonly HashSet<string> _aliases = [];

    /// <summary>The names the bodies declare: any other name is a variable of the file, which every function reads.</summary>
    private readonly HashSet<string> _locals = [];

    /// <summary>The names of another object or an array that may lead to <c>this</c>: <c>const all = [this]</c>.</summary>
    private readonly HashSet<string> _holders = [];

    /// <summary>The functions the bodies declare that capture a name of <c>this</c>, which a statement before the declaration may call.</summary>
    private readonly Dictionary<string, FunctionDeclaration> _hoisted = [];

    private bool _escaped;

    /// <summary>Whether something outside the object may hold <c>this</c>, so that a failed construction leaves it reachable (#3449).</summary>
    private bool _held;

    /// <summary>How many <c>try</c> blocks with a <c>catch</c> the walk is in: a throw there is caught, no exit.</summary>
    private int _catching;

    /// <summary>The keys of the fields read before they are assigned.</summary>
    public HashSet<string> Early { get; } = [];

    /// <summary>
    /// Runs the values of the declared fields, which the constructor stores before its first statement; the constructor of a base
    /// class ran before them and may have handed <c>this</c> on.
    /// </summary>
    public void Begin() {
      var values = owner.Fields.Select(field => field.Initializer).OfType<Node>().ToList();
      this._escaped = values.Count > 0 && owner.BaseName is not null;
      foreach (var value in values)
        this.Scan(value);
    }

    /// <summary>
    /// Runs the statements of a body; gives what was assigned before the first statement that may return, or
    /// <see langword="null"/> where none may.
    /// </summary>
    public HashSet<string>? Run(Node body, HashSet<Candidate> inlining) {
      HashSet<string>? exit = null;
      this.Name(body);
      foreach (var declarator in Reach.Descendants(body, false).OfType<VariableDeclarator>())
        this.Name(declarator.Id, this._locals);

      foreach (var inner in Reach.Descendants(body, false).SelectMany(node => node.ChildNodes).OfType<FunctionDeclaration>().Where(inner => this.Hands(inner, null)))
        this._hoisted[inner.Id!.Name] = inner;

      IEnumerable<Statement> statements = body switch { FunctionBody function => function.Body, BlockStatement block => block.Body, _ => [(Statement)body] };
      foreach (var statement in statements) {
        // A statement of the constructor itself, not of a method it runs, that may return lets the object go without what is not assigned yet (#3449).
        var leaves = inlining.Count == 0 && statement is not (IfStatement or BlockStatement or TryStatement);
        if (Stops(statement)) {
          exit ??= [.. this._assigned];
          if (leaves)
            this.Leave(this._assigned);
        }

        HashSet<string>? throwing = leaves && this._catching == 0 && this.MayThrow(statement) ? [.. this._assigned] : null;
        this.Step(statement, inlining);
        // A throw out of the constructor, by a throw or by a call, lets the object go only where something outside holds it.
        if (throwing is not null && this._held)
          this.Leave(throwing);
      }

      return exit;
    }

    /// <summary>Takes the end of the constructor's body: unless it never gets there, the object leaves with what it assigned.</summary>
    public void Finish(Node body) {
      if (body is not FunctionBody { Body: [.., var last] } || !Ends(last))
        this.Leave(this._assigned);
    }

    /// <summary>Takes a place where the object leaves the constructor: a field not assigned there is undefined on it.</summary>
    private void Leave(HashSet<string> assigned) {
      foreach (var field in owner.Fields.Where(field => !assigned.Contains(field.Key)))
        this.Early.Add(field.Key);
    }

    /// <summary>Runs one statement.</summary>
    private void Step(Statement statement, HashSet<Candidate> inlining) {
      if (owner.Defining.Contains(statement))
        return;

      switch (statement) {
        case ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Object: ThisExpression, Computed: false } target } assignment }
            when Binder.KeyOf(target) is { } key && owner.Member(MemberKind.Setter, key) is null:
          this.Scan(assignment.Right, assignment);
          this._assigned.Add(key);
          break;
        // A store through a setter of the class no class overrides runs the setter: what it assigns is assigned.
        case ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Object: ThisExpression, Computed: false } stored } store }
            when Binder.KeyOf(stored) is { } key && owner.Member(MemberKind.Setter, key) is { IsOverridden: false, Function.Body: { } body } setter && !inlining.Contains(setter):
          this.Scan(store.Right, store);
          inlining.Add(setter);
          if (this.Run(body, inlining) is { } stops)
            this._assigned = stops;

          inlining.Remove(setter);
          break;
        case ExpressionStatement { Expression: CallExpression { Callee: MemberExpression { Object: ThisExpression, Computed: false } callee } call }
            when Binder.KeyOf(callee) is { } called && owner.Member(MemberKind.Method, called) is { IsOverridden: false, Function.Body: { } run } method && !inlining.Contains(method):
          foreach (var argument in call.Arguments)
            this.Scan(argument);

          foreach (var (parameter, argument) in method.Function.Params.Zip(call.Arguments))
            this.Give(parameter, argument);

          inlining.Add(method);
          if (this.Run(run, inlining) is { } exit)
            this._assigned = exit;

          inlining.Remove(method);
          break;
        case BlockStatement block:
          this.Run(block, inlining);
          break;
        case TryStatement attempt:
          this.Try(attempt, inlining);
          break;
        case IfStatement branch:
          this.Scan(branch.Test);
          var before = this._assigned;
          this._assigned = [.. before];
          this.Run(branch.Consequent, inlining);
          var then = this._assigned;
          this._assigned = [.. before];
          if (branch.Alternate is { } alternate)
            this.Run(alternate, inlining);

          // The statements after the if see what a branch that may end there assigns, and both where both may.
          if (!Ends(branch.Consequent))
            this._assigned = branch.Alternate is { } other && Ends(other) ? then : [.. then.Intersect(this._assigned)];

          break;
        case VariableDeclaration declaration:
          foreach (var declarator in declaration.Declarations)
            this.Scan(declarator);

          break;
        default:
          this.Scan(statement);
          break;
      }
    }

    /// <summary>
    /// Runs a <c>try</c>: a throw its <c>catch</c> catches is no exit, and the <c>catch</c> and what follows see only what was assigned
    /// before the <c>try</c> or in both; a <c>try</c> without a <c>catch</c> lets a throw out as before.
    /// </summary>
    private void Try(TryStatement attempt, HashSet<Candidate> inlining) {
      var before = this._assigned;
      this._assigned = [.. before];
      if (attempt.Handler is not null)
        ++this._catching;

      this.Run(attempt.Block, inlining);
      if (attempt.Handler is not null)
        --this._catching;

      var tried = this._assigned;
      if (attempt.Handler is { } handler) {
        this._assigned = [.. before];
        this.Run(handler.Body, inlining);
        this._assigned = Ends(attempt.Block) ? this._assigned : Ends(handler.Body) ? tried : [.. tried.Intersect(this._assigned)];
      }

      if (attempt.Finalizer is { } finalizer)
        this.Run(finalizer, inlining);
    }

    /// <summary>Whether a statement always ends the function: a return or a throw, a block that ends with one, or an if both of whose branches do.</summary>
    private static bool Ends(Statement statement) => statement switch {
      ReturnStatement or ThrowStatement => true,
      BlockStatement { Body: [.., var last] } => Ends(last),
      IfStatement { Alternate: { } alternate } branch => Ends(branch.Consequent) && Ends(alternate),
      _ => false
    };

    /// <summary>
    /// Whether a statement may throw: by a throw, or by a call of anything but <c>Math</c> and functions known not to throw, which
    /// neither throw nor call anything; outside any function inside it.
    /// </summary>
    private bool MayThrow(Statement statement)
      => Throws(statement) || Running(statement).Any(node => node is CallExpression or NewExpression && !reach.IsSafe(node, owner, receiver => arrays.IsOrdinary(receiver, owner)));

    /// <summary>The nodes a node runs itself, the node first: not those of a function inside it.</summary>
    private static IEnumerable<Node> Running(Node node)
      => node.ChildNodes.Where(child => child is not IFunction).SelectMany(Running).Prepend(node);

    /// <summary>Whether a node may throw, by a throw statement outside any function inside it.</summary>
    private static bool Throws(Node node) => node is ThrowStatement || node is not (IFunction or ClassDeclaration or ClassExpression) && node.ChildNodes.Any(Throws);

    /// <summary>Whether a node may end the function, by a return outside any function inside it.</summary>
    private static bool Stops(Node node) => node is ReturnStatement || node is not (IFunction or ClassDeclaration or ClassExpression) && node.ChildNodes.Any(Stops);

    /// <summary>Takes the names the statements of a body give <c>this</c> to, until no further one is found: a name may be given on before the statement that reads it.</summary>
    private void Name(Node body) {
      var nodes = Reach.Descendants(body, true).ToList();
      int known;
      do {
        known = this._aliases.Count + this._holders.Count;
        foreach (var node in nodes)
          switch (node) {
            case VariableDeclarator { Init: { } value } declarator:
              this.Give(declarator.Id, value);
              break;
            case AssignmentExpression { Left: Identifier or ArrayPattern or ObjectPattern } assignment:
              this.Give(assignment.Left, assignment.Right);
              break;
            case ForOfStatement { Left: VariableDeclaration { Declarations: [var each] } } loop when this.Leads(loop.Right):
              this.Name(each.Id, this._aliases);
              break;
          }
      } while (known != this._aliases.Count + this._holders.Count);
    }

    /// <summary>Takes a name, or each name of a pattern, that is given a value which may be <c>this</c> or lead to it.</summary>
    private void Give(Node target, Node value) {
      if (this.IsThis(value) || target is not Identifier && this.Leads(value))
        this.Name(target, this._aliases);

      if (this.Leads(value))
        this.Name(target, this._holders);
    }

    private void Name(Node target, HashSet<string> names) => names.UnionWith(Reach.Descendants(target, false).OfType<Identifier>().Select(name => name.Name));

    /// <summary>Whether a node is <c>this</c> itself or a name that may hold it.</summary>
    private bool Is(Node node) => node is ThisExpression || node is Identifier { Name: var name } && this._aliases.Contains(name);

    /// <summary>
    /// Whether the value of an expression may be <c>this</c>: <c>this</c> or a name of it, either value of a choice, what a call that
    /// is given it returns, what a method of the class that returns <c>this</c> returns, and what is read from an object that leads to it.
    /// </summary>
    private bool IsThis(Node value) => this.Is(value) || value switch {
      ConditionalExpression choice => this.IsThis(choice.Consequent) || this.IsThis(choice.Alternate),
      LogicalExpression logical => this.IsThis(logical.Left) || this.IsThis(logical.Right),
      AssignmentExpression assignment => this.IsThis(assignment.Right),
      SequenceExpression sequence => this.IsThis(sequence.Expressions[^1]),
      CallExpression { Callee: MemberExpression { Computed: false } callee } call when this.Is(callee.Object)
        => this.LeadsAny(call.Arguments) || Binder.KeyOf(callee) is { } key && owner.Member(MemberKind.Method, key) is { } method && Returns(method.Function.Body),
      CallExpression call => this.LeadsAny(call.Arguments) || call.Callee is MemberExpression callee && this.Leads(callee.Object),
      MemberExpression member => this.Leads(member.Object),
      _ => false
    };

    /// <summary>Whether the value of an expression may be another object that leads to <c>this</c>: an array, an object or an instance made with it, or what is read from one.</summary>
    private bool Leads(Node value) => value switch {
      Identifier { Name: var name } => this._holders.Contains(name),
      ArrayExpression or ObjectExpression => Reach.Descendants(value, false).Any(inner => this.Is(inner) || inner is Identifier && this.Leads(inner)),
      NewExpression made => this.LeadsAny(made.Arguments),
      ConditionalExpression choice => this.Leads(choice.Consequent) || this.Leads(choice.Alternate),
      LogicalExpression logical => this.Leads(logical.Left) || this.Leads(logical.Right),
      AssignmentExpression assignment => this.Leads(assignment.Right),
      CallExpression call => this.LeadsAny(call.Arguments) || call.Callee is MemberExpression callee && this.Leads(callee.Object),
      MemberExpression member => this.Leads(member.Object),
      _ => false
    };

    private bool LeadsAny(IEnumerable<Node> values) => values.Any(value => this.IsThis(value) || this.Leads(value));

    /// <summary>Whether a method returns <c>this</c>.</summary>
    private static bool Returns(Node body) => Reach.Descendants(body, false).Any(inner => inner is ReturnStatement { Argument: { } result } && Reach.Descendants(result, false).Any(value => value is ThisExpression)
      && result is not MemberExpression);

    /// <summary>
    /// Takes what a node that runs reads, and whether it hands <c>this</c> on; <paramref name="parent"/> is the node it stands in,
    /// which says whether a new object is kept only in a field.
    /// </summary>
    private void Scan(Node node, Node? parent = null) {
      // A statement that names a function of the body runs it, or hands it on, before the statement that declares it.
      if (node is not FunctionDeclaration)
        foreach (var called in Reach.Descendants(node, true).OfType<Identifier>().Select(name => name.Name).Distinct().ToList())
          if (this._hoisted.Remove(called, out var function)) {
            this.Scan(function.Body);
            this._hoisted[called] = function;
          }

      var reads = Reach.Reads(node, false);
      this.Take(reads.Where(member => this.Is(member.Object)));
      this._escaped |= this.Hands(node, null);
      this._held |= this.Holds(node, parent, null, owner, owner, []);
      if (!this._escaped)
        return;

      // Once this is handed on, any object but one a name of the constructor holds may be it.
      this.Take(reads.Where(member => member.Object is not Identifier));
      foreach (var key in reach.Reads(node, owner))
        if (!this._assigned.Contains(key))
          this.Early.Add(key);
    }

    private void Take(IEnumerable<MemberExpression> reads) {
      foreach (var key in reads.Select(Binder.KeyOf).OfType<string>())
        if (!this._assigned.Contains(key))
          this.Early.Add(key);
    }

    /// <summary>
    /// Whether a node stores <c>this</c> where it outlives a failed construction (#3449). A read or a store of a field through it does
    /// not; nor does a call of a method, an accessor or the base constructor whose body this follows by name and finds holding nothing.
    /// Anything else counts: <c>this</c> or a name of it as a value - passed to any other function, stored, returned or thrown - and a
    /// function or arrow that captures it, unless it is called where it stands. <paramref name="type"/> is the class whose code the node
    /// is, which <c>super</c> names the base of; <paramref name="self"/> the class of the object <c>this</c> is, on which a member
    /// it names dispatches; <paramref name="following"/> the bodies followed already.
    /// An object that captures <c>this</c> holds it only where that object becomes reachable from outside (#3449): the
    /// <c>new C(…)</c> of a class of the file stored in a field of <c>this</c> holds nothing where C's constructor keeps what it
    /// is handed in C's own fields and lets C's <c>this</c> go nowhere, so a throw of that constructor leaves both unreachable.
    /// </summary>
    private bool Holds(Node node, Node? parent, Node? grandparent, ClassModel type, ClassModel self, HashSet<Node> following) {
      switch (node) {
        case ThisExpression or Super when parent is MemberExpression { Computed: false } member && member.Object == node && Binder.KeyOf(member) is { } key:
          return this.Through(member, key, grandparent, node is Super ? type.Base : null, self, following);
        case Super when parent is CallExpression:
          return this.Constructs(type, self, following);
        case ThisExpression or Super:
          return true;
        case Identifier { Name: var name } when this._aliases.Contains(name) && ReferenceEquals(type, owner) && ReferenceEquals(self, owner):
          return parent is not MemberExpression { Computed: false } held || held.Object != node || Binder.KeyOf(held) is not { } aliased
            || this.Through(held, aliased, grandparent, null, self, following);
        case NewExpression { Callee: Identifier { Name: var made } } creation when ReferenceEquals(self, owner) && classes(made) is { } created && this.StoredInOwnField(creation, parent):
          return this.Creates(creation, created, type, self, following);
        case ArrowFunctionExpression or FunctionExpression when Captures(node)
            && !(parent is CallExpression call && call.Callee == node):
          return true;
        case FunctionExpression or FunctionDeclaration or ClassDeclaration or ClassExpression:
          return false;
      }

      foreach (var child in node.ChildNodes)
        if (this.Holds(child, node, parent, type, self, following))
          return true;

      return false;
    }

    /// <summary>Whether a function or arrow captures <c>this</c>: an arrow its own, a function only through an arrow inside it does not count.</summary>
    private static bool Captures(Node node)
      => node is ArrowFunctionExpression or FunctionExpression && Reach.Descendants(node, node is ArrowFunctionExpression).Skip(1).Any(inner => inner is ThisExpression or Super);

    /// <summary>Whether a value is stored as it is in a field of <c>this</c> that no setter takes: the object keeps it, nothing else.</summary>
    private bool StoredInOwnField(Node value, Node? parent)
      => parent is AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Object: ThisExpression, Computed: false } target } store
        && store.Right == value && Binder.KeyOf(target) is { } key && owner.Member(MemberKind.Setter, key) is null;

    /// <summary>
    /// Whether <c>new C(…)</c>, stored in a field of <c>this</c>, holds <c>this</c>: an argument that is <c>this</c>, a name of it or
    /// a function that captures it does where C's constructor lets that parameter or its own <c>this</c> escape; any other argument
    /// as it would anywhere. A class without a constructor of its own runs the one it inherits; a base outside the file may hold anything.
    /// </summary>
    private bool Creates(NewExpression creation, ClassModel created, ClassModel type, ClassModel self, HashSet<Node> following) {
      Candidate? constructor = null;
      for (var current = created; current is not null && constructor is null; current = current.Base) {
        constructor = current.Constructor;
        if (constructor is null && current.Base is null && current.BaseName is not null)
          return true;
      }

      for (var index = 0; index < creation.Arguments.Count; index++) {
        var argument = creation.Arguments[index];
        var capturing = argument is ThisExpression || argument is Identifier { Name: var name } && this._aliases.Contains(name) || Captures(argument);
        if (!capturing) {
          if (this.Holds(argument, creation, null, type, self, following))
            return true;

          continue;
        }

        if (constructor is null)
          continue;

        if (constructor.Function.Params.ElementAtOrDefault(index) is not Identifier parameter
            || Escapes(parameter.Name, (Node)constructor.Function, constructor.Class ?? created)
            || this.Follows(constructor, constructor.Class ?? created, following))
          return true;
      }

      return false;
    }

    /// <summary>
    /// Whether a parameter of a constructor escapes it: anything but <c>typeof p</c>, a comparison of <c>p</c>, a property read of it
    /// and <c>this.f = p</c> into a field of the class that no setter takes; and any use inside a function of the body, or a method the
    /// constructor runs on <c>this</c>, which may hand the field on.
    /// </summary>
    private static bool Escapes(string parameter, Node constructor, ClassModel type) {
      var body = ((IFunction)constructor).Body;
      if (Reach.Descendants(body, false).Any(node => node is CallExpression { Callee: MemberExpression { Object: ThisExpression } }))
        return true;

      return Uses(body, null, false);

      bool Uses(Node node, Node? parent, bool nested) {
        if (node is Identifier { Name: var name } && name == parameter && !(parent is MemberExpression { Computed: false } property && property.Property == node))
          return nested || parent switch {
            UnaryExpression { Operator: Operator.TypeOf } => false,
            BinaryExpression { Operator: Operator.StrictEquality or Operator.StrictInequality or Operator.Equality or Operator.Inequality } => false,
            MemberExpression { Computed: false } read when read.Object == node => false,
            AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Object: ThisExpression, Computed: false } target } store
              when store.Right == node && Binder.KeyOf(target) is { } key && type.Member(MemberKind.Setter, key) is null => false,
            _ => true
          };

        var inner = nested || node is IFunction;
        foreach (var child in node.ChildNodes)
          if (Uses(child, node, inner))
            return true;

        return false;
      }
    }

    /// <summary>
    /// Whether an access of a key through <c>this</c> holds it: a field does not; a method called, a getter read or a setter stored runs
    /// its body, which may; a method read without a call hands it on bound. <paramref name="from"/> is the class <c>super.key</c> looks in.
    /// </summary>
    private bool Through(MemberExpression member, string key, Node? grandparent, ClassModel? from, ClassModel self, HashSet<Node> following) {
      var type = from ?? self;
      var stored = grandparent is AssignmentExpression assignment && assignment.Left == member;
      var updated = stored && ((AssignmentExpression)grandparent!).Operator != Operator.Assignment || grandparent is UpdateExpression;
      if (grandparent is CallExpression call && call.Callee == member)
        return type.Member(MemberKind.Method, key) is not { } method || this.Follows(method, self, following);

      var getter = type.Member(MemberKind.Getter, key);
      var setter = type.Member(MemberKind.Setter, key);
      if (getter is null && setter is null)
        return type.Member(MemberKind.Method, key) is not null;

      return (!stored || updated) && getter is not null && this.Follows(getter, self, following) || (stored && setter is not null && this.Follows(setter, self, following));
    }

    /// <summary>Whether a call of the base constructor of a class holds <c>this</c>: the base's own constructor, or the one it inherits; an outside base may.</summary>
    private bool Constructs(ClassModel type, ClassModel self, HashSet<Node> following) {
      for (var current = type; ;) {
        if (current.Base is null)
          return current.BaseName is not null;

        current = current.Base;
        if (current.Constructor is { } constructor)
          return this.Follows(constructor, self, following);
      }
    }

    /// <summary>Whether the body of a member holds <c>this</c>; a body met again holds nothing more.</summary>
    private bool Follows(Candidate member, ClassModel self, HashSet<Node> following) {
      var body = (Node)member.Function;
      if (!following.Add(body))
        return false;

      return member.Function.Params.Any(parameter => this.Holds(parameter, body, null, member.Class ?? self, self, following))
        || this.Holds(((IFunction)body).Body, body, null, member.Class ?? self, self, following);
    }

    /// <summary>
    /// Whether a node hands <c>this</c> on: as a value, to a method of the class, to an accessor, to the constructor of the class it
    /// derives from, or to a function that captures it, an arrow <c>this</c> itself, any function a name of it; a read or a store of a
    /// field through it hands it on to nobody, nor does giving it to a name of the body.
    /// </summary>
    private bool Hands(Node node, Node? parent) {
      if (node is Super)
        return true;

      if (this.Is(node))
        return parent switch {
          MemberExpression { Computed: false } member when member.Object == node => Binder.KeyOf(member) is not { } key || owner.Field(key) is null
            || owner.Member(MemberKind.Getter, key) is not null || owner.Member(MemberKind.Setter, key) is not null,
          MemberExpression { Computed: false } => false,
          VariableDeclarator { Id: Identifier } => false,
          AssignmentExpression { Left: Identifier target } => !this._locals.Contains(target.Name),
          _ => true
        };

      if (node is IFunction)
        return Reach.Descendants(node, true).Any(inner => inner is Identifier && this.Is(inner))
          || node is ArrowFunctionExpression && Reach.Descendants(node, false).Any(inner => inner is ThisExpression or Super);

      return node.ChildNodes.Any(child => this.Hands(child, node));
    }

  }

  /// <summary>
  /// What the functions a node may call read, as the names of the source tell them: a call of a name reaches the function or the
  /// constructor of the class of the name, as does a name passed as a value; a property of a key reaches every member and every
  /// function of an object of that key, whatever the object is - a store of it only the setters, a read all but the setters.
  /// </summary>
  private sealed class Reach {

    /// <summary>The methods of Arrays that throw on no value of their own where the Array is neither frozen, sealed nor kept from growing.</summary>
    private static readonly HashSet<string> Library = ["push", "pop", "shift", "unshift", "slice", "concat", "indexOf", "lastIndexOf", "includes", "join", "fill"];

    private readonly ILookup<string, Candidate> _named;

    private readonly ILookup<string, Candidate> _keyed;

    private readonly Dictionary<Candidate, (HashSet<string> Reads, List<Candidate> Callees)> _functions = [];

    /// <summary>The local functions whose bodies <see cref="IsSafe"/> is looking into, so that one calling itself is not safe.</summary>
    private readonly HashSet<IFunction> _entered = [];

    public Reach(IReadOnlyList<Candidate> candidates, IReadOnlyList<ClassModel> classes) {
      this._named = candidates.Where(candidate => candidate is { Class: null, IsProperty: false })
        .Concat(classes.Select(type => type.Initial).OfType<Candidate>()).ToLookup(candidate => candidate.Class is { } type ? type.Name : candidate.Name);
      this._keyed = candidates.Where(candidate => candidate.Class is not null ? candidate.Member != MemberKind.Constructor : candidate.IsProperty)
        .ToLookup(candidate => candidate.Class is not null ? candidate.Key! : candidate.Name);
    }

    /// <summary>The keys of the properties the functions inside a node of a member of a class and those it may call read.</summary>
    public HashSet<string> Reads(Node node, ClassModel owner) {
      var keys = new HashSet<string>(Descendants(node, true).Skip(1).OfType<IFunction>().SelectMany(inner => Reads((Node)inner, true)).Select(Binder.KeyOf).OfType<string>());
      var seen = new HashSet<Candidate>();
      var pending = new Queue<Candidate>(this.Callees(node, owner));
      while (pending.TryDequeue(out var candidate)) {
        if (!seen.Add(candidate))
          continue;

        if (!this._functions.TryGetValue(candidate, out var function))
          this._functions[candidate] = function = (new HashSet<string>(Reads((Node)candidate.Function, true).Select(Binder.KeyOf).OfType<string>()), this.Callees((Node)candidate.Function, candidate.Class));

        keys.UnionWith(function.Reads);
        foreach (var callee in function.Callees)
          pending.Enqueue(callee);
      }

      return keys;
    }

    /// <summary>
    /// Whether a call is known not to throw: of <c>Math</c>, of a method of <see cref="Library"/> on an Array
    /// <paramref name="ordinary"/> tells is one, or of functions of the file each of which neither throws nor calls or makes anything.
    /// </summary>
    public bool IsSafe(Node call, ClassModel owner, System.Func<Expression, bool> ordinary) {
      if (call is CallExpression { Callee: MemberExpression { Object: Identifier { Name: "Math" } } })
        return true;

      // A method of Arrays that throws on none of its own, on an Array that is neither frozen nor sealed, where no member of the file has its key.
      if (call is CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var library }, Object: var receiver } }
          && Library.Contains(library) && !this._keyed.Contains(library) && ordinary(receiver))
        return true;

      // A call of an arrow or a function the constructor declares in a local runs its body: safe where that throws nothing and calls only what is safe.
      if (call is CallExpression { Callee: Identifier local } && !this._named.Contains(local.Name) && owner.Constructor?.Function is Node constructor
          && Descendants(constructor, true).OfType<VariableDeclarator>().Where(declarator => declarator.Id is Identifier { Name: var declared } && declared == local.Name).ToList() is [{ Init: IFunction body }]
          && this._entered.Add(body)) {
        try {
          var inner = Descendants((Node)body, true).Skip(1).ToList();
          return !inner.Any(node => node is ThrowStatement) && inner.Where(node => node is CallExpression or NewExpression).All(node => this.IsSafe(node, owner, ordinary));
        } finally {
          this._entered.Remove(body);
        }
      }

      List<Candidate> callees = (call is CallExpression invoked ? invoked.Callee : ((NewExpression)call).Callee) switch {
        Identifier named => [.. this._named[named.Name]],
        Super when owner.Base?.Initial is { } initial => [initial],
        // Base.call(this, …) of ECMAScript 5 runs the function Base.
        MemberExpression { Computed: false, Object: Identifier function, Property: Identifier { Name: "call" or "apply" } } when this._named.Contains(function.Name) => [.. this._named[function.Name]],
        MemberExpression member when Binder.KeyOf(member) is { } key => [.. this._keyed[key]],
        _ => []
      };

      return callees.Count > 0 && callees.All(callee => !Descendants((Node)callee.Function, true).Skip(1).Any(node => node is ThrowStatement or CallExpression or NewExpression));
    }

    /// <summary>The functions a node may call itself; <paramref name="owner"/> is the class whose member the node is, which <c>super(…)</c> reaches the base of.</summary>
    private List<Candidate> Callees(Node node, ClassModel? owner) {
      var found = new List<Candidate>();
      var nodes = Descendants(node, true).ToList();
      var stored = nodes.OfType<AssignmentExpression>().Where(assignment => assignment.Operator == Operator.Assignment).Select(assignment => assignment.Left).ToHashSet();
      var updated = nodes.OfType<AssignmentExpression>().Where(assignment => assignment.Operator != Operator.Assignment).Select(assignment => assignment.Left)
        .Concat(nodes.OfType<UpdateExpression>().Select(step => step.Argument)).ToHashSet();
      foreach (var inner in nodes) {
        switch (inner) {
          case CallExpression { Callee: Super } when owner?.Base?.Initial is { } initial:
            found.Add(initial);
            break;
          case CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier function, Property: Identifier { Name: "call" or "apply" } } } call:
            found.AddRange(call.Arguments.Prepend(function).OfType<Identifier>().SelectMany(named => this._named[named.Name]));
            break;
          case CallExpression call:
            found.AddRange(call.Arguments.Prepend(call.Callee).OfType<Identifier>().SelectMany(named => this._named[named.Name]));
            break;
          case NewExpression made:
            found.AddRange(made.Arguments.Prepend(made.Callee).OfType<Identifier>().SelectMany(named => this._named[named.Name]));
            break;
          // A store runs the setter of the key only, a read anything but the setter, a compound assignment both (#3432).
          case MemberExpression member when Binder.KeyOf(member) is { } key:
            found.AddRange(this._keyed[key].Where(candidate => updated.Contains(member)
              || (stored.Contains(member) ? candidate.Member == MemberKind.Setter : candidate.Member != MemberKind.Setter)));
            break;
        }
      }

      return found;
    }

    /// <summary>The properties a node reads, in any function inside it as well where <paramref name="functions"/> is set: any but the target of a plain assignment.</summary>
    public static List<MemberExpression> Reads(Node node, bool functions) {
      var nodes = Descendants(node, functions).ToList();
      var targets = nodes.OfType<AssignmentExpression>().Where(assignment => assignment.Operator == Operator.Assignment).Select(assignment => assignment.Left).ToHashSet();
      return [.. nodes.OfType<MemberExpression>().Where(member => !targets.Contains(member))];
    }

    /// <summary>The nodes inside a node, the node first; into functions inside it, or only into arrow functions, which see the same <c>this</c>.</summary>
    public static IEnumerable<Node> Descendants(Node node, bool functions) {
      yield return node;
      foreach (var child in node.ChildNodes.Where(child => functions || child is not (FunctionExpression or FunctionDeclaration)))
        foreach (var inner in Descendants(child, functions))
          yield return inner;
    }

  }

  /// <summary>
  /// The Arrays a constructor holds that are ordinary: made in the module by an Array literal or <c>new Array(…)</c> and reaching no
  /// code but member reads and calls on them, so that nothing freezes, seals or keeps them from growing. A name of the constructor
  /// holds one where it declares it so; a parameter where the class is not visible outside, nothing but <c>new</c> names the class, and
  /// each <c>new</c> passes there a name its function declares so. Anything else - a field, a global, a parameter of an exported
  /// function, a value from outside - is no such Array. Whether a value reaches <c>Object.freeze</c> is otherwise known only once the
  /// types are, and the fields' first values are settled before.
  /// </summary>
  private sealed class Arrays(Program program) {

    private List<(Node Node, Node? Parent, Node? Function)>? _nodes;

    private Dictionary<Node, Node?>? _enclosing;

    /// <summary>Every node of the file with its parent and the function it is in.</summary>
    private List<(Node Node, Node? Parent, Node? Function)> Nodes => this._nodes ??= [.. Walk(program, null, null)];

    /// <summary>The function each node of the file is in; <see langword="null"/> at the top level.</summary>
    private Dictionary<Node, Node?> Enclosing => this._enclosing ??= this.Nodes.ToDictionary<(Node Node, Node? Parent, Node? Function), Node, Node?>(item => item.Node, item => item.Function, ReferenceEqualityComparer.Instance);

    private static IEnumerable<(Node Node, Node? Parent, Node? Function)> Walk(Node node, Node? parent, Node? function) {
      yield return (node, parent, function);
      foreach (var child in node.ChildNodes)
        foreach (var inner in Walk(child, node, node is IFunction ? node : function))
          yield return inner;
    }

    /// <summary>Whether a receiver in the constructor of a class is an ordinary Array.</summary>
    public bool IsOrdinary(Expression receiver, ClassModel owner) {
      if (receiver is not Identifier { Name: var name } || owner.Constructor?.Function is not { } constructor)
        return false;

      var parameter = constructor.Params.ToList().FindIndex(item => item is Identifier { Name: var named } && named == name);
      if (parameter < 0)
        return this.IsMade((Node)constructor, name) && this.OnlyMembers((Node)constructor, name, null);

      if (owner.IsPublic || !this.OnlyMembers((Node)constructor, name, null))
        return false;

      var uses = this.Nodes.Where(item => item.Node is Identifier { Name: var used } && used == owner.Name && !(item.Parent is ClassDeclaration { Id: var type } && type == item.Node || item.Parent is FunctionDeclaration { Id: var function } && function == item.Node)).ToList();
      return uses.Count > 0 && uses.All(use => use.Parent is NewExpression made && made.Callee == use.Node && made.Arguments.Count > parameter
        && made.Arguments[parameter] is Identifier { Name: var passed } && use.Function is { } caller
        && this.IsMade(caller, passed) && this.OnlyMembers(caller, passed, owner.Name));
    }

    /// <summary>Whether a function declares a name with an Array literal or <c>new Array(…)</c>, and no other way.</summary>
    private bool IsMade(Node function, string name) {
      var declarations = this.Nodes.Where(item => item.Function == function && item.Node is VariableDeclarator { Id: Identifier { Name: var declared } } && declared == name)
        .Select(item => ((VariableDeclarator)item.Node).Init).ToList();
      return declarations.Count == 1 && declarations[0] is ArrayExpression or NewExpression { Callee: Identifier { Name: "Array" } };
    }

    /// <summary>
    /// Whether every use of a name in a function, also in a function inside it, is the object of a member read or call, or an argument
    /// of <c>new</c> of the class <paramref name="made"/> names; the declaration and the parameter aside.
    /// </summary>
    private bool OnlyMembers(Node function, string name, string? made)
      => this.Nodes.Where(item => item.Node is Identifier { Name: var used } && used == name && Inside(item, function)).All(item => item.Parent switch {
        MemberExpression member => member.Object == item.Node,
        VariableDeclarator declarator => declarator.Id == item.Node,
        NewExpression { Callee: Identifier { Name: var type } } creation => made is not null && type == made && creation.Callee != item.Node,
        IFunction parent => parent.Params.Contains(item.Node),
        _ => false
      });

    private bool Inside((Node Node, Node? Parent, Node? Function) item, Node function) {
      for (var at = item.Function; at is not null; at = this.Enclosing[at])
        if (at == function)
          return true;

      return false;
    }

  }

}
