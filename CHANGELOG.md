# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [3.6.0] - 2026-12-26

**Contains a breaking change:** the AI connector (below). If you use it, read its upgrade note before updating.

### Changed

- **AI connector (breaking):** follows the AI Platform's wire contract v1.
  - Every call, `manifest`, `health`, `extract` and `changes` included, needs a signed envelope. `extract` and `changes` take the app instance from it, not from `appInstanceId`.
  - An envelope is bound to its method, path and body, has `typ` `aip-envelope+jwt` and a `token_use`, and is signed with the one algorithm configured for the instance: `ES256` (default) or `ML-DSA-65`. RSA, `ES384` and `ES512` are no longer accepted.
  - Change hints are signed as RFC 9421 HTTP messages instead of Standard Webhooks, and the secret needs at least 32 bytes.
  - `Platform:KeyRefreshInterval` is at most 10 minutes (the default).
  - `AiFakePlatform` signs with `ES256` and binds envelopes to the requests it builds.
  - **Upgrade note:** the platform must send the new envelopes before the app is upgraded. Lower a configured `KeyRefreshInterval`, lengthen a short `WebhookSecret`, and in `appsettings.Testing.json` replace the RSA test key with an ES256 one. Tests generated earlier call with an API key only: delete `AiConnectorTests.cs`, run `add-ai` again, and regenerate the `*AiCapabilityTests.cs`.

### Added

- **AI connector:** `AiAppInstanceOptions.SigningAlgorithm` and `WebhookSecret`, `AiFakePlatform.ServiceEnvelope`, and `410 CURSOR_EXPIRED` for a change cursor the journal purge may have overtaken. Cursors issued before this version expire too, so the platform extracts once more.
- **CLI:** one output style for every command (result line, `create` / `update` / `skip` file list, next steps), a summary of the chosen options after `modulus app`, the aliases `modulus new` and `modulus ls`, and the version and help flags listed in `modulus help`.
- **Modulus.Messaging outbox:** parked rows can be replayed (`IParkedOutbox`, and `POST /messaging/errors/outbox/{endpoint}/replay` in Messaging.Management), and `messaging.outbox.parked.messages` counts them, with a Prometheus alert rule.

### Fixed

- **AI connector (security):** an envelope naming an unknown key id was still tried against every published key.
- **Analytics Doris sink:** no batch could be loaded into a real Doris, which refuses a Stream Load without an `Expect: 100-continue` header. Batches ended in the dead letters; replay them after upgrading (`POST /analytics/dead-letters/replay`).
- **Azure Blob storage:** deleting a blob that was already gone threw, unlike the other providers, so a repeated delete (a retried erasure or export expiry) failed.
- **Security (delegations, denies, segregation of duties):** an administrator with only `authorization:manage` could arrange a delegation of permissions they did not hold between two other people, lift a deny or restriction on such permissions, and switch off a segregation-of-duties rule. The first two now need the permissions involved, and disabling, removing or narrowing a rule needs `authorization:grant-any`. **Upgrade note:** administrators who do these things need the matching authority.
- **Security (step-up):** the data scope bypass (`data:scope:bypass`), shop-floor account creation, role assignment through invitations and imports, and the AI connector's generated `Search` and `Calculate` did not ask for step-up. They now do, when step-up covers the permission.
- **Security (SCIM):** a provisioning client could change the e-mail address of any account of its company, and so take it over through a password reset. An account that holds a role outside `Identity:Scim:ManagedRoles` now keeps its address (`403`).
- **Concurrent sign-ins** could all pass the session limit, and concurrent submits of one document could create two pending approval requests. Both are now serialized by a database row lock, across replicas too. A custom `IApprovalRequestStore` should override `TryAddAsync`.
- **SCIM** also keeps the address of an account that holds grants, delegations or positions of its own.
- **Record shares** named a record by its short class name, so two classes of one name shared them. They now use the full name; older shares count until they expire. **Upgrade note:** code that passes a short type name to `RecordShares` should use the full name.
- **Ordered consumers:** a delayed redelivery ran after later messages of its partition on RabbitMQ and in-memory. The bus now waits out delays up to five minutes, holding the concurrency slot meanwhile.
- **Security (analytics management):** a company holding `analytics:manage` could see and act on every company's records. Inside a company the endpoints now reach its own records only, and `/analytics/freshness` answers `403`. **Upgrade note:** platform operators must call without selecting a company.
- **Feature entitlements stored in the database (security).** Feature and plan names were compared case-sensitively on PostgreSQL and SQLite, so an override that turned a feature off in another casing was ignored and the plan kept it on. Names are now case-insensitive, "off" wins, and redefining a plan no longer leaves it empty for a moment.
- **CLI `add-storage`, `add-openbao`:** when `appsettings.json` already had the section (`Storage:IsolateTenants` in every multi-company app, `Secrets` after `add-keyvault`), the new settings were silently left out. A multi-company app then refused to start after `add-storage`. **Upgrade note:** if you ran either command on such an app, run it again.
- **CLI `add-storage --provider azure`:** the generated app could not start, or run its tests, until a connection string was supplied. Development and Testing settings now point at the Azurite emulator; production settings are unchanged.
- **CLI `add-media`, `add-notifications`, `add-localization`:** no connection string was added when the file had a settings section of the same name, such as `Localization`.
- **Localizer:** a translation with a malformed placeholder threw instead of returning the text.
- **CLI `module`:** reported 4 projects added instead of 5.

