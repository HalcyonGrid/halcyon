# Source guidance

- Keep changes compatible with the runtime and compiler behavior described in
  `../../docs/architecture.md`.
- Treat public interfaces, syscall names, bytecode values, and serialization
  contracts as compatibility-sensitive. Check in-repository callers and
  fixtures before changing them; document intentional breaking changes in an
  ADR and migration notes.
- Preserve the distinction between compiler front ends, bytecode generation,
  the interpreter, and host-provided syscall/listener implementations.
- Avoid adding dependencies to the runtime library unless required. Use
  maintained packages compatible with the selected .NET target.
- Do not hand-edit generated lexer/parser code as the source of truth. Make
  grammar changes in `grammar/` and follow `grammar/AGENTS.md`.
- Keep tests focused on observable language semantics, bytecode behavior,
  runtime state, and compatibility. Add service-backed integration tests only
  where a real service boundary exists.

