using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using HoleyDiver;
using NFMWorldLibrary.Util;
using NFMWorld.Sentry;

namespace NFMWorldLibrary.Rad;

public partial class RadParser
{
    private class WheelMesh
    {
        public List<Rad3dPoly> Polys = [];
        public int? Radius;
        public int? Depth;

        public Rad3dPoly[] GetScaledPolys(float wheelHeight, float wheelWidth, bool flipX)
        {
            if (Radius is not { } trueRadius || Depth is not { } trueDepth)
            {
                throw new InvalidOperationException("PhyShot wheel must have radius=1234 and depth=5678 attributes");
            }

            // for(int i = 0; i < this.n; ++i) {
            //     if (tr > 0) {
            //         if (pl.ox[i] == td) {
            //             pl.ox[i] = flipX ? -ww : ww;
            //             pl.gr = wgr;
            //             pl.solo = true;
            //         } else {
            //             pl.ox[i] = (int)((float)pl.ox[i] * ((float)wh / ((float)tr * 0.77F)));
            //         }
            //
            //         pl.oy[i] = (int)((float)pl.oy[i] * ((float)wh / ((float)tr * 0.77F)));
            //         pl.oz[i] = (int)((float)pl.oz[i] * ((float)wh / ((float)tr * 0.77F)));
            //         pl.ox[i] -= wh / 2;
            //     }
            //
            //     if (flipX) {
            //         pl.ox[i] = -pl.ox[i];
            //     }
            //
            //     pl.ox[i] += wx;
            //     pl.oy[i] += wy;
            //     pl.oz[i] += wz;
            // }
            return [.. Polys
                .Select(poly =>
                    {
                        var scaledPoints = poly.Points.Select(point =>
                            {
                                var x = point.X;
                                var y = point.Y;
                                var z = point.Z;

                                if (trueRadius > 0)
                                {
                                    if (x
                                        == trueDepth) // LOOKS INCORRECT BECAUSE FLOAT COMPARISON BETWEEN DIV AND NON-DIV VALUE, BUT IS ACTUALLY CORRECT BECAUSE PHYSHOT WHEELS DO NOT SCALE BY DIV!!!!
                                    {
                                        x = flipX ? -wheelWidth : wheelWidth;
                                    }
                                    else
                                    {
                                        x = x * (wheelHeight / (trueRadius * 0.77f));
                                    }

                                    y = y * (wheelHeight / (trueRadius * 0.77f));
                                    z = z * (wheelHeight / (trueRadius * 0.77f));

                                    x -= wheelHeight / 2;
                                }

                                if (flipX)
                                {
                                    x = -x;
                                }

                                return new Vector3(x, y, z);
                            }
                        ).ToArray();

                        return poly.WithPoints(scaledPoints, poly.Triangles);
                    }
                )];
        }
    }

    private bool _stonecold;
    private bool _newstone;
    private bool _noOutline;
    private PolyShade _stoneShade;
    private fix64 idiv = (fix64)1f, iwid = (fix64)1f, scaleX = (fix64)1f, scaleY = (fix64)1f, scaleZ = (fix64)1f;

    private readonly Dictionary<Color3, int> _colors = new();
    private readonly Dictionary<Color3, int> _wheelColors = new();

    private CarStats _stats = new();
    private readonly Vector2[]? _legacyDamageWheelCenters;

    // Starts as a copy of _stats; the second stat set updates it in place.
    private CarStats? _rechargedStats;
    private readonly List<Rad3dWheelDef> _wheels = [];
    private Rad3dRimsDef? _rims;
    private int _rimDefinitions;
    private readonly List<Rad3dBoxDef> _boxes = [];
    private readonly List<Rad3dPoly> _mainCarPolys = [];
    private readonly List<Vector3> _points = [];
    private readonly List<uint> _tris = [];
    private readonly List<Vector2> _atp = [];
    private readonly List<Rad3dAttachmentLine> _atLines = [];
    private bool _road;
    private bool _castsShadow;

    // physhot and SRC format wheel meshes (declared before the wheel)
    private readonly List<WheelMesh> _wheelMeshes = [];

    // phy-addons wheel meshes (declared after the wheel, wheel has )c suffix)
    private readonly UnlimitedArray<List<Rad3dPoly>?> _phyAddonsWheelMeshes = [];

    // tracks which wheels have their own side-specific meshes (wheel(N) where N != -1).
    // these wheels do NOT need X-axis mirroring because the meshes are already modeled for their side.
    private readonly HashSet<int> _wheelsWithSpecificPolys = [];

