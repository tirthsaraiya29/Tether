# Repository automation scripts

## Purpose and boundary

This directory contains executable repository-maintenance automation that is invoked by GitHub workflows or maintainers. Its current Python entry point, `submit_advisories.py`, is part of Tether's security-reporting and advisory-submission process. It is not application runtime code and must not be imported into the Android, Windows service, Linux daemon, or installer projects.

## File guide

- **`submit_advisories.py`** — coordinates the preparation and submission of security advisory information to the configured external reporting endpoint. Treat it as a privileged automation client: it can transmit security-sensitive metadata and may use repository or service credentials supplied by the workflow environment. Review its input validation, API response handling, retry behavior, redaction, and exit codes together whenever changing the submission flow.

## Execution and integration

The script is expected to run in an automation context with explicitly supplied environment variables and narrowly scoped credentials. The calling workflow owns trigger conditions, job permissions, secret availability, and execution identity. The script owns request construction and response interpretation. Keep those responsibilities separate: do not broaden workflow token permissions to compensate for missing validation in the script, and do not place credentials in command-line arguments, checked-in configuration, logs, or generated reports.

Changes to payload fields or endpoint behavior can break the reporting contract even when the Python code still runs. Keep request schemas, API version assumptions, status-code handling, and failure messages aligned with the workflow that invokes the script.

## Validation and maintenance

- Run Python syntax/compile checks and the repository's applicable lint or static checks.
- Exercise success, rejected-input, authentication failure, rate-limit, server-error, malformed-response, and network-timeout paths with test credentials or mocked responses.
- Confirm logs contain enough context to diagnose failures without printing tokens, private report contents, or other sensitive data.
- Verify the invoking workflow still supplies the exact expected environment and permissions.

Update this README when the script's entry points, external service contract, required environment, or workflow caller changes. Never document live secret values.