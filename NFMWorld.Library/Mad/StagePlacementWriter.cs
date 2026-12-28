using System.Globalization;

namespace NFMWorldLibrary;

public sealed class StagePlacementWriter(TextWriter writer, bool swapYAndRotation, bool reverseCheckpointY)
{
    private int _modelOffset = 10;

    public void SetModelOffset(int offset)
    {
        if (_modelOffset == offset)
            return;

        writer.WriteLine($"modeloffset({offset})");
        _modelOffset = offset;
    }

    public void Write(PiecePlacement piece, string? modelId = null)
    {
        int x = (int)piece.Position.X;
        int z = (int)piece.Position.Z;

        if (piece.Type == PiecePlacementType.Pile)
        {
            writer.WriteLine($"pile({piece.PileSeed},{piece.PileWidth},{piece.PileHeight},{x},{z})");

            return;
        }

        var source = piece.TextSource;
        var id = modelId ?? piece.Object.FileName;

        if (source is { NumericId: { } numericId })
        {
            SetModelOffset(source.Value.ModelOffset);
            id = numericId;
        }

        var suffix = source is { } original && original.Type == piece.Type ? original.Suffix : "";

        if (piece.Type == PiecePlacementType.CollisionObject)
            suffix = WriteAiSuffix(
                suffix,
                source is { Type: PiecePlacementType.CollisionObject } ? source.Value.OriginalAiTag : null,
                piece.NodeKind
            );
        else if (piece.Type == PiecePlacementType.FixHoop)
        {
            var wasSpecial = suffix.AsSpan(0, TagLength(suffix)).SequenceEqual("s");
            if (wasSpecial != piece.IsSpecial)
                suffix = ReplaceTag(suffix, wasSpecial, piece.IsSpecial ? "s" : null);
        }

        if (piece.Object.DetailHidden)
            suffix += StageLoader.NoDetailTag;
        if (piece.Object.StagePaint is { } paint)
            suffix += " @paint=" + paint;

        int yaw = (int)piece.Rotation.Xz.Degrees;
        double height = (double)piece.Position.Y;
        var coordinates = $"{id},{x},{z}";
        var trigger = piece.CustomTriggerBounds is { } bounds
            ? FormattableString.Invariant($",{bounds.Width:R},{bounds.Height:R},{bounds.Depth:R},{bounds.OffsetX:R},{bounds.OffsetY:R},{bounds.OffsetZ:R}")
            : "";

        if (piece.Type == PiecePlacementType.CollisionObject)
        {
            float roll = (float)piece.Rotation.Xy.Degrees;
            float pitch = (float)piece.Rotation.Zy.Degrees;

            if (piece.LegacyModel && piece.NodeKind is null && piece.Scale == 1)
            {
                writer
                    .WriteLine(
                        $"model({id},{x},{World.Ground - (int)Math.Round(height)},{z},{(int)roll},{yaw},{(int)pitch}){suffix}"
                    );

                return;
            }

            if (pitch != 0 || roll != 0 || piece.Scale != 1)
                trigger = FormattableString.Invariant($",{pitch:R},{roll:R},{piece.Scale:R}");
        }

        if (piece.Type == PiecePlacementType.FixHoop)
        {
            writer.WriteLine($"fix({coordinates},{(int)height},{yaw}{trigger}){suffix}");

            return;
        }

        bool isCheckpoint = piece.Type == PiecePlacementType.CheckPoint;
        var directive = isCheckpoint ? "chk" : "set";

        if (source is { FloatHeight: true } || Math.Abs(height - Math.Round(height)) > 0.0005)
        {
            var absoluteHeight = ((float)height).ToString("R", CultureInfo.InvariantCulture);
            writer.WriteLine($"f{directive}({coordinates},{absoluteHeight},{yaw}{trigger}){suffix}");

            return;
        }

        bool isAir = isCheckpoint && piece.Object.FileName == "nfmm/aircheckpoint";
        int yDirection = isCheckpoint && (isAir || reverseCheckpointY) ? 1 : -1;
        int y = (int)Math.Round(height);

        if (swapYAndRotation)
        {
            int fileY = isCheckpoint ? -y * yDirection : y;
            writer.WriteLine($"{directive}({coordinates},{fileY},{yaw}{trigger}){suffix}");
        }
        else if (y == World.Ground && trigger.Length == 0)
        {
            writer.WriteLine($"{directive}({coordinates},{yaw}){suffix}");
        }
        else
        {
            int fileY = (y - (isAir ? 0 : World.Ground)) * yDirection;
            writer.WriteLine($"{directive}({coordinates},{yaw},{fileY}{trigger}){suffix}");
        }
    }

    private static string WriteAiSuffix(string suffix, AiNodeKind? original, AiNodeKind? kind)
    {
        if (original == kind)
            return suffix;

        var tag = kind switch
        {
            null => null,
            AiNodeKind.Road => "p",
            AiNodeKind.Turn => "pt",
            AiNodeKind.Ramp => "pr",
            AiNodeKind.FixRoadStart => "po",
            AiNodeKind.Halfpipe => "ph",
            _ => $"nfmw_{kind}"
        };

        return ReplaceTag(suffix, original.HasValue, tag);
    }

    private static string ReplaceTag(string suffix, bool hasTag, string? tag)
    {
        if (hasTag)
            suffix = suffix[TagLength(suffix)..];

        if (tag is null)
            return suffix;

        return suffix.Length == 0 || char.IsWhiteSpace(suffix[0]) ? tag + suffix : $"{tag} {suffix}";
    }

    private static int TagLength(string suffix)
    {
        var end = 0;
        while (end < suffix.Length && !char.IsWhiteSpace(suffix[end]) && suffix[end] != '/')
            end++;

        return end;
    }
}
