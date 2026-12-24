using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modulus.BackgroundJobs;
using Modulus.Core.Abstractions;
using Modulus.Core.Abstractions.Security;
using Quartz;
using Xunit;

namespace Modulus.BackgroundJobs.Quartz.Tests;

/// <summary>
/// The job context on Quartz matches the in-memory queue's: the acting agent travels with the job (A9-1), and the queuer's roles
/// are read when it runs.
/// </summary>
[Trait("Category", "Unit")]
public sealed class QuartzJobContextTests
{
    private sealed class SignedInUser(Guid id) : ICurrentUser
    {
        public Guid? UserId => id;
        public string? UserName => null;
        public string? Email => null;
        public bool IsAuthenticated => true;
        public bool IsInRole(string role) => false;
        public bool HasPermission(string permission) => false;
        public IReadOnlyList<string> Permissions => [];
    }

    private sealed class FixedRoles : IUserRoleDirectory
    {
        public ValueTask<IReadOnlyCollection<string>?> GetRolesAsync(Guid userId, CancellationToken ct = default)
            => ValueTask.FromResult<IReadOnlyCollection<string>?>(["Clerk"]);
    }

    public sealed record ContextArgs(string Value);

    public sealed class Seen
    {
        public volatile string? AgentId;
        public volatile IReadOnlyCollection<string>? Roles;
    }

    public sealed class ReadingJob(JobContext context, Seen seen) : IBackgroundJob<ContextArgs>
    {
        public Task ExecuteAsync(ContextArgs args, CancellationToken ct)
        {
            seen.AgentId = context.AgentId;
            seen.Roles = context.Roles;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_job_queued_through_an_agent_runs_with_the_agent_and_the_persons_current_roles()
    {
        var seen = new Seen();
        var request = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("act", "assistant")], "test")),
        };
        var services = new ServiceCollection();
        services.AddSilentLogging();
        services.AddSingleton(seen);
        services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = request });
        services.AddSingleton<ICurrentUser>(new SignedInUser(Guid.NewGuid()));
        services.AddSingleton<IUserRoleDirectory, FixedRoles>();
        services.AddScoped<JobContext>();
        services.AddScoped<ReadingJob>();
        services.AddQuartzJobScheduler(q => q.SchedulerName = $"context-{Guid.NewGuid()}");
        await using var provider = services.BuildServiceProvider();
        var scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
        await scheduler.Start();

        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IJobScheduler>().EnqueueAsync<ReadingJob, ContextArgs>(new ContextArgs("x"));
        for (var i = 0; i < 100 && seen.Roles is null; i++)
            await Task.Delay(50);
        await scheduler.Shutdown(waitForJobsToComplete: true);

        seen.AgentId.Should().Be("assistant");
        seen.Roles.Should().Equal("Clerk");
    }
}
