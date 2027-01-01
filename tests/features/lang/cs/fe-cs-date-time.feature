@Layer.core
Feature: DateTime and TimeSpan in C# sources
  The C# frontend imports DateTime and TimeSpan as structs the module declares (#4206), a number of ticks and
  what is computed from it, and refuses what needs a clock, a time zone, a calendar or a text.

  @EndToEnd
  Scenario: The time of an MS-DOS directory entry
    Given the C# method "public static int F(int d) { var t = new System.DateTime(1980 + (d >> 9), (d >> 5) & 15, d & 31).AddDays(1); return t.Year * 10000 + t.Month * 100 + t.Day; }"
    When it is translated and node calls F(10332)
    Then the result is 20000229

  Scenario: The module declares the struct its source uses
    Given the file "Entry.cs" with content "using System; public sealed class Entry { public DateTime? LastModified { get; init; } }"
    When I run "polypiler translate Entry.cs --from csharp --to csharp --output out"
    Then the exit code is 0
    And the file "out/EntryModule.cs" contains "public readonly struct DateTime"
    And the file "out/EntryModule.cs" contains "cs-date-time"

  Scenario: The clock is refused
    Given the file "Clock.cs" with content "using System; public static class Clock { public static int Year(int n) => DateTime.UtcNow.Year + n; }"
    When I run "polypiler translate Clock.cs --from csharp --to python --output out"
    Then the exit code is 3
    And stderr contains "System.DateTime.UtcNow"
