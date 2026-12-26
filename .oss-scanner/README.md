# Anthropic OSS Scanner preparation

This directory contains Tether's scanner build environment, threat model, report/patch guidance, and the enrollment configuration payload.

## Enrollment payload

`project.yaml` is staged for copying to `projects/tether/project.yaml` in [anthropics/oss-scanner](https://github.com/anthropics/oss-scanner). It is not itself an enrollment: Anthropic only imports projects submitted through a pull request to that repository.

The primary contact address in the payload is public. It is also published in the repository's SECURITY.md security-contact section.

## Validation sequence

After this preparation change is merged:

1. Wait for the OSS Scanner build-preflight workflow to pass on the exact main-branch revision.
2. In a checkout of anthropics/oss-scanner, copy this `project.yaml` to `projects/tether/project.yaml`.
3. Run `python3 tools/validate.py`.
4. Run `python3 tools/check --no-shell tether` to verify the scanner's image build.
5. Run `python3 tools/check tether` and verify the offline audit shell contains the expected build outputs and tests.
6. Open a PR containing only `projects/tether/project.yaml` and complete Anthropic's enrollment checklist.

The scanner service is free, but acceptance is discretionary. Anthropic verifies core-maintainer status and project eligibility. Its scanner findings are model-generated and are not human-reviewed before delivery; maintainers must triage and verify every report.

## Current limitation

The ChatGPT GitHub connection can prepare and submit changes to Tether, but it does not expose a fork-creation operation for anthropics/oss-scanner. The enrollment PR therefore still needs to be opened from a fork of that repository after this PR is merged and the build is validated.
