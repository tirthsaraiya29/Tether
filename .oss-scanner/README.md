# OSS scanner preflight configuration

## Purpose

This directory contains Tether's repository-local configuration and policy documents for the OSS scanner preflight. The scanner is a repository hygiene and release-readiness check; it is not part of the installed Tether application and must not be treated as a runtime dependency.

The files form one configuration unit. The Docker image defines the scanner environment, the project manifest identifies the repository and scan inputs, the threat model provides security context, and the report/patch guidance defines how findings are interpreted and remediated.

## File-by-file guide

- **`Dockerfile`** — builds the scanner execution environment. Review base-image provenance, package installation, pinned tool versions, non-root execution, filesystem access, and network behavior. Keep the image reproducible and avoid embedding credentials.
- **`project.yaml`** — declares project metadata and scanner configuration. Treat paths, exclusions, tool settings, and policy thresholds as executable inputs: an overly broad exclusion can hide real findings, while an invalid path can cause preflight failures.
- **`threat_model.md`** — records Tether's assets, trust boundaries, adversaries, attack surfaces, and security assumptions. Keep it aligned with the actual Windows, Linux, Android, network, pairing, update, and privileged-operation architecture.
- **`report_guidelines.md`** — defines how scanner results should be classified, evidenced, and reported. It should distinguish confirmed vulnerabilities from suspicious patterns, false positives, and documentation-only observations.
- **`patch_guidelines.md`** — defines remediation expectations. Fixes should address root causes, preserve platform parity, add regression coverage, and avoid weakening authentication or recovery behavior to silence a finding.

## How preflight fits into CI

The workflow in `.github/workflows/oss-scanner-preflight.yml` consumes this directory. The scanner should run against the intended checkout and use the declared project configuration. A successful preflight means the scanner setup and required checks completed; it does not, by itself, prove that Tether is vulnerability-free or replace independent security review.

## Safe maintenance

When changing the manifest, verify every referenced path against the repository tree and confirm that exclusions are narrow, justified, and documented. When changing the Dockerfile, rebuild from a clean environment and check that tools are installed reproducibly. When changing the threat model, trace each claim to the current implementation rather than describing planned behavior as shipped behavior.

Validate the preflight workflow after changes, inspect its logs and exit status, and confirm that errors are actionable. Never commit API keys, scanner tokens, private reports, or machine-specific paths.