# Tether patch guidelines

1. Fix the root cause at the trust boundary; do not suppress the finding or weaken validation.
2. Preserve fail-closed behavior for authentication, authorization, cryptographic verification, and privilege transitions.
3. Never add plaintext, legacy, classical-only, unsigned, or unauthenticated fallback paths.
4. Keep shared protocol changes consistent across Android, Windows, and Linux; document platform-specific limitations.
5. Add a regression test that fails before the fix and passes after it. Cover malformed, truncated, replayed, stale, and boundary inputs where relevant.
6. Keep patches minimal and auditable. Avoid unrelated refactors, generated artifacts, dependency upgrades, and release-signing changes.
7. Never modify production keys, secrets, signing pins, credential stores, or user data in tests.
8. Run the narrowest relevant test, then the affected platform suite. State any test that could not be executed.
9. Do not claim a vulnerability is fixed until regression tests and relevant build/test checks pass.
