using System.Collections.Immutable;
using HoleyDiver;
using TightPack;
using TightPack.Formatters;

namespace NFMWorldLibrary.Rad;

// Hand-written so a polygon without blink data keeps the original 14-member layout, and with it the
// bytes and hashes of every existing model package. Older payloads (14 members) still deserialize.
#nullable disable
public readonly partial record struct Rad3dPoly : ITightPackable<Rad3dPoly>
{
    private static readonly TightPackFormatter<int?> NullableIntFormatter = new NullableFormatter<int>();
    private static readonly TightPackFormatter<LineType?> NullableLineTypeFormatter = new NullableFormatter<LineType>();
    private static readonly TightPackFormatter<Vector3[]> PointsFormatter = new ArrayFormatter<Vector3>();
    private static readonly TightPackFormatter<ImmutableArray<uint>> TrianglesFormatter =
        new ImmutableArrayFormatter<uint>();

    private static readonly TightPackFormatter<Vector3> CentroidFormatter = new Vector3Formatter();
    private static readonly TightPackFormatter<Vector3> NormalFormatter = new Vector3Formatter();

    static Rad3dPoly()
    {
        TightPackFormatterProvider.Register(new TightPackableFormatter<Rad3dPoly>());
        TightPackFormatterProvider.Register(NullableIntFormatter);
        TightPackFormatterProvider.Register(NullableLineTypeFormatter);
        TightPackFormatterProvider.Register(PointsFormatter);
        TightPackFormatterProvider.Register(TrianglesFormatter);
        TightPackFormatterProvider.Register(CentroidFormatter);
        TightPackFormatterProvider.Register(NormalFormatter);
        TightPackFormatterProvider.Register(new EnumFormatter<LineType>());
    }

    private bool HasBlinkData =>
        BitConverter.SingleToInt32Bits(BlinkOn) != 0
        || BitConverter.SingleToInt32Bits(BlinkOff) != 0
        || BitConverter.SingleToInt32Bits(BlinkPhase) != 0
        || BitConverter.SingleToInt32Bits(BlinkOn2) != 0
        || BitConverter.SingleToInt32Bits(BlinkOff2) != 0;

    static void ITightPackable<Rad3dPoly>.Serialize<TBufferWriter>(
        ref TightPackWriter<TBufferWriter> writer,
        in Rad3dPoly value
    )
    {
        var hasBlink = value.HasBlinkData;
        writer.WriteObjectHeader(hasBlink ? (byte)19 : (byte)14);

        var scratch = TightPackScratch.Rent();

        try
        {
            var sw = new TightPackWriter<TightPackBufferWriter>(ref scratch, writer.State, writer.Depth);
            var color = value.Color;
            sw.WritePackable(in color);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var colNum = value.ColNum;
            sw.WriteValueWithFormatter(NullableIntFormatter, in colNum);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var polyType = value.PolyType;
            sw.WriteEnum(polyType);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var lineType = value.LineType;
            sw.WriteValueWithFormatter(NullableLineTypeFormatter, in lineType);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var decalOffset = value.DecalOffset;
            sw.WriteSingle(decalOffset);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var points = value.Points;
            sw.WriteValueWithFormatter(PointsFormatter, in points);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var triangles = value.Triangles;
            sw.WriteValueWithFormatter(TrianglesFormatter, in triangles);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var centroid = value.Centroid;
            sw.WriteValueWithFormatter(CentroidFormatter, in centroid);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var normal = value.Normal;
            sw.WriteValueWithFormatter(NormalFormatter, in normal);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var triangulationVersion = value.TriangulationVersion;
            sw.WriteInt32(triangulationVersion);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var triangulationAlgorithm = value.TriangulationAlgorithm;
            sw.WriteEnum(triangulationAlgorithm);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var shiny = value.Shiny;
            sw.WriteBoolean(shiny);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var shinyStrength = value.ShinyStrength;
            sw.WriteSingle(shinyStrength);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            var shinyBrightness = value.ShinyBrightness;
            sw.WriteSingle(shinyBrightness);
            sw.Flush();
            TightPackScratch.Commit(ref writer, scratch);

            if (hasBlink)
            {
                var blinkOn = value.BlinkOn;
                sw.WriteSingle(blinkOn);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var blinkOff = value.BlinkOff;
                sw.WriteSingle(blinkOff);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var blinkPhase = value.BlinkPhase;
                sw.WriteSingle(blinkPhase);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var blinkOn2 = value.BlinkOn2;
                sw.WriteSingle(blinkOn2);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);

                var blinkOff2 = value.BlinkOff2;
                sw.WriteSingle(blinkOff2);
                sw.Flush();
                TightPackScratch.Commit(ref writer, scratch);
            }
        }
        finally
        {
            TightPackScratch.Return(scratch);
        }
    }

    static void ITightPackable<Rad3dPoly>.Deserialize(ref TightPackReader reader, ref Rad3dPoly value)
    {
        if (!reader.TryReadObjectHeader(out byte header))
        {
            value = default;

            return;
        }

        Color3 m0 = default;
        int? m1 = default;
        PolyType m2 = default;
        LineType? m3 = default;
        float m4 = default;
        Vector3[] m5 = default;
        ImmutableArray<uint> m6 = default;
        Vector3 m7 = default;
        Vector3 m8 = default;
        int m9 = default;
        PolygonTriangulator.TriangulationAlgorithm m10 = default;
        bool m11 = default;
        float m12 = default;
        float m13 = default;
        float m14 = default;
        float m15 = default;
        float m16 = default;
        float m17 = default;
        float m18 = default;

        for (var i = 0; i < header; i++)
        {
            var length = (int)reader.ReadVarUInt32();

            if (length == 0)
                continue;

            var start = reader.Consumed;

            switch (i)
            {
                case 0:
                    reader.ReadPackable(ref m0);

                    break;
                case 1:
                    reader.ReadValueWithFormatter(NullableIntFormatter, ref m1);

                    break;
                case 2:
                    m2 = reader.ReadEnum<PolyType>();

                    break;
                case 3:
                    reader.ReadValueWithFormatter(NullableLineTypeFormatter, ref m3);

                    break;
                case 4:
                    m4 = reader.ReadSingle();

                    break;
                case 5:
                    reader.ReadValueWithFormatter(PointsFormatter, ref m5);

                    break;
                case 6:
                    reader.ReadValueWithFormatter(TrianglesFormatter, ref m6);

                    break;
                case 7:
                    reader.ReadValueWithFormatter(CentroidFormatter, ref m7);

                    break;
                case 8:
                    reader.ReadValueWithFormatter(NormalFormatter, ref m8);

                    break;
                case 9:
                    m9 = reader.ReadInt32();

                    break;
                case 10:
                    m10 = reader.ReadEnum<PolygonTriangulator.TriangulationAlgorithm>();

                    break;
                case 11:
                    m11 = reader.ReadBoolean();

                    break;
                case 12:
                    m12 = reader.ReadSingle();

                    break;
                case 13:
                    m13 = reader.ReadSingle();

                    break;
                case 14:
                    m14 = reader.ReadSingle();

                    break;
                case 15:
                    m15 = reader.ReadSingle();

                    break;
                case 16:
                    m16 = reader.ReadSingle();

                    break;
                case 17:
                    m17 = reader.ReadSingle();

                    break;
                case 18:
                    m18 = reader.ReadSingle();

                    break;
            }

            var used = reader.Consumed - start;
            if (used > length)
                TightPackSerializationException.ThrowOverrun(length, used, reader.Remaining);
            reader.Skip(length - used);
        }

        value = new Rad3dPoly
        {
            Color = m0,
            ColNum = m1,
            PolyType = m2,
            LineType = m3,
            DecalOffset = m4,
            Points = m5,
            Triangles = m6,
            Centroid = m7,
            Normal = m8,
            TriangulationVersion = m9,
            TriangulationAlgorithm = m10,
            Shiny = m11,
            ShinyStrength = m12,
            ShinyBrightness = m13,
            BlinkOn = m14,
            BlinkOff = m15,
            BlinkPhase = m16,
            BlinkOn2 = m17,
            BlinkOff2 = m18,
        };
    }
}
