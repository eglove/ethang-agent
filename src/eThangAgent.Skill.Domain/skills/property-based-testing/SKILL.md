---
name: property-based-testing
description: State a property that must hold for all inputs and let a generator search for the counterexample — the falsifiable prediction for parsers, invariants, and round-trips. Use when a contract must hold for every input, when a bug was found by one example, or when a refactor must preserve behavior.
---

# Property-Based Testing

## Overview

This carries the prediction leg of the scientific loop for claims that quantify over inputs.
An example test asserts one input; a property asserts the contract for every input and hands
the search to a generator. The counterexample the generator finds is the falsifying evidence,
and the shrinker reduces it to the smallest input that still fails.

**Core principle: a property is a prediction with a quantifier.** "For all inputs,
decode(encode(x)) == x" is a claim one input can refute, and the generator's job is to find
that input. A property that no input could refute is not a prediction — it is a restatement of
the code, and it proves nothing.

## When to Use

- A function's contract must hold for all inputs: parsers, serializers, codecs, normalizers.
- A bug was found by one example — generalize the example to the property that would have
  caught it.
- A refactor must preserve behavior — the property is the invariant that must survive the
  transform.
- A claim of the shape round-trip, idempotence, invariant, oracle, or totality.

**When not to use:** a single named case is the whole contract. An example test is clearer,
faster, and names the behavior; write that instead.

## The Loop

1. **State the property** — one sentence, quantified: "for all X, P(X)".
2. **Write the property test** in the project's existing framework.
3. **Run it** — the generator searches; the shrinker reduces any failure.
4. **Read the counterexample** — the smallest input that refutes the property.
5. **Decide** — is the property wrong, or the code? Fix the one that is.
6. **Keep the counterexample** — as an example test beside the property, so the regression has
   a name.

## The Property Catalogue

| Property | Shape | Example |
| --- | --- | --- |
| Round-trip | decode(encode(x)) == x | JSON, base64, URL, serialization |
| Idempotence | f(f(x)) == f(x) | normalization, trimming, sorting |
| Invariant | P(f(x)) holds | length preserved, order preserved, sum unchanged |
| Oracle | f(x) == reference(x) | a slow but obviously-correct model |
| Totality | f never throws on valid input | parsers, validators |
| Commutativity | f(a, b) == f(b, a) | merging, combining, set operations |

## The Framework Is the Project's, Not the Harness's

The harness ships no property-testing package and assumes nothing about the project. Detect
the framework the project already uses and write the property in it; add the smallest thing
that fits the language only when the project has none.

| Language | Framework |
| --- | --- |
| C# / .NET | CsCheck, FsCheck, Hedgehog |
| TypeScript / JavaScript | fast-check |
| Python | Hypothesis |
| Rust | proptest, quickcheck |
| Java / Kotlin | jqwik |
| Go | gopter, rapid |
| Haskell | QuickCheck, Hedgehog |

## Generators

- Start with the framework's default generator and constrain it to the domain: a parser's
  input is a string, a codec's input is a value of the type.
- Boundary values are where bugs live: empty, one element, the maximum, the minimum, the
  character that needs escaping.
- A generator that cannot produce the failing input is a property that cannot fail. Check
  that it can.

## Anti-Patterns

- A property that restates the implementation — a second copy of the code, not a contract.
- A generator that only produces valid inputs when the bug is in the invalid ones.
- A property that never shrinks — the counterexample is unreadable and the fix is a guess.
- A property with no falsifying check — it is a claim, not a prediction.

## Integration With the Loop

- **The ledger**: a property is a `record-prediction`; `falsifiedBy` is the command that runs
  the property test; the counterexample is the `evidence` for a `refuted` verdict.
- **TDD**: an example test is the prediction for a named case, a property test the prediction
  for every case. Use both — the example names the behavior, the property guards it.
- **Debugging**: a bug found by one example becomes a property that would have caught it.
- **Verification**: a property run that passes is the evidence for a "for all inputs" claim;
  a counterexample is a refutation.
}
