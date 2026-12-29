# Windows host capability adapters

## Purpose

The capability package translates approved Tether operations into Windows-specific host actions. It is the boundary between protocol-level capability requests and operating-system APIs. The phone UI can request an operation, but this layer and its callers must still verify that the device is trusted, the capability was granted, the session is valid, and the host policy allows the operation.

## File guide

- **`CapabilityManager.cs`** — central capability coordination and dispatch. It defines which operations are available and connects requests to the appropriate host implementation. Keep capability names and availability consistent with Android and the shared protocol contracts.
- **`HardwareExecutor.cs`** — executes supported hardware/system actions through Windows facilities. Validate action identifiers and parameters, use bounded execution, and return explicit unsupported or denied results rather than silently succeeding.
- **`LaptopStateCollector.cs`** — gathers host state for the phone's device overview. Treat collected information as read-only telemetry; avoid leaking unnecessary user data, process arguments, or sensitive paths.
- **`WindowsAdminManager.cs`** — implements supported Windows administration operations. This code is privileged or security-adjacent: validate every request independently, constrain command and argument construction, and preserve auditability and error reporting.

## Integration and security

The protocol router receives messages and enforces the outer authorization boundary. This package implements the operation-specific checks and platform calls. Shared request/response DTOs define the wire contract; the Android screens render the returned state. Keep these layers separate so a UI change cannot accidentally grant host privileges.

Never execute arbitrary command strings when a typed operation or allowlisted argument model is available. Do not assume that a trusted phone should have every capability enabled. Fail closed for malformed parameters, stale sessions, unavailable APIs, and denied permissions.

## Validation

Test each operation with valid, invalid, missing, oversized, and out-of-range parameters. Include standard-user and elevated contexts, unavailable hardware, service restart, timeout, cancellation, and partial failure. Confirm that unsupported operations are reported honestly and that no sensitive values are written to logs.