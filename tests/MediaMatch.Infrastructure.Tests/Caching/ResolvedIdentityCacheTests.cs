using FluentAssertions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Caching;

namespace MediaMatch.Infrastructure.Tests.Caching;

public sealed class ResolvedIdentityCacheTests
{
    [Fact]
    public async Task BypassScope_SkipsResolvedIdentityReadsAndWrites()
    {
        var metadataCache = MetadataCacheTestFactory.Create();
        var sut = new ResolvedIdentityCache(metadataCache);
        var key = new ResolvedIdentityCacheKey(
            MediaKinds.Movie,
            "EXAMPLE",
            2024,
            null,
            null,
            null,
            null);
        var original = new MediaCandidate(
            "original",
            "Example",
            MediaKinds.Movie);
        var bypassed = new MediaCandidate(
            "bypassed",
            "Example",
            MediaKinds.Movie);
        await sut.SetAsync(key, [original]);

        using (metadataCache.BeginBypassScope())
        {
            var duringRead = await sut.GetAsync(key);
            await sut.SetAsync(key, [bypassed]);

            duringRead.Should().BeNull();
        }

        var after = await sut.GetAsync(key);
        after.Should().ContainSingle().Which.Should().Be(original);
    }
}
