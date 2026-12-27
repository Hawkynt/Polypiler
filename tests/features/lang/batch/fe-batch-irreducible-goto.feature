@Layer.core @EndToEnd
Feature: Irreducible GOTO flow in Batch
  The Batch frontend hands its label graph to the shared structurer as DIR (#2209, #2226): a reducible
  graph comes back as loops and ifs, and a loop with two entries as one dispatch loop with PLY4103 rather
  than the refusal "irreducible control flow". The cmd profile reads integers and reports by status, so
  the fixture records the order its loop ran in as a decimal trace: entered at :A it is 123, at :B 23.

  Scenario: Two entries into one loop translate
    Given the Batch fixture irreducible-goto.bat, which enters its loop at :A when entry is 1 and at :B when entry is 2
    When it is translated to C# under the cmd profile
    Then PLY4103 reports the dispatch form
    And the native and translated results are both 123023

  Scenario: A structured script keeps its structure
    Given a Batch kernel with one forward "goto end"
    When it is translated to C# under the cmd profile
    Then the translated result is 1
    And no dispatch loop is produced
