using System.Text.Json;
using NFMWorld.PhysicsFS;

namespace NFMWorldLibrary.Campaigns;

public sealed class CampaignSave
{
    public HashSet<string> Won { get; set; } = [];
    public string? Car { get; set; }
    public Guid RunId { get; set; } = Guid.NewGuid();
    public bool RunCompleted { get; set; }
}

/// <summary>A completed run not yet accepted by the archive.</summary>
public sealed record PendingReport(string Campaign, Guid RunId, string Account);

public sealed record CampaignWin(string[] Stages, string[] Cars, bool CompletedRun);

/// <summary>The player's campaign save, <c>data/cfg/campaign.json</c>.</summary>
public sealed class CampaignProgress
{
    public const string SavePath = "data/cfg/campaign.json";

    public Dictionary<string, CampaignSave> Campaigns { get; set; } = [];
    public List<PendingReport> Pending { get; set; } = [];

    public static CampaignProgress Load(VirtualFS? fileSystem = null)
    {
        try
        {
            var fs = fileSystem ?? TheVFS.VFS;

            if (fs.FileExists(SavePath)
                && JsonSerializer.Deserialize<CampaignProgress>(fs.ReadAllText(SavePath)) is { } saved)
                return saved;
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not load campaign progress: {ex.Message}");
        }

        return new CampaignProgress();
    }

    public void Save(VirtualFS? fileSystem = null)
    {
        try
        {
            (fileSystem ?? TheVFS.VFS).WriteAllBytesAtomic(SavePath, JsonSerializer.SerializeToUtf8Bytes(this));
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not save campaign progress: {ex.Message}");
        }
    }

    public CampaignSave For(string campaign)
    {
        if (!Campaigns.TryGetValue(campaign, out var save))
            Campaigns[campaign] = save = new CampaignSave();

        return save;
    }

    public HashSet<string> UnlockedStages(CampaignDefinition campaign)
        => Unlocked(campaign, campaign.StartingStages, stage => stage.UnlocksStages);

    public HashSet<string> UnlockedCars(CampaignDefinition campaign)
        => Unlocked(campaign, campaign.StartingCars, stage => stage.UnlocksCars);

    /// <summary>The last unlocked stage in file order.</summary>
    public CampaignStage Frontier(CampaignDefinition campaign)
    {
        var unlocked = UnlockedStages(campaign);

        return campaign.Stages.LastOrDefault(stage => unlocked.Contains(stage.Stage)) ?? campaign.Stages[0];
    }

    public string Car(CampaignDefinition campaign)
        => For(campaign.Id).Car is { } car && UnlockedCars(campaign).Contains(car)
            ? car
            : campaign.StartingCars[0];

    public CampaignWin RecordWin(CampaignDefinition campaign, string stageId)
    {
        var save = For(campaign.Id);
        var stagesBefore = UnlockedStages(campaign);
        var carsBefore = UnlockedCars(campaign);
        save.Won.Add(stageId);

        var completed = stageId == campaign.Stages[^1].Stage && !save.RunCompleted;
        save.RunCompleted |= completed;

        return new CampaignWin(
            UnlockedStages(campaign).Except(stagesBefore).ToArray(),
            UnlockedCars(campaign).Except(carsBefore).ToArray(),
            completed
        );
    }

    public void NewRun(string campaign)
    {
        var save = For(campaign);
        save.Won.Clear();
        save.RunId = Guid.NewGuid();
        save.RunCompleted = false;
    }

    private HashSet<string> Unlocked(
        CampaignDefinition campaign,
        IReadOnlyList<string> starting,
        Func<CampaignStage, IReadOnlyList<string>> grants
    )
    {
        var result = new HashSet<string>(starting);
        var won = For(campaign.Id).Won;

        foreach (var stage in campaign.Stages)
        {
            if (won.Contains(stage.Stage))
                result.UnionWith(grants(stage));
        }

        return result;
    }
}
