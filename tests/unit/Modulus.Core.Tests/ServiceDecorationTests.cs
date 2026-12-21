using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Modulus.Core.Decoration;
using Xunit;

namespace Modulus.Core.Tests;

[Trait("Category", "Unit")]
public sealed class ServiceDecorationTests
{
    public interface IGreeter { string Greet(); }
    public sealed class Greeter : IGreeter { public string Greet() => "hi"; }
    public sealed class Loud(IGreeter inner) : IGreeter { public string Greet() => inner.Greet().ToUpperInvariant(); }
    public sealed class Excited(IGreeter inner, Suffix suffix) : IGreeter { public string Greet() => inner.Greet() + suffix.Value; }
    public sealed record Suffix(string Value);

    [Fact]
    public void Decorator_wraps_the_registered_service()
    {
        var sp = new ServiceCollection().AddSingleton<IGreeter, Greeter>().Decorate<IGreeter, Loud>().BuildServiceProvider();
        sp.GetRequiredService<IGreeter>().Greet().Should().Be("HI");
    }

    [Fact]
    public void Decorators_stack_and_take_other_dependencies_from_the_container()
    {
        var sp = new ServiceCollection()
            .AddSingleton(new Suffix("!"))
            .AddSingleton<IGreeter, Greeter>()
            .Decorate<IGreeter, Loud>()
            .Decorate<IGreeter, Excited>()
            .BuildServiceProvider();
        sp.GetRequiredService<IGreeter>().Greet().Should().Be("HI!");
    }

    [Fact]
    public void Lifetime_is_kept()
    {
        var sp = new ServiceCollection().AddScoped<IGreeter, Greeter>().Decorate<IGreeter, Loud>().BuildServiceProvider();
        using var a = sp.CreateScope();
        using var b = sp.CreateScope();
        a.ServiceProvider.GetRequiredService<IGreeter>().Should().BeSameAs(a.ServiceProvider.GetRequiredService<IGreeter>());
        a.ServiceProvider.GetRequiredService<IGreeter>().Should().NotBeSameAs(b.ServiceProvider.GetRequiredService<IGreeter>());
    }

    [Fact]
    public void Factory_and_instance_registrations_are_wrapped()
    {
        var sp = new ServiceCollection()
            .AddSingleton<IGreeter>(_ => new Greeter())
            .Decorate<IGreeter>((inner, _) => new Excited(inner, new Suffix("?")))
            .BuildServiceProvider();
        sp.GetRequiredService<IGreeter>().Greet().Should().Be("hi?");

        var sp2 = new ServiceCollection().AddSingleton<IGreeter>(new Greeter()).Decorate<IGreeter, Loud>().BuildServiceProvider();
        sp2.GetRequiredService<IGreeter>().Greet().Should().Be("HI");
    }

    [Fact]
    public void Every_registration_of_the_service_is_wrapped()
    {
        var sp = new ServiceCollection()
            .AddSingleton<IGreeter, Greeter>().AddSingleton<IGreeter, Greeter>()
            .Decorate<IGreeter, Loud>().BuildServiceProvider();
        sp.GetServices<IGreeter>().Should().HaveCount(2).And.AllBeOfType<Loud>();
    }

    [Fact]
    public void Unregistered_service_throws_or_reports()
    {
        var services = new ServiceCollection();
        services.Invoking(s => s.Decorate<IGreeter, Loud>()).Should().Throw<InvalidOperationException>();
        services.TryDecorate<IGreeter, Loud>().Should().BeFalse();
    }
}
