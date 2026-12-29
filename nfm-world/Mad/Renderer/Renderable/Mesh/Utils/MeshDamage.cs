using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using Random = NFMWorldLibrary.Util.Random;

namespace NFMWorld;

public static class MeshDamage
{
    // Kept close to the original 100/20 (100/15 for roof) scale; the clamp only stops extreme
    // impacts from turning a panel inside out.
    private const float BreakThreshold = NFMWorldLibrary.Files.RaceReplayRecorder.VisibleDamage;
    private const float BreakScaleXz = 19.0f;
    private const float BreakScaleY = 14.0f;
    private const float MaxBreak = 24.0f;
    private const float DefaultMsquash = 7.0f;
    private const float HitFalloffMin = 0.10f;
    private const float HitFalloffMax = 1.25f;

    /// <summary>
    /// Radius the visual dent can reach. `Clrad` is a collision stat and can cover the whole car on
    /// custom models, which turned every hit into a model-wide shear. Cap it to the car's own size.
    /// </summary>
    private static float VisualRadius(CarStats stat, CarVisual visual)
    {
        if (stat.Clrad <= 0)
            return 0f;

        var fromClrad = MathF.Sqrt(stat.Clrad);
        var fromModel = visual.Mesh.MaxRadius > 0 ? visual.Mesh.MaxRadius * 0.35f : float.MaxValue;

        return MathF.Min(fromClrad, fromModel);
    }

    /// <summary>Strongest at the contacting wheel, fading toward the edge of the visual damage radius.</summary>
    private static float HitStrength(float distanceSquared, float radiusSquared)
    {
        if (radiusSquared <= 0f)
            return 1f;

        var normalized = Math.Clamp(distanceSquared / radiusSquared, 0f, 1f);
        var falloff = 1f - normalized * normalized;

        return HitFalloffMin + (HitFalloffMax - HitFalloffMin) * falloff;
    }

    public static void NewCar(BackendCar car, CarVisual visual)
    {
        visual.Mesh.Polys = visual.Mesh.OriginalPolys.Select(static poly => poly.SafeClone()).ToArray();
        visual.Bfase = new float[visual.Mesh.Polys.Length];
        visual.GlassDamage.ResetAfterRepair();
        visual.Mesh.RebuildMesh();
    }

