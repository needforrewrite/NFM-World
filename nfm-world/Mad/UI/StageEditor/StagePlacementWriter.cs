using System.Globalization;
using NFMWorldLibrary;

namespace NFMWorld.UI;

internal sealed class StagePlacementWriter(TextWriter writer, bool swapYAndRotation, bool reverseCheckpointY)
{
    private int _modelOffset = 10;

    public void SetModelOffset(int offset)
    {
        if (_modelOffset == offset)

            return;

        writer.WriteLine($"modeloffset({offset})");
        _modelOffset = offset;
    }

    public void Write(PiecePlacement piece)
    {
        int x = (int)piece.Position.X;
        int z = (int)piece.Position.Z;

        if (piece.Type == PiecePlacementType.Pile)
        {
            writer.WriteLine($"pile({piece.PileSeed},{piece.PileWidth},{piece.PileHeight},{x},{z})");

            return;
        }

        var source = piece.TextSource;
        var id = piece.Object.FileName;

        if (source is { NumericId: { } numericId })
        {
            SetModelOffset(source.Value.ModelOffset);
            id = numericId;
        }

        var suffix = source is { } original && original.Type == piece.Type
            ? original.Suffix
            : piece.Type switch
            {
                PiecePlacementType.CollisionObject when piece.NodeKind is { } kind => $"nfmw_{kind}",
                PiecePlacementType.FixHoop when piece.IsSpecial => "s",
                _ => ""
            };

        int yaw = (int)piece.Rotation.Xz.Degrees;
        double height = (double)piece.Position.Y;
        var coordinates = $"{id},{x},{z}";

        int roll = (int)Math.Round((double)piece.Rotation.Xy.Degrees);
        int pitch = (int)Math.Round((double)piece.Rotation.Zy.Degrees);

        if (piece.Type == PiecePlacementType.CollisionObject && piece.NodeKind is null && (roll != 0 || pitch != 0))
        {
            writer.WriteLine($"model({id},{x},{World.Ground - (int)Math.Round(height)},{z},{roll},{yaw},{pitch})");

            return;
        }

        if (piece.Type == PiecePlacementType.FixHoop)
        {
            writer.WriteLine($"fix({coordinates},{(int)height},{yaw}){suffix}");

            return;
        }

        bool isCheckpoint = piece.Type == PiecePlacementType.CheckPoint;
        var directive = isCheckpoint ? "chk" : "set";

        if (source is { FloatHeight: true } || Math.Abs(height - Math.Round(height)) > 0.0005)
        {
            var absoluteHeight = ((float)height).ToString("R", CultureInfo.InvariantCulture);
            writer.WriteLine($"f{directive}({coordinates},{absoluteHeight},{yaw}){suffix}");

            return;
        }

        bool isAir = isCheckpoint && piece.Object.FileName == "nfmm/aircheckpoint";
        int yDirection = isCheckpoint && (isAir || reverseCheckpointY) ? 1 : -1;
        int y = (int)Math.Round(height);

        if (swapYAndRotation)
        {
            int fileY = isCheckpoint ? -y * yDirection : y;
            writer.WriteLine($"{directive}({coordinates},{fileY},{yaw}){suffix}");
        }
        else if (y == World.Ground)
        {
            writer.WriteLine($"{directive}({coordinates},{yaw}){suffix}");
        }
        else
        {
            int fileY = (y - (isAir ? 0 : World.Ground)) * yDirection;
            writer.WriteLine($"{directive}({coordinates},{yaw},{fileY}){suffix}");
        }
    }
}