    private List<Rad3dPoly> _currentPolys;

    private Rad3dPoly _currentPoly;
    private (Color3 Color, int? ColNum) _lastExplicitPolyColor;
    private bool _hasPolyColor;
    private bool _inPoly;

    private readonly List<f64Vector3> _meshCollisionVerts = [];
    private readonly List<ushort> _meshCollisionIndices = [];

    private readonly List<f64Vector3> _hullVerts = [];
    private readonly string _fileName;
    private int? _phyAddonsWheelId;
    private bool _inPhyshotWheel;

    // mapping of wheel mesh index to indices of wheels it applies to or -1 for all wheels
    private readonly UnlimitedArray<int[]> _physhotWheelTargets = [];

    /// <summary>Name a car gets when its rad file has no <c>name(</c> line.</summary>
    public const string DefaultName = "hogan rewish";

    private RadParser(string fileName, bool hasLegacyStats)
    {
        _currentPolys = _mainCarPolys;
        _fileName = fileName;
        if (hasLegacyStats)
            _legacyDamageWheelCenters = new Vector2[4];
    }

    [GeneratedRegex(
        """<wheel(?: radius="(?<radius>\d+)")?(?: depth="(?<depth>\d+)")?(?: target="[\d,]+")?>""",
        RegexOptions.Compiled
    )]
    private static partial Regex PhyShotWheelDef { get; }

    public static Rad3d ParseRad(string radFile, string fileName = DefaultName)
        => ParseRad(radFile, fileName, out _);

    public static Rad3d ParseRad(string radFile, string fileName, out bool convertedLegacyStats)
    {
        var transaction = SentrySdk.StartTransaction("load_rad", fileName);
        var parser = new RadParser(fileName, radFile.Contains("stat(", StringComparison.Ordinal));
        var lines = radFile.AsSpan().Split("\n");
        int lineNumber = 0;

        foreach (var lineRange in lines)
        {
            lineNumber++;
            var line = radFile.AsSpan(lineRange).Trim();

            if (line.IsEmpty)
                continue;

            try
            {
                parser.ParseLine(line);
            }
            catch (Exception ex)
            {
                throw new RadParseException(
                    lineNumber,
                    $"Error parsing line {lineNumber}: '{line.ToString()}'\n{ex.Message}",
                    ex
                );
            }
        }

        // reconcile phy-addons custom wheels

        for (var i = 0; i < parser._phyAddonsWheelMeshes.Count; i++)
        {
            if (parser._phyAddonsWheelMeshes[i] is { } wheelMesh)
            {
                // Wheels with their own side-specific meshes (wheel(N)) are already modeled
                // for their target side and do NOT need X-axis mirroring.
                // Wheels without specific meshes use the shared generic mesh, which is
                // modeled for the right side and must be mirrored for left-side wheels.
                var shouldMirrorX = parser._wheels[i].Position.X < 0
                                    && !parser._wheelsWithSpecificPolys.Contains(i);
                parser._wheels[i] = parser._wheels[i] with
                {
                    Polys = shouldMirrorX
                        ? wheelMesh.Select(poly => poly.WithPoints(poly.Points.Select(p => p with { X = -p.X }).ToArray(), null))
                            .ToArray()
                        : wheelMesh.ToArray()
                };
            }
        }

        for (var i = 0; i < parser._wheels.Count; i++)
        {
            var wheel = parser._wheels[i];
            parser._wheels[i] = wheel with
            {
                Rims = parser._rimDefinitions > 1 ? wheel.Rims : null,
                Polys = wheel.Polys?.Select(poly => poly with
                {
                    ColNum = parser._wheelColors.TryGetValue(poly.Color, out var slot) ? slot : null
                }).ToArray()
            };
        }

        var result = new Rad3d(
            colors: parser._colors.Keys.ToArray(),
            stats: parser._stats,
            rechargedStats: parser._rechargedStats,
            wheels: parser._wheels.ToArray(),
            rims: parser._rimDefinitions <= 1 ? parser._rims : null,
            boxes: parser._boxes.ToArray(),
            polys: parser._mainCarPolys.ToArray(),
            castsShadow: parser._castsShadow,
            atp: parser._atp.ToArray(),
            atLines: parser._atLines.Count > 0 ? parser._atLines.ToArray() : null,
            collisionMesh: parser._meshCollisionVerts.Count > 0
                ? new Rad3dCollisionMesh(parser._meshCollisionVerts.ToArray(), parser._meshCollisionIndices.ToArray())
                : null,
            collisionHull: parser._hullVerts.Count > 0
                ? new Rad3dCollisionHull(CollectionsMarshal.AsSpan(parser._hullVerts))
                : null,
            fileName: fileName
        );
        var legacyStats = parser._legacyDamageWheelCenters is { } wheelCenters
            ? LegacyCustomCarStats.Convert(
                radFile,
                result,
                wheelCenters.AsSpan(0, Math.Min(wheelCenters.Length, result.Wheels.Length))
            )
            : null;
        convertedLegacyStats = legacyStats.HasValue;
        if (legacyStats is { } stats)
            result.Stats = stats;

        result = RepositionCar(result);
        transaction.Finish();

        return result;
    }

