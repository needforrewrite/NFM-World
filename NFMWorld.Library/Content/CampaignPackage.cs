using System.Buffers;
using NFMWorldLibrary.Campaigns;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Content;

public static class CampaignPackage
{
    public static byte[] Serialize(CampaignDefinition campaign, string name, string? description)
    {
        var package = new ArrayBufferWriter<byte>();
        RadpackSerializer.Serialize(
            new RadpackCampaign
            {
                Metadata = new RadpackMetadata
                {
                    Name = name,
                    Description = description,
                    CreationDate = DateTimeOffset.UnixEpoch,
                    Type = RadpackType.Campaign
                },
                Text = campaign.Serialize()
            },
            package
        );

        return package.WrittenSpan.ToArray();
    }
}
