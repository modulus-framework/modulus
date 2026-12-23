namespace Modulus.Sagas.Pipeline;

using Microsoft.Extensions.DependencyInjection;
using Modulus.Core.Abstractions;
using Modulus.Sagas.Bus;
using Rebus.Messages;
using Rebus.Pipeline;

/// <summary>
/// Rebus incoming-pipeline step that restores the ambient business context
/// carried on message headers (see <see cref="AmbientContextHeaders"/>) for
/// the duration of handler invocation: the tenant flows into
/// <see cref="ICurrentTenant"/> (so tenant query filters resolve correctly)
/// and the correlation id into <see cref="ICorrelationContext"/> (so logs and
/// traces stay joinable with the originating request).
/// </summary>
public sealed class AmbientContextIncomingStep(
    ICurrentTenant? currentTenant,
    ICorrelationContext? correlationContext,
    ITenantContextRestorer? tenantRestorer = null) : IIncomingStep
{
    /// <summary>Restores and maintains ambient context for the handler.</summary>
    /// <remarks>
    /// This method <b>must</b> be <c>async</c> and <c>await next()</c>. Returning
    /// the task from a synchronous method would run the <c>using</c> disposals the
    /// moment <c>next()</c> yields at its first <c>await</c> — tearing the tenant
    /// and correlation scopes down while the handler is still running, so tenant
    /// query filters would resolve against the wrong tenant (or none at all).
    /// </remarks>
    public async Task Process(IncomingStepContext context, Func<Task> next)
    {
        var headers = context.Load<Message>()?.Headers;
        if (headers is null || (currentTenant is null && correlationContext is null))
        {
            await next();
            return;
        }

        var (tenantId, correlationId) = AmbientContextHeaders.Read(headers);

        // The tenant id is verified when multi-tenancy is registered: an unknown or deactivated
        // tenant throws TenantContextRejectedException and the message ends in the error queue.
        using var tenantScope = tenantId is not { } id || currentTenant is null
            ? null
            : tenantRestorer is not null
                ? currentTenant.Change(await tenantRestorer.VerifyAsync(id))
                : currentTenant.Change(new TenantInfo(id, string.Empty));

        using var correlationScope = !string.IsNullOrEmpty(correlationId)
                                     && correlationContext is not null
            ? correlationContext.BeginScope(correlationId)
            : null;

        await next();
    }
}

/// <summary>
/// Resolves the tenancy and correlation services of the application for each message (the tenant restorer may be scoped)
/// and runs <see cref="AmbientContextIncomingStep"/> with them.
/// </summary>
internal sealed class ScopedAmbientContextStep(IServiceScopeFactory scopes) : IIncomingStep
{
    public async Task Process(IncomingStepContext context, Func<Task> next)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var step = new AmbientContextIncomingStep(
            services.GetService<ICurrentTenant>(),
            services.GetService<ICorrelationContext>(),
            services.GetService<ITenantContextRestorer>());
        await step.Process(context, next);
    }
}
