using BookTrak.Audible;
using BookTrak.Audnexus;
using BookTrak.Hosting;
using BookTrak.OpenLibrary;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace BookTrak.Tests;

/// <summary>Runs the real registrations and resilience pipeline against servers that never answer.
/// Polly then throws its own exception type rather than an HttpRequestException, which has to reach
/// callers as the "unavailable" result they know how to handle.</summary>
public sealed class UnresponsiveServerTests : IDisposable
{
    private readonly ServiceProvider _services = BuildServices();

    public void Dispose() => _services.Dispose();

    [Fact]
    public async Task OpenLibrary_ReportsUnavailable() =>
        await Assert.ThrowsAsync<OpenLibraryUnavailableException>(() => _services
            .GetRequiredService<IOpenLibraryClient>()
            .GetWorkAsync("OL1W", TestContext.Current.CancellationToken));

    [Fact]
    public async Task Audnexus_ReportsUnavailable() =>
        await Assert.ThrowsAsync<AudnexusUnavailableException>(() => _services
            .GetRequiredService<IAudiobookMetadataProvider>()
            .GetByAsinAsync("B000000000", TestContext.Current.CancellationToken));

    [Fact]
    public async Task Audible_ReportsUnavailable() =>
        await Assert.ThrowsAsync<AudibleUnavailableException>(() => _services
            .GetRequiredService<IAudiobookSearchProvider>()
            .SearchAsync("Dune", "Frank Herbert", cancellationToken: TestContext.Current.CancellationToken));

    [Fact]
    public async Task Covers_AreTreatedAsMissing()
    {
        var covers = _services.GetRequiredService<ICoverCacheService>();
        var uncached = Guid.NewGuid().ToString("N");

        Assert.Null(await covers.GetBookCoverPathAsync(uncached, CoverSize.Medium, TestContext.Current.CancellationToken));
        Assert.Null(await covers.GetExternalCoverPathAsync("https://example.invalid/cover.jpg", uncached, TestContext.Current.CancellationToken));
    }

    private static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<InFlightOperationCounter>();
        services.AddOpenLibraryServices("tests");
        services.AddAudnexusServices("tests");
        services.AddAudibleServices();
        services.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(() => new NeverRespondingHandler()));
        services.ConfigureAll<HttpStandardResilienceOptions>(options => options.AttemptTimeout.Timeout = TimeSpan.FromMilliseconds(100));
        return services.BuildServiceProvider();
    }

    private sealed class NeverRespondingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }
}
