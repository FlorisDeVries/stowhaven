using System.Net;
using Azure.Core;
using FlorisDeV.BackupClient.Clients.BackupApi;
using FlorisDeV.BackupClient.Services;
using FlorisDeV.BackupContracts.Api.Requests;
using FlorisDeV.BackupContracts.State;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Moq;

namespace FlorisDeV.BackupClient.Tests.Clients;

public sealed class BackupApiWakeUpClientRegistrationTests
{
    [Fact]
    public async Task AddBackupApi_GeneratedClientResolvesAndSendsRequest()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BackupApiClient:ApiUrl"] = "https://backup.example.test",
            ["BackupApiClient:AuthenticationScope"] = "local-test",
            ["BackupApiClient:AuthenticationTenant"] = "local-test",
            ["BackupApiClient:WakeUp:Enabled"] = "false",
            ["BackupApiClient:RetryOptions:Retry:MaxRetryAttempts"] = "3"
        }).Build();
        var credential = new Mock<TokenCredential>();
        credential.Setup(x => x.GetTokenAsync(It.IsAny<TokenRequestContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessToken("test-token", DateTimeOffset.UtcNow.AddHours(1)));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(credential.Object);
        services.AddOptions<FlorisDeV.BackupClient.Config.BackupClientOptions>();
        services.AddBackupApi(configuration);
        var terminal = new CaptureAuthorizationHandler();
        services.ConfigureAll<HttpClientFactoryOptions>(options =>
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = terminal));
        await using var provider = services.BuildServiceProvider();
        var api = provider.GetRequiredService<IBackupApiClient>();
        using var response = await api.Ping();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("test-token", terminal.AuthorizationParameter);

        var deviceId = Guid.Parse("36f3e7ae-8b27-45d7-b679-d80b36db563c");
        var registration = await api.RegisterDevice(new RegisterDeviceRequest { DeviceId = deviceId });
        Assert.Equal($"{{\"deviceId\":\"{deviceId}\"}}", terminal.RequestBody);
        Assert.Equal(deviceId, registration.DeviceId);
        Assert.Equal("tenant", registration.TenantId);
        Assert.Equal(DeviceRegistrationStatus.Active, registration.Status);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task AddBackupApi_WakeUpClientSendsAuthenticatedProbe()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BackupApiClient:ApiUrl"] = "https://backup.example.test",
                ["BackupApiClient:AuthenticationScope"] = "api://backup/backup.access",
                ["BackupApiClient:AuthenticationTenant"] = "test-tenant",
                ["BackupApiClient:RetryOptions:Retry:MaxRetryAttempts"] = "3",
                ["BackupClient:HttpTimeoutSeconds"] = "300"
            })
            .Build();
        var credential = new Mock<TokenCredential>();
        credential.Setup(c => c.GetTokenAsync(
                It.IsAny<TokenRequestContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessToken("wake-up-token", DateTimeOffset.UtcNow.AddHours(1)));
        var terminalHandler = new CaptureAuthorizationHandler();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(credential.Object);
        services.AddBackupApi(configuration);
        services.AddHttpClient(ApiWakeUpService.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => terminalHandler);
        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>()
            .CreateClient(ApiWakeUpService.HttpClientName);

        using var response = await client.GetAsync(ApiWakeUpService.HealthPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        terminalHandler.AuthorizationScheme.Should().Be("Bearer");
        terminalHandler.AuthorizationParameter.Should().Be("wake-up-token");
    }

    private sealed class CaptureAuthorizationHandler : HttpMessageHandler
    {
        public string? AuthorizationScheme { get; private set; }

        public string? AuthorizationParameter { get; private set; }

        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            AuthorizationScheme = request.Headers.Authorization?.Scheme;
            AuthorizationParameter = request.Headers.Authorization?.Parameter;
            RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"deviceId":"36f3e7ae-8b27-45d7-b679-d80b36db563c","tenantId":"tenant","userId":"user","status":"Active"}""",
                    System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