    public static void DamageX(
        CarStats stat,
        BackendCar car,
        CarVisual visual,
        int wheelIdx,
        float damageFactor
    )
    {
        var wheel = car.CollisionWheels[wheelIdx];

        damageFactor *= (float)stat.Dammult;

        if (Math.Abs(damageFactor) > BreakThreshold)
        {
            if (damageFactor > BreakThreshold)
            {
                damageFactor -= BreakThreshold;
            }

            if (damageFactor < -BreakThreshold)
            {
                damageFactor += BreakThreshold;
            }

            var visualRadius = VisualRadius(stat, visual);
            var radiusSquared = visualRadius * visualRadius;
            var maxStep = MathF.Min(MaxBreak, MathF.Max(2f, visualRadius * 0.2f));

            for (var i = 0; i < visual.Mesh.Polys.Length; i++)
            {
                var breakFactor = 0.0f;

                for (var j = 0; j < visual.Mesh.Polys[i].Points.Length; j++)
                {
                    var distanceSquared = UMath.Py(
                        (float)wheel.Position.X,
                        visual.Mesh.Polys[i].Points[j].X, // x
                        (float)wheel.Position.Z,
                        visual.Mesh.Polys[i].Points[j].Z // z
                    );

                    if (distanceSquared < radiusSquared)
                    {
                        var strength = HitStrength(distanceSquared, radiusSquared);
                        breakFactor = Math.Clamp(
                            damageFactor / BreakScaleXz * (0.75f + Random.Single() * 0.5f) * strength,
                            -maxStep,
                            maxStep
                        );
                        visual.Mesh.Polys[i].Points[j].Z -= (breakFactor
                                                             * UMath.SinUnsafe((float)visual.Rotation.Xz.Degrees)
                                                             * UMath.CosUnsafe((float)visual.Rotation.Zy.Degrees)); // z
                        visual.Mesh.Polys[i].Points[j].X += (breakFactor
                                                             * UMath.CosUnsafe((float)visual.Rotation.Xz.Degrees)
                                                             * UMath.CosUnsafe((float)visual.Rotation.Xy.Degrees)); // x
                    }
                }

                if (breakFactor != 0.0)
                {
                    if (Math.Abs(breakFactor) >= 1.0F)
                    {
                        visual.Chip(i, breakFactor);
                    }

                    if (visual.Mesh.Polys[i].PolyType != PolyType.Glass)
                    {
                        visual.Mesh.Polys[i].Color.ToHSB(out var hue, out var saturation, out var brightness);

                        if (visual.Bfase[i] > 20 && saturation > 0.25)
                        {
                            saturation = 0.25f;
                        }

                        if (visual.Bfase[i] > 25 && brightness > 0.7)
                        {
                            brightness = 0.7f;
                        }

                        if (visual.Bfase[i] > 30 && saturation > 0.15)
                        {
                            saturation = 0.15f;
                        }

                        if (visual.Bfase[i] > 35 && brightness > 0.6)
                        {
                            brightness = 0.6f;
                        }

                        if (visual.Bfase[i] > 40)
                        {
                            hue = 0.075f;
                        }

                        if (visual.Bfase[i] > 50 && brightness > 0.5)
                        {
                            brightness = 0.5f;
                        }

                        if (visual.Bfase[i] > 60)
                        {
                            hue = 0.05f;
                        }

                        visual.Bfase[i] += Math.Abs(breakFactor);
                        visual.Mesh.Polys[i] = visual.Mesh.Polys[i] with { Color = Color3.FromHSB(hue, saturation, brightness) };
                    }
                }
            }

            visual.Mesh.RebuildMesh();
        }
    }

