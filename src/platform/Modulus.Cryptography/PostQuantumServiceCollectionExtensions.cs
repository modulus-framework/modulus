using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Modulus.Core.Abstractions.DataProtection;

namespace Modulus.Cryptography;

/// <summary>Registers the post-quantum features.</summary>
public static class PostQuantumServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="IPostQuantumSigner"/> (ML-DSA), the data key ring (<see cref="IDataKeyRing"/>) and replaces the
    /// <see cref="IPersonalDataProtector"/> with one that encrypts under data keys sealed to a post-quantum recipient key. Settings come
    /// from <c>Cryptography:PostQuantum</c>. With <c>Enabled: false</c> nothing is registered.
    /// </summary>
    public static IServiceCollection AddModulusPostQuantumCryptography(this IServiceCollection services, IConfiguration configuration)
        => services.AddModulusPostQuantumCryptography(configuration, null);

    /// <summary>Same as <see cref="AddModulusPostQuantumCryptography(IServiceCollection, IConfiguration)"/>, with code settings applied after the configuration.</summary>
    public static IServiceCollection AddModulusPostQuantumCryptography(
        this IServiceCollection services, IConfiguration configuration, Action<PostQuantumCryptographyOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(PostQuantumCryptographyOptions.SectionName);
        var snapshot = new PostQuantumCryptographyOptions();
        section.Bind(snapshot);
        configure?.Invoke(snapshot);
        if (!snapshot.Enabled)
            return services;

        var builder = services.AddOptions<PostQuantumCryptographyOptions>().Bind(section);
        if (configure is not null)
            builder.Configure(configure);
        builder.Validate(o => !string.IsNullOrWhiteSpace(o.Purpose), "Cryptography:PostQuantum:Purpose is required.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IPostQuantumSigner, PostQuantumSigner>();

        var hasRecipient = !string.IsNullOrWhiteSpace(snapshot.RecipientPublicKey) && !string.IsNullOrWhiteSpace(snapshot.RecipientPrivateKey);
        if (!hasRecipient)
        {
            // Half-filled settings mean encryption was wanted. Registering nothing would store personal data in plaintext.
            if (!string.IsNullOrWhiteSpace(snapshot.RecipientPublicKey) || !string.IsNullOrWhiteSpace(snapshot.RecipientPrivateKey)
                || !string.IsNullOrWhiteSpace(snapshot.KeyRingFile) || snapshot.AllowInMemoryKeyRing)
            {
                throw new InvalidOperationException(
                    "Cryptography:PostQuantum is set up for data encryption but needs both RecipientPublicKey and RecipientPrivateKey. "
                    + "Supply the missing one, or remove the key ring settings to use signing only.");
            }

            return services;
        }

        services.TryAddSingleton<IDataKeyRingStore>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<PostQuantumCryptographyOptions>>().Value;
            if (!string.IsNullOrWhiteSpace(options.KeyRingFile))
                return new FileDataKeyRingStore(options.KeyRingFile);
            if (options.AllowInMemoryKeyRing)
                return new InMemoryDataKeyRingStore();
            throw new InvalidOperationException(
                "Cryptography:PostQuantum:KeyRingFile is not set. Name a file for the sealed data keys, or set AllowInMemoryKeyRing for a test.");
        });
        services.TryAddSingleton<IDataKeyRing>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<PostQuantumCryptographyOptions>>().Value;
            var environment = sp.GetService<IHostEnvironment>();
            var create = options.CreateKeyRingIfMissing || (environment?.IsDevelopment() ?? false);
            return new DataKeyRing(sp.GetRequiredService<IDataKeyRingStore>(), options.RecipientPublicKey!, options.RecipientPrivateKey!, create,
                sp.GetRequiredService<TimeProvider>());
        });
        KeepPreviousProtector(services);
        services.Replace(ServiceDescriptor.Singleton<IPersonalDataProtector>(sp => new PostQuantumPersonalDataProtector(
            sp.GetRequiredService<IDataKeyRing>(),
            sp.GetRequiredService<IOptions<PostQuantumCryptographyOptions>>(),
            sp.GetKeyedService<IPersonalDataProtector>(PreviousProtectorKey))));
        return services;
    }

    internal const string PreviousProtectorKey = "modulus.previous-personal-data-protector";

    // The protector registered before this one still reads the values it wrote.
    private static void KeepPreviousProtector(IServiceCollection services)
    {
        var previous = services.LastOrDefault(d => d.ServiceType == typeof(IPersonalDataProtector) && !d.IsKeyedService);
        if (previous is null || services.Any(d => d.ServiceType == typeof(IPersonalDataProtector) && d.IsKeyedService))
            return;

        if (previous.ImplementationInstance is { } instance)
            services.AddKeyedSingleton(typeof(IPersonalDataProtector), PreviousProtectorKey, instance);
        else if (previous.ImplementationFactory is { } factory)
            services.AddKeyedSingleton<IPersonalDataProtector>(PreviousProtectorKey, (sp, _) => (IPersonalDataProtector)factory(sp));
        else if (previous.ImplementationType is { } type)
            services.AddKeyedSingleton(typeof(IPersonalDataProtector), PreviousProtectorKey, type);
    }
}