    private static Rad3d RepositionCar(Rad3d rad3D)
    {
        if (rad3D.Wheels is { Length: < 4 })
            return rad3D;

        // reposition car so that ground is at y=0 and the wheel x and z are equidistant from the origin
        // this fixes masheen bouncing on the big ramp
        fix64 groundTranslation = fix64.MaxValue;
        fix64 wheelXTranslation = 0;
        fix64 wheelZTranslation = 0;

        for (var i = 0; i < 4; i++)
        {
            var wheel = rad3D.Wheels[i];
            var groundY = wheel.Ground;

            if (groundY < groundTranslation)
            {
                groundTranslation = groundY;
            }

            wheelXTranslation += wheel.Position.X;
            wheelZTranslation += wheel.Position.Z;
        }

        wheelXTranslation /= (fix64)4;
        wheelZTranslation /= (fix64)4;

        // maxine: this code is incredibly crucial!
        // in theory we should be moving the car to the wheel center, because otherwise the car drifts off of its center
        // on every tick when rotated around, however doing this breaks hypergliding. as we want to retain vanilla
        // behavior at high tickrate, we instead move it by x/y/z * phyiscs_multiplier, which restores
        // behavior at vanilla tickrate speeds.

        for (var i = 0; i < rad3D.Wheels.Length; i++)
        {
            var wheel = rad3D.Wheels[i];
            rad3D.Wheels[i] = wheel with
            {
                Position = new f64Vector3(
                    wheel.Position.X - (wheelXTranslation),
                    wheel.Position.Y, // - (groundTranslation),
                    wheel.Position.Z - (wheelZTranslation)
                )
            };
        }

        for (var i = 0; i < rad3D.Polys.Length; i++)
        {
            var poly = rad3D.Polys[i];

            for (var j = 0; j < poly.Points.Length; j++)
            {
                var point = poly.Points[j];
                poly.Points[j] = new Vector3(
                    point.X - (float)(wheelXTranslation),
                    point.Y, // - (float)(groundTranslation),
                    point.Z - (float)(wheelZTranslation)
                );
            }
        }

        return rad3D;
    }

