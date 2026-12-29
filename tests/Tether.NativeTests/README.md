# Windows native test project

## Purpose

This project contains tests for Tether's native Windows components, especially code that cannot be adequately validated through managed .NET tests. It exists to cover C/C++ interfaces, COM lifecycle, native resource handling, and the Windows Credential Provider boundary.

## What belongs here

Add tests for native helper behavior, GUID and registration contracts, serialization boundaries, memory/resource ownership, error paths, and provider behavior that can be isolated from LogonUI. Keep tests independent of a developer's actual Windows sign-in configuration.

## Test safety

Credential Provider and sign-in-path changes must be tested on disposable VMs or controlled test machines. Never disable standard Windows credential providers or test unregistration/recovery on the only machine available. Avoid embedding real credentials or relying on a production user profile.

## Validation

Build and run this project with the supported Windows native toolchain. Cover malformed input, allocation/cleanup, COM reference lifetime, service/helper disconnect, unavailable phone, and fallback to ordinary Windows sign-in. Pair native test results with the actual installer/provider registration test because unit tests alone cannot prove that LogonUI loads the deployed DLL correctly.