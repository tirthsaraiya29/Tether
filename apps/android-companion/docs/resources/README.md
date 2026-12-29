# Android resource documentation index

## Purpose

This directory documents the Android resource tree and its source-set-specific organization. It exists to make resource ownership and packaging visible to maintainers without placing Markdown files inside Android's compiled resource directories.

## Resource map

The child directories describe resource categories such as drawable assets, mipmap launcher icons, values XML, XML configuration, and resources that belong to specific Gradle flavors/build types. Use the nearest README to understand the intended contents and the corresponding Android resource qualifier.

## Important distinction

These are documentation directories. They are not the actual Android resource source directories and should not be copied into app/src/main/res. The Gradle build consumes the real resource files under the app module's source sets. Moving or renaming a resource can affect resource merging, generated identifiers, launcher behavior, manifest references, and which APK variants contain the resource.

## Validation

Check the resource path and qualifier, inspect the merged resources for affected variants, and build normal/bypass debug and release APKs when source-set placement changes. Update the relevant child README whenever a resource category or source-set mapping changes.