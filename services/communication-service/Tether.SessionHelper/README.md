# Windows interactive-session helper

## Purpose

Tether's Windows service runs outside the interactive user's desktop session. Windows isolates services from the user desktop, so operations that require the logged-in user's session need a separate helper process. This project provides that bridge while keeping privileged service orchestration and user-session interaction as distinct responsibilities.

## Runtime boundary

The CommunicationService coordinates the helper and sends only the operations required by the supported protocol. The helper executes within the intended interactive session and returns structured results over the defined IPC contract. Do not move service secrets or unrestricted privileged operations into the helper, and do not assume that a message is trustworthy merely because it arrived through a local pipe.

## File and asset layout

- **Project source and project file** — implement the helper process, its startup/lifecycle, and the platform integration required in the user session.
- **assets/** — contains helper-owned packaged resources. Keep resource changes synchronized with the project build and installer packaging.

Consult the child directory README for asset details and the project file for exact compile and packaging inputs.

## Security requirements

Authenticate the service/helper relationship, validate message origin and structure, constrain allowed operations, and bind requests to the expected user/session. Reject malformed, stale, replayed, or unauthorized IPC requests. Avoid logging authentication material or private user data. Handle user logoff, session switch, helper crash, service restart, and pipe closure without leaving orphan processes or stale authorization.

## Validation

Build the helper and its service caller together. Test standard user sessions, locked sessions, multiple users, fast user switching, logoff during an operation, helper crash/restart, invalid IPC payloads, and service shutdown. Changes to the IPC schema must be coordinated with shared DTOs and both ends of the pipe.