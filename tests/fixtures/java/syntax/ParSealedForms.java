// sealed before each kind of token that makes it a modifier.
sealed interface ParSealedForms permits A, B, C, D { }
sealed abstract class A implements ParSealedForms permits E { }
final class E extends A { }
@SuppressWarnings("x") sealed @Deprecated interface B extends ParSealedForms permits F { }
non-sealed interface F extends B { }
sealed non-sealed interface C extends ParSealedForms { }
public sealed static final class D implements ParSealedForms { }
