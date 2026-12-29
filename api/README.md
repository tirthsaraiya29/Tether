# Tether website API

## Purpose and deployment boundary

This directory contains the serverless API endpoint used by the Tether project website. It is separate from the local device-to-device communication protocol: it does not carry remote-control traffic, pairing messages, file-transfer payloads, or host authentication. The API is deployed as part of the website hosting environment and should remain a narrow public-facing boundary.

## File guide

- **`submit.js`** — implements the website submission endpoint. It receives the website's supported submission payload, validates and normalizes the incoming fields, applies server-side policy, and forwards or records the accepted request through the configured service integration. The browser is an untrusted caller: client-side validation is useful for usability but must never be the only validation layer.

## Security and operational expectations

Validate method, content type, payload size, required fields, string lengths, and allowed values before processing. Reject malformed or unexpected input with stable status codes and non-sensitive messages. Do not reflect arbitrary input into HTML, logs, or downstream queries without context-appropriate escaping. Apply abuse controls where the endpoint's deployment configuration supports them, and avoid turning a public form into an unrestricted proxy.

Secrets and service credentials belong in the hosting platform's environment configuration, not in this directory or browser code. Keep CORS behavior intentional and minimal. Avoid returning internal exception messages, provider responses, stack traces, or configuration details to callers.

## Integration and validation

The website frontend is the client of this endpoint; deployment configuration supplies its environment. Changes to request fields must be coordinated with the form or client code that submits them. Test valid submissions, missing fields, wrong methods, oversized bodies, invalid encodings, provider failures, rate limiting, and unexpected downstream responses. Check both the HTTP response and server logs, ensuring that logs do not expose private user data or credentials.

This endpoint is not a substitute for the Tether host's authenticated TLS control channel. Keep website concerns and local-network device security separate.