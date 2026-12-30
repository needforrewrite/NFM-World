namespace NFMWorldLibrary.Campaigns;

/// <summary>The original game's <c>sortcars</c> opponent rules.</summary>
public static class CampaignLineup
{
    /// <summary>Opponents in grid order. <paramref name="frontier"/> bounds the random pool.</summary>
    public static (string Car, string? Name)[] Create(
        CampaignDefinition campaign,
        CampaignStage played,
        CampaignStage frontier,
        string playerCar,
        Random random
    )
    {
        var ai = played.Ai;
        var roster = campaign.Roster;
        var boss = ai.Boss == playerCar ? null : ai.Boss;
        var picked = new List<int>(ai.Opponents);
        var used = new bool[roster.Count];

        void Use(string car)
        {
            var index = IndexOf(roster, car);

            if (index >= 0)
                used[index] = true;
        }

        Use(playerCar);

        if (boss is not null)
            Use(boss);

        var weakest = Math.Max(0, IndexOf(roster, frontier.Ai.Weakest));
        var strongest = IndexOf(roster, frontier.Ai.Strongest);
        var reach = 24 + 8 * ai.Level / ai.DrawDivisor;
        var weights = new float[roster.Count];
        var slots = ai.Opponents - (boss is null ? 0 : 1);

        while (picked.Count < slots)
        {
            var total = 0f;

            for (var i = 0; i < roster.Count; i++)
            {
                var eligible = !used[i] && i >= weakest && i <= strongest && !campaign.AiExcluded.Contains(roster[i]);
                // Position on the original 16-car ladder.
                var j = roster.Count > 1 ? i * 15f / (roster.Count - 1) : 15f;
                var cull = Math.Min(ai.MaxCull, (15 - j) / 15f * ai.Level / ai.CullDivisor);
                weights[i] = eligible
                    ? (Math.Clamp(reach - j, 0, 1) + Math.Clamp(reach - j - 16, 0, 1)) * (1 - cull)
                    : 0;
                total += weights[i];
            }

            var choice = -1;

            if (total > 0)
            {
                var roll = random.NextSingle() * total;

                for (var i = 0; i < roster.Count; i++)
                {
                    if (weights[i] <= 0)
                        continue;

                    choice = i;
                    roll -= weights[i];

                    if (roll < 0)
                        break;
                }
            }
            else
            {
                var rest = Enumerable.Range(0, roster.Count)
                    .Where(i => !used[i] && !campaign.AiExcluded.Contains(roster[i]))
                    .ToArray();

                if (rest.Length == 0)
                    break;

                choice = rest[random.Next(rest.Length)];
            }

            used[choice] = true;
            picked.Add(choice);
        }

        // Guarantees displace the weakest random picks as first drawn.
        var weakestSlots = Enumerable.Range(0, picked.Count).OrderBy(slot => picked[slot]).ToArray();

        for (var k = 0; k < ai.Guaranteed.Count && k < weakestSlots.Length; k++)
        {
            var index = IndexOf(roster, ai.Guaranteed[k]);

            if (index < 0 || ai.Guaranteed[k] == playerCar || ai.Guaranteed[k] == boss || picked.Contains(index))
                continue;

            picked[weakestSlots[k]] = index;
        }

        var lineup = picked.Select(i => (roster[i], (string?)null)).ToList();

        if (boss is not null)
            lineup.Add((boss, ai.BossName));

        return lineup.ToArray();
    }

    private static int IndexOf(IReadOnlyList<string> roster, string car)
    {
        for (var i = 0; i < roster.Count; i++)
        {
            if (roster[i] == car)
                return i;
        }

        return -1;
    }
}
