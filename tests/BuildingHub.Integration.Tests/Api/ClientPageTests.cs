using System.Net;
using BuildingHub.Api.Hosting;
using BuildingHub.Integration.Tests.Infrastructure;

namespace BuildingHub.Integration.Tests.Api;

public sealed class ClientPageTests(DatabaseFixture database)
{
    /// <summary>The page names the client's other files, so an old copy would start an old client after an update.</summary>
    [Fact]
    public async Task The_client_page_is_asked_for_again_every_time_and_unchanged_is_304()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("buildinghub-client-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "index.html"), "client page", token);
            var settings = new Dictionary<string, string?>(database.Settings()) { ["webroot"] = root.FullName };
            await using var factory = new ApiFactory(await database.CreateDatabaseAsync(), settings);
            await DatabaseMigrator.MigrateAsync(factory.Services, token);
            using var client = factory.CreateClient();

            foreach (var path in new[] { "/", "/some-building/journal" })
            {
                using var page = await client.GetAsync(new Uri(path, UriKind.Relative), token);
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                Assert.Equal("client page", await page.Content.ReadAsStringAsync(token));
                Assert.Equal("no-cache", page.Headers.CacheControl?.ToString());

                using var again = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
                again.Headers.IfNoneMatch.Add(page.Headers.ETag!);
                using var unchanged = await client.SendAsync(again, token);
                Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
                Assert.Equal("no-cache", unchanged.Headers.CacheControl?.ToString());
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