    private void ParseLine(ReadOnlySpan<char> line)
    {
        if (line.StartsWith("1stWheelColor(")
            || line.StartsWith("2ndWheelColor(")
            || line.StartsWith("3rdWheelColor(")
            || line.StartsWith("4thWheelColor("))
        {
            _wheelColors[BracketParser.GetColor(line)] = line[0] - '1';

            return;
        }

        if (line.StartsWith("stonecold") || line.StartsWith("newstone"))
        {
            _stonecold = true;
            _newstone |= line.StartsWith("newstone");
        }
        else if (line.StartsWith("road"))
            _road = true;
        else if (line.StartsWith("notroad"))
            _road = false;
        else if (line.StartsWith("shadow"))
            _castsShadow = true;
        else if (line.StartsWith("gshadow"))
            _castsShadow = true; // used by decorative trees

        else if (line.StartsWith("1stColor("))
        {
            var color = BracketParser.GetColor(line);
            _colors[color] = 0;
        }

        else if (line.StartsWith("2ndColor("))
        {
            var color = BracketParser.GetColor(line);
            _colors[color] = 1;
        }

        else if (line.StartsWith("3rdColor("))
        {
            var color = BracketParser.GetColor(line);
            _colors[color] = 2;
        }

        else if (line.StartsWith("4thColor("))
        {
            var color = BracketParser.GetColor(line);
            _colors[color] = 3;
        }

        else if (line.StartsWith("class("))
        {
            _stats = _stats with { Class = BracketParser.GetString(line).Trim() };
        }

        // A second `stats(` block replaces the base stat definitions with the car's recharged
        // set (phy-addons). The first block keeps filling _stats as usual.
        else if (line.StartsWith("stats("))
        {
            _rechargedStats = _stats;
            _stats = new CarStats { Class = _stats.Class };
        }
        else if (line.StartsWith("swits("))
            _stats = _stats with { Swits = Int3.FromSpan(BracketParser.GetNumbers(line, stackalloc int[3])) };
        else if (line.StartsWith("acelf("))
            _stats = _stats with { Acelf = f64Vector3.FromSpan(BracketParser.GetNumbers(line, stackalloc fix64[3])) };
        else if (line.StartsWith("handb("))
            _stats = _stats with { Handb = BracketParser.GetNumber<int>(line) };
        else if (line.StartsWith("airs("))
            _stats = _stats with { Airs = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("airc("))
            _stats = _stats with { Airc = BracketParser.GetNumber<int>(line) };
        else if (line.StartsWith("turn("))
            _stats = _stats with { Turn = (int)BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("grip("))
            _stats = _stats with { Grip = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("bounce("))
            _stats = _stats with { Bounce = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("simag("))
            _stats = _stats with { Simag = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("moment("))
            _stats = _stats with { Moment = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("comprad("))
            _stats = _stats with { Comprad = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("push("))
            _stats = _stats with { Push = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("revpush("))
            _stats = _stats with { Revpush = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("lift("))
            _stats = _stats with { Lift = BracketParser.GetNumber<int>(line) };
        else if (line.StartsWith("revlift("))
            _stats = _stats with { Revlift = BracketParser.GetNumber<int>(line) };
        else if (line.StartsWith("powerloss("))
            _stats = _stats with { Powerloss = BracketParser.GetNumber<int>(line) };
        else if (line.StartsWith("flipy("))
            _stats = _stats with { Flipy = BracketParser.GetNumber<int>(line) };
        else if (line.StartsWith("msquash("))
            _stats = _stats with { Msquash = BracketParser.GetNumber<int>(line) };
        else if (line.StartsWith("clrad("))
            _stats = _stats with { Clrad = BracketParser.GetNumber<int>(line) };
        else if (line.StartsWith("dammult("))
            _stats = _stats with { Dammult = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("maxmag("))
            _stats = _stats with { Maxmag = BracketParser.GetNumber<int>(line), HasMaxmag = true };
        else if (line.StartsWith("dishandle("))
            _stats = _stats with { Dishandle = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("handling(")) /* physhot */
            _stats = _stats with { Dishandle = BracketParser.GetNumber<fix64>(line) / (fix64)200f };
        else if (line.StartsWith("outdam("))
            _stats = _stats with { Outdam = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("name("))
            _stats = _stats with { Name = BracketParser.GetString(line) };
        else if (line.StartsWith("enginsignature("))
            _stats = _stats with { Enginsignature = BracketParser.GetNumber<sbyte>(line) };
        else if (line.StartsWith("turnradius("))
            _stats = _stats with { TurnRadius = BracketParser.GetNumber<int>(line) };
        else if (line.StartsWith("roadgrip("))
            _stats = _stats with { RoadGrip = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("offroadgrip("))
            _stats = _stats with { OffRoadGrip = BracketParser.GetNumber<fix64>(line) };
        else if (line.StartsWith("offtrackgrip("))
            _stats = _stats with { OffTrackGrip = BracketParser.GetNumber<fix64>(line) };

        else if (line.StartsWith("w("))
        {
            var (cx, (cy, (cz, (rotates, (width, (height, _)))))) = BracketParser.GetNumbers(line, stackalloc int[6]);
            var wheelValues = BracketParser.GetNumbers(line, stackalloc float[8]);
            var camber = wheelValues.Length > 6 ? wheelValues[6] : 0;
            var toe = wheelValues.Length > 7 ? wheelValues[7] : 0;

            if (!float.IsFinite(camber) || !float.IsFinite(toe))
                throw new FormatException("Wheel camber and toe must be finite angles.");
            // NFMM's wheel keys omit the width scale used by the rendered wheel and body.
            if (_legacyDamageWheelCenters is { } wheelCenters && _wheels.Count < wheelCenters.Length)
                wheelCenters[_wheels.Count] = new Vector2(
                    (int)(cx * (float)idiv * (float)scaleX),
                    (int)(cz * (float)idiv * (float)scaleZ)
                );

            _wheels.Add(
                new Rad3dWheelDef(
                    Position: new f64Vector3(
                        cx * idiv * iwid * scaleX,
                        cy * idiv * scaleY,
                        cz * idiv * scaleZ
                    ),
                    Rotates: rotates,
                    Width: width * idiv * iwid,
                    Height: height * idiv,
                    Polys:
                    // physhot custom wheels
                    TryGetTargetWheelMesh(_wheels.Count, out var wheelMesh)
                        ? wheelMesh.GetScaledPolys(
                            wheelWidth: width * (float)idiv * (float)iwid,
                            wheelHeight: height * (float)idiv,
                            flipX: width < 0
                        )
                        // SRC custom wheels
                        : _wheelMeshes.Count > _wheels.Count
                            ? _wheelMeshes[_wheels.Count].Polys.ToArray()
                            : null
                ) { Rims = _rims, Camber = camber, Toe = toe }
            );

            // phy-addons custom wheels

            if (line.EndsWith(")c"))
            {
                _phyAddonsWheelMeshes[_wheels.Count - 1] = [];
            }
        }

        else if (line.StartsWith("rims("))
        {
            _rimDefinitions++;
            var numbers = BracketParser.GetColorNumbers(line, stackalloc int[6]);
            _rims = new Rad3dRimsDef(
                Color: new Color3(
                    (short)numbers[0],
                    (short)numbers[1],
                    (short)numbers[2]
                ),
                Size: numbers[3],
                Depth: numbers[4],
                Shiny: numbers.Length > 5 && numbers[5] != 0
            );
        }

        else if (line.StartsWith("div("))
            idiv = BracketParser.GetNumber<int>(line) / (fix64)10f;
        else if (line.StartsWith("idiv("))
            idiv = BracketParser.GetNumber<int>(line) / (fix64)100f;
        else if (line.StartsWith("iwid("))
            iwid = BracketParser.GetNumber<int>(line) / (fix64)100f;
        else if (line.StartsWith("ScaleX("))
            scaleX = BracketParser.GetNumber<int>(line) / (fix64)100f;
        else if (line.StartsWith("ScaleY("))
            scaleY = BracketParser.GetNumber<int>(line) / (fix64)100f;
        else if (line.StartsWith("ScaleZ("))
            scaleZ = BracketParser.GetNumber<int>(line) / (fix64)100f;

        else if (line.StartsWith("<track>"))
        {
            _boxes.Add(
                new Rad3dBoxDef(
                    Xy: 0,
                    Zy: 0,
                    Radius: new f64Vector3(),
                    Translation: new f64Vector3(),
                    SurfaceType: SurfaceType.Road,
                    Damage: 0,
                    NotWall: false,
                    Color: new Color3()
                )
            );
        }

        // SRC extension
        else if (line.StartsWith("mv("))
        {
            var vec = f64Vector3.FromSpan(BracketParser.GetNumbers(line, stackalloc fix64[3]));
            _meshCollisionVerts.Add(
                new f64Vector3(
                    vec.X * idiv * iwid * scaleX,
                    vec.Y * idiv * scaleY,
                    vec.Z * idiv * scaleZ
                )
            );
        }

        // SRC extension
        else if (line.StartsWith("mtri("))
        {
            var tri = BracketParser.GetNumbers(line, stackalloc ushort[3]);

            foreach (var idx in tri)
            {
                _meshCollisionIndices.Add(idx);
            }
        }

        // SRC extension
        else if (line.StartsWith("hullv("))
        {
            var vec = f64Vector3.FromSpan(BracketParser.GetNumbers(line, stackalloc fix64[3]));
            _hullVerts.Add(
                new f64Vector3(
                    vec.X * idiv * iwid * scaleX,
                    vec.Y * idiv * scaleY,
                    vec.Z * idiv * scaleZ
                )
            );
        }

        // NFMW extension
        else if (line.StartsWith("atp("))
        {
            var (x, (z, _)) = BracketParser.GetNumbers(line, stackalloc fix64[2]);
            _atp.Add(new Vector2((float)x, (float)z));
        }

        // SRC extension
        else if (line.StartsWith("atline("))
        {
            var (direction, (offset, _)) = BracketParser.GetStrings(line, 2);
            var dir = direction switch
            {
                "x" => AttachmentLineDirection.X,
                "z" => AttachmentLineDirection.Z,
                _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "Invalid attachment line direction")
            };
            _atLines.Add(new Rad3dAttachmentLine(dir, fix64.Parse(offset, CultureInfo.InvariantCulture)));
        }

