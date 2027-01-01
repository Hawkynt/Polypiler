@EndToEnd @Layer.jvm
Feature: Volatile accesses on the JVM
  A load or store through a volatile view (#2049) is a call of the method getVolatile or setVolatile of the view
  (#3279), which calls the one of its name on a static final VarHandle of the array type, made in the class
  initializer with MethodHandles.arrayElementVarHandle, from Java 9 (classfile 53) on. javap -c of the two classes
  shows the calls.

  Scenario: Two equal stores both stay
    Given the C++ function "void send(volatile unsigned char* reg) { *reg = 4; *reg = 4; }"
    When it is translated to JVM bytecode
    Then the function calls setVolatile of the view twice, which stores through the VarHandle
