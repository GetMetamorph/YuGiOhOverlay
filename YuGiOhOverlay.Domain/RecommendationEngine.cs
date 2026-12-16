namespace YuGiOhOverlay.Domain;

public interface IRecommendationEngine
{
    IReadOnlyList<RecommendedAction> Recommend(ComboCatalog catalog, BoardState state, DateTimeOffset now);
}

public sealed class RecommendationEngine(double minimumConfidence, TimeSpan maximumAge) : IRecommendationEngine
{
    public IReadOnlyList<RecommendedAction> Recommend(ComboCatalog catalog, BoardState state, DateTimeOffset now)
    {
        if (state.ObservedAt > now || now - state.ObservedAt > maximumAge)
            return [];

        var visible = state.Hand.Where(d => d.CardId is not null && double.IsFinite(d.Confidence)
            && d.Confidence >= minimumConfidence && d.Confidence <= 1 && d.Zone.IsValid)
            .ToArray();
        // Block a rule as soon as an excluded card is visible. Only confirmed
        // copies can satisfy positive requirements during partial stabilization.
        var visibleIds = visible.Select(d => d.CardId!).ToHashSet(StringComparer.Ordinal);
        var hand = visible.Where(d => state.IsStable || d.IsConfirmed)
            .GroupBy(d => d.CardId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(d => d.Confidence).ToArray(), StringComparer.Ordinal);
        if (hand.Count == 0) return [];
        var results = new List<RecommendedAction>();
        foreach (var rule in catalog.Rules)
        {
            if (rule.ExcludedCardIds.Any(visibleIds.Contains)) continue;
            var match = rule.Conditions.Alternatives.Where(a => a.Count > 0)
                .Where(a => a.All(r => hand.TryGetValue(r.CardId, out var copies) && copies.Length >= r.Count))
                .Select(a => new { Starters = a, Score = a.Min(r => hand[r.CardId][r.Count - 1].Confidence) })
                .MaxBy(a => a.Score);
            if (match is null) continue;
            results.Add(new(rule, match.Score,
                "Cartes de départ reconnues. Vérifier le terrain, les ressources et les cartes requises avant de suivre ce guide.")
            { MatchedStarters = match.Starters });
        }

        return results.OrderByDescending(r => r.Combo.Priority)
            .ThenBy(r => r.Combo.Id, StringComparer.Ordinal).ToArray();
    }
}
