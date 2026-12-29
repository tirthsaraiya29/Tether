# Android Gradle support files

## Purpose

This directory contains Gradle infrastructure used by the Android companion build. It is build tooling rather than application runtime code. Changes can affect dependency resolution, reproducibility, plugin compatibility, and every generated Android variant.

## Ownership

Keep the Gradle wrapper and its supporting configuration aligned with the Gradle version declared by the Android project. Do not manually replace wrapper files with arbitrary downloads or commit local Gradle caches. Wrapper changes should be intentional, reviewed, and tested on supported developer and CI environments.

## Reproducibility and safety

Do not commit credentials or machine-specific repository configuration. Keep dependency repositories explicit and use the project's version catalog/build configuration as the source of truth for versions. Avoid adding dynamic dependencies that make the same commit resolve to different artifacts over time.

## Validation

Run the wrapper from a clean checkout, verify wrapper distribution resolution, and build the Android module. Test on Windows and Linux where both environments are supported. Update this README when wrapper or Gradle infrastructure changes.