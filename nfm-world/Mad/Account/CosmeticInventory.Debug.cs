#if DEBUG
using NFMWorld.Gameplay;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Accounts;

internal static partial class CosmeticInventory
{
    private static CosmeticItem[]? _everything;

    /// <summary>
    /// Owns every cosmetic until toggled off, the account changes or the game closes. The items are the
    /// archive's own when it can list them, and made up from what this build can draw otherwise. Nothing is
    /// granted: the lobby still asks the archive, so other players do not see unowned items.
    /// </summary>
    internal static void ToggleEverything()
    {
        if (_everything is not null)
        {
            _everything = null;
            Logging.Info("Back to the cosmetics you own.");
        }
        else
        {
            _everything = Everything();
            Logging.Info("Unlocked all cosmetics on this client. Other players will not see them.");
            _ = UseCatalogAsync(_everything);
        }

        Changed?.Invoke();
    }

    private static async Task UseCatalogAsync(CosmeticItem[] unlocked)
    {
        var account = GameSparker.AccountManager;

        try
        {
            if (!account.LoggedIn)
                throw new InvalidOperationException("not signed in");

            var items = (await account.GetCatalogAsync(CancellationToken.None)).Items;
            await LoadingWork.NextFrame;

            // Toggled, or another account signed in, while the request ran.
            if (_everything != unlocked)
                return;

            _everything = items;
            Logging.Info($"Using the archive's {items.Length} items.");
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            Logging.Warning($"Using {unlocked.Length} built-in items, because the archive's list is unavailable: {ex.Message}");
            await AddWheelsAsync(unlocked);
        }
    }

    private static CosmeticItem[] Everything()
    {
        var items = new List<CosmeticItem>();

        void Add(string name, CosmeticKind kind, string value, params int[] colors)
            => items.Add(Unlocked(items.Count, name, kind, value, colors));

        foreach (var pattern in Enum.GetValues<FinishPattern>())
            if (pattern != FinishPattern.None)
                Add(pattern.ToString(), CosmeticKind.Pattern, pattern.ToString(), 0xB3122E);

        foreach (var coat in Enum.GetValues<PaintCoat>())
            if (coat is not (PaintCoat.Standard or PaintCoat.Shiny))
                Add(coat.ToString(), CosmeticKind.Coat, coat.ToString());

        Add("Three-stop gradient", CosmeticKind.ThreeStopGradient, "", 0xFF7A18, 0x6A35C2);
        Add("Outline", CosmeticKind.OutlineColor, "", 0xFFFFFF);
        Add("Outline gradient", CosmeticKind.OutlineGradient, "", 0xFF2E88, 0x2E7BFF);
        Add("Stonecold", CosmeticKind.Stonecold, "");

        foreach (var trail in Enum.GetValues<TrailStyle>())
            if (trail is not (TrailStyle.None or TrailStyle.Ribbon))
                Add(trail.ToString(), CosmeticKind.Trail, trail.ToString(), 0x40C8FF, 0xFF40C8);

        Add("Skid marks", CosmeticKind.SkidMarks, "", 0xA3122A);
        Add("Dust", CosmeticKind.DustColor, "", 0xC8A2FF);

        foreach (var wasted in Enum.GetValues<WastedStyle>())
            if (wasted != WastedStyle.Fire)
                Add(wasted.ToString(), CosmeticKind.Wasted, wasted.ToString(), 0x40A0FF);

        foreach (var car in BackendGameSparker.cars.Values.SelectMany(cars => cars))
        foreach (var skin in CarSkins.Names(car.FileName))
            Add($"{skin} {car.Stats.Name}", CosmeticKind.Skin, CosmeticEntitlements.SkinValue(car.FileName, skin));

        return [.. items];
    }

    private static async Task AddWheelsAsync(CosmeticItem[] unlocked)
    {
        try
        {
            var items = unlocked.ToList();
            int? after = null;

            do
            {
                var page = await GarageController.ContentClient.SearchAsync(null, "Wheel", 100, after, CancellationToken.None);
                foreach (var wheel in page.Items)
                    items.Add(
                        Unlocked(items.Count, wheel.Name, CosmeticKind.Wheel, RadpackReader.ArchivePrefix + wheel.ContentHash, [])
                    );
                after = page.NextCursor;
            } while (after is not null);

            await LoadingWork.NextFrame;

            // Toggled off, or off and on again, while the search ran.
            if (_everything != unlocked || items.Count == unlocked.Length)
                return;

            _everything = [.. items];
            Logging.Info($"Unlocked {items.Count - unlocked.Length} wheels from the archive.");
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not list the archive's wheels: {ex.Message}");
        }
    }

    // Far above the archive's ids.
    private static CosmeticItem Unlocked(int index, string name, CosmeticKind kind, string value, int[] colors)
        => new(1_000_000_000 + index, name, kind, value, colors, Dyeable: colors.Length > 0, ItemRarity.Common);
}
#endif