    public static void DamageY(
        CarStats stat,
        BackendCar car,
        CarVisual visual,
        int wheelIdx,
        float damageFactor,
        bool mtouch,
        ref int nbsq,
        ref int squash
    )
    {
        var wheel = car.CollisionWheels[wheelIdx];

        damageFactor *= (float)stat.Dammult;

        if (Math.Abs(damageFactor) > BreakThreshold)
        {
            if (damageFactor > BreakThreshold)
            {
                damageFactor -= BreakThreshold;
            }

            if (damageFactor < -BreakThreshold)
            {
                damageFactor += BreakThreshold;
            }

            var flipZy = 0;
            var flipXy = 0;
            var zy = visual.Rotation.Zy.Degrees;
            var xy = visual.Rotation.Xy.Degrees;

            for ( /**/; zy < 360; zy += 360)
            {
            }

            for ( /**/; zy > 360; zy -= 360)
            {
            }

            if (zy < 210 && zy > 150)
            {
                flipZy = -1;
            }

            if (zy > 330 || zy < 30)
            {
                flipZy = 1;
            }

            for ( /**/; xy < 360; xy += 360)
            {
            }

            for ( /**/; xy > 360; xy -= 360)
            {
            }

            if (xy < 210 && xy > 150)
            {
                flipXy = -1;
            }

            if (xy > 330 || xy < 30)
            {
                flipXy = 1;
            }

            var visualRadius = VisualRadius(stat, visual);
            var radiusSquared = visualRadius * visualRadius;
            var maxStep = MathF.Min(MaxBreak, MathF.Max(2f, visualRadius * 0.2f));

            if (flipXy * flipZy == 0 || mtouch)
            {
                for (var i = 0; i < visual.Mesh.Polys.Length; i++)
                {
                    var breakFactor = 0.0f;

                    for (var j = 0; j < visual.Mesh.Polys[i].Points.Length; j++)
                    {
                        var distanceSquared = UMath.Py(
                            (float)wheel.Position.X,
                            visual.Mesh.Polys[i].Points[j].X, // x
                            (float)wheel.Position.Z,
                            visual.Mesh.Polys[i].Points[j].Z // z
                        );

                        if (distanceSquared < radiusSquared)
                        {
                            var strength = HitStrength(distanceSquared, radiusSquared);
                            breakFactor = Math.Clamp(
                                damageFactor / BreakScaleXz * (0.75f + Random.Single() * 0.5f) * strength,
                                -maxStep,
                                maxStep
                            );
                            visual.Mesh.Polys[i].Points[j].Z += breakFactor * UMath.SinUnsafe((float)zy); // z
                            visual.Mesh.Polys[i].Points[j].X -= breakFactor * UMath.SinUnsafe((float)xy); // x
                        }
                    }

                    if (breakFactor != 0.0F)
                    {
                        if (Math.Abs(breakFactor) >= 1.0F)
                        {
                            visual.Chip(i, breakFactor);
                        }

                        if (visual.Mesh.Polys[i].PolyType != PolyType.Glass)
                        {
                            visual.Mesh.Polys[i].Color.ToHSB(out var hue, out var saturation, out var brightness);

                            if (visual.Bfase[i] > 20 && saturation > 0.25)
                            {
                                saturation = 0.25f;
                            }

                            if (visual.Bfase[i] > 25 && brightness > 0.7)
                            {
                                brightness = 0.7f;
                            }

                            if (visual.Bfase[i] > 30 && saturation > 0.15)
                            {
                                saturation = 0.15f;
                            }

                            if (visual.Bfase[i] > 35 && brightness > 0.6)
                            {
                                brightness = 0.6f;
                            }

                            if (visual.Bfase[i] > 40)
                            {
                                hue = 0.075f;
                            }

                            if (visual.Bfase[i] > 50 && brightness > 0.5)
                            {
                                brightness = 0.5f;
                            }

                            if (visual.Bfase[i] > 60)
                            {
                                hue = 0.05f;
                            }

                            visual.Bfase[i] += Math.Abs(breakFactor);
                            visual.Mesh.Polys[i] = visual.Mesh.Polys[i] with
                            {
                                Color = Color3.FromHSB(hue, saturation, brightness)
                            };
                        }
                    }
                }
            }

            // Matches Regy: RoofDamage accumulates when exactly one axis is flipped, i.e. the car is
            // on its roof. The old == 1 test ran this branch on a normal upright landing.
            if (flipXy * flipZy == -1)
            {
                if (nbsq > 0)
                {
                    var totalDmg = 0f;
                    var damagedPts = 1;
                    var msquash = stat.Msquash == int.MinValue
                        ? DefaultMsquash
                        : Math.Max(0f, (float)stat.Msquash);
                    var budget = MathF.Max(0f, msquash - squash);

                    for (var i = 0; i < visual.Mesh.Polys.Length; i++)
                    {
                        var polyDmg = 0.0f;
                        var moved = false;

                        for (var j = 0; j < visual.Mesh.Polys[i].Points.Length; j++)
                        {
                            var point = visual.Mesh.Polys[i].Points[j];
                            var distanceSquared = UMath.Py(
                                (float)wheel.Position.X,
                                point.X,
                                (float)wheel.Position.Z,
                                point.Z
                            );

                            if (distanceSquared >= radiusSquared)
                                continue;

                            var strength = HitStrength(distanceSquared, radiusSquared);
                            var dmg = Math.Clamp(
                                damageFactor / BreakScaleY * (0.75f + Random.Single() * 0.5f) * strength,
                                -budget,
                                budget
                            );

                            if ((
                                    Math.Abs(point.Y /* y */ - stat.Flipy - squash) < msquash * 3f
                                    || point.Y /* y */ < stat.Flipy + squash
                                )
                                && squash < msquash)
                            {
                                visual.Mesh.Polys[i].Points[j].Y /* y */ += dmg;
                                totalDmg += dmg;
                                damagedPts++;
                                polyDmg = dmg;
                                moved = true;
                            }
                        }

                        if (!moved)
                            continue;

                        visual.Bfase[i] += Math.Abs(polyDmg);

                        if (Math.Abs(polyDmg) >= 1.0)
                        {
                            visual.Chip(i, polyDmg);
                        }
                    }

                    squash += (int)(totalDmg / damagedPts);
                    nbsq = 0;
                }
                else
                {
                    nbsq++;
                }
            }

            visual.Mesh.RebuildMesh();
        }
    }

