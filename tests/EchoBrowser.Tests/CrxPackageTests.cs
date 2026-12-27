using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests;

/// <summary>Erzeugt echte, mit frischen Schlüsseln signierte CRX3-Pakete.</summary>
internal static class CrxBuilder
{
    public static byte[] Signed(byte[] zip, out string id) => Build(zip, out id, out _);

    /// <param name="publisherKeyHash">SHA-256 des zweiten Schlüssels, der im Test den Web Store vertritt.</param>
    /// <param name="withPublisher">Auch mit dem Schlüssel des "Web Store" (ECDSA) signieren.</param>
    /// <param name="claimedId">Fremde ID behaupten statt der aus dem eigenen Schlüssel berechneten.</param>
    public static byte[] Build(byte[] zip, out string id, out byte[] publisherKeyHash, bool withPublisher = false, byte[]? claimedId = null)
    {
        using var developer = RSA.Create(2048);
        using var publisher = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] developerKey = developer.ExportSubjectPublicKeyInfo();
        byte[] publisherKey = publisher.ExportSubjectPublicKeyInfo();
        publisherKeyHash = SHA256.HashData(publisherKey);

        byte[] crxId = claimedId ?? SHA256.HashData(developerKey)[..16];
        id = ExtensionUpdates.IdFromBytes(crxId);
        byte[] signedData = Field(1, crxId);
        byte[] digest = CrxPackage.SignedDigest(signedData, zip);

        var header = new List<byte>();
        header.AddRange(Field(2, Proof(developerKey, developer.SignHash(digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))));
        if (withPublisher) header.AddRange(Field(3, Proof(publisherKey, publisher.SignHash(digest, DSASignatureFormat.Rfc3279DerSequence))));
        header.AddRange(Field(10000, signedData));

        return Wrap(header.ToArray(), zip);
    }

    public static byte[] Wrap(byte[] header, byte[] zip) =>
        "Cr24"u8.ToArray().Concat(BitConverter.GetBytes(3u)).Concat(BitConverter.GetBytes((uint)header.Length)).Concat(header).Concat(zip).ToArray();

    private static byte[] Proof(byte[] key, byte[] signature) => Field(1, key).Concat(Field(2, signature)).ToArray();

    public static byte[] Field(int number, byte[] value) =>
        Varint((uint)(number << 3) | 2).Concat(Varint((uint)value.Length)).Concat(value).ToArray();

    private static IEnumerable<byte> Varint(uint value)
    {
        while (value >= 0x80)
        {
            yield return (byte)(value | 0x80);
            value >>= 7;
        }
        yield return (byte)value;
    }

    public static byte[] Zip(params (string Name, byte[] Content)[] files)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var stream = archive.CreateEntry(name).Open();
                stream.Write(content);
            }
        }
        return zip.ToArray();
    }
}

/// <summary>Signaturprüfung und Entpacken von Erweiterungspaketen – gegen manipulierte und bösartige Dateien.</summary>
public class CrxPackageTests
{
    private static readonly byte[] SampleZip = CrxBuilder.Zip(("manifest.json", "{}"u8.ToArray()));

    [Fact]
    public void ValidSignature_ProvesTheId()
    {
        byte[] crx = CrxBuilder.Signed(SampleZip, out string id);
        var info = CrxPackage.Verify(crx);

        Assert.Equal(CrxOrigin.Developer, info.Origin);
        Assert.Equal(id, info.ExtensionId);
        Assert.Equal(SampleZip, crx[info.ArchiveOffset..]);
    }

    [Fact]
    public void PublisherSignature_MarksWebStorePackages()
    {
        byte[] crx = CrxBuilder.Build(SampleZip, out string id, out byte[] publisher, withPublisher: true);

        Assert.Equal(new CrxInfo(CrxOrigin.WebStore, id, crx.Length - SampleZip.Length), CrxPackage.Verify(crx, publisher));
        // Derselbe Schlüssel ist nicht der echte des Chrome Web Store
        Assert.Equal(CrxOrigin.Developer, CrxPackage.Verify(crx).Origin);
    }

    [Fact]
    public void ChangedArchive_IsRejected()
    {
        byte[] crx = CrxBuilder.Signed(SampleZip, out _);
        crx[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => CrxPackage.Verify(crx));
    }

