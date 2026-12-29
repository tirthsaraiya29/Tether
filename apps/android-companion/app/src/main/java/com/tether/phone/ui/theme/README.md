# Android visual theme tokens

## Purpose

This package defines the visual language used by Tether's Compose UI. Theme tokens should make screens consistent and maintainable by centralizing color, typography, and theme composition rather than duplicating styling values throughout feature screens.

## File guide

- **Color.kt** — defines the app's color palette and named color values. Keep semantic roles clear and ensure important state distinctions remain readable in light and dark surfaces.
- **Theme.kt** — composes the Material/Compose theme and applies the project's color and typography scheme to the UI tree.
- **Type.kt** — defines typography styles and text hierarchy used by shared components and screens.

## Design and accessibility

Use semantic tokens instead of hard-coded colors in individual screens. Keep contrast adequate, respect font scaling, and ensure warnings or trust states are not communicated by color alone. Avoid introducing one-off styling that breaks consistency across screens.

## Validation

Preview and build the app in light and dark themes, check large font scales, and inspect key screens on compact and expanded displays. Verify dialogs, cards, terminal output, and security warnings remain legible. Update this README when the theme token set or composition changes.