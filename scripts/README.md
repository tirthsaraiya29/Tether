# Tether repository scripts

## Purpose

The scripts directory contains maintainer and developer utilities used to build, inspect, validate, package, or maintain Tether outside the main application runtime. These tools are not automatically shipped to end users. Each script should have a clear input contract, predictable exit status, and a documented relationship to the projects or workflows that invoke it.

## How to use this directory

Before running a script, inspect its arguments, environment-variable requirements, filesystem effects, and network access. Prefer dry-run or validation modes when available. Run scripts from the documented repository root or project directory; do not assume the current working directory is irrelevant. Keep generated outputs outside source directories unless the script explicitly owns those paths.

## Safety and portability

Do not embed credentials, personal machine paths, or local runner assumptions. Scripts that modify files, services, registry state, or system configuration must make the target explicit and should provide a safe failure path. Shell scripts should quote variables and handle errors; PowerShell scripts should use explicit error behavior; Python scripts should validate inputs and avoid logging secrets.

Windows and Linux are both relevant to Tether. If a script is platform-specific, name that requirement clearly rather than allowing it to fail mysteriously on another OS. Avoid requiring Docker or an unlisted runtime unless the script's purpose specifically needs it.

## Validation and maintenance

Test scripts with valid inputs, missing dependencies, malformed arguments, permission denial, and interrupted execution. Update this README when scripts are added, removed, renamed, or change their execution contract. Each script should have its own usage/help text where practical.