    [Fact]
    public void ForeignId_IsRejected()
    {
        // Gültig unterschrieben, behauptet aber die ID einer anderen Erweiterung (z.B. eines Passwortmanagers)
        byte[] crx = CrxBuilder.Build(SampleZip, out _, out _, claimedId: new byte[16]);
        Assert.Throws<InvalidDataException>(() => CrxPackage.Verify(crx));
    }

    [Fact]
    public void Crx3WithoutProof_IsRejected()
    {
        byte[] header = CrxBuilder.Field(10000, CrxBuilder.Field(1, new byte[16]));
        Assert.Throws<InvalidDataException>(() => CrxPackage.Verify(CrxBuilder.Wrap(header, SampleZip)));
        Assert.Throws<InvalidDataException>(() => CrxPackage.Verify(CrxBuilder.Wrap(Array.Empty<byte>(), SampleZip)));
    }

    [Fact]
    public void BrokenFiles_AreRejected()
    {
        byte[] crx = CrxBuilder.Signed(SampleZip, out _);
        Assert.Throws<InvalidDataException>(() => CrxPackage.Verify(crx[..20]));
        Assert.Throws<InvalidDataException>(() => CrxPackage.Verify("keine Erweiterung"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => CrxPackage.Verify(Array.Empty<byte>()));

        byte[] hugeHeader = crx.ToArray();
        BitConverter.GetBytes(uint.MaxValue).CopyTo(hugeHeader, 8);
        Assert.Throws<InvalidDataException>(() => CrxPackage.Verify(hugeHeader));
    }

    [Fact]
    public void ZipAndCrx2_AreUnsigned_AndNeverHaveAnId()
    {
        byte[] crx2 = "Cr24"u8.ToArray().Concat(BitConverter.GetBytes(2u)).Concat(new byte[8]).Concat(SampleZip).ToArray();

        Assert.Equal(new CrxInfo(CrxOrigin.Unsigned, null, 0), CrxPackage.Verify(SampleZip));
        Assert.Equal(new CrxInfo(CrxOrigin.Unsigned, null, 16), CrxPackage.Verify(crx2));
    }

    [Fact]
    public void Extract_WritesFilesAndFolders()
    {
        InTempFolder(folder =>
        {
            CrxPackage.Extract(CrxBuilder.Zip(("a.txt", "eins"u8.ToArray()), ("sub/b.txt", "zwei"u8.ToArray()), ("leer/", Array.Empty<byte>())), 0, folder);
            Assert.Equal("eins", File.ReadAllText(Path.Combine(folder, "a.txt")));
            Assert.Equal("zwei", File.ReadAllText(Path.Combine(folder, "sub", "b.txt")));
            Assert.True(Directory.Exists(Path.Combine(folder, "leer")));
        });
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("sub/../../evil.txt")]
    [InlineData("C:/Windows/Temp/echo-evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("a.txt:stream")]
    public void Extract_NeverLeavesTheFolder(string name)
    {
        InTempFolder(folder =>
        {
            Assert.Throws<InvalidDataException>(() => CrxPackage.Extract(CrxBuilder.Zip((name, "x"u8.ToArray())), 0, folder));
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(folder)!, "evil.txt")));
        });
    }

    [Fact]
    public void Extract_StopsAtTheLimits()
    {
        InTempFolder(folder =>
        {
            byte[] bomb = CrxBuilder.Zip(("null.bin", new byte[5_000_000]));
            Assert.True(bomb.Length < 50_000);   // stark komprimiert
            Assert.Throws<InvalidDataException>(() => CrxPackage.Extract(bomb, 0, folder, maxUnpackedBytes: 1_000_000));
            Assert.Throws<InvalidDataException>(() => CrxPackage.Extract(
                CrxBuilder.Zip(("1", Array.Empty<byte>()), ("2", Array.Empty<byte>())), 0, folder, maxEntries: 1));
        });
    }

    private static void InTempFolder(Action<string> test)
    {
        string folder = Path.Combine(Path.GetTempPath(), "echo-crx-" + Guid.NewGuid().ToString("N"), "ziel");
        try { test(folder); }
        finally
        {
            string parent = Path.GetDirectoryName(folder)!;
            if (Directory.Exists(parent)) Directory.Delete(parent, recursive: true);
        }
    }
}
