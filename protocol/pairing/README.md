# Pairing (J-PAKE)

Implemented once for desktop hosts in `Tether.Shared.Pairing.PakeProtocol`.

## Parameters

- Protocol ID: `JPAKE-v1`
- Auth-key domain: `TETHER-PAIRING-JPAKE-v5-CNSA2-MLKEM1024-MLDSA87`
- Group: NIST 3072-bit prime order (`JPakePrimeOrderGroups.NIST_3072`)
- Digest: SHA-256
- Participant IDs:
  - Host: `TETHER-HOST:<hostFingerprint>`
  - Phone: `TETHER-PHONE:<phoneFingerprint>`

## Auth-key derivation

1. `fullKm = BigIntegers.AsUnsignedByteArray(keyingMaterial)`
2. `km = SHA256(fullKm)`, then zero `fullKm`.
3. `authKey = HMAC-SHA256(km, AuthKeyDomain || transcriptHash || requestId || hostSpkiDer || phoneSpkiDer)`
4. Zero `km`.

## Wire DTOs

- `PakeRound1Wire`: `participantId`, `gx1`, `gx2`, `zkp1[]`, `zkp2[]`
- `PakeRound2Wire`: `participantId`, `a`, `zkpX2s[]`
- `PakeRound3Wire`: `participantId`, `macTag`

All numeric fields except `macTag` are base64-encoded unsigned big-endian byte arrays; `macTag` is base64-encoded `BigInteger.ToByteArray()`.
