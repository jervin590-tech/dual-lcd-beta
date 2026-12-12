# Trofeo screen driver signing

This beta ships a self-signed catalog (`TrofeoInfSigning = SelfSignedBeta`). The helper creates a two-year code-signing certificate on the PC, signs `dual-lcd-trofeo.cat`, and imports it into LocalMachine TrustedPublisher so `pnputil /add-driver /install` can bind USB\VID_0416&PID_5408 and USB\VID_0416&PID_5409 only.

The device interface GUID is fixed at `{7E2A9C14-5B63-4F08-A1D7-6C8E0F3B24A9}` in both the INF and `TrofeoDriver.InterfaceGuid`.

## Public release

Public builds should switch `PrereqCatalog.TrofeoInfSigning` to attestation:

1. Sign the catalog with an EV code-signing certificate.
2. Submit the driver package through Microsoft Partner Center for Windows Hardware attestation signing.
3. Ship the Microsoft-signed catalog. Do not import a per-PC self-signed root.
4. Memory Integrity / HVCI then accepts the driver without a test certificate.

`0416:5302` and every `33C3` device stay on the inbox driver. They are never bound by this INF.