        if (_boxes.Count > 0)
        {
            ref var currentBox = ref _boxes.GetValueRef(^1);

            if (line.StartsWith("c("))
            {
                var color = BracketParser.GetColor(line);
                currentBox = currentBox with { Color = color };
            }
            else if (line.StartsWith("xy("))
                currentBox = currentBox with { Xy = BracketParser.GetNumber<int>(line) };
            else if (line.StartsWith("zy("))
                currentBox = currentBox with { Zy = BracketParser.GetNumber<int>(line) };
            else if (line.StartsWith("radx("))
                currentBox = currentBox with
                {
                    Radius = currentBox.Radius with
                    {
                        X = BracketParser.GetNumber<int>(line) * idiv * iwid * scaleX
                    }
                };
            else if (line.StartsWith("rady("))
                currentBox = currentBox with
                {
                    Radius = currentBox.Radius with
                    {
                        Y = BracketParser.GetNumber<int>(line) * idiv * scaleY
                    }
                };
            else if (line.StartsWith("radz("))
                currentBox = currentBox with
                {
                    Radius = currentBox.Radius with
                    {
                        Z = BracketParser.GetNumber<int>(line) * idiv * scaleZ
                    }
                };
            else if (line.StartsWith("tx("))
                currentBox = currentBox with
                {
                    Translation = currentBox.Translation with
                    {
                        X = BracketParser.GetNumber<int>(line) * idiv * iwid * scaleX
                    }
                };
            else if (line.StartsWith("ty("))
                currentBox = currentBox with
                {
                    Translation = currentBox.Translation with
                    {
                        Y = BracketParser.GetNumber<int>(line) * idiv * scaleY
                    }
                };
            else if (line.StartsWith("tz("))
                currentBox = currentBox with
                {
                    Translation = currentBox.Translation with
                    {
                        Z = BracketParser.GetNumber<int>(line) * idiv * scaleZ
                    }
                };
            else if (line.StartsWith("skid("))
                currentBox = currentBox with { SurfaceType = (SurfaceType)BracketParser.GetNumber<int>(line) };
            else if (line.StartsWith("dam"))
                currentBox = currentBox with { Damage = 3 };
            else if (line.StartsWith("notwall("))
                currentBox = currentBox with { NotWall = true };
            else if (line.StartsWith("gripmul("))
                currentBox = currentBox with { TractionMultiplier = BracketParser.GetNumber<fix64>(line) };
        }

