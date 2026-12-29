# Android companion documentation

## Purpose

This directory contains Android-specific design and implementation notes that support the Kotlin application. It documents how the phone client behaves and how its source/resources are organized without duplicating the repository-wide setup guide.

## Documentation areas

- **Architecture documentation** — explains Android-to-host connection, discovery, TLS, pairing, identity pinning, and protocol behavior. Keep these documents synchronized with the Kotlin client and both host implementations.
- **resources/** — documents Android resource inventories and the mapping between source-set resources and the actual Android resource directories. These files are documentation aids, not resources compiled into the APK.
- **source-sets/** — explains how normal, bypass, normal-debug, and bypass-debug resource trees are organized and merged by Gradle.

## Accuracy requirements

Distinguish current implementation from planned behavior. State Android API requirements and hardware-backed key constraints precisely. Do not imply that every device supports StrongBox or that emulator behavior proves hardware-backed security. Do not describe local discovery as authentication or a TLS connection as completed pairing.

## Maintenance

When Gradle source sets, SDK levels, key aliases, protocol versions, signing requirements, or Android permission behavior change, update the relevant document in the same change. Check all relative links and ensure resource documentation remains outside the compiled app/src/main/res tree.