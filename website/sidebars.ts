import type {SidebarsConfig} from '@docusaurus/plugin-content-docs';

const sidebars: SidebarsConfig = {
  docsSidebar: [
    'introduction',
    'features',
    {
      type: 'category',
      label: 'Getting Started',
      collapsed: false,
      items: [
        'getting-started/prerequisites',
        'compatibility',
        'getting-started/quick-start',
        'getting-started/first-module',
      ],
    },
    {
      type: 'category',
      label: 'Architecture',
      items: [
        'architecture/overview',
        'architecture/module-system',
        'architecture/service-lifecycle',
        'architecture/clean-architecture',
      ],
    },
    {
      type: 'category',
      label: 'Data Layer',
      items: [
        'data/overview',
        'data/entity-framework',
        'data/mongodb',
        'data/repositories',
        'data/migrations',
      ],
    },
    {
      type: 'category',
      label: 'Messaging',
      items: [
        'messaging/overview',
        'messaging/mediator',
        'messaging/events',
        'messaging/outbox',
        'messaging/inbox',
        'messaging/rabbitmq',
        'messaging/kafka',
        'messaging/webhooks',
        'messaging/sagas',
        {
          type: 'category',
          label: 'Modulus.Messaging',
          link: {type: 'doc', id: 'messaging/modulus-messaging/index'},
          items: [
            'messaging/modulus-messaging/quick-start',
            'messaging/modulus-messaging/configuration',
            'messaging/modulus-messaging/sagas',
            'messaging/modulus-messaging/urns-and-upgrades',
            'messaging/modulus-messaging/operations',
            'messaging/modulus-messaging/monitoring',
            'messaging/modulus-messaging/migration',
          ],
        },
      ],
    },
    {
      type: 'category',
      label: 'Security Model',
      items: [
        'security/overview',
      ],
    },
    {
      type: 'category',
      label: 'Identity',
      items: [
        'identity/overview',
        'identity/openiddict',
        'identity/external-providers',
      ],
    },
    {
      type: 'category',
      label: 'Platform Services',
      items: [
        'platform/overview',
        'platform/multi-tenancy',
        'platform/authorization',
        'platform/background-jobs',
        'platform/caching',
        'platform/storage',
        'platform/signalr',
        'platform/bff',
        'platform/grpc',
        'platform/graphql',
        'platform/realtime',
        'platform/add-ons',
      ],
    },
    {
      type: 'category',
      label: 'Analytics',
      items: [
        'analytics/overview',
        'analytics/sinks',
        'analytics/governance',
      ],
    },
    {
      type: 'category',
      label: 'AI Connector',
      items: [
        'ai/connector',
      ],
    },
    {
      type: 'category',
      label: 'Production Hardening',
      items: [
        'hardening/rate-limiting',
        'hardening/health-checks',
        'hardening/cors',
        'hardening/security-headers',
        'hardening/idempotency',
        'hardening/correlation',
        'hardening/feature-flags',
        'hardening/secrets-guard',
        'hardening/personal-data-protection',
        'hardening/versioning',
        'hardening/openapi',
      ],
    },
    {
      type: 'category',
      label: 'Observability',
      items: [
        'observability/overview',
        'observability/opentelemetry',
      ],
    },
    {
      type: 'category',
      label: 'Testing',
      items: [
        'testing/overview',
        'testing/integration-tests',
      ],
    },
    {
      type: 'category',
      label: 'Configuration',
      items: [
        'configuration/build-system',
        'configuration/central-package-management',
        'configuration/appsettings',
      ],
    },
    'deployment',
    {
      type: 'category',
      label: 'Reference',
      items: [
        'reference/packages',
      ],
    },
  ],
  cliSidebar: [
    'cli/index',
    {
      type: 'category',
      label: 'Commands',
      items: [
        'cli/app',
        'cli/module',
        'cli/add-module',
        'cli/generate-crud',
        'cli/generate-command',
        'cli/generate-query',
        'cli/migrate',
        'cli/list',
        'cli/info',
        'cli/doctor',
        'cli/outdated',
        'cli/update',
        'cli/version',
        'cli/add-messaging',
        'cli/add-tenant-lifecycle',
        'cli/add-search',
        'cli/add-storage',
        'cli/add-jobs',
        'cli/add-keyvault',
        'cli/add-media',
        'cli/add-notifications',
        'cli/add-localization',
        'cli/add-authorization-store',
        'cli/add-deployment',
      ],
    },
    'cli/global-flags',
    'cli/templates',
  ],
  apiSidebar: [
    'api/index',
    {
      type: 'category',
      label: 'Core',
      items: [
        'api/core/module',
        'api/core/ddd',
        'api/core/abstractions',
      ],
    },
    {
      type: 'category',
      label: 'Data',
      items: [
        'api/data/repository',
        'api/data/db-context',
      ],
    },
    {
      type: 'category',
      label: 'Mediator',
      items: [
        'api/mediator/commands',
        'api/mediator/queries',
        'api/mediator/behaviors',
      ],
    },
    {
      type: 'category',
      label: 'ASP.NET Core',
      items: [
        'api/aspnetcore/endpoints',
        'api/aspnetcore/middleware',
      ],
    },
  ],
};

export default sidebars;
