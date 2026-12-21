using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Modulus.Core.Decoration;

/// <summary>
/// Wraps services that are already registered with a decorator, in the same
/// lifetime. The decorator takes the service it wraps as a constructor
/// parameter of type <c>TService</c>; its other constructor parameters come
/// from the container. Decorators stack: each call wraps the previous result,
/// so the last one registered is the outermost.
/// </summary>
/// <remarks>
/// Call it after the service is registered. Modules should do this in
/// <c>PostConfigureServices</c>, which runs after every module's
/// <c>ConfigureServices</c>, so the order of module registration does not
/// matter. Only closed service types are supported.
/// </remarks>
public static class ServiceDecorationExtensions
{
    /// <summary>
    /// Wraps every registration of <typeparamref name="TService"/> with
    /// <typeparamref name="TDecorator"/>. Throws when the service is not
    /// registered, so a misordered call fails at startup, not at first use.
    /// </summary>
    public static IServiceCollection Decorate<TService, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TDecorator>(
        this IServiceCollection services)
        where TService : class
        where TDecorator : class, TService
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!TryDecorate<TService, TDecorator>(services))
        {
            throw new InvalidOperationException(
                $"Cannot decorate {typeof(TService)}: no registration was found. Register the service before decorating it.");
        }
        return services;
    }

    /// <summary>
    /// Like <see cref="Decorate{TService, TDecorator}"/>, but does nothing and
    /// returns <see langword="false"/> when the service is not registered.
    /// </summary>
    public static bool TryDecorate<TService, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TDecorator>(
        this IServiceCollection services)
        where TService : class
        where TDecorator : class, TService
    {
        ArgumentNullException.ThrowIfNull(services);
        return Decorate(services, d => (TService)ActivatorUtilities.CreateInstance<TDecorator>(d.Provider, d.Inner));
    }

    /// <summary>
    /// Wraps every registration of <typeparamref name="TService"/> with the
    /// object <paramref name="decorator"/> builds from the container and the
    /// service it wraps. Throws when the service is not registered.
    /// </summary>
    public static IServiceCollection Decorate<TService>(
        this IServiceCollection services,
        Func<TService, IServiceProvider, TService> decorator)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(decorator);
        if (!Decorate<TService>(services, d => decorator((TService)d.Inner, d.Provider)))
        {
            throw new InvalidOperationException(
                $"Cannot decorate {typeof(TService)}: no registration was found. Register the service before decorating it.");
        }
        return services;
    }

    private readonly record struct Context(IServiceProvider Provider, object Inner);

    private static bool Decorate<TService>(IServiceCollection services, Func<Context, TService> create)
        where TService : class
    {
        var found = false;
        for (var i = 0; i < services.Count; i++)
        {
            var original = services[i];
            if (original.ServiceType != typeof(TService) || original.IsKeyedService)
            {
                continue;
            }

            found = true;
            // The wrapped registration moves to a private key so the decorator can ask for it.
            var key = new DecoratedKey(typeof(TService), Guid.NewGuid());
            services.Add(Rekey(original, key));
            services[i] = ServiceDescriptor.Describe(
                typeof(TService),
                sp => create(new Context(sp, sp.GetRequiredKeyedService<TService>(key))),
                original.Lifetime);
        }
        return found;
    }

    private static ServiceDescriptor Rekey(ServiceDescriptor original, object key)
    {
        if (original.ImplementationInstance is { } instance)
        {
            return new ServiceDescriptor(original.ServiceType, key, instance);
        }
        if (original.ImplementationFactory is { } factory)
        {
            return new ServiceDescriptor(original.ServiceType, key, (sp, _) => factory(sp), original.Lifetime);
        }
        return new ServiceDescriptor(original.ServiceType, key, original.ImplementationType!, original.Lifetime);
    }

    private sealed record DecoratedKey(Type ServiceType, Guid Id);
}
