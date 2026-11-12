## Summary

<!-- Describe the change and its user-visible effect. -->

## Verification

- [ ] `mise run test`
- [ ] `mise run integration` (when changing service-backed integration behavior)
- [ ] `mise run grammar-check` (when changing grammar or generated parser inputs)
- [ ] `mise run audit` (when changing dependencies)

## Compatibility

- [ ] LSL semantics, bytecode, host interfaces, and serialized state remain compatible.
- [ ] Any intentional compatibility change is documented in an ADR and migration notes.

