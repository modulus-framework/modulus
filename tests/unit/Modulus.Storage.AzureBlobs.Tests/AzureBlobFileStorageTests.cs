using System.Web;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Modulus.Storage.Tests;

[Trait("Category", "Unit")]
public sealed class AzureBlobFileStorageTests
{
    // A well-formed shared-key connection string. Nothing is sent over the wire:
    // the presigned URL tests sign locally, which is the only path exercised here.
    private const string ConnectionString =
        "DefaultEndpointsProtocol=https;AccountName=devaccount;" +
        "AccountKey=VGhpcyBpcyBhIHRlc3Qga2V5IG9ubHkgZm9yIHNpZ25pbmc=;EndpointSuffix=core.windows.net";

    private static AzureBlobFileStorage Create(string? container = "files")
    {
        var client = new BlobServiceClient(ConnectionString);
        return new AzureBlobFileStorage(client, Options.Create(new StorageOptions { BucketName = container }));
    }

    private static Dictionary<string, string> Query(string url)
    {
        var parsed = HttpUtility.ParseQueryString(new Uri(url).Query);
        return parsed.AllKeys
            .Where(k => k is not null)
            .ToDictionary(k => k!, k => parsed[k]!);
    }

    [Fact]
    public async Task Presigned_download_url_points_at_the_blob_with_read_permission()
    {
        var storage = Create();

        var url = await storage.GetPresignedUrlAsync("reports/q1.pdf", TimeSpan.FromMinutes(15));

        url.Should().StartWith("https://devaccount.blob.core.windows.net/files/reports/q1.pdf?");
        var query = Query(url);
        query["sp"].Should().Be("r");
        query["sr"].Should().Be("b");
        query.Should().ContainKey("sig");
        query.Should().ContainKey("se");
        query["rscd"].Should().Be("attachment", "the download opens as an attachment, never inline");
    }

    [Fact]
    public async Task Presigned_upload_url_is_refused_because_a_sas_cannot_limit_the_size()
    {
        var storage = Create();

        var act = () => storage.GetPresignedUploadUrlAsync("uploads/new.png", TimeSpan.FromMinutes(5), "image/png");

        (await act.Should().ThrowAsync<NotSupportedException>())
            .WithMessage("*UploadAsync*");
    }

    // Answers every request as Azure does for a blob that is not there.
    private sealed class BlobNotFoundHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
            {
                Content = new StringContent(
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?><Error><Code>BlobNotFound</Code><Message>The specified blob does not exist.</Message></Error>",
                    System.Text.Encoding.UTF8, "application/xml"),
            };
            response.Headers.Add("x-ms-error-code", "BlobNotFound");
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task Deleting_a_blob_that_is_already_gone_is_not_an_error()
    {
        var options = new BlobClientOptions { Transport = new HttpClientTransport(new HttpClient(new BlobNotFoundHandler())) };
        var storage = new AzureBlobFileStorage(
            new BlobServiceClient(ConnectionString, options), Options.Create(new StorageOptions { BucketName = "files" }));

        var act = () => storage.DeleteAsync("exports/gone.zip");

        await act.Should().NotThrowAsync("a delete is retried after a failure, and the other providers accept it");
    }

    [Fact]
    public async Task Presigned_upload_post_is_refused_on_azure()
    {
        IFileStorage storage = Create();

        var act = () => storage.GetPresignedUploadPostAsync("uploads/new.png", TimeSpan.FromMinutes(5), 1024);

        await act.Should().ThrowAsync<NotSupportedException>();
    }

    [Fact]
    public async Task Presigned_url_expiry_follows_the_requested_duration()
    {
        var storage = Create();
        var before = DateTimeOffset.UtcNow;

        var url = await storage.GetPresignedUrlAsync("short.txt", TimeSpan.FromHours(2));

        var expires = DateTimeOffset.Parse(Query(url)["se"], null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        expires.Should().BeCloseTo(before.AddHours(2), TimeSpan.FromMinutes(2));
    }

    [Fact]
    public void AddAzureBlobFileStorage_requires_a_connection_string()
    {
        var services = new ServiceCollection();

        var act = () => services.AddAzureBlobFileStorage(new ConfigurationBuilder().Build());

        act.Should().Throw<InvalidOperationException>().WithMessage("*Storage:ConnectionString*");
    }

    [Fact]
    public void AddAzureBlobFileStorage_registers_the_blob_provider()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:Provider"] = "AzureBlob",
                ["Storage:ConnectionString"] = ConnectionString,
                ["Storage:BucketName"] = "app-files",
            })
            .Build();

        services.AddSingleton<IConfiguration>(config);
        services.AddAzureBlobFileStorage(config);
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IFileStorage>().GetType().Name.Should().Be("SizeLimitedFileStorage", "every provider is capped");
        provider.GetRequiredService<AzureBlobFileStorage>().Should().NotBeNull();
        provider.GetRequiredService<BlobServiceClient>().AccountName.Should().Be("devaccount");
    }
}
