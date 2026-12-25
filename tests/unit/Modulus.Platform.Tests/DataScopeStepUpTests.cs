using FluentAssertions;
using Modulus.Authorization.Organization;
using Modulus.Core.Abstractions;
using NSubstitute;
using Xunit;

namespace Modulus.Platform.Tests;

[Trait("Category", "Unit")]
public sealed class DataScopeStepUpTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_scope_bypass_needs_the_step_up_its_permission_asks_for(bool satisfied)
    {
        var user = Substitute.For<ICurrentUser>();
        user.HasPermission(CurrentDataScope.BypassPermission).Returns(true);
        var gate = Substitute.For<IStepUpGate>();
        gate.IsSatisfied(CurrentDataScope.BypassPermission).Returns(satisfied);

        var scope = new CurrentDataScope(user, Substitute.For<IOrgScopeResolver>(), gate);

        scope.IsUnrestricted.Should().Be(satisfied);
    }
}
