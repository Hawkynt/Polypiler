@Layer.core
Feature: Structs as strategies in C# sources
  A struct that implements an interface of the file is a type argument whose members are called directly (#3479).

  Scenario: A static abstract member is the one of the type argument
    Given the file "Bits.cs" with content "public interface IOrder { static abstract int Bit(int value, int index); } public readonly struct Lsb : IOrder { public static int Bit(int value, int index) => (value >> index) & 1; } public readonly struct Msb : IOrder { public static int Bit(int value, int index) => (value >> (7 - index)) & 1; } public static class Bits { public static int First(int value) => At<Lsb>(value, 0) * 2 + At<Msb>(value, 0); private static int At<T>(int value, int index) where T : struct, IOrder => T.Bit(value, index); }"
    When I run "polypiler translate Bits.cs --from csharp --to python --output out"
    Then the exit code is 0

  Scenario: A struct converted to its interface is refused
    Given the file "Boxed.cs" with content "public interface IText { int At(int index); } public readonly struct Text : IText { public int At(int index) => index; } public static class Boxed { public static int First() => Read(new Text()); private static int Read(IText text) => text.At(0); }"
    When I run "polypiler translate Boxed.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "a struct converted to the interface IText"
