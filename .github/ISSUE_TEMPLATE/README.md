# GitHub issue intake templates

## Purpose

This directory contains the issue forms and configuration used to collect structured feedback about Tether. GitHub renders these YAML files into guided issue forms. They define the information maintainers receive, not the application's runtime behavior.

## Form guide

- **01-bug-report.yml** — collects reproducible defect reports. Keep fields focused on expected versus actual behavior, affected Tether version, host platform, Android version, logs or evidence, and reproduction steps. Do not ask reporters to publish passwords, pairing codes, private keys, tokens, or unredacted personal data.
- **02-feature-request.yml** — collects proposed capabilities and the problem they solve. Ask for platform impact and constraints without promising that every request will be implemented.
- **03-appreciation.yml** — provides a low-friction way to share positive feedback or acknowledge work. Keep it separate from bug and feature intake so it does not distort triage.
- **config.yml** — configures the issue-form chooser and any external links or blank-issue behavior.

## Maintenance and privacy

Field identifiers are part of the submitted issue body contract. Renaming them can affect triage automation, saved searches, and maintainer expectations. Keep labels and required fields understandable, and avoid collecting unnecessary personal information. Issue templates are public-facing; never put secrets, private repository details, or internal credentials in them.

## Validation

Check YAML syntax and inspect the rendered form in a test repository or branch before merging. Confirm that required fields are truly necessary, links are valid, and the form works on mobile. Update this README when a form is added, renamed, or materially changes its intake purpose.