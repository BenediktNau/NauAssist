using AwesomeAssertions;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Chat;

public sealed class MessageImagesTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Photos_AreVisibleToTheirOwnerOnly_AndExpire()
    {
        using var temp = new TempSqliteDb();
        var user = new UserContextHolder();
        user.Set("anna");
        var repo = new MessageRepository(temp.AppDb, user);
        var image = new LlmImage("image/jpeg", [1, 2]);
        var old = await repo.AddAsync(new Message(0, "s", MessageRole.User, "", null, false, Now.AddDays(-3)), Ct, [image]);
        var fresh = await repo.AddAsync(new Message(0, "s", MessageRole.User, "", null, false, Now), Ct, [image, image]);
        long[] both = [old.Id, fresh.Id];
        var id = (await repo.GetImageIdsAsync(both, Ct))[fresh.Id].First();

        user.Set("ben");
        (await repo.GetImageIdsAsync(both, Ct)).Should().BeEmpty();
        (await repo.GetImageAsync(id, Ct)).Should().BeNull();

        user.Set("anna");
        await repo.DeleteExpiredImagesAsync(Now, Ct);
        var ids = await repo.GetImageIdsAsync(both, Ct);
        ids[old.Id].Should().BeEmpty();
        ids[fresh.Id].Should().HaveCount(2);
        (await repo.GetRecentAsync("s", 10, Ct)).Should().HaveCount(2);
    }
}
