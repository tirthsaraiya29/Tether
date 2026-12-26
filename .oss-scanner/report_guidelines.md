# Tether security report guidelines

- Report Tether-owned vulnerabilities with a concrete impact and plausible attacker path.
- Include file/symbol, affected platform/version, prerequisites, trust boundary, reproduction, impact, and severity rationale.
- Distinguish unauthenticated remote, paired-device, local-unprivileged, and administrator/root attacker positions.
- Prioritize authentication bypass, privilege escalation, code execution, credential/key exposure, authorization flaws, protocol downgrade/replay, and arbitrary file access.
- Distinguish classical ECDSA TLS authentication from the hybrid X25519 + ML-KEM-1024 application handshake. Do not label the whole transport post-quantum.
- Do not flag AES-256-GCM as a PQC issue solely because it is symmetric.
- Do not report dependency CVEs unless Tether's integration makes them exploitable.
- Do not elevate speculative issues or style concerns without demonstrated impact.
- Findings are model-generated and require maintainer verification before remediation or disclosure.
