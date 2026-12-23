using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modulus.Core.Abstractions;
using Modulus.Events.Abstractions;
using Modulus.Sagas.Bus;
using Modulus.Sagas.Extensions;
using Rebus.Bus;
using Rebus.Config;
using Rebus.Transport.InMem;
using Xunit;

namespace Modulus.Sagas.Tests;

[Trait("Category", "Unit")]
public sealed class AmbientContextWiringTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_message_received_through_the_configured_bus_is_handled_in_its_company(bool withPolly)
    {
        var company = Guid.NewGuid();
        var seen = new TaskCompletionSource<Guid?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ICurrentTenant, AmbientTenant>();
        services.AddSingleton(seen);
        services.AddScoped<IIntegrationEventHandler<CompanyProbeEvent>, CompanyProbe>();
        services.AddModulusSagas(b =>
        {
            b.Rebus(cfg => cfg.Transport(t => t.UseInMemoryTransport(new InMemNetwork(), "probe")))
                .HandlersFromAssemblyOf<AmbientContextWiringTests>();
            if (withPolly)
            {
                b.PollyRetry(o => o.MaxRetryAttempts = 1);
            }
        });
        await using var provider = services.BuildServiceProvider();
        foreach (var hosted in provider.GetServices<IHostedService>())
        {
            await hosted.StartAsync(CancellationToken.None);
        }

        var headers = new Dictionary<string, string>();
        AmbientContextHeaders.Stamp(headers, company, null);
        await provider.GetRequiredService<IBus>().SendLocal(new CompanyProbeEvent(), headers);

        (await seen.Task.WaitAsync(TimeSpan.FromSeconds(20))).Should().Be(company);
    }

    public sealed record CompanyProbeEvent : Modulus.Core.Abstractions.Domain.DomainEventBase, IIntegrationEvent
    {
        public string EventType => "test.company-probe.v1";
    }

    internal sealed class CompanyProbe(ICurrentTenant tenant, TaskCompletionSource<Guid?> seen) : IIntegrationEventHandler<CompanyProbeEvent>
    {
        public Task HandleAsync(CompanyProbeEvent @event, CancellationToken ct)
        {
            seen.TrySetResult(tenant.TenantId);
            return Task.CompletedTask;
        }
    }

    private sealed class AmbientTenant : ICurrentTenant
    {
        private static readonly AsyncLocal<TenantInfo?> Held = new();

        public TenantInfo? Current => Held.Value;

        public bool IsAvailable => Held.Value is not null;

        public bool IsHost => false;

        public Guid? TenantId => Held.Value?.TenantId;

        public string? TenantSlug => Held.Value?.TenantSlug;

        public IDisposable Change(TenantInfo? tenant)
        {
            var previous = Held.Value;
            Held.Value = tenant;
            return new Restore(previous);
        }

        private sealed class Restore(TenantInfo? previous) : IDisposable
        {
            public void Dispose() => Held.Value = previous;
        }
    }
}
