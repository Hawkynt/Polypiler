// Sealed hierarchies (Java 17): sealed, non-sealed and permits as contextual keywords.
public sealed interface Sealed permits Sealed.Leaf, Sealed.Open, Sealed.Branch {
  final class Leaf implements Sealed { }
  non-sealed class Open implements Sealed { }
  sealed class Branch implements Sealed permits Branch.Twig { }
  final class Twig extends Branch { }
}