        // SRC custom wheel format

        if (line.StartsWith("<wheel>"))
        {
            _wheelMeshes.Add(new WheelMesh { Polys = _currentPolys = [] });
        }
        // PhyShot custom wheel format
        else if (line.StartsWith("<wheel") && PhyShotWheelDef.Match(new string(line)) is { Success: true } wheelMatch)
        {
            var radius = int.Parse(wheelMatch.Groups["radius"].ValueSpan);
            var depth = int.Parse(wheelMatch.Groups["depth"].ValueSpan);
            _wheelMeshes.Add(
                new WheelMesh
                {
                    Polys = _currentPolys = [],
                    Radius = radius,
                    Depth = depth
                }
            );
            _inPhyshotWheel = true;
            _physhotWheelTargets[_wheelMeshes.Count - 1] = !wheelMatch.Groups["target"].ValueSpan.IsEmpty
                ? wheelMatch.Groups["target"].ValueSpan.ToString().Split(',').Select(int.Parse).ToArray()
                : [-1];
        }

        // SRC custom wheel format
        else if (line.StartsWith("</wheel>"))
        {
            _currentPolys = _mainCarPolys;
            _inPhyshotWheel = false;
        }

        else if (line.StartsWith("<p>") || line.StartsWith("[p]"))
        {
            _currentPoly = new Rad3dPoly(new Color3(), null, PolyType.Flat, LineType.Flat, 0.0f, []);
            _hasPolyColor = false;
            _inPoly = true;
            _noOutline = false;
            _stoneShade = PolyShade.Stone;
            _phyAddonsWheelId = null;
        }

