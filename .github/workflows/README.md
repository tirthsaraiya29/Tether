# GitHub Actions workflows

## Purpose and responsibility

This directory defines Tether's automated build, verification, security-review, release, retention, and repository-maintenance pipelines. A workflow is executable project policy: its triggers determine when work runs, its permissions determine what automation can change, and its job graph determines which platform builds and checks must pass before an artifact or release is trusted.

These files do not implement Tether's runtime features. They orchestrate the tools that compile and inspect the Android companion, Windows host components, Linux daemon, native Credential Provider, installers, and supporting repository assets.

## Workflow inventory

- **`artifact-retention.yml`** — applies repository artifact-retention policy. Changes affect how long CI outputs remain available for debugging and release traceability.
- **`codeql.yml`** — configures CodeQL analysis. Preserve language coverage, build-mode assumptions, permissions, and upload behavior.
- **`cross-platform-ci.yml`** — primary cross-platform validation pipeline. It coordinates platform-specific builds and tests. Its Windows routing distinguishes trusted main/manual/release work from pull-request work: the self-hosted `tether-asus-windows` runner is considered only for eligible trusted runs when runner discovery is available; other cases use GitHub-hosted Windows. Android work remains on GitHub-hosted Ubuntu. Do not merge these runner responsibilities or route untrusted pull-request code onto a personal runner.
- **`oss-scanner-preflight.yml`** — runs the preflight for the repository's OSS scanner configuration and supporting inputs.
- **`tether_analytics.yml`** — schedules or triggers repository analytics collection.
- **`tether_security_audit.yml`** — coordinates the project's security-audit workflow. Preserve its reporting, gating, and artifact-handling semantics.
- **`versioned-build.yml`** — orchestrates version-aware release builds and packaging. Keep version extraction, tag validation, platform build dependencies, signing, and release publication consistent.

## Design constraints

Use least-privilege `permissions` at workflow and job level. Pin third-party actions to reviewed immutable references where the repository policy requires it. Treat pull-request content, artifacts, workflow inputs, branch names, and downloaded release metadata as untrusted until validated. Do not expose secrets to jobs that do not need them. Avoid printing credentials or signing material in diagnostic output.

Runner selection is a security boundary, not just a performance optimization. Self-hosted execution must remain restricted to trusted events and protected refs. A missing runner-status token, API failure, or unavailable personal runner must lead to the documented GitHub-hosted fallback rather than a stuck or unsafe job.

## Validation and change procedure

For workflow changes, inspect the complete job dependency graph and all affected triggers. Validate YAML syntax, expression contexts, permissions, runner labels, artifact names, and output wiring. Use manual dispatch or a safe test branch for behavior that cannot be established by static inspection. After changes, inspect the resulting run and its job logs rather than treating a successful workflow-file commit as proof that the pipeline works.

Update this README whenever workflows are added, removed, renamed, or materially change their responsibilities. Keep platform-specific build details in the relevant workflow and project documentation.