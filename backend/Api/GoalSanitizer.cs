namespace Presence.Api;

/// <summary>Normalises the per-app hour goals coming from the API.</summary>
public static class GoalSanitizer
{
    /// <summary>
    /// Keeps only positive goals on apps the account actually announces. The
    /// legacy single <c>goalHours</c> field still wins for the primary app when
    /// the request carries it, so old clients keep working.
    /// </summary>
    public static Dictionary<uint, double> Sanitize(
        Dictionary<uint, double>? goals,
        double? primaryGoalHours,
        uint primaryAppId,
        IReadOnlyList<uint> extraAppIds,
        double? legacyGoalHours = null)
    {
        HashSet<uint> announced = [primaryAppId, .. extraAppIds];

        Dictionary<uint, double> cleaned = (goals ?? [])
            .Where(pair => pair.Value > 0 && announced.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => Math.Clamp(pair.Value, 0, 100000));

        // A record written before per-app goals existed carries its goal in the
        // legacy field only; fold it in so it isn't silently dropped.
        double? primary = primaryGoalHours
            ?? (cleaned.ContainsKey(primaryAppId) ? null : legacyGoalHours);

        if (primary is { } hours && primaryAppId > 0)
        {
            if (hours > 0)
            {
                cleaned[primaryAppId] = Math.Clamp(hours, 0, 100000);
            }
            else
            {
                cleaned.Remove(primaryAppId);
            }
        }

        return cleaned;
    }
}
