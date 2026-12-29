# communication-service

## Purpose

Platform communication processes and the Windows interactive-session helper. Windows and Linux have separate host implementations, while the helper bridges privileged Windows service operations into the logged-in desktop session.

## Structure

This directory is a structural boundary in the Tether repository. It groups child packages/source sets rather than owning a separate runtime by itself. The nearest child README documents the files and implementation responsibilities at the next level.

## Requirements and impact

- **Build/runtime owner:** the parent project and its build configuration determine how these child directories are compiled, packaged or deployed.
- **Dependencies:** follow the child README and parent project references for concrete platform APIs, shared contracts and runtime services. Do not assume a source set or resource folder is included in every build variant.
- **Change impact:** moving files between these directories can change package namespaces, Gradle source-set inclusion, resource merging, test execution or deployment packaging. Preserve those boundaries when adding or moving files.
- **Validation:** run the owning project build and the tests for the affected source set, then the relevant cross-platform CI checks where shared protocol or security contracts are involved.

## Child directories

- `Tether.CommunicationService/`
- `Tether.LinuxDaemon/`
- `Tether.SessionHelper/`
