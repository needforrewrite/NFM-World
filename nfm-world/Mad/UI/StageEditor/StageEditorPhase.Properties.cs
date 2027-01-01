using System.Globalization;
using NFMWorld.Audio;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Platform.SDL3;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using SignalsDotnet;
using static NFMWorld.UI.Components.EditorControls;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    /// <summary>The docked bottom panel: the parts library, plus one tab per property group.</summary>
    private enum BottomTab
    {
        Parts,
        Stage,
        StartingGrid,
        Atmosphere,
        Ground,
        Scenery,
        Music,
        Physics,
        Triggers,
        TestDrive
    }

    private BottomTab _bottomTab = BottomTab.Parts;

    private const string MusicNoneEntry = "(none)";

    private string[]? _musicEntries;
    private bool _showMusicFolderWarning;
    private bool _skipMusicFolderWarning;
    private ISeekableMusic? _previewMusic;
    private string? _previewMusicPath;
    private IRadicalMusic? _musicBeforePreview;
    private readonly Signal<double> _musicPreviewPosition = new(0);
    private bool _musicPreviewPaused;
    private double? _musicPreviewSeek;

    private void SelectBottomTab(BottomTab tab)
    {
        CancelStartingGridDrag();
        _islandDrag = null;

        if (tab != BottomTab.Ground)
        {
            EndTerrainStroke();
            _sculpt = false;
        }

        if (tab != BottomTab.Parts)
            _pickingMirrorPoint = false;
        _bottomTab = tab;
        Touch();
    }

    private Node BottomPanel()
        => Sx.View(
            name: () => "Stage editor bottom panel",
            style: () => Sx.Styles(
                position: Position.Absolute,
                pointerEvents: !CommandMenuOpen,
                left: 0,
                right: 0,
                bottom: 0,
                height: BottomPanelHeight,
                flexDirection: FlexDirection.Column,
                backgroundColor: EditorPalette.Bar,
                borderTop: 1,
                borderColor: EditorPalette.Border
            ),
            children: [BottomTabBar(), BottomContent()]
        );

    /// <summary>Same shape as the model editor's bottom dock: flush tab strip, then padded content.</summary>
    private Node BottomTabBar()
        => Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.Stretch,
                flexWrap: Wrap.Wrap,
                flexShrink: 0,
                paddingLeft: 10,
                paddingRight: 10,
                gapColumn: 2,
                gapRow: 2,
                backgroundColor: new Color(7, 14, 28, 180),
                borderBottom: 1,
                borderColor: new Color(128, 170, 255, 45)
            ),
            children:
            [
                BottomTabButton(BottomTab.Parts, "PARTS"),
                BottomTabButton(BottomTab.Stage, "STAGE"),
                BottomTabButton(BottomTab.StartingGrid, "STARTING GRID"),
                BottomTabButton(BottomTab.Atmosphere, "ATMOSPHERE"),
                BottomTabButton(BottomTab.Ground, "GROUND"),
                BottomTabButton(BottomTab.Scenery, "SCENERY"),
                BottomTabButton(BottomTab.Music, "MUSIC"),
                BottomTabButton(BottomTab.Physics, "PHYSICS"),
                BottomTabButton(BottomTab.Triggers, "TRIGGERS"),
                BottomTabButton(BottomTab.TestDrive, "TEST DRIVE")
            ]
        );

    private Node BottomTabButton(BottomTab tab, string label)
    {
        var hovered = new Signal<bool>(false);

        return Sx.View(
            name: () => $"Stage editor tab {label}",
            style: () =>
            {
                _ = _uiRevision.Value;

                return Sx.Styles(
                    position: Position.Relative,
                    paddingTop: 6,
                    paddingBottom: 6,
                    paddingLeft: 10,
                    paddingRight: 10,
                    alignItems: Align.Center,
                    justifyContent: Justify.Center,
                    backgroundColor: _bottomTab == tab ? new Color(22, 42, 80, 220)
                        : hovered.Value ? new Color(22, 42, 80, 110)
                        : new Color(0, 0, 0, 0)
                );
            },
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            onmousedown: _ => SelectBottomTab(tab),
            children: EditorText(
                style: () =>
                {
                    var active = _bottomTab == tab;

                    return Sx.TextStyles(
                        fontSize: 10,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: active ? new Color(185, 211, 255) : new Color(255, 255, 255, 150)
                    );
                },
                text: () => label
            )
        );
    }

    private Node BottomContent()
        => Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Column,
                flexGrow: 1,
                minHeight: 0,
                paddingTop: 6,
                paddingBottom: 6,
                paddingLeft: 10,
                paddingRight: 10
            ),
            children:
            [
                EditorShow(
                    when: () => _bottomTab == BottomTab.Parts,
                    then: () => PartsContent(),
                    otherwise: () => Sx.For(
                        // Keyed by the document too: switching stage tabs rebuilds the form.
                        each: () =>
                        {
                            _ = _uiRevision.Value;
                            IReadOnlyList<(BottomTab Tab, StageEditorTab? Document)> items =
                                [(Tab: _bottomTab, Document: ActiveTab)];

                            return items;
                        },
                        row: (key, _) => PropertySections(key.Tab, key.Document)
                    )
                )
            ]
        );

    private Node PropertySections(BottomTab tab, StageEditorTab? tabDocument)
    {
        if (tabDocument is not { } document)
            return Sx.View(style: () => Sx.Styles(display: Display.Contents));

        return Sx.View(
            style: () => Sx.Styles(
                flexGrow: 1,
                minHeight: 0,
                overflow: Overflow.Scroll,
                flexDirection: FlexDirection.Row,
                flexWrap: Wrap.Wrap,
                alignContent: Align.FlexStart,
                alignItems: Align.FlexStart,
                gapColumn: 20,
                gapRow: 8,
                paddingTop: 2,
                paddingRight: 8
            ),
            children: tab switch
            {
                BottomTab.Stage => StageSections(document),
                BottomTab.StartingGrid => StartingGridSections(document),
                BottomTab.Atmosphere => AtmosphereSections(document),
                BottomTab.Ground => GroundSections(document),
                BottomTab.Scenery => ScenerySections(document),
                BottomTab.Music => MusicSections(document),
                BottomTab.Physics => PhysicsSections(document),
                BottomTab.Triggers => TriggerSections(document),
                BottomTab.TestDrive => TestDriveSections(document),
                _ => Array.Empty<object?>()
            }
        );
    }

    // ── Sections ───────────────────────────────────────────────────────

    private object?[] StageSections(StageEditorTab tab) =>
    [
        PropertySection(
            "STAGE",
            250,
            PropertyRow(
                "Name",
                EditorField(
                    () => tab.TabName,
                    value => { tab.TabName = value; StagePropertyChanged(); },
                    () => "Stage name",
                    180
                ),
                40
            ),
            PropertyRow(
                "Laps",
                PropertyNumberField(
                    () => tab.Stage?.Nlaps ?? 3,
                    value =>
                    {
                        if (tab.Stage is { } stage)
                            stage.Nlaps = (ushort)Math.Clamp((int)value, 1, 99);
                        StagePropertyChanged();
                    }
                ),
                40
            ),
            PropertyCheckbox(
                "Aerial stage",
                () => tab.Aerial,
                () => { tab.Aerial = !tab.Aerial; StagePropertyChanged(); }
            )
        )
    ];

    private object?[] AtmosphereSections(StageEditorTab tab) =>
    [
        PropertySection(
            "SKY",
            200,
            ColorField("Sky", () => tab.SkyColor, color => { tab.SkyColor = color; StageSkyChanged(); }),
            PropertyCheckbox(
                "Stars",
                () => tab.StarsEnabled,
                () => { tab.StarsEnabled = !tab.StarsEnabled; StagePropertyChanged(); }
            )
        ),
        PropertySection(
            "FOG",
            236,
            ColorField("Fog", () => tab.FogColor, color => { tab.FogColor = color; StageFogChanged(); }),
            PropertyRow(
                "Density",
                PropertyOptionalIntField(
                    () => tab.FogDensity,
                    value =>
                    {
                        tab.FogDensity = value is { } density ? Math.Clamp(density, 0, 14) : null;
                        StagePropertyChanged();
                    }
                )
            ),
            PropertyRow(
                "Fade from",
                PropertyIntField(() => tab.FadeFrom, value => { tab.FadeFrom = value; StagePropertyChanged(); })
            )
        ),
        PropertySection(
            "WEATHER",
            380,
            Sx.View(
                style: () => Sx.Styles(flexDirection: FlexDirection.Row, gapColumn: 12),
                children:
                [
                    WeatherOption(
                        "Rain",
                        () => tab.RainEnabled,
                        () => { tab.RainEnabled = !tab.RainEnabled; WeatherChanged(tab); },
                        "Rain color",
                        () => tab.RainColor,
                        color => { tab.RainColor = color; WeatherChanged(tab); }
                    ),
                    WeatherOption(
                        "Snow",
                        () => tab.SnowEnabled,
                        () => { tab.SnowEnabled = !tab.SnowEnabled; WeatherChanged(tab); },
                        "Snowflake color",
                        () => tab.SnowColor,
                        color => { tab.SnowColor = color; WeatherChanged(tab); }
                    )
                ]
            )
        ),
        PropertySection(
            "LIGHTING",
            204,
            PropertyCheckbox(
                "Speed Edition colors",
                () => tab.SpeedColors,
                () => { tab.SpeedColors = !tab.SpeedColors; StagePropertyChanged(); }
            ),
            PropertyCheckbox(
                "Lights on",
                () => tab.LightsOn,
                () => { tab.LightsOn = !tab.LightsOn; StagePropertyChanged(); }
            ),
            PropertyRow(
                "Dir X",
                PropertyNumberField(
                    () => tab.LightDirection.X,
                    value => SetLightDirection(tab, value, static (d, v) => new Vector3(v, d.Y, d.Z))
                )
            ),
            PropertyRow(
                "Dir Y",
                PropertyNumberField(
                    () => tab.LightDirection.Y,
                    value => SetLightDirection(tab, value, static (d, v) => new Vector3(d.X, v, d.Z))
                )
            ),
            PropertyRow(
                "Dir Z",
                PropertyNumberField(
                    () => tab.LightDirection.Z,
                    value => SetLightDirection(tab, value, static (d, v) => new Vector3(d.X, d.Y, v))
                )
            )
        ),
        PropertySection(
            "SNAP INTENSITY",
            200,
            SnapField(tab, "R", 0),
            SnapField(tab, "G", 1),
            SnapField(tab, "B", 2),
            EditorText(
                style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 110)),
                layout: () => Sx.Styles(width: 200, flexShrink: 0),
                text: () => "Percent added to each colour channel."
            )
        )
    ];

    private Node WeatherOption(
        string label,
        Func<bool> enabled,
        Action toggle,
        string colorLabel,
        Func<Color3> color,
        Action<Color3> change
    ) => Sx.View(
        style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexGrow: 1, width: 0, minWidth: 0, gapRow: 3),
        children:
        [
            PropertyCheckbox(label, enabled, toggle),
            Sx.Show(Observe(enabled), () => ColorField(colorLabel, Observe(color), change))
        ]
    );

    private void SetLightDirection(StageEditorTab tab, float value, Func<Vector3, float, Vector3> change)
    {
        tab.LightDirection = change(tab.LightDirection, value);
        StagePropertyChanged();
    }

    private Node IslandDimensions(StageEditorTab tab)
    {
        var land = tab.Stage!.StageLoader;
        int Count() => Math.Max(1, land.IslandCount);
        int Index() => IslandIndex(tab);
        Vector4 Bounds() => PreviewBounds(tab);

        Node Edge(string label, int axis)
        {
            void Set(float value)
            {
                var bounds = EditedBounds(tab);
                bounds[axis] = MathF.Round(value);
                ApplyIslandBounds(tab, bounds);
            }

            int inward = axis < 2 ? 500 : -500;

            return Sx.View(
                style: () => Sx.Styles(gapColumn: 3, flexShrink: 0),
                children:
            [
                Sx.View(style: () => Sx.Styles(flexGrow: 1, minWidth: 0, flexDirection: FlexDirection.Column), children:
                    NumberField(label, () => Bounds()[axis], Set, commitOnBlur: true)),
                CompactButton(() => "In", () => Set(Bounds()[axis] + inward), style: CompactStyle(minWidth: 36)),
                CompactButton(() => "Out", () => Set(Bounds()[axis] - inward), style: CompactStyle(minWidth: 36))
            ]
            );
        }

        return PropertySection(
            "ISLAND EDGES",
            236,
            EditorShow(
                () => Count() > 1,
                () =>
                CompactButton(
                    Observe(() => $"ISLAND {Index()+1} / {Count()}   •   NEXT"),
                    () =>
                    {
                        tab.EditingIsland = (Index() + 1) % Count();
                        _islandError = null;
                        Touch();
                    }
                )
            ),
            Edge("Min X", 0),
            Edge("Max X", 2),
            Edge("Min Z", 1),
            Edge("Max Z", 3),
            EditorText(text: () => "Drag arrows or use In / Out (500).")
        );
    }

    private Node SculptPalette()
    {
        Node Tool(TerrainBrush brush) => CompactButton(
            () => brush == TerrainBrush.Reset ? "Auto" : brush.ToString(),
            () => { _brush = brush; Touch(); },
            Observe(() => _brush == brush),
            style: CompactStyle(minWidth: 76, minHeight: 24)
        );

        Node Row(Node a, Node b) => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Row, gapColumn: 4, flexShrink: 0),
            children: [a, b]
        );

        return Sx.View(
            name: () => "Terrain sculpt tools",
            style: () => Sx.Styles(
                position: Position.Absolute,
                top: ChromeTop + 10,
                right: InspectorWidth + 10,
                maxHeight: Math.Max(
                    32,
                    GameSparker.Game.Window.Height / Math.Max(TheGraphics.G.Scale, 0.01f)
                    - ChromeTop
                    - BottomPanelHeight
                    - 20
                ),
                flexDirection: FlexDirection.Column,
                overflow: Overflow.Scroll,
                paddingTop: 8,
                paddingBottom: 8,
                paddingLeft: 9,
                paddingRight: 12,
                backgroundColor: new Color(8, 16, 32, 240),
                borderRadius: 7
            ),
            children: PropertySection(
                "SCULPT",
                156,
                Row(Tool(TerrainBrush.Raise), Tool(TerrainBrush.Lower)),
                Row(Tool(TerrainBrush.Smooth), Tool(TerrainBrush.Flatten)),
                Row(
                    Tool(TerrainBrush.Lake),
                    CompactButton(
                        () => "Done",
                        () =>
                        {
                            EndTerrainStroke();
                            _sculpt = false;
                            Touch();
                        },
                        style: CompactStyle(minWidth: 76, minHeight: 24)
                    )
                ),
                EditorText(text: () => "SURFACE PAINT"),
                Row(Tool(TerrainBrush.Sand), Tool(TerrainBrush.Ground)),
                Tool(TerrainBrush.Reset),
                BrushRadiusField(),
                EditorShow(() => _brush != TerrainBrush.Lake, BrushStrengthField),
                EditorShow(() => _brush == TerrainBrush.Flatten, BrushTargetField)
            )
        );
    }

    private Node BrushRadiusField() =>
        NumberField("Radius", () => _brushRadius, v => _brushRadius = Math.Clamp((int)v, 500, 12000));

    private int _paintStrength = 100;
    private bool PaintingSurface => _brush is TerrainBrush.Sand or TerrainBrush.Ground or TerrainBrush.Reset;

    private Node BrushStrengthField() =>
        NumberField(
            "Strength",
            () => PaintingSurface ? _paintStrength : _brushStrength,
            v =>
            {
                if (PaintingSurface)
                    _paintStrength = Math.Clamp((int)v, 1, 100);
                else
                    _brushStrength = Math.Clamp((int)v, 1, 2000);
            }
        );

    private Node BrushTargetField() =>
        NumberField("Flatten to", () => _brushTarget, v => _brushTarget = Math.Clamp((int)v, -32000, 32000));

    private object?[] GroundSections(StageEditorTab tab) =>
    [
        PropertySection(
            "GROUND",
            236,
            PropertyCheckbox(
                "Island (ocean)",
                () => tab.Stage?.StageLoader.FlatIsland == true,
                () =>
                {
                    if (tab.Stage is not { } stage)
                        return;
                    PushTerrainSnapshot(tab);
                    stage.StageLoader.FlatIsland = !stage.StageLoader.FlatIsland;
                    stage.StageLoader.OceanOnly = false;
                    stage.StageLoader.Islands = null;
                    _islandError = null;
                    if (!stage.StageLoader.FlatIsland)
                        stage.StageLoader.Beach = false;
                    if (!stage.StageLoader.Beach)
                        stage.StageLoader.BeachExtension = stage.StageLoader.BeachAngle = 0;
                    StageGroundChanged();
                }
            ),
            EditorShow(
                () => tab.Stage?.StageLoader.FlatIsland == true,
                () =>
                PropertyCheckbox(
                    "Sloped beach",
                    () => tab.Stage!.StageLoader.Beach,
                    () =>
                    {
                        PushTerrainSnapshot(tab);
                        var land = tab.Stage!.StageLoader;
                        land.Beach = !land.Beach;
                        if (!land.Beach)
                            land.BeachExtension = land.BeachAngle = 0;
                        StageGroundChanged();
                    }
                )
            ),
            EditorShow(
                () => tab.Stage?.StageLoader.Beach == true,
                () =>
                NumberField(
                    "Extend by",
                    () => tab.Stage!.StageLoader.BeachExtension,
                    value =>
                    {
                        var land = tab.Stage!.StageLoader;
                        var extra = Math.Clamp((int)value, 0, StageBeach.MaxExtension);

                        if (land.BeachExtension == extra)
                            return;
                        PushTerrainSnapshot(tab);
                        land.BeachExtension = extra;
                        StageGroundChanged();
                    }
                )
            ),
            EditorShow(
                () => tab.Stage?.StageLoader.Beach == true,
                () =>
                NumberField(
                    "Slope °",
                    () =>
                    {
                        var land = tab.Stage!.StageLoader;
                        int sea = land.WaterY ?? 600;

                        return land.BeachAngle == 0 ? StageBeach.DefaultAngle(sea) : StageBeach.ClampAngle(sea, land.BeachAngle);
                    },
                    value =>
                    {
                        var land = tab.Stage!.StageLoader;
                        int angle = StageBeach.ClampAngle(land.WaterY ?? 600, (int)MathF.Round(value));

                        if (land.BeachAngle == angle)
                            return;
                        PushTerrainSnapshot(tab);
                        land.BeachAngle = angle;
                        StageGroundChanged();
                    }
                )
            ),
            ColorField("Ground", () => tab.GroundColor, color => { tab.GroundColor = color; StageGroundChanged(); })
        ),
        PropertySection(
            "ISLANDS",
            236,
            PropertyCheckbox(
                "Ocean only",
                () => tab.Stage?.StageLoader.OceanOnly == true,
                () =>
                {
                    if (tab.Stage is not { } stage)
                        return;
                    PushTerrainSnapshot(tab);
                    var land = stage.StageLoader;
                    land.OceanOnly = !land.OceanOnly;
                    land.FlatIsland = land.Beach = false;
                    land.BeachAngle = land.BeachExtension = 0;
                    land.Islands = null;
                    _islandError = null;
                    StageGroundChanged();
                }
            ),
            CompactButton(() => "ADD ISLAND FROM SELECTION", () => AddSelectionIsland(tab)),
            EditorShow(
                () => tab.Stage?.StageLoader.IslandCount > 0,
                () =>
                CompactButton(
                    Observe(() => $"REMOVE LAST ISLAND ({tab.Stage!.StageLoader.IslandCount})"),
                    () =>
                    {
                        var land = tab.Stage!.StageLoader;
                        PushTerrainSnapshot(tab);
                        land.Islands = land.IslandCount > 1 ? land.Islands![..^4] : null;
                        _islandError = null;
                        StageGroundChanged();
                    }
                )
            ),
            EditorText(text: () => _islandError ?? "Leave bridges unselected."),
            EditorShow(() => tab.Stage?.StageLoader.FlatIsland == true, () => IslandDimensions(tab))
        ),
        PropertySection(
            "WATER",
            236,
            PropertyCheckbox(
                "Inland water",
                () => tab.Stage?.StageLoader.SeaLevel != null,
                () =>
                {
                    if (tab.Stage is not { } stage)
                        return;
                    PushTerrainSnapshot(tab);
                    var land = stage.StageLoader;
                    land.SeaLevel = land.SeaLevel.HasValue ? null : -350;
                    StageGroundChanged();
                }
            ),
            NumberField(
                "Sea level",
                () => tab.Stage?.StageLoader.SeaLevel ?? -350,
                v =>
                {
                    if (tab.Stage is not { } stage)
                        return;
                    int level = Math.Clamp((int)v, -30000, 30000);

                    if (stage.StageLoader.SeaLevel == level)
                        return;
                    PushTerrainSnapshot(tab);
                    stage.StageLoader.SeaLevel = level;
                    StageGroundChanged();
                }
            ),
            NumberField(
                "Seabed depth",
                () =>
                {
                    var land = tab.Stage?.StageLoader;

                    return land is null ? StageLoader.DefaultSeabedDepth : land.SeabedDepth ?? land.EffectiveSeabedDepth;
                },
                v =>
                {
                    if (tab.Stage is not { } stage)
                        return;
                    var land = stage.StageLoader;
                    int depth = Math.Clamp((int)v, 0, 100000);

                    if ((land.SeabedDepth ?? land.EffectiveSeabedDepth) == depth)
                        return;
                    PushWaterColors(tab);
                    land.SeabedDepth = depth;
                    StageGroundChanged();
                },
                hint: "(below water)",
                commitOnBlur: true
            ),
            NumberField(
                "Drown depth",
                () => tab.Stage?.StageLoader.DrownDepth ?? 0,
                v =>
                {
                    if (tab.Stage is not { } stage)
                        return;
                    var land = stage.StageLoader;
                    int depth = Math.Clamp((int)v, 0, 100000);

                    if ((land.DrownDepth ?? 0) == depth)
                        return;
                    PushWaterColors(tab);
                    land.DrownDepth = depth;
                    StagePropertyChanged();
                },
                hint: "(0 = surface)",
                commitOnBlur: true
            ),
            NumberField(
                "Drown grace (s)",
                () => tab.Stage?.StageLoader.WaterGraceSeconds ?? StageLoader.DefaultWaterGraceSeconds,
                v =>
                {
                    if (tab.Stage is not { } stage)
                        return;
                    float grace = Math.Clamp(v, 0f, 600f);

                    if ((stage.StageLoader.WaterGraceSeconds ?? StageLoader.DefaultWaterGraceSeconds) == grace)
                        return;
                    PushWaterColors(tab);
                    stage.StageLoader.WaterGraceSeconds = grace;
                    StagePropertyChanged();
                }
            ),
            PropertyCheckbox(
                "Transparent ocean",
                () => tab.Stage?.StageLoader.WaterTransparency is > 0,
                () =>
                {
                    if (tab.Stage is not { } stage)
                        return;
                    PushWaterColors(tab);
                    var land = stage.StageLoader;
                    land.WaterTransparency = land.WaterTransparency is > 0 ? null : StageLoader.DefaultWaterTransparency;
                    StageGroundChanged();
                }
            ),
            NumberField(
                "Transparency (%)",
                () => (tab.Stage?.StageLoader.WaterTransparency ?? StageLoader.DefaultWaterTransparency) * 100f,
                v =>
                {
                    if (tab.Stage is not { } stage)
                        return;
                    float transparency = Math.Clamp(v / 100f, 0f, 1f);
                    var land = stage.StageLoader;

                    if ((land.WaterTransparency ?? 0f) == transparency)
                        return;
                    var wasTransparent = land.WaterTransparency is > 0;
                    PushWaterColors(tab);
                    land.WaterTransparency = transparency;
                    if (wasTransparent != (transparency > 0))
                        StageGroundChanged();
                    else
                        StagePropertyChanged();
                },
                commitOnBlur: true
            )
        ),
        PropertySection(
            "WATER COLORS",
            236,
            ColorField(
                "Shallow",
                () => tab.Stage?.StageLoader.ShallowWater ?? StageLoader.DefaultShallowWater,
                color => { tab.Stage!.StageLoader.ShallowWater = color; StagePropertyChanged(); },
                () => PushWaterColors(tab)
            ),
            ColorField(
                "Deep",
                () => tab.Stage?.StageLoader.DeepWater ?? StageLoader.DefaultDeepWater,
                color => { tab.Stage!.StageLoader.DeepWater = color; StagePropertyChanged(); },
                () => PushWaterColors(tab)
            ),
            EditorShow(
                () => tab.Stage != null,
                () =>
                ColorField(
                    "Sand",
                    () => tab.Stage!.StageLoader.SandColor ?? StageLoader.DefaultSandColor,
                    color => { tab.Stage!.StageLoader.SandColor = color; StagePropertyChanged(); },
                    () => PushWaterColors(tab)
                )
            )
        ),
        PropertySection(
            "SCULPT • DRAG ON LAND",
            236,
            PropertyCheckbox(
                "Sculpt terrain",
                () => _sculpt,
                () =>
                {
                    CancelPlacement();
                    _sculpt = !_sculpt;
                    Touch();
                }
            )
        ),
        PropertySection(
            "BRUSH",
            236,
            BrushRadiusField(),
            BrushStrengthField(),
            BrushTargetField()
        ),
        PropertySection(
            "GROUND POLYS",
            236,
            PropertyCheckbox(
                "Enabled",
                () => tab.PolysEnabled,
                () =>
                {
                    tab.PolysEnabled = !tab.PolysEnabled;
                    StagePolysChanged();
                }
            ),
            ColorField("Polys", () => tab.PolysColor, color => { tab.PolysColor = color; StagePolysChanged(); })
        ),
        PropertySection(
            "TEXTURE",
            140,
            TextureField(tab, 0, "A"),
            TextureField(tab, 1, "B"),
            TextureField(tab, 2, "C"),
            TextureField(tab, 3, "Blend")
        )
    ];

    private Node TextureField(StageEditorTab tab, int index, string label)
        => PropertyRow(
            label,
            PropertyIntField(
                () => tab.Texture is { } texture && index < texture.Length ? texture[index] : 0,
                value =>
                {
                    var texture = tab.Texture is { Length: 4 } existing
                        ? (int[])existing.Clone()
                        : new[] { 0, 0, 0, 50 };
                    texture[index] = value;
                    tab.Texture = texture;
                    StagePolysChanged();
                }
            ),
            40
        );

    private object?[] ScenerySections(StageEditorTab tab) =>
    [
        PropertySection(
            "CLOUDS",
            236,
            PropertyCheckbox(
                "Clouds",
                () => tab.CloudsEnabled,
                () => { tab.CloudsEnabled = !tab.CloudsEnabled; StageSceneryChanged(EnvironmentPart.Clouds); }
            ),
            ColorField(
                "Cloud",
                () => tab.CloudsColor,
                color => { tab.CloudsColor = color; StageSceneryChanged(EnvironmentPart.Clouds); }
            ),
            PropertyRow(
                "Param",
                PropertyIntField(
                    () => tab.CloudsParam4,
                    value => { tab.CloudsParam4 = value; StageSceneryChanged(EnvironmentPart.Clouds); }
                )
            ),
            PropertyRow(
                "Height",
                PropertyIntField(
                    () => tab.CloudsHeight,
                    value => { tab.CloudsHeight = value; StageSceneryChanged(EnvironmentPart.Clouds); }
                )
            ),
            PropertyRow(
                "Coverage",
                PropertyNumberField(
                    () => tab.CloudCoverage,
                    value => { tab.CloudCoverage = value; StageSceneryChanged(EnvironmentPart.Clouds); }
                )
            )
        ),
        PropertySection(
            "MOUNTAINS",
            236,
            PropertyCheckbox(
                "Mountains",
                () => tab.MountainsEnabled,
                () => { tab.MountainsEnabled = !tab.MountainsEnabled; StageSceneryChanged(EnvironmentPart.Mountains); }
            ),
            PropertyRow(
                "Seed",
                PropertyIntField(
                    () => tab.MountainsSeed,
                    value => { tab.MountainsSeed = value; StageSceneryChanged(EnvironmentPart.Mountains); }
                )
            ),
            PropertyRow(
                "Coverage",
                PropertyNumberField(
                    () => tab.MountainCoverage ?? 1f,
                    value => { tab.MountainCoverage = value; StageSceneryChanged(EnvironmentPart.Mountains); }
                )
            )
        ),
        PropertySection(
            "PILES",
            300,
            EditorText(
                style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 120)),
                text: () => "Procedural piles. Click in the viewport to place one, then edit it in the inspector."
            ),
            PropertyCheckbox(
                "Randomize seed",
                () => _randomizePileSeed,
                () =>
                {
                    _randomizePileSeed = !_randomizePileSeed;
                    UpdateSpecialPlacementPreview();
                    Touch();
                }
            ),
            CompactButton(
                () => "PILE",
                () => BeginSpecialPlacement(SpecialPlacementKind.Pile),
                active: Observe(() => _pendingSpecialPlacement == SpecialPlacementKind.Pile),
                style: () => Sx.Styles(width: 150, minHeight: 40, justifyContent: Justify.Center)
            ),
            EditorText(
                style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 110)),
                text: () => $"{tab.ScenePieces.Count(piece => piece.PiecePlacement.Type == PiecePlacementType.Pile)} placed"
            )
        )
    ];

    private void UpdatePile(StagePieceInstance piece, int? seed = null, int? width = null, int? height = null)
    {
        if (ActiveTab is not { Stage: not null } tab)
            return;

        bool changed = false;
        foreach (var target in InspectedPieces(piece))
            if (target.PiecePlacement.Type == PiecePlacementType.Pile)
                changed |= UpdatePileObject(tab, target, seed, width, height);

        if (!changed)
            return;
        tab.HasUnsavedChanges = true;
        RebuildClientRenderer();
        Touch();
    }

    private static bool UpdatePileObject(StageEditorTab tab, StagePieceInstance piece, int? seed, int? width, int? height)
    {
        var placement = piece.PiecePlacement;
        var nextSeed = seed ?? placement.PileSeed;
        var nextWidth = Math.Clamp(width ?? placement.PileWidth, 2, 6);
        var nextHeight = Math.Clamp(height ?? placement.PileHeight, 2, 6);

        if (nextSeed == placement.PileSeed
            && nextWidth == placement.PileWidth
            && nextHeight == placement.PileHeight)
            return false;

        var mesh = StagePileBuilder.Build(nextSeed, nextWidth, nextHeight, World.GroundColor, World.GroundPolysColor);
        var updated = placement with
        {
            Object = mesh,
            PileSeed = nextSeed,
            PileWidth = nextWidth,
            PileHeight = nextHeight
        };
        var previous = piece.Obj;

        piece.PiecePlacement = updated;
        piece.ReplaceObject(new StageObject(mesh, updated.Position, updated.Rotation, updated));

        for (var i = 0; i < tab.Stage!.Pieces.Count; i++)
        {
            if (!ReferenceEquals(tab.Stage.Pieces[i], previous))
                continue;

            tab.Stage.Pieces[i] = piece.Obj;

            break;
        }

        return true;
    }

    private object?[] MusicSections(StageEditorTab tab) =>
    [
        PropertySection(
            "SOUNDTRACK",
            640,
            Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Row,
                    alignItems: Align.Center,
                    gapColumn: 4,
                    flexShrink: 0
                ),
                children:
                [
                    Sx.View(
                        style: () => Sx.Styles(width: 280, flexShrink: 0),
                        children: Controls.Dropdown(
                            options: MusicEntries,
                            value: Observe(() => MusicEntryIndex(tab)),
                            onSelect: index => SetMusicPath(tab, MusicEntries()[index]),
                            searchPlaceholder: "Search songs or folders…",
                            unselectedLabel: "(missing)",
                            width: 280,
                            compact: true
                        )
                    ),
                    EditorControls.CompactButton(() => "IMPORT", ImportMusic),
                    EditorControls.CompactButton(() => "STOP", () => StopMusicPreview()),
                    EditorControls.CompactButton(() => "REFRESH", RefreshMusic),
                    OperatingSystem.IsBrowser() ? null :
                    EditorControls.CompactButton(() => "SHOW IN FOLDER", RequestMusicFolder)
                ]
            ),
            MusicPreviewControls(),
            EditorText(
                style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 110)),
                text: Observe(() => MusicEntryIndex(tab) < 0
                    ? $"Missing soundtrack: {tab.MusicPath}"
                    : "Imports are copied into data/music/custom.")
            )
        ),
        PropertySection(
            "PLAYBACK",
            140,
            PropertyRow(
                "Freq x",
                PropertyDoubleField(
                    () => tab.MusicFreqMul,
                    value => { tab.MusicFreqMul = value; StagePropertyChanged(); }
                ),
                46
            ),
            PropertyRow(
                "Tempo x",
                PropertyDoubleField(
                    () => tab.MusicTempoMul,
                    value => { tab.MusicTempoMul = value; StagePropertyChanged(); }
                ),
                46
            )
        ),
        PropertySection(
            "LOOP",
            250,
            // The fields keep their own drafts, so a value set by a button mounts new ones.
            Sx.For(
                each: () => new[] { _musicLoopRevision.Value },
                row: (_, _) => Sx.View(
                    style: () => Sx.Styles(gapColumn: 10, flexShrink: 0),
                    children:
                    [
                        PropertyRow(
                            "Start (s)",
                            PropertyDoubleField(
                                () => tab.MusicLoopStart,
                                value => SetMusicLoop(tab, value, tab.MusicLoopEnd),
                                60
                            ),
                            46
                        ),
                        PropertyRow(
                            "End (s)",
                            PropertyDoubleField(
                                () => tab.MusicLoopEnd,
                                value => SetMusicLoop(tab, tab.MusicLoopStart, value),
                                60
                            ),
                            40
                        )
                    ]
                )
            ),
            Sx.View(
                style: () => Sx.Styles(gapColumn: 4, gapRow: 4, flexWrap: Wrap.Wrap, flexShrink: 0),
                children:
                [
                    EditorShow(
                        () => _previewMusic is not null,
                        () => new object?[]
                        {
                            CompactButton(
                                () => "START = PLAYHEAD",
                                () =>
                                {
                                    var start = MusicPlayhead();
                                    MarkMusicLoop(
                                        tab,
                                        start,
                                        tab.MusicLoopEnd == 0 ? _previewMusic?.SourceDurationSeconds ?? 0 : tab.MusicLoopEnd
                                    );
                                }
                            ),
                            CompactButton(() => "END = PLAYHEAD", () => MarkMusicLoop(tab, tab.MusicLoopStart, MusicPlayhead()))
                        }
                ),
                CompactButton(() => "CLEAR", () => MarkMusicLoop(tab, 0, 0), name: () => "Clear soundtrack loop")
            ]
        ),
        EditorText(
            style: () => Sx.TextStyles(
                fontSize: 9,
                foregroundColor: MusicLoopInvalid(tab) ? new Color(255, 160, 160) : new Color(255, 255, 255, 110)
            ),
            text: () => MusicLoopInvalid(tab) ? "End must be after start." : "Not used by the remastered soundtrack."
        )
    )
        ];

    private readonly Signal<int> _musicLoopRevision = new(0);

    private static bool MusicLoopInvalid(StageEditorTab tab)
        => tab.MusicLoop is null && (tab.MusicLoopStart != 0 || tab.MusicLoopEnd != 0);

    /// <summary>The preview's position in the original track, which a tempo change stretches.</summary>
    private double MusicPlayhead()
        => _previewMusic is { DurationSeconds: > 0 } music
            ? Math.Round(music.PositionSeconds * music.SourceDurationSeconds / music.DurationSeconds, 2)
            : 0;

    private void SetMusicLoop(StageEditorTab tab, double start, double end)
    {
        var before = tab.MusicLoop;
        (tab.MusicLoopStart, tab.MusicLoopEnd) = (start, end);
        StagePropertyChanged();
        // Setting the loop restarts the voice, so skip keystrokes that change nothing.
        if (tab.MusicLoop != before)
            _previewMusic?.SetLoop(tab.MusicLoop);
    }

    private void MarkMusicLoop(StageEditorTab tab, double start, double end)
    {
        SetMusicLoop(tab, start, Math.Round(end, 2));
        _musicLoopRevision.Value++;
    }

    private void SetMusicPath(StageEditorTab tab, string path)
    {
        path = path == MusicNoneEntry ? "" : path;

        if (tab.MusicPath == path)
            return;

        StopMusicPreview(notify: false);
        tab.MusicPath = path;
        MarkMusicLoop(tab, 0, 0);
    }

    private Node MusicPreviewControls()
        => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Row, alignItems: Align.Center, gapColumn: 4),
            children:
            [
                EditorControls.CompactButton(
                    Observe(() => _previewMusic is null ? "PREVIEW" : _musicPreviewPaused ? "RESUME" : "PAUSE"),
                    () => _ = ToggleMusicPreviewAsync(),
                    style: EditorControls.CompactStyle(minWidth: 72),
                    name: () => "Soundtrack play or pause"
                ),
                Sx.Show(
                    when: Observe(() => _previewMusic?.DurationSeconds > 0),
                    then: () => new object?[]
                    {
                        Controls.Slider(
                            () => _musicPreviewPosition.Value,
                            SeekMusicPreview,
                            min: 0,
                            max: Observe(() => _previewMusic?.DurationSeconds ?? 0),
                            step: 1,
                            compact: true
                        ),
                        EditorText(
                            style: () => Sx.TextStyles(fontSize: 10, foregroundColor: EditorPalette.TextBlue),
                            text: () =>
                                $"{FormatMusicTime(_musicPreviewPosition.Value)} / {FormatMusicTime(_previewMusic?.DurationSeconds ?? 0)}"
                        )
                    }
            )
        ]
        );

    private static string FormatMusicTime(double seconds)
    {
        var wholeSeconds = (int)seconds;

        return $"{wholeSeconds / 60}:{wholeSeconds % 60:00}";
    }

    private void SeekMusicPreview(double seconds)
    {
        if (_previewMusic is not { } music)
            return;

        var position = Math.Clamp(seconds, 0, music.DurationSeconds);
        _musicPreviewSeek = position;
        _musicPreviewPosition.Value = position;
    }

    private void UpdateMusicPreview()
    {
        if (_previewMusic is not { } music)
            return;

        if (_musicPreviewSeek is { } position)
        {
            _musicPreviewSeek = null;
            music.Seek(position);
        }

        if (_bottomTab == BottomTab.Music)
            _musicPreviewPosition.Value = music.PositionSeconds;
    }

    /// <summary>
    /// Every playable file under <c>data/music</c>, relative to that folder, with an empty
    /// entry first so a stage can have no soundtrack.
    /// </summary>
    private string[] MusicEntries()
        => _musicEntries ??=
        [
            MusicNoneEntry,
            .. VFS.EnumerateFiles("data/music", "*.*", SearchOption.AllDirectories)
            .Select(path => path.StartsWith("data/music/", StringComparison.OrdinalIgnoreCase)
                ? path["data/music/".Length..]
                    : path)
            .Where(IsMusicFile)
            .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
        ];

    /// <summary>
    /// Everything <c>AudioDecoder</c> can play; the dotted form drives validation and the
    /// dotless form becomes the native picker's filter pattern.
    /// </summary>
    private static readonly string[] MusicExtensions =
    [
        ".wav", ".wave", ".mp3", ".mpga", ".ogg", ".oga", ".flac", ".opus", ".aif", ".aiff", ".aifc",
        ".zip", ".zipo", ".radq",
        ".mod", ".xm", ".it", ".s3m", ".mptm", ".stm", ".nst", ".mtm", ".669", ".amf", ".ams", ".dbm",
        ".digi", ".dmf", ".dsm", ".far", ".gdm", ".ice", ".imf", ".j2b", ".m15", ".mdl", ".med", ".mo3",
        ".mt2", ".okt", ".plm", ".psm", ".pt36", ".ptm", ".sfx", ".sfx2", ".st26", ".ult", ".wow", ".symmod"
    ];

    private static bool IsMusicFile(string path)
        => MusicExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private int MusicEntryIndex(StageEditorTab tab)
    {
        if (string.IsNullOrEmpty(tab.MusicPath))
            return 0;

        var entries = MusicEntries();

        return Array.BinarySearch(entries, 1, entries.Length - 1, tab.MusicPath, StringComparer.OrdinalIgnoreCase);
    }

    private void RefreshMusic()
    {
        _musicEntries = null;
        if (ActiveTab is { } tab && MusicEntryIndex(tab) < 0)
            StopMusicPreview(notify: false);
        Touch();
    }

    private void RequestMusicFolder()
    {
        if (_preferences.SkipMusicFolderWarning)
        {
            ShowMusicFolder();

            return;
        }

        _skipMusicFolderWarning = false;
        _showMusicFolderWarning = true;
        Touch();
    }

    private void ShowMusicFolder()
    {
        if (OperatingSystem.IsBrowser() || ActiveTab is not { } tab)
            return;

        try
        {
            var index = MusicEntryIndex(tab);

            if (index < 0)
                throw new IOException("The selected track is missing. Refresh the music list and choose another track.");

            if (index == 0)
            {
                var folder = Path.GetFullPath("data/music");

                if (!Directory.Exists(folder))
                    throw new IOException("The local music folder could not be found.");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });

                return;
            }

            using var stream = VFS.OpenRead("data/music/" + MusicEntries()[index]);

            if (stream is not FileStream file)
                throw new IOException("This soundtrack is packed and has no separate file to show.");

            var start = OperatingSystem.IsWindows()
                ? new System.Diagnostics.ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{file.Name}\"" }
                : OperatingSystem.IsMacOS()
                    ? new System.Diagnostics.ProcessStartInfo("open") { ArgumentList = { "-R", file.Name } }
                    : new System.Diagnostics.ProcessStartInfo(Path.GetDirectoryName(file.Name)!) { UseShellExecute = true };
            System.Diagnostics.Process.Start(start);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
                                   or InvalidOperationException or NotSupportedException)
        {
            GameSparker.MessageWindow.ShowMessage("Could not show music folder", ex.Message);
        }
    }

    /// <summary>Native picker; the chosen files are copied into the music folder.</summary>
    private void ImportMusic()
    {
        if (OperatingSystem.IsBrowser())
            return;

        try
        {
            // SDL filter patterns are bare, semicolon-separated extensions ("mp3;ogg"), or a
            // lone "*" for everything. "*.<ext>" is rejected by SDL's validator.
            var musicPattern = string.Join(';', MusicExtensions.Select(extension => extension[1..]));
            SdlFileDialog.OpenFile(
                GameSparker.Game.Window.Handle,
                [("Music files", musicPattern), ("All files", "*")],
                null,
                ImportedMusic
            );
        }
        catch (Exception exception)
        {
            Logging.Warning($"Could not open the music picker: {exception.Message}");
        }
    }

    private void ImportedMusic(IReadOnlyList<string> files)
    {
        if (ActiveTab is not { } tab)
            return;

        string? last = null;

        foreach (var file in files)
        {
            if (CopyMusicFile(file) is { } entry)
                last = entry;
        }

        if (last is null)
            return;

        _musicEntries = null;
        SetMusicPath(tab, last);
    }

    private static string? CopyMusicFile(string source)
    {
        try
        {
            var fileName = SanitizeMusicFileName(Path.GetFileName(source));

            if (fileName.Length == 0 || !IsMusicFile(fileName))
            {
                Logging.Warning($"'{source}' is not a supported music file.");

                return null;
            }

            var entry = "custom/" + fileName;
            var extension = Path.GetExtension(fileName);
            var stem = Path.GetFileNameWithoutExtension(fileName);
            for (var n = 2; VFS.FileExists("data/music/" + entry); n++)
                entry = $"custom/{stem} _{n}{extension}";

            using (var input = File.OpenRead(source))
            using (var output = VFS.OpenWrite("data/music/" + entry))
                input.CopyTo(output);

            Logging.Info($"Imported music '{source}' as '{entry}'.");

            return entry;
        }
        catch (Exception exception)
        {
            Logging.Warning($"Could not import '{source}': {exception.Message}");

            return null;
        }
    }

    /// <summary>soundtrack() splits its arguments on ',' and ')', so those cannot appear in a name.</summary>
    private static string SanitizeMusicFileName(string name)
        => name.Replace(',', '_').Replace('(', '_').Replace(')', '_').Trim();

    private int _musicPreviewGeneration;

    private async Task ToggleMusicPreviewAsync()
    {
        if (ActiveTab is not { } tab)
            return;

        var path = tab.MusicPath;

        if (string.IsNullOrEmpty(path))
        {
            StopMusicPreview();

            return;
        }

        if (_previewMusic is { } preview && string.Equals(_previewMusicPath, path, StringComparison.OrdinalIgnoreCase))
        {
            _musicPreviewPaused = !_musicPreviewPaused;
            preview.SetPaused(_musicPreviewPaused);
            Touch();

            return;
        }

        StopMusicPreview(notify: false);
        var generation = _musicPreviewGeneration;
        var tempo = tab.MusicTempoMul;
        var frequency = tab.MusicFreqMul;
        var vfsPath = "data/music/" + path;

        try
        {
            var music = await MusicLoader.LoadAsync(vfsPath, tempo, loop: tab.MusicLoop);
            await LoadingWork.NextFrame;

            if (_editorDisposed || generation != _musicPreviewGeneration || !ReferenceEquals(ActiveTab, tab))
            {
                music.Dispose();

                return;
            }

            music.SetFreqMultiplier(frequency);
            music.SetLoop(tab.MusicLoop);
            _previewMusic = music;
            _previewMusicPath = path;
            _musicBeforePreview = GameSparker.CurrentMusic;
            GameSparker.CurrentMusic = music;
        }
        catch (Exception exception)
        {
            await LoadingWork.NextFrame;
            Logging.Warning($"Could not preview '{path}': {exception.Message}");
        }

        Touch();
    }

    private void StopMusicPreview(bool notify = true)
    {
        _musicPreviewGeneration++;
        _musicPreviewSeek = null;
        _musicPreviewPaused = false;
        _musicPreviewPosition.Value = 0;

        if (_previewMusic is { } music)
        {
            var previous = _musicBeforePreview;
            _previewMusic = null;
            _previewMusicPath = null;
            _musicBeforePreview = null;

            // Hand whatever was playing back (the menu's track), or silence.
            if (ReferenceEquals(GameSparker.CurrentMusic, music))
                GameSparker.CurrentMusic = previous is null || ReferenceEquals(previous, music) ? null : previous;

            music.Dispose();
        }

        if (notify)
            Touch();
    }

    private object?[] PhysicsSections(StageEditorTab tab) =>
    [
        PropertySection(
            "PHYSICS",
            240,
            PropertyCheckbox(
                "Recharged stats",
                () => tab.Physics.RechargedStats,
                () => SetPhysics(p => p with { RechargedStats = !p.RechargedStats })
            ),
            PropertyRow("Gravity", PhysicsField(tab, p => p.Gravity, (p, v) => p with { Gravity = v }), 96),
            PropertyRow("Grip", PhysicsField(tab, p => p.Grip, (p, v) => p with { Grip = v }), 96),
            PropertyRow("Power loss", PhysicsField(tab, p => p.Powerloss, (p, v) => p with { Powerloss = v }), 96),
            PropertyRow("Damage", PhysicsField(tab, p => p.Damage, (p, v) => p with { Damage = v }), 96),
            PropertyRow("Lava", PhysicsField(tab, p => p.Lava, (p, v) => p with { Lava = v }), 96),
            PropertyRow("Max hit", PhysicsField(tab, p => p.MaxHit, (p, v) => p with { MaxHit = v }), 96),
            PropertyRow("Recoil", PhysicsField(tab, p => p.Recoil, (p, v) => p with { Recoil = v }), 96),
            PropertyRow("Rage", PhysicsField(tab, p => p.Rage, (p, v) => p with { Rage = v }), 96),
            PropertyCheckbox(
                "No arrow",
                () => tab.Physics.NoArrow,
                () => SetPhysics(p => p with { NoArrow = !p.NoArrow })
            )
        )
    ];

    private Node PhysicsField(
        StageEditorTab tab,
        Func<StagePhysics, float> read,
        Func<StagePhysics, float, StagePhysics> change
    )
        => PropertyNumberField(
            () => read(tab.Physics),
            value => SetPhysics(physics => change(physics, value))
        );

    private void SetPhysics(Func<StagePhysics, StagePhysics> change)
    {
        if (ActiveTab is not { } tab)
            return;

        tab.Physics = change(tab.Physics);
        StagePropertyChanged();
    }

    // ── Triggers ───────────────────────────────────────────────────────

    private object?[] TriggerSections(StageEditorTab tab) =>
    [
        PropertySection(
            "DEATH ZONES",
            380,
            EditorText(
                style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 120)),
                text: () =>
                    "Click in the viewport to place a burning damage zone, then edit it in the inspector."
            ),
            CompactButton(
                () => "DEATH ZONE",
                () => BeginSpecialPlacement(SpecialPlacementKind.DeathZone),
                active: Observe(() => _pendingSpecialPlacement == SpecialPlacementKind.DeathZone),
                style: () => Sx.Styles(width: 150, minHeight: 40, justifyContent: Justify.Center)
            ),
            EditorText(
                style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 110)),
                text: () => $"{tab.DeathZones.Count} placed"
            )
        ),
        PropertySection(
            "AI CAMP SPOTS",
            360,
            EditorText(
                style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 120)),
                text: () => "Click where an opponent waits, then the area that springs it."
            ),
            CompactButton(
                () => "CAMP SPOT",
                () => BeginSpecialPlacement(SpecialPlacementKind.CampSpot),
                active: Observe(() => _pendingSpecialPlacement is SpecialPlacementKind.CampSpot or SpecialPlacementKind.CampArea),
                style: () => Sx.Styles(width: 150, minHeight: 40, justifyContent: Justify.Center)
            ),
            EditorText(
                style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 110)),
                text: () => $"{tab.CampSpots.Count} placed"
            )
        )
    ];

    private void BeginSpecialPlacement(SpecialPlacementKind kind)
    {
        var stop = _pendingSpecialPlacement == kind;
        CancelPlacement();
        _isSwapMode = false;
        _pendingSpecialPlacement = stop ? SpecialPlacementKind.None : kind;
        UpdateSpecialPlacementPreview();
        Touch();
    }

    private void UpdateSpecialPlacementPreview()
    {
        if (_pendingSpecialPlacement != SpecialPlacementKind.Pile)
        {
            _pendingSpecialPreview = null;

            return;
        }

        var seed = DefaultPileSeed;

        if (_randomizePileSeed)
        {
            // Skip the current seed when drawing the next one.
            seed = Random.Shared.Next(1, 999);
            if (seed >= _pendingPileSeed)
                seed++;
        }

        _pendingPileSeed = seed;
        _pendingSpecialPreview = StagePileBuilder.Build(seed, 4, 4, World.GroundColor, World.GroundPolysColor);
    }

    /// <summary>Ends whichever viewport tool is active: placing, carrying, mirror picking or the driving order.</summary>
    private void CancelPlacement()
    {
        _pickingBorderModel = false;
        PendingPart = null;
        _carried = null;
        _pickingMirrorPoint = false;
        _routeOrder = null;
        _pendingSpecialPlacement = SpecialPlacementKind.None;
        _pendingSpecialPreview = null;
        _hasValidPlacementPos = false;
        Touch();
    }

    /// <summary>Writes the edited list into the live stage, so the physics and the fire visual see it.</summary>
    private void SyncTriggers()
    {
        if (ActiveTab is not { } tab)
            return;

        if (tab.Stage is not null)
        {
            var zones = tab.Stage.StageLoader.DeathZones;
            zones.Clear();

            foreach (var zone in tab.DeathZones)
                zones.Add(zone.ToDeathZone());

            var camps = tab.Stage.StageLoader.CampSpots;
            camps.Clear();

            foreach (var camp in tab.CampSpots)
                camps.Add(camp.Spot);
        }

        tab.HasUnsavedChanges = true;
        Touch();
    }

    // ── Property pieces ────────────────────────────────────────────────

    private Node PropertySection(string title, float width, params object?[] children)
        => Sx.View(
            style: () => Sx.Styles(width: width, flexShrink: 0, flexDirection: FlexDirection.Column, gapRow: 3),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(
                        fontSize: 10,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: new Color(
                            128,
                            170,
                            255
                        )
                    ),
                    layout: () => Sx.Styles(marginBottom: 1),
                    text: () => title
                ),
                ..children
            ]
        );

    private Node PropertyRow(string label, object? control, float labelWidth = 84)
        => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Row, alignItems: Align.Center, gapColumn: 6, flexShrink: 0),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 140)),
                    layout: () => Sx.Styles(width: labelWidth, flexShrink: 0),
                    text: () => label
                ),
                control
            ]
        );

    private Node PropertyCheckbox(string label, Func<bool> value, Action toggle)
    {
        // The value is a plain tab field, so the fill/check must re-read it when Touch() bumps
        // _uiRevision - without this the box only updated when the tab switched and rebuilt it.
        var observed = Observe(value);

        return Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                gapColumn: 6,
                flexShrink: 0,
                height: 20
            ),
            onmousedown: _ => toggle(),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        width: 13,
                        height: 13,
                        flexShrink: 0,
                        borderRadius: 3,
                        borderTop: 1,
                        borderBottom: 1,
                        borderLeft: 1,
                        borderRight: 1,
                        borderColor: observed() ? new Color(128, 170, 255) : new Color(255, 255, 255, 64),
                        backgroundColor: observed() ? new Color(91, 163, 255) : new Color(255, 255, 255, 20)
                    ),
                    children: Sx.Show(
                        observed,
                        () => Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 9,
                                fontStyle: FontStyle.Bold,
                                foregroundColor: new Color(10, 16, 28)
                            ),
                            text: () => "✓"
                        )
                    )
                ),
                EditorText(
                    style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 190)),
                    text: () => label
                )
            ]
        );
    }

    private Node SnapField(StageEditorTab tab, string label, int channel)
    {
        var sliderDragging = false;
        var sliderCaptured = false;

        int Read()
            => channel switch { 0 => tab.SnapA, 1 => tab.SnapB, _ => tab.SnapC };

        void Write(int value, bool fromSlider)
        {
            if (Read() == value)
            {
                Touch();

                return;
            }

            if (fromSlider)
            {
                if (!sliderDragging || !sliderCaptured)
                    PushSnapIntensity(tab);
                if (sliderDragging)
                    sliderCaptured = true;
            }
            else
            {
                PushSnapIntensity(tab);
            }

            switch (channel)
            {
                case 0: tab.SnapA = value; break;
                case 1: tab.SnapB = value; break;
                default: tab.SnapC = value; break;
            }

            StageEnvironmentChanged();
        }

        var draft = new Signal<string?>(null);
        TextInput? input = null;
        input = EditorControls.NumberField(
            Observe(() => input is { IsFocused: true } && draft.Value is { } typed
                ? typed
                : Read().ToString(CultureInfo.InvariantCulture)),
            text =>
            {
                draft.Value = text;

                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                    Write(parsed, fromSlider: false);
            },
            width: 56
        );
        input.Name = $"Snap intensity {label} value";
        input.Unfocused += () => draft.Value = null;

        return Sx.View(
            name: () => $"Snap intensity {label}",
            style: () => Sx.Styles(flexDirection: FlexDirection.Row, alignItems: Align.Center, gapColumn: 6, flexShrink: 0),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 140)),
                    layout: () => Sx.Styles(width: 16, flexShrink: 0),
                    text: () => label
                ),
                Controls.Slider(
                    Observe(() => (double)Read()),
                    value =>
                    {
                        draft.Value = null;
                        Write((int)Math.Round(value), fromSlider: true);
                    },
                    min: -100,
                    max: 100,
                    step: 1,
                    compact: true,
                    name: $"Snap intensity {label} slider",
                    interactionChanged: dragging =>
                    {
                        sliderDragging = dragging;
                        sliderCaptured = false;
                    }
                ),
                input
            ]
        );
    }

    /// <summary>Swatch, hex readout and one compact slider per channel.</summary>
    private Node ColorField(string label, Func<Color3> read, Action<Color3> write, Action? capture = null)
        => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 1, flexShrink: 0),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        gapColumn: 6,
                        height: 16
                    ),
                    children:
                    [
                        Sx.View(
                            style: () => Sx.Styles(
                                width: 26,
                                height: 12,
                                flexShrink: 0,
                                borderRadius: 3,
                                backgroundColor: ObservedColor(read),
                                borderTop: 1,
                                borderBottom: 1,
                                borderLeft: 1,
                                borderRight: 1,
                                borderColor: new Color(255, 255, 255, 90)
                            )
                        ),
                        EditorText(
                            style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 170)),
                            text: () => label
                        ),
                        Sx.View(style: () => Sx.Styles(flexGrow: 1)),
                        EditorText(
                            style: () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 120)),
                            text: () => HexOf(read())
                        )
                    ]
                ),
                new HsbColorPicker(read, write, capture)
            ]
        );

    /// <summary>A colour read inside a style effect, so the swatch follows slider edits.</summary>
    private Color ObservedColor(Func<Color3> read)
    {
        _ = _uiRevision.Value;

        return read();
    }

    private static string HexOf(Color3 color)
        => $"#{Math.Clamp((int)color.R, 0, 255):X2}{Math.Clamp((int)color.G, 0, 255):X2}{Math.Clamp((int)color.B, 0, 255):X2}";

    private Node PropertyNumberField(Func<float> value, Action<float> set, float width = 72)
        => NumberDraftInput(
            value().ToString("0.###", CultureInfo.InvariantCulture),
            text =>
            {
                if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    && float
                    .IsFinite(parsed))
                    set(parsed);
            },
            width
        );

    private Node PropertyDoubleField(Func<double> value, Action<double> set, float width = 72)
        => NumberDraftInput(
            value().ToString("0.###", CultureInfo.InvariantCulture),
            text =>
            {
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    && double
                    .IsFinite(parsed))
                    set(parsed);
            },
            width
        );

    private Node PropertyIntField(Func<int> value, Action<int> set, float width = 72)
        => NumberDraftInput(
            value().ToString(CultureInfo.InvariantCulture),
            text =>
            {
                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                    set(parsed);
            },
            width
        );

    private Node PropertyOptionalIntField(Func<int?> value, Action<int?> set, float width = 72)
        => NumberDraftInput(
            value()?.ToString(CultureInfo.InvariantCulture) ?? "",
            text =>
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    set(null);

                    return;
                }

                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                    set(parsed);
            },
            width
        );

    /// <summary>
    /// A field with its own draft, so a re-publish of the model does not overwrite what is
    /// being typed. The value commits only when it parses.
    /// </summary>
    private Node NumberDraftInput(string initial, Action<string> changed, float width)
    {
        var draft = new Signal<string>(initial);
        var input = Sx.TextInput(
            style: () => Sx.Styles(
                width: width,
                minWidth: 0,
                height: 20,
                minHeight: 0,
                flexShrink: 0,
                paddingTop: 2,
                paddingBottom: 2,
                paddingLeft: 6,
                paddingRight: 6,
                backgroundColor: new Color(22, 34, 54),
                borderRadius: 4,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: new Color(128, 170, 255, 65)
            ),
            text: () => draft.Value,
            onchange: text =>
            {
                draft.Value = text;
                changed(text);
            }
        );
        input.TextStyles = Sx.TextStyles(fontSize: 10);

        return input;
    }

    // ── Applying ───────────────────────────────────────────────────────

    private void StagePropertyChanged()
    {
        if (ActiveTab is { } tab)
            tab.HasUnsavedChanges = true;

        ApplyTabWorldValuesToWorld();
        Touch();
    }

    private void WeatherChanged(StageEditorTab tab)
    {
        if (tab.Stage is { StageLoader: var stage })
        {
            stage.RainEnabled = tab.RainEnabled;
            stage.RainColor = tab.RainEnabled ? tab.RainColor : null;
            stage.SnowColor = tab.SnowEnabled ? tab.SnowColor : null;
        }

        tab.HasUnsavedChanges = true;
        Touch();
    }

    /// <summary>Ground colour is baked into the ground quad's vertices.</summary>
    private void StageGroundChanged(Vector4? dirty = null)
    {
        if (ActiveTab is { } tab)
            tab.HasUnsavedChanges = true;

        if (_paintingTab != null && ActiveTab?.StageRenderer is { } renderer)
            renderer.SuppressSurfacePolys = true;
        ApplyTabWorldValuesToWorld();
        if (ActiveTab?.Stage?.StageLoader is not null)
            QueueGroundRefresh(dirty);
        RecreatePolys(boundsOnly: true, rebuildFoam: false);
        Touch();
    }

    /// <summary>The sky gradient bakes the sky and fog colours; cloud tint follows the sky.</summary>
    private void StageSkyChanged()
    {
        if (ActiveTab is not { } tab)
            return;

        tab.HasUnsavedChanges = true;
        ApplyTabWorldValuesToWorld();
        RecreateSky();
        if (tab.CloudsEnabled)
            RecreateScenery(EnvironmentPart.Clouds);
        Touch();
    }

    private void StageFogChanged()
    {
        if (ActiveTab is { } tab)
            tab.HasUnsavedChanges = true;

        ApplyTabWorldValuesToWorld();
        RecreateSky();
        Touch();
    }

    /// <summary>The polys mesh bakes the ground/polys colours.</summary>
    private void StagePolysChanged()
    {
        if (ActiveTab is { } tab)
            tab.HasUnsavedChanges = true;

        ApplyTabWorldValuesToWorld();
        RecreatePolys();
        Touch();
    }

    /// <summary>A property whose object has to be rebuilt (snap tints every environment mesh).</summary>
    private void StageEnvironmentChanged()
    {
        if (ActiveTab is { } tab)
            tab.HasUnsavedChanges = true;

        ApplyTabWorldValuesToWorld();
        RecreateEnvironment();
        Touch();
    }

    /// <summary>Clouds/mountains: cheaper than <see cref="StageEnvironmentChanged"/>.</summary>
    private void StageSceneryChanged(EnvironmentPart part)
    {
        if (ActiveTab is { } tab)
            tab.HasUnsavedChanges = true;

        ApplyTabWorldValuesToWorld();
        RecreateScenery(part);
        Touch();
    }
}
