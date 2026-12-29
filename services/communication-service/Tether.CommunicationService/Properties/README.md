# Windows service launch configuration

## Purpose

This directory contains Visual Studio/.NET launch configuration used when developing and debugging the Windows CommunicationService project. It is development tooling, not a production service configuration or a source of secrets.

## File guide

- **launchSettings.json** — defines local development launch profiles and environment settings used by supported tooling. It can influence how the service is started from an IDE or command line, but it does not replace the installed Windows service configuration.

## Safety and portability

Do not commit passwords, tokens, machine-specific paths, private certificate locations, or developer-specific environment values. Keep launch profiles reproducible and limited to development needs. Do not assume a launch profile is consumed by the production installer or by systemd on Linux.

## Validation

Run the project through the documented development launch path and confirm that environment overrides do not change production defaults. Build the service independently of the launch profile to ensure CI and release builds remain reproducible. Update this README when launch profiles or their purpose change.