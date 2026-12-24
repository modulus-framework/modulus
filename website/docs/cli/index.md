---
sidebar_position: 1
---

# CLI Reference

<img src="/img/icon.png" alt="Modulus CLI icon" width="96" />

The `modulus` CLI tool generates complete API solutions, modules, and CRUD code: a modular monolith, or microservices with backends for frontends.

## Installation

```bash
dotnet tool install -g --add-source ./nupkg Synvro.Modulus.Cli
modulus --version    # check the installed version (also -v, or modulus version)
modulus help         # list the commands
```

`modulus new` is short for `modulus app`, and `modulus ls` for `modulus list`. An unknown or mistyped option is an error.

## Commands

| Command | Description |
|---------|-------------|
| [`modulus app`](app) | Create a new application |
| [`modulus module`](module) | Create a blank module |
| [`modulus add-module`](add-module) | Add a module to existing app |
| `modulus add-service <Name>` | Add a microservice with its own API, module, database and port |
| [`modulus generate-crud`](generate-crud) | Generate CRUD operations |
| [`modulus generate-command`](generate-command) | Generate a command |
| [`modulus generate-query`](generate-query) | Generate a query |
| [`modulus migrate`](migrate) | Database migrations |
| [`modulus list`](list) | List modules and entities |
| [`modulus info`](info) | Show app overview |
| [`modulus doctor`](doctor) | Check environment |
| [`modulus outdated`](outdated) | Check for package updates |
| [`modulus update`](update) | Apply package updates |
| [`modulus version`](version) | Show the CLI, framework and .NET versions; check for a newer CLI |
| `modulus help [command]` | List the commands, or show one command's options |
| `modulus describe` | Print the app's hosts, modules, BFFs and wired features (`--json` for tools) |
| `modulus add-bff <client>` | Add a `web`, `mobile` or `partner` backend-for-frontend host (see [BFF](../platform/bff)) |
| `modulus generate-bff-endpoint <Name>` | Scaffold an aggregate endpoint in a BFF |
| `modulus generate-grpc <Entity>` | Expose an entity's CRUD over gRPC (see [gRPC](../platform/grpc)) |
| `modulus generate-graphql <Entity>` | Expose an entity's CRUD over GraphQL (see [GraphQL](../platform/graphql)) |
| `modulus add-realtime` | Push integration events to clients over SSE or SignalR (see [Realtime](../platform/realtime)) |
| `modulus add-webhooks` | Deliver integration events to signed external endpoints (see [Webhooks](../messaging/webhooks)) |
| `modulus add-ai` | Host the AI platform connector (see [AI Connector](../ai/connector)) |
| `modulus add-audit-store` | Keep the business and security audit logs in a database (see [Security Model](../security/overview)) |
| [`modulus add-tenant-lifecycle`](add-tenant-lifecycle) | Add tenant exports, legal holds and deletion to a multi-tenant app |
| [`modulus add-messaging`](add-messaging) | Add the Modulus.Messaging bus to the API host |
| [`modulus add-authorization-store`](add-authorization-store) | Move the authorization store to its own context with migrations |
| [`modulus add-search`](add-search) | Add full-text search (OpenSearch or Solr) |
| [`modulus add-storage`](add-storage) | Move file storage to S3, Azure Blobs or Google Cloud Storage |
| [`modulus add-jobs`](add-jobs) | Add the Quartz job scheduler |
| [`modulus add-keyvault`](add-keyvault) | Read secrets from Azure Key Vault |
| [`modulus add-media`](add-media) | Add the media library |
| [`modulus add-notifications`](add-notifications) | Add the notification inbox and preferences |
| [`modulus add-localization`](add-localization) | Keep translations in the database |
| [`modulus add-deployment`](add-deployment) | Write the production container files |
| `modulus add-analytics` | Add the analytics store and its local services |
| `modulus add-openbao` | Read secrets from OpenBao |

## Global Flags

| Flag | Description |
|------|-------------|
| `--dry-run` | Preview without writing files |
| `--force` | Overwrite without prompting |
| `-v, --verbose` | Detailed output |
| `-q, --quiet` | Only errors and the result line |
| `--json` | One JSON document for tools |
| `-h, --help` | The command's options and examples |

See [Global Flags](global-flags) for the output format.
