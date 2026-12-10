# The legacy server contract (OpenAPI)

`Majik.Server` and its OpenAPI document, kept only while the server builds. The rules an agent must follow are in `CLAUDE.md`; this file is the detail. Edit this file, not `CLAUDE.md`, when a change alters what it says.

The portal is deprecated; this contract is kept only while `Majik.Server` builds. `Majik.Server` emits its OpenAPI document at `/openapi/v1.json` (`AddOpenApi()` + `MapOpenApi()` in `Program.cs`). The deprecated portal committed that document as `majik.portal/openapi.json` and regenerated its Angular client from it; do not regenerate the portal's client.

`Majik.Server.Tests/OpenApiContractDriftTests.cs` is the **contract-drift gate**: it GETs `/openapi/v1.json` on an in-process test host, normalizes it (sorted keys; the volatile `servers` host and `info.version` stripped), and diffs against the committed snapshot `Majik.Server.Tests/Snapshots/openapi/` (one file for each schema and each path, `document.json` for the rest; #4898). Any DTO / event / endpoint change that alters the contract fails this test in core CI at PR time. A change to `Majik.Core.Api` also affects the desktop client: call that out in the item and pull request.

When this gate fails (or you intentionally change the contract), regenerate the folder with `MAJIK_REGEN_OPENAPI=1` and filter `OpenApiContractDriftTests`.