    public static void DamageZ(
        CarStats stat,
        BackendCar car,
        CarVisual visual,
        int wheelIdx,
        float damageFactor
    )
    {
        var wheel = car.CollisionWheels[wheelIdx];

        damageFactor *= (float)stat.Dammult;

        if (Math.Abs(damageFactor) > BreakThreshold)
        {
            if (damageFactor > BreakThreshold)
            {
                damageFactor -= BreakThreshold;
            }

            if (damageFactor < -BreakThreshold)
            {
                damageFactor += BreakThreshold;
            }

            var visualRadius = VisualRadius(stat, visual);
            var radiusSquared = visualRadius * visualRadius;
            var maxStep = MathF.Min(MaxBreak, MathF.Max(2f, visualRadius * 0.2f));

            for (var i = 0; i < visual.Mesh.Polys.Length; i++)
            {
                var breakFactor = 0.0f;

                for (var j = 0; j < visual.Mesh.Polys[i].Points.Length; j++)
                {
                    var distanceSquared = UMath.Py(
                        (float)wheel.Position.X,
                        visual.Mesh.Polys[i].Points[j].X, // x
                        (float)wheel.Position.Z,
                        visual.Mesh.Polys[i].Points[j].Z // z
                    );

                    if (distanceSquared < radiusSquared)
                    {
                        var strength = HitStrength(distanceSquared, radiusSquared);
                        breakFactor = Math.Clamp(
                            damageFactor / BreakScaleXz * (0.75f + Random.Single() * 0.5f) * strength,
                            -maxStep,
                            maxStep
                        );
                        visual.Mesh.Polys[i].Points[j].Z += breakFactor
                                                            * UMath.CosUnsafe((float)visual.Rotation.Xz.Degrees)
                                                            * UMath.CosUnsafe((float)visual.Rotation.Zy.Degrees); // z
                        visual.Mesh.Polys[i].Points[j].X += breakFactor
                                                            * UMath.SinUnsafe((float)visual.Rotation.Xz.Degrees)
                                                            * UMath.CosUnsafe((float)visual.Rotation.Xy.Degrees); // x
                    }
                }

                if (breakFactor != 0.0F)
                {
                    if (Math.Abs(breakFactor) >= 1.0F)
                    {
                        visual.Chip(i, breakFactor);
                    }

                    if (visual.Mesh.Polys[i].PolyType != PolyType.Glass)
                    {
                        visual.Mesh.Polys[i].Color.ToHSB(out var hue, out var saturation, out var brightness);

                        if (visual.Bfase[i] > 20 && saturation > 0.25)
                        {
                            saturation = 0.25f;
                        }

                        if (visual.Bfase[i] > 25 && brightness > 0.7f)
                        {
                            brightness = 0.7f;
                        }

                        if (visual.Bfase[i] > 30 && saturation > 0.15f)
                        {
                            saturation = 0.15f;
                        }

                        if (visual.Bfase[i] > 35 && brightness > 0.6f)
                        {
                            brightness = 0.6f;
                        }

                        if (visual.Bfase[i] > 40)
                        {
                            hue = 0.075f;
                        }

                        if (visual.Bfase[i] > 50 && brightness > 0.5f)
                        {
                            brightness = 0.5f;
                        }

                        if (visual.Bfase[i] > 60)
                        {
                            hue = 0.05f;
                        }

                        visual.Bfase[i] += Math.Abs(breakFactor);
                        visual.Mesh.Polys[i] = visual.Mesh.Polys[i] with { Color = Color3.FromHSB(hue, saturation, brightness) };
                    }
                }
            }

            visual.Mesh.RebuildMesh();
        }
    }
}