- **CLI:** an unknown or mistyped option was ignored, so `modulus app Shop --databse PostgreSQL` created a SQLite app. It is now an error. **Upgrade note:** a script that passes an option the command does not have now fails.
- **CLI:** `modulus app` printed garbled characters in its title and comments, `--quiet` did not silence the file lists of the `add-*` and `generate-*` commands, and symbols could be garbled on a non-UTF-8 console.
- **Messaging EF inbox with a retrying database.** With `EnableRetryOnFailure` (set by the Modulus SQL Server, PostgreSQL and MySQL providers), every message consumed through the EF inbox failed with "does not support user-initiated transactions" and went to `_error`. Published packages up to 3.5.0 have this; replay the parked messages after upgrading. A custom `IConsumeUnitOfWork` can override the new `Execute` to do the same.
- **Commands sent from a consumer.** A transactional command sent from a consumer that used the inbox's `DbContext` failed because a transaction was already open. It now joins that transaction.
- **Quartz jobs and agents (security).** A job queued through an agent did not carry the agent, so a permission the job re-checked was not capped by the agent's role. The queuer's roles were also not loaded, so role grants were refused.
- **Post-quantum key ring file on Windows.** Creating or rotating a data key failed with "Access to the path is denied" while another process or a virus scanner had the ring file open.
- **Messaging outbox shutdown.** A shutdown between a send and the removal of the row no longer sends the message again (EF Core and Npgsql outboxes).
- **`CachingBehavior` constructor.** The four-argument constructor of 3.x was missing, which broke compiled callers and failed package validation.
- **Cancelling an analytics backfill.** A cancel made while a page was being read was overwritten: the run ended `Completed`, which also started the Airflow pipeline, or `Failed`. The run status is now a concurrency token (no schema change).
- **Sagas ran handlers outside their company (security).** Messages received through `Modulus.Sagas` never had their tenant or correlation id restored: the pipeline step looked the services up in Rebus's own container, which does not have them. Handlers now run in the message's company, and a message naming an unknown or inactive company goes to the error queue. Check data written by saga or Rebus-delivered handlers on multi-tenant apps.
- **MongoDB inbox.** A consumer whose claim had expired could mark an already processed event as failed, so it ran again.
- **Shutdown after sending.** The MongoDB outbox and the inbox could lose the record of a message already sent or handled when the host stopped, and repeat it. A shutdown also no longer counts as a failed attempt in the MongoDB outbox, and its queue-depth gauge now returns to zero.
- **RabbitMQ parked messages.** A message that could not be decoded, or that no consumer handled, could be parked in `_error` or `_skipped` with another delivery's body, because the client reuses the buffer. Check parked messages kept for replay or audit.
- **RabbitMQ settle failures.** When a delivery could not be settled (for example the error queue was full and refused the copy), it stayed unacknowledged and the consumer stalled. It is now held and tried again with back-off. The pump also no longer keeps an entry for every partition key it has seen.
- **PostgreSQL parked-message purge.** The purge also deleted the waiting messages of a live queue whose name ended like a parked one with another character, such as `payment-error`.
- **Ordered consumers (documentation).** A delayed redelivery keeps the message's place in its partition only on the PostgreSQL transport.
- **Kafka dead-letter failures.** When writing to the dead-letter topic failed for an unreadable message, a refused company or an event with no handler, the offset was committed anyway and the event was lost. It is now kept and retried.
- **Lineage error text.** A backfill that gives up after its retries now sends OpenLineage the exception type, not its message, which could name data. The message stays on the run.
- **Base addresses with a sub-path.** The Airflow, Apicurio, OpenMetadata, Superset, Doris, SendGrid and Twilio clients dropped a sub-path such as `https://host/airflow` when it had no trailing slash. If you worked around this by leaving the sub-path to a proxy rewrite, check the setting.
- **Offboarding after an export expired.** A failed offboarding that had exported first was marked `Expired` when its archive expired, and could then never be run again, so the company's data was not erased. Only an export operation now becomes `Expired`. An offboarding already marked that way must be requested again. An operation is also read again once its lock is held, so a finished one is not repeated.
- **Query and BFF caches and agents.** An AI agent acting for a person shared the person's cached results, although its own role narrows what it may see. `ICurrentUser` now has `AgentRole`, and both caches keep the two apart. Cached queries are also kept apart by the selected branch (`ISecurityContext.BranchId`), so a result cached in one branch is no longer served in another. `CachingBehavior` takes an extra optional `ISecurityContext` constructor parameter.
- **Realtime and parent companies.** A realtime connection forgot the companies above its own, so a permission check for a pushed message skipped a parent company's grants, including its denies.
- **Debezium booleans.** A boolean sent as `1` (MySQL `TINYINT(1)`) was stored as `false`. `0` and `1` are now read correctly and anything else is reported as a problem.
- **Security (approval workflow):** a step whose permission needs step-up could be decided, and appeared in the inbox, without a fresh multi-factor sign-in. The decision now answers `401` `STEP_UP_REQUIRED`.
- **Security (BFF):** a section cached with `CachePerUser=false` was shared between users who only named a company in a request header. It is now shared within a company only when the token is pinned to it (`tid`).
- **Security (AI connector):** the generated `Search` and `Calculate` capabilities ignored the permission's scope. **Upgrade note:** an entity with a scope map now returns only the records the caller's grants cover, as a list does.
- **Security (AI connector):** a field-security profile of a result type did not apply to the fields it inherits.
- **Webhooks:** a shutdown while deliveries waited for a send slot lost the record of those already sent, so they were sent again.
- **Security (shop-floor sign-in):** a PIN token, which carries only the floor roles, could approve a device at `/connect/verify` (giving a token with all the person's roles and a refresh token), be used as the subject of a token exchange, and manage the account (two-factor, sessions, passkeys). It is now refused there, like an agent's token.
- **Security (authorization administration):** an administrator could widen their own access by delegating another user's permissions to themselves, or through their own assignments, org placement, positions or an inclusion into a role they hold. These are now refused (`403`). **Upgrade note:** another administrator has to make such a change.
- **Security (tenant isolation, database per tenant):** a reused context that had served a company with its own database kept that database when it next served a company on the shared store.
- **Security (tenant isolation, MongoDB):** a pipeline update could remove the tenant field (`$unset`, inclusion `$project`), and an upsert with no tenant inserted an unowned document.
- **Security (tenant isolation, PostgreSQL row-level security):** after a transaction was disposed without a rollback, or rolled back to a savepoint, `OpenTenantConnectionAsync` could return a connection still set to another company. A session written inside a transaction is no longer remembered, and every lease writes it again. Begin transactions through EF Core: EF commands cannot see one begun on the raw connection.
- **Security (tenant isolation):** a module that called `HasQueryFilter` after `base.OnModelCreating` replaced the tenant and soft-delete filter, so a company could read other companies' rows, and an entity with a marker that was first mapped there had no filter at all. The isolation filters are now re-applied when the model is complete, and a module's own filter narrows them. **Upgrade note:** a filter that deliberately widened tenant visibility, or `HasQueryFilter(null)` that removed it, no longer does; use the host context or `IgnoreQueryFilters()` with `CrossTenantSql.Allow(reason)`. An override of `ConfigureConventions` must call the base method.
- **Observability:** `UseModulusMetrics` / `UseModulusTracing` (and so `AddModulusOpenTelemetry`) did not subscribe to the Messaging, Webhooks, Realtime, Analytics and Identity meters or the Messaging and BFF traces, so none of them were exported.
- **Messaging alert rules:** `MessagingParkedMessages` did not fire for the first parked message of an endpoint.
- **Modulus.Messaging EF Core outbox:** a replica with a slow clock could send a message before an earlier waiting one with the same partition key.
- **Modulus.Messaging Npgsql outbox:** the schema script, with its `ALTER TABLE` lock and ownership requirement, ran at every start. It now runs only when something is missing.

## [3.5.0] - 2026-12-22

### Fixed

- **Modulus.Messaging outbox (EF Core and Npgsql):** a message the transport refused stopped every later message in its batch for good. Each row is now tried on its own, waits with a growing delay, and is parked after `MaxSendAttempts` (default 100). Rows are sent in the order they were added, and an ordered consumer's messages wait for the one before them.
- **Modulus.Cryptography:** processes creating or rotating data keys at the same time could overwrite each other's key, leaving values that could never be decrypted. A half-filled recipient key pair now fails at startup instead of leaving personal data unencrypted.
- **Modulus.Search:** companies shared documents. Each company now reaches only its own (`Search:IsolateTenants`, on by default), and filter field names are validated.
- **Modulus.Messaging RabbitMQ:** a message for a queue deleted while the application ran was confirmed and dropped. The queue is declared again and the message sent.
- **Modulus.Messaging encryption:** the tenant of an encrypted message is authenticated, and a plaintext message of an `[EncryptedMessage]` type is parked.
- **Modulus.Identity token exchange:** an agent holding its capped token for a person could register a passkey or set up two-factor for them, or approve a device, and so get the person's full access. The `/account` endpoints, the signed-in passkey endpoints and device approval now refuse a token that carries `act`.
- **CI:** the messaging coverage gate misread report paths, and coverage collection made the unit test step take hours.
- **Build:** a test helper project was compiled twice at once, so Release builds failed at random.

### Added

- `IPersonalDataProtector` registered before `AddModulusPostQuantumCryptography` still reads the values it wrote.

### Upgrade notes

- **EF Core messaging outbox:** add a migration (`Attempts`, `NextAttemptAt`, `PartitionKey`, `LastError`, and an index).
- **Npgsql messaging outbox:** the schema script adds the columns itself. With `CreateSchema = false`, run `OutboxSchemaScript()` before deploying.
- **Encrypted messages with a tenant:** earlier builds cannot open messages sealed by this one, so upgrade consumers first. To drain messages sealed by an earlier build, call `AcceptUnboundEncryptedTenant()` until the queues are empty, then remove it.
- **Post-quantum keys:** a half-filled recipient key pair now stops the app at startup.
- **Search in a multi-company app:** documents indexed before this version belong to the host. Index them again inside their company.

## [3.4.0] - 2026-12-22

### Added

- **`Modulus.Cryptography`** (new, opt-in): post-quantum cryptography on the NIST standards. ML-KEM (FIPS 203) and ML-DSA (FIPS 204) use the
  built-in .NET types where the operating system has them (`PostQuantumSupport`) and BouncyCastle (MIT) where it does not; the two read each
  other's keys and output.
  - `HybridEnvelope`: seals bytes to a recipient key with ECDH P-384 **and** ML-KEM-768/1024 (`HybridSuite`), mixed with HKDF-SHA384 into an
    AES-256-GCM key. An attacker needs to break both. The header and the associated data are authenticated.
  - `IDataKeyRing` / `AddModulusPostQuantumCryptography`: data keys sealed to the recipient key, rotation with old keys still reading, a file or
    in-memory store. It replaces `IPersonalDataProtector`, so `[ProtectedPersonalData]` columns are encrypted under those keys
    (`pq1.{keyId}.…`, bound to the purpose).
  - `IPostQuantumSigner`: ML-DSA-65/87 signatures (`mldsa65.{keyId}.…`) with key ids, so a rotated key still verifies old signatures.
  - `PostQuantumKeys`: generates recipient keys, signing keys and a search-hash secret.
- **Deletion certificates** (`Modulus.Tenancy.Lifecycle`) carry an ML-DSA signature next to the HMAC when `Cryptography:PostQuantum:Signing` is
  configured (`LifecycleOperation.CertificatePostQuantumSignature`; `TenantLifecycle:RequirePostQuantumSignature` makes it mandatory).
  **Upgrade:** the EF store gains a nullable column `CertificatePostQuantumSignature` on the operations table; add a migration.

## [3.3.1] - 2026-12-21

### Changed
- **CLI 3.3.1** (`Synvro.Modulus.Cli`): the CLI version now follows the framework, and generated apps reference the 3.3.1 packages. New apps get the same test package versions as the framework: `Microsoft.NET.Test.Sdk` 18.11.0, `NSubstitute` 6.2.0 and `FluentAssertions` 7.2.2.

### Fixed
- **Release workflow:** the Pack step failed after the CLI integration tests re-restored the projects for `net10.0` only. It now restores and builds again, so a release publishes from CI with its SBOM and build provenance.
- **Tests:** test assemblies keep real source paths under a CI build (`DeterministicSourcePaths=false`), so tests that locate the repository from `[CallerFilePath]` pass on CI.

## [3.3.0] - 2026-12-21

### Added
- **.NET 11:** the libraries now build for `net10.0` and `net11.0`. On .NET 11 they use the 11.x ASP.NET Core and EF Core
  packages, Npgsql 11 and `Microsoft.OpenApi` 3.x. The CLI and generated apps stay on `net10.0`.
  `Synvro.Modulus.Data.MySQL` stays `net10.0` only until Oracle ships a stable EF Core 11 provider.
- `Modulus.Core`: service decoration. `services.Decorate<TService, TDecorator>()`, `Decorate<TService>((inner, sp) => ...)` and `TryDecorate<,>()` wrap an already registered service (class, factory or instance) in the same lifetime. Decorators stack, and the last one registered is outermost. Call it from `PostConfigureServices`.

### Fixed
- **.NET 11 apps using Redis would crash:** StackExchange.Redis 3.0.x reads a delegate field .NET 11 removed. The `net11.0` packages use 3.6.0.
- **The CLI could hang** after running `dotnet` when a build server kept its output pipes open (seen with the .NET 11 SDK installed).

### Changed
- Building the repository needs the .NET 11 SDK (`global.json`).

## [3.2.1] - 2026-12-17

Framework packages and `Synvro.Modulus.Cli`, both 3.2.1.

### Security
- **Dependencies with published advisories are updated.** The 3.2.0 packages depend on `Microsoft.Extensions.Identity.Core` and
  `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 10.0.13 (GHSA-fq9x-gv3c-8fxr, GHSA-47j5-f64q-w7xc), `System.Formats.Cbor` 10.0.15 and
  `Microsoft.Bcl.Cryptography` 10.0.2 (GHSA-jhxf-6qff-p2jg). Every Microsoft `10.0.x` package is on 10.0.16 (Npgsql on 10.0.4) and
  `Microsoft.Bcl.Cryptography` is pinned to 10.0.16. New apps get the same versions. Existing apps: install CLI 3.2.1, then run
  `modulus update` in the app, without `--framework-only`: the new framework packages need the newer Microsoft packages too.
  (The 3.2.0 command cannot do this, see below.)

### Fixed
- **`modulus update` changed nothing in generated apps** ("No changes applied"): it wrote only to `Directory.Packages.props`, while the
  versions are in the `.csproj` files and `Directory.Build.props`. It now updates every file that names a version.
- **`modulus update` offered new major versions of third-party packages**, such as EF Core 11 for a .NET 10 app and FluentAssertions 8
  (commercial licence). It now stays within the current major; `--major` opts in. `modulus outdated` still lists them.
- **`modulus add-messaging` broke the app's tests.** The generated host connected to PostgreSQL or RabbitMQ in the test environment too,
  so no test could boot it. It now uses the in-memory bus in the `Testing` environment. Apps wired by 3.2.0 keep their block: wrap it the same way.
- **`modulus add-openbao` broke the app's tests** the same way: startup validation needed a server address. The store is now registered outside
  the `Testing` environment only.
- The OpenBao provisioning host (`add-openbao --provisioner`) resolved a `Microsoft.Bcl.Cryptography` version with a published advisory.
- **The tenant data export test failed in apps with S3, Azure Blob or Google Cloud storage**: it uploaded to a real bucket. It now uses a
  temporary folder.
- **`add-ai` could break the build of a service or external-provider host**: the indexer grant was written inside another statement.
- **`add-webhooks` and `add-tenant-lifecycle` granted nothing on a host without its own token server** (services, Keycloak, Auth0, ...), so
  administrators got `403`. They now grant the roles in `Authorization:AdministratorRoles`, like `generate-crud`. Their generated tests, and the realtime and AI ones, sign in with that role instead of a `permission` claim, which
  confers nothing by default.
- **`generate-bff-endpoint` did not know the modules of services** (`Unknown module`). It now composes them through their service.

## [3.2.0] - 2026-12-08

### Added
- **`CompanyProvisioning:TopUpInterval`** (`CompanyProvisioningOptions.TopUpInterval`, default off): the company grant top-up runs again on that
  interval while the host is up. A host whose companies are created elsewhere (a service sharing another API's tenant store) then gives a new
  company its baseline grants within one interval instead of at the next restart. `TopUpOnStartup=false` turns it off too.

### Fixed
- **API hosts on an external identity provider crashed on their first request.** `AddKeycloak`/`AddAuth0`/... register only a browser
  sign-in (OpenID Connect) handler; alone it was the default scheme and its own sign-in scheme, so authentication recursed until a stack
  overflow killed the process, and no bearer token was ever validated. New `AddExternalProviderBearer(configuration, ExternalBearerProvider.X)`
  (`Modulus.Identity.ExternalProviders`) validates the provider's JWT access tokens against its discovery document (signature, issuer,
  lifetime, audience when `Audience` is set), makes bearer the default scheme, turns `roles`/`groups`/`realm_access.roles`/namespaced `.../roles`
  claims into `role`, and removes the token server's `/connect/*` controllers from that host. `ExternalBearerProvider.Modulus`
  (`Identity:ExternalProviders:Modulus:Authority`) trusts another Modulus host's token server (the services of a microservice layout).

## [CLI 3.2.0] - 2026-12-08

`Synvro.Modulus.Cli` only. Generated apps reference framework **3.2.0** (`AddExternalProviderBearer`, `CompanyProvisioning:TopUpInterval`).

### Added
- **`modulus add-service <Name>`**: a microservice beside the API host, at `src/Services/{Name}`. It is a Modulus app of its own: an API host,
  a `{Name}` module (routes `/api/{name}/...`), a database, tests, and its own `.slnx`, so `generate-crud`, `migrate` and the other commands run
  inside that folder. Its projects also join the root solution. It runs on port 5201 and up in Development, and inherits the database, caching
  and hardening options. With the local token server, it validates that server's tokens (`--auth modulus`), and the API then issues unencrypted
  access tokens (`Identity:EncryptAccessTokens=false`). With an external provider, it validates that provider's tokens. Every BFF routes
  `/api/{name}` to it. A service's databases carry its name (`modulus_catalog_catalog`), so they never meet the main app's on one server.
- **Services of multi-company (`--multi-tenancy`) apps.** The service resolves the company like the API (token `tid` or `X-Tenant-Id` with an
  active membership) from the API's own tenant store (`ConnectionStrings:Tenancy`, a SQLite file re-based on the service's folder). It neither
  migrates nor seeds that store (`Tenancy:SharedStore`; off in Testing), and tops up company grants every minute (`CompanyProvisioning:TopUpInterval`),
  so a company the API creates gets the service's permissions without a restart.
- **`generate-crud` inside a service updates the main app's BFFs**: each gets the module's typed client (`{Module}Api`) on the service
  (`AddBffApiClient<{Module}Api>("{name}")`). A BFF that already has a client of that name for another host is left alone, with a message.
- **`generate-grpc` gives each host its own Development gRPC port**: 5189 beside the main API's 5180, else the host's HTTP port plus 100 (a service
  on 5201 serves gRPC on 5301). Inside a service, `--bff` names the main app's BFFs and sets `Bff:Services:{name}:GrpcAddress`.
- **`modulus app --services catalog,orders`** now generates those services (above). Before, it only pointed the BFFs at addresses. It no
  longer needs `--bff`, and it needs an auth server.
- `--auth modulus`: an API host that trusts another Modulus API's token server.
- **`modulus version`** (also `--version`, `-V`, `-v`): the CLI, framework and .NET versions, and whether NuGet has a newer CLI.
- **Framework update notice.** Inside an app, any command ends with a notice when newer `Synvro.Modulus.*` packages exist than the app
  references, with the command to update (`modulus update --framework-only`). Same daily cache and quiet rules as the CLI notice
  (`MODULUS_NO_UPDATE_CHECK=1`, CI, `--json`, `-q`, redirected output); `app`, `update`, `outdated` and `version` do not show it.
- **ABP-style help.** `modulus` and `modulus help` show the usage and every command by group; `modulus help <command>` shows one command's
  options. Every command starts with a `Modulus CLI 3.2.0` line (not with `--json`, `-q` or `--help`).

### Breaking changes
- **The CLI creates APIs only** (a modular monolith, or microservices with `--bff` and `--services`). All UI scaffolding is removed.
- **Every `modulus ui ...` command is removed.** To keep using them, install the previous tool: `dotnet tool install -g Synvro.Modulus.Cli --version 3.1.0`.
- **The `webapp+api` app kind is removed**, with its MVC, Razor Pages, Blazor and Fluid Web hosts. `modulus app` no longer accepts `--ui-engine`, and `--kind`
  is no longer listed. A request for a UI (`--kind webapp+api`, `--ui-engine mvc`) fails with a message; `--kind api` and `--ui-engine none` are still accepted.
- **`modulus describe --json`** no longer has the `kind`, `webProject` and `features.ui` fields. `modulus info` no longer shows the app kind or a Web host.
- **`modulus doctor`** no longer checks the Web project of an existing `webapp+api` app.
- **`modulus generate-crud`** no longer declares `--ui-engine`, and refuses it (`--ui-engine none` is accepted) instead of ignoring it.
- **New apps no longer get `.modulus.json`** (it only held UI settings), and `NuGet.config` has no UI package feed.

### Removed
- Templates, services and form components that only the UI used, and six unused `.cshtml` / `.razor` form templates.

### Production readiness of generated apps
- **Every app with a sign-in gets the durable authorization store** (the `Authorization` module, its database, the authorization and settings
  administration APIs, the production step-up rules), not only apps generated `--with-example`. Before, an app without the example module kept
  approval limits, assignments, entitlements and organization placements in memory, and an administrator's changes were lost on restart.
- **Every app with a sign-in gets the security audit store** (what `modulus add-audit-store` adds; still the command for SQL-first `dbsh` apps).
  Before, the hash-chained security audit lived in memory until the command was run.
- **`--caching redis` also shares the migration lock and the `Idempotency-Key` store across replicas** (`AddRedisDistributedLock`,
  `AddRedisIdempotencyStore`, package `Synvro.Modulus.AspNetCore.Redis`). Before, replicas migrated unlocked and a retried POST that reached another
  replica ran again. `Caching:Redis:SharedCoordination` (on; off in Development and Testing) lets an app run without Redis.
- **Production refuses unexpected in-memory stores**: `Security:InMemoryStores:Mode` is `Fail`, and `Allow` lists only the stores the app keeps in
  memory on purpose (the `Idempotency-Key` store without Redis, settings without multi-tenancy). Testing settings use `Warn`.
- **Apps on an external identity provider start in Production.** The passkey requirement and the passkey-only privileged permissions apply to the
  local token server (`--auth openiddict`) only; before, every external-provider app refused to start in Production. Step-up for Critical
  permissions still applies; the provider must put `mfa` in the token's `amr` claim.
- `appsettings.Testing.json` is generated for every app with a sign-in or Redis.
- **External-provider hosts validate bearer tokens** (`AddExternalProviderBearer`) instead of registering the provider's browser sign-in, which
  crashed the host on its first request (see the framework entry).

### Upgrading an app generated by an earlier CLI
- Authorization store: an app generated without `--with-example` has none; regenerate, or copy the `Authorization` module and the
  `AddAuthorizationStore` wiring from a new app, then `modulus migrate add InitialCreate --module Authorization`.
- Security audit store: `modulus add-audit-store`.
- Redis apps: add `builder.Services.AddRedisDistributedLock();` and `builder.Services.AddRedisIdempotencyStore();` after `AddRedisFusionCache`.
- External-provider apps: in `AuthenticationSetup.cs`, replace `.AddKeycloak(builder.Configuration)` (or `AddAuth0`, ...) with
  `.AddExternalProviderBearer(builder.Configuration, ExternalBearerProvider.Keycloak)` (`using Modulus.Identity.ExternalProviders;`).
- External-provider apps: wrap the `Identity:Passkeys` production check in `AuthenticationSetup.cs` in an `openiddict`-only condition (or remove it).

## [3.1.0] - 2026-11-22

### Added
- **Casdoor identity provider.** `AddCasdoor` / `AddCasdoorWithProfileFetch` (`Modulus.Identity.Casdoor`, settings
  `Identity:ExternalProviders:Casdoor`), a `Casdoor` federated-login profile, `BffAuthServer.Casdoor`, and
  `modulus app --auth casdoor` / `add-bff --auth casdoor`.

## [2.0.0] - 2026-11-06

### Breaking changes
- **`IDeferredDomainEventQueue` gained `HoldDispatch()` and `IsDispatchHeld`.** A custom implementation must add them. The change is recorded in `src/messaging/Modulus.Events/CompatibilitySuppressions.xml`.
- **Premodule layer removed from the framework.** The user, role, permission, company, settings and audit administration APIs and
  their generated screens, the profile and company-switcher and branch-picker features, and the profile fields of `ModulusUser` are
  gone. Applications own these (see *Premodule removal* in `docs/DOCUMENTATION.md`). The removed public types are listed as `*REMOVED*`
  in each `PublicAPI.Unshipped.txt`.
- **Shop-floor accounts store no names.** `ShopFloorImportRow` and `IShopFloorAccountService.CreateAsync` no longer take first and last
  names; set names on the application's user type. Existing deployments run `docs/upgrades/identity-shopfloor-2026-10.*.sql`.
- **`ModulusMeters.OutboxDepth` is an `ObservableGauge<long>`** (was an `UpDownCounter<long>` fed with deltas). Each replica reads
  the same outbox table, so aggregate `modulus.outbox.depth` with `max` across replicas, not `sum`. Code that called `.Add` on the
  instrument must call `ModulusMeters.ReportOutboxDepth(source, depth)`. Recorded in `src/core/Modulus.Core/CompatibilitySuppressions.xml`.
- **Outbox rows store `SchemaVersion`.** Every outbox row now records the event's contract version (`[IntegrationEvent<TModule>(Version = N)]`). Each module's `outbox_messages` table needs a nullable `SchemaVersion` column: generate the migration with `dotnet ef migrations add`. Existing rows keep `NULL`. See `docs/runbooks/analytics-store-migrations.md`.
- **The example `Catalog` module is off by default.** `modulus app` creates no sample module unless `--with-example` is given
  (`--no-example` is still accepted). Interactive runs are asked, with "no" as the default. Scripts that relied on the example must add `--with-example`.

### Added
- **Analytics messaging sink** (`Modulus.Analytics.Messaging`): publishes analytics records as `AnalyticsRecordPublished` on the module bus. `IntegrationEventNaming.GetVersion` returns an event's declared contract version.
- **Analytics governance and catalogs:** per-sink circuit breaker (`Analytics:CircuitBreaker`), tenant consent (`IAnalyticsConsent`, default grants all), analytics quality-finding sinks (`IAnalyticsQualityFindingSink`), and three optional packages: `Modulus.Analytics.OpenMetadata` (catalog tables), `Modulus.Analytics.Apicurio` (schema registry) and `Modulus.Analytics.DuckDB` (lake reconciliation). MLflow guidance in `docs/runbooks/analytics-ml-mlflow.md`.
- **Analytics store migration sample** (`samples/Modulus.Analytics.MigrationSample`) and runbook `docs/runbooks/analytics-store-migrations.md`.
- **`modulus ui add-component` now scaffolds 78 components** (was 17): every form input, Word-style documents, spreadsheets, PDF, code and rich-text editors, data grids, pivot and import wizard, the data-display, navigation, layout and feedback
  building blocks, and the Pro boards and builders, for MVC, Razor Pages and Blazor. See `modulus ui add-component --list`.
- **`modulus ui add-component` gains `tag-input`, `time-picker`, `popconfirm`, `flow-editor` (an n8n style workflow designer) `chat` (a conversation with a question field), `approval-card` (an approval waiting for a person) and `document-upload` (the upload field of a knowledge base)** (85 components), and **`modulus ui add-chart` gains `radar`,
  `candlestick`, `sankey` and `org`** (an org chart), all for MVC, Razor Pages and Blazor. They need a Modulus UI template package newer than 1.8.2: `--all` adds
  what the pinned template package has and names the rest, and naming one the package lacks stops with the version to use.
- **Package validation** (`EnablePackageValidation`, baseline 1.8.2): every packed library is compared with the last published
  release, and a breaking change fails the pack unless it is listed in a `CompatibilitySuppressions.xml` with its reason.
- **`Modulus.Core.Money.Money`**: an exact decimal amount in one ISO 4217 currency. Adding or subtracting different currencies
  throws `CurrencyMismatchException`; `RoundTo` rounds half away from zero.
- **`Modulus.Localization.EntityFrameworkCore`**: `AddModulusEfLocalizationStore<TContext>()` replaces the in-memory translation
  store with a database-backed one. The application derives its DbContext from `ModulusLocalizationDbContext`.
- **EF Core command telemetry**: every command of a module context is timed as a `Modulus.Database` span and the
  `modulus.db.command.duration` / `modulus.db.command.errors` instruments (statement text is never recorded).
- **Time zones**: `Modulus.Core.Time.ZoneTime` (IANA zone ids, conversion, start and exclusive end of a local day, daylight-saving edges).
- **Money**: `Money.Format(culture)` (currency symbol only in the culture's own currency, ISO 4217 minor units), `Money.Allocate` (exact split).
- **Presigned POST uploads with a size limit**: `IFileStorage.GetPresignedUploadPostAsync`, implemented for S3 (SigV4 POST policy with
  `content-length-range`), verified against MinIO. Other providers refuse it.
- **Tenant data lifecycle** (`Modulus.Tenancy.Lifecycle`, `Modulus.Tenancy.Lifecycle.EntityFrameworkCore`, optional): exports (encrypted
  archive, expiry), offboarding with legal holds and retention, deletion certificates. Modules declare their datasets and implement their own
  handlers; no module declares any yet.
- **Retention scheduling**: `TenantLifecycle:RetentionDriver` = `Scheduler` runs the retention sweep as a recurring job on the platform's
  scheduler (`TenantLifecycle:RetentionCron`, Quartz for a durable clustered schedule). `Worker` (default) keeps the lifecycle's own worker.
- **Release signing**: packages are not author-signed (owner decision, 2026-11-18). `release.yml` no longer has a signing step or needs
  a certificate; nuget.org adds its repository signature, the workflow attests build provenance and checks the published signatures.

### Changed
- **Azure Blob presigned uploads** throw `NotSupportedException` (a SAS upload URL cannot limit the size). Upload through `UploadAsync`.
- **`TenantManager`** implements the new `ITenantStatusWriter` (suspension for offboarding).


## [1.8.2] - 2026-11-01

### Fixed
- **`ModuleLoader.ShutdownAllAsync`** no longer shuts down every module when the first module fails to initialize; once initialization
  has started, only modules that finished it are shut down (`ShutdownAllAsync_FirstModuleFailedToInitialize_ShutsDownNoModule`).

### Changed
- **Public API baseline:** `PublicAPI.Unshipped.txt` was merged into `PublicAPI.Shipped.txt` in every project (F-23); new API now goes in
  the unshipped file again.
- **CLI scaffolds:** the `generate-command` and `generate-query` handler templates throw `NotImplementedException` instead of returning
  success (or an empty object) with a `TODO`, so an unfinished handler fails loudly.
- 1.8.1 was never published; its changes ship in 1.8.2.

## [1.8.1] - not published (shipped in 1.8.2)

### Breaking changes
- **Token exchange (spec 12A) uses OpenIddict's built-in RFC 8693 flow.** Clients must send `subject_token_type` and, with an actor
  token, `actor_token_type`, both `urn:ietf:params:oauth:token-type:access_token`. A request without them gets `invalid_request` from
  OpenIddict's validation, before the Modulus handler runs (tested: `A_missing_subject_token_type_is_an_invalid_request_from_openiddict`
  and `A_missing_actor_token_is_an_invalid_request`).

### Added
- **Durable Quartz job store** on SQLite, PostgreSQL and SQL Server: `QuartzSchema.Create*Async` creates the `QRTZ_` tables, and
  `UseModulus*Store` switches the scheduler to the ADO.NET store with the System.Text.Json serializer. `clustered: true` turns on
  clustering for several replicas (PostgreSQL and SQL Server).
- **Analyzer MOD0005** (`UnprojectedClassifiedFieldAnalyzer`, warning): a classified entity field copied onto a type without
  `[ProjectionOf]` is reported.
- **`[ProjectionOf(typeof(Entity))]`** declares that a DTO shows an entity's fields, so the entity's classifications apply to it.
- **OpenTelemetry log export** (`OpenTelemetry:Otlp:ExportLogs`, default true), added only when an exporter is configured.
- **Production warning** when background jobs run on the in-memory Quartz store.

### Changed
- **OpenIddict 7.7.2** (was 7.5.0). The 7.7 release notes list a fix for an audience-validation bug in client assertions
  (GHSA-925x-4h4v-2792; I could not open the advisory page). The framework uses no client assertions (checked in `src/` and the CLI
  templates), so the bug is unlikely to reach it.
- **Profile photos are decoded with SkiaSharp 4.153.1** (was ImageSharp 2.1.13). The native bundle includes components under other
  licences (see `THIRD-PARTY-NOTICES.md`). The owner accepted it on 2026-10-25; a legal review is still needed before a commercial
  release. The five ImageSharp advisory suppressions were removed from the repository and the CLI templates.
- **Packages moved to the newest release in their current line** for most packages: ASP.NET Core and EF Core 10.0.13,
  Microsoft.Extensions 10.0.13, Microsoft.Extensions.Telemetry 10.11.0, Quartz 3.22.7, Npgsql 10.0.3, MongoDB.Driver 3.13.0,
  StackExchange.Redis 3.0.25, Testcontainers 4.16.0, and others.
- **Major-version upgrades, both build or test tooling:** NSubstitute 6.2.0 (test mocking, BSD-3-Clause) and Roslynator.Analyzers 5.0.1
  (build analyzer, Apache-2.0).
- **Generated apps** pin the same versions as the framework: `Microsoft.Extensions.Telemetry.Abstractions` 10.11.0, EF Core 10.0.13
 , the provider packages (Npgsql 10.0.3, MySQL 10.0.12), `Microsoft.OpenApi` 2.13.0, `SQLitePCLRaw` 3.0.5 and
  `JwtBearer` 10.0.13. A generated app no longer conflicts with the framework's versions.
- Test helpers find the repository root from their source file, so the build output can live outside the repository.

### Not changed
- **Quartz 4 and Asp.Versioning 10 are not taken.** Both target only .NET 10. The latest 3.x and
  8.x lines are in use (Quartz 3.22.7, Asp.Versioning.Mvc 8.1.1).
- **FluentAssertions stays on 7.x.** Version 8 is licensed under the Xceed Community License for non-commercial use only.
- **Microsoft.OpenApi stays on 2.x.** ASP.NET Core 10 requires `[2.12.2, 3.0.0)`.
- **Microsoft.CodeAnalysis.CSharp stays on 5.0.0.** Version 5.9 conflicts with the Roslyn version the EF Core design package needs.

## [1.7.0] - not yet published

This release closes the production-readiness findings of 2026-10-25 (see `docs/DOCUMENTATION.md`, "Production readiness audit").

### Breaking changes
- **Generated endpoints and commands need `{module}:{route}:manage` on every host.** Before, a host with no local identity backend
  left them open. The permission is granted to the roles in `Authorization:AdministratorRoles` (default `Admin`); an external
  identity provider names its own roles there. A host with no identity package (`--auth none`) has no grant checker.
- **AI capabilities and resources need a permission.** One without `[RequirePermission]` now fails at startup, unless it is declared
  `Public = true` with a `Reason`.
- **Token permission claims are ignored by default.** `ClaimsPrincipalCurrentUser` honours `permission` claims only when
  `TrustPermissionClaims` is set (the grant store is the source otherwise).
- **Bulk writes are checked.** `ExecuteUpdate` that sets `TenantId` needs `CrossTenantSql.Allow`; `ExecuteDelete` on soft-delete rows
  needs `HardDelete.Allow(reason)`. A soft delete keeps the children of the row it removes.
- **Tenant provisioning requires migrations.** A context without migrations is refused, and the store is activated only after its
  migrations have applied. A store with no context routed to it is refused.
- **AI connector.** Envelope lifetime is capped at 2 minutes by default. `ReplicaCount` above 1 needs an `IDistributedLock`. With
  several app instances each needs its own `ApiKeyHash`.
- **Storage.** Server-side uploads are capped by `Storage:MaxUploadBytes` (default 100 MB). Presigned downloads open as attachments.
  Presigned uploads are not capped (S3 and Azure SAS cannot limit size).

### Added
- `ITenantDirectory`: lists active tenants for per-tenant background passes.
- `HardDelete.Allow(reason)`: the explicit scope for hard-deleting soft-delete rows.
- `Secrets:MaxEntries`: bounds the secret cache.
- `Database:MigrateOnStartup`: set to `false` when a migrator job applies the schema. Migrations run under a cross-replica lock
  (`IDistributedLock`) when one is registered.
- Job retries: a failed in-memory job runs again after a back-off, up to three attempts.
- Metrics now recorded: outbox dispatch lag, cache hits and misses, authorization allowed and denied, job queue depth, inbox
  dead-lettered, unresolved tenant (claim refusal).
- Generated boundary tests: cross-module domain-type and DbContext usage.

### Fixed
- Host work after tenant work reached the tenant's database (the connection string is restored on the host path).
- The outbox never drained per-tenant databases.
- Provisioning could mark an empty tenant store active.
- A refused OpenBao login took every secret offline at once; `AllowInsecureHttp` is Development-only.
- Keycloak and other external-identity hosts refused every guarded call as unauthenticated.
- Tenant migration fan-out reported success when the tenant list failed.
- Soft-deleting a parent hard-deleted its children; derived types in a soft-delete hierarchy failed to build.
- Outbox dispatchers built a payload from any type named in a row before checking it was an integration event.
- Per-tenant SQL Server and PostgreSQL helpers did not register their pool-clearing provider.
- Downloads from presigned storage URLs could render inline.
- Classified members without a setter were returned unmasked; they now refuse the type.
- AI indexing: one shared key could read every company's index.

## [1.5.0] - 2026-10-13

### Added
### Changed

### Fixed
- `EvictableFixedWindowLimiterTests` called a missing helper; it now calls `EvictIdlePartitions()`.

### Packaging
- **Package IDs are `Synvro.Modulus.*`** (was `Cobytelabs.Modulus.*`), with `Synvro` as author and company, following the
  `<Vendor>.<Framework>.*` pattern. Breaking for anyone who referenced the old IDs. The generated apps' local-feed source mapping
  (`NuGet.config`) matches `Synvro.Modulus.*`. Copyright is now `2026 synvro`.

### Security — production readiness review (2026-10-11)
- **Password-reset and confirmation mail go to the stored address.** The queue carries the account id only. A lookalike address
  (for example one that normalizes to the victim's address) no longer receives the token. Tests: `AccountMailLookalikeTests`.
- **Two-factor setup is refused while two-factor is enabled** (409). The owner disables it first, which needs the password. The
  password-checked disable now counts toward lock-out.
- **Introspection reports only live access tokens.** A token counts only with a valid stored entry of access-token type and, when it
  carries `sid`, an active session. Before, revoked tokens, ended sessions and id tokens were reported active. The issuer also matched
  the token's trailing slash, which had made every token inactive.
- **Open redirects through control characters are refused** (`Modulus.Core.Http.LocalUrl`), in SAML and the BFF.
- **External sign-in cannot take over a local account.** A directory or SAML address links to an existing account only when the
  provider asserts it verified and linking is on (`SamlProviderOptions.EmailAssertedVerified`; LDAP directories are trusted for their
  addresses). An unverified match is refused (`email-in-use`). SAML and federated sign-in refuse an account with a local second factor,
  because neither path can answer a code challenge. LDAP keeps asking for the code.
- **LDAP lock-out applies before the directory is asked**, and a wrong directory password counts toward it.
- **The token refresh grant fails closed** when no user store resolves.
- **Tenant membership is checked for every authentication scheme**, not only the default one, so a BFF client's caller cannot select a
  company they are not a member of.
- **Password sign-in on a web BFF client is rate limited by default** (10 per minute per address), with or without a `RateLimit`.
- **The grant read on the authorization path is asynchronous** (`IPermissionGrantStore.GetGrantsAsync`); the EF store awaits its queries.
- **The Redis idempotency store keeps the request fingerprint for the retention period**, so a request that outlives its claim is still
  checked for reuse. The in-memory store refuses new keys when full (`Idempotency:MaxEntries`) and never drops a stored response on abandon.
- **The shop-floor PIN is refused for an account of another company**, independent of the store's query filter.
- **Local file storage compares paths case-sensitively on Linux**, so `../STORE` is no longer accepted as inside `store`.

**Breaking defaults (secure by default):**
- `Storage:IsolateTenants` is on once multi-tenancy is registered. **Opt out:** `Storage:IsolateTenants = false`. Existing files keep their
  paths, so enabling it on an upgraded multi-tenant app moves tenant reads to `tenants/{id}/`.
- `TrustPermissionClaims` defaults to `false`: the grant store is the only source of permissions. **Opt out:**
  `AddModulusAuthorization(o => o.TrustPermissionClaims = true)`, only for an issuer you trust to mint fine-grained claims.
- A BFF bearer client with no `Audiences`, `AllowedClientIds` or `ClientId` refuses to start. **Opt out:** set one of them.
- The BFF web session cookie is `Secure` outside Development (`SecurePolicy = Always`).
- RabbitMQ has no default account: `UserName` and `Password` are required, and `AutoAck` is refused. **Opt in to TLS:** `EventBus:RabbitMq:Ssl:Enabled`.

### Changed — data and messaging
- **Mongo range deletes honour paging.** `DeleteRangeAsync` with `Skip`/`Take` deletes exactly that page. A listing sorts before it pages
  when the sort is not translated to the server, and a client-side scan is bounded by `MaxClientSideScan` (10 000).
- **The Mongo inbox refuses to start without its unique claim index.** `AddMongoInbox(..., skipIndexCreation: true)` opts out.
- **The Mongo outbox poller** drains a backlog without sleeping and honours leader election, as the EF poller does. It no longer swallows
  cancellations that were not a shutdown.
- **Kafka's consume loop survives unexpected errors** (logs, backs off, keeps consuming), closes the consumer on every exit, and reuses one
  dead-letter producer.
- **RabbitMQ publishes share one publisher channel**, reopened when the broker closes it. Nacks pass the cancellation token. A queue with no
  dead-letter exchange logs an error at startup.
- **SQL Server row-level security policies are rebuilt in one transaction**, so a failure cannot leave a table without its filter.
- **`OutboxDepth` reports deltas per source** (`ReportOutboxDepth`), so a gauge no longer accumulates across processors.
- **The template CLI** downloads packages from the NuGet flat container (not `/download/`), reads local feeds, refuses a download that is not
  the requested package, and reports download failures instead of hiding them.

### Deprecated
- `OpenTelemetry`: `UseModulusLogging()` is a no-op and is marked `[Obsolete]`; remove the call.

### Security — plan-doc audit remediation (round 3)
- **Step-up cannot be bypassed by role name.** Only a client-credentials token (the `modulus:machine` claim) with an `integration:` role is exempt. The
  `integration:` role prefix is reserved: `ModulusUserManager` refuses to assign it (`ReservedRole`), which covers the admin API, SCIM and the
  directory group mapping.
- **Step-up on every path.** The mediator (`AuthorizationBehavior` with `IStepUpGate`, `STEP_UP_REQUIRED` 401) and resource rules
  (`ResourceAuthorizer`) honour step-up, not only the HTTP permission handler.
- **SAML binds the answer to the starting browser.** `/login` sets a binding cookie; `/acs` refuses an answer without it (login CSRF).
- **Recertification campaigns are tenant-scoped.** `RecertificationCampaignRow` and `RecertificationItemRow` carry `TenantId` and the tenant
  query filter. **Migration:** add `TenantId` to `ModulusRecertificationCampaigns` and `ModulusRecertificationItems`.
- **Outbound calls to registered addresses stay off the private network.** `Modulus.Networking.OutboundAddressGuard` (Platform) is shared by
  webhooks and back-channel logout. Back-channel logout refuses private registration addresses unless `BackChannelLogout:AllowPrivateNetworks`.
  Discovery advertises `backchannel_logout_supported`.
- **Migration note (Identity):** apps with an existing Identity migration see `PendingModelChangesWarning` until they add one for the new
  session, passkey, SAML, logout and PIN-change tables.

### Removed — `DomainEventDispatchMode`
- The public enum in `Modulus.Events` had no readers. Removed with its public API entries.

### Added — `ui create-crud` and `ui add-assistant`
- `modulus ui create-crud <Entity>`: list, edit and delete pages (Razor Pages or Blazor) over the entity's API through a typed `<Entity>ApiClient`, plus a menu entry.
- `modulus ui add-assistant`: hosts the AI platform's embedded assistant (`POST /ai/session`, `ai:use`, `Ai:Host` settings, layout partial).
- The UI templates (`Modulus.Ui.Templates`) are restyled on the Modulus UI framework's `m-`/`ant-` classes and `app-*` tag helpers.

### Removed — the older server-rendered UI (`Modulus.UI.*`) and its CLI support
- Deleted `src/ui` (`Modulus.UI.Theme.Abstractions`, `Core`, `Theme.Tabler`, `Identity`, `Users`, `Tenancy`, `Permissions`, `Settings`, `AuditLogging`,
  `Notifications`, `Files`) and their 11 test projects. The UI now lives in the separate `modulus-ui` repository (Modulus UI framework packages and the
  `Modulus.Ui.Templates` package the CLI scaffolds from).
- CLI: removed `ui add`, `ui remove`, `ui update`, `ui list`, `ui search`, `ui info`, `ui eject`, `ui diff`, `app --ui-modules`, `app --no-theme` and `generate-crud --with-ui/--no-ui/--no-theme`.
  `generate-crud` now scaffolds the API side only (entity, handlers, endpoints, permission); pages come from `modulus ui ...`. Generated endpoints no longer expose
  extension fields through the UI registry.
- CLI: the single-project `webapp` kind (and the `web` alias) is retired. Use `--kind webapp+api`, whose Web project runs on the Modulus UI framework (`--ui-engine mvc|razor-pages`) and signs
  users in with the BFF web session and its own login page. A host whose csproj still says `webapp` is treated as unmarked. The authorization-code sign-in page of the old Identity UI is gone with it;
  the seeded client uses the code flow only when `Identity:Seed:RedirectUris` is configured.
- `samples/Meetup` still references the published `Cobytelabs.Modulus.UI.*` 1.4.0 packages and is not migrated.

### Fixed — outbox management endpoints and S3 region (Modulus.Outbox.Management, Modulus.Storage.S3)
- **Outbox management was unusable:** every dead-letter endpoint took a `params DbContext[]` parameter, which minimal APIs infer as a
  request body, so each call failed with "Body was inferred but the method does not allow inferred body parameters". The handlers now
  resolve the module contexts from the service provider. Found by the new `Modulus.Outbox.Management.Tests` (9 tests).
- `AddS3FileStorage` throws a Modulus-specific message naming `Storage:Region` when no region, endpoint or `AWS_REGION` is available,
  instead of the SDK's "No RegionEndpoint or ServiceURL configured".

### Added — unit tests for previously untested packages
- `Modulus.Storage.S3.Tests`, `Modulus.Storage.AzureBlobs.Tests`, `Modulus.SignalR.Backplane.Tests`, `Modulus.Outbox.Management.Tests`.


### Fixed — token re-verification, tenant claim and outbox batches (Modulus.Identity, Modulus.Outbox, Modulus.Outbox.MongoDB)
- **Security:** the refresh and authorization-code grants re-issued tokens without any check for an app with its own user type
  (`AddModulusIdentity<TContext, AppUser, TRole>`): `UserManager<AppUser>` was cast to `UserManager<ModulusUser>`, which is always null
  (classes are invariant), so disabled, locked-out and password-changed users kept refreshing with their old roles. Re-verification now
  runs through `TokenPrincipalFactory` for the registered user type. Apps using `ModulusUser` itself were not affected.
- Tokens now carry the user's tenant in a `tid` claim (host-level accounts get none), so `UseJwtClaimResolver()` can bind a caller to its
  tenant and reject a spoofed `X-Tenant-Id`. `PasswordGrantResult` gains `TenantId`; a custom `IPasswordGrantCredentialValidator` should set it.
- The `name` claim is the user name for every grant. The password grant used the display name (`FullName`) and a refresh the user name, so
  `ICurrentUser.UserName` and the `CreatedBy`/`UpdatedBy` audit columns changed with the token's age.
- `OutboxProcessor` saves each message's bookkeeping as soon as it is dispatched instead of once per batch (a crash mid-batch redelivered the
  whole batch), and both outbox processors stop a batch before its claim expires and release the rest, so a slow batch no longer races a peer
  that reclaims its rows. Lock expiry in the claim is compared against the application clock that wrote it, not the database's.
- HTTP idempotency: a claim for a request that is still running now holds its key for `Idempotency:InProgressLeaseSeconds` (default
  300, capped at `RetentionSeconds`) instead of the full retention period, so a node that crashed mid-request no longer answers every
  retry with 409 for a day. Completed responses are still kept for `RetentionSeconds`. `RedisIdempotencyStore` also no longer reports an
  empty fingerprint for a response completed after its claim expired, which made the middleware answer legitimate retries with 422.
- The password grant spends one password hash on every denial. An unknown user name, and an inactive, unconfirmed or locked-out account,
  used to be refused without hashing, so response times revealed which user names exist.
- Modules now shut down (`IModule.ShutdownAsync`) after every hosted service has stopped, as documented, instead of before: they released
  resources while the server was still draining requests and background workers such as the outbox poller were still running.
- **Security:** `TenantMiddleware` rejects (403) an authenticated caller whose token names a tenant the store no longer resolves (deactivated
  or deleted). The cross-check against the header used to be skipped in that case, so such a caller could pick any tenant with `X-Tenant-Id`.
  A token without a tenant claim (a host-level account) still selects a tenant by header, as before.
- The outbox processors restore a message's tenant with an empty slug, like the job queue and message consumers, instead of passing the
  tenant id as the slug.
- **MongoDB outbox and inbox could not write at all** with MongoDB.Driver 3.x unless the app registered a global Guid serializer: the
  driver refuses a `Guid` whose representation is unspecified. `MongoOutboxMessage` and `MongoInboxMessage` now store their Guid fields as
  standard UUIDs (`BsonGuidRepresentation(Standard)`). An app that registered `GuidRepresentation.CSharpLegacy` globally and has existing
  inbox rows keeps them readable only by migrating them to the standard representation.
- `AddModulusPersonalDataProtection` no longer fails a Production boot when the key ring is persisted in code (`PersistKeysToDbContext`,
  `PersistKeysToStackExchangeRedis`, ...) rather than through `KeyRingDirectory`. The check now runs at startup against the built Data
  Protection options and the host environment instead of reading `ASPNETCORE_ENVIRONMENT` while services are registered.

### Added — host tenant access policy (Modulus.Platform)
- `AddMultiTenancy(t => t.RequireHostTenantAccessPolicy("tenancy:switch"))`: a signed-in account without a tenant claim (a host-level
  account) must satisfy the named authorization policy before it may select a tenant through the header or subdomain, otherwise 403.
  Without the call, host accounts may act in any tenant, as before.

### Added — authorization-code + PKCE flow (Modulus.Identity, Modulus.Cli)
- `Identity:AllowAuthorizationCodeFlow` now works: `ModulusAuthorizeController` serves `/connect/authorize`, signs the user in through the app's own Identity cookie login (`/account/login`, returning to the
  same request; `prompt=login` and `max_age` force a new sign-in, `prompt=none` answers `login_required`) and issues a one-time code, which `/connect/token` redeems (`ModulusTokenController` routes the
  code grant through the same re-verification as a refresh: active user, lock-out, security stamp, current roles). PKCE is mandatory (`RequireProofKeyForCodeExchange`), consent is implicit
  (first-party clients). A mobile, desktop or single-page app therefore never handles the password.
- A web app with `--auth openiddict` turns the flow on and lists `Identity:Seed:RedirectUris` in Development (`{app}://callback`, `http://localhost:5173/callback`). `IdentitySeeding` brings the first-party client in
  line with those settings on every start (authorization endpoint, code grant, PKCE requirement, exact redirect URIs), so adding a redirect URI is a settings change. A web app with the token server always
  gets the Identity UI, which is its sign-in page (`NewAppCommand.WithSignInPage`).
- Verified end to end on a freshly generated web app: anonymous authorize is sent to the login page, sign-in returns to the request, the code is redeemed with the verifier, the token calls the gated API
  (200/201), refresh works, a replayed code is rejected (and revokes what it issued), a wrong verifier, a missing challenge and an unregistered redirect URI are refused.

### Added — generated APIs require the CRUD permission (Modulus.Cli)
- With the identity backend, every endpoint of a generated CRUD set declares `Permissions("{module}:{route}:manage")`, the same permission that guards the entity's admin page, and the `Admin` role holds it
  (`AddModulusAuthorization`, `AddPermissions`, `AddPermissionGrants` in `Program.cs`, also for an API app and for a later `generate-crud`). Anonymous callers get 401, a signed-in caller without the role 403.
  Verified on a generated web app and API app. Hosts without an identity backend keep endpoints as open as the host (`--auth none` still fails closed).
- The generated test project signs in as `Admin` and checks the gate (401 / 403 / 200).
- `generate-crud` keeps an existing app in step: a second entity in a module gets its own sidebar item and manifest feature (`UiNavSidecar`), and an admin page generated before permissions gets its
  `[Authorize(Policy = ...)]` guard (`UiAccessGates.EnsurePageGuard`). Program.cs lines follow the file's own indentation and order.

### Fixed — generated app tests and the Testing harness (Modulus.Testing, Modulus.Cli)
- The generated integration tests passed only by accident of ordering: `ModulusWebAppFactory` opened the SQLite keep-alive after Program.cs had already migrated and seeded, and never forced its test scheme as the
  default (so a host with its own default scheme answered 401). Keep-alives are now owned by the database registry and opened when a context's options are first built; the test scheme is forced as default.
- The generated app ships `appsettings.Testing.json` (throwaway certificates, password grant) for the token server, `!appsettings.Testing.json` in `.gitignore`, loads its own assemblies before the module-boundary
  rules scan, and its example integration event carries `[IntegrationEventName(...)]`.

### Added — app kind: `api` or `web` (Modulus.Cli)
- `modulus app --kind api|web` (asked interactively; `--ui-modules` alone implies `web`; a non-interactive run defaults to `api`). **`api`** creates a host with
  no UI at all (no Razor Pages, theme or UI packages). **`web`** creates the web app **and** keeps the API, so the same modules serve the UI and external
  clients (mobile, desktop, other systems). A web app always gets the UI foundation (`UI.Core`, the Tabler theme, `Platform`) even with no prebuilt module;
  `--ui-modules none` is now accepted (the help always said so). `--kind api --ui-modules …` is an error.
- The kind is recorded in the host project as `<ModulusAppKind>`. `generate-crud` scaffolds the admin page **by default for `web`** (`--no-ui` for the
  API side only), never for `api` (`--with-ui` is refused, with the one-line way to change the kind), and keeps the opt-in `--with-ui` for a host without the
  property (generated before app kinds). `ui add` and `ui eject` / `ui diff` refuse an `api` host. `modulus info` shows the kind.
- `modulus app` says what the chosen auth provider means: `--auth none` warns that no authentication scheme is registered while endpoints require an authenticated user
  (every API call answers 500 until one is added), naming external clients for a web app, and the generated `Program.cs` carries a comment.
- Fixed: `EnsureCsprojPackageReference` glued the closing `</ItemGroup>` to the new `PackageReference` line; `ModuleDiscovery.Inventory` threw when `src/API` was missing.

### Added — extension fields over the API for web apps (Modulus.UI.Core, Modulus.Cli)
- `EntityApiFields` (`Modulus.UI`): `VisibleExtraProperties`, `ValidateEntityFieldsForApi` and `ReadSubmittedEntityFieldText` give an API endpoint the same registry and per-field permission
  filter the admin page has. A field the caller may not see reads exactly like one that does not exist (`Unknown extension field 'X'`), an update only touches the fields it sends, and an
  empty value clears one. They are separate from `EntityFieldValues` because a form always posts every field, an API caller only what it changes.
- In a web app, `generate-crud` (and the example module of `modulus app --kind web`) now generates an API that carries `extraProperties` on create, update and read, validated and filtered through
  the registry: a 400 with an `errors` list for bad or hidden fields, and only visible fields returned. The DTO becomes a record with the (unfiltered) stored bag that the endpoints filter; the
  Presentation project references `Cobytelabs.Modulus.UI.Core`. Only for a fresh set (files are never overwritten); an API-only app never exposes the bag.
- Verified end to end on a generated web app: create with a field 201, out-of-range 400, gated field 400, GET shows only visible fields, update leaves unsent fields alone, an empty value clears.

### Added — identity backend for `--auth openiddict` (Modulus.Cli)
- `modulus app --auth openiddict` (either kind) generates an infrastructure-only `Identity` module (`AppIdentityDbContext`, design-time factory, `IdentityModule`, `IdentitySeeding`) so the
  local token server has users, roles and a token store. It is found by `modulus migrate` (`migrate add InitialCreate --module Identity`) and ignored when `generate-crud` picks a module.
- Startup seeds the `Admin` role and a public first-party client (`client_id` = the lower-cased app name); the first administrator is created only when no user exists and either
  `Identity:Seed:AdminEmail`/`AdminPassword` are configured or, in Development only, as `admin@{app}.local` with a random password logged once. Development turns
  `Identity:AllowPasswordFlow` on; the base settings leave it off.
- A web app gets `AddModulusSmartAuth()` (bearer for the API, cookie for pages), an API app makes the bearer scheme the default. Verified end to end: a token from `/connect/token`
  authenticates `POST`/`GET /api/...`, refresh and revoke work, anonymous calls get 401, and a web app's UI shows what the API created.
- Fixed: generated Create/Update/Delete and `generate-command` commands declare `[Transactional(typeof(IUnitOfWork))]`. With two `DbContext`s registered (any second module, or the
  identity database) they failed as "ambiguous transaction scope", so every generated POST answered 500.
- Fixed: the generated test project pins `System.Security.Cryptography.Xml` (a transitive high-severity advisory) when OpenIddict is chosen.

### Fixed — `AddModulusOpenIddict` order and smart auth (Modulus.Identity, Modulus.UI.Core)
- `AddModulusOpenIddict` now `TryAdd`s its deny-everything password validator, so calling it after `AddModulusIdentity` no longer clobbers the real one (every password grant used to
  answer "username or password is incorrect").
- `AddModulusSmartAuth` now sets the authenticate and forbid defaults too (via `PostConfigure`, whichever of it and `AddIdentity` is registered first): `AddIdentity` sets its own
  cookie as the authenticate default, which beat `DefaultScheme`, so bearer callers were never authenticated (403).

### Added — extension-field storage: `IHasExtraProperties` (Modulus.Core, Modulus.EntityFrameworkCore, Modulus.UI.Core)
- `IHasExtraProperties` (`Modulus.Core.Abstractions.Entities`) marks an entity whose extension-field values live in an
  `ExtraProperties` dictionary of invariant-culture text. `ModuleDbContext` maps it as a required JSON text column on every implementing
  entity (`UseModulusExtraProperties`), with a content-based value comparer so in-place edits are saved; a new entity stores `{}`.
- `entity.SetExtraProperties(values)` merges (null or empty removes the key, unmentioned keys are kept) and
  `entity.GetExtraProperty(name)` reads one value.
- UI side: `registry.ReadEntityFieldText(entity, user, Input.Extra)` returns the visible fields as canonical text (null for an emptied
  field) for `SetExtraProperties`, and `EntityField.ToText(value)` is the canonical text form (round-trips through `TryConvert`).
  A field the user lacks the permission for is left out, so saving cannot set or erase it.
- Adding the marker to an existing entity needs a migration for the new `ExtraProperties` column (not null, default `'{}'`).

### Added — `modulus ui eject` and `modulus ui diff` (Modulus.Cli)
- `modulus ui eject <Component>… | --all` copies a framework component view (`Card`, `DataTable`, `Input`, …; `--list` shows them) into the app at
  `Views/Shared/Modulus/{Component}/Default.cshtml`, where it takes precedence over the theme and the framework default with no registration. It also
  creates the folder's `_ViewImports.cshtml` (`@using global::Modulus.UI` + tag helpers) when missing. Existing files are skipped unless `--force`.
- The first line of an ejected file records the framework version and a hash of the original, so `modulus ui diff [Component]` can say whether an override is
  *identical*, *customized*, *outdated* (the framework changed since and you did not), or in *conflict* (both changed), and prints the line diff.
  `--check` exits 1 for outdated/conflict, for CI after a framework upgrade. `--summary` lists statuses only.
- The views are embedded in the CLI from the packages (which ship them compiled). Beyond components, `ui eject` takes an installed **feature UI** (`Users`, `Identity`,
  `Tenancy`, `Permissions`, `Settings`, `AuditLogging`, `Notifications`, `Files`), Core's `Shared` partials, the **theme** (`Tabler`: layouts, shell partials, error pages), or a
  single view (`Users/Details`, `Account/Login`, `Tabler/Layouts/Application`), so no Modulus UI is out of the app's reach. A page's handlers stay in the package: the app owns
  the markup. The command writes the nearest `_ViewImports.cshtml` too (an ejected view compiles in the app's assembly) and refuses a UI the app has not installed
  (`modulus ui add X`). `ui diff [target]` classifies pages and theme views the same way.
- Verified end to end: all 20 component views, then all 66 views (components, eight feature UIs, Core partials, theme) ejected into a generated web app and built with 0 warnings;
  the overrides won at runtime with the right layouts and the ejected login signed in; `ui diff --check` reported customized, conflict and identical and exited 1.
- New `Modulus.UI.Ejection.Tests` compiles every ejectable view in a Razor host (as an app's assembly would) and asserts the app copy beats the package's.

### Fixed — feature UIs rendered in another package's layout when installed together (Modulus.UI.*)
- Each feature UI shipped `Pages/_ViewStart.cshtml` (and `_ViewImports.cshtml`) at the same virtual path; with several installed the first won for all, so with Identity
  present every admin page rendered in the login-card `Account` layout. They now live in each package's own page folders (`Account`, `Users`, `Roles`, `Tenancy`,
  `Permissions`, `Settings`, `AuditLogs`, `Notifications`, `Files`; Core: `Pages/Shared`). Regression test in both registration orders.

### Added — `AddModulusPageAuthorization()`; generated web apps no longer serve admin pages to anonymous visitors (Modulus.UI.Core, Modulus.Cli)
- A feature UI gates its pages only when the app sets `RequirePermission` (default: open), so a freshly generated web app answered `/Users` with the user list to
  anyone. `AddModulusPageAuthorization(params string[] anonymousFolders)` requires a signed-in user for every Razor Page except `/Account` (or the folders you name);
  a feature UI's `RequirePermission` still applies on top. The web app template calls it after `AddModulusSmartAuth()`; API hosts have no pages and do not.
- Implemented with `PostConfigure<RazorPagesOptions>`: `AddRazorPages()` replaces the conventions collection, so a `Configure` registered before it is lost.

### Added — admin UIs of a generated web app are restricted to administrators (Modulus.Cli)
- A sign-in is not enough for the admin pages: any signed-in user could open `/Users`. `modulus ui add` and `modulus app --ui-modules` now set the UI's
  `RequirePermission` in `appsettings.json` (`UsersUi`, `TenancyUi`, `PermissionsUi`, `SettingsUi`, `AuditLoggingUi`, `FilesUi`), register `AddModulusAuthorization()` and grant
  the permission to the `Admin` role in `Program.cs`. Identity and Notifications stay open to any signed-in user. Skipped for a host with no sign-in (nobody could hold the
  permission), and an existing `appsettings.json` section is never rewritten.
- Verified on a generated web app: the administrator gets 200, a self-registered user is redirected to the access-denied page, an anonymous visitor to the login page.

### Added — `generate-crud --with-ui` pages require a permission (Modulus.Cli)
- In a host with the sign-in (a generated web app) the admin page for `Catalog.Product` requires `catalog:products:manage`: `[Authorize(Policy = ...)]` on the page, the nav item
  hidden without it, the permission declared in the registry (listed by the Permissions UI) and granted to the `Admin` role in `Program.cs`. A host without a sign-in is unchanged.
- The wiring for the admin UIs and CRUD pages also registers `AddGrantStorePermissionChecker()`, so the sidebar shows the gated items to a user whose role holds the permission.

### Fixed — `AddModulusIdentity` left `ICurrentUser` as the anonymous default (Modulus.Identity)
- `AddModulus`, `AddMediator` and `AddModulusUi` register the fail-closed `NullCurrentUser` with `TryAdd`; one registered first turned `AddModulusIdentity`'s `TryAdd` of
  `ClaimsPrincipalCurrentUser` into a no-op, so in a generated web app even the signed-in administrator was anonymous to menu filtering, entity-field permissions and audit.
  `AddModulusIdentity` now replaces that default (and only that default; an app's own `ICurrentUser` is kept).

### Changed — `TablerShell` and `TablerAssets.IsAlpine` are public (Modulus.UI.Theme.Tabler)
- Ejected theme views compile in the app's assembly and call them.

### Added — `generate-crud` supports extension fields on the create form (Modulus.Cli)
- A generated entity now implements `IHasExtraProperties` (JSON `ExtraProperties` column, no per-field schema change), and
  `Create{Entity}Command` takes an optional `ExtraProperties` that its handler merges into the entity with `SetExtraProperties`.
- With `--with-ui` the create form renders `<m-fields entity="@Model.EntityKey" for="Input.Extra" />`, so fields another module contributes
  with `ConfigureEntityUi("Catalog.Product", e => e.Fields.Add(...))` appear with no page edit. The page validates them first (422 with the error
  under the right field, posted values kept) and saves only the fields the user may see.
- Existing files are not rewritten: when the entity or create command on disk predates this, the generated UI omits `m-fields` and still
  compiles (`GenerateCrudCommand.SupportsExtraFields`). An API-only app's endpoints and DTOs do not expose the bag (a web app's do, through the registry: see the API entry above). A new entity's table has the extra
  column, so a migration scaffolded afterwards includes it.
- Verified end to end on a generated app: build 0/0, contributed fields rendered, an out-of-range value returned 422 and stored nothing, a valid
  post stored `{"Bin":"A-7","ReorderLevel":"25.5"}`.

### Added — `generate-crud --with-ui` generates an edit modal (Modulus.Cli)
- Each row gets an Edit button that loads a modal (`_EditForm`) pre-filled with the stored name and extension values; saving validates the
  contributed fields, merges them into the entity and swaps the refreshed table in while closing the modal. A failed save (422) re-renders the modal
  in place with the error under the right field.
- `Update{Entity}Command` gains an optional `ExtraProperties` (null changes none; an emptied field removes its key; fields the user cannot see are
  untouched). The modal reads the stored values through a new UI-only `Get{Entity}ForEditQuery`, so no API endpoint or DTO exposes the bag.
- Generated only for a theme host whose update command already carries `ExtraProperties` (the modal container comes from the theme); `--no-theme`
  and older CRUD sets keep the create-only page.
- Verified end to end on a generated app: modal pre-filled (`A-7`, `25.5`), out-of-range value returned 422 in the modal, a valid save returned
  `HX-Retarget`/`HX-Reswap` plus close-modal and toast, and the stored JSON went from `{"Bin":"A-7","ReorderLevel":"25.5"}` to `{"ReorderLevel":"30"}`
  after renaming and clearing `Bin`.

### Changed — `generate-crud --with-ui` list pages use the entity registry (Modulus.Cli)
- The generated `_Table` partial is now an `m-datatable entity="@Model.EntityKey"` with `<m-entity-columns />`, per-row
  `<m-entity-cells>` and `<m-entity-actions>`, so columns and row actions another module contributes with `ConfigureEntityUi("Catalog.Product", ...)`
  appear without editing the page. The page model exposes `EntityKey` (`{Module}.{Entity}`), injects `IEntityUiRegistry` and `ICurrentUser`,
  and loads the contributed column values once per page (also on every htmx table swap). `_Table` now takes the page model instead of the item
  list. Pages already generated are not rewritten (`generate-crud` never overwrites existing files).
- Verified end to end on a generated app (build, boot, htmx create): contributed header, cell and action rendered, delete form unchanged.

### Added — entity extension columns and row actions (Modulus.UI.Core)
- `ConfigureEntityUi` now also carries `e.Columns` and `e.Actions`. An `EntityAction` is a per-row link or htmx button (exactly one of
  `url` / `hxGet` / `hxPost`, `{id}` expanded URL-encoded, target the modal or the row, optional required permission); an `EntityColumn`
  names an `IEntityColumnValueProvider` type that loads the column's values for a whole page of rows in one call.
- `<m-datatable entity="...">` appends the visible contributed headers (at an optional `<m-entity-columns />` marker, default after the
  last column); `<m-entity-cells entity row-id values />` writes the matching cells (a dash when empty) and
  `<m-entity-actions entity row-id />` the row's buttons, all overridable views (`EntityCells`, `EntityActions`).
- `registry.LoadEntityColumnsAsync(services, entity, user, rowIds)` runs each visible column's provider once per page. Contributions
  needing a permission the user lacks are neither rendered nor loaded.
- `IEntityUiRegistry` gained `GetVisibleColumns` / `GetVisibleActions`; the field-only `EntityFieldCollection` became the generic
  `EntityContributions<T>` (`Fields`, `Columns`, `Actions`).

### Added — entity extension fields and `m-fields` (Modulus.UI.Core)
- `services.ConfigureEntityUi("Catalog.Product", e => e.Fields.Add(new EntityField(...)))` lets one module contribute form fields
  to another module's entity (label, type, tab, order, `ValidationAttribute`s, optional required permission, hint). Contributions
  accumulate in module registration order, a later module can `Fields.Remove` an earlier one's field, and `IEntityUiRegistry` is
  frozen on first use.
- `<m-fields entity="Catalog.Product" for="Input.Extra" tab="Inventory" />` renders the visible contributed fields through the
  overridable `Input` component (new overridable `Fields/Default` wrapper). Values post as a `Dictionary<string, string?>`
  (`Input.Extra[ReorderLevel]`); the posted value and per-field errors survive a 422 re-render.
- `registry.ValidateEntityFields(...)` / `registry.ReadEntityFields(...)` validate a post with the fields' own rules and return
  typed values. Fields needing a permission the user lacks are neither rendered, validated nor read.
- Supported field types: string, bool, int, long, decimal, double, DateOnly, DateTime, TimeOnly (and nullable), converted with the
  invariant culture.

### Added — `m-line-items` editable child rows (Modulus.UI.Core)
- `<m-line-items for="Input.Lines" row-partial="_LineRow" add-label="Add line" />` renders one row partial per item of a
  collection (invoice lines, a bill of materials) plus an add button and a remove button per row. The row partial is an
  ordinary partial whose model is the element type, so its fields are plain `<m-input for="Sku" />`s; each row's fields are
  named `Input.Lines[i].Sku`, so the collection model-binds with the default binder, and a 422 re-render puts every row's
  posted values and errors back on the right row.
- A blank row is rendered once into a `<template>`; the new `mLineItems` Alpine component (CSP-safe) clones it for "add"
  and renumbers the remaining rows after a "remove", so indexes stay contiguous. Overridable through
  `Views/Shared/Modulus/LineItems/Default.cshtml` (keep its `data-line-*` hooks).

### Added — `m-file` upload field and `m-form multipart` (Modulus.UI.Core)
- `<m-file name="file" />` (handler parameter) or `<m-file for="Input.Attachment" />` (an `IFormFile` member) renders a
  labelled file picker with `accept`, `multiple`, `hint`, required marker and validation errors. Overridable through
  `Views/Shared/Modulus/File/Default.cshtml`.
- `<m-form multipart="true">` posts as `multipart/form-data` (plus `hx-encoding` when it has a `target`).
- The Files UI upload form now uses both, and shows the missing/oversized-file error next to the field.

### Changed — `generate-crud --with-ui` installs the Tabler theme (CLI)
- `modulus generate-crud <Entity> --with-ui` now also references `Cobytelabs.Modulus.UI.Theme.Tabler` and wires
  `AddTablerTheme(builder.Configuration)` (plus its `using`). Pass `--no-theme` to keep Core's built-in layout or
  bring your own `ITheme`. Running it again on a host that was wired without a theme adds the theme.
- Generated pages resolve their layout through `GetThemeLayout()` (the page uses `HttpContext.`, `_ViewStart` uses
  `Context.`), and fall back to Core's layout when no theme is registered.
- The generated create form resets itself with the shared `mResetOnSuccess` Alpine component instead of an inline
  `hx-on::after-request` script, so generated pages are CSP-clean; it resets only after a successful request.

### Changed — `app --ui-modules` installs the Tabler theme too (CLI)
- `modulus app <name> --ui-modules …` now also references `Cobytelabs.Modulus.UI.Theme.Tabler` and wires
  `AddTablerTheme(builder.Configuration)`; `--no-theme` opts out. Choosing no UI modules installs no theme.

### Fixed — `app --ui-modules` wired nothing, and `ui add` / `app --ui-modules` produced a non-compiling `Program.cs` (CLI)
- The app command matched module ids (`identity`) against the catalog id (`Modulus.Identity`), so no chosen UI module
  was ever installed or wired. It now resolves them through the catalog.
- `UiHostWiring` only added the theme's namespace: `using Modulus.UI;` and each module's extension namespace
  (`Modulus.UI.Files`, …) were missing, so `AddModulusUi()` / `Add…Ui()` / `Map…Ui()` did not compile. Both are now added.

### Added — `ui add` / `app --ui-modules` register the backend services a feature UI needs (CLI)
- Files → `AddFileStorage`, Settings → `AddModulusSettings`, Notifications → `AddModulusNotifications`, AuditLogging →
  `AddModulusAuditLogging`, Tenancy → `AddMultiTenancy`, Permissions → `AddModulusAuthorization` (with their `using`s).
  Before, a freshly generated app served these pages as HTTP 500 until the host registered the service by hand. A
  registration the host already has (for example `AddS3FileStorage`) is left alone. Identity/Users still need an
  app-specific user store.

### Fixed — `LocalFileStorage` threw "The path is empty" when `Storage:BasePath` was unset
- `StorageOptions.BasePath` defaults to `""`, so the `?? "storage"` fallback never applied and the first file operation
  failed. An empty or whitespace base path now falls back to `./storage`.

### Fixed — CLI host wiring inserted `using` lines between statements
- `UiHostWiring` inserted `Environment.NewLine` (CRLF on Windows) into LF `Program.cs` files; a second wiring pass then
  detected CRLF and anchored its `using` insert wrongly, producing uncompilable code (CS1529). Inserts now use the
  file's own line ending.

### Added — `Modulus.UI` components
- Display: `m-stat`, `m-empty-state`, `m-detail-list`/`m-detail`, `m-timeline`/`m-timeline-item`, `m-confirm`.
  Forms: `m-input` and `m-select` (label, required marker, errors and the posted value come from the model).
- `m-datatable source="…" refresh-on="product:changed"` re-queries its rows when an entity `*:changed` event arrives.

## [1.4.0] - 2026-09-15

### Fixed — Scriban vulnerable to High/Critical advisories (CLI)

`dotnet list package --vulnerable` flagged `Scriban 6.5.0` (High,
GHSA-wgh7-7m3c-fx25 et al.), and the `6.6.0` patch still carried a Critical
sandbox escape (GHSA-5wr9-m6jw-xx44, fixed in `7.0.0`). Upgraded to
`Scriban 7.4.0`; the only breaking change touching the CLI was
`ITemplateLoader.LoadAsync` returning `ValueTask<string?>`
(`TemplateEngine.TemplateLoaderImpl` updated). Audit is now clean across every
project and all 136 CLI template-rendering tests pass unchanged.

### Added — per-tenant database migration fan-out

`MigrateModulusDatabasesAsync` only migrated the ambient/host database, so apps
with per-tenant connection resolvers had no framework path to bring tenant
databases to the current schema. `Modulus.MultiTenancy.EntityFrameworkCore` now
exposes `TenantDatabaseMigrationExtensions.MigrateModulusDatabasesForTenantsAsync(mode, ct)`:
migrates the host database first, then enumerates `ITenantStore.ListAsync()`
(new method, default returns empty; `EfTenantStore` lists active tenants in
slug order) and re-runs the migration inside each tenant's `Change(tenant)`
scope. Intended for a dedicated migrator job / init container, not every replica.

### Added — MongoDB outbox management API + session transactions

Two gaps in the Mongo outbox path: no operator API, and the writer's documented
non-transactional limitation. `Modulus.Outbox.MongoDB` now ships
`MapModulusMongoOutboxManagement` (list/inspect/replay/purge over the outbox
collection with server-side filter/sort/skip/limit, same models and
`messaging:manage` permission as the EF endpoints) and
`IMongoOutboxSessionProvider`: when a unit of work flows its
`IClientSessionHandle`, the writer's insert joins that session's transaction
(atomic with domain writes on a replica set), otherwise it falls back to a
plain insert. Consumer-side inbox dedup still applies either way.

### Added — config-bound OpenTelemetry bootstrap

Hosts hand-rolled OTLP wiring (the TradeFlow sample carried its own
`AddAppTelemetry`). `Modulus.Observability` now ships
`ModulusOpenTelemetrySetup.AddModulusOpenTelemetry(configuration, environment)`,
binding the `OpenTelemetry` section (`Enabled`/`ServiceName`/
`EnableConsoleExporter`/`Otlp:Endpoint|ExportTraces|ExportMetrics`) and wiring
ASP.NET Core + HttpClient + Runtime instrumentation plus the Modulus
sources/meters. Exporters are only added when explicitly enabled (OTLP needs an
endpoint), so a default app boots with no export overhead. New packages:
`OpenTelemetry.Exporter.OpenTelemetryProtocol`, `Exporter.Console`,
`Extensions.Hosting`, `Instrumentation.Http`, `Instrumentation.Runtime`.

### Fixed — outbox management list loaded every dead-letter row into memory

The EF `GET /outbox/dead-letters` endpoint pulled **all** dead-letter rows from
**every** module context into memory before filtering/paginating in process —
under a failure storm this is unbounded. Filters are now pushed to the DB and
each context contributes at most `page*pageSize` rows. Replay is also narrowed
to dead-lettered rows only (`ProcessedAt == null && RetryCount >= MaxRetries`)
via batched `ExecuteUpdateAsync`, and the cleared error is archived to the log
with the acting user instead of being nulled away silently.

### Fixed — module shutdown aborted on the first module that threw

`ModuleLoader.ShutdownAllAsync` had no per-module try/catch: one module's
`ShutdownAsync` throwing aborted the reverse-order loop, so every module still
queued (earlier in registration order, later in shutdown order) never got its
own `ShutdownAsync` called — leaking connections and dropping in-flight work
on a shutdown that was already underway. Each module's shutdown is now
individually wrapped; a failure is logged and shutdown continues with the
remaining modules. **Breaking**: `IModuleLoader.ShutdownAllAsync` now takes
`IServiceProvider` (to resolve a logger), matching `InitializeAllAsync`'s
existing signature.

### Fixed — no environment guard on `UseDevelopmentCertificates`

Nothing checked at runtime whether `Identity:UseDevelopmentCertificates` was
enabled in Production — only a doc comment said "Development only". Since
every environment-specific `appsettings.*.json` is gitignored repo-wide (only
the base `appsettings.json` is tracked, anywhere in the repo — including
samples), a deployment with no local `appsettings.Production.json` override
falls back entirely to the base file's settings, which enable both
`UseDevelopmentCertificates` and `AllowPasswordFlow` for local dev. Nothing
previously stopped that combination from silently reaching a Production
deployment and signing every token with OpenIddict's ephemeral,
regenerated-per-restart development certificate. `AddModulusOpenIddict` now
registers a `DevelopmentCertificateGuard` hosted service that fails fast at
startup if the flag is set while `IHostEnvironment.IsProduction()` is true —
this is the actual enforcement point regardless of which config file (or
none) a given deployment supplies.

### Fixed — inbox dedup was silently broken in both registration orderings the framework ships (breaking, migration required)

`AddInbox<TContext>`/`AddMongoInbox` decorated `IIntegrationEventHandler<T>`
registrations by mutating `IServiceDescriptor`s at the moment they ran — which
only worked if every handler was already registered first, and only if
`AddInbox` ran once. Neither held:

- **CLI-generated apps** call `AddModulus(...)` (which runs every module's
  `AddInbox`) *before* `AddModulusEvents(...)` registers any handlers — the
  decorator ran against zero handlers, so the inbox silently provided **no
  deduplication at all**.
- **Multi-module apps calling `AddModulusEvents` first** (e.g. TradeFlow, 15+
  modules each calling `AddInbox`) re-wrapped the already-wrapped descriptor on
  every subsequent call, nesting up to N decorators per handler. The outer
  claim always deferred on the inner claim for the same EventId, so every
  integration event dead-lettered without the real handler ever running —
  logged and counted as a dedup hit (`modulus.inbox.dedup_hits`),
  indistinguishable from healthy deduplication.
- Independently, the claim key was the bare EventId with no handler
  discriminator: an event with **more than one** handler had the first to
  claim mark it `Processed`, silently skipping every other handler forever.

**Fixed** by moving the wrap from DI-registration time to dispatch time.
`AddInbox`/`AddMongoInbox` now register a stateless
`IIntegrationEventHandlerDecorator` (new seam in `Modulus.Events.Abstractions`,
`TryAddSingleton` — idempotent across repeated `AddInbox` calls);
`IntegrationEventDispatcher` and `InProcessModuleBus` both wrap each handler
they resolve, at the moment they dispatch — after every handler *and* every
inbox registration has run, regardless of which came first in `Program.cs`.

- **Breaking schema change**: `InboxMessage`/`MongoInboxMessage` gain a
  `HandlerName` column (the wrapped handler's `Type.FullName`); the EF Core
  primary key becomes `(Id, HandlerName)` and the Mongo claim key becomes a
  unique compound index on `(EventId, HandlerName)` instead of relying on
  `_id` alone. **Apps must run `modulus migrate add` per module using
  `AddInbox`** before deploying this version.
- **Migration safety**: rows written before this column existed are honoured
  for *any* handler claiming that EventId (a legacy `Processed`/dead-lettered
  row is skipped for every handler; a legacy row still eligible to claim is
  "adopted" by the first handler that claims it) — an in-flight upgrade
  neither reprocesses an already-handled event nor drops one still mid-flight.
- `IInboxStore.TryClaimAsync`/`MarkProcessedAsync`/`MarkFailedAsync` all gained
  a `handlerName` parameter — a breaking change to the (rarely
  directly-implemented) `IInboxStore` interface.

### Fixed — Quartz delayed/recurring jobs ran with no ambient tenant

`QuartzJobScheduler.EnqueueAsync` populated `tenantId`/`correlationId` in the
job's `JobDataMap`, but `ScheduleAsync` (delayed) and `AddRecurringAsync`
(cron) built theirs with only `["args"]` — `QuartzJobAdapter` silently opens
no tenant scope when those keys are absent, so on the framework's only
production-durable scheduler, every delayed or recurring job ran outside
tenant isolation while immediate jobs worked correctly, with nothing logged.
All three scheduling paths now build their `JobDataMap` through one shared
helper. New `Modulus.BackgroundJobs.Quartz.Tests` project (none existed) adds
regression coverage for all three paths.

### Fixed — `MemoryCacheService` had no tenant scoping, unlike `RedisCacheService`

`RedisCacheService.TagKey` prefixes tag keys with the ambient tenant id so two
tenants sharing a tag name (e.g. `"catalog"`) can't invalidate each other's
entries; `MemoryCacheService`'s tag index was a flat dictionary keyed on the
raw tag with no tenant awareness at all. In a multi-tenant app running the
in-memory cache — the default — two tenants using the same tag name could
invalidate each other's cache entries. `MemoryCacheService` now applies the
identical `TagKey` scoping as `RedisCacheService`, so the two
`ICacheService` implementations behave the same regardless of which one an
app has wired up.

### Fixed — background-job/lock failures were compiled out of Release builds

Three catch blocks reported failures via `System.Diagnostics.Debug.WriteLine`,
which is `[Conditional("DEBUG")]` and therefore removed entirely from Release
builds: `QuartzJobScheduler`'s recurring-job schedule/remove failures, and
`RedisDistributedLock`'s failed lock-release. All three ran on fire-and-forget
paths with nothing else to surface the error, so a production failure to
schedule a recurring job or release a distributed lock was silently invisible
— no log, no metric, no exception. Both types now take an injected `ILogger`
and log at `LogError`/`LogWarning`, matching `ChannelJobQueue`'s existing
pattern.

### Changed — explicit module registration (breaking)

The `[DependsOn]` module-dependency mechanism has been removed. Modules are now
registered explicitly in `Program.cs`; registration order is authoritative for
every lifecycle phase (config phases, `InitializeAsync`; `ShutdownAsync` runs in
reverse).

- **Removed**: `[DependsOn]` attribute, `IModule.DependsOn`, `ModuleGraph`
  (topological sort / cycle detection), `ModuleDependencyNotFoundException` /
  `ModuleDependencyResolutionException` / `ModuleCycleException`, and the
  `AddModulus<TStartupModule>(configuration)` startup-module overload.
- **Added**: `AddModulus(IConfiguration, Action<ModulusBuilder>)` +
  `ModulusBuilder.AddModule<T>()` / `AddModule(Type)` — Program.cs is the
  composition root; duplicate registrations are ignored (idempotent). Generated
  apps no longer ship an `{App}HostModule`.
- **CLI**: `modulus add-module` now wires `modules.AddModule<{Module}Module>()`
  into Program.cs instead of `[DependsOn]` on a host module (detects the
  `AddModulus(` anchor; refuses with migration guidance on legacy
  `AddModulus<` apps).
- **Observability**: `GET /health/graph` now returns an ordered module
  inventory (`name`, `type`, `initOrder`) instead of a mermaid dependency graph.
- Migrating: replace `builder.Services.AddModulus<HostModule>(config)` with an
  explicit `AddModulus(config, modules => modules.AddModule<A>()...)` listing
  every module (the old host module's `[DependsOn]` list is the source of
  truth for the order), then delete the host module class.

### Fixed — CLI template & testing-harness bugs (found by regenerating an app e2e)

- **`NuGet.config` template generated invalid XML** — the guidance comment
  contained `--package-source`, and `--` is illegal inside XML comments, so
  every freshly generated app failed restore with "NuGet.Config is not valid
  XML". Comment reworded to avoid the double dash.
- **`Program.cs` template missed namespace imports** — the host usings never
  included `Modulus.AspNetCore.{Correlation,Cors,FeatureFlags,HealthChecks,
  Idempotency,OpenApi,RateLimiting,Security,Versioning}`, so every generated
  app failed to compile its own middleware wiring (`AddModulusCorrelation`,
  `AddModulusRateLimiting`, …). All nine imports added.
- **`ModuleBoundaryRules` was inoperative** — it scanned only `Modulus.*`
  framework assemblies (never the app's own modules/events) and resolved
  `typeof(IModule)` against a local placeholder interface nothing implements,
  so `FindModuleTypes()` always returned empty and app-owned integration
  events were never name-checked. Now scans all non-dynamic assemblies
  (ReflectionTypeLoadException-safe), skips abstract bases (no more
  `IntegrationEventBase` false positive), and uses the real
  `Modulus.Core.Abstractions.IModule`.

### Fixed — Production-hardening pass

Security & correctness fixes across transports, identity, tenancy, and the
request pipeline:

- **Repo hygiene** — tracked `build/*.props` (imported unconditionally by
  `Directory.Build.props` but previously gitignored); removed
  `.claude/settings.local.json` from the index.
- **Kafka consumer** — failed deliveries are re-seeked with capped exponential
  backoff (`MaxDeliveryAttempts`, default 5); exhausted messages are committed
  past and logged instead of hot-looping the partition.
- **Broker dispatch context** — RabbitMQ and Kafka consumers restore the
  ambient tenant/correlation scope around handler invocation via the shared
  `EnvelopeAmbientScope`, matching HTTP-request semantics downstream.
- **`TransactionBehavior`** — dedupes resolved contexts by runtime type and
  begins transactions inside the try block, so a failure while starting a
  transaction rolls prior contexts back cleanly.
- **Identity token endpoint** — the password-grant subject-activity check now
  inspects the principal produced by sign-in (previously the ambient
  controller user, anonymous during token issuance); default granted scopes
  include `openid` and `offline_access`.
- **External IdP token validators** — OIDC discovery validators are cached per
  metadata-address/audience set; all five adapters (Auth0, Okta, AzureAd,
  Duende, Authentik) gained optional `Audience` validation; fixed the AzureAd
  v2.0 authority's token-endpoint path; Duende userinfo calls authenticate with
  client credentials; subject lookups are URL-escaped.
- **CLI templates** — `Modulus.Data.Abstractions` package references follow the
  framework version instead of a hardcoded `1.0.0`; generated apps can embed a
  local package feed via `modulus app --package-source`; `--database` /
  `--migration-engine` values are validated up front with clear errors.
- **Query cache isolation** — `CachingBehavior` includes the ambient tenant id
  in cache keys, closing a cross-tenant response leak between tenants whose
  requests serialise identically.
- **Rate limiting** — a custom evictable fixed-window limiter plus background
  sweeper removes idle partitions, bounding memory under per-user/per-IP churn;
  options are bound once so `IOptions` and middleware behaviour cannot diverge.
- **HTTP idempotency** — replay keys are scoped by tenant *and* authenticated
  caller; bodies larger than `IdempotencyOptions.MaxResponseBytes` (default
  1 MB) are executed but not cached; `Date` and `Set-Cookie` headers are never
  replayed.
- **Subdomain tenant resolver** — host matching requires the dot boundary
  (`.baseDomain`), blocking spoofed hosts such as `attacker-modulus.app`;
  requests to the bare domain resolve to no tenant instead of throwing; slugs
  are length- and charset-validated before hitting the store.
- **Outbox writer routing** — direct `IOutboxWriter.WriteAsync` callers resolve
  the owning module context through `IEntityContextMap` instead of whichever
  `DbContext` happened to be registered last.
- **SQLite in-memory provider** — each context gets its own uniquely named
  shared-cache database (sharing one name made second+ modules' schema setup
  silent no-ops), and a real opened keep-alive connection replaces the
  lazily-created keyed singleton nothing ever resolved.
- **Role claims** — server-side permission resolution accepts both
  `ClaimTypes.Role` and short-form `role`, so tokens validated with inbound
  claim mapping disabled authorise correctly.

### Added — Production-hardening pass

- **Outbox purge** — EF Core and MongoDB processors delete dispatched and
  dead-lettered rows older than `OutboxOptions.PurgeAfterDays` (default 7,
  0 disables) in bounded batches, running before the empty-poll short-circuit
  so steady-state tables stay bounded.
- **dbsh migration engine** — SQL-first alternative to EF Core migrations.
  Each module can independently use EF Core or dbsh; the CLI auto-detects
  the engine per module and dispatches `dotnet ef` or `dbsh` accordingly.
  `--migration-engine dbsh` on `modulus app` / `modulus add-module` generates
  `Database/Config/migration.json` (provider + `${VAR}` connection) and
  `Database/Migrations/{Module}/` for hand-written `.sql` files.
  `ExternallyManaged<TContext>()` marks the context so startup skips it.
  `modulus doctor` validates `dbsh` availability. `modulus migrate add`
  scaffolds a SQL stub; `modulus migrate update` runs `dbsh init && dbsh migrate`.
- **Release workflow gates** — tag-triggered releases run unit *and*
  integration tests before packing/publishing.
- Package `<Description>` metadata filled in for every library; README and
  AGENTS.md project counts/layout brought in line with the actual tree
  (31 src projects).

### Changed — Package consolidation (55 → 23)

The framework was consolidated from 55 packages down to 23 focused packages
(the solution has since grown back to 31 as new opt-in providers landed).
Namespaces are preserved — types keep their original namespaces (e.g.
`Modulus.Core.Abstractions.IModule`) even when compiled into a different
assembly. Only `<ProjectReference>` / `<PackageReference>` names changed.

- **Merged abstractions into implementations:**
  `Core.Abstractions` → `Core`, `EFCore.Abstractions` → `EFCore`,
  `Mediator.Abstractions` → `Mediator`, `Events.Abstractions` → `Events`,
  `Inbox.Abstractions` → `Inbox`, `SignalR.Abstractions` → `Platform`,
  `Identity.Abstractions` → `Identity`.
- **`Outbox.Abstractions` kept separate** — it is the seam that prevents a
  circular dependency (`EFCore` → `Outbox.Abstractions`, `Outbox` → `EFCore`).
- **Merged platform services:** `MultiTenancy`, `Authorization`,
  `BackgroundJobs`, `Caching`, `Storage`, `SignalR` → `Modulus.Platform`.
- **Merged identity adapters:** 6 external IdP validators + EF Core mapping →
  `Modulus.Identity`.
- **Merged observability:** `Diagnostics` + `OpenTelemetry` →
  `Modulus.Observability`.

### Removed — Dropped stubs

The following stub/unmaintained packages were removed (can be re-added as
needed): Cassandra, CosmosDB, DynamoDB, Elasticsearch, Redis, Dapper,
`EventBus.ServiceBus`, `EventBus.Sqs`, `SignalR.Azure`, `SignalR.Redis`,
`BackgroundJobs.Hangfire`, `BackgroundJobs.Quartz`, and `Modulus.Benchmarks`.

### Added

- **CLI scaffolding tool** (`Modulus.Cli`) — Spectre.Console.Cli + Scriban
  `dotnet tool` that generates complete solutions, modules, and CRUD code
  (`modulus app`, `modulus module`, `modulus add-module`, `modulus generate-crud`),
  replacing the previous `dotnet new` templates and `Modulus.App` sample.

### Fixed — Architectural defects

- **Transactional outbox (dual-write):** `ModuleDbContext.SaveChangesAsync`
  now enqueues domain events that implement `IIntegrationEvent` to
  `IIntegrationEventOutbox` (backed by `EfOutboxWriter`) *before* calling
  `base.SaveChangesAsync`, so the outbox row(s) participate in the same DB
  transaction. The outbox was previously registered but completely unwired.
  `EfOutboxWriter` now implements both `IOutboxWriter` and
  `IIntegrationEventOutbox`, resolving `DbContext` lazily via
  `IServiceProvider` to break the circular DI dependency.
- **Outbox row-locking & retries:** `OutboxProcessor` claims rows atomically
  via an `ExecuteUpdateAsync` whose `WHERE` re-checks `LockedUntil`
  (provider-agnostic `FOR UPDATE SKIP LOCKED` equivalent), so multiple app
  instances no longer duplicate-dispatch every event. Failed dispatches
  schedule exponential backoff (`NextAttemptAt`) and dead-letter after
  `MaxRetries` instead of being silently dropped. `OutboxProcessor` is now
  registered in DI.
- **Inbox dedup (EF Core & MongoDB):** `AddInbox<TContext>` and
  `AddMongoInbox` now decorate all `IIntegrationEventHandler<T>`
  registrations with an idempotent decorator backed by a common
  `IInboxStore` (`EfInboxStore` / `MongoInboxStore`). Previously the inbox
  stores were registered but the handler pipeline was never decorated —
  providing zero dedup. The EF Core decorator also resolves the inner handler
  via `ActivatorUtilities.CreateInstance` instead of
  `GetRequiredService(ImplementationType)`.
- **`IdempotentIntegrationEventHandler`:** claims the row atomically via the
  EventId PK (the loser defers via `DbUpdateException` →
  `InboxDeferralException`). No longer double-executes on redelivery and
  dead-letters after `InboxOptions.MaxRetries` instead of hot-looping.
- **`TransactionBehavior`:** now starts an explicit `BeginTransactionAsync`
  on *every* resolved `DbContext`. `AddModuleDatabase<TContext>` now also
  registers the context as `DbContext` so the behavior can discover it (the
  previous `GetServices<DbContext>()` returned zero items). Each context runs
  in its own independent DB transaction; for cross-module consistency prefer
  the transactional outbox.
- **Multi-tenancy query filter:** `ModuleDbContext` now captures the
  `ICurrentTenant` service field (not a value), registers the filter
  unconditionally, and degrades to match-all when no tenant is in scope (no
  more `Guid.Empty` leak). Soft-delete + tenant predicates are combined to
  honour EF's one-filter-per-entity rule.
- **`ICurrentTenant` async flow:** backed by a static
  `AsyncLocal<TenantInfo?>` with a `Change(...)` scope API, so tenant context
  flows into background jobs / message consumers / hosted services.
- **Identity password grant (auth bypass):** the token endpoint previously
  minted tokens for *any* username with zero credential check. It now
  delegates to an `IPasswordGrantCredentialValidator`;
  `AddModulusOpenIddict` registers a `NullPasswordGrantCredentialValidator`
  (deny-by-default) until `AddModulusIdentity` replaces it with
  `IdentityPasswordGrantValidator<TUser>` (SignInManager +
  `CheckPasswordSignInAsync`, honours `IsActive` and lock-out). Granted scopes
  are intersected with a registered allow-list. The refresh-token branch now
  returns a proper `invalid_grant` error instead of a bare `Forbid()`.
- **External IdP token validation:** the Auth0, Okta, Azure AD, Duende, and
  Authentik adapters previously validated bearer tokens by GETting the
  userinfo endpoint and treating `200` as valid. They now use a shared
  `OidcDiscoveryValidator` that fetches the provider's JWKS via OIDC
  discovery and locally checks the signature, issuer, and lifetime
  (1-min clock skew). Audience validation is opt-in. Keycloak is unchanged
  (already used RFC 7662 introspection).
- **NoSQL tenant fallback:** `MongoTenantFilter` and `ElasticRepository` no
  longer filter on `Guid.Empty` in host context; they return match-all.
- **Other defects:** `LocalFileStorage` path traversal;
  `GlobalExceptionHandler` caught the wrong `ValidationException` type;
  `OutboxPollingService` aborted on any non-OCE exception;
  `NullCurrentUser`/`NullPermissionRegistry` were fail-open;
  `PagedList.TotalPages` divide-by-zero; `ModuleNotFoundException` literal
  message; SignalR `EnableDetailedErrors` shipped to all clients.

## [1.0.0] - 2025-01-01

### Added

- Initial framework release.
- Modular monolith architecture with topological module loading.
- DDD building blocks (`AggregateRoot<TId>`, `IDomainEvent`, `IModule`).
- CQRS mediator with pipeline behaviors (logging, validation, authorization,
  transaction).
- Event bus with InMemory, RabbitMQ, and Kafka providers.
- Transactional Outbox and Inbox patterns.
- Multi-tenancy with header, JWT claim, and subdomain resolution.
- OpenIddict identity with 6 external IdP adapters.
- Data providers: SQL Server, PostgreSQL, MySQL, SQLite, MongoDB.
- OpenTelemetry observability.
