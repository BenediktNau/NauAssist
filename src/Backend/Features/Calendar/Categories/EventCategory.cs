namespace NauAssist.Backend.Features.Calendar.Categories;

/// <summary>Eine Kategorie aus der Nutzerliste. <paramref name="ColorIndex"/> zeigt in die Frontend-Palette.</summary>
/// <param name="Hint">Optionaler Hinweis für die KI, was in diese Kategorie gehört.</param>
public sealed record EventCategory(string Name, int ColorIndex, string? Hint = null);
