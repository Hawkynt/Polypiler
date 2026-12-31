@EndToEnd @Layer.native
Feature: C++ methods of one slot write into the array of the caller
  C++ passes the parameters of an overridden method alike. Where one of the methods gives its parameter another
  value, the array is shared with the caller, so that what the others write is not written into a copy.

  Scenario: One method of a slot gives its parameter another value
    Given the C# class body "public class Calm { public virtual int Next(int[] a) { a[0] += 5; return a[0]; } } public sealed class Other : Calm { public override int Next(int[] a) { a = new[] { 70, 71 }; a[0]++; return a[0]; } } public static int F(int i) { Calm c = new Calm(); if (i == 1) c = new Other(); var t = new[] { i, 2 }; var a = c.Next(t); return a * 100 + t[0]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "std::shared_ptr<std::vector<std::int32_t>>"
    And the program prints "707" for 2

  Scenario: No method of a slot gives its parameter another value
    Given the C# class body "public class Calm { public virtual int Next(int[] a) { a[0] += 5; return a[0]; } } public sealed class Other : Calm { public override int Next(int[] a) { a[0] += 7; return a[0]; } } public static int F(int i) { Calm c = new Calm(); if (i == 1) c = new Other(); var t = new[] { i, 2 }; var a = c.Next(t); return a * 100 + t[0]; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ does not contain "std::shared_ptr<std::vector"
    And the program prints "707" for 2
