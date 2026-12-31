namespace Halcyon.LslDefinitions.Tests
{
    /// <summary>A small definitions file in the shape of the real one: the three sections, the fields the generator reads and some it ignores.</summary>
    internal static class SampleDefinitions
    {
        public const string Source = "# where the copy comes from\nrepository: https://github.com/example/lsl-definitions\nfile: lsl_definitions.yaml\ncommit: abc123\ndate: 2026-01-02\nlicence: MIT, Copyright (c) 2025 Example\n";

        public const string Yaml = @"%YAML 1.2
---
llsd-lsl-syntax-version: 2
enums:
  Thing:
    type: enum
    tooltip: ''
constants:
  ZED:
    tooltip: Last by name.
    type: integer
    value: '0x2'
  ALPHA:
    type: float
    value: '0.5'
    tooltip: First by name.
  NULLISH:
    type: string
    value: ""00000000-0000-0000-0000-000000000000""
  ESCAPED:
    type: string
    value: '\u{FDD2}'
  HIDDEN:
    private: true
    type: integer
    value: '1'
  OLD:
    deprecated:
      use: ZED
    type: integer
    value: '-1'
  OLDER:
    deprecated: true
    type: integer
    value: '3'
  NOTOLD:
    deprecated: false
    type: integer
    value: '4'
  ANGLE:
    type: vector
    value: '<1.0, 2.0, 3.0>'
events:
  state_entry:
    event-id: 1
    arguments: []
    slua-removed: true
    tooltip: Entered.
  touch_start:
    event-id: 2
    arguments:
    - num_detected:
        tooltip: How many.
        type: integer
    tooltip: Touched.
functions:
  llSecond:
    arguments:
    - a:
        type: integer
        tooltip: A.
    - b:
        type: rotation
        slua-type: string | uuid
        tooltip: B.
    energy: 10.0
    return: key
    sleep: 0.0
    tooltip: Second.
  llFirst:
    arguments: []
    return: void
    sleep: 0.2
    tooltip: First.
    slua-deprecated:
      use: first
  llOld:
    arguments: []
    deprecated: true
    return: float
    tooltip: Old.
  llSecret:
    arguments: []
    private: true
    return: void
    tooltip: Hidden.
types:
  integer:
    tooltip: whole
";
    }
}
