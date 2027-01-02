# Backend runtime metadata and Windows ownership diagnostics

`GET /api/runtime` requires a verified HS256 subscription bearer token, including
self-hosted mode, and an existing non-expired/non-canceled subscription. It does
not change existing route authentication. Responses are no-store and contain only:

```json
{"schemaVersion":1,"packageVersion":"1.8.35","desktopProtocol":{"minimum":1,"maximum":1}}
```

Version is captured once when the daemon imports its module. API dist/source reads
the API manifest; the bundled CLI reads the CLI manifest. Unknown manifest versions
are null, never inferred from npm PATH or reread per request. No paths, credentials,
process command lines or host identifiers are exposed. This is authenticated daemon
self-reporting, NOT OS-verified package ownership or a general localhost security
boundary: the existing self-hosted activation endpoint remains unchanged.

Windows separately checks OS ownership, runtime metadata and registry latest
version. Inspection failure no longer erases the other sources. The service-owned
process diagnostic explains unavailable command-line inspection without asking for
elevation or claiming the daemon is offline. Missing old-daemon endpoints, invalid
metadata and authentication/network errors preserve independently known values.

Protocol 1 is currently supported. Unsupported ranges are explicitly labeled
incompatible; absent metadata is unknown. Package writes remain disabled for all
installations until safe staging exists; metadata cannot enable them. This change
does not globally block legacy chat requests or complete the managed-updater release.
A verified installed version newer than the reported running version notifies users to restart when sessions are idle;
no daemon restart or package mutation is performed.

API/CLI versions move together to 1.8.35 so main's normal npm workflow publishes
the new endpoint. A running 1.8.34 daemon needs a user-authorized update/restart;
merging this change does not hot-patch it. Windows candidate/version/feed untouched.

Verification: focused authenticated endpoint/import-snapshot tests; independent
Windows source/parse/error/protocol/write-policy tests; rendered Updates smoke for
unknown ownership with preserved running version; exact embedded PowerShell probe
parsed and returned exit20 (service inspection unavailable) on this machine.

If configuration supplies no signing secret, the route fails closed with 503. The current configuration loader supplies a default secret, however; meaningful token authentication requires a private non-default JWT_SECRET. Existing self-hosted activation permits local clients to obtain a token without a license key. This endpoint does not claim to isolate mutually untrusted local users or repair the existing authentication model. Runtime lookup has a bounded deadline including token acquisition, and shutdown cancels discovery. Malformed metadata displays a fixed diagnostic rather than raw parser exceptions. Restart-notice keys include installed/running versions so newer notices are not suppressed by an older dismissal.
