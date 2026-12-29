# Linux installation and removal

## Purpose

This directory contains the Linux-specific installation path for Tether's daemon and its operating-system integration. It is responsible for placing the daemon and supporting files, setting ownership and permissions, registering systemd integration, and providing a predictable upgrade and removal experience.

## Deployment responsibilities

Coordinate installer paths and service configuration with Tether.LinuxDaemon and its systemd unit. The daemon must run with only the privileges and filesystem access it needs. User trust records and configuration should survive ordinary upgrades; destructive reset behavior must be explicit and separate from normal uninstall or upgrade.

The installer should detect unsupported prerequisites and report them clearly. Do not assume all Linux distributions use the same package manager, SELinux policy, filesystem layout, or desktop environment. Keep distro-specific behavior isolated and documented.

## SELinux

The selinux/ child directory contains policy support for enforcing systems. Policy must be scoped to the daemon's actual executable, data paths, sockets, and required operations. Avoid broad allow rules used only to suppress denials.

## Validation

Test clean install, repeat install, upgrade, interrupted install, rollback, service enable/start/stop/restart, permission changes, uninstall, and preservation of user data. Test SELinux-enforcing behavior where supported. Inspect systemd journal output and ensure no secrets are logged.