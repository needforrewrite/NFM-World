using System.Buffers;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive;
using NFMWorld.Archive.Data;
using NFMWorld.Library.Test.Anticheat;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Test;

[TestClass]
[DoNotParallelize]
public class AssetEncryptionTests
{
    [TestMethod]
    public async Task Archive_ServesUploadsSealed_AndMigratesEarlierOnes()
    {
        var previous = AnticheatRuntime.Server;
        AnticheatRuntime.Server = new FakeGuard();

        try
        {
            await using var factory = new ArchiveAppFactory { EncryptAssets = true };
            using var client = factory.CreateClient();
            var register = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration("artist"));
            var token = (await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using (var setup = factory.Services.CreateScope())
            {
                var users = setup.ServiceProvider.GetRequiredService<ArchiveDbContext>();
                users.Users.Single(user => user.UsernameNormalized == "artist").IsVerifiedUploader = true;
                await users.SaveChangesAsync();
            }

            var writer = new ArrayBufferWriter<byte>();
            RadpackSerializer.Serialize(
                new RadpackTexture
                {
                    Metadata = new RadpackMetadata
                    {
                        Name = "paint", CreationDate = DateTimeOffset.UnixEpoch, Type = RadpackType.Texture
                    },
                    RawData = [1, 2, 3]
                },
                writer
            );
            var plain = writer.WrittenSpan.ToArray();
            var hash = NFMWorldLibrary.Content.ContentHashes.OfAsset(plain);

            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(plain), "file", "paint.radpack");
            form.Add(new StringContent("paint"), "name");
            form.Add(new StringContent("Texture"), "type");
            using var uploaded = await client.PostAsync("/assets/upload", form);
            Assert.IsTrue(uploaded.IsSuccessStatusCode, await uploaded.Content.ReadAsStringAsync());

            var served = await client.GetByteArrayAsync($"/assets/{hash}");
            Assert.IsTrue(RadpackCipher.IsEncrypted(served));
            CollectionAssert.AreEqual(plain, RadpackCipher.Plain(served));

            // Stored before the setting was on.
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<FileStorage>();
            var path = Path.Combine(storage.Root, db.Assets.Single().StoragePath);
            await File.WriteAllBytesAsync(path, plain);
            var migration = ActivatorUtilities.CreateInstance<AssetEncryptionMigration>(scope.ServiceProvider);

            Assert.AreEqual(1, await migration.RunAsync(db, CancellationToken.None));
            Assert.AreEqual(0, await migration.RunAsync(db, CancellationToken.None));
            CollectionAssert.AreEqual(plain, RadpackCipher.Plain(await File.ReadAllBytesAsync(path)));
        }
        finally
        {
            AnticheatRuntime.Server = previous;
        }
    }

    [TestMethod]
    public async Task SealAsset_KeepsTheName_SkipsLegacyText_AndSurvivesAReupload()
    {
        var previous = AnticheatRuntime.Server;
        AnticheatRuntime.Server = new FakeGuard();
        var root = Directory.CreateTempSubdirectory("nfmw-seal-").FullName;

        try
        {
            var storage = new FileStorage(root, encryptAssets: true);
            byte[] package = [.. "RAD"u8, 1, 2, 3, 4];
            var (hash, path, _) = await storage.PutAsync(package, CancellationToken.None);
            var (_, legacy, _) = await storage.PutAsync("1stColor(1,2,3)"u8.ToArray(), CancellationToken.None);

            Assert.IsTrue(await storage.SealAssetAsync(path, CancellationToken.None));
            Assert.IsFalse(await storage.SealAssetAsync(path, CancellationToken.None));
            Assert.IsFalse(await storage.SealAssetAsync(legacy, CancellationToken.None));

            var stored = await File.ReadAllBytesAsync(Path.Combine(root, path));
            Assert.IsTrue(RadpackCipher.IsEncrypted(stored));
            CollectionAssert.AreEqual(package, RadpackCipher.Plain(stored));

            var again = await storage.PutAsync(package, CancellationToken.None);
            Assert.AreEqual(hash, again.Hash);
            CollectionAssert.AreEqual(stored, await File.ReadAllBytesAsync(Path.Combine(root, path)));
        }
        finally
        {
            AnticheatRuntime.Server = previous;
            Directory.Delete(root, recursive: true);
        }
    }
}