        if (_inPoly)
        {
            if (line.StartsWith("gr("))
                _stoneShade = line switch
                {
                    _ when line.StartsWith("gr(-4)") => PolyShade.Gr4,
                    _ when line.StartsWith("gr(-5)") => PolyShade.Gr5,
                    _ when line.StartsWith("gr(-6)") => PolyShade.Gr6,
                    _ when line.StartsWith("gr(-7)") => PolyShade.StoneTwoSided,
                    _ when line.StartsWith("gr(-8)") => PolyShade.Marking,
                    _ when line.StartsWith("gr(-9)") => PolyShade.Gr9,
                    _ when line.StartsWith("gr(-11)") => PolyShade.Gr11,
                    _ when line.StartsWith("gr(-14)") => PolyShade.Marking,
                    _ when line.StartsWith("gr(-15)") => PolyShade.Marking,
                    _ => _stoneShade
                };

            if (line.StartsWith("c(g)")) // SRC extension
            {
                _hasPolyColor = true;
                _currentPoly = _currentPoly with { PolyType = PolyType.CGround };
            }
            else if (line.StartsWith("c("))
            {
                _hasPolyColor = true;
                var color = BracketParser.GetColor(line);
                _currentPoly = _currentPoly with
                {
                    Color = color,
                    ColNum = _colors.TryGetValue(color, out var colNum) ? colNum : null
                };
                _lastExplicitPolyColor = (_currentPoly.Color, _currentPoly.ColNum);
            }

            else if (line.StartsWith("phyangulation"))
                _currentPoly = _currentPoly with
                {
                    TriangulationAlgorithm = PolygonTriangulator.TriangulationAlgorithm.Phyrexian
                };
            else if (line.StartsWith("libtess"))
                _currentPoly = _currentPoly with { TriangulationAlgorithm = PolygonTriangulator.TriangulationAlgorithm.Libtess };
            else if (line.StartsWith("glass"))
                _currentPoly = _currentPoly with { PolyType = PolyType.Glass };
            else if (line.StartsWith("shiny"))
            {
                var strength = 1f;
                var brightness = 1f;

                if (line.Length > 5 && line[5] == '(')
                {
                    var values = BracketParser.GetNumbers(line, stackalloc float[2]);
                    if (values.Length > 0)
                        strength = Math.Clamp(values[0], 0f, 4f);
                    if (values.Length > 1)
                        brightness = Math.Clamp(values[1], 0f, 4f);
                }

                _currentPoly = _currentPoly with
                {
                    Shiny = true,
                    ShinyStrength = strength,
                    ShinyBrightness = brightness
                };
            }
            // confusing: NFMM allows you to have a polygon be BOTH glass and light, which doesn't make any sense in NFMW. so we just ignore the light part if it's non flat.
            else if (line.StartsWith("lightBrake") && _currentPoly.PolyType == PolyType.Flat)
                _currentPoly = _currentPoly with { PolyType = PolyType.BrakeLight };
            else if (line.StartsWith("lightB") && _currentPoly.PolyType == PolyType.Flat)
                _currentPoly = _currentPoly with { PolyType = PolyType.Light };
            else if (line.StartsWith("lightR") && _currentPoly.PolyType == PolyType.Flat)
                _currentPoly = _currentPoly with { PolyType = PolyType.ReverseLight };
            else if (line.StartsWith("light") && _currentPoly.PolyType == PolyType.Flat)
                _currentPoly = _currentPoly with { PolyType = PolyType.Light };
            else if (line.StartsWith("gr(-10)"))
                _currentPoly = _currentPoly with { LineType = LineType.BrightColored };
            else if (line.StartsWith("gr(-18)"))
                _currentPoly = _currentPoly with { LineType = LineType.Charged };
            else if (line.StartsWith("gr(-13)"))
                _currentPoly = _currentPoly with { PolyType = PolyType.Finish };
            // SRC extension
            else if (line.StartsWith("proad"))
                _currentPoly = _currentPoly with { LineType = LineType.Colored };
            // NFMW extension
            else if (line.StartsWith("decal"))
            {
                // Parse decal with optional value: decal or decal(value)
                float decalValue = -1.0f; // default (no offset)

                if (line.Length > 5 && line[5] == '(')
                {
                    decalValue = BracketParser.GetNumber<float>(line);
                }

                _currentPoly = _currentPoly with { DecalOffset = decalValue };
            }
            else if (line.StartsWith("p("))
            {
                var position = Int3.FromSpan(BracketParser.GetNumbers(line, stackalloc int[3]));

                if (!_inPhyshotWheel) // PhyShot custom wheels do NOT use the div/scale values
                {
                    var transformedPoint = new Vector3(
                        position.X * (float)idiv * (float)iwid * (float)scaleX,
                        position.Y * (float)idiv * (float)scaleY,
                        position.Z * (float)idiv * (float)scaleZ
                    );
                    _points.Add(transformedPoint);
                }
                else
                {
                    var transformedPoint = new Vector3(
                        position.X,
                        position.Y,
                        position.Z
                    );
                    _points.Add(transformedPoint);
                }
            }
            else if (line.StartsWith("tri("))
            {
                var tri = BracketParser.GetNumbers(line, stackalloc uint[3]);
                _tris.AddRange(tri);
            }

            else if (line.StartsWith("noOutline"))
                _noOutline = true;

            else if (line.StartsWith("detail"))
                _currentPoly = _currentPoly with { Detail = true };

            else if (line.StartsWith("blink"))
            {
                var on = 1f;
                var off = 1f;
                var phase = 0f;
                var on2 = 0f;
                var off2 = 0f;

                if (line.Length != 5)
                {
                    if (line[5] != '(')
                        throw new FormatException("blink expects on and off durations in seconds");

                    var values = BracketParser.GetNumbers(line, stackalloc float[6]);

                    if (values.Length is < 2 or > 5)
                        throw new FormatException("blink expects on, off, optional second on/off and optional phase");

                    on = values[0];
                    off = values[1];

                    if (values.Length == 3)
                        phase = values[2];
                    else if (values.Length >= 4)
                    {
                        on2 = values[2];
                        off2 = values[3];
                        if (values.Length == 5)
                            phase = values[4];
                    }
                }

                if (!float.IsFinite(on) || on <= 0f)
                    throw new FormatException("blink on duration must be a positive number of seconds");
                if (!float.IsFinite(off) || off <= 0f)
                    throw new FormatException("blink off duration must be a positive number of seconds");
                if (!float.IsFinite(on2) || on2 < 0f)
                    throw new FormatException("blink second on duration must be a non-negative number of seconds");
                if (!float.IsFinite(off2) || off2 < 0f)
                    throw new FormatException("blink second off duration must be a non-negative number of seconds");
                if ((on2 > 0f) != (off2 > 0f))
                    throw new FormatException("blink second pulse needs both on and off durations");
                if (!float.IsFinite(phase) || phase < 0f)
                    throw new FormatException("blink phase must be a non-negative number of seconds");

                _currentPoly = _currentPoly with
                {
                    BlinkOn = on,
                    BlinkOff = off,
                    BlinkPhase = phase,
                    BlinkOn2 = on2,
                    BlinkOff2 = off2
                };
            }

            else if (line.StartsWith("wheel(")) // Phy-addons extension
            {
                _phyAddonsWheelId = BracketParser.GetNumber<int>(line);
            }
            else if (line.StartsWith("wheel")) // Phy-addons extension
            {
                _phyAddonsWheelId = -1;
            }

            else if (line.StartsWith("</p>") || line.StartsWith("[/p]"))
            {
                _inPoly = false;

                if (!_hasPolyColor)
                {
                    _currentPoly = _currentPoly with
                    {
                        Color = _lastExplicitPolyColor.Color,
                        ColNum = _lastExplicitPolyColor.ColNum
                    };
                }

                _currentPoly = _currentPoly.WithPoints(_points.ToArray(), _tris.Count > 0 ? _tris.ToImmutableArray() : null) with
                {
                    Shade = _stonecold && !_newstone && !_noOutline ? _stoneShade : PolyShade.Plain
                };
                _points.Clear();
                _tris.Clear();

                if (_stonecold || _noOutline)
                {
                    if (_currentPoly.LineType == LineType.Flat)
                    {
                        _currentPoly = _road ? _currentPoly with { LineType = LineType.Colored } : _currentPoly with
                        {
                            LineType = null
                        };
                    }
                }

                if (_phyAddonsWheelId is { } wheelId)
                {
                    if (wheelId != -1 && _phyAddonsWheelMeshes[wheelId] is { } list)
                    {
                        list.Add(_currentPoly);
                        // this wheel has its own side-specific mesh — it does NOT need X-axis mirroring
                        _wheelsWithSpecificPolys.Add(wheelId);
                    }
                    else
                    {
                        // generic wheel mesh: add to all wheels EXCEPT those that have their own specific meshes

                        for (var wi = 0; wi < _phyAddonsWheelMeshes.Count; wi++)
                        {
                            if (!_wheelsWithSpecificPolys.Contains(wi) && _phyAddonsWheelMeshes[wi] is { } sharedList)
                            {
                                sharedList.Add(_currentPoly);
                            }
                        }
                    }
                }
                else
                {
                    _currentPolys.Add(_currentPoly);
                }
            }
        }
    }

    private bool TryGetTargetWheelMesh(int wheelIndex, [NotNullWhen(true)] out WheelMesh? wheelMesh)
    {
        for (var i = 0; i < _physhotWheelTargets.Count; i++)
        {
            var targets = _physhotWheelTargets[i];

            if (targets.Contains(-1) || targets.Contains(wheelIndex))
            {
                wheelMesh = _wheelMeshes[i];

                return true;
            }
        }

        wheelMesh = null;

        return false;
    }
}
