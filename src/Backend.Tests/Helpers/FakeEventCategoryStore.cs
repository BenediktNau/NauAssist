using NauAssist.Backend.Features.Calendar.Categories;

namespace NauAssist.Backend.Tests.Helpers;

public sealed class FakeEventCategoryStore : IEventCategoryStore
{
    public List<EventCategory> Categories { get; set; } = [];

    public Task<IReadOnlyList<EventCategory>> GetAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<EventCategory>>(Categories);

    public Task SetAsync(IReadOnlyList<EventCategory> categories, CancellationToken ct)
    {
        Categories = EventCategoryStore.Normalize(categories).ToList();
        return Task.CompletedTask;
    }
}
